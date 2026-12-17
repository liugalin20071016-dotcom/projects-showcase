// Small canvas line chart for live telemetry: one y-axis, recessive grid, hover crosshair.

export function cssVar(name) {
  return getComputedStyle(document.documentElement).getPropertyValue(name).trim();
}

export function sizeCanvas(canvas) {
  const ratio = window.devicePixelRatio || 1;
  const rect = canvas.getBoundingClientRect();
  const width = Math.max(1, Math.round(rect.width * ratio));
  const height = Math.max(1, Math.round(rect.height * ratio));
  if (canvas.width !== width || canvas.height !== height) {
    canvas.width = width;
    canvas.height = height;
  }
  const ctx = canvas.getContext("2d");
  ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
  return { ctx, width: rect.width, height: rect.height };
}

export class LiveChart {
  /**
   * @param {HTMLCanvasElement} canvas
   * @param {{series: {key: string, label: string, color: string, dash?: number[]}[],
   *          min: number, max: number, step: number, unit: string, format?: (v: number) => string}} options
   */
  constructor(canvas, options) {
    this.canvas = canvas;
    this.options = options;
    this.points = [];
    this.windowSec = 300;
    this.hoverX = null;
    this.tip = document.createElement("div");
    this.tip.className = "chart-tip";
    this.tip.hidden = true;
    canvas.parentElement.appendChild(this.tip);
    canvas.addEventListener("pointermove", (e) => {
      this.hoverX = e.offsetX;
      this.draw();
    });
    canvas.addEventListener("pointerleave", () => {
      this.hoverX = null;
      this.tip.hidden = true;
      this.draw();
    });
    new ResizeObserver(() => this.draw()).observe(canvas);
  }

  setData(points, windowSec) {
    this.points = points;
    this.windowSec = windowSec;
    this.draw();
  }

  draw() {
    const { ctx, width, height } = sizeCanvas(this.canvas);
    const o = this.options;
    const pad = { left: 40, right: 8, top: 8, bottom: 22 };
    const plotW = width - pad.left - pad.right;
    const plotH = height - pad.top - pad.bottom;
    const now = this.points.length ? this.points[this.points.length - 1].t : Date.now();
    const start = now - this.windowSec * 1000;
    const x = (t) => pad.left + ((t - start) / (this.windowSec * 1000)) * plotW;
    const y = (v) => pad.top + (1 - (v - o.min) / (o.max - o.min)) * plotH;

    ctx.clearRect(0, 0, width, height);
    const muted = cssVar("--label-2");
    const font = `400 10px ${cssVar("--font-mono")}`;
    ctx.font = font;
    ctx.textBaseline = "middle";

    // Horizontal grid and y labels.
    ctx.lineWidth = 1;
    ctx.strokeStyle = cssVar("--separator");
    ctx.fillStyle = muted;
    ctx.textAlign = "right";
    // Short charts keep every grid line readable by skipping steps: at least ~16 px between labels.
    const every = Math.max(1, Math.ceil(16 / ((plotH * o.step) / (o.max - o.min))));
    for (let i = 0, v = o.min; v <= o.max + 0.001; i++, v += o.step) {
      if (i % every) continue;
      const yy = Math.round(y(v)) + 0.5;
      ctx.beginPath();
      ctx.moveTo(pad.left, yy);
      ctx.lineTo(width - pad.right, yy);
      ctx.stroke();
      ctx.fillText(o.format ? o.format(v) : String(v), pad.left - 8, yy);
    }

    // Time labels.
    ctx.textAlign = "center";
    ctx.textBaseline = "alphabetic";
    const minutes = this.windowSec / 60;
    const ticks = minutes <= 1 ? [60, 45, 30, 15, 0] : minutes <= 5 ? [300, 240, 180, 120, 60, 0] : [600, 480, 360, 240, 120, 0];
    // Narrow charts label every other tick so the times never run into each other.
    const sparse = plotW / (ticks.length - 1) < 64;
    for (const [index, s] of ticks.entries()) {
      if (sparse && index % 2 && s !== 0) continue;
      const label = s === 0 ? "现在" : s < 60 ? `${s} 秒` : `${s / 60} 分钟`;
      const xx = x(now - s * 1000);
      ctx.textAlign = s === 0 ? "right" : s === ticks[0] ? "left" : "center";
      ctx.fillText(label, s === ticks[0] ? Math.max(pad.left, xx) : xx, height - 4);
    }

    // Threshold lines (emergency temperatures, memory capacity…), labelled at the right end.
    for (const h of o.hlines ?? []) {
      if (h.value == null || h.value < o.min || h.value > o.max) continue;
      const yy = Math.round(y(h.value)) + 0.5;
      ctx.strokeStyle = h.color;
      ctx.globalAlpha = 0.8;
      ctx.setLineDash([4, 3]);
      ctx.beginPath();
      ctx.moveTo(pad.left, yy);
      ctx.lineTo(width - pad.right, yy);
      ctx.stroke();
      ctx.setLineDash([]);
      ctx.globalAlpha = 1;
      if (h.label) {
        ctx.fillStyle = h.color;
        ctx.textAlign = "right";
        ctx.textBaseline = "bottom";
        ctx.fillText(h.label, width - pad.right - 2, yy - 2);
      }
    }

    const visible = this.points.filter((p) => p.t >= start - 2000);
    ctx.save();
    ctx.beginPath();
    ctx.rect(pad.left, pad.top - 4, plotW + 4, plotH + 8);
    ctx.clip();
    // Soft area under the series that ask for it, drawn first so every line stays on top.
    for (const s of o.series.filter((x) => x.area)) {
      let run = [];
      const flush = () => {
        if (run.length > 1) {
          ctx.beginPath();
          ctx.moveTo(run[0][0], y(o.min));
          run.forEach(([px, py]) => ctx.lineTo(px, py));
          ctx.lineTo(run[run.length - 1][0], y(o.min));
          ctx.closePath();
          ctx.fillStyle = s.color;
          ctx.globalAlpha = 0.13;
          ctx.fill();
          ctx.globalAlpha = 1;
        }
        run = [];
      };
      for (const p of visible) {
        const v = p[s.key];
        if (v == null) flush();
        else run.push([x(p.t), y(Math.min(o.max, Math.max(o.min, v)))]);
      }
      flush();
    }
    for (const s of o.series) {
      ctx.strokeStyle = s.color;
      ctx.lineWidth = 2;
      ctx.lineJoin = "round";
      ctx.lineCap = "round";
      ctx.setLineDash(s.dash || []);
      ctx.beginPath();
      let drawing = false;
      let last = null;
      for (const p of visible) {
        const v = p[s.key];
        if (v == null) {
          drawing = false;
          continue;
        }
        const px = x(p.t);
        const py = y(Math.min(o.max, Math.max(o.min, v)));
        if (!drawing) {
          ctx.moveTo(px, py);
          drawing = true;
        } else {
          ctx.lineTo(px, py);
        }
        last = { px, py };
      }
      ctx.stroke();
      ctx.setLineDash([]);
      if (last && !s.dash) {
        ctx.fillStyle = cssVar("--bg-elevated");
        ctx.beginPath();
        ctx.arc(last.px, last.py, 5, 0, Math.PI * 2);
        ctx.fill();
        ctx.fillStyle = s.color;
        ctx.beginPath();
        ctx.arc(last.px, last.py, 3.5, 0, Math.PI * 2);
        ctx.fill();
      }
    }
    ctx.restore();

    this.drawHover(ctx, visible, x, y, pad, plotH);
  }

  drawHover(ctx, visible, x, y, pad, plotH) {
    if (this.hoverX == null || !visible.length || this.hoverX < pad.left) {
      this.tip.hidden = true;
      return;
    }
    let best = visible[0];
    for (const p of visible) {
      if (Math.abs(x(p.t) - this.hoverX) < Math.abs(x(best.t) - this.hoverX)) best = p;
    }
    const bx = Math.round(x(best.t)) + 0.5;
    ctx.strokeStyle = cssVar("--label-3");
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(bx, pad.top);
    ctx.lineTo(bx, pad.top + plotH);
    ctx.stroke();

    const o = this.options;
    const time = new Date(best.t).toLocaleTimeString("zh-CN", { hour12: false });
    const rows = o.series
      .map((s) => {
        const v = best[s.key];
        return `<div class="tip-row"><span>${s.label}</span><span>${v == null ? "—" : (o.format ? o.format(v) : Math.round(v)) + " " + o.unit}</span></div>`;
      })
      .join("");
    this.tip.innerHTML = `<div class="tip-time">${time}</div>${rows}`;
    this.tip.hidden = false;
    const tipW = this.tip.offsetWidth;
    const left = bx + 12 + tipW > this.canvas.clientWidth ? bx - 12 - tipW : bx + 12;
    this.tip.style.left = `${left}px`;
  }
}
