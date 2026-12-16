using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;
using Microsoft.Win32;

namespace FocusTodo
{
    /// <summary>一条组合键，比如 Ctrl+Alt+T。</summary>
    public sealed class HotkeyDef
    {
        public ModifierKeys Modifiers = ModifierKeys.Control | ModifierKeys.Alt;
        public Key Key = System.Windows.Input.Key.T;

        public bool IsEmpty
        {
            get { return Key == Key.None; }
        }

        public string Text
        {
            get
            {
                if (Key == Key.None) return "未设置";
                StringBuilder sb = new StringBuilder();
                if ((Modifiers & ModifierKeys.Control) != 0) sb.Append("Ctrl+");
                if ((Modifiers & ModifierKeys.Alt) != 0) sb.Append("Alt+");
                if ((Modifiers & ModifierKeys.Shift) != 0) sb.Append("Shift+");
                if ((Modifiers & ModifierKeys.Windows) != 0) sb.Append("Win+");
                sb.Append(KeyName(Key));
                return sb.ToString();
            }
        }

        static string KeyName(Key k)
        {
            if (k >= Key.D0 && k <= Key.D9) return ((char)('0' + (k - Key.D0))).ToString();
            if (k >= Key.NumPad0 && k <= Key.NumPad9) return "小键盘" + (k - Key.NumPad0).ToString();
            switch (k)
            {
                case Key.Return: return "Enter";
                case Key.Escape: return "Esc";
                case Key.Space: return "Space";
                case Key.Oem3: return "`";
                case Key.OemMinus: return "-";
                case Key.OemPlus: return "=";
                case Key.OemOpenBrackets: return "[";
                case Key.OemCloseBrackets: return "]";
                case Key.Oem5: return "\\";
                case Key.OemSemicolon: return ";";
                case Key.OemQuotes: return "'";
                case Key.OemComma: return ",";
                case Key.OemPeriod: return ".";
                case Key.OemQuestion: return "/";
            }
            return k.ToString();
        }

        public override string ToString() { return Text; }

        public static HotkeyDef Parse(string s)
        {
            HotkeyDef def = new HotkeyDef();
            if (string.IsNullOrEmpty(s) || s.Trim().Length == 0)
            {
                def.Key = Key.None;
                def.Modifiers = ModifierKeys.None;
                return def;
            }
            string[] parts = s.Split('+');
            ModifierKeys mods = ModifierKeys.None;
            Key key = Key.None;
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (p.Length == 0) continue;
                string low = p.ToLowerInvariant();
                if (low == "ctrl" || low == "control") mods |= ModifierKeys.Control;
                else if (low == "alt") mods |= ModifierKeys.Alt;
                else if (low == "shift") mods |= ModifierKeys.Shift;
                else if (low == "win" || low == "windows") mods |= ModifierKeys.Windows;
                else key = ParseKey(p);
            }
            def.Modifiers = mods;
            def.Key = key;
            return def;
        }

        static Key ParseKey(string token)
        {
            string t = token.Trim();
            if (t.Length == 1)
            {
                char c = char.ToUpperInvariant(t[0]);
                if (c >= 'A' && c <= 'Z') return (Key)Enum.Parse(typeof(Key), c.ToString());
                if (c >= '0' && c <= '9') return (Key)Enum.Parse(typeof(Key), "D" + c);
            }
            if (t.ToLowerInvariant() == "space") return Key.Space;
            if (t.ToLowerInvariant() == "enter") return Key.Return;
            if (t.ToLowerInvariant() == "esc") return Key.Escape;
            try
            {
                return (Key)Enum.Parse(typeof(Key), t, true);
            }
            catch { return Key.None; }
        }

        /// <summary>Win32 需要的修饰位：Alt=1 Ctrl=2 Shift=4 Win=8。</summary>
        public uint Win32Modifiers
        {
            get
            {
                uint m = 0;
                if ((Modifiers & ModifierKeys.Alt) != 0) m |= 1;
                if ((Modifiers & ModifierKeys.Control) != 0) m |= 2;
                if ((Modifiers & ModifierKeys.Shift) != 0) m |= 4;
                if ((Modifiers & ModifierKeys.Windows) != 0) m |= 8;
                return m;
            }
        }

        public uint Win32VirtualKey
        {
            get { return (uint)KeyInterop.VirtualKeyFromKey(Key); }
        }
    }

    /// <summary>全局快捷键注册（WM_HOTKEY）。</summary>
    public sealed class GlobalHotkey
    {
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public const int WM_HOTKEY = 0x0312;
        const int Id = 0x4A31;

        IntPtr _hwnd;
        bool _registered;

        public void Attach(IntPtr hwnd) { _hwnd = hwnd; }

        /// <summary>注册新的组合键；返回 false 表示被别的程序占用了。</summary>
        public bool Register(HotkeyDef def)
        {
            Unregister();
            if (def == null || def.IsEmpty || def.Win32VirtualKey == 0) return true;
            if (_hwnd == IntPtr.Zero) return false;
            bool ok = RegisterHotKey(_hwnd, Id, def.Win32Modifiers, def.Win32VirtualKey);
            _registered = ok;
            return ok;
        }

        public void Unregister()
        {
            if (_registered && _hwnd != IntPtr.Zero)
            {
                UnregisterHotKey(_hwnd, Id);
                _registered = false;
            }
        }

        public bool IsOurMessage(int msg) { return msg == WM_HOTKEY; }
    }

    /// <summary>鼠标位置与屏幕坐标（拖动窗口用，避免被"窗口跟着鼠标跑"带偏）。</summary>
    public static class CursorPos
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out POINT p);

        /// <summary>当前光标的屏幕坐标，换算成 DIP（与 Window.Left/Top 同一坐标系）。</summary>
        public static System.Windows.Point ScreenDip(System.Windows.Media.Visual v)
        {
            POINT p;
            if (!GetCursorPos(out p)) return new System.Windows.Point(0, 0);

            double sx = 1, sy = 1;
            try
            {
                System.Windows.PresentationSource src =
                    System.Windows.PresentationSource.FromVisual((System.Windows.Media.Visual)v);
                if (src != null && src.CompositionTarget != null)
                {
                    System.Windows.Media.Matrix m = src.CompositionTarget.TransformToDevice;
                    if (m.M11 > 0) sx = m.M11;
                    if (m.M22 > 0) sy = m.M22;
                }
            }
            catch { }

            return new System.Windows.Point(p.X / sx, p.Y / sy);
        }
    }

    /// <summary>
    /// 把窗口稳定地推到最前面。
    /// 管理员权限运行的程序调用 Activate() 经常抢不到前台（UIPI 限制），
    /// 所以用 AttachThreadInput 临时并入前台线程的输入队列再 SetForegroundWindow。
    /// </summary>
    public static class ForegroundHelper
    {
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr pid);

        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        static extern bool AttachThreadInput(uint attach, uint attachTo, bool fAttach);

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int cmd);

        public static void Take(System.Windows.Window w)
        {
            if (w == null) return;

            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;

            ShowWindow(hwnd, 5);            // SW_SHOW
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero && fg != hwnd)
                {
                    uint fgThread = GetWindowThreadProcessId(fg, IntPtr.Zero);
                    uint myThread = GetCurrentThreadId();
                    if (fgThread != myThread && fgThread != 0)
                    {
                        AttachThreadInput(fgThread, myThread, true);
                        SetForegroundWindow(hwnd);
                        AttachThreadInput(fgThread, myThread, false);
                    }
                    else
                    {
                        SetForegroundWindow(hwnd);
                    }
                }
                else
                {
                    SetForegroundWindow(hwnd);
                }
            }
            catch { }

            try { w.Activate(); } catch { }
        }
    }

    /// <summary>开机自启：写 HKCU 的 Run 项。</summary>
    /// <summary>启动项该做什么（由「用户意图」和「系统现状」推出）。</summary>
    public enum AutostartAction
    {
        None,     // 不用动
        Create,   // 确保/刷新计划任务
        Adopt     // 系统里有但设置是关 → 认下来
    }

    public static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "FocusTodo";
        public const string TaskName = "FocusTodo";

        public static string ExePath
        {
            get
            {
                try
                {
                    System.Reflection.Assembly a = System.Reflection.Assembly.GetEntryAssembly();
                    if (a != null) return a.Location;
                }
                catch { }
                return System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
            }
        }

        // ---------- 计划任务（登录时以最高权限启动，不弹 UAC） ----------

        /// <summary>创建计划任务的参数：登录触发 + 最高权限（highest）。</summary>
        public static string BuildCreateArgs(string exePath)
        {
            return "/create /tn \"" + TaskName + "\" /tr \"\\\"" + exePath + "\\\"\" " +
                   "/sc onlogon /rl highest /f";
        }

        public static string BuildDeleteArgs()
        {
            return "/delete /tn \"" + TaskName + "\" /f";
        }

        public static string BuildQueryArgs()
        {
            return "/query /tn \"" + TaskName + "\"";
        }

        static bool RunSchtasks(string args)
        {
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe", args);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    if (p == null) return false;
                    if (!p.WaitForExit(10000))
                    {
                        try { p.Kill(); } catch { }
                        return false;
                    }
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        public static bool TaskExists()
        {
            return RunSchtasks(BuildQueryArgs());
        }

        // ---------- 注册表启动项（兜底） ----------

        public static bool RunKeyExists()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    if (k == null) return false;
                    return k.GetValue(ValueName) != null;
                }
            }
            catch { return false; }
        }

        static void RemoveRunKey()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k != null) k.DeleteValue(ValueName, false);
                }
            }
            catch { }
        }

        static void WriteRunKey()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (k != null) k.SetValue(ValueName, "\"" + ExePath + "\"");
                }
            }
            catch { }
        }

        // ---------- 对外 ----------

        /// <summary>自测用：开机启动缺的应该是从「意图」推出的动作。</summary>
        public static AutostartAction Plan(bool intent, bool exists)
        {
            // 用户开着自启 → 确保任务存在（缺了就补，路径不对就刷新）
            if (intent) return AutostartAction.Create;
            // 用户关着但系统真有 → 认下来（避免"开关显示关、实际开机却会启动"的矛盾）
            if (exists) return AutostartAction.Adopt;
            return AutostartAction.None;
        }

        public static bool IsEnabled()
        {
            return TaskExists() || RunKeyExists();
        }

        /// <summary>
        /// 打开/关闭开机启动。优先用计划任务（最高权限、登录时不弹 UAC），
        /// 建不了再退回注册表启动项。返回给用户看的说明。
        /// </summary>
        public static bool Set(bool on, out string note)
        {
            note = null;

            if (on)
            {
                if (RunSchtasks(BuildCreateArgs(ExePath)))
                {
                    RemoveRunKey();
                    note = "已设为登录时以管理员权限自动启动（计划任务，登录不弹 UAC）";
                    return true;
                }

                WriteRunKey();
                note = "计划任务创建失败，已改用注册表启动项（登录时会弹一次 UAC）";
                return RunKeyExists();
            }

            RunSchtasks(BuildDeleteArgs());
            RemoveRunKey();
            note = "已取消开机自动启动";
            return !IsEnabled();
        }
    }
}
