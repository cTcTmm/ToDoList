using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FocusTodo
{
    /// <summary>主窗口：无边框圆角、可拖动、可调高度、置顶、跟随系统配色。</summary>
    public sealed class MainWindow : Window, IUiHost
    {
        const double Gap = 14;          // 窗口边缘留白，给投影用
        const double MinH = 560;
        const double MaxH = 1200;

        readonly Store _store;
        readonly AppState _state = new AppState();
        readonly Border _holder = new Border();
        readonly GlobalHotkey _hotkey = new GlobalHotkey();
        readonly Tray _tray = new Tray();
        MiniBar _miniBar;
        bool _exiting;
        Border _root;
        TextBox _input;
        FrameworkElement _inputEditor;
        bool _selectAll;
        Border _toast;
        TextBlock _toastText;
        Action _toastAction;
        DispatcherTimer _toastTimer;
        DispatcherTimer _saveTimer;
        DispatcherTimer _confirmTimer;
        DispatcherTimer _trayRetryTimer;
        int _trayRetries;
        string _autostartProblem;

        double _resizeStartH;
        double _resizeStartY;
        string _reportedSaveError;
        const int MinimizeAnimationMs = 260;
        const double MinimizeEndScale = 0.16;
        const double MinimizeButtonFill = 0.82;
        const double MinimizeMinScale = 0.02;
        const int MinimizeShadowFadeMs = 90;
        const int RestoreAnimationMs = 300;
        // 缩到最小时多留几帧，等合成器真正把最后一帧（最小尺寸）呈现出来再交给系统最小化。
        // 否则在 Rendering 回调里改完 ScaleTransform 就立刻 WindowState=Minimized，
        // 最后几帧被丢掉：画面还停在比较大的小窗时就“啪”地消失，看起来就是闪一下。
        const int MinimizeFinalHoldMs = 50;
        ScaleTransform _minimizeScale;
        Grid _minimizeRoot;
        DropShadowEffect _holderShadow;
        double _shadowOpacity;
        bool _minimizeAnchoredToTaskbarButton;
        bool _minimizing;
        bool _restoring;
        bool _minimizeHeld;
        bool _deferRestoreAnimation;
        bool _restorePending;
        WindowState _lastWindowState = WindowState.Normal;
        bool _loaded;
        int _lastTaskbarAnchorRefresh;
        // 收起 / 展开只缩放 WPF 内容（绕任务栏按钮锚点）。真实 HWND 在动画开头一次性撑成
        // 整条路径的并集，动画期间保持不动；结束后才收回正常窗口矩形。这样既不会被 HWND 裁切，
        // 也不会因为逐帧改窗口大小 / 位置造成旧画面被拉伸、帧间隔不匀的抖动。
        readonly Stopwatch _animWatch = new Stopwatch();
        bool _animHooked;
        bool _advancing;
        int _animDurationMs;
        double _animFromScale;
        double _animToScale;
        double _animShadowFrom;
        double _animShadowTo;
        double _animShadowMs;
        double _animShadowCurrent;
        bool _minimizeSettleScheduled;
        DispatcherTimer _minimizeSettleTimer;
        DispatcherTimer _uncloakTimer;
        double _currentMinScale = 1.0;
        double _normalLeft, _normalTop, _normalWidth, _normalHeight;
        double _currentLeft, _currentTop, _currentWidth, _currentHeight;
        // 动画期间真实 HWND 撑到「起点与终点的并集」，整个展开/收起期间不再逐帧改窗口大小。
        double _hostLeft, _hostTop, _hostWidth, _hostHeight;
        double _restoreStartScale;
        Rect _restoreStartBounds;
        double _anchorX, _anchorY;
        double _targetScale;
        bool _hostCloaked;
        bool _uncloakHooked;
        bool _uncloakDeferred;
        // SetWindowPos 会同步派发消息，WPF 可能在窗口还没搬完时就抛出 Rendering 回调；
        // 这段时间里不能解除 cloak（否则 DWM 会把旧位置的表面画到新原点，闪一帧）。
        bool _hostMoving;
        long _lastRenderAdvanceMs;
        DispatcherTimer _animSafetyTimer;

        // ---------- 排查用诊断日志：只有环境变量 FOCUSTODO_DIAG 指向文件时才写 ----------
        static readonly string DiagFile = Environment.GetEnvironmentVariable("FOCUSTODO_DIAG");
        static void Diag(string s)
        {
            if (string.IsNullOrEmpty(DiagFile)) return;
            try
            {
                System.IO.File.AppendAllText(DiagFile,
                    DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + "\r\n");
            }
            catch { }
        }

        public AppState State { get { return _state; } }

        /// <summary>给自测用的只读入口。</summary>
        public Settings CurrentSettings { get { return _store.Settings; } }

        bool HostIsExpanded
        {
            get { return _normalWidth > 0 && _normalHeight > 0 && _hostWidth > 0 && _hostHeight > 0; }
        }

        // 首次动画后，真实 HWND 会一直保持为动画并集（透明区域点击穿透），
        // 正常窗口只是其中按原位置摆放的内容。所有业务坐标仍用下面这组正常窗口几何。
        double UiLeft { get { return _normalWidth > 0 ? _normalLeft : Left; } }
        double UiTop { get { return _normalWidth > 0 ? _normalTop : Top; } }
        double UiWidth { get { return _normalWidth > 0 ? _normalWidth : (ActualWidth > 0 ? ActualWidth : Width); } }
        double UiHeight { get { return _normalHeight > 0 ? _normalHeight : (ActualHeight > 0 ? ActualHeight : Height); } }

        System.Windows.Forms.Screen CurrentScreen()
        {
            try
            {
                double sx = 1.0, sy = 1.0;
                GetDpiScale(out sx, out sy);
                double cx = UiLeft + UiWidth / 2.0;
                double cy = UiTop + UiHeight / 2.0;
                return System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(
                    (int)Math.Round(cx * sx), (int)Math.Round(cy * sy)));
            }
            catch
            {
                try
                {
                    IntPtr hwnd = new WindowInteropHelper(this).Handle;
                    if (hwnd != IntPtr.Zero) return System.Windows.Forms.Screen.FromHandle(hwnd);
                }
                catch { }
                return System.Windows.Forms.Screen.PrimaryScreen;
            }
        }

        /// <summary>自测用：当前行内编辑的输入框及其外框（含内边距）。</summary>
        internal TextBox PendingEditInput { get { return _input; } }
        internal FrameworkElement PendingEditSurface { get { return _inputEditor; } }
        internal void SaveNowForTest() { SaveNow(); }
        internal void MoveWindowToForTest(double x, double y) { ApplyDragTarget(new System.Windows.Point(x, y)); }
        internal void ResizeHeightForTest(double h) { ApplyLogicalHeight(h); }
        /// <summary>自测用：模拟「鼠标捕获还挂在 _holder 上、但 _dragging 已被清零」的残留状态，再走一次 EndDrag。</summary>
        internal void SimulateStaleCaptureForTest()
        {
            _holder.CaptureMouse();
            _dragArmed = false;
            _dragging = false;
            EndDrag();
        }
        internal bool HolderMouseCapturedForTest { get { return _holder.IsMouseCaptured; } }

        public MainWindow(Store store)
        {
            _store = store;
            _state.FromTasks(_store.Tasks);
            _state.Tab = _store.Settings.Tab;
            _state.Sort = _store.Settings.Sort;
            _state.Topmost = _store.Settings.Topmost;

            // 开机启动：以"用户的意图"（Settings.Autostart）为准，系统里实际有没有只作为参考。
            // 之前的写法是"以实际情况为准"——某个时刻查不到启动项就把开关悄悄改回 false 并存盘，
            // 从此再也不会开机自启，也没有任何提示（重启后"托盘图标没了"就是这么来的）。
            string autostartNote;
            bool realAutostart = Startup.IsEnabled();
            AutostartAction plan = Startup.Plan(_store.Settings.Autostart, realAutostart);
            if (plan == AutostartAction.Create)
            {
                // 用户开着自启：确保任务存在，并把路径刷新成当前 exe（换了目录也能跟上）
                Startup.Set(true, out autostartNote);
                if (!Startup.IsEnabled())
                {
                    _autostartProblem = "开机启动没有设成功：" + (autostartNote ?? "系统不允许创建启动项/计划任务");
                }
            }
            else if (plan == AutostartAction.Adopt)
            {
                // 设置里是关的，但系统里确实有启动项（比如外部残留）→ 认下来，开关显示为开
                _store.Settings.Autostart = true;
            }

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Title = "待办清单";
            Icon = LoadAppIcon();
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = true;
            Topmost = _store.Settings.Topmost;
            Title = "待办清单";

            Width = UiBuilderBaseWidth + Gap * 2;
            ConfigureHeight(_store.Settings.H);
            PlaceWindow();

            _holder.Margin = new Thickness(Gap);
            _holder.HorizontalAlignment = HorizontalAlignment.Stretch;
            _holder.VerticalAlignment = VerticalAlignment.Stretch;
            HookWindowDrag();
            HookClickAwayCommit();

            Grid shell = new Grid();
            _minimizeRoot = shell;
            _minimizeScale = new ScaleTransform(1, 1);
            _minimizeRoot.RenderTransform = _minimizeScale;
            _minimizeRoot.RenderTransformOrigin = new Point(0, 0);
            shell.Children.Add(_holder);
            shell.Children.Add(BuildResizeGrip());
            shell.Children.Add(BuildToast());
            Content = shell;

            _saveTimer = new DispatcherTimer();
            _saveTimer.Interval = TimeSpan.FromMilliseconds(400);
            _saveTimer.Tick += delegate { _saveTimer.Stop(); SaveNow(); };

            SetupTray();
            Closing += OnClosing;

            Loaded += delegate
            {
                _loaded = true;
                Rebuild();
                ShowStorageNotices();
                RequestTaskbarAnchorRefresh(true);
            };
            Activated += delegate
            {
                if (_loaded) RequestTaskbarAnchorRefresh(true);
            };
            StateChanged += OnWindowStateChanged;
            PreviewKeyDown += OnKeyDown;
            LocationChanged += delegate
            {
                RememberBounds();
                if (!_minimizing && !_restoring && !_minimizeHeld) RequestTaskbarAnchorRefresh(false);
            };
        }

        const double UiBuilderBaseWidth = 420;

        // ---------- 窗口外观 ----------

        void ConfigureHeight(double h)
        {
            if (h < MinH) h = MinH;
            if (h > MaxH) h = MaxH;
            Height = h + Gap * 2;
        }

        void PlaceWindow()
        {
            double x = _store.Settings.X;
            double y = _store.Settings.Y;
            if (double.IsNaN(x) || double.IsNaN(y) || !OnScreen(x, y))
            {
                Rect work = SystemParameters.WorkArea;
                x = work.Right - Width - 24;
                y = work.Top + 80;
                if (x < work.Left + 24) x = work.Left + 24;
            }
            Left = x;
            Top = y;
        }

        static bool OnScreen(double x, double y)
        {
            double vx = SystemParameters.VirtualScreenLeft;
            double vy = SystemParameters.VirtualScreenTop;
            double vw = SystemParameters.VirtualScreenWidth;
            double vh = SystemParameters.VirtualScreenHeight;
            return x + 80 > vx && x < vx + vw - 80 && y + 40 > vy && y < vy + vh - 40;
        }

        FrameworkElement BuildResizeGrip()
        {
            Border grip = new Border();
            grip.Width = 18;
            grip.Height = 18;
            grip.Background = Brushes.Transparent;
            grip.HorizontalAlignment = HorizontalAlignment.Right;
            grip.VerticalAlignment = VerticalAlignment.Bottom;
            grip.Margin = new Thickness(0, 0, Gap + 3, Gap + 3);
            grip.Cursor = Cursors.SizeNWSE;
            grip.ToolTip = "拖动调整高度";

            grip.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                _resizeStartH = UiHeight;
                _resizeStartY = e.GetPosition(this).Y;
                grip.CaptureMouse();
                e.Handled = true;
            };
            grip.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (!grip.IsMouseCaptured) return;
                double dy = e.GetPosition(this).Y - _resizeStartY;
                double h = _resizeStartH + dy;
                double minTotal = MinH + Gap * 2;
                double maxTotal = MaxH + Gap * 2;
                if (h < minTotal) h = minTotal;
                if (h > maxTotal) h = maxTotal;
                ApplyLogicalHeight(h);
            };
            grip.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                grip.ReleaseMouseCapture();
                e.Handled = true;
                ScheduleSave();
            };
            return grip;
        }

        void ApplyLogicalHeight(double h)
        {
            double minTotal = MinH + Gap * 2;
            double maxTotal = MaxH + Gap * 2;
            if (h < minTotal) h = minTotal;
            if (h > maxTotal) h = maxTotal;
            _store.Settings.H = h - Gap * 2;
            if (_root != null) _root.Height = h - Gap * 2;
            if (HostIsExpanded)
            {
                _normalHeight = h;
                _minimizeRoot.Height = h;
                _currentHeight = h;
                // 调高时承载窗口可能不够高，只向下补足；原点不动，旧画面仍在原位，不会闪。
                double needBottom = _normalTop + h;
                if (needBottom > _hostTop + _hostHeight + 0.01)
                {
                    double sx = 1.0, sy = 1.0;
                    GetDpiScale(out sx, out sy);
                    int px = (int)Math.Round(_hostLeft * sx);
                    int py = (int)Math.Round(_hostTop * sy);
                    int pw = (int)Math.Round(_hostWidth * sx);
                    int ph = (int)Math.Ceiling((needBottom - _hostTop) * sy);
                    MoveHostPixels(px, py, pw, ph);
                    _hostHeight = ph / sy;
                    Height = _hostHeight;
                }
            }
            else
            {
                Height = h;
            }
        }

        FrameworkElement BuildToast()
        {
            _toast = new Border();
            _toast.CornerRadius = new CornerRadius(9);
            _toast.Padding = new Thickness(12, 7, 12, 7);
            _toast.HorizontalAlignment = HorizontalAlignment.Center;
            _toast.VerticalAlignment = VerticalAlignment.Bottom;
            _toast.Margin = new Thickness(0, 0, 0, Gap + 64);
            _toast.Opacity = 0;
            _toast.IsHitTestVisible = false;
            _toast.Cursor = Cursors.Hand;
            _toastText = new TextBlock();
            _toastText.FontFamily = Theme.FontMain;
            _toastText.FontSize = 11;
            _toast.Child = _toastText;
            _toast.MouseLeftButtonUp += delegate
            {
                if (_toastAction != null)
                {
                    Action a = _toastAction;
                    _toastAction = null;
                    HideToast();
                    a();
                }
            };
            return _toast;
        }

        // ---------- 渲染 ----------

        public void Rebuild()
        {
            Theme th = Theme.Resolve(_store.Settings.Theme);
            Topmost = _store.Settings.Topmost;

            _state.ThemeMode = _store.Settings.Theme;
            _state.Autostart = _store.Settings.Autostart;
            _state.CloseToTray = _store.Settings.CloseToTray;
            _state.WindowOpacity = _store.Settings.Opacity;
            _state.TrayAvailable = _tray.Available;
            _state.TrayFailure = _tray.FailureText;
            _state.HotkeyText = _store.Settings.Hotkey;

            Opacity = _store.Settings.Opacity;
            if (_tray != null) _tray.RefreshMenu(_store.Settings.Topmost);

            UiBuilder builder = new UiBuilder(this);
            bool collapsible = _minimizing || _restoring || _minimizeHeld;
            double baseW = _normalWidth > 0 ? _normalWidth : Width;
            double baseH = _normalHeight > 0 ? _normalHeight : Height;
            double w = baseW - Gap * 2;
            double h = baseH - Gap * 2;
            if (w < 200) w = UiBuilderBaseWidth;
            if (h < 200) h = 680;

            _root = builder.Build(th, w, h);
            _holder.Child = _root;

            DropShadowEffect sh = new DropShadowEffect();
            sh.Color = Colors.Black;
            sh.BlurRadius = 26;
            sh.ShadowDepth = 8;
            sh.Direction = 270;
            _shadowOpacity = th.Dark ? 0.55 : 0.18;
            sh.Opacity = collapsible ? _animShadowCurrent : _shadowOpacity;
            _holderShadow = sh;
            _holder.Effect = sh;

            _toast.Background = th.Dark ? Theme.B("#22E9EEF7") : Theme.B("#F2FFFFFF");
            _toastText.Foreground = th.Dark ? Theme.B("#E9EEF7") : Theme.B("#161B24");
            _toast.BorderBrush = th.Border;
            _toast.BorderThickness = new Thickness(1);

            _input = builder.PendingInput;
            _inputEditor = builder.PendingEditor;
            _selectAll = builder.PendingSelectAll;
            if (_input != null)
            {
                TextBox tb = _input;
                bool selectAll = _selectAll;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    tb.Focus();
                    Keyboard.Focus(tb);
                    if (selectAll) tb.SelectAll();
                    else tb.CaretIndex = tb.Text != null ? tb.Text.Length : 0;
                }), DispatcherPriority.Input);
            }
        }

        // ---------- 输入 ----------

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (_state.CapturingHotkey)
            {
                CaptureHotkey(e);
                return;
            }

            if (e.Key == Key.N && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                BeginAddTask();
            }
            else if (e.Key == Key.Escape && _state.IsEditing)
            {
                e.Handled = true;
                CancelEdit();
            }
            else if (e.Key == Key.Escape && _state.SettingsTask != null)
            {
                e.Handled = true;
                CloseTaskSettings();
            }
            else if (e.Key == Key.Escape && _state.ShowSettings)
            {
                e.Handled = true;
                CloseSettings();
            }
        }

        static bool IsModifierOnly(Key k)
        {
            return k == Key.LeftCtrl || k == Key.RightCtrl
                || k == Key.LeftAlt || k == Key.RightAlt
                || k == Key.LeftShift || k == Key.RightShift
                || k == Key.LWin || k == Key.RWin
                || k == Key.System || k == Key.None;
        }

        void CaptureHotkey(KeyEventArgs e)
        {
            e.Handled = true;

            if (e.Key == Key.Escape)
            {
                _state.CapturingHotkey = false;
                Rebuild();
                Notify("已取消设置快捷键");
                return;
            }
            if (e.Key == Key.Back || e.Key == Key.Delete)
            {
                SetHotkey("");
                return;
            }
            if (IsModifierOnly(e.Key)) return;   // 还在按修饰键，等主键

            HotkeyDef def = new HotkeyDef();
            def.Modifiers = Keyboard.Modifiers;
            def.Key = e.Key;
            if (def.Modifiers == ModifierKeys.None)
            {
                Notify("请加上 Ctrl / Alt / Shift / Win 一起按");
                return;
            }
            SetHotkey(def.Text);
        }

        void SetHotkey(string text)
        {
            string old = _store.Settings.Hotkey;
            _state.CapturingHotkey = false;

            HotkeyDef def = HotkeyDef.Parse(text);
            bool ok = _hotkey.Register(def);
            if (!ok)
            {
                _hotkey.Register(HotkeyDef.Parse(old));
                Rebuild();
                Notify("「" + def.Text + "」被别的程序占用了，已保留原快捷键");
                return;
            }

            _store.Settings.Hotkey = text;
            ScheduleSave();
            Rebuild();
            Notify(string.IsNullOrEmpty(text) ? "已关闭全局快捷键" : "快捷键已设为 " + def.Text);
        }

        // ---------- 数据改动 ----------

        public void SetTab(string tab)
        {
            if (_state.Tab == tab) return;
            _state.Tab = tab;
            _store.Settings.Tab = tab;
            _state.ClearEditing();
            _state.ConfirmClear = false;
            ScheduleSave();
            Rebuild();
        }

        public void SetSort(string sort)
        {
            if (_state.Sort == sort) return;
            _state.Sort = sort;
            _store.Settings.Sort = sort;
            ScheduleSave();
            Rebuild();
        }

        public void SetTopmost(bool on)
        {
            _state.Topmost = on;
            _store.Settings.Topmost = on;
            Topmost = on;
            ScheduleSave();
            Rebuild();
            Notify(on ? "已置顶在所有窗口上方" : "已取消置顶");
        }

        public void ToggleComplete(TaskItem t)
        {
            if (t.Locked) return;
            if (_state.SettingsTask == t) _state.SettingsTask = null;

            if (t.Completed)
            {
                t.Uncomplete();
            }
            else
            {
                // 重复事项：先按"当前状态"复制出下一次，再把这一条标完成
                TaskItem next = null;
                if (t.Repeats)
                {
                    EnsureRepeatSeries(t);
                    DateTime when = RepeatMode.Next(t.DeadlineDate, t.Repeat);
                    next = t.CloneNext(when.ToString("yyyy-MM-dd"));
                }

                t.MarkCompleted(TaskItem.Now());

                if (next != null)
                {
                    _store.Tasks.Add(next);
                    _state.FromTasks(_store.Tasks);
                    ScheduleSave();
                    Rebuild();
                    Notify("已完成；下一次已排到 " + next.Deadline + "（" + RepeatMode.Name(t.Repeat) + "）");
                    return;
                }
            }

            _state.FromTasks(_store.Tasks);
            ScheduleSave();
            Rebuild();
            if (t.Completed) Notify("已完成，点「已完成」页可恢复");
        }

        public void ToggleCollapse(TaskItem t)
        {
            t.Collapsed = !t.Collapsed;
            if (_state.EditingSub == t) _state.EditingSub = null;
            ScheduleSave();
            Rebuild();
        }

        public void SetImportance(TaskItem t, int level)
        {
            if (level < 1) level = 1;
            if (level > 5) level = 5;
            if (t.Importance == level) return;
            t.Importance = level;
            ScheduleSave();
            Rebuild();
            Notify("重要度：" + Theme.LevelName(level));
        }

        public void ToggleSub(TaskItem t, SubTask s)
        {
            s.Done = !s.Done;
            s.DoneAt = s.Done ? (long?)TaskItem.Now() : null;
            ScheduleSave();
            Rebuild();
            if (s.Done && t.Subs.Count > 0 && t.AllSubsDone && !t.Completed)
                Notify("子任务都完成了，现在可以勾选整条");
        }

        public void DeleteSub(TaskItem t, SubTask s)
        {
            t.Subs.Remove(s);
            ScheduleSave();
            Rebuild();
            Notify("已删除子任务");
        }

        public void DeleteTask(TaskItem t)
        {
            int index = _store.Tasks.IndexOf(t);
            if (_state.SettingsTask == t) _state.SettingsTask = null;
            _store.Tasks.Remove(t);
            _state.FromTasks(_store.Tasks);
            ScheduleSave();
            Rebuild();
            ShowToast("已删除「" + Shorten(t.Title) + "」 · 点此撤销", delegate
            {
                if (index < 0 || index > _store.Tasks.Count) _store.Tasks.Add(t);
                else _store.Tasks.Insert(index, t);
                _state.FromTasks(_store.Tasks);
                ScheduleSave();
                Rebuild();
            });
        }

        public void DeleteDoneTask(TaskItem t)
        {
            int index = _store.Tasks.IndexOf(t);
            _store.Tasks.Remove(t);
            _state.FromTasks(_store.Tasks);
            ScheduleSave();
            Rebuild();
            ShowToast("已删除「" + Shorten(t.Title) + "」 · 点此撤销", delegate
            {
                if (index < 0 || index > _store.Tasks.Count) _store.Tasks.Add(t);
                else _store.Tasks.Insert(index, t);
                _state.FromTasks(_store.Tasks);
                ScheduleSave();
                Rebuild();
            });
        }

        public void OpenSettings()
        {
            _state.ClearEditing();
            _state.ConfirmClear = false;
            _state.ShowSettings = true;
            Rebuild();
        }

        public void CloseSettings()
        {
            _state.ShowSettings = false;
            _state.CapturingHotkey = false;
            Rebuild();
        }

        public void SetTheme(string mode)
        {
            if (mode != "dark" && mode != "light") mode = "system";
            _store.Settings.Theme = mode;
            ScheduleSave();
            Rebuild();
        }

        public void SetAutostart(bool on)
        {
            string note;
            bool ok = Startup.Set(on, out note);
            if (!ok)
            {
                Notify("设置失败：系统不允许创建启动项/计划任务");
                Rebuild();
                return;
            }
            _store.Settings.Autostart = on;
            ScheduleSave();
            Rebuild();
            Notify(note);
        }

        public void BeginHotkeyCapture()
        {
            _state.CapturingHotkey = true;
            Rebuild();
        }

        public void OpenDataFolder()
        {
            try
            {
                System.IO.Directory.CreateDirectory(Store.DirPath);
                System.Diagnostics.Process.Start("explorer.exe", "\"" + Store.DirPath + "\"");
            }
            catch
            {
                Notify("打不开文件夹：" + Store.DirPath);
            }
        }

        public void OpenTaskSettings(TaskItem t)
        {
            _state.ClearEditing();
            _state.ConfirmClear = false;
            _state.ShowSettings = false;
            _state.SettingsSub = null;
            _state.SettingsTask = t;
            _state.CalMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            Rebuild();
        }

        public void OpenSubSettings(TaskItem parent, SubTask s)
        {
            _state.ClearEditing();
            _state.ConfirmClear = false;
            _state.ShowSettings = false;
            _state.SettingsTask = parent;
            _state.SettingsSub = s;
            _state.CalMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            Rebuild();
        }

        public void CloseTaskSettings()
        {
            _state.SettingsTask = null;
            _state.SettingsSub = null;
            Rebuild();
        }

        public void ShiftCalMonth(int months)
        {
            DateTime m = _state.CalMonth.AddMonths(months);
            _state.CalMonth = new DateTime(m.Year, m.Month, 1);
            Rebuild();
        }

        public void SetSubDeadline(TaskItem parent, SubTask s, string date)
        {
            date = (date ?? "").Trim();
            if (date.Length == 0)
            {
                s.Deadline = "";
                ScheduleSave();
                Rebuild();
                Notify("已清除这条具体工作的截止日期");
                return;
            }

            DateTime parsed;
            if (!ParseLooseDate(date, out parsed))
            {
                Notify("日期看不懂，试试 2026-01-31、2026/1/31 或 1-31");
                return;
            }

            s.Deadline = parsed.ToString("yyyy-MM-dd");
            ScheduleSave();
            Rebuild();

            int days = (DateTime.Today - parsed.Date).Days;
            if (days > 0) Notify("已设为 " + s.Deadline + "（逾期 " + days + " 天）");
            else if (days == 0) Notify("已设为 " + s.Deadline + "（今天到期）");
            else Notify("已设为 " + s.Deadline);
        }

        public void BeginEditSubTitle(TaskItem parent, SubTask s)
        {
            if (_state.EditingSubTitle == s) return;
            _state.AddingTask = false;
            _state.EditingTitle = null;
            _state.EditingSub = null;
            _state.EditingSubParent = parent;
            _state.EditingSubTitle = s;
            Rebuild();
        }

        public void CommitEditSubTitle(TaskItem parent, SubTask s, string title)
        {
            if (_state.EditingSubTitle != s) return;

            _state.EditingSubTitle = null;
            _state.EditingSubParent = null;
            title = (title ?? "").Trim();
            if (title.Length > 0 && title != s.Title)
            {
                s.Title = title;
                ScheduleSave();
                Rebuild();
                Notify("已改名");
            }
            else
            {
                Rebuild();
            }
        }

        /// <summary>设置截止日期：空=清除，非法格式给出提示且不改动。</summary>
        public void SetDeadline(TaskItem t, string date)
        {
            date = (date ?? "").Trim();
            if (date.Length == 0)
            {
                t.Deadline = "";
                ScheduleSave();
                Rebuild();
                Notify("已清除截止日期");
                return;
            }

            DateTime parsed;
            if (!ParseLooseDate(date, out parsed))
            {
                Notify("日期看不懂，试试 2026-01-31、2026/1/31 或 1-31");
                return;
            }

            t.Deadline = parsed.ToString("yyyy-MM-dd");
            ScheduleSave();
            Rebuild();

            int days = (DateTime.Today - parsed.Date).Days;
            if (days > 0) Notify("已设为 " + t.Deadline + "（已逾期 " + days + " 天，整条标红）");
            else if (days == 0) Notify("已设为 " + t.Deadline + "（就是今天，已标红）");
            else Notify("已设为 " + t.Deadline);
        }

        /// <summary>宽容解析：2026-01-31 / 2026/1/31 / 1-31（自动补年份）/ 2026.1.31。</summary>
        public static bool ParseLooseDate(string text, out DateTime date)
        {
            date = DateTime.MinValue;
            if (string.IsNullOrEmpty(text)) return false;

            string s = text.Trim().Replace('/', '-').Replace('.', '-').Replace(" ", "");
            string[] parts = s.Split('-');
            int y = 0, m = 0, d = 0;

            try
            {
                if (parts.Length == 3)
                {
                    if (!int.TryParse(parts[0], out y)) return false;
                    if (!int.TryParse(parts[1], out m)) return false;
                    if (!int.TryParse(parts[2], out d)) return false;
                    if (y < 100) y += 2000;
                }
                else if (parts.Length == 2)
                {
                    if (!int.TryParse(parts[0], out m)) return false;
                    if (!int.TryParse(parts[1], out d)) return false;
                    y = DateTime.Today.Year;
                    // 只写月日时，如果算出来的日期已经过去，就当作明年
                    if (new DateTime(y, m, d) < DateTime.Today) y++;
                }
                else
                {
                    return false;
                }

                if (m < 1 || m > 12 || d < 1 || d > 31 || y < 2000 || y > 2200) return false;
                date = new DateTime(y, m, d);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void Restore(TaskItem t)        {
            t.Completed = false;
            t.CompletedAt = null;
            _state.FromTasks(_store.Tasks);
            ScheduleSave();
            Rebuild();
            Notify("已恢复到待办");
        }

        public void ClearDone()
        {
            // 不可撤销的操作，点两次才生效；4 秒不点自动取消。
            if (!_state.ConfirmClear)
            {
                _state.ConfirmClear = true;
                Rebuild();
                ArmConfirmTimeout();
                Notify("再点一次「确认清空？」才会真的删除");
                return;
            }

            _state.ConfirmClear = false;
            int n = 0;
            for (int i = _store.Tasks.Count - 1; i >= 0; i--)
            {
                if (_store.Tasks[i].Completed)
                {
                    _store.Tasks.RemoveAt(i);
                    n++;
                }
            }
            _state.FromTasks(_store.Tasks);
            ScheduleSave();
            Rebuild();
            if (n > 0) Notify("已清空 " + n.ToString() + " 项已完成");
        }

        public void BeginAddTask()
        {
            if (_state.Tab != "todo") SetTab("todo");
            _state.ClearEditing();
            _state.AddingTask = true;
            Rebuild();
        }

        public void CancelEdit()
        {
            if (!_state.IsEditing) return;
            _state.ClearEditing();
            Rebuild();
        }

        public void CommitAddTask(string title)
        {
            // 回车提交后失去焦点会再来一次，这里挡住重复提交
            if (!_state.AddingTask) return;

            title = (title ?? "").Trim();
            _state.ClearEditing();
            if (title.Length == 0) { Rebuild(); return; }

            TaskItem t = new TaskItem();
            t.Id = Guid.NewGuid().ToString("N");
            t.Title = title;
            t.Importance = 1;
            t.CreatedAt = TaskItem.Now();
            t.Collapsed = false;
            _store.Tasks.Add(t);

            _state.FromTasks(_store.Tasks);
            ScheduleSave();
            Rebuild();
            ShowToast("已添加「" + Shorten(title) + "」 · 点这条右侧色条可调重要度", null);
        }

        /// <summary>
        /// 行内输入时点窗口里的空白处也要保存。
        /// TextBox 的 LostFocus 只在焦点真的移走时触发；空白背景、Border、Grid 这些
        /// 不可聚焦的地方被点击时焦点仍留在输入框里，所以在这里按一次完整点击兜底提交。
        /// 放在冒泡阶段、只收未被处理的左键抬起：按钮/可点控件的点击保持原样，不抢它们的点击；
        /// 点在当前编辑框内部（含内边距、拖选文字）时不算"点空白"。
        /// </summary>
        void HookClickAwayCommit()
        {
            _holder.AddHandler(UIElement.MouseLeftButtonUpEvent,
                new MouseButtonEventHandler(delegate(object sender, MouseButtonEventArgs e)
                {
                    if (!_state.IsEditing || _input == null) return;
                    DependencyObject src = e.OriginalSource as DependencyObject;
                    if (IsInsidePendingEditor(src)) return;
                    CommitPendingEdit();
                }));
        }

        bool IsInsidePendingEditor(DependencyObject source)
        {
            if (source == null) return false;
            if (_input != null && (source == _input || _input.IsAncestorOf(source))) return true;
            if (_inputEditor != null && (source == _inputEditor || _inputEditor.IsAncestorOf(source))) return true;
            return false;
        }

        /// <summary>把当前行内输入框里的文字按各自规则提交（新建 / 改名 / 加子项 / 子项改名）。</summary>
        void CommitPendingEdit()
        {
            if (!_state.IsEditing || _input == null) return;
            string text = _input.Text;
            if (_state.AddingTask) CommitAddTask(text);
            else if (_state.EditingTitle != null) CommitEditTitle(_state.EditingTitle, text);
            else if (_state.EditingSub != null) CommitAddSub(_state.EditingSub, text);
            else if (_state.EditingSubTitle != null) CommitEditSubTitle(_state.EditingSubParent, _state.EditingSubTitle, text);
        }

        public void BeginEditTitle(TaskItem t)
        {
            if (_state.EditingTitle == t) return;
            _state.ConfirmClear = false;
            _state.AddingTask = false;
            _state.EditingSub = null;
            _state.EditingTitle = t;
            Rebuild();
        }

        public void CommitEditTitle(TaskItem t, string title)
        {
            // 回车提交 / Esc 取消 已经改过状态，失去焦点时不要重复处理
            if (_state.EditingTitle != t) return;

            _state.EditingTitle = null;
            title = (title ?? "").Trim();
            if (title.Length > 0 && title != t.Title)
            {
                t.Title = title;
                ScheduleSave();
                Rebuild();
                Notify("已改名");
            }
            else
            {
                Rebuild();
            }
        }

        public void BeginAddSub(TaskItem t)
        {
            t.Collapsed = false;
            _state.AddingTask = false;
            _state.EditingTitle = null;
            _state.EditingSub = t;
            Rebuild();
        }

        public void CommitAddSub(TaskItem t, string title)
        {
            if (_state.EditingSub != t) return;
            title = (title ?? "").Trim();
            _state.EditingSub = null;
            if (title.Length > 0)
            {
                SubTask s = new SubTask();
                s.Id = Guid.NewGuid().ToString("N");
                s.Title = title;
                s.Done = false;
                t.Subs.Add(s);
                t.Collapsed = false;
            }
            ScheduleSave();
            Rebuild();
        }

        /// <summary>标题栏「—」：走与任务栏最小化相同的收起动画。</summary>
        public void MinimizeApp()
        {
            Diag("MinimizeApp ws=" + WindowState + " minimizing=" + _minimizing + " restoring=" + _restoring +
                 " held=" + _minimizeHeld + " visible=" + IsVisible + " normal=" + _normalWidth + "x" + _normalHeight +
                 " target=" + _targetScale + " captured=" + (Mouse.Captured == null ? "null" : Mouse.Captured.GetType().Name));
            BeginMinimizeAnimation();
        }

        /// <summary>自测用：最小化动画是否正在播放。</summary>
        public bool MinimizeAnimationActive { get { return _minimizing; } }

        /// <summary>自测用：从最小化恢复时的展开动画是否正在播放。</summary>
        public bool RestoreAnimationActive { get { return _restoring; } }

        /// <summary>自测用：最小化动画当前的缩放比例。</summary>
        public double MinimizeAnimationScale { get { return _minimizeScale.ScaleX; } }

        /// <summary>自测用：本次收起动画的目标缩放比例。</summary>
        public double MinimizeAnimationTargetScale { get { return _targetScale; } }

        /// <summary>自测用：最小化动画当前的透明度。</summary>
        public double MinimizeAnimationOpacity { get { return _minimizeRoot.Opacity; } }

        /// <summary>自测用：当前缩放锚点在原窗口内容内的坐标。</summary>
        public Point MinimizeAnimationAnchor
        {
            get { return new Point(_anchorX, _anchorY); }
        }

        /// <summary>自测用：本次收起是否找到了任务栏按钮作为锚点。</summary>
        public bool MinimizeAnimationAnchoredToButton { get { return _minimizeAnchoredToTaskbarButton; } }

        /// <summary>自测用：主卡片投影当前的不透明度。</summary>
        public double MinimizeAnimationShadowOpacity
        {
            get { return _holderShadow == null ? 0.0 : _holderShadow.Opacity; }
        }

        /// <summary>自测用：动画过程中可见内容在屏幕上的矩形（DIP）。</summary>
        public Rect MinimizeAnimationWindowBounds
        {
            get
            {
                if (_currentWidth > 0 && _currentHeight > 0)
                    return new Rect(_currentLeft, _currentTop, _currentWidth, _currentHeight);
                return new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
            }
        }

        /// <summary>自测用：动画期间承载内容的真实窗口（HWND）矩形（DIP）。</summary>
        public Rect MinimizeAnimationHostBounds
        {
            get
            {
                if (_hostWidth > 0 && _hostHeight > 0)
                    return new Rect(_hostLeft, _hostTop, _hostWidth, _hostHeight);
                return new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
            }
        }

        /// <summary>自测用：动画期间锚点是否仍停留在屏幕上的任务栏按钮中心。</summary>
        public bool MinimizeAnimationAnchorAligned
        {
            get
            {
                if (_normalWidth <= 0 || _normalHeight <= 0 || _currentMinScale <= 0) return false;
                Rect content = MinimizeAnimationWindowBounds;
                double anchoredX = content.Left + _currentMinScale * _anchorX;
                double anchoredY = content.Top + _currentMinScale * _anchorY;
                return Math.Abs(anchoredX - (_normalLeft + _anchorX)) < 0.05 &&
                       Math.Abs(anchoredY - (_normalTop + _anchorY)) < 0.05;
            }
        }

        /// <summary>自测用：最近一次展开动画第一帧所采用的缩放比例。</summary>
        public double MinimizeRestoreStartScale { get { return _restoreStartScale; } }

        /// <summary>自测用：最近一次展开动画第一帧的可见内容几何。</summary>
        public Rect MinimizeRestoreStartBounds { get { return _restoreStartBounds; } }

        /// <summary>任务栏按钮在屏幕上的物理像素矩形；供最小化动画定位和自测使用。</summary>
        internal bool TryGetTaskbarButtonBounds(out Rect bounds)
        {
            bounds = Rect.Empty;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                System.Windows.Forms.Screen scr = CurrentScreen();
                if (TaskbarButton.TryGetCached(Startup.ExePath, Title, scr.Bounds, out bounds)) return true;
                // 还没有缓存：立刻走兜底动画，同时让后台去预热，下次最小化就能对准任务栏按钮。
                // 这里不能同步查询——那会阻塞 UI 线程，而查询本身又要等任务栏响应，实测会卡 3 秒多。
                bounds = Rect.Empty;
                TaskbarButton.RequestRefresh(Startup.ExePath, Title, scr.Bounds, false);
                return false;
            }
            catch { return false; }
        }

        void RequestTaskbarAnchorRefresh(bool force)
        {
            try
            {
                if (force)
                {
                    int now = Environment.TickCount;
                    if (_lastTaskbarAnchorRefresh != 0 &&
                        unchecked(now - _lastTaskbarAnchorRefresh) < 10000) return;
                    _lastTaskbarAnchorRefresh = now;
                }
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                System.Windows.Forms.Screen scr = CurrentScreen();
                TaskbarButton.RequestRefresh(Startup.ExePath, Title, scr.Bounds, force);
            }
            catch { }
        }

        /// <summary>
        /// 收起窗口前先播一段短动画：保持不透明，以本窗口在任务栏上的按钮为锚点缩小，
        /// 缩到按钮大小附近后再真正最小化。找不到按钮时退化为向任务栏底边缩。
        /// 动画只缩放 WPF 内容根节点；真实窗口（HWND）在开头一次性扩成整个动画路径的并集，
        /// 之后在整个动画里保持不动，所以内容不会被原窗口边缘裁掉，也不会有逐帧改窗口大小造成的抖动。
        /// 主卡片的投影在动画开头快速淡掉，避免一起缩小时出现一圈黑晕。
        /// 如果系统关闭了界面动画，就直接走系统最小化。
        /// </summary>
        void BeginMinimizeAnimation()
        {
            if (_minimizing) { Diag("  begin ignored: already minimizing"); return; }
            if (WindowState == WindowState.Minimized) { Diag("  begin ignored: WindowState is Minimized"); return; }

            if (!IsVisible || _minimizeRoot == null ||
                !SystemParameters.ClientAreaAnimation)
            {
                Diag("  begin direct (visible=" + IsVisible + " animation=" + SystemParameters.ClientAreaAnimation + ")");
                CancelMinimizeAnimation();
                WindowState = WindowState.Minimized;
                return;
            }

            EndDrag();
            StopAnimationDriver();

            double fromScale;
            bool inAnimationHost = false;
            if ((_restoring || _minimizeHeld) && _normalWidth > 0 && _normalHeight > 0 && _targetScale > 0)
            {
                // 展开播到一半（或已恢复成 Normal 但还没开始展开）又收起：
                // 沿用原来的原位置/锚点，从当前大小接着缩，不把当前小窗口误当成正常窗口。
                fromScale = _currentMinScale;
                inAnimationHost = _hostWidth > 0 && _hostHeight > 0;
            }
            else
            {
                // 正常静止状态。首次动画前还没有持久承载窗口，记录真实窗口的正常几何；
                // 之后承载窗口常驻，正常几何已经保存在 _normal*，不能从被撑大的 HWND 反推。
                fromScale = 1.0;
                if (!HostIsExpanded)
                {
                    _normalLeft = Left;
                    _normalTop = Top;
                    _normalWidth = ActualWidth > 0 ? ActualWidth : Width;
                    _normalHeight = ActualHeight > 0 ? ActualHeight : Height;
                }

                double endScale;
                Point anchor;
                _minimizeAnchoredToTaskbarButton = TryResolveTaskbarAnchor(out anchor, out endScale);
                _anchorX = anchor.X;
                _anchorY = anchor.Y;
                _targetScale = endScale;
            }

            if (_normalWidth <= 0 || _normalHeight <= 0 || _targetScale <= 0)
            {
                Diag("  begin direct: invalid geometry normal=" + _normalWidth + "x" + _normalHeight +
                     " target=" + _targetScale);
                CancelMinimizeAnimation();
                WindowState = WindowState.Minimized;
                return;
            }

            _restoring = false;
            _restorePending = false;
            StopMinimizeSettleTimer();
            _minimizing = true;
            _minimizeHeld = false;
            fromScale = Math.Max(_targetScale, Math.Min(1.0, fromScale));

            // 把承载窗口一次性撑到「当前大小 -> 按钮旁小窗口」整条路径的并集，
            // 根节点仍按原尺寸布局，只改绕锚点的 ScaleTransform。
            _minimizeRoot.Opacity = 1.0;
            if (inAnimationHost)
            {
                // 展开到一半又收起：原并集已经包住“当前 -> 目标”这段路径，保持窗口不动，
                // 直接从当前比例接着往回收，避免中途再次改 HWND 几何。
                ApplyRootScale(fromScale);
            }
            else
            {
                EnterAnimationHost(fromScale, _targetScale, fromScale);
            }
            _animFromScale = fromScale;
            _animToScale = _targetScale;
            _animDurationMs = MinimizeAnimationMs;
            _animShadowFrom = _holderShadow == null ? 0.0 : _holderShadow.Opacity;
            _animShadowCurrent = _animShadowFrom;
            _animShadowTo = 0.0;
            _animShadowMs = MinimizeShadowFadeMs;
            StartAnimationDriver();
            Diag("  begin animation from=" + fromScale + " to=" + _targetScale + " anchored=" +
                 _minimizeAnchoredToTaskbarButton + " host=" + _hostLeft + "," + _hostTop + "," + _hostWidth + "," + _hostHeight);
        }

        /// <summary>
        /// 找出收起 / 展开动画的锚点（任务栏按钮中心）与终点缩放比例。
        /// 找不到按钮（任务栏自动隐藏、UIAutomation 不可用）时退回朝工作区下沿中间缩，不原地淡出。
        /// </summary>
        bool TryResolveTaskbarAnchor(out Point anchor, out double endScale)
        {
            endScale = MinimizeEndScale;
            Rect button;
            if (_normalWidth > 0 && _normalHeight > 0 && TryGetTaskbarButtonBounds(out button))
            {
                // UIAutomation 的矩形是物理像素；经根节点的 PointFromScreen 转成窗口内的 DIP。
                Point topLeft = _minimizeRoot.PointFromScreen(new Point(button.Left, button.Top));
                Point bottomRight = _minimizeRoot.PointFromScreen(new Point(button.Right, button.Bottom));
                anchor = new Point((topLeft.X + bottomRight.X) / 2, (topLeft.Y + bottomRight.Y) / 2);
                double buttonW = Math.Abs(bottomRight.X - topLeft.X);
                double buttonH = Math.Abs(bottomRight.Y - topLeft.Y);
                double fit = Math.Min(buttonW / _normalWidth, buttonH / _normalHeight);
                if (fit > 0)
                    endScale = Math.Max(MinimizeMinScale, Math.Min(MinimizeEndScale, fit * MinimizeButtonFill));
                return true;
            }
            anchor = new Point(_normalWidth > 0 ? _normalWidth / 2 : ActualWidth / 2,
                _normalHeight > 0 ? Math.Max(_normalHeight, WorkArea().Bottom - _normalTop)
                                  : Math.Max(ActualHeight, WorkArea().Bottom - Top));
            return false;
        }

        void PinMinimizeRoot()
        {
            if (_minimizeRoot == null || _normalWidth <= 0 || _normalHeight <= 0) return;
            _minimizeRoot.Width = _normalWidth;
            _minimizeRoot.Height = _normalHeight;
            _minimizeRoot.HorizontalAlignment = HorizontalAlignment.Left;
            _minimizeRoot.VerticalAlignment = VerticalAlignment.Top;
            _minimizeRoot.RenderTransformOrigin = new Point(0, 0);
        }

        /// <summary>
        /// 比例 s 下可见内容在屏幕上的矩形。内容根节点始终按原尺寸布局在原位置，
        /// 以锚点 a 为中心缩放：左上角 = O + (1-s)a，尺寸 = (W*s, H*s)。
        /// </summary>
        Rect ContentBoundsAt(double scale)
        {
            if (_normalWidth <= 0 || _normalHeight <= 0)
                return new Rect(_normalLeft, _normalTop, _normalWidth, _normalHeight);
            if (scale < 0.001) scale = 0.001;
            if (scale > 1.0) scale = 1.0;
            return new Rect(
                _normalLeft + (1.0 - scale) * _anchorX,
                _normalTop + (1.0 - scale) * _anchorY,
                _normalWidth * scale,
                _normalHeight * scale);
        }

        /// <summary>
        /// 只更新内容根的缩放（GPU 合成层），不改窗口位置和大小。
        /// 缩放中心是窗口内坐标的锚点，所以根节点在原位置不动，画面会绕着锚点放大 / 缩小。
        /// </summary>
        void ApplyRootScale(double scale)
        {
            if (_normalWidth <= 0 || _normalHeight <= 0) return;
            if (scale < 0.001) scale = 0.001;
            if (scale > 1.0) scale = 1.0;
            _minimizeScale.CenterX = _anchorX;
            _minimizeScale.CenterY = _anchorY;
            _minimizeScale.ScaleX = scale;
            _minimizeScale.ScaleY = scale;
            _currentMinScale = scale;
            Rect b = ContentBoundsAt(scale);
            _currentLeft = b.Left;
            _currentTop = b.Top;
            _currentWidth = b.Width;
            _currentHeight = b.Height;
        }

        void GetDpiScale(out double sx, out double sy)
        {
            sx = 1.0; sy = 1.0;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                HwndSource src = HwndSource.FromHwnd(hwnd);
                if (src != null && src.CompositionTarget != null)
                {
                    Matrix m = src.CompositionTarget.TransformToDevice;
                    sx = m.M11;
                    sy = m.M22;
                }
            }
            catch { }
        }

        /// <summary>
        /// 把真实窗口摆到指定的物理像素矩形。动画期间只在起点 / 终点各调用一次，
        /// 不再每一帧 SetWindowPos。
        /// </summary>
        void MoveHostPixels(int px, int py, int pw, int ph)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            const uint SWP_NOZORDER = 0x0004;
            const uint SWP_NOACTIVATE = 0x0010;
            const uint SWP_NOOWNERZORDER = 0x0200;
            const uint SWP_NOSENDCHANGING = 0x0400;
            SetWindowPos(hwnd, IntPtr.Zero, px, py, Math.Max(1, pw), Math.Max(1, ph),
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOSENDCHANGING);
        }

        /// <summary>
        /// 进入动画布局：把真实窗口一次撑到「当前可见矩形」与「结束可见矩形」的并集，
        /// 透明部分由 AllowsTransparency 的逐像素 alpha 负责（完全透明，不挡背景）。
        /// 内容根节点仍按正常大小布局在原位置，只靠 ScaleTransform 绕锚点缩放；
        /// 这样整个动画期间窗口 HWND 固定不动，WPF 可以在合成线程上平滑地缩放同一份内容，
        /// 不会出现窗口先变大、内容下一帧才追上来的撕裂 / 抖动。
        /// </summary>
        void EnterAnimationHost(double fromScale, double toScale, double initialScale)
        {
            if (_normalWidth <= 0 || _normalHeight <= 0) return;
            Rect a = ContentBoundsAt(fromScale);
            Rect b = ContentBoundsAt(toScale);
            double left = Math.Min(a.Left, b.Left);
            double top = Math.Min(a.Top, b.Top);
            double right = Math.Max(a.Right, b.Right);
            double bottom = Math.Max(a.Bottom, b.Bottom);
            if (_hostWidth > 0 && _hostHeight > 0)
            {
                // 承载窗口只扩不缩：把现有并集也包进来。
                // 换屏后再最小化时，新并集往往比旧并集小、原点还会往右移；那样又要改窗口几何，
                // 原点一动 DWM 就会把旧表面摆到新原点，WPF 补新帧前有概率闪出旧画面（或空白）。
                // 原点不动时（只把透明区域往右 / 下扩），画面始终在原位，不会闪。
                left = Math.Min(left, _hostLeft);
                top = Math.Min(top, _hostTop);
                right = Math.Max(right, _hostLeft + _hostWidth);
                bottom = Math.Max(bottom, _hostTop + _hostHeight);
            }

            double sx = 1.0, sy = 1.0;
            GetDpiScale(out sx, out sy);
            // 向外取整到完整物理像素，保证带抗锯齿的边缘也落在窗口里面。
            int px = (int)Math.Floor(left * sx);
            int py = (int)Math.Floor(top * sy);
            int pxR = Math.Max(px + 1, (int)Math.Ceiling(right * sx));
            int pyB = Math.Max(py + 1, (int)Math.Ceiling(bottom * sy));
            int oldPx, oldPy;
            if (_hostWidth > 0 && _hostHeight > 0)
            {
                oldPx = (int)Math.Round(_hostLeft * sx);
                oldPy = (int)Math.Round(_hostTop * sy);
            }
            else
            {
                oldPx = (int)Math.Round(_normalLeft * sx);
                oldPy = (int)Math.Round(_normalTop * sy);
            }
            // 只有承载窗口的原点真的移动时才需要遮住旧表面；只改大小、原点不动时旧画面仍在原位。
            bool originMoves = oldPx != px || oldPy != py;
            _hostLeft = px / sx;
            _hostTop = py / sy;
            _hostWidth = (pxR - px) / sx;
            _hostHeight = (pyB - py) / sy;

            PinMinimizeRoot();
            // 根节点仍布在原窗口的原位置；真实窗口向左上额外扩出的部分用负 / 零偏移抵消。
            _minimizeRoot.Margin = new Thickness(_normalLeft - _hostLeft, _normalTop - _hostTop, 0, 0);
            ApplyRootScale(initialScale);
            // 先把偏移后的布局和缩放提交给渲染树，再改真实窗口几何。
            // 否则 SetWindowPos 会立即触发一次 WPF 合成，旧布局坐标配上新窗口原点会在左上角闪一个小残影。
            _minimizeRoot.UpdateLayout();
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (originMoves && hwnd != IntPtr.Zero)
            {
                // 分层窗口移动原点时，DWM 会先把旧表面摆到新原点，直到 WPF 补上新一帧。
                // 在 2K 任务栏按钮位于窗口左侧时，那帧旧画面就是窗口在并集左上角闪一下的残影。
                // 先让 DWM 暂时不合成该窗口，等 WPF 按新原点画出第一帧后，在 Rendering 回调里恢复。
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref on, sizeof(int)) == 0)
                {
                    _hostCloaked = true;
                    RequestUncloakAfterFrame();
                }
            }
            // SetWindowPos 的同步消息泵里 WPF 就可能抛出 Rendering：此时窗口还没搬完，
            // 若在那一刻解除 cloak，DWM 会先把旧画面画到并集左上角闪一下。
            // 搬运期间一律不解 cloak（OnUncloakFrame / 兜底定时器都会先让路），等这次调用
            // 返回后的下一帧再把窗口交还给合成器。
            _hostMoving = true;
            try { MoveHostPixels(px, py, pxR - px, pyB - py); }
            finally { _hostMoving = false; }
        }

        void StartAnimationDriver()
        {
            _animWatch.Restart();
            _lastRenderAdvanceMs = 0;
            if (!_animHooked)
            {
                CompositionTarget.Rendering += OnAnimationFrame;
                _animHooked = true;
            }
            if (_animSafetyTimer == null)
            {
                _animSafetyTimer = new DispatcherTimer(DispatcherPriority.Render);
                _animSafetyTimer.Interval = TimeSpan.FromMilliseconds(40);
                _animSafetyTimer.Tick += OnAnimationSafetyTick;
            }
            _animSafetyTimer.Stop();
            _animSafetyTimer.Start();
            AdvanceAnimation();
        }

        void StopAnimationDriver()
        {
            if (_animHooked)
            {
                CompositionTarget.Rendering -= OnAnimationFrame;
                _animHooked = false;
            }
            if (_animSafetyTimer != null) _animSafetyTimer.Stop();
            _animWatch.Stop();
        }

        void OnAnimationFrame(object sender, EventArgs e)
        {
            if (_minimizing || _restoring)
            {
                _lastRenderAdvanceMs = _animWatch.ElapsedMilliseconds;
                AdvanceAnimation();
            }
        }

        /// <summary>
        /// 兜底驱动：Rendering 事件在个别时序下可能迟迟不来（窗口被系统隐藏、合成被挂起等）。
        /// 超过 100ms 没有渲染帧推进动画时，就用定时器按同一个时钟补齐，保证收起 / 展开一定走完，
        /// 不会把 _minimizing 停在 true 让之后的「最小化」按钮请求被最前面的 if (_minimizing) 挡掉。
        /// </summary>
        void OnAnimationSafetyTick(object sender, EventArgs e)
        {
            if (!_minimizing && !_restoring)
            {
                if (_animSafetyTimer != null) _animSafetyTimer.Stop();
                return;
            }
            if (_animWatch.ElapsedMilliseconds - _lastRenderAdvanceMs < 100) return;
            AdvanceAnimation();
        }

        /// <summary>等 WPF 提交一帧后再把窗口交还给 DWM，避免显示移动/归位前的旧画面或空帧。</summary>
        void RequestUncloakAfterFrame()
        {
            if (!_hostCloaked) return;
            if (!_uncloakHooked)
            {
                CompositionTarget.Rendering += OnUncloakFrame;
                _uncloakHooked = true;
            }
            if (_uncloakTimer == null)
            {
                _uncloakTimer = new DispatcherTimer(DispatcherPriority.Send);
                _uncloakTimer.Interval = TimeSpan.FromMilliseconds(200);
                _uncloakTimer.Tick += delegate { UncloakHost(); };
            }
            _uncloakTimer.Stop();
            _uncloakTimer.Start();
        }

        void OnUncloakFrame(object sender, EventArgs e)
        {
            // 这次 Rendering 是 SetWindowPos 同步消息泵里重入的：窗口还没搬完，不能解除 cloak。
            if (_hostMoving) return;
            // CompositionTarget.Rendering 是在这一帧真正提交给合成器之前引发的。在这里立刻解除
            // cloak，DWM 可能还拿不到新几何下的那一帧，仍会闪一下旧表面（第一下最小化偶尔可见）。
            // 所以把解除动作排到这一轮渲染操作结束、Dispatcher 回到消息循环之后再执行：
            // 那时 WPF 已经把这帧交出去，再让 DWM 恢复合成。
            if (!_uncloakDeferred)
            {
                _uncloakDeferred = true;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _uncloakDeferred = false;
                    if (!_hostMoving) UncloakHost();
                }), DispatcherPriority.Loaded);
                return;
            }
            UncloakHost();
        }

        void UncloakHost()
        {
            if (_hostMoving) return;
            if (_uncloakHooked)
            {
                CompositionTarget.Rendering -= OnUncloakFrame;
                _uncloakHooked = false;
            }
            if (_uncloakTimer != null) _uncloakTimer.Stop();
            if (!_hostCloaked) return;
            _hostCloaked = false;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int off = 0;
                DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref off, sizeof(int));
            }
            catch { }
        }

        void AdvanceAnimation()
        {
            if (_advancing) return;
            if (!_minimizing && !_restoring) return;
            _advancing = true;
            try
            {
                double elapsed = _animWatch.Elapsed.TotalMilliseconds;
                double p = _animDurationMs <= 0 ? 1.0 : Math.Min(1.0, Math.Max(0.0, elapsed / _animDurationMs));
                bool wasMinimizing = _minimizing;
                double eased;
                if (wasMinimizing) eased = p * p;                       // QuadraticEase EaseIn
                else eased = 1.0 - (1.0 - p) * (1.0 - p);              // QuadraticEase EaseOut

                double scale = _animFromScale + (_animToScale - _animFromScale) * eased;
                ApplyRootScale(scale);

                if (_holderShadow != null)
                {
                    double sp = _animShadowMs <= 0 ? 1.0 : Math.Min(1.0, elapsed / _animShadowMs);
                    double se = 1.0 - (1.0 - sp) * (1.0 - sp);
                    _animShadowCurrent = _animShadowFrom + (_animShadowTo - _animShadowFrom) * se;
                    _holderShadow.Opacity = _animShadowCurrent;
                }

                if (p >= 1.0)
                {
                    if (wasMinimizing)
                    {
                        // 先停在最小尺寸让它真正上屏，延迟一小段时间再交给系统最小化。
                        ApplyRootScale(_animToScale);
                        ScheduleMinimizeCompletion();
                    }
                    else CompleteRestoreAnimation();
                }
            }
            finally
            {
                _advancing = false;
            }
        }

        void ScheduleMinimizeCompletion()
        {
            if (_minimizeSettleScheduled) return;
            _minimizeSettleScheduled = true;
            if (_minimizeSettleTimer == null)
            {
                _minimizeSettleTimer = new DispatcherTimer(DispatcherPriority.Render);
                _minimizeSettleTimer.Interval = TimeSpan.FromMilliseconds(MinimizeFinalHoldMs);
                _minimizeSettleTimer.Tick += delegate
                {
                    if (_minimizeSettleTimer != null) _minimizeSettleTimer.Stop();
                    if (_minimizing && _minimizeSettleScheduled) CompleteMinimizeAnimation();
                };
            }
            _minimizeSettleTimer.Stop();
            _minimizeSettleTimer.Start();
        }

        void StopMinimizeSettleTimer()
        {
            _minimizeSettleScheduled = false;
            if (_minimizeSettleTimer != null) _minimizeSettleTimer.Stop();
        }

        void CompleteMinimizeAnimation()
        {
            StopAnimationDriver();
            StopMinimizeSettleTimer();
            _minimizing = false;
            _minimizeHeld = true;
            ApplyRootScale(_targetScale);
            _animShadowCurrent = 0.0;
            if (_holderShadow != null) _holderShadow.Opacity = 0.0;
            // 承载窗口保持这个动画并集矩形不动，只交给系统最小化。
            // 恢复时不用再改窗口位置 / 大小，第一帧就直接按当前缩放渲染在按钮上方，不会出现
            // "窗口先被拉大、旧画面被系统拉伸一帧" 的残影。
            Diag("CompleteMinimizeAnimation -> WindowState=Minimized");
            WindowState = WindowState.Minimized;
        }

        /// <summary>
        /// 从最小化恢复（任务栏按钮、托盘、快捷键、二次启动唤回都走 WindowState 变化）时，
        /// 可见内容沿用收起末帧的小比例（同一个任务栏按钮锚点），在固定并集窗口里只靠
        /// ScaleTransform 放大回原大小和原位，投影随之淡入。全程不移动 / 缩放真实窗口。
        /// </summary>
        void PlayRestoreAnimation()
        {
            if (_minimizing || _restoring) return;
            if (WindowState != WindowState.Normal) return;
            if (!IsVisible || _minimizeRoot == null)
            {
                if (_minimizeHeld) ResetMinimizeVisuals();
                return;
            }
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            if (!SystemParameters.ClientAreaAnimation)
            {
                if (_minimizeHeld) ResetMinimizeVisuals();
                return;
            }

            if (_normalWidth <= 0 || _normalHeight <= 0)
            {
                // 没经过自定义收起（例如系统直接最小化后恢复）时，以当前恢复出来的正常窗口为原位置。
                _normalLeft = Left;
                _normalTop = Top;
                _normalWidth = ActualWidth;
                _normalHeight = ActualHeight;
            }
            if (_targetScale <= 0)
            {
                double endScale;
                Point anchor;
                _minimizeAnchoredToTaskbarButton = TryResolveTaskbarAnchor(out anchor, out endScale);
                _anchorX = anchor.X;
                _anchorY = anchor.Y;
                _targetScale = endScale;
            }

            StopAnimationDriver();
            double startScale = Math.Min(1.0, Math.Max(MinimizeMinScale, _targetScale));
            _minimizing = false;
            _restoring = true;
            _minimizeHeld = false;
            _minimizeRoot.Opacity = 1.0;
            // 第一帧绘制前就把窗口撑到整个展开路径的并集，内容仍从按钮旁的小比例开始。
            // 整个展开过程中窗口不再移动 / 缩放，只由 WPF 对固定内容做缩放。
            EnterAnimationHost(startScale, 1.0, startScale);
            _restoreStartScale = startScale;
            _restoreStartBounds = ContentBoundsAt(startScale);

            _animFromScale = startScale;
            _animToScale = 1.0;
            _animDurationMs = RestoreAnimationMs;
            _animShadowFrom = _holderShadow == null ? 0.0 : _holderShadow.Opacity;
            _animShadowCurrent = _animShadowFrom;
            _animShadowTo = _shadowOpacity;
            _animShadowMs = RestoreAnimationMs;
            StartAnimationDriver();
        }

        void CompleteRestoreAnimation()
        {
            StopAnimationDriver();
            _restoring = false;
            _minimizeHeld = false;
            ResetMinimizeVisuals();
        }

        void OnWindowStateChanged(object sender, EventArgs e)
        {
            WindowState now = WindowState;
            WindowState previous = _lastWindowState;
            _lastWindowState = now;
            Diag("StateChanged " + previous + " -> " + now + " minimizing=" + _minimizing + " restoring=" + _restoring +
                 " held=" + _minimizeHeld);
            if (now == WindowState.Normal && previous == WindowState.Minimized)
            {
                if (_minimizing)
                {
                    // 收起动画还没播完，窗口却被系统恢复了（Win+D / 任务视图 / 别的程序改状态）。
                    // 这时不能保留 _minimizing：之后点最小化会在 BeginMinimizeAnimation 最前面的
                    // if (_minimizing) return 被直接挡掉，按钮就像失效了一样。
                    // 按中途取消处理：停驱动、复位画面，再照常播展开动画。
                    StopAnimationDriver();
                    StopMinimizeSettleTimer();
                    _minimizing = false;
                    _minimizeHeld = false;
                    _restorePending = false;
                    ResetMinimizeVisuals();
                }
                // ShowFromTray 里设置回 Normal 后还要抢前台（AttachThreadInput 可能阻塞几十毫秒）。
                // 这段时间先保持收起末帧的小画面，等前台处理完、方法返回前再启动展开动画，
                // 否则动画会在抢前台时卡住一大段，回来再跳着放大，看起来就是展开抖动。
                if (_deferRestoreAnimation) _restorePending = true;
                else PlayRestoreAnimation();
            }
        }

        void CancelMinimizeAnimation()
        {
            _restorePending = false;
            UncloakHost();
            if (!_minimizing && !_restoring) return;
            StopAnimationDriver();
            _minimizing = false;
            _restoring = false;
            _minimizeHeld = false;
            ResetMinimizeVisuals();
        }

        void ResetMinimizeVisuals()
        {
            StopAnimationDriver();
            StopMinimizeSettleTimer();
            UncloakHost();
            if (_minimizeScale == null || _minimizeRoot == null) return;
            _minimizeScale.CenterX = 0;
            _minimizeScale.CenterY = 0;
            _minimizeScale.ScaleX = 1;
            _minimizeScale.ScaleY = 1;
            _minimizeRoot.Opacity = 1;
            _animFromScale = _animToScale = 1.0;
            _animShadowFrom = _animShadowTo = _shadowOpacity;
            _animShadowCurrent = _shadowOpacity;
            _animShadowMs = 0;
            _currentMinScale = 1.0;
            _minimizeHeld = false;
            if (_holderShadow != null) _holderShadow.Opacity = _shadowOpacity;

            if (HostIsExpanded)
            {
                // 承载窗口常驻：完成后不把 HWND 缩回去、不移动原点，只把内容恢复为正常比例。
                // 上一帧的可见内容已与原位、原大小完全重合，收尾因此没有任何几何交接帧，
                // 不会出现 2K 屏上「窗口先空一帧/跳到左上角再回来」的闪动。
                _minimizeRoot.Margin = new Thickness(_normalLeft - _hostLeft, _normalTop - _hostTop, 0, 0);
                _minimizeRoot.Width = _normalWidth;
                _minimizeRoot.Height = _normalHeight;
                _minimizeRoot.HorizontalAlignment = HorizontalAlignment.Left;
                _minimizeRoot.VerticalAlignment = VerticalAlignment.Top;
                _minimizeRoot.RenderTransformOrigin = new Point(0, 0);
                _currentLeft = _normalLeft;
                _currentTop = _normalTop;
                _currentWidth = _normalWidth;
                _currentHeight = _normalHeight;
                _minimizeAnchoredToTaskbarButton = false;
                _anchorX = 0;
                _anchorY = 0;
                _targetScale = 0;
                return;
            }

            // 还没进入过动画承载窗口：仍是普通窗口自己，恢复默认 Stretch 布局。
            _minimizeRoot.Margin = new Thickness(0);
            _minimizeRoot.Width = double.NaN;
            _minimizeRoot.Height = double.NaN;
            _minimizeRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
            _minimizeRoot.VerticalAlignment = VerticalAlignment.Stretch;
            _hostLeft = _hostTop = _hostWidth = _hostHeight = 0;
            _minimizeAnchoredToTaskbarButton = false;
            _anchorX = 0;
            _anchorY = 0;
            _targetScale = 0;
            _normalLeft = _normalTop = _normalWidth = _normalHeight = 0;
        }

        public void CloseApp()
        {
            Close();
        }

        /// <summary>任务栏/Alt+Tab 用的图标：直接取 exe 里嵌的那个。</summary>
        static ImageSource LoadAppIcon()
        {
            try
            {
                using (System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(Startup.ExePath))
                {
                    if (ico == null) return null;
                    return Imaging.CreateBitmapSourceFromHIcon(
                        ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                }
            }
            catch { return null; }
        }

        // ---------- 托盘 ----------

        EventWaitHandle _showSignal;
        RegisteredWaitHandle _showWait;

        /// <summary>第二次双击 exe 时，把已经在跑（可能缩在托盘里）的窗口叫出来。</summary>
        public void AttachSecondInstanceSignal(Application app)
        {
            try
            {
                _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, App.ShowEventName);
                _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal, delegate
                {
                    app.Dispatcher.BeginInvoke(new Action(ShowFromTray));
                }, null, -1, false);
            }
            catch { }
        }

        public void ShowFromTray()
        {
            CancelMinimizeAnimation();
            HideMiniBar();
            bool playRestore = false;
            _deferRestoreAnimation = true;
            _restorePending = false;
            try
            {
                Show();
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;

                if (_store.Settings.Topmost)
                {
                    Topmost = false;
                    Topmost = true;
                }

                // 管理员权限下 Activate() 常常抢不到前台，用 AttachThreadInput 强行置前。
                // 这一步会阻塞 UI 线程几十毫秒，所以展开动画推迟到它完成后再启动。
                ForegroundHelper.Take(this);

                // 焦点给窗口本身，不要落到某个控件上（否则会画出虚线焦点框）
                try
                {
                    if (Keyboard.FocusedElement is FrameworkElement)
                    {
                        FrameworkElement fe = Keyboard.FocusedElement as FrameworkElement;
                        if (!(fe is TextBox)) Focus();
                    }
                }
                catch { }
            }
            finally
            {
                _deferRestoreAnimation = false;
                playRestore = _restorePending;
                _restorePending = false;
                // 抢前台和焦点处理完，再启动展开动画；从收起末帧的小画面第一帧平滑放大。
                if (playRestore && WindowState == WindowState.Normal && IsVisible)
                    PlayRestoreAnimation();
            }
        }

        // ---------- 常驻小球（托盘不可用时的兜底） ----------

        void ShowMiniBar()
        {
            if (_miniBar == null)
            {
                _miniBar = new MiniBar(Theme.Resolve(_store.Settings.Theme));
                _miniBar.ShowRequested += delegate { Dispatcher.BeginInvoke(new Action(RestoreFromMiniBar)); };
                _miniBar.ExitRequested += delegate { Dispatcher.BeginInvoke(new Action(ExitApp)); };
            }

            if (!_miniBar.IsVisible)
            {
                _miniBar.PlaceNear(WorkArea());
                _miniBar.Show();
            }
        }

        void HideMiniBar()
        {
            if (_miniBar != null && _miniBar.IsVisible) _miniBar.Hide();
        }

        public void RestoreFromMiniBar()
        {
            HideMiniBar();
            ShowFromTray();
        }

        /// <summary>小球是否在显示（自测用）。</summary>
        public bool MiniBarVisible
        {
            get { return _miniBar != null && _miniBar.IsVisible; }
        }

        public void CollapseToMiniBar()
        {
            SaveNow();
            ShowMiniBar();
            Hide();
        }

        void SetupTray()
        {
            _tray.Show("待办清单", _store.Settings.Topmost);
            // 左键 = 只显示（不切换）：连点不会把窗口又收起来，也不会出现"点了没反应"的错觉
            _tray.ShowRequested += delegate { Dispatcher.BeginInvoke(new Action(ShowFromTray)); };
            // 隐藏走右键菜单；全局快捷键是独立的显示/隐藏切换
            _tray.ToggleRequested += delegate { Dispatcher.BeginInvoke(new Action(ToggleWindowVisibility)); };
            _tray.IsMainVisible = delegate { return IsVisible; };
            _tray.ToggleTopmostRequested += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate { SetTopmost(!_store.Settings.Topmost); }));
            };
            _tray.ExitRequested += delegate { Dispatcher.BeginInvoke(new Action(ExitApp)); };

            if (!_tray.Available) StartTrayRetry();
        }

        /// <summary>
        /// 开机自启时程序可能比资源管理器先就绪：那时托盘还没建好，
        /// Shell_NotifyIcon 会被拒绝。之后 Explorer 会广播 TaskbarCreated，但
        /// 我们以管理员权限运行（完整性级别更高），中完整性进程的广播会被
        /// UIPI 拦掉、收不到——所以不能只靠广播，这里按 1.5 秒自己重试。
        /// 最多试 80 次（约 2 分钟），成功就停并刷新界面。
        /// </summary>
        void StartTrayRetry()
        {
            if (_trayRetryTimer != null) return;
            _trayRetries = 0;
            _trayRetryTimer = new DispatcherTimer();
            _trayRetryTimer.Interval = TimeSpan.FromMilliseconds(1500);
            _trayRetryTimer.Tick += delegate
            {
                _trayRetries++;
                _tray.ReShow();

                if (_tray.Available)
                {
                    _trayRetryTimer.Stop();
                    _trayRetryTimer = null;
                    Rebuild();          // 设置面板里"当前不可用"的提示跟着消失
                    Notify("托盘图标已就绪");
                    return;
                }

                if (_trayRetries >= 80)
                {
                    _trayRetryTimer.Stop();
                    _trayRetryTimer = null;
                }
            };
            _trayRetryTimer.Start();
        }

        /// <summary>自测用：托盘不可用时是否在自动重试。</summary>
        public bool TrayRetryActive
        {
            get { return _trayRetryTimer != null; }
        }

        /// <summary>自测用：托盘图标是否已注册成功。</summary>
        public bool TrayRegistered { get { return _tray.Available; } }

        /// <summary>自测用：重试的次数。</summary>
        public int TrayRetryCount { get { return _trayRetries; } }

        /// <summary>托盘是否真的挂上了（给界面显示状态用）。</summary>
        public bool TrayAvailable { get { return _tray.Available; } }

        public string TrayFailureText { get { return _tray.FailureText; } }

        void OnClosing(object sender, CancelEventArgs e)
        {
            CancelMinimizeAnimation();
            SaveNow();

            if (!_exiting && _store.Settings.CloseToTray)
            {
                if (_tray.Available)
                {
                    e.Cancel = true;          // 不退出，缩到托盘
                    Hide();
                    Notify("已缩到托盘 · 图标在任务栏右下角，可能要点 ^ 展开");
                    return;
                }

                // 托盘不可用：不能把窗口藏到找不到，改用屏幕角落的常驻小球
                e.Cancel = true;
                SaveNow();
                ShowMiniBar();
                Hide();
                Notify("已缩成角落小圆点（这台机器的通知区域拒绝了托盘图标）；点它就能回来");
                return;
            }

            _tray.Dispose();
            _hotkey.Unregister();
            if (_miniBar != null) _miniBar.Close();
        }

        public void ExitApp()
        {
            _exiting = true;
            Close();
        }

        // ---------- 不透明度 ----------

        public void SetWindowOpacity(double value)
        {
            if (value < 0.5) value = 0.5;
            if (value > 1.0) value = 1.0;
            _store.Settings.Opacity = value;
            ScheduleSave();
            Rebuild();
        }

        public void SetCloseToTray(bool on)
        {
            _store.Settings.CloseToTray = on;
            ScheduleSave();
            Rebuild();
            Notify(on ? "点关闭会缩到托盘" : "点关闭会退出程序");
        }

        /// <summary>重新挂一次托盘图标（Explorer 重启、或图标被折叠看不见时用）。</summary>
        public void RefreshTrayIcon()
        {
            _tray.ReShow();
            Rebuild();
            if (_tray.Available)
                Notify("已重新挂上托盘图标（在任务栏右下角，可能要点 ^ 展开）");
            else
                Notify(_tray.FailureText);
        }

        // ---------- 导出 / 导入 ----------

        public void ExportMarkdown()
        {
            Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog();
            dlg.Title = "导出为 Markdown";
            dlg.Filter = "Markdown 文件 (*.md)|*.md";
            dlg.FileName = "待办清单-" + DateTime.Now.ToString("yyyyMMdd") + ".md";
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                System.IO.File.WriteAllText(dlg.FileName,
                    Transfer.ToMarkdown(_store.Tasks, DateTime.Now), new UTF8Encoding(false));
                Notify("已导出：" + System.IO.Path.GetFileName(dlg.FileName));
            }
            catch (Exception ex)
            {
                Notify("导出失败：" + ex.Message);
            }
        }

        public void ExportCsv()
        {
            Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog();
            dlg.Title = "导出为 CSV";
            dlg.Filter = "CSV 文件 (*.csv)|*.csv";
            dlg.FileName = "待办清单-" + DateTime.Now.ToString("yyyyMMdd") + ".csv";
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                // 带 BOM，Excel 打开中文不乱码
                System.IO.File.WriteAllText(dlg.FileName, Transfer.ToCsv(_store.Tasks), new UTF8Encoding(true));
                Notify("已导出：" + System.IO.Path.GetFileName(dlg.FileName));
            }
            catch (Exception ex)
            {
                Notify("导出失败：" + ex.Message);
            }
        }

        public void ImportData()
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = "导入待办";
            dlg.Filter = "待办文件 (*.md;*.csv;*.txt)|*.md;*.csv;*.txt|所有文件 (*.*)|*.*";
            dlg.Multiselect = false;
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                string text = System.IO.File.ReadAllText(dlg.FileName, Encoding.UTF8);
                List<TaskItem> imported = Transfer.Parse(text);
                if (imported.Count == 0)
                {
                    Notify("没读到任何事项，检查一下文件格式");
                    return;
                }

                for (int i = 0; i < imported.Count; i++) _store.Tasks.Add(imported[i]);
                _state.FromTasks(_store.Tasks);
                SaveNow();
                Rebuild();
                Notify("已导入 " + imported.Count.ToString() + " 项");
            }
            catch (Exception ex)
            {
                Notify("导入失败：" + ex.Message);
            }
        }

        // ---------- 重复 ----------

        public void SetRepeat(TaskItem t, string mode)
        {
            string normalized = RepeatMode.Normalize(mode);
            if (normalized != RepeatMode.None && string.IsNullOrEmpty(t.SeriesId))
            {
                // 老数据里已经是重复事项的：先按旧的"规则 + 标题"把同系列记录一起迁过来；
                // 新开启重复的：直接分一个新的系列标识（同名的新任务互不合并）
                if (t.Repeats) EnsureRepeatSeries(t);
                else t.SeriesId = Guid.NewGuid().ToString("N");
            }
            t.Repeat = normalized;
            ScheduleSave();
            Rebuild();
            Notify(t.Repeats ? ("重复：" + RepeatMode.Name(t.Repeat) + "（完成后自动排下一次）") : "已取消重复");
        }

        /// <summary>
        /// 给还没有系列标识的重复事项补一个；旧存档里"同重复规则 + 同标题"的重复事项
        /// （含更早的已完成记录）视为同一个系列，一起迁到新标识上。
        /// 调用时 t.Repeat 必须是它原来的重复规则（SetRepeat 要在改规则之前调用）。
        /// </summary>
        void EnsureRepeatSeries(TaskItem t)
        {
            if (!t.Repeats || !string.IsNullOrEmpty(t.SeriesId)) return;
            string sid = Guid.NewGuid().ToString("N");
            for (int i = 0; i < _store.Tasks.Count; i++)
            {
                TaskItem o = _store.Tasks[i];
                if (string.IsNullOrEmpty(o.SeriesId) && o.Repeats &&
                    o.Repeat == t.Repeat && o.Title == t.Title)
                    o.SeriesId = sid;
            }
            // t 可能还没在 _store.Tasks 里（例如刚导入或自测直接构造）：保证它自己也拿到
            if (string.IsNullOrEmpty(t.SeriesId)) t.SeriesId = sid;
        }

        // ---------- 拖动窗口 ----------

        const double HeaderHeight = 54.0;
        const double DragThreshold = 3.0;

        bool _dragArmed;
        bool _dragging;
        bool _endingDrag;
        System.Windows.Point _dragStartCursor;
        double _dragStartLeft, _dragStartTop;

        void HookWindowDrag()
        {
            _holder.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                // 上一次拖动若没走到正常收尾，捕获可能还挂在 _holder 上（WPF 会把窗口内所有
                // 鼠标事件都发给捕获元素：按钮全点不动、窗口还能拖，点别的窗口才恢复）。
                // 新的按下说明上一轮手势已经结束；此刻并不在拖动中，先把残留捕获放掉。
                if (_holder.IsMouseCaptured && !_dragging)
                {
                    Diag("stale capture cleared on mouse down");
                    _holder.ReleaseMouseCapture();
                }
                bool canDrag = CanStartDrag(e.GetPosition(_holder), e.ClickCount, e.OriginalSource as DependencyObject);
                Diag("down canDrag=" + canDrag + " clickCount=" + e.ClickCount +
                     " src=" + (e.OriginalSource == null ? "null" : e.OriginalSource.GetType().Name) +
                     " captured=" + _holder.IsMouseCaptured);
                if (!canDrag) return;

                _dragArmed = true;
                _dragging = false;
                _dragStartCursor = CursorPos.ScreenDip(this);
                _dragStartLeft = UiLeft;
                _dragStartTop = UiTop;
            };

            _holder.PreviewMouseMove += delegate(object s, MouseEventArgs e)
            {
                if (!_dragArmed) return;
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    Diag("move: LeftButton=" + e.LeftButton + " -> cancel drag (dragging was " + _dragging +
                         ", captured=" + _holder.IsMouseCaptured + ")");
                    // 走 EndDrag：它会把还拿在手里的鼠标捕获放掉。旧写法只清了 _dragging，
                    // 等真正的 mouse up 到达时 EndDrag 见 _dragging 已 false 就跳过
                    // ReleaseMouseCapture()，捕获从此永远挂在 _holder 上。
                    EndDrag();
                    return;
                }

                System.Windows.Point cur = CursorPos.ScreenDip(this);
                double dx = cur.X - _dragStartCursor.X;
                double dy = cur.Y - _dragStartCursor.Y;

                if (!_dragging)
                {
                    if (Math.Abs(dx) < DragThreshold && Math.Abs(dy) < DragThreshold) return;
                    _dragging = true;
                    _holder.CaptureMouse();
                    Diag("drag start captured=" + _holder.IsMouseCaptured);
                }

                System.Windows.Point target = SnapToEdges(_dragStartLeft + dx, _dragStartTop + dy, UiWidth, UiHeight, WorkArea(), SnapDistance);
                ApplyDragTarget(target);
            };

            _holder.PreviewMouseLeftButtonUp += delegate
            {
                Diag("up dragging=" + _dragging + " captured=" + _holder.IsMouseCaptured);
                EndDrag();
            };
            _holder.LostMouseCapture += delegate
            {
                Diag("lost capture dragging=" + _dragging);
                EndDrag();
            };
        }

        void ApplyDragTarget(System.Windows.Point target)
        {
            if (HostIsExpanded)
            {
                // 承载窗口与可见内容一起平移；透明并集/可见内容的相对位置保持不变。
                double ddx = target.X - _normalLeft;
                double ddy = target.Y - _normalTop;
                _normalLeft = target.X;
                _normalTop = target.Y;
                _hostLeft += ddx;
                _hostTop += ddy;
                _currentLeft = target.X;
                _currentTop = target.Y;
                Left = _hostLeft;
                Top = _hostTop;
            }
            else
            {
                Left = target.X;
                Top = target.Y;
            }
        }

        void EndDrag()
        {
            if (_endingDrag) return;
            _endingDrag = true;
            try
            {
                _dragArmed = false;
                _dragging = false;
                // 只要还拿着捕获就放开，不能以 _dragging 为条件：拖动途中被判为“已松手”的
                // 分支会把 _dragging 置回 false，旧写法从此不再释放捕获——所有按钮的鼠标
                // 事件都被重定向给 _holder 而失效，但窗口还能拖（拖拽逻辑也在 _holder 上）。
                if (_holder.IsMouseCaptured) _holder.ReleaseMouseCapture();
            }
            finally { _endingDrag = false; }
            Diag("EndDrag capturedNow=" + _holder.IsMouseCaptured);
        }

        const double SnapDistance = 14.0;

        /// <summary>当前窗口所在显示器的工作区（DIP）。</summary>
        public Rect WorkArea()
        {
            try
            {
                System.Windows.Forms.Screen scr = CurrentScreen();
                System.Drawing.Rectangle wa = scr.WorkingArea;      // 设备像素
                return ToDip(new Rect(wa.Left, wa.Top, wa.Width, wa.Height));
            }
            catch
            {
                return SystemParameters.WorkArea;
            }
        }

        Rect ToDip(Rect pixelRect)
        {
            try
            {
                System.Windows.PresentationSource src = System.Windows.PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    Matrix m = src.CompositionTarget.TransformFromDevice;
                    Point p = m.Transform(new Point(pixelRect.X, pixelRect.Y));
                    Point q = m.Transform(new Point(pixelRect.Right, pixelRect.Bottom));
                    return new Rect(p, q);
                }
            }
            catch { }
            return pixelRect;
        }

        /// <summary>贴边吸附：靠近工作区边缘（含四角）时对齐过去。纯函数，便于测试。</summary>
        public static System.Windows.Point SnapToEdges(double left, double top, double width, double height, Rect work, double dist)
        {
            double x = left, y = top;

            if (Math.Abs(left - work.Left) <= dist) x = work.Left;
            else if (Math.Abs(work.Right - (left + width)) <= dist) x = work.Right - width;

            if (Math.Abs(top - work.Top) <= dist) y = work.Top;
            else if (Math.Abs(work.Bottom - (top + height)) <= dist) y = work.Bottom - height;

            return new System.Windows.Point(x, y);
        }

        /// <summary>
        /// 这个按下是否应该开始拖动：
        /// 只在标题栏那一条、按钮等标记了 nodrag 的地方不拖、双击让给改名、面板打开时不拖。
        /// </summary>
        public bool CanStartDrag(System.Windows.Point contentPoint, int clickCount, DependencyObject source)
        {
            if (clickCount == 2) return false;                        // 双击是改名
            if (_state.ShowSettings || _state.SettingsTask != null) return false;
            if (contentPoint.Y > HeaderHeight) return false;          // 只认标题栏
            if (HasNoDragTag(source)) return false;                   // 窗口控制按钮
            return true;
        }

        /// <summary>窗口控制按钮、齿轮等标记了 nodrag 的地方不触发拖动。</summary>
        public static bool HasNoDragTag(DependencyObject node)
        {
            while (node != null)
            {
                FrameworkElement fe = node as FrameworkElement;
                if (fe != null && fe.Tag as string == "nodrag") return true;
                node = System.Windows.Media.VisualTreeHelper.GetParent(node);
            }
            return false;
        }

        // ---------- 轻提示 ----------

        public void Notify(string text)
        {
            ShowToast(text, null);
        }

        void ShowToast(string text, Action onClick)
        {
            if (_toast == null) return;
            _toastText.Text = text;
            _toastAction = onClick;
            _toast.Cursor = onClick != null ? Cursors.Hand : Cursors.Arrow;
            _toast.IsHitTestVisible = onClick != null;
            _toast.Opacity = 1;

            if (_toastTimer == null)
            {
                _toastTimer = new DispatcherTimer();
                _toastTimer.Interval = TimeSpan.FromSeconds(3);
                _toastTimer.Tick += delegate
                {
                    _toastTimer.Stop();
                    HideToast();
                };
            }
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        void HideToast()
        {
            if (_toast != null) _toast.Opacity = 0;
            _toastAction = null;
        }

        void ArmConfirmTimeout()        {
            if (_confirmTimer == null)
            {
                _confirmTimer = new DispatcherTimer();
                _confirmTimer.Interval = TimeSpan.FromSeconds(4);
                _confirmTimer.Tick += delegate
                {
                    _confirmTimer.Stop();
                    if (_state.ConfirmClear)
                    {
                        _state.ConfirmClear = false;
                        Rebuild();
                    }
                };
            }
            _confirmTimer.Stop();
            _confirmTimer.Start();
        }

        static string Shorten(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Length <= 12) return s;
            return s.Substring(0, 12) + "…";
        }

        // ---------- 存盘 ----------

        void ScheduleSave()
        {
            if (_saveTimer == null) return;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        void RememberBounds()
        {
            if (WindowState != WindowState.Normal) return;
            if (_minimizing || _restoring || _minimizeHeld) return;
            _store.Settings.X = UiLeft;
            _store.Settings.Y = UiTop;
            ScheduleSave();
        }

        void SaveNow()
        {
            // 一旦展开过动画承载窗口，真实 HWND 就一直是透明并集；
            // 存盘必须用正常窗口的位置和高度，不能把并集尺寸写进去。
            if (_normalWidth > 0 && _normalHeight > 0)
            {
                _store.Settings.X = _normalLeft;
                _store.Settings.Y = _normalTop;
                _store.Settings.H = _normalHeight - Gap * 2;
            }
            else
            {
                _store.Settings.X = Left;
                _store.Settings.Y = Top;
                _store.Settings.H = Height - Gap * 2;
            }
            _store.Save();
            CheckStorage();
        }

        /// <summary>存盘出问题必须让人看见，不能再静默吞掉。</summary>
        void CheckStorage()
        {
            string err = Store.LastSaveError;
            if (err == null) return;
            if (err == _reportedSaveError) return;
            _reportedSaveError = err;
            ShowToast("保存失败：" + err + " · 数据只在内存里", null);
        }

        void ShowStorageNotices()
        {
            if (_autostartProblem != null)
            {
                Notify(_autostartProblem);
                _autostartProblem = null;
                return;
            }
            if (!_tray.Available && _store.Settings.CloseToTray)
            {
                Notify(_tray.FailureText + "；关窗口会缩成屏幕角落的小圆点");
            }
            else if (Store.LastLoadNote != null) Notify(Store.LastLoadNote);
            else if (Store.UsedFallback) Notify("存档位置：" + Store.DirPath + "（默认位置不可写，已自动换到这里）");
            else CheckStorage();
        }

        // ---------- 系统配色变化 ----------

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            IntPtr handle = new WindowInteropHelper(this).Handle;
            EnsureTaskbarMinimize(handle);
            DisableDwmTransitions(handle);
            HwndSource src = HwndSource.FromHwnd(handle);
            if (src != null) src.AddHook(WndProc);

            _hotkey.Attach(handle);
            ApplyHotkey(false);
        }

        void ApplyHotkey(bool notify)
        {
            HotkeyDef def = HotkeyDef.Parse(_store.Settings.Hotkey);
            bool ok = _hotkey.Register(def);
            if (!ok)
            {
                if (notify) Notify("快捷键「" + def.Text + "」被占用，可以在设置里换一个");
                else Notify("快捷键「" + def.Text + "」被别的程序占用，可在设置里更换");
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterWindowMessage(string message);

        static readonly int TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>
        /// 收起 / 展开动画完全由自己播（WPF 缩放 + 任务栏按钮锚点）。禁用 DWM 原生的最小化 /
        /// 恢复过渡，否则自定义收拢结束后系统还会再播一段「飞向任务栏」，竖向看起来像分开的两段。
        /// </summary>
        static void DisableDwmTransitions(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int on = 1;
                DwmSetWindowAttribute(hwnd, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref on, sizeof(int));
            }
            catch { }
        }

        /// <summary>
        /// WindowStyle=None 的无边框窗口默认没有 WS_MINIMIZEBOX，
        /// 任务栏会因此不把「点击当前窗口的按钮」当成最小化。补上这个样式即可恢复系统行为；
        /// 窗口没有非客户区，所以不会出现额外的系统标题栏或按钮。
        /// </summary>
        static void EnsureTaskbarMinimize(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            const int GWL_STYLE = -16;
            const int WS_MINIMIZEBOX = 0x00020000;
            int style = GetWindowLong(hwnd, GWL_STYLE);
            if ((style & WS_MINIMIZEBOX) != 0) return;
            SetWindowLong(hwnd, GWL_STYLE, style | WS_MINIMIZEBOX);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_SETTINGCHANGE = 0x001A;
            const int WM_SYSCOMMAND = 0x0112;
            const int SC_MINIMIZE = 0xF020;
            const int SC_RESTORE = 0xF120;

            if (msg == GlobalHotkey.WM_HOTKEY)
            {
                ToggleWindowVisibility();
                handled = true;
                return IntPtr.Zero;
            }
            int sysCommand = (int)(wParam.ToInt64() & 0xFFF0);
            if (msg == WM_SYSCOMMAND && sysCommand == SC_MINIMIZE)
            {
                // 任务栏点击当前窗口、系统菜单最小化都先播收起动画，播放完再真正最小化。
                handled = true;
                BeginMinimizeAnimation();
                return IntPtr.Zero;
            }
            if (msg == WM_SYSCOMMAND && sysCommand == SC_RESTORE)
            {
                // 动画还没播完就被恢复（例如再次点击任务栏）：立刻把外观还原，再交给系统恢复。
                CancelMinimizeAnimation();
            }
            if (msg == TaskbarCreatedMessage && TaskbarCreatedMessage != 0)
            {
                // Explorer 重启了：托盘图标重新挂上
                if (_tray != null) _tray.ReShow();
            }
            if (msg == WM_SETTINGCHANGE && _store.Settings.Theme == "system")
            {
                Rebuild();
            }
            return IntPtr.Zero;
        }

        /// <summary>全局快捷键：显示 / 隐藏。</summary>
        /// <summary>自测用：直接走一次显示/隐藏切换。</summary>
        public void ToggleForTest()
        {
            ToggleWindowVisibility();
        }

        void ToggleWindowVisibility()
        {
            // 只看"是不是显示着"，不看是不是当前活动窗口。
            // 之前多加了 IsActive 判断：窗口在后台时第一次按键只会把它激活，
            // 得按第二次才隐藏 —— 就是"没选中软件时要摁两次"的原因。
            if (IsVisible && WindowState != WindowState.Minimized)
            {
                CancelMinimizeAnimation();
                // 托盘可用就缩到托盘，不可用就缩成小球，别让它藏得没影
                if (_tray.Available)
                {
                    Hide();
                }
                else
                {
                    CollapseToMiniBar();
                }
                return;
            }

            HideMiniBar();
            ShowFromTray();
        }
    }
}
