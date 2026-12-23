using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace GameHelper.Core.Native
{
    /// <summary>
    /// Opens a file through the desktop's own Explorer process, so it starts with the user's normal
    /// (unelevated) rights even when the helper runs elevated. This asks the shell's desktop window
    /// for its IShellDispatch2 and calls ShellExecute on it, which runs inside explorer.exe.
    /// Starting "explorer.exe file" from an elevated process does not do this reliably.
    /// </summary>
    [ComVisible(false)]
    public static class UnelevatedShell
    {
        /// <summary>Opens a file or URL (e.g. battlenet://...) unelevated. The shell COM objects need
        /// an STA thread, so callers on pool threads are moved onto a short-lived one.</summary>
        public static void Open(string file)
        {
            if (System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.STA)
            {
                OpenSta(file);
                return;
            }
            Exception error = null;
            var t = new System.Threading.Thread(() =>
            {
                try { OpenSta(file); } catch (Exception ex) { error = ex; }
            }) { IsBackground = true, Name = "unelevated-shell" };
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            if (!t.Join(10000)) throw new TimeoutException("The desktop shell did not respond.");
            if (error != null) throw error;
        }

        private const int SWC_DESKTOP = 8;
        private const int SWFO_NEEDDISPATCH = 1;
        private const int SVGIO_BACKGROUND = 0;
        private static readonly Guid SID_STopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
        private static readonly Guid IID_IShellBrowser = new Guid("000214E2-0000-0000-C000-000000000046");
        private static readonly Guid IID_IDispatch = new Guid("00020400-0000-0000-C000-000000000046");

        private static void OpenSta(string file)
        {
            var windows = (IShellWindows)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")));
            object loc = null, root = null;
            var desktop = windows.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
            if (desktop == null) throw new InvalidOperationException("The desktop shell is not running.");

            var sid = SID_STopLevelBrowser;
            var iid = IID_IShellBrowser;
            ((IServiceProvider)desktop).QueryService(ref sid, ref iid, out var browserObj);
            var view = ((IShellBrowser)browserObj).QueryActiveShellView();
            var idisp = IID_IDispatch;
            var folderView = view.GetItemObject(SVGIO_BACKGROUND, ref idisp);

            var app = folderView.GetType().InvokeMember("Application", BindingFlags.GetProperty, null, folderView, null);
            var dir = System.IO.File.Exists(file) ? System.IO.Path.GetDirectoryName(file) ?? "" : "";
            app.GetType().InvokeMember("ShellExecute", BindingFlags.InvokeMethod, null, app,
                new object[] { file, "", dir, "open", 1 });
        }

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IShellWindows
        {
            // Slots before FindWindowSW; only their count matters, they are never called.
            void _Count(); void _Item(); void _NewEnum(); void _Register(); void _RegisterPending();
            void _Revoke(); void _OnNavigate(); void _OnActivated();
            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object loc,
                [MarshalAs(UnmanagedType.Struct)] ref object root, int swClass, out int hwnd, int options);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            void QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            void _GetWindow(); void _ContextSensitiveHelp(); void _InsertMenusSB(); void _SetMenuSB();
            void _RemoveMenusSB(); void _SetStatusTextSB(); void _EnableModelessSB(); void _TranslateAcceleratorSB();
            void _BrowseObject(); void _GetViewStateStream(); void _GetControlWindow(); void _SendControlMsg();
            IShellView QueryActiveShellView();
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellView
        {
            void _GetWindow(); void _ContextSensitiveHelp(); void _TranslateAccelerator(); void _EnableModeless();
            void _UIActivate(); void _Refresh(); void _CreateViewWindow(); void _DestroyViewWindow();
            void _GetCurrentInfo(); void _AddPropertySheetPages(); void _SaveViewState(); void _SelectItem();
            [return: MarshalAs(UnmanagedType.Interface)]
            object GetItemObject(uint item, ref Guid riid);
        }
    }
}
