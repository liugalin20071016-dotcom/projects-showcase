// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using TswEbula.Data;

namespace TswEbula.Live;

public sealed record FixEvent(DateTime At, string Source, double DeltaM, double S);

/// <summary>参与多路融合的观测通道。</summary>
public enum FusionChannel
{
    GpsAnchor,
    GpsProj,
    SpeedLimit,
    Signal,
    Stop,
}

/// <summary>单路传感/事件通道的健康状态。</summary>
public enum ChannelState
{
    Idle,       // 尚未收到有效数据
    Ok,         // 正常参与融合
    Degraded,   // 检测到异常或高噪声，已降低权重
    Fault,      // 连续异常，已隔离（仅监测恢复）
}

/// <summary>各通道的实时健康统计与动态权重。</summary>
public sealed class ChannelHealth
{
    public FusionChannel Id { get; }
    public string NameZh { get; }
    public string NameDe { get; }
    public ChannelState State { get; internal set; } = ChannelState.Idle;
    public double Weight { get; internal set; } = 1.0;
    public int ConsecutiveRejects { get; internal set; }
    public int ConsecutiveRecover { get; internal set; }
    public int Accepts { get; internal set; }
    public int Rejects { get; internal set; }
    public double LastInnovM { get; internal set; }
    public DateTime LastUpdateAt { get; internal set; }

    public ChannelHealth(FusionChannel id, string nameZh, string nameDe)
    {
        Id = id;
        NameZh = nameZh;
        NameDe = nameDe;
    }

    internal void Reset()
    {
        State = ChannelState.Idle;
        Weight = 1.0;
        ConsecutiveRejects = 0;
        ConsecutiveRecover = 0;
        Accepts = 0;
        Rejects = 0;
        LastInnovM = 0;
        LastUpdateAt = default;
    }
}

/// <summary>
/// 一维卡尔曼多路融合定位器：将遥测融合为路书上的累计位置 S（km）及不确定度 SigmaM（m）。
/// 预测步：速度积分（优先，抗 GPS 噪声与掉线）或 GPS 位移累计。
/// 观测步：① 经过 GPS 锚点 ② 锚点折线投影（按弯度与噪声自适应方差）
///         ③ 限速变化点（带单位自检与歧义拒收） ④ 信号机距离反推（路书信号 + Extra）
///         ⑤ 停站校正 ⑥ 手动 ▲▼ / 点行校正（立即置位并继续融合）。
/// 每一路均有新息门限与运动学一致性检测：新息过大则拒收，连续异常自动降权乃至隔离。
/// </summary>
public sealed class Locator
{
    public Book? Book { get; private set; }
    public double S => _x / 1000.0;
    public double PositionM => _x;
    public double SigmaM => Math.Sqrt(Math.Max(1.0, _p));
    public bool Initialized { get; private set; }
    public double SpeedKmh { get; private set; }
    public double SinceFixM { get; private set; }
    public FixEvent? LastFix { get; private set; }
    public List<FixEvent> Fixes { get; } = [];
    public double DistScale { get; private set; } = 1;   // API 限速距离单位换算到米
    public bool DistUnitLocked => _unitLocked;
    public string DistUnit => DistScale switch { 1 => "m", 0.01 => "cm", 1000 => "km", _ => DistScale.ToString("0.###") };
    public bool StoppedAtStation { get; private set; }
    public double StillSeconds { get; private set; }
    public bool GpsLost { get; private set; }
    public string PrimarySource { get; private set; } = "";
    public string PrimarySourceDe { get; private set; } = "";
    public IReadOnlyDictionary<FusionChannel, ChannelHealth> Channels => _channels;

    /// <summary>置信度百分比（0–100），由位置不确定度 SigmaM 换算。</summary>
    public int ConfidencePct
    {
        get
        {
            double sig = SigmaM;
            if (!Initialized) return Math.Clamp((int)Math.Round(60 - sig / 15), 10, 60);
            if (sig <= 15) return 99;
            if (sig <= 40) return (int)Math.Round(99 - (sig - 15) * 0.56);   // 99 -> 85
            if (sig <= 120) return (int)Math.Round(85 - (sig - 40) * 0.375); // 85 -> 55
            if (sig <= 400) return (int)Math.Round(55 - (sig - 120) * 0.125);// 55 -> 20
            return Math.Clamp((int)Math.Round(20 - (sig - 400) * 0.02), 5, 20);
        }
    }

    /// <summary>是否存在任一通道降权/故障或 GPS 掉线。</summary>
    public bool HasWarning => GpsLost || _channels.Values.Any(c => c.State is ChannelState.Degraded or ChannelState.Fault);

    /// <summary>供界面状态栏右侧显示的紧凑状态文案（低调不抢眼）。</summary>
    public string StatusSummary(bool zh)
    {
        if (Book == null) return "";
        string src = zh
            ? (string.IsNullOrEmpty(PrimarySource) ? "待定位" : PrimarySource)
            : (string.IsNullOrEmpty(PrimarySourceDe) ? "Init" : PrimarySourceDe);
        int sig = (int)Math.Round(SigmaM / 5.0) * 5;
        sig = Math.Max(5, sig);
        string text = $"{src} ±{sig}m";
        var warns = new List<string>();
        if (GpsLost) warns.Add("GPS");
        foreach (var ch in _channels.Values)
        {
            if (ch.State is ChannelState.Degraded or ChannelState.Fault)
            {
                string wn = zh ? ch.NameZh : ch.NameDe;
                if (!warns.Contains(wn)) warns.Add(wn);
            }
        }
        if (warns.Count > 0) text += " !" + string.Join("/", warns.Take(2));
        return text;
    }

    /// <summary>供画面重画指纹使用的量化键，避免微小数值波动引起频繁重绘。</summary>
    public int DisplayKey()
    {
        var h = new HashCode();
        h.Add(PrimarySource);
        h.Add(GpsLost);
        h.Add((int)Math.Round(SigmaM / 10.0));
        foreach (var ch in _channels.Values) h.Add(ch.State);
        return h.ToHashCode();
    }

    double _x;          // 估计位置（m）
    double _p = 40000;  // 估计方差（m^2），默认 σ = 200 m
    double? _lat, _lon;
    DateTime _at;
    double _gpsNoiseEma;
    int _gpsLostSteps;

    // 野点 / 瞬移甄别状态
    int _glitchStreak;
    double _glitchLat, _glitchLon;
    double? _lastGameTime;

    // 锚点经过与停站去重
    readonly Dictionary<int, double> _anchorMin = [];
    readonly HashSet<int> _anchorUsed = [];
    readonly HashSet<int> _stopUsed = [];

    // 限速距离单位与变化率一致性监控
    double? _uPrevD, _uPrevV;
    double _uMoved;
    readonly List<double> _uRatios = [];
    bool _unitLocked;
    bool _limitRateBad;
    int _limitBadUnitStreak;

    // 信号机距离变化率一致性监控
    double? _sigPrevD;
    double _sigMoved;
    bool _sigRateBad;

    // 跨通道共识防锁死：记录各通道最近一次被拒收时的观测位置 (时间, 目标米数)
    readonly Dictionary<FusionChannel, (DateTime At, double ZM)> _lastRejectedZ = [];

    readonly Dictionary<FusionChannel, ChannelHealth> _channels = new()
    {
        [FusionChannel.GpsAnchor] = new(FusionChannel.GpsAnchor, "锚点", "GPS"),
        [FusionChannel.GpsProj] = new(FusionChannel.GpsProj, "GPS", "GPS"),
        [FusionChannel.SpeedLimit] = new(FusionChannel.SpeedLimit, "限速", "V"),
        [FusionChannel.Signal] = new(FusionChannel.Signal, "信号", "Sig"),
        [FusionChannel.Stop] = new(FusionChannel.Stop, "停站", "Halt"),
    };

    public void SetBook(Book? b, Telemetry? t, double? keepSKm = null)
    {
        Book = b;
        Initialized = false;
        _anchorMin.Clear();
        _anchorUsed.Clear();
        _stopUsed.Clear();
        Fixes.Clear();
        LastFix = null;
        SinceFixM = 0;
        StoppedAtStation = false;
        StillSeconds = 0;
        GpsLost = false;
        _gpsLostSteps = 0;
        _gpsNoiseEma = 0;
        _glitchStreak = 0;
        _lat = null; _lon = null; _at = default; _lastGameTime = null;
        _uPrevD = null; _uPrevV = null; _uMoved = 0; _uRatios.Clear();
        _unitLocked = false; DistScale = 1; _limitRateBad = false; _limitBadUnitStreak = 0;
        _sigPrevD = null; _sigMoved = 0; _sigRateBad = false;
        _lastRejectedZ.Clear();
        PrimarySource = ""; PrimarySourceDe = "";
        foreach (var ch in _channels.Values) ch.Reset();

        _x = 0;
        _p = 250 * 250;
        if (b == null) return;
        if (keepSKm.HasValue)
        {
            _x = Math.Clamp(keepSKm.Value * 1000.0, 0, b.Length * 1000.0);
            _p = 40 * 40;
            Initialized = true;
            PrimarySource = "承接"; PrimarySourceDe = "Keep";
            return;
        }
        Init(t);
    }

    /// <summary>尝试仅用 GPS 对当前路书做初定位（离锚点折线 300 m 以内才生效）。</summary>
    public bool TryInitGps(Telemetry t)
    {
        if (Book == null || Book.Anchors.Count < 2) return false;
        if (t.Lat is not { } la || t.Lon is not { } lo || (la == 0 && lo == 0)) return false;
        var best = Book.ProjectSegments(la, lo, 8).FirstOrDefault();
        if (best == default || best.Off > 300) return false;
        _x = Math.Clamp(best.S * 1000.0, 0, Book.Length * 1000.0);
        double sig = 30.0 + best.Off * 1.5;
        _p = sig * sig;
        _lat = la; _lon = lo; _at = t.At;
        Initialized = true;
        SinceFixM = 0;
        _anchorMin.Clear();
        _anchorUsed.RemoveWhere(k => k < Book.Anchors.Count && Book.Anchors[k].S > S - 0.1);
        _stopUsed.RemoveWhere(idx => Book.Stops.Any(st => st.Index == idx && st.S > S - 0.1));
        _channels[FusionChannel.GpsProj].State = ChannelState.Ok;
        RecordFix("GPS 初定位", "GPS", "GPS", 0, forceRecord: true);
        return true;
    }

    void Init(Telemetry? t)
    {
        var b = Book!;
        if (t?.Lat is { } la && t.Lon is { } lo && !(la == 0 && lo == 0) && b.Anchors.Count >= 2)
        {
            var segs = b.ProjectSegments(la, lo, 8);
            var best = segs.FirstOrDefault();
            if (best != default && best.Off < 300)
            {
                _x = Math.Clamp(best.S * 1000.0, 0, b.Length * 1000.0);
                double sig = 30.0 + best.Off * 1.5;
                _p = sig * sig;
                Initialized = true;
                RecordFix("GPS 初定位", "GPS", "GPS", 0, forceRecord: true);
                _channels[FusionChannel.GpsProj].State = ChannelState.Ok;
                return;
            }
        }
        // 没有锚点或离折线较远：从第一个停站起步，给较大初始不确定度以便尽快由限速/信号/停站收口
        double s0 = b.Stops.Count > 0 ? b.Stops[0].S : 0;
        _x = Math.Clamp(s0 * 1000.0, 0, b.Length * 1000.0);
        _p = 250 * 250;
        Initialized = false;
        RecordFix("起点（第一个停站）", "起点", "Start", 0, forceRecord: true);
    }

    void RecordFix(string label, string srcZh, string srcDe, double deltaM, bool forceRecord = false)
    {
        var ev = new FixEvent(_at == default ? DateTime.UtcNow : _at, label, deltaM, S);
        if (forceRecord || Math.Abs(deltaM) >= 3)
        {
            Fixes.Add(ev);
            if (Fixes.Count > 80) Fixes.RemoveAt(0);
        }
        LastFix = ev;
        PrimarySource = srcZh;
        PrimarySourceDe = srcDe;
    }

    /// <summary>手动微调（▲▼），以手动位置为准重新建立高置信度基准继续融合。</summary>
    public void Nudge(double dkm)
    {
        if (Book == null) return;
        SetS(S + dkm, dkm >= 0 ? "手动 ▲" : "手动 ▼");
    }

    /// <summary>手动定位到指定公里位置（▲▼ 或点行），之后融合器从此处继续跑。</summary>
    public void SetS(double sKm, string label = "手动定位")
    {
        if (Book == null) return;
        double before = _x;
        _x = Math.Clamp(sKm * 1000.0, 0, Book.Length * 1000.0);
        _p = 45.0 * 45.0; // 手动校正给予较高置信度（σ = 45 m），同时允许后续高精度锚点平滑微调
        Initialized = true;
        SinceFixM = 0;
        _anchorMin.Clear();
        _lastRejectedZ.Clear();
        // 往回校正时，清除位于新位置前方的已用锚点/停站，便于再次触发
        _anchorUsed.RemoveWhere(k => k < Book.Anchors.Count && Book.Anchors[k].S > S - 0.1);
        _stopUsed.RemoveWhere(idx => Book.Stops.Any(st => st.Index == idx && st.S > S - 0.1));
        RecordFix(label, "手动", "Man", _x - before, forceRecord: true);
    }

    /// <summary>主入口：输入一帧遥测，执行预测步与多路观测融合。</summary>
    public void Update(Telemetry t)
    {
        var b = Book;
        if (b == null)
        {
            if (t.Lat.HasValue && t.Lon.HasValue) { _lat = t.Lat; _lon = t.Lon; }
            _at = t.At;
            return;
        }
        double dt = _at == default ? 0 : Math.Clamp((t.At - _at).TotalSeconds, 0, 10);
        bool timeJumped = _lastGameTime.HasValue && t.GameTimeSec.HasValue && Math.Abs(t.GameTimeSec.Value - _lastGameTime.Value) > 120;
        if (t.GameTimeSec.HasValue) _lastGameTime = t.GameTimeSec;

        bool haveGps = t.Lat is { } curLat && t.Lon is { } curLon && !(curLat == 0 && curLon == 0);
        bool gpsValidThisFrame = false;
        double dGps = 0;

        // ---- 1. GPS 有效性检查、掉线与野点/瞬移识别 ----
        if (!haveGps)
        {
            GpsLost = true;
            _gpsLostSteps++;
            // 清空上一帧 GPS，避免掉线恢复后把跨越数公里的直线距离错算成一帧位移
            _lat = null; _lon = null;
            _glitchStreak = 0;
        }
        else
        {
            GpsLost = false;
            _gpsLostSteps = 0;
            if (_lat.HasValue && _lon.HasValue)
            {
                double rawD = Geo.Distance(_lat.Value, _lon.Value, t.Lat!.Value, t.Lon!.Value);
                double vBound = Math.Max(Math.Max(SpeedKmh, t.SpeedKmh ?? 0) / 3.6, 85.0);
                double jumpThresh = Math.Max(350.0, vBound * Math.Max(dt, 0.5) * 3.0 + 200.0);

                if (rawD > jumpThresh)
                {
                    // 先检查该 GPS 是否其实已经恢复到当前预测轨道附近（旧 _lat/_lon 可能因长时间野点而过期）
                    bool matchesPredTrack = false;
                    if (b.Anchors.Count >= 2)
                    {
                        foreach (var seg in b.ProjectSegments(t.Lat.Value, t.Lon.Value, 8))
                        {
                            if (seg.Off < 150 && Math.Abs(seg.S * 1000.0 - _x) < Math.Max(250.0, 3.0 * SigmaM))
                            {
                                matchesPredTrack = true;
                                break;
                            }
                        }
                    }
                    if (matchesPredTrack)
                    {
                        // GPS 已从野点恢复正常：重新建立坐标基准，不计本帧位移
                        _glitchStreak = 0;
                        dGps = 0;
                        gpsValidThisFrame = true;
                    }
                    else
                    {
                        // 疑似野点或读档瞬移：先检验是否连续多帧稳定在新位置
                        if (_glitchStreak > 0 && Geo.Distance(_glitchLat, _glitchLon, t.Lat.Value, t.Lon.Value) <= jumpThresh)
                            _glitchStreak++;
                        else
                            _glitchStreak = 1;
                        _glitchLat = t.Lat.Value;
                        _glitchLon = t.Lon.Value;

                        // 只有真正的大距离读档/换车瞬移才触发全局重定位：
                        // 若限速/信号/停站等其他通道近期仍在正常支持当前位置，则认定只是 GPS 漂移/野点，绝不重定位
                        bool otherChannelRecent = _channels.Values.Any(c =>
                            c.Id is not (FusionChannel.GpsAnchor or FusionChannel.GpsProj) &&
                            c.Accepts > 0 && c.LastUpdateAt != default &&
                            Math.Abs((t.At - c.LastUpdateAt).TotalSeconds) <= 20);
                        double distFromPred = double.MaxValue;
                        if (b.LatLonAt(S) is { } predLL)
                            distFromPred = Geo.Distance(predLL.Lat, predLL.Lon, t.Lat.Value, t.Lon.Value);

                        bool realTeleport = (distFromPred > 3000 && rawD > 2000 && timeJumped) ||
                                            (distFromPred > 3000 && rawD > 2000 && _glitchStreak >= 8 && !otherChannelRecent);
                        if (realTeleport)
                        {
                            _lat = t.Lat; _lon = t.Lon; _at = t.At;
                            _glitchStreak = 0;
                            _anchorMin.Clear(); _anchorUsed.Clear();
                            Init(t);
                            return;
                        }
                        // 否则按 GPS 野点拒收：本帧不采用该 GPS 坐标，对 GPS 通道记异常
                        RecordReject(FusionChannel.GpsProj, rawD);
                        gpsValidThisFrame = false;
                    }
                }
                else
                {
                    _glitchStreak = 0;
                    dGps = rawD;
                    gpsValidThisFrame = true;
                }
            }
            else
            {
                // 刚启动或刚从 GPS 掉线恢复：先建立基准坐标，本帧位移不靠它算，但可用于投影/锚点检验
                _glitchStreak = 0;
                gpsValidThisFrame = true;
                dGps = 0;
            }
        }

        // ---- 2. 预测步（速度积分优先，缺速度时用 GPS 位移累计） ----
        double movedM = 0;
        double whiteStd;
        // 比例误差（车轮滑行、测速偏差、公里标伸缩）沿里程线性累加，而非白噪声的 sqrt(N)
        double scaleDriftRate = b.HasDm ? 0.015 : 0.028;

        if (t.SpeedKmh is { } vKmh)
        {
            double vAbs = Math.Abs(vKmh);
            SpeedKmh = vAbs;
            double dSpeed = vAbs / 3.6 * dt;
            movedM = dSpeed;
            if (gpsValidThisFrame && _lat.HasValue && dt > 0)
            {
                // 用速度积分与 GPS 帧间距离的差估计 GPS 噪声水平
                double diff = Math.Abs(dGps - dSpeed);
                _gpsNoiseEma = _gpsNoiseEma * 0.85 + diff * 0.15;
            }
            whiteStd = 0.25 * dt;
            if (string.IsNullOrEmpty(PrimarySource) && movedM > 0.5)
            {
                PrimarySource = "速度"; PrimarySourceDe = "V";
            }
        }
        else if (gpsValidThisFrame && _lat.HasValue)
        {
            // 无速度遥测：退回 GPS 位移累计，加小死区抑制停车抖动
            movedM = dGps >= 1.2 ? dGps : 0;
            if (dt > 0)
            {
                double vNow = movedM / dt * 3.6;
                SpeedKmh = SpeedKmh * 0.6 + vNow * 0.4;
            }
            scaleDriftRate += 0.012;
            whiteStd = 0.8 * dt;
            if (string.IsNullOrEmpty(PrimarySource) && movedM > 0.5)
            {
                PrimarySource = "位移"; PrimarySourceDe = "Odo";
            }
        }
        else
        {
            // 既无速度也无 GPS：短时衰减外推，快速放大不确定度
            if (dt > 0 && _gpsLostSteps <= 10)
                movedM = SpeedKmh / 3.6 * dt * 0.8;
            scaleDriftRate = 0.25;
            whiteStd = 4.0 * dt;
        }

        if (gpsValidThisFrame)
        {
            _lat = t.Lat;
            _lon = t.Lon;
        }
        _at = t.At;

        _x = Math.Clamp(_x + movedM, 0, b.Length * 1000.0);
        // 线性累加系统比例不确定度 + 白噪声方差，真实反映长区间无锚点时的漂移界限
        double nextSigma = Math.Sqrt(Math.Max(25.0, _p)) + movedM * scaleDriftRate;
        _p = Math.Clamp(nextSigma * nextSigma + whiteStd * whiteStd, 25.0, 25_000_000.0);
        SinceFixM += movedM;

        if (SpeedKmh < 1.0) StillSeconds += dt;
        else StillSeconds = 0;

        // ---- 3. 观测更新步（每一路均有异常检测、新息门限和动态降权） ----
        if (gpsValidThisFrame && b.Anchors.Count > 0)
            UpdateAnchorPass(t.Lat!.Value, t.Lon!.Value);

        if (gpsValidThisFrame && b.Anchors.Count >= 2)
            UpdateProjection(t.Lat!.Value, t.Lon!.Value);

        CheckLimitRateAndUnit(t, movedM);
        UpdateSpeedLimits(t);

        CheckSignalRate(t, movedM);
        UpdateSignals(t);

        UpdateStopSnap();
    }

    // ---------------- 统一卡尔曼融合与异常检测 ----------------

    bool TryAssimilate(
        FusionChannel ch,
        string fixLabel,
        double zM,
        double baseSigmaM,
        double maxGateM,
        double maxGain = 0.80,
        bool forceInit = false,
        double minPosteriorVar = 25.0)
    {
        var h = _channels[ch];
        double innov = zM - _x;
        double baseR = baseSigmaM * baseSigmaM;
        double sStd = Math.Sqrt(_p + baseR);
        double gate = Math.Clamp(3.0 * sStd, 120.0, maxGateM);
        double nis = Math.Abs(innov) / Math.Max(15.0, sStd);

        // 新息检验：已初始化时，新息超门限直接拒收并降权
        if (Initialized && (Math.Abs(innov) > gate || nis > 3.2))
        {
            // 跨通道共识防锁死：若至少 2 个不同通道在 15 秒内都指向相近位置（差 < 250 m），
            // 说明是滤波器自身位置偏了（例如手动按过头），放宽方差并接受重收敛
            _lastRejectedZ[ch] = (_at, zM);
            int consensus = 0;
            foreach (var kv in _lastRejectedZ)
            {
                if (kv.Key == ch) continue;
                if (Math.Abs((_at - kv.Value.At).TotalSeconds) <= 15 && Math.Abs(kv.Value.ZM - zM) < 250)
                    consensus++;
            }
            if (consensus >= 1 && Math.Abs(innov) < 2500)
            {
                _p = Math.Max(_p, innov * innov * 0.5);
                _lastRejectedZ.Clear();
                // 重新放行进入下方卡尔曼更新
            }
            else
            {
                RecordReject(ch, innov);
                return false;
            }
        }

        // 故障隔离通道：要求连续多次新息很小才允许逐步恢复，防止偶发吻合污染滤波
        if (h.State == ChannelState.Fault)
        {
            if (nis < 1.8 && Math.Abs(innov) < Math.Min(180.0, gate * 0.6))
            {
                h.ConsecutiveRecover++;
                if (h.ConsecutiveRecover < 4)
                    return false;
                h.State = ChannelState.Degraded;
                h.Weight = 0.35;
                h.ConsecutiveRejects = 0;
            }
            else
            {
                h.ConsecutiveRecover = 0;
                RecordReject(ch, innov);
                return false;
            }
        }

        // 正常吸收
        h.Accepts++;
        h.ConsecutiveRejects = 0;
        h.ConsecutiveRecover = 0;
        h.LastInnovM = innov;
        h.LastUpdateAt = _at;
        h.Weight = Math.Min(1.0, h.Weight + 0.15);
        h.State = h.Weight >= 0.75 ? ChannelState.Ok : ChannelState.Degraded;

        double rEff = baseR / (h.Weight * h.Weight);
        double k = _p / (_p + rEff);
        if (!Initialized && forceInit) k = 1.0;
        else k = Math.Clamp(k, 0.01, maxGain);

        double before = _x;
        _x = Math.Clamp(_x + k * innov, 0, Book!.Length * 1000.0);
        double newP = (1.0 - k) * _p;
        _p = Math.Clamp(Math.Max(newP, Math.Min(_p, minPosteriorVar)), 25.0, 25_000_000.0);
        Initialized = true;
        SinceFixM = Math.Max(0, SinceFixM * (1.0 - k));

        RecordFix(fixLabel, h.NameZh, h.NameDe, _x - before, forceRecord: forceInit || ch is FusionChannel.GpsAnchor or FusionChannel.Stop);
        return true;
    }

    void RecordReject(FusionChannel ch, double innovM)
    {
        var h = _channels[ch];
        h.Rejects++;
        h.ConsecutiveRejects++;
        h.ConsecutiveRecover = 0;
        h.LastInnovM = innovM;
        h.Weight = Math.Max(0.05, h.Weight * 0.55);
        if (h.ConsecutiveRejects >= 4) h.State = ChannelState.Fault;
        else if (h.ConsecutiveRejects >= 2 || h.State == ChannelState.Ok) h.State = ChannelState.Degraded;
    }

    // ---------------- 通道 1：经过 GPS 锚点 ----------------

    void UpdateAnchorPass(double lat, double lon)
    {
        var b = Book!;
        double winM = Math.Clamp(Math.Max(1200.0, 3.0 * SigmaM), 1200.0, 4000.0);
        double noisePad = _gpsNoiseEma * 1.5;
        for (int k = 0; k < b.Anchors.Count; k++)
        {
            var a = b.Anchors[k];
            if (Math.Abs(a.S * 1000.0 - _x) > winM || _anchorUsed.Contains(k)) continue;
            double d = Geo.Distance(lat, lon, a.Lat, a.Lon);
            double min = _anchorMin.TryGetValue(k, out var m) ? m : double.MaxValue;
            if (d < min) { _anchorMin[k] = d; continue; }
            double minCap = Math.Min(140.0, 80.0 + noisePad);
            double leaveMargin = Math.Max(6.0, _gpsNoiseEma * 0.8);
            if (min < minCap && d > min + leaveMargin)
            {
                _anchorUsed.Add(k);
                double along = Math.Sqrt(Math.Max(0, d * d - min * min));
                double zM = a.S * 1000.0 + Math.Min(along, 150.0);
                double sigma = 15.0 + min * 0.4 + _gpsNoiseEma * 1.2;
                TryAssimilate(
                    FusionChannel.GpsAnchor,
                    $"锚点 km {b.Rows[a.Row].Km:0.0}",
                    zM,
                    sigma,
                    maxGateM: Math.Max(600.0, 3.5 * SigmaM),
                    maxGain: 0.85,
                    forceInit: true);
            }
        }
    }

    // ---------------- 通道 2：GPS 锚点折线投影 ----------------

    void UpdateProjection(double lat, double lon)
    {
        var b = Book!;
        var segs = b.ProjectSegments(lat, lon, 8);
        if (segs.Count == 0) return;

        double winM = Initialized ? Math.Clamp(Math.Max(600.0, 3.5 * SigmaM), 600.0, 3000.0) : 25000.0;
        // 综合横向偏离与沿线连续性挑选最佳候选（避免回头弯或平行线跳段）
        (double S, double Off, double SegLenM, double ChordM) best = default;
        double bestScore = double.MaxValue;
        foreach (var seg in segs)
        {
            if (seg.Off > 220 && Initialized) continue;
            double alongDiff = Math.Abs(seg.S * 1000.0 - _x);
            if (alongDiff > winM) continue;
            double score = seg.Off * 2.5 + (Initialized ? alongDiff * 0.3 : 0);
            if (score < bestScore) { bestScore = score; best = seg; }
        }

        if (best == default)
        {
            // 仅当离最近折线段极远（远超正常弯道拱高）时，才记 GPS 异常；弯道中段拱高偏离只静默跳过
            var s0 = segs[0];
            double estArch = s0.SegLenM > s0.ChordM * 1.001
                ? Math.Min(s0.ChordM * 0.5, 0.7 * s0.ChordM * Math.Sqrt(s0.SegLenM / Math.Max(1, s0.ChordM) - 1))
                : 0;
            double offLimit = Math.Max(450.0, estArch * 1.8 + 150.0);
            if (Initialized && s0.Off > offLimit && s0.SegLenM < 3000)
                RecordReject(FusionChannel.GpsProj, s0.Off);
            return;
        }

        // 弯道处的弦弧差直接计入观测不确定度：弯度越大的段权重越低（如塞默灵螺旋弯道）
        double curveExtra = Math.Max(0, best.SegLenM - best.ChordM) * 0.55;
        // 若横向偏离较大（如身处大弯道中段），放弃弱投影以免把位置往弦心拉错
        if (Initialized && best.Off > 90 + _gpsNoiseEma * 2.0 && curveExtra > 40) return;

        double baseSigma = 35.0 + best.Off * 1.8 + curveExtra + _gpsNoiseEma * 2.0;
        // 投影高频进入，限制单帧增益及后验最小方差，避免过度自信压死高精事件锚点
        double minVar = Math.Max(225.0, baseSigma * baseSigma * 0.25);
        TryAssimilate(
            FusionChannel.GpsProj,
            "GPS 投影",
            best.S * 1000.0,
            baseSigma,
            maxGateM: Math.Max(500.0, 3.2 * SigmaM),
            maxGain: Initialized ? 0.22 : 0.90,
            forceInit: best.Off < 100,
            minPosteriorVar: minVar);
    }

    // ---------------- 通道 3：限速变化点（含单位自检与异常拒收） ----------------

    void CheckLimitRateAndUnit(Telemetry t, double movedM)
    {
        var nl = t.NextLimits.FirstOrDefault();
        if (nl == null)
        {
            _uPrevD = null; _uPrevV = null; _uMoved = 0; _limitRateBad = false;
            return;
        }
        if (_uPrevD.HasValue && _uPrevV == nl.Value && nl.Distance <= _uPrevD.Value + 5)
        {
            _uMoved += movedM;
            if (_uMoved >= 50)
            {
                double rawDrop = _uPrevD.Value - nl.Distance;
                double rawRatio = rawDrop / _uMoved;
                _uPrevD = nl.Distance;
                _uMoved = 0;

                if (!_unitLocked)
                {
                    // 只接受标准单位：m (~1), cm (~100), km (~0.001)
                    double? candScale = rawRatio switch
                    {
                        >= 0.72 and <= 1.38 => 1.0,
                        >= 72.0 and <= 138.0 => 0.01,
                        >= 0.00072 and <= 0.00138 => 1000.0,
                        _ => null,
                    };
                    if (candScale.HasValue)
                    {
                        _uRatios.Add(rawRatio);
                        _limitRateBad = false;
                        _limitBadUnitStreak = 0;
                        // 若明显是 cm/km 提前切好比例，避免首几帧误按 m 算
                        DistScale = candScale.Value;
                        if (_uRatios.Count >= 4)
                        {
                            var med = _uRatios.OrderBy(x => x).ElementAt(_uRatios.Count / 2);
                            DistScale = med switch { > 30 => 0.01, < 0.03 => 1000.0, _ => 1.0 };
                            _unitLocked = true;
                        }
                    }
                    else
                    {
                        // 距离变化率不符合任何标准单位（例如英尺、×10 错误、卡死）
                        _limitRateBad = true;
                        _limitBadUnitStreak++;
                        RecordReject(FusionChannel.SpeedLimit, Math.Abs(rawDrop * DistScale - 50));
                    }
                }
                else
                {
                    double scaledRatio = rawRatio * DistScale;
                    if (scaledRatio < 0.68 || scaledRatio > 1.42)
                    {
                        _limitRateBad = true;
                        RecordReject(FusionChannel.SpeedLimit, Math.Abs(scaledRatio - 1.0) * 500);
                    }
                    else
                    {
                        _limitRateBad = false;
                    }
                }
            }
        }
        else
        {
            _uPrevD = nl.Distance;
            _uPrevV = nl.Value;
            _uMoved = 0;
            // 若此前连续检出坏单位，换下一个限速目标时继续保持警惕直到重新验通
            if (_limitBadUnitStreak < 2) _limitRateBad = false;
        }
    }

    void UpdateSpeedLimits(Telemetry t)
    {
        if (t.NextLimits.Count == 0 || _limitRateBad) return;
        var b = Book!;
        foreach (var nl in t.NextLimits.Take(2))
        {
            double dM = nl.Distance * DistScale;
            if (dM < 5 || dM > 4000) continue;
            int targetV = (int)Math.Round(nl.Value);
            double predM = _x + dM;
            double winM = Initialized ? Math.Clamp(Math.Max(280.0, 3.2 * SigmaM + 0.05 * dM), 280.0, 1500.0) : 3000.0;

            double bestErr = double.MaxValue, secondErr = double.MaxValue;
            BookRow? best = null;
            int i0 = b.RowAt(Math.Max(0, (_x - 100.0) / 1000.0));
            for (int i = i0; i < b.Rows.Count && b.Rows[i].S * 1000.0 <= predM + winM; i++)
            {
                var r = b.Rows[i];
                if (!r.VChange || r.V != targetV) continue;
                double err = Math.Abs(r.S * 1000.0 - predM);
                if (err < bestErr)
                {
                    secondErr = bestErr;
                    bestErr = err;
                    best = r;
                }
                else if (err < secondErr)
                {
                    secondErr = err;
                }
            }

            if (best == null || bestErr > winM)
            {
                // 若在 2500 m 内连一个同值限速变化点都对不上，很可能是错目标或单位错，记异常
                if (Initialized && dM < 2500 && b.Rows.Any(r => r.S * 1000.0 > _x && r.S * 1000.0 < _x + 3000 && r.VChange))
                    RecordReject(FusionChannel.SpeedLimit, winM);
                continue;
            }

            // 歧义检测：窗口内存在两个距离相近的同值限速变化点时不盲猜
            if (secondErr < double.MaxValue && (secondErr - bestErr) < Math.Max(180.0, 1.5 * SigmaM))
                continue;

            double zM = best.S * 1000.0 - dM;
            double baseSigma = 18.0 + 0.025 * dM;
            if (TryAssimilate(
                FusionChannel.SpeedLimit,
                $"限速 {targetV} km/h",
                zM,
                baseSigma,
                maxGateM: Math.Max(350.0, 3.0 * SigmaM),
                maxGain: dM < 1500 ? 0.42 : 0.22,
                forceInit: true))
            {
                return;
            }
        }
    }

    // ---------------- 通道 4：信号机距离反推 ----------------

    void CheckSignalRate(Telemetry t, double movedM)
    {
        if (t.NextSignalDist is not { } d)
        {
            _sigPrevD = null; _sigMoved = 0; _sigRateBad = false;
            return;
        }
        if (_sigPrevD.HasValue && d <= _sigPrevD.Value + 8)
        {
            _sigMoved += movedM;
            if (_sigMoved >= 50)
            {
                double drop = _sigPrevD.Value - d;
                double ratio = drop / _sigMoved;
                _sigPrevD = d;
                _sigMoved = 0;
                if (ratio < 0.65 || ratio > 1.45)
                {
                    _sigRateBad = true;
                    RecordReject(FusionChannel.Signal, Math.Abs(ratio - 1.0) * 500);
                }
                else
                {
                    _sigRateBad = false;
                }
            }
        }
        else
        {
            // 刚过一个信号机切到下一个（距离变大），重置跟踪
            _sigPrevD = d;
            _sigMoved = 0;
            _sigRateBad = false;
        }
    }

    void UpdateSignals(Telemetry t)
    {
        var b = Book!;
        if (t.NextSignalDist is not { } rawD || b.Signals.Count == 0 || _sigRateBad) return;
        double dM = rawD;
        if (dM < 5 || dM > 3000) return;

        double predM = _x + dM;
        double winM = Math.Clamp(Math.Max(240.0, 3.0 * SigmaM + 0.04 * dM), 240.0, 1200.0);

        double bestErr = double.MaxValue, secondErr = double.MaxValue;
        BookSignal? best = null;
        bool anySignalAhead = false;
        foreach (var sig in b.Signals)
        {
            double sm = sig.S * 1000.0;
            if (sm < _x - 80) continue;
            if (sm <= _x + 3200) anySignalAhead = true;
            if (sm > predM + winM) break;
            double err = Math.Abs(sm - predM);
            if (err < bestErr)
            {
                secondErr = bestErr;
                bestErr = err;
                best = sig;
            }
            else if (err < secondErr)
            {
                secondErr = err;
            }
        }

        if (best == null || bestErr > winM)
        {
            if (Initialized && dM < 2000 && anySignalAhead)
                RecordReject(FusionChannel.Signal, winM);
            return;
        }

        // 站场内信号密集时，若有多个信号距离相近则跳过，避免错认信号机
        if (secondErr < double.MaxValue && (secondErr - bestErr) < Math.Max(150.0, 1.5 * SigmaM))
            return;

        double zM = best.S * 1000.0 - dM;
        double baseSigma = 16.0 + 0.02 * dM;
        TryAssimilate(
            FusionChannel.Signal,
            $"信号 {best.Name}",
            zM,
            baseSigma,
            maxGateM: Math.Max(300.0, 3.0 * SigmaM),
            maxGain: dM < 1200 ? 0.42 : 0.22,
            forceInit: false);
    }

    // ---------------- 通道 5：停站校正 ----------------

    void UpdateStopSnap()
    {
        var b = Book!;
        StoppedAtStation = false;
        if (StillSeconds < 4.0 || b.Stops.Count == 0) return;

        double winM = Math.Clamp(Math.Max(400.0, 3.5 * SigmaM), 400.0, 1500.0);
        BookStop? best = null;
        double bestErr = double.MaxValue;
        foreach (var st in b.Stops)
        {
            if (Simulator.IsPass(st)) continue;
            double err = Math.Abs(st.S * 1000.0 - _x);
            if (err < bestErr) { bestErr = err; best = st; }
        }
        if (best == null || bestErr > winM) return;

        StoppedAtStation = true;
        if (_stopUsed.Contains(best.Index)) return;
        _stopUsed.Add(best.Index);

        // 站台通常长 150–400 m，给 35 m 观测标准差：有高精度锚点时不硬拉，漂移大时强力收口
        TryAssimilate(
            FusionChannel.Stop,
            $"停站 {best.Def.Station}",
            best.S * 1000.0,
            baseSigmaM: 35.0,
            maxGateM: Math.Max(500.0, 3.5 * SigmaM),
            maxGain: 0.72,
            forceInit: true);
    }
}
