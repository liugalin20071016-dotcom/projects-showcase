// Write the final translation back into Chinese (zh) locres files and tswloc-style CSVs,
// then read everything back and verify it.
//
// usage: node tools/writeback.js [finalDir] [overridesCsv]
//   finalDir      default translate/final         (batch JSON files, target = 定稿)
//   overridesCsv  default translate/compare/按key覆盖.csv  (optional per-pack/key overrides)
//
// Inputs : original/.../<Pack>/en-GB/<Pack>.locres, translate/id_key对照.csv
// Outputs: dist/TS2Prototype/Plugins/DLC/<Pack>/Content/Localization/<Pack>/zh/<Pack>.locres
//          csv/<Pack>_translated.csv   (key,source,target; UTF-8 BOM; CRLF — same as tswloc)
'use strict';
const fs = require('fs');
const path = require('path');
const { readLocres, writeLocres, rows, readCsv, writeCsv } = require('./locres');

const root = path.join(__dirname, '..');
const finalDir = path.resolve(process.argv[2] || path.join(root, 'translate', 'final'));
const ovFile = path.resolve(process.argv[3] || path.join(root, 'translate', 'compare', '按key覆盖.csv'));

const tokens = s => [...s.matchAll(/\{[^{}]*\}|<[^<>]*>|\[button\]/gi)].map(m => m[0]).sort().join(' ');
const nl = s => (s.match(/\r?\n/g) || []).length;

// id -> final text
const finalById = new Map();
for (const fn of fs.readdirSync(finalDir).filter(f => /\.json$/.test(f) && !f.startsWith('_'))) {
  for (const it of JSON.parse(fs.readFileSync(path.join(finalDir, fn), 'utf8')).items) {
    if (!it.target) throw new Error(`empty target: ${fn} ${it.id}`);
    finalById.set(it.id, it.target);
  }
}
// "pack:key" -> id (+ source as recorded when the batches were made)
const idOf = new Map();
for (const r of readCsv(path.join(root, 'translate', 'id_key对照.csv'))) idOf.set(`${r.pack}:${r.key}`, r);
// "pack:key" -> override text
const override = new Map();
if (fs.existsSync(ovFile)) for (const r of readCsv(ovFile)) {
  const k = `${r.pack}:${r.key}`; const base = idOf.get(k);
  if (!base || base.id !== r.id) throw new Error(`override does not match id_key对照: ${r.id} ${k}`);
  override.set(k, r['定稿']);
}

const DLC = path.join(root, 'original', 'TS2Prototype', 'Plugins', 'DLC');
let errors = 0, total = 0, overridden = 0;
const err = m => { console.log('ERR ' + m); errors++; };
const summary = [];
for (const plugin of fs.readdirSync(DLC).sort()) {
  const locDir = path.join(DLC, plugin, 'Content', 'Localization');
  for (const pack of fs.readdirSync(locDir)) {
    const enFile = path.join(locDir, pack, 'en-GB', pack + '.locres');
    if (!fs.existsSync(enFile)) continue;
    const en = readLocres(fs.readFileSync(enFile));
    const enRows = rows(en);
    const want = new Map(); // ns/key -> zh text
    for (const r of enRows) {
      const k = `${pack}:${r.id}`; const m = idOf.get(k);
      if (!m) { err(`${k}: key not in id_key对照`); want.set(r.id, r.text); continue; }
      if (m.source !== r.text) err(`${k}: English source changed since batching (TBT)`);
      let t = finalById.get(m.id);
      if (t === undefined) { err(`${k}: id ${m.id} has no final text`); t = r.text; }
      if (override.has(k)) { t = override.get(k); overridden++; }
      want.set(r.id, t);
    }
    const buf = writeLocres(en, id => want.get(id));
    const rel = path.join('TS2Prototype', 'Plugins', 'DLC', plugin, 'Content', 'Localization', pack, 'zh', pack + '.locres');
    const out = path.join(root, 'dist', rel);
    fs.mkdirSync(path.dirname(out), { recursive: true });
    fs.writeFileSync(out, buf);
    writeCsv(path.join(root, 'csv', `${pack}_translated.csv`), ['key', 'source', 'target'], enRows.map(r => [r.id, r.text, want.get(r.id)]));

    // ---- read back and verify ----
    const zh = readLocres(fs.readFileSync(out));
    const zhRows = rows(zh);
    if (zh.version !== en.version) err(`${pack}: version ${en.version} -> ${zh.version}`);
    if (zhRows.length !== enRows.length) err(`${pack}: count ${enRows.length} -> ${zhRows.length}`);
    for (let i = 0; i < enRows.length; i++) {
      const e = enRows[i], z = zhRows[i];
      if (!z || z.id !== e.id) { err(`${pack}: key #${i} ${e.id} -> ${z && z.id}`); continue; }
      if (z.text !== want.get(e.id)) err(`${pack} ${e.id}: text differs after read-back`);
      if (tokens(z.text) !== tokens(e.text)) err(`${pack} ${e.id}: placeholders [${tokens(e.text)}] -> [${tokens(z.text)}]`);
      if (nl(z.text) !== nl(e.text)) err(`${pack} ${e.id}: newline count ${nl(e.text)} -> ${nl(z.text)}`);
    }
    // hashes (namespace/key/source hash) must be untouched
    en.namespaces.forEach((ns, i) => {
      const zn = zh.namespaces[i];
      if (!zn || zn.name !== ns.name || zn.hash !== ns.hash) err(`${pack}: namespace ${ns.name} changed`);
      else ns.keys.forEach((k, j) => { const zk = zn.keys[j]; if (zk.key !== k.key || zk.hash !== k.hash || zk.sourceHash !== k.sourceHash) err(`${pack}: key hash ${k.key} changed`); });
    });
    // CSV read-back
    const csv = readCsv(path.join(root, 'csv', `${pack}_translated.csv`));
    if (csv.length !== enRows.length || csv.some((r, i) => r.key !== enRows[i].id || r.target !== want.get(enRows[i].id))) err(`${pack}: CSV read-back mismatch`);
    const untranslated = zhRows.filter((z, i) => z.text === enRows[i].text && /[A-Za-z]{3}/.test(z.text)).length;
    total += enRows.length;
    summary.push({ pack, keys: enRows.length, strings: zh.strings.length, sameAsEnglish: untranslated, bytes: buf.length, path: rel.replace(/\\/g, '/') });
  }
}
console.table(summary);
console.log(`packs=${summary.length} keys=${total} overrides=${overridden} errors=${errors}`);
process.exitCode = errors ? 1 : 0;
