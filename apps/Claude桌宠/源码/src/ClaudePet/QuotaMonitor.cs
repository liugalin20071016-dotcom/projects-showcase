#if !FAMILY
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudePet;

/// <summary>
/// AI 额度（自用版才有）：每个 AI 一个圆环，外圈 = 5 小时额度剩余，内圈 = 本周额度剩余。
/// - Claude A（大号）：读 D:\Agent\claude-A\config\.credentials.json（claude-a.cmd 那份专给桌宠用的登录），查 api/oauth/usage。
///   快过期时桌宠自己续期 —— 只续这一份，续期请求只发给 Anthropic 的 OAuth 令牌端点，新令牌按 Claude Code 的格式原子写回。
///   令牌读不到 / 续不上时，退回读桌面 app 自己记的 plan-usage-history.json（只有已用%，没有重置时间）。
/// - Claude B：读 claude-B 的 .credentials.json，查 usage。不续期（那份是 claude-b 自己在用的）。
/// - Codex：读 ~/.codex/sessions 最新会话记录里的 rate_limits，文件一变就读，不联网。
/// - Antigravity：只问本机正在运行的 Antigravity language_server（127.0.0.1，见 AntigravityQuota.cs）。额度按模型分组，
///   外圈 = 5 小时那类短窗口里剩得最少的一组，内圈 = 每周那类长窗口里剩得最少的一组；没开 / 读不到时是灰色"?"。
/// 及时：Claude 约 4 分钟查一次；状态端口收到「干完活 / 空闲」、悬停小窗打开时数据旧了、解锁屏幕时，提前查一次（每个来源至少隔 90 秒）。
/// 准确：超过 10 分钟没刷新上算「旧数据」，圆环变灰、小窗标出来；过了重置时间按回满算，小窗标「推算」。
/// 令牌只在内存里用，不写日志。读取全在后台线程，不碰渲染循环。返回格式变了就降级成"?"，不崩。
/// </summary>
internal sealed class QuotaMonitor : IDisposable
{
    internal sealed class Win
    {
        public double Used;               // 已用百分比 0..100
        public DateTimeOffset? Resets;
        public bool ResetPassed(DateTimeOffset now) => Resets is { } r && now >= r;
        public double Remain(DateTimeOffset now) => ResetPassed(now) ? 100 : Math.Clamp(100 - Used, 0, 100);
    }

    internal sealed class Source
    {
        public required string Name, Letter, Color, Kind;   // Kind: claude / codex / antigravity
        public string? Path;                                  // Claude：凭据文件；Codex：sessions 目录
        public bool Renew;                                    // 只有 A：快过期时桌宠自己续期
        public bool DesktopFallback;                          // 只有 A：读不到时退回桌面 app 的记录
        public string? Missing, Expired;                      // 没登录 / 令牌过期时提示怎么办
        public Win? H5, Wk;                                   // 最近一次读到的
        public DateTimeOffset? Updated;                       // 数据本身的时间（Claude = 查询时刻；桌面 app 记录 = 那条样本的时间；Codex = 会话记录里那条的时间）
        public DateTimeOffset? ReadOk;                        // 最近一次成功读到的时刻（本机时钟）
        public string? Via;                                   // null = 正常来源；"desktop" = 来自桌面 app 记录
        public string? Error;                                 // 最近一次失败的原因；null = 正常
        public long NextAt;                                   // 下次读取（TickCount64）
        public long LastAt;                                   // 上次读取开始（TickCount64）
        public int Fails;                                     // 连续失败次数（退避用）
        public string? HotFile;                               // Codex：刚变过的会话文件
        // 续期状态（只有 A）
        public bool Relogin;                                  // 续期被拒（refresh token 失效），要重新登录
        public DateTime ReloginFileTime;                      // 被拒时凭据文件的修改时间；文件变了（重新登录过）就再试
        public long RenewRetryAt;                             // 续期网络失败后，下次再试的时间
        public Pending? Held;                                 // 续期成功但没写回文件：新令牌先留在内存里，下次再写（旧 refresh token 多半已经作废）
        public bool ForceRenewOnce;                           // 调试：环境变量 CLAUDEPET_RENEW_TEST=1 时启动后先续期一次，用来实测续期 + 写回
        // Antigravity
        public List<AntigravityQuota.Item>? AgItems;          // 最近一次读到的各组额度（没开时留着给小窗看"上次读到"）
        public AntigravityQuota.Item? AgOuter, AgInner;       // 外圈 / 内圈取的是哪一组
        public string? AgVia, AgApp;                          // summary / models；桌面版 / 命令行
        public bool AgOff;                                    // 没开（没找到 language_server）
    }

    internal sealed class Pending
    {
        public required string Access, Refresh, Base;         // Base = 文件里还留着的旧 refresh token
        public long ExpiresAt, RefreshExpiresAt;
        public string? Scope;
    }

    public readonly List<Source> Sources;
    public event Action? Changed;

    /// <summary>超过这么久没刷新上，就算旧数据（圆环变灰、小窗提示）。桌面 app 大约 15 分钟才记一条，给它放宽一点。</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10), DesktopStaleAfter = TimeSpan.FromMinutes(25);

    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10), UseCookies = false, AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(20) };
    private readonly System.Threading.Timer _timer;
    private FileSystemWatcher? _codexWatch;
    private int _busy;
    private readonly object _lock = new();
    // Claude 常规 4 分钟一次（10 分钟算旧，中间能容一次失败）；事件触发的提前刷新，同一来源至少隔 90 秒；Codex 靠文件变化，2 分钟兜底扫一次
    private const long ClaudeEvery = 4 * 60_000, ClaudeMinGap = 90_000, CodexEvery = 2 * 60_000, CodexMinGap = 3_000;
    // Antigravity：开着时 3 分钟问一次本机接口；没开时每 30 秒看一眼进程在不在（只枚举进程名，不发请求）
    private const long AgEvery = 3 * 60_000, AgOffEvery = 30_000, AgMinGap = 15_000;

    // Claude Code 自己用的 OAuth 参数（续期只发给这个端点）
    private const string TokenUrl = "https://platform.claude.com/v1/oauth/token";
    private const string ClientId = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";
    private static readonly TimeSpan RenewAhead = TimeSpan.FromMinutes(15);
    private const string ReloginHint = @"请重新运行 D:\Agent\claude-A\claude-a.cmd auth login，用大号登录";

    /// <param name="pathA">Claude A（大号）的 .credentials.json；null = D:\Agent\claude-A\config\.credentials.json。</param>
    public QuotaMonitor(string? pathA = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // 注意：~/.claude 是命令行 claude 用的小号，不是 A 号，不要再指回去
        Sources = new()
        {
            new() { Name = "Claude A（大号）", Letter = "A", Color = "#e8673c", Kind = "claude", Renew = true, DesktopFallback = true,
                    Path = string.IsNullOrWhiteSpace(pathA) ? @"D:\Agent\claude-A\config\.credentials.json" : pathA,
                    Missing = @"大号还没接上：运行一次 D:\Agent\claude-A\claude-a.cmd auth login，用大号登录（见 说明.md）",
                    Expired = ReloginHint },
            new() { Name = "Claude B", Letter = "B", Color = "#b388ff", Kind = "claude", Path = @"D:\Agent\claude-B\config\.credentials.json",
                    Missing = "没找到登录信息（.credentials.json）", Expired = "等 claude-b 下次用时自己续期（桌宠不续期这份）" },
            new() { Name = "Codex", Letter = "X", Color = "#4cc9f0", Kind = "codex", Path = System.IO.Path.Combine(home, ".codex", "sessions") },
            new() { Name = "Antigravity", Letter = "G", Color = "#3ddc97", Kind = "antigravity" },
        };
        // 启动后错开一点：Codex 马上读，两个 Claude 隔几秒
        long now = Environment.TickCount64;
        Sources[0].NextAt = now + 2000; Sources[1].NextAt = now + 5000; Sources[2].NextAt = now + 500; Sources[3].NextAt = now + 3000;
        Sources[0].ForceRenewOnce = Environment.GetEnvironmentVariable("CLAUDEPET_RENEW_TEST") == "1";
        WatchCodex(Sources[2]);
        _timer = new System.Threading.Timer(_ => Poll(), null, 500, 1000);
    }

    /// <summary>托盘"立刻刷新额度"用：清掉等待时间，下一轮马上读。</summary>
    public void RefreshNow()
    {
        lock (_lock) foreach (var s in Sources) { s.NextAt = 0; s.RenewRetryAt = 0; }
    }

    /// <summary>某个 Claude Code 会话干完活 / 空闲了：过几秒查一次 Claude 额度（同一来源至少隔 90 秒，连着来的只算一次）。</summary>
    public void Nudge()
    {
        lock (_lock) foreach (var s in Sources) if (s.Kind == "claude") Soon(s, 4000, ClaudeMinGap);
    }

    /// <summary>悬停小窗刚打开：这个圆环的数据旧了就当场刷新一次。</summary>
    public void TipOpened(int i)
    {
        if (i < 0 || i >= Sources.Count) return;
        var s = Sources[i];
        lock (_lock)
        {
            if (s.Kind == "codex") { Soon(s, 0, CodexMinGap); return; }
            if (s.Kind == "antigravity") { if (s.Error != null || s.ReadOk is not { } r || DateTimeOffset.Now - r > TimeSpan.FromMinutes(1)) Soon(s, 0, AgMinGap); return; }
            // 查询结果超过 1 分钟、或者现在是桌面 app 的记录 / 出错状态，就算旧
            bool old = s.Via != null || s.Error != null || s.ReadOk is not { } ok || DateTimeOffset.Now - ok > TimeSpan.FromMinutes(1);
            if (old) Soon(s, 0, 30_000);
        }
    }

    /// <summary>把下一次读取提前到 delay 毫秒后，但和上次读取至少隔 minGap。只会提前，不会推后。</summary>
    private static void Soon(Source s, long delay, long minGap)
    {
        long now = Environment.TickCount64;
        long at = Math.Max(now + delay, s.LastAt + minGap);
        if (at < s.NextAt) s.NextAt = at;
    }

    private void WatchCodex(Source s)
    {
        try
        {
            if (!Directory.Exists(s.Path)) return;
            _codexWatch = new FileSystemWatcher(s.Path!, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                InternalBufferSize = 16 * 1024,
            };
            FileSystemEventHandler on = (_, e) => { lock (_lock) { s.HotFile = e.FullPath; Soon(s, 800, CodexMinGap); } };
            _codexWatch.Changed += on;
            _codexWatch.Created += on;
            _codexWatch.Renamed += (_, e) => { lock (_lock) { s.HotFile = e.FullPath; Soon(s, 800, CodexMinGap); } };
            _codexWatch.Error += (_, _) => { lock (_lock) Soon(s, 0, CodexMinGap); };
            _codexWatch.EnableRaisingEvents = true;
        }
        catch { _codexWatch?.Dispose(); _codexWatch = null; }
    }

    private async void Poll()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            bool changed = false;
            foreach (var s in Sources)
            {
                long now = Environment.TickCount64;
                lock (_lock)
                {
                    if (now < s.NextAt) continue;
                    s.LastAt = now;
                    s.NextAt = long.MaxValue;   // 读的过程中来的提前请求，读完后照样生效
                }
                bool ok;
                try { ok = s.Kind == "codex" ? ReadCodex(s) : s.Kind == "antigravity" ? await ReadAntigravity(s) : await ReadClaude(s); }
                catch { s.Error = "读取失败"; ok = false; }
                s.Fails = ok ? 0 : Math.Min(s.Fails + 1, 10);
                if (ok) s.ReadOk = DateTimeOffset.Now;
                long next = s.Kind == "codex" ? CodexEvery
                          : s.Kind == "antigravity" ? (ok ? AgEvery : s.AgOff ? AgOffEvery : Math.Min(AgEvery, 30_000L << Math.Min(s.Fails - 1, 3)))
                          : ok ? ClaudeEvery
                          : Math.Min(5 * 60_000, 60_000L << Math.Min(s.Fails - 1, 3));   // 失败：1、2、4、5 分钟后重试
                if (s.Kind == "claude" && s.Error?.StartsWith("查询太频繁") == true) next = Math.Max(next, 5 * 60_000);
                lock (_lock) s.NextAt = Math.Min(s.NextAt, Environment.TickCount64 + next);
                changed = true;
            }
            if (changed) Changed?.Invoke();
        }
        catch { }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    // ---------------- Claude ----------------

    private sealed class Cred
    {
        public JsonNode? Root;
        public string? Access, Refresh, Org;
        public string? FileRefresh;                           // 文件里实际写着的 refresh token（Refresh 可能被内存里的新令牌顶替）
        public long ExpiresAt;
        public string[] Scopes = Array.Empty<string>();
        public DateTime FileTime;
    }

    private static Cred? LoadCred(string path)
    {
        var c = new Cred { FileTime = File.GetLastWriteTimeUtc(path) };
        c.Root = JsonNode.Parse(File.ReadAllBytes(path));
        if (c.Root?["claudeAiOauth"] is not JsonObject o) return null;
        c.Access = Str(o["accessToken"]);
        c.Refresh = c.FileRefresh = Str(o["refreshToken"]);
        c.Org = Str(o["organizationUuid"]);
        if (o["expiresAt"] is JsonValue ev && ev.TryGetValue<long>(out var ex)) c.ExpiresAt = ex;
        else if (o["expiresAt"] is JsonValue ed && ed.TryGetValue<double>(out var exd)) c.ExpiresAt = (long)exd;
        if (o["scopes"] is JsonArray sa) c.Scopes = sa.Select(Str).Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).ToArray();
        return c;
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private async Task<bool> ReadClaude(Source s)
    {
        string? why = null;   // 这次没查到的原因
        Cred? c = null;
        try
        {
            if (!File.Exists(s.Path)) why = s.Missing ?? "没找到登录信息（.credentials.json）";
            else if ((c = LoadCred(s.Path!)) == null || string.IsNullOrEmpty(c.Access)) why = "登录信息里没有 OAuth 令牌";
            else
            {
                // 上次续期成功却没写回文件：文件里还是旧令牌（多半已作废），先用内存里的新令牌，顺手再写一次
                if (s.Held is { } held)
                {
                    if (c.FileRefresh == held.Base)
                    {
                        c.Access = held.Access; c.Refresh = held.Refresh; c.ExpiresAt = held.ExpiresAt;
                        try { if (WriteBack(s.Path!, held.Base, held) != WriteResult.Failed) s.Held = null; } catch { }
                        if (s.Held == null) c.FileRefresh = held.Refresh;
                    }
                    else s.Held = null;   // 文件已经换过（重新登录了，或 claude-a.cmd 自己续过）：以文件为准
                }
                var exp = DateTimeOffset.FromUnixTimeMilliseconds(c.ExpiresAt);
                string? token = c.Access;
                bool renewed = false;
                bool force = s.ForceRenewOnce; s.ForceRenewOnce = false;
                // 只有 A：快过期（或已过期）就先续期
                if (s.Renew && c.ExpiresAt > 0 && (force || exp - DateTimeOffset.Now < RenewAhead))
                {
                    var (t, err) = await Renew(s, c);
                    if (t != null) { token = t; renewed = true; }
                    else if (exp <= DateTimeOffset.Now) { why = err; goto Failed; }
                }
                else if (c.ExpiresAt > 0 && exp <= DateTimeOffset.Now)
                {
                    why = $"令牌已过期（{exp.LocalDateTime:MM-dd HH:mm}），{s.Expired}";
                    goto Failed;
                }

                var (code, body) = await Usage(token!);
                if (code is HttpStatusCode.Unauthorized && s.Renew && !renewed && c.Refresh != null)
                {
                    // 令牌没到期却被拒（比如被别处续期顶掉了）：续一次再查
                    var (t, err) = await Renew(s, c);
                    if (t == null) { why = err; goto Failed; }
                    (code, body) = await Usage(t);
                }
                token = null;
                if (code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { why = "令牌无效或已过期，" + s.Expired; goto Failed; }
                if (code == HttpStatusCode.TooManyRequests) { why = "查询太频繁，被限流了，过几分钟再试"; goto Failed; }
                if (code != HttpStatusCode.OK || body == null) { why = $"查询失败（HTTP {(int)code}）"; goto Failed; }

                // 返回格式变了（缺字段、类型不对）就降级成"?"，不沿用旧数
                Win? h5 = null, wk = null;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        h5 = ClaudeWin(doc.RootElement, "five_hour");
                        wk = ClaudeWin(doc.RootElement, "seven_day");
                    }
                }
                catch (JsonException) { }
                s.H5 = h5; s.Wk = wk; s.Via = null;
                s.Updated = DateTimeOffset.Now;
                s.Error = h5 == null && wk == null ? "返回里认不出额度数据（接口格式可能变了）" : null;
                return s.Error == null;
            }
        }
        catch (TaskCanceledException) { why = "查询超时"; }
        catch (HttpRequestException) { why = "连不上 api.anthropic.com"; }
        catch (IOException) { why = "读不了登录文件"; }
        catch (UnauthorizedAccessException) { why = "读不了登录文件"; }
        catch (JsonException) { why = "登录文件格式不对"; }
        catch { why = "读取失败"; }

    Failed:
        s.Error = why;
        // A：令牌这条路走不通，看看桌面 app 自己记的用量（只有已用%，没有重置时间）
        if (s.DesktopFallback && TryDesktop(c?.Org, out var dh, out var dw, out var dt)
            && (s.Updated is not { } u || dt > u || s.Via == "desktop"))
        {
            s.H5 = dh; s.Wk = dw; s.Updated = dt; s.Via = "desktop";
        }
        return false;
    }

    private static async Task<(HttpStatusCode code, string? body)> Usage(string token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        req.Headers.TryAddWithoutValidation("User-Agent", "ClaudePet/1.0");
        using var resp = await Http.SendAsync(req);
        if (resp.StatusCode != HttpStatusCode.OK) return (resp.StatusCode, null);
        return (resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    private static Win? ClaudeWin(JsonElement r, string name)
    {
        if (!r.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object) return null;
        if (!w.TryGetProperty("utilization", out var u) || u.ValueKind != JsonValueKind.Number) return null;
        double used = u.GetDouble();
        if (double.IsNaN(used) || used < 0 || used > 1000) return null;
        var win = new Win { Used = used };
        if (w.TryGetProperty("resets_at", out var ra) && ra.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(ra.GetString(), out var t)) win.Resets = t;
        return win;
    }

    // ---------------- A 的续期 ----------------

    /// <summary>
    /// 用 refresh token 换新令牌，按 Claude Code 的格式写回 claude-A 的 .credentials.json（只改令牌、过期时间、权限这几个字段，其余原样保留；
    /// 先写临时文件再整体替换，不会写坏一半）。返回新的 access token；失败返回 null 和原因。令牌不写日志。
    /// </summary>
    private static async Task<(string? token, string? err)> Renew(Source s, Cred c)
    {
        if (!s.Renew || s.Path == null) return (null, s.Expired);
        if (string.IsNullOrEmpty(c.Refresh)) return (null, "登录信息里没有 refresh token，" + ReloginHint);
        // 之前被拒过、文件也没变（没重新登录）：不再白试
        if (s.Relogin && c.FileTime == s.ReloginFileTime) return (null, "续期被拒（登录已失效），" + ReloginHint);
        if (Environment.TickCount64 < s.RenewRetryAt) return (null, "续期暂时失败，稍后桌宠会再试；一直不行就" + ReloginHint);

        string? access = null, refresh = null, scope = null;
        long expiresIn = 0, refreshExpiresIn = 0;
        try
        {
            foreach (bool withScope in new[] { true, false })
            {
                var body = new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = c.Refresh!,
                    ["client_id"] = ClientId,
                };
                if (withScope && c.Scopes.Length > 0) body["scope"] = string.Join(' ', c.Scopes);
                using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
                { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
                req.Headers.TryAddWithoutValidation("User-Agent", "ClaudePet/1.0");
                using var resp = await Http.SendAsync(req);
                var text = await resp.Content.ReadAsStringAsync();
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(text);
                    var r = doc.RootElement;
                    access = r.TryGetProperty("access_token", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
                    refresh = r.TryGetProperty("refresh_token", out var rt) && rt.ValueKind == JsonValueKind.String ? rt.GetString() : null;
                    scope = r.TryGetProperty("scope", out var sc) && sc.ValueKind == JsonValueKind.String ? sc.GetString() : null;
                    if (r.TryGetProperty("expires_in", out var ei) && ei.ValueKind == JsonValueKind.Number) expiresIn = (long)ei.GetDouble();
                    if (r.TryGetProperty("refresh_token_expires_in", out var rei) && rei.ValueKind == JsonValueKind.Number) refreshExpiresIn = (long)rei.GetDouble();
                    break;
                }
                string? oerr = null;
                try { using var ed = JsonDocument.Parse(text); if (ed.RootElement.TryGetProperty("error", out var ee) && ee.ValueKind == JsonValueKind.String) oerr = ee.GetString(); } catch { }
                if (oerr == "invalid_scope" && withScope) continue;      // 不认这些权限：不带 scope 再试一次
                if (oerr is "invalid_grant" or "unauthorized_client" || resp.StatusCode is HttpStatusCode.Unauthorized)
                {
                    s.Relogin = true; s.ReloginFileTime = c.FileTime;
                    return (null, "续期被拒（登录已失效），" + ReloginHint);
                }
                s.RenewRetryAt = Environment.TickCount64 + 5 * 60_000;
                return (null, $"续期失败（HTTP {(int)resp.StatusCode}），稍后再试；一直不行就" + ReloginHint);
            }
        }
        catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException)
        {
            s.RenewRetryAt = Environment.TickCount64 + 2 * 60_000;
            return (null, "续期时连不上 Anthropic，稍后再试");
        }
        catch (JsonException)
        {
            s.RenewRetryAt = Environment.TickCount64 + 5 * 60_000;
            return (null, "续期返回的格式认不出，稍后再试；一直不行就" + ReloginHint);
        }
        if (string.IsNullOrEmpty(access) || expiresIn <= 0)
        {
            s.RenewRetryAt = Environment.TickCount64 + 5 * 60_000;
            return (null, "续期返回里没有新令牌，稍后再试；一直不行就" + ReloginHint);
        }

        s.Relogin = false; s.RenewRetryAt = 0;
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var p = new Pending
        {
            Access = access!, Refresh = refresh ?? c.Refresh!, Base = c.FileRefresh ?? "",
            ExpiresAt = nowMs + expiresIn * 1000, RefreshExpiresAt = refreshExpiresIn > 0 ? nowMs + refreshExpiresIn * 1000 : 0, Scope = scope,
        };
        var wr = WriteResult.Failed;
        try { wr = WriteBack(s.Path, p.Base, p); } catch { }
        // 写不回去：新令牌先留在内存里（旧 refresh token 换过之后多半作废了），下次读取时再写；文件被别处换过就以文件为准
        s.Held = wr == WriteResult.Failed ? p : null;
        return (access, null);
    }

    private enum WriteResult { Written, FileChanged, Failed }

    private static readonly JsonSerializerOptions WriteOpts = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = false };

    /// <summary>按 Claude Code 的格式把新令牌写回：只改令牌、过期时间、权限，其余字段原样保留；先写临时文件再整体替换。</summary>
    private static WriteResult WriteBack(string path, string expectRefresh, Pending p)
    {
        // 写之前再读一次：要是这期间 claude-a.cmd 自己续过期 / 重新登录过、换了 refresh token，就别拿我们的覆盖它的
        Cred? cur;
        try { cur = LoadCred(path); } catch { return WriteResult.Failed; }
        if (cur == null) return WriteResult.Failed;
        if (cur.FileRefresh != expectRefresh) return WriteResult.FileChanged;
        var root = cur.Root!;
        var o = (JsonObject)root["claudeAiOauth"]!;
        o["accessToken"] = p.Access;
        o["refreshToken"] = p.Refresh;
        o["expiresAt"] = p.ExpiresAt;
        if (p.RefreshExpiresAt > 0 && o.ContainsKey("refreshTokenExpiresAt")) o["refreshTokenExpiresAt"] = p.RefreshExpiresAt;
        if (!string.IsNullOrWhiteSpace(p.Scope))
        {
            var arr = new JsonArray();
            foreach (var x in p.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries)) arr.Add(x);
            o["scopes"] = arr;
        }
        var json = root.ToJsonString(WriteOpts);
        using (JsonDocument.Parse(json)) { }   // 写之前确认是合法 JSON
        var tmp = path + ".pet-" + Environment.ProcessId + ".tmp";
        try
        {
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);   // 同一目录内替换，要么新要么旧，不会半截
            return WriteResult.Written;
        }
        catch { return WriteResult.Failed; }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    // ---------------- A 的备用来源：桌面 app 自己记的用量 ----------------

    /// <summary>%LOCALAPPDATA%\Claude-Data\claude_*\plan-usage-history.json 里最新的一条（org 对得上的）。只读这个文件。</summary>
    private static bool TryDesktop(string? org, out Win? h5, out Win? wk, out DateTimeOffset t)
    {
        h5 = wk = null; t = default;
        try
        {
            var root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
            if (!Directory.Exists(root)) return false;
            long bestT = -1; double fh = 0, sd = 0; bool hasFh = false, hasSd = false;
            foreach (var dir in Directory.EnumerateDirectories(root, "claude_*"))
            {
                var f = System.IO.Path.Combine(dir, "plan-usage-history.json");
                if (!File.Exists(f)) continue;
                byte[] bytes;
                using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length > 8 * 1024 * 1024) continue;
                    bytes = new byte[fs.Length]; int n = 0;
                    while (n < bytes.Length) { int k = fs.Read(bytes, n, bytes.Length - n); if (k <= 0) break; n += k; }
                }
                using var doc = JsonDocument.Parse(bytes);
                if (!doc.RootElement.TryGetProperty("samples", out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                foreach (var smp in arr.EnumerateArray())
                {
                    if (smp.ValueKind != JsonValueKind.Object) continue;
                    if (!smp.TryGetProperty("t", out var te) || te.ValueKind != JsonValueKind.Number) continue;
                    long ts = (long)te.GetDouble();
                    if (ts <= bestT) continue;
                    if (org != null && (!smp.TryGetProperty("org", out var oe) || oe.ValueKind != JsonValueKind.String || oe.GetString() != org)) continue;
                    if (!smp.TryGetProperty("u", out var u) || u.ValueKind != JsonValueKind.Object) continue;
                    bool a = u.TryGetProperty("fh", out var fe) && fe.ValueKind == JsonValueKind.Number;
                    bool b = u.TryGetProperty("sd", out var se) && se.ValueKind == JsonValueKind.Number;
                    if (!a && !b) continue;
                    bestT = ts; hasFh = a; hasSd = b; fh = a ? fe.GetDouble() : 0; sd = b ? se.GetDouble() : 0;
                }
            }
            if (bestT < 0) return false;
            t = DateTimeOffset.FromUnixTimeMilliseconds(bestT);
            if (hasFh) h5 = new Win { Used = fh };
            if (hasSd) wk = new Win { Used = sd };
            return true;
        }
        catch { return false; }
    }

    // ---------------- Codex ----------------

    private bool ReadCodex(Source s)
    {
        try
        {
            if (!Directory.Exists(s.Path)) { s.Error = "没找到 ~/.codex/sessions"; return false; }
            // 先看刚变过的那份文件；它里面的记录比现有的新就直接用
            string? hot; lock (_lock) { hot = s.HotFile; s.HotFile = null; }
            if (hot != null && File.Exists(hot) && TryCodexFile(hot, out var hh, out var hw, out var ht)
                && (s.Updated is not { } u0 || ht is not { } t0 || t0 >= u0))
            {
                s.H5 = hh; s.Wk = hw; s.Updated = ht; s.Error = null;
                return true;
            }
            // 会话按 年\月\日 分目录：只看最近几天的目录，按修改时间从新到旧找第一份带 rate_limits 的
            var days = Directory.EnumerateDirectories(s.Path!).OrderByDescending(d => d, StringComparer.Ordinal).Take(2)
                .SelectMany(y => Directory.EnumerateDirectories(y).OrderByDescending(d => d, StringComparer.Ordinal).Take(2))
                .SelectMany(m => Directory.EnumerateDirectories(m).OrderByDescending(d => d, StringComparer.Ordinal).Take(4))
                .OrderByDescending(d => d, StringComparer.Ordinal).Take(4);
            var files = days.SelectMany(d => new DirectoryInfo(d).EnumerateFiles("*.jsonl"))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(6).ToList();
            foreach (var f in files)
            {
                if (TryCodexFile(f.FullName, out var h5, out var wk, out var ts))
                {
                    s.H5 = h5; s.Wk = wk; s.Updated = ts; s.Error = null;
                    return true;
                }
            }
            s.Error = "最近的 Codex 会话里没有额度记录";
            return false;
        }
        catch { s.Error = "读取 Codex 会话记录失败"; return false; }
    }

    /// <summary>从文件末尾往前找最后一条带 rate_limits 的记录（文件可能有几 MB，只读尾巴）。</summary>
    private static bool TryCodexFile(string path, out Win? h5, out Win? wk, out DateTimeOffset? ts)
    {
        h5 = wk = null; ts = null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long len = fs.Length;
        foreach (long chunk in new long[] { 256 * 1024, 2 * 1024 * 1024, 16 * 1024 * 1024 })
        {
            long start = Math.Max(0, len - chunk);
            fs.Position = start;
            var buf = new byte[len - start];
            int n = 0; while (n < buf.Length) { int k = fs.Read(buf, n, buf.Length - n); if (k <= 0) break; n += k; }
            var text = Encoding.UTF8.GetString(buf, 0, n);
            var lines = text.Split('\n');
            for (int i = lines.Length - 1; i >= (start > 0 ? 1 : 0); i--)
            {
                var line = lines[i];
                if (line.IndexOf("\"rate_limits\"", StringComparison.Ordinal) < 0) continue;
                if (ParseCodexLine(line, out h5, out wk, out ts)) return true;
            }
            if (start == 0) break;
        }
        return false;
    }

    private static bool ParseCodexLine(string line, out Win? h5, out Win? wk, out DateTimeOffset? ts)
    {
        h5 = wk = null; ts = null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (!r.TryGetProperty("payload", out var p) || p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("rate_limits", out var rl) || rl.ValueKind != JsonValueKind.Object) return false;
            if (r.TryGetProperty("timestamp", out var t) && t.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(t.GetString(), out var tt)) ts = tt;
            h5 = CodexWin(rl, "primary", ts);
            wk = CodexWin(rl, "secondary", ts);
            return h5 != null || wk != null;
        }
        catch { return false; }
    }

    private static Win? CodexWin(JsonElement rl, string name, DateTimeOffset? ts)
    {
        if (!rl.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object) return null;
        if (!w.TryGetProperty("used_percent", out var u) || u.ValueKind != JsonValueKind.Number) return null;
        var win = new Win { Used = u.GetDouble() };
        if (w.TryGetProperty("resets_at", out var ra) && ra.ValueKind == JsonValueKind.Number) win.Resets = DateTimeOffset.FromUnixTimeSeconds((long)ra.GetDouble());
        else if (w.TryGetProperty("resets_in_seconds", out var rs) && rs.ValueKind == JsonValueKind.Number && ts is { } t0) win.Resets = t0.AddSeconds(rs.GetDouble());
        return win;
    }

    // ---------------- Antigravity ----------------

    private static async Task<bool> ReadAntigravity(Source s)
    {
        var r = await AntigravityQuota.Read();
        return ApplyAntigravity(s, r, r.Error != null && !AntigravityQuota.AnyRunning());
    }

    /// <summary>把一次读取的结果记到 Source 上（单独拆出来，方便离线测试）。off = Antigravity 没开。</summary>
    internal static bool ApplyAntigravity(Source s, AntigravityQuota.Result r, bool off)
    {
        s.AgOff = off;
        if (r.Error != null)
        {
            s.Error = r.Error;
            // 没开：马上变灰色"?"。开着但这次没读到：刚读到过（4 分钟内）就先留着数字等下一次，否则也变"?"
            if (s.AgOff || s.ReadOk is not { } ok || DateTimeOffset.Now - ok > TimeSpan.FromMinutes(4)) { s.H5 = s.Wk = null; s.AgOuter = s.AgInner = null; }
            return false;
        }
        var items = r.Items;
        // 外圈：短窗口（5 小时那类；窗口不明的也算这边）里剩得最少的；内圈：长窗口（每周那类）里剩得最少的
        var outer = items.Where(x => x.Kind != AntigravityQuota.WinKind.Long).OrderBy(x => x.Remain).FirstOrDefault();
        var inner = items.Where(x => x.Kind == AntigravityQuota.WinKind.Long).OrderBy(x => x.Remain).FirstOrDefault();
        s.H5 = outer == null ? null : new Win { Used = (1 - outer.Remain) * 100, Resets = outer.Resets };
        s.Wk = inner == null ? null : new Win { Used = (1 - inner.Remain) * 100, Resets = inner.Resets };
        s.AgItems = items; s.AgOuter = outer; s.AgInner = inner; s.AgVia = r.Via; s.AgApp = r.App;
        s.Updated = DateTimeOffset.Now; s.Error = null;
        return true;
    }

    internal static string AgTip(Source s, DateTimeOffset now)
    {
        var sb = new StringBuilder();
        sb.Append("Antigravity");
        if (!s.AgOff && s.AgApp is { Length: > 0 } app) sb.Append("（").Append(app).Append("）");
        sb.Append('\n');
        if (s.H5 != null || s.Wk != null)
        {
            sb.Append(AgRing("5 小时", s.H5, s.AgOuter, now)).Append('\n');
            sb.Append(AgRing("本周", s.Wk, s.AgInner, now)).Append('\n');
            sb.Append(s.AgVia == "models"
                ? "外圈 = 半天内会重置的模型（5 小时那类）里剩得最少的，内圈 = 更久才重置的（每周那类）；接口没写窗口，按重置时间推断\n"
                : "外圈 = 5 小时窗口里剩得最少的一组，内圈 = 每周窗口里剩得最少的一组\n");
        }
        if (s.Error != null) sb.Append("? ").Append(s.Error).Append('\n');
        if (s.AgItems is { Count: > 0 } items)
        {
            bool live = s.H5 != null || s.Wk != null;
            sb.Append(live ? "各组额度：" : $"上次读到（{(s.Updated is { } u0 ? When(u0, now) : "")}）：").Append('\n');
            foreach (var it in items.OrderBy(x => x.Kind == AntigravityQuota.WinKind.Long ? 1 : 0).ThenBy(x => x.Remain).Take(8))
            {
                sb.Append("　").Append(Short(it.Label, 40));
                sb.Append(" · ").Append(AntigravityQuota.WindowText(it)).Append("：剩 ").Append((it.Remain * 100).ToString("0")).Append('%');
                if (it.Resets is { } rs) sb.Append(rs > now ? $"，{Span(rs - now)}后重置" : "，已过重置时间");
                if (live && (it == s.AgOuter || it == s.AgInner)) sb.Append(it == s.AgOuter ? "　← 外圈" : "　← 内圈");
                sb.Append('\n');
            }
            if (items.Count > 8) sb.Append($"　……还有 {items.Count - 8} 组\n");
        }
        if (s.Updated is { } u && (s.H5 != null || s.Wk != null)) sb.Append($"查询于 {When(u, now)}（{Ago(now - u)}）\n");
        else if (s.AgItems == null && s.Error == null) sb.Append("还没读到过数据\n");
        if (Stale(s, now) && s.Updated is { } t) sb.Append($"⚠ 旧数据：已经 {Ago(now - t).Replace("前", "")}没刷新上，数字可能不准\n");
        return sb.ToString().TrimEnd('\n');
    }

    private static string AgRing(string label, Win? w, AntigravityQuota.Item? it, DateTimeOffset now)
    {
        if (w == null) return $"{label}：没有这类额度";
        var line = Line(label, w, now);
        return it == null ? line : $"{line}　· {Short(it.Label, 28)}";
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    // ---------------- 给网页和悬停小窗 ----------------

    /// <summary>
    /// 数据是不是旧了。Claude：查询时刻（或桌面 app 那条记录的时刻）离现在太久。
    /// Codex：只看桌宠多久没成功读到 —— 会话记录本身旧不要紧，没用 Codex 额度就不会变（重置另外推算）。
    /// </summary>
    public static bool Stale(Source s, DateTimeOffset now)
    {
        if (s.H5 == null && s.Wk == null) return false;
        if (s.Kind == "codex") return s.ReadOk is not { } ok || now - ok > StaleAfter;
        if (s.Updated is not { } u) return true;
        return now - u > (s.Via == "desktop" ? DesktopStaleAfter : StaleAfter);
    }

    /// <summary>发给网页画圆环：剩余比例 0..1，null = 不知道（显示"?"/灰圈）；s = 旧数据（圆环变灰）。</summary>
    public object Payload()
    {
        var now = DateTimeOffset.Now;
        return new
        {
            t = "quota",
            q = Sources.Select(s => new
            {
                l = s.Letter,
                c = s.Color,
                h = s.H5 != null ? Math.Round(s.H5.Remain(now) / 100, 3) : (double?)null,
                w = s.Wk != null ? Math.Round(s.Wk.Remain(now) / 100, 3) : (double?)null,
                s = Stale(s, now) ? 1 : 0,
            }).ToArray()
        };
    }

    public string Tip(int i)
    {
        if (i < 0 || i >= Sources.Count) return "";
        var s = Sources[i];
        var now = DateTimeOffset.Now;
        if (s.Kind == "antigravity") return AgTip(s, now);
        var sb = new StringBuilder();
        sb.Append(s.Name).Append('\n');
        bool has = s.H5 != null || s.Wk != null;
        if (has)
        {

            sb.Append(Line("5 小时", s.H5, now)).Append('\n');
            sb.Append(Line("本周", s.Wk, now)).Append('\n');
        }
        if (s.Updated is { } u)
        {
            if (s.Via == "desktop") sb.Append($"来自桌面 app 记录，{u.LocalDateTime:HH:mm}（{Ago(now - u)}；不含重置时间）");
            else if (s.Kind == "codex") sb.Append($"来自 Codex 最近一次会话记录：{When(u, now)}（{Ago(now - u)}）");
            else sb.Append($"查询于 {When(u, now)}（{Ago(now - u)}）");
            sb.Append('\n');
        }
        else if (!has) sb.Append("还没读到过数据\n");
        if (Stale(s, now))
        {
            var since = s.Kind == "codex" ? s.ReadOk : s.Updated;
            sb.Append(since is { } t ? $"⚠ 旧数据：已经 {Ago(now - t).Replace("前", "")}没刷新上，数字可能不准\n" : "⚠ 旧数据，数字可能不准\n");
        }
        if (s.Error != null) sb.Append("? ").Append(s.Error).Append('\n');
        if (s.Held != null) sb.Append("⚠ 续期后的新令牌没能写回登录文件，先记在内存里，稍后再写\n");
        return sb.ToString().TrimEnd('\n');
    }

    private static string Line(string label, Win? w, DateTimeOffset now)
    {
        if (w == null) return $"{label}：不知道";
        if (w.ResetPassed(now)) return $"{label}：剩 100%（推算：已过重置时间 {When(w.Resets!.Value, now)}，按回满算）";
        var head = $"{label}：剩 {Math.Clamp(100 - w.Used, 0, 100):0}%（已用 {Math.Clamp(w.Used, 0, 100):0}%）";
        if (w.Resets is not { } r) return head;
        return $"{head}　{Span(r - now)}后重置（{When(r, now)}）";
    }

    private static readonly string[] Wd = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };

    private static string When(DateTimeOffset t, DateTimeOffset now)
    {
        var l = t.LocalDateTime; var n = now.LocalDateTime;
        if (l.Date == n.Date) return $"今天 {l:HH:mm}";
        if (l.Date == n.Date.AddDays(1)) return $"明天 {l:HH:mm}";
        if (l.Date == n.Date.AddDays(-1)) return $"昨天 {l:HH:mm}";
        return $"{l:MM-dd} {Wd[(int)l.DayOfWeek]} {l:HH:mm}";
    }

    private static string Span(TimeSpan d)
    {
        if (d.TotalMinutes < 1) return "不到 1 分钟";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} 分钟";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} 小时 {d.Minutes} 分";
        return $"{(int)d.TotalDays} 天 {d.Hours} 小时";
    }

    private static string Ago(TimeSpan d)
    {
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        if (d.TotalMinutes < 1) return "刚刚";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} 分钟前";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} 小时 {d.Minutes} 分前";
        return $"{(int)d.TotalDays} 天前";
    }

    public void Dispose()
    {
        _timer.Dispose();
        _codexWatch?.Dispose();
    }
}


/// <summary>悬停在额度圆环上时，跟着光标的系统风格小窗（不画在桌宠窗口里，那里太小）。不抢焦点、鼠标穿透。</summary>
internal sealed class QuotaTip : Form
{
    private string _text = "";
    private Font? _font;
    private int _dpi = 96;

    public QuotaTip()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(249, 249, 249);
        DoubleBuffered = true;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style = Native.WS_POPUP;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED;
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.SetLayeredWindowAttributes(Handle, 0, 255, 0x2);
        int pref = 3; // DWMWCP_ROUNDSMALL：Win11 小圆角，和系统提示框一致
        try { Native.DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int)); } catch { }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)Native.MA_NOACTIVATE; return; }
        base.WndProc(ref m);
    }

    /// <summary>在光标旁显示 / 更新内容。dpi 用桌宠所在显示器的。</summary>
    public void ShowAt(string text, Point cursor, int dpi)
    {
        if (dpi != _dpi || _font == null) { _font?.Dispose(); _dpi = dpi; _font = new Font("Microsoft YaHei UI", 12f * dpi / 96f, GraphicsUnit.Pixel); }
        bool textChanged = text != _text;
        _text = text;
        int pad = (int)Math.Round(8 * dpi / 96.0);
        var sz = TextRenderer.MeasureText(_text, _font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix);
        var size = new Size(sz.Width + pad * 2, sz.Height + pad * 2 - (int)(2 * dpi / 96.0));
        var wa = Screen.FromPoint(cursor).WorkingArea;
        int off = (int)Math.Round(16 * dpi / 96.0);
        int x = cursor.X + off, y = cursor.Y + off + (int)(4 * dpi / 96.0);
        if (x + size.Width > wa.Right) x = cursor.X - off - size.Width;
        if (y + size.Height > wa.Bottom) y = cursor.Y - off - size.Height;
        x = Math.Max(wa.Left, x); y = Math.Max(wa.Top, y);
        var b = new Rectangle(x, y, size.Width, size.Height);
        if (Bounds != b) Bounds = b;
        if (!Visible) { Show(); }
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        if (textChanged) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_font == null) return;
        using (var pen = new Pen(Color.FromArgb(204, 204, 204))) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        int pad = (int)Math.Round(8 * _dpi / 96.0);
        TextRenderer.DrawText(e.Graphics, _text, _font, new Rectangle(pad, pad - (int)(1 * _dpi / 96.0), Width - pad * 2, Height - pad * 2 + 2), Color.FromArgb(28, 28, 28), TextFormatFlags.NoPrefix);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _font?.Dispose();
        base.Dispose(disposing);
    }
}
#endif
