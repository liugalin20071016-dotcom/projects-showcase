using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace AudioSwitch;

/// <summary>%APPDATA%\AudioSwitch\settings.json。字段名就是 JSON 里的键，可以手改（改完重启工具生效）。</summary>
sealed class Settings
{
    /// <summary>切换时同时设为「默认通信设备」（微信、QQ、腾讯会议等通话软件用的那个）。</summary>
    public bool AlsoCommunications { get; set; } = true;

    /// <summary>不想出现在列表里的设备 ID（比如显示器自带的 HDMI 音频）。</summary>
    public List<string> Hidden { get; set; } = new();

    public bool HotkeysEnabled { get; set; } = true;
    public string HotkeyPanel { get; set; } = "Win+Alt+V";
    public string HotkeyNextOutput { get; set; } = "Win+Alt+O";
    public string HotkeyNextInput { get; set; } = "Win+Alt+I";

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioSwitch");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new Settings();
        }
        catch (Exception e) { Log.Write("读取设置失败：" + e.Message); }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, Pretty(new JavaScriptSerializer().Serialize(this)), new UTF8Encoding(false));
        }
        catch (Exception e) { Log.Write("保存设置失败：" + e.Message); }
    }

    // JavaScriptSerializer 只会输出一行；简单缩进一下方便手改
    static string Pretty(string json)
    {
        var sb = new StringBuilder();
        int indent = 0; bool str = false;
        foreach (char c in json)
        {
            if (c == '"' && (sb.Length == 0 || sb[sb.Length - 1] != '\\')) str = !str;
            if (str) { sb.Append(c); continue; }
            switch (c)
            {
                case '{': case '[': sb.Append(c).Append('\n').Append(' ', (++indent) * 2); break;
                case '}': case ']': sb.Append('\n').Append(' ', (--indent) * 2).Append(c); break;
                case ',': sb.Append(c).Append('\n').Append(' ', indent * 2); break;
                case ':': sb.Append(": "); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }
}

static class Log
{
    public static void Write(string msg)
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            var p = Path.Combine(Settings.Dir, "log.txt");
            if (File.Exists(p) && new FileInfo(p).Length > 256 * 1024) File.Delete(p);
            File.AppendAllText(p, DateTime.Now.ToString("MM-dd HH:mm:ss ") + msg + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }
}
