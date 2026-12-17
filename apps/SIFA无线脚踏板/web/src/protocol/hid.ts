// USB HID Keyboard/Keypad page (0x07) usages and modifier bits.
// KeyboardEvent.code (physical key) -> usage. Never ASCII.
export const MODS = [
  { bit: 0x01, name: 'LCtrl', code: 'ControlLeft' },
  { bit: 0x02, name: 'LShift', code: 'ShiftLeft' },
  { bit: 0x04, name: 'LAlt', code: 'AltLeft' },
  { bit: 0x08, name: 'LWin', code: 'MetaLeft' },
  { bit: 0x10, name: 'RCtrl', code: 'ControlRight' },
  { bit: 0x20, name: 'RShift', code: 'ShiftRight' },
  { bit: 0x40, name: 'RAlt', code: 'AltRight' },
  { bit: 0x80, name: 'RWin', code: 'MetaRight' },
];

const table: [number, string, string][] = [];
const letters = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ';
for (let i = 0; i < 26; i++) table.push([0x04 + i, letters[i], 'Key' + letters[i]]);
for (let i = 1; i <= 9; i++) table.push([0x1e + i - 1, String(i), 'Digit' + i]);
table.push(
  [0x27, '0', 'Digit0'], [0x28, 'Enter', 'Enter'], [0x29, 'Esc', 'Escape'], [0x2a, 'Backspace', 'Backspace'],
  [0x2b, 'Tab', 'Tab'], [0x2c, 'Space', 'Space'], [0x2d, '-', 'Minus'], [0x2e, '=', 'Equal'],
  [0x2f, '[', 'BracketLeft'], [0x30, ']', 'BracketRight'], [0x31, '\\', 'Backslash'], [0x33, ';', 'Semicolon'],
  [0x34, "'", 'Quote'], [0x35, '`', 'Backquote'], [0x36, ',', 'Comma'], [0x37, '.', 'Period'], [0x38, '/', 'Slash'],
  [0x39, 'CapsLock', 'CapsLock'],
);
for (let i = 1; i <= 12; i++) table.push([0x3a + i - 1, 'F' + i, 'F' + i]);
table.push(
  [0x46, 'PrintScreen', 'PrintScreen'], [0x47, 'ScrollLock', 'ScrollLock'], [0x48, 'Pause', 'Pause'],
  [0x49, 'Insert', 'Insert'], [0x4a, 'Home', 'Home'], [0x4b, 'PageUp', 'PageUp'], [0x4c, 'Delete', 'Delete'],
  [0x4d, 'End', 'End'], [0x4e, 'PageDown', 'PageDown'], [0x4f, '→', 'ArrowRight'], [0x50, '←', 'ArrowLeft'],
  [0x51, '↓', 'ArrowDown'], [0x52, '↑', 'ArrowUp'], [0x53, 'NumLock', 'NumLock'], [0x54, 'Num /', 'NumpadDivide'],
  [0x55, 'Num *', 'NumpadMultiply'], [0x56, 'Num -', 'NumpadSubtract'], [0x57, 'Num +', 'NumpadAdd'],
  [0x58, 'Num Enter', 'NumpadEnter'],
);
for (let i = 1; i <= 9; i++) table.push([0x59 + i - 1, 'Num ' + i, 'Numpad' + i]);
table.push([0x62, 'Num 0', 'Numpad0'], [0x63, 'Num .', 'NumpadDecimal'], [0x64, '\\ (ISO)', 'IntlBackslash'],
  [0x65, 'Menu', 'ContextMenu']);
for (let i = 13; i <= 24; i++) table.push([0x68 + i - 13, 'F' + i, 'F' + i]);

export const USAGES = table.map(([usage, name, code]) => ({ usage, name, code }));
const byCode = new Map(USAGES.map((u) => [u.code, u.usage]));
const byUsage = new Map(USAGES.map((u) => [u.usage, u.name]));

export function usageFromCode(code: string): number | undefined {
  return byCode.get(code);
}
export function modFromCode(code: string): number {
  return MODS.find((m) => m.code === code)?.bit ?? 0;
}
export function usageName(u: number): string {
  if (u === 0) return '';
  return byUsage.get(u) ?? `0x${u.toString(16).toUpperCase().padStart(2, '0')}`;
}
export function keyLabel(mods: number, usage: number): string {
  const parts = MODS.filter((m) => mods & m.bit).map((m) => m.name);
  if (usage) parts.push(usageName(usage));
  return parts.join(' + ') || '（无）';
}
