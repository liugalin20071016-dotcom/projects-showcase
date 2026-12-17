// UE4 pak v8–v11 reader (read-only) + v11 writer (uncompressed). Node stdlib only.
'use strict';
const fs = require('fs');
const zlib = require('zlib');
const crypto = require('crypto');

const PAK_MAGIC = 0x5A6F12E1;
const FOOTER_SIZE_V11 = 221; // guid16 + enc1 + magic4 + ver4 + off8 + size8 + hash20 + 5*32 names

class Buf {
  constructor(b, pos = 0) { this.b = b; this.p = pos; }
  u8() { return this.b[this.p++]; }
  u32() { const v = this.b.readUInt32LE(this.p); this.p += 4; return v; }
  i32() { const v = this.b.readInt32LE(this.p); this.p += 4; return v; }
  u64() { const v = this.b.readBigUInt64LE(this.p); this.p += 8; return v; }
  i64() { const v = this.b.readBigInt64LE(this.p); this.p += 8; return Number(v); }
  bytes(n) { const v = this.b.subarray(this.p, this.p + n); this.p += n; return v; }
  fstring() {
    const len = this.i32();
    if (len === 0) return '';
    if (len > 0) { const s = this.b.toString('latin1', this.p, this.p + len - 1); this.p += len; return s; }
    const n = -len; const s = this.b.toString('utf16le', this.p, this.p + (n - 1) * 2); this.p += n * 2; return s;
  }
}

function readAt(fd, pos, len) {
  const b = Buffer.alloc(len);
  let off = 0;
  while (off < len) {
    const n = fs.readSync(fd, b, off, len - off, pos + off);
    if (n <= 0) throw new Error('short read');
    off += n;
  }
  return b;
}

function openPak(path) {
  const fd = fs.openSync(path, 'r');
  const size = fs.fstatSync(fd).size;
  const footer = readAt(fd, size - FOOTER_SIZE_V11, FOOTER_SIZE_V11);
  const r = new Buf(footer);
  const guid = r.bytes(16);
  const encIndex = r.u8();
  const magic = r.u32();
  if (magic !== PAK_MAGIC) throw new Error(`bad magic in ${path}: ${magic.toString(16)}`);
  const version = r.u32();
  if (version < 10) throw new Error(`pak version ${version} not supported (need >=10)`);
  const indexOffset = r.i64(), indexSize = r.i64();
  const indexHash = r.bytes(20);
  const compression = [];
  for (let i = 0; i < 5; i++) {
    const nb = r.bytes(32); const z = nb.indexOf(0);
    const name = nb.toString('ascii', 0, z < 0 ? 32 : z);
    if (name) compression.push(name);
  }
  if (encIndex) throw new Error('encrypted index not supported');
  const index = readAt(fd, indexOffset, indexSize);
  const idxSha = crypto.createHash('sha1').update(index).digest();
  const ir = new Buf(index);
  const mountPoint = ir.fstring();
  const numEntries = ir.i32();
  const pathHashSeed = ir.u64();
  let phi = null, fdi = null;
  if (ir.u32()) phi = { offset: ir.i64(), size: ir.i64(), hash: ir.bytes(20) };
  if (ir.u32()) fdi = { offset: ir.i64(), size: ir.i64(), hash: ir.bytes(20) };
  const encSize = ir.i32();
  const encoded = ir.bytes(encSize);
  const filesNum = ir.i32();
  const plainEntries = [];
  for (let i = 0; i < filesNum; i++) plainEntries.push(readFullEntry(ir, version));
  if (!fdi) throw new Error('pak has no full directory index');
  const dirBuf = readAt(fd, fdi.offset, fdi.size);
  const dr = new Buf(dirBuf);
  const files = [];
  const dirCount = dr.i32();
  for (let d = 0; d < dirCount; d++) {
    const dir = dr.fstring();
    const fc = dr.i32();
    for (let f = 0; f < fc; f++) {
      const name = dr.fstring();
      const loc = dr.i32();
      const entry = loc >= 0 ? decodeEntry(encoded, loc, version) : plainEntries[-loc - 1];
      const p = (dir === '/' ? '' : dir) + name;
      files.push({ path: p.replace(/^\//, ''), entry, encodedLoc: loc });
    }
  }
  return {
    path, fd, size, version, mountPoint, numEntries, pathHashSeed, phi, fdi, indexOffset, indexSize,
    indexHashOk: idxSha.equals(indexHash), compression, files, encoded, guid,
    close() { fs.closeSync(fd); },
  };
}

function readFullEntry(r, version) {
  const e = {};
  e.offset = r.i64(); e.size = r.i64(); e.uncompressedSize = r.i64();
  e.compressionMethod = r.u32();
  e.hash = r.bytes(20);
  e.blocks = [];
  if (e.compressionMethod !== 0) {
    const n = r.u32();
    for (let i = 0; i < n; i++) e.blocks.push({ start: r.i64(), end: r.i64() });
  }
  e.encrypted = (r.u8() & 1) !== 0;
  e.blockSize = r.u32();
  return e;
}

function decodeEntry(buf, pos, version) {
  const r = new Buf(buf, pos);
  const v = r.u32();
  let blockSize = (v & 0x3f) === 0x3f ? r.u32() : (v & 0x3f) << 11;
  const method = (v >>> 23) & 0x3f;
  const off32 = (v & (1 << 31)) !== 0, usize32 = (v & (1 << 30)) !== 0, size32 = (v & (1 << 29)) !== 0;
  const encrypted = (v & (1 << 22)) !== 0;
  const nBlocks = (v >>> 6) & 0xffff;
  const offset = off32 ? r.u32() : r.i64();
  const uncompressedSize = usize32 ? r.u32() : r.i64();
  const size = method !== 0 ? (size32 ? r.u32() : r.i64()) : uncompressedSize;
  const e = { offset, size, uncompressedSize, compressionMethod: method, encrypted, blockSize, nBlocks };
  return e;
}

// Read the inline header at entry.offset to get exact (relative) block offsets, then decompress.
function readFile(pak, file) {
  const e = file.entry;
  if (e.encrypted) throw new Error('encrypted entry: ' + file.path);
  const nb = e.nBlocks !== undefined ? e.nBlocks : (e.blocks ? e.blocks.length : 0);
  const head = readAt(pak.fd, e.offset, Math.min(53 + 4 + 16 * nb, pak.size - e.offset));
  const r = new Buf(head);
  const inl = readFullEntry(r, pak.version);
  const hdrLen = r.p;
  if (inl.size !== e.size || inl.uncompressedSize !== e.uncompressedSize || inl.compressionMethod !== e.compressionMethod)
    throw new Error('inline header mismatch for ' + file.path);
  if (e.compressionMethod === 0) {
    return readAt(pak.fd, e.offset + hdrLen, e.size);
  }
  const method = pak.compression[e.compressionMethod - 1];
  if (!/^zlib$/i.test(method)) throw new Error('unsupported compression ' + method);
  const parts = [];
  for (const b of inl.blocks) {
    // v5+ : block offsets are relative to entry start
    const raw = readAt(pak.fd, e.offset + b.start, b.end - b.start);
    parts.push(zlib.inflateSync(raw));
  }
  const out = Buffer.concat(parts);
  if (out.length !== e.uncompressedSize) throw new Error('size mismatch after inflate: ' + file.path);
  return out;
}

// FNV-1a 64 as used by FPakFile::HashPath (v11 = Fnv64BugFix): lowercase path, UTF-16LE bytes, offset basis + seed.
function hashPath(relPath, seed) {
  const prime = 0x100000001b3n, mask = 0xffffffffffffffffn;
  let h = (0xcbf29ce484222325n + BigInt(seed)) & mask;
  const bytes = Buffer.from(relPath.toLowerCase(), 'utf16le');
  for (const c of bytes) { h ^= BigInt(c); h = (h * prime) & mask; }
  return h;
}

// Read the path-hash index of an existing pak (used to self-test hashPath).
function readPathHashIndex(pak) {
  if (!pak.phi) return null;
  const b = readAt(pak.fd, pak.phi.offset, pak.phi.size);
  const r = new Buf(b);
  const n = r.i32();
  const m = new Map();
  for (let i = 0; i < n; i++) { const h = r.u64(); const loc = r.i32(); m.set(h, loc); }
  return m;
}

// ---------- writer ----------
function fstr(s) {
  if (s === '') return Buffer.from([0, 0, 0, 0]);
  const ascii = /^[\x00-\x7f]*$/.test(s);
  if (ascii) { const b = Buffer.alloc(4 + s.length + 1); b.writeInt32LE(s.length + 1, 0); b.write(s, 4, 'latin1'); return b; }
  const n = s.length + 1; const b = Buffer.alloc(4 + n * 2); b.writeInt32LE(-n, 0); b.write(s, 4, 'utf16le'); return b;
}
const i32b = v => { const b = Buffer.alloc(4); b.writeInt32LE(v); return b; };
const u32b = v => { const b = Buffer.alloc(4); b.writeUInt32LE(v >>> 0); return b; };
const i64b = v => { const b = Buffer.alloc(8); b.writeBigInt64LE(BigInt(v)); return b; };
const u64b = v => { const b = Buffer.alloc(8); b.writeBigUInt64LE(BigInt(v)); return b; };
const sha1 = b => crypto.createHash('sha1').update(b).digest();

// files: [{path: 'TS2Prototype/Plugins/...', data: Buffer}] ; writes uncompressed pak v11.
function writePak(outPath, files, { mountPoint = '../../../', pathHashSeed = 0 } = {}) {
  files = [...files].sort((a, b) => a.path.localeCompare(b.path));
  const chunks = []; let pos = 0;
  const entries = [];
  for (const f of files) {
    const hash = sha1(f.data);
    const hdr = Buffer.concat([i64b(0), i64b(f.data.length), i64b(f.data.length), u32b(0), hash, Buffer.from([0]), u32b(0)]);
    entries.push({ path: f.path, offset: pos, size: f.data.length, hash });
    chunks.push(hdr, f.data); pos += hdr.length + f.data.length;
  }
  // encoded entries
  const enc = []; let encPos = 0;
  for (const e of entries) {
    const off32 = e.offset <= 0xffffffff, sz32 = e.size <= 0xffffffff;
    const flags = ((off32 ? 1 : 0) << 31) | ((sz32 ? 1 : 0) << 30) | ((sz32 ? 1 : 0) << 29);
    const parts = [u32b(flags), off32 ? u32b(e.offset) : i64b(e.offset), sz32 ? u32b(e.size) : i64b(e.size)];
    const b = Buffer.concat(parts);
    e.encLoc = encPos; encPos += b.length; enc.push(b);
  }
  const encBuf = Buffer.concat(enc);
  // directory index: map dir -> [(name, loc)]
  const dirs = new Map();
  const addDir = d => { if (!dirs.has(d)) dirs.set(d, []); };
  addDir('/');
  // Directory keys are relative to the mount point with no leading slash ("TS2Prototype/Plugins/"),
  // as UnrealPak/repak write them; only the root directory is "/". A leading slash makes the engine
  // mount the pak but find none of its files.
  for (const e of entries) {
    const segs = e.path.split('/');
    let d = '';
    for (let i = 0; i < segs.length - 1; i++) { d += segs[i] + '/'; addDir(d); }
    dirs.get(d || '/').push([segs[segs.length - 1], e.encLoc]);
  }
  const dirParts = [i32b(dirs.size)];
  for (const [d, list] of dirs) {
    dirParts.push(fstr(d), i32b(list.length));
    for (const [n, loc] of list) dirParts.push(fstr(n), i32b(loc));
  }
  const fdiBuf = Buffer.concat(dirParts);
  const phiParts = [i32b(entries.length)];
  for (const e of entries) phiParts.push(u64b(hashPath(e.path, pathHashSeed)), i32b(e.encLoc));
  phiParts.push(u32b(0)); // empty pruned directory index
  const phiBuf = Buffer.concat(phiParts);
  const dataEnd = pos;
  // layout: data | primary index | path hash index | full dir index | footer
  const buildPrimary = (phiOff, fdiOff) => Buffer.concat([
    fstr(mountPoint), i32b(entries.length), u64b(pathHashSeed),
    u32b(1), i64b(phiOff), i64b(phiBuf.length), sha1(phiBuf),
    u32b(1), i64b(fdiOff), i64b(fdiBuf.length), sha1(fdiBuf),
    i32b(encBuf.length), encBuf, i32b(0),
  ]);
  let primary = buildPrimary(0, 0);
  const phiOff = dataEnd + primary.length, fdiOff = phiOff + phiBuf.length;
  primary = buildPrimary(phiOff, fdiOff);
  const names = Buffer.alloc(32 * 5);
  const footer = Buffer.concat([Buffer.alloc(16), Buffer.from([0]), u32b(PAK_MAGIC), u32b(11),
    i64b(dataEnd), i64b(primary.length), sha1(primary), names]);
  if (footer.length !== FOOTER_SIZE_V11) throw new Error('footer size');
  fs.writeFileSync(outPath, Buffer.concat([...chunks, primary, phiBuf, fdiBuf, footer]));
  return { entries: entries.length, size: dataEnd + primary.length + phiBuf.length + fdiBuf.length + footer.length };
}

module.exports = { openPak, readFile, hashPath, readPathHashIndex, writePak };

// CLI: node pak.js list <pak> [regex]
if (require.main === module) {
  const [cmd, p, re] = process.argv.slice(2);
  if (cmd === 'list') {
    const pak = openPak(p);
    console.error(`version=${pak.version} mount=${pak.mountPoint} entries=${pak.numEntries} files=${pak.files.length} indexHashOk=${pak.indexHashOk} compression=${pak.compression.join(',')}`);
    const rx = re ? new RegExp(re, 'i') : null;
    for (const f of pak.files) if (!rx || rx.test(f.path)) console.log(f.path + '\t' + f.entry.uncompressedSize);
    pak.close();
  } else if (cmd === 'hashtest') {
    const pak = openPak(p);
    const phi = readPathHashIndex(pak);
    let ok = 0, bad = 0;
    for (const f of pak.files) { const h = hashPath(f.path, pak.pathHashSeed); if (phi.has(h) && phi.get(h) === f.encodedLoc) ok++; else bad++; }
    console.log(`seed=${pak.pathHashSeed} phiEntries=${phi.size} ok=${ok} bad=${bad}`);
    pak.close();
  } else {
    console.log('usage: node pak.js list <pak> [regex] | hashtest <pak>');
  }
}
