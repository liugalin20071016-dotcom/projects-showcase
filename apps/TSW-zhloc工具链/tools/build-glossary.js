// translate/术语和站名对照.csv : type,source,target,来源/状态
'use strict';
const fs = require('fs'), path = require('path');
const { readCsv, writeCsv } = require('./locres');
const root = path.join(__dirname, '..');
const rows = [];
// 1) tswloc glossary.csv (no header)
const g = fs.readFileSync(path.join(root, 'tswloc', 'glossary.csv'), 'utf8').replace(/^﻿/, '').split(/\r?\n/).filter(Boolean);
const seen = new Map();
for (const l of g) { const i = l.indexOf(','); const s = l.slice(0, i), t = l.slice(i + 1); seen.set(s, t); }
for (const [s, t] of seen) rows.push(['术语', s, t, 'tswloc glossary.csv（同名多条时取最后一条，与其脚本行为一致）']);
// 2) translate-next.py tables
const py = fs.readFileSync(path.join(root, 'tswloc', 'translate-next.py'), 'utf8');
for (const m of py.matchAll(/^\s+"([^"]+)": "([^"]+)",?$/gm)) rows.push([/Testdrive|Drive|Tails|Freight|Hour/.test(m[1]) ? '场景名' : '站名', m[1], m[2], 'tswloc translate-next.py']);
// 3) conventions observed in tswloc German-route CSVs
const conv = [
 ['惯例', 'X Hbf', 'X主火车站', 'tswloc SFS_NurnbergIngolstadt（如 Nürnberg Hbf → 纽伦堡主火车站）；MainSpessartBahn 用“火车站”，以 SFS 为准'],
 ['惯例', 'ICE 1020 München Hbf - Nürnberg Hbf', 'ICE 1020 慕尼黑主火车站 — 纽伦堡主火车站', 'tswloc SFS：车次号原样，始发终到用全角破折号“ — ”'],
 ['惯例', 'Frankfurt(Main) Hbf', '法兰克福（美因）主火车站', 'tswloc SFS：括号用全角'],
 ['惯例', 'Aschaffenburg Hbf - Gemünden - All Stops', '阿沙芬堡火车站 — 格明登 — 站站停', 'tswloc MainSpessartBahn'],
 ['惯例', 'Aschaffenburg Platform 3 / Allersberg Pl 1', '阿沙芬堡 3 站台 / 阿勒斯贝格 1 号站台', 'tswloc（两种写法都有，建议统一为“X N 号站台”）'],
 ['惯例', 'Allersberg Track 4', '阿勒斯贝格 4 股道', 'tswloc SFS'],
 ['惯例', 'Aschaffenburg Siding 105', '阿沙芬堡 105 号侧线', 'tswloc MainSpessartBahn'],
 ['惯例', 'Empty Stock ICE 823', 'ICE 823 回送列车', 'tswloc SFS'],
 ['惯例', 'CHANGE ENDS', '更换头尾', 'tswloc 多个包'],
 ['惯例', 'Part X', '第 X 部分', 'tswloc translate-next.py 规则'],
 ['惯例', '10x Roos [Wood]', '10节 Roos [木材]', 'tswloc：货车车型代码原样，x 译“节”'],
 ['惯例', 'BR 411 DB', 'BR 411 DB', 'tswloc SFS：编组/车型代号原样保留'],
 ['惯例', 'BR 440 DB', '德铁 440 型动车组', 'tswloc NWB_DB_BR440：车辆显示名会意译'],
 ['惯例', 'PZB / SIFA', '列车安全系统（PZB） / 失知制动（SIFA）', 'tswloc NWB_DB_BR440；本 DLC 是 1974 年，用的是 Indusi（PZB 的前身）'],
 ['惯例', 'Indusi', 'Indusi 感应式列车安全系统（建议首次出现写全，按钮上可只写 Indusi）', '建议，待定'],
 ['惯例', 'Reverser / Forward / Reverse / Neutral', '反向器 / 向前 / 向后 / 中立', 'tswloc glossary（蒸汽机车上的 Reverser 实为“回动装置”，见下）'],
 ['惯例', 'Off / On / Released / Isolated', '关闭 / 打开 / 已缓解 / 隔离', 'tswloc glossary + 命中频次'],
 ['惯例', 'Driven 100 Miles!', '已行驶 100 英里！', 'tswloc 成就类'],
 ['惯例', 'Denied. Check switches.', '已拒绝，请检查道岔', 'tswloc glossary（调度回复整套都在 glossary 里）'],
];
rows.push(...conv);
// 4) proposals for this DLC (not from tswloc) — translators must review
const prop = [
 ['站名', 'Heidelberg Hbf', '海德堡主火车站'], ['站名', 'Heidelberg Rbf', '海德堡编组站'], ['站名', 'Heidelberg Gbf', '海德堡货运站'],
 ['站名', 'Heidelberg Karlstor', '海德堡卡尔门'], ['站名', 'Heidelberg Betriebswerk / Heidelberg Depot', '海德堡机务段'],
 ['站名', 'Heidelberg Weststadt', '海德堡西城'], ['站名', 'Heidelberg Pfaffengrund', '海德堡普法芬格伦德'], ['站名', 'Heidelberg-Wieblingen', '海德堡-维布林根'],
 ['站名', 'HD Orthopaedie', '海德堡骨科医院'], ['站名', 'Schlierbach-Ziegelhausen', '施利尔巴赫-齐格尔豪森'],
 ['站名', 'Neckargemünd (Neckargemuend)', '内卡格明德'], ['站名', 'Neckargemünd Altstadt', '内卡格明德老城'], ['站名', 'Neckarsteinach', '内卡施泰纳赫'],
 ['站名', 'Neckarhausen', '内卡豪森'], ['站名', 'Hirschhorn (Neckar)', '希尔施霍恩（内卡）'], ['站名', 'Eberbach', '埃伯巴赫'],
 ['站名', 'Eberbach-Pleutersbach / Pleutersbach', '埃伯巴赫-普洛伊特斯巴赫 / 普洛伊特斯巴赫'], ['站名', 'Lindach', '林达赫'],
 ['站名', 'Zwingenberg (Baden)', '茨温根贝格（巴登）'], ['站名', 'Neckargerach', '内卡格拉赫'], ['站名', 'Binau', '比瑙'],
 ['站名', 'Neckarelz / Mosbach-Neckarelz', '内卡埃尔茨 / 莫斯巴赫-内卡埃尔茨'], ['站名', 'Mosbach', '莫斯巴赫'],
 ['站名', 'Schönau (Schoenau) / Schönau Süd', '舍瑙 / 舍瑙南'], ['站名', 'Kirchheim', '基希海姆'], ['站名', 'Dilsberg', '迪尔斯贝格'],
 ['站名', 'Osterburken', '奥斯特尔布尔肯'], ['站名', 'Eppingen', '埃平根'], ['站名', 'Heilbronn', '海尔布隆'], ['站名', 'Mannheim', '曼海姆'],
 ['站名', 'Ludwigshafen (Rhein)', '路德维希港（莱茵）'], ['站名', 'Würzburg', '维尔茨堡'], ['站名', 'Stuttgart', '斯图加特'],
 ['站名', 'Kaiserslautern', '凯泽斯劳滕'], ['站名', 'Saarbrücken', '萨尔布吕肯'], ['站名', 'Lauda', '劳达'], ['站名', 'Kornwestheim', '科恩韦斯特海姆'],
 ['后缀', 'Rbf (Rangierbahnhof)', '编组站'], ['后缀', 'Gbf (Güterbahnhof)', '货运站'], ['后缀', 'Hgbf', '总货运站'], ['后缀', 'Vbf / Zvbf', '编组站 / 中央编组站'],
 ['后缀', 'Pl N / Platform N', 'N 号站台'], ['后缀', 'Track N', 'N 股道'], ['后缀', 'Siding N', 'N 号侧线'], ['后缀', 'Turntable N', '转车台 N 号线（待定）'],
 ['后缀', 'Industry N', '工业专用线 N（待定）'], ['后缀', 'Ablaufberg', '驼峰'], ['后缀', 'Abstellgruppe', '存车线群'], ['后缀', 'Group C / D', 'C / D 线束'],
 ['后缀', 'XXXtunnel N', 'XXX 隧道 N'], ['后缀', 'Portal_Heilbronn_INBOUND', '（内部名，玩家可能看得到）建议“海尔布隆方向入口”'],
 ['车次', 'Dg / Gag / Ng / Üg (Ueg) / Lz / Rf / Postz / N / E / D / DC', '德铁车次种类代码原样保留（Dg 直达货车、Gag 重载货车、Ng 普通货车、Üg 转运货车、Lz 单机、Rf 调车、Postz 邮政列车、N 普通客车、E 快速客车、D 快车、DC 城市快车）'],
 ['车次', 'Empty Depot Move', '空车回段'], ['车次', 'Change Ends at X', '在 X 更换头尾'], ['车次', 'Shunting at X', '在 X 调车'],
 ['编组', 'Waggons', '节车厢'], ['编组', '[Empty] / [Loaded]', '[空车] / [重车]'], ['编组', 'Single Loco / Double', '单机 / 双机'],
 ['车型', 'BR 23 / BR23', 'BR 23（23 型蒸汽机车）；正文里可写“23 型蒸汽机车”'], ['车型', 'BR 140', 'BR 140（140 型电力机车）'],
 ['车型', 'E 040 / E40', 'E 040 型敞车（注意：不是机车）'], ['车型', 'M-Wagen / N-Wagen', 'M 型客车（中门车）/ N 型客车（“银色客车” Silberling）'],
 ['车型', 'Heidelberg Verbandstyp II Tram', '海德堡联合型 II 型有轨电车（待定）'], ['机构', 'Bundesbahn / Deutsche Bundesbahn / DBB', '联邦铁路 / 德国联邦铁路（西德时期，勿译“德铁”现代 DB AG）'],
 ['蒸汽术语', 'Regulator', '调节阀（汽门）'], ['蒸汽术语', 'Reverser（蒸汽机车）/ Cut-off / Mid-Gear', '回动装置 / 截断比 / 中位'], ['蒸汽术语', 'Injector / Clack valve', '注水器 / 止回阀'],
 ['蒸汽术语', 'Cylinder Cocks', '汽缸排水阀'], ['蒸汽术语', 'Blower / Ejector', '鼓风器 / 喷射器'], ['蒸汽术语', 'Fusible Plug', '易熔塞'], ['蒸汽术语', 'Gauge Glass', '水位表玻璃管'],
 ['电力术语', 'Tap Changer', '调压开关（级位）'], ['电力术语', 'Main Circuit Breaker', '主断路器'], ['电力术语', 'MCB', '小型断路器（MCB）'], ['电力术语', 'Pantograph', '受电弓'],
];
for (const p of prop) rows.push([...p, '本 DLC 建议译名（未经 tswloc 验证，请译者核对后统一）']);
writeCsv(path.join(root, 'translate', '术语和站名对照.csv'), ['类型', 'source', 'target', '来源/状态'], rows);
console.log('glossary rows', rows.length);
