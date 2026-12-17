// SIMULATED DEVICE - not hardware. Implements the device side of the protocol in
// TypeScript so the configurator can be developed and demonstrated without a pedal.
// The UI labels it clearly as a simulation; its battery etc. are fixed fake values.
import { getLe32, putLe16, putLe32 } from '../protocol/bytes';
import { CfgErr, decodeConfig, defaultConfig, encodeConfig, PedalConfig } from '../protocol/config';
import { Cmd, CONFIRM_MAGIC, CP_RESP, CpFrame, decodeFrame, encodeFrame, makeChunks, Reassembler, Status, TARGET_PEDAL, TARGET_SELF } from '../protocol/cp';
import { crc32 } from '../protocol/crc';
import type { ReportPipe } from './types';

export interface MockOptions {
  role: 'pedal' | 'receiver';
  /** ms per USB round trip */
  latencyMs?: number;
  /** receiver: pedal answers only after this long (simulates poll interval) */
  pedalWakeMs?: number;
  paired?: boolean;
  pedalOff?: boolean;
  forwardTimeoutMs?: number;
}

export class MockPedalState {
  cfg: PedalConfig = defaultConfig();
  presses = 0;
  last: { txn: number; crc: number; rev: number } | null = null;
  failStorage = false;
}

export class MockPipe implements ReportPipe {
  readonly simulated = true;
  readonly label: string;
  readonly pedal = new MockPedalState();
  private reasm = new Reassembler();
  private cbs: ((r: Uint8Array) => void)[] = [];
  private forwarding = false;
  private wakeWaiters: (() => void)[] = [];
  opts: Required<MockOptions>;

  constructor(o: MockOptions) {
    this.opts = { latencyMs: 15, pedalWakeMs: 800, paired: true, pedalOff: false, forwardTimeoutMs: 30000, ...o };
    this.label = o.role === 'receiver' ? '模拟接收器 + 模拟踏板' : '模拟踏板（USB）';
  }

  /** UI button "踩一下踏板": wakes the simulated pedal immediately */
  pressPedal() {
    this.pedal.presses++;
    const w = this.wakeWaiters;
    this.wakeWaiters = [];
    w.forEach((f) => f());
  }

  onReport(cb: (r: Uint8Array) => void) {
    this.cbs.push(cb);
  }
  onDisconnect() {}
  async close() {}

  async send(report: Uint8Array): Promise<void> {
    if (this.reasm.push(report) !== 'done') return;
    const raw = this.reasm.frame();
    const d = decodeFrame(raw);
    if (!d.ok) {
      if (raw.length >= 9 && raw[0] === 0xc5) this.reply({ cmd: raw[2], target: raw[3], txn: raw[4] | (raw[5] << 8), status: 0, payload: new Uint8Array() }, d.error);
      return;
    }
    const f = d.frame;
    if (f.cmd & CP_RESP) return;
    if (this.opts.role === 'pedal' || f.target === TARGET_SELF) {
      if (this.opts.role === 'receiver') this.receiverSelf(f);
      else this.reply(f, ...this.pedalHandle(f, false));
      return;
    }
    if (f.target !== TARGET_PEDAL) return this.reply(f, Status.Param);
    if (!this.opts.paired) return this.reply(f, Status.NotPaired);
    if (this.forwarding) return this.reply(f, Status.Busy);
    this.forwarding = true;
    const timeout = setTimeout(() => {
      this.forwarding = false;
      this.reply(f, Status.PedalTimeout);
    }, this.opts.forwardTimeoutMs);
    if (this.opts.pedalOff) return;
    const answer = () => {
      if (!this.forwarding) return;
      clearTimeout(timeout);
      this.forwarding = false;
      this.reply(f, ...this.pedalHandle(f, true));
    };
    const t = setTimeout(answer, this.opts.pedalWakeMs);
    this.wakeWaiters.push(() => {
      clearTimeout(t);
      setTimeout(answer, 100);
    });
  }

  private reply(req: CpFrame, status: number, payload: Uint8Array = new Uint8Array()) {
    const frame = encodeFrame({ cmd: req.cmd | CP_RESP, target: req.target, txn: req.txn, status, payload });
    setTimeout(() => makeChunks(frame).forEach((c) => this.cbs.forEach((cb) => cb(c))), this.opts.latencyMs);
  }

  private hello(role: number): Uint8Array {
    const b = new Uint8Array(32);
    b[0] = 1;
    b[1] = role;
    putLe16(b, 2, role === 1 ? 0x1f : 0x25);
    b[4] = 0; b[5] = 9; b[6] = 0;
    b[7] = role === 1 ? 1 : 3;
    putLe32(b, 8, role === 1 ? 0xa1b2c3d4 : 0x0d0d0001);
    b[12] = 1;
    b[13] = role === 1 ? 0 : 0xff;
    putLe16(b, 14, 256);
    b[16] = 1;
    return b;
  }

  private u32(v: number) {
    const b = new Uint8Array(4);
    putLe32(b, 0, v);
    return b;
  }

  pedalHandle(f: CpFrame, viaLink: boolean): [number, Uint8Array?] {
    const p = this.pedal;
    const confirmOk = f.payload.length >= 4 && getLe32(f.payload, 0) === CONFIRM_MAGIC;
    switch (f.cmd) {
      case Cmd.Hello: return [Status.Ok, this.hello(1)];
      case Cmd.GetConfig: return [Status.Ok, encodeConfig(p.cfg)];
      case Cmd.SetConfig: {
        if (f.payload.length < 4) return [Status.Param];
        const crc = crc32(f.payload);
        if (p.last && p.last.txn === f.txn && p.last.crc === crc) return [Status.Ok, this.u32(p.last.rev)];
        if (getLe32(f.payload, 0) !== p.cfg.revision) return [Status.Conflict, this.u32(p.cfg.revision)];
        const d = decodeConfig(f.payload.slice(4));
        if (!d.ok) return [Status.Param, new Uint8Array([d.error])];
        if (p.failStorage) return [Status.Storage, this.u32(p.cfg.revision)];
        p.cfg = { ...d.config, revision: p.cfg.revision + 1 };
        p.last = { txn: f.txn, crc, rev: p.cfg.revision };
        return [Status.Ok, this.u32(p.cfg.revision)];
      }
      case Cmd.GetStatus: {
        const b = new Uint8Array(24);
        putLe16(b, 0, 3950); // fake value, simulated device only
        b[2] = 74;
        b[4] = viaLink ? 0 : 2;
        b[5] = 1;
        putLe32(b, 8, p.cfg.revision);
        putLe32(b, 12, p.presses);
        putLe32(b, 16, Math.floor(performance.now() / 1000));
        return [Status.Ok, b];
      }
      case Cmd.GetDiag: {
        const n = 11;
        const b = new Uint8Array(1 + 4 * n);
        b[0] = n;
        putLe32(b, 1, p.presses);
        return [Status.Ok, b];
      }
      case Cmd.ResetConfig:
        if (!confirmOk) return [Status.Confirm];
        p.cfg = { ...defaultConfig(), revision: p.cfg.revision + 1 };
        p.last = null;
        return [Status.Ok, this.u32(p.cfg.revision)];
      case Cmd.ReleaseAll: return [Status.Ok];
      case Cmd.Reboot: return confirmOk ? [Status.Ok] : [Status.Confirm];
      case Cmd.PairStart: return viaLink ? [Status.Unsupported] : [Status.Ok, new Uint8Array([30])];
      case Cmd.Unpair: return confirmOk ? [Status.Ok] : [Status.Confirm];
      default: return [Status.UnknownCmd];
    }
  }

  private receiverSelf(f: CpFrame) {
    const confirmOk = f.payload.length >= 4 && getLe32(f.payload, 0) === CONFIRM_MAGIC;
    switch (f.cmd) {
      case Cmd.Hello: return this.reply(f, Status.Ok, this.hello(2));
      case Cmd.GetStatus: {
        const b = new Uint8Array(32);
        b[0] = this.opts.paired ? 1 : 0;
        b[1] = this.opts.paired && !this.opts.pedalOff ? 1 : 0;
        b[2] = 4 | (this.forwarding ? 2 : 0);
        b[3] = 49;
        putLe32(b, 4, this.opts.paired ? 0xa1b2c3d4 : 0);
        putLe32(b, 8, b[1] ? 420 : 0xffffffff);
        putLe16(b, 12, b[1] ? 3950 : 0xffff);
        b[14] = b[1] ? 74 : 0xff;
        putLe32(b, 16, this.pedal.cfg.revision);
        putLe32(b, 20, this.pedal.presses);
        putLe32(b, 24, Math.floor(performance.now() / 1000));
        putLe32(b, 28, b[1] ? 420 : 0xffffffff);
        return this.reply(f, Status.Ok, b);
      }
      case Cmd.GetDiag: {
        const b = new Uint8Array(1 + 44);
        b[0] = 11;
        return this.reply(f, Status.Ok, b);
      }
      case Cmd.PairStart:
        setTimeout(() => (this.opts.paired = true), 3000);
        return this.reply(f, Status.Ok, new Uint8Array([30]));
      case Cmd.Unpair:
        if (!confirmOk) return this.reply(f, Status.Confirm);
        this.opts.paired = false;
        return this.reply(f, Status.Ok);
      case Cmd.ReleaseAll: return this.reply(f, Status.Ok);
      case Cmd.Reboot: return this.reply(f, confirmOk ? Status.Ok : Status.Confirm);
      case Cmd.GetConfig:
      case Cmd.SetConfig:
      case Cmd.ResetConfig:
        return this.reply(f, Status.Unsupported);
      default:
        return this.reply(f, Status.UnknownCmd);
    }
  }
}

export { CfgErr };
