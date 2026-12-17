// Request/response engine: one request at a time, txn matching, chunking, timeouts.
import { CP_RESP, CpFrame, decodeFrame, encodeFrame, makeChunks, Reassembler, REPORT_SIZE } from '../protocol/cp';
import type { ReportPipe } from './types';

export class TimeoutError extends Error {
  constructor() {
    super('设备没有响应（超时）');
  }
}

export interface RequestOptions {
  txn?: number;
  timeoutMs?: number;
  /** called once if no answer arrived after waitHintMs (e.g. pedal asleep) */
  onWaiting?: () => void;
  waitHintMs?: number;
}

interface Pending {
  cmd: number;
  txn: number;
  resolve: (f: CpFrame) => void;
  reject: (e: Error) => void;
}

export class CpClient {
  private reasm = new Reassembler();
  private pending: Pending | null = null;
  private queue: Promise<unknown> = Promise.resolve();
  private txnCounter: number;
  /** frames that did not match a pending request (diagnostics/tests) */
  unexpected = 0;

  constructor(private pipe: ReportPipe, private defaultTimeoutMs = 35000) {
    this.txnCounter = Math.floor(Math.random() * 0xffff);
    pipe.onReport((r) => this.onReport(r));
  }

  nextTxn(): number {
    this.txnCounter = (this.txnCounter + 1) & 0xffff;
    return this.txnCounter;
  }

  private onReport(r: Uint8Array) {
    const res = this.reasm.push(r);
    if (res !== 'done') return;
    const d = decodeFrame(this.reasm.frame());
    const p = this.pending;
    if (!d.ok || !p) {
      this.unexpected++;
      return;
    }
    if (d.frame.cmd !== (p.cmd | CP_RESP) || d.frame.txn !== p.txn) {
      this.unexpected++; // e.g. a late answer to a request that already timed out
      return;
    }
    this.pending = null;
    p.resolve(d.frame);
  }

  /** Serialised request. Resolves with the response frame (status may be non-zero). */
  request(cmd: number, target: number, payload: Uint8Array = new Uint8Array(0), opt: RequestOptions = {}): Promise<CpFrame> {
    const run = () => this.doRequest(cmd, target, payload, opt);
    const p = this.queue.then(run, run);
    this.queue = p.catch(() => undefined);
    return p;
  }

  private async doRequest(cmd: number, target: number, payload: Uint8Array, opt: RequestOptions): Promise<CpFrame> {
    const txn = opt.txn ?? this.nextTxn();
    const frame = encodeFrame({ cmd, target, txn, status: 0, payload });
    const timeoutMs = opt.timeoutMs ?? this.defaultTimeoutMs;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let hint: ReturnType<typeof setTimeout> | undefined;
    const done = new Promise<CpFrame>((resolve, reject) => {
      this.pending = { cmd, txn, resolve, reject };
      timer = setTimeout(() => {
        if (this.pending?.txn === txn) this.pending = null;
        this.reasm.reset();
        reject(new TimeoutError());
      }, timeoutMs);
      if (opt.onWaiting) hint = setTimeout(opt.onWaiting, opt.waitHintMs ?? 1500);
    });
    try {
      for (const c of makeChunks(frame, REPORT_SIZE)) await this.pipe.send(c);
      return await done;
    } finally {
      clearTimeout(timer);
      clearTimeout(hint);
      if (this.pending?.txn === txn) this.pending = null;
    }
  }

  failPending(e: Error) {
    const p = this.pending;
    this.pending = null;
    p?.reject(e);
  }
}
