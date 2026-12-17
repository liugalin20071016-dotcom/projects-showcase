// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using TswEbula.Core;
using TswEbula.Data;
using TswEbula.Live;

namespace TswEbula.UI;

public sealed partial class EbulaView
{
    Fahrplan? _webBook;
    int _webBookId;

    sealed record LaRow(int Zone, int Speed, bool Known, bool Start, bool End);
    sealed record TableRow(int Index, string Km, int Speed, bool SpeedChange, string Place, int PlaceSize, bool IsStation, string Detail,
        int? Gradient, string Arr, string Dep, bool KmJump, bool DoubleTrack, bool Tunnel, bool TunnelStart,
        bool TunnelEnd, string? Sign, LaRow[] La);

    // Called under Engine.Sync. Only the currently visible content crosses the display bridge.
    object CreateWebFrame()
    {
        var fp = _e.Fp;
        var nav = _e.Nav;
        if (!ReferenceEquals(fp, _webBook))
        {
            _webBook = fp;
            _webBookId++;
        }

        var (slowdown, halt) = fp != null ? PreviewText(fp, nav) : ("", "");
        var useBadge = nav.Mode == NavMode.Gps && fp != null;
        return new
        {
            lang = Zh ? "zh-CN" : "de",
            Night, Dark, TopMostOn, _s.FontName, _s.CjkFontName, style = _s.Style,
            cEnabled = true,   // C 任何页面都能按：时刻表页 = 回选车次列表
            top = TopLabels(), soft = SoftLabels(), recal = _e.Recalibrating,
            header = HeaderText(fp), _e.Clock.Paused,
            preview = new { slowdown, halt, la = LaPreviewText(nav) },
            status = StatusText(nav),
            badge = !useBadge ? "" : nav.UseFusion ? nav.Fusion.StatusSummary(Zh) : T("Orig", "原版"),
            warning = useBadge && nav.UseFusion && nav.Fusion.HasWarning,
            toast = _toast,
            body = CreateWebBody(fp, nav)
        };
    }

    string LaPreviewText(Navigator nav)
    {
        if (_e.LaActive is { } active)
            return T($"La: {active.V} km/h aktiv", $"慢行 {active.V} km/h 中");
        if (_e.LaText.Length == 0) return "";

        // Engine decides when the preview applies. The display only changes the distance format.
        var next = _e.La.Where(la => !la.EndKnown && la.StartM > nav.TotalM).MinBy(la => la.StartM);
        if (next == null) return "";
        double distance = Math.Round((next.StartM - nav.TotalM) / 100, MidpointRounding.AwayFromZero) * 100;
        return T($"La: {next.V} km/h in {distance:0} m!", $"慢行 {next.V} km/h · 前方 {distance:0} m");
    }

    object CreateWebBody(Fahrplan? fp, Navigator nav)
    {
        var title = PopupTitle();
        switch (_pop)
        {
            case Pop.Dlc or Pop.Tt or Pop.Svc:
                var list = CurrentList();
                NormalizeList(list.Count);
                return new
                {
                    kind = "list", title, page = _pop.ToString(), search = _pop == Pop.Svc,
                    selected = _sel, offset = _scroll, total = list.Count, limit = ListRows,
                    empty = T("Keine Ergebnisse", "（没有结果）"),
                    items = list.Skip(_scroll).Take(ListRows).Select(item => new { item.Id, item.Text, item.Sub }).ToArray()
                };
            case Pop.Zeit:
                return new { kind = "clock", title, time = UeTime.Hhmm(_zeitTemp, true), field = _zeitField, mode = TimeModeText(), help = TimeHelp() };
            case Pop.Fsd:
                if (fp == null) return new { kind = "info", title, fields = Array.Empty<object>(), stops = Array.Empty<object>() };
                return new
                {
                    kind = "info", title,
                    fields = FsdFields(fp).Select(field => new { field.Label, field.Value }).ToArray(),
                    stops = fp.Book.Stops.Select(stop => new
                    {
                        station = stop.Def.Station, pass = Simulator.IsPass(stop),
                        arr = UeTime.Hhmm(stop.Def.Arr), dep = UeTime.Hhmm(stop.Def.Dep)
                    }).ToArray()
                };
            default:
                if (fp == null || fp.Steps.Count == 0) return new { kind = "idle", lines = IdleLines() };
                return new
                {
                    kind = "table", book = _webBookId, lines = Navigator.Lines, fp.MaxV, nav.Scrolled,
                    marker = nav.Pos, reverse = _e.GegenGleis,
                    previousSpeed = nav.ListPos > 0 ? fp.Steps[nav.ListPos - 1].SpeedStep : 0,
                    rows = Enumerable.Range(nav.ListPos, Math.Min(Navigator.Lines, fp.Steps.Count - nav.ListPos))
                        .Select(index => CreateTableRow(fp, index)).ToArray()
                };
        }
    }

    TableRow CreateTableRow(Fahrplan fp, int index)
    {
        var step = fp.Steps[index];
        var point = step.P;
        var row = step.Row;
        var stationText = point.Station != null ? StationText(point.Station) : default;
        bool isStation = point.Station != null && stationText.Abbr.Length == 0;
        var (place, abbr, size) = point.Station != null ? WithSize(stationText, 21)
            : point.Location != null ? WithSize(Loc(point.Location), 20)
            : row.LineChange != null ? (T("Strecke ", "线路 ") + row.Track.TrimEnd('R', 'r'), "", 15)
            : ("", "", 20);
        var detail = point.SignalSpeed ?? (point.Zs2 ? "Zs 2" + (point.Zs2Dir != null ? " " + point.Zs2Dir : "") : abbr);
        double from = step.CumM, to = index + 1 < fp.Steps.Count ? fp.Steps[index + 1].CumM : from + 1;
        var zones = _e.La.Select((la, zone) => (la, zone))
            .Where(x => LaOverlaps(x.la, from, to))
            .Select(x => new LaRow(x.zone, x.la.V, x.la.EndKnown, x.la.StartM >= from, x.la.EndKnown && x.la.DrawEndM < to))
            .ToArray();
        return new TableRow(index, Km(step.Km), step.SpeedStep, step.SpeedChange, place, size, isStation, detail,
            point.Gradient, step.Arr, step.Dep, row.Jump || row.LineChange != null, row.DoubleTrack, row.InTunnel,
            point.TunnelStart, point.TunnelEnd, point.Sign, zones);
    }

    static (string Text, string Abbr, int Size) WithSize((string Text, string Abbr) place, int size) => (place.Text, place.Abbr, size);

    static bool LaOverlaps(LaSpan la, double from, double to) => la.DrawEndM >= from && la.StartM < to && la.V > 0;
}
