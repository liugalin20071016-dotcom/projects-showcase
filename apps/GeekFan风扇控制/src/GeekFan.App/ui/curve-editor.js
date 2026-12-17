// Interactive curve editor: drag points, double-click to add or remove, arrow keys for fine steps.
import { cssVar, sizeCanvas } from "./charts.js";

const fmt = new Intl.NumberFormat("zh-CN");

export function evaluateCurve(points, x) {
  if (!points.length || x == null) return null;
  if (x <= points[0].x) return points[0].rpm;
  const last = points[points.length - 1];
  if (x >= last.x) return last.rpm;
  for (let i = 0; i < points.length - 1; i++) {
    const a = points[i];
    const b = points[i + 1];
    if (x >= a.x && x <= b.x) return a.rpm + ((b.rpm - a.rpm) * (x - a.x)) / (b.x - a.x);
  }
  return last.rpm;
}

export class CurveEditor {
  constructor(container, canvas, { onChange, onSelect }) {
    this.container = container;
    this.canvas = canvas;
    this.onChange = onChange;
    this.onSelect = onSelect;
    this.model = null;
    this.selected = -1;
    this.dragging = false;
    this.hover = -1;

    canvas.addEventListener("pointerdown", (e) => this.pointerDown(e));
    canvas.addEventListener("pointermove", (e) => this.pointerMove(e));
    canvas.addEventListener("pointerup", (e) => this.pointerUp(e));
    canvas.addEventListener("dblclick", (e) => this.doubleClick(e));
    container.addEventListener("keydown", (e) => this.keyDown(e));
    new ResizeObserver(() => this.draw()).observe(canvas);
  }

  /** model: { kind: "temp"|"power", points, others: [{points, color}], color, minRpm, maxRpm, live, minPoints } */
  set(model, resetSelection = false) {
    this.model = model;
    if (resetSelection || this.selected >= model.points.length) this.selected = -1;
    this.draw();
    this.onSelect?.(this.selected);
  }

  get domain() {
    return this.model.kind === "power" ? { x0: 0, x1: 200, xStep: 25, xSnap: 5, unit: "W" } : { x0: 25, x1: 105, xStep: 10, xSnap: 1, unit: "°C" };
  }

  layout() {
    const { width, height } = this.canvas.getBoundingClientRect();
    const pad = { left: 52, right: 16, top: 14, bottom: 28 };
    const d = this.domain;
    const y0 = 1000;
    const y1 = Math.max(6000, Math.ceil((this.model.maxRpm + 300) / 1000) * 1000);
    const w = width - pad.left - pad.right;
    const h = height - pad.top - pad.bottom;
    return {
      pad, width, height, w, h, d, y0, y1,
      x: (v) => pad.left + ((v - d.x0) / (d.x1 - d.x0)) * w,
      y: (v) => pad.top + (1 - (v - y0) / (y1 - y0)) * h,
      vx: (px) => d.x0 + ((px - pad.left) / w) * (d.x1 - d.x0),
      vy: (py) => y0 + (1 - (py - pad.top) / h) * (y1 - y0),
    };
  }

  draw() {
    if (!this.model) return;
    const { ctx } = sizeCanvas(this.canvas);
    const L = this.layout();
    const m = this.model;
    const muted = cssVar("--label-2");
    const faint = cssVar("--label-3");
    ctx.clearRect(0, 0, L.width, L.height);
    ctx.font = `400 12px ${cssVar("--font-mono")}`;

    // Grid.
    ctx.strokeStyle = cssVar("--separator");
    ctx.lineWidth = 1;
    ctx.fillStyle = muted;
    ctx.textAlign = "right";
    ctx.textBaseline = "middle";
    for (let v = L.y0; v <= L.y1; v += 1000) {
      const yy = Math.round(L.y(v)) + 0.5;
      ctx.beginPath();
      ctx.moveTo(L.pad.left, yy);
      ctx.lineTo(L.width - L.pad.right, yy);
      ctx.stroke();
      ctx.fillText(fmt.format(v), L.pad.left - 10, yy);
    }
    ctx.textAlign = "center";
    ctx.textBaseline = "alphabetic";
    for (let v = Math.ceil(L.d.x0 / L.d.xStep) * L.d.xStep; v <= L.d.x1; v += L.d.xStep) {
      ctx.fillText(`${v}${L.d.unit}`, L.x(v), L.height - 6);
    }

    // Speed limits.
    ctx.setLineDash([4, 4]);
    ctx.strokeStyle = faint;
    ctx.fillStyle = muted;
    // Curves start low on the left and end high on the right, so each label sits where its line is free.
    for (const [value, label, align] of [[m.minRpm, "最低", "right"], [m.maxRpm, "最高", "left"]]) {
      const yy = Math.round(L.y(value)) + 0.5;
      ctx.beginPath();
      ctx.moveTo(L.pad.left, yy);
      ctx.lineTo(L.width - L.pad.right, yy);
      ctx.stroke();
      ctx.textAlign = align;
      const tx = align === "left" ? L.pad.left + 6 : L.width - L.pad.right - 6;
      ctx.fillText(`${label} ${fmt.format(value)}`, tx, align === "left" ? yy - 6 : yy + 14);
    }
    ctx.setLineDash([]);

    // Context curves.
    for (const other of m.others) this.drawLine(ctx, L, other.points, faint, [5, 5], false);

    // Power curve: nothing below the first point.
    if (m.kind === "power" && m.points.length) {
      const fx = Math.round(L.x(m.points[0].x)) + 0.5;
      ctx.setLineDash([2, 4]);
      ctx.strokeStyle = faint;
      ctx.beginPath();
      ctx.moveTo(fx, L.pad.top);
      ctx.lineTo(fx, L.pad.top + L.h);
      ctx.stroke();
      ctx.setLineDash([]);
      const text = "低于此功耗不介入";
      const tw = ctx.measureText(text).width;
      const ty = L.pad.top + L.h * 0.45;
      ctx.fillStyle = cssVar("--bg-elevated");
      ctx.fillRect(fx - 10 - tw - 4, ty - 12, tw + 8, 18);
      ctx.fillStyle = muted;
      ctx.textAlign = "right";
      ctx.fillText(text, fx - 10, ty);
    }

    // Active curve with a soft fill.
    const color = m.color;
    this.drawLine(ctx, L, m.points, color, [], true);

    // Live operating point.
    if (m.live?.x != null) {
      const lx = Math.min(L.d.x1, Math.max(L.d.x0, m.live.x));
      const rpm = m.kind === "power" && m.points.length && m.live.x < m.points[0].x ? null : evaluateCurve(m.points, lx);
      const px = Math.round(L.x(lx)) + 0.5;
      ctx.strokeStyle = faint;
      ctx.setLineDash([2, 3]);
      ctx.beginPath();
      ctx.moveTo(px, L.pad.top);
      ctx.lineTo(px, L.pad.top + L.h);
      ctx.stroke();
      ctx.setLineDash([]);
      ctx.fillStyle = muted;
      ctx.textAlign = px > L.width - 120 ? "right" : "left";
      ctx.fillText(`当前 ${Math.round(m.live.x)}${L.d.unit}`, px + (ctx.textAlign === "left" ? 6 : -6), L.pad.top + L.h - 6);
      if (rpm != null) {
        const py = L.y(rpm);
        ctx.fillStyle = color;
        ctx.globalAlpha = 0.18;
        ctx.beginPath();
        ctx.arc(px, py, 10, 0, Math.PI * 2);
        ctx.fill();
        ctx.globalAlpha = 1;
        ctx.beginPath();
        ctx.arc(px, py, 4, 0, Math.PI * 2);
        ctx.fill();
      }
    }

    // Handles.
    const surface = cssVar("--bg-elevated");
    m.points.forEach((p, i) => {
      const px = L.x(p.x);
      const py = L.y(p.rpm);
      const active = i === this.selected;
      const hovered = i === this.hover;
      if (active || hovered) {
        ctx.fillStyle = color;
        ctx.globalAlpha = 0.16;
        ctx.beginPath();
        ctx.arc(px, py, 13, 0, Math.PI * 2);
        ctx.fill();
        ctx.globalAlpha = 1;
      }
      ctx.fillStyle = active ? color : surface;
      ctx.strokeStyle = active ? surface : color;
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(px, py, active ? 6.5 : 5.5, 0, Math.PI * 2);
      ctx.fill();
      ctx.stroke();
    });
  }

  drawLine(ctx, L, points, color, dash, fill) {
    if (!points.length) return;
    const coords = points.map((p) => [L.x(p.x), L.y(p.rpm)]);
    const firstX = this.model.kind === "power" ? coords[0][0] : L.pad.left;
    const lastX = L.width - L.pad.right;
    ctx.save();
    if (fill) {
      ctx.beginPath();
      ctx.moveTo(firstX, L.pad.top + L.h);
      ctx.lineTo(firstX, coords[0][1]);
      coords.forEach(([px, py]) => ctx.lineTo(px, py));
      ctx.lineTo(lastX, coords[coords.length - 1][1]);
      ctx.lineTo(lastX, L.pad.top + L.h);
      ctx.closePath();
      ctx.fillStyle = color;
      ctx.globalAlpha = 0.1;
      ctx.fill();
      ctx.globalAlpha = 1;
    }
    ctx.strokeStyle = color;
    ctx.lineWidth = 2;
    ctx.lineJoin = "round";
    ctx.lineCap = "round";
    ctx.setLineDash(dash);
    ctx.beginPath();
    ctx.moveTo(firstX, coords[0][1]);
    coords.forEach(([px, py]) => ctx.lineTo(px, py));
    ctx.lineTo(lastX, coords[coords.length - 1][1]);
    ctx.stroke();
    ctx.restore();
  }

  hit(e) {
    const L = this.layout();
    let best = -1;
    let bestDistance = 14;
    this.model.points.forEach((p, i) => {
      const d = Math.hypot(L.x(p.x) - e.offsetX, L.y(p.rpm) - e.offsetY);
      if (d < bestDistance) {
        best = i;
        bestDistance = d;
      }
    });
    return best;
  }

  pointerDown(e) {
    if (!this.model) return;
    const index = this.hit(e);
    this.select(index);
    if (index >= 0) {
      this.dragging = true;
      this.canvas.setPointerCapture(e.pointerId);
      this.canvas.style.cursor = "grabbing";
    }
  }

  pointerMove(e) {
    if (!this.model) return;
    if (!this.dragging) {
      const index = this.hit(e);
      if (index !== this.hover) {
        this.hover = index;
        this.canvas.style.cursor = index >= 0 ? "grab" : "default";
        this.draw();
      }
      return;
    }
    const L = this.layout();
    this.moveSelected(L.vx(e.offsetX), L.vy(e.offsetY), false);
  }

  pointerUp(e) {
    if (!this.dragging) return;
    this.dragging = false;
    this.canvas.releasePointerCapture(e.pointerId);
    this.canvas.style.cursor = this.hit(e) >= 0 ? "grab" : "default";
    this.onChange?.(this.model.points, true);
  }

  doubleClick(e) {
    if (!this.model) return;
    const m = this.model;
    const index = this.hit(e);
    if (index >= 0) {
      if (m.points.length > m.minPoints) {
        m.points.splice(index, 1);
        this.select(-1);
        this.onChange?.(m.points, true);
      }
      return;
    }
    const L = this.layout();
    const x = Math.round(L.vx(e.offsetX) / L.d.xSnap) * L.d.xSnap;
    if (x < L.d.x0 || x > L.d.x1 || m.points.some((p) => Math.abs(p.x - x) < L.d.xSnap) || m.points.length >= 20) return;
    const rpm = this.snapRpm(evaluateCurve(m.points, x) ?? m.minRpm);
    m.points.push({ x, rpm });
    m.points.sort((a, b) => a.x - b.x);
    this.select(m.points.findIndex((p) => p.x === x));
    this.onChange?.(m.points, true);
  }

  keyDown(e) {
    if (this.selected < 0 || !this.model) return;
    const p = this.model.points[this.selected];
    const big = e.shiftKey ? 5 : 1;
    const step = this.domain.xSnap * big;
    const moves = {
      ArrowUp: [p.x, p.rpm + 100 * big],
      ArrowDown: [p.x, p.rpm - 100 * big],
      ArrowLeft: [p.x - step, p.rpm],
      ArrowRight: [p.x + step, p.rpm],
    };
    if (e.key === "Escape") {
      this.select(-1);
      return;
    }
    if (!(e.key in moves)) return;
    e.preventDefault();
    this.moveSelected(...moves[e.key], true);
  }

  moveSelected(rawX, rawRpm, commit) {
    const m = this.model;
    const i = this.selected;
    const prev = m.points[i - 1];
    const next = m.points[i + 1];
    const snap = this.domain.xSnap;
    const minX = prev ? prev.x + snap : this.domain.x0;
    const maxX = next ? next.x - snap : this.domain.x1;
    const x = Math.min(maxX, Math.max(minX, Math.round(rawX / snap) * snap));
    const lowRpm = Math.max(m.minRpm, prev ? prev.rpm : m.minRpm);
    const highRpm = Math.min(m.maxRpm, next ? next.rpm : m.maxRpm);
    const rpm = Math.min(highRpm, Math.max(lowRpm, this.snapRpm(rawRpm)));
    m.points[i] = { x, rpm };
    this.draw();
    this.onSelect?.(i);
    this.onChange?.(m.points, commit);
  }

  select(index) {
    this.selected = index;
    this.draw();
    this.onSelect?.(index);
  }

  snapRpm(rpm) {
    return Math.round(rpm / 100) * 100;
  }
}
