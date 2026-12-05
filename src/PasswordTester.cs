// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SevenZipPasswordHelper;

internal enum TestResult { Correct, Wrong, Unknown }

/// <summary>
/// Checks a password against an archive in the background with 7-Zip's own
/// command-line program (7z.exe in the same folder as the 7-Zip that asked).
/// The password is passed on standard input, never on the command line,
/// so other programs cannot read it from the process list.
/// </summary>
internal static class PasswordTester
{
    private const int ListTimeoutMs = 20000;
    private const int TestTimeoutMs = 30000;

    public static string? ConsoleExeFor(string? sevenZipGuiPath)
    {
        string? folder = Path.GetDirectoryName(sevenZipGuiPath ?? "");
        if (string.IsNullOrEmpty(folder)) return null;
        string exe = Path.Combine(folder, "7z.exe");
        return File.Exists(exe) ? exe : null;
    }

    public static Task<TestResult> TestAsync(string exe, string archive, string password) =>
        Task.Run(() => Test(exe, archive, password));

    private static TestResult Test(string exe, string archive, string password)
    {
        // 1. List the archive. With encrypted file names (7z -mhe) this already
        //    needs the right password.
        var list = Run(exe, new[] { "l", "-slt", "-sccUTF-8", "-bd", "--", archive }, password, ListTimeoutMs);
        if (list == null) return TestResult.Unknown;
        if (MentionsWrongPassword(list.Value.Output)) return TestResult.Wrong;
        if (list.Value.ExitCode != 0) return TestResult.Unknown;

        // 2. Test the smallest encrypted file, which is quick and proves the password.
        string? smallest = SmallestEncryptedFile(list.Value.Output, archive);
        if (smallest == null) return TestResult.Unknown;

        var test = Run(exe, new[] { "t", "-sccUTF-8", "-spd", "-bd", "--", archive, smallest }, password, TestTimeoutMs);
        if (test == null) return TestResult.Unknown;
        if (test.Value.ExitCode == 0 && !MentionsWrongPassword(test.Value.Output)) return TestResult.Correct;
        if (MentionsWrongPassword(test.Value.Output) ||
            test.Value.Output.IndexOf("Data Error in encrypted file", StringComparison.OrdinalIgnoreCase) >= 0 ||
            test.Value.Output.IndexOf("CRC Failed in encrypted file", StringComparison.OrdinalIgnoreCase) >= 0)
            return TestResult.Wrong;
        return TestResult.Unknown;
    }

    private static bool MentionsWrongPassword(string output) =>
        output.IndexOf("Wrong password", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>Picks the smallest encrypted file from "7z l -slt" output.</summary>
    private static string? SmallestEncryptedFile(string output, string archive)
    {
        string? best = null;
        long bestSize = long.MaxValue;
        // Entries follow the "----------" line; each is a block of "Key = Value" lines.
        int start = output.IndexOf("\n----------", StringComparison.Ordinal);
        if (start < 0) return null;
        foreach (string block in output.Substring(start).Replace("\r", "").Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in block.Split('\n'))
            {
                int eq = line.IndexOf(" = ", StringComparison.Ordinal);
                if (eq > 0) props[line.Substring(0, eq).Trim()] = line.Substring(eq + 3);
            }
            if (!props.TryGetValue("Path", out var path) || path.Length == 0) continue;
            if (props.TryGetValue("Folder", out var folder) && folder == "+") continue;
            if (!props.TryGetValue("Encrypted", out var enc) || enc != "+") continue;
            long size = props.TryGetValue("Size", out var s) && long.TryParse(s, out var n) ? n : long.MaxValue - 1;
            if (size < bestSize)
            {
                bestSize = size;
                best = path;
            }
        }
        return best;
    }

    private static (int ExitCode, string Output)? Run(string exe, string[] args, string password, int timeoutMs)
    {
        var psi = new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote)))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        try
        {
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();

            // 7-Zip reads the password from standard input only if it needs one.
            try
            {
                var bytes = new UTF8Encoding(false).GetBytes(password + "\n");
                p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                p.StandardInput.BaseStream.Flush();
                Array.Clear(bytes, 0, bytes.Length);
                p.StandardInput.Close();
            }
            catch (IOException)
            {
                // It exited without reading the password; that is fine.
            }

            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { /* already gone */ }
                Log.Write("Password check timed out for " + Path.GetFileName(args[args.Length - 1]));
                return null;
            }
            p.WaitForExit();
            return (p.ExitCode, stdout.Result + "\n" + stderr.Result);
        }
        catch (Exception ex)
        {
            Log.Write("Could not run 7z.exe to check a password: " + ex.Message);
            return null;
        }
    }

    // Windows command-line quoting for one argument.
    private static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
        var sb = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\') { backslashes++; continue; }
            if (c == '"') sb.Append('\\', backslashes * 2 + 1);
            else sb.Append('\\', backslashes);
            backslashes = 0;
            sb.Append(c);
        }
        sb.Append('\\', backslashes * 2);
        return sb.Append('"').ToString();
    }
}
