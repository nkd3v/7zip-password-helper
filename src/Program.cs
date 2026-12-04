// SPDX-License-Identifier: GPL-3.0-or-later
//
// 7-Zip Password Helper
// Copyright (C) 2026 nkd3v
//
// This program is free software: you can redistribute it and/or modify it
// under the terms of the GNU General Public License as published by the Free
// Software Foundation, either version 3 of the License, or (at your option)
// any later version.
//
// This program is distributed in the hope that it will be useful, but WITHOUT
// ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or
// FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for
// more details. You should have received a copy of the GNU General Public
// License along with this program. If not, see <https://www.gnu.org/licenses/>.

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace SevenZipPasswordHelper;

internal static class Program
{
    /// <summary>
    /// Command-line switches:
    ///   (none)          start, or open the window of the copy already running
    ///   --autostart     started at sign-in
    ///   --installed     started by the installer (opens the window)
    ///   --updated       started after an update
    ///   --wait-mutex    wait for the previous copy to exit first
    ///   --quit          ask the running copy to exit, and wait for it
    ///   --uninstall     remove the app (used by Installed apps and the installer)
    ///   --task-install / --task-remove   elevated helpers for "Run as administrator"
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        bool Has(string a) => args.Any(x => string.Equals(x, a, StringComparison.OrdinalIgnoreCase));

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => Crash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash(e.ExceptionObject as Exception);

        if (Has("--task-install")) return StartupManager.InstallTask() ? 0 : 1;
        if (Has("--task-remove")) return StartupManager.RemoveTask() ? 0 : 1;
        if (Has("--quit"))
        {
            Ipc.Signal(Ipc.QuitEventName);
            return Ipc.WaitForNoInstance(15000) ? 0 : 1;
        }
        if (Has("--uninstall")) return Uninstaller.Run();

        var mutex = Ipc.OpenInstanceMutex();
        if (!Ipc.TryAcquire(mutex, Has("--wait-mutex") ? 20000 : 0))
        {
            // Already running: bring up its window instead.
            Ipc.Signal(Ipc.ShowEventName);
            return 0;
        }

        var settings = Settings.Load();
        bool elevationDeclined = false;

        // Started with admin rights (for example from an administrator terminal)
        // while "Run as administrator" is off: restart with normal rights. The
        // stamp file stops a loop on PCs where Explorer itself runs elevated.
        if (AppInfo.IsElevated && !settings.RunAsAdmin && !Unelevate.RecentlyTried())
        {
            Unelevate.MarkTried();
            mutex.ReleaseMutex();
            StartupManager.RunUnelevated(string.Join(" ", args.Where(a => a.StartsWith("--"))) + " --wait-mutex");
            return 0;
        }

        // "Run as administrator" is on but we started without admin rights
        // (for example from the Start menu or after an update by the installer).
        if (settings.RunAsAdmin && !AppInfo.IsElevated)
        {
            mutex.ReleaseMutex();
            if (settings.AdminTaskInstalled && StartupManager.RunTask()) return 0;
            if (StartupManager.RunElevated("--wait-mutex" + (Has("--installed") ? " --installed" : ""), wait: false))
                return 0;
            elevationDeclined = true;
            if (!Ipc.TryAcquire(mutex, 5000)) return 0;
        }

        Updater.CleanupOldFiles();
        if (AppInfo.IsInstalledCopy)
        {
            try
            {
                StartupManager.RegisterUninstallEntry();
                StartupManager.Apply(settings, allowPrompt: false);
            }
            catch
            {
                // Registration problems must not stop the helper from running.
            }
        }

        var start = Has("--installed") ? StartMode.Installed
            : Has("--updated") ? StartMode.Updated
            : Has("--autostart") ? StartMode.AutoStart
            : StartMode.Manual;

        using var app = new TrayApp(mutex, settings, start, elevationDeclined);
        Application.Run(app);
        return 0;
    }

    private static void Crash(Exception? ex)
    {
        Log.Write("Unexpected error: " + ex);
        MessageBox.Show("Something went wrong:\n\n" + ex?.Message + "\n\nDetails were saved to error.log in " +
                        AppInfo.DataDir, AppInfo.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}

internal enum StartMode { Manual, AutoStart, Installed, Updated }

/// <summary>The running helper: tray icon, prompt watcher, settings window and updates.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly Mutex _mutex;
    private readonly NotifyIcon _tray;
    private readonly DialogWatcher _watcher = new DialogWatcher();
    private readonly System.Windows.Forms.Timer _updateTimer = new System.Windows.Forms.Timer { Interval = 60 * 60 * 1000 };
    private readonly Control _ui = new Control();
    private readonly EventWaitHandle _showEvent;
    private readonly EventWaitHandle _quitEvent;
    private readonly RegisteredWaitHandle _showWait;
    private readonly RegisteredWaitHandle _quitWait;
    private MainForm? _main;
    private OfferForm? _offer;
    private ReleaseInfo? _pendingUpdate;
    private bool _updating;
    private bool _exiting;

    public PasswordStore Store { get; } = new PasswordStore();
    public Settings Settings { get; }
    public HelloGate Hello { get; }

    public TrayApp(Mutex mutex, Settings settings, StartMode mode, bool elevationDeclined)
    {
        _mutex = mutex;
        Settings = settings;
        Hello = new HelloGate(settings);
        _ui.CreateControl(); // gives us a handle for marshalling onto the UI thread

        _tray = new NotifyIcon
        {
            Icon = Ui.AppIcon(SystemInformation.SmallIconSize.Width),
            Text = AppInfo.DisplayName + (AppInfo.IsElevated ? " (administrator)" : ""),
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowMain(); };
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (_pendingUpdate != null) InstallUpdate(_pendingUpdate);
            else ShowMain();
        };

        _showEvent = Ipc.CreateEvent(Ipc.ShowEventName);
        _quitEvent = Ipc.CreateEvent(Ipc.QuitEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => OnUi(ShowMain), null, Timeout.Infinite, false);
        _quitWait = ThreadPool.RegisterWaitForSingleObject(_quitEvent,
            (_, _) => OnUi(ExitApp), null, Timeout.Infinite, false);

        _watcher.PromptAppeared += OnPrompt;
        _watcher.Start();

        _updateTimer.Tick += (_, _) => AutoCheckForUpdates();
        _updateTimer.Start();
        // First automatic check shortly after start, so sign-in is not slowed down.
        var first = new System.Windows.Forms.Timer { Interval = 20000 };
        first.Tick += (_, _) => { first.Dispose(); AutoCheckForUpdates(); };
        first.Start();

        switch (mode)
        {
            case StartMode.Installed:
                ShowMain();
                Balloon("Installed. The helper runs in the tray and offers your saved passwords " +
                        "when 7-Zip asks for one.");
                break;
            case StartMode.Updated:
                Balloon($"Updated to version {AppInfo.VersionText}.");
                break;
            case StartMode.Manual:
                ShowMain();
                break;
        }
        if (elevationDeclined)
            Balloon("Running without administrator rights because the permission request was declined.");
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        var open = menu.Items.Add("Open " + AppInfo.DisplayName, null, (_, _) => ShowMain());
        open.Font = new System.Drawing.Font(open.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add("Check for updates", null, (_, _) => CheckForUpdates(interactive: true));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApp());
        return menu;
    }

    private void OnUi(Action a)
    {
        if (_exiting || _ui.IsDisposed) return;
        try { _ui.BeginInvoke(a); } catch (InvalidOperationException) { /* shutting down */ }
    }

    private void Balloon(string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        _tray.BalloonTipTitle = AppInfo.DisplayName;
        _tray.BalloonTipText = text;
        _tray.BalloonTipIcon = icon;
        _tray.ShowBalloonTip(8000);
    }

    // ---------------- Windows ----------------

    public void ShowMain()
    {
        if (_main == null || _main.IsDisposed)
        {
            _main = new MainForm(this);
            _main.FormClosed += (_, _) => _main = null;
        }
        _main.RefreshOptions();
        _main.Show();
        if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
        _main.Activate();
        Native.SetForegroundWindow(_main.Handle);
    }

    private void OnPrompt(IntPtr dialog)
    {
        if (_offer != null && !_offer.IsDisposed)
        {
            if (Native.IsWindow(_offer.Dialog)) return;
            _offer.Close();
        }
        _pendingUpdate = null; // a balloon click should not start an update mid-prompt
        _offer = new OfferForm(Store, Settings, Hello, dialog, () => SetRunAsAdmin(true));
        _offer.FormClosed += (_, _) => _offer = null;
        _offer.Show();
    }

    // ---------------- Options ----------------

    public bool SetAutoStart(bool on)
    {
        bool before = Settings.AutoStart;
        Settings.AutoStart = on;
        if (StartupManager.Apply(Settings, allowPrompt: true)) return true;

        Settings.AutoStart = before;
        StartupManager.Apply(Settings, allowPrompt: false);
        Ui.Error(_main, "The change needs administrator permission, which was not given.");
        return false;
    }

    /// <summary>
    /// Turning on restarts the helper as administrator (UAC prompt); turning
    /// off restarts it with normal rights. Returns false if nothing changed.
    /// </summary>
    public bool SetRunAsAdmin(bool on)
    {
        if (on == Settings.RunAsAdmin && on == AppInfo.IsElevated) return true;

        if (on)
        {
            Settings.RunAsAdmin = true;
            Settings.Save();
            if (AppInfo.IsElevated)
            {
                StartupManager.Apply(Settings, allowPrompt: false);
                _main?.RefreshOptions();
                return true;
            }
            // The elevated copy waits for us to exit, then sets up the sign-in task.
            _mutex.ReleaseMutex();
            if (StartupManager.RunElevated("--wait-mutex", wait: false))
            {
                Shutdown(releaseMutex: false);
                return true;
            }
            Ipc.TryAcquire(_mutex, 5000);
            Settings.RunAsAdmin = false;
            Settings.Save();
            Ui.Error(_main, "Administrator permission was not given, so the helper keeps running with normal rights.");
            return false;
        }

        Settings.RunAsAdmin = false;
        Settings.Save();
        if (!StartupManager.Apply(Settings, allowPrompt: true))
            Ui.Error(_main, "The administrator sign-in task could not be removed. " +
                            "Turn the option on and off again to retry.");
        if (AppInfo.IsElevated)
        {
            _mutex.ReleaseMutex();
            Shutdown(releaseMutex: false);
            StartupManager.RunUnelevated("--wait-mutex");
            return true;
        }
        _main?.RefreshOptions();
        return true;
    }

    // ---------------- Updates ----------------

    private void AutoCheckForUpdates()
    {
        if (!Settings.AutoCheckUpdates || _updating) return;
        if (Settings.LastUpdateCheckUtc is DateTime last && DateTime.UtcNow - last < TimeSpan.FromHours(20)) return;
        CheckForUpdates(interactive: false);
    }

    public void CheckForUpdates(bool interactive)
    {
        if (_updating) return;
        _updating = true;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            ReleaseInfo? r = null;
            Exception? error = null;
            try { r = Updater.GetLatest(); } catch (Exception ex) { error = ex; }
            OnUi(() =>
            {
                _updating = false;
                Settings.LastUpdateCheckUtc = DateTime.UtcNow;
                Settings.Save();
                if (error != null)
                {
                    if (interactive) Ui.Error(_main, "Could not check for updates:\n" + error.Message);
                    return;
                }
                if (r == null || !Updater.IsNewer(r))
                {
                    if (interactive) Ui.Info(_main, $"You have the latest version ({AppInfo.VersionText}).");
                    return;
                }
                if (interactive)
                {
                    if (Ui.Ask(_main, $"Version {r.Version.ToString(3)} is available (you have {AppInfo.VersionText}).\n\n" +
                                      "Update now? The helper restarts by itself."))
                        InstallUpdate(r);
                }
                else
                {
                    _pendingUpdate = r;
                    Balloon($"Version {r.Version.ToString(3)} is available. Click here to update.");
                }
            });
        });
    }

    private void InstallUpdate(ReleaseInfo r)
    {
        if (_updating) return;
        _updating = true;
        _pendingUpdate = null;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Exception? error = null;
            try { Updater.DownloadAndReplace(r); } catch (Exception ex) { error = ex; }
            OnUi(() =>
            {
                _updating = false;
                if (error != null)
                {
                    Ui.Error(_main, "The update failed:\n" + error.Message);
                    return;
                }
                // Start the new version; it waits until this copy has exited.
                _mutex.ReleaseMutex();
                System.Diagnostics.Process.Start(AppInfo.ExePath, "--wait-mutex --updated");
                Shutdown(releaseMutex: false);
            });
        });
    }

    // ---------------- Exit / uninstall ----------------

    public void StartUninstall()
    {
        // The uninstaller asks for confirmation, then tells this copy to exit.
        System.Diagnostics.Process.Start(AppInfo.ExePath, "--uninstall");
    }

    public void ExitApp() => Shutdown(releaseMutex: true);

    private void Shutdown(bool releaseMutex)
    {
        if (_exiting) return;
        _exiting = true;
        _watcher.Dispose();
        _updateTimer.Dispose();
        Hello.Dispose();
        _offer?.Close();
        _main?.Close();
        _tray.Visible = false;
        if (releaseMutex)
        {
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { /* not owned */ }
        }
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _showWait.Unregister(null);
            _quitWait.Unregister(null);
            _showEvent.Dispose();
            _quitEvent.Dispose();
            _tray.Dispose();
            _ui.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Remembers a recent attempt to restart without admin rights.</summary>
internal static class Unelevate
{
    private static string StampPath => Path.Combine(AppInfo.DataDir, "unelevate.stamp");

    public static bool RecentlyTried()
    {
        try
        {
            if (!File.Exists(StampPath)) return false;
            bool recent = DateTime.UtcNow - File.GetLastWriteTimeUtc(StampPath) < TimeSpan.FromSeconds(15);
            File.Delete(StampPath);
            return recent;
        }
        catch
        {
            return false;
        }
    }

    public static void MarkTried()
    {
        try
        {
            Directory.CreateDirectory(AppInfo.DataDir);
            File.WriteAllText(StampPath, DateTime.UtcNow.ToString("o"));
        }
        catch { /* ignore */ }
    }
}
