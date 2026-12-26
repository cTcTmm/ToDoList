using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using System.IO;

namespace FocusTodo
{
    /// <summary>
    /// 无界面自测：把「锁定规则 / 排序 / 完成与恢复 / 存档往返」这些逻辑用断言跑一遍。
    /// 用法：selftest.exe &lt;临时目录&gt;
    /// </summary>
    public static class SelfTest
    {
        static int _pass;
        static int _fail;

        static void Check(bool ok, string name)
        {
            if (ok) { _pass++; Console.WriteLine("  PASS  " + name); }
            else { _fail++; Console.WriteLine("  FAIL  " + name); }
        }

        static void Eq(object a, object b, string name)
        {
            bool ok = (a == null && b == null) || (a != null && a.Equals(b));
            if (!ok) name = name + "  [期望 " + Show(b) + "，实际 " + Show(a) + "]";
            Check(ok, name);
        }

        static string Show(object o) { return o == null ? "null" : o.ToString(); }

        static TaskItem Make(string title, int imp, long created, params bool[] subs)
        {
            TaskItem t = new TaskItem();
            t.Id = Guid.NewGuid().ToString("N");
            t.Title = title;
            t.Importance = imp;
            t.CreatedAt = created;
            for (int i = 0; i < subs.Length; i++)
                t.Subs.Add(new SubTask(Guid.NewGuid().ToString("N"), title + "-子" + i, subs[i]));
            return t;
        }

        [STAThread]
        public static void Main(string[] args)
        {
            string dir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "focustodo-selftest");
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            Directory.CreateDirectory(dir);
            Store.DirOverride = dir;

            Console.WriteLine("== 1. 新建待办的默认值 ==");
            TaskItem fresh = Make("写方案", 1, 1000);
            Eq(fresh.Importance, 1, "默认重要度是 1（最低级）");
            Eq(fresh.Completed, false, "默认未完成");
            Eq(fresh.Collapsed, false, "默认展开");
            Eq(fresh.Locked, false, "无子任务时不被锁定");

            Console.WriteLine("== 2. 子任务没勾完时整条锁定 ==");
            TaskItem t2 = Make("发版", 3, 2000, false, false);
            Eq(t2.Locked, true, "2 个子任务都没完成 -> 锁定");
            Eq(t2.Progress, 0.0, "进度 0");
            t2.Subs[0].Done = true;
            Eq(t2.Locked, true, "完成 1 个仍锁定");
            Eq(t2.Progress, 0.5, "进度 0.5");
            t2.Subs[1].Done = true;
            Eq(t2.Locked, false, "子任务全完成 -> 解锁");
            Eq(t2.Progress, 1.0, "进度 1");

            Console.WriteLine("== 3. 勾选整条时补齐子任务，恢复时保留 ==");
            TaskItem t3 = Make("复盘", 4, 3000, true, false, false);
            long now = 123456789L;
            t3.MarkCompleted(now);
            Eq(t3.Completed, true, "整条标记完成");
            Eq(t3.CompletedAt.HasValue ? t3.CompletedAt.Value : 0L, now, "记录完成时间");
            Eq(t3.SubDone, 3, "未勾的子任务被一并补齐");
            t3.Uncomplete();
            Eq(t3.Completed, false, "恢复后回到未完成");
            Eq(t3.CompletedAt.HasValue, false, "恢复后清空完成时间");
            Eq(t3.SubDone, 3, "恢复后子任务完成状态保留");

            Console.WriteLine("== 4. 两种排序 ==");
            TaskItem s1 = Make("最早-一般", 2, 1000);
            TaskItem s2 = Make("中间-紧急", 5, 2000);
            TaskItem s3 = Make("最新-低", 1, 3000);
            TaskItem s4 = Make("较早-紧急", 5, 1500);

            List<TaskItem> all = new List<TaskItem>();
            all.Add(s1); all.Add(s2); all.Add(s3); all.Add(s4);

            AppState st = new AppState();
            st.FromTasks(all);

            st.Sort = "time";
            List<TaskItem> byTime = st.SortedTodo();
            Eq(byTime[0].Title, "最早-一般", "按时间：先加的排最前");
            Eq(byTime[3].Title, "最新-低", "按时间：新加的排最后");

            st.Sort = "priority";
            List<TaskItem> byImp = st.SortedTodo();
            Eq(byImp[0].Title, "较早-紧急", "按重要度：5 级在最前，同级先加的在前");
            Eq(byImp[1].Title, "中间-紧急", "同级之间：后加的排后面");
            Eq(byImp[3].Title, "最新-低", "按重要度：1 级在最后");

            Console.WriteLine("== 5. 待办 / 已完成分组与今日完成数 ==");
            TaskItem d1 = Make("今天完成的", 2, 1000);
            d1.MarkCompleted(TaskItem.Now());
            TaskItem d2 = Make("昨天完成的", 2, 1000);
            d2.MarkCompleted(TaskItem.Now() - 26L * 3600L * 1000L);
            TaskItem d3 = Make("还没做", 2, 1000);

            List<TaskItem> mix = new List<TaskItem>();
            mix.Add(d1); mix.Add(d2); mix.Add(d3);
            AppState st2 = new AppState();
            st2.FromTasks(mix);
            Eq(st2.Todo.Count, 1, "待办页 1 条");
            Eq(st2.Done.Count, 2, "已完成页 2 条");
            Eq(st2.DoneToday, 1, "今日完成 1 条");

            Console.WriteLine("== 6. 存档往返 ==");
            Store store = new Store();
            store.Settings.Topmost = false;
            store.Settings.Sort = "priority";
            store.Settings.Theme = "light";
            store.Settings.Tab = "done";
            store.Settings.X = 100;
            store.Settings.Y = 200;
            store.Settings.H = 820;

            TaskItem keep = Make("带子任务的条目", 4, 424242L, true, false);
            keep.Collapsed = true;
            keep.Completed = true;
            keep.CompletedAt = 999L;
            store.Tasks.Add(keep);
            store.Tasks.Add(Make("没有子任务的条目", 1, 525252L));
            store.Save();

            Store loaded = new Store();
            loaded.Load();
            Eq(loaded.Tasks.Count, 2, "任务数量一致");
            Eq(loaded.Settings.Topmost, false, "置顶状态保存");
            Eq(loaded.Settings.Sort, "priority", "排序方式保存");
            Eq(loaded.Settings.Theme, "light", "配色偏好保存");
            Eq(loaded.Settings.Tab, "done", "停留页面保存");
            Eq(loaded.Settings.X, 100.0, "窗口 X 保存");
            Eq(loaded.Settings.H, 820.0, "窗口高度保存");

            TaskItem back = loaded.Tasks[0];
            Eq(back.Title, "带子任务的条目", "标题还原");
            Eq(back.Importance, 4, "重要度还原");
            Eq(back.Collapsed, true, "收纳状态还原");
            Eq(back.Completed, true, "完成状态还原");
            Eq(back.CompletedAt.HasValue ? back.CompletedAt.Value : 0L, 999L, "完成时间还原");
            Eq(back.Subs.Count, 2, "子任务数量还原");
            Eq(back.Subs[0].Done, true, "子任务完成状态还原");
            Eq(back.Subs[1].Done, false, "子任务未完成状态还原");

            Console.WriteLine("== 7. 存档损坏时的兜底 ==");
            File.WriteAllText(Path.Combine(dir, "tasks.json"), "{{{ 这不是 JSON");
            Store broken = new Store();
            broken.Load();
            Eq(broken.Tasks.Count, 0, "坏文件不抛异常，从空列表开始");
            string[] badFiles = Directory.GetFiles(dir, "tasks.json.bad-*");
            Check(badFiles.Length > 0, "坏文件被备份成 .bad-* 而不是直接丢失");

            Console.WriteLine("== 8. 字段缺失/多余时的兼容 ==");
            File.WriteAllText(Path.Combine(dir, "tasks.json"),
                "{\"version\":1,\"tasks\":[{\"title\":\"只有标题\"},{\"title\":\"\",\"id\":\"x\"}],\"future\":\"whatever\"}");
            Store compat = new Store();
            compat.Load();
            Eq(compat.Tasks.Count, 1, "缺字段用默认值，空标题被丢弃");
            Eq(compat.Tasks[0].Importance, 1, "缺重要度时按 1 级");
            Eq(compat.Tasks[0].CreatedAt > 0, true, "缺创建时间时补当前时间");
            Eq(compat.Tasks[0].SeriesId, "", "旧存档缺 seriesId 时为空（走兼容分组）");

            Console.WriteLine("== 9. 双击改名（走真实窗口逻辑） ==");
            Store.DirOverride = Path.Combine(dir, "rename");
            Directory.CreateDirectory(Store.DirOverride);
            RenameTests();

            Console.WriteLine("== 10. 全局快捷键解析 ==");
            HotkeyDef hk1 = HotkeyDef.Parse("Ctrl+Alt+T");
            Eq(hk1.Text, "Ctrl+Alt+T", "Ctrl+Alt+T 解析后还原一致");
            Eq(hk1.Win32Modifiers, (uint)3, "Win32 修饰位 Ctrl(2)+Alt(1)=3");
            Check(hk1.Win32VirtualKey > 0, "虚拟键码有效");

            HotkeyDef hk2 = HotkeyDef.Parse("Shift+F5");
            Eq(hk2.Text, "Shift+F5", "Shift+F5 可以正常解析");
            Eq(hk2.Win32Modifiers, (uint)4, "Shift 修饰位=4");

            HotkeyDef hk3 = HotkeyDef.Parse("");
            Check(hk3.IsEmpty, "空字符串＝不设快捷键");
            Eq(hk3.Text, "未设置", "未设置时显示文案");

            HotkeyDef hk4 = HotkeyDef.Parse("Ctrl+Shift+D1");
            Eq(hk4.Text, "Ctrl+Shift+1", "数字键显示成 1 而不是 D1");

            Store hkStore = new Store();
            hkStore.Settings.Autostart = true;
            hkStore.Settings.Hotkey = "Ctrl+Shift+F2";
            hkStore.Save();
            Store hkBack = new Store();
            hkBack.Load();
            Eq(hkBack.Settings.Autostart, true, "开机启动开关存盘");
            Eq(hkBack.Settings.Hotkey, "Ctrl+Shift+F2", "快捷键存盘");

            Console.WriteLine("== 11. 子任务删除按钮可点击性 ==");
            DeleteButtonTests();

            Console.WriteLine("== 11b. 窗口拖动区域 ==");
            HeaderDragTests();

            Console.WriteLine("== 12. 存档目录与失败上报 ==");
            string goodDir = Path.Combine(dir, "storage");
            Store.DirOverride = goodDir;
            Eq(Store.DirPath, goodDir, "有可写目录时就用它");

            Store s12 = new Store();
            s12.Tasks.Add(Make("存档检查", 1, 1));
            s12.Save();
            Eq(Store.LastSaveError, null, "写成功时不报错");
            Check(File.Exists(Path.Combine(goodDir, "tasks.json")), "文件确实落在该目录");

            Store reload = new Store();
            reload.Load();
            Eq(reload.Tasks.Count, 1, "回读能拿到刚存的任务");

            Store.DirOverride = Path.Combine(dir, "不存在的盘Z", "a:b");
            Store s13 = new Store();
            s13.Tasks.Add(Make("写不进去", 1, 1));
            s13.Save();   // 不允许抛异常
            Check(Store.LastSaveError != null, "写不进去时必须上报错误，不能静默丢失");

            Console.WriteLine("== 13. 截止日期判定 ==");
            DateTime today = DateTime.Today;

            TaskItem n0 = Make("没有截止日期", 1, 1000);
            Check(!n0.IsOverdue, "没设截止日期不标红");
            Eq(n0.Deadlinetext, null, "没设截止日期不显示文案");

            TaskItem n1 = Make("今天截止", 1, 1000);
            n1.Deadline = today.ToString("yyyy-MM-dd");
            Check(n1.IsOverdue, "到截止日当天就标红");
            Eq(n1.DaysToDeadline, 0, "今天截止天数=0");
            Eq(n1.Deadlinetext, "今天截止", "今天截止的文案");

            TaskItem n2 = Make("昨天截止", 1, 1000);
            n2.Deadline = today.AddDays(-1).ToString("yyyy-MM-dd");
            Check(n2.IsOverdue, "过了截止日仍然标红");
            Eq(n2.DaysToDeadline, 1, "逾期 1 天");
            Eq(n2.Deadlinetext, "逾期 1 天", "逾期文案");

            TaskItem n3 = Make("三天前截止", 1, 1000);
            n3.Deadline = today.AddDays(-3).ToString("yyyy-MM-dd");
            Eq(n3.Deadlinetext, "逾期 3 天", "逾期 3 天文案");

            TaskItem n4 = Make("明天截止", 1, 1000);
            n4.Deadline = today.AddDays(1).ToString("yyyy-MM-dd");
            Check(!n4.IsOverdue, "明天截止还不标红");
            Eq(n4.DaysToDeadline, -1, "明天截止天数=-1");
            Eq(n4.Deadlinetext, "明天截止", "明天截止文案");

            TaskItem n5 = Make("三天后截止", 1, 1000);
            n5.Deadline = today.AddDays(3).ToString("yyyy-MM-dd");
            Check(!n5.IsOverdue, "未来日期不标红");
            Eq(n5.Deadlinetext, today.AddDays(3).ToString("MM-dd") + " 截止", "未来日期显示日期");

            TaskItem n6 = Make("乱填的日期", 1, 1000);
            n6.Deadline = "不是日期";
            Check(!n6.IsOverdue, "非法日期按未设置处理，不误标红");
            Eq(n6.Deadlinetext, null, "非法日期不显示文案");

            Console.WriteLine("== 14. 截止日期存档 ==");
            Store.DirOverride = Path.Combine(dir, "deadline");
            Store s14 = new Store();
            TaskItem d14 = Make("带截止日期", 2, 1000);
            d14.Deadline = "2026-01-31";
            s14.Tasks.Add(d14);
            s14.Save();

            Store back14 = new Store();
            back14.Load();
            Eq(back14.Tasks.Count, 1, "带截止日期的条目读回来");
            Eq(back14.Tasks[0].Deadline, "2026-01-31", "截止日期原样还原");

            Console.WriteLine("== 15. 截止日期优先排序 ==");
            TaskItem s20 = Make("重要的但没到期", 5, 1000);
            TaskItem s21 = Make("不重要但已逾期", 1, 2000);
            s21.Deadline = today.AddDays(-1).ToString("yyyy-MM-dd");
            TaskItem s22 = Make("今天到期", 3, 3000);
            s22.Deadline = today.ToString("yyyy-MM-dd");

            List<TaskItem> mix15 = new List<TaskItem>();
            mix15.Add(s20); mix15.Add(s21); mix15.Add(s22);
            AppState st15 = new AppState();
            st15.FromTasks(mix15);

            st15.Sort = "time";
            List<TaskItem> r15 = st15.SortedTodo();
            Eq(r15[0].Title, "不重要但已逾期", "按时间排序时，已逾期的仍在最前");
            Eq(r15[1].Title, "今天到期", "按时间排序时，今天到期的排在没截止日期之前");
            Eq(r15[2].Title, "重要的但没到期", "没有截止日期的排在后面");

            st15.Sort = "priority";
            List<TaskItem> r16 = st15.SortedTodo();
            Eq(r16[0].Title, "今天到期", "按重要度排序时，到期的组里重要度高的仍在前");
            Eq(r16[1].Title, "不重要但已逾期", "到期组里重要度低的排后面");
            Eq(r16[2].Title, "重要的但没到期", "没到期的排在最末（即使重要度最高）");

            Console.WriteLine("== 15b. 时间排序：离到期越近越靠前，无截止按添加时间 ==");
            TaskItem sortD1 = Make("五天后到期", 5, 100);
            sortD1.Deadline = today.AddDays(5).ToString("yyyy-MM-dd");
            TaskItem sortD2 = Make("后天到期-后添加", 2, 4000);
            sortD2.Deadline = today.AddDays(2).ToString("yyyy-MM-dd");
            TaskItem sortD3 = Make("后天到期-先添加", 1, 500);
            sortD3.Deadline = sortD2.Deadline;
            TaskItem sortD4 = Make("今天到期-后添加", 1, 3000);
            sortD4.Deadline = today.ToString("yyyy-MM-dd");
            TaskItem sortD5 = Make("今天到期-先添加", 4, 800);
            sortD5.Deadline = sortD4.Deadline;
            TaskItem sortD6 = Make("一天前已逾期", 1, 2000);
            sortD6.Deadline = today.AddDays(-1).ToString("yyyy-MM-dd");
            TaskItem sortNo1 = Make("无截止-后添加", 5, 2500);
            TaskItem sortNo2 = Make("无截止-先添加", 3, 100);

            List<TaskItem> sortMix = new List<TaskItem>();
            sortMix.Add(sortNo1); sortMix.Add(sortD1); sortMix.Add(sortD4);
            sortMix.Add(sortNo2); sortMix.Add(sortD2); sortMix.Add(sortD6);
            sortMix.Add(sortD5); sortMix.Add(sortD3);
            AppState stSortTime = new AppState();
            stSortTime.FromTasks(sortMix);
            stSortTime.Sort = "time";
            List<TaskItem> sortByDeadline = stSortTime.SortedTodo();
            Eq(sortByDeadline[0].Title, "一天前已逾期", "时间排序：已逾期的排最前");
            Eq(sortByDeadline[1].Title, "今天到期-先添加", "时间排序：今天到期的排在更远日期之前，同一天先添加的在前");
            Eq(sortByDeadline[2].Title, "今天到期-后添加", "时间排序：同一天到期后添加的在后");
            Eq(sortByDeadline[3].Title, "后天到期-先添加", "时间排序：离到期更近的排在更远的前面，同一天先添加的在前");
            Eq(sortByDeadline[4].Title, "后天到期-后添加", "时间排序：同一天到期后添加的在后(2)");
            Eq(sortByDeadline[5].Title, "五天后到期", "时间排序：到期日最晚的在有截止日期的组里排最后");
            Eq(sortByDeadline[6].Title, "无截止-先添加", "时间排序：没有截止日期的排在后面，先添加的在前（不受重要度影响）");
            Eq(sortByDeadline[7].Title, "无截止-后添加", "时间排序：没有截止日期的按添加时间，后添加的在后");

            Console.WriteLine("== 15c. 子项截止日期参与时间排序 ==");
            TaskItem sortSubSoon = Make("未完成子项明天到期", 1, 9000, false);
            sortSubSoon.Subs[0].Deadline = today.AddDays(1).ToString("yyyy-MM-dd");
            TaskItem sortSubDone = Make("已完成子项截止不算", 5, 100, true);
            sortSubDone.Subs[0].Deadline = today.AddDays(-10).ToString("yyyy-MM-dd");
            TaskItem sortOwnLater = Make("自己三天后到期", 2, 300);
            sortOwnLater.Deadline = today.AddDays(3).ToString("yyyy-MM-dd");
            List<TaskItem> sortSubMix = new List<TaskItem>();
            sortSubMix.Add(sortSubDone); sortSubMix.Add(sortOwnLater); sortSubMix.Add(sortSubSoon);
            AppState stSortSub = new AppState();
            stSortSub.FromTasks(sortSubMix);
            stSortSub.Sort = "time";
            List<TaskItem> sortSubByDeadline = stSortSub.SortedTodo();
            Eq(sortSubByDeadline[0].Title, "未完成子项明天到期", "时间排序：父项没设截止日期时，未完成子项的最近截止日期也参与排序");
            Eq(sortSubByDeadline[1].Title, "自己三天后到期", "时间排序：自己的截止日期排在更远的位置");
            Eq(sortSubByDeadline[2].Title, "已完成子项截止不算", "时间排序：已完成的子项截止日期不算，按无截止日期排后面");

            List<SubTask> subs15 = new List<SubTask>();
            subs15.Add(new SubTask("x1", "普通A", false));
            SubTask lateSub = new SubTask("x2", "逾期的B", false);
            lateSub.Deadline = today.AddDays(-2).ToString("yyyy-MM-dd");
            subs15.Add(lateSub);
            subs15.Add(new SubTask("x3", "普通C", false));

            List<SubTask> ordered15 = AppState.SortedSubs(subs15);
            Eq(ordered15[0].Title, "逾期的B", "子项里到期的排最前");
            Eq(ordered15[1].Title, "普通A", "其余子项保持原顺序(1)");
            Eq(ordered15[2].Title, "普通C", "其余子项保持原顺序(2)");

            Console.WriteLine("== 16. 子工作项截止日期存档 ==");
            Store.DirOverride = Path.Combine(dir, "subdeadline");
            Store s16 = new Store();
            TaskItem p16 = Make("带子项截止", 2, 1000, false, false);
            p16.Subs[0].Deadline = "2026-03-15";
            s16.Tasks.Add(p16);
            s16.Save();

            Store back16 = new Store();
            back16.Load();
            Eq(back16.Tasks.Count, 1, "父项读回来");
            Eq(back16.Tasks[0].Subs[0].Deadline, "2026-03-15", "子项截止日期原样还原");
            Eq(back16.Tasks[0].Subs[1].Deadline, "", "没设截止日期的子项保持空");

            Console.WriteLine("== 17. 子项到期冒泡到父项 ==");
            TaskItem p17 = Make("父项没截止但有到期子项", 1, 1000, false, false);
            p17.Subs[0].Deadline = today.AddDays(-1).ToString("yyyy-MM-dd");
            Check(p17.IsOverdue, "子项到期时父项也算到期（会标红、会置顶）");
            Check(!p17.OwnOverdue, "父项自己的截止日期仍算没设");
            Eq(p17.DueSubCount, 1, "到期子项计数 1");
            Eq(p17.DueSubText, "1 项具体工作到期", "父项显示子项到期说明");
            Eq(p17.Deadlinetext, null, "父项自己的截止文案仍是空");

            p17.Subs[0].Done = true;
            Check(!p17.IsOverdue, "子项做完后父项不再算到期");
            Eq(p17.DueSubCount, 0, "完成的子项不计数");
            Eq(p17.DueSubText, null, "不再显示子项到期说明");

            TaskItem p18 = Make("两个子项都到期", 1, 2000, false, false, false);
            p18.Subs[0].Deadline = today.ToString("yyyy-MM-dd");
            p18.Subs[2].Deadline = today.AddDays(-3).ToString("yyyy-MM-dd");
            Eq(p18.DueSubCount, 2, "两个到期子项都算");
            Eq(p18.DueSubText, "2 项具体工作到期", "多条时显示数量");

            TaskItem p19 = Make("自己到期且子项也到期", 1, 3000, false);
            p19.Deadline = today.AddDays(-1).ToString("yyyy-MM-dd");
            p19.Subs[0].Deadline = today.AddDays(-1).ToString("yyyy-MM-dd");
            Check(p19.OwnOverdue && p19.IsOverdue, "自身到期时仍为到期");
            Eq(p19.Deadlinetext, "逾期 1 天", "自身文案照常显示");
            Eq(p19.DueSubText, "1 项具体工作到期", "同时也能看到子项到期");

            List<TaskItem> mix17 = new List<TaskItem>();
            TaskItem p20 = Make("子项到期的父项", 1, 1000, false);
            p20.Subs[0].Deadline = today.AddDays(-2).ToString("yyyy-MM-dd");
            TaskItem p21 = Make("重要但都没到期", 5, 2000, false);
            mix17.Add(p21);
            mix17.Add(p20);
            AppState st17 = new AppState();
            st17.FromTasks(mix17);
            st17.Sort = "priority";
            Eq(st17.SortedTodo()[0].Title, "子项到期的父项", "子项到期会让父项排到重要度更高的前面");

            Console.WriteLine("== 18. 重复规则 ==");
            TaskItem rep = Make("每天喝水", 2, 1000);
            rep.Repeat = RepeatMode.Daily;
            Check(rep.Repeats, "每天是重复事项");
            Eq(rep.RepeatText, "每天", "重复文案");
            Eq(RepeatMode.Next(today, RepeatMode.Daily), today.AddDays(1), "每天：下一次是明天");
            Eq(RepeatMode.Next(today, RepeatMode.Weekly), today.AddDays(7), "每周：下一次是下周同一天");
            Eq(RepeatMode.Next(today.AddDays(-5), RepeatMode.Daily), today.AddDays(1),
                "每天事项过期 5 天后，下一次沿原定节奏跳到明天（不是补一堆过期）");

            // 锚点不漂移：每周始终落在原来那个星期几
            DateTime anchorWeekly = today.AddDays(-3);
            DateTime nextWeekly = RepeatMode.Next(anchorWeekly, RepeatMode.Weekly);
            Eq(nextWeekly, anchorWeekly.AddDays(7), "每周：从原定日期 +7，不被完成时间带偏");
            Eq(nextWeekly.DayOfWeek, anchorWeekly.DayOfWeek, "每周：星期几保持不变");

            DateTime anchorLong = today.AddDays(-10);
            DateTime nextLong = RepeatMode.Next(anchorLong, RepeatMode.Weekly);
            Eq(nextLong, anchorLong.AddDays(14), "每周：错过一期就跳到下一期（仍锚在原定星期几）");
            Eq(nextLong.DayOfWeek, anchorLong.DayOfWeek, "跳过之后星期几依然不变");

            Eq(RepeatMode.Next(today.AddDays(3), RepeatMode.Daily), today.AddDays(4),
                "还没到期时，下一次就是原定日期 +1 天");
            Eq(RepeatMode.Next(null, RepeatMode.Weekly), today.AddDays(7), "没设截止日期就从今天起算");
            Eq(RepeatMode.Normalize("乱写"), "", "非法重复规则被归一成不重复");

            TaskItem nextRep = rep.CloneNext(today.AddDays(1).ToString("yyyy-MM-dd"));
            Eq(nextRep.Title, "每天喝水", "下一次沿用标题");
            Eq(nextRep.Importance, 2, "下一次沿用重要度");
            Eq(nextRep.Repeat, RepeatMode.Daily, "下一次仍然重复");
            Check(!nextRep.Completed, "下一次是未完成");
            Check(nextRep.Id != rep.Id, "下一次是新条目");

            TaskItem withSubs = Make("带子项的重复", 1, 1000, true, true);
            withSubs.Repeat = RepeatMode.Weekly;
            TaskItem nextSubs = withSubs.CloneNext("2026-06-01");
            Eq(nextSubs.Subs.Count, 2, "子项数量复制过来");
            Eq(nextSubs.Subs[0].Done, false, "下一次的子项重置为未完成");
            Eq(nextSubs.Deadline, "2026-06-01", "下一次用新的截止日期");

            TaskItem seriesSrc = Make("带系列的重复", 1, 1000);
            seriesSrc.Repeat = RepeatMode.Weekly;
            seriesSrc.SeriesId = "series-copy";
            TaskItem seriesNext = seriesSrc.CloneNext("2026-06-08");
            Eq(seriesNext.SeriesId, "series-copy", "下一次沿用同一个系列标识");
            Eq(Make("一次性", 1, 1000).RepeatSeriesKey, null, "非重复事项不参与系列归并");

            Console.WriteLine("== 18b. 已完成页：重复事项只显示最近一次 ==");
            long tNow = TaskItem.Now();
            long tDay = 24L * 60L * 60L * 1000L;

            TaskItem r1 = Make("每天背单词", 2, 1000);
            r1.Repeat = RepeatMode.Daily; r1.SeriesId = "series-words";
            r1.MarkCompleted(tNow - 2 * tDay);
            TaskItem r2 = Make("每天背单词", 2, 2000);
            r2.Repeat = RepeatMode.Daily; r2.SeriesId = "series-words";
            r2.MarkCompleted(tNow - tDay);
            TaskItem r3 = Make("每天背单词", 2, 3000);
            r3.Repeat = RepeatMode.Daily; r3.SeriesId = "series-words";
            r3.MarkCompleted(tNow);
            TaskItem rActive = Make("每天背单词", 2, 4000);
            rActive.Repeat = RepeatMode.Daily; rActive.SeriesId = "series-words";
            List<TaskItem> seriesAll = new List<TaskItem>();
            seriesAll.Add(r1); seriesAll.Add(r3); seriesAll.Add(r2); seriesAll.Add(rActive);
            AppState stRep = new AppState();
            stRep.FromTasks(seriesAll);
            Eq(stRep.Done.Count, 1, "同一重复事项完成 3 次：已完成页只显示 1 条");
            Check(stRep.Done[0] == r3, "显示的是完成时间最近的一次（与数据存放顺序无关）");
            Eq(stRep.HiddenDone, 2, "更早的 2 条完成记录只是收起");
            Eq(seriesAll.Count, 4, "更早的完成记录没有被删除");
            Check(r1.Completed && r2.Completed && r3.Completed, "被收起的记录完成状态不变");
            Eq(stRep.Todo.Count, 1, "未完成的下一次只留在待办页");
            Check(stRep.Todo[0] == rActive, "待办页里是还没完成的下一次");
            Eq(stRep.DoneToday, 1, "今日完成按实际完成次数统计");

            // 下一次也完成后：已完成页换成新完成的这条，旧的那条退到隐藏
            rActive.MarkCompleted(tNow + 1L);
            stRep.FromTasks(seriesAll);
            Eq(stRep.Done.Count, 1, "再完成一次后仍只显示 1 条");
            Check(stRep.Done[0] == rActive, "显示换成最新完成的这一次");
            Eq(stRep.HiddenDone, 3, "之前完成的 3 条都还在，只是不显示");
            Eq(stRep.DoneToday, 2, "同一天完成两次：今日完成仍按实际完成次数统计");

            // 不属于重复事项的同名条目：不受影响，每条都显示
            TaskItem o1 = Make("交周报", 1, 5000); o1.MarkCompleted(tNow - 2000);
            TaskItem o2 = Make("交周报", 1, 6000); o2.MarkCompleted(tNow - 1000);
            TaskItem o3 = Make("交周报", 1, 7000);
            List<TaskItem> onceAll = new List<TaskItem>();
            onceAll.Add(o1); onceAll.Add(o2); onceAll.Add(o3);
            AppState stOnce = new AppState();
            stOnce.FromTasks(onceAll);
            Eq(stOnce.Done.Count, 2, "普通一次性事项同名也各自显示，不合并");
            Eq(stOnce.HiddenDone, 0, "普通事项不产生隐藏记录");

            // 两个独立的重复事项即使标题相同，也不互相合并
            TaskItem h1 = Make("喝水", 1, 1000);
            h1.Repeat = RepeatMode.Daily; h1.SeriesId = "series-habit-a"; h1.MarkCompleted(tNow - 1000);
            TaskItem h2 = Make("喝水", 1, 2000);
            h2.Repeat = RepeatMode.Daily; h2.SeriesId = "series-habit-b"; h2.MarkCompleted(tNow);
            List<TaskItem> sameTitle = new List<TaskItem>();
            sameTitle.Add(h1); sameTitle.Add(h2);
            AppState stSame = new AppState();
            stSame.FromTasks(sameTitle);
            Eq(stSame.Done.Count, 2, "同名但系列标识不同的重复事项各自显示最近一次");
            Eq(stSame.HiddenDone, 0, "不同系列之间不隐藏");

            // 旧存档没有 seriesId：按 重复规则 + 标题 兼容归组
            TaskItem l1 = Make("吃维生素", 1, 1000); l1.Repeat = RepeatMode.Daily; l1.MarkCompleted(tNow - 2 * tDay);
            TaskItem l2 = Make("吃维生素", 1, 2000); l2.Repeat = RepeatMode.Daily; l2.MarkCompleted(tNow - tDay);
            TaskItem l3 = Make("吃维生素", 1, 3000); l3.Repeat = RepeatMode.Daily;
            TaskItem lw = Make("吃维生素", 1, 2500); lw.Repeat = RepeatMode.Weekly; lw.MarkCompleted(tNow - 12L * 60L * 60L * 1000L);
            List<TaskItem> legacy = new List<TaskItem>();
            legacy.Add(l1); legacy.Add(l2); legacy.Add(l3); legacy.Add(lw);
            AppState stLegacy = new AppState();
            stLegacy.FromTasks(legacy);
            Eq(stLegacy.Done.Count, 2, "旧数据无系列标识：每天的合成一条，每周的是另一组");
            Check(stLegacy.Done.Contains(l2) && stLegacy.Done.Contains(lw), "旧数据每组显示最近完成的一次");
            Eq(stLegacy.HiddenDone, 1, "旧数据里更早的那次被收起");
            Eq(stLegacy.Todo.Count, 1, "旧数据里未完成的下一次还在待办页");

            // 最近一条被恢复后：上一条（仍是已完成）自动成为最近完成并显示
            rActive.Uncomplete();
            AppState stRestored = new AppState();
            stRestored.FromTasks(seriesAll);
            Eq(stRestored.Done.Count, 1, "最近一条恢复后，上一条最近完成的记录自动补位");
            Check(stRestored.Done[0] == r3, "补位显示的是更早一次完成记录");
            Eq(stRestored.HiddenDone, 2, "其余更早的仍收起");
            Eq(seriesAll.Count, 4, "恢复不改动、不删除任何历史记录");

            // 存盘往返：系列标识持久化，重新载入后仍按系列归并
            string seriesDir = Path.Combine(dir, "series");
            Store.DirOverride = seriesDir;
            Store sRep = new Store();
            TaskItem sr1 = Make("存盘系列", 1, 1000); sr1.Repeat = RepeatMode.Weekly; sr1.SeriesId = "series-saved"; sr1.MarkCompleted(tNow - 1000);
            TaskItem sr2 = Make("存盘系列", 1, 2000); sr2.Repeat = RepeatMode.Weekly; sr2.SeriesId = "series-saved"; sr2.MarkCompleted(tNow);
            TaskItem sr3 = Make("存盘系列", 1, 3000); sr3.Repeat = RepeatMode.Weekly; sr3.SeriesId = "series-saved";
            sRep.Tasks.Add(sr1); sRep.Tasks.Add(sr2); sRep.Tasks.Add(sr3);
            sRep.Save();
            Store sRepBack = new Store();
            sRepBack.Load();
            Eq(sRepBack.Tasks.Count, 3, "系列存盘：三条记录都在");
            Eq(sRepBack.Tasks[0].SeriesId, "series-saved", "系列标识存盘还原(已完成)");
            Eq(sRepBack.Tasks[2].SeriesId, "series-saved", "系列标识存盘还原(待办)");
            AppState stRepBack = new AppState();
            stRepBack.FromTasks(sRepBack.Tasks);
            Eq(stRepBack.Done.Count, 1, "重新载入后已完成页仍只显示最近一次");
            Eq(stRepBack.Done[0].Id, sr2.Id, "重新载入后显示的是最近完成的那条");

            DoneViewTests();
            RepeatWindowTests(dir);

            Console.WriteLine("== 19. 导出 / 导入往返 ==");
            TaskItem e1 = Make("带逗号,和引号\"的标题", 4, 1000, true);
            e1.Deadline = "2026-02-10";
            e1.Subs[0].Done = true;
            e1.Subs[0].Deadline = "2026-02-09";
            TaskItem e2 = Make("已完成的一条", 2, 2000);
            e2.MarkCompleted(TaskItem.Now());
            e2.Repeat = RepeatMode.Daily;

            List<TaskItem> export = new List<TaskItem>();
            export.Add(e1);
            export.Add(e2);

            string md = Transfer.ToMarkdown(export, DateTime.Now);
            List<TaskItem> mdBack = Transfer.ParseMarkdown(md);
            Eq(mdBack.Count, 2, "Markdown 往返：条数一致");
            Eq(mdBack[0].Title, "带逗号,和引号\"的标题", "Markdown 往返：标题原样");
            Eq(mdBack[0].Importance, 4, "Markdown 往返：重要度");
            Eq(mdBack[0].Deadline, "2026-02-10", "Markdown 往返：截止日期");
            Eq(mdBack[0].Subs.Count, 1, "Markdown 往返：子项");
            Eq(mdBack[0].Subs[0].Done, true, "Markdown 往返：子项完成状态");
            Eq(mdBack[1].Completed, true, "Markdown 往返：完成状态");
            Eq(mdBack[1].Repeat, RepeatMode.Daily, "Markdown 往返：重复规则");

            string csv = Transfer.ToCsv(export);
            List<TaskItem> csvBack = Transfer.ParseCsv(csv);
            Eq(csvBack.Count, 2, "CSV 往返：条数一致");
            Eq(csvBack[0].Title, "带逗号,和引号\"的标题", "CSV 往返：带引号逗号的标题");
            Eq(csvBack[0].Importance, 4, "CSV 往返：重要度");
            Eq(csvBack[0].Deadline, "2026-02-10", "CSV 往返：截止日期");
            Eq(csvBack[0].Subs.Count, 1, "CSV 往返：子项挂回父项");
            Eq(csvBack[0].Subs[0].Done, true, "CSV 往返：子项完成状态");
            Eq(csvBack[1].Repeat, RepeatMode.Daily, "CSV 往返：重复规则");
            Eq(csvBack[1].Completed, true, "CSV 往返：完成状态");

            Eq(Transfer.Parse("").Count, 0, "空文本导入得到 0 条");
            Eq(Transfer.Parse("随便写点什么\n没有列表格式").Count, 0, "没有格式的文本不会瞎导入");

            Console.WriteLine("== 20. 贴边吸附 ==");
            Rect work = new Rect(0, 0, 1000, 800);
            System.Windows.Point p1 = MainWindow.SnapToEdges(6, 300, 400, 500, work, 14);
            Eq(p1.X, 0.0, "靠近左边缘吸附到 0");
            System.Windows.Point p2 = MainWindow.SnapToEdges(595, 300, 400, 500, work, 14);
            Eq(p2.X, 600.0, "右侧贴近时吸附（右边界对 1000）");
            System.Windows.Point p3 = MainWindow.SnapToEdges(300, 4, 400, 500, work, 14);
            Eq(p3.Y, 0.0, "靠近上边缘吸附");
            System.Windows.Point p4 = MainWindow.SnapToEdges(300, 297, 400, 500, work, 14);
            Eq(p4.Y, 300.0, "底部贴近时吸附（下边界对 800）");
            System.Windows.Point p5 = MainWindow.SnapToEdges(300, 150, 400, 500, work, 14);
            Check(Math.Abs(p5.X - 300) < 0.01 && Math.Abs(p5.Y - 150) < 0.01, "离边远时不吸附");
            System.Windows.Point p6 = MainWindow.SnapToEdges(8, 5, 400, 500, work, 14);
            Check(Math.Abs(p6.X) < 0.01 && Math.Abs(p6.Y) < 0.01, "左上角同时吸附");

            Console.WriteLine("== 21. 托盘图标 ==");
            Tray tray = new Tray();
            tray.Show("待办清单", true);
            Console.WriteLine("  [诊断] Available=" + tray.Available + "  LastError=" + tray.LastError +
                              "  Failure=" + (tray.FailureText == null ? "(无)" : tray.FailureText));

            Check(tray.Available || tray.FailureText != null, "托盘注册结果能判定：成功或说得出原因");
            if (!tray.Available)
                Check(tray.LastError != 0, "失败时带上 Win32 错误码，便于定位");

            System.Drawing.Icon ic = tray.CurrentIcon;
            Check(ic != null, "图标对象已创建");

            bool drawable = false;
            if (ic != null)
            {
                try
                {
                    using (System.Drawing.Bitmap bmp = ic.ToBitmap())
                    {
                        drawable = bmp.Width > 0 && bmp.Height > 0;
                    }
                }
                catch
                {
                    drawable = false;
                }
            }
            // 之前的 bug：克隆后立刻销毁句柄，图标变成一张废图 → 托盘里看不见
            Check(drawable, "图标句柄仍然有效（能取到像素，没有被提前销毁）");
            tray.Dispose();
            Check(tray.CurrentIcon == null, "销毁后图标引用清空");

            Console.WriteLine("== 22. 托盘不可用时缩成小球 ==");
            try
            {
                TestHost mh = new TestHost();
                Store mst = new Store();
                mst.Tasks.Add(Make("小球测试", 1, 1000));
                MainWindow mw = new MainWindow(mst);

                Check(!mw.MiniBarVisible, "一开始没有小球");
                mw.CollapseToMiniBar();
                Check(mw.MiniBarVisible, "缩起来后小球出现了（不会被藏得找不回）");
                Check(!mw.IsVisible, "主窗口已经隐藏");

                mw.RestoreFromMiniBar();
                Check(!mw.MiniBarVisible, "恢复后小球收起");
                Check(mw.IsVisible, "主窗口回来了");
                mw.Close();
            }
            catch (Exception ex)
            {
                Check(false, "小球测试异常: " + ex.GetType().Name + " " + ex.Message);
            }

            Console.WriteLine("== 23. 显示/隐藏：左键只显示，快捷键切换 =");
            try
            {
                TestHost th2 = new TestHost();
                Store tst = new Store();
                tst.Tasks.Add(Make("切换测试", 1, 1000));
                MainWindow tw = new MainWindow(tst);

                tw.Show();
                Check(tw.IsVisible, "先显示出来");

                // 托盘左键 = 只显示：可见时再点也不会收起来
                tw.ShowFromTray();
                Check(tw.IsVisible, "左键（只显示）：窗口可见时再点仍是可见");
                tw.ShowFromTray();
                Check(tw.IsVisible, "连点两次左键也不会把窗口收起来");

                // 全局快捷键 = 显示/隐藏切换，且后台时一次按键就生效
                tw.ToggleForTest();
                Check(!tw.IsVisible, "快捷键：一次按键就隐藏（不需要摁两次）");
                tw.ToggleForTest();
                Check(tw.IsVisible, "快捷键：再按一次窗口回来");
                tw.ToggleForTest();
                Check(!tw.IsVisible, "快捷键：第三次又隐藏（来回都灵）");

                // 从隐藏状态用左键唤回
                tw.ShowFromTray();
                Check(tw.IsVisible, "左键能从托盘唤回");
                tw.Close();
            }
            catch (Exception ex)
            {
                Check(false, "切换测试异常: " + ex.GetType().Name + " " + ex.Message);
            }

            Console.WriteLine("== 23c. 托盘右键菜单文案跟随可见状态 =");
            Check(Tray.ShowHideLabel(true) == "隐藏窗口", "窗口可见时菜单显示「隐藏窗口」");
            Check(Tray.ShowHideLabel(false) == "显示窗口", "窗口已隐藏时菜单显示「显示窗口」");
            Check(Tray.ShowHideLabel(true) != "显示 / 隐藏", "不再使用含糊的「显示 / 隐藏」文案");

            Console.WriteLine("== 23b. 列表区域不会抢键盘焦点（Ctrl+T 虚线框）=");
            try
            {
                TestHost h3 = new TestHost();
                h3.Data.Todo.Add(Make("焦点测试", 1, 1000));
                UiBuilder b3 = new UiBuilder(h3);
                System.Windows.Controls.Border root3 = b3.Build(Theme.Create(true), 420, 680);
                root3.Measure(new Size(420, 680));
                root3.Arrange(new Rect(0, 0, 420, 680));
                root3.UpdateLayout();

                int scrollViewers = 0;
                bool anyFocusable = false;
                foreach (DependencyObject d in Descendants(root3))
                {
                    System.Windows.Controls.ScrollViewer sv = d as System.Windows.Controls.ScrollViewer;
                    if (sv != null)
                    {
                        scrollViewers++;
                        if (sv.Focusable) anyFocusable = true;
                    }
                }
                Check(scrollViewers > 0, "找得到列表的 ScrollViewer");
                Check(!anyFocusable, "ScrollViewer 不可聚焦 —— 窗口激活时不会再画出虚线焦点框");
            }
            catch (Exception ex)
            {
                Check(false, "焦点测试异常: " + ex.GetType().Name + " " + ex.Message);
            }

            PopupMaskTests();

            Console.WriteLine("== 24. 开机启动用最高权限（计划任务）=");
            string createArgs = Startup.BuildCreateArgs(@"C:\工具\待办清单.exe");
            Check(createArgs.Contains("/sc onlogon"), "登录时触发（onlogon）");
            Check(createArgs.Contains("/rl highest"), "以最高权限运行（highest）—— 开机启动就是管理员权限");
            // schtasks 会把 \"...\" 还原成带引号的路径（已实测：任务 XML 里是 "C:\...\待办清单.exe"），
            // 这样路径含空格也不会被截断
            Check(createArgs.Contains("\\\"C:\\工具\\待办清单.exe\\\""), "程序路径用转义引号包住（schtasks 会还原成带引号的完整路径）");
            Check(createArgs.Contains(Startup.TaskName), "任务名固定为 FocusTodo，便于反复覆盖");
            Check(Startup.BuildDeleteArgs().Contains("/delete"), "关闭时能删除任务");
            Check(Startup.BuildQueryArgs().Contains("/query"), "能查询任务是否存在");
            Console.WriteLine("  [参数] " + createArgs);

            Console.WriteLine("== 25. 托盘菜单点外面会关（管理员权限下的点击收不到）=");
            // 判定逻辑：落在菜单矩形外才关，落在里面交给菜单自己处理
            Rect menuRect = new Rect(100, 100, 200, 150);
            Check(!MenuDismiss.ShouldDismiss(menuRect, 150, 150), "点在菜单内部：不关闭");
            Check(!MenuDismiss.ShouldDismiss(menuRect, 100, 100), "点在菜单左上角边界：不关闭");
            Check(!MenuDismiss.ShouldDismiss(menuRect, 299, 249), "点在菜单右下角内侧：不关闭");
            Check(MenuDismiss.ShouldDismiss(menuRect, 50, 50), "点在菜单左上外侧（桌面空白）：关闭");
            Check(MenuDismiss.ShouldDismiss(menuRect, 400, 400), "点在菜单右下外侧：关闭");
            Check(MenuDismiss.ShouldDismiss(menuRect, 150, 60), "点在菜单正上方：关闭");
            // 还没量到矩形时不能关，否则菜单刚弹出就被自己关掉
            Check(!MenuDismiss.ShouldDismiss(Rect.Empty, 10, 10), "矩形为空（刚打开还没量到）：不关闭");
            Check(!MenuDismiss.ShouldDismiss(new Rect(0, 0, 0, 0), 10, 10), "零尺寸矩形：不关闭");

            // 钩子必须真的装上，否则"点外面关闭"根本不生效
            bool hookOk = false;
            try
            {
                System.Windows.Controls.ContextMenu probeMenu = new System.Windows.Controls.ContextMenu();
                MenuDismiss dismissHook = MenuDismiss.Attach(probeMenu);
                // 不真正打开菜单，只验证钩子本身能装
                System.Reflection.MethodInfo install = typeof(MenuDismiss).GetMethod(
                    "Install", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (install != null && dismissHook != null) install.Invoke(dismissHook, null);
                hookOk = dismissHook != null && dismissHook.Installed;
                MenuDismiss.Detach();
                Check(!dismissHook.Installed, "卸载后钩子已移除");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  [诊断] 钩子安装异常: " + ex.Message);
            }
            Check(hookOk, "低级鼠标钩子能成功安装（否则点桌面不会关闭菜单）");

            Console.WriteLine("== 26. 开机启动：意图优先、不悄悄关掉 ==");
            // 用户意图 + 系统实际状态 → 该做什么
            Eq(Startup.Plan(true, true), AutostartAction.Create, "意图开且系统有 → 确保/刷新任务（路径换了也跟上）");
            Eq(Startup.Plan(true, false), AutostartAction.Create, "意图开但任务不见了 → 补建（不再默默清成关）");
            Eq(Startup.Plan(false, true), AutostartAction.Adopt, "意图关但系统有 → 认下来（开关显示为开）");
            Eq(Startup.Plan(false, false), AutostartAction.None, "关且没有 → 什么都不做");

            // 旧行为会把"意图开但查不到"变成关：这里验证新逻辑不会再做这种决定
            Check(Startup.Plan(true, false) != AutostartAction.None,
                "查不到启动项时不会把用户的意图丢掉");

            Console.WriteLine("== 27. 开机自启时托盘未就绪：自动重试 ==");
            try
            {
                TestHost rh = new TestHost();
                Store rst = new Store();
                rst.Tasks.Add(Make("重试测试", 1, 1000));
                MainWindow rw = new MainWindow(rst);

                // 这台测试机（普通权限）托盘必然不可用，正好验证"失败后起重试"
                if (!rw.TrayRegistered)
                {
                    Check(rw.TrayRetryActive, "托盘注册失败后自动重试已启动（不依赖会被告 UIPI 拦掉的广播）");
                    Check(rw.TrayRetryCount == 0, "刚启动还没到第一次重试");
                }
                else
                {
                    Check(!rw.TrayRetryActive, "托盘已注册成功时不需要重试");
                }
                rw.Close();
            }
            catch (Exception ex)
            {
                Check(false, "重试测试异常: " + ex.GetType().Name + " " + ex.Message);
            }

            Console.WriteLine("== 28. 任务栏最小化与收起动画 ==");
            MinimizeTests();

            Console.WriteLine("== 29. 行内输入：点空白处保存 ==");
            ClickAwayTests(dir);

            Console.WriteLine();
            Console.WriteLine("RESULT  pass=" + _pass + "  fail=" + _fail);
        }

        /// <summary>模拟抬起一次左键（走真实 WPF 鼠标事件路由，但不移动系统鼠标）。</summary>
        static void RaiseLeftMouseUp(UIElement target)
        {
            MouseButtonEventArgs e = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left);
            e.RoutedEvent = Mouse.MouseUpEvent;
            target.RaiseEvent(e);
        }

        static UIElement ClickAwayBlank(MainWindow w)
        {
            // _holder 是窗口内容根，点击它（未落在任何控件上）就是点空白背景
            System.Windows.Controls.Grid shell = (System.Windows.Controls.Grid)w.Content;
            System.Windows.Controls.Border holder = (System.Windows.Controls.Border)shell.Children[0];
            return (UIElement)holder.Child;
        }

        /// <summary>
        /// 设置 / 这条的设置 打开时，整窗遮罩不能铺到主卡片圆角以外 ——
        /// 否则四个圆角会被填成直角，看起来像给软件外面又套了一个方框。
        /// </summary>
        static void PopupMaskTests()
        {
            Console.WriteLine("== 23d. 设置遮罩要跟着窗口圆角收边 ==");
            try
            {
                TestHost h = new TestHost();
                TaskItem task = Make("遮罩测试", 1, 1000);
                h.Data.Todo.Add(task);

                foreach (bool taskPanel in new bool[] { false, true })
                {
                    if (taskPanel) h.Data.SettingsTask = task;
                    else h.Data.ShowSettings = true;
                    string label = taskPanel ? "这条的设置" : "设置";

                    UiBuilder b = new UiBuilder(h);
                    System.Windows.Controls.Border root = b.Build(Theme.Create(true), 420, 680);
                    root.Measure(new Size(420, 680));
                    root.Arrange(new Rect(0, 0, 420, 680));
                    root.UpdateLayout();

                    System.Windows.Controls.Border mask = null;
                    foreach (DependencyObject d in Descendants(root))
                    {
                        System.Windows.Controls.Border bd = d as System.Windows.Controls.Border;
                        if (bd == null) continue;
                        SolidColorBrush br = bd.Background as SolidColorBrush;
                        if (br != null && br.Color.A == 0xA6 && br.Color.R == 0 && br.Color.G == 0 && br.Color.B == 0)
                        {
                            mask = bd;
                            break;
                        }
                    }
                    Check(mask != null, label + "：找得到整窗遮罩");
                    if (mask == null) continue;

                    Eq(mask.ActualWidth, root.ActualWidth - 2, label + "：遮罩宽度按边框内区铺满");
                    Eq(mask.ActualHeight, root.ActualHeight - 2, label + "：遮罩高度按边框内区铺满");
                    Check(mask.CornerRadius.TopLeft == 13 && mask.CornerRadius.TopRight == 13
                        && mask.CornerRadius.BottomLeft == 13 && mask.CornerRadius.BottomRight == 13,
                        label + "：遮罩四角带圆角，贴合主卡片的圆角");

                    // 真的画一遍：四个圆角弧线以外的像素必须是全透明，不能有遮罩的黑色。
                    System.Windows.Media.Imaging.RenderTargetBitmap rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                        840, 1360, 192, 192, PixelFormats.Pbgra32);
                    rtb.Render(root);
                    int[][] pts = new int[][]
                    {
                        new int[] { 1, 1 }, new int[] { 838, 1 },
                        new int[] { 1, 1358 }, new int[] { 838, 1358 }
                    };
                    bool cornersClear = true;
                    foreach (int[] p in pts)
                    {
                        byte[] px = new byte[4];
                        rtb.CopyPixels(new Int32Rect(p[0], p[1], 1, 1), px, 4, 0);
                        if (px[3] != 0) cornersClear = false;
                    }
                    Check(cornersClear, label + "：四个圆角外没有铺到遮罩（不会多出一圈方框）");
                }
            }
            catch (Exception ex)
            {
                Check(false, "设置遮罩测试异常: " + ex.GetType().Name + " " + ex.Message);
            }
        }

        static void ClickAwayTests(string dir)
        {
            MainWindow w = null;
            try
            {
                Store.DirOverride = Path.Combine(dir, "click-away");
                Directory.CreateDirectory(Store.DirOverride);
                Store s = new Store();
                w = new MainWindow(s);
                w.Show();
                PumpDispatcherFor(60);

                w.BeginAddTask();
                PumpDispatcherFor(30);
                System.Windows.Controls.TextBox input = w.PendingEditInput;
                FrameworkElement editor = w.PendingEditSurface;
                Check(w.State.AddingTask && input != null, "新建时出现输入框");

                input.Text = "  点空白保存的新事项  ";
                RaiseLeftMouseUp(input);
                Check(w.State.AddingTask, "点在输入框文字上不提交");
                Eq(s.Tasks.Count, 0, "点输入框内不会多出事项");

                RaiseLeftMouseUp(editor);
                Check(w.State.AddingTask, "点在输入框外框（内边距）上也不提交");
                Eq(s.Tasks.Count, 0, "点输入框外框不会多出事项");

                RaiseLeftMouseUp(ClickAwayBlank(w));
                Check(!w.State.AddingTask, "点空白处后退出新建状态");
                Eq(s.Tasks.Count, 1, "点空白处保存新建事项");
                Eq(s.Tasks[0].Title, "点空白保存的新事项", "保存时去掉首尾空格");
                Check(w.PendingEditInput == null, "保存后输入框收起");
                RaiseLeftMouseUp(ClickAwayBlank(w));
                Eq(s.Tasks.Count, 1, "保存后重复失焦不会多建一条");

                w.BeginAddTask();
                w.PendingEditInput.Text = "   ";
                RaiseLeftMouseUp(ClickAwayBlank(w));
                Eq(s.Tasks.Count, 1, "空白内容点空白处不保存一条空事项");
                Check(!w.State.AddingTask, "空内容点空白处也会退出新建状态");

                TaskItem t = s.Tasks[0];
                w.BeginEditTitle(t);
                w.PendingEditInput.Text = "  点空白改名  ";
                RaiseLeftMouseUp(ClickAwayBlank(w));
                Eq(t.Title, "点空白改名", "改名时点空白处保存新标题");
                Check(w.State.EditingTitle == null, "改名保存后退出编辑");

                w.BeginAddSub(t);
                w.PendingEditInput.Text = "点空白添加的具体工作";
                RaiseLeftMouseUp(ClickAwayBlank(w));
                Eq(t.Subs.Count, 1, "添加具体工作时点空白处保存");
                Check(w.State.EditingSub == null, "添加具体工作保存后退出编辑");

                SubTask sub = t.Subs[0];
                w.BeginEditSubTitle(t, sub);
                w.PendingEditInput.Text = "  具体工作改名  ";
                RaiseLeftMouseUp(ClickAwayBlank(w));
                Eq(sub.Title, "具体工作改名", "具体工作改名时点空白处保存");
                Check(w.State.EditingSubTitle == null, "具体工作改名保存后退出编辑");
            }
            catch (Exception ex)
            {
                Check(false, "点空白保存测试异常: " + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                if (w != null) w.Close();
            }
        }

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [StructLayout(LayoutKind.Sequential)]
        struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        static void PumpDispatcherFor(int milliseconds)
        {
            DispatcherFrame frame = new DispatcherFrame();
            DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Normal);
            timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
            timer.Tick += delegate
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        static bool PumpDispatcherUntil(Func<bool> done, int timeoutMs)
        {
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            while (!done() && sw.ElapsedMilliseconds < timeoutMs) PumpDispatcherFor(15);
            return done();
        }

        const double GapForTest = 28.0; // 窗口左右 / 上下各留 14 DIP 给投影

        static void MinimizeTests()
        {
            MainWindow w = null;
            try
            {
                Store s = new Store();
                s.Settings.CloseToTray = false;
                // 自测窗口必须可见，WPF 才会持续收到渲染帧，动画时钟才会走完。
                s.Settings.Topmost = true;
                s.Settings.Opacity = 1.0;
                s.Settings.X = 20;
                s.Settings.Y = 0;
                s.Settings.H = 560;
                s.Tasks.Add(Make("收起动画测试", 1, 1000));
                // 最小化发生在 WM_SYSCOMMAND 的同步处理里：缓存没有命中时必须立即返回走兜底，
                // 不能在这里同步启动 / 等待 PowerShell 查询（那会把窗口冻住好几秒）。
                System.Diagnostics.Stopwatch cacheWatch = System.Diagnostics.Stopwatch.StartNew();
                Rect noCache;
                bool cacheHit = TaskbarButton.TryGetCached("Z:\\FocusTodo-no-such-app.exe", "FocusTodo-no-such-window",
                    new System.Drawing.Rectangle(0, 0, 1, 1), out noCache);
                cacheWatch.Stop();
                Check(!cacheHit && noCache.IsEmpty && cacheWatch.ElapsedMilliseconds < 50,
                    "任务栏按钮缓存未命中时立即返回（最小化路径不阻塞等待查询）");
                // 注入一个确定的任务栏按钮矩形，让锚点几何不依赖当前机器的任务栏状态。
                TaskbarButton.SetTestBounds(new Rect(900, 1392, 44, 48));
                w = new MainWindow(s);
                w.ShowActivated = false;
                w.Show();
                PumpDispatcherFor(30);

                const int WM_SYSCOMMAND = 0x0112;
                const int SC_MINIMIZE = 0xF020;
                const int WS_MINIMIZEBOX = 0x00020000;
                IntPtr hwnd = new WindowInteropHelper(w).Handle;
                Check(hwnd != IntPtr.Zero, "真实窗口已创建，可以接收任务栏消息");
                Check((GetWindowLong(hwnd, -16) & WS_MINIMIZEBOX) != 0,
                    "无边框窗口补上了 WS_MINIMIZEBOX（任务栏才会把它当可最小化窗口）");

                bool animation = SystemParameters.ClientAreaAnimation;
                double shadowBefore = w.MinimizeAnimationShadowOpacity;
                Check(shadowBefore > 0.01, "静止窗口保留原有主卡片投影");

                Rect normalBounds = w.MinimizeAnimationWindowBounds;
                Check(Math.Abs(normalBounds.Width - w.ActualWidth) < 1.0 &&
                      Math.Abs(normalBounds.Height - w.ActualHeight) < 1.0,
                    "静止时动画几何就是正常窗口大小");
                RECT initialRect;
                Check(GetWindowRect(hwnd, out initialRect), "能读取真实窗口矩形");
                double initialPxW = initialRect.Right - initialRect.Left;
                double initialPxH = initialRect.Bottom - initialRect.Top;
                double pxPerDip = w.ActualWidth > 0 ? initialPxW / w.ActualWidth : 1.0;
                Check(Math.Abs(initialPxW - normalBounds.Width * pxPerDip) < 2.0 &&
                      Math.Abs(initialPxH - normalBounds.Height * pxPerDip) < 2.0,
                    "真实 HWND 矩形与正常窗口几何一致");

                Rect buttonRect;
                bool hasButton = w.TryGetTaskbarButtonBounds(out buttonRect);
                Point expectedAnchor = new Point();
                if (hasButton)
                {
                    FrameworkElement content = (FrameworkElement)w.Content;
                    expectedAnchor = content.PointFromScreen(new Point(
                        buttonRect.Left + buttonRect.Width / 2, buttonRect.Top + buttonRect.Height / 2));
                    Console.WriteLine("  [任务栏锚点] 按钮矩形=" + buttonRect + " 窗口内中心=" + expectedAnchor);
                }
                else
                {
                    Console.WriteLine("  [任务栏锚点] 当前环境没有取到任务栏按钮，将验证回退路径");
                }

                SendMessage(hwnd, WM_SYSCOMMAND, new IntPtr(SC_MINIMIZE), IntPtr.Zero);
                Rect hostBefore = Rect.Empty;
                Rect heldHost = Rect.Empty;
                if (animation)
                {
                    Check(w.MinimizeAnimationActive, "收到最小化命令后先播放收起动画");
                    Check(w.WindowState == WindowState.Normal, "动画刚开始时尚未跳到最小化状态");
                    hostBefore = w.MinimizeAnimationHostBounds;
                    Check(hostBefore.Width >= normalBounds.Width - 0.1 &&
                          hostBefore.Height >= normalBounds.Height - 0.1 &&
                          (hostBefore.Width > normalBounds.Width + 1.0 || hostBefore.Height > normalBounds.Height + 1.0),
                        "收起开始前承载窗口已一次性扩成整条动画路径的并集");
                    Check(Math.Abs(w.ActualWidth - hostBefore.Width) <= 1.5 &&
                          Math.Abs(w.ActualHeight - hostBefore.Height) <= 1.5,
                        "动画开始时真实窗口尺寸就是固定的并集尺寸，而不是当前可见内容的尺寸");
                    if (hasButton)
                    {
                        Check(w.MinimizeAnimationAnchoredToButton, "本次收起以任务栏按钮为锚点");
                        Check(Math.Abs(w.MinimizeAnimationAnchor.X - expectedAnchor.X) < 1.0 &&
                              Math.Abs(w.MinimizeAnimationAnchor.Y - expectedAnchor.Y) < 1.0,
                            "缩放锚点对准任务栏按钮的中心");
                    }
                    else
                    {
                        Check(!w.MinimizeAnimationAnchoredToButton, "找不到任务栏按钮时走底边中点回退");
                    }
                    PumpDispatcherFor(60);
                    Check(w.MinimizeAnimationActive && w.WindowState == WindowState.Normal,
                        "动画中段窗口仍在正常运行，没有提前消失");
                    double midScale = w.MinimizeAnimationScale;
                    Check(midScale > 0 && midScale < 0.999, "动画中段内容已经缩小");
                    Check(Math.Abs(w.MinimizeAnimationOpacity - 1.0) < 0.0001,
                        "动画中段保持不透明（是往下缩，不是淡出）");
                    Check(w.MinimizeAnimationShadowOpacity < shadowBefore * 0.5,
                        "收起时投影先淡掉，不再随窗口缩成一圈黑晕");

                    Rect midBounds = w.MinimizeAnimationWindowBounds;
                    Point midAnchor = w.MinimizeAnimationAnchor;
                    Check(Math.Abs(midBounds.Width - normalBounds.Width * midScale) < 0.05 &&
                          Math.Abs(midBounds.Height - normalBounds.Height * midScale) < 0.05,
                        "收起中段窗口宽高和内容按同一比例同步缩小（不会只缩宽或只缩高）");
                    Check(Math.Abs(midBounds.Left - (normalBounds.Left + (1.0 - midScale) * midAnchor.X)) < 0.05 &&
                          Math.Abs(midBounds.Top - (normalBounds.Top + (1.0 - midScale) * midAnchor.Y)) < 0.05,
                        "收起中段窗口真实位置朝任务栏按钮锚点同步移动");
                    Check(w.MinimizeAnimationAnchorAligned, "收起中段内容始终精确绕着任务栏按钮锚点缩放");
                    Rect midHost = w.MinimizeAnimationHostBounds;
                    Check(Math.Abs(midHost.Left - hostBefore.Left) < 0.1 &&
                          Math.Abs(midHost.Top - hostBefore.Top) < 0.1 &&
                          Math.Abs(midHost.Width - hostBefore.Width) < 0.1 &&
                          Math.Abs(midHost.Height - hostBefore.Height) < 0.1,
                        "收起中段承载窗口的矩形完全不变（不再逐帧改 Left/Top/Width/Height）");
                    Check(Math.Abs(w.ActualWidth - midHost.Width) <= 1.5 &&
                          Math.Abs(w.ActualHeight - midHost.Height) <= 1.5,
                        "收起中段真实窗口客户区保持固定的并集大小，不再跟着逐帧缩放");
                    RECT midHwnd;
                    Check(GetWindowRect(hwnd, out midHwnd), "动画中能读取真实窗口矩形");
                    double midPxW = midHwnd.Right - midHwnd.Left;
                    double midPxH = midHwnd.Bottom - midHwnd.Top;
                    Check(Math.Abs(midPxW - midHost.Width * pxPerDip) <= 2.0 &&
                          Math.Abs(midPxH - midHost.Height * pxPerDip) <= 2.0,
                        "系统 HWND 矩形就是固定的动画并集矩形，动画中途没有改窗口大小");
                    Check(midHost.Left <= midBounds.Left + 0.1 && midHost.Top <= midBounds.Top + 0.1 &&
                          midHost.Right >= midBounds.Right - 0.1 && midHost.Bottom >= midBounds.Bottom - 0.1,
                        "固定的承载窗口完整包住缩小中的可见内容（不会被窗口边缘裁掉）");
                    Check(midHost.Width > midBounds.Width + 1.0 || midHost.Height > midBounds.Height + 1.0,
                        "动画中段可见内容已经缩小，但承载窗口没有跟着缩小");

                    FrameworkElement contentRoot = (FrameworkElement)w.Content;
                    Check(Math.Abs(contentRoot.ActualWidth - normalBounds.Width) < 1.0 &&
                          Math.Abs(contentRoot.ActualHeight - normalBounds.Height) < 1.0,
                        "内容根节点保持原始布局尺寸，只靠同一 ScaleTransform 整体缩放");

                    double finalScale = w.MinimizeAnimationTargetScale;
                    Check(finalScale > 0 && finalScale < 0.2, "知道本次收起的目标比例");
                    Check(PumpDispatcherUntil(delegate
                    {
                        return Math.Abs(w.MinimizeAnimationScale - finalScale) < 0.0001;
                    }, 1200), "收起动画会一路缩到目标比例");
                    Check(w.MinimizeAnimationActive && w.WindowState == WindowState.Normal &&
                          Math.Abs(w.MinimizeAnimationScale - finalScale) < 0.0001,
                        "到达最小比例后先保持最后小窗几帧、让最后一帧真正上屏，再交给系统最小化（不会提前消失闪一下）");

                    Check(PumpDispatcherUntil(delegate { return !w.MinimizeAnimationActive; }, 1500),
                        "短动画会自行播完");
                }
                else
                {
                    Check(!w.MinimizeAnimationActive, "系统关闭界面动画时不强行播放");
                }
                Check(w.WindowState == WindowState.Minimized, "动画播完（或系统禁用动画时）才真正最小化");
                Check(!w.MinimizeAnimationActive, "最小化完成后动画状态已清除");

                if (animation)
                {
                    double held = w.MinimizeAnimationScale;
                    Check(held > 0 && held < 0.2, "最小化完成后真实窗口保持收起时的小比例（不在收尾瞬间弹回原大）");
                    Check(Math.Abs(w.MinimizeAnimationOpacity - 1.0) < 0.0001, "最小化完成后保持不透明");
                    Check(w.MinimizeAnimationShadowOpacity < 0.001, "最小化完成后投影保持淡出，恢复时不会先闪一圈黑影");
                    Rect heldBounds = w.MinimizeAnimationWindowBounds;
                    Check(Math.Abs(heldBounds.Width - normalBounds.Width * held) < 0.05 &&
                          Math.Abs(heldBounds.Height - normalBounds.Height * held) < 0.05,
                        "最小化后保留的可见内容几何仍是收起时的小窗口，不会在收尾还原成大窗口闪一下");
                    heldHost = w.MinimizeAnimationHostBounds;
                    Check(Math.Abs(heldHost.Left - hostBefore.Left) < 0.1 &&
                          Math.Abs(heldHost.Top - hostBefore.Top) < 0.1 &&
                          Math.Abs(heldHost.Width - hostBefore.Width) < 0.1 &&
                          Math.Abs(heldHost.Height - hostBefore.Height) < 0.1 &&
                          Math.Abs(w.ActualWidth - heldHost.Width) <= 1.5 &&
                          Math.Abs(w.ActualHeight - heldHost.Height) <= 1.5,
                        "最小化后承载窗口保持动画并集不变，恢复展开时无需再改窗口几何");

                    // 直接由 WindowState 恢复，验证展开第一帧和收起末帧是同一个小窗口几何。
                    w.WindowState = WindowState.Normal;
                    Check(w.RestoreAnimationActive, "最小化状态恢复为 Normal 时立即开始展开动画");
                    double seamScale = w.MinimizeRestoreStartScale;
                    Rect seamBounds = w.MinimizeRestoreStartBounds;
                    Check(Math.Abs(seamScale - held) < 0.0001 &&
                          Math.Abs(seamBounds.Width - heldBounds.Width) < 0.001 &&
                          Math.Abs(seamBounds.Height - heldBounds.Height) < 0.001 &&
                          Math.Abs(seamBounds.Left - heldBounds.Left) < 0.001 &&
                          Math.Abs(seamBounds.Top - heldBounds.Top) < 0.001,
                        "展开第一帧沿用收起后的同一个小窗口几何，不会先闪一下原大小");
                    Rect seamHost = w.MinimizeAnimationHostBounds;
                    Check(Math.Abs(seamHost.Left - heldHost.Left) < 0.1 &&
                          Math.Abs(seamHost.Top - heldHost.Top) < 0.1 &&
                          Math.Abs(seamHost.Width - heldHost.Width) < 0.1 &&
                          Math.Abs(seamHost.Height - heldHost.Height) < 0.1 &&
                          w.MinimizeAnimationAnchorAligned,
                        "直接恢复时承载窗口与第一帧都直接沿用收起末帧，不发生窗口几何跳变");
                    Check(PumpDispatcherUntil(delegate { return !w.RestoreAnimationActive; }, 1500),
                        "直接把 WindowState 恢复为 Normal 的展开动画会自行播完");
                    Rect seamRestored = w.MinimizeAnimationWindowBounds;
                    Check(Math.Abs(seamRestored.Width - normalBounds.Width) < 0.1 &&
                          Math.Abs(seamRestored.Height - normalBounds.Height) < 0.1 &&
                          Math.Abs(seamRestored.Left - normalBounds.Left) < 0.1 &&
                          Math.Abs(seamRestored.Top - normalBounds.Top) < 0.1,
                        "直接 WindowState 恢复后可见内容回到原始大小原位");
                    Check(Math.Abs(w.ActualWidth - seamHost.Width) <= 1.5 &&
                          Math.Abs(w.ActualHeight - seamHost.Height) <= 1.5,
                        "直接 WindowState 恢复完成后承载窗口保持固定并集，不再收缩造成交接空帧");
                }

                w.ShowFromTray();
                PumpDispatcherFor(350);
                Check(w.WindowState == WindowState.Normal && w.IsVisible, "从任务栏恢复后窗口保持正常显示");
                Check(!w.MinimizeAnimationActive && Math.Abs(w.MinimizeAnimationOpacity - 1.0) < 0.0001 &&
                      Math.Abs(w.MinimizeAnimationShadowOpacity - shadowBefore) < 0.0001,
                    "恢复完成后旧动画不会再收走窗口，透明度与投影恢复原样");
                Rect restoredBounds = w.MinimizeAnimationWindowBounds;
                Check(Math.Abs(restoredBounds.Left - normalBounds.Left) < 0.1 &&
                      Math.Abs(restoredBounds.Top - normalBounds.Top) < 0.1 &&
                      Math.Abs(restoredBounds.Width - normalBounds.Width) < 0.1 &&
                      Math.Abs(restoredBounds.Height - normalBounds.Height) < 0.1,
                    "恢复完成后可见内容回到原来的位置和大小");
                Check(Math.Abs(w.ActualWidth - hostBefore.Width) <= 1.5 &&
                      Math.Abs(w.ActualHeight - hostBefore.Height) <= 1.5,
                    "恢复完成后承载窗口继续使用固定并集（不再缩回普通窗口）");

                // 承载窗口常驻后，拖动 / 保存必须仍按正常窗口几何工作，不能把透明并集写进存档。
                double moveX = normalBounds.Left - 40, moveY = normalBounds.Top + 25;
                w.MoveWindowToForTest(moveX, moveY);
                PumpDispatcherFor(40);
                Rect moved = w.MinimizeAnimationWindowBounds;
                Rect movedHost = w.MinimizeAnimationHostBounds;
                Check(Math.Abs(moved.Left - moveX) < 0.1 && Math.Abs(moved.Top - moveY) < 0.1 &&
                      Math.Abs(moved.Width - normalBounds.Width) < 0.1 &&
                      Math.Abs(moved.Height - normalBounds.Height) < 0.1,
                    "常驻承载窗口下拖动：可见内容完整跟到新位置，尺寸不变");
                Check(Math.Abs(movedHost.Left - (hostBefore.Left - 40)) < 0.6 &&
                      Math.Abs(movedHost.Top - (hostBefore.Top + 25)) < 0.6 &&
                      Math.Abs(w.ActualWidth - hostBefore.Width) <= 1.5 &&
                      Math.Abs(w.ActualHeight - hostBefore.Height) <= 1.5,
                    "常驻承载窗口下拖动：真实窗口与可见内容同步平移，仍保持并集尺寸");
                w.SaveNowForTest();
                Check(Math.Abs(w.CurrentSettings.X - moveX) < 0.01 && Math.Abs(w.CurrentSettings.Y - moveY) < 0.01 &&
                      Math.Abs(w.CurrentSettings.H - (normalBounds.Height - GapForTest)) < 0.01,
                    "常驻承载窗口下存盘：位置和高度写的是正常窗口，不是透明并集");
                w.MoveWindowToForTest(normalBounds.Left, normalBounds.Top);
                PumpDispatcherFor(40);

                double grownH = normalBounds.Height + 60;
                w.ResizeHeightForTest(grownH);
                PumpDispatcherFor(40);
                Rect resized = w.MinimizeAnimationWindowBounds;
                Rect resizedHost = w.MinimizeAnimationHostBounds;
                Check(Math.Abs(resized.Height - grownH) < 0.1 &&
                      Math.Abs(resized.Width - normalBounds.Width) < 0.1 &&
                      Math.Abs(resized.Left - normalBounds.Left) < 0.1 &&
                      Math.Abs(resized.Top - normalBounds.Top) < 0.1,
                    "常驻承载窗口下拖右下角调高：可见卡片按正常位置变高");
                Check(resizedHost.Bottom >= resized.Bottom - 0.1 &&
                      Math.Abs(w.ActualHeight - resizedHost.Height) <= 1.5,
                    "调高后承载窗口的下沿至少包住整个可见卡片");
                w.SaveNowForTest();
                Check(Math.Abs(w.CurrentSettings.H - (grownH - GapForTest)) < 0.01 &&
                      Math.Abs(w.CurrentSettings.X - normalBounds.Left) < 0.01 &&
                      Math.Abs(w.CurrentSettings.Y - normalBounds.Top) < 0.01,
                    "调高后的存档值仍是正常窗口高度与位置");
                w.ResizeHeightForTest(normalBounds.Height);
                PumpDispatcherFor(40);
                Check(Math.Abs(w.MinimizeAnimationWindowBounds.Height - normalBounds.Height) < 0.1,
                    "恢复原高度后可见卡片回到开始时的高度");
                w.SaveNowForTest();
                Check(Math.Abs(w.CurrentSettings.H - (normalBounds.Height - GapForTest)) < 0.01,
                    "恢复原高度后存档高度也还原");

                w.MinimizeApp();
                if (animation) Check(w.MinimizeAnimationActive, "恢复后点标题栏的最小化按钮也会播放动画");
                w.ShowFromTray();
                Check(!w.MinimizeAnimationActive, "动画尚未播完时唤回会立即取消收起动画");
                Check(Math.Abs(w.MinimizeAnimationScale - 1.0) < 0.0001, "中途唤回会还原缩放");
                Check(Math.Abs(w.MinimizeAnimationOpacity - 1.0) < 0.0001, "中途唤回会还原透明度");
                Check(Math.Abs(w.MinimizeAnimationAnchor.X) < 0.0001 && Math.Abs(w.MinimizeAnimationAnchor.Y) < 0.0001,
                    "中途唤回会还原缩放锚点");
                Check(Math.Abs(w.MinimizeAnimationShadowOpacity - shadowBefore) < 0.0001,
                    "中途唤回会还原投影");
                Rect cancelledBounds = w.MinimizeAnimationWindowBounds;
                Check(Math.Abs(cancelledBounds.Width - normalBounds.Width) < 0.1 &&
                      Math.Abs(cancelledBounds.Height - normalBounds.Height) < 0.1 &&
                      Math.Abs(cancelledBounds.Left - normalBounds.Left) < 0.1 &&
                      Math.Abs(cancelledBounds.Top - normalBounds.Top) < 0.1,
                    "中途唤回立即把真实窗口还原到原位置和原大小，不会卡在小窗口");
                Check(Math.Abs(w.ActualWidth - hostBefore.Width) <= 1.5 &&
                      Math.Abs(w.ActualHeight - hostBefore.Height) <= 1.5,
                    "中途唤回承载窗口保持固定并集，不再改窗口大小造成空帧");
                Rect cancelledHost = w.MinimizeAnimationHostBounds;
                Check(Math.Abs(cancelledHost.Left - hostBefore.Left) < 0.1 &&
                      Math.Abs(cancelledHost.Top - hostBefore.Top) < 0.1 &&
                      Math.Abs(cancelledHost.Width - hostBefore.Width) < 0.1 &&
                      Math.Abs(cancelledHost.Height - hostBefore.Height) < 0.1,
                    "中途唤回承载窗口保持并集几何不变");
                PumpDispatcherFor(350);
                Check(w.WindowState == WindowState.Normal && w.IsVisible && !w.MinimizeAnimationActive,
                    "中途取消后旧动画不会再最小化窗口");

                if (animation)
                {
                    w.MinimizeApp();
                    Check(PumpDispatcherUntil(delegate { return w.WindowState == WindowState.Minimized && !w.MinimizeAnimationActive; }, 1500),
                        "完整收起播完后窗口处于最小化");

                    w.ShowFromTray();
                    Check(w.WindowState == WindowState.Normal && w.IsVisible, "从最小化恢复后窗口正常显示");
                    Check(w.RestoreAnimationActive, "从最小化恢复时播放展开动画");
                    double beginScale = w.MinimizeAnimationScale;
                    // 允许 ShowFromTray 返回后的亚毫秒级第一帧推进（刚订阅 Rendering 时偶尔已经来了一帧），
                    // 但不能是「抢前台期间就先跑了一大段」：那样 beginScale 会明显大于起始比例。
                    Check(beginScale > 0 && beginScale < 0.2 &&
                          beginScale >= w.MinimizeRestoreStartScale - 0.0001 &&
                          beginScale - w.MinimizeRestoreStartScale < 0.01,
                        "ShowFromTray 返回时展开动画才从所记录的第一帧启动（前台激活阻塞期间不先跑一段再卡住）");
                    double startScale = w.MinimizeAnimationScale;
                    Check(startScale < 0.999 && startScale > 0, "展开动画从任务栏按钮大小附近开始");
                    Rect startBounds = w.MinimizeAnimationWindowBounds;
                    Point restoreAnchor = w.MinimizeAnimationAnchor;
                    Rect startHost = w.MinimizeAnimationHostBounds;
                    Check(Math.Abs(startBounds.Width - normalBounds.Width * startScale) < 0.05 &&
                          Math.Abs(startBounds.Height - normalBounds.Height * startScale) < 0.05,
                        "展开第一帧可见内容仍是收起末帧的比例和锚点位置");
                    Check(Math.Abs(startHost.Left - heldHost.Left) < 0.1 &&
                          Math.Abs(startHost.Top - heldHost.Top) < 0.1 &&
                          Math.Abs(startHost.Width - heldHost.Width) < 0.1 &&
                          Math.Abs(startHost.Height - heldHost.Height) < 0.1 &&
                          Math.Abs(w.ActualWidth - startHost.Width) <= 1.5 &&
                          Math.Abs(w.ActualHeight - startHost.Height) <= 1.5,
                        "托盘唤回展开时承载窗口保持并集几何不变，不再重设窗口位置大小");
                    Check(startHost.Left <= startBounds.Left + 0.1 && startHost.Top <= startBounds.Top + 0.1 &&
                          startHost.Right >= startBounds.Right - 0.1 && startHost.Bottom >= startBounds.Bottom - 0.1 &&
                          w.MinimizeAnimationAnchorAligned,
                        "展开第一帧完整落在固定承载窗口内且对准任务栏按钮锚点");

                    PumpDispatcherFor(60);
                    Check(w.RestoreAnimationActive && w.MinimizeAnimationScale > startScale &&
                          w.MinimizeAnimationScale < 1.0,
                        "展开动画中段仍在放大");
                    double expandScale = w.MinimizeAnimationScale;
                    Rect expandBounds = w.MinimizeAnimationWindowBounds;
                    Check(Math.Abs(expandBounds.Width - normalBounds.Width * expandScale) < 0.05 &&
                          Math.Abs(expandBounds.Height - normalBounds.Height * expandScale) < 0.05,
                        "展开中段宽高与缩放比例同步（不会压扁或只长一边）");
                    Check(Math.Abs(expandBounds.Left - (normalBounds.Left + (1.0 - expandScale) * restoreAnchor.X)) < 0.05 &&
                          Math.Abs(expandBounds.Top - (normalBounds.Top + (1.0 - expandScale) * restoreAnchor.Y)) < 0.05,
                        "展开中段窗口从锚点方向同步向左上扩张回原位");
                    Check(expandBounds.Width > startBounds.Width && expandBounds.Width < normalBounds.Width &&
                          w.MinimizeAnimationAnchorAligned,
                        "展开中段可见内容从锚点方向持续变大并保持锚点不动");
                    Rect expandHost = w.MinimizeAnimationHostBounds;
                    Check(Math.Abs(expandHost.Left - startHost.Left) < 0.1 &&
                          Math.Abs(expandHost.Top - startHost.Top) < 0.1 &&
                          Math.Abs(expandHost.Width - startHost.Width) < 0.1 &&
                          Math.Abs(expandHost.Height - startHost.Height) < 0.1 &&
                          Math.Abs(w.ActualWidth - expandHost.Width) <= 1.5 &&
                          Math.Abs(w.ActualHeight - expandHost.Height) <= 1.5,
                        "展开中段承载窗口始终固定为并集，不会逐帧改变真实窗口大小");
                    RECT expandHwnd;
                    Check(GetWindowRect(hwnd, out expandHwnd), "展开中能读取真实窗口矩形");
                    Check(Math.Abs((expandHwnd.Right - expandHwnd.Left) - expandHost.Width * pxPerDip) <= 2.0 &&
                          Math.Abs((expandHwnd.Bottom - expandHwnd.Top) - expandHost.Height * pxPerDip) <= 2.0,
                        "展开中系统 HWND 始终保持固定的并集矩形");
                    Check(expandHost.Left <= expandBounds.Left + 0.1 && expandHost.Top <= expandBounds.Top + 0.1 &&
                          expandHost.Right >= expandBounds.Right - 0.1 && expandHost.Bottom >= expandBounds.Bottom - 0.1 &&
                          (expandHost.Width > expandBounds.Width + 1.0 || expandHost.Height > expandBounds.Height + 1.0),
                        "展开中可见内容完整落在固定承载窗口里，窗口边缘不裁切也不拉扯内容");

                    Check(PumpDispatcherUntil(delegate { return !w.RestoreAnimationActive; }, 1500),
                        "展开动画会自行播完");
                    Check(Math.Abs(w.MinimizeAnimationScale - 1.0) < 0.0001, "展开完成后回到原始大小");
                    Check(Math.Abs(w.MinimizeAnimationOpacity - 1.0) < 0.0001, "展开过程保持不透明");
                    Check(Math.Abs(w.MinimizeAnimationShadowOpacity - shadowBefore) < 0.0001, "展开完成后投影恢复原样");
                    Check(Math.Abs(w.MinimizeAnimationAnchor.X) < 0.0001 && Math.Abs(w.MinimizeAnimationAnchor.Y) < 0.0001,
                        "展开完成后锚点归零，不影响下次动画");
                    Check(!w.MinimizeAnimationActive, "展开完成后没有残留的收起状态");
                    Rect expanded = w.MinimizeAnimationWindowBounds;
                    Check(Math.Abs(expanded.Width - normalBounds.Width) < 0.1 &&
                          Math.Abs(expanded.Height - normalBounds.Height) < 0.1 &&
                          Math.Abs(expanded.Left - normalBounds.Left) < 0.1 &&
                          Math.Abs(expanded.Top - normalBounds.Top) < 0.1,
                        "展开完成后可见内容回到原位置原大小");
                    Check(Math.Abs(w.ActualWidth - hostBefore.Width) <= 1.5 &&
                          Math.Abs(w.ActualHeight - hostBefore.Height) <= 1.5,
                        "展开完成后承载窗口保持固定并集，收尾没有真实窗口几何交接");

                    // 任务栏点击恢复走的是 WindowState 变回 Normal，也应当播放展开动画
                    w.MinimizeApp();
                    Check(PumpDispatcherUntil(delegate { return w.WindowState == WindowState.Minimized && !w.MinimizeAnimationActive; }, 1500),
                        "第二次收起完成");
                    w.WindowState = WindowState.Normal;
                    Check(w.RestoreAnimationActive, "系统把窗口恢复为 Normal 时也会播放展开动画");
                    Check(w.MinimizeAnimationWindowBounds.Width < normalBounds.Width * 0.2,
                        "WindowState 恢复的第一帧同样从小窗口开始");
                    Check(PumpDispatcherUntil(delegate { return !w.RestoreAnimationActive; }, 1500),
                        "WindowState 恢复的展开动画能播完");
                    Check(Math.Abs(w.MinimizeAnimationScale - 1.0) < 0.0001, "WindowState 恢复后大小正常");
                    Rect stateRestored = w.MinimizeAnimationWindowBounds;
                    Check(Math.Abs(stateRestored.Width - normalBounds.Width) < 0.1 &&
                          Math.Abs(stateRestored.Height - normalBounds.Height) < 0.1 &&
                          Math.Abs(w.ActualWidth - hostBefore.Width) <= 1.5 &&
                          Math.Abs(w.ActualHeight - hostBefore.Height) <= 1.5,
                        "WindowState 恢复后可见内容正常，承载窗口保持固定并集");

                    // 展开到一半又被收起：从当前大小接着缩，不跳回原大
                    w.MinimizeApp();
                    PumpDispatcherUntil(delegate { return w.WindowState == WindowState.Minimized && !w.MinimizeAnimationActive; }, 1500);
                    w.ShowFromTray();
                    PumpDispatcherFor(60);
                    double midRestoreScale = w.MinimizeAnimationScale;
                    w.MinimizeApp();
                    Check(w.MinimizeAnimationActive && w.MinimizeAnimationScale >= midRestoreScale - 0.05,
                        "展开中途再收起会从当前大小接着缩，不跳回原大");
                    Rect reShrink = w.MinimizeAnimationWindowBounds;
                    Check(Math.Abs(reShrink.Width - normalBounds.Width * w.MinimizeAnimationScale) < 0.05 &&
                          Math.Abs(reShrink.Height - normalBounds.Height * w.MinimizeAnimationScale) < 0.05,
                        "中途再收起时可见内容几何仍与当前缩放比例一致");
                    Check(w.MinimizeAnimationAnchorAligned, "中途再收起时可见内容仍精确绕着任务栏按钮锚点缩放");
                    w.ShowFromTray();

                    // 换屏后再最小化：新并集比旧并集小、还整体偏右（旧代码会把承载窗口缩回去并右移原点，
                    // 原点一动 DWM 就把旧表面摆到新原点，WPF 补新帧前会闪出一帧旧画面）。
                    // 承载窗口只能扩不能缩、原点不能右移。
                    PumpDispatcherUntil(delegate { return !w.RestoreAnimationActive; }, 1500);
                    TaskbarButton.SetTestBounds(new Rect(4645, 1032, 44, 48));
                    w.MoveWindowToForTest(3700, 100);
                    PumpDispatcherFor(40);
                    Rect hostAfterMove = w.MinimizeAnimationHostBounds;
                    w.MinimizeApp();
                    Check(w.MinimizeAnimationActive, "换屏后再点最小化也会播放收起动画");
                    Rect hostCross = w.MinimizeAnimationHostBounds;
                    Check(hostCross.Left <= hostAfterMove.Left + 0.1 && hostCross.Top <= hostAfterMove.Top + 0.1 &&
                          hostCross.Right >= hostAfterMove.Right - 0.1 && hostCross.Bottom >= hostAfterMove.Bottom - 0.1,
                        "换屏后最小化：承载窗口只扩不缩、原点不右移（不会再闪旧画面）");
                    Check(hostCross.Left <= 3700.1 && hostCross.Top <= 100.1 &&
                          hostCross.Right >= 3700 + normalBounds.Width - 0.1 &&
                          hostCross.Bottom >= 100 + normalBounds.Height - 0.1,
                        "换屏后最小化：承载窗口仍完整包住可见内容");
                    Check(w.MinimizeAnimationAnchorAligned, "换屏后最小化：内容仍绕着当前任务栏按钮锚点缩放");
                    PumpDispatcherUntil(delegate { return w.WindowState == WindowState.Minimized && !w.MinimizeAnimationActive; }, 1500);
                    w.ShowFromTray();
                    PumpDispatcherUntil(delegate { return !w.RestoreAnimationActive; }, 1500);
                    TaskbarButton.SetTestBounds(new Rect(900, 1392, 44, 48));
                    w.MoveWindowToForTest(normalBounds.Left, normalBounds.Top);
                    PumpDispatcherFor(40);

                    // 收起动画播到一半，窗口被系统最小化又立刻恢复：_minimizing 不能留在 true
                    // （否则之后点最小化会被 BeginMinimizeAnimation 最前面的 if (_minimizing) return 挡掉，按钮像失效）。
                    w.MinimizeApp();
                    PumpDispatcherFor(30);
                    Check(w.MinimizeAnimationActive, "中途系统恢复用例：收起动画已在播");
                    w.WindowState = WindowState.Minimized;
                    w.WindowState = WindowState.Normal;
                    Check(PumpDispatcherUntil(delegate { return w.WindowState == WindowState.Normal && !w.RestoreAnimationActive; }, 1500),
                        "收起动画中途被系统恢复后展开动画会走完");
                    Check(!w.MinimizeAnimationActive, "收起动画中途被系统恢复后 _minimizing 已清除，不会卡住");
                    Check(Math.Abs(w.MinimizeAnimationScale - 1.0) < 0.0001, "收起动画中途被系统恢复后画面回到原大小");
                    w.MinimizeApp();
                    Check(w.MinimizeAnimationActive, "被系统恢复后最小化按钮仍能再次触发收起动画");
                    Check(PumpDispatcherUntil(delegate { return w.WindowState == WindowState.Minimized && !w.MinimizeAnimationActive; }, 1500),
                        "被系统恢复后再次收起也能走完");
                    w.ShowFromTray();
                    PumpDispatcherUntil(delegate { return !w.RestoreAnimationActive; }, 1500);
                    PumpDispatcherFor(40);

                    // Rendering 事件停掉（窗口被隐藏，合成器不再来帧）时，兜底定时器也要把动画走完。
                    w.MinimizeApp();
                    PumpDispatcherFor(30);
                    w.Hide();
                    Check(PumpDispatcherUntil(delegate { return w.WindowState == WindowState.Minimized && !w.MinimizeAnimationActive; }, 1500),
                        "Rendering 不再来帧时兜底定时器仍把收起动画走完（不会把最小化状态卡住）");
                    w.ShowFromTray();
                    Check(PumpDispatcherUntil(delegate { return w.WindowState == WindowState.Normal && !w.RestoreAnimationActive; }, 1500),
                        "隐藏期间走完收起后仍能正常唤回并展开");

                    // 鼠标捕获残留：_dragging 已被清零但捕获还挂在 _holder 上（旧 EndDrag 只在
                    // _dragging 为 true 时释放）。不修的话窗口内所有按钮都点不动、还能拖，
                    // 直到点了别的窗口才恢复。
                    w.SimulateStaleCaptureForTest();
                    Check(!w.HolderMouseCapturedForTest, "拖动状态已清但捕获还在时 EndDrag 也会释放鼠标捕获（不会让按钮全体失效）");
                }
            }
            catch (Exception ex)
            {
                Check(false, "任务栏最小化测试异常: " + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                TaskbarButton.SetTestBounds(Rect.Empty);
                if (w != null) w.Close();
            }
        }

        static void HeaderDragTests()
        {
            try
            {
                TestHost h = new TestHost();
                h.Data.Todo.Add(Make("可以拖动的标题", 1, 1000));

                UiBuilder b = new UiBuilder(h);
                System.Windows.Controls.Border root = b.Build(Theme.Create(true), 420, 680);
                root.Measure(new Size(420, 680));
                root.Arrange(new Rect(0, 0, 420, 680));
                root.UpdateLayout();

                int nodrag = 0;
                bool nodragOk = true;
                bool titleDraggable = false;
                bool titleSeen = false;

                foreach (DependencyObject d in Descendants(root))
                {
                    FrameworkElement fe = d as FrameworkElement;
                    if (fe == null) continue;

                    if ((fe.Tag as string) == "nodrag")
                    {
                        nodrag++;
                        if (!MainWindow.HasNoDragTag(fe)) nodragOk = false;
                    }

                    System.Windows.Controls.TextBlock tb = d as System.Windows.Controls.TextBlock;
                    if (tb != null && tb.Text == "可以拖动的标题")
                    {
                        titleSeen = true;
                        // 标题区域必须可以被窗口拖动接管（早前就是这里吃掉了鼠标事件）
                        if (!MainWindow.HasNoDragTag(tb)) titleDraggable = true;
                    }
                }

                Eq(nodrag, 4, "标题栏四个按钮都标记为不可拖（钉住/齿轮/最小化/关闭）");
                Check(nodragOk, "nodrag 标记沿视觉树向上可被识别");
                Check(titleSeen, "找得到标题文字");
                Check(titleDraggable, "标题文字区域不是 nodrag —— 在标题上也能拖窗口");

                // 用真实的 MainWindow 判定拖动起点（这是"有时候拖不动"的病根）
                TestHost h2 = new TestHost();
                Store st = new Store();
                st.Tasks.Add(Make("拖动判定", 1, 1000));
                MainWindow w = new MainWindow(st);

                Check(w.CanStartDrag(new Point(120, 20), 1, null), "标题栏空白处可以开始拖动");
                Check(!w.CanStartDrag(new Point(120, 20), 1, FindTagged(root, "nodrag")), "按在窗口按钮上不拖动");
                Check(!w.CanStartDrag(new Point(120, 20), 2, null), "双击不拖动（让给改名）");
                Check(!w.CanStartDrag(new Point(120, 200), 1, null), "列表区域不拖动");
                Check(w.CanStartDrag(new Point(120, 53), 1, null), "标题栏最下沿仍可拖");

                w.OpenSettings();
                Check(!w.CanStartDrag(new Point(120, 20), 1, null), "设置面板打开时不拖动");
                w.CloseSettings();
                w.Close();
            }
            catch (Exception ex)
            {
                Check(false, "拖动测试异常: " + ex.GetType().Name + " " + ex.Message);
            }
        }

        static void DeleteButtonTests()
        {
            try
            {
                TestHost h = new TestHost();
                TaskItem t = Make("带三条具体工作", 3, 1000, true, false, false);
                h.Data.Todo.Add(t);

                UiBuilder b = new UiBuilder(h);
                System.Windows.Controls.Border root = b.Build(Theme.Create(true), 420, 680);
                root.Measure(new Size(420, 680));
                root.Arrange(new Rect(0, 0, 420, 680));
                root.UpdateLayout();

                int found = 0;
                bool allHit = true;
                bool rowsHitTestable = true;

                foreach (DependencyObject d in Descendants(root))
                {
                    System.Windows.Controls.Border bd = d as System.Windows.Controls.Border;
                    if (bd == null) continue;
                    string tip = bd.ToolTip as string;
                    if (tip == null || tip.IndexOf("删除这条具体工作") < 0) continue;

                    found++;
                    if (!bd.IsHitTestVisible) allHit = false;

                    DependencyObject p = VisualTreeHelper.GetParent(bd);
                    while (p != null && !(p is System.Windows.Controls.Grid)) p = VisualTreeHelper.GetParent(p);
                    System.Windows.Controls.Grid row = p as System.Windows.Controls.Grid;
                    if (row == null || row.Background == null) rowsHitTestable = false;
                }

                Eq(found, 3, "每项具体工作各有一个删除按钮");
                Check(allHit, "删除按钮始终可命中（不靠悬停临时开启）");
                Check(rowsHitTestable, "整行有透明背景，鼠标不会半路判定为离开");

                // 再狠一点：真拿一个点去命中测试，确认点中的就是垃圾桶
                int probed = 0;
                bool hitOk = true;
                foreach (DependencyObject d in Descendants(root))
                {
                    System.Windows.Controls.Border bd = d as System.Windows.Controls.Border;
                    if (bd == null) continue;
                    string tip = bd.ToolTip as string;
                    if (tip == null || tip.IndexOf("删除这条具体工作") < 0) continue;
                    probed++;

                    Point center = bd.TransformToAncestor(root).Transform(
                        new Point(bd.ActualWidth / 2, bd.ActualHeight / 2));
                    HitTestResult hr = VisualTreeHelper.HitTest(root, center);
                    if (hr == null || !IsSelfOrDescendantOf(hr.VisualHit, bd)) hitOk = false;
                }
                Check(probed > 0 && hitOk, "在垃圾桶中心点命中测试，命中的就是垃圾桶本身");
            }
            catch (Exception ex)
            {
                Check(false, "删除按钮检查异常: " + ex.GetType().Name + " " + ex.Message);
            }
        }

        static DependencyObject FindTagged(DependencyObject root, string tag)
        {
            foreach (DependencyObject d in Descendants(root))
            {
                FrameworkElement fe = d as FrameworkElement;
                if (fe != null && (fe.Tag as string) == tag) return fe;
            }
            return null;
        }

        static bool IsSelfOrDescendantOf(DependencyObject node, DependencyObject target)
        {
            while (node != null)
            {
                if (node == target) return true;
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (DependencyObject d in Descendants(child)) yield return d;
            }
        }

        /// <summary>已完成页实际渲染出来的卡片：重复事项更早的完成记录不应画到界面上。</summary>
        static void DoneViewTests()
        {
            try
            {
                TestHost h = new TestHost();
                long now = TaskItem.Now();
                TaskItem oldA = Make("每天背单词", 2, 1000);
                oldA.Repeat = RepeatMode.Daily; oldA.SeriesId = "view-words"; oldA.MarkCompleted(now - 2000);
                TaskItem newA = Make("每天背单词", 2, 2000);
                newA.Repeat = RepeatMode.Daily; newA.SeriesId = "view-words"; newA.MarkCompleted(now);
                TaskItem plain = Make("只做一次的事", 1, 3000);
                plain.MarkCompleted(now - 1000);
                List<TaskItem> all = new List<TaskItem>();
                all.Add(oldA); all.Add(newA); all.Add(plain);
                h.Data.FromTasks(all);
                h.Data.Tab = "done";

                UiBuilder b = new UiBuilder(h);
                System.Windows.Controls.Border root = b.Build(Theme.Create(true), 420, 680);
                root.Measure(new Size(420, 680));
                root.Arrange(new Rect(0, 0, 420, 680));
                root.UpdateLayout();

                int restoreBtns = 0;
                int repeatTitleSeen = 0;
                int plainSeen = 0;
                string hint = null;
                foreach (DependencyObject d in Descendants(root))
                {
                    System.Windows.Controls.TextBlock tb = d as System.Windows.Controls.TextBlock;
                    if (tb == null) continue;
                    if (tb.Text == "恢复") restoreBtns++;
                    if (tb.Text == "每天背单词") repeatTitleSeen++;
                    if (tb.Text == "只做一次的事") plainSeen++;
                    if (tb.Text != null && tb.Text.StartsWith("按完成时间", StringComparison.Ordinal)) hint = tb.Text;
                }
                Eq(restoreBtns, 2, "已完成页实际渲染 2 张卡片（重复事项 1 张 + 普通事项 1 张）");
                Eq(repeatTitleSeen, 1, "重复事项的标题在已完成页只出现 1 次");
                Eq(plainSeen, 1, "普通一次性事项照常显示");
                Check(hint != null && hint.Contains("重复事项只显示最近一次"), "有更早记录被收起时，已完成页提示只显示最近一次");
            }
            catch (Exception ex)
            {
                Check(false, "已完成页渲染测试异常: " + ex.GetType().Name + " " + ex.Message);
            }
        }

        /// <summary>真实窗口逻辑：完成/再完成/重新载入/删除/恢复，以及旧数据的兼容迁移。</summary>
        static void RepeatWindowTests(string dir)
        {
            Console.WriteLine("== 18c. 重复事项的完成/删除/恢复与旧数据迁移（真实窗口逻辑） ==");
            Store.DirOverride = Path.Combine(dir, "repeat-window");
            Directory.CreateDirectory(Store.DirOverride);
            Store st = new Store();
            st.Settings.CloseToTray = false;
            TaskItem t = Make("每日复盘", 2, 1000);
            st.Tasks.Add(t);
            MainWindow w = new MainWindow(st);
            try
            {
                w.SetRepeat(t, RepeatMode.Daily);
                Check(!string.IsNullOrEmpty(t.SeriesId), "给待办开启重复时分配了系列标识");
                Eq(t.Repeat, RepeatMode.Daily, "重复规则已设为每天");

                w.ToggleComplete(t);
                Eq(st.Tasks.Count, 2, "完成后自动排出下一次");
                TaskItem n1 = st.Tasks[1];
                Eq(n1.SeriesId, t.SeriesId, "自动排出的下一次沿用同一个系列标识");
                Eq(w.State.Done.Count, 1, "第一次完成：已完成页显示 1 条");
                Check(w.State.Done[0] == t, "显示的是刚完成的这条");
                Eq(w.State.HiddenDone, 0, "此时没有被收起的记录");
                Eq(w.State.Todo.Count, 1, "待办页只剩未完成的下一次");

                w.ToggleComplete(n1);
                Eq(st.Tasks.Count, 3, "第二次完成又排出下一次");
                TaskItem n2 = st.Tasks[2];
                Eq(n2.SeriesId, t.SeriesId, "系列标识沿用到最新一次");
                Eq(w.State.Done.Count, 1, "同一个重复事项完成两次：已完成页仍只显示 1 条");
                Check(w.State.Done[0] == n1, "已完成页换成最近完成的这一次");
                Eq(w.State.HiddenDone, 1, "更早完成的那次被收起");
                Check(st.Tasks.Contains(t) && t.Completed, "被收起的完成记录仍在存档数据里，没有删除");
                Eq(st.Tasks.Count, 3, "数据里三条都在（1 条收起 + 1 条最近完成 + 1 条待办）");

                // 存盘重开：系列标识与归并结果都能保持
                st.Save();
                Store back = new Store();
                back.Load();
                Eq(back.Tasks.Count, 3, "重新载入：三条记录都在");
                Eq(back.Tasks[2].SeriesId, t.SeriesId, "重新载入：系列标识还在");
                AppState stateBack = new AppState();
                stateBack.FromTasks(back.Tasks);
                Eq(stateBack.Done.Count, 1, "重新载入：已完成页仍只显示最近一次");
                Eq(stateBack.Done[0].Id, n1.Id, "重新载入：显示的仍是最近完成的那次");

                // 删除最近完成的这一条：上一条完成自动补位显示
                w.DeleteDoneTask(n1);
                Eq(st.Tasks.Count, 2, "删除只删掉选中的那一条完成记录");
                Eq(w.State.Done.Count, 1, "删除最近完成后，上一条自动补位显示");
                Check(w.State.Done[0] == t, "补位显示的是上一次完成的记录");
                Eq(w.State.HiddenDone, 0, "没有更早的可隐藏记录了");
                Eq(w.State.Todo.Count, 1, "待办页下一次不受影响");

                // 恢复补位显示的这条：已完成页回到空，恢复的那条回待办
                w.Restore(t);
                Eq(w.State.Done.Count, 0, "恢复后已完成页没有这条重复事项的记录");
                Eq(w.State.Todo.Count, 2, "恢复的那条回到待办页");
                Check(!t.Completed && t.CompletedAt == null, "恢复后完成状态与完成时间清空");
                Eq(t.Repeat, RepeatMode.Daily, "恢复后重复规则保留");
            }
            catch (Exception ex)
            {
                Check(false, "重复事项窗口测试异常: " + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                w.ExitApp();
            }

            // 旧存档：没有 seriesId 的重复事项也按系列归并；完成时补上标识并带上历史
            Store.DirOverride = Path.Combine(dir, "repeat-legacy");
            Directory.CreateDirectory(Store.DirOverride);
            Store legacyStore = new Store();
            legacyStore.Settings.CloseToTray = false;
            long lNow = TaskItem.Now();
            TaskItem oldDone = Make("吃维生素", 2, 1000);
            oldDone.Repeat = RepeatMode.Daily; oldDone.MarkCompleted(lNow - 24L * 3600L * 1000L);
            TaskItem oldDone2 = Make("吃维生素", 2, 1500);
            oldDone2.Repeat = RepeatMode.Daily; oldDone2.MarkCompleted(lNow - 2000L);
            TaskItem oldActive = Make("吃维生素", 2, 2000);
            oldActive.Repeat = RepeatMode.Daily;
            legacyStore.Tasks.Add(oldDone); legacyStore.Tasks.Add(oldDone2); legacyStore.Tasks.Add(oldActive);
            MainWindow lw = new MainWindow(legacyStore);
            try
            {
                Eq(lw.State.Done.Count, 1, "旧存档的重复完成记录按系列兼容归并，只显示最近一次");
                Check(lw.State.Done[0] == oldDone2, "旧存档显示的是最近完成的那次");
                Eq(lw.State.HiddenDone, 1, "旧存档更早完成的那次被收起");

                lw.ToggleComplete(oldActive);
                Eq(legacyStore.Tasks.Count, 4, "旧存档的重复待办完成后照常排出下一次");
                Check(!string.IsNullOrEmpty(oldActive.SeriesId), "在新版里第一次完成时给旧重复事项补上系列标识");
                Eq(oldDone.SeriesId, oldActive.SeriesId, "更早的旧完成记录一起迁到同一系列");
                Eq(oldDone2.SeriesId, oldActive.SeriesId, "其余旧完成记录也一起迁移");
                Eq(legacyStore.Tasks[3].SeriesId, oldActive.SeriesId, "下一次沿用迁移后的系列标识");
                Eq(lw.State.Done.Count, 1, "旧数据完成后已完成页仍只显示最近一次");
                Check(lw.State.Done[0] == oldActive, "旧数据完成后显示最新完成的这条");
                Eq(lw.State.HiddenDone, 2, "旧数据里另外两条完成记录被收起");
            }
            catch (Exception ex)
            {
                Check(false, "旧数据迁移测试异常: " + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                lw.ExitApp();
            }

            // 两条同名的新重复事项：各自独立，不会因为标题相同被合并
            Store.DirOverride = Path.Combine(dir, "repeat-twin");
            Directory.CreateDirectory(Store.DirOverride);
            Store twinStore = new Store();
            twinStore.Settings.CloseToTray = false;
            TaskItem ta = Make("喝水", 1, 1000);
            TaskItem tb = Make("喝水", 1, 2000);
            twinStore.Tasks.Add(ta); twinStore.Tasks.Add(tb);
            MainWindow tw = new MainWindow(twinStore);
            try
            {
                tw.SetRepeat(ta, RepeatMode.Daily);
                tw.SetRepeat(tb, RepeatMode.Daily);
                Check(!string.IsNullOrEmpty(ta.SeriesId) && !string.IsNullOrEmpty(tb.SeriesId), "两条同名新待办都分配了系列标识");
                Check(ta.SeriesId != tb.SeriesId, "同名的新重复事项各自独立，不会互相归并");
                tw.ToggleComplete(ta);
                tw.ToggleComplete(tb);
                Eq(tw.State.Done.Count, 2, "同名但独立的两个重复事项各显示最近一次，共 2 条");
                Eq(tw.State.HiddenDone, 0, "独立系列之间不会互相隐藏");
            }
            catch (Exception ex)
            {
                Check(false, "同名重复事项测试异常: " + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                tw.ExitApp();
            }
        }

        sealed class TestHost : IUiHost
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
            public void BeginAddSub(TaskItem t) { }
            public void CommitAddSub(TaskItem t, string title) { }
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
            public void MinimizeApp() { }
            public void CloseApp() { }
            public void Notify(string text) { }
        }

        static void RenameTests()
        {
            try
            {
                System.Windows.Application app = new System.Windows.Application();
                app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

                Store s = new Store();
                TaskItem t = Make("原标题", 2, 1000, true, false);
                s.Tasks.Add(t);

                MainWindow w = new MainWindow(s);

                w.BeginEditTitle(t);
                Check(w.State.EditingTitle == t, "双击标题后进入改名状态");

                w.CommitEditTitle(t, "  新标题  ");
                Eq(t.Title, "新标题", "改名写回标题（去掉首尾空格）");
                Check(w.State.EditingTitle == null, "提交后退出编辑状态");

                w.CommitEditTitle(t, "失焦又提交一次");
                Eq(t.Title, "新标题", "重复提交（失焦）不会二次生效");

                w.BeginEditTitle(t);
                w.CommitEditTitle(t, "    ");
                Eq(t.Title, "新标题", "改成空白不生效，保留原标题");
                Check(w.State.EditingTitle == null, "空白提交后也退出编辑状态");

                w.BeginEditTitle(t);
                w.CancelEdit();
                Check(w.State.EditingTitle == null, "Esc 取消后退出编辑状态");
                Eq(t.Title, "新标题", "取消不改动标题");

                // 只影响被双击的那一条
                TaskItem other = Make("另一条", 3, 2000);
                s.Tasks.Add(other);
                w.BeginEditTitle(t);
                Check(w.State.EditingTitle == t, "改名只针对被双击的那一条");
                Check(w.State.EditingTitle != other, "其他条目不受影响");
                w.CancelEdit();

                Console.WriteLine("== 9b. 设置面板接线 ==");
                w.OpenSettings();
                Check(w.State.ShowSettings, "点齿轮后设置面板打开");
                w.CloseSettings();
                Check(!w.State.ShowSettings, "关闭后设置面板收起");

                w.SetTheme("dark");
                Eq(w.CurrentSettings.Theme, "dark", "配色改成深色");
                w.SetTheme("light");
                Eq(w.CurrentSettings.Theme, "light", "配色改成浅色");
                w.SetTheme("system");
                Eq(w.CurrentSettings.Theme, "system", "配色改回跟随系统");

                w.BeginHotkeyCapture();
                Check(w.State.CapturingHotkey, "点快捷键框后进入录制状态");
                w.CloseSettings();
                Check(!w.State.CapturingHotkey, "关闭设置后退出录制状态");

                Console.WriteLine("== 9c. 截止日期输入容错 ==");
                TaskItem dt = Make("截止测试", 2, 1000);
                s.Tasks.Add(dt);

                w.SetDeadline(dt, "2026-01-31");
                Eq(dt.Deadline, "2026-01-31", "标准写法 yyyy-MM-dd 生效");

                w.SetDeadline(dt, "2026/2/5");
                Eq(dt.Deadline, "2026-02-05", "斜杠+单位数会被规范化");

                w.SetDeadline(dt, "2026.3.8");
                Eq(dt.Deadline, "2026-03-08", "点分隔也能识别");

                w.SetDeadline(dt, "9-9");
                Check(dt.Deadline.Length == 10 && dt.Deadline.EndsWith("-09-09"), "只写月日会自动补年份");

                string keep = dt.Deadline;
                w.SetDeadline(dt, "这不是日期");
                Eq(dt.Deadline, keep, "看不懂的输入不改动原值");

                w.SetDeadline(dt, "2026-02-30");
                Eq(dt.Deadline, keep, "不存在的日期(2月30)会被拒绝");

                w.SetDeadline(dt, "");
                Eq(dt.Deadline, "", "空输入＝清除截止日期");

                w.OpenTaskSettings(dt);
                Check(w.State.SettingsTask == dt, "点齿轮打开这条的设置");
                w.CloseTaskSettings();
                Check(w.State.SettingsTask == null, "关闭后收起这条的设置");

                Console.WriteLine("== 9d. 子工作项改名与新建防重 ==");
                TaskItem parent = Make("有子项的父项", 2, 1000, false, false);
                s.Tasks.Add(parent);

                w.BeginEditSubTitle(parent, parent.Subs[0]);
                Check(w.State.EditingSubTitle == parent.Subs[0], "双击子项进入改名状态");
                w.CommitEditSubTitle(parent, parent.Subs[0], "  改过的子项  ");
                Eq(parent.Subs[0].Title, "改过的子项", "子项改名写回（去空格）");
                Check(w.State.EditingSubTitle == null, "提交后退出子项改名");

                w.CommitEditSubTitle(parent, parent.Subs[0], "失焦重复提交");
                Eq(parent.Subs[0].Title, "改过的子项", "子项重复提交不生效");

                w.BeginEditSubTitle(parent, parent.Subs[1]);
                w.CommitEditSubTitle(parent, parent.Subs[1], "   ");
                Eq(parent.Subs[1].Title.Length > 0, true, "子项改成空白不生效");
                w.CancelEdit();

                w.BeginAddTask();
                Check(w.State.AddingTask, "进入新建状态");
                int before = s.Tasks.Count;
                w.CommitAddTask("新建的一条");
                Eq(s.Tasks.Count, before + 1, "回车保存新建一条");
                w.CommitAddTask("新建的一条");
                Eq(s.Tasks.Count, before + 1, "失焦重复提交不会多建一条");

                w.OpenTaskSettings(parent);
                Check(w.State.SettingsTask == parent && w.State.SettingsSub == null, "打开事项本身的设置");
                w.OpenSubSettings(parent, parent.Subs[0]);
                Check(w.State.SettingsSub == parent.Subs[0], "打开具体工作的设置");
                w.CloseTaskSettings();
                Check(w.State.SettingsTask == null && w.State.SettingsSub == null, "关闭后两者都清空");

                w.Close();
            }
            catch (Exception ex)
            {
                Check(false, "改名测试异常: " + ex.GetType().Name + " " + ex.Message);
            }
        }
    }
}
