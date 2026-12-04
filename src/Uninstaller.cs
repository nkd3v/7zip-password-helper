// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace SevenZipPasswordHelper;

/// <summary>
/// Removes the app. Started from Windows "Installed apps", the settings
/// window, or the installer script with -Uninstall.
/// </summary>
internal static class Uninstaller
{
    public static int Run()
    {
        if (!Ui.Ask(null, $"Remove {AppInfo.DisplayName} from this PC?", MessageBoxDefaultButton.Button2))
            return 1;

        // Ask the running copy (elevated or not) to exit.
        Ipc.Signal(Ipc.QuitEventName);
        if (!Ipc.WaitForNoInstance(15000))
        {
            Ui.Error(null, "The running helper did not exit. Close it from the tray icon and try again.");
            return 1;
        }

        var settings = Settings.Load();
        if (settings.AdminTaskInstalled)
        {
            bool removed = AppInfo.IsElevated
                ? StartupManager.RemoveTask()
                : StartupManager.RunElevated("--task-remove", wait: true);
            if (!removed)
                Ui.Error(null, "The administrator sign-in task could not be removed because permission was " +
                               "not given. You can delete it later in Task Scheduler under \"" +
                               AppInfo.Name + "\".");
            else
            {
                settings.AdminTaskInstalled = false;
                settings.Save();
            }
        }

        StartupManager.SetRunEntry(false);
        StartupManager.RemoveUninstallEntry();
        try { File.Delete(AppInfo.StartMenuShortcut); } catch { /* ignore */ }

        if (Ui.Ask(null, "Also delete your saved passwords and settings?\n\n" +
                         "Choose No to keep them in case you install the helper again.",
                MessageBoxDefaultButton.Button2))
        {
            try { Directory.Delete(AppInfo.DataDir, recursive: true); } catch { /* ignore */ }
        }

        Ui.Info(null, $"{AppInfo.DisplayName} has been removed.");

        // The program folder holds this running exe, so delete it once we have
        // exited: retry every second for up to 30 seconds.
        if (Directory.Exists(AppInfo.InstallDir))
        {
            string dir = AppInfo.InstallDir;
            Process.Start(new ProcessStartInfo("cmd.exe",
                $"/d /c for /l %i in (1,1,30) do (ping -n 2 127.0.0.1 >nul & rmdir /s /q \"{dir}\" 2>nul & if not exist \"{dir}\" exit)")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        return 0;
    }
}
