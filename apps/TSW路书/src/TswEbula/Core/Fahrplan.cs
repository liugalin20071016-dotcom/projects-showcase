// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using TswEbula.Data;

namespace TswEbula.Core;

/// <summary>EBuLa 的一行（原版里叫 step）。</summary>
public sealed class Step
{
    public int I;
    public BookRow Row = null!;
    public double CumM;            // 从路书起点累计的米数
    public double DistM;           // 到下一行的米数
    public int SpeedStep;          // 显示用限速（≤160，GNT 时用 GNT 速度）
    public bool SpeedChange;
    public bool Slowdown;          // 比前一段慢
    public double SchedSec = double.NaN;  // 计划经过/出发时刻（当天秒数）
    public string Arr = "", Dep = "";
    public bool IsStop;            // 有到站时刻、不是通过
    public BookStop? Stop;

    public TrackPoint P => Row.P;
    public double Km => Row.Km;
}

/// <summary>
/// 由路书生成 EBuLa 各行：显示限速（160 封顶、GNT 剖面）、加减速曲线、每行的计划时刻。
/// 计划时刻：按限速算一条理想速度曲线（起停按加/减速度），再按时刻表把相邻两个停站之间的运行时间拉伸对齐。
/// </summary>
public sealed class Fahrplan
{
    public Book Book { get; }
    public bool Gnt { get; }
    public List<Step> Steps { get; } = [];
    public bool GntAvailable { get; }
    public int MaxV { get; }

    public Fahrplan(Book book, bool gnt)
    {
        Book = book;
        GntAvailable = book.Rows.Any(r => r.InGnt || r.P.GntSpeed.HasValue);
        Gnt = gnt && GntAvailable;
        Build();
        MaxV = Math.Max(40, Steps.Count == 0 ? 160 : Steps.Max(s => s.SpeedStep));
    }

    void Build()
    {
        var rows = Book.Rows;
        int prev = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            int v = (Gnt && r.InGnt && r.GntV.HasValue) ? r.GntV.Value : Math.Min(160, r.V ?? prev);
            if (v == 0) v = prev;
            var st = new Step
            {
                I = i, Row = r, SpeedStep = v,
                SpeedChange = v != prev && v > 0,
                Slowdown = prev > 0 && v < prev,
                CumM = r.S * 1000,
            };
            if (r.StopIndex is { } si)
            {
                var bs = Book.Stops[si];
                st.Stop = bs;
                st.Arr = Hhmm(bs.Def.Arr);
                st.Dep = Hhmm(bs.Def.Dep);
                bool pass = bs.Def.Arr == bs.Def.Dep && bs.Def.DoorSide == null;
                st.IsStop = !pass;
                if (pass) st.Arr = "";
            }
            if (v > 0) prev = v;
            Steps.Add(st);
        }
        for (int i = 0; i < Steps.Count - 1; i++) Steps[i].DistM = Steps[i + 1].CumM - Steps[i].CumM;
        Schedule();
    }

    static string Hhmm(double? s)
    {
        if (s is null) return "";
        var t = ((s.Value % 86400) + 86400) % 86400;
        int h = (int)(t / 3600), m = (int)(t % 3600 / 60), sec = (int)(t % 60);
        // 原版显示到 0.1 分（6 秒一档）：用 ' 后面一位小数
        int tenth = sec / 6;
        return tenth == 0 ? $"{h:00}:{m:00}" : $"{h:00}:{m:00}.{tenth}";
    }

    void Schedule()
    {
        int n = Steps.Count;
        if (n == 0) return;
        bool pax = Book.Service.Info.ServiceClass == "Passenger";
        double a = pax ? 0.5 : 0.25, b = pax ? 0.75 : 0.5;
        double vmaxTrain = (Book.Service.Vmax ?? 200) / 3.6;
        var vLim = Steps.Select(s => Math.Min(vmaxTrain, Math.Max(10, s.SpeedStep) / 3.6)).ToArray();
        var v = new double[n];
        // 正向：加速
        v[0] = 0;
        for (int i = 1; i < n; i++)
        {
            double d = Steps[i - 1].DistM;
            v[i] = Math.Min(vLim[i - 1], Math.Sqrt(v[i - 1] * v[i - 1] + 2 * a * d));
            if (Steps[i].IsStop) v[i] = 0;
        }
        // 反向：制动
        v[n - 1] = 0;
        for (int i = n - 2; i >= 0; i--)
        {
            double d = Steps[i].DistM;
            v[i] = Math.Min(v[i], Math.Sqrt(v[i + 1] * v[i + 1] + 2 * b * d));
            if (Steps[i].IsStop) v[i] = 0;
        }
        var run = new double[n]; // 第 i 行到第 i+1 行的理想运行秒数
        for (int i = 0; i < n - 1; i++)
        {
            double avg = Math.Max(1.5, (v[i] + v[i + 1]) / 2);
            run[i] = Steps[i].DistM / avg;
        }
        // 时刻锚点：每个停站的到/发
        var anchors = new List<(int I, double Arr, double Dep)>();
        foreach (var s in Steps)
            if (s.Stop is { } bs && (bs.Def.Arr.HasValue || bs.Def.Dep.HasValue))
                anchors.Add((s.I, bs.Def.Arr ?? bs.Def.Dep!.Value, bs.Def.Dep ?? bs.Def.Arr!.Value));
        if (anchors.Count == 0) return;
        foreach (var (ai, arr, dep) in anchors) Steps[ai].SchedSec = dep;
        // 停站之间按比例拉伸
        for (int k = 0; k + 1 < anchors.Count; k++)
        {
            var (i0, _, dep0) = anchors[k];
            var (i1, arr1, _) = anchors[k + 1];
            double ideal = 0;
            for (int i = i0; i < i1; i++) ideal += run[i];
            double gap = Wrap(arr1 - dep0);
            if (gap < 0) gap += 86400;
            double f = ideal > 0 ? gap / ideal : 1;
            double t = dep0;
            for (int i = i0 + 1; i < i1; i++) { t += run[i - 1] * f; Steps[i].SchedSec = t; }
        }
        // 第一个停站之前、最后一个之后：不拉伸
        double tt = Steps[anchors[0].I].SchedSec;
        for (int i = anchors[0].I - 1; i >= 0; i--) { tt -= run[i]; Steps[i].SchedSec = tt; }
        tt = Steps[anchors[^1].I].SchedSec;
        for (int i = anchors[^1].I + 1; i < n; i++) { tt += run[i - 1]; Steps[i].SchedSec = tt; }
    }

    public static double Wrap(double d) => ((d + 43200) % 86400 + 86400) % 86400 - 43200;

    /// <summary>当前行 pos 之后的下一个降速（原版：往前看 150 行）。</summary>
    public Step? NextSlowdown(int pos)
    {
        int cur = pos >= 0 && pos < Steps.Count ? Steps[pos].SpeedStep : 0;
        for (int i = pos + 1; i < Math.Min(Steps.Count, pos + 151); i++)
        {
            if (Steps[i].SpeedChange && Steps[i].SpeedStep < cur) return Steps[i];
            if (Steps[i].SpeedChange) cur = Steps[i].SpeedStep;
        }
        return null;
    }

    public int IndexAtM(double m)
    {
        int lo = 0, hi = Steps.Count - 1, ans = 0;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (Steps[mid].CumM <= m + 1e-6) { ans = mid; lo = mid + 1; } else hi = mid - 1;
        }
        return ans;
    }

    /// <summary>某个米数处的计划时刻（行间线性插值）。</summary>
    public double SchedAtM(double m)
    {
        int i = IndexAtM(m);
        var s = Steps[i];
        if (i + 1 >= Steps.Count || s.DistM <= 0) return s.SchedSec;
        var n = Steps[i + 1];
        double f = Math.Clamp((m - s.CumM) / s.DistM, 0, 1);
        return s.SchedSec + Wrap(n.SchedSec - s.SchedSec) * f;
    }
}
