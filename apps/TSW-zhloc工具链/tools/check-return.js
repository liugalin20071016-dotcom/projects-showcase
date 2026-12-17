// Validate translated batch files returned by translators.
// usage: node tools/check-return.js translate/returned/*_done.json
'use strict';
const fs = require('fs'), path = require('path');
const root = path.join(__dirname, '..');
const tokens = s => [...s.matchAll(/\{[^{}]*\}|<[^<>]*>|\[button\]/gi)].map(m => m[0]).sort().join(' ');
const nl = s => (s.match(/\r?\n/g) || []).length;
let errors = 0, warns = 0;
for (const f of process.argv.slice(2)) {
  const done = JSON.parse(fs.readFileSync(f, 'utf8'));
  const origName = path.basename(f).replace(/_done\.json$/, '.json');
  const orig = JSON.parse(fs.readFileSync(path.join(root, 'translate', 'batches', origName), 'utf8'));
  const byId = new Map(done.items.map(i => [i.id, i]));
  for (const o of orig.items) {
    const d = byId.get(o.id);
    const p = `${path.basename(f)} ${o.id}`;
    if (!d) { console.log(`ERR ${p}: missing`); errors++; continue; }
    if (d.source !== o.source) { console.log(`ERR ${p}: source changed`); errors++; }
    if (!d.target || !d.target.trim()) { console.log(`ERR ${p}: empty target`); errors++; continue; }
    if (tokens(d.target) !== tokens(o.source)) { console.log(`ERR ${p}: placeholders/tags differ: [${tokens(o.source)}] vs [${tokens(d.target)}]`); errors++; }
    if (nl(d.target) !== nl(o.source)) { console.log(`ERR ${p}: newline count ${nl(o.source)} -> ${nl(d.target)}`); errors++; }
    if (/[a-z]{4,}/.test(o.source) && !/[一-鿿]/.test(d.target) && o.source.split(' ').length > 3) { console.log(`WARN ${p}: no Chinese in target: ${d.target}`); warns++; }
  }
  if (done.items.length !== orig.items.length) { console.log(`ERR ${path.basename(f)}: item count ${orig.items.length} -> ${done.items.length}`); errors++; }
}
console.log(`errors=${errors} warnings=${warns}`);
process.exitCode = errors ? 1 : 0;
