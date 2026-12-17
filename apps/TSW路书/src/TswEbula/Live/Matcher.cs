// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Text.RegularExpressions;
using TswEbula.Data;

namespace TswEbula.Live;

/// <summary>用游戏里的 currentServiceName 去匹配数据里的车次（Service / number / name）。</summary>
public static class Matcher
{
    static string N(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    static readonly Regex Digits = new(@"\d{3,6}", RegexOptions.Compiled);

    public sealed record Hit(RouteData Route, ServiceDef Svc, int Score);

    public static Hit? Match(DataStore store, string? serviceName, string? vehicle, double? lat, double? lon)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return null;
        var name = serviceName.Trim();
        var nn = N(name);
        var nums = Digits.Matches(name).Select(m => m.Value).ToHashSet();
        Hit? best = null;
        foreach (var r in store.Routes)
        {
            double? near = null;
            if (lat.HasValue && lon.HasValue)
            {
                double md = double.MaxValue;
                foreach (var t in r.Tracks) foreach (var p in t.Regel)
                    if (p.HasGps) md = Math.Min(md, Geo.Distance(lat.Value, lon.Value, p.Lat!.Value, p.Lon!.Value));
                near = md;
            }
            foreach (var tt in r.Timetables)
                foreach (var s in tt.Services)
                {
                    if (s.Route.Count == 0) continue;
                    int sc = 0;
                    if (s.Service.Length > 0 && N(s.Service) == nn) sc = 100;
                    else if (s.Service.Length >= 4 && nn.Contains(N(s.Service))) sc = 85;
                    else if (s.Name.Length > 0 && N(s.Name) == nn) sc = 80;
                    else if (s.Number.Length >= 3 && nums.Contains(s.Number)) sc = 60;
                    else if (s.Name.Length >= 6 && nn.Contains(N(s.Name))) sc = 50;
                    if (sc == 0) continue;
                    if (near is < 30000) sc += 20;
                    else if (near is > 150000) sc -= 30;
                    if (!string.IsNullOrEmpty(vehicle) && !string.IsNullOrEmpty(s.Info.Vehicle) &&
                        N(vehicle).Contains(N(s.Info.Vehicle).Replace("db", ""))) sc += 10;
                    if (tt.Index == 0) sc += 1;
                    if (best == null || sc > best.Score) best = new Hit(r, s, sc);
                }
        }
        return best is { Score: >= 50 } ? best : null;
    }
}
