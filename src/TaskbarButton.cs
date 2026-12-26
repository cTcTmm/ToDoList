using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;

namespace FocusTodo
{
    /// <summary>
    /// 找到本程序在任务栏上的按钮矩形（屏幕物理像素）。
    /// .NET Framework 自带的 UIAutomationClient 和旧 COM 支持看不到 Win11 的 XAML 任务栏按钮；
    /// 这里交给可用的 PowerShell 7（现代 UIAutomation）在独立进程中查询，查不到时上层回退到屏幕下沿。
    /// 结果按 程序+当前屏幕 缓存，窗口显示/激活时后台刷新，避免每次最小化都等待查询。
    /// </summary>
    internal static class TaskbarButton
    {
        const int QueryTimeoutMs = 3000;
        static readonly object CacheLock = new object();
        static readonly object QueryLock = new object();
        static Rect _cached = Rect.Empty;
        static string _cachedKey = "";
        static Rect _testBounds = Rect.Empty;
        static int _refreshBusy;
        static bool _pwshResolved;
        static string _pwshPath;

        /// <summary>自测用：注入一个确定的任务栏按钮矩形，不依赖当前桌面的真实任务栏。</summary>
        internal static void SetTestBounds(Rect bounds)
        {
            lock (CacheLock)
            {
                _testBounds = bounds;
                _cached = Rect.Empty;
                _cachedKey = "";
            }
        }

        public static bool TryGetBounds(string exePath, string windowTitle, Rectangle preferredScreen, out Rect bounds)
        {
            if (TryGetCached(exePath, windowTitle, preferredScreen, out bounds)) return true;

            Rect fresh;
            if (QueryNow(exePath, windowTitle, preferredScreen, true, out fresh))
            {
                Store(MakeKey(exePath, windowTitle, preferredScreen), fresh);
                bounds = fresh;
                return true;
            }
            bounds = Rect.Empty;
            return false;
        }

        /// <summary>
        /// 只看缓存（以及自测注入的矩形），绝不启动查询、不等待后台线程。
        /// 最小化是 WM_SYSCOMMAND 的同步处理，绝不能在这里等 PowerShell：
        /// 查询依赖任务栏 UI 线程响应，在 UI 线程上同步等它会互相卡住直到超时，
        /// 窗口会冻住好几秒才突然收起，看起来像闪了一下或卡死。
        /// </summary>
        public static bool TryGetCached(string exePath, string windowTitle, Rectangle preferredScreen, out Rect bounds)
        {
            string key = MakeKey(exePath, windowTitle, preferredScreen);
            lock (CacheLock)
            {
                if (!_testBounds.IsEmpty)
                {
                    bounds = _testBounds;
                    return true;
                }
                if (key == _cachedKey && !_cached.IsEmpty)
                {
                    bounds = _cached;
                    return true;
                }
            }
            bounds = Rect.Empty;
            return false;
        }

        /// <summary>后台刷新任务栏按钮位置；force=false 时已有当前屏幕缓存就不重复查询。</summary>
        public static void RequestRefresh(string exePath, string windowTitle, Rectangle preferredScreen, bool force)
        {
            string key = MakeKey(exePath, windowTitle, preferredScreen);
            lock (CacheLock)
            {
                if (!_testBounds.IsEmpty) return;
                if (!force && key == _cachedKey && !_cached.IsEmpty) return;
            }
            if (Interlocked.CompareExchange(ref _refreshBusy, 1, 0) != 0) return;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Rect fresh;
                    if (QueryNow(exePath, windowTitle, preferredScreen, false, out fresh)) Store(key, fresh);
                }
                finally { Interlocked.Exchange(ref _refreshBusy, 0); }
            });
        }

        static void Store(string key, Rect bounds)
        {
            lock (CacheLock)
            {
                if (!_testBounds.IsEmpty) return;
                _cachedKey = key;
                _cached = bounds;
            }
        }

        static string MakeKey(string exePath, string title, Rectangle screen)
        {
            return (exePath ?? "") + "|" + (title ?? "") + "|" + screen.Left + "," + screen.Top + "," +
                screen.Width + "," + screen.Height;
        }

        static bool QueryNow(string exePath, string windowTitle, Rectangle preferredScreen, bool allowCache, out Rect bounds)
        {
            bounds = Rect.Empty;
            lock (QueryLock)
            {
                if (allowCache)
                {
                    string key = MakeKey(exePath, windowTitle, preferredScreen);
                    lock (CacheLock)
                    {
                        if (!_testBounds.IsEmpty) { bounds = _testBounds; return true; }
                        if (key == _cachedKey && !_cached.IsEmpty) { bounds = _cached; return true; }
                    }
                }

                string pwsh = FindPowerShell();
                if (pwsh == null) return false;

                // 子进程用文件回传结果，不依赖 stdout 管道；优先放在 exe 同目录（单文件绿色运行）。
                string tempDir = Path.GetDirectoryName(typeof(TaskbarButton).Assembly.Location);
                if (string.IsNullOrEmpty(tempDir)) tempDir = Path.GetTempPath();
                string outPath = Path.Combine(tempDir,
                    "FocusTodo-uia-" + Process.GetCurrentProcess().Id + "-" + Guid.NewGuid().ToString("N") + ".txt");
                Process process = null;
                try
                {
                    string script = BuildScript(exePath, windowTitle, preferredScreen, outPath);
                    string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                    ProcessStartInfo info = new ProcessStartInfo();
                    info.FileName = pwsh;
                    info.Arguments = "-NoLogo -NoProfile -NonInteractive -EncodedCommand " + encoded;
                    info.UseShellExecute = false;
                    info.CreateNoWindow = true;
                    info.WindowStyle = ProcessWindowStyle.Hidden;
                    process = Process.Start(info);
                    if (process == null) return false;
                    if (!process.WaitForExit(QueryTimeoutMs))
                    {
                        try { process.Kill(); } catch { }
                        return false;
                    }
                    if (!File.Exists(outPath)) return false;
                    string text = File.ReadAllText(outPath).Trim();
                    string[] parts = text.Split(',');
                    if (parts.Length != 4) return false;
                    double left, top, width, height;
                    if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out left) ||
                        !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out top) ||
                        !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out width) ||
                        !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out height))
                        return false;
                    if (width <= 1 || height <= 1) return false;
                    bounds = new Rect(left, top, width, height);
                    return true;
                }
                catch { return false; }
                finally
                {
                    if (process != null)
                    {
                        try { process.Dispose(); } catch { }
                    }
                    try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
                }
            }
        }

        static string FindPowerShell()
        {
            if (_pwshResolved) return _pwshPath;
            _pwshResolved = true;
            try
            {
                string psHome = Environment.GetEnvironmentVariable("PSHOME");
                if (!string.IsNullOrEmpty(psHome))
                {
                    string candidate = Path.Combine(psHome, "pwsh.exe");
                    if (File.Exists(candidate)) { _pwshPath = candidate; return candidate; }
                }
                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                foreach (string folder in new string[] { "7", "7-preview" })
                {
                    string candidate = Path.Combine(Path.Combine(programFiles, "PowerShell"), folder, "pwsh.exe");
                    if (File.Exists(candidate)) { _pwshPath = candidate; return candidate; }
                }
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string alias = Path.Combine(Path.Combine(local, "Microsoft\\WindowsApps"), "pwsh.exe");
                if (File.Exists(alias)) { _pwshPath = alias; return alias; }
            }
            catch { }
            return _pwshPath;
        }

        static string Quote(string value)
        {
            return "'" + (value ?? "").Replace("'", "''") + "'";
        }

        static string BuildScript(string exePath, string title, Rectangle screen, string outPath)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder ps = new StringBuilder();
            ps.AppendLine("$ErrorActionPreference = 'Stop'");
            ps.AppendLine("try {");
            ps.AppendLine("Add-Type -AssemblyName UIAutomationClient");
            ps.AppendLine("Add-Type -AssemblyName UIAutomationTypes");
            ps.AppendLine("$exe = " + Quote(exePath));
            ps.AppendLine("$title = " + Quote(title));
            ps.AppendLine("$pref = @(" + screen.Left.ToString(inv) + "," + screen.Top.ToString(inv) + "," +
                screen.Right.ToString(inv) + "," + screen.Bottom.ToString(inv) + ")");
            ps.AppendLine("$out = " + Quote(outPath));
            ps.AppendLine("$inv = [Globalization.CultureInfo]::InvariantCulture");
            ps.AppendLine("$fallback = ''");
            ps.AppendLine("$root = [System.Windows.Automation.AutomationElement]::RootElement");
            ps.AppendLine("$tops = $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)");
            ps.AppendLine("foreach ($top in $tops) {");
            ps.AppendLine("  $cls = $top.Current.ClassName");
            ps.AppendLine("  if (($cls -ne 'Shell_TrayWnd') -and ($cls -ne 'Shell_SecondaryTrayWnd')) { continue }");
            ps.AppendLine("  $all = $top.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)");
            ps.AppendLine("  foreach ($b in $all) {");
            ps.AppendLine("    $id = $b.Current.AutomationId");
            ps.AppendLine("    $name = $b.Current.Name");
            ps.AppendLine("    $match = ($id -eq ('Appid: ' + $exe)) -or ($name -eq $title)");
            ps.AppendLine("    if ((-not $match) -and (-not [string]::IsNullOrEmpty($name))) { $match = $name.StartsWith($title + ' - ') }");
            ps.AppendLine("    if (-not $match) { continue }");
            ps.AppendLine("    $r = $b.Current.BoundingRectangle");
            ps.AppendLine("    if ($r.IsEmpty -or $r.Width -le 1 -or $r.Height -le 1) { continue }");
            ps.AppendLine("    $cx = $r.Left + $r.Width / 2");
            ps.AppendLine("    $cy = $r.Top + $r.Height / 2");
            ps.AppendLine("    $line = ([double]$r.Left).ToString($inv) + ',' + ([double]$r.Top).ToString($inv) + ',' + ([double]$r.Width).ToString($inv) + ',' + ([double]$r.Height).ToString($inv)");
            ps.AppendLine("    if (($cx -ge $pref[0]) -and ($cx -le $pref[2]) -and ($cy -ge $pref[1]) -and ($cy -le $pref[3])) { [IO.File]::WriteAllText($out, $line); exit 0 }");
            ps.AppendLine("    if ([string]::IsNullOrEmpty($fallback)) { $fallback = $line }");
            ps.AppendLine("  }");
            ps.AppendLine("}");
            ps.AppendLine("if (-not [string]::IsNullOrEmpty($fallback)) { [IO.File]::WriteAllText($out, $fallback) }");
            ps.AppendLine("} catch { }");
            return ps.ToString();
        }
    }
}
