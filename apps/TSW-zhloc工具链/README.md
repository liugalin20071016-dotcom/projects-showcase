# TSW Neckartalbahn 简体中文汉化

《Train Sim World》DLC「Neckartalbahn（内卡河谷铁路，1974）」的简体中文汉化工作目录。
DLC 自带英文（en-GB）和德文（de），没有中文。这里做出一个只含 12 个 `zh` locres 的补丁 pak：`build/ZHLoc-supplement.pak`。

工具只依赖 Node.js 标准库（`tools/*.js`），不用 repak、UnrealPak 或 Python。

## 目录结构

```
TSW-zhloc/
├─ README.md
├─ tools/                      所有脚本（见下表）
├─ original/                   从 DLC pak 提取的原文（只读）
│  ├─ TS2Prototype/Plugins/DLC/<Pack>/Content/Localization/<Pack>/en-GB/<Pack>.locres
│  ├─ TS2Prototype/Plugins/DLC/<Pack>/Content/Localization/<Pack>/de/<Pack>.locres
│  └─ stats.json
├─ csv/
│  ├─ <Pack>.locres.csv          英文原文导出（key,source,target，target 为空）
│  └─ <Pack>_translated.csv      定稿译文，格式同 tswloc（UTF-8 BOM，CRLF，key 写成「命名空间/键」）
├─ translate/
│  ├─ 翻译说明.md / 背景资料.md / 术语和站名对照.csv / 翻译记忆命中表.csv   给译者的资料
│  ├─ id_key对照.csv           条目 id → pack、key、原文（写回靠它）
│  ├─ 德文对照.csv             id → 英文、德文
│  ├─ batches/                 11 个待译批次（只读，id 已定，不要重新生成）
│  ├─ task_codex.md / task_agy.md
│  ├─ returned_codex/          Codex 交回的译文（只读）
│  ├─ returned_agy/            Antigravity 交回的译文（只读）
│  ├─ compare/
│  │  ├─ 对比表.csv            id,批次,原文,德文,codex,agy,是否相同,采用,定稿,理由
│  │  ├─ 定稿术语.csv          最终术语和站名表
│  │  ├─ 按key覆盖.csv         同一 id 在不同 pack 里德文含义不同时，按 pack+key 单独指定的译文
│  │  └─ 对比报告.md
│  └─ final/                   定稿，格式同批次文件（target 是定稿，note 记采用来源和理由）
├─ dist/TS2Prototype/Plugins/DLC/<Pack>/Content/Localization/<Pack>/zh/<Pack>.locres   写回的中文 locres
├─ build/ZHLoc-supplement.pak     打好的补丁（未安装）
├─ work/
│  ├─ review/                  对比定稿的中间文件和脚本（dec_*.txt 是每条分歧的取舍记录）
│  ├─ final-check/             定稿复制成 *_done.json，供 check-return.js 检查
│  └─ sync-test/               同步脚本的测试
└─ tswloc/                     参考仓库（只读，只看术语和惯例）
```

12 个 pack：Neckartalbahn、Neckartalbahn_Route_Gameplay、NEK_DBB_BR23、NEK_DBB_BR140、NEK_DBB_M-Wagen、NEK_DBB_N-Wagen、NEK_DBB_E_040、NEK_HeidelbergTram、ELE_DBB_Gs216_Pack01、ELE_DBB_Kbs442_Pack01、ELE_DBB_Ucs_908_Pack01、ELE_Leichtbau_KesselWagen_Pack01。

### tools/

| 脚本 | 用途 |
|---|---|
| `pak.js` | 读 pak v10/v11（含 Zlib 分块），写不压缩的 pak v11（含路径哈希索引和完整目录索引）。命令行：`list <pak> [正则]`、`hashtest <pak>` |
| `locres.js` | 读写 locres v1–v3、CSV。写回时保留命名空间、key 和全部哈希，只重建字符串表 |
| `extract.js` | 从 DLC pak 提取 en/en-GB locres 到 `original/`，导出 `csv/<Pack>.locres.csv`，并做恒等回写自检 |
| `extract-de.js` | 提取 de locres，生成 `translate/德文对照.csv` |
| `dedupe.js`、`tm.js`、`prepare-translate.js`、`build-glossary.js` | 去重、翻译记忆、分批、术语表（只在第一次分批时用） |
| `check-return.js` | 检查交回的批次：条数、id、原文未改、占位符 `{}` `<>` `[button]`、换行数、空译 |
| `writeback.js` | 定稿 → 12 个中文 locres 和 `csv/<Pack>_translated.csv`，然后回读逐条核对 |
| `build-pak.js` | `dist/` → `build/ZHLoc-supplement.pak`，然后回读逐个文件核对内容和路径哈希 |
| `sync-update.js` | DLC 更新后合并旧译文：key 相同**且原文相同**才保留，否则标 `TBT` |
| `csv-to-locres.js` | 用 `<Pack>_translated.csv` 写中文 locres（更新后用；还有 `TBT` 就拒绝写入） |

## 完整流程

所有命令都在工作目录下运行。DLC pak 在游戏目录 `...\Content\DLC\` 下，下面用 `<DLC.pak>` 代替。

### 1. 提取

```sh
node tools/extract.js <DLC.pak>        # en/en-GB locres → original/，CSV → csv/<Pack>.locres.csv
node tools/extract-de.js <DLC.pak>     # de locres → original/，生成 translate/德文对照.csv
```

### 2. 分批

```sh
node tools/dedupe.js && node tools/tm.js        # 去重，查 tswloc 翻译记忆（中间产物在 work/）
node tools/build-glossary.js                    # 术语和站名对照表
node tools/prepare-translate.js                 # translate/batches/*.json、id_key对照.csv、命中表
```

批次派出去以后，不要再跑 `prepare-translate.js`，否则 id 会变。

### 3. 翻译

译者只填 `target` 和 `note`，交回 `<批次>_done.json`。本次 Codex 和 Antigravity 各自独立翻了一份（`translate/returned_codex/`、`translate/returned_agy/`）。交回后先机检：

```sh
node tools/check-return.js translate/returned_codex/*_done.json
node tools/check-return.js translate/returned_agy/*_done.json
```

### 4. 对比定稿

```sh
sh work/review/rebuild.sh
```

依次做下面这些事：

1. `merge.js` 按 id 对齐两份译文和德文；
2. `apply.js` 按 `dec_*.txt` 的逐条取舍（c＝Codex、a＝Antigravity、r＝改写）和 `term-rules.json` 的全文统一规则，生成定稿；
3. `verify-terms.js` 按 `terms.js`（即 `定稿术语.csv`）校验全文术语；
4. `build-outputs.js` 写 `translate/final/`、`对比表.csv`、`定稿术语.csv`；
5. 用 `check-return.js` 检查定稿；
6. 写回 locres，打包 pak（第 5、6 步）。

要改某条译文，就改 `work/review/dec_*.txt` 里那一行（或者加一条 `term-rules.json` 规则），再跑 `rebuild.sh`。

### 5. 写回

```sh
node tools/writeback.js     # translate/final + translate/compare/按key覆盖.csv → dist/…/zh/*.locres、csv/*_translated.csv
```

写完会回读一遍，逐个 pack 核对：key 数量和顺序一致、命名空间和 key 的哈希没变、每条文本和定稿一致、占位符和换行数跟英文一致、CSV 回读一致。

### 6. 打包

```sh
node tools/build-pak.js     # dist/ → build/ZHLoc-supplement.pak（pak v11，不压缩，挂载点 ../../../，同 repak 默认值）
node tools/pak.js list build/ZHLoc-supplement.pak
node tools/pak.js hashtest build/ZHLoc-supplement.pak
```

**安装**：脚本不会自动复制。把 `build/ZHLoc-supplement.pak` 手动放进游戏的 `Content\DLC\` 目录即可，跟 ZHLoc.pak 放在一起，游戏语言选简体中文。不要放进 UserContent，那里目前是空的。

## DLC 更新后的同步

DLC 更新可能改原文、加 key、删 key。**合并旧译文不能只看 key**：key 不变但英文改了的，旧译文可能已经不对。`sync-update.js` 的规则是：key 还在、**并且英文原文一字不差**，才保留旧译文；否则一律标成 `TBT`（tswloc 的约定，`target` 写 `TBT`）。

```sh
# 1. 把新版 DLC 的原文提取到单独目录，不要覆盖 original/
node tools/extract.js <新DLC.pak> work/update

# 2. 合并：旧译文在 csv/<Pack>_translated.csv
node tools/sync-update.js work/update/original csv csv-sync
#   输出 csv-sync/<Pack>_translated.csv（key,source,target，需要翻的行 target=TBT）
#        csv-sync/<Pack>_sync报告.csv（每个非「保留」行：状态、旧原文、新原文、旧译文、新译文）
#   状态：保留 / 原文变更→TBT / 新增→TBT / 未译→TBT / 复用 / 删除
#   「复用」：本来要标 TBT，但完全相同的新原文在别处已经有译文，就直接填上，并列进报告供复核。
#   加 --no-reuse 可以关掉复用。

# 3. 翻译 csv-sync/ 里所有 TBT 行（可以照 tswloc 的 translate-next-tbt.py 做法，或者人工翻），复核「复用」行

# 4. 写回并打包
node tools/csv-to-locres.js work/update/original csv-sync dist   # 还有 TBT、原文对不上、占位符不一致时，一个文件都不写
node tools/build-pak.js

# 5. 确认无误后，把 csv-sync/*_translated.csv 拷回 csv/，把 work/update/original 换成新的 original/
```

更新后如果又要像这次一样按批次让译者翻，就要把 `TBT` 行重新分批。注意 `prepare-translate.js` 会重编 id，先备份 `translate/batches`。

**测试**：`node work/sync-test/run-test.js` 会模拟一次更新：改一条原文、删一个 key、加一个已有原文的 key、加一个全新 key，再把旧 CSV 里一行设为 TBT。然后逐项检查：原文变更→TBT、未变的保留、删除进报告、已有原文→复用、全新→TBT、旧 TBT 仍为 TBT（未译）、行数一致、有 TBT 时 `csv-to-locres` 拒绝写入、填好后写出的 locres 跟 CSV 一致。目前 9 项全部通过。另外，用当前的 `original/` 和 `csv/` 跑一次 `sync-update.js`，4150 个 key 应该全部是「保留」。
