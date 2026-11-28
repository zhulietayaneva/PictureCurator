using System;
using System.IO;
using System.Runtime.InteropServices;

namespace PictureCurator.Core
{
    /// <summary>
    /// The Windows Open dialog with photos visible (the plain folder picker hides files). It behaves like the normal
    /// dialog, plus one thing: pressing Open with nothing selected opens the folder being shown. Selecting a folder and
    /// pressing Open, or double-clicking it, goes into it; picking a photo opens its folder at that photo.
    /// </summary>
    public static class PhotoFolderPicker
    {
        /// <summary>Shows the dialog. Returns (folder, photo to start on or null), or (null, null) when cancelled.</summary>
        public static (string Folder, string File) Show(IntPtr owner, string title, string initialFolder, (string Name, string Spec)[] filters)
        {
            var dialog = (IFileDialog)new FileOpenDialogRCW();
            uint cookie = 0;
            var events = new Events(dialog);
            try
            {
                dialog.GetOptions(out var opts);
                dialog.SetOptions(opts | FOS.FORCEFILESYSTEM | FOS.PATHMUSTEXIST | FOS.FILEMUSTEXIST | FOS.NOCHANGEDIR);
                dialog.SetTitle(title);
                var specs = new COMDLG_FILTERSPEC[filters.Length];
                for (int i = 0; i < filters.Length; i++) specs[i] = new COMDLG_FILTERSPEC { pszName = filters[i].Name, pszSpec = filters[i].Spec };
                dialog.SetFileTypes((uint)specs.Length, specs);
                dialog.SetFileTypeIndex(1);
                if (initialFolder != null && Directory.Exists(initialFolder) && TryItem(initialFolder, out var start))
                    dialog.SetFolder(start);

                dialog.Advise(events, out cookie);
                int hr = dialog.Show(owner);
                if (events.PickedFolder != null) return (events.PickedFolder, null);
                if (hr != 0) return (null, null);
                dialog.GetResult(out var result);
                string file = PathOf(result);
                return file != null && File.Exists(file) ? (Path.GetDirectoryName(file), file) : (null, null);
            }
            finally
            {
                events.Unhook();
                if (cookie != 0) try { dialog.Unadvise(cookie); } catch { }
                Marshal.FinalReleaseComObject(dialog);
            }
        }

        /// <summary>
        /// What pressing Open does: returns the folder to open when nothing is chosen (no file name typed, and no
        /// item selected other than the folder itself); null means let the dialog handle it (go into a selected
        /// folder, open a selected photo).
        /// </summary>
        public static string FolderForOpen(string typedName, string selected, string shown)
        {
            if (!string.IsNullOrWhiteSpace(typedName)) return null;
            if (!string.IsNullOrEmpty(selected) && !SamePath(selected, shown)) return null;
            return !string.IsNullOrEmpty(shown) && Directory.Exists(shown) ? shown : null;
        }

        static bool SamePath(string a, string b) =>
            string.Equals(a?.TrimEnd('\\'), b?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        static bool TryItem(string path, out IShellItem item)
        {
            var iid = typeof(IShellItem).GUID;
            return SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item) == 0 && item != null;
        }

        static string PathOf(IShellItem item)
        {
            if (item == null) return null;
            try { return item.GetDisplayName(SIGDN_FILESYSPATH, out var p) == 0 ? p : null; }
            catch { return null; }
        }

        /// <summary>
        /// Watches the dialog's window for the Open command (button click or Enter) so that Open with nothing
        /// selected can open the folder being shown; the dialog itself would just ignore it.
        /// </summary>
        sealed class Events : IFileDialogEvents
        {
            const long AutoSelectWindowMs = 600;

            readonly IFileDialog _dialog;
            public string PickedFolder;
            IntPtr _hwnd, _oldProc;
            WndProc _proc; // kept alive while hooked
            long _arrivedAt;

            public Events(IFileDialog dialog) { _dialog = dialog; }

            void Hook()
            {
                if (_hwnd != IntPtr.Zero) return;
                try { ((IOleWindow)_dialog).GetWindow(out _hwnd); } catch { _hwnd = IntPtr.Zero; }
                if (_hwnd == IntPtr.Zero) return;
                _proc = OnMessage;
                _oldProc = SetWindowLongPtr(_hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_proc));
            }

            public void Unhook()
            {
                if (_hwnd != IntPtr.Zero && _oldProc != IntPtr.Zero && IsWindow(_hwnd))
                    SetWindowLongPtr(_hwnd, GWLP_WNDPROC, _oldProc);
                _hwnd = IntPtr.Zero;
            }

            IntPtr OnMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
            {
                if (msg == WM_DESELECT_ALL)
                {
                    DeselectAll();
                    return IntPtr.Zero;
                }
                if (msg == WM_COMMAND && (wParam.ToInt64() & 0xFFFF) == IDOK && PickedFolder == null)
                {
                    try
                    {
                        // The dialog's "current selection" remembers the last item even after it is deselected,
                        // so ask the folder view whether anything is really selected.
                        string selected = SelectedCount() == 0 ? null : Selected();
                        string target = FolderForOpen(TypedName(), selected, Shown());
                        if (target != null)
                        {
                            // Close() alone is not acted on from inside the Open command, so also press Cancel;
                            // Show() then returns "cancelled" but PickedFolder holds the folder.
                            PickedFolder = target;
                            try { _dialog.Close(0); } catch { }
                            PostMessage(hwnd, WM_COMMAND, (IntPtr)IDCANCEL, IntPtr.Zero);
                            return IntPtr.Zero;
                        }
                    }
                    catch { }
                }
                return CallWindowProc(_oldProc, hwnd, msg, wParam, lParam);
            }

            string TypedName()
            {
                try { _dialog.GetFileName(out var name); return name; }
                catch { return null; }
            }

            string Selected()
            {
                try { return _dialog.GetCurrentSelection(out var item) == 0 ? PathOf(item) : null; }
                catch { return null; }
            }

            string Shown()
            {
                try { return _dialog.GetFolder(out var item) == 0 ? PathOf(item) : null; }
                catch { return null; }
            }

            IShellView ActiveView()
            {
                try
                {
                    var sid = SID_STopLevelBrowser;
                    var iid = typeof(IShellBrowser).GUID;
                    if (((IComServiceProvider)_dialog).QueryService(ref sid, ref iid, out object browser) != 0 || browser == null) return null;
                    return ((IShellBrowser)browser).QueryActiveShellView(out var view) == 0 ? view : null;
                }
                catch { return null; }
            }

            void DeselectAll()
            {
                try { ActiveView()?.SelectItem(IntPtr.Zero, SVSI_DESELECTOTHERS); }
                catch { }
            }

            /// <summary>How many items are selected in the file list, or -1 when that can't be told.</summary>
            int SelectedCount()
            {
                try { return ActiveView() is IFolderView fv && fv.ItemCount(SVGIO_SELECTION, out int n) == 0 ? n : -1; }
                catch { return -1; }
            }

            public int OnFileOk(IFileDialog pfd) => 0;
            public int OnFolderChanging(IFileDialog pfd, IShellItem psiFolder) => 0;

            /// <summary>
            /// Arriving in a folder starts with nothing chosen: a photo clicked in the previous folder stays in the
            /// file name box otherwise, and Open would go back to it instead of opening the folder shown.
            /// </summary>
            public int OnFolderChange(IFileDialog pfd)
            {
                Hook();
                _arrivedAt = Environment.TickCount64;
                try { if (!string.IsNullOrEmpty(TypedName())) _dialog.SetFileName(""); } catch { }
                return 0;
            }

            /// <summary>
            /// After Back, Windows highlights the folder you came from. That is not the user's choice, so clear it: a
            /// selection right after arriving in a folder, made without a click or a selecting key, is Windows' own.
            /// </summary>
            public int OnSelectionChange(IFileDialog pfd)
            {
                Hook();
                bool soonAfterArriving = Environment.TickCount64 - _arrivedAt < AutoSelectWindowMs;
                if (soonAfterArriving && !UserIsSelecting() && _hwnd != IntPtr.Zero && SelectedCount() != 0)
                    PostMessage(_hwnd, WM_DESELECT_ALL, IntPtr.Zero, IntPtr.Zero);
                return 0;
            }

            /// <summary>A mouse button, or a key that moves the selection in a list (not with Alt, as Alt+Left is Back), is down.</summary>
            static bool UserIsSelecting()
            {
                if (GetKeyState(VK_LBUTTON) < 0 || GetKeyState(VK_RBUTTON) < 0) return true;
                if (GetKeyState(VK_MENU) < 0) return false;
                for (int vk = 0x20; vk <= 0x28; vk++) if (GetKeyState(vk) < 0) return true; // Space, PgUp/PgDn, End/Home, arrows
                for (int vk = 0x30; vk <= 0x5A; vk++) if (GetKeyState(vk) < 0) return true; // typing a name to jump to it
                return false;
            }

            public int OnShareViolation(IFileDialog pfd, IShellItem psi, out int pResponse) { pResponse = 0; return 0; }
            public int OnTypeChange(IFileDialog pfd) => 0;
            public int OnOverwrite(IFileDialog pfd, IShellItem psi, out int pResponse) { pResponse = 0; return 0; }
        }

        // ---- Win32 / COM interop ----

        const uint SIGDN_FILESYSPATH = 0x80058000;
        const uint WM_COMMAND = 0x0111;
        const uint WM_DESELECT_ALL = 0x8000 + 0x4C1; // WM_APP + n, private to this dialog
        const int IDOK = 1, IDCANCEL = 2;
        const int GWLP_WNDPROC = -4;
        const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MENU = 0x12;
        const uint SVSI_DESELECTOTHERS = 0x4;
        const uint SVGIO_SELECTION = 0x1;

        [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFolderView
        {
            [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
            [PreserveSig] int SetCurrentViewMode(uint viewMode);
            [PreserveSig] int GetFolder(ref Guid riid, out IntPtr ppv);
            [PreserveSig] int Item(int iItemIndex, out IntPtr ppidl);
            [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
        }
        static readonly Guid SID_STopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");

        [DllImport("user32.dll")] static extern short GetKeyState(int vk);

        [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IComServiceProvider
        {
            [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellBrowser
        {
            [PreserveSig] int GetWindow(out IntPtr phwnd);
            [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
            [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
            [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
            [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
            [PreserveSig] int SetStatusTextSB(IntPtr pszStatusText);
            [PreserveSig] int EnableModelessSB(int fEnable);
            [PreserveSig] int TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
            [PreserveSig] int BrowseObject(IntPtr pidl, uint wFlags);
            [PreserveSig] int GetViewStateStream(uint grfMode, out IntPtr ppStrm);
            [PreserveSig] int GetControlWindow(uint id, out IntPtr phwnd);
            [PreserveSig] int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
            [PreserveSig] int QueryActiveShellView(out IShellView ppshv);
            [PreserveSig] int OnViewWindowActive(IShellView pshv);
            [PreserveSig] int SetToolbarItems(IntPtr lpButtons, uint nButtons, uint uFlags);
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellView
        {
            [PreserveSig] int GetWindow(out IntPtr phwnd);
            [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
            [PreserveSig] int TranslateAccelerator(IntPtr pmsg);
            [PreserveSig] int EnableModeless(int fEnable);
            [PreserveSig] int UIActivate(uint uState);
            [PreserveSig] int Refresh();
            [PreserveSig] int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWnd);
            [PreserveSig] int DestroyViewWindow();
            [PreserveSig] int GetCurrentInfo(IntPtr pfs);
            [PreserveSig] int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
            [PreserveSig] int SaveViewState();
            [PreserveSig] int SelectItem(IntPtr pidlItem, uint uFlags);
            [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, out IntPtr ppv);
        }

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

        [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
        static extern IntPtr CallWindowProc(IntPtr prev, IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsWindow(IntPtr hwnd);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, out IShellItem ppv);

        [Flags]
        enum FOS : uint
        {
            NOCHANGEDIR = 0x8,
            FORCEFILESYSTEM = 0x40,
            PATHMUSTEXIST = 0x800,
            FILEMUSTEXIST = 0x1000,
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct COMDLG_FILTERSPEC
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string pszName;
            [MarshalAs(UnmanagedType.LPWStr)] public string pszSpec;
        }

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialogRCW { }

        [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IOleWindow
        {
            void GetWindow(out IntPtr phwnd);
            void ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
        }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr hwndOwner);
            void SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise([MarshalAs(UnmanagedType.Interface)] IFileDialogEvents pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(FOS fos);
            void GetOptions(out FOS pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            [PreserveSig] int GetFolder(out IShellItem ppsi);
            [PreserveSig] int GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
            void AddPlace(IShellItem psi, int fdap);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr pFilter);
        }

        [ComImport, Guid("973510db-7d7f-452b-8975-74a85828d354"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialogEvents
        {
            [PreserveSig] int OnFileOk(IFileDialog pfd);
            [PreserveSig] int OnFolderChanging(IFileDialog pfd, IShellItem psiFolder);
            [PreserveSig] int OnFolderChange(IFileDialog pfd);
            [PreserveSig] int OnSelectionChange(IFileDialog pfd);
            [PreserveSig] int OnShareViolation(IFileDialog pfd, IShellItem psi, out int pResponse);
            [PreserveSig] int OnTypeChange(IFileDialog pfd);
            [PreserveSig] int OnOverwrite(IFileDialog pfd, IShellItem psi, out int pResponse);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }
    }
}
