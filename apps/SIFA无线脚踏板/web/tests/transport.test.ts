import { describe, expect, it } from 'vitest';
import { defaultConfig, Trigger } from '../src/protocol/config';
import { Cmd, decodeFrame, encodeFrame, makeChunks, Reassembler, Status } from '../src/protocol/cp';
import { TimeoutError } from '../src/transport/client';
import { CpError, SifaDevice } from '../src/transport/device';
import { MockPipe } from '../src/transport/mock';
import type { ReportPipe } from '../src/transport/types';

describe('SifaDevice over the simulated pedal (USB)', () => {
  it('connect, read, write, conflict, reset', async () => {
    const pipe = new MockPipe({ role: 'pedal', latencyMs: 1 });
    const d = new SifaDevice(pipe, 2000);
    const info = await d.connect();
    expect(info.role).toBe(1);
    expect(d.simulated).toBe(true);
    const cfg = await d.getConfig();
    expect(cfg.keyUsage).toBe(0x14);
    const rev = await d.setConfig(cfg.revision, { ...cfg, triggerMode: Trigger.Hold, keyUsage: 0x04 });
    expect(rev).toBe(1);
    expect((await d.getConfig()).keyUsage).toBe(0x04);
    // stale editor
    await expect(d.setConfig(0, cfg)).rejects.toMatchObject({ status: Status.Conflict });
    // invalid content is refused by the device with the config error code
    await expect(d.setConfig(1, { ...cfg, pulseMs: 1 })).rejects.toMatchObject({ status: Status.Param });
    expect(await d.factoryReset()).toBe(2);
    expect((await d.getConfig()).keyUsage).toBe(0x14);
    // storage failure
    pipe.pedal.failStorage = true;
    await expect(d.setConfig(2, defaultConfig())).rejects.toBeInstanceOf(CpError);
  });

  it('serialises concurrent requests', async () => {
    const d = new SifaDevice(new MockPipe({ role: 'pedal', latencyMs: 3 }), 2000);
    await d.connect();
    const [a, b, c] = await Promise.all([d.getConfig(), d.getPedalStatus(), d.getDiag('self')]);
    expect(a.revision).toBe(0);
    expect(b.batteryMv).toBe(3950);
    expect(c.length).toBe(11);
  });
});

describe('SifaDevice over the simulated receiver', () => {
  it('waits for the pedal and reports the waiting state', async () => {
    const pipe = new MockPipe({ role: 'receiver', latencyMs: 1, pedalWakeMs: 300 });
    const d = new SifaDevice(pipe, 3000);
    await d.connect();
    expect(d.isReceiver).toBe(true);
    let waited = false;
    const p = d.client.request(Cmd.GetConfig, 1, undefined, { onWaiting: () => (waited = true), waitHintMs: 50 });
    const f = await p;
    expect(f.status).toBe(Status.Ok);
    expect(waited).toBe(true);
    const st = await d.getReceiverStatus();
    expect(st.paired).toBe(true);
  });

  it('pressing the pedal wakes it early', async () => {
    const pipe = new MockPipe({ role: 'receiver', latencyMs: 1, pedalWakeMs: 10000 });
    const d = new SifaDevice(pipe, 3000);
    await d.connect();
    const t0 = Date.now();
    const p = d.getConfig();
    setTimeout(() => pipe.pressPedal(), 50);
    await p;
    expect(Date.now() - t0).toBeLessThan(1000);
  });

  it('not paired / pedal off / receiver has no config', async () => {
    const d1 = new SifaDevice(new MockPipe({ role: 'receiver', latencyMs: 1, paired: false }), 2000);
    await d1.connect();
    await expect(d1.getConfig()).rejects.toMatchObject({ status: Status.NotPaired });
    const d2 = new SifaDevice(new MockPipe({ role: 'receiver', latencyMs: 1, pedalOff: true, forwardTimeoutMs: 200 }), 2000);
    await d2.connect();
    await expect(d2.getConfig()).rejects.toMatchObject({ status: Status.PedalTimeout });
    const r = await d2.client.request(Cmd.GetConfig, 0);
    expect(r.status).toBe(Status.Unsupported);
  });
});

/** a pipe that drops the first N requests, then echoes a fixed answer */
class FlakyPipe implements ReportPipe {
  readonly simulated = true;
  readonly label = 'flaky';
  private cb: ((r: Uint8Array) => void) | null = null;
  private r = new Reassembler();
  writes = 0;
  constructor(private drop: number) {}
  onReport(cb: (r: Uint8Array) => void) {
    this.cb = cb;
  }
  onDisconnect() {}
  async close() {}
  async send(rep: Uint8Array) {
    if (this.r.push(rep) !== 'done') return;
    const d = decodeFrame(this.r.frame());
    if (!d.ok) return;
    this.writes++;
    if (this.drop-- > 0) return;
    const f = d.frame;
    // late garbage + wrong txn first: must be ignored by the client
    const wrong = encodeFrame({ ...f, cmd: f.cmd | 0x80, txn: (f.txn + 1) & 0xffff, payload: new Uint8Array(4) });
    const ok = encodeFrame({ ...f, cmd: f.cmd | 0x80, status: 0, payload: new Uint8Array([7, 0, 0, 0]) });
    setTimeout(() => {
      makeChunks(wrong).forEach((c) => this.cb!(c));
      makeChunks(ok).forEach((c) => this.cb!(c));
    }, 1);
  }
}

describe('client robustness', () => {
  it('timeout, then setConfig retry reuses the same txn', async () => {
    const pipe = new FlakyPipe(1);
    const d = new SifaDevice(pipe, 100);
    (d as any).info = { role: 1 };
    const rev = await d.setConfig(6, defaultConfig());
    expect(rev).toBe(7);
    expect(pipe.writes).toBe(2);
    expect(d.client.unexpected).toBe(1);
  });
  it('plain request times out', async () => {
    const d = new SifaDevice(new FlakyPipe(5), 50);
    await expect(d.client.request(Cmd.Hello, 0)).rejects.toBeInstanceOf(TimeoutError);
  });
});
