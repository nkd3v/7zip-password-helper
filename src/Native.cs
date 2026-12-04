// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SevenZipPasswordHelper;

internal enum FillResult
{
    Ok,
    /// <summary>Windows blocked the input because 7-Zip runs as administrator and we do not.</summary>
    BlockedByElevation,
    Failed,
}

/// <summary>
/// Win32 calls used to find 7-Zip's password dialog and fill it in.
/// The helper only writes into the dialog. Windows does not let another
/// program read a password box, and this code does not try to.
/// </summary>
internal static class Native
{
    private const int WM_SETTEXT = 0x000C;
    private const int WM_GETTEXTLENGTH = 0x000E;
    private const int WM_COMMAND = 0x0111;
    private const int EM_SETSEL = 0x00B1;
    private const int BN_CLICKED = 0;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const int ERROR_ACCESS_DENIED = 5;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    // Control IDs in 7-Zip's password dialog. Same in 7-Zip and 7-Zip-Zstandard.
    public const int IdPasswordEdit = 120;
    public const int IdOk = 1;

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDlgItem(IntPtr hDlg, int nIDDlgItem);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, string lParam,
        uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    public static string GetClassNameOf(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string GetWindowTitle(IntPtr hWnd)
    {
        int len = GetWindowTextLength(hWnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>Full executable path of a process. Works for elevated processes too.</summary>
    public static string? GetProcessPath(uint pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    /// <summary>Types the password into the dialog's password box.</summary>
    public static FillResult FillPassword(IntPtr dialog, string password)
    {
        IntPtr edit = GetDlgItem(dialog, IdPasswordEdit);
        if (edit == IntPtr.Zero) return FillResult.Failed;

        IntPtr ok = SendMessageTimeout(edit, WM_SETTEXT, IntPtr.Zero, password,
            SMTO_ABORTIFHUNG, 2000, out _);
        int error = Marshal.GetLastWin32Error();

        // The text length can be read even for a password box, so use it to
        // confirm the text arrived. Windows blocks both messages when 7-Zip
        // runs at a higher integrity level (as administrator) than we do.
        IntPtr lenResult;
        IntPtr gotLen = SendMessageTimeout(edit, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero,
            SMTO_ABORTIFHUNG, 2000, out lenResult);
        if (gotLen != IntPtr.Zero && lenResult.ToInt32() == password.Length && ok != IntPtr.Zero)
        {
            SendMessageTimeout(edit, EM_SETSEL, (IntPtr)password.Length, (IntPtr)password.Length,
                SMTO_ABORTIFHUNG, 1000, out _);
            return FillResult.Ok;
        }

        if (error == ERROR_ACCESS_DENIED || Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED)
            return FillResult.BlockedByElevation;
        return FillResult.Failed;
    }

    /// <summary>Presses the dialog's OK button.</summary>
    public static void PressOk(IntPtr dialog)
    {
        IntPtr okButton = GetDlgItem(dialog, IdOk);
        // WM_COMMAND/BN_CLICKED works even when the dialog is not the active window.
        PostMessage(dialog, WM_COMMAND, (IntPtr)((BN_CLICKED << 16) | IdOk), okButton);
    }
}
