// Configuration protocol frames and chunking (protocol/PROTOCOL.md sections 3-4).
import { getLe16, putLe16 } from './bytes';
import { crc16 } from './crc';

export const CP_MAGIC = 0xc5;
export const CP_VERSION = 1;
export const CP_HDR = 9;
export const CP_MAX_PAYLOAD = 256;
export const CP_RESP = 0x80;
export const TARGET_SELF = 0;
export const TARGET_PEDAL = 1;
export const CONFIRM_MAGIC = 0x54455352; // "RSET"

export enum Cmd {
  Hello = 0x01, GetConfig = 0x02, SetConfig = 0x03, GetStatus = 0x04, GetDiag = 0x05,
  ResetConfig = 0x06, PairStart = 0x07, Unpair = 0x08, ReleaseAll = 0x09, Reboot = 0x0a,
}

export enum Status {
  Ok = 0, Frame = 1, UnknownCmd = 2, Param = 3, Conflict = 4, Busy = 5, NotPaired = 6,
  PedalTimeout = 7, Storage = 8, Confirm = 9, TooLarge = 10, Version = 11, Unsupported = 12,
}

export const STATUS_TEXT: Record<number, string> = {
  0: '成功', 1: '数据帧损坏', 2: '设备不认识这个命令', 3: '参数不合法', 4: '设备上的配置已被修改，请重新读取',
  5: '设备忙，请稍后重试', 6: '接收器还没有配对踏板', 7: '踏板未响应（关机或不在范围内）', 8: '写入存储失败，旧配置仍有效',
  9: '缺少确认', 10: '数据过长', 11: '协议版本不兼容，请升级固件或网页', 12: '此设备或此连接方式不支持该操作',
};

export interface CpFrame {
  cmd: number;
  target: number;
  txn: number;
  status: number;
  payload: Uint8Array;
}

export function encodeFrame(f: CpFrame): Uint8Array {
  if (f.payload.length > CP_MAX_PAYLOAD) throw new Error('payload too large');
  const n = f.payload.length;
  const b = new Uint8Array(CP_HDR + n + 2);
  b[0] = CP_MAGIC;
  b[1] = CP_VERSION;
  b[2] = f.cmd;
  b[3] = f.target;
  putLe16(b, 4, f.txn);
  b[6] = f.status;
  putLe16(b, 7, n);
  b.set(f.payload, CP_HDR);
  putLe16(b, CP_HDR + n, crc16(b, CP_HDR + n));
  return b;
}

export type FrameResult = { ok: true; frame: CpFrame } | { ok: false; error: Status };

export function decodeFrame(b: Uint8Array): FrameResult {
  if (b.length < CP_HDR + 2 || b[0] !== CP_MAGIC) return { ok: false, error: Status.Frame };
  if (b[1] !== CP_VERSION) return { ok: false, error: Status.Version };
  const n = getLe16(b, 7);
  if (n > CP_MAX_PAYLOAD) return { ok: false, error: Status.TooLarge };
  if (b.length !== CP_HDR + n + 2) return { ok: false, error: Status.Frame };
  if (getLe16(b, CP_HDR + n) !== crc16(b, CP_HDR + n)) return { ok: false, error: Status.Frame };
  return { ok: true, frame: { cmd: b[2], target: b[3], txn: getLe16(b, 4), status: b[6], payload: b.slice(CP_HDR, CP_HDR + n) } };
}

// ---- chunking -----------------------------------------------------------------
export const CHUNK_FIRST = 0x80;
export const CHUNK_LAST = 0x40;
export const CHUNK_IDX = 0x3f;
export const REPORT_SIZE = 64;

/** Split a frame into fixed-size reports (zero padded), like sifa_chunk_make. */
export function makeChunks(frame: Uint8Array, chunkCap = REPORT_SIZE): Uint8Array[] {
  const per = chunkCap - 2;
  const out: Uint8Array[] = [];
  for (let idx = 0; idx * per < frame.length && idx <= CHUNK_IDX; idx++) {
    const off = idx * per;
    const n = Math.min(per, frame.length - off);
    const c = new Uint8Array(chunkCap);
    c[0] = (idx & CHUNK_IDX) | (idx === 0 ? CHUNK_FIRST : 0) | (off + n >= frame.length ? CHUNK_LAST : 0);
    c[1] = n;
    c.set(frame.subarray(off, off + n), 2);
    out.push(c);
  }
  return out;
}

export type ReasmResult = 'more' | 'done' | 'error' | 'dup';

/** Reassembler with exactly the rules of sifa_reasm_push. */
export class Reassembler {
  private buf = new Uint8Array(CP_HDR + CP_MAX_PAYLOAD + 2);
  private len = 0;
  private nextIdx = 0;
  private active = false;

  reset() {
    this.len = 0;
    this.nextIdx = 0;
    this.active = false;
  }

  push(chunk: Uint8Array): ReasmResult {
    if (chunk.length < 2 || chunk[1] > chunk.length - 2) {
      this.reset();
      return 'error';
    }
    const flags = chunk[0];
    const idx = flags & CHUNK_IDX;
    const n = chunk[1];
    if (flags & CHUNK_FIRST) {
      if (idx !== 0) {
        this.reset();
        return 'error';
      }
      this.len = 0;
      this.nextIdx = 0;
      this.active = true;
    } else if (!this.active) {
      return 'error';
    } else if (this.nextIdx > 0 && idx === this.nextIdx - 1) {
      return 'dup';
    } else if (idx !== this.nextIdx) {
      this.reset();
      return 'error';
    }
    if (this.len + n > this.buf.length) {
      this.reset();
      return 'error';
    }
    this.buf.set(chunk.subarray(2, 2 + n), this.len);
    this.len += n;
    this.nextIdx = idx + 1;
    if (flags & CHUNK_LAST) {
      this.active = false;
      return 'done';
    }
    return 'more';
  }

  frame(): Uint8Array {
    return this.buf.slice(0, this.len);
  }
}
