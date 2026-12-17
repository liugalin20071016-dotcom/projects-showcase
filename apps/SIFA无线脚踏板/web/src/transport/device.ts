// High level API: connect / getInfo / getConfig / setConfig / getStatus / factoryReset ...
import { getLe32, putLe32 } from '../protocol/bytes';
import { decodeConfig, encodeConfig, PedalConfig, CFG_ERR_TEXT } from '../protocol/config';
import { Cmd, CONFIRM_MAGIC, CpFrame, Status, STATUS_TEXT, TARGET_PEDAL, TARGET_SELF } from '../protocol/cp';
import { HelloInfo, parseDiag, parseHello, parsePedalStatus, parseReceiverStatus, PedalStatus, ReceiverStatus, ROLE_RECEIVER } from '../protocol/payloads';
import { CpClient, TimeoutError } from './client';
import type { ReportPipe } from './types';

export class CpError extends Error {
  constructor(public status: number, public payload: Uint8Array, detail?: string) {
    super((STATUS_TEXT[status] ?? `错误 ${status}`) + (detail ? `：${detail}` : ''));
  }
}

const confirm = () => {
  const b = new Uint8Array(4);
  putLe32(b, 0, CONFIRM_MAGIC);
  return b;
};

export interface Hooks {
  /** request is waiting for the pedal (2.4G: pedal polls only every 1-5 s) */
  onWaitingForPedal?: () => void;
}

export class SifaDevice {
  readonly client: CpClient;
  info!: HelloInfo;
  pedalInfo: HelloInfo | null = null;

  constructor(readonly pipe: ReportPipe, timeoutMs = 35000) {
    this.client = new CpClient(pipe, timeoutMs);
  }

  get isReceiver() {
    return this.info?.role === ROLE_RECEIVER;
  }
  get simulated() {
    return this.pipe.simulated;
  }
  /** target for pedal commands: through the receiver or directly */
  private get pedalTarget() {
    return this.isReceiver ? TARGET_PEDAL : TARGET_SELF;
  }

  private async call(cmd: number, target: number, payload?: Uint8Array, hooks: Hooks = {}, txn?: number): Promise<CpFrame> {
    const viaRadio = target === TARGET_PEDAL;
    const f = await this.client.request(cmd, target, payload, {
      txn,
      onWaiting: viaRadio ? hooks.onWaitingForPedal : undefined,
    });
    if (f.status !== Status.Ok) {
      let detail: string | undefined;
      if (f.status === Status.Param && f.payload.length === 1) detail = CFG_ERR_TEXT[f.payload[0]];
      throw new CpError(f.status, f.payload, detail);
    }
    return f;
  }

  async connect(): Promise<HelloInfo> {
    const f = await this.call(Cmd.Hello, TARGET_SELF);
    this.info = parseHello(f.payload);
    if (this.info.cpVersion !== 1) throw new CpError(Status.Version, new Uint8Array(0));
    return this.info;
  }

  async getPedalInfo(h?: Hooks): Promise<HelloInfo> {
    const f = await this.call(Cmd.Hello, this.pedalTarget, undefined, h);
    this.pedalInfo = parseHello(f.payload);
    return this.pedalInfo;
  }

  async getConfig(h?: Hooks): Promise<PedalConfig> {
    const f = await this.call(Cmd.GetConfig, this.pedalTarget, undefined, h);
    const d = decodeConfig(f.payload);
    if (!d.ok) throw new CpError(Status.Param, new Uint8Array([d.error]), CFG_ERR_TEXT[d.error]);
    return d.config;
  }

  /** Commit a configuration edited from baseRevision. Returns the new revision.
   *  A timeout is retried once with the same txn (the device answers a duplicate
   *  without writing twice). */
  async setConfig(baseRevision: number, cfg: PedalConfig, h?: Hooks): Promise<number> {
    const blob = encodeConfig(cfg);
    const p = new Uint8Array(4 + blob.length);
    putLe32(p, 0, baseRevision);
    p.set(blob, 4);
    const txn = this.client.nextTxn();
    try {
      return getLe32((await this.call(Cmd.SetConfig, this.pedalTarget, p, h, txn)).payload, 0);
    } catch (e) {
      if (!(e instanceof TimeoutError)) throw e;
      return getLe32((await this.call(Cmd.SetConfig, this.pedalTarget, p, h, txn)).payload, 0);
    }
  }

  async factoryReset(h?: Hooks): Promise<number> {
    return getLe32((await this.call(Cmd.ResetConfig, this.pedalTarget, confirm(), h)).payload, 0);
  }

  async getPedalStatus(h?: Hooks): Promise<PedalStatus> {
    return parsePedalStatus((await this.call(Cmd.GetStatus, this.pedalTarget, undefined, h)).payload);
  }

  async getReceiverStatus(): Promise<ReceiverStatus> {
    return parseReceiverStatus((await this.call(Cmd.GetStatus, TARGET_SELF)).payload);
  }

  async getDiag(target: 'self' | 'pedal', h?: Hooks): Promise<number[]> {
    const t = target === 'pedal' ? this.pedalTarget : TARGET_SELF;
    return parseDiag((await this.call(Cmd.GetDiag, t, undefined, h)).payload);
  }

  /** receiver: open 30 s pairing window; pedal over USB: start pairing in its mode */
  async pairStart(): Promise<number> {
    return (await this.call(Cmd.PairStart, TARGET_SELF)).payload[0] ?? 30;
  }
  async unpair(): Promise<void> {
    await this.call(Cmd.Unpair, TARGET_SELF, confirm());
  }
  async releaseAll(h?: Hooks): Promise<void> {
    await this.call(Cmd.ReleaseAll, TARGET_SELF);
    if (this.isReceiver) await this.call(Cmd.ReleaseAll, TARGET_PEDAL, undefined, h).catch(() => undefined);
  }
  async reboot(target: 'self' | 'pedal'): Promise<void> {
    await this.call(Cmd.Reboot, target === 'pedal' ? this.pedalTarget : TARGET_SELF, confirm());
  }
  async close() {
    await this.pipe.close();
  }
}
