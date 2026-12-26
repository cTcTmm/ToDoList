using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FocusTodo
{
    /// <summary>界面把用户操作回调给宿主（MainWindow），自己不改数据。</summary>
    public interface IUiHost
    {
        AppState State { get; }
        void Rebuild();
        void SetTab(string tab);
        void SetSort(string sort);
        void SetTopmost(bool on);
        void ToggleComplete(TaskItem t);
        void ToggleCollapse(TaskItem t);
        void SetImportance(TaskItem t, int level);
        void ToggleSub(TaskItem t, SubTask s);
        void DeleteSub(TaskItem t, SubTask s);
        void DeleteTask(TaskItem t);
        void Restore(TaskItem t);
        void ClearDone();
        void BeginAddTask();
        void CancelEdit();
        void CommitAddTask(string title);
        void BeginEditTitle(TaskItem t);
        void CommitEditTitle(TaskItem t, string title);
        void DeleteDoneTask(TaskItem t);
        void OpenSettings();
        void CloseSettings();
        void SetTheme(string mode);
        void SetAutostart(bool on);
        void BeginHotkeyCapture();
        void OpenDataFolder();
        void OpenTaskSettings(TaskItem t);
        void CloseTaskSettings();
        void SetDeadline(TaskItem t, string date);
        void OpenSubSettings(TaskItem parent, SubTask s);
        void SetSubDeadline(TaskItem parent, SubTask s, string date);
        void BeginEditSubTitle(TaskItem parent, SubTask s);
        void CommitEditSubTitle(TaskItem parent, SubTask s, string title);
        void ShiftCalMonth(int months);
        void SetRepeat(TaskItem t, string mode);
        void SetCloseToTray(bool on);
        void RefreshTrayIcon();
        void SetWindowOpacity(double value);
        void ExportMarkdown();
        void ExportCsv();
        void ImportData();
        void BeginAddSub(TaskItem t);
        void CommitAddSub(TaskItem t, string title);
        void MinimizeApp();
        void CloseApp();
        void Notify(string text);
    }

    /// <summary>
    /// 界面构建器：数据 -> 视觉树。每次状态变化整棵重建，
    /// 因为列表规模很小，重建比增量同步更不容易出 bug。
    /// </summary>
    public sealed class UiBuilder
    {
        readonly IUiHost H;
        public TextBox PendingInput;
        public FrameworkElement PendingEditor;
        public bool PendingSelectAll;

        public UiBuilder(IUiHost host) { H = host; }

        AppState S { get { return H.State; } }

        static GridLength Auto() { return GridLength.Auto; }
        static GridLength Star() { return new GridLength(1, GridUnitType.Star); }
        static ColumnDefinition Col(GridLength w) { return new ColumnDefinition { Width = w }; }
        static RowDefinition Row(GridLength h) { return new RowDefinition { Height = h }; }

        public static TextBlock T(string text, double size, Brush fg)
        {
            TextBlock t = new TextBlock();
            t.Text = text;
            t.FontFamily = Theme.FontMain;
            t.FontSize = size;
            t.Foreground = fg;
            t.TextWrapping = TextWrapping.NoWrap;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            return t;
        }

        public static TextBlock TE(string text, double size, Brush fg, FontWeight w)
        {
            TextBlock t = T(text, size, fg);
            t.FontWeight = w;
            return t;
        }

        public static TextBlock Ico(string glyph, double size, Brush fg)
        {
            TextBlock t = new TextBlock();
            t.Text = glyph;
            t.FontFamily = Theme.FontIcon;
            t.FontSize = size;
            t.Foreground = fg;
            t.TextWrapping = TextWrapping.NoWrap;
            return t;
        }

        static StackPanel HStack()
        {
            return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        }

        static void Clickable(FrameworkElement e, Action onClick)
        {
            e.Cursor = Cursors.Hand;
            e.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs a)
            {
                a.Handled = true;
                onClick();
            };
        }

        static Color ColorOf(Brush b)
        {
            SolidColorBrush s = b as SolidColorBrush;
            return s != null ? s.Color : Colors.Transparent;
        }

        // ---------- 主构建 ----------

        public Border Build(Theme th, double w, double h)
        {
            Border root = new Border();
            root.Width = w;
            root.Height = h;
            root.CornerRadius = new CornerRadius(14);
            root.Background = th.WindowBg;
            root.BorderBrush = th.Border;
            root.BorderThickness = new Thickness(1);

            Grid g = new Grid();
            g.RowDefinitions.Add(Row(Auto()));
            g.RowDefinitions.Add(Row(Auto()));
            g.RowDefinitions.Add(Row(Auto()));
            g.RowDefinitions.Add(Row(Star()));
            g.RowDefinitions.Add(Row(Auto()));

            FrameworkElement header = BuildHeader(th);
            Grid.SetRow(header, 0);
            g.Children.Add(header);

            FrameworkElement tabs = BuildTabs(th);
            Grid.SetRow(tabs, 1);
            g.Children.Add(tabs);

            FrameworkElement toolbar = BuildToolbar(th);
            Grid.SetRow(toolbar, 2);
            g.Children.Add(toolbar);

            FrameworkElement list = BuildList(th);
            Grid.SetRow(list, 3);
            g.Children.Add(list);

            FrameworkElement footer = BuildFooter(th);
            Grid.SetRow(footer, 4);
            g.Children.Add(footer);

            root.Child = g;

            if (S.SettingsTask != null)
            {
                FrameworkElement panel = BuildTaskSettings(th, w, h);
                Grid.SetRowSpan(panel, 5);
                Panel.SetZIndex(panel, 11);
                g.Children.Add(panel);
            }
            else if (S.ShowSettings)
            {
                FrameworkElement panel = BuildSettings(th, w, h);
                Grid.SetRowSpan(panel, 5);
                Panel.SetZIndex(panel, 10);
                g.Children.Add(panel);
            }

            return root;
        }

        // ---------- 顶栏 ----------

        FrameworkElement BuildHeader(Theme th)
        {
            Grid g = new Grid();
            g.Height = 54;
            g.Margin = new Thickness(16, 0, 9, 0);
            g.ColumnDefinitions.Add(Col(Auto()));
            g.ColumnDefinitions.Add(Col(Star()));
            g.ColumnDefinitions.Add(Col(Auto()));

            Border logo = new Border();
            logo.Width = 24;
            logo.Height = 24;
            logo.CornerRadius = new CornerRadius(7);
            logo.VerticalAlignment = VerticalAlignment.Center;
            LinearGradientBrush lg = new LinearGradientBrush();
            lg.StartPoint = new Point(0, 0);
            lg.EndPoint = new Point(1, 1);
            lg.GradientStops.Add(new GradientStop(Color.FromRgb(0x5B, 0x8C, 0xFF), 0));
            lg.GradientStops.Add(new GradientStop(Color.FromRgb(0x7C, 0x6C, 0xFF), 1));
            logo.Background = lg;
            TextBlock lc = Ico("\uE73E", 11, Brushes.White);
            lc.HorizontalAlignment = HorizontalAlignment.Center;
            lc.VerticalAlignment = VerticalAlignment.Center;
            logo.Child = lc;
            Grid.SetColumn(logo, 0);
            g.Children.Add(logo);

            StackPanel titleBox = new StackPanel();
            titleBox.Orientation = Orientation.Vertical;
            titleBox.VerticalAlignment = VerticalAlignment.Center;
            titleBox.Margin = new Thickness(9, 0, 0, 0);
            TextBlock title = TE("待办清单", 13.5, th.TextPrimary, FontWeights.SemiBold);
            titleBox.Children.Add(title);
            Grid.SetColumn(titleBox, 1);
            g.Children.Add(titleBox);

            StackPanel ctl = HStack();
            ctl.HorizontalAlignment = HorizontalAlignment.Right;

            Border pin = IconButton(th, "\uE718", 12,
                S.Topmost ? th.Accent : th.TextSecondary,
                S.Topmost ? th.AccentSoft : Brushes.Transparent, 26);
            pin.ToolTip = S.Topmost ? "已置顶，点击取消" : "置顶到所有窗口上方";
            pin.Tag = "nodrag";
            Clickable(pin, delegate { H.SetTopmost(!S.Topmost); });
            ctl.Children.Add(pin);

            Border gear = IconButton(th, "\uE713", 11.5, th.TextSecondary, Brushes.Transparent, 26);
            gear.Margin = new Thickness(2, 0, 0, 0);
            gear.ToolTip = "设置（开机启动、快捷键）";
            gear.Tag = "nodrag";
            Clickable(gear, delegate { H.OpenSettings(); });
            ctl.Children.Add(gear);

            Border min = IconButton(th, "\uE921", 10, th.TextSecondary, Brushes.Transparent, 26);
            min.Margin = new Thickness(2, 0, 0, 0);
            min.ToolTip = "最小化";
            min.Tag = "nodrag";
            Clickable(min, delegate { H.MinimizeApp(); });
            ctl.Children.Add(min);

            Border close = IconButton(th, "\uE8BB", 9.5, th.TextSecondary, Brushes.Transparent, 26);
            close.Margin = new Thickness(2, 0, 0, 0);
            close.ToolTip = "关闭";
            close.Tag = "nodrag";
            Clickable(close, delegate { H.CloseApp(); });
            ctl.Children.Add(close);

            Grid.SetColumn(ctl, 2);
            g.Children.Add(ctl);

            return g;
        }

        Border IconButton(Theme th, string glyph, double size, Brush fg, Brush bg, double box)
        {
            Border b = new Border();
            b.Width = box;
            b.Height = box;
            b.CornerRadius = new CornerRadius(7);
            b.Background = bg;
            b.VerticalAlignment = VerticalAlignment.Center;
            TextBlock t = Ico(glyph, size, fg);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            b.Child = t;
            return b;
        }

        // ---------- 分段标签 ----------

        FrameworkElement BuildTabs(Theme th)
        {
            Border host = new Border();
            host.Height = 32;
            host.Margin = new Thickness(16, 0, 16, 0);
            host.CornerRadius = new CornerRadius(9);
            host.Background = th.ChipBg;
            host.BorderBrush = th.BorderSoft;
            host.BorderThickness = new Thickness(1);

            Grid g = new Grid();
            g.ColumnDefinitions.Add(Col(Star()));
            g.ColumnDefinitions.Add(Col(Star()));

            bool todoActive = S.Tab == "todo";
            Border c0 = TabCell(th, "待办", S.Todo.Count, todoActive);
            Clickable(c0, delegate { H.SetTab("todo"); });
            Grid.SetColumn(c0, 0);
            g.Children.Add(c0);

            Border c1 = TabCell(th, "已完成", S.Done.Count, !todoActive);
            Clickable(c1, delegate { H.SetTab("done"); });
            Grid.SetColumn(c1, 1);
            g.Children.Add(c1);

            host.Child = g;
            return host;
        }

        Border TabCell(Theme th, string label, int count, bool active)
        {
            Border cell = new Border();
            cell.CornerRadius = new CornerRadius(7);
            cell.Margin = new Thickness(2);
            cell.Background = active ? (th.Dark ? th.PillActive : th.Surface) : Brushes.Transparent;

            StackPanel sp = HStack();
            sp.HorizontalAlignment = HorizontalAlignment.Center;
            TextBlock lbl = TE(label, 12, active ? th.TextPrimary : th.TextSecondary,
                active ? FontWeights.SemiBold : FontWeights.Normal);
            sp.Children.Add(lbl);
            TextBlock cnt = T(count.ToString(), 10.5, active ? th.Accent : th.TextTertiary);
            cnt.Margin = new Thickness(6, 0, 0, 0);
            sp.Children.Add(cnt);
            cell.Child = sp;
            return cell;
        }

        // ---------- 工具条 ----------

        FrameworkElement BuildToolbar(Theme th)
        {
            Grid g = new Grid();
            g.Height = 30;
            g.Margin = new Thickness(16, 10, 16, 2);
            g.ColumnDefinitions.Add(Col(Auto()));
            g.ColumnDefinitions.Add(Col(Star()));
            g.ColumnDefinitions.Add(Col(Auto()));

            if (S.Tab == "todo")
            {
                StackPanel left = HStack();
                TextBlock lbl = T("排序", 10.5, th.TextTertiary);
                lbl.Margin = new Thickness(0, 0, 8, 0);
                left.Children.Add(lbl);

                Border c1 = Chip(th, "时间", S.Sort == "time");
                c1.ToolTip = "按截止日期排序：离到期越近越靠前；没有截止日期的按添加时间排序";
                Clickable(c1, delegate { H.SetSort("time"); });
                left.Children.Add(c1);

                Border c2 = Chip(th, "重要度", S.Sort == "priority");
                c2.Margin = new Thickness(6, 0, 0, 0);
                c2.ToolTip = "按重要度排序，高级在前";
                Clickable(c2, delegate { H.SetSort("priority"); });
                left.Children.Add(c2);

                Grid.SetColumn(left, 0);
                g.Children.Add(left);
            }
            else
            {
                string doneHint = "按完成时间 · 最近在前";
                if (S.HiddenDone > 0) doneHint += " · 重复事项只显示最近一次";
                TextBlock left = T(doneHint, 10.5, th.TextTertiary);
                left.VerticalAlignment = VerticalAlignment.Center;
                if (S.HiddenDone > 0)
                    left.ToolTip = "重复事项更早的 " + S.HiddenDone.ToString() + " 条完成记录已收起（并未删除；恢复或删除最近一条后会显示上一条）";
                Grid.SetColumn(left, 0);
                g.Children.Add(left);
            }

            if (S.Tab == "todo")
            {
                Border add = NewButton(th);
                add.ToolTip = "新建待办（Ctrl+N）";
                Clickable(add, delegate { H.BeginAddTask(); });
                Grid.SetColumn(add, 2);
                add.HorizontalAlignment = HorizontalAlignment.Right;
                g.Children.Add(add);
            }
            else
            {
                bool confirming = S.ConfirmClear;
                Border clear = new Border();
                clear.CornerRadius = new CornerRadius(7);
                clear.Padding = new Thickness(8, 4, 8, 4);
                clear.BorderBrush = confirming ? th.Danger : th.Border;
                clear.BorderThickness = new Thickness(1);
                clear.VerticalAlignment = VerticalAlignment.Center;
                clear.HorizontalAlignment = HorizontalAlignment.Right;
                clear.Background = confirming ? Theme.WithAlpha(ColorOf(th.Danger), th.Dark ? (byte)40 : (byte)22) : Brushes.Transparent;
                clear.Child = T(confirming ? "确认清空？" : "清空已完成", 10.5, confirming ? th.Danger : th.TextTertiary);
                clear.ToolTip = confirming ? "再点一次将永久删除所有已完成事项" : "把已完成的事项全部删除";
                Clickable(clear, delegate { H.ClearDone(); });
                Grid.SetColumn(clear, 2);
                g.Children.Add(clear);
            }

            return g;
        }

        Border Chip(Theme th, string text, bool active)
        {
            Border b = new Border();
            b.CornerRadius = new CornerRadius(7);
            b.Padding = new Thickness(9, 4, 9, 4);
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Background = active ? th.AccentSoft : Brushes.Transparent;
            b.BorderBrush = active ? th.AccentStroke : th.Border;
            b.BorderThickness = new Thickness(1);
            TextBlock t = TE(text, 10.5, active ? th.Accent : th.TextSecondary,
                active ? FontWeights.SemiBold : FontWeights.Normal);
            b.Child = t;
            return b;
        }

        Border NewButton(Theme th)
        {
            Border b = new Border();
            b.CornerRadius = new CornerRadius(8);
            b.Padding = new Thickness(9, 4, 11, 4);
            b.VerticalAlignment = VerticalAlignment.Center;
            LinearGradientBrush lg = new LinearGradientBrush();
            lg.StartPoint = new Point(0, 0);
            lg.EndPoint = new Point(1, 1);
            lg.GradientStops.Add(new GradientStop(Color.FromRgb(0x5B, 0x8C, 0xFF), 0));
            lg.GradientStops.Add(new GradientStop(Color.FromRgb(0x7C, 0x6C, 0xFF), 1));
            b.Background = lg;

            StackPanel sp = HStack();
            sp.HorizontalAlignment = HorizontalAlignment.Center;
            sp.Children.Add(Ico("\uE710", 9, Brushes.White));
            TextBlock t = TE("新建", 10.5, Brushes.White, FontWeights.SemiBold);
            t.Margin = new Thickness(5, 0, 0, 0);
            sp.Children.Add(t);
            b.Child = sp;
            return b;
        }

        // ---------- 列表 ----------

        FrameworkElement BuildList(Theme th)
        {
            StackPanel sp = new StackPanel();
            sp.Margin = new Thickness(16, 2, 16, 10);

            if (S.Tab == "todo")
            {
                if (S.AddingTask) sp.Children.Add(NewTaskInput(th));

                List<TaskItem> list = S.SortedTodo();
                for (int i = 0; i < list.Count; i++)
                {
                    Border card = TaskCard(th, list[i]);
                    card.Margin = new Thickness(0, 0, 0, 8);
                    sp.Children.Add(card);
                }

                if (list.Count == 0 && !S.AddingTask)
                    sp.Children.Add(EmptyState(th, "还没有待办", "点右上角「新建」，或按 Ctrl+N"));
            }
            else
            {
                List<TaskItem> list = S.SortedDone();
                for (int i = 0; i < list.Count; i++)
                {
                    Border card = DoneCard(th, list[i]);
                    card.Margin = new Thickness(0, 0, 0, 8);
                    sp.Children.Add(card);
                }
                if (list.Count == 0)
                    sp.Children.Add(EmptyState(th, "还没有已完成的事", "在待办页勾选圆圈，完成的事项会来这里"));
            }

            ScrollViewer sv = new ScrollViewer();
            sv.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            // 不让它抢键盘焦点：否则窗口被激活（比如按全局快捷键）时，
            // WPF 会把焦点交给它并画一圈虚线焦点框，看起来像个莫名的虚线框
            sv.Focusable = false;
            sv.FocusVisualStyle = null;
            sv.Content = sp;

            // 底部渐隐：滚动时卡片不会硬生生被切掉
            Grid wrap = new Grid();
            wrap.Children.Add(sv);
            Border fade = new Border();
            fade.Height = 26;
            fade.VerticalAlignment = VerticalAlignment.Bottom;
            fade.IsHitTestVisible = false;
            LinearGradientBrush lb = new LinearGradientBrush();
            lb.StartPoint = new Point(0.5, 0);
            lb.EndPoint = new Point(0.5, 1);
            lb.GradientStops.Add(new GradientStop(Theme.WithAlpha(ColorOf(th.WindowBg), 0).Color, 0));
            lb.GradientStops.Add(new GradientStop(ColorOf(th.WindowBg), 1));
            fade.Background = lb;
            wrap.Children.Add(fade);

            return wrap;
        }

        FrameworkElement EmptyState(Theme th, string title, string sub)
        {
            StackPanel sp = new StackPanel();
            sp.Margin = new Thickness(0, 42, 0, 0);
            sp.HorizontalAlignment = HorizontalAlignment.Center;

            TextBlock t = T(title, 12.5, th.TextSecondary);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            TextBlock d = T(sub, 10.5, th.TextTertiary);
            d.HorizontalAlignment = HorizontalAlignment.Center;
            d.Margin = new Thickness(0, 6, 0, 0);
            d.TextWrapping = TextWrapping.Wrap;
            d.TextAlignment = TextAlignment.Center;

            sp.Children.Add(t);
            sp.Children.Add(d);
            return sp;
        }

        // ---------- 新建待办输入行 ----------

        FrameworkElement NewTaskInput(Theme th)
        {
            Border box = new Border();
            box.CornerRadius = new CornerRadius(11);
            box.Background = th.Surface;
            box.BorderBrush = th.Accent;
            box.BorderThickness = new Thickness(1);
            box.Padding = new Thickness(12, 11, 12, 11);
            box.Margin = new Thickness(0, 0, 0, 8);

            Grid g = new Grid();
            g.ColumnDefinitions.Add(Col(Auto()));
            g.ColumnDefinitions.Add(Col(Star()));

            Border dot = new Border();
            dot.Width = 18;
            dot.Height = 18;
            dot.CornerRadius = new CornerRadius(9);
            dot.BorderBrush = th.CircleStroke;
            dot.BorderThickness = new Thickness(1.4);
            dot.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(dot, 0);
            g.Children.Add(dot);

            Grid holder = new Grid();
            holder.Margin = new Thickness(9, 0, 0, 0);
            holder.VerticalAlignment = VerticalAlignment.Center;

            TextBlock ph = T("写一条待办，回车或点空白保存", 12.8, th.TextTertiary);
            ph.IsHitTestVisible = false;
            holder.Children.Add(ph);

            TextBox tb = NewInput(th, 12.8);
            tb.TextChanged += delegate { ph.Visibility = tb.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
            tb.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    string v = tb.Text.Trim();
                    if (v.Length == 0) H.CancelEdit();
                    else H.CommitAddTask(v);
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    H.CancelEdit();
                }
            };
            // 点空白处（失去焦点）也保存，不必非得回车
            tb.LostFocus += delegate
            {
                string v = tb.Text.Trim();
                if (v.Length == 0) H.CancelEdit();
                else H.CommitAddTask(v);
            };
            holder.Children.Add(tb);

            Grid.SetColumn(holder, 1);
            g.Children.Add(holder);

            box.Child = g;
            PendingInput = tb;
            PendingEditor = box;
            return box;
        }

        TextBox NewInput(Theme th, double size)
        {
            TextBox tb = new TextBox();
            tb.FontFamily = Theme.FontMain;
            tb.FontSize = size;
            tb.Foreground = th.TextPrimary;
            tb.CaretBrush = th.Accent;
            tb.Background = Brushes.Transparent;
            tb.BorderThickness = new Thickness(0);
            tb.Padding = new Thickness(0);
            tb.Margin = new Thickness(0);
            tb.BorderBrush = Brushes.Transparent;
            tb.VerticalContentAlignment = VerticalAlignment.Center;
            tb.AcceptsReturn = false;
            tb.SelectionBrush = th.Accent;
            return tb;
        }

        // ---------- 待办卡片 ----------

        Border TaskCard(Theme th, TaskItem t)
        {
            bool hasSubs = t.Subs.Count > 0;
            // 没有具体工作时不谈"收纳"，直接常驻添加入口，避免找不到入口
            bool expanded = hasSubs ? !t.Collapsed : true;
            bool late = t.IsOverdue;

            Border card = new Border();
            card.CornerRadius = new CornerRadius(11);
            card.Background = th.Surface;
            card.BorderThickness = new Thickness(1);
            if (late)
            {
                // 到截止日了：整条用红色示意，优先级高于重要度配色
                card.BorderBrush = Theme.WithAlpha(ColorOf(th.Danger), th.Dark ? (byte)150 : (byte)110);
                card.Background = th.Dark ? Theme.B("#1F1719") : Theme.B("#FFF7F6");
            }
            else
            {
                card.BorderBrush = t.Importance >= 4
                    ? Theme.WithAlpha(Theme.LevelColor(t.Importance), th.Dark ? (byte)85 : (byte)55)
                    : th.Border;
            }
            card.Padding = new Thickness(12, 10, 10, 11);

            Grid g = new Grid();
            g.RowDefinitions.Add(Row(Auto()));
            g.RowDefinitions.Add(Row(Auto()));
            g.RowDefinitions.Add(Row(Auto()));

            Grid head = new Grid();
            head.ColumnDefinitions.Add(Col(Auto()));   // 圆圈
            head.ColumnDefinitions.Add(Col(Star()));   // 标题
            head.ColumnDefinitions.Add(Col(Auto()));   // 2/3
            head.ColumnDefinitions.Add(Col(Auto()));   // 设置
            head.ColumnDefinitions.Add(Col(Auto()));   // 收纳
            head.ColumnDefinitions.Add(Col(Auto()));   // 删除

            FrameworkElement circle = Circle(th, t);
            circle.HorizontalAlignment = HorizontalAlignment.Left;
            circle.ToolTip = t.Locked
                ? ("还有 " + (t.Subs.Count - t.SubDone).ToString() + " 项子任务未完成")
                : "勾选完成";
            Clickable(circle, delegate
            {
                if (t.Locked)
                {
                    int left = t.Subs.Count - t.SubDone;
                    H.Notify("还需完成 " + left.ToString() + " 项子任务才能勾选整条");
                }
                else H.ToggleComplete(t);
            });
            Grid.SetColumn(circle, 0);
            head.Children.Add(circle);

            // 标题区：双击就地改名
            Border titleWrap = new Border();
            titleWrap.Background = Brushes.Transparent;
            titleWrap.VerticalAlignment = VerticalAlignment.Center;
            titleWrap.Margin = new Thickness(9, 0, 6, 0);

            if (S.EditingTitle == t)
            {
                TextBox tb = NewInput(th, 12.6);
                tb.Text = t.Title;
                tb.KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.Key == Key.Enter)
                    {
                        e.Handled = true;
                        H.CommitEditTitle(t, tb.Text);
                    }
                    else if (e.Key == Key.Escape)
                    {
                        e.Handled = true;
                        H.CancelEdit();
                    }
                };
                tb.LostFocus += delegate { H.CommitEditTitle(t, tb.Text); };

                // 正在改名的样子要看得出来：强调色底 + 描边
                Border box = new Border();
                box.CornerRadius = new CornerRadius(6);
                box.Background = th.AccentSoft;
                box.BorderBrush = th.Accent;
                box.BorderThickness = new Thickness(1);
                box.Padding = new Thickness(4, 1, 4, 1);
                box.Child = tb;
                titleWrap.Child = box;
                PendingInput = tb;
                PendingEditor = box;
                PendingSelectAll = true;
            }
            else
            {
                TextBlock title = T(t.Title, 12.8, late ? th.Danger : th.TextPrimary);
                title.ToolTip = t.Title + "\n双击可改名";
                titleWrap.Child = title;
                titleWrap.ToolTip = title.ToolTip;
                titleWrap.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    if (e.ClickCount == 2)
                    {
                        e.Handled = true;
                        H.BeginEditTitle(t);
                    }
                };
            }

            Grid.SetColumn(titleWrap, 1);
            head.Children.Add(titleWrap);

            if (t.Subs.Count > 0)
            {
                TextBlock prog = T(t.SubDone.ToString() + "/" + t.Subs.Count.ToString(), 9.5, th.TextTertiary);
                prog.VerticalAlignment = VerticalAlignment.Center;
                prog.Margin = new Thickness(0, 0, 3, 0);
                Grid.SetColumn(prog, 2);
                head.Children.Add(prog);
            }

            // 事项设置：常驻显示，点了打开这条自己的设置（目前是截止日期）
            Border gear = new Border();
            gear.Width = 18;
            gear.Height = 18;
            gear.CornerRadius = new CornerRadius(5);
            gear.VerticalAlignment = VerticalAlignment.Center;
            gear.Margin = new Thickness(0, 0, 3, 0);
            gear.Background = S.SettingsTask == t ? th.AccentSoft : Brushes.Transparent;
            gear.Opacity = 0.9;
            TextBlock gg = Ico("\uE713", 9.5, S.SettingsTask == t ? th.Accent : th.TextSecondary);
            gg.HorizontalAlignment = HorizontalAlignment.Center;
            gg.VerticalAlignment = VerticalAlignment.Center;
            gear.Child = gg;
            gear.ToolTip = "这条的设置（截止日期）";
            Clickable(gear, delegate { H.OpenTaskSettings(t); });
            Grid.SetColumn(gear, 3);
            head.Children.Add(gear);

            // 收纳按钮：只有真的有多项具体工作时才需要
            if (hasSubs)
            {
                Border chev = new Border();
                chev.Width = 20;
                chev.Height = 20;
                chev.CornerRadius = new CornerRadius(6);
                chev.Background = th.Dark ? th.SurfaceHover : th.ChipBg;
                chev.VerticalAlignment = VerticalAlignment.Center;
                TextBlock cg = Ico("\uE70D", 8.5, th.TextTertiary);
                cg.HorizontalAlignment = HorizontalAlignment.Center;
                cg.VerticalAlignment = VerticalAlignment.Center;
                if (expanded)
                {
                    cg.RenderTransform = new RotateTransform(180);
                    cg.RenderTransformOrigin = new Point(0.5, 0.5);
                }
                chev.Child = cg;
                chev.ToolTip = expanded ? "收起具体工作" : "展开具体工作（收纳）";
                Clickable(chev, delegate { H.ToggleCollapse(t); });
                Grid.SetColumn(chev, 4);
                head.Children.Add(chev);
            }

            // 删除：默认隐形，鼠标移到卡片上才出现
            Border del = new Border();
            del.Width = 18;
            del.Height = 18;
            del.CornerRadius = new CornerRadius(5);
            del.VerticalAlignment = VerticalAlignment.Center;
            del.Margin = new Thickness(4, 0, 0, 0);
            del.Opacity = 0;
            del.IsHitTestVisible = false;
            TextBlock dg = Ico("\uE74D", 8.5, th.TextTertiary);
            dg.HorizontalAlignment = HorizontalAlignment.Center;
            dg.VerticalAlignment = VerticalAlignment.Center;
            del.Child = dg;
            del.ToolTip = "删除这条";
            Clickable(del, delegate { H.DeleteTask(t); });
            Grid.SetColumn(del, 5);
            head.Children.Add(del);

            card.MouseEnter += delegate
            {
                del.Opacity = 1;
                del.IsHitTestVisible = true;
            };
            card.MouseLeave += delegate
            {
                del.Opacity = 0;
                del.IsHitTestVisible = false;
            };

            Grid.SetRow(head, 0);
            g.Children.Add(head);

            // 元信息行
            Grid meta = new Grid();
            meta.Margin = new Thickness(27, 6, 2, 0);
            meta.ColumnDefinitions.Add(Col(Star()));
            meta.ColumnDefinitions.Add(Col(Auto()));

            StackPanel lm = HStack();
            lm.Children.Add(LevelBars(th, t));
            TextBlock lvl = T(Theme.LevelName(t.Importance), 9.5,
                t.Importance >= 4 ? Theme.FromColor(Theme.LevelColor(t.Importance)) : th.TextTertiary);
            lvl.Margin = new Thickness(6, 0, 0, 0);
            lvl.VerticalAlignment = VerticalAlignment.Center;
            lvl.ToolTip = "点击色条调整重要度";
            lm.Children.Add(lvl);

            string dl = t.Deadlinetext;
            if (dl != null)
            {
                TextBlock sep = T("·", 9.5, th.TextTertiary);
                sep.Margin = new Thickness(6, 0, 0, 0);
                lm.Children.Add(sep);

                TextBlock dtx = TE(dl, 9.5, late ? th.Danger : th.TextSecondary,
                    late ? FontWeights.SemiBold : FontWeights.Normal);
                dtx.Margin = new Thickness(5, 0, 0, 0);
                dtx.VerticalAlignment = VerticalAlignment.Center;
                dtx.ToolTip = "截止日期：" + t.Deadline + "（点一下可修改）";
                dtx.Cursor = Cursors.Hand;
                dtx.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                {
                    e.Handled = true;
                    H.OpenTaskSettings(t);
                };
                lm.Children.Add(dtx);
            }

            // 子项到期冒泡到父项：折叠着也能看见为什么红
            string dueSubs = t.DueSubText;
            if (dueSubs != null)
            {
                TextBlock sep2 = T("·", 9.5, th.TextTertiary);
                sep2.Margin = new Thickness(6, 0, 0, 0);
                lm.Children.Add(sep2);

                TextBlock subDue = TE(dueSubs, 9.5, th.Danger, FontWeights.SemiBold);
                subDue.Margin = new Thickness(5, 0, 0, 0);
                subDue.VerticalAlignment = VerticalAlignment.Center;
                subDue.ToolTip = "底下有具体工作已经到期（展开可以看到是哪一条）";
                subDue.Cursor = Cursors.Hand;
                subDue.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                {
                    e.Handled = true;
                    if (t.Collapsed) H.ToggleCollapse(t);
                };
                lm.Children.Add(subDue);
            }

            string rep = t.RepeatText;
            if (rep != null)
            {
                TextBlock sep3 = T("·", 9.5, th.TextTertiary);
                sep3.Margin = new Thickness(6, 0, 0, 0);
                lm.Children.Add(sep3);

                TextBlock rtx = T(rep, 9.5, th.TextTertiary);
                rtx.Margin = new Thickness(5, 0, 0, 0);
                rtx.VerticalAlignment = VerticalAlignment.Center;
                rtx.ToolTip = "重复事项：完成后会自动排下一次";
                lm.Children.Add(rtx);
            }

            Grid.SetColumn(lm, 0);
            meta.Children.Add(lm);

            TextBlock stamp = T(t.CreatedText, 9.5, th.TextTertiary);
            stamp.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(stamp, 1);
            meta.Children.Add(stamp);

            Grid.SetRow(meta, 1);
            g.Children.Add(meta);

            if (expanded)
            {
                FrameworkElement panel = SubPanel(th, t);
                Grid.SetRow(panel, 2);
                g.Children.Add(panel);
            }

            card.Child = g;
            return card;
        }

        FrameworkElement LevelBars(Theme th, TaskItem t)
        {
            StackPanel sp = HStack();
            for (int i = 1; i <= 5; i++)
            {
                int lvl = i;

                Border bar = new Border();
                bar.Width = 12;
                bar.Height = 4;
                bar.CornerRadius = new CornerRadius(2);
                bar.HorizontalAlignment = HorizontalAlignment.Left;
                bar.VerticalAlignment = VerticalAlignment.Center;
                bar.Background = i <= t.Importance ? Theme.FromColor(Theme.LevelColor(t.Importance)) : th.Track;

                // 外面套一层大一点的命中区，鼠标不用瞄那么准
                Border hit = new Border();
                hit.Width = 16;
                hit.Height = 18;
                hit.Background = Brushes.Transparent;
                hit.Cursor = Cursors.Hand;
                hit.ToolTip = "设为「" + Theme.LevelName(lvl) + "」";
                hit.Child = bar;
                hit.MouseEnter += delegate { bar.Height = 7; };
                hit.MouseLeave += delegate { bar.Height = 4; };
                hit.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                {
                    e.Handled = true;
                    H.SetImportance(t, lvl);
                };

                sp.Children.Add(hit);
            }
            return sp;
        }

        FrameworkElement SubPanel(Theme th, TaskItem t)
        {
            bool hasSubs = t.Subs.Count > 0;

            Border panel = new Border();
            panel.BorderBrush = th.BorderSoft;
            panel.BorderThickness = hasSubs ? new Thickness(0, 1, 0, 0) : new Thickness(0);
            panel.Margin = hasSubs ? new Thickness(0, 9, 0, 0) : new Thickness(0, 5, 0, 0);
            panel.Padding = hasSubs ? new Thickness(0, 6, 0, 0) : new Thickness(0);

            StackPanel sp = new StackPanel();
            sp.Margin = new Thickness(27, 0, 2, 0);

            // 到期的具体工作排在前面
            List<SubTask> ordered = AppState.SortedSubs(t.Subs);
            for (int i = 0; i < ordered.Count; i++)
            {
                SubTask s = ordered[i];
                bool sLate = s.IsOverdue && !s.Done;   // 做完的不再标红
                bool editingThis = S.EditingSubTitle == s;

                Grid row = new Grid();
                row.Height = 27;
                // 整行都要能命中，否则鼠标从文字移到垃圾桶的空隙时会判定"离开"，
                // 垃圾桶瞬间隐藏，于是永远点不到。
                row.Background = Brushes.Transparent;
                row.ColumnDefinitions.Add(Col(Auto()));   // 勾选
                row.ColumnDefinitions.Add(Col(Star()));   // 标题
                row.ColumnDefinitions.Add(Col(Auto()));   // 截止
                row.ColumnDefinitions.Add(Col(Auto()));   // 齿轮
                row.ColumnDefinitions.Add(Col(Auto()));   // 删除

                Border c = new Border();
                c.Width = 14;
                c.Height = 14;
                c.CornerRadius = new CornerRadius(7);
                c.BorderThickness = new Thickness(1.3);
                c.BorderBrush = s.Done ? th.Accent : (sLate ? th.Danger : th.CircleStroke);
                c.Background = s.Done ? th.Accent : Brushes.Transparent;
                c.VerticalAlignment = VerticalAlignment.Center;
                c.ToolTip = s.Done ? "标记为未完成" : "标记为完成";
                if (s.Done)
                {
                    TextBlock ck = Ico("\uE73E", 6.5, Brushes.White);
                    ck.HorizontalAlignment = HorizontalAlignment.Center;
                    ck.VerticalAlignment = VerticalAlignment.Center;
                    c.Child = ck;
                }
                Clickable(c, delegate { H.ToggleSub(t, s); });
                Grid.SetColumn(c, 0);
                row.Children.Add(c);

                // 标题：双击就地改名
                Border titleBox = new Border();
                titleBox.Background = Brushes.Transparent;
                titleBox.VerticalAlignment = VerticalAlignment.Center;
                titleBox.Margin = new Thickness(9, 0, 4, 0);

                if (editingThis)
                {
                    TextBox stb = NewInput(th, 11.6);
                    stb.Text = s.Title;
                    stb.KeyDown += delegate(object s2, KeyEventArgs e)
                    {
                        if (e.Key == Key.Enter)
                        {
                            e.Handled = true;
                            H.CommitEditSubTitle(t, s, stb.Text);
                        }
                        else if (e.Key == Key.Escape)
                        {
                            e.Handled = true;
                            H.CancelEdit();
                        }
                    };
                    stb.LostFocus += delegate { H.CommitEditSubTitle(t, s, stb.Text); };

                    Border ibox = new Border();
                    ibox.CornerRadius = new CornerRadius(5);
                    ibox.Background = th.AccentSoft;
                    ibox.BorderBrush = th.Accent;
                    ibox.BorderThickness = new Thickness(1);
                    ibox.Padding = new Thickness(4, 0, 4, 0);
                    ibox.Child = stb;
                    titleBox.Child = ibox;
                    PendingInput = stb;
                    PendingEditor = ibox;
                    PendingSelectAll = true;
                }
                else
                {
                    TextBlock txt = T(s.Title, 11.6,
                        s.Done ? th.TextTertiary : (sLate ? th.Danger : th.TextSecondary));
                    txt.VerticalAlignment = VerticalAlignment.Center;
                    txt.ToolTip = s.Title + "\n双击可改名";
                    if (s.Done) txt.TextDecorations = TextDecorations.Strikethrough;
                    titleBox.Child = txt;
                    titleBox.ToolTip = txt.ToolTip;
                    titleBox.MouseLeftButtonDown += delegate(object s2, MouseButtonEventArgs e)
                    {
                        if (e.ClickCount == 2)
                        {
                            e.Handled = true;
                            H.BeginEditSubTitle(t, s);
                        }
                    };
                }
                Grid.SetColumn(titleBox, 1);
                row.Children.Add(titleBox);

                // 截止日期文案（点了打开这条具体工作的设置）
                string st = s.Deadlinetext;
                if (st != null)
                {
                    TextBlock sdtx = TE(st, 9.2, sLate ? th.Danger : th.TextTertiary,
                        sLate ? FontWeights.SemiBold : FontWeights.Normal);
                    sdtx.VerticalAlignment = VerticalAlignment.Center;
                    sdtx.Margin = new Thickness(0, 0, 4, 0);
                    sdtx.ToolTip = "截止 " + s.Deadline + "（点一下可改）";
                    sdtx.Cursor = Cursors.Hand;
                    sdtx.MouseLeftButtonUp += delegate(object s2, MouseButtonEventArgs e)
                    {
                        e.Handled = true;
                        H.OpenSubSettings(t, s);
                    };
                    Grid.SetColumn(sdtx, 2);
                    row.Children.Add(sdtx);
                }

                Border sgear = new Border();
                sgear.Width = 16;
                sgear.Height = 16;
                sgear.CornerRadius = new CornerRadius(4);
                sgear.VerticalAlignment = VerticalAlignment.Center;
                bool gearActive = S.SettingsSub == s && S.SettingsTask == t;
                sgear.Background = gearActive ? th.AccentSoft : Brushes.Transparent;
                sgear.Opacity = 0.55;
                TextBlock ggi = Ico("\uE713", 8.5, gearActive ? th.Accent : th.TextTertiary);
                ggi.HorizontalAlignment = HorizontalAlignment.Center;
                ggi.VerticalAlignment = VerticalAlignment.Center;
                sgear.Child = ggi;
                sgear.ToolTip = "这条具体工作的截止日期";
                Clickable(sgear, delegate { H.OpenSubSettings(t, s); });
                Grid.SetColumn(sgear, 3);
                row.Children.Add(sgear);

                Border sdel = new Border();
                sdel.Width = 18;
                sdel.Height = 18;
                sdel.CornerRadius = new CornerRadius(5);
                sdel.Opacity = 0.35;          // 常驻淡显：看得见、也随时点得到
                sdel.VerticalAlignment = VerticalAlignment.Center;
                sdel.Cursor = Cursors.Hand;
                TextBlock sdg = Ico("\uE74D", 8, th.TextTertiary);
                sdg.HorizontalAlignment = HorizontalAlignment.Center;
                sdg.VerticalAlignment = VerticalAlignment.Center;
                sdel.Child = sdg;
                sdel.ToolTip = "删除这条具体工作";
                Clickable(sdel, delegate { H.DeleteSub(t, s); });
                Grid.SetColumn(sdel, 4);
                row.Children.Add(sdel);

                row.MouseEnter += delegate { sdel.Opacity = 1; sgear.Opacity = 1; };
                row.MouseLeave += delegate { sdel.Opacity = 0.35; sgear.Opacity = 0.55; };

                sp.Children.Add(row);
            }

            if (S.EditingSub == t)
            {
                Grid row = new Grid();
                row.Height = 26;
                row.ColumnDefinitions.Add(Col(Auto()));
                row.ColumnDefinitions.Add(Col(Star()));

                Border dot = new Border();
                dot.Width = 14;
                dot.Height = 14;
                dot.CornerRadius = new CornerRadius(7);
                dot.BorderBrush = th.Accent;
                dot.BorderThickness = new Thickness(1.3);
                dot.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(dot, 0);
                row.Children.Add(dot);

                Grid holder = new Grid();
                holder.Margin = new Thickness(9, 0, 0, 0);
                holder.VerticalAlignment = VerticalAlignment.Center;

                TextBlock ph = T("这条待办要做什么？回车添加", 11.6, th.TextTertiary);
                ph.IsHitTestVisible = false;
                holder.Children.Add(ph);

                TextBox tb = NewInput(th, 11.6);
                tb.TextChanged += delegate { ph.Visibility = tb.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
                tb.KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.Key == Key.Enter)
                    {
                        e.Handled = true;
                        string v = tb.Text.Trim();
                        if (v.Length == 0) H.CancelEdit();
                        else H.CommitAddSub(t, v);
                    }
                    else if (e.Key == Key.Escape)
                    {
                        e.Handled = true;
                        H.CancelEdit();
                    }
                };
                tb.LostFocus += delegate
                {
                    string v = tb.Text.Trim();
                    if (v.Length == 0) H.CancelEdit();
                    else H.CommitAddSub(t, v);
                };
                holder.Children.Add(tb);
                Grid.SetColumn(holder, 1);
                row.Children.Add(holder);

                sp.Children.Add(row);
                PendingInput = tb;
                PendingEditor = row;
            }
            else
            {
                Grid addRow = new Grid();
                addRow.Height = hasSubs ? 24 : 22;
                addRow.Background = Brushes.Transparent;
                StackPanel addSp = HStack();
                Brush addFg = hasSubs ? th.TextTertiary : th.TextSecondary;
                addSp.Children.Add(Ico("\uE710", 8, addFg));
                TextBlock addTxt = T("添加具体工作", 10.8, addFg);
                addTxt.Margin = new Thickness(7, 0, 0, 0);
                addSp.Children.Add(addTxt);
                addRow.Children.Add(addSp);
                Clickable(addRow, delegate { H.BeginAddSub(t); });
                addRow.ToolTip = "给这条待办加一项具体工作（子任务）";
                sp.Children.Add(addRow);
            }

            if (t.Locked)
            {
                Grid hint = new Grid();
                hint.Margin = new Thickness(0, 2, 0, 0);
                StackPanel hs = HStack();
                TextBlock lk = Ico("\uE72E", 8.5, th.Warning);
                lk.VerticalAlignment = VerticalAlignment.Center;
                hs.Children.Add(lk);
                int left = t.Subs.Count - t.SubDone;
                TextBlock ht = T("还需完成 " + left.ToString() + " 项子任务才能勾选整条", 9.8, th.Warning);
                ht.Margin = new Thickness(6, 0, 0, 0);
                hs.Children.Add(ht);
                hint.Children.Add(hs);
                sp.Children.Add(hint);
            }

            panel.Child = sp;
            return panel;
        }

        FrameworkElement Circle(Theme th, TaskItem t)
        {
            double size = 18;
            if (t.Completed)
            {
                Border b = new Border();
                b.Width = size;
                b.Height = size;
                b.CornerRadius = new CornerRadius(size / 2);
                b.Background = th.Accent;
                TextBlock ck = Ico("\uE73E", 8.5, Brushes.White);
                ck.HorizontalAlignment = HorizontalAlignment.Center;
                ck.VerticalAlignment = VerticalAlignment.Center;
                b.Child = ck;
                return b;
            }
            if (t.Locked) return Ring(th, size, t.Progress);

            Border nb = new Border();
            nb.Width = size;
            nb.Height = size;
            nb.CornerRadius = new CornerRadius(size / 2);
            nb.BorderThickness = new Thickness(1.4);
            nb.BorderBrush = th.CircleStroke;
            nb.Background = Brushes.Transparent;
            return nb;
        }

        FrameworkElement Ring(Theme th, double size, double ratio)
        {
            Grid g = new Grid();
            g.Width = size;
            g.Height = size;
            g.Background = Brushes.Transparent;

            Ellipse track = new Ellipse();
            track.StrokeThickness = 1.9;
            track.Stroke = th.Track;
            g.Children.Add(track);

            if (ratio > 0.002)
            {
                double th2 = 1.9;
                double r = (size - th2) / 2.0;
                Point center = new Point(size / 2.0, size / 2.0);
                double a0 = -90.0 * Math.PI / 180.0;
                double a1 = (-90.0 + 360.0 * Math.Min(ratio, 0.995)) * Math.PI / 180.0;
                Point p0 = new Point(center.X + r * Math.Cos(a0), center.Y + r * Math.Sin(a0));
                Point p1 = new Point(center.X + r * Math.Cos(a1), center.Y + r * Math.Sin(a1));

                PathFigure fig = new PathFigure();
                fig.StartPoint = p0;
                fig.IsClosed = false;
                fig.IsFilled = false;
                ArcSegment seg = new ArcSegment();
                seg.Point = p1;
                seg.Size = new Size(r, r);
                seg.SweepDirection = SweepDirection.Clockwise;
                seg.IsLargeArc = ratio > 0.5;
                fig.Segments.Add(seg);
                PathGeometry pg = new PathGeometry();
                pg.Figures.Add(fig);

                Path arc = new Path();
                arc.Data = pg;
                arc.Stroke = th.Accent;
                arc.StrokeThickness = th2;
                arc.StrokeStartLineCap = PenLineCap.Round;
                arc.StrokeEndLineCap = PenLineCap.Round;
                g.Children.Add(arc);
            }
            return g;
        }

        // ---------- 已完成卡片 ----------

        Border DoneCard(Theme th, TaskItem t)
        {
            Border card = new Border();
            card.CornerRadius = new CornerRadius(11);
            card.Background = th.SurfaceAlt;
            card.BorderBrush = th.BorderSoft;
            card.BorderThickness = new Thickness(1);
            card.Padding = new Thickness(12, 10, 10, 11);

            Grid g = new Grid();
            g.RowDefinitions.Add(Row(Auto()));
            g.RowDefinitions.Add(Row(Auto()));

            Grid head = new Grid();
            head.ColumnDefinitions.Add(Col(Auto()));
            head.ColumnDefinitions.Add(Col(Star()));
            head.ColumnDefinitions.Add(Col(Auto()));
            head.ColumnDefinitions.Add(Col(Auto()));

            Border circle = new Border();
            circle.Width = 18;
            circle.Height = 18;
            circle.CornerRadius = new CornerRadius(9);
            circle.Background = th.Dark ? Theme.B("#24304A") : Theme.B("#DCE6FB");
            TextBlock ck = Ico("\uE73E", 8.5, th.Accent);
            ck.HorizontalAlignment = HorizontalAlignment.Center;
            ck.VerticalAlignment = VerticalAlignment.Center;
            circle.Child = ck;
            Grid.SetColumn(circle, 0);
            head.Children.Add(circle);

            TextBlock title = T(t.Title, 12.8, th.TextSecondary);
            title.TextDecorations = TextDecorations.Strikethrough;
            title.Margin = new Thickness(9, 0, 8, 0);
            title.VerticalAlignment = VerticalAlignment.Center;
            title.ToolTip = t.Title;
            Grid.SetColumn(title, 1);
            head.Children.Add(title);

            Border restore = new Border();
            restore.CornerRadius = new CornerRadius(7);
            restore.BorderBrush = th.Border;
            restore.BorderThickness = new Thickness(1);
            restore.Padding = new Thickness(8, 3, 8, 3);
            restore.VerticalAlignment = VerticalAlignment.Center;
            restore.Background = th.Dark ? Brushes.Transparent : th.Surface;
            restore.Child = T("恢复", 10.2, th.TextSecondary);
            restore.ToolTip = "恢复到待办（子任务完成状态保留）";
            Clickable(restore, delegate { H.Restore(t); });
            Grid.SetColumn(restore, 2);
            head.Children.Add(restore);

            // 单独删除这一条：鼠标移上去才出现
            Border del = new Border();
            del.Width = 18;
            del.Height = 18;
            del.CornerRadius = new CornerRadius(5);
            del.VerticalAlignment = VerticalAlignment.Center;
            del.Margin = new Thickness(6, 0, 0, 0);
            del.Opacity = 0;
            del.IsHitTestVisible = false;
            TextBlock dg = Ico("\uE74D", 8.5, th.TextTertiary);
            dg.HorizontalAlignment = HorizontalAlignment.Center;
            dg.VerticalAlignment = VerticalAlignment.Center;
            del.Child = dg;
            del.ToolTip = "从已完成里彻底删除这条";
            Clickable(del, delegate { H.DeleteDoneTask(t); });
            Grid.SetColumn(del, 3);
            head.Children.Add(del);

            card.MouseEnter += delegate
            {
                del.Opacity = 1;
                del.IsHitTestVisible = true;
            };
            card.MouseLeave += delegate
            {
                del.Opacity = 0;
                del.IsHitTestVisible = false;
            };

            Grid.SetRow(head, 0);
            g.Children.Add(head);

            string metaText = "完成于 " + t.CompletedText;
            if (t.Subs.Count > 0)
                metaText = metaText + "  ·  " + t.Subs.Count.ToString() + "/" + t.Subs.Count.ToString() + " 子任务";

            TextBlock meta = T(metaText, 9.5, th.TextTertiary);
            meta.Margin = new Thickness(27, 5, 0, 0);
            Grid.SetRow(meta, 1);
            g.Children.Add(meta);

            card.Child = g;
            return card;
        }

        // ---------- 单条事项的设置 ----------

        FrameworkElement BuildTaskSettings(Theme th, double w, double h)
        {
            TaskItem t = S.SettingsTask;
            SubTask sub = S.SettingsSub;
            bool isSub = sub != null;

            string current = isSub ? (sub.Deadline ?? "") : (t.Deadline ?? "");
            Action<string> apply = delegate(string v)
            {
                if (isSub) H.SetSubDeadline(t, sub, v);
                else H.SetDeadline(t, v);
            };

            Grid layer = new Grid();
            // 主卡片有 1px 边框且圆角在边框内侧；遮罩按边框内的可用区域铺满，
            // 不能比内区更大（否则会被布局裁成方角），再配合 backdrop 的圆角收边。
            layer.Width = w - 2;
            layer.Height = h - 2;

            Border backdrop = new Border();
            backdrop.Background = Theme.B("#A6000000");
            // 遮罩要跟着主卡片的圆角收边，否则会把四个圆角填成直角，像给窗口外面又套了个方框。
            backdrop.CornerRadius = new CornerRadius(13);
            backdrop.MouseLeftButtonUp += delegate { H.CloseTaskSettings(); };
            layer.Children.Add(backdrop);

            Border card = new Border();
            card.CornerRadius = new CornerRadius(13);
            card.Background = th.Surface;
            card.BorderBrush = th.Border;
            card.BorderThickness = new Thickness(1);
            card.Margin = new Thickness(18, 0, 18, 0);
            card.VerticalAlignment = VerticalAlignment.Center;
            card.Padding = new Thickness(14, 12, 14, 13);
            card.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; };
            layer.Children.Add(card);

            StackPanel sp = new StackPanel();

            Grid top = new Grid();
            top.ColumnDefinitions.Add(Col(Star()));
            top.ColumnDefinitions.Add(Col(Auto()));
            TextBlock t1 = TE(isSub ? "具体工作的截止日期" : "这条的设置", 12.5, th.TextPrimary, FontWeights.SemiBold);
            t1.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(t1, 0);
            top.Children.Add(t1);
            Border close = IconButton(th, "\uE8BB", 9.5, th.TextSecondary, Brushes.Transparent, 22);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.ToolTip = "关闭";
            Clickable(close, delegate { H.CloseTaskSettings(); });
            Grid.SetColumn(close, 1);
            top.Children.Add(close);
            sp.Children.Add(top);

            string ctxText = isSub ? (t.Title + " › " + sub.Title) : t.Title;
            TextBlock ctx = T(ctxText, 10.3, th.TextSecondary);
            ctx.Margin = new Thickness(0, 2, 0, 0);
            ctx.TextTrimming = TextTrimming.CharacterEllipsis;
            sp.Children.Add(ctx);

            sp.Children.Add(Separator(th));

            // 截止日期
            TextBlock lbl = T("截止日期", 11.6, th.TextPrimary);
            sp.Children.Add(lbl);
            TextBlock sub2 = T("留空＝没有截止日期；到了这一天起整条标红", 9.2, th.TextTertiary);
            sub2.Margin = new Thickness(0, 2, 0, 6);
            sub2.TextWrapping = TextWrapping.Wrap;
            sp.Children.Add(sub2);

            Border inputBox = new Border();
            inputBox.CornerRadius = new CornerRadius(7);
            inputBox.BorderThickness = new Thickness(1);
            inputBox.BorderBrush = th.Accent;
            inputBox.Background = th.AccentSoft;
            inputBox.Padding = new Thickness(9, 5, 9, 5);

            Grid inputGrid = new Grid();
            inputGrid.ColumnDefinitions.Add(Col(Star()));
            inputGrid.ColumnDefinitions.Add(Col(Auto()));

            TextBlock ph = T("例如 2026-01-31", 11.8, th.TextTertiary);
            ph.IsHitTestVisible = false;
            inputGrid.Children.Add(ph);

            TextBox tb = NewInput(th, 11.8);
            tb.Text = current;
            tb.TextChanged += delegate
            {
                ph.Visibility = tb.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            };
            ph.Visibility = tb.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            tb.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    apply(tb.Text);
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    H.CloseTaskSettings();
                }
            };
            Grid.SetColumn(tb, 0);
            inputGrid.Children.Add(tb);

            Border calendarHint = new Border();
            calendarHint.Width = 16;
            TextBlock ci = Ico("\uE787", 10, th.TextTertiary);   // 日历图标
            ci.HorizontalAlignment = HorizontalAlignment.Center;
            ci.VerticalAlignment = VerticalAlignment.Center;
            calendarHint.Child = ci;
            calendarHint.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(calendarHint, 1);
            inputGrid.Children.Add(calendarHint);

            inputBox.Child = inputGrid;
            sp.Children.Add(inputBox);
            PendingInput = tb;
            PendingSelectAll = false;

            // 快捷按钮
            StackPanel quick = HStack();
            quick.Margin = new Thickness(0, 8, 0, 0);
            DateTime today = DateTime.Today;
            quick.Children.Add(QuickDate(th, "今天", today.ToString("yyyy-MM-dd"), current, apply));
            Border q2 = QuickDate(th, "明天", today.AddDays(1).ToString("yyyy-MM-dd"), current, apply);
            q2.Margin = new Thickness(5, 0, 0, 0);
            quick.Children.Add(q2);
            Border q3 = QuickDate(th, "一周后", today.AddDays(7).ToString("yyyy-MM-dd"), current, apply);
            q3.Margin = new Thickness(5, 0, 0, 0);
            quick.Children.Add(q3);
            Border q4 = QuickDate(th, "清除", "", current, apply);
            q4.Margin = new Thickness(5, 0, 0, 0);
            quick.Children.Add(q4);
            sp.Children.Add(quick);

            // 日历直接选
            sp.Children.Add(BuildCalendar(th, Due.Parse(current), apply));

            // 重复（只有事项本身有；子项不需要）
            if (!isSub)
            {
                sp.Children.Add(Separator(th));
                TextBlock rlbl = T("重复", 11.6, th.TextPrimary);
                sp.Children.Add(rlbl);
                TextBlock rsub = T("勾选完成后自动生成下一次（子项会重置为未完成）", 9.2, th.TextTertiary);
                rsub.Margin = new Thickness(0, 2, 0, 6);
                rsub.TextWrapping = TextWrapping.Wrap;
                sp.Children.Add(rsub);

                StackPanel chips = HStack();
                string[] modes = new string[] { RepeatMode.None, RepeatMode.Daily, RepeatMode.Weekly };
                for (int i = 0; i < modes.Length; i++)
                {
                    string mode = modes[i];
                    Border chip = Chip(th, RepeatMode.Name(mode), (t.Repeat ?? "") == mode);
                    if (i > 0) chip.Margin = new Thickness(6, 0, 0, 0);
                    chip.ToolTip = mode == RepeatMode.None ? "不做重复" : ("完成后自动排下一次：" + RepeatMode.Name(mode));
                    Clickable(chip, delegate { H.SetRepeat(t, mode); });
                    chips.Children.Add(chip);
                }
                sp.Children.Add(chips);
            }

            if (!string.IsNullOrEmpty(current))
            {
                int days = Due.Days(current);
                TextBlock cur = T("当前：" + current + (days >= 0 ? "（已到期）" : ""), 9.2,
                    days >= 0 ? th.Danger : th.TextTertiary);
                cur.Margin = new Thickness(0, 8, 0, 0);
                sp.Children.Add(cur);
            }

            card.Child = sp;
            return layer;
        }

        /// <summary>月历：点某天即设为截止日期。</summary>
        FrameworkElement BuildCalendar(Theme th, DateTime? selected, Action<string> apply)
        {
            StackPanel box = new StackPanel();
            box.Margin = new Thickness(0, 12, 0, 0);

            DateTime month = S.CalMonth;
            if (month.Day != 1) month = new DateTime(month.Year, month.Month, 1);

            // 月份导航
            Grid nav = new Grid();
            nav.ColumnDefinitions.Add(Col(Auto()));
            nav.ColumnDefinitions.Add(Col(Star()));
            nav.ColumnDefinitions.Add(Col(Auto()));

            Border prev = IconButton(th, "\uE76B", 9, th.TextSecondary, Brushes.Transparent, 22);
            prev.ToolTip = "上个月";
            Clickable(prev, delegate { H.ShiftCalMonth(-1); });
            Grid.SetColumn(prev, 0);
            nav.Children.Add(prev);

            TextBlock title = TE(month.Year.ToString() + " 年 " + month.Month.ToString() + " 月",
                11.5, th.TextPrimary, FontWeights.SemiBold);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            title.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(title, 1);
            nav.Children.Add(title);

            Border next = IconButton(th, "\uE76C", 9, th.TextSecondary, Brushes.Transparent, 22);
            next.ToolTip = "下个月";
            Clickable(next, delegate { H.ShiftCalMonth(1); });
            Grid.SetColumn(next, 2);
            nav.Children.Add(next);
            box.Children.Add(nav);

            // 星期表头
            string[] names = new string[] { "一", "二", "三", "四", "五", "六", "日" };
            Grid head = new Grid();
            head.Margin = new Thickness(0, 6, 0, 2);
            for (int i = 0; i < 7; i++) head.ColumnDefinitions.Add(Col(new GridLength(1, GridUnitType.Star)));
            for (int i = 0; i < 7; i++)
            {
                TextBlock w = T(names[i], 9, th.TextTertiary);
                w.HorizontalAlignment = HorizontalAlignment.Center;
                Grid.SetColumn(w, i);
                head.Children.Add(w);
            }
            box.Children.Add(head);

            // 日期格子
            DateTime first = month;
            int offset = ((int)first.DayOfWeek + 6) % 7;      // 周一为一周起点
            int daysInMonth = DateTime.DaysInMonth(first.Year, first.Month);
            DateTime today = DateTime.Today;

            Grid grid = new Grid();
            for (int c = 0; c < 7; c++) grid.ColumnDefinitions.Add(Col(new GridLength(1, GridUnitType.Star)));
            for (int r = 0; r < 6; r++) grid.RowDefinitions.Add(Row(new GridLength(26)));

            for (int i = 0; i < 42; i++)
            {
                int day = i - offset + 1;
                if (day < 1 || day > daysInMonth) continue;

                DateTime date = new DateTime(first.Year, first.Month, day);
                string value = date.ToString("yyyy-MM-dd");
                bool isSelected = selected.HasValue && selected.Value.Date == date;
                bool isToday = date == today;
                bool isPast = date < today;

                Border cell = new Border();
                cell.Margin = new Thickness(1.5);
                cell.CornerRadius = new CornerRadius(6);
                cell.Background = isSelected ? th.Accent : Brushes.Transparent;
                cell.BorderThickness = new Thickness(1);
                cell.BorderBrush = isSelected ? th.Accent : (isToday ? th.AccentStroke : Brushes.Transparent);
                cell.Cursor = Cursors.Hand;

                Brush fg = isSelected ? Brushes.White
                          : (isPast ? th.TextTertiary : th.TextPrimary);

                TextBlock dtx = T(day.ToString(), 10.2, fg);
                dtx.HorizontalAlignment = HorizontalAlignment.Center;
                dtx.VerticalAlignment = VerticalAlignment.Center;
                cell.Child = dtx;
                cell.ToolTip = "设为 " + value + (isToday ? "（今天）" : "");

                string captured = value;
                Action<string> act = apply;
                cell.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                {
                    e.Handled = true;
                    act(captured);
                };

                Grid.SetColumn(cell, i % 7);
                Grid.SetRow(cell, i / 7);
                grid.Children.Add(cell);
            }
            box.Children.Add(grid);

            return box;
        }

        Border QuickDate(Theme th, string label, string value, string current, Action<string> apply)
        {
            Border b = new Border();
            b.CornerRadius = new CornerRadius(7);
            b.Padding = new Thickness(8, 3, 8, 3);
            b.VerticalAlignment = VerticalAlignment.Center;
            bool isClear = value.Length == 0;
            bool active = isClear ? string.IsNullOrEmpty(current) : (current == value);
            b.Background = active ? th.AccentSoft : Brushes.Transparent;
            b.BorderBrush = active ? th.AccentStroke : th.Border;
            b.BorderThickness = new Thickness(1);
            b.Child = T(label, 10.2, isClear ? th.TextSecondary : (active ? th.Accent : th.TextSecondary));
            b.ToolTip = isClear ? "清除截止日期" : ("设为 " + value);
            Action<string> act = apply;
            b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                act(value);
            };
            b.Cursor = Cursors.Hand;
            return b;
        }

        // ---------- 设置面板 ----------

        FrameworkElement BuildSettings(Theme th, double w, double h)
        {
            Grid layer = new Grid();
            // 同「设置」面板：按主卡片边框内的区域铺满，圆角才不会被裁掉。
            layer.Width = w - 2;
            layer.Height = h - 2;

            Border backdrop = new Border();
            backdrop.Background = Theme.B("#A6000000");
            // 同上：遮罩不能盖到主卡片圆角以外的透明区域。
            backdrop.CornerRadius = new CornerRadius(13);
            backdrop.Cursor = Cursors.Arrow;
            backdrop.MouseLeftButtonUp += delegate { H.CloseSettings(); };
            layer.Children.Add(backdrop);

            Border card = new Border();
            card.CornerRadius = new CornerRadius(13);
            card.Background = th.Surface;
            card.BorderBrush = th.Border;
            card.BorderThickness = new Thickness(1);
            card.Margin = new Thickness(18, 0, 18, 0);
            card.VerticalAlignment = VerticalAlignment.Center;
            card.Padding = new Thickness(14, 12, 14, 12);
            card.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; };
            layer.Children.Add(card);

            StackPanel sp = new StackPanel();

            // 标题行
            Grid top = new Grid();
            top.ColumnDefinitions.Add(Col(Star()));
            top.ColumnDefinitions.Add(Col(Auto()));
            TextBlock t1 = TE("设置", 13, th.TextPrimary, FontWeights.SemiBold);
            t1.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(t1, 0);
            top.Children.Add(t1);
            Border close = IconButton(th, "\uE8BB", 9.5, th.TextSecondary, Brushes.Transparent, 22);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.ToolTip = "关闭设置";
            Clickable(close, delegate { H.CloseSettings(); });
            Grid.SetColumn(close, 1);
            top.Children.Add(close);
            sp.Children.Add(top);

            sp.Children.Add(Separator(th));

            // 配色
            StackPanel themeChips = HStack();
            string[] modes = new string[] { "system", "dark", "light" };
            for (int i = 0; i < modes.Length; i++)
            {
                string mode = modes[i];
                Border chip = Chip(th, Theme.ModeName(mode), S.ThemeMode == mode);
                if (i > 0) chip.Margin = new Thickness(5, 0, 0, 0);
                chip.ToolTip = "配色：" + Theme.ModeName(mode);
                Clickable(chip, delegate { H.SetTheme(mode); });
                themeChips.Children.Add(chip);
            }
            sp.Children.Add(SettingRow(th, "配色", "默认跟随 Windows 的深浅色设置", themeChips));

            // 开机启动
            FrameworkElement autoSwitch = WrapSwitch(th, S.Autostart, delegate { H.SetAutostart(!S.Autostart); });
            autoSwitch.ToolTip = "登录 Windows 后自动启动";
            sp.Children.Add(SettingRow(th, "开机自动启动", "登录 Windows 后自动打开这个清单", autoSwitch));

            // 关闭时缩到托盘
            FrameworkElement traySwitch = WrapSwitch(th, S.CloseToTray, delegate { H.SetCloseToTray(!S.CloseToTray); });
            traySwitch.ToolTip = "点关闭按钮时缩到托盘，而不是退出";
            sp.Children.Add(SettingRow(th, "关闭时最小化到托盘", "关掉窗口还在托盘里，随时能唤回", traySwitch));

            // 托盘图标（折叠了 / Explorer 重启后可以手动重新挂上）
            Border trayBtn = SmallButton(th, S.TrayAvailable ? "重新显示图标" : "重试");
            Clickable(trayBtn, delegate { H.RefreshTrayIcon(); });
            sp.Children.Add(SettingRow(th, "托盘图标",
                S.TrayAvailable ? "看不见时点一下重新挂上（也可能在任务栏的 ^ 里）" : "当前不可用", trayBtn));

            if (!S.TrayAvailable && S.TrayFailure != null)
            {
                TextBlock trayWarn = T(S.TrayFailure + "；以管理员身份运行即可启用托盘（关窗口会缩成屏幕角落的小圆点）", 9.2, th.Warning);
                trayWarn.Margin = new Thickness(0, 2, 0, 4);
                trayWarn.TextWrapping = TextWrapping.Wrap;
                sp.Children.Add(trayWarn);
            }

            // 窗口不透明度
            StackPanel opaChips = HStack();
            double[] levels = new double[] { 1.0, 0.95, 0.88 };
            string[] names2 = new string[] { "不透明", "95%", "88%" };
            for (int i = 0; i < levels.Length; i++)
            {
                double lv = levels[i];
                Border chip = Chip(th, names2[i], Math.Abs(S.WindowOpacity - lv) < 0.001);
                if (i > 0) chip.Margin = new Thickness(5, 0, 0, 0);
                chip.ToolTip = "窗口不透明度 " + (lv * 100).ToString("0") + "%";
                Clickable(chip, delegate { H.SetWindowOpacity(lv); });
                opaChips.Children.Add(chip);
            }
            sp.Children.Add(SettingRow(th, "窗口不透明度", "置顶挂件挡视线时可以调淡一点", opaChips));

            // 全局快捷键
            Border hotkeyBox = new Border();
            hotkeyBox.CornerRadius = new CornerRadius(7);
            hotkeyBox.Padding = new Thickness(9, 4, 9, 4);
            hotkeyBox.VerticalAlignment = VerticalAlignment.Center;
            hotkeyBox.Cursor = Cursors.Hand;
            bool capturing = S.CapturingHotkey;
            hotkeyBox.Background = capturing ? th.AccentSoft : Brushes.Transparent;
            hotkeyBox.BorderBrush = capturing ? th.Accent : th.Border;
            hotkeyBox.BorderThickness = new Thickness(1);
            string hkText = capturing ? "请按下快捷键…" : (string.IsNullOrEmpty(S.HotkeyText) ? "未设置" : S.HotkeyText);
            hotkeyBox.Child = TE(hkText, 10.5, capturing ? th.Accent : th.TextSecondary,
                capturing ? FontWeights.SemiBold : FontWeights.Normal);
            hotkeyBox.ToolTip = "点一下，然后按下新的组合键";
            Clickable(hotkeyBox, delegate { H.BeginHotkeyCapture(); });
            sp.Children.Add(SettingRow(th, "显示 / 隐藏快捷键", "任何时候按一下都能呼出或收起窗口", hotkeyBox));

            if (capturing)
            {
                TextBlock hkHint = T("现在按下组合键；Esc 取消，Backspace 清除（不用快捷键）", 9.2, th.Accent);
                hkHint.Margin = new Thickness(0, -2, 0, 4);
                hkHint.TextWrapping = TextWrapping.Wrap;
                sp.Children.Add(hkHint);
            }

            sp.Children.Add(Separator(th));

            // 数据位置
            Border openBtn = new Border();
            openBtn.CornerRadius = new CornerRadius(7);
            openBtn.BorderBrush = th.Border;
            openBtn.BorderThickness = new Thickness(1);
            openBtn.Padding = new Thickness(8, 3, 8, 3);
            openBtn.VerticalAlignment = VerticalAlignment.Center;
            openBtn.Background = th.Dark ? Brushes.Transparent : th.Surface;
            openBtn.Child = T("打开", 10.2, th.TextSecondary);
            openBtn.ToolTip = "打开数据所在文件夹";
            Clickable(openBtn, delegate { H.OpenDataFolder(); });

            TextBlock pathText = T(Store.DirPath, 9, th.TextTertiary);
            pathText.TextTrimming = TextTrimming.CharacterEllipsis;
            pathText.Margin = new Thickness(0, 1, 0, 0);
            sp.Children.Add(SettingRow(th, "数据位置", "tasks.json 存放目录（可直接备份）", openBtn, pathText));

            // 导出 / 导入
            StackPanel ioChips = HStack();
            Border exMd = SmallButton(th, "导出 Markdown");
            Clickable(exMd, delegate { H.ExportMarkdown(); });
            ioChips.Children.Add(exMd);
            Border exCsv = SmallButton(th, "导出 CSV");
            exCsv.Margin = new Thickness(5, 0, 0, 0);
            Clickable(exCsv, delegate { H.ExportCsv(); });
            ioChips.Children.Add(exCsv);
            Border imBtn = SmallButton(th, "导入…");
            imBtn.Margin = new Thickness(5, 0, 0, 0);
            Clickable(imBtn, delegate { H.ImportData(); });
            ioChips.Children.Add(imBtn);
            sp.Children.Add(SettingRow(th, "导出 / 导入", "Markdown 存档，CSV 给 Excel", ioChips));

            if (Store.UsedFallback)
            {
                TextBlock warn = T("默认目录不可写，已自动改存到上面这个位置", 9.2, th.Warning);
                warn.Margin = new Thickness(0, 2, 0, 0);
                warn.TextWrapping = TextWrapping.Wrap;
                sp.Children.Add(warn);
            }
            if (Store.LastSaveError != null)
            {
                TextBlock bad = T("上次保存失败：" + Store.LastSaveError, 9.2, th.Danger);
                bad.Margin = new Thickness(0, 2, 0, 0);
                bad.TextWrapping = TextWrapping.Wrap;
                sp.Children.Add(bad);
            }

            TextBlock ver = T("待办清单 · 数据只存在本机", 9, th.TextTertiary);
            ver.Margin = new Thickness(0, 8, 0, 0);
            ver.HorizontalAlignment = HorizontalAlignment.Left;
            sp.Children.Add(ver);

            card.Child = sp;
            return layer;
        }

        Border SmallButton(Theme th, string label)
        {
            Border b = new Border();
            b.CornerRadius = new CornerRadius(7);
            b.Padding = new Thickness(8, 3, 8, 3);
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Background = th.Dark ? Brushes.Transparent : th.Surface;
            b.BorderBrush = th.Border;
            b.BorderThickness = new Thickness(1);
            b.Child = T(label, 9.8, th.TextSecondary);
            b.Cursor = Cursors.Hand;
            return b;
        }

        static FrameworkElement Separator(Theme th)
        {
            Border line = new Border();
            line.Height = 1;
            line.Background = th.BorderSoft;
            line.Margin = new Thickness(0, 9, 0, 9);
            return line;
        }

        FrameworkElement SettingRow(Theme th, string title, string sub, FrameworkElement control)
        {
            return SettingRow(th, title, sub, control, null);
        }

        FrameworkElement SettingRow(Theme th, string title, string sub, FrameworkElement control, FrameworkElement extra)
        {
            Grid row = new Grid();
            row.Margin = new Thickness(0, 4, 0, 4);
            row.ColumnDefinitions.Add(Col(Star()));
            row.ColumnDefinitions.Add(Col(Auto()));

            StackPanel left = new StackPanel();
            left.VerticalAlignment = VerticalAlignment.Center;
            TextBlock tl = T(title, 11.6, th.TextPrimary);
            left.Children.Add(tl);
            if (sub != null)
            {
                TextBlock sl = T(sub, 9.2, th.TextTertiary);
                sl.Margin = new Thickness(0, 2, 8, 0);
                sl.TextWrapping = TextWrapping.Wrap;
                left.Children.Add(sl);
            }
            if (extra != null) left.Children.Add(extra);
            Grid.SetColumn(left, 0);
            row.Children.Add(left);

            control.VerticalAlignment = VerticalAlignment.Center;
            control.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(control, 1);
            row.Children.Add(control);

            return row;
        }

        FrameworkElement WrapSwitch(Theme th, bool on, Action onClick)
        {
            Border wrap = new Border();
            wrap.Background = Brushes.Transparent;
            wrap.Cursor = Cursors.Hand;
            wrap.VerticalAlignment = VerticalAlignment.Center;
            wrap.Child = Switch(th, on);
            wrap.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                onClick();
            };
            return wrap;
        }

        // ---------- 底栏 ----------

        FrameworkElement BuildFooter(Theme th)
        {
            Border f = new Border();
            f.Height = 50;
            f.BorderBrush = th.BorderSoft;
            f.BorderThickness = new Thickness(0, 1, 0, 0);
            f.Background = th.Dark ? Theme.B("#11151C") : Theme.B("#FBFCFE");
            f.CornerRadius = new CornerRadius(0, 0, 13, 13);

            Grid g = new Grid();
            g.Margin = new Thickness(16, 0, 14, 0);
            g.ColumnDefinitions.Add(Col(Star()));
            g.ColumnDefinitions.Add(Col(Auto()));

            TextBlock left = T(S.Todo.Count.ToString() + " 项待办  ·  今日完成 " + S.DoneToday.ToString(), 10.5, th.TextTertiary);
            left.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(left, 0);
            g.Children.Add(left);

            StackPanel right = HStack();
            right.HorizontalAlignment = HorizontalAlignment.Right;
            right.Background = Brushes.Transparent;
            TextBlock pinLbl = T("置顶", 10.5, S.Topmost ? th.Accent : th.TextSecondary);
            pinLbl.VerticalAlignment = VerticalAlignment.Center;
            right.Children.Add(pinLbl);
            right.Children.Add(Switch(th, S.Topmost));
            right.ToolTip = S.Topmost ? "已置顶在所有窗口上方" : "置顶到所有窗口上方";
            Clickable(right, delegate { H.SetTopmost(!S.Topmost); });
            Grid.SetColumn(right, 1);
            g.Children.Add(right);

            f.Child = g;
            return f;
        }

        FrameworkElement Switch(Theme th, bool on)
        {
            Border track = new Border();
            track.Width = 32;
            track.Height = 18;
            track.CornerRadius = new CornerRadius(9);
            track.Background = on ? th.Accent : th.Track;
            track.VerticalAlignment = VerticalAlignment.Center;
            track.Margin = new Thickness(7, 0, 0, 0);

            Grid g = new Grid();
            Ellipse knob = new Ellipse();
            knob.Width = 13;
            knob.Height = 13;
            knob.Fill = on ? Brushes.White : (th.Dark ? Theme.B("#8A94A6") : Brushes.White);
            knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            knob.VerticalAlignment = VerticalAlignment.Center;
            knob.Margin = new Thickness(2.5);
            g.Children.Add(knob);
            track.Child = g;
            return track;
        }
    }
}
