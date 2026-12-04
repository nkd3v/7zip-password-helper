// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace SevenZipPasswordHelper;

/// <summary>
/// Start-at-sign-in and the "Installed apps" entry.
///
/// Normal mode uses the per-user Run registry key (no admin needed).
/// "Run as administrator" mode uses a Task Scheduler task with the highest
/// run level, because Windows will not start an elevated program from the
/// Run key. Creating or deleting that task needs administrator rights.
/// </summary>
internal static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppInfo.Name;
    private const int ErrorCancelled = 1223;

    public static string TaskName => AppInfo.Name + @"\Autostart " + AppInfo.UserSid;

    // ---------------- Run key (normal mode) ----------------

    public static void SetRunEntry(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (enabled)
            key.SetValue(AppInfo.Name, $"\"{AppInfo.ExePath}\" --autostart");
        else if (key.GetValue(AppInfo.Name) != null)
            key.DeleteValue(AppInfo.Name, false);
    }

    // ---------------- Scheduled task (admin mode) ----------------

    /// <summary>Creates the elevated sign-in task. Must run elevated.</summary>
    public static bool InstallTask()
    {
        string sid = SecurityElement.Escape(AppInfo.UserSid);
        string exe = SecurityElement.Escape(AppInfo.ExePath);
        string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>Starts {AppInfo.DisplayName} as administrator when you sign in.</Description>
    <URI>\{SecurityElement.Escape(TaskName)}</URI>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{sid}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{sid}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{exe}</Command>
      <Arguments>--autostart --wait-mutex</Arguments>
    </Exec>
  </Actions>
</Task>";
        string tmp = Path.Combine(Path.GetTempPath(), AppInfo.Name + "-task.xml");
        File.WriteAllText(tmp, xml, Encoding.Unicode);
        try
        {
            return RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{tmp}\" /F") == 0;
        }
        finally
        {
            try { File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    /// <summary>Deletes the elevated sign-in task. Must run elevated.</summary>
    public static bool RemoveTask()
    {
        if (RunSchtasks($"/Query /TN \"{TaskName}\"") != 0) return true; // already gone
        return RunSchtasks($"/Delete /TN \"{TaskName}\" /F") == 0;
    }

    /// <summary>Starts the elevated task now, which avoids a UAC prompt when it is allowed.</summary>
    public static bool RunTask() => RunSchtasks($"/Run /TN \"{TaskName}\"") == 0;

    private static int RunSchtasks(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode;
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>
    /// Makes the Run key and the scheduled task match the settings. Task changes
    /// need admin rights; when we are not elevated and <paramref name="allowPrompt"/>
    /// is true, a short elevated copy of the app is started to do it (UAC prompt).
    /// Returns false if a needed change could not be made.
    /// </summary>
    public static bool Apply(Settings s, bool allowPrompt)
    {
        bool wantTask = s.AutoStart && s.RunAsAdmin;
        bool wantRun = s.AutoStart && !s.RunAsAdmin;
        bool ok = true;

        SetRunEntry(wantRun);

        if (wantTask && (AppInfo.IsElevated || !s.AdminTaskInstalled))
        {
            bool done = AppInfo.IsElevated ? InstallTask()
                : allowPrompt && RunElevated("--task-install", wait: true);
            if (done) s.AdminTaskInstalled = true;
            else ok = false;
        }
        else if (!wantTask && s.AdminTaskInstalled)
        {
            bool done = AppInfo.IsElevated ? RemoveTask()
                : allowPrompt && RunElevated("--task-remove", wait: true);
            if (done) s.AdminTaskInstalled = false;
            else ok = false;
        }

        s.Save();
        return ok;
    }

    // ---------------- Elevation helpers ----------------

    /// <summary>
    /// Starts this exe as administrator (UAC prompt). Returns false if the user
    /// says no. With <paramref name="wait"/>, also requires exit code 0.
    /// </summary>
    public static bool RunElevated(string args, bool wait)
    {
        try
        {
            var psi = new ProcessStartInfo(AppInfo.ExePath, args) { UseShellExecute = true, Verb = "runas" };
            using var p = Process.Start(psi);
            if (p == null) return false;
            if (!wait) return true;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
    }

    /// <summary>Starts this exe without admin rights, even from an elevated copy.</summary>
    public static void RunUnelevated(string args = "")
    {
        if (!AppInfo.IsElevated)
        {
            Process.Start(AppInfo.ExePath, args);
            return;
        }
        if (DesktopLaunch.Run(AppInfo.ExePath, args)) return;
        // Fallback: Explorer usually starts programs with normal rights (no arguments).
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppInfo.ExePath}\"") { UseShellExecute = false });
    }

    // ---------------- Installed apps entry ----------------

    public static void RegisterUninstallEntry()
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath);
        key.SetValue("DisplayName", AppInfo.DisplayName);
        key.SetValue("DisplayVersion", AppInfo.VersionText);
        key.SetValue("Publisher", AppInfo.Publisher);
        key.SetValue("DisplayIcon", AppInfo.ExePath);
        key.SetValue("InstallLocation", AppInfo.InstallDir);
        key.SetValue("UninstallString", $"\"{AppInfo.ExePath}\" --uninstall");
        key.SetValue("URLInfoAbout", AppInfo.RepoUrl);
        key.SetValue("HelpLink", AppInfo.RepoUrl);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        try
        {
            long kb = new FileInfo(AppInfo.ExePath).Length / 1024 + 1;
            key.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
        }
        catch { /* ignore */ }
    }

    public static void RemoveUninstallEntry() =>
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, false);
}
