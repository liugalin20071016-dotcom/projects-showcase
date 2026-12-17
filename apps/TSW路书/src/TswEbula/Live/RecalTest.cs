// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Text;
using TswEbula.Core;
using TswEbula.Data;

namespace TswEbula.Live;

/// <summary>
/// 「重新校准」自测（不开窗口、不碰键盘）：
/// 1. 模拟：跑一段后把定位拉偏 3 km，触发重新校准，看能不能回到真实位置；
/// 2. 数据：临时目录里先少一条线，校准前放回去，看重读后能不能找到；
/// 3. 实测（--live）：连着游戏读一会儿，拉偏后触发，看重连、匹配、时钟、定位，以及信号字段。只读 GET。
/// 命令行：TswEbula.exe --recaltest [输出.md] [--live]
/// </summary>
public static class RecalTest
{
    public static string Run(Settings baseSettings, bool live)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 重新校准自测");
        sb.AppendLine();
        sb.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}，数据目录：`{baseSettings.ResolveDataDir()}`");
        sb.AppendLine();
        try { Signal(sb); } catch (Exception ex) { sb.AppendLine($"信号字段出错：{ex}"); }
        try { Sim(baseSettings, sb, fusion: true, "MKN"); } catch (Exception ex) { sb.AppendLine($"模拟（融合）出错：{ex}"); }
        try { Sim(baseSettings, sb, fusion: true, "DCZ"); } catch (Exception ex) { sb.AppendLine($"模拟（融合）出错：{ex}"); }
        try { Sim(baseSettings, sb, fusion: false, "MKN"); } catch (Exception ex) { sb.AppendLine($"模拟（原版）出错：{ex}"); }
        try { DataReload(baseSettings, sb); } catch (Exception ex) { sb.AppendLine($"数据重读出错：{ex}"); }
        if (live)
            try { Live(baseSettings, sb); } catch (Exception ex) { sb.AppendLine($"实测出错：{ex}"); }
        return sb.ToString();
    }

    static Settings Copy(Settings s, bool fusion, string? dataDir = null) => new()
    {
        DataDir = dataDir ?? s.ResolveDataDir(), TswPort = s.TswPort, TswHost = s.TswHost, ApiKey = s.ApiKey, KeyFile = s.KeyFile,
        PollMs = s.PollMs, AutoMatch = true, UseFusion = fusion, Lang = "zh",
    };

    static bool Wait(Func<bool> cond, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (cond()) return true; Thread.Sleep(50); }
        return cond();
    }

    static void Sim(Settings baseSettings, StringBuilder sb, bool fusion, string code)
    {
        var s = Copy(baseSettings, fusion);
        using var e = new Engine(s);
        var r = e.Store.Route(code) ?? throw new Exception($"没有 {code}");
        var svc = r.Timetables[0].Services.Where(x => x.Route.Count > 0).OrderByDescending(x => x.Stops.Count).First();
        var id = Book.MakeId(r.Code, svc.Tt, svc.Idx);
        e.LoadService(id);
        e.StartSim(25);
        double Err() { lock (e.Sync) return e.Sim == null ? double.NaN : Math.Abs(e.Nav.TotalM - e.Sim.STrue * 1000); }
        sb.AppendLine($"## 模拟 · {(fusion ? "多路融合" : "原版定位")} · {code} {svc.Label}（`{id}`，25 倍速）");
        sb.AppendLine();
        Thread.Sleep(15000);
        double before = Err();
        // 顺带攒一段假 La，看校准后有没有清掉
        lock (e.Sync) e.La.Add(new LaSpan { StartM = e.Nav.TotalM + 500, V = 40, Seen = DateTime.UtcNow });
        lock (e.Sync)
        {
            if (fusion) e.Nav.Fusion.SetS(e.Nav.Fusion.S + 3.0, "测试拉偏");
            else e.Nav.MoveMarker(+40);
        }
        Thread.Sleep(3000);
        double pulled = Err();
        var oldStore = e.Store;
        var t0 = DateTime.UtcNow;
        e.Recalibrate();
        bool running; string? note0;
        lock (e.Sync) { running = e.Recalibrating; note0 = e.RecalNote; }
        bool done = Wait(() => { lock (e.Sync) return !e.Recalibrating; }, 12);
        double secs = (DateTime.UtcNow - t0).TotalSeconds;
        string? note; int la; bool newStore; bool synced; string mode;
        lock (e.Sync) { note = e.RecalNote; la = e.La.Count; newStore = !ReferenceEquals(oldStore, e.Store); synced = e.Clock.Synced; mode = e.Nav.Mode.ToString(); }
        double right = Err();
        var errs = new List<double>();
        for (int i = 0; i < 20; i++) { Thread.Sleep(500); errs.Add(Err()); }
        sb.AppendLine("| 项目 | 结果 |");
        sb.AppendLine("|---|---|");
        sb.AppendLine($"| 拉偏前误差 | {before:0.0} m |");
        sb.AppendLine($"| 拉偏后误差 | {pulled:0.0} m |");
        sb.AppendLine($"| 触发后立刻 | Recalibrating={running}，提示「{note0}」 |");
        sb.AppendLine($"| 完成 | {(done ? "是" : "否")}，用时 {secs:0.0} s，提示「{note}」 |");
        sb.AppendLine($"| 完成时误差 | {right:0.0} m |");
        sb.AppendLine($"| 之后 10 s 误差 | 平均 {errs.Average():0.0} m，最大 {errs.Max():0.0} m |");
        sb.AppendLine($"| La 清空 | {(la == 0 ? "是" : $"否（{la} 段）")} |");
        sb.AppendLine($"| 数据重读（Store 换新） | {(newStore ? "是" : "否")} |");
        sb.AppendLine($"| 时钟已重新同步 | {synced} |");
        sb.AppendLine($"| 模式 | {mode} |");
        bool ok = done && pulled > 500 && errs.Max() < 100 && la == 0 && newStore;
        sb.AppendLine($"| **判定** | **{(ok ? "通过" : "待查")}** |");
        sb.AppendLine();
    }

    /// <summary>信号字段：用 2026-12-16 从游戏抓到的一帧 DriverAid.Data（节选）和几种变体对 TswClient.ReadSignal。</summary>
    static void Signal(StringBuilder sb)
    {
        const string real = """
            {"signalSeen":true,"distanceToSignal":12226.3837890625,"signalAspectClass":"Clear","bSignalIsPermissive":false,
             "nextSpeedLimits":[{"value":{"value":36.111114501953125},"distanceToNextSpeedLimit":141212.65625,"restrictionType":"TrackRuleSpeedLimit"}],
             "nextSignals":[{"value":"Clear","distanceToNextSignal":12221.384765625},{"value":"Clear","distanceToNextSignal":129869.921875},
                            {"value":"Approach","distanceToNextSignal":222339.4375},{"value":"Stop","distanceToNextSignal":358884.8125}]}
            """;
        var cases = new (string Name, string Json, string? Aspect, double? Dist)[]
        {
            ("实测帧", real, "Clear", 12226.3837890625),
            ("没有顶层字段，只有 nextSignals（乱序）", """{"nextSignals":[{"value":"Stop","distanceToNextSignal":358884.8},{"value":"Approach","distanceToNextSignal":222339.4}]}""", "Approach", 222339.4),
            ("signalSeen=false：不信顶层，用 nextSignals", """{"signalSeen":false,"distanceToSignal":0,"signalAspectClass":"","nextSignals":[{"value":"Clear","distanceToNextSignal":500}]}""", "Clear", 500),
            ("前方没有信号", """{"signalSeen":false,"distanceToSignal":0,"signalAspectClass":"","nextSignals":[]}""", null, null),
        };
        sb.AppendLine("## 信号字段（DriverAid.Data）");
        sb.AppendLine();
        sb.AppendLine("| 情况 | 读到的显示 | 读到的距离 (cm) | 期望 | 判定 |");
        sb.AppendLine("|---|---|---:|---|---|");
        foreach (var c in cases)
        {
            var (a, d) = TswClient.ReadSignal(System.Text.Json.Nodes.JsonNode.Parse(c.Json));
            bool ok = a == c.Aspect && (d == null ? c.Dist == null : c.Dist != null && Math.Abs(d.Value - c.Dist.Value) < 0.01);
            sb.AppendLine($"| {c.Name} | {a ?? "null"} | {(d is { } x ? x.ToString("0.0") : "null")} | {c.Aspect ?? "null"} @ {(c.Dist is { } y ? y.ToString("0.0") : "null")} | {(ok ? "通过" : "待查")} |");
        }
        sb.AppendLine();
    }

    static void DataReload(Settings baseSettings, StringBuilder sb)
    {
        var src = baseSettings.ResolveDataDir();
        var tmp = Path.Combine(Path.GetTempPath(), "tsw-recaltest-" + Environment.ProcessId);
        Directory.CreateDirectory(tmp);
        try
        {
            var files = Directory.GetFiles(src, "*.json");
            var held = files.First(f => Path.GetFileName(f).StartsWith("MKN_", StringComparison.OrdinalIgnoreCase));
            foreach (var f in files) if (f != held) File.Copy(f, Path.Combine(tmp, Path.GetFileName(f)));
            var s = Copy(baseSettings, true, tmp);
            using var e = new Engine(s);
            int before = e.Store.Routes.Count; bool hadBefore = e.Store.Route("MKN") != null;
            File.Copy(held, Path.Combine(tmp, Path.GetFileName(held)));
            var oldStore = e.Store;
            e.Recalibrate();
            Wait(() => { lock (e.Sync) return !ReferenceEquals(oldStore, e.Store); }, 15);   // 数据在后台读
            int after; bool hasAfter;
            lock (e.Sync) { after = e.Store.Routes.Count; hasAfter = e.Store.Route("MKN") != null; }
            sb.AppendLine("## 数据重读（磁盘上改过的数据）");
            sb.AppendLine();
            sb.AppendLine($"临时目录先不放 MKN：{before} 条线，MKN {(hadBefore ? "有" : "没有")}；放回文件后按重新校准：{after} 条线，MKN {(hasAfter ? "有" : "没有")}。");
            sb.AppendLine($"**判定：{(!hadBefore && hasAfter && after == before + 1 ? "通过" : "待查")}**");
            sb.AppendLine();
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    static void Live(Settings baseSettings, StringBuilder sb)
    {
        var s = Copy(baseSettings, true);
        using var e = new Engine(s);
        sb.AppendLine("## 对着游戏实测（只读 GET）");
        sb.AppendLine();
        bool conn = Wait(() => { lock (e.Sync) return e.Live.Connected && e.Last != null && e.Fp != null && e.Nav.Fusion.Initialized; }, 25);
        string Snap()
        {
            lock (e.Sync)
            {
                var t = e.Last;
                double clockDiff = t?.GameTimeSec is { } g ? Fahrplan.Wrap(e.Clock.Now - g) : double.NaN;
                return $"连接={e.Live.Connected}（{e.Live.Status}），车次={e.ServiceId ?? "-"}，匹配「{e.MatchNote}」，"
                     + $"位置={e.Nav.TotalM / 1000:0.000} km（来源 {e.Nav.Fusion.PrimarySource}，σ {e.Nav.Fusion.SigmaM:0} m，Initialized={e.Nav.Fusion.Initialized}），"
                     + $"车速={t?.SpeedKmh:0.0} km/h，时钟-游戏={clockDiff:0.0} s，"
                     + $"信号={t?.NextSignal ?? "null"} @ {(t?.NextSignalDist is { } d ? $"{d:0} cm（{d / 100:0} m）" : "null")}";
            }
        }
        sb.AppendLine($"- 连上并定位：{conn}");
        sb.AppendLine($"- 校准前：{Snap()}");
        // 原始字段对照：nextSignals 全部
        lock (e.Sync)
            if (e.Last?.Raw["DriverAid"] is { } da)
            {
                var arr = da?["nextSignals"]?.AsArray();
                sb.AppendLine($"- DriverAid.Data：signalAspectClass={da?["signalAspectClass"]}，distanceToSignal={da?["distanceToSignal"]}，nextSignals="
                    + (arr == null ? "无" : string.Join("；", arr.Select(x => $"{x?["value"]}@{x?["distanceToNextSignal"]}"))));
            }
        double posBefore; lock (e.Sync) posBefore = e.Nav.TotalM;
        lock (e.Sync) e.Nav.Fusion.SetS(e.Nav.Fusion.S + 2.0, "测试拉偏");
        Thread.Sleep(1500);
        sb.AppendLine($"- 拉偏 2 km 后：{Snap()}");
        var oldLive = e.Live;
        var t0 = DateTime.UtcNow;
        e.Recalibrate();
        string? note0; lock (e.Sync) note0 = e.RecalNote;
        bool done = Wait(() => { lock (e.Sync) return !e.Recalibrating; }, 12);
        double secs = (DateTime.UtcNow - t0).TotalSeconds;
        string? note; bool newClient; double posAfter;
        lock (e.Sync) { note = e.RecalNote; newClient = !ReferenceEquals(oldLive, e.Live); posAfter = e.Nav.TotalM; }
        sb.AppendLine($"- 触发：提示「{note0}」；完成={done}，用时 {secs:0.0} s，提示「{note}」，接口客户端换新={newClient}");
        sb.AppendLine($"- 校准后：{Snap()}");
        Thread.Sleep(5000);
        sb.AppendLine($"- 5 s 后：{Snap()}");
        sb.AppendLine($"- 校准前位置 {posBefore / 1000:0.000} km → 校准完成时 {posAfter / 1000:0.000} km（差 {(posAfter - posBefore):0} m，车在走的话包含这几秒走的路）");
        sb.AppendLine();
    }
}
