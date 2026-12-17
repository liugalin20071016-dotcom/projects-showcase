"""Build hardware/pcb/sifa_pedal_jlc.kicad_pcb from the schematic netlist.

  kicad-cli sch export netlist --format kicadsexpr -o output/sifa_pedal_jlc.net sifa_pedal_jlc.kicad_sch
  python make_pcb.py            (KiCad's python)

Placement, routing, pours and silkscreen are all here, so the board is reproducible.
Board: 52 x 30 mm, 2 layers, 1.6 mm.  Coordinates in mm, KiCad frame (y down), board top-left = (100,100).
XIAO is rotated 180 deg: USB-C at the bottom edge, antenna end flush with the notch edge
(no copper under/next to the antenna).
"""
import math
import os
import sys
import pcbnew

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from sexpr import loads, find, first  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
PCB = os.path.normpath(os.path.join(HERE, "..")).replace("\\", "/")
KI = os.environ.get("KICAD_FP_DIR", r"D:/Agent/Apps/kicad/share/kicad/footprints").replace("\\", "/")
NAME = "sifa_pedal_jlc"
IO = pcbnew.PCB_IO_KICAD_SEXPR()
MM = pcbnew.FromMM


def V(x, y):
    return pcbnew.VECTOR2I(MM(x), MM(y))


LIBS = {"SIFA_JLC": PCB + "/SIFA_JLC.pretty"}

# ---------------------------------------------------------------- placement (x, y, rotation deg)
PLACE = {
    "U1": (109.8, 119.111, 180),   # XIAO: USB-C flush with bottom edge (y=130), antenna end at y=109.05
    "J1": (128.0, 105.0, 0),       # battery JST PH vertical, pin 1 (+) at x=129
    "Q1": (135.0, 103.5, 0),
    "Q2": (140.0, 103.5, 0),
    "SW1": (149.55, 105.0, 90),    # power slide switch, actuator out of the right edge
    "SW2": (149.6, 117.5, 90),     # mode slide switch, actuator out of the right edge
    "SW3": (141.5, 126.5, 0),      # pair button (pressed from above)
    "J2": (130.0, 126.3, 0),       # pedal screw terminal, wire entry out of the bottom edge
    "D1": (125.0, 124.6, 90),
    "R1": (121.8, 127.07, 0),
    "C1": (121.8, 129.0, 0),
}
# notch: the XIAO antenna end (module edge y=109.05) sits 0.85 mm inside the notch edge
OUTLINE = [(100, 108.2), (120, 108.2), (120, 100), (152, 100), (152, 130), (100, 130)]
HOLES = [(143.5, 109.5), (149.5, 127.5)]  # M2 mounting holes (NPTH 2.2), none near the antenna
ANT_KEEPOUT = [(100, 100), (124.5, 100), (124.5, 114.6), (100, 114.6)]

W_SIG, W_PWR = 0.25, 0.3
# routes: (net, layer, width, [points]) ; a point is (x, y) or "REF.PAD"
ROUTES = [
    # power: battery -> Q1 -> Q2 -> XIAO BAT pad (back pad 19, under the module)
    ("VBAT_IN", "F", 0.4, ["J1.1", (129.0, 103.5), "Q1.3"]),
    ("BSRC", "F", W_PWR, ["Q1.2", "Q2.2", (147.0, 102.6), "SW1.3"]),
    ("GATE", "F", W_SIG, ["Q1.1", "Q2.1", (147.0, 104.3), "SW1.2"]),
    ("XIAO_BAT", "F", W_PWR, ["Q2.3", (137.5, 103.5)]),
    ("XIAO_BAT", "B", 0.4, [(137.5, 103.5), (137.5, 108.0), (125.0, 117.5), (115.2, 117.5), (114.27, 118.35)]),
    ("XIAO_BAT", "F", 0.4, [(114.27, 118.35), "U1.19"]),
    # signals out of the XIAO right column
    ("MODE_B", "F", W_SIG, ["U1.4", (145.0, 119.45), (146.6, 114.5), "SW2.4"]),
    ("MODE_A", "F", W_SIG, ["U1.3", (145.5, 121.99), (147.0, 120.5), "SW2.1"]),
    ("PAIR", "F", W_SIG, ["U1.2", (120.1, 124.53)]),
    ("PAIR", "B", W_SIG, [(120.1, 124.53), (137.2, 124.53), (137.2, 124.625)]),
    ("PAIR", "F", W_SIG, [(137.2, 124.625), (138.5, 124.625), (144.5, 124.625)]),   # both "1" pads of SW3
    ("GND", "F", W_SIG, [(138.5, 128.375), (144.5, 128.375)]),                      # both "2" pads of SW3
    ("PEDAL", "F", W_SIG, ["U1.1", "R1.1", "C1.1"]),
    ("PEDAL_EXT", "F", W_SIG, ["R1.2", (125.0, 126.94), "J2.1"]),
    ("PEDAL_EXT", "F", W_SIG, ["D1.1", (125.0, 126.94)]),
    # GND stubs to stitching vias (pours do the rest)
    ("GND", "F", W_PWR, ["SW1.1", (146.8, 107.25)]),
    ("GND", "F", W_PWR, ["SW2.3", (147.0, 116.9)]),
    ("GND", "F", W_PWR, ["D1.2", (126.2, 123.2)]),
    ("GND", "F", W_PWR, ["C1.2", (124.0, 129.0)]),
    ("GND", "F", W_PWR, ["J1.2", (127.0, 107.8)]),
    ("GND", "F", W_PWR, ["U1.20", (114.27, 123.0)]),
    ("GND", "F", W_PWR, ["U1.18", (108.56, 123.7)]),
    ("GND", "F", W_PWR, ["U1.13", (104.2, 124.53)]),
]
VIAS = [
    ("XIAO_BAT", 137.5, 103.5), ("XIAO_BAT", 114.27, 118.35),
    ("PAIR", 120.1, 124.53), ("PAIR", 137.2, 124.625),
    ("GND", 146.8, 107.25), ("GND", 147.0, 116.9), ("GND", 126.2, 123.2), ("GND", 124.0, 129.0),
    ("GND", 127.0, 107.8), ("GND", 114.27, 123.0), ("GND", 108.56, 123.7), ("GND", 104.2, 124.53),
    # extra stitching
    ("GND", 131.0, 109.0), ("GND", 140.5, 108.5), ("GND", 133.5, 117.0), ("GND", 140.0, 113.0),
    ("GND", 146.0, 127.5), ("GND", 134.5, 129.0), ("GND", 151.0, 111.0), ("GND", 130.0, 116.8),
]
SILK = [  # text, x, y, size, rotation   (JLC: text height >= 0.8 mm)
    ("SIFA PEDAL JLC v0.9", 135.0, 113.4, 0.8, 0),
    ("UNTESTED PROTOTYPE", 135.0, 115.0, 0.8, 0),
    ("+", 130.9, 102.4, 1.2, 0),
    ("-", 125.1, 102.4, 1.2, 0),
    ("BAT", 128.0, 110.0, 0.9, 0),
    ("CHECK POLARITY", 128.0, 111.4, 0.8, 0),
    ("PWR", 145.3, 105.0, 0.8, 90),
    ("ON", 146.6, 109.6, 0.8, 0),
    ("OFF", 146.4, 101.0, 0.8, 0),
    ("BLE  2.4G  USB", 144.2, 117.5, 0.8, 90),   # reads bottom->top: BLE at the bottom end of SW2
    ("PAIR", 141.5, 122.9, 0.8, 0),
    ("PEDAL", 130.0, 121.6, 0.8, 0),
]

def load_net(path):
    t = loads(open(path, encoding="utf-8").read())
    comps = {}
    for c in find(first(t, "components"), "comp"):
        ref = str(first(c, "ref")[1])
        comps[ref] = {
            "value": str(first(c, "value")[1]),
            "footprint": str(first(c, "footprint")[1]),
            "tstamp": str(first(c, "tstamps")[1]),
            "fields": {str(f[1][1]): (str(f[2]) if len(f) > 2 else "") for f in find(first(c, "fields") or [], "field")},
        }
    nets = {}
    for n in find(first(t, "nets"), "net"):
        name = str(first(n, "name")[1])
        nodes = [(str(first(x, "ref")[1]), str(first(x, "pin")[1])) for x in find(n, "node")]
        nets[name] = nodes
    return comps, nets


def load_fp(libid):
    nick, name = libid.split(":")
    path = LIBS.get(nick, KI + "/" + nick + ".pretty")
    fp = IO.FootprintLoad(path, name)
    if fp is None:
        raise SystemExit("footprint not found: " + libid)
    fp.SetFPID(pcbnew.LIB_ID(nick, name))
    return fp


def seg(board, layer, a, b, w=0.1):
    s = pcbnew.PCB_SHAPE(board, pcbnew.SHAPE_T_SEGMENT)
    s.SetStart(V(*a))
    s.SetEnd(V(*b))
    s.SetLayer(layer)
    s.SetWidth(MM(w))
    board.Add(s)


def zone(board, layer, pts, net=None, keepout=False, name=""):
    z = pcbnew.ZONE(board)
    z.SetLayer(layer)
    if keepout:
        z.SetIsRuleArea(True)
        ls = pcbnew.LSET()
        ls.AddLayer(pcbnew.F_Cu)
        ls.AddLayer(pcbnew.B_Cu)
        z.SetLayerSet(ls)
        z.SetDoNotAllowTracks(True)
        z.SetDoNotAllowVias(True)
        z.SetDoNotAllowZoneFills(True)
        z.SetDoNotAllowPads(False)
        z.SetDoNotAllowFootprints(False)
        z.SetZoneName(name)
    else:
        z.SetNet(net)
        z.SetLocalClearance(MM(0.3))
        z.SetMinThickness(MM(0.25))
        z.SetPadConnection(pcbnew.ZONE_CONNECTION_THERMAL)
        z.SetThermalReliefGap(MM(0.4))
        z.SetThermalReliefSpokeWidth(MM(0.4))
        z.SetIslandRemovalMode(pcbnew.ISLAND_REMOVAL_MODE_ALWAYS)
    ol = z.Outline()
    ol.NewOutline()
    for x, y in pts:
        ol.Append(MM(x), MM(y))
    board.Add(z)
    return z


def write_project():
    """Project file with the design rules (JLC standard 2-layer process, conservative)."""
    import json
    pro = {
        "meta": {"filename": NAME + ".kicad_pro", "version": 3},
        "board": {
            "design_settings": {
                "rules": {
                    "min_clearance": 0.2, "min_copper_edge_clearance": 0.3, "min_hole_clearance": 0.25,
                    "min_hole_to_hole": 0.5, "min_silk_clearance": 0.0, "min_text_height": 0.8,
                    "min_text_thickness": 0.12, "min_through_hole_diameter": 0.3, "min_track_width": 0.15,
                    "min_via_annular_width": 0.13, "min_via_diameter": 0.5, "min_microvia_diameter": 0.2,
                    "min_microvia_drill": 0.1, "solder_mask_to_copper_clearance": 0.0, "use_height_for_length_calcs": True,
                },
                "defaults": {"board_outline_line_width": 0.1, "copper_line_width": 0.2, "silk_line_width": 0.12,
                             "silk_text_size_h": 0.8, "silk_text_size_v": 0.8, "silk_text_thickness": 0.12},
            },
        },
        "net_settings": {
            "classes": [{"name": "Default", "clearance": 0.2, "track_width": W_SIG, "via_diameter": 0.6, "via_drill": 0.3,
                         "microvia_diameter": 0.3, "microvia_drill": 0.1, "diff_pair_gap": 0.25, "diff_pair_width": 0.2,
                         "wire_width": 6, "bus_width": 12, "line_style": 0, "pcb_color": "rgba(0, 0, 0, 0.000)",
                         "schematic_color": "rgba(0, 0, 0, 0.000)", "priority": 2147483647}],
            "meta": {"version": 4},
        },
        "schematic": {"legacy_lib_dir": "", "legacy_lib_list": []},
        "sheets": [["5f1f6a4e-0c39-4d2c-9a57-51fa0000beef", "Root"]],
    }
    with open(os.path.join(PCB, NAME + ".kicad_pro"), "w", encoding="utf-8") as f:
        json.dump(pro, f, indent=2)


def main():
    comps, nets = load_net(os.path.join(PCB, "output", NAME + ".net"))
    board = pcbnew.BOARD()
    ds = board.GetDesignSettings()
    ds.SetCopperLayerCount(2)
    ds.SetAuxOrigin(V(100, 130))   # drill/place origin = board bottom-left -> positive Gerber/CPL coordinates
    ds.m_TrackMinWidth = MM(0.15)
    ds.m_MinClearance = MM(0.2)
    ds.m_ViasMinSize = MM(0.5)
    ds.m_MinThroughDrill = MM(0.3)
    ds.m_CopperEdgeClearance = MM(0.3)
    ds.m_HoleToHoleMin = MM(0.5)
    ds.m_HoleClearance = MM(0.25)
    ds.m_SilkClearance = MM(0.0)
    nc = ds.m_NetSettings.GetDefaultNetclass()
    nc.SetClearance(MM(0.2))
    nc.SetTrackWidth(MM(W_SIG))
    nc.SetViaDiameter(MM(0.6))
    nc.SetViaDrill(MM(0.3))
    tb = board.GetTitleBlock()
    tb.SetTitle("SIFA Wireless pedal - JLC carrier board")
    tb.SetRevision("0.9-jlc1")
    tb.SetDate("2026-12-13")
    tb.SetComment(0, "Generated by hardware/pcb/tools/make_pcb.py")
    tb.SetComment(1, "NOT VERIFIED ON REAL HARDWARE")

    # nets
    netinfo = {}
    for name in nets:
        ni = pcbnew.NETINFO_ITEM(board, name)
        board.Add(ni)
        netinfo[name] = ni
    padnet = {(r, p): n for n, nodes in nets.items() for r, p in nodes}

    def N(net):
        return netinfo[net] if net in netinfo else netinfo["/" + net]

    # footprints
    fps = {}
    for ref, c in comps.items():
        fp = load_fp(c["footprint"])
        fp.SetReference(ref)
        fp.SetValue(c["value"])
        fp.Reference().SetVisible(False)
        fp.SetPath(pcbnew.KIID_PATH("/" + c["tstamp"]))
        if "LCSC" in c["fields"]:
            f = pcbnew.PCB_FIELD(fp, fp.GetNextFieldOrdinal(), "LCSC")
            f.SetText(c["fields"]["LCSC"])
            f.SetVisible(False)
            f.SetLayer(pcbnew.F_Fab)
            fp.Add(f)
        x, y, rot = PLACE[ref]
        fp.SetPosition(V(x, y))
        fp.SetOrientationDegrees(rot)
        board.Add(fp)
        for pad in fp.Pads():
            n = padnet.get((ref, pad.GetNumber()))
            if n:
                pad.SetNet(netinfo[n])
        fps[ref] = fp
    for i, (x, y) in enumerate(HOLES):
        fp = load_fp("MountingHole:MountingHole_2.2mm_M2")
        fp.SetReference("H%d" % (i + 1))
        fp.SetValue("M2")
        fp.SetPosition(V(x, y))
        fp.SetAttributes(fp.GetAttributes() | pcbnew.FP_BOARD_ONLY | pcbnew.FP_EXCLUDE_FROM_BOM | pcbnew.FP_EXCLUDE_FROM_POS_FILES)
        fp.Reference().SetVisible(False)
        board.Add(fp)

    # outline
    for a, b in zip(OUTLINE, OUTLINE[1:] + OUTLINE[:1]):
        seg(board, pcbnew.Edge_Cuts, a, b, 0.1)

    def pt(p, toward=None):
        if isinstance(p, tuple):
            return p
        ref, num = p.split(".")
        cands = [q for q in fps[ref].Pads() if q.GetNumber() == num]
        if toward is not None and len(cands) > 1:
            cands.sort(key=lambda q: math.hypot(pcbnew.ToMM(q.GetPosition().x) - toward[0], pcbnew.ToMM(q.GetPosition().y) - toward[1]))
        q = cands[0].GetPosition()
        return (pcbnew.ToMM(q.x), pcbnew.ToMM(q.y))

    for net, layer, w, pts in ROUTES:
        lay = pcbnew.F_Cu if layer == "F" else pcbnew.B_Cu
        coords = []
        for i, p in enumerate(pts):
            nb = pts[i - 1] if i else (pts[i + 1] if len(pts) > 1 else None)
            coords.append(pt(p, nb if isinstance(nb, tuple) else None))
        for a, b in zip(coords, coords[1:]):
            t = pcbnew.PCB_TRACK(board)
            t.SetStart(V(*a))
            t.SetEnd(V(*b))
            t.SetWidth(MM(w))
            t.SetLayer(lay)
            t.SetNet(N(net))
            board.Add(t)
    for net, x, y in VIAS:
        v = pcbnew.PCB_VIA(board)
        v.SetPosition(V(x, y))
        v.SetWidth(MM(0.6))
        v.SetDrill(MM(0.3))
        v.SetNet(N(net))
        board.Add(v)

    # pours + antenna keep-out
    zone(board, pcbnew.F_Cu, OUTLINE, N("GND"))
    zone(board, pcbnew.B_Cu, OUTLINE, N("GND"))
    zone(board, pcbnew.F_Cu, ANT_KEEPOUT, keepout=True, name="XIAO antenna keep-out")

    for s, x, y, size, rot in SILK:
        t = pcbnew.PCB_TEXT(board)
        t.SetText(s)
        t.SetPosition(V(x, y))
        t.SetLayer(pcbnew.F_SilkS)
        t.SetTextSize(V(size, size))
        t.SetTextThickness(MM(max(0.12, size * 0.15)))
        t.SetTextAngleDegrees(rot)
        board.Add(t)

    filler = pcbnew.ZONE_FILLER(board)
    filler.Fill(board.Zones())
    out = os.path.join(PCB, NAME + ".kicad_pcb")
    pcbnew.SaveBoard(out, board)
    write_project()
    print("wrote", out)
    for ref, fp in sorted(fps.items()):
        p = fp.GetPosition()
        print(f"  {ref:4s} {fp.GetFPID().GetUniStringLibId():50s} ({pcbnew.ToMM(p.x):.3f}, {pcbnew.ToMM(p.y):.3f}) rot {fp.GetOrientationDegrees():g}")


if __name__ == "__main__":
    main()
