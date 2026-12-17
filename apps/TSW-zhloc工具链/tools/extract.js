// Extract only the English locres files from a DLC pak into original/ (keeping pak paths),
// export each pack to csv/<Pack>.locres.csv, and print stats.
// usage: node tools/extract.js <DLC.pak> [rootDir]
'use strict';
const fs = require('fs');
const path = require('path');
const { openPak, readFile } = require('./pak');
const { readLocres, rows, writeLocres, writeCsv } = require('./locres');

const pakPath = process.argv[2];
const root = process.argv[3] || path.join(__dirname, '..');
if (!pakPath) { console.error('usage: node tools/extract.js <DLC.pak> [rootDir]'); process.exit(1); }

const RE = /^TS2Prototype\/Plugins\/DLC\/([^/]+)\/Content\/Localization\/([^/]+)\/([^/]+)\/([^/]+)\.locres$/;
const pak = openPak(pakPath);
const packs = new Map();
for (const f of pak.files) {
  const m = RE.exec(f.path); if (!m) continue;
  const [, plugin, target, culture] = m;
  if (!packs.has(target)) packs.set(target, { plugin, cultures: {} });
  packs.get(target).cultures[culture] = f;
}
fs.mkdirSync(path.join(root, 'csv'), { recursive: true });
const stats = [];
for (const [pack, info] of [...packs].sort()) {
  const cultures = Object.keys(info.cultures).sort();
  const zh = cultures.filter(c => /^zh/i.test(c));
  const src = info.cultures['en'] || info.cultures['en-GB'];
  if (!src) { console.log(`${pack}: no en/en-GB (cultures: ${cultures})`); continue; }
  const data = readFile(pak, src);
  const out = path.join(root, 'original', src.path);
  fs.mkdirSync(path.dirname(out), { recursive: true });
  fs.writeFileSync(out, data);
  const loc = readLocres(data);
  // self-test: identity rewrite must reproduce identical bytes
  const same = writeLocres(loc, (id, t) => t).equals(data);
  const r = rows(loc);
  const uniq = new Set(r.map(x => x.text));
  const chars = [...uniq].reduce((a, s) => a + s.length, 0);
  writeCsv(path.join(root, 'csv', `${pack}.locres.csv`), ['key', 'source', 'target'], r.map(x => [x.id, x.text, '']));
  stats.push({ pack, cultures: cultures.join(' '), zh: zh.join(' ') || '-', locresVersion: loc.version, rows: r.length, unique: uniq.size, uniqueChars: chars, identityRoundtrip: same });
}
console.table(stats);
fs.writeFileSync(path.join(root, 'original', 'stats.json'), JSON.stringify(stats, null, 2));
pak.close();
