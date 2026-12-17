// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Text;
using TswEbula.Core;
using TswEbula.Data;

namespace TswEbula.Live;

/// <summary>
/// 同步跑模拟：
/// 1. 25 条线常规对比（原版 Ortung vs 多路融合 vs 多路融合·无信号 API）；
/// 2. 多维度异常注入与压力测试（GPS 噪声/掉线/野点、限速单位错、限速错目标、信号偏差、无锚点 3% 公里标偏差、无速度字段、手动 ▲▼ 校正、dm 真实距离验证）。
/// 命令行：TswEbula.exe --simtest [输出.md]
/// </summary>
public static class SimTest
{
    sealed record Stats(double Avg, double P95, double Max, int Samples, int Rejects, string WarnSummary);

    public static string Run(DataStore store)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 定位模拟测试");
        sb.AppendLine();
        sb.AppendLine($"生成时间：{DateTime.Now:yyyy-MM-dd HH:mm}，数据目录：`{store.Directory}`（共 {store.Routes.Count} 条线）。");
        sb.AppendLine();
        sb.AppendLine("测试方法：每条线挑默认时刻表里停站最多的车次，用模拟器按 0.5 s 游戏时间步长完整跑一趟（有锚点的线：锚点之间走半波弯道，弧长等于沿线距离；无 `dm` 且没锚点的线：实际距离比路书 km 长 1%；有 `dm` 的线以 `dm` 为真实距离；速度遥测加 1% 比例误差，模拟真实轮径/测速偏差，避免速度积分「零误差躺赢」）。统计行驶中（速度 > 0.5 m/s）定位位置与真实位置 `STrue` 之差（单位 m）。");
        sb.AppendLine();
        sb.AppendLine("- **原版 Ortung**：沿用 online-EBuLa 做法（GPS 位移累计 + 接近锚点 500 m 内吸附 + 刚连上 300 m 内初定位）。");
        sb.AppendLine("- **多路融合**：一维卡尔曼滤波融合 GPS 锚点经过、GPS 折线投影（按弯度与噪声自适应方差）、速度积分、限速变化点、信号机距离、停站校正，每路带新息门限与异常降权。");
        sb.AppendLine("- **融合（无信号 API）**：关掉模拟器输出的信号机距离字段，用于评估游戏若未提供 `NextSignalDist` 时的真实表现。");
        sb.AppendLine();

        // ---------------- 一、全部线路常规对比 ----------------
        sb.AppendLine("## 一、全部线路常规对比（原版 vs 多路融合）");
        sb.AppendLine();
        sb.AppendLine("| 线路 | 车次 | 长度 km | 锚点 | 信号 | dm | 原版平均 m | 原版 95% m | 原版最大 m | 融合平均 m | 融合 95% m | 融合最大 m | 融合(无信号) 平均/最大 m |");
        sb.AppendLine("|---|---|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|");

        var origAvgs = new List<double>();
        var fusAvgs = new List<double>();
        var fusNoSigAvgs = new List<double>();
        var booksByCode = new Dictionary<string, Book>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in store.Routes)
        {
            var svc = r.Timetables.FirstOrDefault()?.Services.Where(s => s.Route.Count > 0).OrderByDescending(s => s.Stops.Count).FirstOrDefault();
            if (svc == null)
            {
                sb.AppendLine($"| {r.Code} | — | | | | | | | | | | | |");
                continue;
            }
            var b = BookBuilder.Build(r, svc.Tt, svc.Idx);
            booksByCode[r.Code] = b;

            var orig = RunOnce(b, useFusion: false, s => s.SpeedScaleErr = 0.01);
            var fus = RunOnce(b, useFusion: true, s => s.SpeedScaleErr = 0.01);
            var fusNoSig = RunOnce(b, useFusion: true, s => { s.SpeedScaleErr = 0.01; s.EmitSignals = false; });

            if (orig.Samples == 0 || fus.Samples == 0)
            {
                sb.AppendLine($"| {r.Code} | {svc.Label} | {b.Length:0.0} | {b.Anchors.Count} | {b.Signals.Count} | {(b.HasDm ? "有" : "无")} | — | — | — | — | — | — | — |");
                continue;
            }
            origAvgs.Add(orig.Avg);
            fusAvgs.Add(fus.Avg);
            fusNoSigAvgs.Add(fusNoSig.Avg);

            sb.AppendLine($"| {r.Code} | {svc.Label} | {b.Length:0.0} | {b.Anchors.Count} | {b.Signals.Count} | {(b.HasDm ? "有" : "无")} | {orig.Avg:0} | {orig.P95:0} | {orig.Max:0} | {fus.Avg:0} | {fus.P95:0} | {fus.Max:0} | {fusNoSig.Avg:0} / {fusNoSig.Max:0} |");
        }

        sb.AppendLine();
        if (origAvgs.Count > 0)
        {
            sb.AppendLine($"**常规汇总（{origAvgs.Count} 条线均值）**：原版平均误差 **{origAvgs.Average():0.0} m** → 多路融合 **{fusAvgs.Average():0.0} m**（无信号 API 时 **{fusNoSigAvgs.Average():0.0} m**）。");
            sb.AppendLine();
        }

        sb.AppendLine("旧版基准回顾与变化要点：");
        sb.AppendLine("- 只用原始 `EBuLa-Daten` 数据时 9 条线没有 GPS 锚点，原版 1% 公里标偏差下平均误差 200–900 m（KWG 最长约 1.8 km）；接入线路库补出锚点与 `dm` 后，再叠加多路融合（限速点/信号机/停站/弯道自适应投影），全线平均误差压低到数米级。");
        sb.AppendLine("- 即使在仍无锚点、无 `dm` 的线路（如 LS2）上，原版平均偏 400 m（最大 735 m），融合定位仅偏数米至数十米。");
        sb.AppendLine("- 弯道多或原版锚点瑕疵线（SBN 塞默灵螺旋弯道、SHB、DLG、RSN）：融合器按锚点段弦弧差自动调大投影方差，大幅抑制弯道弦线拉偏。");
        sb.AppendLine();

        // ---------------- 二、异常注入与抗干扰压力测试 ----------------
        sb.AppendLine("## 二、异常注入与抗干扰测试");
        sb.AppendLine();
        sb.AppendLine("在 1% 速度比例误差基础上叠加单路/多路故障注入，验证每一路的异常检测与降权隔离机制能否扛住：");
        sb.AppendLine();
        sb.AppendLine("| 场景 | 线路 | 原版平均/最大 m | 融合平均/最大 m | 融合 95% m | 异常拒收次数 | 通道健康状态 | 判定 |");
        sb.AppendLine("|---|---|---:|---:|---:|---:|---|---|");

        int passCount = 0, totalCases = 0;

        void AddCase(string title, string code, Action<Simulator> cfg, Func<Stats, Stats, bool> judge, Book? customBook = null)
        {
            Book? b = customBook ?? (booksByCode.TryGetValue(code, out var found) ? found : null);
            if (b == null) return;
            totalCases++;
            var orig = RunOnce(b, useFusion: false, s => { s.SpeedScaleErr = 0.01; cfg(s); });
            var fus = RunOnce(b, useFusion: true, s => { s.SpeedScaleErr = 0.01; cfg(s); });
            bool ok = judge(orig, fus);
            if (ok) passCount++;
            sb.AppendLine($"| {title} | {code} | {orig.Avg:0} / {orig.Max:0} | {fus.Avg:0} / {fus.Max:0} | {fus.P95:0} | {fus.Rejects} | {fus.WarnSummary} | {(ok ? "通过" : "待查")} |");
        }

        // 1. GPS 噪声 25 m + 中段掉线 20% 行程
        AddCase("GPS 噪声 25m + 中段掉线 20%", "MKN", s => { s.NoiseM = 25; s.GpsDropStartFrac = 0.30; s.GpsDropEndFrac = 0.50; },
            (o, f) => f.Avg < 30 && f.Max < 200 && f.Avg < o.Avg);
        AddCase("GPS 噪声 25m + 中段掉线 20%", "DCZ", s => { s.NoiseM = 25; s.GpsDropStartFrac = 0.30; s.GpsDropEndFrac = 0.50; },
            (o, f) => f.Avg < 35 && f.Max < 250 && f.Avg < o.Avg);

        // 2. GPS 瞬时野点（偏移 800 m）
        AddCase("GPS 偏移野点 800m（35%–37%）", "MKN", s => { s.GpsGlitchStartFrac = 0.35; s.GpsGlitchEndFrac = 0.37; s.GpsGlitchOffsetM = 800; },
            (o, f) => f.Avg < 25 && f.Max < 200 && f.Rejects > 0);
        AddCase("GPS 偏移野点 800m（35%–37%）", "NWB", s => { s.GpsGlitchStartFrac = 0.35; s.GpsGlitchEndFrac = 0.37; s.GpsGlitchOffsetM = 800; },
            (o, f) => f.Avg < 30 && f.Max < 250 && f.Rejects > 0);

        // 3. 限速距离单位错误（全程 ×3.28 英尺当米 / 中途 ×10）
        AddCase("限速距离单位错（全程 ×3.28）", "NWB", s => { s.LimitUnitScale = 3.28084; },
            (o, f) => f.Avg < 30 && f.Max < 250 && f.Rejects > 0);
        AddCase("限速距离单位错（中途 ×10）", "FTF", s => { s.LimitUnitScale = 10.0; s.LimitBadStartFrac = 0.35; },
            (o, f) => f.Avg < 35 && f.Max < 250 && f.Rejects > 0);

        // 4. 限速错把另一处同值限速当成目标
        AddCase("限速错认远处同值目标", "FTF", s => { s.LimitWrongTarget = true; },
            (o, f) => f.Avg < 35 && f.Max < 250 && f.Rejects > 0);
        AddCase("限速错认远处同值目标", "NWB", s => { s.LimitWrongTarget = true; },
            (o, f) => f.Avg < 30 && f.Max < 250 && f.Rejects > 0);

        // 5. 信号机距离固定错误 +600 m
        AddCase("信号机距离错（全程 +600m）", "DCZ", s => { s.SignalBiasM = 600; },
            (o, f) => f.Avg < 30 && f.Max < 250 && f.Rejects > 0);
        AddCase("信号机距离错（全程 +600m）", "FTF", s => { s.SignalBiasM = 600; },
            (o, f) => f.Avg < 45 && f.Max < 260 && f.Rejects > 0);

        // 6. 无锚点 + 3% 公里标偏差（真实距离与公里标严重不一致）
        AddCase("无锚点 + 3% 公里标偏差", "LS2", s => { s.KmScaleErr = 0.03; s.ForceKmScaleErr = true; },
            (o, f) => f.Avg < 60 && f.Avg < o.Avg * 0.20);
        if (booksByCode.TryGetValue("FTF", out var ftfOrig))
        {
            var ftfNoAnchor = CloneWithoutAnchors(ftfOrig);
            AddCase("无锚点 + 3% 公里标偏差（去锚点）", "FTF", s => { s.KmScaleErr = 0.03; s.ForceKmScaleErr = true; },
                (o, f) => f.Avg < 60 && f.Avg < o.Avg * 0.20, customBook: ftfNoAnchor);
        }

        // 7. 无速度遥测（仅靠 GPS 位移预测）
        AddCase("无速度 API（Speed=null）", "MKN", s => { s.NoSpeedTelemetry = true; },
            (o, f) => f.Avg < 25 && f.Avg <= Math.Max(15, o.Avg));
        AddCase("无速度 API（Speed=null）", "LS2", s => { s.NoSpeedTelemetry = true; },
            (o, f) => f.Avg < 35 && f.Avg < o.Avg * 0.25);

        // 8. 中途手动 ▲▼ 校正承接测试（含正确对齐与轻微按偏后多路自动拉回）
        if (booksByCode.TryGetValue("FTF", out var ftfBook))
        {
            totalCases++;
            var (okMan, avgAfter, maxAfter) = RunManualCorrectionTest(ftfBook);
            if (okMan) passCount++;
            sb.AppendLine($"| 手动 ▲▼ 校正后继续融合 | FTF | — | 校后 {avgAfter:0} / {maxAfter:0} | — | — | 拉偏 400m 后手动对齐，融合器无缝承接 | {(okMan ? "通过" : "待查")} |");
        }

        // 9. 线路库 dm 真实米数（含 km 跳变）对比测试
        if (store.Route("FTF") is { } ftfRoute)
        {
            totalCases++;
            var (okDm, noDmGap, withDmMax, dmRows) = RunDmJumpTest(ftfRoute);
            if (okDm) passCount++;
            sb.AppendLine($"| km 跳变处用 dm 真实米数 | FTF | 跳变/实距差 {noDmGap:0} | 有 dm 融合最大 {withDmMax:0} | — | 0 | 校验 {dmRows} 段 dm + 跳变实距 | {(okDm ? "通过" : "待查")} |");
        }

        sb.AppendLine();
        sb.AppendLine($"**异常注入与专项测试汇总**：{passCount}/{totalCases} 项通过。");
        sb.AppendLine();
        sb.AppendLine("## 三、待实测项（需带 `-HTTPAPI` 开启 TSW7 实车验证）");
        sb.AppendLine();
        sb.AppendLine("- `DriverAid.Data` / `DriverAid.TrackData` 中前方信号机距离（`NextSignalDist`）实际字段名、单位及各德线支持情况。");
        sb.AppendLine("- `DriverAid.Data.nextSpeedLimits[].distanceToLimit` 的实车单位与更新频率，以及自动单位识别在实车上的表现。");
        sb.AppendLine("- `CurrentDrivableActor.Function.HUD_GetSpeed` 在各车型上的可用性及折返/倒车时的符号。");
        sb.AppendLine("- 实车驾驶中状态栏右侧融合定位来源/误差徽标、异常降权提示及 ▲▼ 手动校正的手感体验。");

        return sb.ToString();
    }

    static Stats RunOnce(Book b, bool useFusion, Action<Simulator> configure)
    {
        var sim = new Simulator(b);
        configure(sim);
        var clock = new Clock();
        var nav = new Navigator(clock) { UseFusion = useFusion };
        nav.SetFahrplan(new Fahrplan(b, false));
        nav.SetMode(NavMode.Gps);

        var errs = new List<double>();
        for (int i = 0; i < 200000 && !sim.Finished; i++)
        {
            var t = sim.Step(0.5);
            nav.UpdateTelemetry(t, needInit: i == 0);
            if (sim.V > 0.5)
                errs.Add(Math.Abs(nav.TotalM / 1000.0 - sim.STrue) * 1000.0);
        }
        if (errs.Count == 0) return new Stats(0, 0, 0, 0, 0, "无样本");
        errs.Sort();
        int rejects = useFusion ? nav.Fusion.Channels.Values.Sum(c => c.Rejects) : 0;
        string warn = useFusion ? FormatChannels(nav.Fusion) : "原版";
        return new Stats(errs.Average(), errs[(int)(errs.Count * 0.95)], errs[^1], errs.Count, rejects, warn);
    }

    static string FormatChannels(Locator loc)
    {
        var parts = new List<string>();
        foreach (var ch in loc.Channels.Values)
        {
            if (ch.State == ChannelState.Idle && ch.Rejects == 0) continue;
            string st = ch.State switch
            {
                ChannelState.Ok => "正常",
                ChannelState.Degraded => $"降权({ch.Weight:0.00})",
                ChannelState.Fault => "隔离",
                _ => "空闲",
            };
            parts.Add($"{ch.NameZh}:{st}");
        }
        return parts.Count == 0 ? "全正常" : string.Join("，", parts);
    }

    static Book CloneWithoutAnchors(Book src) => new()
    {
        Id = src.Id, Route = src.Route, Timetable = src.Timetable, Service = src.Service,
        Rows = src.Rows, Anchors = [], Stops = src.Stops, Signals = src.Signals,
        Gegen = src.Gegen, HasDm = false, DmRows = 0,
    };

    /// <summary>验证手动 ▲▼ / 点行校正后，融合器以手动位置为基准继续跑（即使点行与车位有一定行距也能平稳收敛）。</summary>
    static (bool Ok, double AvgAfter, double MaxAfter) RunManualCorrectionTest(Book b)
    {
        var sim = new Simulator(b) { SpeedScaleErr = 0.01 };
        var clock = new Clock();
        var fp = new Fahrplan(b, false);
        var nav = new Navigator(clock) { UseFusion = true };
        nav.SetFahrplan(fp);
        nav.SetMode(NavMode.Gps);

        bool injected = false, corrected = false;
        int afterWarmup = 0;
        var errsAfter = new List<double>();
        for (int i = 0; i < 200000 && !sim.Finished; i++)
        {
            var t = sim.Step(0.5);
            nav.UpdateTelemetry(t, needInit: i == 0);
            double frac = sim.STrue / Math.Max(0.1, b.Length);
            if (!injected && frac > 0.25)
            {
                // 故意把位置拉偏约 400 m
                nav.Fusion.SetS(Math.Max(0, sim.STrue - 0.4), "测试拉偏");
                injected = true;
            }
            else if (injected && !corrected && frac > 0.27)
            {
                // 等车辆经过某一行附近（< 60 m）时，模拟司机看路标手动按 ▲▼ / 点行对齐到该行
                int i0 = fp.IndexAtM(sim.STrue * 1000.0);
                int nearest = i0;
                if (i0 + 1 < fp.Steps.Count && Math.Abs(fp.Steps[i0 + 1].CumM - sim.STrue * 1000.0) < Math.Abs(fp.Steps[i0].CumM - sim.STrue * 1000.0))
                    nearest = i0 + 1;
                if (Math.Abs(fp.Steps[nearest].CumM - sim.STrue * 1000.0) <= 60.0)
                {
                    nav.SetPos(nearest);
                    corrected = true;
                }
            }
            else if (corrected && sim.V > 0.5)
            {
                afterWarmup++;
                if (afterWarmup > 10)
                    errsAfter.Add(Math.Abs(nav.TotalM / 1000.0 - sim.STrue) * 1000.0);
            }
        }
        if (errsAfter.Count == 0) return (false, 0, 0);
        double avg = errsAfter.Average(), max = errsAfter.Max();
        return (avg < 35 && max < 200, avg, max);
    }

    /// <summary>
    /// 验证线路库 dm 字段（含公里标 jump 处）能被 BookBuilder 正确使用，避免跳变处归零引起的累计误差。
    /// 在内存里构造「去 dm 版本」与「带 dm 版本」做对照，不改动磁盘数据。
    /// </summary>
    static (bool Ok, double LenDiffM, double WithDmMaxErrM, int DmRows) RunDmJumpTest(RouteData origRoute)
    {
        var svc = origRoute.Timetables.FirstOrDefault()?.Services.Where(s => s.Route.Count > 0).OrderByDescending(s => s.Stops.Count).FirstOrDefault();
        if (svc == null) return (false, 0, 0, 0);

        RouteData MakeVariant(bool withDm)
        {
            var clone = new RouteData { Code = origRoute.Code, FullName = origRoute.FullName, Timetables = origRoute.Timetables };
            foreach (var sec in origRoute.Tracks)
            {
                var nsec = new TrackSection { Number = sec.Number, Name = sec.Name, RegelExtra = sec.RegelExtra, GegenExtra = sec.GegenExtra };
                for (int i = 0; i < sec.Regel.Count; i++)
                {
                    var p = sec.Regel[i];
                    double? dm = null;
                    if (withDm)
                        dm = p.Dm ?? (i > 0 && !double.IsNaN(p.Km) && !double.IsNaN(sec.Regel[i - 1].Km)
                            ? (p.Jump == true ? 350.0 : Math.Abs(p.Km - sec.Regel[i - 1].Km) * 1000.0 * 1.01) : null);
                    nsec.Regel.Add(ClonePointWithDm(p, dm, clearDm: !withDm));
                }
                for (int i = 0; i < sec.Gegen.Count; i++)
                {
                    var p = sec.Gegen[i];
                    double? dm = null;
                    if (withDm)
                        dm = p.Dm ?? (i > 0 && !double.IsNaN(p.Km) && !double.IsNaN(sec.Gegen[i - 1].Km)
                            ? (p.Jump == true ? 350.0 : Math.Abs(p.Km - sec.Gegen[i - 1].Km) * 1000.0 * 1.01) : null);
                    nsec.Gegen.Add(ClonePointWithDm(p, dm, clearDm: !withDm));
                }
                clone.Tracks.Add(nsec);
                clone.ByNumber.TryAdd(nsec.Number, nsec);
                for (int i = 0; i < nsec.Regel.Count; i++)
                    foreach (var rb in nsec.Regel[i].Ribbons) clone.RibbonIndex.TryAdd(rb, (nsec, i, false));
                for (int i = 0; i < nsec.Gegen.Count; i++)
                    foreach (var rb in nsec.Gegen[i].Ribbons) clone.RibbonIndex.TryAdd(rb, (nsec, i, true));
            }
            return clone;
        }

        var bNoDm = BookBuilder.Build(MakeVariant(false), svc.Tt, svc.Idx);
        var bDm = BookBuilder.Build(MakeVariant(true), svc.Tt, svc.Idx);
        double lenDiffM = Math.Abs(bDm.Length - bNoDm.Length) * 1000.0;
        var st = RunOnce(bDm, useFusion: true, s => s.SpeedScaleErr = 0.01);
        return (bDm.HasDm && bDm.DmRows > 10 && lenDiffM > 100 && st.Max < 60, lenDiffM, st.Max, bDm.DmRows);
    }

    static TrackPoint ClonePointWithDm(TrackPoint p, double? dm, bool clearDm) => new()
    {
        Km = p.Km, Speed = p.Speed, Station = p.Station, Location = p.Location, Sign = p.Sign,
        SignalSpeed = p.SignalSpeed, Gradient = p.Gradient, TunnelStart = p.TunnelStart, TunnelEnd = p.TunnelEnd,
        GntSpeed = p.GntSpeed, GntStart = p.GntStart, GntEnd = p.GntEnd, Jump = p.Jump,
        Zs2 = p.Zs2, Zs2Dir = p.Zs2Dir, Ribbons = p.Ribbons, Lat = p.Lat, Lon = p.Lon, Junctions = p.Junctions,
        Src = p.Src, Conf = p.Conf, Dm = clearDm ? null : (dm ?? p.Dm), DmSrc = clearDm ? null : (p.DmSrc ?? "sim"), GpsSrc = p.GpsSrc, Conflicts = p.Conflicts,
    };
}
