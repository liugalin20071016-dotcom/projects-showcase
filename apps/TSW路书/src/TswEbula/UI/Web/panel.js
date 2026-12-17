// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
const $ = id => document.getElementById(id);
const svgNS = 'http://www.w3.org/2000/svg';
const width = 800;
let height = 450;   // 显示区高度 = 行数 × 30（经典 15 行；现代数字 18 行）
// 列宽合计严格 800px，与 panel.css --table-columns 完全一致：
// 限速图 | 限速值 | km | 左符号 | 轨道+隧道 | 右符号 | 地点 | 坡度 | 到点 | 发点
const columns = [104, 52, 78, 30, 38, 30, 248, 34, 98, 88];
const colLeft = columns.reduce((acc, w) => (acc.push((acc.at(-1) ?? 0) + w), acc), [0]);
const border = colLeft[2];              // 156：限速数字栏与公里栏 2px 分界竖线中心
const trackLeftX = colLeft[4] + 11;     // 275：左轨中心（双线对向主轨）
const trackRightX = colLeft[4] + 27;    // 291：右轨中心（正线/单线主轨，双轨间距 16px）
const placeLeft = colLeft[6];           // 332：地点栏左沿
const placeRight = colLeft[7];          // 580：地点栏右沿
const arrLeftX = colLeft[8];            // 614：到点栏 4px 左竖线中心
const depLeftX = colLeft[9];            // 712：到/发 4px 分界竖线中心
const speedBarWidth = 10;
const speedMinRight = 12;               // 10px 竖条最左沿为 2（紧贴左 2px 外框内侧）
const speedMaxRight = 100;              // 10px 竖条最右沿为 100（距数字列 104 留 4px）
const placeFontSize = 16;               // 地点栏全列统一字号（仅车站名加粗）

function element(tag, cls, content) {
  const el = document.createElement(tag);
  if (cls) el.className = cls;
  if (content != null) el.textContent = content;
  return el;
}

function svg(tag, attributes, parent) {
  const el = document.createElementNS(svgNS, tag);
  for (const [key, value] of Object.entries(attributes)) el.setAttribute(key, value);
  parent?.append(el);
  return el;
}

function rectPath(x, y, w, h) {
  return w > 0 && h > 0 ? `M${x},${y}H${x + w}V${y + h}H${x}Z` : '';
}

function label(parent, value, x, y, size, { bold, end, center, cls } = {}) {
  const text = svg('text', {
    x, y,
    'font-size': size,
    'font-weight': bold ? 700 : 400,
    'text-anchor': end ? 'end' : center ? 'middle' : 'start'
  }, parent);
  if (cls) text.setAttribute('class', cls);
  text.textContent = value ?? '';
  return text;
}

// 仅当用户切换到非思源黑体的自定义中文字体时，用脚本分段做 0.92em 字高匹配
function splitScripts(str) {
  const parts = [];
  let start = 0;
  const isCjk = ch => ch.charCodeAt(0) >= 0x2E80;
  for (let i = 1; i <= str.length; i++) {
    if (i === str.length || isCjk(str[i]) !== isCjk(str[start])) {
      parts.push({ text: str.slice(start, i), cjk: isCjk(str[start]) });
      start = i;
    }
  }
  return parts;
}

// 地点栏统一字号（16px）与字重（仅车站加粗，其余常规；中文类型词不再缩小）
function placeLabel(parent, row, baseline, colW, fits, useBuiltinCjk) {
  const isStation = row.isStation ?? (row.placeSize === 21 && !row.detail);
  const detail = label(parent, row.detail, colW - 6, baseline, placeFontSize, { end: true });
  const rawPlace = (row.place || '').replace(/[{}]/g, '');
  const place = label(parent, '', 6, baseline, placeFontSize, { bold: isStation });
  if (useBuiltinCjk) {
    place.textContent = rawPlace;
  } else {
    for (const seg of splitScripts(rawPlace)) {
      const attrs = {};
      if (seg.cjk) {
        attrs.class = 'cjk';
        attrs['font-size'] = '0.92em';
      }
      const run = svg('tspan', attrs, place);
      run.textContent = seg.text;
    }
  }
  fits.push(() => {
    const detailW = detail.getComputedTextLength();
    const gap = detailW > 0 ? 10 : 0;
    const room = Math.max(0, colW - 12 - detailW - gap);
    fitPlaceText(place, room, placeFontSize);
  });
}

// 超长地点优先轻微水平收紧（类似原版 font-stretch: condensed）以保持整屏字高统一，极端超长才微降字号
function fitPlaceText(text, room, baseSize) {
  const used = text.getComputedTextLength();
  if (used <= room || room <= 0) return;
  if (used <= room * 1.18) {
    text.setAttribute('textLength', room.toFixed(1));
    text.setAttribute('lengthAdjust', 'spacingAndGlyphs');
    return;
  }
  const scaled = Math.max(13, baseSize * (room * 1.15) / used);
  text.setAttribute('font-size', scaled.toFixed(2));
  if (text.getComputedTextLength() > room) {
    text.setAttribute('textLength', room.toFixed(1));
    text.setAttribute('lengthAdjust', 'spacingAndGlyphs');
  }
}

function fitText(text, room, size, minSize = 10) {
  const used = text.getComputedTextLength();
  if (used > room && room > 0) {
    text.setAttribute('font-size', Math.max(minSize, size * room / used).toFixed(2));
  }
}

// 公里数与时刻共用拆分渲染：公里小数同基线微缩，时刻半分钟上标清晰透气
function splitLabel(parent, value, separator, x, baseline, size, bold, suffixSize, raise, suffixDx = 0) {
  if (!value) return null;
  const split = value.indexOf(separator);
  const keepSep = separator === ',';
  const main = split < 0 ? value : value.slice(0, split);
  const text = label(parent, main, x, baseline, size, { bold, end: true });
  if (split >= 0) {
    if (keepSep) {
      const comma = svg('tspan', { 'font-size': size, dx: -1 }, text);
      comma.textContent = separator;
    }
    const attrs = { 'font-size': suffixSize };
    if (raise) attrs['baseline-shift'] = raise;
    if (suffixDx) attrs.dx = suffixDx;
    const suffix = svg('tspan', attrs, text);
    suffix.textContent = value.slice(split + 1);
  }
  return text;
}

// 线路符号：完全位于 30px 独立符号栏内居中，不与轨道栏隧道标志重叠；LZB/GNT 外框按解析物理像素格点精确对齐
function drawSign(parent, sign, w, h, colX, rowTopY, metrics, fits) {
  const cx = w / 2;
  const cy = h / 2;
  const ts = Math.max(0.25, metrics.totalScale);
  const originX = metrics.dispLeftPx + colX * ts;
  const originY = metrics.dispTopPx + rowTopY * ts;
  const snapX = v => (Math.round(originX + v * ts) - originX) / ts;
  const snapY = v => (Math.round(originY + v * ts) - originY) / ts;
  const px = n => Math.max(1, Math.round(n * ts)) / ts;
  if (sign === 'yen') {
    label(parent, '¥', cx, cy + 7.5, 22, { bold: true, center: true, cls: 'symbol' });
  } else if (/^(gnt|lzb)(_end)?$/.test(sign)) {
    const fw = 26, fh = 20;
    const bw = px(1.5);
    const bx0 = snapX(cx - fw / 2);
    const by0 = snapY(cy - fh / 2);
    const bx1 = snapX(cx + fw / 2);
    const by1 = snapY(cy + fh / 2);
    const text = label(parent, sign.slice(0, 3).toUpperCase(), (bx0 + bx1) / 2, (by0 + by1) / 2 + 4.5, 13, { center: true, cls: 'symbol' });
    const room = (bx1 - bx0) - bw * 2 - 4;
    fits.push(() => {
      if (text.getComputedTextLength() > room && room > 0) {
        text.setAttribute('textLength', room.toFixed(1));
        text.setAttribute('lengthAdjust', 'spacingAndGlyphs');
      }
    });
    if (sign.endsWith('_end')) {
      svg('line', {
        x1: (bx0 + bw).toFixed(4), y1: (by1 - bw).toFixed(4),
        x2: (bx1 - bw).toFixed(4), y2: (by0 + bw).toFixed(4),
        stroke: 'var(--sign-end)', 'stroke-width': px(1.6).toFixed(4), 'stroke-linecap': 'butt'
      }, parent);
    }
    const frameD =
      rectPath(bx0, by0, bx1 - bx0, bw) +
      rectPath(bx0, by1 - bw, bx1 - bx0, bw) +
      rectPath(bx0, by0 + bw, bw, by1 - by0 - bw * 2) +
      rectPath(bx1 - bw, by0 + bw, bw, by1 - by0 - bw * 2);
    svg('path', { d: frameD, class: 'fill-ink' }, parent);
  } else if (sign === 'short' || sign === 'short_distance') {
    svg('path', {
      d: `M${cx - 8.5},${cy - 6}H${cx + 8.5}L${cx},${cy + 6.5}Z`,
      class: 'graph-ink', 'stroke-width': px(2).toFixed(4), 'stroke-linejoin': 'miter'
    }, parent);
  } else if (sign === 'track_end' || sign === 'tracke_end') {
    const bw = px(2.5);
    const x0 = snapX(cx - 9);
    const yMid = snapY(cy) - bw / 2;
    const d = rectPath(x0, snapY(cy - 8), bw, snapY(cy + 8) - snapY(cy - 8)) +
      rectPath(x0, yMid, snapX(cx + 10) - x0, bw);
    svg('path', { d, class: 'fill-ink' }, parent);
  } else if (sign === 'el1') {
    svg('path', {
      d: `M${cx},${cy - 10}l10,10 -10,10 -10,-10Z`,
      fill: '#2445ff', stroke: 'var(--ink)', 'stroke-width': px(1.2).toFixed(4)
    }, parent);
    svg('path', {
      d: `M${cx - 3.8},${cy - 3.2}v6.2h7.6v-6.2`,
      fill: 'none', stroke: '#fff', 'stroke-width': px(2).toFixed(4)
    }, parent);
  }
}

// 隧道洞口路径（照 online-EBuLa 拱形洞口画法：start 拱口朝下，end 拱口朝上；均保持顺时针绕向以与轨道矩形在 nonzero 填充下实心合并）
function tunnelPortalPath(x0, x1, y0, y1, wallW, archDown) {
  const rx = Math.max(0.5, (x1 - x0) / 2 - wallW);
  const ry = Math.max(0.5, (y1 - y0) * 0.62);
  if (archDown) {
    return `M${x0},${y0}H${x1}V${y1}H${x1 - wallW}A${rx},${ry} 0 0,0 ${x0 + wallW},${y1}H${x0}Z`;
  }
  return `M${x0},${y0}H${x0 + wallW}A${rx},${ry} 0 0,0 ${x1 - wallW},${y0}H${x1}V${y1}H${x0}Z`;
}

// 解析物理像素网格吸附：#display 逻辑原点精确位于 #panel 内 (40, 144)，
// 将每条线的起止边界与线宽全部映射为精确整数屏幕物理像素，任何缩放比下均 100% 纯黑等粗、零灰边、零丢线。
function createChart(page, body, metrics) {
  const ts = Math.max(0.25, metrics.totalScale);
  const leftPx = metrics.dispLeftPx;
  const topPx = metrics.dispTopPx;
  const X = v => (Math.round(leftPx + v * ts) - leftPx) / ts;
  const Y = v => (Math.round(topPx + v * ts) - topPx) / ts;
  const pxN = (n, min = 1) => Math.max(min, Math.round(n * ts));
  const px = (n, min = 1) => pxN(n, min) / ts;
  // 按整数物理像素偏移量移动（用于以某中心吸附线的左右对称分配）
  const pxStep = nPx => nPx / ts;

  const w1 = px(1);             // 1px 地点横线
  const w2 = px(2);             // 2px 分隔横线 / 分界竖线 / 细轨
  const w3 = px(3, 2);          // 3px 隧道两侧短粗虚线与洞墙
  const w4 = px(4, 2);          // 4px 粗轨 / 到发竖线
  const w10 = px(10, 4);        // 10px 常规限速柱 / La 竖柱
  const w2Half = pxStep(Math.floor(pxN(2) / 2));
  const w4Half = pxStep(Math.floor(pxN(4, 2) / 2));

  height = body.lines * 30;
  const chart = svg('svg', { class: 'chart', viewBox: `0 0 ${width} ${height}`, 'aria-hidden': 'true' }, page);
  const defs = svg('defs', {}, chart);
  const hatch = svg('pattern', {
    id: 'la-hatch', width: 8, height: 8,
    patternUnits: 'userSpaceOnUse', patternTransform: 'rotate(45)'
  }, defs);
  svg('rect', { width: 2.8, height: 8, fill: 'var(--la)' }, hatch);

  const rowH = height / body.lines; // 逻辑行高 30px
  const rowBottomLogic = k => height - k * rowH;
  const rowBottomSnap = k => Y(height - k * rowH);
  const speedRightLogic = speed =>
    speedMinRight + (speedMaxRight - speedMinRight) * Math.min(speed, body.maxV) / Math.max(1, body.maxV);

  const leftInner = X(0) + w2;
  const borderX0 = X(border) - w2Half;
  const borderX1 = borderX0 + w2;
  const kmRight = X(colLeft[3]);
  const placeLeftS = X(placeLeft);
  const placeRightS = X(placeRight);
  const arrX0 = X(arrLeftX) - w4Half;
  const depX0 = X(depLeftX) - w4Half;
  const trackColX0 = X(colLeft[4]);
  const trackColX1 = X(colLeft[5]);

  let inkBars = '';      // 10px 常规限速竖柱
  let inkLines = '';     // 1px 地点横线、2px 分隔线、竖线、轨道线、隧道虚线与洞口
  let laHatchArea = '';  // La 终点未知斜纹填充
  let laKnownArea = '';  // La 终点已知半透明实色填充
  let laSolid = '';      // La 10px 橙色竖柱 + 起止 2px 橙色横线

  // 合并同速连续的常规限速竖柱，遇到 speedChange 精准止于 2px 横线上下沿
  let segX = null, segBot = 0, segTop = 0;
  const flushSpeedSeg = () => {
    if (segX != null && segBot > segTop) {
      inkBars += rectPath(segX - w10, segTop, w10, segBot - segTop);
    }
    segX = null;
  };

  body.rows.forEach((r, k) => {
    const bot = rowBottomSnap(k);
    const top = rowBottomSnap(k + 1);
    const hasBottomRule = k > 0 && r.speedChange;

    // 1. 水平分隔线（物理像素整数起点 + 精确整数厚度，全屏绝对等粗纯黑无灰边）
    if (hasBottomRule) {
      inkLines += rectPath(leftInner, bot - w2, borderX0 - leftInner, w2);
    }
    if (k > 0 && r.kmJump) {
      inkLines += rectPath(borderX1, bot - w2, kmRight - borderX1, w2);
    }
    if (k > 0) {
      inkLines += rectPath(placeLeftS, bot - w1, placeRightS - placeLeftS, w1);
    }

    // 2. 常规限速 10px 竖柱
    if (r.speed > 0) {
      const rx = Math.max(leftInner + w10, X(speedRightLogic(r.speed)));
      const barBot = hasBottomRule ? bot - w2 : bot;
      if (segX === rx && !hasBottomRule && segTop === bot) {
        segTop = top;
      } else {
        flushSpeedSeg();
        segX = rx;
        segBot = barBot;
        segTop = top;
      }
    } else {
      flushSpeedSeg();
    }

    // 3. La（临时限速）区段：10px 竖柱 + 起止 2px 橙横线
    const regRight = r.speed > 0 ? Math.max(leftInner + w10, X(speedRightLogic(r.speed))) : X(speedMaxRight);
    const regLeft = Math.max(leftInner, regRight - w10);
    for (const la of r.la) {
      const lx = Math.max(leftInner + w10, X(speedRightLogic(la.speed)));
      if (lx >= regRight) continue;
      const laLeft = Math.max(leftInner, lx - w10);
      const laRight = Math.min(lx, regLeft);
      const barTop = (la.end && la.known) ? top + w2 : top;
      const barBot = la.start ? bot - w2 : bot;

      if (regLeft > laRight) {
        const area = rectPath(laRight, barTop, regLeft - laRight, barBot - barTop);
        if (la.known) laKnownArea += area;
        else laHatchArea += area;
      }
      laSolid += rectPath(laLeft, top, laRight - laLeft, bot - top);
      if (la.start) {
        laSolid += rectPath(laLeft, bot - w2, regLeft - laLeft, w2);
      }
      if (la.end && la.known) {
        laSolid += rectPath(laLeft, top, regLeft - laLeft, w2);
      }
    }

    // 4. 轨道双线（整物理像素实心矩形：粗主轨 w4，细对向轨 w2）
    const rightIsMain = !r.doubleTrack || !body.reverse;
    inkLines += rectPath(X(trackRightX) - (rightIsMain ? w4Half : w2Half), top, rightIsMain ? w4 : w2, bot - top);
    if (r.doubleTrack) {
      inkLines += rectPath(X(trackLeftX) - (body.reverse ? w4Half : w2Half), top, body.reverse ? w4 : w2, bot - top);
    }

    // 5. 隧道标志（照 online-EBuLa 样式，严格位于轨道栏 col[4] 内，正线/对向线分别绕主轨绘制）
    if (r.tunnel || r.tunnelStart || r.tunnelEnd) {
      const tcxLogic = (body.reverse && r.doubleTrack) ? trackLeftX : trackRightX;
      const tcx = X(tcxLogic);
      const halfW = pxStep(Math.max(pxN(3, 2) + Math.ceil(pxN(4, 2) / 2) + 2, Math.round(9.5 * ts)));
      const tx0 = Math.max(trackColX0, tcx - halfW);
      const tx1 = Math.min(trackColX1, tcx + halfW);
      const py0 = Y(rowBottomLogic(k + 1) + 5);
      const py1 = Y(rowBottomLogic(k) - 5);

      if (r.tunnelStart) {
        inkLines += tunnelPortalPath(tx0, tx1, py0, py1, w3, true);
      }
      if (r.tunnelEnd) {
        inkLines += tunnelPortalPath(tx0, tx1, py0, py1, w3, false);
      }
      if (r.tunnel && !r.tunnelStart && !r.tunnelEnd) {
        const rowTopL = rowBottomLogic(k + 1);
        const d1Top = Y(rowTopL + 3), d1Bot = Y(rowTopL + 13);
        const d2Top = Y(rowTopL + 18), d2Bot = Y(rowTopL + 28);
        inkLines += rectPath(tx0, d1Top, w3, d1Bot - d1Top);
        inkLines += rectPath(tx0, d2Top, w3, d2Bot - d2Top);
        inkLines += rectPath(tx1 - w3, d1Top, w3, d1Bot - d1Top);
        inkLines += rectPath(tx1 - w3, d2Top, w3, d2Bot - d2Top);
      }
    }
  });
  flushSpeedSeg();

  // 6. 全表主竖线（从实际最顶行到表底）
  const tableTop = rowBottomSnap(body.rows.length);
  const tableBot = rowBottomSnap(0);
  const tableH = tableBot - tableTop;
  if (tableH > 0) {
    inkLines += rectPath(borderX0, tableTop, w2, tableH);
    inkLines += rectPath(arrX0, tableTop, w4, tableH);
    inkLines += rectPath(depX0, tableTop, w4, tableH);
  }

  // 分层输出：La 铺色 → 网格/轨道/隧道 → La 实色线 → 常规限速粗竖柱
  if (laHatchArea) svg('path', { d: laHatchArea, class: 'fill-la-hatch' }, chart);
  if (laKnownArea) svg('path', { d: laKnownArea, class: 'fill-la-known' }, chart);
  if (inkLines) svg('path', { d: inkLines, class: 'fill-ink' }, chart);
  if (laSolid) svg('path', { d: laSolid, class: 'fill-la' }, chart);
  if (inkBars) svg('path', { d: inkBars, class: 'fill-ink' }, chart);

  return { rowH, rowBottom: rowBottomLogic, speedRight: speedRightLogic };
}

function drawTable(page, body, fits, metrics, useBuiltinCjk) {
  const { rowH, rowBottom, speedRight } = createChart(page, body, metrics);
  const rows = element('div');
  rows.style.paddingTop = `${rowBottom(body.rows.length)}px`;
  const base = 22; // 30px 行高内统一精确基线

  body.rows.toReversed().forEach((row, reverseIndex) => {
    const k = body.rows.length - 1 - reverseIndex;
    const line = element('div', 'timetable-row');
    line.style.height = `${rowH}px`;
    const [graph, speed, km, left, , right, place, gradient, arr, dep] = columns.map(w =>
      svg('svg', { width: w, height: rowH, viewBox: `0 0 ${w} ${rowH}`, 'aria-hidden': 'true' }, line));

    // 限速数字：右对齐在列内 x=39（全局 x=143，距 2px 竖线 12px，避让 ◆）
    if (row.speedChange || k === 0) {
      const speedRightX = 39;
      const bg = !row.speedChange ? svg('rect', { x: 0, y: 4, width: 0, height: 22, class: 'repeat-bg' }, speed) : null;
      const text = label(speed, row.speed, speedRightX, base, 19, { bold: true, end: true });
      if (bg) {
        fits.push(() => {
          const tw = Math.ceil(text.getComputedTextLength());
          const pad = 3.5;
          const bx = Math.max(2, speedRightX - tw - pad);
          const bw = Math.min(speedRightX + pad - bx, columns[1] - 10 - bx);
          bg.setAttribute('x', bx.toFixed(1));
          bg.setAttribute('width', Math.max(0, bw).toFixed(1));
        });
      }
    }

    // La 起点文字标注
    const la = row.la.find(zone => zone.start && speedRight(zone.speed) < speedRight(row.speed));
    if (la) {
      const laLeft = Math.max(2, speedRight(la.speed) - speedBarWidth);
      const rightEdge = laLeft - 3.5;
      const room = rightEdge - 4.5;
      if (room >= 14) {
        const size = 13.5;
        const text = label(graph, `La ${la.speed}`, rightEdge, base, size, { bold: true, end: true, cls: 'la-label' });
        fits.push(() => fitText(text, room, size, 10));
      }
    }

    // 公里数：同基线小字小数位，右对齐列内 x=72（全局 228）
    splitLabel(km, row.km, ',', 72, base, 19, false, 13.5, 0, -0.5);

    // 线路符号（独立左右符号列居中绘制，与轨道栏隧道彻底分离）
    if (row.sign) {
      const useLeft = body.reverse && row.doubleTrack;
      const colIdx = useLeft ? 3 : 5;
      drawSign(useLeft ? left : right, row.sign, columns[colIdx], rowH, colLeft[colIdx], rowBottom(k + 1), metrics, fits);
    }

    // 地点、信号机与缩写（统一字号、仅车站加粗）
    placeLabel(place, row, base, columns[6], fits, useBuiltinCjk);

    // 坡度：右对齐列内 x=27（全局 607，距 4px 竖线留 5px）
    if (row.gradient != null) {
      label(gradient, row.gradient, 27, base, 14.5, { end: true });
    }

    // 到/发时刻与半分钟上标（统一 19px，停站加粗、通过常规）
    splitLabel(arr, row.arr, '.', 89, base, 19, true, 12.5, 5, 1);
    splitLabel(dep, row.dep, '.', 78, base, 19, Boolean(row.arr), 12.5, 5, 1);

    const hit = element('button', 'row-hit');
    hit.tabIndex = -1;
    hit.setAttribute('aria-label', `${row.km} ${row.place}`);
    Object.assign(hit.dataset, { action: 'row', number: row.index, book: body.book });
    line.append(hit);
    rows.append(line);
  });

  page.append(rows);
  if (body.scrolled) page.append(element('span', 'page-hint', '◀▶ 10 s'));
  const overlay = svg('svg', { class: 'chart chart-overlay', viewBox: `0 0 ${width} ${height}`, 'aria-hidden': 'true' }, page);
  return svg('path', { class: 'marker' }, overlay);
}

function popup(page, title, cls) {
  page.append(element('div', 'popup-title', title));
  const body = element('div', `popup-body ${cls || ''}`);
  page.append(body);
  return body;
}

function drawPopup(page, data) {
  if (data.kind === 'idle') {
    const idle = element('div', 'idle');
    idle.append(...data.lines.map(line => element('div', '', line)));
    page.append(idle);
  } else if (data.kind === 'list') {
    const body = popup(page, data.title);
    if (!data.total) body.append(element('div', 'empty-list', data.empty));
    const rows = element('div', 'list-rows');
    rows.style.gridTemplateRows = `repeat(${data.limit}, 1fr)`;
    data.items.forEach((item, i) => {
      const button = element('button', `list-row${data.offset + i === data.selected ? ' selected' : ''}`);
      button.tabIndex = -1;
      Object.assign(button.dataset, { action: 'list', text: item.id, page: data.page });
      button.append(element('span', '', item.text), element('span', '', item.sub));
      rows.append(button);
    });
    body.append(rows);
    if (data.total > data.limit) {
      const thumb = element('div', 'list-thumb');
      thumb.style.top = `${100 * data.offset / data.total}%`;
      thumb.style.height = `${100 * data.limit / data.total}%`;
      body.append(thumb);
    }
  } else if (data.kind === 'info') {
    const body = popup(page, data.title, 'info');
    const fields = element('div', 'fields');
    const stops = element('div', 'stops');
    for (const field of data.fields) {
      const row = element('div', 'field');
      row.append(element('span', '', field.label), element('span', '', field.value));
      fields.append(row);
    }
    const limit = data.stops.length > 17 ? 16 : 17;
    if (data.stops.length > limit) stops.classList.add('has-more');
    for (const stop of data.stops.slice(0, limit)) {
      const line = element('div', stop.pass ? 'stop pass' : 'stop');
      line.append(element('span', '', stop.station), element('span', '', stop.pass ? '' : stop.arr), element('span', '', stop.dep));
      stops.append(line);
    }
    if (data.stops.length > limit) stops.append(element('div', 'more-stops', `… +${data.stops.length - limit}`));
    body.append(fields, stops);
  } else if (data.kind === 'clock') {
    const body = popup(page, data.title);
    const text = element('div', 'clock-lines');
    text.append(element('div', 'clock-mode', data.mode), ...data.help.map(line => element('div', '', line)));
    // 时:分:秒 三段可点：点中的那段加灰框，滚轮/▲▼ 加减
    const digits = element('div', 'clock-digits');
    data.time.split(':').forEach((part, i) => {
      if (i) digits.append(element('span', 'colon', ':'));
      const f = element('span', `f${data.field === i ? ' sel' : ''}`, part);
      f.dataset.zeit = i;
      digits.append(f);
    });
    body.append(digits, text);
  }
}

function buttons(parent, labels, action, disabled = false) {
  const keys = labels.map((text, number) => {
    const button = element('button', '', text);
    Object.assign(button.dataset, { action, number });
    button.disabled = disabled && !text;
    return button;
  });
  parent.append(...keys);
  return keys;
}

const root = document.documentElement;
const setText = (node, text = '') => { if (node.textContent !== text) node.textContent = text; };
const fontToken = name => `"${String(name || '').replace(/["\\\r\n]/g, '')}"`;
const isSourceHan = name => !name || /^Source Han Sans/i.test(String(name).trim());

function fitBoxText(node, value, baseSize, minSize, force) {
  if (!force && node.textContent === value) return;
  node.textContent = value;
  node.style.fontSize = '';
  if (value && node.scrollWidth > node.clientWidth && node.clientWidth > 0) {
    node.style.fontSize = `${Math.max(minSize, Math.floor(baseSize * node.clientWidth / node.scrollWidth * 2) / 2)}px`;
  }
}

// 预告行三格总宽自适应：当三格字都较长时按需轻度缩字，防止车次/停站名被省略号截断
function fitPreviewRow() {
  const preview = $('preview');
  const cells = ['slowdown', 'la-preview', 'halt'].map($);
  preview.style.fontSize = '';
  for (const cell of cells) cell.style.fontSize = '';
  let size = 15.5;
  while (size > 12 && (preview.scrollWidth > preview.clientWidth || cells.some(c => !c.hidden && c.scrollWidth > c.clientWidth))) {
    size -= 0.5;
    preview.style.fontSize = `${size}px`;
  }
}

export function createPanel(send) {
  const panel = $('panel'), page = $('page'), search = $('search-input');
  const top = buttons($('top-keys'), Array(9).fill(''), 'top', true);
  const soft = buttons($('soft-keys'), Array(10).fill(''), 'soft', true);
  const right = buttons($('right-keys'), ['C', '◀', '▶', '▲', '▼', 'E'], 'right');
  right.slice(1, 5).forEach(key => key.classList.add('arrow'));
  buttons($('bottom-keys'), ['1', '2', '3', '4', '5', '6', '7', '8', '9', '0'], 'soft');

  let bodyKey, fontKey, previewKey, marker, composing = false;
  let lastFrame = null;
  let useBuiltinCjk = true;
  let metrics = { scale: 1, dpr: 1, totalScale: 1, dispLeftPx: 40, dispTopPx: 144, key: '' };

  function updateLayout() {
    const dpr = window.devicePixelRatio || 1;
    // 外框尺寸和屏幕位置随样式变（经典 936×752、屏幕在 40,76；窄边框/现代见 panel.css 的 --panel-*）
    const css = getComputedStyle(root);
    const num = (name, fallback) => parseFloat(css.getPropertyValue(name)) || fallback;
    const PW = num('--panel-w', 936), PH = num('--panel-h', 752), SX = num('--screen-x', 40), SY = num('--screen-y', 76);
    const scale = Math.max(0.2, Math.min(innerWidth / PW, innerHeight / PH));
    const totalScale = scale * dpr;

    // 1. #panel 居中原点吸附到精确整数物理像素；#screen 与五区保持干净的 CSS 整数布局（#display = 屏幕左上 + 表头 38 + 预告 30）
    const oxPx = Math.round((innerWidth * dpr - PW * totalScale) / 2);
    const oyPx = Math.round((innerHeight * dpr - PH * totalScale) / 2);
    panel.style.transform = `translate(${oxPx / dpr}px, ${oyPx / dpr}px) scale(${scale})`;

    // 2. HTML 边框粗细（1/2/3/4px）转为当前缩放下的精确整数物理像素厚度
    const lineCss = n => `${Math.max(1, Math.round(n * totalScale)) / totalScale}px`;
    root.style.setProperty('--line-1', lineCss(1));
    root.style.setProperty('--line-2', lineCss(2));
    root.style.setProperty('--line-3', lineCss(3));
    root.style.setProperty('--line-4', lineCss(4));

    const dispLeftPx = oxPx + SX * totalScale;
    const dispTopPx = oyPx + (SY + 68) * totalScale;
    const key = `${innerWidth}x${innerHeight}@${dpr}|${PW}x${PH}`;
    const changed = key !== metrics.key;
    metrics = { scale, dpr, totalScale, dispLeftPx, dispTopPx, key };
    if (changed && lastFrame) {
      bodyKey = null; // 窗口缩放或 DPI 变化时重绘物理像素对齐图表
      renderFrame(lastFrame);
    }
  }

  let dprMedia = null;
  function watchDpr() {
    dprMedia?.removeEventListener('change', onDprChange);
    dprMedia = matchMedia(`(resolution: ${window.devicePixelRatio || 1}dppx)`);
    dprMedia.addEventListener('change', onDprChange);
  }
  function onDprChange() {
    watchDpr();
    updateLayout();
  }
  addEventListener('resize', updateLayout);
  watchDpr();
  updateLayout();

  // ◀▶▲▼ 按下就动一次，按住 0.35 s 后连续动，越按越快；松开/移出即停
  let repeatTimer = 0;
  const stopRepeat = () => { clearTimeout(repeatTimer); repeatTimer = 0; };
  panel.addEventListener('pointerdown', event => {
    const button = event.target.closest('button.arrow[data-action]');
    if (!button || button.disabled || event.button !== 0) return;
    event.preventDefault();
    stopRepeat();
    const fire = () => send({ action: button.dataset.action, number: Number(button.dataset.number) });
    fire();
    let count = 0;
    const tick = () => { fire(); count++; repeatTimer = setTimeout(tick, count < 8 ? 90 : count < 30 ? 50 : 30); };
    repeatTimer = setTimeout(tick, 350);
    button.setPointerCapture?.(event.pointerId);
  });
  for (const type of ['pointerup', 'pointercancel', 'lostpointercapture', 'blur']) panel.addEventListener(type, stopRepeat);
  window.addEventListener('blur', stopRepeat);

  panel.addEventListener('click', event => {
    // 时钟页：点时/分/秒选中那一段，点屏幕里别处取消
    if (lastFrame?.body?.kind === 'clock' && event.target.closest('#display')) {
      const f = event.target.closest('[data-zeit]');
      send({ action: 'zeit', number: f ? Number(f.dataset.zeit) : -1 });
      return;
    }
    const button = event.target.closest('button[data-action]');
    if (!button) return;
    // 鼠标点的方向键已在 pointerdown 处理；detail=0 是键盘/无障碍触发的 click，照常发
    if (button.classList.contains('arrow') && event.detail !== 0) return;
    const { action, number, text, page, book } = button.dataset;
    send({ action, number: Number(number || 0), text, page, book: Number(book || 0) });
    if (!search.hidden) search.focus({ preventScroll: true });
  });
  // 滚轮一格 = 按一次 ▲/▼；触控板/高精度滚轮的小碎步先攒够半格再走一步，一个事件最多走一步
  let wheelAcc = 0, wheelAt = 0;
  panel.addEventListener('wheel', event => {
    event.preventDefault();
    const d = event.deltaY * (event.deltaMode === 1 ? 40 : event.deltaMode === 2 ? 400 : 1);
    if (d === 0) return;
    const now = performance.now();
    if (now - wheelAt > 300 || Math.sign(d) !== Math.sign(wheelAcc)) wheelAcc = 0;
    wheelAt = now;
    wheelAcc += d;
    if (Math.abs(wheelAcc) < 50) return;
    send({ action: 'wheel', number: -Math.sign(wheelAcc) });
    wheelAcc = 0;
  }, { passive: false });
  document.addEventListener('keydown', event => {
    if (event.isComposing || composing || event.ctrlKey || event.altKey || event.metaKey) return;
    const key = event.key.length === 1 ? event.key.toLowerCase() : event.key;
    const navigation = ['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'PageUp', 'PageDown', 'Enter', 'Escape', 'Backspace', 'F11', 'F5'];
    if (!navigation.includes(key) && (!search.hidden || !/^[0-9sec]$/.test(key))) return;
    event.preventDefault();
    send({ action: 'key', text: key });
  });
  function commitSearch() {
    if (search.value) send({ action: 'search', text: search.value.slice(0, 256) });
    search.value = '';
  }
  search.addEventListener('compositionstart', () => { composing = true; });
  search.addEventListener('compositionend', () => { composing = false; commitSearch(); });
  search.addEventListener('input', event => { if (!event.isComposing && !composing) commitSearch(); });

  function renderFrame(frame) {
    lastFrame = frame;
    root.lang = frame.lang;
    root.classList.toggle('night', frame.night);
    root.classList.toggle('dark', frame.dark);
    const slim = frame.style === 'slim', modern = frame.style === 'modern';
    if (slim !== root.classList.contains('theme-slim') || modern !== root.classList.contains('theme-modern')) {
      root.classList.toggle('theme-slim', slim);
      root.classList.toggle('theme-modern', modern);
      // 现代数字：屏幕里不要软键栏，软键挪到外框顶排左边（随页面变：车次/时钟/设置…、选车次时 1–0、时钟页 时±分±）
      const softBar = $('soft-keys');
      if (modern) panel.insertBefore(softBar, $('top-keys'));
      else $('screen').append(softBar);
      bodyKey = null;
      updateLayout();   // 外框尺寸变了：重新算缩放和像素对齐
    }
    const fonts = JSON.stringify([frame.fontName, frame.cjkFontName]);
    const fontsChanged = fonts !== fontKey;
    if (fontsChanged) {
      root.style.setProperty('--latin', `${fontToken(frame.fontName)}, "Cascadia Mono", Consolas, Arial`);
      useBuiltinCjk = isSourceHan(frame.cjkFontName);
      if (useBuiltinCjk) {
        // 思源黑体走 @font-face "Ebula CJK"（Regular 400 + Bold 700 + 92% 字高匹配 Cascadia Mono）
        root.style.setProperty('--cjk', '"Ebula CJK", "Source Han Sans CN", "Source Han Sans SC", "HarmonyOS Sans SC", "Microsoft YaHei UI"');
      } else {
        root.style.setProperty('--cjk', `${fontToken(frame.cjkFontName)}, "Ebula CJK", "Source Han Sans CN", "Microsoft YaHei UI"`);
      }
      fontKey = fonts;
    }

    // 顶排硬键：3 字符或 2 字中文使用 compact 字号，留白均匀不挤圆角
    top.forEach((key, i) => {
      const text = frame.top[i] ?? '';
      setText(key, text);
      key.disabled = !text;
      const hasCjk = /[\u2E80-\u9FFF]/.test(text);
      key.classList.toggle('compact', i < 6 && (text.length >= 3 || (hasCjk && text.length >= 2)) || (i === 8 && hasCjk));
    });
    soft.forEach((key, i) => {
      const text = frame.soft[i] ?? '';
      setText(key, text);
      key.disabled = !text;
    });
    top[0].classList.toggle('lit', frame.topMostOn);
    top[5].classList.toggle('lit', Boolean(frame.recal));   // 「校准」：重新校准进行中亮着
    right[0].disabled = !frame.cEnabled;

    const header = $('header').children;
    frame.header.forEach((value, i) => fitBoxText(header[i], value, 20, 13.5, fontsChanged));
    header[3].classList.toggle('paused', frame.paused);

    const pKey = JSON.stringify(frame.preview);
    if (pKey !== previewKey || fontsChanged) {
      previewKey = pKey;
      for (const id of ['slowdown', 'halt']) {
        const node = $(id), value = frame.preview[id];
        setText(node, value);
        node.hidden = !value;
      }
      const la = $('la-preview');
      setText(la, frame.preview.la);
      la.classList.toggle('active', Boolean(frame.preview.la));
      fitPreviewRow();
    }

    frame.status.forEach((value, i) => setText($('status-items').children[i], value));
    setText($('badge'), frame.badge);
    $('badge').classList.toggle('warning', frame.warning);
    setText($('toast'), frame.toast ?? '');
    $('toast').hidden = !frame.toast;

    const { marker: position, ...body } = frame.body;
    const key = `${metrics.key}|${JSON.stringify(body)}`;
    if (key !== bodyKey || fontsChanged) {
      bodyKey = key;
      page.replaceChildren();
      const fits = [];
      marker = body.kind === 'table' ? drawTable(page, body, fits, metrics, useBuiltinCjk) : null;
      if (!marker) drawPopup(page, body);
      for (const fit of fits) fit();
    }
    if (marker) {
      const index = body.rows.findIndex(r => r.index === position);
      const rowH = height / body.lines;
      const y = height - (index + 1) * rowH + 16;
      marker.setAttribute('d', index < 0 ? '' : `M${border},${y - 8.5}l8.5,8.5 -8.5,8.5 -8.5,-8.5Z`);
    }
    // 需要输数字的页面（选线路 / 选车次）：现代数字样式在屏幕下方弹出数字键条，其它页面没有数字键
    root.classList.toggle('numpad', body.kind === 'list' && (body.page === 'Dlc' || body.page === 'Svc'));
    const showSearch = Boolean(body.search);
    if (showSearch !== !search.hidden) {
      search.hidden = !showSearch;
      search.value = '';
      if (showSearch) search.focus({ preventScroll: true });
    }
  }

  return { render: renderFrame };
}
