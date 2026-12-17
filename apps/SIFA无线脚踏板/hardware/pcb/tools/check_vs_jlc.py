"""Compare every footprint used on the board with the JLC/EasyEDA footprint of its LCSC part.

For each EasyEDA pad, find the nearest KiCad pad (footprint at origin, rotation 0) and report
the distance and both pad numbers.  If origin and 0-deg orientation agree, all distances are
small (they only differ by pad-size choices).  Writes hardware/pcb/output/jlc-footprint-check.txt

usage: python check_vs_jlc.py <svg_dir>
"""
import math
import os
import sys
import pcbnew

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from easyeda_svg_pads import parse  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
PCB = os.path.normpath(os.path.join(HERE, ".."))
KI = os.environ.get("KICAD_FP_DIR", r"D:/Agent/Apps/kicad/share/kicad/footprints")
IO = pcbnew.PCB_IO_KICAD_SEXPR()

PAIRS = [  # (LCSC, library dir, footprint, what must match electrically: {easyeda pad: kicad pad})
    ("C17209540", PCB + "/SIFA_JLC.pretty", "XIAO_nRF52840_SMD_JLC", {"1": "1", "7": "7", "8": "8", "14": "14", "17": "19", "18": "20"}),
    ("C17401557", PCB + "/SIFA_JLC.pretty", "XIAO_nRF52840_SMD_JLC", {"1": "1", "7": "7", "8": "8", "14": "14", "15": "19", "16": "20"}),
    ("C431540", PCB + "/SIFA_JLC.pretty", "SW_SPDT_MSK12C02_JLC", {"1": "1", "2": "2", "3": "3"}),
    ("C2681567", PCB + "/SIFA_JLC.pretty", "SW_SP3T_MSK13C02_JLC", {"1": "1", "2": "2", "3": "3", "4": "4"}),
    ("C160352", PCB + "/SIFA_JLC.pretty", "JST_PH_B2B-PH-SM4-TB_Vertical_JLC", {"1": "1", "2": "2"}),
    ("C15127", PCB + "/SIFA_JLC.pretty", "SOT-23_JLC", {"1": "1", "2": "2", "3": "3"}),
    ("C474892", PCB + "/SIFA_JLC.pretty", "TerminalBlock_KF350-3.5-2P_JLC", {"1": "1", "2": "2"}),
    ("C318884", KI + "/Button_Switch_SMD.pretty", "SW_Push_1P1T_XKB_TS-1187A", {}),
    ("C20884", KI + "/Diode_SMD.pretty", "D_SOD-323", {"1": "1", "2": "2"}),
    ("C21190", KI + "/Resistor_SMD.pretty", "R_0603_1608Metric", {"1": "1", "2": "2"}),
    ("C14663", KI + "/Capacitor_SMD.pretty", "C_0603_1608Metric", {"1": "1", "2": "2"}),
]


def main(svgdir):
    out = []
    worst_all = 0.0
    for lcsc, lib, name, must in PAIRS:
        pkg, epads, holes = parse(os.path.join(svgdir, lcsc + ".pcb.svg"))
        fp = IO.FootprintLoad(lib, name)
        kpads = [(p.GetNumber(), pcbnew.ToMM(p.GetPosition().x), pcbnew.ToMM(p.GetPosition().y))
                 for p in fp.Pads() if p.GetAttribute() != pcbnew.PAD_ATTRIB_NPTH]
        out.append(f"== {lcsc}  JLC package {pkg}  <->  {os.path.basename(lib)}:{name}")
        worst = 0.0
        bad = []
        for num, x, y, *_ in epads:
            k = min(kpads, key=lambda q: math.hypot(q[1] - x, q[2] - y))
            d = math.hypot(k[1] - x, k[2] - y)
            worst = max(worst, d)
            flag = ""
            if num in must and must[num] != k[0]:
                flag = "  <-- PIN MISMATCH"
                bad.append(num)
            out.append(f"   JLC pad {num:>3} ({x:7.3f},{y:7.3f})  ->  KiCad pad {k[0] or '-':>3} ({k[1]:7.3f},{k[2]:7.3f})  d={d:.3f} mm{flag}")
        verdict = "OK" if worst < 0.35 and not bad else "CHECK"
        out.append(f"   worst pad-centre offset {worst:.3f} mm -> {verdict} (rotation 0 = JLC rotation 0)")
        worst_all = max(worst_all, worst)
    text = "\n".join(out)
    os.makedirs(os.path.join(PCB, "output"), exist_ok=True)
    with open(os.path.join(PCB, "output", "jlc-footprint-check.txt"), "w", encoding="utf-8") as f:
        f.write("JLC footprint check (EasyEDA preview SVGs linked from LCSC product pages, fetched 2026-12-13)\n")
        f.write("pad-centre offsets come from different pad-length choices; < 0.35 mm is fine for placement.\n\n")
        f.write(text + "\n")
    print(text)


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else r"D:/Agent/Apps/downloads/lcsc-api/svg")
