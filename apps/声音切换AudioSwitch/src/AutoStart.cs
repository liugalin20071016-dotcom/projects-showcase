using System;
using Microsoft.Win32;

namespace AudioSwitch;

/// <summary>开机自启：HKCU\...\Run 里的「AudioSwitch」一项（不需要管理员权限）。</summary>
static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "AudioSwitch";

    static string Command(string exe) => $"\"{exe}\" --tray";

    public static bool IsOn(string exe)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(Name) is string v && string.Equals(v, Command(exe), StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(string exe, bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(Name, Command(exe));
        else if (k.GetValue(Name) != null) k.DeleteValue(Name);
    }
}

/// <summary>
/// 新托盘图标 Windows 默认收进「^」里。资源管理器给每个托盘图标在 HKCU\Control Panel\NotifyIconSettings
/// 下记一项，IsPromoted=1 就是「显示在任务栏上」（和任务栏设置里那个开关是同一个值，改了立即生效）。
/// 只在还没有这个值时设成 1：用户之后自己在设置里关掉（写成 0），就不再动它。
/// </summary>
static class TrayPin
{
    const string Root = @"Control Panel\NotifyIconSettings";

    /// <summary>返回 true = 已找到本程序那一项（不管有没有改）；false = 资源管理器还没建这一项，稍后再试。</summary>
    public static bool EnsureShown(string exe)
    {
        using var root = Registry.CurrentUser.OpenSubKey(Root);
        if (root == null) return false;
        foreach (var name in root.GetSubKeyNames())
        {
            using var k = Registry.CurrentUser.OpenSubKey(Root + "\\" + name, writable: true);
            if (k?.GetValue("ExecutablePath") is not string path || !string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)) continue;
            if (k.GetValue("IsPromoted") == null)
            {
                k.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                Log.Write("托盘图标已设为显示在任务栏上");
            }
            return true;
        }
        return false;
    }
}
