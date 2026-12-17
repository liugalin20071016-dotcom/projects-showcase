using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GeekFan.App;

internal static class Theme
{
    public static bool TaskbarUsesDark => ReadPersonalize("SystemUsesLightTheme") == 0;

    /// <summary>
    /// The page's red-tinged theme, used while Lenovo's 极客 mode is on (the page reports it with "app.theme").
    /// </summary>
    public static bool Geek { get; set; }

    /// <summary>
    /// Matches --bg in the web UI so the title bar and page read as one surface. The board-style page is
    /// always dark, whatever the Windows app theme, so the window is too; in geek mode it is a dark red.
    /// </summary>
    public static Color PageBackground => Geek ? Color.FromArgb(17, 7, 9) : Color.FromArgb(10, 13, 18);

    public static void ApplyToWindow(IntPtr hwnd)
    {
        var dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        var background = PageBackground;
        var colorRef = background.R | background.G << 8 | background.B << 16;
        DwmSetWindowAttribute(hwnd, 35, ref colorRef, sizeof(int));
    }

    private static int ReadPersonalize(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue(name) is int value ? value : 1;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GeekFan";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
                key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --tray");
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
