// Build translation memory from tswloc/csv/*_translated.csv : source -> {target: count}
'use strict';
const fs = require('fs'), path = require('path');
const { readCsv } = require('./locres');
const root = path.join(__dirname, '..');
const dir = path.join(root, 'tswloc', 'csv');
const tm = new Map();
for (const f of fs.readdirSync(dir).filter(f => f.endsWith('_translated.csv'))) {
  let rows; try { rows = readCsv(path.join(dir, f)); } catch (e) { continue; }
  for (const r of rows) {
    if (!r.target || r.target === 'TBT') continue;
    if (!tm.has(r.source)) tm.set(r.source, {});
    const o = tm.get(r.source); o[r.target] = (o[r.target] || 0) + 1;
  }
}
const uniq = require(path.join(root, 'work', 'unique.json'));
const hits = {};
for (const e of uniq) if (tm.has(e.src)) hits[e.i] = { src: e.src, cands: Object.entries(tm.get(e.src)).sort((a, b) => b[1] - a[1]) };
fs.writeFileSync(path.join(root, 'work', 'tm_hits.json'), JSON.stringify(hits, null, 1));
console.log('tm size', tm.size, 'hits', Object.keys(hits).length, 'of', uniq.length);
