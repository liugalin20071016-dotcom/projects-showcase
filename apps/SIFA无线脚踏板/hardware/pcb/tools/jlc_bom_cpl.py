"""Make the JLCPCB BOM and CPL from the board.

  python jlc_bom_cpl.py <board.kicad_pcb> <pos.csv from kicad-cli> <out_dir>

CPL: Designator, Mid X, Mid Y, Layer, Rotation  (mm, Gerber frame = kicad-cli pos output).
Because every footprint's origin and 0-degree orientation equal the JLC/EasyEDA footprint
(tools/check_vs_jlc.py), no rotation/offset corrections are applied.
BOM: Comment, Designator, Footprint, LCSC Part #  (+ notes columns JLC ignores).
"""
import csv
import os
import sys
import pcbnew

board_path, pos_path, out_dir = sys.argv[1:4]
name = os.path.splitext(os.path.basename(board_path))[0]
b = pcbnew.LoadBoard(board_path)

info = {}
for fp in b.GetFootprints():
    attrs = fp.GetAttributes()
    if attrs & pcbnew.FP_EXCLUDE_FROM_BOM:
        continue
    lcsc = fp.GetFieldText("LCSC") if fp.HasField("LCSC") else ""
    tht = bool(attrs & pcbnew.FP_THROUGH_HOLE)
    info[fp.GetReference()] = (fp.GetValue(), fp.GetFPID().GetLibItemName().wx_str(), lcsc, tht)

os.makedirs(out_dir, exist_ok=True)

# ---- CPL
rows = []
with open(pos_path, newline="", encoding="utf-8") as f:
    for r in csv.DictReader(f):
        ref = r["Ref"]
        if ref not in info:
            continue
        rows.append([ref, "%.4f" % float(r["PosX"]), "%.4f" % float(r["PosY"]),
                     "Top" if r["Side"].lower().startswith("top") else "Bottom", "%g" % (float(r["Rot"]) % 360)])
rows.sort(key=lambda r: (r[0].rstrip("0123456789"), int("0" + "".join(c for c in r[0] if c.isdigit()))))
with open(os.path.join(out_dir, name + "-cpl.csv"), "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f)
    w.writerow(["Designator", "Mid X", "Mid Y", "Layer", "Rotation"])
    w.writerows(rows)
missing = sorted(set(info) - {r[0] for r in rows})
if missing:
    raise SystemExit("not in position file: %s" % missing)

# ---- BOM (grouped)
groups = {}
for ref, (val, fpn, lcsc, tht) in info.items():
    groups.setdefault((val, fpn, lcsc, tht), []).append(ref)
with open(os.path.join(out_dir, name + "-bom.csv"), "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f)
    w.writerow(["Comment", "Designator", "Footprint", "LCSC Part #", "Qty", "Assembly"])
    for (val, fpn, lcsc, tht), refs in sorted(groups.items(), key=lambda kv: sorted(kv[1])[0]):
        refs.sort()
        if not lcsc:
            raise SystemExit("no LCSC number for %s" % refs)
        w.writerow([val, ",".join(refs), fpn, lcsc, len(refs), "THT (hand/wave)" if tht else "SMT"])
print("BOM groups:", len(groups), " CPL rows:", len(rows))
for r in rows:
    print("  ", ",".join(r))
