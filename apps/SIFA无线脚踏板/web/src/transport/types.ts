/** A bidirectional pipe of 64 byte HID reports (WebHID vendor interface or the mock). */
export interface ReportPipe {
  readonly label: string;
  /** true for the simulated device: the UI must say so */
  readonly simulated: boolean;
  send(report: Uint8Array): Promise<void>;
  onReport(cb: (report: Uint8Array) => void): void;
  onDisconnect(cb: () => void): void;
  close(): Promise<void>;
}
