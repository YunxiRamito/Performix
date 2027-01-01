// WinUI 3 tray icon service — keeps the same public surface as the WPF
// TrayIconManager (WndProc / Dispose) so MainWindow.xaml.cs compiles.
// Uses native Shell_NotifyIcon + window subclassing to receive callbacks.

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Predex.WinUI.Services;
using PreySense.Core.Hardware;

namespace PreySense.Frontend.Services
{
    public sealed class TrayIconManager : IDisposable
    {
        private const int WM_USER = 0x0400;
        public const int WM_TRAY_CALLBACK = WM_USER + 2048;

        private const int NIM_ADD = 0x00000000;
        private const int NIM_MODIFY = 0x00000001;
        private const int NIM_DELETE = 0x00000002;
        private const int NIM_SETFOCUS = 0x00000003;
        private const int NIM_SETVERSION = 0x00000004;

        private const int NIF_MESSAGE = 0x00000001;
        private const int NIF_ICON = 0x00000002;
        private const int NIF_TIP = 0x00000004;
        private const int NOTIFYICON_VERSION_4 = 4;

        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_LBUTTONDBLCLK = 0x0203;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_CONTEXTMENU = 0x007B;
        private const int NIN_KEYSELECT = WM_USER + 1;

        private const uint TPM_RETURNCMD = 0x0100;
        private const uint TPM_RIGHTBUTTON = 0x0002;
        private const uint TPM_BOTTOMALIGN = 0x0020;
        private const uint TPM_VERTICAL = 0x0040;
        private const uint MF_STRING = 0x00000000;
        private const uint MF_SEPARATOR = 0x00000800;
        private const uint MIIM_BITMAP = 0x00000080;
        private const uint DIB_RGB_COLORS = 0;
        private const uint DI_NORMAL = 0x0003;

        private const uint CMD_OPEN = 2001;
        private const uint CMD_QUIT = 2002;
        private const uint CMD_SETTINGS = 2003;
        private const uint CMD_FANS = 2004;
        private const uint CMD_TUNING = 2005;
        private const uint CMD_POWER = 2006;

        private const int IMAGE_ICON = 1;
        private const uint LR_LOADFROMFILE = 0x00000010;
        private const int IDI_APPLICATION = 32512;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID;
            public int uFlags;
            public int uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public int dwState;
            public int dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public int uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public int dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int left; public int top; public int right; public int bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TPMPARAMS { public uint cbSize; public RECT rcExclude; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NOTIFYICONIDENTIFIER
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID;
            public Guid guidItem;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MENUITEMINFO
        {
            public uint cbSize;
            public uint fMask;
            public uint fType;
            public uint fState;
            public uint wID;
            public IntPtr hSubMenu;
            public IntPtr hbmpChecked;
            public IntPtr hbmpUnchecked;
            public UIntPtr dwItemData;
            public IntPtr dwTypeData;
            public uint cch;
            public IntPtr hbmpItem;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIcon(int dwMessage, ref NOTIFYICONDATA lpData);
        [DllImport("shell32.dll")]
        private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER id, out RECT rect);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadImage(IntPtr hinst, string lpszName, uint uType, int cx, int cy, uint fuLoad);
        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern uint ExtractIconEx(string szFileName, int nIconIndex, out IntPtr phLarge, out IntPtr phSmall, uint nIcons);
        [DllImport("user32.dll")] private static extern IntPtr LoadIcon(IntPtr hInst, IntPtr lpName);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint item, bool byPosition);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, uint uID, string text);
        [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hWnd, ref TPMPARAMS parameters);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RECT rect);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int capacity);
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hMenu);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lp);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("uxtheme.dll", EntryPoint = "#135")] private static extern int SetPreferredAppMode(int mode);
        [DllImport("uxtheme.dll", EntryPoint = "#136")] private static extern void FlushMenuThemes();

        // Let comctl32 maintain the subclass chain. Restoring a saved GWLP_WNDPROC can
        // overwrite a newer WinUI subclass and leave it holding a freed delegate.
        private const uint WM_NCDESTROY = 0x0082;
        private const uint TraySubclassId = 1001;
        private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, nuint id, nuint data);
        [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, nuint id, nuint data);
        [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, nuint id);
        [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private readonly IntPtr _hWnd;
        private readonly Action _onOpen;
        private readonly Action _onQuit;
        private readonly Action _onLeftClick;
        internal event Action<string>? PageRequested;
        internal event Action? DisplayMetricsChanged;
        private readonly uint _taskbarCreatedMsg;
        private NOTIFYICONDATA _nid;
        private IntPtr _hIcon = IntPtr.Zero;
        private bool _ownsIcon;
        private readonly SubclassProc _subclass;
        private GCHandle _callbackRoot;
        private bool _isCreated;
        private bool _disposed;

        public TrayIconManager(IntPtr hWnd, Action onOpen, Action onQuit, Action? onLeftClick = null)
        {
            _hWnd = hWnd;
            _onOpen = onOpen;
            _onQuit = onQuit;
            _onLeftClick = onLeftClick ?? onOpen;
            _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
            ApplyMenuTheme(ThemeManager.IsLightTheme);
            _subclass = OnWindowMessage;
            _callbackRoot = GCHandle.Alloc(_subclass);
            try
            {
                if (!SetWindowSubclass(_hWnd, _subclass, TraySubclassId, 0))
                    throw new InvalidOperationException("Unable to subclass the tray HWND.");
            }
            catch
            {
                _callbackRoot.Free();
                throw;
            }
            try { InitTrayIcon(); }
            catch { Dispose(); throw; }
        }

        private IntPtr OnWindowMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, nuint id, nuint data)
        {
            try
            {
                if (msg == WM_NCDESTROY) Dispose();
                else if (WndProcImpl(hWnd, msg, wParam, lParam)) return IntPtr.Zero;
            }
            catch (Exception ex)
            {
                // Managed handlers must never unwind through a native callback.
                ShellLog.Write("tray", $"message 0x{msg:X} failed: {ex.GetType().Name}");
            }
            return DefSubclassProc(hWnd, msg, wParam, lParam);
        }

        private bool WndProcImpl(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (!_disposed)
            {
                if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
                {
                    AddTrayIcon();
                    return true;
                }
                if (msg == WM_TRAY_CALLBACK)
                {
                    uint evt = (uint)(lParam.ToInt64() & 0xFFFF);
                    // Left click toggles: the panel has no close button any more, so
                    // clicking the tray icon again must hide it.
                    if (evt == WM_LBUTTONUP || evt == WM_LBUTTONDBLCLK)
                        { _onLeftClick(); return true; }
                    if (evt == NIN_KEYSELECT)
                        { _onOpen(); return true; }
                    if (evt == WM_RBUTTONUP || evt == WM_CONTEXTMENU)
                        { ShowContextMenu(evt == WM_CONTEXTMENU); return true; }
                }

                // Keep the default DPI handler in the chain. The shell posts the
                // actual reflow so Windows can apply its suggested rectangle first.
                const uint WmDisplayChange = 0x007E, WmDpiChanged = 0x02E0, WmSettingChange = 0x001A;
                const int SpiSetWorkArea = 0x002F;
                if (msg is WmDisplayChange or WmDpiChanged ||
                    (msg == WmSettingChange && wParam == SpiSetWorkArea))
                    DisplayMetricsChanged?.Invoke();

                // HID hot-plug. HidDeviceArrivalWatcher registered the HID interface GUID on this
                // same HWND, so the arrival/removal is posted here — and this hook is the only
                // window procedure the WinUI app has. Fan it out to HidArrivalHub, which the
                // lighting page and the power-on lighting apply already subscribe to. The
                // message is deliberately NOT claimed: it falls through to the previous window
                // procedure so nothing else loses it, and the tray branches above are untouched.
                if (msg == DeviceChangeRouter.WmDeviceChange)
                {
                    if (DeviceChangeRouter.IsHidBroadcast(msg, wParam, lParam))
                    {
                        ShellLog.Write("hid", "WM_DEVICECHANGE: HID interface arrived/removed → HidArrivalHub.NotifyArrived()");
                        HidArrivalHub.NotifyArrived();
                    }
                }
            }
            return false;
        }

        /// <summary>True when Shell_NotifyIcon(NIM_ADD) succeeded (used by the S1 trace log).</summary>
        internal bool IsCreated => _isCreated;

        // Legacy hook entry point — not used for WinUI 3 (subclassing is used instead).
        public IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            => IntPtr.Zero;

        private void InitTrayIcon()
        {
            _hIcon = LoadAppIcon(out _ownsIcon);
            _nid = new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hWnd, uID = 1001,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_TRAY_CALLBACK,
                hIcon = _hIcon, szTip = "Performix"
            };
            AddTrayIcon();
        }

        private void AddTrayIcon()
        {
            _isCreated = Shell_NotifyIcon(NIM_ADD, ref _nid);
            if (_isCreated) { _nid.uTimeoutOrVersion = NOTIFYICON_VERSION_4; Shell_NotifyIcon(NIM_SETVERSION, ref _nid); }
        }

        private static IntPtr LoadAppIcon(out bool ownsIcon)
        {
            ownsIcon = true;
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Assets", "appicon.ico");
                if (File.Exists(path))
                {
                    var icon = LoadImage(IntPtr.Zero, path, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
                    if (icon != IntPtr.Zero) return icon;
                }
            }
            catch { /* Fall back to the icon embedded in the executable. */ }
            try
            {
                if (Environment.ProcessPath is { Length: > 0 } exe)
                {
                    ExtractIconEx(exe, 0, out IntPtr large, out IntPtr small, 1);
                    if (large != IntPtr.Zero && large != small) DestroyIcon(large);
                    if (small != IntPtr.Zero) return small;
                }
            }
            catch { }
            ownsIcon = false; // LoadIcon returns a shared system icon.
            return LoadIcon(IntPtr.Zero, (IntPtr)IDI_APPLICATION);
        }

        internal static void ApplyMenuTheme(bool isLight)
        {
            try { SetPreferredAppMode(isLight ? 3 : 2); FlushMenuThemes(); }
            catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
        }

        private POINT MenuAnchor(bool fromContextMenu, out TPMPARAMS placement)
        {
            GetCursorPos(out POINT pt);

            // WM_CONTEXTMENU can come from Shift+F10 with the cursor on another screen.
            var icon = new NOTIFYICONIDENTIFIER
            {
                cbSize = Marshal.SizeOf<NOTIFYICONIDENTIFIER>(), hWnd = _hWnd, uID = _nid.uID
            };
            if (Shell_NotifyIconGetRect(ref icon, out var rect) != 0 ||
                rect.right <= rect.left || rect.bottom <= rect.top)
                rect = new RECT { left = pt.x, top = pt.y, right = pt.x + 1, bottom = pt.y + 1 };
            else if (fromContextMenu &&
                (pt.x < rect.left || pt.x >= rect.right || pt.y < rect.top || pt.y >= rect.bottom))
                pt = new POINT { x = rect.left + (rect.right - rect.left) / 2, y = rect.top + (rect.bottom - rect.top) / 2 };

            // Explorer's overflow flyout can remain above our menu while the
            // main window is hidden. Exclude the whole flyout before taking focus.
            var host = GetAncestor(WindowFromPoint(pt), 2 /* GA_ROOT */);
            var name = new System.Text.StringBuilder(128);
            if (host != IntPtr.Zero && GetClassName(host, name, name.Capacity) > 0 &&
                name.ToString() is "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow" &&
                GetWindowRect(host, out var flyout) && pt.x >= flyout.left && pt.x < flyout.right &&
                pt.y >= flyout.top && pt.y < flyout.bottom)
                rect = flyout;
            placement = new TPMPARAMS { cbSize = (uint)Marshal.SizeOf<TPMPARAMS>(), rcExclude = rect };
            pt.y = rect.top;
            return pt;
        }

        private static string MenuLabel(string key, char accessKey)
        {
            string label = LocalizationService.Translate(key).Replace("&", "&&");
            return label.StartsWith(accessKey) ? "&" + label : $"{label} (&{accessKey})";
        }

        private void ShowContextMenu(bool fromContextMenu)
        {
            ApplyMenuTheme(ThemeManager.IsLightTheme);
            POINT pt = MenuAnchor(fromContextMenu, out var placement);
            SetForegroundWindow(_hWnd);
            IntPtr hMenu = CreatePopupMenu();
            if (hMenu == IntPtr.Zero) return;
            uint cmd;
            try
            {
                AppendMenu(hMenu, MF_STRING, CMD_OPEN, "&Performix");
                SetMenuDefaultItem(hMenu, CMD_OPEN, false);
                AppendMenu(hMenu, MF_SEPARATOR, 0, string.Empty);
                AppendMenu(hMenu, MF_STRING, CMD_SETTINGS, MenuLabel("Settings", 'S'));
                AppendMenu(hMenu, MF_STRING, CMD_POWER, MenuLabel("Power and battery", 'B'));
                AppendMenu(hMenu, MF_STRING, CMD_FANS, MenuLabel("Fans", 'F'));
                AppendMenu(hMenu, MF_STRING, CMD_TUNING, MenuLabel("Tuning", 'T'));
                AppendMenu(hMenu, MF_SEPARATOR, 0, string.Empty);
                AppendMenu(hMenu, MF_STRING, CMD_QUIT, MenuLabel("Quit", 'Q'));
                cmd = TrackPopupMenuEx(hMenu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | TPM_VERTICAL,
                    pt.x, pt.y, _hWnd, ref placement);
            }
            finally
            {
                DestroyMenu(hMenu);
                PostMessage(_hWnd, 0, IntPtr.Zero, IntPtr.Zero);
            }
            if (_disposed) return;
            switch (cmd)
            {
                case CMD_OPEN: _onOpen(); break;
                case CMD_SETTINGS: PageRequested?.Invoke("Settings"); break;
                case CMD_POWER: PageRequested?.Invoke("Power"); break;
                case CMD_FANS: PageRequested?.Invoke("Fans"); break;
                case CMD_TUNING: PageRequested?.Invoke("Tuning"); break;
                case CMD_QUIT: _onQuit(); break;
                case 0: Shell_NotifyIcon(NIM_SETFOCUS, ref _nid); break;
            }
        }

        public void Dispose()
        {
            // On failure keep the delegate rooted until WM_NCDESTROY can retry.
            if (_callbackRoot.IsAllocated && RemoveWindowSubclass(_hWnd, _subclass, TraySubclassId))
                _callbackRoot.Free();
            if (_disposed) return;
            _disposed = true;
            if (_isCreated) { Shell_NotifyIcon(NIM_DELETE, ref _nid); _isCreated = false; }
            if (_ownsIcon && _hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }
}
