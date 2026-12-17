// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
namespace TswEbula.Core;

/// <summary>一处临时限速（La），位置用路书米数（Step.CumM 的坐标）。</summary>
public sealed class LaSpan
{
    public double StartM;
    /// <summary>终点；还没开出去时为 null（游戏不提前给终点）。</summary>
    public double? EndM;
    public int V;
    public bool Entered;
    public DateTime Seen;

    /// <summary>画图用的终点：未知时先按起点后 300 m 画一段虚的。</summary>
    public double DrawEndM => EndM ?? StartM + 300;
    public bool EndKnown => EndM.HasValue;
}
