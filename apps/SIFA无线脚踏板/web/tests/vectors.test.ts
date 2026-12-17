// Byte-exact comparison with protocol/test-vectors.json, generated from the firmware C code
// by tests/host/gen_vectors.c (scripts/test-host.ps1).
import { describe, expect, it } from 'vitest';
import vectors from '../../protocol/test-vectors.json';
import { fromHex, toHex } from '../src/protocol/bytes';
import { crc16, crc32 } from '../src/protocol/crc';
import { CFG_ERR_NAMES, decodeConfig, encodeConfig, macroDurationMs, PedalConfig } from '../src/protocol/config';
import { decodeFrame, encodeFrame, makeChunks, Reassembler } from '../src/protocol/cp';

const enc = new TextEncoder();

describe('test vectors from firmware', () => {
  it('crc', () => {
    expect(crc16(enc.encode('123456789'))).toBe(vectors.crc16_123456789);
    expect(crc32(enc.encode('123456789'))).toBe(vectors.crc32_123456789);
    expect(vectors.crc16_123456789).toBe(0x29b1);
    expect(vectors.crc32_123456789).toBe(0xcbf43926);
  });

  for (const v of vectors.configs) {
    it(`config ${v.name}`, () => {
      const cfg = v.config as PedalConfig;
      expect(toHex(encodeConfig(cfg))).toBe(v.blob);
      const d = decodeConfig(fromHex(v.blob));
      expect(d.ok).toBe(v.valid);
      if (d.ok) expect(d.config).toEqual(cfg);
      expect(macroDurationMs(cfg)).toBe(v.macroDurationMs);
    });
  }

  for (const v of vectors.invalidConfigs) {
    it(`invalid config ${v.name}`, () => {
      const d = decodeConfig(fromHex(v.blob));
      expect(d.ok).toBe(false);
      if (!d.ok) {
        expect(d.error).toBe(v.error);
        expect(CFG_ERR_NAMES[d.error]).toBe(v.errorName);
      }
    });
  }

  for (const v of vectors.frames) {
    it(`frame ${v.name}`, () => {
      const f = { cmd: v.cmd, target: v.target, txn: v.txn, status: v.status, payload: fromHex(v.payload) };
      const bytes = encodeFrame(f);
      expect(toHex(bytes)).toBe(v.frame);
      const d = decodeFrame(bytes);
      expect(d.ok).toBe(true);
      if (d.ok) expect(d.frame).toEqual(f);
      const reports = makeChunks(bytes);
      expect(reports.map(toHex)).toEqual(v.reports64);
      const r = new Reassembler();
      const res = v.reports64.map((h: string) => r.push(fromHex(h)));
      expect(res[res.length - 1]).toBe('done');
      expect(toHex(r.frame())).toBe(v.frame);
    });
  }
});
