// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using TswEbula.Data;
using TswEbula.Live;

namespace TswEbula.Core;

public enum NavMode { Manual, Time, TimePaused, Gps }

/// <summary>EBuLa 时钟：本机时间 + 偏移。可暂停（S）、±5 s、和 TSW 同步。单位：当天秒数。</summary>
public sealed class Clock
{
    double _base = 8 * 3600;
    DateTime _at = DateTime.UtcNow;
    public bool Paused { get; private set; }
    public bool Synced { get; private set; }
    public DateTime LastSync { get; private set; }

    public double Now => Norm(Paused ? _base : _base + (DateTime.UtcNow - _at).TotalSeconds);
    static double Norm(double s) => ((s % 86400) + 86400) % 86400;

    public void Set(double sec) { _base = Norm(sec); _at = DateTime.UtcNow; }
    public void Adjust(double d) => Set(Now + d);
    public void TogglePause()
    {
        var n = Now;
        Paused = !Paused;
        Set(n);
    }
    /// <summary>重新校准：解除暂停、忘掉上次同步，下一帧游戏时间直接对上。</summary>
    public void Unsync()
    {
        if (Paused) TogglePause();
        Synced = false;
    }
    /// <summary>TSW 给的游戏时间。暂停时不跟。</summary>
    public void Sync(double gameSec)
    {
        if (Paused) return;
        Set(gameSec);
        Synced = true;
        LastSync = DateTime.UtcNow;
    }
}

/// <summary>
/// 位置标记（原版的 currentPosition）和三种跟随模式：
///  manuell —— 只靠 ▲▼；Zeit —— 按计划时刻自动走；Ortung —— GPS 位移累计米数，接近锚点 500 m 内吸附（同原版）。
/// 显示窗口 15 行，◀▶ 每次翻 14 行，手动翻页 10 秒后自动回到标记处。
/// </summary>
public sealed class Navigator
{
    /// <summary>正文显示行数：经典 / 窄边框 15 行；现代数字样式屏幕更高，18 行（由 EbulaView.UpdateAspect 设置）。</summary>
    public static int Lines { get; set; } = 15;
    public Fahrplan? Fp { get; private set; }
    public int Pos { get; private set; }
    public int ListPos { get; private set; }
    public NavMode Mode { get; private set; } = NavMode.Manual;
    public double TotalM { get; private set; }
    public double DelaySec { get; private set; }
    public string? LastFix { get; private set; }
    /// <summary>是否使用多路融合定位（默认 true）；false 时使用原版 GPS 位移 + 锚点吸附。</summary>
    public bool UseFusion { get; set; } = true;
    public Locator Fusion { get; } = new();

    DateTime _scrolledAt = DateTime.MinValue;
    double _lastLat, _lastLon;
    int _refIdx = -1;            // 下一个锚点（Book.Anchors 下标）
    double _refLast = -1;
    readonly Clock _clock;

    public Navigator(Clock clock) { _clock = clock; }

    public void SetFahrplan(Fahrplan? fp, double? keepM = null)
    {
        Fp = fp;
        Pos = 0; ListPos = 0; TotalM = 0; DelaySec = 0;
        _lastLat = _lastLon = 0;
        _refIdx = -1; _refLast = -1;
        if (fp == null || fp.Steps.Count == 0)
        {
            Fusion.SetBook(null, null);
            return;
        }
        if (keepM.HasValue)
        {
            TotalM = keepM.Value;
            Pos = fp.IndexAtM(TotalM);
            Fusion.SetBook(fp.Book, null, TotalM / 1000.0);
        }
        else
        {
            // 从第一个停站开始
            var first = fp.Steps.FirstOrDefault(s => s.Stop != null);
            Pos = first?.I ?? 0;
            TotalM = fp.Steps[Pos].CumM;
            Fusion.SetBook(fp.Book, null);
        }
        Recentre(true);
        FindNextRef();
        UpdateDelay();
    }

    /// <summary>运行时切换「多路融合 / 原版定位」，保持当前位置不跳变。</summary>
    public void SetUseFusion(bool useFusion)
    {
        if (UseFusion == useFusion) return;
        UseFusion = useFusion;
        if (Fp == null) return;
        if (useFusion)
            Fusion.SetBook(Fp.Book, null, TotalM / 1000.0);
        else
        {
            _lastLat = _lastLon = 0;
            FindNextRef();
        }
    }

    /// <summary>重新校准：融合定位器清零（脱开路书），下一帧遥测进来时按 GPS / 限速 / 信号重新初始化。</summary>
    public void ResetFusion()
    {
        Fusion.SetBook(null, null);
        _lastLat = _lastLon = 0;
        LastFix = null;
    }

    public void SetMode(NavMode m)
    {
        Mode = m;
        if (m == NavMode.Time) DelaySec = 0;
        if (m == NavMode.Gps)
        {
            _lastLat = _lastLon = 0;
            TotalM = Fp?.Steps[Pos].CumM ?? 0;
            FindNextRef();
            if (Fp != null) Fusion.SetBook(Fp.Book, null, TotalM / 1000.0);
        }
    }

    public void ToggleTimePause()
    {
        if (Mode == NavMode.Time) Mode = NavMode.TimePaused;
        else if (Mode == NavMode.TimePaused) Mode = NavMode.Time;
    }

    /// <summary>▲▼：移动标记一行，重新算晚点；Ortung 下同时把累计米数对齐到这一行。</summary>
    public void MoveMarker(int d)
    {
        if (Fp == null) return;
        Pos = Math.Clamp(Pos + d, 0, Fp.Steps.Count - 1);
        TotalM = Fp.Steps[Pos].CumM;
        if (Mode is NavMode.Manual or NavMode.Time or NavMode.TimePaused)
            DelaySec = Fahrplan.Wrap(_clock.Now - Fp.Steps[Pos].SchedSec);
        if (Mode == NavMode.Gps)
        {
            FindNextRef();
            Fusion.SetS(TotalM / 1000.0, d >= 0 ? "手动 ▲" : "手动 ▼");
            LastFix = "手动 ▲▼";
        }
        Recentre(false);
        UpdateDelay();
    }

    /// <summary>直接把标记放到某一行（点行）。</summary>
    public void SetPos(int i)
    {
        if (Fp == null) return;
        MoveMarker(i - Pos);
    }

    public void Page(int d)
    {
        if (Fp == null) return;
        ListPos = Math.Clamp(ListPos + d * (Lines - 1), 0, Math.Max(0, Fp.Steps.Count - Lines));
        _scrolledAt = DateTime.UtcNow;
    }

    public bool Scrolled => DateTime.UtcNow - _scrolledAt < TimeSpan.FromSeconds(10);

    /// <summary>翻页后立刻回到标记所在位置（不等 10 秒自动回位）。</summary>
    public void BackToMarker()
    {
        _scrolledAt = DateTime.MinValue;
        Recentre(true);
    }

    void Recentre(bool force)
    {
        if (Fp == null) return;
        int e = Pos - ListPos;
        if (force || e > Lines / 2 || e < 0 || e >= Lines)
            ListPos = Math.Clamp(Pos, 0, Math.Max(0, Fp.Steps.Count - Lines));
    }

    /// <summary>每秒调用：Zeit 模式推进标记、翻页超时回位、更新晚点。</summary>
    public void Tick()
    {
        if (Fp == null) return;
        double now = _clock.Now;
        if (Mode == NavMode.Time)
        {
            var st = Fp.Steps;
            while (Pos + 1 < st.Count && !double.IsNaN(st[Pos + 1].SchedSec) && Fahrplan.Wrap(st[Pos + 1].SchedSec + DelaySec - now) < 0)
            {
                Pos++;
                // 到站时早了：等到发车（晚点不为负）
                if (st[Pos].IsStop && DelaySec < 0) DelaySec = 0;
            }
            TotalM = st[Pos].CumM;
        }
        if (!Scrolled) Recentre(false);
        UpdateDelay();
    }

    void UpdateDelay()
    {
        if (Fp == null || Mode is NavMode.Time or NavMode.TimePaused) return;
        double now = _clock.Now;
        double sched = Mode == NavMode.Gps ? Fp.SchedAtM(TotalM) : Fp.Steps[Pos].SchedSec;
        if (!double.IsNaN(sched)) DelaySec = Fahrplan.Wrap(now - sched);
    }

    // ---------------- Ortung（同原版的锚点算法） ----------------

    void FindNextRef()
    {
        _refIdx = -1; _refLast = -1;
        if (Fp == null) return;
        var a = Fp.Book.Anchors;
        for (int k = 0; k < a.Count; k++)
            if (a[k].Row > Pos) { _refIdx = k; return; }
    }

    /// <summary>刚载入、或者瞬移之后：离锚点折线 300 m 内就直接定位（原版没有这一步，只能 ▲▼）。</summary>
    public bool TryInitFromGps(double lat, double lon)
    {
        if (Fp == null || Fp.Book.Anchors.Count < 2) return false;
        var c = Fp.Book.ProjectAll(lat, lon).FirstOrDefault();
        if (c == default || c.Off > 300) return false;
        TotalM = c.S * 1000;
        Pos = Fp.IndexAtM(TotalM);
        _lastLat = lat; _lastLon = lon;
        FindNextRef();
        Recentre(true);
        LastFix = "GPS 初定位";
        UpdateDelay();
        return true;
    }

    /// <summary>统一遥测入口：根据 UseFusion 分发到多路融合器或原版定位算法。</summary>
    public void UpdateTelemetry(Telemetry t, bool needInit)
    {
        if (Fp == null || Mode != NavMode.Gps) return;
        if (UseFusion)
        {
            if (Fusion.Book != Fp.Book)
                Fusion.SetBook(Fp.Book, t);
            else if (needInit)
                Fusion.TryInitGps(t);
            Fusion.Update(t);
            TotalM = Fusion.PositionM;
            LastFix = Fusion.LastFix?.Source;
            Advance();
            return;
        }
        if (t.Lat is { } la && t.Lon is { } lo)
        {
            if (needInit) TryInitFromGps(la, lo);
            UpdateLocation(la, lo);
        }
    }

    public void UpdateLocation(double lat, double lon)
    {
        if (Fp == null || Mode != NavMode.Gps) return;
        if (lat == 0 && lon == 0) return;
        if (_lastLat == 0 && _lastLon == 0) { _lastLat = lat; _lastLon = lon; return; }
        double d = Geo.Distance(_lastLat, _lastLon, lat, lon);
        if (d < 1) return;
        if (d > 2000)
        {
            // 瞬移（读档、换车）：重新初定位
            _lastLat = lat; _lastLon = lon;
            TryInitFromGps(lat, lon);
            return;
        }
        TotalM += d;
        _lastLat = lat; _lastLon = lon;
        Advance();
        if (_refIdx < 0) return;
        var a = Fp.Book.Anchors[_refIdx];
        double dist = Geo.Distance(a.Lat, a.Lon, lat, lon);
        if (_refLast < 0) { _refLast = dist; return; }
        if (dist < _refLast)
        {
            _refLast = dist;
            if (dist < 500)
            {
                TotalM = a.S * 1000 - dist;
                LastFix = $"锚点 km {Fp.Steps[a.Row].Km:0.0}";
                Advance();
            }
            return;
        }
        if (dist > _refLast)
        {
            // 过了这个锚点，换下一个
            int k = _refIdx + 1;
            _refIdx = k < Fp.Book.Anchors.Count ? k : -1;
            _refLast = -1;
        }
    }

    void Advance()
    {
        var st = Fp!.Steps;
        int p = Fp.IndexAtM(TotalM);
        if (p != Pos) { Pos = p; Recentre(false); }
        UpdateDelay();
    }

    /// <summary>原版格式：+分.十秒（例如 +2.3 = 晚 2 分 30 秒）。</summary>
    public string DelayString
    {
        get
        {
            if (Fp == null || Fp.Steps.Count == 0) return "0";
            int t = (int)Math.Round(Math.Abs(DelaySec));
            int m = t / 60, z = t % 60 / 10;
            if (m > 1440) return DelaySec >= 0 ? ">+1440" : "<-1440";
            return (DelaySec >= 0 ? "+" : "-") + m + "." + z;
        }
    }
}
