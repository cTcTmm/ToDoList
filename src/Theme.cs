using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FocusTodo
{
    /// <summary>配色与字体令牌。深色 / 浅色两套，切换只换令牌，不改界面结构。</summary>
    public sealed class Theme
    {
        public bool Dark;

        public Brush WindowBg, Surface, SurfaceAlt, SurfaceHover;
        public Brush Border, BorderSoft;
        public Brush TextPrimary, TextSecondary, TextTertiary;
        public Brush Accent, AccentSoft, AccentStroke;
        public Brush Danger, Warning;
        public Brush Track, CircleStroke, ChipBg, PillActive;
        public Brush BackdropTop, BackdropBottom, BackdropGlow;

        public static readonly Color[] LevelColors = new Color[]
        {
            Color.FromRgb(0x6B, 0x76, 0x88), // 1 低
            Color.FromRgb(0x4E, 0x86, 0xE3), // 2 一般
            Color.FromRgb(0x2F, 0xAC, 0x8C), // 3 重要
            Color.FromRgb(0xE0, 0xA2, 0x3B), // 4 高
            Color.FromRgb(0xE5, 0x54, 0x4B)  // 5 紧急
        };

        public static readonly string[] LevelNames = new string[] { "低", "一般", "重要", "高", "紧急" };

        public static readonly FontFamily FontMain = new FontFamily("Microsoft YaHei UI, Segoe UI");
        public static readonly FontFamily FontIcon = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        public static Color LevelColor(int level)
        {
            if (level < 1) level = 1;
            if (level > 5) level = 5;
            return LevelColors[level - 1];
        }

        public static string LevelName(int level)
        {
            if (level < 1) level = 1;
            if (level > 5) level = 5;
            return LevelNames[level - 1];
        }

        public static Theme Create(bool dark)        {
            Theme t = new Theme();
            t.Dark = dark;
            if (dark)
            {
                t.WindowBg = B("#14171F");
                t.Surface = B("#1B2029");
                t.SurfaceAlt = B("#171B23");
                t.SurfaceHover = B("#222A37");
                t.Border = B("#262E3B");
                t.BorderSoft = B("#212836");
                t.TextPrimary = B("#E9EEF7");
                t.TextSecondary = B("#96A2B5");
                t.TextTertiary = B("#66717F");
                t.Accent = B("#5B8CFF");
                t.AccentSoft = B("#2A5B8CFF");
                t.AccentStroke = B("#3C5A8F");
                t.Danger = B("#E5544B");
                t.Warning = B("#E8AC52");
                t.Track = B("#2B3341");
                t.CircleStroke = B("#48556B");
                t.ChipBg = B("#1A202B");
                t.PillActive = B("#262F3E");
                t.BackdropTop = B("#0C0F15");
                t.BackdropBottom = B("#191F2B");
                t.BackdropGlow = B("#2A3550");
            }
            else
            {
                t.WindowBg = B("#F4F6FA");
                t.Surface = B("#FFFFFF");
                t.SurfaceAlt = B("#FBFCFE");
                t.SurfaceHover = B("#F1F4F9");
                t.Border = B("#E3E8EF");
                t.BorderSoft = B("#ECF0F5");
                t.TextPrimary = B("#161B24");
                t.TextSecondary = B("#5C6879");
                t.TextTertiary = B("#8B95A5");
                t.Accent = B("#3B6BF0");
                t.AccentSoft = B("#E9EFFF");
                t.AccentStroke = B("#C7D7FA");
                t.Danger = B("#D9433A");
                t.Warning = B("#B9770E");
                t.Track = B("#E4E9F1");
                t.CircleStroke = B("#C2CCDB");
                t.ChipBg = B("#EFF2F8");
                t.PillActive = B("#FFFFFF");
                t.BackdropTop = B("#EDF0F6");
                t.BackdropBottom = B("#D9E0EC");
                t.BackdropGlow = B("#FFFFFF");
            }
            return t;
        }

        /// <summary>#RRGGBB 或 #AARRGGBB 转冻结画刷。</summary>
        public static SolidColorBrush B(string hex)
        {
            string h = hex.TrimStart('#');
            byte a = 255, r, g, b;
            if (h.Length == 8)
            {
                a = Convert.ToByte(h.Substring(0, 2), 16);
                h = h.Substring(2);
            }
            r = Convert.ToByte(h.Substring(0, 2), 16);
            g = Convert.ToByte(h.Substring(2, 2), 16);
            b = Convert.ToByte(h.Substring(4, 2), 16);
            SolidColorBrush br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        public static SolidColorBrush FromColor(Color c)
        {
            SolidColorBrush br = new SolidColorBrush(c);
            br.Freeze();
            return br;
        }

        public static SolidColorBrush WithAlpha(Color c, byte alpha)
        {
            SolidColorBrush br = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            br.Freeze();
            return br;
        }

        /// <summary>读注册表判断系统当前是不是浅色（Win10/11 的"应用模式"）。</summary>
        public static bool SystemIsLight()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AppsUseLightTheme");
                        if (v is int) return (int)v != 0;
                    }
                }
            }
            catch { }
            return true;
        }

        /// <summary>system / dark / light -> 具体主题。</summary>
        public static Theme Resolve(string mode)
        {
            if (mode == "dark") return Create(true);
            if (mode == "light") return Create(false);
            return Create(!SystemIsLight());
        }

        public static string ModeName(string mode)
        {
            if (mode == "dark") return "深色";
            if (mode == "light") return "浅色";
            return "跟随系统";
        }
    }
}
