using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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

        public AppState State { get { return _state; } }

        /// <summary>给自测用的只读入口。</summary>
        public Settings CurrentSettings { get { return _store.Settings; } }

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

            Grid shell = new Grid();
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
                Rebuild();
                ShowStorageNotices();
            };
            PreviewKeyDown += OnKeyDown;
            LocationChanged += delegate { RememberBounds(); };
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
                _resizeStartH = Height;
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
                Height = h;
                _store.Settings.H = h - Gap * 2;
                if (_root != null) _root.Height = h - Gap * 2;
            };
            grip.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                grip.ReleaseMouseCapture();
                e.Handled = true;
                ScheduleSave();
            };
            return grip;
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
            double w = Width - Gap * 2;
            double h = Height - Gap * 2;
            if (w < 200) w = UiBuilderBaseWidth;
            if (h < 200) h = 680;

            _root = builder.Build(th, w, h);
            _holder.Child = _root;

            DropShadowEffect sh = new DropShadowEffect();
            sh.Color = Colors.Black;
            sh.BlurRadius = 26;
            sh.ShadowDepth = 8;
            sh.Direction = 270;
            sh.Opacity = th.Dark ? 0.55 : 0.18;
            _holder.Effect = sh;

            _toast.Background = th.Dark ? Theme.B("#22E9EEF7") : Theme.B("#F2FFFFFF");
            _toastText.Foreground = th.Dark ? Theme.B("#E9EEF7") : Theme.B("#161B24");
            _toast.BorderBrush = th.Border;
            _toast.BorderThickness = new Thickness(1);

            _input = builder.PendingInput;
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

        public void MinimizeApp()
        {
            WindowState = WindowState.Minimized;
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
            HideMiniBar();
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;

            if (_store.Settings.Topmost)
            {
                Topmost = false;
                Topmost = true;
            }

            // 管理员权限下 Activate() 常常抢不到前台，用 AttachThreadInput 强行置前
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
        System.Windows.Point _dragStartCursor;
        double _dragStartLeft, _dragStartTop;

        void HookWindowDrag()
        {
            _holder.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (!CanStartDrag(e.GetPosition(_holder), e.ClickCount, e.OriginalSource as DependencyObject)) return;

                _dragArmed = true;
                _dragging = false;
                _dragStartCursor = CursorPos.ScreenDip(this);
                _dragStartLeft = Left;
                _dragStartTop = Top;
            };

            _holder.PreviewMouseMove += delegate(object s, MouseEventArgs e)
            {
                if (!_dragArmed) return;
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    _dragArmed = false;
                    _dragging = false;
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
                }

                System.Windows.Point target = SnapToEdges(_dragStartLeft + dx, _dragStartTop + dy, Width, Height, WorkArea(), SnapDistance);
                Left = target.X;
                Top = target.Y;
            };

            _holder.PreviewMouseLeftButtonUp += delegate
            {
                EndDrag();
            };
            _holder.LostMouseCapture += delegate
            {
                EndDrag();
            };
        }

        void EndDrag()
        {
            if (_dragging && _holder.IsMouseCaptured) _holder.ReleaseMouseCapture();
            _dragArmed = false;
            _dragging = false;
        }

        const double SnapDistance = 14.0;

        /// <summary>当前窗口所在显示器的工作区（DIP）。</summary>
        public Rect WorkArea()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                System.Windows.Forms.Screen scr = System.Windows.Forms.Screen.FromHandle(hwnd);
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
            _store.Settings.X = Left;
            _store.Settings.Y = Top;
            ScheduleSave();
        }

        void SaveNow()
        {
            _store.Settings.X = Left;
            _store.Settings.Y = Top;
            _store.Settings.H = Height - Gap * 2;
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

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_SETTINGCHANGE = 0x001A;

            if (msg == GlobalHotkey.WM_HOTKEY)
            {
                ToggleWindowVisibility();
                handled = true;
                return IntPtr.Zero;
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
