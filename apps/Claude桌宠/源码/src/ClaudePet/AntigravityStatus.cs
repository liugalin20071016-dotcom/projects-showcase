#if !FAMILY
using System.Net;
using System.Text.Json;

namespace ClaudePet;

/// <summary>
/// Antigravity 没有 hooks，桌宠自己定时问它本机的 language_server 每个对话在不在跑，结果报给 StateHub（会话记成 ag:对话ID）。
/// 连接方式、校验规矩和额度那部分完全一样（AntigravityQuota.WithServer）：只连 127.0.0.1、不碰 Google 令牌、校验码不存盘。
///
/// 问什么（都是 Antigravity 自己界面用的只读接口）：
/// - GetAllCascadeTrajectories：每个对话一条摘要，status = CASCADE_RUN_STATUS_RUNNING / BUSY / CANCELING（在跑）或 IDLE（停着）。
/// - 在跑的对话再问 GetCascadeTrajectorySteps（stepOffset 只取最后几步）：有一步是 CORTEX_STEP_STATUS_WAITING，算"等你批准"。
///
/// 对应：在跑 → working；有一步在等 → waiting；之前看到在跑、现在连续两轮停着（或对话没了）→ done（欢呼一次）；
/// 标着在跑却 15 分钟没任何更新（卡死）→ idle；Antigravity 关了 / 接口找不到 → idle。
/// "等你批准"那条没实测过：这台 Antigravity 设成自动放行，试不出批准框（见说明.md）。
/// 只取状态、步数、步骤状态这几个字段，对话内容一概不看不留。
/// 节奏：Antigravity 开着时 2 秒问一次；没开时每 10 秒只看一眼进程在不在（不发请求）。
/// </summary>
internal sealed class AntigravityStatus : IDisposable
{
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);
    private const string Via = "poll";   // GET /state 里的入口：桌宠自己轮询桌面版的 language_server 得来的
    private readonly StateHub _hub;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, string> _known = new();   // 对话 ID → 上次报的状态（working / waiting）
    private readonly Dictionary<string, int> _miss = new();       // 对话 ID → 连着几轮看到它停着（去抖用）

    public AntigravityStatus(StateHub hub)
    {
        _hub = hub;
        _ = Loop();
    }

    private async Task Loop()
    {
        var ct = _cts.Token;
        try { await Task.Delay(3000, ct); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            int wait = 2000;
            try
            {
                if (!AntigravityQuota.AnyRunning()) { SettleAll(); wait = 10_000; }
                else
                {
                    var now = await AntigravityQuota.WithServer(Poll);
                    if (now == null) { SettleAll(); wait = 5000; }   // 进程在、接口找不到（刚启动 / 只有命令行版）
                    else Apply(now);
                }
            }
            catch { wait = 5000; }
            try { await Task.Delay(wait, ct); } catch { return; }
        }
    }

    /// <summary>问一轮：返回在跑的对话 → working / waiting。接口出错返回 null（这一轮什么都不改）。</summary>
    private static async Task<Dictionary<string, string>?> Poll(Func<string, string, Task<(HttpStatusCode code, string? body)>> call)
    {
        var (code, body) = await call("GetAllCascadeTrajectories", "{}");
        if (code != HttpStatusCode.OK || string.IsNullOrEmpty(body)) return null;
        var running = new List<(string id, int steps)>();
        var stale = new List<string>();
        using (var doc = JsonDocument.Parse(body))
        {
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (r.TryGetProperty("trajectorySummaries", out var map) && map.ValueKind == JsonValueKind.Object)
                foreach (var p in map.EnumerateObject())
                {
                    var s = p.Value;
                    if (s.ValueKind != JsonValueKind.Object) continue;
                    var st = s.TryGetProperty("status", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    if (st is not ("CASCADE_RUN_STATUS_RUNNING" or "CASCADE_RUN_STATUS_BUSY" or "CASCADE_RUN_STATUS_CANCELING")) continue;
                    int n = s.TryGetProperty("stepCount", out var sc) && sc.ValueKind == JsonValueKind.Number && sc.TryGetInt32(out var k) ? k : 0;
                    if (p.Name.Length is 0 or > 64) continue;
                    // 卡死的：标着在跑、却 15 分钟一点更新都没有（12-13 实测遇到过模型没回音一直 RUNNING），不再算在干活
                    if (s.TryGetProperty("lastModifiedTime", out var lm) && lm.ValueKind == JsonValueKind.String
                        && DateTimeOffset.TryParse(lm.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
                        && DateTimeOffset.UtcNow - t > StaleAfter)
                    { stale.Add(p.Name); continue; }
                    running.Add((p.Name, n));
                }
        }
        var res = new Dictionary<string, string>();
        foreach (var (id, steps) in running.Take(16))
            res[id] = await IsWaiting(call, id, steps) ? "waiting" : "working";
        foreach (var id in stale) res[id] = "stale";
        return res;
    }

    private static async Task<bool> IsWaiting(Func<string, string, Task<(HttpStatusCode code, string? body)>> call, string id, int steps)
    {
        try
        {
            int from = Math.Max(0, steps - 6);   // 只要最后几步，免得长对话整段传回来
            var (code, body) = await call("GetCascadeTrajectorySteps", JsonSerializer.Serialize(new { cascadeId = id, stepOffset = from }));
            if (code != HttpStatusCode.OK || string.IsNullOrEmpty(body)) return false;
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("steps", out var arr) || arr.ValueKind != JsonValueKind.Array) return false;
            foreach (var s in arr.EnumerateArray())
                if (s.ValueKind == JsonValueKind.Object && s.TryGetProperty("status", out var v) && v.ValueKind == JsonValueKind.String
                    && v.GetString() == "CORTEX_STEP_STATUS_WAITING") return true;
        }
        catch { }
        return false;
    }

    private void Apply(Dictionary<string, string> now)
    {
        // 停下来的：之前在跑 → 干完了。实测一轮对话收尾时会 RUNNING→IDLE→RUNNING→IDLE 闪一下，
        // 所以要连着两轮（约 4 秒）都停着才算干完，中间那一轮照旧按"在干活"续上，免得欢呼两次。
        foreach (var id in _known.Keys.Where(k => !now.ContainsKey(k)).ToList())
        {
            int miss = _miss.GetValueOrDefault(id) + 1;
            if (miss < 2) { _miss[id] = miss; _hub.Report("ag:" + id, "working", Via, weak: true); continue; }
            _miss.Remove(id);
            _known.Remove(id);
            _hub.Report("ag:" + id, "done", Via);
        }
        foreach (var id in now.Keys) _miss.Remove(id);
        // 在跑的：每轮都报一次，顺便给 StateHub 续命（它 3 分钟没消息会当作废）
        foreach (var (id, st) in now)
        {
            if (st == "stale")
            {
                if (_known.Remove(id)) _hub.Report("ag:" + id, "idle");   // 卡死的：收成空闲，不欢呼
                continue;
            }
            _known[id] = st;
            _hub.Report("ag:" + id, st, Via, weak: true);
        }
    }

    /// <summary>Antigravity 关了 / 接口找不到：之前在跑的一律当空闲收掉（不欢呼，不知道是不是正常跑完）。</summary>
    private void SettleAll()
    {
        foreach (var id in _known.Keys.ToList()) _hub.Report("ag:" + id, "idle");
        _known.Clear();
        _miss.Clear();
    }

    public void Dispose() => _cts.Cancel();
}
#endif
