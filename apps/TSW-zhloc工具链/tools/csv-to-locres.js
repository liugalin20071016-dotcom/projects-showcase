// Write zh locres from <Pack>_translated.csv files (the format sync-update.js produces),
// then read back and verify. Refuses rows still marked TBT or empty.
// Used after a DLC update, once the TBT rows have been translated.
//
// usage: node tools/csv-to-locres.js <originalDir> [csvDir] [distDir]
//   originalDir  folder with the (new) en/en-GB locres, e.g. original/ or work/update/original
//   csvDir       default csv-sync/
//   distDir      default dist/
'use strict';
const fs = require('fs');
const path = require('path');
const { readLocres, writeLocres, rows, readCsv } = require('./locres');

const root = path.join(__dirname, '..');
const origDir = process.argv[2] && path.resolve(process.argv[2]);
const csvDir = path.resolve(process.argv[3] || path.join(root, 'csv-sync'));
const distDir = path.resolve(process.argv[4] || path.join(root, 'dist'));
if (!origDir) { console.error('usage: node tools/csv-to-locres.js <originalDir> [csvDir] [distDir]'); process.exit(1); }

const tokens = s => [...s.matchAll(/\{[^{}]*\}|<[^<>]*>|\[button\]/gi)].map(m => m[0]).sort().join(' ');
const nl = s => (s.match(/\r?\n/g) || []).length;
let errors = 0; const err = m => { console.log('ERR ' + m); errors++; };

const jobs = [];
(function walk(d) {
  for (const e of fs.readdirSync(d, { withFileTypes: true })) {
    const p = path.join(d, e.name);
    if (e.isDirectory()) walk(p);
    else { const m = /[\\/](TS2Prototype[\\/].*[\\/]Localization[\\/]([^\\/]+))[\\/](en|en-GB)[\\/]\2\.locres$/.exec(p); if (m) jobs.push({ pack: m[2], file: p, rel: m[1] }); }
  }
})(origDir);

const plan = [];
for (const j of jobs) {
  const csvFile = path.join(csvDir, `${j.pack}_translated.csv`);
  if (!fs.existsSync(csvFile)) { console.log(`${j.pack}: no csv, skipped`); continue; }
  const en = readLocres(fs.readFileSync(j.file)); const er = rows(en);
  const t = new Map(readCsv(csvFile).map(r => [r.key, r]));
  for (const r of er) {
    const c = t.get(r.id);
    if (!c) err(`${j.pack} ${r.id}: missing in csv`);
    else if (c.source !== r.text) err(`${j.pack} ${r.id}: csv source differs from locres (run sync-update.js first)`);
    else if (!c.target || c.target === 'TBT') err(`${j.pack} ${r.id}: still TBT`);
    else { if (tokens(c.target) !== tokens(r.text)) err(`${j.pack} ${r.id}: placeholders differ`); if (nl(c.target) !== nl(r.text)) err(`${j.pack} ${r.id}: newline count differs`); }
  }
  plan.push({ j, en, er, t });
}
if (errors) { console.log(`errors=${errors}; nothing written`); process.exit(1); }
for (const { j, en, er, t } of plan) {
  const out = path.join(distDir, j.rel, 'zh', j.pack + '.locres');
  fs.mkdirSync(path.dirname(out), { recursive: true });
  fs.writeFileSync(out, writeLocres(en, id => t.get(id).target));
  const zr = rows(readLocres(fs.readFileSync(out)));
  if (zr.length !== er.length || zr.some((z, i) => z.id !== er[i].id || z.text !== t.get(er[i].id).target)) err(`${j.pack}: read-back mismatch`);
  console.log(`${j.pack}: ${zr.length} keys -> ${path.relative(root, out)}`);
}
console.log(`errors=${errors}`);
process.exitCode = errors ? 1 : 0;
