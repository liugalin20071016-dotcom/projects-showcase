// Pack everything under dist/ into an uncompressed pak v11, then read it back and verify.
// usage: node tools/build-pak.js [out.pak] [distDir]
//   default out: build/ZHLoc-supplement.pak   default dist: dist/
// Mount point is "../../../" (same as `repak pack` used by tswloc), so the paths inside the pak
// start with TS2Prototype/... exactly as under dist/.
'use strict';
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');
const { openPak, readFile, writePak, readPathHashIndex, hashPath } = require('./pak');

const root = path.join(__dirname, '..');
const out = path.resolve(process.argv[2] || path.join(root, 'build', 'ZHLoc-supplement.pak'));
const dist = path.resolve(process.argv[3] || path.join(root, 'dist'));

const files = [];
(function walk(dir) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, e.name);
    if (e.isDirectory()) walk(p);
    else files.push({ path: path.relative(dist, p).split(path.sep).join('/'), data: fs.readFileSync(p) });
  }
})(dist);
if (!files.length) throw new Error('dist is empty');
fs.mkdirSync(path.dirname(out), { recursive: true });
const res = writePak(out, files);
console.log(`wrote ${out}: ${res.entries} files, ${res.size} bytes`);

// ---- read back ----
let errors = 0;
const pak = openPak(out);
console.log(`pak v${pak.version}, mount "${pak.mountPoint}", ${pak.files.length} entries`);
const inPak = new Map(pak.files.map(f => [f.path, f]));
for (const f of files) {
  const e = inPak.get(f.path);
  if (!e) { console.log('ERR missing in pak: ' + f.path); errors++; continue; }
  const data = readFile(pak, e);
  const ok = data.equals(f.data);
  if (!ok) { console.log('ERR content differs: ' + f.path); errors++; }
  console.log(`  ${ok ? 'OK ' : 'BAD'} ${data.length.toString().padStart(7)}  sha1=${crypto.createHash('sha1').update(data).digest('hex').slice(0, 12)}  ${f.path}`);
}
if (pak.files.length !== files.length) { console.log(`ERR entry count ${files.length} -> ${pak.files.length}`); errors++; }
// path-hash index must match FNV-64 of every path
try {
  const phi = readPathHashIndex(pak);
  for (const f of files) {
    const h = hashPath(f.path, pak.pathHashSeed);
    if (!phi.has(h)) { console.log('ERR path hash missing: ' + f.path); errors++; }
  }
} catch (e) { console.log('WARN path hash index check skipped: ' + e.message); }
pak.close && pak.close();
console.log(`errors=${errors}`);
process.exitCode = errors ? 1 : 0;
