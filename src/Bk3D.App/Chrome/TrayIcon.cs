// Notification-area icon: a left click shows the main window; the right-click
// menu offers showing the window, checking for updates and exiting.

using System.ComponentModel;
using System.Runtime.InteropServices;
using Bk3D.App.ThreeD;
using Bk3D.Editor;

namespace Bk3D.App.Chrome;

internal sealed class TrayIcon : IDisposable
{
    private const int WM_APP = 0x8000;
    private const int CallbackMessage = WM_APP + 0x51;
    private const int NIM_ADD = 0x0;
    private const int NIM_MODIFY = 0x1;
    private const int NIM_DELETE = 0x2;
    private const int NIF_MESSAGE = 0x1;
    private const int NIF_ICON = 0x2;
    private const int NIF_TIP = 0x4;
    private const int NIF_INFO = 0x10;
    private const int NIIF_INFO = 0x1;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int GWLP_USERDATA = -21;
    private const string TrayWindowClass = "Bk3DTrayMessageWindow";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public int style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string? lpszClassName;
        public IntPtr hIconSm;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "RegisterClassExW")]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateWindowExW")]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW", SetLastError = true)]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

    // A hidden top-level message sink: no WS_VISIBLE and WS_EX_NOACTIVATE from birth.
    private sealed class TrayWindow : IDisposable
    {
        private static readonly WndProcDelegate WindowProcCallback = WindowProc;
        private static readonly object ClassLock = new();
        private static bool _classRegistered;
        private static readonly int TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        private GCHandle _self;

        public Action? LeftClick;
        public Action? RightClick;
        public Action? TaskbarCreated;
        public IntPtr Handle { get; private set; }

        public TrayWindow()
        {
            EnsureClassRegistered();
            Handle = CreateWindowEx(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, TrayWindowClass, "Bk3D", WS_POPUP,
                0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (Handle == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create the tray message window.");
            _self = GCHandle.Alloc(this);
            SetWindowLongPtr(Handle, GWLP_USERDATA, GCHandle.ToIntPtr(_self));
        }

        private static void EnsureClassRegistered()
        {
            if (_classRegistered) return;
            lock (ClassLock)
            {
                if (_classRegistered) return;
                var wc = new WNDCLASSEX
                {
                    cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WindowProcCallback),
                    hInstance = GetModuleHandleW(null),
                    lpszClassName = TrayWindowClass,
                };
                if (RegisterClassEx(ref wc) == 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    const int ErrorClassAlreadyExists = 1410;
                    if (error != ErrorClassAlreadyExists)
                        throw new Win32Exception(error, "Could not register the tray message window class.");
                }
                _classRegistered = true;
            }
        }

        private static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            var user = GetWindowLongPtr(hwnd, GWLP_USERDATA);
            if (user != IntPtr.Zero && GCHandle.FromIntPtr(user).Target is TrayWindow window)
                return window.Dispatch(hwnd, msg, wParam, lParam);
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private IntPtr Dispatch(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == CallbackMessage)
            {
                var ev = (int)((long)lParam & 0xFFFF);
                if (ev == WM_LBUTTONUP || ev == WM_LBUTTONDBLCLK)
                    LeftClick?.Invoke();
                else if (ev == WM_RBUTTONUP || ev == WM_CONTEXTMENU)
                    RightClick?.Invoke();
                return IntPtr.Zero;
            }
            if (TaskbarCreatedMessage != 0 && (uint)msg == (uint)TaskbarCreatedMessage)
            {
                TaskbarCreated?.Invoke();
                return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                DestroyWindow(Handle);
                Handle = IntPtr.Zero;
            }
            if (_self.IsAllocated) _self.Free();
        }
    }

    private static readonly Color BrandPurple = AppIcon.TrayDarkPurple;
    private static readonly Color BrandLavender = AppIcon.TrayLightPurple;

    private readonly TrayWindow _window;
    private readonly Action _onShow, _onCheckUpdates, _onSettings, _onExit;
    private IntPtr _hIcon;
    private bool _iconAdded;

    public TrayIcon(Action onShow, Action onCheckUpdates, Action onSettings, Action onExit)
    {
        _onShow = onShow;
        _onCheckUpdates = onCheckUpdates;
        _onSettings = onSettings;
        _onExit = onExit;
        _window = new TrayWindow { LeftClick = _onShow, RightClick = ShowMenu, TaskbarCreated = () => AddIcon() };
        _hIcon = AppIcon.TraySmall?.Handle ?? AppIcon.Small?.Handle ?? IntPtr.Zero;
        AddIcon();
    }

    private bool AddIcon()
    {
        var data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _hIcon;
        data.szTip = "Bk3D";
        _iconAdded = Shell_NotifyIcon(NIM_ADD, ref data);
        if (!_iconAdded)
            AppLog.Warn($"Tray icon could not be added (Win32 error {Marshal.GetLastPInvokeError()}).");
        return _iconAdded;
    }

    private NOTIFYICONDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private void ShowMenu()
    {
        var items = new List<MenuItem>
        {
            new() { Label = Loc.T("Show main window"), Icon = MenuIcon.FromName("app-window"), Accent = BrandPurple, Action = _onShow },
            new() { Label = Loc.T("Check for updates..."), Icon = MenuIcon.FromName("info"), Accent = BrandLavender, Action = _onCheckUpdates },
            new() { Separator = true },
            new() { Label = Loc.T("Exit"), Icon = MenuIcon.FromName("signOut"), Danger = true, Action = _onExit },
        };
        var pt = Cursor.Position;
        if (pt.X < -10000 || pt.Y < -10000)
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            pt = new Point(wa.Right - 16, wa.Bottom - 16);
        }
        MenuPopup.ShowMenu(null, items, new Rectangle(pt.X, pt.Y, 0, 0), theme: ThreeDTheme.Ui(),
            layout: MenuLayout.Tray, onSettings: _onSettings);
    }

    /// <summary>Refreshes the menu labels for the current UI language (the menu is built on demand).</summary>
    public void ApplyLanguage()
    {
    }

    public void ShowHint() =>
        ShowBalloon(Loc.T("Bk3D is still running in the notification area. Right-click the tray icon to exit."));

    private void ShowBalloon(string text)
    {
        var data = NewData();
        data.uFlags = NIF_INFO;
        data.szInfoTitle = "Bk3D";
        data.szInfo = text.Length >= 250 ? text[..250] : text;
        data.dwInfoFlags = NIIF_INFO;
        data.uVersion = 0;
        if (!Shell_NotifyIcon(NIM_MODIFY, ref data))
        {
            // The icon may be gone after an Explorer restart: re-add it, then show the balloon.
            AddIcon();
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }
    }

    public void Dispose()
    {
        var data = NewData();
        if (_iconAdded && !Shell_NotifyIcon(NIM_DELETE, ref data))
            AppLog.Warn($"Tray icon could not be removed (Win32 error {Marshal.GetLastPInvokeError()}).");
        _iconAdded = false;
        try
        {
            _window.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Tray message window could not be destroyed.", ex);
        }
        _hIcon = IntPtr.Zero;
    }
}
