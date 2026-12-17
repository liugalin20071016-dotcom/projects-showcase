import { describe, expect, it } from 'vitest';
import { CfgErr, defaultConfig, encodeConfig, decodeConfig, validateConfig, StepOp, Trigger } from '../src/protocol/config';
import { decodeFrame, encodeFrame, makeChunks, Reassembler, Status } from '../src/protocol/cp';
import { exportJson, importJson } from '../src/protocol/json';
import { keyLabel, usageFromCode } from '../src/protocol/hid';

describe('config validation', () => {
  it('default is valid and is Q', () => {
    const c = defaultConfig();
    expect(validateConfig(c)).toBe(CfgErr.Ok);
    expect(c.keyUsage).toBe(0x14);
  });
  it('macro limits', () => {
    const c = { ...defaultConfig(), triggerMode: Trigger.Macro, macro: [] as any[] };
    expect(validateConfig(c)).toBe(CfgErr.MacroLen);
    c.macro = Array.from({ length: 33 }, () => ({ op: StepOp.Tap, mods: 0, value: 0x14 }));
    expect(validateConfig(c)).toBe(CfgErr.MacroLen);
    c.macro = [{ op: StepOp.Wait, mods: 0, value: 5000 }, { op: StepOp.Wait, mods: 0, value: 5000 }, { op: StepOp.Wait, mods: 0, value: 1 }];
    expect(validateConfig(c)).toBe(CfgErr.MacroTime);
    c.macro = Array.from({ length: 7 }, (_, i) => ({ op: StepOp.Press, mods: 0, value: 4 + i }));
    expect(validateConfig(c)).toBe(CfgErr.MacroKeys);
    c.macro = [{ op: StepOp.Tap, mods: 0, value: 0xe0 }];
    expect(validateConfig(c)).toBe(CfgErr.MacroStep);
  });
  it('modifier only key allowed, empty key not', () => {
    expect(validateConfig({ ...defaultConfig(), keyUsage: 0, keyMods: 0x02 })).toBe(CfgErr.Ok);
    expect(validateConfig({ ...defaultConfig(), keyUsage: 0, keyMods: 0 })).toBe(CfgErr.Key);
  });
  it('corruption is detected', () => {
    const b = encodeConfig(defaultConfig());
    b[11] ^= 1;
    const d = decodeConfig(b);
    expect(d.ok).toBe(false);
    if (!d.ok) expect(d.error).toBe(CfgErr.Crc);
  });
});

describe('frames and chunks', () => {
  it('bad crc / version', () => {
    const b = encodeFrame({ cmd: 1, target: 0, txn: 5, status: 0, payload: new Uint8Array([1, 2]) });
    const bad = b.slice();
    bad[bad.length - 1] ^= 0xff;
    expect(decodeFrame(bad)).toEqual({ ok: false, error: Status.Frame });
    const v = b.slice();
    v[1] = 2;
    expect(decodeFrame(v)).toEqual({ ok: false, error: Status.Version });
  });
  it('reassembler: duplicate ignored, out of order resets, new first restarts', () => {
    const frame = encodeFrame({ cmd: 2, target: 1, txn: 9, status: 0, payload: new Uint8Array(200).fill(7) });
    const c = makeChunks(frame);
    expect(c.length).toBe(4);
    const r = new Reassembler();
    expect(r.push(c[0])).toBe('more');
    expect(r.push(c[0])).toBe('more'); // a FIRST chunk restarts
    expect(r.push(c[1])).toBe('more');
    expect(r.push(c[1])).toBe('dup');
    expect(r.push(c[3])).toBe('error');
    expect(r.push(c[2])).toBe('error'); // inactive after reset
    for (const x of c.slice(0, 3)) r.push(x);
    expect(r.push(c[3])).toBe('done');
    expect(r.frame()).toEqual(frame);
  });
});

describe('json + keys', () => {
  it('round trip and validation', () => {
    const c = { ...defaultConfig(), keyUsage: 0x04, keyMods: 0x01, revision: 99 };
    const j = importJson(exportJson(c));
    expect(j.ok).toBe(true);
    if (j.ok) expect(j.config).toEqual({ ...c, revision: 0 });
    expect(importJson('{').ok).toBe(false);
    expect(importJson(JSON.stringify({ format: 'x' })).ok).toBe(false);
    const bad = JSON.parse(exportJson(c));
    bad.config.pulseMs = 5;
    expect(importJson(JSON.stringify(bad)).ok).toBe(false);
  });
  it('physical key codes, not ASCII', () => {
    expect(usageFromCode('KeyQ')).toBe(0x14);
    expect(usageFromCode('Digit0')).toBe(0x27);
    expect(usageFromCode('F12')).toBe(0x45);
    expect(keyLabel(0x03, 0x04)).toBe('LCtrl + LShift + A');
  });
});
