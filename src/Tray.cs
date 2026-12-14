using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace FocusTodo
{
    /// <summary>
    /// 托盘图标：直接调 Shell_NotifyIcon，而不是 WinForms 的 NotifyIcon。
    /// 原因：NotifyIcon 会把"注册失败"静默吞掉，界面完全看不出来；
    /// 这里能拿到返回值，失败时可以说清原因（比如权限受限）。
    /// </summary>
    public sealed class Tray : IDisposable
    {
        const int NIM_ADD = 0x00;
        const int NIM_MODIFY = 0x01;
        const int NIM_DELETE = 0x02;
        const int NIM_SETVERSION = 0x04;

        const int NIF_MESSAGE = 0x01;
        const int NIF_ICON = 0x02;
        const int NIF_TIP = 0x04;
        const int NIF_SHOWTIP = 0x80;

        const int NOTIFYICON_VERSION_4 = 4;

        const int WM_TRAY = 0x8000 + 0x101;     // WM_APP + 257
        const int NIN_SELECT = 0x0400 + 0;      // WM_USER
        const int WM_CONTEXTMENU = 0x007B;
        const int WM_LBUTTONUP = 0x0202;
        const int WM_RBUTTONUP = 0x0205;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct NOTIFYICONDATA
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

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyIcon(IntPtr handle);

        readonly int _id = 0x2701;
        HwndSource _source;
        NOTIFYICONDATA _data;
        IntPtr _hicon = IntPtr.Zero;
        bool _added;
        string _tip = "待办清单";

        public event Action ShowRequested;
        public event Action ToggleRequested;
        public event Action ExitRequested;
        public event Action ToggleTopmostRequested;

        /// <summary>主窗口当前是否可见（右键菜单用它决定显示"隐藏窗口"还是"显示窗口"）。</summary>
        public Func<bool> IsMainVisible;

        /// <summary>图标是否真的注册到托盘了。</summary>
        public bool Available { get { return _added; } }

        /// <summary>失败时的 Win32 错误码（0 表示没失败）。</summary>
        public int LastError { get; private set; }

        /// <summary>失败原因的中文说明，可直接展示给用户。</summary>
        public string FailureText
        {
            get
            {
                if (_added) return null;
                if (LastError == 5)
                    return "系统拒绝了托盘图标注册（错误码 5：访问被拒绝）";
                if (LastError != 0)
                    return "托盘图标注册失败（错误码 " + LastError.ToString() + "）";
                return "托盘图标不可用";
            }
        }

        /// <summary>当前图标（自测用）。</summary>
        public Icon CurrentIcon { get; private set; }

        public void Show(string tip, bool topmost)
        {
            _tip = tip;
            EnsureHost();

            _hicon = BuildHicon();
            _data = new NOTIFYICONDATA();
            _data.cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATA));
            _data.hWnd = _source.Handle;
            _data.uID = _id;
            _data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
            _data.uCallbackMessage = WM_TRAY;
            _data.hIcon = _hicon;
            _data.szTip = tip;

            _added = Shell_NotifyIcon(NIM_ADD, ref _data);
            LastError = _added ? 0 : Marshal.GetLastWin32Error();

            if (_added)
            {
                NOTIFYICONDATA v = _data;
                v.uVersion = NOTIFYICON_VERSION_4;
                Shell_NotifyIcon(NIM_SETVERSION, ref v);
            }

            UpdateMenu(topmost);
        }

        /// <summary>Explorer 重启后重新挂上。</summary>
        public void ReShow()
        {
            if (_source == null) return;
            if (_added) Shell_NotifyIcon(NIM_DELETE, ref _data);
            _added = Shell_NotifyIcon(NIM_ADD, ref _data);
            LastError = _added ? 0 : Marshal.GetLastWin32Error();
            if (_added)
            {
                NOTIFYICONDATA v = _data;
                v.uVersion = NOTIFYICON_VERSION_4;
                Shell_NotifyIcon(NIM_SETVERSION, ref v);
            }
        }

        void EnsureHost()
        {
            if (_source != null) return;

            // 用"不显示的顶层窗口"而不是 message-only：顶层窗口才能收到
            // TaskbarCreated 这类广播消息（Explorer 重启后要重新挂图标）。
            HwndSourceParameters p = new HwndSourceParameters("FocusTodoTrayHost");
            p.Width = 1;
            p.Height = 1;
            p.WindowStyle = unchecked((int)0x80000000);      // WS_POPUP
            p.ExtendedWindowStyle = 0x00000080 | 0x08000000; // WS_EX_TOOLWINDOW（不进 Alt+Tab）
            _source = new HwndSource(p);
            _source.AddHook(WndProc);
        }

        DateTime _lastClickAt = DateTime.MinValue;

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_TRAY) return IntPtr.Zero;

            // NOTIFYICON_VERSION_4：lParam 低 16 位是事件
            int evt = (int)(lParam.ToInt64() & 0xFFFF);
            switch (evt)
            {
                case WM_LBUTTONUP:
                case NIN_SELECT:
                    // 一次点击可能同时来两条（NIN_SELECT + WM_LBUTTONUP），
                    // 去重，避免"显示→又立刻隐藏"看起来像没反应
                    if ((DateTime.Now - _lastClickAt).TotalMilliseconds < 300) break;
                    _lastClickAt = DateTime.Now;
                    Raise(ShowRequested);
                    handled = true;
                    break;
                case WM_RBUTTONUP:
                case WM_CONTEXTMENU:
                    ShowMenu();
                    handled = true;
                    break;
            }
            return IntPtr.Zero;
        }

        void ShowMenu()
        {
            ContextMenu menu = BuildMenu();
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            // 点菜单外面（包括桌面、别的程序）就关掉。管理员权限下 WPF 收不到那些点击，
            // 所以靠 MenuDismiss 的低级鼠标钩子来判断。
            MenuDismiss.Attach(menu);
            menu.IsOpen = true;
        }

        ContextMenu _menu;
        bool _topmost;

        void UpdateMenu(bool topmost)
        {
            _topmost = topmost;
            if (_menu != null && _menu.IsOpen) _menu.IsOpen = false;
        }

        /// <summary>置顶状态变了，菜单文案跟着变（下次右键时生效）。</summary>
        public void RefreshMenu(bool topmost)
        {
            UpdateMenu(topmost);
        }

        ContextMenu BuildMenu()
        {
            if (_menu != null) _menu = null;
            ContextMenu menu = new ContextMenu();
            menu.FontFamily = Theme.FontMain;

            // 左键固定是"显示"，所以菜单里这一项就负责另一半：隐藏。
            // 窗口已经藏起来时给"显示窗口"，避免出现"隐藏窗口"却本来就看不见的矛盾文案。
            bool visible = IsMainVisible == null || IsMainVisible();
            MenuItem show = new MenuItem();
            show.Header = ShowHideLabel(visible);
            show.Click += delegate { Raise(ToggleRequested); };
            menu.Items.Add(show);

            MenuItem pin = new MenuItem();
            pin.Header = _topmost ? "取消置顶" : "置顶到最上层";
            pin.Click += delegate { Raise(ToggleTopmostRequested); };
            menu.Items.Add(pin);

            menu.Items.Add(new Separator());

            MenuItem exit = new MenuItem();
            exit.Header = "退出";
            exit.Click += delegate { Raise(ExitRequested); };
            menu.Items.Add(exit);

            _menu = menu;
            return menu;
        }

        /// <summary>右键菜单里那一项的文案：看得见就说"隐藏"，看不见就说"显示"。</summary>
        public static string ShowHideLabel(bool windowVisible)
        {
            return windowVisible ? "隐藏窗口" : "显示窗口";
        }

        void Raise(Action a)
        {
            if (a != null) a();
        }

        IntPtr BuildHicon()
        {
            try
            {
                Bitmap bmp = new Bitmap(32, 32);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);

                    RectangleF rect = new RectangleF(2, 2, 28, 28);
                    using (GraphicsPath path = RoundedRect(rect, 8))
                    using (LinearGradientBrush brush = new LinearGradientBrush(
                        new PointF(2, 2), new PointF(30, 30),
                        Color.FromArgb(255, 0x5B, 0x8C, 0xFF),
                        Color.FromArgb(255, 0x7C, 0x6C, 0xFF)))
                    {
                        g.FillPath(brush, path);
                    }

                    using (Pen pen = new Pen(Color.White, 3.2f))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        pen.LineJoin = LineJoin.Round;
                        g.DrawLines(pen, new PointF[]
                        {
                            new PointF(9.5f, 16.5f),
                            new PointF(14, 21f),
                            new PointF(22.5f, 11.5f)
                        });
                    }
                }

                CurrentIcon = Icon.FromHandle(bmp.GetHicon());   // 句柄随图标一起活着
                bmp.Dispose();
                return CurrentIcon.Handle;
            }
            catch
            {
                CurrentIcon = SystemIcons.Application;
                return CurrentIcon.Handle;
            }
        }

        static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public void Dispose()
        {
            try
            {
                if (_added) Shell_NotifyIcon(NIM_DELETE, ref _data);
            }
            catch { }
            _added = false;

            if (_source != null)
            {
                _source.Dispose();
                _source = null;
            }
            if (_hicon != IntPtr.Zero)
            {
                DestroyIcon(_hicon);
                _hicon = IntPtr.Zero;
            }
            CurrentIcon = null;
        }
    }
}
