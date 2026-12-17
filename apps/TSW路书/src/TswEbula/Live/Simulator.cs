// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using TswEbula.Data;

namespace TswEbula.Live;

/// <summary>
/// 模拟/回放：沿某个车次的路书开一趟车，产出和实时一样的遥测（GPS、速度、游戏时间、前方限速、前方信号机）。
/// 支持注入各类现实/极端误差用于定位压力测试：
///  · 有锚点的线：真实轨迹在锚点折线两侧走弯道（弧长 = 沿线距离）；
///  · 无 dm 且没锚点的线：真实距离 = 路书 km × (1 + KmScaleErr)，模拟公里标和实际距离出入；
///  · 可选注入：GPS 噪声、GPS 掉线区间、GPS 野点偏移、限速距离单位错、限速错认另一同值点、信号机距离偏差、无速度遥测。
/// </summary>
public sealed class Simulator
{
    public Book Book { get; }
    public double STrue { get; private set; }  // 真实位置（路书 km）
    public double V { get; private set; }      // 真实速度（m/s）
    public double TimeSec { get; private set; }
    public double Speedup { get; set; } = 1;
    public bool Finished { get; private set; }

    /// <summary>公里标与真实距离的比例偏差（例如 0.01 = 真实距离比路书 km 长 1%）。有 dm 时默认按 0 处理。</summary>
    public double KmScaleErr { get; set; } = 0.01;
    /// <summary>即使有锚点或有 dm 也强制应用 KmScaleErr（压力测试用）。</summary>
    public bool ForceKmScaleErr { get; set; }
    public double LateralM { get; set; } = 35;
    /// <summary>GPS 随机噪声幅度（米）。游戏本身坐标无噪声，默认 0。</summary>
    public double NoiseM { get; set; } = 0;
    /// <summary>是否输出前方信号机遥测（默认 true；设 false 可测试无信号 API 场景）。</summary>
    public bool EmitSignals { get; set; } = true;
    /// <summary>是否隐藏速度遥测（SpeedKmh = null），模拟无 HUD_GetSpeed 车型。</summary>
    public bool NoSpeedTelemetry { get; set; }
    /// <summary>速度表比例误差（例如 0.01 = 读数偏高 1%，模拟轮径/空转/里程偏差）。</summary>
    public double SpeedScaleErr { get; set; } = 0;

    // ---- 异常注入开关（默认关闭） ----
    /// <summary>GPS 掉线区间（按行程比例 0..1，负值表示关闭）。</summary>
    public double GpsDropStartFrac { get; set; } = -1;
    public double GpsDropEndFrac { get; set; } = -1;

    /// <summary>GPS 野点偏移区间与偏移量（米，负区间表示关闭）。</summary>
    public double GpsGlitchStartFrac { get; set; } = -1;
    public double GpsGlitchEndFrac { get; set; } = -1;
    public double GpsGlitchOffsetM { get; set; } = 0;

    /// <summary>限速距离错误倍率（1.0 = 正常；如 3.28084 模拟英尺当米，10 模拟单位错 10 倍）。</summary>
    public double LimitUnitScale { get; set; } = 1.0;
    /// <summary>限速距离错误倍率生效的起始行程比例（默认 0 全程）。</summary>
    public double LimitBadStartFrac { get; set; } = 0;
    /// <summary>模拟限速点错报成更远处另一同值限速（或附加大偏移）。</summary>
    public bool LimitWrongTarget { get; set; }

    /// <summary>演示用临时限速：全程 35% 处放一段 800 m 的 La（环境变量 TSW_SIM_LA=1 时打开）。</summary>
    public bool DemoLa { get; set; }

    /// <summary>信号机距离固定偏置（米）与错误倍率。</summary>
    public double SignalBiasM { get; set; } = 0;
    public double SignalUnitScale { get; set; } = 1.0;

    /// <summary>当前行程真实距离相对路书 S 的比例：有 dm 时以 dm 为真实距离（1.0）。</summary>
    double RealScale => ForceKmScaleErr ? (1.0 + KmScaleErr)
        : (Book.HasDm || Book.Anchors.Count >= 2) ? 1.0 : (1.0 + KmScaleErr);

    int _nextStop;
    double _dwellUntil = -1;
    readonly double _t0;
    static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    readonly Random _rnd = new(7);
    readonly double _vmax;
    System.Threading.Timer? _timer;
    public event Action<Telemetry>? OnTelemetry;

    public Simulator(Book book, double? startS = null)
    {
        Book = book;
        _vmax = (book.Service.Vmax ?? 160) / 3.6;
        var first = book.Stops.FirstOrDefault();
        STrue = startS ?? first?.S ?? 0;
        _nextStop = book.Stops.FindIndex(s => s.S > STrue + 0.02 && !IsPass(s));
        if (_nextStop < 0) _nextStop = book.Stops.Count;
        double t0 = first?.Def.Dep ?? first?.Def.Arr ?? book.Service.StartTime ?? 8 * 3600;
        TimeSec = startS.HasValue ? EstimateTime(STrue) : t0 - 45;
        if (!startS.HasValue && first != null) _dwellUntil = t0;
        _t0 = TimeSec;
    }

    double EstimateTime(double s)
    {
        BookStop? p = null, n = null;
        foreach (var st in Book.Stops) { if (st.S <= s) p = st; else { n = st; break; } }
        if (p == null) return (n?.Def.Arr ?? 8 * 3600) - 120;
        if (n == null) return p.Def.Dep ?? p.Def.Arr ?? 8 * 3600;
        double a = p.Def.Dep ?? p.Def.Arr ?? 0, b = n.Def.Arr ?? n.Def.Dep ?? a;
        return a + (b - a) * (s - p.S) / Math.Max(1e-6, n.S - p.S);
    }

    public static bool IsPass(BookStop s) => s.Def.Arr == s.Def.Dep && s.Def.DoorSide == null;

    public void Start(int tickMs = 200)
    {
        _timer?.Dispose();
        _timer = new System.Threading.Timer(_ =>
        {
            if (Finished) return;
            try { OnTelemetry?.Invoke(Step(tickMs / 1000.0 * Speedup)); } catch { }
        }, null, 0, tickMs);
    }

    public void Stop() { _timer?.Dispose(); _timer = null; }

    int LimitAt(double s) => Math.Min(Book.SpeedAt(s) ?? 80, (int)Math.Round(_vmax * 3.6));

    /// <summary>前进 dt 秒（游戏时间），返回这一刻的遥测。大步长时内部切成 ≤0.5 s 的小步。</summary>
    public Telemetry Step(double dt)
    {
        while (dt > 1e-9)
        {
            double h = Math.Min(0.5, dt);
            Integrate(h);
            dt -= h;
        }
        return Emit();
    }

    void Integrate(double h)
    {
        TimeSec += h;
        if (_dwellUntil >= 0)
        {
            if (TimeSec < _dwellUntil) { V = 0; return; }
            _dwellUntil = -1;
        }
        if (STrue >= Book.Length - 1e-4) { V = 0; Finished = true; return; }

        double scale = RealScale;
        const double acc = 0.55, dec = 0.6;
        double vAllowed = LimitAt(STrue) / 3.6;
        // 前方降速
        int i0 = Book.RowAt(STrue);
        for (int i = i0; i < Book.Rows.Count; i++)
        {
            var r = Book.Rows[i];
            double dist = (r.S - STrue) * 1000 * scale;
            if (dist > 4000) break;
            if (dist < 0 || !r.VChange) continue;
            double vt = LimitAt(r.S) / 3.6;
            vAllowed = Math.Min(vAllowed, Math.Sqrt(vt * vt + 2 * dec * Math.Max(0, dist)));
        }
        // 下一停站
        double distStop = double.MaxValue;
        if (_nextStop < Book.Stops.Count)
        {
            distStop = (Book.Stops[_nextStop].S - STrue) * 1000 * scale;
            vAllowed = Math.Min(vAllowed, Math.Sqrt(2 * dec * Math.Max(0, distStop)) + 0.3);
        }
        vAllowed = Math.Max(0, vAllowed - 0.3);
        V = V < vAllowed ? Math.Min(vAllowed, V + acc * h) : Math.Max(vAllowed, V - dec * 1.6 * h);
        // 真实物理位移 V*h 换算回当前路书坐标 S
        double ds = V * h / 1000.0 / scale;
        if (_nextStop < Book.Stops.Count && distStop / 1000.0 / scale <= ds + 0.002)
        {
            var st = Book.Stops[_nextStop];
            STrue = st.S;
            V = 0;
            _dwellUntil = Math.Max(TimeSec + 25, st.Def.Dep ?? 0);
            _nextStop = Book.Stops.FindIndex(_nextStop + 1, s => !IsPass(s));
            if (_nextStop < 0) _nextStop = Book.Stops.Count;
            return;
        }
        STrue = Math.Min(Book.Length, STrue + ds);
    }

    // 「真实世界」坐标：锚点处正好在锚点上；锚点之间走一段半波弯道，弧长 = 沿线距离（像真实线路一样比直线长）
    (double Lat, double Lon) World(double s)
    {
        var A = Book.Anchors;
        if (A.Count >= 2)
        {
            int k = 1;
            while (k < A.Count - 1 && A[k].S < s) k++;
            var a = A[k - 1]; var b = A[k];
            double kLat = 111195, kLon = 111195 * Math.Cos(a.Lat * Math.PI / 180);
            double ex = (b.Lon - a.Lon) * kLon, ey = (b.Lat - a.Lat) * kLat;
            double L = Math.Sqrt(ex * ex + ey * ey), D = (b.S - a.S) * 1000;
            if (L < 1) return (a.Lat, a.Lon);
            double ux = ex / L, uy = ey / L;
            double x, y;
            if (s < a.S || s > b.S)
            {
                var o = s < a.S ? a : b;
                double dm = (s - o.S) * 1000 * RealScale;
                x = (o.Lon - a.Lon) * kLon + ux * dm; y = (o.Lat - a.Lat) * kLat + uy * dm;
            }
            else
            {
                double f = (s - a.S) / Math.Max(1e-9, b.S - a.S);
                double amp = D > L * 1.001 ? Math.Min(L / 2, 2 * L / Math.PI * Math.Sqrt(D / L - 1)) : 0;
                double off = amp * Math.Sin(Math.PI * f);
                x = ux * L * f - uy * off; y = uy * L * f + ux * off;
            }
            return (a.Lat + y / kLat, a.Lon + x / kLon);
        }
        // 没锚点：在一条假想的南北向直线上走，真实距离 = 路书 km × RealScale
        return (49.0 + s * RealScale / 111.195, 8.0);
    }

    double Noise(double m) => m <= 0 ? 0 : (_rnd.NextDouble() * 2 - 1) * m;

    Telemetry Emit()
    {
        double frac = Book.Length > 1e-6 ? STrue / Book.Length : 0;
        bool gpsDropped = GpsDropStartFrac >= 0 && frac >= GpsDropStartFrac && frac <= GpsDropEndFrac;

        double? outLat = null, outLon = null;
        if (!gpsDropped)
        {
            var (la, lo) = World(STrue);
            if (NoiseM > 0)
            {
                la += Noise(NoiseM) / 111195.0;
                lo += Noise(NoiseM) / 111195.0 / Math.Cos(la * Math.PI / 180.0);
            }
            if (GpsGlitchStartFrac >= 0 && frac >= GpsGlitchStartFrac && frac <= GpsGlitchEndFrac && Math.Abs(GpsGlitchOffsetM) > 0)
            {
                // 注入横向/东北向 GPS 野点偏移
                la += GpsGlitchOffsetM * 0.7071 / 111195.0;
                lo += GpsGlitchOffsetM * 0.7071 / 111195.0 / Math.Cos(la * Math.PI / 180.0);
            }
            outLat = la;
            outLon = lo;
        }

        var svc = Book.Service;
        var t = new Telemetry
        {
            Source = "sim",
            At = Epoch.AddSeconds(TimeSec - _t0),   // 虚拟时钟：加速/同步步进时定位也按游戏时间算
            GameTimeSec = TimeSec,
            GameTimeIso = $"2026-01-01T{UeTime.Hhmm(TimeSec, true)}",
            ServiceName = string.IsNullOrEmpty(svc.Service) ? svc.Number : svc.Service,
            Vehicle = svc.Info.Vehicle,
            Lat = outLat,
            Lon = outLon,
            SpeedKmh = NoSpeedTelemetry ? null : V * 3.6 * (1.0 + SpeedScaleErr),
            LimitKmh = LimitAt(STrue),
        };

        double scale = RealScale;
        double limScale = frac >= LimitBadStartFrac ? LimitUnitScale : 1.0;

        int i0 = Book.RowAt(STrue + 1e-6);
        int? cur = Book.SpeedAt(STrue);
        for (int i = i0; i < Book.Rows.Count && t.NextLimits.Count < 3; i++)
        {
            var r = Book.Rows[i];
            if (r.S <= STrue || !r.VChange || r.V == null || r.V == cur) continue;
            double dm = (r.S - STrue) * 1000 * scale;
            if (dm > 6000) break;

            double reportedDm = dm * limScale;
            if (LimitWrongTarget && t.NextLimits.Count == 0)
            {
                // 故障注入：把下一限速的距离替换成更远处另一处同值限速的距离（若找不到则错加 +900 m）
                double? altDm = null;
                for (int j = i + 1; j < Book.Rows.Count; j++)
                {
                    var r2 = Book.Rows[j];
                    if (r2.VChange && r2.V == r.V)
                    {
                        double d2 = (r2.S - STrue) * 1000 * scale;
                        if (d2 - dm >= 500 && d2 <= 3800) { altDm = d2; break; }
                    }
                }
                reportedDm = (altDm ?? (dm + 900.0)) * limScale;
            }
            t.NextLimits.Add(new LimitAhead(r.V.Value, reportedDm, "Permanent"));
            cur = r.V;
        }

        if (DemoLa && Book.Rows.Count > 1)
        {
            double s0 = Book.Rows[^1].S * 0.35, s1 = s0 + 0.8;
            int lv = (t.LimitKmh ?? 100) > 60 ? 60 : 40;
            double dm = (s0 - STrue) * 1000 * scale;
            if (dm > 0 && dm < 3000) t.TempLimitsAhead.Add(new LimitAhead(lv, dm, "TemporarySpeedLimit"));
            if (STrue >= s0 && STrue < s1) t.LimitKmh = lv;
            if (t.TempLimitsAhead.Count > 0) { t.NextTempLimit = lv; t.NextTempLimitDist = dm; }
        }

        if (EmitSignals && Book.Signals.Count > 0)
        {
            foreach (var sig in Book.Signals)
            {
                if (sig.S <= STrue + 0.002) continue;
                double dm = (sig.S - STrue) * 1000 * scale;
                if (dm > 4000) break;
                t.NextSignal = sig.Name;
                t.NextSignalDist = Math.Max(1.0, dm * SignalUnitScale + SignalBiasM);
                break;
            }
        }
        return t;
    }
}
