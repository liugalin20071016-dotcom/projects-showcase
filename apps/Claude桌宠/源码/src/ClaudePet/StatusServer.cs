using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ClaudePet;

/// <summary>
/// 只监听 127.0.0.1 的极简 HTTP 端口，给 Claude Code hooks 报状态用。
///
///   POST /state/working   在干活（PreToolUse / PostToolUse / UserPromptSubmit）
///   POST /state/waiting   等你批准（Notification: permission_prompt）
///   POST /state/done      干完活了（Stop）
///   POST /state/idle      空闲（SessionEnd、Notification: idle_prompt（按 Esc 打断后闲下来），Codex 的 Interrupt，或手动）
///   GET  /state           查看当前状态
///
/// 请求体可以直接是 hook 的 JSON（curl --data-binary @-），只取 session_id 区分多个会话，其余内容读完即丢。
/// 网址后面可以带 ?src=codex 之类标明是哪家 agent（只认小写字母数字和 -，最长 16 个字），会话按「来源:session_id」分开记，
/// 各家的会话 ID 不会互相撞；不带就算 claude（Claude Code 两个号的 hooks 都不带）。Antigravity 桌面版由桌宠自己去问，记成 ag:对话ID；
/// 命令行 agy 用 ?src=agy 报，也记进 ag:对话ID（同一个对话两边都报时合成一条）。
/// 每个会话还记一个"入口"（via：A/B 号·cli/claude-vscode/claude-desktop、codex-tui/Codex Desktop、cli/ide/app、poll），只在 GET /state 里给人核对。
/// 带 Origin 头的请求（网页里发起的）一律拒绝。
/// </summary>
internal sealed class StatusServer : IDisposable
{
    public const int Port = 47621;
    private readonly TcpListener _listener = new(IPAddress.Loopback, Port);
    private readonly CancellationTokenSource _cts = new();
    private readonly StateHub _hub;

    public StatusServer(StateHub hub) { _hub = hub; }

    public bool Start(out string? error)
    {
        try
        {
            _listener.Start();
            _ = AcceptLoop();
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }
            _ = Handle(client);
        }
    }

    private async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                var stream = client.GetStream();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                timeout.CancelAfter(5000);

                // 读请求头
                var buf = new byte[8192];
                var head = new MemoryStream();
                int headerEnd = -1;
                while (headerEnd < 0)
                {
                    int n = await stream.ReadAsync(buf, timeout.Token);
                    if (n <= 0) return;
                    head.Write(buf, 0, n);
                    headerEnd = IndexOf(head.GetBuffer(), (int)head.Length, "\r\n\r\n"u8);
                    if (head.Length > 64 * 1024) { await Reply(stream, 431, "请求头太大"); return; }
                }
                var all = head.ToArray();
                string headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
                var lines = headerText.Split("\r\n");
                var parts = lines[0].Split(' ');
                if (parts.Length < 2) { await Reply(stream, 400, "bad request"); return; }
                string method = parts[0].ToUpperInvariant(), path = parts[1];
                long contentLength = 0;
                bool hasOrigin = false;
                foreach (var l in lines.Skip(1))
                {
                    int c = l.IndexOf(':');
                    if (c <= 0) continue;
                    var name = l[..c].Trim();
                    var val = l[(c + 1)..].Trim();
                    if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) long.TryParse(val, out contentLength);
                    if (name.Equals("Origin", StringComparison.OrdinalIgnoreCase)) hasOrigin = true;
                }
                if (hasOrigin) { await Reply(stream, 403, "forbidden"); return; }

                // 读请求体：最多留 1 MB 用来找 session_id，超出部分读完丢掉
                var body = new MemoryStream();
                int already = all.Length - (headerEnd + 4);
                if (already > 0) body.Write(all, headerEnd + 4, already);
                long remaining = contentLength - already;
                while (remaining > 0)
                {
                    int n = await stream.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, remaining)), timeout.Token);
                    if (n <= 0) break;
                    if (body.Length < 1024 * 1024) body.Write(buf, 0, n);
                    remaining -= n;
                }

                int q = path.IndexOf('?');
                string route = (q >= 0 ? path[..q] : path).TrimEnd('/').ToLowerInvariant();
                if (route == "/state" && method == "GET")
                {
                    var wi = _hub.WaitInfo;
                    await Reply(stream, 200, JsonSerializer.Serialize(new { state = _hub.Current, lastCheerSecAgo = _hub.LastCheerSecAgo, waitingTimeoutSec = wi.limitSec, waitExpired = wi.expired, sessions = _hub.Snapshot() }), "application/json");
                    return;
                }
                if (route.StartsWith("/state/") && (method == "POST" || method == "GET"))
                {
                    string s = route["/state/".Length..];
                    if (s is not ("working" or "waiting" or "done" or "idle")) { await Reply(stream, 404, "未知状态：" + s); return; }
                    string src = Source(q >= 0 ? path[(q + 1)..] : "");
                    var info = Parse(body);
                    // agy（Antigravity 的 hooks，命令行版和可能的桌面版）跟桌宠自己轮询的 Antigravity 用同一个命名空间 ag:对话ID，
                    // 同一个对话两边都报时合成一条，不会重复算、重复欢呼
                    string key = (src == "agy" ? "ag" : src) + ":" + (info.Session ?? "default");
                    // agy 的 Stop 带结束原因：用户取消、出错、超限都不算"干完了"，收成空闲不欢呼
                    if (s == "done" && info.Reason is { } why && why is not ("NO_TOOL_CALL" or "TERMINAL_STEP_TYPE" or "INJECTED_RESPONSE" or "TERMINAL_CUSTOM_HOOK")) s = "idle";
                    _hub.Report(key, s, ViaOf(key, src, info));
                    await Reply(stream, 200, "ok");
                    return;
                }
                if (route == "" && method == "GET")
                {
                    await Reply(stream, 200, "ClaudePet 状态端口。POST /state/working|waiting|done|idle");
                    return;
                }
                await Reply(stream, 404, "not found");
            }
            catch { }
        }
    }

    /// <summary>查询串里的 src=…；没有或不合规就算 claude。"ag" 留给桌宠自己查的 Antigravity，外面报不进来。</summary>
    private static string Source(string query)
    {
        foreach (var kv in query.Split('&'))
        {
            int e = kv.IndexOf('=');
            if (e <= 0 || !kv[..e].Equals("src", StringComparison.OrdinalIgnoreCase)) continue;
            var v = kv[(e + 1)..].ToLowerInvariant();
            if (v.Length is > 0 and <= 16 && v != "ag" && v.All(ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')) return v;
        }
        return "claude";
    }

    private readonly record struct HookInfo(string? Session, string? Transcript, string? Reason);

    /// <summary>
    /// 从 hook 的 JSON 里只取三样：会话 ID、会话记录文件的路径、（agy 的 Stop）结束原因。其余内容读完即丢。
    /// Claude Code / Codex 用 session_id、transcript_path；agy 用 camelCase 的 conversationId（子代理带 rootConversationId，按根对话算）、transcriptPath、terminationReason。
    /// </summary>
    private static HookInfo Parse(MemoryStream body)
    {
        if (body.Length == 0) return default;
        try
        {
            using var doc = JsonDocument.Parse(body.ToArray());
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return default;
            string? Str(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 and <= 512 } x ? x : null;
            return new HookInfo(Str("session_id") ?? Str("rootConversationId") ?? Str("conversationId"),
                                Str("transcript_path") ?? Str("transcriptPath"),
                                Str("terminationReason"));
        }
        catch { }
        return default;
    }

    // ---------------- 是从哪个入口报上来的（只给 GET /state 看、给人核对用，不影响显示） ----------------

    private readonly Dictionary<string, string> _via = new();

    /// <summary>
    /// 入口：claude = 「A/B 号 · cli / claude-vscode / claude-desktop …」，codex = 会话记录里的 originator（codex-tui / Codex Desktop / codex_exec / codex_vscode …），
    /// agy = 按会话记录所在文件夹分 cli / ide / app。
    /// 会话记录只认本机这几家的固定文件夹里的 .jsonl，只用正则找一个字段，其余内容不看不留；认出来了就按会话缓存，不再读。
    /// </summary>
    private string ViaOf(string key, string src, HookInfo info)
    {
        lock (_via) if (_via.TryGetValue(key, out var v)) return v;
        string via = "?";
        try
        {
            string? tp = info.Transcript is { } t ? Path.GetFullPath(t) : null;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (src == "claude")
            {
                string acct = tp == null ? "?" : tp.StartsWith(Path.Combine(home, ".claude") + "\\", StringComparison.OrdinalIgnoreCase) ? "A"
                            : tp.Contains(@"\claude-B\", StringComparison.OrdinalIgnoreCase) ? "B" : "?";
                string? entry = tp != null && tp.Contains(@"\projects\", StringComparison.OrdinalIgnoreCase) ? Grab(tp, "entrypoint", fromEnd: true) : null;
                via = acct + "·" + (entry ?? "?");
            }
            else if (src == "codex" || src.StartsWith("codex-"))
            {
                string sess = Path.Combine(home, ".codex", "sessions");
                if (tp == null || !tp.StartsWith(sess + "\\", StringComparison.OrdinalIgnoreCase)) tp = FindCodexRollout(sess, info.Session);
                via = (tp != null ? Grab(tp, "originator", fromEnd: false) : null) ?? "?";
            }
            else if (src == "agy")
            {
                via = tp == null ? "?" : tp.Contains(@"\antigravity-cli\", StringComparison.OrdinalIgnoreCase) ? "cli"
                    : tp.Contains(@"\antigravity-ide\", StringComparison.OrdinalIgnoreCase) ? "ide"
                    : tp.Contains(@"\antigravity\", StringComparison.OrdinalIgnoreCase) ? "app" : "?";
            }
            else via = src;
        }
        catch { }
        if (!via.Contains('?')) lock (_via) { if (_via.Count > 500) _via.Clear(); _via[key] = via; }
        return via;
    }

    /// <summary>Codex 的会话记录叫 rollout-时间-会话ID.jsonl，按日期分文件夹；hook 没给路径时只在最近 3 天的文件夹里找。</summary>
    private static string? FindCodexRollout(string root, string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64 || id.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-'))) return null;
        for (int d = 0; d < 3; d++)
        {
            var day = DateTime.Now.AddDays(-d);
            var dir = Path.Combine(root, day.ToString("yyyy"), day.ToString("MM"), day.ToString("dd"));
            if (!Directory.Exists(dir)) continue;
            var f = Directory.EnumerateFiles(dir, "rollout-*" + id + ".jsonl").FirstOrDefault();
            if (f != null) return f;
        }
        return null;
    }

    /// <summary>在 .jsonl 的开头（或末尾）64 KB 里找 "name":"值"，只认小写字母数字和 - _ 空格。</summary>
    private static string? Grab(string file, string name, bool fromEnd)
    {
        if (!file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) return null;
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int n = (int)Math.Min(fs.Length, 64 * 1024);
        if (fromEnd) fs.Seek(-n, SeekOrigin.End);
        var buf = new byte[n];
        int got = fs.ReadAtLeast(buf, n, throwOnEndOfStream: false);
        var text = Encoding.UTF8.GetString(buf, 0, got);
        var ms = System.Text.RegularExpressions.Regex.Matches(text, "\"" + name + "\"\\s*:\\s*\"([A-Za-z0-9 _-]{1,40})\"");
        return ms.Count == 0 ? null : (fromEnd ? ms[^1] : ms[0]).Groups[1].Value;
    }

    private static int IndexOf(byte[] data, int len, ReadOnlySpan<byte> pat)
    {
        var idx = data.AsSpan(0, len).IndexOf(pat);
        return idx;
    }

    private static async Task Reply(NetworkStream s, int code, string text, string type = "text/plain; charset=utf-8")
    {
        var body = Encoding.UTF8.GetBytes(text);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {(code == 200 ? "OK" : "Error")}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await s.WriteAsync(head);
        await s.WriteAsync(body);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
    }
}

/// <summary>
/// 汇总所有 agent 会话（Claude A / B、Codex、Antigravity）的状态，优先级：等你批准 ＞ 干完了（欢呼一次）＞ 在干活 ＞ 空闲。
/// 有会话在等批准 → 等你批准；否则有会话在干活 → 在干活；否则空闲。
/// 任何一个会话报"干完活了"都放一次欢呼——但这时别的会话正在等批准就不欢呼（挥手呼唤优先）；欢呼完还有会话在干活就回到星芒。
/// 干活状态 3 分钟没有新消息自动作废（比如按 Esc 打断时不会有 Stop）。
/// 等批准最长挂 WaitingTimeoutMinutes（默认 2 分钟，settings.json 里能改）就清掉，所有来源都算：从进入等批准那一刻算，期间重复报 waiting 不续时间
/// （Antigravity 轮询每 2 秒报一次）。清掉以后同一个会话再报 waiting 也不理，直到它报了别的状态（批准后的 working、done、idle）才重新算。
///
/// 另外按"家"汇总谁在干活（Working：claude / codex / ag，固定这个顺序），网页据此在头顶并排画星芒（Claude）和 Codex、Antigravity 的小标。
/// 同一家的命令行、IDE、桌面版合在一起算：会话键的前缀决定是哪一家（codex、codex-xxx → codex；ag → Antigravity；其余 → Claude）。
/// </summary>
internal sealed class StateHub
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (string state, long at, string via)> _sessions = new();
    private readonly Dictionary<string, long> _doneAt = new();   // 会话 → 上次报"干完了"的时间：Antigravity 的 hooks 和轮询都会报同一次结束，只欢呼一次
    private readonly Dictionary<string, long> _waitSince = new();   // 会话 → 这次进入"等批准"的时间（超时从这里算）
    private readonly Dictionary<string, long> _waitExpired = new(); // 会话 → 等批准超时被清掉的时间；在它报别的状态之前，再报 waiting 不算
    private string _last = "idle", _lastFam = "";
    private long _lastCheer = long.MinValue;
    private long _waitLimitMs = 2 * 60_000;

    /// <summary>等批准最长挂几分钟（≤0 或不是数字按 2 算，最长 1440）。</summary>
    public double WaitingTimeoutMinutes
    {
        get { lock (_lock) return _waitLimitMs / 60_000.0; }
        set { lock (_lock) _waitLimitMs = (long)((double.IsFinite(value) && value > 0 ? Math.Min(value, 1440) : 2) * 60_000); }
    }

    /// <summary>上次真的放了欢呼是几秒前（没放过是 null）。GET /state 里给人看、测试用。</summary>
    public long? LastCheerSecAgo { get { lock (_lock) return _lastCheer == long.MinValue ? null : (Environment.TickCount64 - _lastCheer) / 1000; } }

    /// <summary>参数：汇总后的状态（working / waiting / idle），是否欢呼一次。会在线程池线程上触发。汇总状态没变、只是在干活的"家"变了也会触发。</summary>
    public event Action<string, bool>? Changed;

    /// <summary>某个会话报了「干完活 / 空闲」（每次都触发，不管汇总状态变没变）。额度圆环拿它来提前刷新。线程池线程上触发。</summary>
    public event Action? SessionSettled;

    public string Current { get { lock (_lock) { Prune(); return Aggregate(); } } }

    /// <summary>现在在干活的有哪几家：claude / codex / ag（固定顺序）。</summary>
    public string[] Working { get { lock (_lock) { Prune(); return Families(); } } }

    /// <summary>会话键属于哪一家。</summary>
    public static string Family(string key)
    {
        int c = key.IndexOf(':');
        string src = c > 0 ? key[..c] : "";
        if (src == "codex" || src.StartsWith("codex-")) return "codex";
        if (src == "ag") return "ag";
        return "claude";
    }

    /// <param name="weak">桌宠自己轮询来的（Antigravity）：同一个对话刚被 hooks 报过干完，轮询慢半拍还看到它在跑，这几秒的"在干活"不算。</param>
    public void Report(string session, string state, string via = "", bool weak = false)
    {
        if (state is "done" or "idle") { try { SessionSettled?.Invoke(); } catch { } }
        string agg, fam;
        bool cheer = state == "done";
        lock (_lock)
        {
            long now = Environment.TickCount64;
            foreach (var k in _doneAt.Where(p => now - p.Value > 30_000).Select(p => p.Key).ToList()) _doneAt.Remove(k);
            if (state == "done")
            {
                if (_doneAt.TryGetValue(session, out var t) && now - t < 20_000) cheer = false;   // 同一次结束报了两遍
                _doneAt[session] = now;
            }
            if (weak && state != "done" && state != "idle" && _doneAt.TryGetValue(session, out var d) && now - d < 8_000) return;
            if (state == "waiting")
            {
                if (_waitExpired.ContainsKey(session)) return;   // 这次等批准已经超时清掉了，还在重复报的不算
                if (!(_sessions.TryGetValue(session, out var cur) && cur.state == "waiting")) _waitSince[session] = now;
            }
            else { _waitSince.Remove(session); _waitExpired.Remove(session); }
            if (state is "done" or "idle") _sessions.Remove(session);
            else
            {
                if (via is "" or "?" && _sessions.TryGetValue(session, out var old)) via = old.via;
                _sessions[session] = (state, now, via);
            }
            Prune();
            agg = Aggregate();
            fam = string.Join(",", Families());
            if (agg == "waiting") cheer = false;   // 有人在等你批准：挥手优先，不欢呼
            if (agg == _last && fam == _lastFam && !cheer) return;
            _last = agg; _lastFam = fam;
            if (cheer) _lastCheer = now;
        }
        Changed?.Invoke(agg, cheer);
    }

    /// <summary>GET /state 用：当前每个会话的家、来源、入口、状态和多少秒前报的（会话 ID 只截前 8 位，够认就行）。</summary>
    public object[] Snapshot()
    {
        lock (_lock)
        {
            Prune();
            long now = Environment.TickCount64;
            return _sessions.Select(p =>
            {
                int c = p.Key.IndexOf(':');
                string src = c > 0 ? p.Key[..c] : "?", id = c > 0 ? p.Key[(c + 1)..] : p.Key;
                long? waitLeft = p.Value.state == "waiting" && _waitSince.TryGetValue(p.Key, out var ws) ? Math.Max(0, (_waitLimitMs - (now - ws)) / 1000) : null;
                return (object)new { family = Family(p.Key), src, via = p.Value.via, id = id.Length > 8 ? id[..8] : id, state = p.Value.state, age = (now - p.Value.at) / 1000, waitLeft };
            }).ToArray();
        }
    }

    /// <summary>GET /state 用：等批准超时被清掉、还没报过别的状态的会话数，和超时设定（秒）。</summary>
    public (int expired, long limitSec) WaitInfo { get { lock (_lock) { Prune(); return (_waitExpired.Count, _waitLimitMs / 1000); } } }

    /// <summary>定时调用：清掉过期的会话，状态变了就通知。</summary>
    public void Tick()
    {
        string agg, fam;
        lock (_lock)
        {
            Prune();
            agg = Aggregate();
            fam = string.Join(",", Families());
            if (agg == _last && fam == _lastFam) return;
            _last = agg; _lastFam = fam;
        }
        Changed?.Invoke(agg, false);
    }

    private void Prune()
    {
        long now = Environment.TickCount64;
        foreach (var p in _sessions.ToList())
        {
            if (p.Value.state == "waiting")
            {
                if (now - _waitSince.GetValueOrDefault(p.Key, p.Value.at) <= _waitLimitMs) continue;
                _sessions.Remove(p.Key);
                _waitSince.Remove(p.Key);
                _waitExpired[p.Key] = now;
            }
            else if (now - p.Value.at > 3 * 60_000) _sessions.Remove(p.Key);
        }
        // 超时记录留 6 小时就够了（会话早该报过别的状态了），也防止越攒越多
        if (_waitExpired.Count > 0)
            foreach (var k in _waitExpired.Where(p => now - p.Value > 6 * 3600_000).Select(p => p.Key).ToList()) _waitExpired.Remove(k);
        if (_waitExpired.Count > 500) _waitExpired.Clear();
    }

    private string Aggregate()
    {
        if (_sessions.Values.Any(v => v.state == "waiting")) return "waiting";
        if (_sessions.Values.Any(v => v.state == "working")) return "working";
        return "idle";
    }

    private static readonly string[] Order = { "claude", "codex", "ag" };
    private string[] Families()
    {
        var on = _sessions.Where(p => p.Value.state == "working").Select(p => Family(p.Key)).ToHashSet();
        return Order.Where(on.Contains).ToArray();
    }
}
