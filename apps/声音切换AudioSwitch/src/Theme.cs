using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace AudioSwitch;

/// <summary>跟随系统的浅色/深色（任务栏、弹出面板那一套）和强调色。</summary>
sealed class Theme
{
    public bool Dark;
    public Color Accent;

    /// <summary>forceDark 只给预览截图用。</summary>
    public static Theme Current(bool? forceDark = null)
    {
        var t = new Theme();
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            t.Dark = forceDark ?? (k?.GetValue("SystemUsesLightTheme") is int v && v == 0);
        // 和系统面板一样：浅色用 AccentDark1，深色用 AccentLight2
        t.Accent = t.Dark ? Color.FromRgb(0x99, 0xEB, 0xFF) : Color.FromRgb(0x00, 0x5F, 0xB8);
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
        {
            if (k?.GetValue("AccentPalette") is byte[] p && p.Length >= 32)
            {
                int i = (t.Dark ? 1 : 4) * 4;
                t.Accent = Color.FromRgb(p[i], p[i + 1], p[i + 2]);
            }
        }
        return t;
    }

    public bool SameAs(Theme o) => o.Dark == Dark && o.Accent == Accent;

    static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Color A(Color c, double alpha) => Color.FromArgb((byte)Math.Round(alpha * 255), c.R, c.G, c.B);
    static readonly Color Black = Colors.Black, White = Colors.White;

    /// <summary>写进窗口的资源字典，XAML 模板里用 DynamicResource 取。</summary>
    public void Apply(ResourceDictionary r)
    {
        var ink = Dark ? White : Black;
        r["Label"] = B(Dark ? White : A(Black, .89));
        r["Label2"] = B(Dark ? A(Color.FromRgb(235, 235, 245), .64) : A(Color.FromRgb(60, 60, 67), .70));
        r["Label3"] = B(Dark ? A(Color.FromRgb(235, 235, 245), .36) : A(Color.FromRgb(60, 60, 67), .42));
        r["Accent"] = B(Accent);
        r["Warn"] = B(Dark ? Color.FromRgb(0xFF, 0x9F, 0x0A) : Color.FromRgb(0xE0, 0x7C, 0x00));
        r["AccentFill"] =B(A(Accent, Dark ? .20 : .12));
        r["Card"] = B(Dark ? A(White, .055) : A(White, .72));
        r["CardStroke"] = B(Dark ? A(White, .06) : A(Black, .06));
        r["Hover"] = B(A(ink, Dark ? .07 : .045));
        r["Pressed"] = B(A(ink, Dark ? .04 : .03));
        r["Separator"] = B(Dark ? A(White, .10) : A(Black, .09));
        r["Track"] = B(Dark ? A(White, .26) : A(Black, .22));
        r["ThumbFill"] = B(Dark ? Color.FromRgb(0x45, 0x45, 0x45) : White);
        r["ThumbStroke"] = B(Dark ? A(White, .09) : A(Black, .10));
        r["FocusRing"] = B(Dark ? White : A(Black, .89));
        // 没有亚克力（截图预览、系统关了透明效果）时的底色
        r["Solid"] = B(Dark ? Color.FromRgb(0x2B, 0x2B, 0x2B) : Color.FromRgb(0xF3, 0xF3, 0xF3));
        r["OsdFill"] = B(Dark ? Color.FromArgb(0xF5, 0x2B, 0x2B, 0x2B) : Color.FromArgb(0xF7, 0xF9, 0xF9, 0xF9));
    }
}
