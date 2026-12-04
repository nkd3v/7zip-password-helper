// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SevenZipPasswordHelper;

/// <summary>
/// Starts a program with the signed-in user's normal (non-administrator)
/// rights, even when called from an elevated process. It asks the desktop
/// shell (Explorer's desktop window) to run it, so the new process gets the
/// shell's own token. This is the approach described by Microsoft's Raymond
/// Chen in "How can I launch an unelevated process from my elevated process?".
/// </summary>
internal static class DesktopLaunch
{
    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private const uint SVGIO_BACKGROUND = 0;

    private static readonly Guid CLSID_ShellWindows = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid SID_STopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IID_IShellBrowser = new Guid("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid IID_IDispatch = new Guid("00020400-0000-0000-C000-000000000046");

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        // IOleWindow
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        // IShellBrowser (in vtable order; only QueryActiveShellView is used)
        void InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
        void SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
        void RemoveMenusSB(IntPtr hmenuShared);
        void SetStatusTextSB(IntPtr pszStatusText);
        void EnableModelessSB(bool fEnable);
        void TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
        void BrowseObject(IntPtr pidl, uint wFlags);
        void GetViewStateStream(uint grfMode, IntPtr ppStrm);
        void GetControlWindow(uint id, out IntPtr phwnd);
        void SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, IntPtr pret);
        IShellView QueryActiveShellView();
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        // IOleWindow
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        // IShellView (in vtable order; only GetItemObject is used)
        void TranslateAccelerator(IntPtr pmsg);
        void EnableModeless(bool fEnable);
        void UIActivate(uint uState);
        void Refresh();
        void CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWnd);
        void DestroyViewWindow();
        void GetCurrentInfo(IntPtr pfs);
        void AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
        void SaveViewState();
        void SelectItem(IntPtr pidlItem, uint uFlags);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object GetItemObject(uint uItem, ref Guid riid);
    }

    /// <summary>Returns false if the desktop shell is not available.</summary>
    public static bool Run(string file, string arguments)
    {
        object? shellWindows = null, desktop = null, browserObj = null, view = null, folderView = null, shell = null;
        try
        {
            shellWindows = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellWindows)!);
            object loc = 0; // CSIDL_DESKTOP
            object empty = Type.Missing;
            object[] args = { loc, empty, SWC_DESKTOP, 0, SWFO_NEEDDISPATCH };
            var mods = new ParameterModifier(5);
            mods[0] = true; mods[1] = true; mods[3] = true;
            desktop = shellWindows!.GetType().InvokeMember("FindWindowSW",
                BindingFlags.InvokeMethod, null, shellWindows, args,
                new[] { mods }, null, null);
            if (desktop == null) return false;

            Guid sid = SID_STopLevelBrowser, iid = IID_IShellBrowser;
            if (((IServiceProvider)desktop).QueryService(ref sid, ref iid, out browserObj) != 0) return false;
            view = ((IShellBrowser)browserObj).QueryActiveShellView();

            Guid dispId = IID_IDispatch;
            folderView = ((IShellView)view).GetItemObject(SVGIO_BACKGROUND, ref dispId);
            shell = folderView.GetType().InvokeMember("Application",
                BindingFlags.GetProperty, null, folderView, null);

            // IShellDispatch2.ShellExecute(file, args, dir, operation, show)
            shell!.GetType().InvokeMember("ShellExecute",
                BindingFlags.InvokeMethod, null, shell,
                new object[] { file, arguments, System.IO.Path.GetDirectoryName(file)!, "open", 1 });
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Could not start through the desktop shell: " + ex.Message);
            return false;
        }
        finally
        {
            foreach (var o in new[] { shell, folderView, view, browserObj, desktop, shellWindows })
                if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
        }
    }
}
