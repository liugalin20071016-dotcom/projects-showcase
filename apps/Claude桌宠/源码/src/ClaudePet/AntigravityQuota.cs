#if !FAMILY
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace ClaudePet;

/// <summary>
/// Antigravity 的额度：只问本机正在运行的 Antigravity language_server（只连 127.0.0.1）。
///
/// 怎么找到它：
/// 1. 按进程名找活着的 language_server（Antigravity 桌面版）/ agy（命令行版）进程。
/// 2. 读它的命令行（NtQueryInformationProcess 的 ProcessCommandLineInformation，系统直接给，不读它的内存）：
///    旧版本把 --csrf_token、--https_server_port 写在命令行里；--app_data_dir 告诉我们它的数据目录名。
/// 3. 现在的版本（2.x，hub 架构）故意不把校验码放命令行（放在子进程环境变量里，我们不读环境变量），
///    但 language_server 自己会在 %USERPROFILE%\.gemini\&lt;数据目录&gt;\daemon\hub_&lt;端口&gt;.json 写一份"发现文件"
///    （pid、httpsPort、httpPort、csrfToken），给本机的客户端找它用。只认 pid 对得上、还活着的那份。
/// 4. 发请求前再查一次系统 TCP 表：这个端口确实是这个 pid 在本机监听，校验码才发过去。
///
/// 问什么：Connect 协议（JSON），POST https://127.0.0.1:端口/exa.language_server_pb.LanguageServerService/…，
/// 头里带 x-codeium-csrf-token（和 Antigravity 自己的主进程一样，证书是它内置的自签证书，只对环回地址放行）。
/// - 先问 RetrieveUserQuotaSummary：按模型分组，每组几个额度桶，桶上写着窗口（5 小时 / 每周…）、剩余比例、重置时间。
/// - 不支持或没数据就退回 GetUserStatus：每个模型一个 quotaInfo（剩余比例、重置时间），没写窗口，按重置时间远近推断。
///
/// 不碰：Google 账号的登录令牌 / OAuth 凭据、别的进程的内存和环境变量。
/// 校验码只在这一次请求里放在局部变量中，不存字段、不落盘、不写日志、不打印。返回里的邮箱、名字之类一概不取。
/// </summary>
internal static class AntigravityQuota
{
    internal enum WinKind { Short, Long, Unknown }

    /// <summary>一个额度桶（或一组共用额度的模型）。</summary>
    internal sealed class Item
    {
        public required string Label;          // 模型组 / 模型名
        public string? Window;                 // 原文里的窗口说明（可能没有）
        public WinKind Kind;
        public double Remain;                  // 0..1
        public DateTimeOffset? Resets;
    }

    internal sealed class Result
    {
        public List<Item> Items = new();
        public string? Error;
        public string Via = "";                // "summary" / "models"
        public string App = "";                // "桌面版" / "命令行"
    }

    private sealed class Conn
    {
        public int Pid, HttpsPort, HttpPort;
        public string Csrf = "";
        public string App = "";
    }

    // 只连 127.0.0.1：ConnectCallback 无论 URL 写什么都连环回地址；自签证书只在这条连接上放行；不走系统代理
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        ConnectTimeout = TimeSpan.FromSeconds(3),
        ConnectCallback = async (ctx, ct) =>
        {
            var sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await sock.ConnectAsync(new IPEndPoint(IPAddress.Loopback, ctx.DnsEndPoint.Port), ct); return new NetworkStream(sock, ownsSocket: true); }
            catch { sock.Dispose(); throw; }
        },
        SslOptions = new System.Net.Security.SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true },
    })
    { Timeout = TimeSpan.FromSeconds(10) };

    private const string Svc = "/exa.language_server_pb.LanguageServerService/";
    private static long _summaryBadUntil;      // RetrieveUserQuotaSummary 不好使：这段时间直接问 GetUserStatus
    private static int _summaryBadPid;

    /// <summary>有没有活着的 Antigravity language_server（只看进程名，很便宜，没开时用来低频探测）。</summary>
    public static bool AnyRunning()
    {
        foreach (var n in ProcNames)
        {
            var ps = Process.GetProcessesByName(n);
            bool any = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            if (any) return true;
        }
        return false;
    }

    private static readonly string[] ProcNames = { "language_server", "agy" };

    public static async Task<Result> Read()
    {
        var res = new Result();
        Conn? c;
        try { c = Find(out var why); if (c == null) { res.Error = why; return res; } }
        catch { res.Error = "找 Antigravity 本地接口时出错"; return res; }
        return await ReadFrom(c, res);
    }

    /// <summary>
    /// 给 AntigravityStatus 用：照同样的规矩（只认 pid 对得上的发现文件、端口确实是它在本机监听）找到 language_server，
    /// 把一个"调用接口"的函数交给 work，用完立刻清掉校验码。找不到返回 null。校验码不出这个函数、不存字段、不落盘。
    /// </summary>
    internal static async Task<T?> WithServer<T>(Func<Func<string, string, Task<(HttpStatusCode code, string? body)>>, Task<T>> work) where T : class?
    {
        Conn? c;
        try { c = Find(out _); } catch { return null; }
        if (c == null) return null;
        try { return await work((m, json) => Call(c, m, json)); }
        finally { c.Csrf = ""; }
    }

    private static async Task<Result> ReadFrom(Conn c, Result res)
    {
        res.App = c.App;
        try
        {
            bool trySummary = !(c.Pid == _summaryBadPid && Environment.TickCount64 < _summaryBadUntil);
            if (trySummary)
            {
                var (code, body) = await Call(c, "RetrieveUserQuotaSummary", "{\"request\":{},\"forceRefresh\":false}");
                if (code == HttpStatusCode.OK && body != null && ParseSummary(body, res.Items) && res.Items.Count > 0) { res.Via = "summary"; return res; }
                if (code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { res.Error = Denied; return res; }
                res.Items.Clear();
                _summaryBadPid = c.Pid; _summaryBadUntil = Environment.TickCount64 + 30 * 60_000;   // 半小时后再试一次
            }
            {
                var (code, body) = await Call(c, "GetUserStatus", "{\"metadata\":{\"ideName\":\"antigravity\",\"extensionName\":\"antigravity\",\"locale\":\"zh-cn\"}}");
                if (code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { res.Error = Denied; return res; }
                if (code != HttpStatusCode.OK || body == null) { res.Error = $"Antigravity 本地接口没给数据（HTTP {(int)code}{ConnectMsg(body)}）"; return res; }
                if (!ParseUserStatus(body, res.Items, out var err)) { res.Error = err; return res; }
                res.Via = "models";
                return res;
            }
        }
        catch (TaskCanceledException) { res.Error = "Antigravity 本地接口没响应（超时）"; }
        catch (HttpRequestException) { res.Error = "连不上 Antigravity 本地接口（可能正在启动或刚退出）"; }
        catch { res.Error = "读取 Antigravity 额度失败"; }
        finally { c.Csrf = ""; }
        return res;
    }

    private const string Denied = "Antigravity 本地接口拒绝了请求（校验码对不上，多半刚重启，稍后会再试）";

    private static string ConnectMsg(string? body)
    {
        // Connect 协议的错误体：{"code":"unauthenticated","message":"..."}，只取 code，不带原文（原文可能很长）
        if (body == null) return "";
        try
        {
            using var d = JsonDocument.Parse(body);
            if (d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String)
                return "，" + c.GetString();
        }
        catch { }
        return "";
    }

    private static async Task<(HttpStatusCode, string?)> Call(Conn c, string method, string json)
    {
        // 先走 HTTPS 端口（Antigravity 自己就这么连）；传输层失败（不是 HTTP 状态码）再试 HTTP 端口
        HttpRequestException? last = null;
        foreach (var (scheme, port) in new[] { ("https", c.HttpsPort), ("http", c.HttpPort) })
        {
            if (port <= 0) continue;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{scheme}://127.0.0.1:{port}{Svc}{method}")
                { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                req.Headers.TryAddWithoutValidation("connect-protocol-version", "1");
                req.Headers.TryAddWithoutValidation("x-codeium-csrf-token", c.Csrf);
                using var resp = await Http.SendAsync(req);
                var body = await resp.Content.ReadAsStringAsync();
                if (body.Length > 4 * 1024 * 1024) body = "";
                return (resp.StatusCode, body);
            }
            catch (HttpRequestException ex) { last = ex; }
        }
        throw last ?? new HttpRequestException("no port");
    }

    // ---------------- 找本机的 language_server ----------------

    private static Conn? Find(out string why)
    {
        var live = new List<(int pid, string name)>();
        foreach (var n in ProcNames)
            foreach (var p in Process.GetProcessesByName(n)) { live.Add((p.Id, n)); p.Dispose(); }
        if (live.Count == 0) { why = "Antigravity 没开（没找到它的 language_server 进程）"; return null; }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var gem = Path.Combine(home, ".gemini");
        var cands = new List<Conn>();
        foreach (var (pid, name) in live)
        {
            string? cmd = CommandLine(pid);
            string appDir = Arg(cmd, "--app_data_dir") ?? "";
            string app = name == "agy" || appDir.EndsWith("-cli", StringComparison.OrdinalIgnoreCase) ? "命令行" : "桌面版";
            var listen = ListeningPorts(pid);
            // 旧版本：校验码直接在命令行里
            var tok = Arg(cmd, "--csrf_token");
            if (!string.IsNullOrEmpty(tok))
            {
                int hp = int.TryParse(Arg(cmd, "--https_server_port") ?? Arg(cmd, "--server_port"), out var v) ? v : 0;
                int port = hp > 0 && listen.Contains(hp) ? hp : listen.Count > 0 ? listen.Min() : 0;
                if (port > 0) cands.Add(new Conn { Pid = pid, HttpsPort = port, Csrf = tok, App = app });
                continue;
            }
            // 现在的版本：language_server 自己写的发现文件
            var dirs = new List<string>();
            if (appDir.Length > 0 && appDir.IndexOfAny(Path.GetInvalidFileNameChars()) < 0) dirs.Add(Path.Combine(gem, appDir, "daemon"));
            dirs.Add(Path.Combine(gem, "antigravity", "daemon"));
            dirs.Add(Path.Combine(gem, "antigravity-cli", "daemon"));
            var c = FromDiscovery(dirs.Distinct(StringComparer.OrdinalIgnoreCase), pid, listen);
            if (c != null) { c.App = app; cands.Add(c); }
        }
        if (cands.Count == 0)
        {
            why = "找到了 Antigravity 的 language_server，但读不到它的本地端口和校验码（可能是 Antigravity 更新后换了方式）";
            return null;
        }
        why = "";
        // 桌面版优先（命令行版可能登的是另一个号）
        var pick = cands.FirstOrDefault(x => x.App == "桌面版") ?? cands[0];
        foreach (var x in cands) if (x != pick) x.Csrf = "";
        return pick;
    }

    private static Conn? FromDiscovery(IEnumerable<string> dirs, int pid, HashSet<int> listen)
    {
        foreach (var d in dirs)
        {
            if (!Directory.Exists(d)) continue;
            // 端口重启会变：按修改时间从新到旧，只认 pid 对得上的
            foreach (var f in new DirectoryInfo(d).EnumerateFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(64))
            {
                if (f.Length > 4096 || !(f.Name.StartsWith("hub_") || f.Name.StartsWith("ls_"))) continue;
                try
                {
                    using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var doc = JsonDocument.Parse(fs);
                    var r = doc.RootElement;
                    if (r.ValueKind != JsonValueKind.Object) continue;
                    if (!r.TryGetProperty("pid", out var p) || p.ValueKind != JsonValueKind.Number || p.GetInt32() != pid) continue;
                    int hs = r.TryGetProperty("httpsPort", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 0;
                    int h = r.TryGetProperty("httpPort", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt32() : 0;
                    var tok = r.TryGetProperty("csrfToken", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                    if (string.IsNullOrEmpty(tok)) continue;
                    // 端口必须正是这个进程在本机监听的，才把校验码发过去
                    if (!listen.Contains(hs)) hs = 0;
                    if (!listen.Contains(h)) h = 0;
                    if (hs == 0 && h == 0) continue;
                    return new Conn { Pid = pid, HttpsPort = hs, HttpPort = h, Csrf = tok };
                }
                catch { }
            }
        }
        return null;
    }

    /// <summary>取命令行里某个参数的值：支持 "--name value" 和 "--name=value"。</summary>
    private static string? Arg(string? cmd, string name)
    {
        if (string.IsNullOrEmpty(cmd)) return null;
        var parts = SplitArgs(cmd);
        for (int i = 0; i < parts.Count; i++)
        {
            var a = parts[i];
            if (a == name && i + 1 < parts.Count) return parts[i + 1];
            if (a.StartsWith(name + "=", StringComparison.Ordinal)) return a[(name.Length + 1)..];
        }
        return null;
    }

    private static List<string> SplitArgs(string s)
    {
        var list = new List<string>(); var sb = new StringBuilder(); bool q = false;
        foreach (var ch in s)
        {
            if (ch == '"') { q = !q; continue; }
            if (!q && char.IsWhiteSpace(ch)) { if (sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); } continue; }
            sb.Append(ch);
        }
        if (sb.Length > 0) list.Add(sb.ToString());
        return list;
    }

    // ---------------- 解析 ----------------

    /// <summary>RetrieveUserQuotaSummary：{response:{groups:[{displayName,buckets:[…]}],buckets:[…]}}</summary>
    internal static bool ParseSummary(string body, List<Item> items)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return false;
            if (r.TryGetProperty("response", out var inner) && inner.ValueKind == JsonValueKind.Object) r = inner;
            if (r.TryGetProperty("groups", out var gs) && gs.ValueKind == JsonValueKind.Array)
                foreach (var g in gs.EnumerateArray())
                {
                    if (g.ValueKind != JsonValueKind.Object) continue;
                    var gname = S(g, "displayName") ?? S(g, "description");
                    if (g.TryGetProperty("buckets", out var bs) && bs.ValueKind == JsonValueKind.Array)
                        foreach (var b in bs.EnumerateArray()) AddBucket(b, gname, items);
                }
            if (r.TryGetProperty("buckets", out var top) && top.ValueKind == JsonValueKind.Array)
                foreach (var b in top.EnumerateArray()) AddBucket(b, null, items);
            return true;
        }
        catch { return false; }
    }

    private static void AddBucket(JsonElement b, string? group, List<Item> items)
    {
        if (b.ValueKind != JsonValueKind.Object) return;
        if (b.TryGetProperty("disabled", out var dis) && dis.ValueKind == JsonValueKind.True) return;
        var reset = Ts(b, "resetTime");
        bool hasFrac = b.TryGetProperty("remainingFraction", out var rf) && rf.ValueKind == JsonValueKind.Number;
        // proto3 的 JSON 里 0 会被省掉：桶在、带重置时间或剩余量、却没有比例，就是用完了
        if (!hasFrac && reset == null && !b.TryGetProperty("remainingAmount", out _)) return;
        double frac = hasFrac ? rf.GetDouble() : 0;
        if (double.IsNaN(frac)) return;
        var bname = S(b, "displayName");
        var win = S(b, "window") ?? S(b, "refreshWindowLabel");
        var label = group ?? bname ?? S(b, "bucketId") ?? "额度";
        var kind = Classify(win, bname, S(b, "description"), reset);
        items.Add(new Item { Label = label, Window = win ?? (group != null ? bname : null), Kind = kind, Remain = Math.Clamp(frac, 0, 1), Resets = reset });
    }

    /// <summary>GetUserStatus：userStatus.cascadeModelConfigData.clientModelConfigs[].{label,quotaInfo{remainingFraction,resetTime}}</summary>
    internal static bool ParseUserStatus(string body, List<Item> items, out string? err)
    {
        err = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("userStatus", out var us) || us.ValueKind != JsonValueKind.Object)
            { err = "Antigravity 返回里没有用户状态（可能还没登录）"; return false; }
            if (!us.TryGetProperty("cascadeModelConfigData", out var cm) || cm.ValueKind != JsonValueKind.Object
                || !cm.TryGetProperty("clientModelConfigs", out var cfgs) || cfgs.ValueKind != JsonValueKind.Array)
            { err = "Antigravity 返回里没有模型额度（可能还没登录，或者接口格式变了）"; return false; }
            var raw = new List<Item>();
            foreach (var m in cfgs.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object) continue;
                if (m.TryGetProperty("disabled", out var dis) && dis.ValueKind == JsonValueKind.True) continue;
                if (!m.TryGetProperty("quotaInfo", out var qi) || qi.ValueKind != JsonValueKind.Object) continue;
                var reset = Ts(qi, "resetTime");
                bool hasFrac = qi.TryGetProperty("remainingFraction", out var rf) && rf.ValueKind == JsonValueKind.Number;
                if (!hasFrac && reset == null) continue;
                double frac = hasFrac ? rf.GetDouble() : 0;   // 用完时 remainingFraction 会被省掉
                var label = S(m, "label") ?? S(m, "modelId") ?? "模型";
                raw.Add(new Item { Label = label, Kind = Classify(null, null, null, reset), Remain = Math.Clamp(frac, 0, 1), Resets = reset });
            }
            // 共用一份额度的模型（剩余和重置时间都一样）合成一行
            foreach (var g in raw.GroupBy(x => (Math.Round(x.Remain, 4), x.Resets?.ToUnixTimeSeconds() / 60)))
            {
                var f = g.First();
                items.Add(new Item { Label = JoinLabels(g.Select(x => x.Label).Distinct().ToList()), Kind = f.Kind, Remain = f.Remain, Resets = f.Resets });
            }
            if (items.Count == 0) { err = "Antigravity 返回里没有额度数据（可能还没登录）"; return false; }
            return true;
        }
        catch (JsonException) { err = "Antigravity 返回的格式认不出"; return false; }
    }

    /// <summary>"Gemini 3 Pro (High)" + "Gemini 3 Pro (Low)" → "Gemini 3 Pro (High / Low)"；前缀不同就用 " / " 连起来。</summary>
    private static string JoinLabels(List<string> ls)
    {
        if (ls.Count == 1) return ls[0];
        var m = ls.Select(x => System.Text.RegularExpressions.Regex.Match(x, @"^(.*?)\s*\(([^()]*)\)$")).ToList();
        if (m.All(x => x.Success) && m.Select(x => x.Groups[1].Value).Distinct().Count() == 1)
            return $"{m[0].Groups[1].Value} ({string.Join(" / ", m.Select(x => x.Groups[2].Value))})";
        return string.Join(" / ", ls);
    }

    /// <summary>给小窗看的窗口名：原文写了就翻成中文（5 小时 / 每周 / 每天），没写就按归类写"短周期 / 长周期"。</summary>
    internal static string WindowText(Item it)
    {
        var t = (it.Window ?? "").ToLowerInvariant();
        var m = System.Text.RegularExpressions.Regex.Match(t, @"(\d+(?:\.\d+)?)\s*(?:h\b|hr|hrs|hour|hours|小时|-hour|_hour)");
        if (m.Success) return m.Groups[1].Value + " 小时";
        if (t.Contains("week") || t.Contains("7d") || t.Contains("7 day") || t.Contains("周")) return "每周";
        if (t.Contains("day") || t.Contains("天")) return "每天";
        if (t.Contains("month") || t.Contains("月")) return "每月";
        if (t.Contains("five")) return "5 小时";
        return it.Kind switch { WinKind.Short => "短周期", WinKind.Long => "长周期", _ => "窗口不明" };
    }

    /// <summary>
    /// 窗口归类：先看文字（5h / hour / 小时 → 短窗口；week / 7d / 周 / day → 长窗口），
    /// 没写就按重置时间：12 小时内重置算短窗口（5 小时那种），更远算长窗口（每周那种），连重置时间都没有就是"不明"。
    /// </summary>
    internal static WinKind Classify(string? window, string? name, string? desc, DateTimeOffset? reset)
    {
        var t = $"{window} {name} {desc}".ToLowerInvariant();
        if (t.Trim().Length > 0)
        {
            if (t.Contains("week") || t.Contains("7d") || t.Contains("7 day") || t.Contains("7-day") || t.Contains("周") || t.Contains("seven_day")) return WinKind.Long;
            var m = System.Text.RegularExpressions.Regex.Match(t, @"(\d+(?:\.\d+)?)\s*(?:h\b|hr|hrs|hour|hours|小时|-hour|_hour)");
            if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var hrs))
                return hrs <= 12 ? WinKind.Short : WinKind.Long;
            if (t.Contains("five_hour") || t.Contains("five hour") || t.Contains("minute")) return WinKind.Short;
            if (t.Contains("day") || t.Contains("daily") || t.Contains("天") || t.Contains("month")) return WinKind.Long;
        }
        if (reset is { } r)
        {
            var left = r - DateTimeOffset.Now;
            return left <= TimeSpan.FromHours(12) ? WinKind.Short : WinKind.Long;
        }
        return WinKind.Unknown;
    }

    private static string? S(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static DateTimeOffset? Ts(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    // ---------------- 系统接口：命令行、TCP 监听表 ----------------

    /// <summary>进程命令行（系统按句柄直接返回，不读目标进程内存）。拿不到返回 null。</summary>
    private static string? CommandLine(int pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            int len = 4096;
            for (int tries = 0; tries < 3; tries++)
            {
                IntPtr buf = Marshal.AllocHGlobal(len);
                try
                {
                    int st = NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, len, out int need);
                    if (st == STATUS_INFO_LENGTH_MISMATCH || st == STATUS_BUFFER_TOO_SMALL || st == STATUS_BUFFER_OVERFLOW) { len = Math.Max(need, len * 2); continue; }
                    if (st != 0) return null;
                    var us = Marshal.PtrToStructure<UNICODE_STRING>(buf);
                    if (us.Buffer == IntPtr.Zero || us.Length == 0) return null;
                    return Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return null;
        }
        catch { return null; }
        finally { CloseHandle(h); }
    }

    /// <summary>这个进程在 127.0.0.1 / 0.0.0.0 上监听的 TCP 端口（IPv4）。</summary>
    private static HashSet<int> ListeningPorts(int pid)
    {
        var set = new HashSet<int>();
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2 /*AF_INET*/, TCP_TABLE_OWNER_PID_LISTENER, 0);
        if (size <= 0) return set;
        for (int tries = 0; tries < 3; tries++)
        {
            size += 4096;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                int ret = GetExtendedTcpTable(buf, ref size, false, 2, TCP_TABLE_OWNER_PID_LISTENER, 0);
                if (ret == 122 /*ERROR_INSUFFICIENT_BUFFER*/) continue;
                if (ret != 0) return set;
                int n = Marshal.ReadInt32(buf);
                int rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
                for (int i = 0; i < n; i++)
                {
                    var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(buf + 4 + i * rowSize);
                    if (row.owningPid != pid) continue;
                    uint addr = row.localAddr;   // 网络字节序
                    bool loopOrAny = addr == 0 || (addr & 0xFF) == 127;
                    if (!loopOrAny) continue;
                    int port = (int)(((row.localPort & 0xFF) << 8) | ((row.localPort >> 8) & 0xFF));
                    set.Add(port);
                }
                return set;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return set;
    }

    private const int PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ProcessCommandLineInformation = 60;
    private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004), STATUS_BUFFER_TOO_SMALL = unchecked((int)0xC0000023), STATUS_BUFFER_OVERFLOW = unchecked((int)0x80000005);
    private const int TCP_TABLE_OWNER_PID_LISTENER = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING { public ushort Length, MaximumLength; public IntPtr Buffer; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID { public uint state, localAddr, localPort, remoteAddr, remotePort; public int owningPid; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr info, int len, out int retLen);
    [DllImport("iphlpapi.dll")] private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);
}
#endif
