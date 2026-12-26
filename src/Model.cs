using System;
using System.Collections.Generic;

namespace FocusTodo
{
    /// <summary>截止日期的公共判定：按天比较，不涉及时分。</summary>
    public static class Due
    {
        public const string Format = "yyyy-MM-dd";

        public static DateTime? Parse(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            DateTime d;
            if (DateTime.TryParseExact(s, Format,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out d))
                return d;
            return null;
        }

        /// <summary>到截止日当天就算到期。</summary>
        public static bool IsDue(string s)
        {
            DateTime? d = Parse(s);
            if (!d.HasValue) return false;
            return DateTime.Today >= d.Value.Date;
        }

        /// <summary>0=今天到期，正数=逾期天数，负数=还有几天；无截止日期返回 int.MinValue。</summary>
        public static int Days(string s)
        {
            DateTime? d = Parse(s);
            if (!d.HasValue) return int.MinValue;
            return (DateTime.Today - d.Value.Date).Days;
        }

        /// <summary>卡片上显示的短文案；没有截止日期时返回 null。</summary>
        public static string Text(string s)
        {
            DateTime? d = Parse(s);
            if (!d.HasValue) return null;
            int days = Days(s);
            if (days > 0) return "逾期 " + days.ToString() + " 天";
            if (days == 0) return "今天截止";
            if (days == -1) return "明天截止";
            return d.Value.ToString("MM-dd") + " 截止";
        }
    }

    /// <summary>重复规则。</summary>
    public static class RepeatMode
    {
        public const string None = "";
        public const string Daily = "daily";
        public const string Weekly = "weekly";

        public static string Name(string mode)
        {
            if (mode == Daily) return "每天";
            if (mode == Weekly) return "每周";
            return "不重复";
        }

        public static string Normalize(string mode)
        {
            if (mode == Daily || mode == Weekly) return mode;
            return None;
        }

        /// <summary>
        /// 下一次的日期：**始终以原定日期为锚点**往后推，不会因为"你哪天完成"而漂移
        /// （每周任务永远还是原来那个星期几）。
        /// 如果原定日期早就过了，就沿锚点一格一格前进，跳到第一个还没过的时段——
        /// 既不改变节奏，也不会一次补出一堆过期任务。
        /// </summary>
        public static DateTime Next(DateTime? baseDate, string mode)
        {
            DateTime today = DateTime.Today;
            if (mode != Daily && mode != Weekly)
                return baseDate.HasValue ? baseDate.Value.Date : today;

            DateTime anchor = baseDate.HasValue ? baseDate.Value.Date : today;
            int step = mode == Daily ? 1 : 7;

            DateTime next = anchor.AddDays(step);
            int guard = 0;
            // 严格晚于今天：刚做完的这条不会立刻又生成一条"今天到期"
            while (next <= today && guard < 10000)
            {
                next = next.AddDays(step);
                guard++;
            }
            return next;
        }
    }

    /// <summary>子工作项。</summary>
    public sealed class SubTask
    {
        public string Id;
        public string Title;
        public bool Done;
        public long? DoneAt;

        /// <summary>截止日期 yyyy-MM-dd；空=没有。</summary>
        public string Deadline = "";

        public DateTime? DeadlineDate { get { return Due.Parse(Deadline); } }
        public bool IsOverdue { get { return Due.IsDue(Deadline); } }
        public int DaysToDeadline { get { return Due.Days(Deadline); } }
        public string Deadlinetext { get { return Due.Text(Deadline); } }

        public SubTask() { }

        public SubTask(string id, string title, bool done)
        {
            Id = id;
            Title = title;
            Done = done;
        }
    }

    /// <summary>一条待办事项。</summary>
    public sealed class TaskItem
    {
        public string Id;
        public string Title;
        public int Importance = 1;          // 1..5，默认最低
        public long CreatedAt;              // Unix ms
        public bool Collapsed;              // 收纳按钮状态
        public bool Completed;
        public long? CompletedAt;
        public List<SubTask> Subs = new List<SubTask>();

        /// <summary>截止日期，格式 yyyy-MM-dd；空字符串=没有截止日期。按天比较，不涉及时分。</summary>
        public string Deadline = "";

        /// <summary>重复规则：""/"daily"/"weekly"。完成时会自动生成下一次。</summary>
        public string Repeat = "";

        /// <summary>
        /// 重复事项的"系列"标识：第一次设为重复（或旧数据的重复事项第一次完成）时分配，
        /// 之后每次自动排出的下一次都沿用同一个值。已完成页按它把同一个重复事项的历次完成归成一组，
        /// 只展示最近完成的一次。普通一次性事项为空；旧存档里没有这个字段的重复事项也为空。
        /// </summary>
        public string SeriesId = "";

        /// <summary>
        /// 已完成页的分组键：同一个重复事项的历次完成得到同一个键；
        /// 不属于重复事项（普通一次性待办）返回 null，表示每次都单独显示。
        /// 旧存档没有 SeriesId 时退回按"重复规则 + 标题"归组，升级后历史记录也能立即合并显示。
        /// </summary>
        public string RepeatSeriesKey
        {
            get
            {
                if (!string.IsNullOrEmpty(SeriesId)) return "series:" + SeriesId;
                if (Repeats) return "legacy:" + Repeat + "\u001F" + Title;
                return null;
            }
        }

        public bool Repeats { get { return Repeat == RepeatMode.Daily || Repeat == RepeatMode.Weekly; } }

        public string RepeatText
        {
            get { return Repeats ? ("每" + (Repeat == RepeatMode.Daily ? "天" : "周")) : null; }
        }

        /// <summary>生成"下一次"的副本：标题/重要度/重复规则照搬，子项重置为未完成。</summary>
        public TaskItem CloneNext(string nextDeadline)
        {
            TaskItem n = new TaskItem();
            n.Id = Guid.NewGuid().ToString("N");
            n.Title = Title;
            n.Importance = Importance;
            n.CreatedAt = Now();
            n.Collapsed = false;
            n.Deadline = nextDeadline ?? "";
            n.Repeat = Repeat;
            n.SeriesId = SeriesId;      // 下一次仍属于同一个重复系列
            for (int i = 0; i < Subs.Count; i++)
            {
                SubTask s = new SubTask(Guid.NewGuid().ToString("N"), Subs[i].Title, false);
                s.Deadline = "";       // 子项截止日期不跟着滚，避免越滚越离谱
                n.Subs.Add(s);
            }
            return n;
        }

        public DateTime? DeadlineDate { get { return Due.Parse(Deadline); } }

        /// <summary>
        /// 排序用的最早截止日：自己的截止日期和未完成子项的截止日期里最早的一天。
        /// 已完成的子项不参与；没有任何有效截止日期时返回 null。
        /// </summary>
        public DateTime? SortDeadline
        {
            get
            {
                DateTime? nearest = DeadlineDate;
                for (int i = 0; i < Subs.Count; i++)
                {
                    SubTask s = Subs[i];
                    if (s.Done) continue;
                    DateTime? d = s.DeadlineDate;
                    if (!d.HasValue) continue;
                    if (!nearest.HasValue || d.Value < nearest.Value) nearest = d;
                }
                return nearest;
            }
        }

        /// <summary>这条自己的截止日期是否已到。</summary>
        public bool OwnOverdue { get { return Due.IsDue(Deadline); } }

        /// <summary>还没做完、且已经到期的子项数量。</summary>
        public int DueSubCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < Subs.Count; i++)
                {
                    if (Subs[i].IsOverdue && !Subs[i].Done) n++;
                }
                return n;
            }
        }

        /// <summary>
        /// 整条是否算"到期"：自己的截止日到了，或者底下有到期未完成的子项。
        /// 子项到期要冒泡到上层——父项一样标红、一样置顶。
        /// </summary>
        public bool IsOverdue { get { return OwnOverdue || DueSubCount > 0; } }

        /// <summary>逾期天数：0=今天截止，正数=已经过了几天，负数=还没到。</summary>
        public int DaysToDeadline { get { return Due.Days(Deadline); } }

        /// <summary>卡片上显示用的短文案；没有截止日期时返回 null。</summary>
        public string Deadlinetext { get { return Due.Text(Deadline); } }

        /// <summary>子项到期时在父项上显示的说明。</summary>
        public string DueSubText
        {
            get
            {
                int n = DueSubCount;
                if (n <= 0) return null;
                if (n == 1) return "1 项具体工作到期";
                return n.ToString() + " 项具体工作到期";
            }
        }

        public int SubDone
        {
            get
            {
                int n = 0;
                for (int i = 0; i < Subs.Count; i++) if (Subs[i].Done) n++;
                return n;
            }
        }

        public bool AllSubsDone
        {
            get { return Subs.Count == 0 || SubDone == Subs.Count; }
        }

        /// <summary>有子任务且未全部完成时，整条不可勾选。</summary>
        public bool Locked
        {
            get { return !Completed && Subs.Count > 0 && !AllSubsDone; }
        }

        /// <summary>子任务完成比例，用于圆环进度。</summary>
        public double Progress
        {
            get
            {
                if (Subs.Count == 0) return Completed ? 1.0 : 0.0;
                return (double)SubDone / (double)Subs.Count;
            }
        }

        public static long Now()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        /// <summary>整条完成：把还没勾的子任务一并勾上（规则只在 MainWindow 里调用，模型自己不做判断）。</summary>
        public void MarkCompleted(long now)
        {
            Completed = true;
            CompletedAt = now;
            for (int i = 0; i < Subs.Count; i++)
            {
                if (!Subs[i].Done)
                {
                    Subs[i].Done = true;
                    Subs[i].DoneAt = now;
                }
            }
        }

        /// <summary>恢复：子任务的完成状态原样保留。</summary>
        public void Uncomplete()
        {
            Completed = false;
            CompletedAt = null;
        }

        public string CreatedText
        {
            get { return Stamp(CreatedAt); }
        }

        public string CompletedText
        {
            get { return CompletedAt.HasValue ? Stamp(CompletedAt.Value) : ""; }
        }

        static string Stamp(long ms)
        {
            DateTime dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime();
            DateTime now = DateTime.Now;
            if (dt.Date == now.Date) return "今天 " + dt.ToString("HH:mm");
            if (dt.Date == now.Date.AddDays(-1)) return "昨天 " + dt.ToString("HH:mm");
            return dt.ToString("MM-dd HH:mm");
        }
    }

    /// <summary>界面状态（渲染用）。</summary>
    public sealed class AppState
    {
        public List<TaskItem> Todo = new List<TaskItem>();
        public List<TaskItem> Done = new List<TaskItem>();
        public string Tab = "todo";     // todo | done
        public string Sort = "time";    // time | priority
        public bool Topmost = true;
        public int DoneToday = 3;

        /// <summary>已完成页里被收起的更早重复完成记录数（只影响显示，数据仍保留）。</summary>
        public int HiddenDone;

        /// <summary>正在行内输入的状态。用对象引用而不是 id 字符串，避免 id 缺失时误判。</summary>
        public bool AddingTask;             // 正在新建待办
        public TaskItem EditingTitle;       // 正在改名的条目
        public TaskItem EditingSub;         // 正在给它加子任务的条目

        /// <summary>是否处于任何行内输入状态。</summary>
        public bool IsEditing
        {
            get { return AddingTask || EditingTitle != null || EditingSub != null || EditingSubTitle != null; }
        }

        public void ClearEditing()
        {
            AddingTask = false;
            EditingTitle = null;
            EditingSub = null;
            EditingSubTitle = null;
            EditingSubParent = null;
        }

        /// <summary>「清空已完成」是否已经进入了等确认状态（点两次才真的清）。</summary>
        public bool ConfirmClear;

        /// <summary>设置面板是否打开。</summary>
        public bool ShowSettings;

        /// <summary>正在打开"事项设置"的那一条（null=没打开）。</summary>
        public TaskItem SettingsTask;

        /// <summary>正在设置的是这条事项下的哪个子项（null=在设置事项本身）。</summary>
        public SubTask SettingsSub;

        /// <summary>正在双击改名的子项（及它的父项）。</summary>
        public TaskItem EditingSubParent;
        public SubTask EditingSubTitle;

        /// <summary>日历当前显示的月份（当月 1 号）。</summary>
        public DateTime CalMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

        /// <summary>是否正在等待用户按下新的全局快捷键。</summary>
        public bool CapturingHotkey;

        /// <summary>设置面板要显示的当前值（由 MainWindow 在重建前填好）。</summary>
        public string ThemeMode = "system";
        public bool Autostart;
        public bool CloseToTray = true;
        public double WindowOpacity = 1.0;
        public bool TrayAvailable = true;
        public string TrayFailure = null;
        public string HotkeyText = "";

        public void FromTasks(List<TaskItem> all)
        {
            Todo.Clear();
            Done.Clear();
            HiddenDone = 0;
            int today = 0;
            DateTime now = DateTime.Now;

            // 重复事项按系列归并：每个系列只挑完成时间最近的一条放进 Done（用于显示）。
            // 更早的完成记录不删除、不改动，仍然留在数据里；最近一条被恢复或删除后会自动补位显示。
            Dictionary<string, TaskItem> latest = new Dictionary<string, TaskItem>();
            for (int i = 0; i < all.Count; i++)
            {
                TaskItem t = all[i];
                if (!t.Completed) continue;
                string key = t.RepeatSeriesKey;
                if (key == null) continue;
                TaskItem cur;
                if (!latest.TryGetValue(key, out cur) || LatestStamp(t) >= LatestStamp(cur))
                    latest[key] = t;
            }

            for (int i = 0; i < all.Count; i++)
            {
                TaskItem t = all[i];
                if (!t.Completed)
                {
                    Todo.Add(t);
                    continue;
                }

                string key = t.RepeatSeriesKey;
                TaskItem picked;
                if (key != null && latest.TryGetValue(key, out picked) && picked != t)
                {
                    // 同一重复系列里更早的完成：已完成页不展示，但记录还在、今日完成次数照算
                    HiddenDone++;
                    if (CompletedToday(t, now)) today++;
                    continue;
                }

                Done.Add(t);
                if (CompletedToday(t, now)) today++;
            }
            DoneToday = today;
        }

        static long LatestStamp(TaskItem t)
        {
            return t.CompletedAt.HasValue ? t.CompletedAt.Value : 0L;
        }

        static bool CompletedToday(TaskItem t, DateTime now)
        {
            if (!t.CompletedAt.HasValue) return false;
            DateTime dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                .AddMilliseconds(t.CompletedAt.Value).ToLocalTime();
            return dt.Date == now.Date;
        }

        public List<TaskItem> SortedTodo()
        {
            List<TaskItem> list = new List<TaskItem>(Todo);
            if (Sort == "priority")
            {
                list.Sort(delegate (TaskItem a, TaskItem b)
                {
                    if (a.IsOverdue != b.IsOverdue) return a.IsOverdue ? -1 : 1;   // 到期的永远在最上面
                    if (b.Importance != a.Importance) return b.Importance.CompareTo(a.Importance);
                    return a.CreatedAt.CompareTo(b.CreatedAt);   // 同级：先加的在前
                });
            }
            else
            {
                // 按截止日期：越早到期越靠前（已逾期的自然在最前），同一天按添加时间；
                // 没有截止日期的排在后面，也按添加时间从早到晚。
                list.Sort(delegate (TaskItem a, TaskItem b)
                {
                    DateTime? da = a.SortDeadline;
                    DateTime? db = b.SortDeadline;
                    if (da.HasValue != db.HasValue) return da.HasValue ? -1 : 1;
                    if (da.HasValue)
                    {
                        int byDeadline = da.Value.CompareTo(db.Value);
                        if (byDeadline != 0) return byDeadline;
                    }
                    return a.CreatedAt.CompareTo(b.CreatedAt);
                });
            }
            return list;
        }

        /// <summary>子项排序：没做完且到期的排前面，其余保持原有顺序（稳定）。</summary>
        public static List<SubTask> SortedSubs(List<SubTask> subs)
        {
            List<SubTask> due = new List<SubTask>();
            List<SubTask> rest = new List<SubTask>();
            for (int i = 0; i < subs.Count; i++)
            {
                SubTask s = subs[i];
                if (s.IsOverdue && !s.Done) due.Add(s);   // 已做完的不再按到期往前顶
                else rest.Add(s);
            }
            due.AddRange(rest);
            return due;
        }

        public List<TaskItem> SortedDone()
        {
            List<TaskItem> list = new List<TaskItem>(Done);
            list.Sort(delegate (TaskItem a, TaskItem b)
            {
                long x = a.CompletedAt.HasValue ? a.CompletedAt.Value : 0;
                long y = b.CompletedAt.HasValue ? b.CompletedAt.Value : 0;
                return y.CompareTo(x);
            });
            return list;
        }
    }
}
