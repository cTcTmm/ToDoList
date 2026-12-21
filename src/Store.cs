using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace FocusTodo
{
    /// <summary>全局设置，跟着 tasks.json 一起存。</summary>
    public sealed class Settings
    {
        public bool Topmost = true;
        public string Sort = "time";        // time | priority
        public string Tab = "todo";         // 上次停留的页
        public string Theme = "system";     // system | dark | light
        public bool Autostart = false;      // 开机自启
        public bool CloseToTray = true;     // 关闭窗口时缩到托盘
        public double Opacity = 1.0;        // 窗口不透明度
        public string Hotkey = "Ctrl+Alt+T"; // 全局显示/隐藏快捷键，空字符串=禁用
        public double X = double.NaN;
        public double Y = double.NaN;
        public double H = 680;              // 高度可调，宽度固定
    }

    /// <summary>
    /// 数据存储：%APPDATA%\FocusTodo\tasks.json
    /// 用 JavaScriptSerializer 而不是 DataContractJsonSerializer，省掉一堆序列化特性。
    /// </summary>
    public sealed class Store
    {
        public Settings Settings = new Settings();
        public List<TaskItem> Tasks = new List<TaskItem>();

        static string _dirOverride;

        /// <summary>测试/便携模式可覆盖目录；赋值会让缓存的路径失效。</summary>
        public static string DirOverride
        {
            get { return _dirOverride; }
            set
            {
                _dirOverride = value;
                ResolvedDir = null;
                UsedFallback = false;
                LastSaveError = null;
            }
        }

        /// <summary>实际使用的目录（默认目录不可写时会回退到别处）。</summary>
        public static string ResolvedDir;

        /// <summary>是否用了回退目录（不是默认的 %APPDATA%）。</summary>
        public static bool UsedFallback;

        /// <summary>最近一次存盘的错误信息；null 表示存盘成功。</summary>
        public static string LastSaveError;

        /// <summary>最近一次成功存盘的实际文件。</summary>
        public static string LastSavePath;

        /// <summary>读档异常时的说明（正常情况下为 null）。</summary>
        public static string LastLoadNote;

        static string ExeDir()
        {
            try
            {
                string loc = typeof(Store).Assembly.Location;
                if (!string.IsNullOrEmpty(loc)) return Path.GetDirectoryName(loc);
            }
            catch { }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        /// <summary>候选目录：找已有存档时按"老位置优先"，新建时按"便携优先"。</summary>
        static List<string> Candidates()
        {
            List<string> list = new List<string>();
            if (!string.IsNullOrEmpty(DirOverride))
            {
                list.Add(DirOverride);
                return list;
            }
            string env = Environment.GetEnvironmentVariable("FOCUSTODO_DATA");
            if (!string.IsNullOrEmpty(env))
            {
                list.Add(env);
                return list;
            }
            // 找一个"已有存档"时：便携目录优先（一旦回退过去就一直用它，
            // 避免"有的启动方式读 A、有的读 B"），再找 %APPDATA%。
            list.Add(Path.Combine(ExeDir(), "data"));
            list.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FocusTodo"));
            list.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusTodo"));
            return list;
        }

        /// <summary>新建存档时的优先顺序：按 Windows 惯例放 %APPDATA%（移动 exe 也不丢）。</summary>
        static List<string> WriteCandidates()
        {
            if (!string.IsNullOrEmpty(DirOverride) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FOCUSTODO_DATA")))
                return Candidates();

            List<string> list = new List<string>();
            list.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FocusTodo"));
            list.Add(Path.Combine(ExeDir(), "data"));
            list.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusTodo"));
            return list;
        }

        static bool CanWrite(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "ok", new UTF8Encoding(false));
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        /// <summary>挑一个真正能用的目录：已有存档的优先，其次挑第一个可写的。</summary>
        public static string ResolveDir()
        {
            if (!string.IsNullOrEmpty(ResolvedDir)) return ResolvedDir;

            List<string> existing = Candidates();   // 找旧数据：老位置优先，保证升级不丢
            for (int i = 0; i < existing.Count; i++)
            {
                if (File.Exists(Path.Combine(existing[i], "tasks.json")))
                {
                    ResolvedDir = existing[i];
                    UsedFallback = i > 0;
                    return ResolvedDir;
                }
            }

            List<string> writable = WriteCandidates();   // 新建：便携优先
            for (int i = 0; i < writable.Count; i++)
            {
                if (CanWrite(writable[i]))
                {
                    ResolvedDir = writable[i];
                    UsedFallback = i > 0;
                    return ResolvedDir;
                }
            }

            ResolvedDir = writable[0];
            UsedFallback = false;
            return ResolvedDir;
        }

        public static string DirPath { get { return ResolveDir(); } }

        public static string FilePath { get { return Path.Combine(DirPath, "tasks.json"); } }

        // ---------- 读取 ----------

        public void Load()
        {
            if (!File.Exists(FilePath)) return;
            try
            {
                string text = File.ReadAllText(FilePath, Encoding.UTF8);
                if (text.Trim().Length == 0) return;
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> root = js.DeserializeObject(text) as Dictionary<string, object>;
                if (root == null) return;

                object so;
                if (root.TryGetValue("settings", out so))
                {
                    Dictionary<string, object> s = so as Dictionary<string, object>;
                    if (s != null) ReadSettings(s);
                }

                object to;
                if (root.TryGetValue("tasks", out to))
                {
                    object[] list = AsArray(to);
                    if (list != null)
                    {
                        foreach (object o in list)
                        {
                            TaskItem t = ReadTask(o as Dictionary<string, object>);
                            if (t != null) Tasks.Add(t);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // 数据坏了不能让程序起不来：备份坏文件，从空列表继续。
                string backup = FilePath + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try
                {
                    File.Copy(FilePath, backup, true);
                    LastLoadNote = "存档读不出来，已备份为 " + Path.GetFileName(backup);
                }
                catch
                {
                    LastLoadNote = "存档读不出来：" + ex.Message;
                }
                Tasks.Clear();
            }
        }

        void ReadSettings(Dictionary<string, object> s)
        {
            Settings.Topmost = ToBool(s, "topmost", Settings.Topmost);
            Settings.Sort = ToStr(s, "sort", Settings.Sort);
            Settings.Tab = ToStr(s, "tab", Settings.Tab);
            Settings.Theme = ToStr(s, "theme", Settings.Theme);
            Settings.Autostart = ToBool(s, "autostart", Settings.Autostart);
            Settings.CloseToTray = ToBool(s, "closetotray", Settings.CloseToTray);
            Settings.Opacity = ToDouble(s, "opacity", Settings.Opacity);
            if (Settings.Opacity < 0.5 || Settings.Opacity > 1.0) Settings.Opacity = 1.0;
            Settings.Hotkey = ToStr(s, "hotkey", Settings.Hotkey);
            Settings.X = ToDouble(s, "x", Settings.X);
            Settings.Y = ToDouble(s, "y", Settings.Y);
            Settings.H = ToDouble(s, "h", Settings.H);
            if (Settings.Sort != "priority") Settings.Sort = "time";
            if (Settings.Tab != "done") Settings.Tab = "todo";
            if (Settings.Theme != "dark" && Settings.Theme != "light") Settings.Theme = "system";
            if (Settings.H < 560) Settings.H = 560;
            if (Settings.H > 1400) Settings.H = 1400;
        }

        static TaskItem ReadTask(Dictionary<string, object> d)
        {
            if (d == null) return null;
            TaskItem t = new TaskItem();
            t.Id = ToStr(d, "id", Guid.NewGuid().ToString("N"));
            t.Title = ToStr(d, "title", "");
            if (t.Title.Length == 0) return null;
            t.Importance = (int)ToLong(d, "importance", 1);
            if (t.Importance < 1) t.Importance = 1;
            if (t.Importance > 5) t.Importance = 5;
            t.CreatedAt = ToLong(d, "createdAt", TaskItem.Now());
            t.Collapsed = ToBool(d, "collapsed", false);
            t.Deadline = ToStr(d, "deadline", "");
            t.Repeat = RepeatMode.Normalize(ToStr(d, "repeat", ""));
            t.SeriesId = ToStr(d, "seriesId", "");
            t.Completed = ToBool(d, "completed", false);

            object ca;
            if (d.TryGetValue("completedAt", out ca) && ca != null && !(ca is DBNull))
                t.CompletedAt = ToLong(d, "completedAt", 0);

            object subs;
            if (d.TryGetValue("subs", out subs))
            {
                object[] arr = AsArray(subs);
                if (arr != null)
                {
                    foreach (object o in arr)
                    {
                        Dictionary<string, object> sd = o as Dictionary<string, object>;
                        if (sd == null) continue;
                        SubTask st = new SubTask();
                        st.Id = ToStr(sd, "id", Guid.NewGuid().ToString("N"));
                        st.Title = ToStr(sd, "title", "");
                        if (st.Title.Length == 0) continue;
                        st.Done = ToBool(sd, "done", false);
                        st.Deadline = ToStr(sd, "deadline", "");
                        object da;
                        if (sd.TryGetValue("doneAt", out da) && da != null && !(da is DBNull))
                            st.DoneAt = ToLong(sd, "doneAt", 0);
                        t.Subs.Add(st);
                    }
                }
            }
            return t;
        }

        // ---------- 写入（原子替换，断电不写坏）----------

        public void Save()
        {
            // 先存到当前目录；失败就换下一个候选目录，绝不让数据只活在内存里。
            List<string> cands = WriteCandidates();
            string first = ResolveDir();
            List<string> order = new List<string>();
            order.Add(first);
            for (int i = 0; i < cands.Count; i++)
            {
                if (cands[i] != first) order.Add(cands[i]);
            }

            string lastErr = null;
            for (int i = 0; i < order.Count; i++)
            {
                try
                {
                    SaveTo(order[i]);
                    if (i > 0)
                    {
                        // 原来的目录不能写了，记住新位置，后面都往这里存
                        ResolvedDir = order[i];
                        UsedFallback = true;
                    }
                    LastSaveError = null;
                    LastSavePath = Path.Combine(order[i], "tasks.json");
                    return;
                }
                catch (Exception ex)
                {
                    lastErr = ex.GetType().Name + ": " + ex.Message;
                }
            }

            LastSaveError = lastErr;
        }

        void SaveTo(string dir)
        {
            Directory.CreateDirectory(dir);

            Dictionary<string, object> root = new Dictionary<string, object>();
            root["version"] = 1;

            Dictionary<string, object> s = new Dictionary<string, object>();
            s["topmost"] = Settings.Topmost;
            s["sort"] = Settings.Sort;
            s["tab"] = Settings.Tab;
            s["theme"] = Settings.Theme;
            s["autostart"] = Settings.Autostart;
            s["hotkey"] = Settings.Hotkey;
            if (!double.IsNaN(Settings.X)) s["x"] = Settings.X;
            if (!double.IsNaN(Settings.Y)) s["y"] = Settings.Y;
            s["h"] = Settings.H;
            s["closetotray"] = Settings.CloseToTray;
            s["opacity"] = Settings.Opacity;
            root["settings"] = s;

            ArrayList arr = new ArrayList();
            foreach (TaskItem t in Tasks)
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["id"] = t.Id;
                d["title"] = t.Title;
                d["importance"] = t.Importance;
                d["createdAt"] = t.CreatedAt;
                d["collapsed"] = t.Collapsed;
                d["deadline"] = string.IsNullOrEmpty(t.Deadline) ? null : t.Deadline;
                d["repeat"] = string.IsNullOrEmpty(t.Repeat) ? null : t.Repeat;
                d["seriesId"] = string.IsNullOrEmpty(t.SeriesId) ? null : t.SeriesId;
                d["completed"] = t.Completed;
                d["completedAt"] = t.CompletedAt.HasValue ? (object)t.CompletedAt.Value : null;

                ArrayList subs = new ArrayList();
                foreach (SubTask st in t.Subs)
                {
                    Dictionary<string, object> sd = new Dictionary<string, object>();
                    sd["id"] = st.Id;
                    sd["title"] = st.Title;
                    sd["done"] = st.Done;
                    sd["doneAt"] = st.DoneAt.HasValue ? (object)st.DoneAt.Value : null;
                    sd["deadline"] = string.IsNullOrEmpty(st.Deadline) ? null : st.Deadline;
                    subs.Add(sd);
                }
                d["subs"] = subs;
                arr.Add(d);
            }
            root["tasks"] = arr;

            JavaScriptSerializer js = new JavaScriptSerializer();
            string json = js.Serialize(root);

            string file = Path.Combine(dir, "tasks.json");
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            try
            {
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
            }
            catch (Exception)
            {
                // 某些环境（受限权限、杀毒软件短暂占用）不允许 Replace，
                // 退化成"覆盖 + 删临时文件"，宁可少一点原子性也不能丢存盘。
                File.Copy(tmp, file, true);
                try { File.Delete(tmp); } catch { }
            }
        }

        // ---------- 小工具 ----------

        /// <summary>JavaScriptSerializer 反序列化数组时可能给 ArrayList，也可能给 object[]，统一一下。</summary>
        static object[] AsArray(object o)
        {
            if (o == null) return null;
            object[] direct = o as object[];
            if (direct != null) return direct;
            ArrayList list = o as ArrayList;
            if (list != null) return list.ToArray();
            return null;
        }

        static string ToStr(Dictionary<string, object> d, string key, string def)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            return Convert.ToString(v);
        }

        static bool ToBool(Dictionary<string, object> d, string key, bool def)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            if (v is bool) return (bool)v;
            return Convert.ToBoolean(v);
        }

        static long ToLong(Dictionary<string, object> d, string key, long def)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            try { return Convert.ToInt64(v); }
            catch { return def; }
        }

        static double ToDouble(Dictionary<string, object> d, string key, double def)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            try { return Convert.ToDouble(v); }
            catch { return def; }
        }
    }
}
