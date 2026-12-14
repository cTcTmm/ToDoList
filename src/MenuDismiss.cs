using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FocusTodo
{
    /// <summary>
    /// 让托盘右键菜单在"点到菜单外面"时关闭。
    ///
    /// 为什么需要它：程序以管理员权限运行。菜单弹出后如果用户去点桌面上普通权限的窗口，
    /// 那些鼠标消息不会回流到我们这个高权限进程（UIPI 拦截），WPF 的 ContextMenu
    /// 收不到失活/捕获丢失的通知，就一直挂在那儿不消失。
    ///
    /// 用低级鼠标钩子（WH_MOUSE_LL）就能看到整个桌面的点击——钩子回调跑在本进程线程里，
    /// 不依赖目标窗口的权限——判断落点是否在菜单矩形外，是就主动关闭。
    /// </summary>
    public sealed class MenuDismiss : IDisposable
    {
        const int WH_MOUSE_LL = 14;
        const int WM_LBUTTONDOWN = 0x0201;
        const int WM_RBUTTONDOWN = 0x0204;
        const int WM_MBUTTONDOWN = 0x0207;

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public int mouseData;
            public int flags;
            public int time;
            public IntPtr dwExtraInfo;
        }

        delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandle(string lpModuleName);

        // 钩子委托必须被字段持有，否则会被 GC 回收导致回调崩溃
        static HookProc _proc;
        static IntPtr _hook = IntPtr.Zero;
        static MenuDismiss _current;

        ContextMenu _menu;
        Rect _menuRect;

        /// <summary>钩子是否真的装上了（自测用）。</summary>
        public bool Installed { get { return _hook != IntPtr.Zero; } }

        /// <summary>装钩子，菜单关闭时自动卸载。</summary>
        public static MenuDismiss Attach(ContextMenu menu)
        {
            Detach();                     // 先清掉上一份，避免钩子叠加
            if (menu == null) return null;

            MenuDismiss d = new MenuDismiss();
            d._menu = menu;

            // 菜单实际显示出来之后才有正确的屏幕矩形，所以等 Opened
            menu.Opened += delegate { d.CaptureRect(); d.Install(); };
            menu.Closed += delegate { Detach(); };
            return d;
        }

        void CaptureRect()
        {
            try
            {
                if (_menu == null || !_menu.IsVisible) return;
                Point origin = _menu.PointToScreen(new Point(0, 0));
                _menuRect = new Rect(origin.X, origin.Y, _menu.ActualWidth, _menu.ActualHeight);
            }
            catch
            {
                _menuRect = Rect.Empty;
            }
        }

        void Install()
        {
            if (_hook != IntPtr.Zero) return;
            _current = this;
            _proc = HookCallback;
            try
            {
                _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
            }
            catch
            {
                _hook = IntPtr.Zero;
            }
        }

        static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && _current != null)
                {
                    int msg = (int)wParam.ToInt64();
                    if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN)
                    {
                        MSLLHOOKSTRUCT info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                            lParam, typeof(MSLLHOOKSTRUCT));

                        if (ShouldDismiss(_current._menuRect, info.pt.X, info.pt.Y))
                        {
                            _current.CloseMenu();
                        }
                    }
                }
            }
            catch { }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        /// <summary>
        /// 这一点是否落在菜单外面（落外面就该关）。
        /// 矩形为空时（还没量到）不关，避免菜单刚弹出就被自己关掉。
        /// </summary>
        public static bool ShouldDismiss(Rect menuRect, double x, double y)
        {
            if (menuRect.IsEmpty || menuRect.Width <= 0 || menuRect.Height <= 0) return false;
            return !menuRect.Contains(x, y);
        }

        void CloseMenu()
        {
            try
            {
                if (_menu != null) _menu.IsOpen = false;
            }
            catch { }
            Detach();
        }

        public static void Detach()
        {
            if (_hook != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_hook); } catch { }
                _hook = IntPtr.Zero;
            }
            _current = null;
        }

        public void Dispose()
        {
            Detach();
        }
    }
}
