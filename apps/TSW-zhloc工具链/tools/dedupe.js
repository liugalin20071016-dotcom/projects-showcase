// Collect unique source strings across all csv/*.locres.csv -> work/unique.json  [{i, src, packs, n}]
'use strict';
const fs = require('fs'), path = require('path');
const { readCsv } = require('./locres');
const root = path.join(__dirname, '..');
const m = new Map();
for (const f of fs.readdirSync(path.join(root, 'csv')).filter(f => f.endsWith('.locres.csv')).sort()) {
  const pack = f.replace('.locres.csv', '');
  for (const r of readCsv(path.join(root, 'csv', f))) {
    if (!m.has(r.source)) m.set(r.source, { src: r.source, packs: new Set(), n: 0 });
    const e = m.get(r.source); e.packs.add(pack); e.n++;
  }
}
const list = [...m.values()].map((e, i) => ({ i, src: e.src, packs: [...e.packs], n: e.n }));
fs.mkdirSync(path.join(root, 'work'), { recursive: true });
fs.writeFileSync(path.join(root, 'work', 'unique.json'), JSON.stringify(list, null, 1));
console.log('unique', list.length, 'chars', list.reduce((a, e) => a + e.src.length, 0));
