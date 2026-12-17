"""Parse the EasyEDA footprint preview SVG that LCSC links for a part
(result.edaSvgInfo.pcbSvg of the LCSC product-detail JSON) and print pad
positions in mm relative to the footprint origin (x right, y down, i.e. the
same convention as KiCad).  JLCPCB's CPL rotation 0 == this footprint as drawn.

usage: python easyeda_svg_pads.py <part.pcb.svg> [...]
"""
import re
import sys

U = 0.254  # EasyEDA canvas unit = 10 mil


def parse(path):
    t = open(path, encoding="utf-8").read()
    m = re.search(r'<g c_origin="([-\d.]+),([-\d.]+)" c_para="([^"]*)"', t)
    ox, oy = float(m.group(1)), float(m.group(2))
    para = m.group(3).split("`")
    pkg = para[para.index("package") + 1] if "package" in para else "?"
    pads = []
    for g in re.finditer(r'<g c_partid="part_pad"[^>]*>', t):
        s = g.group(0)
        num = re.search(r'number="([^"]*)"', s).group(1)
        cx, cy = map(float, re.search(r'c_origin="([-\d.]+),([-\d.]+)"', s).groups())
        w = float(re.search(r'c_width="([-\d.]+)"', s).group(1)) * U
        h = float(re.search(r'c_height="([-\d.]+)"', s).group(1)) * U
        rot = float(re.search(r'c_rotation="([-\d.]+)"', s).group(1))
        lay = re.search(r'layerid="(\d+)"', s).group(1)
        pads.append((num, round((cx - ox) * U, 3), round((cy - oy) * U, 3), round(w, 2), round(h, 2), rot, lay))
    holes = [(round((float(a) - ox) * U, 3), round((float(b) - oy) * U, 3))
             for a, b in re.findall(r'c_partid="part_hole"[^>]*c_origin="([-\d.]+),([-\d.]+)"', t)]
    return pkg, pads, holes


if __name__ == "__main__":
    for p in sys.argv[1:]:
        pkg, pads, holes = parse(p)
        print(f"== {p}  package={pkg}")
        for num, x, y, w, h, rot, lay in sorted(pads, key=lambda r: (r[0].zfill(4), r[1], r[2])):
            print(f"  pad {num:>4} x={x:8.3f} y={y:8.3f}  {w}x{h} rot={rot:g} layer={lay}")
        for x, y in holes:
            print(f"  NPTH x={x:8.3f} y={y:8.3f}")
