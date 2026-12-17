// GeekFan 看板风格效果稿：全部是写死的假数据，按钮只弹提示，不连接任何服务。
// 地址栏参数：#view=gpu|overview & s=normal|spill & excl=1（独显独占开启）
"use strict";

const $ = (id) => document.getElementById(id);
const fmt = new Intl.NumberFormat("zh-CN");
const GB = (mb) => (mb / 1024).toFixed(1);
const memText = (mb) => (mb >= 1024 ? `${GB(mb)} GB` : `${Math.round(mb)} MB`);
const memShort = (mb) => (mb >= 1024 ? `${GB(mb)}G` : `${Math.round(mb)}M`);

// ---------- 假数据（数值参照 ui/dev/mock.js 与真机读数） ----------
const P = (name, count, ded, sh, util, opts = {}) => ({ name, count, ded, sh, util, protected: false, chromium: false, ...opts });

const SCENARIOS = {
  normal: {
    discrete: { name: "NVIDIA GeForce RTX 4060 Laptop GPU", util: 58, used: 5850, total: 7956, shared: 310 },
    integrated: { name: "Intel(R) UHD Graphics", util: 4, used: 420 },
    temps: { gpu: 66, gpuW: 71 },
    dprogs: [
      P("TrainSimWorld", 1, 3620, 60, 58),
      P("dwm", 1, 1180, 80, 4, { protected: true }),
      P("steamwebhelper", 7, 240, 9, 0, { chromium: true }),
      P("ChatGPT", 13, 182, 8, 0, { chromium: true }),
      P("1Password", 6, 176, 7, 0, { chromium: true }),
      P("Weixin", 2, 160, 13, 0),
      P("NVIDIA Overlay", 5, 140, 12, 0, { chromium: true }),
      P("msedgewebview2", 4, 120, 9, 0, { protected: true }),
    ],
  },
  spill: {
    discrete: { name: "NVIDIA GeForce RTX 4060 Laptop GPU", util: 97, used: 7790, total: 7956, shared: 1060 },
    integrated: { name: "Intel(R) UHD Graphics", util: 5, used: 430 },
    temps: { gpu: 79, gpuW: 108 },
    dprogs: [
      P("TrainSimWorld", 1, 5160, 640, 97),
      P("dwm", 1, 1190, 90, 5, { protected: true }),
      P("Photoshop", 1, 540, 260, 12),
      P("steamwebhelper", 7, 230, 40, 0, { chromium: true }),
      P("ChatGPT", 13, 170, 30, 0, { chromium: true }),
      P("1Password", 6, 170, 12, 0, { chromium: true }),
      P("Weixin", 2, 150, 25, 0),
      P("NVIDIA Overlay", 5, 130, 18, 0, { chromium: true }),
      P("msedgewebview2", 4, 110, 15, 0, { protected: true }),
    ],
  },
};
const IPROGS = [
  P("Teams", 2, 0, 210, 6, { chromium: true }),
  P("Code", 4, 0, 96, 2, { chromium: true }),
  P("explorer", 1, 0, 64, 1, { protected: true }),
  P("msedge", 3, 0, 52, 2, { chromium: true }),
  P("CrossDeviceResume", 1, 0, 16, 0),
];

// ---------- 状态 ----------
const params = new URLSearchParams(location.hash.slice(1));
const state = {
  view: params.get("view") === "overview" ? "overview" : params.get("view") === "gpu" ? "gpu" : "gpu",
  scenario: params.get("s") === "spill" ? "spill" : "normal",
  exclusive: params.get("excl") === "1",
};
const syncHash = () => history.replaceState(null, "", `#view=${state.view}&s=${state.scenario}${state.exclusive ? "&excl=1" : ""}`);

// 可复现的伪随机，保证截图稳定
function rng(seed) {
  let s = seed;
  return () => ((s = (s * 16807) % 2147483647) - 1) / 2147483646;
}
function walk(seed, n, start, min, max, step, pull = 0.05, target = start) {
  const r = rng(seed);
  const out = [];
  let v = start;
  for (let i = 0; i < n; i++) {
    v += (r() - 0.5) * step + (target - v) * pull;
    v = Math.max(min, Math.min(max, v));
    out.push(v);
  }
  return out;
}

// 把序列最后几点平滑地收到当前值，避免末端突跳
function endAt(arr, v, k = 12) {
  const n = arr.length;
  for (let i = Math.max(0, n - k); i < n; i++) {
    const t = (i - (n - k) + 1) / k;
    arr[i] = arr[i] * (1 - t) + v * t;
  }
}
let toastTimer;
function toast(text) {
  const el = $("toast");
  el.textContent = text;
  el.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => (el.hidden = true), 2600);
}

function seg(el, attr, current) {
  el.querySelectorAll("button").forEach((b) => b.classList.toggle("on", b.dataset[attr] === current));
}

// ---------- 小图：sparkline 与折线图（SVG） ----------
function spark(data, color, min, max) {
  const w = 100, h = 30;
  const lo = min ?? Math.min(...data), hi = max ?? Math.max(...data);
  const pts = data.map((v, i) => `${(i / (data.length - 1)) * w},${h - ((v - lo) / (hi - lo || 1)) * (h - 2) - 1}`);
  return `<svg class="q-spark" viewBox="0 0 ${w} ${h}" preserveAspectRatio="none" aria-hidden="true">
    <polygon points="0,${h} ${pts.join(" ")} ${w},${h}" fill="${color}" opacity=".12"/>
    <polyline points="${pts.join(" ")}" fill="none" stroke="${color}" stroke-width="1.4" vector-effect="non-scaling-stroke"/></svg>`;
}

function lineChart(el, { series, min, max, step, format = (v) => v, hlines = [] }) {
  const W = el.clientWidth || 600, H = el.clientHeight || 150;
  const pad = { l: 38, r: 6, t: 6, b: 18 };
  const pw = W - pad.l - pad.r, ph = H - pad.t - pad.b;
  const x = (i, n) => pad.l + (i / (n - 1)) * pw;
  const y = (v) => pad.t + (1 - (v - min) / (max - min)) * ph;
  let s = "";
  for (let v = min; v <= max + 1e-9; v += step) {
    s += `<line x1="${pad.l}" x2="${W - pad.r}" y1="${y(v)}" y2="${y(v)}" stroke="#1c2430"/>`;
    s += `<text x="${pad.l - 6}" y="${y(v) + 3}" text-anchor="end">${format(v)}</text>`;
  }
  ["5 分钟", "4", "3", "2", "1", "现在"].forEach((t, i) => {
    s += `<text x="${pad.l + (i / 5) * pw}" y="${H - 4}" text-anchor="${i === 0 ? "start" : i === 5 ? "end" : "middle"}">${t}</text>`;
  });
  for (const h of hlines) {
    s += `<line x1="${pad.l}" x2="${W - pad.r}" y1="${y(h.v)}" y2="${y(h.v)}" stroke="${h.color}" stroke-dasharray="4 3" opacity=".8"/>`;
    if (h.label) s += `<text x="${W - pad.r - 2}" y="${y(h.v) - 4}" text-anchor="end" fill="${h.color}">${h.label}</text>`;
  }
  for (const se of series) {
    const n = se.data.length;
    const pts = se.data.map((v, i) => `${x(i, n).toFixed(1)},${y(Math.max(min, Math.min(max, v))).toFixed(1)}`).join(" ");
    if (se.area) s += `<polygon points="${pad.l},${y(min)} ${pts} ${W - pad.r},${y(min)}" fill="${se.color}" opacity=".14"/>`;
    s += `<polyline points="${pts}" fill="none" stroke="${se.color}" stroke-width="1.6" ${se.dash ? 'stroke-dasharray="5 4"' : ""}/>`;
    if (!se.dash) {
      const last = se.data[n - 1];
      s += `<circle cx="${x(n - 1, n)}" cy="${y(last)}" r="3" fill="${se.color}"/>`;
    }
  }
  el.innerHTML = `<svg viewBox="0 0 ${W} ${H}" font-family="Cascadia Mono, Consolas, Microsoft YaHei UI, monospace" font-size="10" fill="#4f5b6b">${s}</svg>`;
}

function quote({ label, value, unit, sub, tone, chg, chgDir, sparkData, sparkColor, sparkMin, sparkMax }) {
  return `<div class="quote" data-tone="${tone}">
    <div class="q-label"><span>${label}</span>${chg ? `<span class="q-chg ${chgDir ?? ""}">${chg}</span>` : ""}</div>
    <div class="q-value">${value}<span class="u">${unit}</span></div>
    <div class="q-sub">${sub}</div>
    ${sparkData ? spark(sparkData, sparkColor, sparkMin, sparkMax) : ""}
  </div>`;
}

// ---------- 顶栏行情条 ----------
function renderTicker() {
  const sc = SCENARIOS[state.scenario];
  const d = sc.discrete;
  const pct = Math.round((d.used / d.total) * 100);
  const spill = isSpilling(d);
  $("ticker").innerHTML = [
    `CPU <b class="t-warn">78°C</b> <span class="t-bad">▲3</span>`,
    `GPU <b class="${sc.temps.gpu >= 80 ? "t-bad" : sc.temps.gpu >= 70 ? "t-warn" : "t-ok"}">${sc.temps.gpu}°C</b>`,
    `风扇 <b>3,400</b>`,
    `显存 <b class="${spill ? "t-bad" : pct >= 90 ? "t-warn" : "t-ok"}">${pct}%</b>${spill ? ` <b class="t-bad">溢出 ${GB(d.shared)}G</b>` : ""}`,
  ].map((html, i) => `<span class="tk tk-${["cpu", "gpu", "fan", "mem"][i]}">${html}</span>`).join("");
}

// 与 GpuMonitor.IsSpilling 一致：专用 ≥ 90% 且共享 ≥ 512 MB
const isSpilling = (d) => d.total > 0 && d.used >= d.total * 0.9 && d.shared >= 512;

// ---------- 概览 ----------
function renderOverview() {
  const sc = SCENARIOS[state.scenario];
  const cpu = walk(11, 60, 70, 55, 92, 5, 0.06, 78);
  const gpu = walk(23, 60, 62, 45, 85, 3, 0.08, sc.temps.gpu);
  const fan = walk(31, 60, 3000, 1500, 5300, 160, 0.08, 3400);
  const pow = walk(47, 60, 80, 40, 140, 9, 0.1, 88);
  endAt(cpu, 78); endAt(gpu, sc.temps.gpu); endAt(fan, 3400); endAt(pow, 88);
  $("ov-quotes").innerHTML = [
    quote({ label: "CPU 温度", value: "78", unit: "°C", sub: "封装 · 42 W", tone: "warn", chg: "▲ 3.0 /1分", chgDir: "up", sparkData: cpu, sparkColor: "#eab308" }),
    quote({ label: "GPU 温度", value: String(sc.temps.gpu), unit: "°C", sub: `RTX 4060 · ${sc.temps.gpuW} W`, tone: sc.temps.gpu >= 80 ? "bad" : sc.temps.gpu >= 70 ? "warn" : "ok", chg: "▼ 1.0 /1分", chgDir: "down", sparkData: gpu, sparkColor: sc.temps.gpu >= 70 ? "#eab308" : "#22c55e" }),
    quote({ label: "风扇", value: "3,400", unit: "RPM", sub: "目标 3,500 · 两个风扇同步", tone: "info", chg: "▲ 200", chgDir: "", sparkData: fan, sparkColor: "#3b82f6" }),
    quote({ label: "持续功耗", value: "88", unit: "W", sub: "CPU + GPU · 重负载线 95 W", tone: "ok", chg: "", sparkData: pow, sparkColor: "#22c55e" }),
  ].join("");

  const cpu5 = walk(101, 150, 64, 45, 94, 4, 0.04, 74);
  const gpu5 = walk(103, 150, 58, 40, 86, 2.5, 0.05, sc.temps.gpu - 2);
  endAt(cpu5, 78); endAt(gpu5, sc.temps.gpu);
  lineChart($("chart-temp"), {
    min: 30, max: 100, step: 10, format: (v) => `${v}°`,
    hlines: [{ v: 95, color: "#ef4444", label: "CPU 紧急 95°" }, { v: 87, color: "#ef4444", label: "GPU 紧急 87°" }],
    series: [{ data: cpu5, color: "#3b82f6", area: true }, { data: gpu5, color: "#a78bfa", dash: true }],
  });
  const target = cpu5.map((c) => Math.round(Math.min(5300, Math.max(1500, (c - 40) * 95)) / 100) * 100);
  const actual = target.map((t, i) => (i === 0 ? t : t * 0.6 + target[Math.max(0, i - 3)] * 0.4 - 40));
  lineChart($("chart-fan"), {
    min: 1000, max: 6000, step: 1000, format: (v) => `${v / 1000}k`,
    series: [{ data: actual, color: "#22c55e", area: true }, { data: target, color: "#8b98a9", dash: true }],
  });

  // 显卡速览
  const d = sc.discrete;
  const spill = isSpilling(d);
  const pct = d.used / d.total;
  const top = [...sc.dprogs].sort((a, b) => b.ded + b.sh - (a.ded + a.sh)).slice(0, 3);
  $("ov-gpu").innerHTML = `
    <div class="mini-row"><span>独显显存</span><b class="${spill ? "t-bad" : pct >= 0.9 ? "t-warn" : "t-ok"}">${GB(d.used)} / ${GB(d.total)} GB${spill ? ` · 超出 ${GB(d.shared)} GB` : ""}</b></div>
    <div class="bar" style="height:12px;margin:4px 0 8px">
      <div class="fill" style="width:${(d.used / (d.total * 1.2)) * 100}%;background:${spill ? "#c2410c" : pct >= 0.9 ? "#a16207" : "#15803d"}"></div>
      <div class="shared ${spill ? "over" : ""}" style="left:${(1 / 1.2) * 100}%;width:${Math.min(16.6, (d.shared / (d.total * 1.2)) * 100)}%"></div>
    </div>
    ${top.map((p) => `<div class="mini-row"><span>${p.name}</span><b>${memText(p.ded + p.sh)} · ${Math.round(p.util)}%</b></div>`).join("")}
    <div class="mini-row"><span>独显占用</span><b>${d.util}%</b></div>`;
}

// ---------- 显卡：行情块 ----------
function renderGpuQuotes() {
  const sc = SCENARIOS[state.scenario];
  const d = sc.discrete, i = sc.integrated;
  const spill = isSpilling(d);
  const pct = d.used / d.total;
  const util = walk(201, 60, 40, 0, 100, 14, 0.1, d.util); endAt(util, d.util);
  const mem = walk(203, 60, d.used - 900, 3000, d.total, 180, 0.12, d.used); endAt(mem, d.used);
  const iutil = walk(207, 60, 3, 0, 20, 2, 0.2, i.util);
  const imem = walk(209, 60, 400, 300, 500, 20, 0.2, i.used);
  $("gpu-quotes").innerHTML = [
    quote({ label: "独显占用", value: String(d.util), unit: "%", sub: `${sc.temps.gpu}°C · ${sc.temps.gpuW} W`, tone: d.util >= 90 ? "warn" : "info", sparkData: util, sparkColor: "#3b82f6", sparkMin: 0, sparkMax: 100 }),
    quote({ label: "独显显存", value: GB(d.used), unit: `/ ${GB(d.total)} GB`, sub: spill ? `溢出到内存 ${GB(d.shared)} GB` : `剩余 ${GB(d.total - d.used)} GB`, tone: spill ? "bad" : pct >= 0.9 ? "warn" : "ok", chg: `${Math.round(pct * 100)}%`, chgDir: spill ? "up" : "", sparkData: mem, sparkColor: spill ? "#ef4444" : "#22c55e", sparkMin: 0, sparkMax: d.total }),
    quote({ label: "核显占用", value: String(i.util), unit: "%", sub: i.name, tone: "info", sparkData: iutil, sparkColor: "#22d3ee", sparkMin: 0, sparkMax: 100 }),
    quote({ label: "核显内存", value: GB(i.used), unit: "GB", sub: "使用系统内存", tone: "info", sparkData: imem, sparkColor: "#22d3ee" }),
  ].join("");
}

// ---------- 显卡：显存溢出面板 ----------
function renderVram() {
  const sc = SCENARIOS[state.scenario];
  const d = sc.discrete;
  const spill = isSpilling(d);
  const pct = d.used / d.total;
  const tone = spill ? "bad" : pct >= 0.9 ? "warn" : "ok";
  const scale = Math.max(d.total * 1.22, d.total + d.shared * 1.15);
  const X = (mb) => (mb / scale) * 100;
  const fillColor = spill ? "linear-gradient(90deg,#15803d,#a16207 70%,#c2410c)" : pct >= 0.9 ? "linear-gradient(90deg,#15803d,#a16207)" : "linear-gradient(90deg,#14532d,#15803d)";
  const top = [...sc.dprogs].sort((a, b) => b.ded + b.sh - (a.ded + a.sh))[0];
  const sharedHog = [...sc.dprogs].sort((a, b) => b.sh - a.sh)[0];

  let ticks = "";
  for (let g = 0; g * 1024 <= scale; g++) ticks += `<span style="left:${X(g * 1024)}%">${g}G</span>`;

  $("vram").className = `panel vram${spill ? " spill" : ""}`;
  $("vram").innerHTML = `
    <div class="panel-head"><h3>独显显存 · ${d.name}</h3><span class="sp"></span><span class="muted-s">每秒刷新 · 溢出判定：专用 ≥ 90% 且共享 ≥ 512 MB</span></div>
    <div class="vram-top">
      <div class="vram-big">${GB(d.used)}<span class="of">/ ${GB(d.total)} GB 专用</span></div>
      <div class="vram-pct t-${tone}">${Math.round(pct * 100)}%</div>
      <div class="badge b-${tone}">${spill ? "溢出" : pct >= 0.9 ? "接近满" : "正常"}</div>
      ${spill
        ? `<div class="vram-over"><div class="big">超出 ${GB(d.shared)}<small> GB</small></div>
             <div class="why">专用显存满了，Windows 正把 ${GB(d.shared)} GB 放进系统内存 —— 会掉帧、卡顿</div></div>`
        : `<div class="vram-over calm"><div class="big">还剩 ${GB(d.total - d.used)} GB</div>
             <div class="why">共享内存 ${memText(d.shared)} 是正常缓冲，不算溢出</div></div>`}
    </div>
    <div class="bar-wrap">
      <div class="bar">
        <div class="fill" style="width:${X(d.used)}%;background:${fillColor}"><span>已用 ${GB(d.used)} GB</span></div>
        <div class="shared ${spill ? "over" : ""}" style="left:${X(d.total)}%;width:${X(d.shared)}%">${spill ? `<span>+${GB(d.shared)} GB 在内存里</span>` : X(d.shared) > 6 ? `<span>共享 ${memShort(d.shared)}</span>` : ""}</div>
      </div>
      <div class="th90" style="left:${X(d.total * 0.9)}%" title="90%"></div>
      <div class="cap flip" style="left:${X(d.total)}%"><span>专用显存容量 ${GB(d.total)} GB ▾</span></div>
    </div>
    <div class="ticks">${ticks}</div>
    <div class="vram-note">
      <span>占用最多：<b>${top.name} ${memText(top.ded + top.sh)}</b></span>
      <span>放在共享内存最多：<b class="${spill ? "t-bad" : ""}">${sharedHog.name} ${memText(sharedHog.sh)}</b>（占它的 ${Math.round((sharedHog.sh / (sharedHog.ded + sharedHog.sh)) * 100)}%）</span>
      <span style="margin-left:auto">黄色虚线 = 90%</span>
    </div>`;
}

// ---------- 显卡：树状图 ----------
// Squarified treemap（Bruls 等 2000）。为了让小块也放得下名字和「结束」按钮，
// 每块面积至少按总量的 floor 计；真实大小写在块上。
function squarify(items, W, H, floor = 0.035) {
  const raw = items.reduce((s, it) => s + it.value, 0) || 1;
  const vals = items.map((it) => Math.max(it.value, raw * floor));
  const total = vals.reduce((a, b) => a + b, 0);
  const nodes = items.map((it, i) => ({ it, a: (vals[i] / total) * W * H })).sort((a, b) => b.a - a.a);
  const out = [];
  let rect = { x: 0, y: 0, w: W, h: H };
  let row = [];
  const worst = (r, side) => {
    const s = r.reduce((a, n) => a + n.a, 0);
    const mx = Math.max(...r.map((n) => n.a)), mn = Math.min(...r.map((n) => n.a));
    return Math.max((side * side * mx) / (s * s), (s * s) / (side * side * mn));
  };
  const place = (r) => {
    const s = r.reduce((a, n) => a + n.a, 0);
    if (rect.w >= rect.h) {
      const cw = s / rect.h;
      let yy = rect.y;
      for (const n of r) { const hh = n.a / cw; out.push({ ...n, x: rect.x, y: yy, w: cw, h: hh }); yy += hh; }
      rect = { x: rect.x + cw, y: rect.y, w: rect.w - cw, h: rect.h };
    } else {
      const rh = s / rect.w;
      let xx = rect.x;
      for (const n of r) { const ww = n.a / rh; out.push({ ...n, x: xx, y: rect.y, w: ww, h: rh }); xx += ww; }
      rect = { x: rect.x, y: rect.y + rh, w: rect.w, h: rect.h - rh };
    }
  };
  let i = 0;
  while (i < nodes.length) {
    const side = Math.min(rect.w, rect.h);
    if (!row.length || worst([...row, nodes[i]], side) <= worst(row, side)) row.push(nodes[i++]);
    else { place(row); row = []; }
  }
  if (row.length) place(row);
  return out;
}

const mix = (a, b, t) => a.map((v, i) => Math.round(v + (b[i] - v) * t));
const G = [21, 96, 58], Y = [122, 95, 14], R = [143, 31, 36];
function sharedColor(ratio) {
  const t = Math.min(1, ratio / 0.5); // 0 → 绿，25% → 黄，≥50% → 红
  const c = t < 0.5 ? mix(G, Y, t / 0.5) : mix(Y, R, (t - 0.5) / 0.5);
  return `rgb(${c})`;
}
function utilColor(util) {
  return `rgb(${mix([24, 44, 66], [37, 99, 150], Math.min(1, util / 25))})`;
}

function renderMap(el, progs, kind) {
  const W = el.clientWidth, H = el.clientHeight;
  const items = progs.map((p) => ({ p, value: p.ded + p.sh }));
  // 最小块约 140×60 px，保证名字、数字和按钮放得下，也避免最后一排挤成细条
  const rects = squarify(items, W, H, Math.max(0.035, (140 * 60) / (W * H)));
  el.innerHTML = "";
  for (const r of rects) {
    const p = r.it.p;
    const mb = p.ded + p.sh;
    const ratio = kind === "discrete" ? p.sh / mb : 0;
    const tile = document.createElement("div");
    const size = r.w < 80 || r.h < 42 ? "tiny" : r.w < 124 || r.h < 66 ? "small" : r.w > 250 && r.h > 140 ? "big" : "";
    tile.className = `tile ${size}${size === "tiny" && r.h >= 44 ? " tall" : ""}`;
    Object.assign(tile.style, { left: `${r.x}px`, top: `${r.y}px`, width: `${r.w}px`, height: `${r.h}px` });
    tile.style.setProperty("--bg-tile", kind === "discrete" ? sharedColor(ratio) : utilColor(p.util));
    tile.title = `${p.name}\n${memText(mb)}${kind === "discrete" ? `（专用 ${memText(p.ded)}，共享 ${memText(p.sh)}）` : ""}\n占用 ${p.util}% · ${p.count} 个进程${p.protected ? "\n系统进程，不能结束" : ""}`;

    const btns = [];
    if (!p.protected) {
      // 小块：按钮挪到右下角、只用图标，名字占满一行；鼠标悬停有完整说明
      const compact = size === "tiny" || size === "small";
      const moveText = kind === "discrete" ? "切到核显" : "切到独显";
      if (state.exclusive) btns.push(`<button class="tbtn move" data-act="move" title="${moveText}">${compact ? (kind === "discrete" ? "→" : "←") : kind === "discrete" ? "→ 核显" : "← 独显"}</button>`);
      btns.push(`<button class="tbtn end" data-act="end" title="结束 ${p.name}">${compact ? "×" : "结束"}</button>`);
    }
    const sub = [kind === "discrete" ? `${Math.round(p.util)}%` : `${Math.round(p.util)}%`, p.count > 1 ? `×${p.count}` : "", kind === "discrete" && p.sh >= 16 ? `共享 ${memShort(p.sh)}` : ""].filter(Boolean).join(" · ");
    tile.innerHTML = `
      <div class="tile-head"><span class="tile-name">${p.name}</span><div class="tile-btns">${btns.join("")}</div></div>
      <div class="tile-value">${memText(mb)}</div>
      <div class="tile-sub">${sub}</div>
      ${p.protected ? `<div style="margin-top:auto"><span class="tile-tag">🔒 系统进程</span></div>` : ""}
      ${kind === "discrete" && ratio >= 0.1 && p.sh >= 32 ? `<div class="tile-shared" style="height:${Math.max(3, ratio * 100)}%" title="共享内存部分"></div>` : ""}`;
    tile.querySelector('[data-act="end"]')?.addEventListener("click", (e) => { e.stopPropagation(); toast(`（效果稿）会先弹确认框：「结束 ${p.name}？未保存的内容会丢失」`); });
    tile.querySelector('[data-act="move"]')?.addEventListener("click", (e) => { e.stopPropagation(); toast(`（效果稿）${p.name} 会切到${kind === "discrete" ? "核显" : "独显"}`); });
    if (state.exclusive && !p.protected) {
      tile.draggable = true;
      tile.addEventListener("dragstart", (e) => { e.dataTransfer.setData("text/plain", `${kind}|${p.name}`); });
    }
    el.appendChild(tile);
  }
}

for (const zone of document.querySelectorAll(".dropzone")) {
  const kind = zone.id === "map-discrete" ? "discrete" : "integrated";
  zone.addEventListener("dragover", (e) => { if (state.exclusive) { e.preventDefault(); zone.classList.add("over"); } });
  zone.addEventListener("dragleave", (e) => { if (!zone.contains(e.relatedTarget)) zone.classList.remove("over"); });
  zone.addEventListener("drop", (e) => {
    zone.classList.remove("over");
    const [from, name] = e.dataTransfer.getData("text/plain").split("|");
    if (from && from !== kind) toast(`（效果稿）${name} 会切到${kind === "discrete" ? "独显" : "核显"}`);
  });
}

function renderGpu() {
  const sc = SCENARIOS[state.scenario];
  renderGpuQuotes();
  renderVram();
  seg($("excl-seg"), "excl", state.exclusive ? "on" : "off");
  $("gpu-foot").textContent = state.exclusive
    ? "独显独占已开启：拖到右边核显区或点箭头即可切换；Edge、Steam 这类几秒切过去，其他要重开。关闭或重启后恢复。"
    : "打开「独显独占」后可拖动方块换显卡。🔒 系统进程没有结束按钮。";
  // 文字先填好再量尺寸画方块，否则图例换行会把树状图压矮、方块盖住图例
  renderMap($("map-discrete"), sc.dprogs, "discrete");
  renderMap($("map-integrated"), IPROGS, "integrated");

  const d = sc.discrete;
  const util = walk(301, 150, 30, 0, 100, 14, 0.08, d.util); endAt(util, d.util);
  const iutil = walk(303, 150, 4, 0, 30, 3, 0.2, 4);
  lineChart($("chart-gutil"), { min: 0, max: 100, step: 25, format: (v) => `${v}%`, series: [{ data: util, color: "#3b82f6", area: true }, { data: iutil, color: "#22d3ee", dash: true }] });
  const spill = isSpilling(d);
  const ded = walk(305, 150, 5.2, 3, d.total / 1024, 0.15, 0.06, d.used / 1024 - (spill ? 0.6 : 0));
  const sh = walk(307, 150, 0.3, 0.2, 0.4, 0.03, 0.3, 0.3);
  if (spill) for (let k = 110; k < 150; k++) { ded[k] = Math.min(d.used / 1024, ded[k] + (k - 110) * 0.03); sh[k] = 0.3 + Math.min(1, (k - 110) / 25) * (d.shared / 1024 - 0.3); }
  ded[149] = d.used / 1024; sh[149] = d.shared / 1024;
  lineChart($("chart-gmem"), {
    min: 0, max: 10, step: 2, format: (v) => `${v}G`,
    hlines: [{ v: d.total / 1024, color: "#8b98a9", label: `专用 ${GB(d.total)}G` }],
    series: [{ data: ded, color: "#22c55e", area: true }, { data: sh, color: "#ef4444", area: true }],
  });
}

// ---------- 导航 ----------
function render() {
  document.querySelectorAll("#tabs button[data-view]").forEach((b) => b.classList.toggle("on", b.dataset.view === state.view));
  seg($("demo-seg"), "scenario", state.scenario);
  $("view-overview").hidden = state.view !== "overview";
  $("view-gpu").hidden = state.view !== "gpu";
  renderTicker();
  if (state.view === "overview") renderOverview();
  else renderGpu();
  syncHash();
}

$("tabs").addEventListener("click", (e) => { const v = e.target.dataset?.view; if (v) { state.view = v; render(); } });
$("demo-seg").addEventListener("click", (e) => { const s = e.target.dataset?.scenario; if (s) { state.scenario = s; render(); } });
$("excl-seg").addEventListener("click", (e) => { const v = e.target.dataset?.excl; if (v) { state.exclusive = v === "on"; render(); toast(state.exclusive ? "（效果稿）独显独占已开启：可以拖动方块切换显卡" : "（效果稿）独显独占已关闭"); } });
document.querySelector("[data-goto]").addEventListener("click", () => { state.view = "gpu"; render(); });
document.querySelectorAll(".seg.small:not([id]) button").forEach((b) => b.addEventListener("click", () => toast("（效果稿）这个开关不做实际切换")));
let resizeTimer;
window.addEventListener("resize", () => { clearTimeout(resizeTimer); resizeTimer = setTimeout(render, 120); });

render();
