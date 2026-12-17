// Apply class-A judgments to the tswloc clone: change only the target field of the matching
// rows in tswloc/csv/<Pack>_translated.csv (every other byte untouched), then rebuild
// tswloc/dist/.../zh/<Pack>.locres for the touched packs from the updated CSV.
// usage: node tools/upstream-apply.js <判断表.csv> [pack ...]   (no packs = all packs in the table)
'use strict';
const fs = require('fs');
const path = require('path');
const { readLocres, writeLocres, rows, readCsv } = require('./locres');

const root = path.join(__dirname, '..');
const repo = path.join(root, 'tswloc');
const [judgeFile, ...packFilter] = process.argv.slice(2);
if (!judgeFile) { console.error('usage: node tools/upstream-apply.js <判断表.csv> [pack ...]'); process.exit(1); }

// CSV tokenizer that keeps byte-exact offsets of every field.
function tokenize(text) {
  const recs = []; let i = 0; const n = text.length;
  if (text.charCodeAt(0) === 0xfeff) i = 1;
  while (i < n) {
    const fields = [];
    for (;;) {
      const start = i; let quoted = false;
      if (text[i] === '"') {
        quoted = true; i++;
        for (;;) { if (text[i] === '"') { if (text[i + 1] === '"') { i += 2; continue; } i++; break; } i++; }
      } else { while (i < n && text[i] !== ',' && text[i] !== '\n' && text[i] !== '\r') i++; }
      fields.push({ start, end: i, quoted });
      if (text[i] === ',') { i++; continue; }
      break;
    }
    if (text[i] === '\r') i++;
    if (text[i] === '\n') i++;
    recs.push(fields);
  }
  return recs;
}
const unq = (text, f) => { const s = text.slice(f.start, f.end); return f.quoted ? s.slice(1, -1).replace(/""/g, '"') : s; };
const enc = (v, wasQuoted) => (wasQuoted || /[",\r\n]/.test(v)) ? '"' + v.replace(/"/g, '""') + '"' : v;
const tokens = s => [...s.matchAll(/\{[^{}]*\}|<[^<>]*>|\[button\]/gi)].map(m => m[0]).sort().join(' ');
const nl = s => (s.match(/\r?\n/g) || []).length;

// 1. class-A decisions keyed by pack + source + upstream target
const judge = readCsv(judgeFile).filter(r => r['分类'] === 'A' && (!packFilter.length || packFilter.includes(r.pack)));
const decide = new Map();
for (const r of judge) decide.set(`${r.pack}\u0001${r['原文']}\u0001${r['联络线']}`, r['提交用译文']);
const packs = [...new Set(judge.map(r => r.pack))].sort();
console.log(`class-A rows: ${judge.length}; packs: ${packs.join(', ')}`);

let errors = 0; const changedKeys = {};
for (const pack of packs) {
  const csvPath = path.join(repo, 'csv', `${pack}_translated.csv`);
  const text = fs.readFileSync(csvPath, 'utf8');
  const recs = tokenize(text);
  const edits = []; const newMap = new Map();
  for (const f of recs.slice(1)) {
    if (f.length < 3) continue;
    const key = unq(text, f[0]), source = unq(text, f[1]), target = unq(text, f[2]);
    const want = decide.get(`${pack}\u0001${source}\u0001${target}`);
    if (want === undefined || want === target) { newMap.set(key, target); continue; }
    if (tokens(want) !== tokens(source)) { console.log(`ERR ${pack} ${key}: placeholders differ`); errors++; }
    if (nl(want) !== nl(source)) { console.log(`ERR ${pack} ${key}: newline count differs`); errors++; }
    edits.push({ start: f[2].start, end: f[2].end, value: enc(want, f[2].quoted) });
    newMap.set(key, want);
  }
  // splice from the end so offsets stay valid
  let out = text;
  for (const e of edits.sort((a, b) => b.start - a.start)) out = out.slice(0, e.start) + e.value + out.slice(e.end);
  fs.writeFileSync(csvPath, out, 'utf8');
  changedKeys[pack] = edits.length;

  // verify CSV: only the intended rows changed
  const before = new Map(tokenize(text).slice(1).filter(f => f.length >= 3).map(f => [unq(text, f[0]), unq(text, f[2])]));
  const afterRecs = tokenize(out).slice(1).filter(f => f.length >= 3);
  let diff = 0;
  for (const f of afterRecs) { const k = unq(out, f[0]); if (unq(out, f[2]) !== before.get(k)) diff++; }
  if (diff !== edits.length || afterRecs.length !== before.size) { console.log(`ERR ${pack}: csv diff ${diff} vs edits ${edits.length}`); errors++; }

  // 2. rebuild zh locres from the updated CSV
  const locPath = path.join(repo, 'dist', 'TS2Prototype', 'Plugins', 'DLC', pack, 'Content', 'Localization', pack, 'zh', `${pack}.locres`);
  const loc = readLocres(fs.readFileSync(locPath));
  const oldRows = rows(loc);
  let stale = 0; for (const r of oldRows) if (newMap.has(r.id) && newMap.get(r.id) !== r.text) stale++;
  const buf = writeLocres(loc, (id, t) => (newMap.has(id) ? newMap.get(id) : t));
  fs.writeFileSync(locPath, buf);
  const check = rows(readLocres(buf));
  let mismatch = 0, missing = 0;
  for (const r of check) { if (!newMap.has(r.id)) missing++; else if (newMap.get(r.id) !== r.text) mismatch++; }
  if (check.length !== oldRows.length || mismatch) { console.log(`ERR ${pack}: locres keys ${oldRows.length}->${check.length}, mismatch ${mismatch}`); errors++; }
  console.log(`${pack}: csv rows changed ${edits.length}; locres keys ${check.length}, updated ${stale} (incl. upstream CSV edits not yet built), keys not in csv ${missing}`);
}
console.log(`errors=${errors}`);
process.exitCode = errors ? 1 : 0;
