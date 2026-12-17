// Pedal configuration model (schema 1). Mirrors firmware/common/src/config.c exactly,
// including validation order and error codes (protocol/PROTOCOL.md section 6).
import { getLe16, getLe32, putLe16, putLe32 } from './bytes';
import { crc32 } from './crc';

export const CFG_MAGIC = 0x31434653;
export const CFG_SCHEMA = 1;
export const CFG_HEADER = 19;
export const MACRO_MAX_STEPS = 32;
export const CFG_MAX_SIZE = CFG_HEADER + MACRO_MAX_STEPS * 4 + 4;
export const LIMITS = {
  debounceMin: 2, debounceMax: 30, debounceDef: 10,
  pulseMin: 20, pulseMax: 200, pulseDef: 50,
  repeatMax: 5, waitMax: 5000, totalMax: 10000, tapGap: 10,
  usageMin: 0x04, usageMax: 0xa4,
};
export const FLAG_STRICT_DEBOUNCE = 0x01;

export enum Trigger { TapOnPress = 0, Hold = 1, TapOnRelease = 2, Macro = 3 }
export enum Power { Game = 0, Eco = 1 }
export enum StepOp { Press = 1, Release = 2, Tap = 3, Wait = 4, ReleaseAll = 5 }

export interface MacroStep { op: number; mods: number; value: number }
export interface PedalConfig {
  flags: number;
  revision: number;
  triggerMode: number;
  debounceMs: number;
  pulseMs: number;
  keyMods: number;
  keyUsage: number;
  powerProfile: number;
  macroRepeat: number;
  macro: MacroStep[];
}

export enum CfgErr {
  Ok = 0, Size, Magic, Schema, Crc, Flags, Trigger, Debounce, Pulse, Key, Power, Repeat,
  MacroLen, MacroStep, MacroTime, MacroKeys,
}
export const CFG_ERR_NAMES = ['ok', 'size', 'magic', 'schema', 'crc', 'flags', 'trigger', 'debounce',
  'pulse', 'key', 'power', 'repeat', 'macro_len', 'macro_step', 'macro_time', 'macro_keys'];
export const CFG_ERR_TEXT: Record<number, string> = {
  0: '正确', 1: '长度错误', 2: '不是 SIFA 配置', 3: '配置版本不支持', 4: '校验和错误',
  5: '未知标志位', 6: '触发模式无效', 7: '消抖须在 2–30 ms', 8: '脉宽须在 20–200 ms',
  9: '键值无效（需 0x04–0xA4，或仅修饰键）', 10: '省电策略无效', 11: '重复次数须在 1–5',
  12: '宏步数无效（宏模式至少 1 步，最多 32 步）', 13: '宏步骤内容无效', 14: '宏总时长超过 10 秒',
  15: '宏同时按住的键超过 6 个',
};

export function defaultConfig(): PedalConfig {
  return { flags: 0, revision: 0, triggerMode: Trigger.TapOnPress, debounceMs: 10, pulseMs: 50,
    keyMods: 0, keyUsage: 0x14, powerProfile: Power.Game, macroRepeat: 1, macro: [] };
}

const usageValid = (u: number) => u >= LIMITS.usageMin && u <= LIMITS.usageMax;
const keyOk = (mods: number, usage: number) => (usage === 0 ? mods !== 0 : usageValid(usage));

export function macroDurationMs(c: PedalConfig): number {
  let one = 0;
  for (const s of c.macro.slice(0, MACRO_MAX_STEPS)) {
    if (s.op === StepOp.Wait) one += s.value;
    else if (s.op === StepOp.Tap) one += c.pulseMs + LIMITS.tapGap;
  }
  return one * (c.macroRepeat ? c.macroRepeat : 1);
}

// held-key simulation helpers (6 key slots, like sifa_report_add)
function addKey(keys: number[], usage: number): boolean {
  if (usage === 0 || keys.includes(usage)) return true;
  if (keys.length >= 6) return false;
  keys.push(usage);
  return true;
}

export function validateConfig(c: PedalConfig): CfgErr {
  if (c.flags & ~FLAG_STRICT_DEBOUNCE & 0xff) return CfgErr.Flags;
  if (c.triggerMode < 0 || c.triggerMode > 3) return CfgErr.Trigger;
  if (c.debounceMs < LIMITS.debounceMin || c.debounceMs > LIMITS.debounceMax) return CfgErr.Debounce;
  if (c.pulseMs < LIMITS.pulseMin || c.pulseMs > LIMITS.pulseMax) return CfgErr.Pulse;
  if (c.triggerMode !== Trigger.Macro && !keyOk(c.keyMods, c.keyUsage)) return CfgErr.Key;
  if (c.keyUsage !== 0 && !usageValid(c.keyUsage)) return CfgErr.Key;
  if (c.powerProfile < 0 || c.powerProfile > 1) return CfgErr.Power;
  if (c.macroRepeat < 1 || c.macroRepeat > LIMITS.repeatMax) return CfgErr.Repeat;
  if (c.macro.length > MACRO_MAX_STEPS) return CfgErr.MacroLen;
  if (c.triggerMode === Trigger.Macro && c.macro.length === 0) return CfgErr.MacroLen;
  let held: number[] = [];
  for (const s of c.macro) {
    const usage = s.value & 0xff;
    switch (s.op) {
      case StepOp.Press:
      case StepOp.Tap:
        if (s.value >> 8 !== 0 || !keyOk(s.mods, usage)) return CfgErr.MacroStep;
        if (s.op === StepOp.Press && !addKey(held, usage)) return CfgErr.MacroKeys;
        if (s.op === StepOp.Tap && !addKey([...held], usage)) return CfgErr.MacroKeys;
        break;
      case StepOp.Release:
        if (s.value >> 8 !== 0 || !keyOk(s.mods, usage)) return CfgErr.MacroStep;
        if (usage) held = held.filter((k) => k !== usage);
        break;
      case StepOp.Wait:
        if (s.mods !== 0 || s.value < 1 || s.value > LIMITS.waitMax) return CfgErr.MacroStep;
        break;
      case StepOp.ReleaseAll:
        if (s.mods !== 0 || s.value !== 0) return CfgErr.MacroStep;
        held = [];
        break;
      default:
        return CfgErr.MacroStep;
    }
  }
  if (macroDurationMs(c) > LIMITS.totalMax) return CfgErr.MacroTime;
  return CfgErr.Ok;
}

/** Serialise (no validation, like the C encoder). */
export function encodeConfig(c: PedalConfig): Uint8Array {
  const n = Math.min(c.macro.length, MACRO_MAX_STEPS);
  const b = new Uint8Array(CFG_HEADER + n * 4 + 4);
  putLe32(b, 0, CFG_MAGIC);
  b[4] = CFG_SCHEMA;
  b[5] = c.flags;
  putLe32(b, 6, c.revision >>> 0);
  b[10] = c.triggerMode;
  b[11] = c.debounceMs;
  putLe16(b, 12, c.pulseMs);
  b[14] = c.keyMods;
  b[15] = c.keyUsage;
  b[16] = c.powerProfile;
  b[17] = c.macroRepeat;
  b[18] = n;
  let o = CFG_HEADER;
  for (let i = 0; i < n; i++) {
    b[o] = c.macro[i].op;
    b[o + 1] = c.macro[i].mods;
    putLe16(b, o + 2, c.macro[i].value);
    o += 4;
  }
  putLe32(b, o, crc32(b, o));
  return b;
}

export type DecodeResult = { ok: true; config: PedalConfig } | { ok: false; error: CfgErr };

export function decodeConfig(b: Uint8Array): DecodeResult {
  const fail = (error: CfgErr): DecodeResult => ({ ok: false, error });
  if (b.length < CFG_HEADER + 4 || b.length > CFG_MAX_SIZE) return fail(CfgErr.Size);
  if (getLe32(b, 0) !== CFG_MAGIC) return fail(CfgErr.Magic);
  if (b[4] !== CFG_SCHEMA) return fail(CfgErr.Schema);
  const n = b[18];
  if (n > MACRO_MAX_STEPS) return fail(CfgErr.MacroLen);
  const body = CFG_HEADER + n * 4;
  if (b.length !== body + 4) return fail(CfgErr.Size);
  if (getLe32(b, body) !== crc32(b, body)) return fail(CfgErr.Crc);
  const macro: MacroStep[] = [];
  for (let i = 0, o = CFG_HEADER; i < n; i++, o += 4) macro.push({ op: b[o], mods: b[o + 1], value: getLe16(b, o + 2) });
  const c: PedalConfig = { flags: b[5], revision: getLe32(b, 6), triggerMode: b[10], debounceMs: b[11],
    pulseMs: getLe16(b, 12), keyMods: b[14], keyUsage: b[15], powerProfile: b[16], macroRepeat: b[17], macro };
  const e = validateConfig(c);
  return e === CfgErr.Ok ? { ok: true, config: c } : fail(e);
}

export function cloneConfig(c: PedalConfig): PedalConfig {
  return { ...c, macro: c.macro.map((s) => ({ ...s })) };
}
export function configsEqual(a: PedalConfig, b: PedalConfig): boolean {
  const x = encodeConfig({ ...a, revision: 0 });
  const y = encodeConfig({ ...b, revision: 0 });
  return x.length === y.length && x.every((v, i) => v === y[i]);
}
