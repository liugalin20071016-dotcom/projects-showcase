// Extract the German (de) locres files from the DLC pak into original/ (keeping pak paths)
// and build translate/德文对照.csv: one row per translation id with its English source
// and the German text(s) found under the same pack/key.
// usage: node tools/extract-de.js <DLC.pak>
'use strict';
const fs = require('fs');
const path = require('path');
const { openPak, readFile } = require('./pak');
const { readLocres, rows, readCsv, writeCsv } = require('./locres');

const pakPath = process.argv[2];
if (!pakPath) { console.error('usage: node tools/extract-de.js <DLC.pak>'); process.exit(1); }
const root = path.join(__dirname, '..');
const RE = /^TS2Prototype\/Plugins\/DLC\/([^/]+)\/Content\/Localization\/([^/]+)\/de\/([^/]+)\.locres$/;

const pak = openPak(pakPath);
const de = new Map(); // "pack:key" -> German text
let files = 0;
for (const f of pak.files) {
  const m = RE.exec(f.path); if (!m) continue;
  const pack = m[2];
  const data = readFile(pak, f);
  const out = path.join(root, 'original', f.path);
  fs.mkdirSync(path.dirname(out), { recursive: true });
  fs.writeFileSync(out, data);
  for (const r of rows(readLocres(data))) de.set(`${pack}:${r.id}`, r.text);
  files++;
}
pak.close();

// id_key对照.csv: id,pack,key,source
const idRows = readCsv(path.join(root, 'translate', 'id_key对照.csv'));
const byId = new Map();
let missing = 0;
for (const { id, pack, key, source } of idRows) {
  if (!byId.has(id)) byId.set(id, { source, de: new Set() });
  const t = de.get(`${pack}:${key}`);
  if (t === undefined) missing++; else byId.get(id).de.add(t);
}
const out = [];
let same = 0, none = 0;
for (const [id, v] of byId) {
  const d = [...v.de];
  if (!d.length) none++;
  else if (d.length === 1 && d[0] === v.source) same++;
  out.push([id, v.source, d.join(' ｜ ')]);
}
writeCsv(path.join(root, 'translate', '德文对照.csv'), ['id', '英文', '德文'], out);
console.log(`de locres files: ${files}; ids: ${byId.size}; keys without German: ${missing}; ids without German: ${none}; ids where German == English: ${same}`);
