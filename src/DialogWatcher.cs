// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace SevenZipPasswordHelper;

/// <summary>
/// Watches for 7-Zip's "Enter password" dialog and raises
/// <see cref="PromptAppeared"/> once for each new dialog.
/// </summary>
internal sealed class DialogWatcher : IDisposable
{
    /// <summary>
    /// 7-Zip install folders we act on. This covers
    /// C:\Program Files\7-Zip and C:\Program Files\7-Zip-Zstandard, and the
    /// same folders under Program Files (x86) or another drive.
    /// </summary>
    private static readonly string[] SupportedFolders = { "7-Zip", "7-Zip-Zstandard" };

    /// <summary>
    /// 7zFM.exe is the 7-Zip File Manager. 7zG.exe shows the same dialog when
    /// extracting from the Explorer right-click menu.
    /// </summary>
    private static readonly string[] SupportedExes = { "7zFM.exe", "7zG.exe" };

    private const string DialogClass = "#32770";
    private const string DialogTitle = "Enter password";

    private readonly Timer _timer;
    private readonly HashSet<IntPtr> _seen = new HashSet<IntPtr>();

    public event Action<IntPtr>? PromptAppeared;

    public DialogWatcher(int pollMs = 300)
    {
        _timer = new Timer { Interval = pollMs };
        _timer.Tick += (_, _) => Scan();
    }

    public void Start() => _timer.Start();

    public static bool IsSupported7ZipExe(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string file = Path.GetFileName(path);
        string folder = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
        return Array.Exists(SupportedExes, e => e.Equals(file, StringComparison.OrdinalIgnoreCase))
            && Array.Exists(SupportedFolders, f => f.Equals(folder, StringComparison.OrdinalIgnoreCase));
    }

    private void Scan()
    {
        _seen.RemoveWhere(h => !Native.IsWindow(h));

        var found = new List<IntPtr>();
        Native.EnumWindows((hWnd, _) =>
        {
            if (Native.IsWindowVisible(hWnd)
                && Native.GetClassNameOf(hWnd) == DialogClass
                && Native.GetWindowTitle(hWnd).Equals(DialogTitle, StringComparison.OrdinalIgnoreCase)
                && Native.GetDlgItem(hWnd, Native.IdPasswordEdit) != IntPtr.Zero)
            {
                Native.GetWindowThreadProcessId(hWnd, out uint pid);
                if (IsSupported7ZipExe(Native.GetProcessPath(pid)))
                    found.Add(hWnd);
            }
            return true;
        }, IntPtr.Zero);

        foreach (var hWnd in found)
            if (_seen.Add(hWnd))
                PromptAppeared?.Invoke(hWnd);
    }

    public void Dispose() => _timer.Dispose();
}
