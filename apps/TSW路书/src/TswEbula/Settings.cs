// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TswEbula;

/// <summary>设置存在 exe 旁边的 settings.json（D 盘，随程序走）。</summary>
public sealed class Settings
{
    /// <summary>线路数据目录（EBuLa-Daten）。空 = 自动找。</summary>
    public string DataDir { get; set; } = "";
    /// <summary>TSW HTTP API 端口（游戏带 -HTTPAPI 启动时开的调试端口）。</summary>
    public int TswPort { get; set; } = 31270;
    public string TswHost { get; set; } = "127.0.0.1";
    /// <summary>手填的 CommAPIKey；空 = 从 KeyFile 读。</summary>
    public string ApiKey { get; set; } = "";
    /// <summary>CommAPIKey.txt 路径；空 = Documents\My Games\TrainSimWorld7\Saved\Config\CommAPIKey.txt</summary>
    public string KeyFile { get; set; } = "";
    public int PollMs { get; set; } = 200;
    /// <summary>连上 TSW 后自动匹配车次并切到 Ortung。</summary>
    public bool AutoMatch { get; set; } = true;
    /// <summary>启用多路融合定位（默认 true）；false 时切回原版 Ortung（GPS 位移累计 + 锚点吸附）。</summary>
    public bool UseFusion { get; set; } = true;
    public bool Night { get; set; }
    public bool Dark { get; set; }
    /// <summary>界面绘制方式：默认 WebView2，可切回 GDI+。</summary>
    public bool UseWebView { get; set; } = true;
    /// <summary>网页显示的样式：classic 经典 / slim 窄边框长条键 / modern 现代数字。旧版自绘只有经典。</summary>
    public string Style { get; set; } = "classic";
    /// <summary>窗口置顶（盖在游戏上面）。</summary>
    public bool TopMost { get; set; }
    /// <summary>界面语言：zh = 中文（默认），de = 原版德文。站名始终是德文原文。</summary>
    public string Lang { get; set; } = "zh";
    /// <summary>界面西文字体，默认 Cascadia Mono（和 PowerShell/终端一样）。</summary>
    public string FontName { get; set; } = "Cascadia Mono";
    /// <summary>中文字体，默认思源黑体 CN（常规 400 / 粗体 700 双真字重，与 Cascadia Mono 粗细匹配），没装退回鸿蒙黑体、微软雅黑。</summary>
    public string CjkFontName { get; set; } = "Source Han Sans CN";
    public int WinX { get; set; } = -1;
    public int WinY { get; set; } = -1;
    public int WinW { get; set; } = 1000;
    public int WinH { get; set; } = 820;

    [JsonIgnore] public string TswUrl => $"http://{TswHost}:{TswPort}/";

    [JsonIgnore] public string FilePath { get; private set; } = "";

    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Settings Load()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "settings.json");
        Settings s;
        try { s = File.Exists(file) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(file)) ?? new() : new(); }
        catch { s = new(); }
        s.FilePath = file;
        return s;
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Opt)); } catch { }
    }

    public string ResolveDataDir()
    {
        if (!string.IsNullOrWhiteSpace(DataDir)) return DataDir;
        // 数据不随程序分发：默认在 exe 旁边的「数据」文件夹找，其次桌面上的 EBuLa-Daten；都没有就在设置里指定
        string[] guesses =
        [
            Path.Combine(AppContext.BaseDirectory, "数据", "线路库"),
            Path.Combine(AppContext.BaseDirectory, "数据", "EBuLa-Daten"),
            Path.Combine(AppContext.BaseDirectory, "EBuLa-Daten"),
        ];
        var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "EBuLa-Daten");
        return guesses.FirstOrDefault(HasReadableRoutes) ?? FindNearby()
            ?? (HasReadableRoutes(desktop) ? desktop : guesses[1]);
    }

    /// <summary>
    /// 程序包和数据包分开解压时（比如「全部解压缩」各自建了一个文件夹），
    /// 在 exe 所在文件夹和上一级里往下找 3 层，找名叫「线路库」或「EBuLa-Daten」且能读的文件夹。
    /// </summary>
    static string? FindNearby()
    {
        string baseDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var roots = new[] { baseDir, Path.GetDirectoryName(baseDir) }.Where(d => d != null).Cast<string>();
        foreach (var want in new[] { "线路库", "EBuLa-Daten" })
            foreach (var root in roots)
            {
                var hit = Search(root, want, 3);
                if (hit != null) return hit;
            }
        return null;

        static string? Search(string dir, string want, int depth)
        {
            if (depth <= 0) return null;
            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch { return null; }
            foreach (var s in subs)
                if (Path.GetFileName(s).Equals(want, StringComparison.OrdinalIgnoreCase) && HasReadableRoutes(s)) return s;
            foreach (var s in subs)
            {
                var name = Path.GetFileName(s);
                if (name.StartsWith('.') || name.Equals("WebView2", StringComparison.OrdinalIgnoreCase)) continue;
                var hit = Search(s, want, depth - 1);
                if (hit != null) return hit;
            }
            return null;
        }
    }

    static bool HasReadableRoutes(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        try
        {
            foreach (var f in Directory.GetFiles(dir, "*.json"))
            {
                var name = Path.GetFileName(f);
                if (name.Equals("tracks-list.json", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("冲突.json", StringComparison.OrdinalIgnoreCase)) continue;
                if (!name.Contains('_')) continue;
                try
                {
                    using var fs = File.Open(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    if (fs.ReadByte() >= 0) return true;
                }
                catch { }
            }
        }
        catch { }
        return false;
    }

    public string ResolveKeyFile() => !string.IsNullOrWhiteSpace(KeyFile) ? KeyFile :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "TrainSimWorld7", "Saved", "Config", "CommAPIKey.txt");
}
