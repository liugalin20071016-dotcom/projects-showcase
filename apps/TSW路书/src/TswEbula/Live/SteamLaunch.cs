// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TswEbula.Live;

/// <summary>
/// 给 Steam 里的 Train Sim World 加 / 查 启动选项 -HTTPAPI。
/// 启动选项存在 Steam\userdata\&lt;账号&gt;\config\localconfig.vdf 的
/// UserLocalConfigStore/Software/Valve/Steam/apps/&lt;appid&gt;/LaunchOptions。
/// Steam 运行时会把内存里的设置写回这个文件，所以改之前必须先退出 Steam。
/// 只做定点文本替换（不重排整个文件），改前在同目录留一份 .bak。
/// </summary>
public static class SteamLaunch
{
    public const string Flag = "-HTTPAPI";

    public sealed record Game(string AppId, string Name);
    public sealed record Status(string? SteamDir, Game? Game, string? ConfigFile, string? LaunchOptions, string Message)
    {
        public bool HasFlag => LaunchOptions != null && HasHttpApi(LaunchOptions);
    }

    public static string? SteamDir()
    {
        var p = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (string.IsNullOrWhiteSpace(p)) return null;
        p = p.Replace('/', '\\');
        return Directory.Exists(p) ? p : null;
    }

    public static bool SteamRunning() => Process.GetProcessesByName("steam").Length > 0;

    /// <summary>找已安装的 Train Sim World（优先编号最大的一代，比如 7）。</summary>
    public static Game? FindTsw(string steamDir)
    {
        var libs = new List<string> { steamDir };
        var lf = Path.Combine(steamDir, "steamapps", "libraryfolders.vdf");
        if (File.Exists(lf))
            foreach (Match m in Regex.Matches(File.ReadAllText(lf), "\"path\"\\s+\"([^\"]+)\""))
                libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        var found = new List<(Game G, int Gen)>();
        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var dir = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "appmanifest_*.acf"))
            {
                string text;
                try { text = File.ReadAllText(f); } catch { continue; }
                var name = Regex.Match(text, "\"name\"\\s+\"([^\"]*)\"").Groups[1].Value;
                if (!name.Contains("Train Sim World", StringComparison.OrdinalIgnoreCase)) continue;
                var id = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"").Groups[1].Value;
                var gen = Regex.Match(name, @"(\d+)\s*$");
                found.Add((new Game(id, name), gen.Success ? int.Parse(gen.Groups[1].Value) : 0));
            }
        }
        return found.OrderByDescending(x => x.Gen).Select(x => x.G).FirstOrDefault();
    }

    /// <summary>当前登录的账号的 localconfig.vdf（有多个账号时取最近改过的那个）。</summary>
    public static string? ConfigFile(string steamDir)
        => Directory.Exists(Path.Combine(steamDir, "userdata"))
            ? Directory.EnumerateDirectories(Path.Combine(steamDir, "userdata"))
                .Select(d => Path.Combine(d, "config", "localconfig.vdf"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault()
            : null;

    public static Status Check()
    {
        var steam = SteamDir();
        if (steam == null) return new(null, null, null, null, "没找到 Steam");
        var game = FindTsw(steam);
        if (game == null) return new(steam, null, null, null, "Steam 里没找到已安装的 Train Sim World");
        var cfg = ConfigFile(steam);
        if (cfg == null) return new(steam, game, null, null, "没找到 Steam 账号配置（先登录一次 Steam）");
        var opts = ReadLaunchOptions(File.ReadAllText(cfg), game.AppId);
        return new(steam, game, cfg, opts ?? "", HasHttpApi(opts ?? "")
            ? $"{game.Name}：已带 {Flag}"
            : $"{game.Name}：没带 {Flag}" + (string.IsNullOrEmpty(opts) ? "" : $"（现在是「{opts}」）"));
    }

    public static bool HasHttpApi(string opts)
        => opts.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(t => t.Equals(Flag, StringComparison.OrdinalIgnoreCase));

    // ================= 最小 VDF 定位（只认带引号的字符串和大括号） =================
    sealed record Tok(int Start, int End, string? Text, char Brace);   // Text != null：字符串；否则 Brace 为 '{' 或 '}'

    static List<Tok> Tokenize(string s)
    {
        var list = new List<Tok>();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '{' || c == '}') list.Add(new Tok(i, i + 1, null, c));
            else if (c == '"')
            {
                var sb = new StringBuilder(); int j = i + 1;
                for (; j < s.Length && s[j] != '"'; j++)
                {
                    if (s[j] == '\\' && j + 1 < s.Length) { sb.Append(s[j + 1]); j++; }
                    else sb.Append(s[j]);
                }
                list.Add(new Tok(i, j + 1, sb.ToString(), '\0'));
                i = j;
            }
            else if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
                while (i < s.Length && s[i] != '\n') i++;
        }
        return list;
    }

    /// <summary>找到 apps/&lt;appid&gt; 这个块：返回它的「{」和「}」的 token 下标。</summary>
    static (int Open, int Close)? FindAppBlock(List<Tok> t, string appId)
    {
        var path = new List<string>();
        string? pendingKey = null;
        for (int i = 0; i < t.Count; i++)
        {
            var k = t[i];
            if (k.Text != null)
            {
                if (pendingKey == null) pendingKey = k.Text;
                else pendingKey = null;   // key value 对
            }
            else if (k.Brace == '{')
            {
                path.Add(pendingKey ?? "");
                pendingKey = null;
                if (path.Count >= 2 && path[^1] == appId && path[^2].Equals("apps", StringComparison.OrdinalIgnoreCase)
                    && path.Any(p => p.Equals("Steam", StringComparison.OrdinalIgnoreCase)))
                {
                    int depth = 0;
                    for (int j = i; j < t.Count; j++)
                    {
                        if (t[j].Brace == '{') depth++;
                        else if (t[j].Brace == '}' && --depth == 0) return (i, j);
                    }
                    return null;
                }
            }
            else if (k.Brace == '}')
            {
                if (path.Count > 0) path.RemoveAt(path.Count - 1);
                pendingKey = null;
            }
        }
        return null;
    }

    public static string? ReadLaunchOptions(string vdf, string appId)
    {
        var t = Tokenize(vdf);
        if (FindAppBlock(t, appId) is not var (open, close)) return null;
        int depth = 0;
        for (int i = open + 1; i < close; i++)
        {
            if (t[i].Brace == '{') depth++;
            else if (t[i].Brace == '}') depth--;
            else if (depth == 0 && t[i].Text != null && t[i].Text!.Equals("LaunchOptions", StringComparison.OrdinalIgnoreCase)
                     && i + 1 < close && t[i + 1].Text != null)
                return t[i + 1].Text;
        }
        return null;
    }

    static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>
    /// 在 vdf 文本里给 appid 的启动选项加上（enable）或去掉 -HTTPAPI，返回新文本；
    /// 找不到这个游戏的块（从没在这台电脑上启动过）返回 null。
    /// </summary>
    public static string? EditLaunchOptions(string vdf, string appId, bool enable)
    {
        var t = Tokenize(vdf);
        if (FindAppBlock(t, appId) is not var (open, close)) return null;
        int depth = 0;
        for (int i = open + 1; i < close; i++)
        {
            if (t[i].Brace == '{') depth++;
            else if (t[i].Brace == '}') depth--;
            else if (depth == 0 && t[i].Text != null && t[i].Text!.Equals("LaunchOptions", StringComparison.OrdinalIgnoreCase)
                     && i + 1 < close && t[i + 1].Text != null)
            {
                var old = t[i + 1].Text!;
                var parts = old.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.Equals(Flag, StringComparison.OrdinalIgnoreCase)).ToList();
                if (enable) parts.Add(Flag);
                var val = string.Join(' ', parts);
                return vdf[..t[i + 1].Start] + "\"" + Esc(val) + "\"" + vdf[t[i + 1].End..];
            }
            else if (t[i].Text != null && i + 1 < close && t[i + 1].Text != null) i++;   // key-value：跳过 value
        }
        if (!enable) return vdf;
        // 没有 LaunchOptions 这一行：照块里的缩进插在「}」前面
        int closePos = t[close].Start;
        int lineStart = vdf.LastIndexOf('\n', closePos - 1) + 1;
        string indent = vdf[lineStart..closePos];
        string nl = vdf.Contains("\r\n") ? "\r\n" : "\n";
        return vdf[..lineStart] + indent + "\t\"LaunchOptions\"\t\t\"" + Flag + "\"" + nl + vdf[lineStart..];
    }

    /// <summary>写入 -HTTPAPI：调用前要确认 Steam 已退出。改前在同目录备份。</summary>
    public static string Apply(Status st)
    {
        if (st.ConfigFile == null || st.Game == null) return st.Message;
        if (SteamRunning()) return "Steam 还开着，没有改（Steam 退出时会把旧设置写回去）";
        var text = File.ReadAllText(st.ConfigFile);
        var edited = EditLaunchOptions(text, st.Game.AppId, true);
        if (edited == null) return $"配置里还没有 {st.Game.Name} 的记录：先在 Steam 里启动一次游戏再来";
        if (edited == text) return $"已经带 {Flag}，不用改";
        var bak = st.ConfigFile + $".tsw路书-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
        File.Copy(st.ConfigFile, bak);
        File.WriteAllText(st.ConfigFile, edited, new UTF8Encoding(false));
        return $"已写入 {Flag}（原文件备份为 {Path.GetFileName(bak)}）";
    }

    /// <summary>请 Steam 自己退出（steam.exe -shutdown），最多等 30 秒。</summary>
    public static bool ShutdownSteam(string steamDir)
    {
        var exe = Path.Combine(steamDir, "steam.exe");
        if (!File.Exists(exe)) return false;
        Process.Start(new ProcessStartInfo(exe, "-shutdown") { UseShellExecute = false })?.Dispose();
        for (int i = 0; i < 60 && SteamRunning(); i++) Thread.Sleep(500);
        return !SteamRunning();
    }

    /// <summary>通过 Steam 启动游戏并临时带上 -HTTPAPI（不改任何配置）。</summary>
    public static void LaunchWithApi(Status st)
    {
        if (st.SteamDir == null || st.Game == null) return;
        Process.Start(new ProcessStartInfo(Path.Combine(st.SteamDir, "steam.exe"), $"-applaunch {st.Game.AppId} {Flag}") { UseShellExecute = false })?.Dispose();
    }
}
