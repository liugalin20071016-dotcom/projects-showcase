// Real hardware: WebHID on the vendor-defined interface (usage page 0xFF00).
import type { ReportPipe } from './types';

export const SIFA_FILTERS: HIDDeviceFilter[] = [{ vendorId: 0x1209, usagePage: 0xff00 }];

export function webHidAvailable(): boolean {
  return typeof navigator !== 'undefined' && 'hid' in navigator && window.isSecureContext;
}

export class WebHidPipe implements ReportPipe {
  readonly simulated = false;
  readonly label: string;
  private reportCbs: ((r: Uint8Array) => void)[] = [];
  private discCbs: (() => void)[] = [];
  private onInput = (e: HIDInputReportEvent) => {
    if (e.reportId !== 0) return;
    const r = new Uint8Array(e.data.buffer, e.data.byteOffset, e.data.byteLength).slice();
    this.reportCbs.forEach((cb) => cb(r));
  };
  private onDisc = (e: HIDConnectionEvent) => {
    if (e.device === this.dev) this.discCbs.forEach((cb) => cb());
  };

  private constructor(private dev: HIDDevice) {
    this.label = dev.productName || 'SIFA';
    dev.addEventListener('inputreport', this.onInput);
    navigator.hid.addEventListener('disconnect', this.onDisc);
  }

  /** Ask the user to pick a device (must be called from a click handler). */
  static async request(): Promise<WebHidPipe | null> {
    const devs = await navigator.hid.requestDevice({ filters: SIFA_FILTERS });
    const dev = devs.find((d) => d.collections.some((c) => c.usagePage === 0xff00));
    if (!dev) return null;
    if (!dev.opened) await dev.open();
    return new WebHidPipe(dev);
  }

  async send(report: Uint8Array): Promise<void> {
    const r = new Uint8Array(64);
    r.set(report.subarray(0, 64));
    await this.dev.sendReport(0, r);
  }
  onReport(cb: (r: Uint8Array) => void) {
    this.reportCbs.push(cb);
  }
  onDisconnect(cb: () => void) {
    this.discCbs.push(cb);
  }
  async close() {
    this.dev.removeEventListener('inputreport', this.onInput);
    navigator.hid.removeEventListener('disconnect', this.onDisc);
    if (this.dev.opened) await this.dev.close();
  }
}
