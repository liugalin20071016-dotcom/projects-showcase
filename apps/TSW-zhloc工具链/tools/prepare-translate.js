// Build translate/ materials from csv/*.locres.csv (deduped, categorised, batched) + TM hits from tswloc.
// usage: node tools/prepare-translate.js
'use strict';
const fs = require('fs'), path = require('path');
const { readCsv, writeCsv } = require('./locres');
const root = path.join(__dirname, '..');
const out = path.join(root, 'translate');
const BATCH = 300;

// ---- collect unique sources with all (pack, key) occurrences ----
const uniq = new Map();
for (const f of fs.readdirSync(path.join(root, 'csv')).filter(f => f.endsWith('.locres.csv')).sort()) {
  const pack = f.replace('.locres.csv', '');
  for (const r of readCsv(path.join(root, 'csv', f))) {
    if (!uniq.has(r.source)) uniq.set(r.source, { source: r.source, refs: [] });
    uniq.get(r.source).refs.push({ pack, key: r.key });
  }
}

// ---- categorise ----
const VEHICLE = /^(NEK_DBB_|ELE_|NEK_HeidelbergTram)/;
const LOC_RE = /(\bTrack\b|\bPl \d|\bPl$|Platform\b|Turntable|Industry|[Tt]unnel|\bDepot\b|Siding|\bGroup [CD]\b|Ablaufberg|Abstellgruppe|Bridge|Crossing|Triangle|Trafostation|Old Station|^Portal_|^LC_|Betriebswerk|Bahnbetriebswerk|^Tram |Weststadt|Altstadt|^Near |[a-z]Passenger\d?$|Hbf to |Rbf to |to Heidelberg (Hbf|Rbf)$|^Via line)/;
const SERVICE_RE = /^(?:[A-ZÄÖÜa-zäöü]{1,5} )?\d{3,5}(?:\/[A-Z]? ?\d+)?(?: \[[^\]]+\])?\s*(?:-|\s[A-ZÄÖÜ])/;
const FORMATION_RE = /(\+ ?\d|Waggons|\bSingle\b|\bDouble\b|^NEK (BR|V100)|^Köf|\d+x[A-Z]|\b\d+w$)/;
const TUTORIAL_RE = /^(Press |You can (also|access|change)|Hold |Set the |Remember, |Click the |Return |Switch to |The platform is too high|You may find )/;
const STATIONS = new Set(['Neckartalbahn','Heidelberg','Heidelberg Hbf','Heidelberg Karlstor','HeidelbergGbf','Bad Altburg','Binau','Eberbach','Eberbach Nord','Eberbach Pleutersbach','Hirschhorn','Lindach','Mosbach-Neckarelz','Neckarelz','Neckargemünd','Neckargerach','Neckarhausen','Neckarsteinach','Schlierbach','Schönau','Schönau Süd','Zwingenberg','Kiel','Oes','Germany','Shrine','Riverside','Heidelberg Tram']);
const isNumericish = s => /^[\s\d.,:%/=+\-]*$/.test(s) || /^\{[^}]+\}$/.test(s) || /^={2,}$/.test(s);
function category(e) {
  const s = e.source; const packs = new Set(e.refs.map(r => r.pack));
  if (isNumericish(s)) return '00_不用翻_数字符号';
  if ([...packs].every(p => VEHICLE.test(p))) return '01_车辆界面';
  if (/^(Portal_|LC_|[A-Z]{2,3}_[A-Z0-9]+)/.test(s) && !/ - /.test(s)) return '05_地名站名';
  if (/\(Track|\(Platform|\[(Local freight|Freight|Express|Stopping|Alternative|Portal|Freight portal|Schoenau)/.test(s)) return '06_路径名';
  if (SERVICE_RE.test(s) && / - |Change Ends|Shunting|Depot|to /.test(s)) return '04_服务名';
  if (FORMATION_RE.test(s) && s.length < 60 && !/[.!?]$/.test(s)) return '07_编组名';
  if (TUTORIAL_RE.test(s)) return '03_教程提示';
  if (STATIONS.has(s) || (LOC_RE.test(s) && s.length < 50 && !/[.!?]$/.test(s))) return '05_地名站名';
  if (s.length <= 40 && !/[.!?]$/.test(s)) return '02_界面短语';
  return '08_场景说明与旁白';
}

// ---- TM from tswloc ----
const tm = new Map();
const csvDir = path.join(root, 'tswloc', 'csv');
for (const f of fs.readdirSync(csvDir).filter(f => f.endsWith('_translated.csv'))) {
  let rows; try { rows = readCsv(path.join(csvDir, f)); } catch { continue; }
  for (const r of rows) {
    if (!r.target || r.target === 'TBT' || !uniq.has(r.source)) continue;
    if (!tm.has(r.source)) tm.set(r.source, new Map());
    const m = tm.get(r.source);
    if (!m.has(r.target)) m.set(r.target, new Set());
    m.get(r.target).add(f.replace('_translated.csv', ''));
  }
}

// ---- assign ids, batch ----
const list = [...uniq.values()].map(e => ({ ...e, cat: category(e) }));
list.sort((a, b) => a.cat.localeCompare(b.cat));
let n = 0; for (const e of list) e.id = 'u' + String(++n).padStart(4, '0');
fs.rmSync(path.join(out, 'batches'), { recursive: true, force: true });
fs.mkdirSync(path.join(out, 'batches'), { recursive: true });
const byCat = new Map();
for (const e of list) { if (!byCat.has(e.cat)) byCat.set(e.cat, []); byCat.get(e.cat).push(e); }
const summary = [];
for (const [cat, items] of byCat) {
  const nb = Math.ceil(items.length / BATCH);
  for (let b = 0; b < nb; b++) {
    const part = items.slice(b * BATCH, (b + 1) * BATCH);
    const name = `${cat}${nb > 1 ? '_' + (b + 1) : ''}.json`;
    const data = {
      batch: name.replace('.json', ''),
      说明: '把每条的 target 填成简体中文，其他字段一律不要改；按同样的 JSON 结构交回（文件名加 _done 后缀）。拿不准的条目在 note 里写原因。',
      items: part.map(e => {
        const it = { id: e.id, source: e.source, target: '', note: '' };
        it.packs = [...new Set(e.refs.map(r => r.pack))];
        it.keys = e.refs.map(r => r.pack + ':' + r.key);
        if (tm.has(e.source)) it.tm = [...tm.get(e.source)].map(([t, s]) => ({ text: t, from: [...s].slice(0, 5) }));
        if (cat.startsWith('00_')) it.target = e.source; // 预填原样，译者确认即可
        return it;
      }),
    };
    fs.writeFileSync(path.join(out, 'batches', name), JSON.stringify(data, null, 1));
    summary.push({ batch: name, items: part.length, chars: part.reduce((a, e) => a + e.source.length, 0), tmHits: part.filter(e => tm.has(e.source)).length });
  }
}
// ---- TM table ----
const tmRows = [];
for (const e of list) if (tm.has(e.source)) for (const [t, s] of tm.get(e.source)) tmRows.push([e.id, e.source, t, [...s].join(' ')]);
writeCsv(path.join(out, '翻译记忆命中表.csv'), ['id', 'source', 'tswloc_target', 'tswloc_来源'], tmRows);
// ---- id map back to keys (for writing back) ----
writeCsv(path.join(out, 'id_key对照.csv'), ['id', 'pack', 'key', 'source'],
  list.flatMap(e => e.refs.map(r => [e.id, r.pack, r.key, e.source])));
fs.writeFileSync(path.join(out, 'batches', '_summary.json'), JSON.stringify(summary, null, 1));
console.table(summary);
console.log('unique', list.length, 'rows', list.reduce((a, e) => a + e.refs.length, 0), 'tm sources hit', tm.size, 'tm rows', tmRows.length);
