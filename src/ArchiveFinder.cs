// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace SevenZipPasswordHelper;

/// <summary>
/// Finds the archive a 7-Zip process is asking a password for, by looking at
/// the files that process has open. The password prompt does not show the
/// archive name, and 7-Zip's Explorer menu does not pass it on the command
/// line, but while the prompt is showing 7-Zip has the archive open.
/// </summary>
internal static class ArchiveFinder
{
    private const int SystemExtendedHandleInformation = 64;
    private const uint STATUS_INFO_LENGTH_MISMATCH = 0xC0000004;
    private const uint PROCESS_DUP_HANDLE = 0x0040;
    private const uint DUPLICATE_SAME_ACCESS = 0x0002;
    private const uint FILE_TYPE_DISK = 0x0001;
    private const uint FILE_READ_DATA = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleEntry
    {
        public IntPtr Object;
        public UIntPtr UniqueProcessId;
        public UIntPtr HandleValue;
        public uint GrantedAccess;
        public ushort CreatorBackTraceIndex;
        public ushort ObjectTypeIndex;
        public uint HandleAttributes;
        public uint Reserved;
    }

    [DllImport("ntdll.dll")]
    private static extern uint NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr sourceHandle, IntPtr targetProcess,
        out IntPtr targetHandle, uint access, bool inherit, uint options);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(IntPtr h, StringBuilder path, uint size, uint flags);

    private static readonly string[] SkipExtensions =
        { ".dll", ".exe", ".mui", ".nls", ".log", ".ini", ".dat", ".db", ".tmp", ".lnk" };

    /// <summary>
    /// Archive files the process has open, the most likely first. Empty when
    /// they cannot be read (for example when 7-Zip runs as administrator and
    /// the helper does not).
    /// </summary>
    public static List<string> FindOpenArchives(uint pid, string sevenZipFolder)
    {
        var files = new List<string>();
        IntPtr process = OpenProcess(PROCESS_DUP_HANDLE, false, pid);
        if (process == IntPtr.Zero) return files;
        try
        {
            foreach (var handle in HandlesOf(pid))
            {
                if ((handle.GrantedAccess & FILE_READ_DATA) == 0) continue;
                if (!DuplicateHandle(process, (IntPtr)(long)handle.HandleValue.ToUInt64(), GetCurrentProcess(),
                        out IntPtr dup, 0, false, DUPLICATE_SAME_ACCESS))
                    continue;
                try
                {
                    // Only ask for the name of disk files; asking for the name of
                    // some pipe handles can hang.
                    if (GetFileType(dup) != FILE_TYPE_DISK) continue;
                    string? path = FinalPath(dup);
                    if (path != null && LooksLikeArchive(path, sevenZipFolder) && !files.Contains(path, StringComparer.OrdinalIgnoreCase))
                        files.Add(path);
                }
                finally
                {
                    CloseHandle(dup);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Could not list the files 7-Zip has open: " + ex.Message);
        }
        finally
        {
            CloseHandle(process);
        }

        // The first part of a split archive (.001) opens the whole set.
        return files.OrderBy(f => IsLaterVolume(f) ? 1 : 0).ToList();
    }

    private static IEnumerable<HandleEntry> HandlesOf(uint pid)
    {
        int size = 1 << 20;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            while (true)
            {
                buffer = Marshal.AllocHGlobal(size);
                uint status = NtQuerySystemInformation(SystemExtendedHandleInformation, buffer, size, out int needed);
                if (status == STATUS_INFO_LENGTH_MISMATCH)
                {
                    Marshal.FreeHGlobal(buffer);
                    buffer = IntPtr.Zero;
                    size = Math.Max(size * 2, needed + (1 << 16));
                    if (size > 256 << 20) throw new Win32Exception("Handle list too large.");
                    continue;
                }
                if (status != 0) throw new Win32Exception($"NtQuerySystemInformation failed (0x{status:X8}).");
                break;
            }

            long count = (long)Marshal.ReadIntPtr(buffer);
            int entrySize = Marshal.SizeOf<HandleEntry>();
            IntPtr first = buffer + IntPtr.Size * 2;
            var result = new List<HandleEntry>();
            for (long i = 0; i < count; i++)
            {
                var e = Marshal.PtrToStructure<HandleEntry>(first + (int)(i * entrySize));
                if (e.UniqueProcessId.ToUInt64() == pid) result.Add(e);
            }
            return result;
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? FinalPath(IntPtr h)
    {
        var sb = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, 0);
        if (n == 0 || n >= sb.Capacity) return null;
        string path = sb.ToString();
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path.Substring(8);
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
        return path;
    }

    private static bool LooksLikeArchive(string path, string sevenZipFolder)
    {
        try
        {
            if (Directory.Exists(path) || !File.Exists(path)) return false;
            if (SkipExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) return false;
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (IsUnder(path, windows) || IsUnder(path, sevenZipFolder) || IsUnder(path, AppInfo.DataDir)) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsUnder(string path, string folder) =>
        folder.Length > 0 &&
        path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private static bool IsLaterVolume(string path)
    {
        string ext = Path.GetExtension(path).TrimStart('.');
        return ext.Length == 3 && ext.All(char.IsDigit) && ext != "001";
    }
}
