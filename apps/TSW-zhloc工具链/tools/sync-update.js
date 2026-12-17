// After a DLC update: merge the old translations into the new English text.
// A key keeps its old translation ONLY if the key still exists AND its English source is unchanged.
// Otherwise the row is marked TBT (tswloc convention: target == "TBT"), never matched by key alone.
//
// usage: node tools/sync-update.js <newOriginalDir> [oldCsvDir] [outDir] [--no-reuse]
//   newOriginalDir  folder holding the NEW en/en-GB locres (e.g. the original/ that
//                   `node tools/extract.js <new DLC.pak> work/update` writes to work/update/original)
//   oldCsvDir       default csv/        old <Pack>_translated.csv (key,source,target)
//   outDir          default csv-sync/   merged <Pack>_translated.csv + <Pack>_sync报告.csv
//   --no-reuse      do not fill TBT rows from an identical, already translated English source
//
// Status per row (in the report):
//   保留      key exists, source identical            -> old target kept
//   原文变更  key exists, source changed              -> TBT
//   新增      key is new                              -> TBT
//   未译      key exists, source identical, but the old target was empty/TBT -> TBT
//   复用      would be TBT, but the exact same new source already has a translation
//             (same pack first, then any pack)        -> that translation (listed for review)
//   删除      key existed before, gone now            -> only in the report
'use strict';
const fs = require('fs');
const path = require('path');
const { readLocres, rows, readCsv, writeCsv } = require('./locres');

const args = process.argv.slice(2).filter(a => !a.startsWith('--'));
const reuse = !process.argv.includes('--no-reuse');
const root = path.join(__dirname, '..');
const newDir = args[0] && path.resolve(args[0]);
const oldCsvDir = path.resolve(args[1] || path.join(root, 'csv'));
const outDir = path.resolve(args[2] || path.join(root, 'csv-sync'));
if (!newDir) { console.error('usage: node tools/sync-update.js <newOriginalDir> [oldCsvDir] [outDir] [--no-reuse]'); process.exit(1); }

// find new English locres: .../Localization/<Pack>/(en|en-GB)/<Pack>.locres
const found = new Map();
(function walk(d) {
  for (const e of fs.readdirSync(d, { withFileTypes: true })) {
    const p = path.join(d, e.name);
    if (e.isDirectory()) walk(p);
    else { const m = /[\\/]Localization[\\/]([^\\/]+)[\\/](en|en-GB)[\\/]\1\.locres$/.exec(p); if (m && (!found.has(m[1]) || m[2] === 'en-GB')) found.set(m[1], p); }
  }
})(newDir);
if (!found.size) { console.error('no en/en-GB locres under ' + newDir); process.exit(1); }

// old translations, and a global source->target memory
const old = new Map(); const memAll = new Map();
for (const pack of found.keys()) {
  const f = path.join(oldCsvDir, `${pack}_translated.csv`);
  if (!fs.existsSync(f)) continue;
  const m = new Map();
  for (const r of readCsv(f)) {
    m.set(r.key, r);
    if (r.target && r.target !== 'TBT' && !memAll.has(r.source)) memAll.set(r.source, r.target);
  }
  old.set(pack, m);
}

fs.mkdirSync(outDir, { recursive: true });
const table = [];
for (const [pack, file] of [...found].sort()) {
  const o = old.get(pack);
  if (!o) { console.log(`${pack}: no ${pack}_translated.csv in ${oldCsvDir}, skipped`); continue; }
  const memPack = new Map();
  for (const r of o.values()) if (r.target && r.target !== 'TBT' && !memPack.has(r.source)) memPack.set(r.source, r.target);
  const nr = rows(readLocres(fs.readFileSync(file)));
  const out = []; const rep = [];
  const c = { 保留: 0, 原文变更: 0, 新增: 0, 未译: 0, 复用: 0, 删除: 0 };
  const seen = new Set();
  for (const r of nr) {
    seen.add(r.id);
    const prev = o.get(r.id);
    let status, target;
    if (prev && prev.source === r.text && prev.target && prev.target !== 'TBT') { status = '保留'; target = prev.target; }
    else {
      status = !prev ? '新增' : prev.source !== r.text ? '原文变更' : '未译';
      target = 'TBT';
      const hit = reuse && (memPack.get(r.text) ?? memAll.get(r.text));
      if (hit) { rep.push([r.id, '复用', status, prev ? prev.source : '', r.text, prev ? prev.target : '', hit]); status = '复用'; target = hit; }
      else rep.push([r.id, status, '', prev ? prev.source : '', r.text, prev ? prev.target : '', 'TBT']);
    }
    c[status]++;
    out.push([r.id, r.text, target]);
  }
  for (const [k, r] of o) if (!seen.has(k)) { c['删除']++; rep.push([k, '删除', '', r.source, '', r.target, '']); }
  writeCsv(path.join(outDir, `${pack}_translated.csv`), ['key', 'source', 'target'], out);
  writeCsv(path.join(outDir, `${pack}_sync报告.csv`), ['key', '状态', '复用前状态', '旧原文', '新原文', '旧译文', '新译文'], rep);
  table.push({ pack, keys: nr.length, ...c, TBT: out.filter(r => r[2] === 'TBT').length });
}
console.table(table);
console.log(`out: ${outDir}  (TBT rows must be translated before writing back; 复用 rows should be reviewed)`);
