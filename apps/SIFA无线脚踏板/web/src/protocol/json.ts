// JSON import/export of a configuration (protocol/PROTOCOL.md section 6.2).
import { CFG_ERR_TEXT, CfgErr, PedalConfig, validateConfig } from './config';

export const JSON_FORMAT = 'sifa-wireless-config';

export function exportJson(c: PedalConfig): string {
  const { revision: _rev, ...rest } = c;
  return JSON.stringify({ format: JSON_FORMAT, schema: 1, config: rest }, null, 2);
}

const INT_FIELDS = ['flags', 'triggerMode', 'debounceMs', 'pulseMs', 'keyMods', 'keyUsage', 'powerProfile', 'macroRepeat'] as const;
const isByteInt = (v: unknown, max = 0xffff) => typeof v === 'number' && Number.isInteger(v) && v >= 0 && v <= max;

export function importJson(text: string): { ok: true; config: PedalConfig } | { ok: false; message: string } {
  let o: any;
  try {
    o = JSON.parse(text);
  } catch {
    return { ok: false, message: '不是有效的 JSON 文件' };
  }
  if (o?.format !== JSON_FORMAT) return { ok: false, message: '不是 SIFA Wireless 配置文件' };
  if (o.schema !== 1) return { ok: false, message: `配置版本 ${o.schema} 不支持（需要 1）` };
  const c = o.config;
  if (!c || typeof c !== 'object') return { ok: false, message: '缺少 config' };
  for (const k of INT_FIELDS) {
    if (!isByteInt(c[k], k === 'pulseMs' ? 0xffff : 0xff)) return { ok: false, message: `字段 ${k} 无效` };
  }
  if (!Array.isArray(c.macro) || c.macro.length > 32) return { ok: false, message: '宏步骤无效' };
  for (const s of c.macro) {
    if (!isByteInt(s?.op, 0xff) || !isByteInt(s?.mods, 0xff) || !isByteInt(s?.value)) return { ok: false, message: '宏步骤无效' };
  }
  const cfg: PedalConfig = { revision: 0, flags: c.flags, triggerMode: c.triggerMode, debounceMs: c.debounceMs,
    pulseMs: c.pulseMs, keyMods: c.keyMods, keyUsage: c.keyUsage, powerProfile: c.powerProfile,
    macroRepeat: c.macroRepeat, macro: c.macro.map((s: any) => ({ op: s.op, mods: s.mods, value: s.value })) };
  const e = validateConfig(cfg);
  if (e !== CfgErr.Ok) return { ok: false, message: CFG_ERR_TEXT[e] };
  return { ok: true, config: cfg };
}
