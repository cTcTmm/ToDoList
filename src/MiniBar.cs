using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace FocusTodo
{
    /// <summary>
    /// 不用系统托盘的"常驻小球"：关掉主窗口后缩成一个圆点浮在屏幕角落，
    /// 左键点一下回到主窗口，右键出菜单，可以拖动换位置。
    /// 用途：这台机器的通知区域拒绝了 Shell_NotifyIcon（错误 5），
    /// 托盘图标挂不上，又不能把窗口藏到找不回来，就用它兜底。
    /// </summary>
    public sealed class MiniBar : Window
    {
        public event Action ShowRequested;
        public event Action ExitRequested;

        readonly Border _dot;
        bool _dragging;
        System.Windows.Point _dragStartCursor;
        double _startLeft, _startTop;

        public MiniBar(Theme th)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = 46;
            Height = 46;
            WindowStartupLocation = WindowStartupLocation.Manual;

            _dot = new Border();
            _dot.Width = 42;
            _dot.Height = 42;
            _dot.CornerRadius = new CornerRadius(21);
            _dot.Background = new LinearGradientBrush(
                new System.Windows.Media.GradientStopCollection
                {
                    new System.Windows.Media.GradientStop(Color.FromRgb(0x5B, 0x8C, 0xFF), 0),
                    new System.Windows.Media.GradientStop(Color.FromRgb(0x7C, 0x6C, 0xFF), 1)
                }, 45);
            _dot.HorizontalAlignment = HorizontalAlignment.Center;
            _dot.VerticalAlignment = VerticalAlignment.Center;
            _dot.Cursor = Cursors.Hand;
            _dot.ToolTip = "待办清单（点一下打开，右键有菜单，可拖动）";

            DropShadowEffect shadow = new DropShadowEffect();
            shadow.BlurRadius = 16;
            shadow.ShadowDepth = 3;
            shadow.Opacity = 0.45;
            shadow.Color = Colors.Black;
            _dot.Effect = shadow;

            TextBlock glyph = new TextBlock();
            glyph.Text = "\uE73A";                 // 清单图标
            glyph.FontFamily = new FontFamily("Segoe MDL2 Assets");
            glyph.FontSize = 17;
            glyph.Foreground = Brushes.White;
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            _dot.Child = glyph;

            _dot.MouseLeftButtonDown += OnDotDown;
            _dot.MouseMove += OnDotMove;
            _dot.MouseLeftButtonUp += OnDotUp;
            _dot.MouseRightButtonUp += delegate { ShowMenu(); };

            Content = _dot;
        }

        void OnDotDown(object sender, MouseButtonEventArgs e)
        {
            _dragging = false;
            _dragStartCursor = CursorPos.ScreenDip(this);
            _startLeft = Left;
            _startTop = Top;
            _dot.CaptureMouse();
        }

        void OnDotMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;

            System.Windows.Point cur = CursorPos.ScreenDip(this);
            double dx = cur.X - _dragStartCursor.X;
            double dy = cur.Y - _dragStartCursor.Y;
            if (!_dragging)
            {
                if (Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
                _dragging = true;
            }

            Left = _startLeft + dx;
            Top = _startTop + dy;
        }

        void OnDotUp(object sender, MouseButtonEventArgs e)
        {
            if (_dot.IsMouseCaptured) _dot.ReleaseMouseCapture();
            if (!_dragging && ShowRequested != null) ShowRequested();
            _dragging = false;
        }

        void ShowMenu()
        {
            ContextMenu menu = new ContextMenu();
            menu.FontFamily = Theme.FontMain;

            MenuItem show = new MenuItem();
            show.Header = "打开待办清单";
            show.Click += delegate { if (ShowRequested != null) ShowRequested(); };
            menu.Items.Add(show);

            menu.Items.Add(new Separator());

            MenuItem exit = new MenuItem();
            exit.Header = "退出";
            exit.Click += delegate { if (ExitRequested != null) ExitRequested(); };
            menu.Items.Add(exit);

            menu.PlacementTarget = _dot;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        /// <summary>放到主窗口所在屏幕的右下角（不挡任务栏）。</summary>
        public void PlaceNear(Rect workArea)
        {
            Left = workArea.Right - Width - 24;
            Top = workArea.Bottom - Height - 24;
        }
    }
}
