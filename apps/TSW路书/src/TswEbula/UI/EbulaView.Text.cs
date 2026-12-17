// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using TswEbula.Core;
using TswEbula.Data;

namespace TswEbula.UI;

public sealed partial class EbulaView
{
    string[] HeaderText(Fahrplan? fp)
    {
        string zug = fp == null ? "" : (fp.Book.Service.Number.Length > 0 ? fp.Book.Service.Number : fp.Book.Service.Service);
        string name = fp == null ? "" : fp.Book.Route.FullName;
        return [zug, name, DateTime.Now.ToString("dd.MM.yyyy"), UeTime.Hhmm(_e.Clock.Now, true)];
    }

    (string Slowdown, string Halt) PreviewText(Fahrplan fp, Navigator nav)
    {
        var slow = fp.NextSlowdown(nav.Pos);
        string a = slow != null ? T($"ab km {Km(slow.Km)}: {slow.SpeedStep} km/h", $"自 km {Km(slow.Km)} 起限速 {slow.SpeedStep} km/h") : "";
        string halt = T("Nächster Halt: ", "下一停车站：") + NextStopBeyondWindow(fp, nav);
        return (a, halt);
    }

    string[] StatusText(Navigator nav)
    {
        string mode = nav.Mode switch { NavMode.Gps => T("Ortung", "定位"), NavMode.Time => T("Zeit", "按时刻"), NavMode.TimePaused => T("Zeit - pausiert", "按时刻·暂停"), _ => T("manuell", "手动") };
        string conn = _e.Sim != null ? "SIM" : _e.Live.Connected ? "TSW" : "—";
        return [mode, _e.GntActive ? "GNT" : "", "RW /" + (_e.GegenGleis ? "l" : "r"), conn, "GSM-R", nav.DelayString + T(" min", " 分")];
    }

    List<string> IdleLines()
    {
        var lines = new List<string>
        {
            "没有载入车次。",
            "",
            "· 按 Zug（软键 1）手动选线路和车次；",
            _s.AutoMatch ? "· 或者开着 TSW 进入驾驶，会自动匹配车次并切到 Ortung。" : "· 自动匹配已关闭（Einst 里打开）。",
            "",
            $"TSW：{(_e.Sim != null ? "模拟中" : _e.Live.Status)}（端口 {_s.TswPort}）",
            $"线路数据：{_e.Store.Routes.Count} 条（{_e.Store.Directory}）",
        };
        if (_e.MatchNote != null) lines.Add("匹配：" + _e.MatchNote);
        foreach (var err in _e.Store.LoadErrors.Take(3)) lines.Add("⚠ " + err);
        return lines;
    }

    string PopupTitle()
    {
        return _pop switch
        {
            Pop.Dlc => T("Streckenauswahl   (1–0 = Zugnummer in allen Strecken suchen)", "选择线路   （按 1–0 直接搜全部线路的车次号）"),
            Pop.Tt => T("Fahrplan wählen", "选择时刻表"),
            Pop.Svc => (_svcGlobal ? T("Alle Strecken", "全部线路") : T("Zugauswahl", "选择车次")) + (_search.Length > 0
                ? T($"   Suche: {_search}_   (◀ löschen)", $"   车次号：{_search}_   （◀ 删一位）")
                : T("   Suche: _   (Zugnummer mit 1–0 eingeben)", "   车次号：_   （用下排 1–0 键或键盘输入）")),
            Pop.Fsd => T("FSD – Zug- und Streckendaten", "列车数据（FSD）"),
            Pop.Zeit => T("Zeit", "时钟与标记模式"),
            _ => ""
        };
    }

    void NormalizeList(int count)
    {
        _sel = Math.Clamp(_sel, 0, Math.Max(0, count - 1));
        if (_sel < _scroll) _scroll = _sel;
        if (_sel >= _scroll + ListRows) _scroll = _sel - ListRows + 1;
    }

    List<(string Label, string Value)> FsdFields(Fahrplan fp)
    {
        var s = fp.Book.Service;
        var i = s.Info;
        var stops = fp.Book.Stops;
        return new List<(string, string)>
        {
            (T("Zug", "车次"), string.IsNullOrEmpty(s.Service) ? s.Number : $"{s.Service} ({s.Number})"),
            (T("Strecke", "运行区段"), $"{stops.FirstOrDefault()?.Def.Station} – {stops.LastOrDefault()?.Def.Station}"),
            (T("Fahrzeug", "车型"), i.Vehicle ?? ""),
            (T("Zugart", "列车种类"), i.ServiceClass == "Freight" ? T("Güterzug", "货物列车") : i.ServiceClass == "Passenger" ? T("Reisezug", "旅客列车") : i.ServiceClass ?? ""),
            (T("Wagen", "辆数"), i.Cars?.ToString() ?? ""),
            (T("Masse", "总重"), i.Weight is { } w ? $"{w} t" : ""),
            (T("Länge", "全长"), i.Length is { } l ? $"{l} m" : ""),
            (T("Vmax", "最高速度"), s.Vmax is { } v ? $"{v} km/h" : ""),
            (T("Brh", "制动百分数 Brh"), i.Brh is { } b ? $"{b}" : ""),
            (T("PZB", "PZB 列车类别"), i.Pzb ?? ""),
            (T("Gleis", "运行线路"), _e.GegenGleis ? T("Gegengleis (/l)", "反方向线路（左线 /l）") : T("Regelgleis (/r)", "正方向线路（右线 /r）")),
            (T("Daten", "数据"), T(
                $"{fp.Book.Anchors.Count} GPS · {fp.Book.Signals.Count} Sig · {fp.Book.Length:0.0} km" + (fp.Book.HasDm ? " (dm)" : ""),
                $"{fp.Book.Anchors.Count} 锚点 · {fp.Book.Signals.Count} 信号 · {fp.Book.Length:0.0} km" + (fp.Book.HasDm ? " · 实距" : ""))),
        };
    }

    string TimeModeText()
    {
        return T("Modus: ", "模式：") + (_zeitMode switch
        {
            NavMode.Gps => _s.UseFusion
                ? T("Ortung (Fusion)", "定位（多路融合）：融合 GPS、速度、限速点、信号机与停站；时钟自动同步")
                : T("Ortung (Original)", "定位（原版）：按 TSW 给的 GPS 累计走行距离，经过锚点时对齐；时钟自动同步"),
            NavMode.Time => T("Zeit-Automatik", "按时刻（Zeit-Automatik）：标记按时刻表时间自动前进"),
            _ => T("manuell", "手动（manuell）：只用 ▲▼ 移动标记")
        });
    }

    string[] TimeHelp()
    {
        string conn = _e.Sim != null ? "模拟中" : _e.Live.Status;
        return
        [
            T("4 / 5 = Stunde ±    6 / 7 = Minute ±    8 = manuell ⇄ Zeit    9 = Ortung", "4 / 5 = 小时 ±    6 / 7 = 分钟 ±    8 = 手动 ⇄ 按时刻    9 = 定位"),
            T("Stunde/Minute/Sekunde antippen, dann Mausrad oder ▲▼ = ±1", "点一下时/分/秒选中（灰框），再滚滚轮或按 ▲▼ 加减；点别处取消"),
            T("E = übernehmen    C = abbrechen", "E = 确定    C = 取消"),
            "",
            $"TSW：{conn}    端口 {_s.TswPort}" + (_e.Clock.Synced ? $"    时钟上次同步 {(DateTime.UtcNow - _e.Clock.LastSync).TotalSeconds:0} 秒前" : ""),
        ];
    }

}
