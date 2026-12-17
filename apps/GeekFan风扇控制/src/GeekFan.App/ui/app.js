import { LiveChart, cssVar } from "./charts.js";
import { CurveEditor, evaluateCurve } from "./curve-editor.js";

const $ = (id) => document.getElementById(id);
const fmt = new Intl.NumberFormat("zh-CN");
const MODE_NAMES = { geek: "极客", performance: "性能", intelligent: "均衡", powerSaving: "节能", unknown: "未知" };
const DRIVER_TEXT = {
  floor: "负载很低，保持最低转速",
  temperature: "按温度调节",
  power: "重负载，按功耗提前加速",
  hold: "负载下降，先保持转速片刻",
  emergency: "温度过高，风扇全速",
};
const SAFETY_KEYS = ["cpuEmergencyC", "gpuEmergencyC", "hysteresisC"];

const RESPONSE = [
  { key: "spikeFilterSeconds", label: "尖峰过滤", sub: "温度取这段时间内的中位数", unit: "秒", step: 0.5, min: 0.5, max: 10, digits: 1 },
  { key: "sustainSeconds", label: "持续功耗判定", sub: "功耗保持这么久才计入", unit: "秒", step: 0.5, min: 0.5, max: 10, digits: 1 },
  { key: "heavyLoadWatts", label: "重负载阈值", sub: "达到后允许快速升速", unit: "W", step: 5, min: 30, max: 300 },
  { key: "fastRiseRpmPerSecond", label: "快速升速", sub: "确认是重负载时", unit: "RPM/s", step: 50, min: 100, max: 3000 },
  { key: "normalRiseRpmPerSecond", label: "普通升速", sub: "其余情况", unit: "RPM/s", step: 10, min: 20, max: 2000 },
  { key: "holdSeconds", label: "降速前保持", unit: "秒", step: 1, min: 0, max: 120 },
  { key: "fallRpmPerSecond", label: "降速速率", unit: "RPM/s", step: 5, min: 5, max: 1000 },
  { key: "deadbandRpm", label: "忽略小幅变化", sub: "小于这个差值不调整", unit: "RPM", step: 50, min: 0, max: 1000 },
];
const LIMITS = [
  { key: "minRpm", label: "最低转速", unit: "RPM", step: 100, min: 1000, max: 4000 },
  { key: "maxRpm", label: "最高转速", unit: "RPM", step: 100, min: 3000, max: 6000 },
];
const SAFETY = [
  { key: "cpuEmergencyC", label: "CPU 紧急温度", sub: "超过后风扇立即全速", unit: "°C", step: 1, min: 80, max: 105 },
  { key: "gpuEmergencyC", label: "GPU 紧急温度", sub: "超过后风扇立即全速", unit: "°C", step: 1, min: 70, max: 100 },
  { key: "hysteresisC", label: "降温回差", sub: "降温这么多后曲线才跟着下降", unit: "°C", step: 0.5, min: 0, max: 10, digits: 1 },
];

// ---------- bridge ----------

class HostBridge {
  constructor() {
    this.handlers = [];
    window.chrome.webview.addEventListener("message", (e) => this.handlers.forEach((h) => h(e.data)));
  }
  post(message) {
    window.chrome.webview.postMessage(message);
  }
  on(handler) {
    this.handlers.push(handler);
  }
}

const bridge = window.chrome?.webview ? new HostBridge() : new (await import("./dev/mock.js")).MockBridge();

let nextId = 1;
const pending = new Map();
function request(type, payload) {
  const id = nextId++;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    bridge.post({ id, type, payload });
    setTimeout(() => {
      if (pending.delete(id)) reject(new Error("后台服务没有响应。"));
    }, 10000);
  });
}

// ---------- state ----------

const state = {
  connected: false,
  connectionError: null,
  status: null,
  config: null,
  history: [],
  app: null,
  gpu: null,
  gpuHistory: [],
  view: load("view", "overview"),
  range: Number(load("range", "300")),
  curveKind: "cpu",
  draft: null,
  dirty: false,
  lastHeroTitle: null,
  dragging: null,
};

function load(key, fallback) {
  try {
    return localStorage.getItem(`geekfan.${key}`) ?? fallback;
  } catch {
    return fallback;
  }
}
function save(key, value) {
  try {
    localStorage.setItem(`geekfan.${key}`, String(value));
  } catch {
    // Storage is a convenience only.
  }
}
const clone = (value) => JSON.parse(JSON.stringify(value));
const esc = (text) => String(text ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);

// ---------- small components ----------

function segmented(el, onSelect) {
  const thumb = document.createElement("span");
  thumb.className = "seg-thumb";
  thumb.style.transition = "none";
  el.prepend(thumb);
  const buttons = [...el.querySelectorAll("button")];
  let current = null;
  buttons.forEach((b) => b.addEventListener("click", () => onSelect(b.dataset.value)));
  const place = () => {
    const active = buttons.find((b) => b.dataset.value === current);
    buttons.forEach((b) => b.setAttribute("aria-selected", String(b === active)));
    if (!active || !active.offsetWidth) {
      thumb.style.opacity = active ? "1" : "0";
      return;
    }
    thumb.style.opacity = "1";
    thumb.style.width = `${active.offsetWidth}px`;
    thumb.style.transform = `translateX(${active.offsetLeft}px)`;
  };
  new ResizeObserver(place).observe(el);
  requestAnimationFrame(() => requestAnimationFrame(() => (thumb.style.transition = "")));
  return {
    set(value) {
      current = value;
      place();
    },
    disable(disabled) {
      buttons.forEach((b) => (b.disabled = disabled));
    },
    busy(on) {
      el.classList.toggle("busy", on);
    },
  };
}

function setSwitch(el, checked, disabled = false) {
  el.setAttribute("aria-checked", String(!!checked));
  el.disabled = disabled;
}

function formatValue(spec, value) {
  if (value == null) return "—";
  const text = spec.digits ? value.toFixed(spec.digits) : spec.unit === "RPM" || spec.unit === "RPM/s" ? fmt.format(value) : String(Math.round(value));
  return `${text} ${spec.unit}`;
}

function stepperRow(spec, get, set) {
  const row = document.createElement("div");
  row.className = "row";
  row.innerHTML = `
    <div class="row-label">${spec.label}${spec.sub ? `<div class="row-sub">${spec.sub}</div>` : ""}</div>
    <div class="row-value"></div>
    <div class="stepper"><button aria-label="减少${spec.label}">−</button><button aria-label="增加${spec.label}">+</button></div>`;
  const valueEl = row.querySelector(".row-value");
  const [minus, plus] = row.querySelectorAll("button");
  const change = (direction) => {
    const current = get();
    if (current == null) return;
    const next = Math.round((current + direction * spec.step) * 100) / 100;
    if (next < spec.min || next > spec.max) return;
    set(next);
  };
  minus.addEventListener("click", () => change(-1));
  plus.addEventListener("click", () => change(1));
  return {
    row,
    update(disabled = false) {
      const v = get();
      valueEl.textContent = formatValue(spec, v);
      minus.disabled = disabled || v == null || v - spec.step < spec.min - 1e-9;
      plus.disabled = disabled || v == null || v + spec.step > spec.max + 1e-9;
    },
  };
}

function group(host, header, rows, footer) {
  const h = document.createElement("div");
  h.className = "group-header";
  h.textContent = header;
  const g = document.createElement("div");
  g.className = "group";
  rows.forEach((r) => g.appendChild(r.row));
  host.append(h, g);
  if (footer) {
    const f = document.createElement("div");
    f.className = "group-footer";
    f.textContent = footer;
    host.appendChild(f);
  }
}

let toastTimer;
function toast(text, error = false) {
  const host = $("toast-host");
  host.innerHTML = "";
  const el = document.createElement("div");
  el.className = `toast${error ? " error" : ""}`;
  el.setAttribute("role", "status");
  el.textContent = text;
  host.appendChild(el);
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => (host.innerHTML = ""), error ? 4200 : 2400);
}

function confirmAlert({ title, message, confirm, destructive = false }) {
  return new Promise((resolve) => {
    const host = $("alert-host");
    host.innerHTML = `
      <div class="scrim">
        <div class="alert" role="alertdialog" aria-modal="true" aria-labelledby="alert-title">
          <div class="alert-body"><div class="alert-title" id="alert-title"></div><div class="alert-message"></div></div>
          <div class="alert-buttons"><button data-v="0">取消</button><button data-v="1" class="${destructive ? "destructive" : "default"}"></button></div>
        </div>
      </div>`;
    host.querySelector(".alert-title").textContent = title;
    host.querySelector(".alert-message").textContent = message;
    host.querySelector('[data-v="1"]').textContent = confirm;
    const done = (value) => {
      host.innerHTML = "";
      document.removeEventListener("keydown", onKey);
      resolve(value);
    };
    const onKey = (e) => {
      if (e.key === "Escape") done(false);
      if (e.key === "Enter") done(true);
    };
    document.addEventListener("keydown", onKey);
    host.querySelectorAll("button").forEach((b) => b.addEventListener("click", () => done(b.dataset.v === "1")));
    host.querySelector('[data-v="1"]').focus();
  });
}

async function run(action, success) {
  try {
    const result = await action();
    if (success) toast(success);
    return result;
  } catch (error) {
    toast(error.message || String(error), true);
    return undefined;
  }
}

// Rows that act like buttons also answer the keyboard.
function clickable(el, handler) {
  el.addEventListener("click", handler);
  el.addEventListener("keydown", (e) => {
    if (e.key === "Enter" || e.key === " ") {
      e.preventDefault();
      handler();
    }
  });
}

// ---------- board pieces: quote tiles, sparklines ----------

const GB = (mb) => (mb / 1024).toFixed(1);
const memText = (mb) => (mb >= 1024 ? `${GB(mb)} GB` : `${Math.round(mb)} MB`);
const memShort = (mb) => (mb >= 1024 ? `${GB(mb)}G` : `${Math.round(mb)}M`);
const COLORS = { ok: "#22c55e", warn: "#eab308", bad: "#ef4444", info: "#3b82f6", cyan: "#22d3ee", muted: "#4f5b6b" };

function sparkline(values, color, min, max) {
  const data = values.filter((v) => v != null);
  if (data.length < 2) return "";
  const w = 100, h = 30;
  const lo = min ?? Math.min(...data);
  const hi = max ?? Math.max(...data);
  const span = hi - lo || 1;
  const pts = data.map((v, i) => `${((i / (data.length - 1)) * w).toFixed(1)},${(h - ((Math.min(hi, Math.max(lo, v)) - lo) / span) * (h - 2) - 1).toFixed(1)}`).join(" ");
  return `<svg class="q-spark" viewBox="0 0 ${w} ${h}" preserveAspectRatio="none" aria-hidden="true">
    <polygon points="0,${h} ${pts} ${w},${h}" fill="${color}" opacity=".12"/>
    <polyline points="${pts}" fill="none" stroke="${color}" stroke-width="1.4" vector-effect="non-scaling-stroke"/></svg>`;
}

/** One quote tile: label, change, big number, sub line, sparkline. Text arguments are plain text. */
function setQuote(el, { label, value, unit = "", sub = "", subTone = "", tone = "info", chg = "", chgDir = "", spark = null, sparkColor, sparkMin, sparkMax }) {
  el.dataset.tone = tone;
  el.innerHTML = `
    <div class="q-label"><span>${esc(label)}</span>${chg ? `<span class="q-chg ${chgDir}">${esc(chg)}</span>` : ""}</div>
    <div class="q-value">${esc(value)}<span class="u">${esc(unit)}</span></div>
    <div class="q-sub ${subTone}">${esc(sub)}</div>
    ${spark ? sparkline(spark, sparkColor ?? COLORS[tone] ?? COLORS.info, sparkMin, sparkMax) : ""}`;
}

// Temperature state against the configured emergency threshold: yellow from 20 °C below it, red from 7 °C below.
function tempTone(value, emergency) {
  if (value == null) return "muted";
  return value >= emergency - 7 ? "bad" : value >= emergency - 20 ? "warn" : "ok";
}

const recent = (list, key, seconds) => {
  const last = list[list.length - 1];
  if (!last) return [];
  return list.filter((p) => p.t >= last.t - seconds * 1000).map((p) => p[key]);
};

// Change over the last minute, as "▲ 3.0 /1分".
function minuteChange(key, digits = 1) {
  const h = state.history;
  const last = h[h.length - 1];
  if (!last || last[key] == null) return { text: "", dir: "" };
  const before = h.find((p) => p.t >= last.t - 60000 && p[key] != null);
  if (!before || before === last) return { text: "", dir: "" };
  const d = last[key] - before[key];
  if (Math.abs(d) < (digits ? 0.5 : 50)) return { text: "持平 /1分", dir: "" };
  const text = digits ? Math.abs(d).toFixed(digits) : fmt.format(Math.round(Math.abs(d) / 10) * 10);
  return { text: `${d > 0 ? "▲" : "▼"} ${text} /1分`, dir: d > 0 ? "up" : "down" };
}

// ---------- status wording ----------

function describe() {
  const s = state.status;
  if (!state.connected) {
    return {
      tone: "error",
      title: "未连接后台服务",
      reason: state.connectionError ? `${state.connectionError} 请确认 GeekFan 服务已安装并正在运行。` : "正在寻找 GeekFan 后台服务。",
      short: "未连接",
    };
  }
  if (!s) return { tone: "idle", title: "正在启动", reason: "等待第一次采样。", short: "正在启动" };
  const mode = MODE_NAMES[s.mode] ?? "未知";
  if (s.state === "custom") {
    const driver = DRIVER_TEXT[s.driver] ?? "按温度调节";
    if (s.dryRun) {
      return {
        tone: "attention",
        title: "演练模式运行中",
        reason: `正在计算曲线但不写入风扇 · ${driver}。读数和目标都合理的话，把风扇曲线切到“接管”。`,
        short: "演练模式",
      };
    }
    return { tone: s.driver === "emergency" ? "attention" : "active", live: true, title: "自定义曲线运行中", reason: `${mode}模式 · ${driver}`, short: "自定义曲线" };
  }
  switch (s.blocker) {
    case "disabled":
      return { tone: "idle", title: "联想固件控制", reason: "风扇曲线已关闭，风扇按联想的默认策略运行。", short: "固件控制" };
    case "notGeekMode":
      return { tone: "idle", title: "联想固件控制", reason: `当前为${mode}模式。切换到极客模式后会自动接管。`, short: "固件控制" };
    case "modeUnknown":
      return { tone: "attention", title: "联想固件控制", reason: "读不到联想性能模式，暂不接管。", short: "模式未知" };
    case "sensorsUnavailable": {
      const cause = s.lastError?.startsWith("传感器") ? ` ${s.lastError}` : "";
      return { tone: "attention", title: "已交还固件控制", reason: `读不到温度传感器，恢复后会自动重新接管。${cause}`, short: "传感器不可用" };
    }
    case "conflictingProcess":
      return { tone: "attention", title: "已暂停接管", reason: `检测到 ${s.conflictingProcess} 正在运行。两个程序同时控制风扇会互相干扰，请先退出它。`, short: "已暂停" };
    case "unverifiedBios":
      return {
        tone: "attention",
        title: "等待确认 BIOS",
        reason: `BIOS 已变为 ${s.device?.biosVersion ?? "未知版本"}。确认 EC 读数正常后才会接管风扇。`,
        short: "等待确认 BIOS",
        action: { label: "检查并信任", run: () => run(() => request("trustBios"), "已信任当前 BIOS") },
      };
    case "unsupportedDevice":
      return { tone: "error", title: "不支持这台设备", reason: `${s.device?.family || s.device?.model || "此设备"} 不在支持列表中，不会访问风扇。`, short: "不支持" };
    case "faultBackoff":
      return { tone: "attention", title: "暂时交还固件控制", reason: "与 EC 通信连续出错，30 秒后自动重试。", short: "稍后重试" };
    case "suspended":
      return { tone: "idle", title: "系统睡眠中", reason: "唤醒后会重新接管。", short: "睡眠中" };
    default:
      return { tone: "idle", title: "联想固件控制", reason: "等待接管条件满足。", short: "固件控制" };
  }
}

// ---------- top bar ticker ----------

const emergencyOf = () => ({ cpu: state.config?.policy?.cpuEmergencyC ?? 95, gpu: state.config?.policy?.gpuEmergencyC ?? 87 });
const adapterOf = (kind) => state.gpu?.adapters?.find((a) => a.kind === kind) ?? null;
const memTone = (d) => (!d ? "" : d.spilling ? "t-bad" : d.dedicatedUsedMB >= d.dedicatedTotalMB * 0.9 ? "t-warn" : "t-ok");
const toneClass = { ok: "t-ok", warn: "t-warn", bad: "t-bad", muted: "" };

function renderTicker() {
  const s = state.connected ? state.status : null;
  const e = emergencyOf();
  const d = adapterOf("discrete");
  const cpuChg = minuteChange("cpu");
  const fan = s && (s.fan1Rpm != null || s.fan2Rpm != null) ? Math.max(s.fan1Rpm ?? 0, s.fan2Rpm ?? 0) : null;
  const pct = d?.dedicatedTotalMB ? Math.round((d.dedicatedUsedMB / d.dedicatedTotalMB) * 100) : null;
  const items = [
    ["cpu", `CPU <b class="${toneClass[tempTone(s?.cpuTempC, e.cpu)]}">${s?.cpuTempC != null ? `${Math.round(s.cpuTempC)}°C` : "—"}</b>${cpuChg.dir ? ` <span class="${cpuChg.dir === "up" ? "t-bad" : "t-ok"}">${cpuChg.dir === "up" ? "▲" : "▼"}</span>` : ""}`],
    ["gpu", `GPU <b class="${toneClass[tempTone(s?.gpuTempC, e.gpu)]}">${s?.gpuTempC != null ? `${Math.round(s.gpuTempC)}°C` : "—"}</b>`],
    ["fan", `风扇 <b>${fan != null ? fmt.format(fan) : "—"}</b>`],
    ["mem", `显存 <b class="${memTone(d)}">${pct != null ? `${pct}%` : "—"}</b>${d?.spilling ? ` <b class="t-bad">溢出 ${GB(d.sharedUsedMB)}G</b>` : ""}`],
  ];
  $("ticker").innerHTML = items.map(([k, html]) => `<span class="tk tk-${k}">${html}</span>`).join("");
}

// ---------- theme ----------
// Geek mode gets its own red-tinged theme; every other mode (and no connection) uses the blue-grey board.
// The window's title bar is told too, so it matches the page.
let geekTheme = null;
function applyTheme(geek) {
  if (geekTheme === geek) return;
  geekTheme = geek;
  document.body.classList.toggle("theme-geek", geek);
  bridge.post({ type: "app.theme", geek });
  // Canvas charts read their colours when drawn.
  setLegends?.();
  requestAnimationFrame(() => {
    drawCharts();
    drawGpuCharts();
    if (state.view === "curve") renderCurve();
  });
}

// ---------- overview ----------

const nav = segmented($("nav"), (view) => showView(view));
const range = segmented($("range"), (value) => {
  state.range = Number(value);
  save("range", value);
  range.set(value);
  drawCharts();
});
const modeSeg = segmented($("mode-seg"), async (mode) => {
  if (!state.status || state.status.mode === mode) return;
  modeSeg.busy(true);
  await run(() => request("switchMode", { mode }), `已切换到${MODE_NAMES[mode]}模式`);
  modeSeg.busy(false);
});

// One control for the whole custom-curve lifecycle: off (firmware) → dry run → take over.
const CURVE_MODES = {
  off: { change: { enabled: false }, done: "已交还联想固件控制" },
  dryrun: { change: { enabled: true, dryRun: true }, done: "已切换到演练模式" },
  on: { change: { enabled: true, dryRun: false }, done: "已开始接管风扇" },
};
const curveModeOf = (c) => (!c ? null : !c.enabled ? "off" : c.dryRun ? "dryrun" : "on");
const curveModeSeg = segmented($("curve-mode-seg"), async (value) => {
  const c = state.config;
  if (!c || curveModeOf(c) === value) return;
  if (value === "on" && c.dryRun) {
    const ok = await confirmAlert({
      title: "开始接管风扇？",
      message: "极客模式下，风扇会按你的曲线运行。随时可以切回“演练”或“关闭”。",
      confirm: "开始接管",
    });
    if (!ok) return;
  }
  curveModeSeg.set(value);
  curveModeSeg.busy(true);
  await run(() => request("saveConfig", { ...c, ...CURVE_MODES[value].change }), CURVE_MODES[value].done);
  curveModeSeg.busy(false);
  curveModeSeg.set(curveModeOf(state.config));
});

const tempChart = new LiveChart($("chart-temp"), {
  series: [
    { key: "cpu", label: "CPU", color: cssVar("--blue"), area: true },
    { key: "gpu", label: "GPU", color: cssVar("--violet"), dash: [6, 4] },
  ],
  min: 30, max: 100, step: 10, unit: "°C", hlines: [],
});
const fanChart = new LiveChart($("chart-fan"), {
  series: [
    { key: "fan", label: "实测", color: cssVar("--green"), area: true },
    { key: "target", label: "目标", color: cssVar("--text-2"), dash: [6, 4] },
  ],
  min: 1000, max: 6000, step: 1000, unit: "RPM", format: (v) => fmt.format(Math.round(v)),
});

function legend(el, items) {
  el.innerHTML = items
    .map(([label, color, dash]) => `<span><svg width="14" height="8" aria-hidden="true"><line x1="0" y1="4" x2="14" y2="4" stroke="${color}" stroke-width="2" ${dash ? 'stroke-dasharray="4 3"' : ""}/></svg>${label}</span>`)
    .join("");
}

function setLegends() {
  legend($("legend-temp"), [["CPU", cssVar("--blue")], ["GPU", cssVar("--violet"), true], ["紧急线", cssVar("--red"), true]]);
  legend($("legend-fan"), [["实测", cssVar("--green")], ["目标", cssVar("--text-2"), true]]);
  legend($("legend-gpu-util"), [["独显", cssVar("--blue")], ["核显", cssVar("--cyan"), true]]);
  legend($("legend-gpu-mem"), [["专用", cssVar("--green")], ["共享", cssVar("--red")], ["容量", cssVar("--text-2"), true]]);
}

function drawCharts() {
  if (state.view !== "overview") return;
  const e = emergencyOf();
  tempChart.options.hlines = [
    { value: e.cpu, color: cssVar("--red"), label: `CPU 紧急 ${e.cpu}°` },
    { value: e.gpu, color: cssVar("--red"), label: `GPU 紧急 ${e.gpu}°` },
  ];
  tempChart.setData(state.history, state.range);
  fanChart.setData(state.history, state.range);
}

function renderOverview() {
  const s = state.status;
  const d = describe();

  for (const id of ["hero-dot", "toolbar-dot"]) {
    $(id).dataset.tone = d.tone;
    $(id).classList.toggle("live", id === "hero-dot" && !!d.live);
  }
  $("hero").dataset.tone = d.tone;
  if (state.lastHeroTitle && state.lastHeroTitle !== d.title) {
    $("hero").classList.remove("flash");
    void $("hero").offsetWidth;
    $("hero").classList.add("flash");
  }
  state.lastHeroTitle = d.title;
  $("hero-title").textContent = d.title;
  $("hero-reason").textContent = d.reason;
  $("hero-action").hidden = !d.action;
  if (d.action) {
    $("hero-button").textContent = d.action.label;
    $("hero-button").onclick = d.action.run;
  }
  $("toolbar-text").textContent = d.short;
  renderTicker();

  const live = state.connected && s;
  const e = emergencyOf();
  const fan = live && (s.fan1Rpm != null || s.fan2Rpm != null) ? Math.max(s.fan1Rpm ?? 0, s.fan2Rpm ?? 0) : null;
  const cpuChg = minuteChange("cpu");
  const gpuChg = minuteChange("gpu");
  const fanChg = minuteChange("fan", 0);
  const cpuTone = live ? tempTone(s.cpuTempC, e.cpu) : "muted";
  const gpuTone = live ? tempTone(s.gpuTempC, e.gpu) : "muted";
  setQuote($("q-cpu"), {
    label: "CPU 温度", value: live && s.cpuTempC != null ? Math.round(s.cpuTempC) : "—", unit: "°C",
    sub: live && s.cpuPowerW != null ? `封装 · ${Math.round(s.cpuPowerW)} W` : "—",
    tone: cpuTone, chg: live ? cpuChg.text : "", chgDir: cpuChg.dir, spark: live ? recent(state.history, "cpu", 60) : null,
  });
  setQuote($("q-gpu"), {
    label: "GPU 温度", value: live && s.gpuTempC != null ? Math.round(s.gpuTempC) : "—", unit: "°C",
    sub: !live ? "—" : s.gpuPowerW != null ? `独显 · ${Math.round(s.gpuPowerW)} W` : "独显未工作",
    tone: gpuTone, chg: live ? gpuChg.text : "", chgDir: gpuChg.dir, spark: live ? recent(state.history, "gpu", 60) : null,
    sparkColor: COLORS[gpuTone === "muted" ? "ok" : gpuTone],
  });
  setQuote($("q-fan"), {
    label: "风扇", value: fan != null ? fmt.format(fan) : "—", unit: "RPM",
    sub: !live ? "—" : s.state === "custom" ? `目标 ${fmt.format(s.targetRpm)} · 两个风扇同步` : fan != null ? "联想固件控制" : "读不到转速",
    tone: fan != null ? "info" : "muted", chg: live ? fanChg.text.replace("/1分", "") : "", spark: live ? recent(state.history, "fan", 60) : null,
  });
  const heavyWatts = state.config?.policy?.heavyLoadWatts;
  setQuote($("q-power"), {
    label: "持续功耗", value: live && s.sustainedPowerW != null ? Math.round(s.sustainedPowerW) : "—", unit: "W",
    sub: live && s.heavyLoad ? "重负载 · 按功耗提前加速" : `CPU + GPU${heavyWatts ? ` · 重负载线 ${heavyWatts} W` : ""}`,
    subTone: live && s.heavyLoad ? "warn" : "",
    tone: !live || s.sustainedPowerW == null ? "muted" : s.heavyLoad ? "warn" : "ok", spark: live ? recent(state.history, "power", 60) : null,
  });

  const mode = s?.mode;
  modeSeg.set(mode === "geek" || mode === "performance" ? mode : null);
  modeSeg.disable(!state.connected || !s);
  const otherMode = !!s && mode !== "geek" && mode !== "performance";
  $("mode-label").hidden = !otherMode;
  $("mode-label").textContent = otherMode ? `当前${MODE_NAMES[mode] ?? "未知"}模式` : "";
  applyTheme(state.connected && mode === "geek");
  curveModeSeg.set(curveModeOf(state.config));
  curveModeSeg.disable(!state.connected || !state.config);

  $("driver-value").textContent = live ? (s.state === "custom" ? "" : "预览 · ") + (DRIVER_TEXT[s.driver] ?? "—") : "—";
  $("filtered-value").textContent = live && s.filteredCpuC != null ? `${s.filteredCpuC.toFixed(1)} °C` : "—";
  $("target-value").textContent = live ? `${fmt.format(s.targetRpm)} RPM` : "—";
  $("heavy-value").textContent = live && s.sustainedPowerW != null
    ? `${Math.round(s.sustainedPowerW)} W · ${s.heavyLoad ? "重负载" : heavyWatts ? `< ${heavyWatts} W` : "正常"}`
    : "—";
  $("heavy-value").className = live && s.heavyLoad ? "t-warn" : "";
  $("emergency-value").textContent = state.config ? `CPU ${e.cpu} · GPU ${e.gpu} °C` : "—";
  $("error-row").hidden = !(live && s.lastError);
  if (live && s.lastError) {
    $("error-text").textContent = s.lastError;
    $("error-time").textContent = s.lastErrorAt ? new Date(s.lastErrorAt).toLocaleTimeString("zh-CN", { hour: "2-digit", minute: "2-digit", hour12: false }) : "";
  }
}

// Small GPU summary on the overview; the whole card opens the GPU page.
function renderOverviewGpu() {
  if (state.view !== "overview") return;
  const host = $("ov-gpu");
  const d = adapterOf("discrete");
  if (!state.gpu) {
    host.innerHTML = `<div class="empty-note">正在读取显卡信息。</div>`;
    return;
  }
  if (!d) {
    host.innerHTML = `<div class="empty-note">没有检测到独显。</div>`;
    return;
  }
  const pct = d.dedicatedTotalMB ? d.dedicatedUsedMB / d.dedicatedTotalMB : 0;
  const scale = 1.2;
  const fill = d.spilling ? "#c2410c" : pct >= 0.9 ? "#a16207" : "#15803d";
  const top = [...(state.gpu.programs ?? [])].sort((a, b) => b.discreteMB + b.integratedMB - (a.discreteMB + a.integratedMB)).slice(0, 3);
  host.innerHTML = `
    <div class="mini-row"><span>独显显存</span><b class="${memTone(d)}">${GB(d.dedicatedUsedMB)} / ${GB(d.dedicatedTotalMB)} GB${d.spilling ? ` · 超出 ${GB(d.sharedUsedMB)} GB` : ""}</b></div>
    <div class="mini-bar">
      <div style="left:0;width:${Math.min(100, (pct / scale) * 100)}%;background:${fill}"></div>
      <div class="${d.spilling ? "over" : ""}" style="left:${100 / scale}%;width:${Math.min(100 - 100 / scale, (d.sharedUsedMB / d.dedicatedTotalMB / scale) * 100)}%;background:${d.spilling ? "repeating-linear-gradient(135deg,#d12c2c 0 5px,#a51e22 5px 10px)" : "repeating-linear-gradient(135deg,#2a3240 0 4px,#222936 4px 8px)"}"></div>
      <div style="left:${100 / scale}%;width:0;border-left:2px solid var(--text);top:-3px;bottom:-3px"></div>
    </div>
    ${top.map((p) => `<div class="mini-row"><span>${esc(p.name)}</span><b>${memText(p.discreteMB + p.integratedMB)} · ${Math.round(p.util)}%</b></div>`).join("")}
    <div class="mini-row"><span>独显占用</span><b>${Math.round(d.util)}%</b></div>
    ${state.gpu.exclusive ? `<div class="mini-row"><span>独显独占</span><b class="t-ok">已开启</b></div>` : ""}`;
}
clickable($("ov-gpu-panel"), () => showView("gpu"));

// ---------- curve ----------

const curveSeg = segmented($("curve-seg"), (kind) => {
  state.curveKind = kind;
  curveSeg.set(kind);
  renderCurve(true);
});

const editor = new CurveEditor($("editor"), $("editor-canvas"), {
  onChange: () => {
    setDirty(true);
    updateReadout();
  },
  onSelect: () => updateReadout(),
});

const curveRows = [];
const policyHost = $("policy-groups");
group(policyHost, "响应", RESPONSE.map((spec) => trackRow(curveRows, stepperRow(spec, () => state.draft?.[spec.key], (v) => editDraft(spec.key, v)))),
  "先滤掉温度尖峰，再看功耗是否真的持续升高。只有确认是重负载时才会快速升速，日常使用保持安静。");
group(policyHost, "转速范围", LIMITS.map((spec) => trackRow(curveRows, stepperRow(spec, () => state.draft?.[spec.key], (v) => editDraft(spec.key, v)))),
  "两个风扇始终同步。实测这台机器的风扇最高约 5,300 RPM。");

function trackRow(list, row) {
  list.push(row);
  return row;
}

function editDraft(key, value) {
  if (!state.draft) return;
  state.draft[key] = value;
  if (key === "minRpm" || key === "maxRpm") {
    for (const curve of ["cpuCurve", "gpuCurve", "powerCurve"]) {
      state.draft[curve] = state.draft[curve].map((p) => ({ x: p.x, rpm: Math.min(state.draft.maxRpm, Math.max(state.draft.minRpm, p.rpm)) }));
    }
  }
  setDirty(true);
  renderCurve();
}

function curveModel() {
  const d = state.draft;
  const s = state.status;
  const colors = { cpu: cssVar("--blue"), gpu: cssVar("--violet"), power: cssVar("--orange") };
  const curves = { cpu: d.cpuCurve, gpu: d.gpuCurve, power: d.powerCurve };
  const live = { cpu: s?.filteredCpuC ?? s?.cpuTempC, gpu: s?.gpuTempC, power: s?.sustainedPowerW };
  const kind = state.curveKind;
  const others = kind === "power" ? [] : [{ points: curves[kind === "cpu" ? "gpu" : "cpu"] }];
  return {
    kind: kind === "power" ? "power" : "temp",
    points: curves[kind],
    others,
    color: colors[kind],
    minRpm: d.minRpm,
    maxRpm: d.maxRpm,
    minPoints: kind === "power" ? 1 : 2,
    live: state.connected ? { x: live[kind] } : null,
  };
}

function updateReadout() {
  if (!state.draft || !editor.model) return;
  const m = editor.model;
  const unit = m.kind === "power" ? "W" : "°C";
  const p = m.points[editor.selected];
  if (p) {
    $("editor-readout").textContent = `选中 ${p.x}${unit} → ${fmt.format(p.rpm)} RPM`;
  } else if (m.live?.x != null) {
    const below = m.kind === "power" && m.points.length && m.live.x < m.points[0].x;
    const rpm = below ? null : evaluateCurve(m.points, m.live.x);
    $("editor-readout").textContent = `当前 ${Math.round(m.live.x)}${unit} → ${rpm == null ? "不介入" : fmt.format(Math.round(rpm / 100) * 100) + " RPM"}`;
  } else {
    $("editor-readout").textContent = "";
  }
}

function renderCurve(resetSelection = false) {
  if (!state.draft || state.view !== "curve") return;
  editor.set(curveModel(), resetSelection);
  const d = state.draft;
  const hints = {
    cpu: `CPU 温度先取 ${d.spikeFilterSeconds} 秒内的中位数，单次尖峰不会让风扇升速。虚线是 GPU 曲线。`,
    gpu: "CPU 和 GPU 各自换算出转速后取较高的一个。虚线是 CPU 曲线。",
    power: `CPU + GPU 功耗持续 ${d.sustainSeconds} 秒以上才计入。日常使用约 45–60 W，满载约 150 W。`,
  };
  $("editor-hint").textContent = hints[state.curveKind];
  curveRows.forEach((r) => r.update(!state.connected));
  updateReadout();
}

function setDirty(dirty) {
  state.dirty = dirty;
  $("curve-actions").hidden = !(dirty && state.view === "curve");
}

$("curve-apply").addEventListener("click", async () => {
  if (!state.config || !state.draft) return;
  const policy = { ...state.draft };
  for (const key of SAFETY_KEYS) policy[key] = state.config.policy[key];
  const result = await run(() => request("saveConfig", { ...state.config, policy }), "已应用新的曲线");
  if (result !== undefined) setDirty(false);
});
$("curve-revert").addEventListener("click", () => {
  state.draft = clone(state.config.policy);
  setDirty(false);
  renderCurve(true);
});
$("curve-defaults").addEventListener("click", async () => {
  const ok = await confirmAlert({ title: "恢复默认曲线？", message: "会立即应用默认的温度曲线、功耗曲线和响应参数。", confirm: "恢复默认" });
  if (!ok) return;
  const result = await run(() => request("resetPolicy"), "已恢复默认曲线");
  if (result !== undefined) setDirty(false);
});

// ---------- settings ----------

const safetyRows = [];
let safetyTimer;
group($("safety-groups"), "安全", SAFETY.map((spec) => trackRow(safetyRows, stepperRow(spec, () => state.config?.policy[spec.key], (value) => {
  state.config.policy[spec.key] = value;
  renderSettings();
  clearTimeout(safetyTimer);
  safetyTimer = setTimeout(() => run(() => request("saveConfig", state.config), "已保存"), 600);
}))), "紧急温度会跳过所有平滑和限速，直接让风扇全速。");

$("sw-autostart").addEventListener("click", () => {
  const enabled = $("sw-autostart").getAttribute("aria-checked") !== "true";
  setSwitch($("sw-autostart"), enabled);
  bridge.post({ type: "app.setAutostart", enabled });
});
$("sw-telemetry").addEventListener("click", () => toggleConfig("telemetryEnabled"));
clickable($("open-logs"), () => bridge.post({ type: "app.openLogs" }));
clickable($("quit-ui"), async () => {
  const ok = await confirmAlert({ title: "退出界面？", message: "后台服务会继续按当前设置控制风扇。", confirm: "退出", destructive: true });
  if (ok) bridge.post({ type: "app.quit" });
});

async function toggleConfig(key) {
  if (!state.config) return;
  await run(() => request("saveConfig", { ...state.config, [key]: !state.config[key] }), "已保存");
}

function renderSettings() {
  const c = state.config;
  const s = state.status;
  const offline = !state.connected || !c;
  setSwitch($("sw-autostart"), state.app?.autostart, !state.app);
  setSwitch($("sw-telemetry"), c?.telemetryEnabled, offline);
  safetyRows.forEach((r) => r.update(offline));

  const device = s?.device;
  $("dev-model").textContent = device ? `${device.family || "Lenovo"} (${device.model})` : "—";
  const trusted = s?.support === "verified";
  $("dev-bios").innerHTML = device
    ? `${esc(device.biosVersion)} · <span class="${trusted ? "tag-ok" : "tag-warn"}">${trusted ? "已验证" : "未验证"}</span>`
    : "—";
  $("dev-power").textContent = s ? (s.onAcPower ? "交流电源" : "电池") : "—";
  $("svc-state").textContent = state.connected ? (c?.dryRun ? "运行中 · 演练模式" : "运行中") : "未连接";
  $("svc-state").className = `row-value ${state.connected ? "t-ok" : "t-bad"}`;
  $("app-version").textContent = state.app?.version ?? "—";
}

// ---------- gpu ----------

const gpuModeSeg = segmented($("gpu-mode-seg"), (value) => {
  const g = state.gpu;
  if (!g || (value === "on") === g.exclusive) return;
  gpuModeSeg.set(value);
  gpuModeSeg.busy(true);
  bridge.post({ type: "app.setGpuExclusive", enabled: value === "on" });
});

const gpuUtilChart = new LiveChart($("chart-gpu-util"), {
  series: [
    { key: "dUtil", label: "独显", color: cssVar("--blue"), area: true },
    { key: "iUtil", label: "核显", color: cssVar("--cyan"), dash: [6, 4] },
  ],
  min: 0, max: 100, step: 25, unit: "%",
});
const gpuMemChart = new LiveChart($("chart-gpu-mem"), {
  series: [
    { key: "dMem", label: "专用", color: cssVar("--green"), area: true },
    { key: "dShared", label: "共享", color: cssVar("--red"), area: true },
  ],
  min: 0, max: 10, step: 2, unit: "GB", format: (v) => v.toFixed(1).replace(/\.0$/, ""), hlines: [],
});

function drawGpuCharts() {
  if (state.view !== "gpu") return;
  gpuUtilChart.setData(state.gpuHistory, 300);
  gpuMemChart.setData(state.gpuHistory, 300);
}

function pushGpuHistory() {
  const d = adapterOf("discrete");
  const i = adapterOf("integrated");
  state.gpuHistory.push({
    t: Date.now(),
    dUtil: d?.util ?? null,
    iUtil: i?.util ?? null,
    dMem: d ? d.dedicatedUsedMB / 1024 : null,
    dShared: d ? d.sharedUsedMB / 1024 : null,
    iMem: i ? (i.sharedUsedMB + i.dedicatedUsedMB) / 1024 : null,
  });
  if (state.gpuHistory.length > 400) state.gpuHistory.shift();
  if (d?.dedicatedTotalMB) {
    const total = d.dedicatedTotalMB / 1024;
    gpuMemChart.options.max = Math.max(2, Math.ceil((total + 1) / 2) * 2);
    gpuMemChart.options.hlines = [{ value: total, color: cssVar("--text-2"), label: `专用 ${total.toFixed(1)}G` }];
  }
}

async function endProcess(name, label) {
  const ok = await withMapHold(() => confirmAlert({
    title: `结束 ${label}？`,
    message: `会结束 ${name} 的全部进程，未保存的内容会丢失。之后需要你自己重新打开。`,
    confirm: "结束",
    destructive: true,
  }));
  if (ok) bridge.post({ type: "app.endProcess", name });
}

// Each program sits on the map of the GPU that actually holds its memory. While 独显独占 is on,
// dragging it to the other map (or pressing its arrow) switches it there; all of it is temporary.
const GPU_NAMES = { discrete: "独显", integrated: "核显" };

// A program working the discrete GPU hard is most likely the game itself: ask before moving it off.
async function moveProgram(name, toIntegrated) {
  const p = state.gpu?.programs?.find((x) => x.name === name);
  if (!p || !state.gpu.exclusive) return;
  if (toIntegrated && (p.discreteMB >= 1024 || p.util >= 20)) {
    const ok = await withMapHold(() => confirmAlert({
      title: `把 ${name} 切到核显？`,
      message: `它正在用 ${memText(p.discreteMB)} 显存、${Math.round(p.util)}% 独显，可能是游戏。切到核显后它会变得很慢。`,
      confirm: "仍然切换",
      destructive: true,
    }));
    if (!ok) return;
  }
  bridge.post({ type: "app.gpuMove", name, toIntegrated });
}

for (const zone of document.querySelectorAll(".dropzone")) {
  const accepts = () => state.gpu?.exclusive && state.dragging && state.dragging.from !== zone.dataset.target;
  zone.addEventListener("dragover", (e) => {
    if (!accepts()) return;
    e.preventDefault();
    e.dataTransfer.dropEffect = "move";
    zone.classList.add("over");
  });
  zone.addEventListener("dragleave", (e) => {
    if (!zone.contains(e.relatedTarget)) zone.classList.remove("over");
  });
  zone.addEventListener("drop", (e) => {
    zone.classList.remove("over");
    if (!accepts()) return;
    e.preventDefault();
    moveProgram(e.dataTransfer.getData("text/plain"), zone.dataset.target === "integrated");
  });
}

function programStatus(p) {
  if (p.switching) return { text: "切换中…", tone: "" };
  if (p.target && p.target !== p.gpu) {
    return p.chromium
      ? { text: `已设为${GPU_NAMES[p.target]}，但没有切过去`, tone: "tag-warn" }
      : { text: `已设为${GPU_NAMES[p.target]} · 重新打开后生效`, tone: "tag-warn" };
  }
  if (p.target) return { text: `已切到${GPU_NAMES[p.target]} · 临时`, tone: "tag-ok" };
  return null;
}

// ---------- treemap ----------
// Squarified treemap (Bruls et al. 2000) over already-shaped shares (see shapeShares).
function squarify(items, W, H) {
  const total = items.reduce((s, it) => s + it.share, 0) || 1;
  const nodes = items.map((it) => ({ it, a: (it.share / total) * W * H })).sort((a, b) => b.a - a.a);
  const out = [];
  let rect = { x: 0, y: 0, w: W, h: H };
  let row = [];
  const worst = (r, side) => {
    const s = r.reduce((a, n) => a + n.a, 0);
    const mx = Math.max(...r.map((n) => n.a));
    const mn = Math.min(...r.map((n) => n.a));
    return Math.max((side * side * mx) / (s * s), (s * s) / (side * side * mn));
  };
  const place = (r) => {
    const s = r.reduce((a, n) => a + n.a, 0);
    if (rect.w >= rect.h) {
      const cw = s / rect.h;
      let yy = rect.y;
      for (const n of r) {
        const hh = n.a / cw;
        out.push({ key: n.it.key, x: rect.x, y: yy, w: cw, h: hh });
        yy += hh;
      }
      rect = { x: rect.x + cw, y: rect.y, w: rect.w - cw, h: rect.h };
    } else {
      const rh = s / rect.w;
      let xx = rect.x;
      for (const n of r) {
        const ww = n.a / rh;
        out.push({ key: n.it.key, x: xx, y: rect.y, w: ww, h: rh });
        xx += ww;
      }
      rect = { x: rect.x, y: rect.y + rh, w: rect.w, h: rect.h - rh };
    }
  };
  let i = 0;
  while (i < nodes.length) {
    const side = Math.min(rect.w, rect.h);
    if (!row.length || worst([...row, nodes[i]], side) <= worst(row, side)) row.push(nodes[i++]);
    else {
      place(row);
      row = [];
    }
  }
  if (row.length) place(row);
  return out;
}

// Shares of the map: proportional to use, but no block below `floor` (room for a name and a button)
// and none above `cap` (one huge program, dwm or a game, must leave room for the others).
function shapeShares(values, floor, cap) {
  const n = values.length;
  const lo = Math.min(floor, 1 / n);
  const hi = Math.max(cap, 1 / n);
  const sum = values.reduce((a, b) => a + b, 0) || 1;
  let shares = values.map((v) => v / sum);
  for (let k = 0; k < 40; k++) {
    shares = shares.map((s) => Math.min(hi, Math.max(lo, s)));
    const total = shares.reduce((a, b) => a + b, 0);
    shares = shares.map((s) => s / total);
    if (shares.every((s) => s >= lo - 1e-6 && s <= hi + 1e-6)) break;
  }
  return shares;
}

// Smallest block that still shows the name and its buttons in one row, and the value under it.
const minTile = (buttons) => ({ w: 74 + buttons * 23, h: 44 });

/**
 * Layout in pixels for these items: Map key → {x, y, w, h}. Blocks are sized by use, none above the cap and
 * none smaller than a name with its buttons. When there are too many programs for that, the largest keep
 * their proportional blocks on top and the smallest share an even grid along the bottom.
 */
function layoutMap(items, W, H) {
  const n = items.length;
  if (!n || W <= 0 || H <= 0) return new Map();
  const buttons = Math.max(0, ...items.map((it) => it.actions.length));
  const min = minTile(buttons);
  const sorted = [...items].sort((a, b) => b.value - a.value);
  const done = (rects) => new Map(rects.map((r) => [r.key, r]));

  const all = treemapFitting(sorted, W, H, min);
  if (all.fits) return done(all.rects);

  // Only programs big enough to earn a proportional block of at least the minimum go on top; the rest
  // (which would all be bumped up to the same minimum anyway) go to the grid.
  const cols = Math.max(1, Math.floor(W / min.w));
  const total = sorted.reduce((s, it) => s + it.value, 0) || 1;
  const earned = sorted.filter((it) => (it.value / total) * W * H >= min.w * min.h * 1.25).length;
  for (let k = Math.max(1, Math.min(n - 1, earned)); k >= 1; k--) {
    const rest = sorted.slice(k);
    const stripH = Math.ceil(rest.length / cols) * min.h;
    if (H - stripH < min.h * 1.5) continue;
    const top = treemapFitting(sorted.slice(0, k), W, H - stripH, min);
    if (top.fits) {
      const strip = gridLayout(rest, W, stripH, min.w).map((r) => ({ ...r, y: r.y + H - stripH }));
      return done([...top.rects, ...strip]);
    }
  }
  // Very many programs: an even grid, largest first. Rows may get as short as one line (name + buttons).
  return done(gridLayout(sorted, W, H, min.w));
}

// Squarified blocks for these items in W×H, raising the floor until every block is at least `min`.
function treemapFitting(items, W, H, min) {
  const n = items.length;
  const cap = n >= 3 ? 0.36 : n === 2 ? 0.62 : 1;
  let floor = Math.min(1 / n, (min.w * min.h * 1.25) / (W * H));
  let rects = [];
  let fits = false;
  for (let attempt = 0; attempt < 40; attempt++) {
    const shares = shapeShares(items.map((it) => it.value), floor, cap);
    rects = squarify(items.map((it, i) => ({ key: it.key, share: shares[i] })), W, H);
    fits = rects.every((r) => r.w >= min.w - 0.5 && r.h >= min.h - 0.5);
    if (fits || floor >= 1 / n) break;
    floor = Math.min(1 / n, floor * 1.2);
  }
  return { rects, fits };
}

function gridLayout(items, W, H, minW) {
  const n = items.length;
  let cols = Math.max(1, Math.min(n, Math.floor(W / minW)));
  while (cols < n && H / Math.ceil(n / cols) < 24) cols++;
  const rows = Math.ceil(n / cols);
  const h = H / rows;
  return items.map((it, i) => {
    // Every cell the same size, also on a short last row: a lone small program must not look big.
    const row = Math.floor(i / cols);
    const w = W / cols;
    return { key: it.key, x: (i - row * cols) * w, y: row * h, w, h };
  });
}

const mix = (a, b, t) => a.map((v, i) => Math.round(v + (b[i] - v) * t));
// Discrete blocks: share of the program's memory sitting in shared (system) memory. 0 → green, 25 % → yellow, ≥ 50 % → red.
function sharedColor(ratio) {
  if (ratio == null) return "rgb(36, 52, 68)";
  const t = Math.min(1, ratio / 0.5);
  const c = t < 0.5 ? mix([21, 96, 58], [122, 95, 14], t / 0.5) : mix([122, 95, 14], [143, 31, 36], (t - 0.5) / 0.5);
  return `rgb(${c})`;
}
// Integrated blocks live in system memory by design: shade by how hard the program works the iGPU.
const utilColor = (util) => `rgb(${mix([24, 44, 66], [37, 99, 150], Math.min(1, (util ?? 0) / 25))})`;

// ---------- treemap: hover lock ----------
// While the pointer is anywhere on a map, its blocks keep their size and place (values still update), so a
// button never slides away from under the pointer. Leaving the map lays it out again. A confirmation opened
// from a block holds the lock too, although the dialog takes the pointer off the map.

const maps = new Map(); // element → { hover, rects, w, h, relayout }
let mapHold = 0;
const mapOf = (el) => {
  if (!maps.has(el)) maps.set(el, { hover: false, rects: new Map(), w: 0, h: 0, relayout: false });
  return maps.get(el);
};
const mapLocked = (m) => (m.hover || mapHold > 0) && m.rects.size > 0;

for (const el of [$("dgpu-procs"), $("igpu-procs")]) {
  const m = mapOf(el);
  el.addEventListener("pointerenter", () => (m.hover = true));
  el.addEventListener("pointerleave", () => {
    m.hover = false;
    if (!mapHold && state.view === "gpu") renderGpu();
  });
}

async function withMapHold(action) {
  mapHold++;
  try {
    return await action();
  } finally {
    mapHold--;
    if (!mapHold) {
      for (const [el, m] of maps) m.hover = el.matches(":hover");
      if (state.view === "gpu") renderGpu();
    }
  }
}

// Programs just ended from their block: hidden at once (the counters lag a moment) and the maps laid out
// again once, even under the pointer.
const endedAt = new Map();
function programEnded(name) {
  endedAt.set(name.toLowerCase(), Date.now());
  for (const m of maps.values()) m.relayout = true;
  renderGpu();
}
const recentlyEnded = (name) => {
  const at = endedAt.get(name.toLowerCase());
  if (at && Date.now() - at > 10000) endedAt.delete(name.toLowerCase());
  return !!at && Date.now() - at <= 10000;
};

// ---------- treemap: hover card ----------
// Details of a block, shown outside its map (below it, else above it), so it never covers this block's or
// any other block's buttons the way the system tooltip did.

const tip = document.createElement("div");
tip.className = "tile-tip";
tip.hidden = true;
document.body.appendChild(tip);
let tipTile = null;
let tipTimer;

function showTip(tile) {
  tipTile = tile;
  tip.textContent = tile._tip ?? "";
  tip.hidden = !tile._tip;
  if (tip.hidden) return;
  const r = tile.getBoundingClientRect();
  const zone = tile.parentElement.getBoundingClientRect();
  const w = tip.offsetWidth;
  const h = tip.offsetHeight;
  const gap = 6;
  const left = Math.min(Math.max(4, r.left), innerWidth - w - 4);
  const top = zone.bottom + gap + h <= innerHeight - 4 ? zone.bottom + gap : Math.max(4, zone.top - gap - h);
  tip.style.left = `${left}px`;
  tip.style.top = `${top}px`;
}
function hideTip() {
  clearTimeout(tipTimer);
  tipTile = null;
  tip.hidden = true;
}

// ---------- treemap: blocks ----------

function createTile(zone) {
  const tile = document.createElement("div");
  tile.className = "tile";
  tile.innerHTML = `
    <div class="tile-head"><span class="tile-name"></span><div class="tile-btns"></div></div>
    <div class="tile-value"></div>
    <div class="tile-sub"></div>
    <div class="tile-status"></div>
    <div class="tile-tags"></div>
    <div class="tile-shared" hidden></div>`;
  tile.addEventListener("pointerenter", () => {
    clearTimeout(tipTimer);
    tipTimer = setTimeout(() => showTip(tile), 350);
  });
  tile.addEventListener("pointerleave", hideTip);
  tile.addEventListener("dragstart", (e) => {
    hideTip();
    state.dragging = { name: tile.dataset.drag, from: zone.dataset.target };
    e.dataTransfer.setData("text/plain", tile.dataset.drag);
    e.dataTransfer.effectAllowed = "move";
    tile.classList.add("dragging");
  });
  tile.addEventListener("dragend", () => {
    state.dragging = null;
    tile.classList.remove("dragging");
    document.querySelectorAll(".dropzone.over").forEach((z) => z.classList.remove("over"));
    renderGpu();
  });
  return tile;
}

// Blocks are kept and updated in place: the map refreshes every 2 seconds and must not swap out a button
// while it is being pressed. Buttons are rebuilt only when the set of actions changes, and each click runs
// the block's latest action, not the one captured when the button was made. Every block has its buttons in
// the same place, top right, in the same style.
function updateTile(tile, item, r) {
  const size = r.h < 40 ? "tiny" : r.w < 130 || r.h < 72 ? "small" : r.w > 250 && r.h > 140 ? "big" : "";
  tile.className = `tile${size ? ` ${size}` : ""}${item.switching ? " switching" : ""}${item.gone ? " gone" : ""}`;
  Object.assign(tile.style, { left: `${r.x}px`, top: `${r.y}px`, width: `${r.w}px`, height: `${r.h}px` });
  tile.style.setProperty("--bg-tile", item.color);
  tile._tip = item.tip;
  if (tipTile === tile) showTip(tile);
  tile.draggable = !!item.drag;
  tile.dataset.drag = item.drag ?? "";
  tile.querySelector(".tile-name").textContent = item.name;
  tile.querySelector(".tile-value").textContent = item.valueText;
  tile.querySelector(".tile-sub").textContent = item.sub;
  const status = tile.querySelector(".tile-status");
  status.textContent = item.status?.text ?? "";
  status.className = `tile-status ${item.status?.tone ?? ""}`;
  status.hidden = !item.status;
  tile.querySelector(".tile-tags").innerHTML = item.protected ? `<span class="tile-tag">🔒 系统进程</span>` : "";
  const shared = tile.querySelector(".tile-shared");
  shared.hidden = !item.sharedStrip;
  if (item.sharedStrip) shared.style.height = `${Math.max(3, item.sharedStrip * 100)}%`;

  tile._actions = item.actions;
  tile.style.setProperty("--btn-space", item.actions.length ? `${item.actions.length * 23 - 4}px` : "0px");
  const signature = item.actions.map((a) => `${a.kind}:${a.label}`).join("|");
  if (tile.dataset.actions === signature) return;
  tile.dataset.actions = signature;
  tile.querySelector(".tile-btns").replaceChildren(
    ...item.actions.map((a, index) => {
      const button = document.createElement("button");
      button.className = `tbtn ${a.kind}`;
      button.textContent = a.icon;
      button.setAttribute("aria-label", `${a.label} ${item.name}`);
      button.addEventListener("click", (e) => {
        e.stopPropagation();
        hideTip();
        tile._actions[index]?.run();
      });
      return button;
    }),
  );
}

function fillMap(el, items, emptyText) {
  const m = mapOf(el);
  const W = el.clientWidth;
  const H = el.clientHeight;
  const resized = W !== m.w || H !== m.h;
  const locked = mapLocked(m) && !m.relayout && !resized;
  if (!locked) {
    m.rects = layoutMap(items, W, H);
    m.w = W;
    m.h = H;
    m.relayout = false;
  }

  const existing = new Map([...el.querySelectorAll(":scope > .tile")].map((t) => [t.dataset.key, t]));
  let waiting = 0;
  for (const item of items) {
    const r = m.rects.get(item.key);
    if (!r) {
      waiting++; // new since the layout was locked: shown once the pointer leaves
      continue;
    }
    let tile = existing.get(item.key);
    existing.delete(item.key);
    if (!tile) {
      tile = createTile(el);
      tile.dataset.key = item.key;
      el.appendChild(tile);
    }
    updateTile(tile, item, r);
  }
  // Locked: a program that quit keeps its place, greyed out and without buttons, until the pointer leaves.
  for (const [key, tile] of existing) {
    const r = m.rects.get(key);
    if (locked && r) {
      updateTile(tile, { name: tile.querySelector(".tile-name").textContent, valueText: "已退出", sub: "", actions: [], color: "#161d27", gone: true, tip: "这个程序已经退出。移开鼠标后重新排列。" }, r);
    } else {
      if (tipTile === tile) hideTip();
      tile.remove();
    }
  }

  let note = el.querySelector(":scope > .map-note");
  if (waiting) {
    if (!note) {
      note = document.createElement("div");
      note.className = "map-note";
      el.appendChild(note);
    }
    note.textContent = `另有 ${waiting} 个程序，移开鼠标后显示`;
  } else {
    note?.remove();
  }

  let empty = el.querySelector(":scope > .empty");
  if (!items.length && !el.querySelector(":scope > .tile")) {
    if (!empty) {
      empty = document.createElement("div");
      empty.className = "empty";
      el.appendChild(empty);
    }
    empty.textContent = emptyText;
  } else {
    empty?.remove();
  }
}

function mapItems(g, column) {
  const exclusive = !!g?.exclusive;
  // Per-process split between dedicated and shared memory, from the discrete adapter's top processes.
  const split = new Map();
  if (column === "discrete") {
    for (const p of adapterOf("discrete")?.processes ?? []) split.set(p.name.toLowerCase(), p);
  }
  return (g?.programs ?? [])
    .filter((p) => p.gpu === column && !recentlyEnded(p.name))
    .map((p) => {
      const mb = column === "discrete" ? p.discreteMB : p.integratedMB;
      const sp = split.get(p.name.toLowerCase());
      const ratio = sp && sp.dedicatedMB + sp.sharedMB > 0 ? sp.sharedMB / (sp.dedicatedMB + sp.sharedMB) : null;
      const actions = [];
      if (!p.protected) {
        if (exclusive) {
          actions.push(column === "discrete"
            ? { kind: "move", label: "切到核显", icon: "→", run: () => moveProgram(p.name, true) }
            : { kind: "move", label: "切到独显", icon: "←", run: () => moveProgram(p.name, false) });
        }
        actions.push({ kind: "end", label: "结束", icon: "×", run: () => endProcess(p.name, p.name) });
      }
      const sub = [`${Math.round(p.util)}%`, p.count > 1 ? `×${p.count}` : "", sp && sp.sharedMB >= 16 ? `共享 ${memShort(sp.sharedMB)}` : ""].filter(Boolean).join(" · ");
      const detail = sp ? `（专用 ${memText(sp.dedicatedMB)}，共享 ${memText(sp.sharedMB)}）` : "";
      const status = programStatus(p);
      return {
        key: p.name,
        value: Math.max(1, mb),
        name: p.name,
        valueText: memText(mb),
        sub,
        status,
        protected: p.protected,
        switching: p.switching,
        color: column === "discrete" ? sharedColor(ratio) : utilColor(p.util),
        sharedStrip: ratio != null && ratio >= 0.1 && sp.sharedMB >= 32 ? ratio : 0,
        tip: [
          `${p.name} · ${memText(mb)}${detail}`,
          `占用 ${Math.round(p.util)}% · ${p.count} 个进程`,
          status?.text ?? "",
          p.protected ? "系统进程，不能结束" : exclusive ? "× 结束 · 箭头切换显卡 · 也可以拖到另一边" : "× 结束这个程序",
        ].filter(Boolean).join("\n"),
        actions,
        drag: exclusive && !p.protected ? p.name : null,
      };
    });
}

// ---------- gpu: memory panel (also refreshed every second by "app.gpuMem") ----------
// "spilling" comes from the app (GpuMonitor.IsSpilling): dedicated ≥ 90 % and shared ≥ 512 MB.

function renderGpuMem() {
  renderTicker();
  renderOverviewGpu();
  if (state.view !== "gpu") return;
  const d = adapterOf("discrete");
  const host = $("vram");
  const q = $("q-dgpu-mem");
  if (!d || !d.dedicatedTotalMB) {
    host.className = "panel vram";
    host.innerHTML = `<div class="panel-head"><h3>独显显存</h3></div><div class="vram-top"><div class="vram-big" style="color:var(--text-3)">—</div><div class="badge b-idle">${state.gpu ? "没有检测到独显" : "正在读取"}</div></div>`;
    setQuote(q, { label: "独显显存", value: "—", unit: "GB", sub: state.gpu ? "没有检测到独显" : "—", tone: "muted" });
    return;
  }
  const used = d.dedicatedUsedMB;
  const total = d.dedicatedTotalMB;
  const shared = d.sharedUsedMB;
  const spill = !!d.spilling;
  const pct = used / total;
  const tone = spill ? "bad" : pct >= 0.9 ? "warn" : "ok";

  setQuote(q, {
    label: "独显显存", value: GB(used), unit: `/ ${GB(total)} GB`,
    sub: spill ? `溢出到内存 ${GB(shared)} GB` : `剩余 ${GB(Math.max(0, total - used))} GB`, subTone: spill ? "bad" : "",
    tone, chg: `${Math.round(pct * 100)}%`, chgDir: spill ? "up" : "",
    spark: [...recent(state.gpuHistory, "dMem", 120), used / 1024], sparkMin: 0, sparkMax: total / 1024,
  });

  const scale = Math.max(total * 1.22, total + shared * 1.15);
  const X = (mb) => `${((mb / scale) * 100).toFixed(2)}%`;
  const fill = spill
    ? "linear-gradient(90deg,#15803d,#a16207 70%,#c2410c)"
    : pct >= 0.9 ? "linear-gradient(90deg,#15803d,#a16207)" : "linear-gradient(90deg,#14532d,#15803d)";
  const programs = state.gpu?.programs ?? [];
  const top = [...programs].filter((p) => p.gpu === "discrete").sort((a, b) => b.discreteMB - a.discreteMB)[0];
  const hog = [...(d.processes ?? [])].sort((a, b) => b.sharedMB - a.sharedMB)[0];
  let ticks = "";
  const step = scale > 12 * 1024 ? 2 : 1;
  for (let g = 0; g * 1024 <= scale; g += step) ticks += `<span style="left:${X(g * 1024)}">${g}G</span>`;
  const sharedWide = (shared / scale) * 100 > 7;

  host.className = `panel vram${spill ? " spill" : ""}`;
  host.innerHTML = `
    <div class="panel-head"><h3>独显显存 · ${esc(d.name)}</h3><span class="sp"></span><span class="muted-s">每秒刷新 · 溢出判定：专用 ≥ 90% 且共享 ≥ 512 MB</span></div>
    <div class="vram-top">
      <div class="vram-big">${GB(used)}<span class="of">/ ${GB(total)} GB 专用</span></div>
      <div class="vram-pct t-${tone}">${Math.round(pct * 100)}%</div>
      <div class="badge b-${tone}">${spill ? "溢出" : pct >= 0.9 ? "接近满" : "正常"}</div>
      ${spill
        ? `<div class="vram-over"><div class="big">超出 ${GB(shared)}<small> GB</small></div>
             <div class="why">专用显存满了，Windows 正把 ${GB(shared)} GB 放进系统内存 —— 会掉帧、卡顿</div></div>`
        : `<div class="vram-over calm"><div class="big">还剩 ${GB(Math.max(0, total - used))} GB</div>
             <div class="why">共享内存 ${memText(shared)} 是正常缓冲，不算溢出</div></div>`}
    </div>
    <div class="bar-wrap">
      <div class="bar">
        <div class="fill" style="width:${X(used)};background:${fill}"><span>已用 ${GB(used)} GB</span></div>
        <div class="shared${spill ? " over" : ""}" style="left:${X(total)};width:${X(shared)}">${spill ? `<span>+${GB(shared)} GB 在内存里</span>` : sharedWide ? `<span>共享 ${memShort(shared)}</span>` : ""}</div>
      </div>
      <div class="th90" style="left:${X(total * 0.9)}" title="90%"></div>
      <div class="cap" style="left:${X(total)}"><span>专用显存容量 ${GB(total)} GB ▾</span></div>
    </div>
    <div class="ticks">${ticks}</div>
    <div class="vram-note">
      ${top ? `<span>占用最多：<b>${esc(top.name)} ${memText(top.discreteMB)}</b></span>` : ""}
      ${hog && hog.sharedMB >= 16 ? `<span>放在共享内存最多：<b class="${spill ? "t-bad" : ""}">${esc(hog.name)} ${memText(hog.sharedMB)}</b>（占它的 ${Math.round((hog.sharedMB / Math.max(1, hog.dedicatedMB + hog.sharedMB)) * 100)}%）</span>` : ""}
      <span style="margin-left:auto">黄色虚线 = 90%</span>
    </div>`;
}

function renderGpu() {
  const g = state.gpu;
  const d = adapterOf("discrete");
  const i = adapterOf("integrated");
  const s = state.status;

  gpuModeSeg.set(g ? (g.exclusive ? "on" : "off") : null);
  gpuModeSeg.disable(!g);
  gpuModeSeg.busy(false);
  renderOverviewGpu();
  if (state.view !== "gpu") return;

  const temp = s?.gpuTempC != null ? `${Math.round(s.gpuTempC)}°C` : null;
  const power = s?.gpuPowerW != null ? `${Math.round(s.gpuPowerW)} W` : null;
  setQuote($("q-dgpu-util"), d
    ? { label: "独显占用", value: Math.round(d.util), unit: "%", sub: [temp, power].filter(Boolean).join(" · ") || "独显休眠中", tone: d.util >= 95 ? "warn" : "info", spark: recent(state.gpuHistory, "dUtil", 120), sparkMin: 0, sparkMax: 100 }
    : { label: "独显占用", value: "—", unit: "%", sub: g ? "没有检测到独显" : "—", tone: "muted" });
  setQuote($("q-igpu-util"), i
    ? { label: "核显占用", value: Math.round(i.util), unit: "%", sub: i.name, tone: "info", spark: recent(state.gpuHistory, "iUtil", 120), sparkColor: COLORS.cyan, sparkMin: 0, sparkMax: 100 }
    : { label: "核显占用", value: "—", unit: "%", sub: g ? "没有检测到核显" : "—", tone: "muted" });
  setQuote($("q-igpu-mem"), i
    ? { label: "核显内存", value: GB(i.sharedUsedMB + i.dedicatedUsedMB), unit: "GB", sub: "使用系统内存", tone: "info", spark: recent(state.gpuHistory, "iMem", 120), sparkColor: COLORS.cyan }
    : { label: "核显内存", value: "—", unit: "GB", sub: "—", tone: "muted" });
  renderGpuMem();

  $("dgpu-procs-header").textContent = d ? `${d.name.replace(/^NVIDIA GeForce /, "")} · 面积 = 占用量` : "面积 = 占用量";
  $("igpu-procs-header").textContent = i ? `${i.name.replace(/^Intel\(R\) /, "")} · 深浅 = 核显占用率` : "深浅 = 核显占用率";

  // The footer is filled before the maps are measured: a wrapped line would otherwise shrink the map under the blocks.
  const waiting = (g?.programs ?? []).filter((p) => p.target && p.target !== p.gpu && !p.switching && !p.chromium).map((p) => p.name);
  const footer = $("gpu-footer");
  footer.className = `foot${waiting.length ? " warn" : ""}`;
  footer.textContent = !g
    ? "正在读取显卡信息。"
    : waiting.length
      ? `${waiting.join("、")} 要重新打开才会切换到新的显卡。`
      : g.exclusive
        ? "独显独占已开启：拖到另一边或点箭头切换显卡；Edge、Steam 这类几秒切过去，其他要重新打开。关闭或重启后全部恢复。"
        : "打开「独显独占」后可以把方块拖到另一边切换显卡。🔒 系统进程不能结束、不能切换。";

  // Moving blocks while one is being dragged would cancel the drag; dragend redraws.
  if (!state.dragging) {
    fillMap($("dgpu-procs"), d ? mapItems(g, "discrete") : [], !g ? "正在读取显卡信息。" : d ? "没有程序在用独显。" : "没有检测到独显。");
    fillMap($("igpu-procs"), i ? mapItems(g, "integrated") : [], !g ? "正在读取显卡信息。" : i ? "没有程序在用核显。" : "没有检测到核显。");
  }
  drawGpuCharts();
}

// Maps are laid out in pixels: redo them when the window changes size.
let mapResizeQueued = false;
const mapResize = new ResizeObserver(() => {
  if (mapResizeQueued) return;
  mapResizeQueued = true;
  requestAnimationFrame(() => {
    mapResizeQueued = false;
    if (state.view === "gpu") renderGpu();
  });
});
mapResize.observe($("dgpu-procs"));
mapResize.observe($("igpu-procs"));

// ---------- navigation ----------

function showView(view) {
  state.view = view;
  save("view", view);
  nav.set(view);
  for (const name of ["overview", "curve", "gpu", "settings"]) $(`view-${name}`).hidden = name !== view;
  $("curve-actions").hidden = !(state.dirty && view === "curve");
  render();
  if (view === "curve") renderCurve(true);
}

function render() {
  renderOverview();
  renderOverviewGpu();
  drawCharts();
  renderSettings();
  if (state.view === "curve") renderCurve();
  if (state.view === "gpu") renderGpu();
}

// ---------- messages ----------

function pointFromStatus(s) {
  return {
    t: Date.parse(s.time),
    cpu: s.cpuTempC,
    gpu: s.gpuTempC,
    target: s.targetRpm,
    fan: s.fan1Rpm == null && s.fan2Rpm == null ? null : Math.max(s.fan1Rpm ?? 0, s.fan2Rpm ?? 0),
    power: s.cpuPowerW == null ? null : s.cpuPowerW + (s.gpuPowerW ?? 0),
  };
}

bridge.on((message) => {
  switch (message.type) {
    case "connection":
      state.connected = message.connected;
      state.connectionError = message.error;
      if (!message.connected) state.status = null;
      render();
      break;
    case "status": {
      state.status = message.data;
      const point = pointFromStatus(message.data);
      const last = state.history[state.history.length - 1];
      if (!last || point.t - last.t >= 1000) {
        state.history.push(point);
        if (state.history.length > 700) state.history.shift();
      }
      renderOverview();
      drawCharts();
      if (state.view === "settings") renderSettings();
      if (state.view === "curve" && editor.model) {
        editor.model.live = curveModel().live;
        editor.draw();
        updateReadout();
      }
      break;
    }
    case "history":
      state.history = (message.data ?? []).map((p) => ({
        t: p.t, cpu: p.cpu, gpu: p.gpu, target: p.target, fan: p.fan,
        power: p.cpuW == null ? null : p.cpuW + (p.gpuW ?? 0),
      }));
      drawCharts();
      break;
    case "config":
      state.config = message.data;
      if (!state.dirty) state.draft = clone(message.data.policy);
      render();
      break;
    case "result": {
      const entry = pending.get(message.id);
      if (!entry) {
        if (message.ok === false && message.id < 0) toast(message.error, true);
        break;
      }
      pending.delete(message.id);
      if (message.ok) entry.resolve(message.data ?? null);
      else entry.reject(new Error(message.error || "操作没有完成。"));
      break;
    }
    case "app.settings":
      state.app = message.data;
      renderSettings();
      break;
    case "app.gpu":
      state.gpu = message.data;
      pushGpuHistory();
      renderGpu();
      renderTicker();
      break;
    case "app.gpuMem": {
      const d = adapterOf("discrete");
      if (d) {
        Object.assign(d, message.data);
        renderGpuMem();
      }
      break;
    }
    case "app.showView":
      showView(message.view);
      break;
    case "app.gpuChanged":
      toast(`${message.title}。${message.detail}`);
      break;
    case "app.processEnded":
      toast(message.text, !message.ok);
      // Lay the maps out again right away, even under the pointer; a program that ended cleanly is hidden at once.
      if (message.ok && message.name) programEnded(message.name);
      else {
        for (const m of maps.values()) m.relayout = true;
        renderGpu();
      }
      break;
    case "app.error":
      toast(message.error, true);
      break;
  }
});

curveSeg.set(state.curveKind);
range.set(String(state.range));
setLegends();
showView(["overview", "curve", "gpu", "settings"].includes(state.view) ? state.view : "overview");
bridge.post({ type: "app.ready" });
