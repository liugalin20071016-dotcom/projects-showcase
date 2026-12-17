// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TswEbula.Live;

/// <summary>
/// 轮询 TSW7 的 HTTP API（-HTTPAPI 启动参数，本机 31270 端口）。只读：只发 GET，从不调用 set/PATCH。
/// </summary>
public sealed class TswClient : IDisposable
{
    sealed class Ep(string path, int everyMs)
    {
        public string Path = path;
        public int EveryMs = everyMs;
        public DateTime Next = DateTime.MinValue;
        public int Fails;
        public bool Supported = true;
        public JsonNode? Last;
        public DateTime LastOk;
    }

    readonly Settings _settings;
    readonly HttpClient _http;
    readonly List<Ep> _eps;
    CancellationTokenSource? _cts;
    string? _key;
    DateTime _keyRead = DateTime.MinValue;
    bool _limitIsMs;

    public event Action<Telemetry>? OnTelemetry;
    public bool Connected { get; private set; }
    public string Status { get; private set; } = "未启动";
    public DateTime LastOk { get; private set; }
    public bool KeyFound => !string.IsNullOrEmpty(_key);
    public IReadOnlyDictionary<string, string> EndpointStatus =>
        _eps.ToDictionary(e => e.Path, e => !e.Supported ? "不支持" : e.LastOk == default ? "无数据" : $"ok {(DateTime.UtcNow - e.LastOk).TotalSeconds:0.0}s 前");

    public TswClient(Settings settings)
    {
        _settings = settings;
        _http = new HttpClient { BaseAddress = new Uri(settings.TswUrl), Timeout = TimeSpan.FromMilliseconds(1500) };
        int p = Math.Max(100, settings.PollMs);
        _eps =
        [
            // 对方客户端用的 5 个
            new("get/TimeOfDay.Data", 1000),
            new("get/DriverAid.PlayerInfo", p),
            new("get/DriverAid.Data", p),
            new("get/CurrentDrivableActor.ObjectName", 5000),
            new("get/CurrentDrivableActor.LatLon", p),
            // 额外：速度、信号/轨道数据（拿得到就用）
            new("get/CurrentDrivableActor.Function.HUD_GetSpeed", p),
            new("get/DriverAid.TrackData", 500),
        ];
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => Loop(_cts.Token));
    }

    public void Stop() => _cts?.Cancel();
    public void Dispose() { Stop(); _http.Dispose(); }

    string? ReadKey()
    {
        if (_key != null && DateTime.UtcNow - _keyRead < TimeSpan.FromSeconds(30)) return _key;
        _keyRead = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(_settings.ApiKey)) return _key = _settings.ApiKey.Trim();
        try
        {
            var f = _settings.ResolveKeyFile();
            _key = File.Exists(f) ? File.ReadAllText(f).Trim() : null;
        }
        catch { _key = null; }
        return _key;
    }

    async Task Loop(CancellationToken ct)
    {
        Status = "连接中";
        while (!ct.IsCancellationRequested)
        {
            var key = ReadKey();
            if (string.IsNullOrEmpty(key))
            {
                Connected = false;
                Status = $"找不到 CommAPIKey.txt（{_settings.ResolveKeyFile()}）";
                await Task.Delay(3000, ct).ContinueWith(_ => { });
                continue;
            }
            var now = DateTime.UtcNow;
            var due = _eps.Where(e => e.Next <= now).ToList();
            bool anyOk = false, anyRefused = false;
            await Task.WhenAll(due.Select(async e =>
            {
                var r = await Get(e, key, ct);
                if (r == 1) anyOk = true;
                if (r == -2) anyRefused = true;
            }));
            if (anyOk)
            {
                Connected = true;
                LastOk = DateTime.UtcNow;
                Status = "已连接";
                try { OnTelemetry?.Invoke(Build()); } catch { }
            }
            else if (due.Count > 0 && (anyRefused || DateTime.UtcNow - LastOk > TimeSpan.FromSeconds(3)))
            {
                Connected = false;
                if (anyRefused) Status = "TSW 没开，或没带 -HTTPAPI 启动参数";
            }
            int wait = Connected ? Math.Max(50, _settings.PollMs / 2) : 2000;
            try { await Task.Delay(wait, ct); } catch { break; }
        }
    }

    /// <summary>1 = 成功, 0 = 失败, -2 = 连不上</summary>
    async Task<int> Get(Ep e, string key, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, e.Path);
            req.Headers.Add("DTGCommKey", key);
            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.Forbidden || resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                Status = "CommAPIKey 不对（游戏可能重新生成了 Key）";
                _key = null;
                e.Next = DateTime.UtcNow.AddSeconds(2);
                return 0;
            }
            JsonNode? node = null;
            try { node = JsonNode.Parse(body); } catch { }
            var result = node?["Result"]?.GetValue<string>();
            if (!resp.IsSuccessStatusCode || (result != null && !result.Equals("Success", StringComparison.OrdinalIgnoreCase)))
            {
                e.Fails++;
                // 连续失败的接口（多半是没有这个节点）降频，10 秒再试一次
                if (e.Fails >= 5) { e.Supported = false; e.Next = DateTime.UtcNow.AddSeconds(10); }
                else e.Next = DateTime.UtcNow.AddMilliseconds(e.EveryMs);
                return 0;
            }
            e.Fails = 0;
            e.Supported = true;
            e.Last = node?["Values"] ?? node;
            e.LastOk = DateTime.UtcNow;
            e.Next = DateTime.UtcNow.AddMilliseconds(e.EveryMs);
            return 1;
        }
        catch (HttpRequestException)
        {
            e.Next = DateTime.UtcNow.AddSeconds(2);
            return -2;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            e.Next = DateTime.UtcNow.AddSeconds(1);
            return 0;
        }
        catch { return 0; }
    }

    JsonNode? V(string path)
    {
        var e = _eps.First(x => x.Path == path);
        // 太旧的不用（5 秒）
        return e.Last != null && DateTime.UtcNow - e.LastOk < TimeSpan.FromSeconds(Math.Max(5, e.EveryMs / 1000.0 * 3)) ? e.Last : null;
    }

    static readonly Regex TimeRx = new(@"T(\d{1,2}):(\d{2}):(\d{2}(?:\.\d+)?)", RegexOptions.Compiled);

    Telemetry Build()
    {
        var t = new Telemetry { Source = "live" };
        var tod = V("get/TimeOfDay.Data");
        var pi = V("get/DriverAid.PlayerInfo");
        var da = V("get/DriverAid.Data");
        var on = V("get/CurrentDrivableActor.ObjectName");
        var ll = V("get/CurrentDrivableActor.LatLon");
        var sp = V("get/CurrentDrivableActor.Function.HUD_GetSpeed");
        var td = V("get/DriverAid.TrackData");

        foreach (var (k, n) in new[] { ("TimeOfDay", tod), ("PlayerInfo", pi), ("DriverAid", da), ("ObjectName", on), ("LatLon", ll), ("Speed", sp), ("TrackData", td) })
            if (n != null) t.Raw[k] = n.DeepClone();

        var iso = JFind.Str(tod, "LocalTimeISO8601") ?? JFind.Str(tod, "WorldTimeISO8601");
        t.GameTimeIso = iso;
        if (iso != null && TimeRx.Match(iso) is { Success: true } m)
            t.GameTimeSec = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);

        t.ServiceName = JFind.Str(pi, "currentServiceName", "serviceName");
        t.CameraMode = JFind.Str(pi, "cameraMode");
        t.Vehicle = on is JsonValue ? JFind.Str(new JsonObject { ["v"] = on.DeepClone() }, "v") : JFind.Str(on, "ObjectName", "name");

        // 车的经纬度优先（玩家可能下车走动）
        var lat = JFind.Num(ll, "lat", "latitude");
        var lon = JFind.Num(ll, "lon", "lng", "longitude");
        if (lat == null || lon == null)
        {
            var geo = JFind.Node(pi, "geoLocation") ?? pi;
            lat = JFind.Num(geo, "lat", "latitude");
            lon = JFind.Num(geo, "lon", "lng", "longitude");
        }
        if (lat is { } la && lon is { } lo && !(la == 0 && lo == 0)) { t.Lat = la; t.Lon = lo; }

        var ms = JFind.Num(sp, "Speed (ms)", "speedms", "speed");
        if (ms != null) t.SpeedKmh = Math.Abs(ms.Value) * 3.6;

        // 限速：值可能是 m/s（有小数）也可能是 km/h（整数）；见到过小数就当 m/s
        var cur = JFind.Num(da, "speedLimit", "currentSpeedLimit");
        var next = JFind.Node(da, "nextSpeedLimits");
        var vals = new List<double>();
        if (cur != null) vals.Add(cur.Value);
        if (next is JsonArray arr)
            foreach (var x in arr) if (JFind.Num(x, "value", "speedLimit") is { } v) vals.Add(v);
        if (vals.Any(v => Math.Abs(v - Math.Round(v)) > 0.01)) _limitIsMs = true;
        double U(double v) => _limitIsMs ? v * 3.6 : v;
        if (cur != null) t.LimitKmh = Math.Round(U(cur.Value));
        // 临时限速（La）：对方客户端的结构里只有 nextSpeedLimits[]{value, distanceToLimit, restrictionType}，
        // 「TemporarySpeedLimit」很可能是 restrictionType 的取值。带 Temp 的单独放，不混进普通限速（免得融合定位拿它去对路书）。
        if (next is JsonArray arr2)
            foreach (var x in arr2)
            {
                var v = JFind.Num(x, "value", "speedLimit");
                // TSW7 实测字段名是 distanceToNextSpeedLimit（单位 cm）
                var d = JFind.Num(x, "distanceToNextSpeedLimit", "distanceToLimit", "distance");
                var type = JFind.Str(x, "restrictionType", "type");
                if (v == null || d == null) continue;
                var ahead = new LimitAhead(Math.Round(U(v.Value)), d.Value, type);
                if (IsTemp(type)) t.TempLimitsAhead.Add(ahead); else t.NextLimits.Add(ahead);
            }
        else if (JFind.Num(da, "nextSpeedLimit") is { } nv && JFind.Num(da, "distanceToNextSpeedLimit") is { } nd)
            t.NextLimits.Add(new(Math.Round(U(nv)), nd, null));
        // 也认单独字段的写法
        if (JFind.Num(da, "TemporarySpeedLimit", "currentTemporarySpeedLimit") is { } tl && tl > 0) t.TempLimitKmh = Math.Round(U(tl));
        var ntl = JFind.Node(da, "NextTemporarySpeedLimit", "nextTemporarySpeedLimits");
        if (ntl is JsonArray ntla) ntl = ntla.FirstOrDefault();
        if (ntl is JsonObject ntlo && JFind.Num(ntlo, "value", "speedLimit") is { } tv && JFind.Num(ntlo, "distanceToNextSpeedLimit", "distanceToLimit", "distance") is { } td0)
            t.TempLimitsAhead.Insert(0, new(Math.Round(U(tv)), td0, "TemporarySpeedLimit"));
        if (t.TempLimitsAhead.Count > 0)
        {
            var first = t.TempLimitsAhead.MinBy(l => l.Distance)!;
            t.NextTempLimit = first.Value;
            t.NextTempLimitDist = first.Distance;
        }
        LogRaw(da, td);
        t.GradientPermille = JFind.Num(da, "gradient");
        (t.NextSignal, t.NextSignalDist) = ReadSignal(da);
        return t;
    }

    /// <summary>
    /// 下一架信号的显示和距离（cm，TSW7 实测）。DriverAid.Data 里：
    /// 顶层 signalAspectClass / distanceToSignal 是最近那一架（signalSeen=false 时不可信）；
    /// nextSignals[]{value, distanceToNextSignal} 是前方最多 4 架，取距离最小的那架兜底。
    /// （DriverAid.TrackData 里没有信号字段。）
    /// </summary>
    internal static (string? Aspect, double? Dist) ReadSignal(JsonNode? da)
    {
        if (da is not JsonObject o) return (null, null);
        string? aspect = null; double? dist = null;
        if (JFind.Num(o["signalSeen"]) != 0)
        {
            aspect = o["signalAspectClass"] is JsonValue av && av.TryGetValue<string>(out var a) && a.Length > 0 ? a : null;
            if (JFind.Num(o["distanceToSignal"]) is { } d && d > 0) dist = d;
        }
        if (o["nextSignals"] is JsonArray arr)
        {
            JsonObject? nearest = null; double best = double.MaxValue;
            foreach (var x in arr)
                if (x is JsonObject xo && JFind.Num(xo["distanceToNextSignal"]) is { } d && d > 0 && d < best) { best = d; nearest = xo; }
            if (nearest != null)
            {
                dist ??= best;
                aspect ??= nearest["value"] is JsonValue nv && nv.TryGetValue<string>(out var a) && a.Length > 0 ? a : null;
            }
        }
        return (aspect, dist);
    }

    static bool IsTemp(string? type) => type != null && type.Contains("temp", StringComparison.OrdinalIgnoreCase);

    // ---- 原始数据记录：临时限速的字段还没实测过，开车时自动留底，下次对字段用 ----
    DateTime _rawAt = DateTime.MinValue, _rawTempAt = DateTime.MinValue;
    readonly HashSet<string> _rawTypes = [];

    void LogRaw(JsonNode? da, JsonNode? td)
    {
        if (da == null) return;
        try
        {
            var now = DateTime.UtcNow;
            string text = da.ToJsonString();
            bool temp = text.Contains("emporar", StringComparison.OrdinalIgnoreCase);
            // 见到新的 restrictionType 取值也记一条
            bool newType = false;
            foreach (Match m in Regex.Matches(text, "\"restrictionType\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase))
                newType |= _rawTypes.Add(m.Groups[1].Value);
            bool due = now - _rawAt > TimeSpan.FromSeconds(30) || newType || (temp && now - _rawTempAt > TimeSpan.FromSeconds(3));
            if (!due) return;
            _rawAt = now;
            if (temp) _rawTempAt = now;
            var dir = Path.Combine(AppContext.BaseDirectory, "接口记录");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"DriverAid-{DateTime.Now:yyyyMMdd}.jsonl");
            if (File.Exists(file) && new FileInfo(file).Length > 5_000_000) return;
            var line = new JsonObject
            {
                ["at"] = DateTime.Now.ToString("HH:mm:ss"),
                ["temp"] = temp,
                ["DriverAid.Data"] = da.DeepClone(),
                ["DriverAid.TrackData"] = td?.DeepClone(),
            }.ToJsonString();
            File.AppendAllText(file, line + "\n", new UTF8Encoding(false));
        }
        catch { }
    }

    /// <summary>M0 探针：把 /list 节点树和几个常用节点的原始值写进文件，方便对字段。</summary>
    public static async Task<string> Probe(Settings settings, string outFile)
    {
        var sb = new StringBuilder();
        var keyFile = settings.ResolveKeyFile();
        string key;
        if (!string.IsNullOrWhiteSpace(settings.ApiKey)) key = settings.ApiKey.Trim();
        else if (File.Exists(keyFile)) key = File.ReadAllText(keyFile).Trim();
        else return $"找不到 {keyFile}";
        using var http = new HttpClient { BaseAddress = new Uri(settings.TswUrl), Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.Add("DTGCommKey", key);
        async Task<string> G(string p)
        {
            try { return await http.GetStringAsync(p); } catch (Exception ex) { return "ERR " + ex.Message; }
        }
        sb.AppendLine("== info ==").AppendLine(await G("info"));
        sb.AppendLine("== list ==").AppendLine(await G("list"));
        foreach (var n in new[] { "DriverAid", "CurrentDrivableActor", "TimeOfDay", "CurrentFormation", "WeatherManager" })
            sb.AppendLine($"== list/{n} ==").AppendLine(await G("list/" + n));
        foreach (var g in new[] { "TimeOfDay.Data", "DriverAid.PlayerInfo", "DriverAid.Data", "DriverAid.TrackData", "CurrentDrivableActor.ObjectName",
                     "CurrentDrivableActor.LatLon", "CurrentDrivableActor.Function.HUD_GetSpeed", "CurrentDrivableActor.Function.HUD_GetDirection" })
            sb.AppendLine($"== get/{g} ==").AppendLine(await G("get/" + g));
        File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(true));
        return outFile;
    }
}
