// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Globalization;
using System.Text.Json.Nodes;

namespace TswEbula.Live;

public sealed record LimitAhead(double Value, double Distance, string? Type);

/// <summary>统一后的一帧遥测。实时（TSW）和模拟都产出这个。单位：速度 km/h，距离 m。</summary>
public sealed class Telemetry
{
    public DateTime At = DateTime.UtcNow;
    public string Source = "live";
    public double? GameTimeSec;       // 游戏本地时间，当天 0 点起秒数
    public string? GameTimeIso;
    public string? ServiceName;
    public string? CameraMode;
    public string? Vehicle;
    public double? Lat, Lon;
    public double? SpeedKmh;          // API 给的速度（有就用）
    public double? LimitKmh;          // 当前限速
    public List<LimitAhead> NextLimits = [];
    public double? TempLimitKmh;      // 正处在临时限速（La）里时的限速
    public double? NextTempLimit;     // 前方第一个临时限速（La），km/h
    public double? NextTempLimitDist; // 到它的距离（API 原始单位，换米用 Locator.DistScale）
    /// <summary>前方所有临时限速（从 nextSpeedLimits 里分出来，不参与融合定位的限速点匹配）。</summary>
    public List<LimitAhead> TempLimitsAhead = [];
    public double? GradientPermille;
    public string? NextSignal;
    public double? NextSignalDist;
    public JsonObject Raw = [];
}

/// <summary>在 TSW 返回的 JSON 里按键名（不分大小写、忽略空格和下划线）找值。字段名以实测为准，所以找得宽一些。</summary>
public static class JFind
{
    static string Norm(string k) => new string(k.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    public static JsonNode? Node(JsonNode? n, params string[] keys)
    {
        if (n == null) return null;
        var want = keys.Select(Norm).ToHashSet();
        return Walk(n, want, 0);
    }

    static JsonNode? Walk(JsonNode n, HashSet<string> want, int depth)
    {
        if (depth > 8) return null;
        if (n is JsonObject o)
        {
            foreach (var kv in o)
                if (want.Contains(Norm(kv.Key)) && kv.Value != null) return kv.Value;
            foreach (var kv in o)
                if (kv.Value is JsonObject or JsonArray && Walk(kv.Value, want, depth + 1) is { } r) return r;
        }
        else if (n is JsonArray a)
        {
            foreach (var x in a) if (x != null && Walk(x, want, depth + 1) is { } r) return r;
        }
        return null;
    }

    public static double? Num(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            if (v.TryGetValue<bool>(out var b)) return b ? 1 : 0;
        }
        if (n is JsonObject o)
        {
            // {"value": x} 这种包一层的
            foreach (var k in new[] { "value", "Value", "val" })
                if (o[k] is JsonValue vv && Num(vv) is { } r) return r;
        }
        return null;
    }

    public static double? Num(JsonNode? n, params string[] keys) => Num(Node(n, keys));

    public static string? Str(JsonNode? n, params string[] keys)
    {
        var x = Node(n, keys);
        if (x is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)) return s;
            return v.ToJsonString();
        }
        return x?.ToJsonString();
    }
}
