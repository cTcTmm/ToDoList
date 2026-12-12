using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace FocusTodo
{
    /// <summary>预览用的空宿主：不处理任何交互，只把状态画出来。</summary>
    sealed class PreviewHost : IUiHost
    {
        public AppState Data = new AppState();

        public AppState State { get { return Data; } }
        public void Rebuild() { }
        public void SetTab(string tab) { }
        public void SetSort(string sort) { }
        public void SetTopmost(bool on) { }
        public void ToggleComplete(TaskItem t) { }
        public void ToggleCollapse(TaskItem t) { }
        public void SetImportance(TaskItem t, int level) { }
        public void ToggleSub(TaskItem t, SubTask s) { }
        public void DeleteSub(TaskItem t, SubTask s) { }
        public void DeleteTask(TaskItem t) { }
        public void Restore(TaskItem t) { }
        public void ClearDone() { }
        public void BeginAddTask() { }
        public void CancelEdit() { }
        public void CommitAddTask(string title) { }
        public void BeginEditTitle(TaskItem t) { }
        public void CommitEditTitle(TaskItem t, string title) { }
        public void DeleteDoneTask(TaskItem t) { }
        public void OpenSettings() { }
        public void CloseSettings() { }
        public void SetTheme(string mode) { }
        public void SetAutostart(bool on) { }
        public void BeginHotkeyCapture() { }
        public void OpenDataFolder() { }
        public void OpenTaskSettings(TaskItem t) { }
        public void CloseTaskSettings() { }
        public void SetDeadline(TaskItem t, string date) { }
        public void OpenSubSettings(TaskItem parent, SubTask s) { }
        public void SetSubDeadline(TaskItem parent, SubTask s, string date) { }
        public void BeginEditSubTitle(TaskItem parent, SubTask s) { }
        public void CommitEditSubTitle(TaskItem parent, SubTask s, string title) { }
        public void ShiftCalMonth(int months) { }
        public void SetRepeat(TaskItem t, string mode) { }
        public void SetCloseToTray(bool on) { }
        public void RefreshTrayIcon() { }
        public void SetWindowOpacity(double value) { }
        public void ExportMarkdown() { }
        public void ExportCsv() { }
        public void ImportData() { }
        public void BeginAddSub(TaskItem t) { }
        public void CommitAddSub(TaskItem t, string title) { }
        public void MinimizeApp() { }
        public void CloseApp() { }
        public void Notify(string text) { }
    }

    /// <summary>
    /// 离屏渲染器：把界面画成 PNG，用于出方案预览图。
    /// 走的是和正式程序完全相同的 UiBuilder，所以预览不会和成品走样。
    /// </summary>
    public static class Preview
    {
        const double Scale = 2.0;
        const double Pad = 40.0;

        [STAThread]
        public static void Main(string[] args)
        {
            string outDir = args.Length > 0 ? args[0] : Directory.GetCurrentDirectory();
            Directory.CreateDirectory(outDir);

            Render(Theme.Create(true), Mock("todo", "time"), Path.Combine(outDir, "01-todo-dark.png"));
            Render(Theme.Create(true), Mock("todo", "priority"), Path.Combine(outDir, "02-priority-dark.png"));
            Render(Theme.Create(true), Mock("done", "time"), Path.Combine(outDir, "03-done-dark.png"));
            Render(Theme.Create(false), Mock("todo", "time"), Path.Combine(outDir, "04-todo-light.png"));
            Render(Theme.Create(true), Mock("todo", "time", true), Path.Combine(outDir, "05-rename-dark.png"));
            AppState settingsMock = Mock("todo", "time");
            settingsMock.ShowSettings = true;
            settingsMock.Autostart = true;
            settingsMock.HotkeyText = "Ctrl+Alt+T";
            Render(Theme.Create(true), settingsMock, Path.Combine(outDir, "06-settings-dark.png"));

            AppState taskPanel = Mock("todo", "time");
            taskPanel.SettingsTask = taskPanel.SortedTodo()[3];   // 挑一条打开"这条的设置"
            Render(Theme.Create(true), taskPanel, Path.Combine(outDir, "07-task-deadline-dark.png"));
        }

        // ---------- 假数据 ----------

        static AppState Mock(string tab, string sort)
        {
            return Mock(tab, sort, false);
        }

        static AppState Mock(string tab, string sort, bool editFirst)
        {
            long now = TaskItem.Now();
            long min = 60000L;
            long hour = 60L * min;

            AppState st = new AppState();
            st.Tab = tab;
            st.Sort = sort;
            st.Topmost = true;

            TaskItem a = new TaskItem();
            a.Title = "复盘 Q4 增长实验结论";
            a.Importance = 4;
            a.CreatedAt = now - 30 * hour;
            a.Collapsed = false;
            a.Deadline = DateTime.Today.AddDays(3).ToString("yyyy-MM-dd");
            a.Subs.Add(new SubTask("a1", "整理三个实验的转化数据", true));
            a.Subs.Add(new SubTask("a2", "写出结论与下一步建议", true));
            a.Subs.Add(new SubTask("a3", "约增长组过一遍结论", false));
            a.Subs[0].Deadline = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd");   // 子项已逾期，排在子列表最前
            a.Subs[2].Deadline = DateTime.Today.AddDays(2).ToString("yyyy-MM-dd");

            TaskItem b = new TaskItem();
            b.Title = "确认新版发布节奏";
            b.Importance = 2;
            b.CreatedAt = now - 2 * hour;
            b.Collapsed = true;            b.Subs.Add(new SubTask("b1", "问测试回归完成时间", false));
            b.Subs.Add(new SubTask("b2", "和市场对齐发布时间", false));
            b.Subs[0].Deadline = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd");   // 子项到期，父项折叠着也要标红

            TaskItem c = new TaskItem();
            c.Title = "回复客户对账单疑问";
            c.Importance = 5;
            c.CreatedAt = now - 5 * hour;
            c.Deadline = DateTime.Today.AddDays(-2).ToString("yyyy-MM-dd");   // 已逾期，整条标红

            TaskItem d = new TaskItem();
            d.Title = "预约牙科复诊";
            d.Importance = 1;
            d.CreatedAt = now - 26 * hour;
            d.Collapsed = true;

            TaskItem e = new TaskItem();
            e.Title = "整理下周例会材料";
            e.Importance = 3;
            e.CreatedAt = now - 8 * hour;
            e.Collapsed = true;
            e.Deadline = DateTime.Today.ToString("yyyy-MM-dd");              // 今天截止
            e.Subs.Add(new SubTask("e1", "收集各组进度", true));
            e.Subs.Add(new SubTask("e2", "做成汇总页", false));

            TaskItem x = new TaskItem();
            x.Title = "更新设计规范里的按钮状态";
            x.Importance = 2;
            x.Completed = true;
            x.CreatedAt = now - 8 * hour;
            x.CompletedAt = now - 40 * min;
            x.Subs.Add(new SubTask("x1", "整理各状态截图", true));
            x.Subs.Add(new SubTask("x2", "补充交互说明", true));
            x.Subs.Add(new SubTask("x3", "评审并定稿", true));
            x.Subs.Add(new SubTask("x4", "同步给前端", true));

            TaskItem y = new TaskItem();
            y.Title = "提交 11 月报销单";
            y.Importance = 1;
            y.Completed = true;
            y.CreatedAt = now - 20 * hour;
            y.CompletedAt = now - 3 * hour;

            TaskItem z = new TaskItem();
            z.Title = "对齐测试环境部署窗口";
            z.Importance = 3;
            z.Completed = true;
            z.CreatedAt = now - 40 * hour;
            z.CompletedAt = now - 26 * hour;
            z.Subs.Add(new SubTask("z1", "问清占用时段", true));
            z.Subs.Add(new SubTask("z2", "写进发布日历", true));

            TaskItem w = new TaskItem();
            w.Title = "读完竞品 4.2 更新日志";
            w.Importance = 2;
            w.Completed = true;
            w.CreatedAt = now - 50 * hour;
            w.CompletedAt = now - 30 * hour;

            TaskItem v = new TaskItem();
            v.Title = "把复盘模板发到组内";
            v.Importance = 2;
            v.Completed = true;
            v.CreatedAt = now - 44 * hour;
            v.CompletedAt = now - 28 * hour;
            v.Subs.Add(new SubTask("v1", "整理成模板", true));
            v.Subs.Add(new SubTask("v2", "补一页填写说明", true));

            TaskItem u = new TaskItem();
            u.Title = "预约评审用的会议室";
            u.Importance = 1;
            u.Completed = true;
            u.CreatedAt = now - 52 * hour;
            u.CompletedAt = now - 46 * hour;

            List<TaskItem> all = new List<TaskItem>();
            all.Add(a); all.Add(b); all.Add(c); all.Add(d); all.Add(e);
            all.Add(x); all.Add(y); all.Add(z); all.Add(w); all.Add(v); all.Add(u);
            st.FromTasks(all);

            if (editFirst) st.EditingTitle = a;

            return st;
        }

        // ---------- 渲染 ----------

        static void Render(Theme th, AppState st, string path)
        {
            double w = 420 + Pad * 2;
            double h = 680 + Pad * 2;

            Grid host = new Grid();
            host.Width = w;
            host.Height = h;
            host.Background = Backdrop(th);
            host.Children.Add(Glow(th));

            PreviewHost ph = new PreviewHost();
            ph.Data = st;
            UiBuilder builder = new UiBuilder(ph);

            Border holder = new Border();
            holder.Child = builder.Build(th, 420, 680);
            holder.HorizontalAlignment = HorizontalAlignment.Center;
            holder.VerticalAlignment = VerticalAlignment.Center;
            DropShadowEffect sh = new DropShadowEffect();
            sh.Color = Colors.Black;
            sh.BlurRadius = 44;
            sh.ShadowDepth = 16;
            sh.Direction = 270;
            sh.Opacity = th.Dark ? 0.55 : 0.20;
            holder.Effect = sh;
            host.Children.Add(holder);

            TextOptions.SetTextFormattingMode(host, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(host, TextRenderingMode.Grayscale);
            TextOptions.SetTextHintingMode(host, TextHintingMode.Animated);

            host.Measure(new Size(w, h));
            host.Arrange(new Rect(0, 0, w, h));
            host.UpdateLayout();

            RenderTargetBitmap rtb = new RenderTargetBitmap(
                (int)Math.Round(w * Scale), (int)Math.Round(h * Scale),
                96.0 * Scale, 96.0 * Scale, PixelFormats.Pbgra32);
            rtb.Render(host);

            PngBitmapEncoder enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (FileStream fs = File.Create(path))
            {
                enc.Save(fs);
            }
            Console.WriteLine("rendered " + path);
        }

        static Brush Backdrop(Theme th)
        {
            LinearGradientBrush bg = new LinearGradientBrush();
            bg.StartPoint = new Point(0.15, 0);
            bg.EndPoint = new Point(0.85, 1);
            bg.GradientStops.Add(new GradientStop(ColorOf(th.BackdropTop), 0));
            bg.GradientStops.Add(new GradientStop(ColorOf(th.BackdropBottom), 1));
            return bg;
        }

        static FrameworkElement Glow(Theme th)
        {
            System.Windows.Shapes.Rectangle r = new System.Windows.Shapes.Rectangle();
            RadialGradientBrush rg = new RadialGradientBrush();
            rg.Center = new Point(0.5, 0.3);
            rg.GradientOrigin = new Point(0.5, 0.3);
            rg.RadiusX = 0.65;
            rg.RadiusY = 0.55;
            rg.GradientStops.Add(new GradientStop(WithAlpha(ColorOf(th.BackdropGlow), th.Dark ? (byte)60 : (byte)150), 0));
            rg.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            r.Fill = rg;
            return r;
        }

        static Color ColorOf(Brush b)
        {
            SolidColorBrush s = b as SolidColorBrush;
            return s != null ? s.Color : Colors.Transparent;
        }

        static Color WithAlpha(Color c, byte a)
        {
            return Color.FromArgb(a, c.R, c.G, c.B);
        }
    }
}
