// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using TswEbula.Data;
using TswEbula.Live;

namespace TswEbula.Core;

/// <summary>
/// 应用核心：数据、TSW 采集、模拟、时钟、位置标记。
/// 采集和模拟在后台线程回调，界面在 UI 线程读；所有状态改动都在 Sync 锁里做。
/// </summary>
public sealed class Engine : IDisposable
{
    public object Sync { get; } = new();
    public Settings Settings { get; }
    public DataStore Store { get; private set; }
    public TswClient Live { get; private set; }
    public Simulator? Sim { get; private set; }
    public Clock Clock { get; } = new();
    public Navigator Nav { get; }
    public Fahrplan? Fp { get; private set; }
    public string? ServiceId { get; private set; }
    public bool GegenGleis { get; private set; }
    public bool GntActive { get; private set; }
    public string? MatchNote { get; private set; }
    public string LaText { get; private set; } = "";
    /// <summary>这一趟车见到的临时限速（La）区段，按路书米数。换车次时清空。</summary>
    public List<LaSpan> La { get; } = [];
    /// <summary>正处在某个 La 里。</summary>
    public LaSpan? LaActive { get; private set; }
    public Telemetry? Last { get; private set; }
    /// <summary>每次状态有变化就 +1，界面据此决定要不要重画。</summary>
    public int Version { get; private set; }

    string? _lastServiceName;
    bool _needInit;
    readonly System.Threading.Timer _tick;
    readonly Dictionary<string, Book> _books = [];

    public Engine(Settings settings)
    {
        Settings = settings;
        Store = DataStore.Load(settings.ResolveDataDir());
        Nav = new Navigator(Clock) { UseFusion = settings.UseFusion };
        Live = NewLive();
        _tick = new System.Threading.Timer(_ => { lock (Sync) { Nav.Tick(); CheckRecal(false); Version++; } }, null, 1000, 1000);
    }

    TswClient NewLive()
    {
        var c = new TswClient(Settings);
        // 换过客户端（重新校准、改设置）后，旧客户端还在路上的那一帧不要了
        c.OnTelemetry += t => { lock (Sync) { if (Sim == null && Live == c) OnTelemetry(t); } };
        c.Start();
        return c;
    }

    /// <summary>设置改了（端口、Key、数据目录）。</summary>
    public void ApplySettings(bool dataChanged)
    {
        lock (Sync)
        {
            Live.Dispose();
            Live = NewLive();
            _lastServiceName = null;
            Nav.SetUseFusion(Settings.UseFusion);
            if (dataChanged)
            {
                Store = DataStore.Load(Settings.ResolveDataDir());
                _books.Clear();
                LoadServiceInternal(null);
            }
            Version++;
        }
    }

    // ---------------- 重新校准 ----------------

    /// <summary>正在重新校准（从按下到第一帧数据把车次、时钟、定位都重新对上，最多等 RecalTimeout）。</summary>
    public bool Recalibrating { get; private set; }
    /// <summary>重新校准的提示文字：进行中 / 完成后的结果。没按过是 null。</summary>
    public string? RecalNote { get; private set; }
    /// <summary>每次重新校准开始或结束 +1，界面据此弹一次提示。</summary>
    public int RecalSeq { get; private set; }
    DateTime _recalAt;
    bool _recalLoading;
    int _recalGen;
    static readonly TimeSpan RecalTimeout = TimeSpan.FromSeconds(8);

    /// <summary>
    /// 一键重新来一遍（不用重启）：重连游戏接口、重读磁盘上的线路数据、重新匹配车次、
    /// 融合定位清零重新找位置、时钟重新跟游戏时间。这趟车攒下的 La 一并清掉。
    /// 读数据要一两秒，放在后台线程，界面先挂出「正在重新校准…」，不卡。
    /// </summary>
    public void Recalibrate()
    {
        int gen;
        string dir;
        lock (Sync)
        {
            gen = ++_recalGen;
            dir = Settings.ResolveDataDir();
            Recalibrating = true;
            _recalLoading = true;
            _recalAt = DateTime.UtcNow;
            RecalNote = Settings.Lang != "de" ? "正在重新校准…" : "Neukalibrierung …";
            RecalSeq++;
            Version++;
        }
        Task.Run(() =>
        {
            DataStore? store = null;
            try { store = DataStore.Load(dir); } catch { }
            lock (Sync)
            {
                if (gen != _recalGen) return;   // 又按了一次：以后一次为准
                ApplyRecal(store);
            }
        });
    }

    /// <summary>数据读好以后（在 Sync 锁里）把其余几步做完。</summary>
    void ApplyRecal(DataStore? store)
    {
        {
            _recalLoading = false;
            _recalAt = DateTime.UtcNow;
            // 1. 游戏接口：新开一个客户端（Key 也重新读）
            Live.Dispose();
            Live = NewLive();
            Last = null;
            // 2. 线路数据：换成刚从磁盘读的，路书缓存作废（读失败就留着旧的）
            if (store != null) Store = store;
            _books.Clear();
            // 3. 这趟车的状态：La、自动匹配记忆
            La.Clear(); LaActive = null; LaText = "";
            _lastServiceName = null;          // 下一帧遥测重新匹配车次
            Nav.SetUseFusion(Settings.UseFusion);
            // 4. 当前车次用新数据重建；原来在 Ortung（或在模拟）就让定位从头找
            var id = ServiceId;
            var mode = Nav.Mode;
            double keepM = Nav.TotalM;
            if (id != null && GetBook(id, GegenGleis) == null) id = null;   // 数据改了，这个车次没了
            ServiceId = null;
            LoadServiceInternal(id, mode == NavMode.Manual ? keepM : null);
            if (Fp != null)
            {
                if (mode == NavMode.Gps || Sim != null)
                {
                    Nav.SetMode(NavMode.Gps);
                    Nav.ResetFusion();        // 下一帧遥测用 GPS / 限速 / 信号从零初始化
                    _needInit = true;
                }
                else Nav.SetMode(mode);
            }
            // 5. 时钟：解除暂停，下一帧游戏时间直接对上（没连游戏就照走）
            Clock.Unsync();
            Version++;
        }
    }

    /// <summary>重新校准进行中：看车次、时钟、定位是不是都对上了；超时也收尾。</summary>
    void CheckRecal(bool gotTelemetry)
    {
        if (!Recalibrating || _recalLoading) return;
        bool zh = Settings.Lang != "de";
        bool timeout = DateTime.UtcNow - _recalAt > RecalTimeout;
        if (gotTelemetry)
        {
            bool posReady = Fp == null || Nav.Mode != NavMode.Gps || (Nav.UseFusion ? Nav.Fusion.Initialized : !_needInit);
            if (!posReady && !timeout) return;
            string pos = Fp == null ? (zh ? "未选车次" : "kein Zug")
                       : Nav.Mode != NavMode.Gps ? (zh ? "非定位模式" : Nav.Mode.ToString())
                       : !Nav.UseFusion ? (zh ? "定位：" : "Ortung: ") + (Nav.LastFix ?? "-")
                       : Nav.Fusion.Initialized ? (zh ? "定位：" + Nav.Fusion.PrimarySource : "Ortung: " + Nav.Fusion.PrimarySourceDe)
                       : zh ? "定位还在找" : "Ortung sucht";
            RecalNote = (zh ? "重新校准完成 · " : "Kalibriert · ") + pos + (MatchNote != null ? " · " + MatchNote : "");
        }
        else if (timeout)
            RecalNote = zh ? $"重新校准完成（没收到游戏数据：{Live.Status}）" : $"Kalibriert (keine Daten: {Live.Status})";
        else return;
        Recalibrating = false;
        RecalSeq++;
        Version++;
    }

    public Book? GetBook(string id, bool gegen)
    {
        var key = id + (gegen ? "/G" : "/R");
        if (_books.TryGetValue(key, out var b)) return b;
        var p = id.Split('/');
        if (p.Length != 3 || Store.Route(p[0]) is not { } r || !int.TryParse(p[1], out var tt) || !int.TryParse(p[2], out var ix)) return null;
        if (tt < 0 || tt >= r.Timetables.Count || ix < 0 || ix >= r.Timetables[tt].Services.Count) return null;
        if (r.Timetables[tt].Services[ix].Route.Count == 0) return null;
        b = BookBuilder.Build(r, tt, ix, gegen);
        _books[key] = b;
        return b;
    }

    void LoadServiceInternal(string? id, double? keepM = null)
    {
        if (id != ServiceId) { La.Clear(); LaActive = null; LaText = ""; }
        ServiceId = id;
        if (id == null) { Fp = null; Nav.SetFahrplan(null); return; }
        var b = GetBook(id, GegenGleis);
        if (b == null) { Fp = null; Nav.SetFahrplan(null); return; }
        Fp = new Fahrplan(b, GntActive);
        if (!Fp.GntAvailable) GntActive = false;
        Nav.SetFahrplan(Fp, keepM);
        // 时钟：没和 TSW 同步过时，从时刻表取（原版：选车后时钟设成时刻表时间）
        if (!Clock.Synced && Fp.Steps.FirstOrDefault(s => s.Stop != null) is { } first && !double.IsNaN(first.SchedSec))
            Clock.Set(first.SchedSec - 60);
        Version++;
    }

    /// <summary>Zug：手动选车。原版选车后进入 Zeit 模式；连着 TSW 时我们进 Ortung。</summary>
    public void LoadService(string id)
    {
        lock (Sync)
        {
            GegenGleis = false;
            LoadServiceInternal(id);
            MatchNote = "手动选择";
            if (Live.Connected || Sim != null) { Nav.SetMode(NavMode.Gps); _needInit = true; }
            else Nav.SetMode(NavMode.Time);
        }
    }

    /// <summary>GW：正线/对向线互换，标记按累计米数保留。</summary>
    public void ToggleGleis()
    {
        lock (Sync)
        {
            if (ServiceId == null) return;
            var m = Nav.TotalM; var mode = Nav.Mode; var d = Nav.DelaySec;
            GegenGleis = !GegenGleis;
            LoadServiceInternal(ServiceId, m);
            Nav.SetMode(mode);
            Version++;
        }
    }

    public void ToggleGnt()
    {
        lock (Sync)
        {
            if (Fp is not { GntAvailable: true } || ServiceId == null) return;
            var m = Nav.TotalM; var mode = Nav.Mode;
            GntActive = !GntActive;
            LoadServiceInternal(ServiceId, m);
            Nav.SetMode(mode);
        }
    }

    public void Do(Action<Navigator> a) { lock (Sync) { a(Nav); Version++; } }
    public void DoClock(Action<Clock> a) { lock (Sync) { a(Clock); Version++; } }

    public void SetMode(NavMode m)
    {
        lock (Sync)
        {
            Nav.SetMode(m);
            if (m == NavMode.Gps) _needInit = true;
            Version++;
        }
    }

    // ---------------- 遥测 ----------------

    void OnTelemetry(Telemetry t)
    {
        lock (Sync)
        {
            Last = t;
            if (t.GameTimeSec is { } g) Clock.Sync(g);
            // 自动匹配：游戏里的车次名变了就重新匹配
            if (Settings.AutoMatch && t.ServiceName != _lastServiceName)
            {
                _lastServiceName = t.ServiceName;
                var hit = Matcher.Match(Store, t.ServiceName, t.Vehicle, t.Lat, t.Lon);
                if (hit != null)
                {
                    var id = Book.MakeId(hit.Route.Code, hit.Svc.Tt, hit.Svc.Idx);
                    MatchNote = $"自动匹配：{hit.Route.Code} {hit.Svc.Label}";
                    if (id != ServiceId) { GegenGleis = false; LoadServiceInternal(id); }
                    Nav.SetMode(NavMode.Gps);
                    _needInit = true;
                }
                else MatchNote = string.IsNullOrEmpty(t.ServiceName) ? "游戏没给车次名（自由驾驶？）" : $"「{t.ServiceName}」没匹配上，请按 Zug 手选";
            }
            if (Nav.Mode == NavMode.Gps)
            {
                bool init = _needInit;
                Nav.UpdateTelemetry(t, init);
                if (Nav.UseFusion || (t.Lat.HasValue && t.Lon.HasValue))
                    _needInit = false;
            }
            UpdateLa(t);
            CheckRecal(true);
            Version++;
        }
    }

    // ---------------- 临时限速（La） ----------------
    // 游戏只告诉「前方 x 米有一处 v km/h 的临时限速」，不给终点。
    // 起点 = 当前位置 + 距离；进入后以「当前限速 == La 限速」（或 API 明说在 La 里）为准，限速一变就记下终点。

    void UpdateLa(Telemetry t)
    {
        bool zh = Settings.Lang != "de";
        var fp = Nav.Fp;
        if (fp == null || fp.Steps.Count == 0) { LaText = ""; LaActive = null; return; }
        double pos = Nav.TotalM;
        // 融合定位认准了单位就用它；还没认准（或用原版定位）时，实时数据按 TSW7 实测的 cm 算
        double scale = Nav.UseFusion && Nav.Fusion.DistUnitLocked ? Nav.Fusion.DistScale
                     : t.Source == "live" ? 0.01 : Nav.UseFusion ? Nav.Fusion.DistScale : 1;
        var now = DateTime.UtcNow;

        foreach (var l in t.TempLimitsAhead)
        {
            double startM = pos + l.Distance * scale;
            int v = (int)Math.Round(l.Value);
            var hit = La.FirstOrDefault(s => s.V == v && s.EndM == null && Math.Abs(s.StartM - startM) < 400);
            if (hit == null) La.Add(new LaSpan { StartM = startM, V = v, Seen = now });
            else
            {
                if (hit.StartM > pos) hit.StartM = startM;   // 还没到起点：跟着 API 的距离更新
                hit.Seen = now;
            }
        }

        // 进入 / 离开
        var open = La.Where(s => s.EndM == null && s.StartM <= pos + 30).OrderByDescending(s => s.StartM).FirstOrDefault();
        if (open != null)
        {
            bool inside = t.TempLimitKmh is { } tl ? Math.Abs(tl - open.V) < 1
                        : t.LimitKmh is { } lim && Math.Abs(lim - open.V) < 1;
            if (inside) { open.Entered = true; LaActive = open; }
            else if (open.Entered || pos - open.StartM > 3000)
            {
                // 进去过：终点就是这里；一直没对上限速（数据不全）：只留起点标记
                open.EndM = open.Entered ? Math.Max(open.StartM + 50, pos) : open.StartM + 1;
                LaActive = null;
            }
        }
        else LaActive = null;
        // 游戏说正在 La 里但之前没见过预告：从这里起算
        if (LaActive == null && t.TempLimitKmh is { } tlk && tlk > 0)
        {
            var s = new LaSpan { StartM = pos, V = (int)Math.Round(tlk), Seen = now, Entered = true };
            La.Add(s); LaActive = s;
        }

        static string Dist(double m) => m < 1000 ? $"{Math.Round(m / 50) * 50:0} m" : $"{m / 1000:0.0} km";
        if (LaActive is { } a)
            LaText = zh ? $"慢行 {a.V} km/h 中" : $"La {a.V} km/h";
        else if (La.Where(s => s.StartM > pos && s.EndM == null).OrderBy(s => s.StartM).FirstOrDefault() is { } nx)
            LaText = zh ? $"慢行 {nx.V} km/h · 前方 {Dist(nx.StartM - pos)}" : $"La {nx.V} km/h in {Dist(nx.StartM - pos)}";
        else LaText = "";
    }

    // ---------------- 模拟 ----------------

    public void StartSim(double speedup)
    {
        lock (Sync)
        {
            StopSimInternal();
            if (ServiceId == null) return;
            var b = GetBook(ServiceId, false);
            if (b == null) return;
            var sim = new Simulator(b) { Speedup = speedup, DemoLa = Environment.GetEnvironmentVariable("TSW_SIM_LA") == "1" };
            Sim = sim;
            _lastServiceName = null;
            Clock.Set(sim.TimeSec);
            sim.OnTelemetry += t => { if (Sim == sim) OnTelemetry(t); };
            sim.Start();
            Version++;
        }
    }

    void StopSimInternal() { var s = Sim; Sim = null; s?.Stop(); }
    public void StopSim() { lock (Sync) { StopSimInternal(); Version++; } }

    public void Dispose()
    {
        _tick.Dispose();
        lock (Sync) _recalGen++;   // 还在后台读数据的重新校准作废，不再新开接口客户端
        StopSimInternal();
        Live.Dispose();
    }
}
