// UE4 .locres reader/writer (versions 0–3). Node stdlib only.
'use strict';
const fs = require('fs');

const MAGIC = Buffer.from([0x0E, 0x14, 0x74, 0x75, 0x67, 0x4A, 0x03, 0xFC, 0x4A, 0x15, 0x90, 0x9D, 0xC3, 0x37, 0x7F, 0x1B]);

function rd(b) {
  let p = 0;
  return {
    get pos() { return p; }, set pos(v) { p = v; },
    u8: () => b[p++],
    u32: () => { const v = b.readUInt32LE(p); p += 4; return v; },
    i32: () => { const v = b.readInt32LE(p); p += 4; return v; },
    i64: () => { const v = Number(b.readBigInt64LE(p)); p += 8; return v; },
    fstr: () => {
      const len = b.readInt32LE(p); p += 4;
      if (len === 0) return '';
      if (len > 0) { const s = b.toString('latin1', p, p + len - 1); p += len; return s; }
      const n = -len; const s = b.toString('utf16le', p, p + (n - 1) * 2); p += n * 2; return s;
    },
  };
}

// returns {version, namespaces:[{name, hash, keys:[{key, hash, sourceHash, index}]}], strings:[{text, refCount}]}
function readLocres(buf) {
  const r = rd(buf);
  let version = 0;
  if (buf.subarray(0, 16).equals(MAGIC)) { r.pos = 16; version = r.u8(); }
  if (version === 0) throw new Error('legacy locres (v0) not supported');
  const strOff = r.i64();
  const save = r.pos;
  r.pos = strOff;
  const nStr = r.i32();
  const strings = [];
  for (let i = 0; i < nStr; i++) {
    const text = r.fstr();
    const refCount = version >= 3 ? r.i32() : -1;
    strings.push({ text, refCount });
  }
  const strEnd = r.pos;
  r.pos = save;
  const entriesCount = version >= 2 ? r.u32() : -1;
  const nNs = r.u32();
  const namespaces = [];
  for (let i = 0; i < nNs; i++) {
    const hash = version >= 2 ? r.u32() : null;
    const name = r.fstr();
    const nKeys = r.u32();
    const keys = [];
    for (let k = 0; k < nKeys; k++) {
      const khash = version >= 2 ? r.u32() : null;
      const key = r.fstr();
      const sourceHash = r.u32();
      const index = r.i32();
      keys.push({ key, hash: khash, sourceHash, index });
    }
    namespaces.push({ name, hash, keys });
  }
  if (r.pos !== strOff) throw new Error(`namespace table ends at ${r.pos}, string table at ${strOff}`);
  if (strEnd !== buf.length) throw new Error(`trailing bytes after string table (${strEnd} vs ${buf.length})`);
  return { version, entriesCount, namespaces, strings };
}

// Flatten to rows: [{ns, key, id:'ns/key', text}]
function rows(loc) {
  const out = [];
  for (const ns of loc.namespaces) for (const k of ns.keys) out.push({ ns: ns.name, key: k.key, id: ns.name + '/' + k.key, text: loc.strings[k.index].text });
  return out;
}

function fstrBuf(s) {
  // UE writes empty FTextKey/FString here as length 1 + NUL; keep that to stay byte-identical
  if (s === '') return Buffer.from([1, 0, 0, 0, 0]);
  if (/^[\x00-\x7f]*$/.test(s)) { const b = Buffer.alloc(4 + s.length + 1); b.writeInt32LE(s.length + 1, 0); b.write(s, 4, 'latin1'); return b; }
  const n = s.length + 1; const b = Buffer.alloc(4 + n * 2); b.writeInt32LE(-n, 0); b.write(s, 4, 'utf16le'); return b;
}

// Write a locres with the same version, namespace/key order and all hashes as `loc`,
// replacing each key's text via translate(id, originalText) -> newText.
function writeLocres(loc, translate) {
  const { version } = loc;
  const strings = []; const strIdx = new Map();
  const parts = [];
  const u32 = v => { const b = Buffer.alloc(4); b.writeUInt32LE(v >>> 0); return b; };
  const i32 = v => { const b = Buffer.alloc(4); b.writeInt32LE(v); return b; };
  let entries = 0;
  for (const ns of loc.namespaces) {
    if (version >= 2) parts.push(u32(ns.hash));
    parts.push(fstrBuf(ns.name), u32(ns.keys.length));
    for (const k of ns.keys) {
      const id = ns.name + '/' + k.key;
      const t = translate(id, loc.strings[k.index].text);
      let idx = strIdx.get(t);
      if (idx === undefined) { idx = strings.length; strings.push({ text: t, refCount: 0 }); strIdx.set(t, idx); }
      strings[idx].refCount++;
      if (version >= 2) parts.push(u32(k.hash));
      parts.push(fstrBuf(k.key), u32(k.sourceHash), i32(idx));
      entries++;
    }
  }
  const head = [MAGIC, Buffer.from([version])];
  const nsTable = Buffer.concat([...(version >= 2 ? [u32(entries)] : []), u32(loc.namespaces.length), ...parts]);
  const strOff = 16 + 1 + 8 + nsTable.length;
  const off = Buffer.alloc(8); off.writeBigInt64LE(BigInt(strOff));
  const sp = [i32(strings.length)];
  for (const s of strings) { sp.push(fstrBuf(s.text)); if (version >= 3) sp.push(i32(s.refCount)); }
  return Buffer.concat([...head, off, nsTable, ...sp]);
}

// ---- CSV (tswloc-compatible: key,source,target; UTF-8 BOM; RFC4180 quoting) ----
function csvField(s) { return /[",\r\n]/.test(s) || /^\s|\s$/.test(s) ? '"' + s.replace(/"/g, '""') + '"' : s; }
function writeCsv(file, header, data) {
  const lines = [header.join(',')];
  for (const row of data) lines.push(row.map(v => csvField(v ?? '')).join(','));
  fs.writeFileSync(file, '﻿' + lines.join('\r\n') + '\r\n', 'utf8');
}
function readCsv(file) {
  let s = fs.readFileSync(file, 'utf8');
  if (s.charCodeAt(0) === 0xfeff) s = s.slice(1);
  const out = []; let row = []; let f = ''; let q = false; let i = 0; let fieldStarted = false;
  while (i < s.length) {
    const c = s[i];
    if (q) {
      if (c === '"') { if (s[i + 1] === '"') { f += '"'; i += 2; continue; } q = false; i++; continue; }
      f += c; i++; continue;
    }
    if (c === '"' && f === '') { q = true; i++; continue; }
    if (c === ',') { row.push(f); f = ''; i++; continue; }
    if (c === '\r' && s[i + 1] === '\n') { i++; continue; }
    if (c === '\n') { row.push(f); out.push(row); row = []; f = ''; i++; continue; }
    f += c; i++;
  }
  if (f !== '' || row.length) { row.push(f); out.push(row); }
  const header = out.shift();
  return out.map(r => Object.fromEntries(header.map((h, j) => [h, r[j] ?? ''])));
}

module.exports = { readLocres, writeLocres, rows, readCsv, writeCsv, MAGIC };

if (require.main === module) {
  const [cmd, a, b] = process.argv.slice(2);
  if (cmd === 'info') {
    const l = readLocres(fs.readFileSync(a));
    console.log(`version=${l.version} entries=${l.entriesCount} namespaces=${l.namespaces.length} strings=${l.strings.length}`);
  } else if (cmd === 'export') {
    const l = readLocres(fs.readFileSync(a));
    writeCsv(b, ['key', 'source', 'target'], rows(l).map(r => [r.id, r.text, '']));
  } else console.log('usage: node locres.js info <locres> | export <locres> <csv>');
}
