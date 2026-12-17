// Response payload layouts (protocol/PROTOCOL.md section 5).
import { getLe16, getLe32 } from './bytes';

export const ROLE_PEDAL = 1;
export const ROLE_RECEIVER = 2;
export const CAPS = { esb: 0x01, ble: 0x02, usbHid: 0x04, battery: 0x08, macro: 0x10, forward: 0x20 };
export const BOARD_NAMES = ['未知', 'Seeed XIAO nRF52840', 'ProMicro nRF52840', 'nRF52840 Dongle'];
export const MODE_NAMES: Record<number, string> = { 0: '2.4G', 1: 'BLE', 2: 'USB', 3: '开关非法（不输出）', 255: '—' };
export const LINK_NAMES = ['未就绪', '就绪', '已加密'];

export interface HelloInfo {
  cpVersion: number;
  role: number;
  caps: number;
  fw: string;
  board: number;
  deviceId: number;
  cfgSchema: number;
  mode: number;
  maxPayload: number;
  linkVersion: number;
}

export function parseHello(p: Uint8Array): HelloInfo {
  if (p.length < 32) throw new Error('HELLO too short');
  return { cpVersion: p[0], role: p[1], caps: getLe16(p, 2), fw: `${p[4]}.${p[5]}.${p[6]}`, board: p[7],
    deviceId: getLe32(p, 8), cfgSchema: p[12], mode: p[13], maxPayload: getLe16(p, 14), linkVersion: p[16] };
}

export interface PedalStatus {
  batteryMv: number | null;
  batteryPct: number | null;
  charging: boolean;
  usbPower: boolean;
  mode: number;
  link: number;
  pedalDown: boolean;
  configWindow: boolean;
  pairing: boolean;
  lowBattery: boolean;
  configRevision: number;
  presses: number;
  uptimeS: number;
}

export function parsePedalStatus(p: Uint8Array): PedalStatus {
  if (p.length < 24) throw new Error('pedal status too short');
  const mv = getLe16(p, 0);
  return { batteryMv: mv === 0xffff ? null : mv, batteryPct: p[2] === 0xff ? null : p[2],
    charging: !!(p[3] & 1), usbPower: !!(p[3] & 2), mode: p[4], link: p[5], pedalDown: p[6] === 1,
    configWindow: !!(p[7] & 1), pairing: !!(p[7] & 2), lowBattery: !!(p[7] & 4),
    configRevision: getLe32(p, 8), presses: getLe32(p, 12), uptimeS: getLe32(p, 16) };
}

export interface ReceiverStatus {
  paired: boolean;
  pedalSeen: boolean;
  pairingWindow: boolean;
  forwarding: boolean;
  usbReady: boolean;
  channel: number;
  pedalId: number;
  lastFrameAgeMs: number | null;
  pedalBatteryMv: number | null;
  pedalBatteryPct: number | null;
  pedalCharging: boolean;
  pedalConfigRevision: number;
  pedalPresses: number;
  uptimeS: number;
  statusAgeMs: number | null;
}

export function parseReceiverStatus(p: Uint8Array): ReceiverStatus {
  if (p.length < 32) throw new Error('receiver status too short');
  const age = getLe32(p, 8);
  const sage = getLe32(p, 28);
  const seen = p[1] === 1;
  const mv = getLe16(p, 12);
  return { paired: p[0] === 1, pedalSeen: seen, pairingWindow: !!(p[2] & 1), forwarding: !!(p[2] & 2),
    usbReady: !!(p[2] & 4), channel: p[3], pedalId: getLe32(p, 4), lastFrameAgeMs: age === 0xffffffff ? null : age,
    pedalBatteryMv: !seen || mv === 0xffff ? null : mv, pedalBatteryPct: !seen || p[14] === 0xff ? null : p[14],
    pedalCharging: !!(p[15] & 1), pedalConfigRevision: getLe32(p, 16), pedalPresses: getLe32(p, 20),
    uptimeS: getLe32(p, 24), statusAgeMs: sage === 0xffffffff ? null : sage };
}

export const PEDAL_DIAG_NAMES = ['踩踏次数', '动作数', '发送成功', '发送失败', '过期丢弃', '会话重同步',
  '下行认证失败', '下行重复', '路径未就绪丢弃', '开机计数 epoch', '配置保存次数'];
export const RECEIVER_DIAG_NAMES = ['接收成功', '认证失败', '其它设备的帧', '重复帧', '过期会话帧',
  '发出重同步', '按住超时释放', '单击动作', '单击队列溢出', 'USB 丢弃报告', '转发超时'];

export function parseDiag(p: Uint8Array): number[] {
  const n = p[0] ?? 0;
  const out: number[] = [];
  for (let i = 0; i < n && 1 + 4 * i + 4 <= p.length; i++) out.push(getLe32(p, 1 + 4 * i));
  return out;
}
