using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace FocusTodo
{
    /// <summary>
    /// 导入 / 导出。只做"数据 <-> 文本"的转换，不碰文件对话框和界面，方便单元测试。
    /// CSV 用自家格式（一行一条，子项单独成行并用"父项"指回去），Excel 直接能打开。
    /// </summary>
    public static class Transfer
    {
        // ---------- 导出 ----------

        public static string ToMarkdown(List<TaskItem> tasks, DateTime now)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 待办清单");
            sb.AppendLine();
            sb.AppendLine("> 导出于 " + now.ToString("yyyy-MM-dd HH:mm"));
            sb.AppendLine();

            List<TaskItem> todo = new List<TaskItem>();
            List<TaskItem> done = new List<TaskItem>();
            for (int i = 0; i < tasks.Count; i++)
            {
                if (tasks[i].Completed) done.Add(tasks[i]);
                else todo.Add(tasks[i]);
            }

            sb.AppendLine("## 待办（" + todo.Count.ToString() + "）");
            sb.AppendLine();
            if (todo.Count == 0) sb.AppendLine("_没有待办_");
            for (int i = 0; i < todo.Count; i++) AppendMarkdownTask(sb, todo[i], false);

            sb.AppendLine();
            sb.AppendLine("## 已完成（" + done.Count.ToString() + "）");
            sb.AppendLine();
            if (done.Count == 0) sb.AppendLine("_还没有完成的事项_");
            for (int i = 0; i < done.Count; i++) AppendMarkdownTask(sb, done[i], true);

            return sb.ToString();
        }

        static void AppendMarkdownTask(StringBuilder sb, TaskItem t, bool done)
        {
            sb.Append("- [");
            sb.Append(done ? "x" : " ");
            sb.Append("] ");
            sb.Append(t.Title);

            List<string> meta = new List<string>();
            if (t.Importance != 1) meta.Add("重要度 " + t.Importance.ToString());
            if (!string.IsNullOrEmpty(t.Deadline)) meta.Add("截止 " + t.Deadline);
            if (t.Repeats) meta.Add("重复 " + RepeatMode.Name(t.Repeat));
            if (done && t.CompletedAt.HasValue) meta.Add("完成于 " + t.CompletedText);
            if (meta.Count > 0) sb.Append("  (" + string.Join(" · ", meta.ToArray()) + ")");
            sb.AppendLine();

            for (int i = 0; i < t.Subs.Count; i++)
            {
                SubTask s = t.Subs[i];
                sb.Append("  - [");
                sb.Append(s.Done ? "x" : " ");
                sb.Append("] ");
                sb.Append(s.Title);
                if (!string.IsNullOrEmpty(s.Deadline)) sb.Append("  (截止 " + s.Deadline + ")");
                sb.AppendLine();
            }
        }

        public static string ToCsv(List<TaskItem> tasks)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("类型,标题,重要度,截止日期,已完成,重复,父项");
            for (int i = 0; i < tasks.Count; i++)
            {
                TaskItem t = tasks[i];
                AppendCsvRow(sb, "待办", t.Title, t.Importance, t.Deadline, t.Completed,
                    RepeatMode.Name(t.Repeat), "");
                for (int j = 0; j < t.Subs.Count; j++)
                {
                    SubTask s = t.Subs[j];
                    AppendCsvRow(sb, "子项", s.Title, 0, s.Deadline, s.Done, "", t.Title);
                }
            }
            return sb.ToString();
        }

        static void AppendCsvRow(StringBuilder sb, string kind, string title, int importance,
            string deadline, bool done, string repeat, string parent)
        {
            sb.Append(Csv(kind)).Append(',');
            sb.Append(Csv(title)).Append(',');
            sb.Append(importance.ToString()).Append(',');
            sb.Append(Csv(deadline)).Append(',');
            sb.Append(done ? "是" : "否").Append(',');
            sb.Append(Csv(repeat)).Append(',');
            sb.Append(Csv(parent));
            sb.AppendLine();
        }

        static string Csv(string s)
        {
            if (s == null) return "";
            bool needQuote = s.IndexOf(',') >= 0 || s.IndexOf('"') >= 0 ||
                             s.IndexOf('\n') >= 0 || s.IndexOf('\r') >= 0;
            if (!needQuote) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        // ---------- 导入 ----------

        /// <summary>按内容判断格式：有表头"类型,标题"就当 CSV，否则当 Markdown。</summary>
        public static List<TaskItem> Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) return new List<TaskItem>();
            string head = text.TrimStart();
            if (head.StartsWith("类型", StringComparison.Ordinal) || head.StartsWith("类型,", StringComparison.Ordinal))
                return ParseCsv(text);
            return ParseMarkdown(text);
        }

        public static List<TaskItem> ParseCsv(string text)
        {
            List<TaskItem> result = new List<TaskItem>();
            Dictionary<string, TaskItem> byTitle = new Dictionary<string, TaskItem>();

            List<List<string>> rows = SplitCsv(text);
            if (rows.Count == 0) return result;

            int start = 0;
            List<string> first = rows[0];
            if (first.Count > 0 && first[0].Trim() == "类型") start = 1;   // 跳过表头

            for (int i = start; i < rows.Count; i++)
            {
                List<string> r = rows[i];
                if (r.Count < 2) continue;
                string kind = r[0].Trim();
                string title = r.Count > 1 ? r[1].Trim() : "";
                if (title.Length == 0) continue;

                if (kind == "子项")
                {
                    string parent = r.Count > 6 ? r[6].Trim() : "";
                    TaskItem p;
                    if (parent.Length > 0 && byTitle.TryGetValue(parent, out p))
                    {
                        SubTask s = new SubTask(Guid.NewGuid().ToString("N"), title, Get(r, 4) == "是");
                        s.Deadline = NormalizeDate(Get(r, 3));
                        p.Subs.Add(s);
                    }
                    continue;
                }

                TaskItem t = new TaskItem();
                t.Id = Guid.NewGuid().ToString("N");
                t.Title = title;
                int imp;
                t.Importance = int.TryParse(Get(r, 2), out imp) ? Math.Min(5, Math.Max(1, imp)) : 1;
                t.Deadline = NormalizeDate(Get(r, 3));
                t.Completed = Get(r, 4) == "是";
                t.CompletedAt = t.Completed ? (long?)TaskItem.Now() : null;
                string repeat = Get(r, 5);
                t.Repeat = repeat == "每天" ? RepeatMode.Daily : (repeat == "每周" ? RepeatMode.Weekly : RepeatMode.None);
                t.CreatedAt = TaskItem.Now() + i;   // 保持导入顺序
                result.Add(t);
                if (!byTitle.ContainsKey(title)) byTitle[title] = t;
            }
            return result;
        }

        static string Get(List<string> row, int index)
        {
            if (index < 0 || index >= row.Count) return "";
            return row[index] == null ? "" : row[index].Trim();
        }

        /// <summary>Markdown：顶层 "- [ ] 标题"，缩进两格的 "- [x] 子项"。</summary>
        public static List<TaskItem> ParseMarkdown(string text)
        {
            List<TaskItem> result = new List<TaskItem>();
            if (string.IsNullOrEmpty(text)) return result;

            string[] lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            TaskItem current = null;
            long order = 0;

            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i];
                string trimmed = raw.TrimStart();
                if (!trimmed.StartsWith("- [", StringComparison.Ordinal)) continue;
                if (trimmed.Length < 5) continue;

                int indent = raw.Length - trimmed.Length;
                bool done = trimmed.Length > 2 && (trimmed[3] == 'x' || trimmed[3] == 'X');
                int close = trimmed.IndexOf(']');
                if (close < 0 || close + 1 >= trimmed.Length) continue;

                string body = trimmed.Substring(close + 1).Trim();
                if (body.Length == 0) continue;

                string title;
                string meta;
                SplitTitleMeta(body, out title, out meta);
                if (title.Length == 0) continue;

                if (indent >= 2 && current != null)
                {
                    SubTask s = new SubTask(Guid.NewGuid().ToString("N"), title, done);
                    s.Deadline = ExtractDeadline(meta);
                    current.Subs.Add(s);
                    continue;
                }

                TaskItem t = new TaskItem();
                t.Id = Guid.NewGuid().ToString("N");
                t.Title = title;
                t.Importance = ExtractImportance(meta);
                t.Deadline = ExtractDeadline(meta);
                t.Repeat = ExtractRepeat(meta);
                t.Completed = done;
                t.CompletedAt = done ? (long?)TaskItem.Now() : null;
                t.CreatedAt = TaskItem.Now() + (order++);
                result.Add(t);
                current = t;
            }
            return result;
        }

        /// <summary>"标题  (重要度 4 · 截止 2026-01-31)" 拆成标题和括号里的元信息。</summary>
        static void SplitTitleMeta(string body, out string title, out string meta)
        {
            title = body.Trim();
            meta = "";
            int open = body.LastIndexOf('(');
            if (open <= 0) return;
            int close = body.LastIndexOf(')');
            if (close < open) return;
            meta = body.Substring(open + 1, close - open - 1);
            title = body.Substring(0, open).Trim();
        }

        static int ExtractImportance(string meta)
        {
            int idx = meta.IndexOf("重要度", StringComparison.Ordinal);
            if (idx < 0) return 1;
            string rest = meta.Substring(idx + 3).Trim();
            int n = 0;
            while (n < rest.Length && char.IsDigit(rest[n])) n++;
            if (n == 0) return 1;
            int v;
            if (!int.TryParse(rest.Substring(0, n), out v)) return 1;
            return Math.Min(5, Math.Max(1, v));
        }

        static string ExtractDeadline(string meta)
        {
            int idx = meta.IndexOf("截止", StringComparison.Ordinal);
            if (idx < 0) return "";
            string rest = meta.Substring(idx + 2).Trim();
            if (rest.Length < 10) return NormalizeDate(rest);
            return NormalizeDate(rest.Substring(0, 10));
        }

        static string ExtractRepeat(string meta)
        {
            if (meta.IndexOf("每天", StringComparison.Ordinal) >= 0) return RepeatMode.Daily;
            if (meta.IndexOf("每周", StringComparison.Ordinal) >= 0) return RepeatMode.Weekly;
            return RepeatMode.None;
        }

        /// <summary>只接受 yyyy-MM-dd，其他一律当没设。</summary>
        public static string NormalizeDate(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            DateTime d;
            if (DateTime.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out d))
                return d.ToString("yyyy-MM-dd");
            return "";
        }

        /// <summary>CSV 解析：支持引号、引号内的逗号与换行、"" 转义。</summary>
        public static List<List<string>> SplitCsv(string text)
        {
            List<List<string>> rows = new List<List<string>>();
            List<string> row = new List<string>();
            StringBuilder field = new StringBuilder();
            bool inQuotes = false;

            string src = text.Replace("\r\n", "\n").Replace("\r", "\n");
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < src.Length && src[i + 1] == '"') { field.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else field.Append(c);
                    continue;
                }

                if (c == '"') { inQuotes = true; continue; }
                if (c == ',') { row.Add(field.ToString()); field.Length = 0; continue; }
                if (c == '\n')
                {
                    row.Add(field.ToString());
                    field.Length = 0;
                    rows.Add(row);
                    row = new List<string>();
                    continue;
                }
                field.Append(c);
            }

            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row);
            }
            return rows;
        }
    }
}
