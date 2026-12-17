"""Build hardware/pcb/SIFA_JLC.pretty.

Every footprint here has its ORIGIN and 0-degree ORIENTATION matched to the
EasyEDA/JLC footprint of the LCSC part it is used with (checked against the
pad coordinates in the LCSC-linked EasyEDA preview SVGs with
easyeda_svg_pads.py, see hardware/pcb/README.md).  Therefore the KiCad
position file can be used as the JLC CPL with no rotation/offset table.

Run with KiCad's python:  D:/Agent/Apps/kicad/bin/python.exe make_footprints.py
"""
import os
import sys
import pcbnew

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.normpath(os.path.join(HERE, "..", "SIFA_JLC.pretty")).replace("\\", "/")
KI = os.environ.get("KICAD_FP_DIR", r"D:/Agent/Apps/kicad/share/kicad/footprints")
SEEED = os.environ.get("SEEED_XIAO_FP", r"D:/Agent/Apps/downloads/seeed-opl-kicad/Seeed Studio XIAO Series Library/XIAO-nRF52840-SMD.kicad_mod")

MM = pcbnew.FromMM
IO = pcbnew.PCB_IO_KICAD_SEXPR()



def load(lib, name):
    return IO.FootprintLoad(os.path.join(KI, lib + ".pretty"), name)


def load_file(path):
    d, f = os.path.split(path)
    return IO.FootprintLoad(d, os.path.splitext(f)[0])


def transform(fp, dx=0.0, dy=0.0, rot=0.0):
    """Rotate all items about the origin by rot degrees (KiCad CCW), then move by (dx,dy) mm.
    Works on a footprint that sits at (0,0) / 0 deg (fresh from the library)."""
    if rot:
        fp.SetOrientationDegrees(rot)
        # bake the rotation into the items: re-read the board-frame geometry as local geometry
    fp.SetPosition(pcbnew.VECTOR2I(MM(dx), MM(dy)))
    # Bake: build a new footprint whose items are at their current absolute positions
    new = pcbnew.FOOTPRINT(None)
    new.SetFPID(fp.GetFPID())
    new.SetAttributes(fp.GetAttributes())
    for it in list(fp.GraphicalItems()) + list(fp.Pads()) + list(fp.Zones()):
        c = it.Duplicate()
        new.Add(c)
    for f in (fp.Reference(), fp.Value()):
        pass
    # Items were duplicated with absolute coordinates; place new footprint at origin
    new.SetPosition(pcbnew.VECTOR2I(0, 0))
    new.SetOrientationDegrees(0)
    new.Reference().SetPosition(fp.Reference().GetPosition())
    new.Value().SetPosition(fp.Value().GetPosition())
    new.Reference().SetLayer(pcbnew.F_SilkS)
    new.Value().SetLayer(pcbnew.F_Fab)
    for m in fp.Models():
        new.Models().push_back(m)
    return new


def finish(fp, name, descr, keywords=""):
    fp.SetFPID(pcbnew.LIB_ID("SIFA_JLC", name))
    fp.SetLibDescription(descr)
    fp.SetKeywords(keywords)
    fp.Reference().SetText("REF**")
    fp.Value().SetText(name)
    IO.FootprintSave(OUT, fp)
    print("saved", name)


def line(fp, layer, x1, y1, x2, y2, w=0.12):
    s = pcbnew.PCB_SHAPE(fp, pcbnew.SHAPE_T_SEGMENT)
    s.SetStart(pcbnew.VECTOR2I(MM(x1), MM(y1)))
    s.SetEnd(pcbnew.VECTOR2I(MM(x2), MM(y2)))
    s.SetLayer(layer)
    s.SetWidth(MM(w))
    fp.Add(s)


def rect(fp, layer, x1, y1, x2, y2, w=0.12):
    for a in ((x1, y1, x2, y1), (x2, y1, x2, y2), (x2, y2, x1, y2), (x1, y2, x1, y1)):
        line(fp, layer, *a, w=w)


def text(fp, layer, s, x, y, size=0.8):
    t = pcbnew.PCB_TEXT(fp)
    t.SetText(s)
    t.SetLayer(layer)
    t.SetPosition(pcbnew.VECTOR2I(MM(x), MM(y)))
    t.SetTextSize(pcbnew.VECTOR2I(MM(size), MM(size)))
    t.SetTextThickness(MM(size * 0.15))
    fp.Add(t)


def smd(fp, num, x, y, w, h, shape=pcbnew.PAD_SHAPE_ROUNDRECT):
    p = pcbnew.PAD(fp)
    p.SetNumber(num)
    p.SetAttribute(pcbnew.PAD_ATTRIB_SMD)
    p.SetShape(shape)
    if shape == pcbnew.PAD_SHAPE_ROUNDRECT:
        p.SetRoundRectRadiusRatio(0.25)
    p.SetSize(pcbnew.VECTOR2I(MM(w), MM(h)))
    p.SetPosition(pcbnew.VECTOR2I(MM(x), MM(y)))
    ls = pcbnew.LSET()
    for l in (pcbnew.F_Cu, pcbnew.F_Paste, pcbnew.F_Mask):
        ls.AddLayer(l)
    p.SetLayerSet(ls)
    fp.Add(p)
    return p


def npth(fp, x, y, d):
    p = pcbnew.PAD(fp)
    p.SetNumber("")
    p.SetAttribute(pcbnew.PAD_ATTRIB_NPTH)
    p.SetShape(pcbnew.PAD_SHAPE_CIRCLE)
    p.SetSize(pcbnew.VECTOR2I(MM(d), MM(d)))
    p.SetDrillSize(pcbnew.VECTOR2I(MM(d), MM(d)))
    p.SetPosition(pcbnew.VECTOR2I(MM(x), MM(y)))
    ls = pcbnew.LSET()
    ls.AddLayer(pcbnew.F_Cu)
    ls.AddLayer(pcbnew.B_Cu)
    ls.AddLayer(pcbnew.F_Mask)
    ls.AddLayer(pcbnew.B_Mask)
    p.SetLayerSet(ls)
    fp.Add(p)


def tht(fp, num, x, y, d, drill, square=False):
    p = pcbnew.PAD(fp)
    p.SetNumber(num)
    p.SetAttribute(pcbnew.PAD_ATTRIB_PTH)
    p.SetShape(pcbnew.PAD_SHAPE_RECT if square else pcbnew.PAD_SHAPE_CIRCLE)
    p.SetSize(pcbnew.VECTOR2I(MM(d), MM(d)))
    p.SetDrillSize(pcbnew.VECTOR2I(MM(drill), MM(drill)))
    p.SetPosition(pcbnew.VECTOR2I(MM(x), MM(y)))
    p.SetLayerSet(pcbnew.PAD.PTHMask())
    fp.Add(p)


def new_fp():
    fp = pcbnew.FOOTPRINT(None)
    fp.Reference().SetLayer(pcbnew.F_SilkS)
    fp.Value().SetLayer(pcbnew.F_Fab)
    return fp


def main():
    os.makedirs(OUT, exist_ok=True)

    # --- XIAO nRF52840 (non-Sense C17209540 / Sense C17401557), SMD castellated + back pads
    # Seeed footprint origin is the module's bottom-left corner.  The JLC footprint origin is at
    # Seeed (8.9175, -10.161) (pad-row centre +0.339 mm toward the antenna end); USB-C at -Y,
    # pin 1 (D0) top-left, in both.  Shift so that our origin == JLC origin.
    fp = load_file(SEEED)
    fp = transform(fp, dx=-8.9175, dy=10.161)
    fp.SetAttributes(pcbnew.FP_SMD)
    # The Seeed silk outline (incl. the USB-C outline that sticks out past the module) would end up
    # off-board / under the module; keep it as documentation on F.Fab instead.
    for g in fp.GraphicalItems():
        if g.GetLayer() == pcbnew.F_SilkS:
            g.SetLayer(pcbnew.F_Fab)
    text(fp, pcbnew.F_Fab, "USB-C END", 0, -9.0, 0.8)
    text(fp, pcbnew.F_Fab, "ANTENNA END", 0, 9.0, 0.6)
    fp.Reference().SetPosition(pcbnew.VECTOR2I(MM(0), MM(-1.5)))
    fp.Reference().SetLayer(pcbnew.F_Fab)
    finish(fp, "XIAO_nRF52840_SMD_JLC",
           "Seeed XIAO nRF52840 (Sense) SMD, castellated + back BAT/GND/SWD/NFC pads. Geometry from Seeed OPL_Kicad_Library "
           "XIAO-nRF52840-SMD; origin/rotation = JLC footprint of C17209540 (USB-C toward -Y)", "XIAO nRF52840 SMD JLC")

    # --- Shou Han MSK12C02 SPDT slide switch (C431540): KiCad pads, JLC origin is 0.551 mm above the peg holes
    fp = load("Button_Switch_SMD", "SW_SPDT_Shouhan_MSK12C02")
    fp = transform(fp, dx=0, dy=0.551)
    finish(fp, "SW_SPDT_MSK12C02_JLC", "Shou Han MSK12C02 SPDT slide switch (LCSC C431540); actuator +Y; origin = JLC footprint", "slide switch")

    # --- Shou Han MSK13C02 SP3T slide switch (C2681567): pads from the JLC footprint / datasheet
    fp = new_fp()
    for n, x in (("1", -3.0), ("2", -1.5), ("3", 1.5), ("4", 3.0)):
        smd(fp, n, x, -1.525, 0.7, 1.8)
    for x in (-5.3, 5.3):
        for y in (-0.973, 1.526):
            smd(fp, "", x, y, 1.0, 0.85, pcbnew.PAD_SHAPE_RECT)
    for x in (-2.5, 2.5):
        npth(fp, x, 0.276, 0.85)
    # body 9.6 x 2.8, peg holes 0.45 below body centre line; actuator 1.3 wide, sticks out 1.45 on +Y
    cy = 0.276 - 0.45
    rect(fp, pcbnew.F_Fab, -4.8, cy - 1.4, 4.8, cy + 1.4, 0.1)
    rect(fp, pcbnew.F_Fab, -0.65, cy + 1.4, 0.65, cy + 2.85, 0.1)
    line(fp, pcbnew.F_SilkS, -4.1, cy + 1.55, 4.1, cy + 1.55)
    line(fp, pcbnew.F_SilkS, -4.1, cy - 1.55, -3.6, cy - 1.55)
    line(fp, pcbnew.F_SilkS, 3.6, cy - 1.55, 4.1, cy - 1.55)
    rect(fp, pcbnew.F_CrtYd, -6.05, -2.7, 6.05, cy + 3.1, 0.05)
    text(fp, pcbnew.F_Fab, "3=COM", 0, cy, 0.5)
    fp.Reference().SetPosition(pcbnew.VECTOR2I(MM(0), MM(-3.4)))
    fp.SetAttributes(pcbnew.FP_SMD)
    finish(fp, "SW_SP3T_MSK13C02_JLC", "Shou Han MSK13C02 SP3T slide switch (LCSC C2681567), pin 3 common (1-3 / 2-3 / 3-4); actuator +Y; origin = JLC footprint", "slide switch SP3T")

    # --- JST B2B-PH-SM4-TB vertical (C160352): KiCad footprint rotated 180 deg, signal/MP midpoint at origin
    fp = load("Connector_JST", "JST_PH_B2B-PH-SM4-TB_1x02-1MP_P2.00mm_Vertical")
    fp = transform(fp, dx=0, dy=-0.625, rot=180)
    finish(fp, "JST_PH_B2B-PH-SM4-TB_Vertical_JLC", "JST PH 2.0 mm 2-pin SMD vertical B2B-PH-SM4-TB (LCSC C160352); pin 1 at +X; origin/rotation = JLC footprint", "JST PH battery")

    # --- SOT-23 rotated 180 deg (JLC SOT-23: pin 3 at -X, pins 1/2 at +X, pin 1 at +Y)
    fp = load("Package_TO_SOT_SMD", "SOT-23")
    fp = transform(fp, rot=180)
    finish(fp, "SOT-23_JLC", "SOT-23, rotated so 0 deg == JLC/EasyEDA SOT-23 (pin 3 at -X)", "SOT-23")

    # --- KF350-3.5-2P screw terminal (C474892), THT, datasheet hole 1.0 (+0.1); wire entry toward +Y
    fp = new_fp()
    tht(fp, "1", -1.75, 0, 2.0, 1.1, square=True)
    tht(fp, "2", 1.75, 0, 2.0, 1.1)
    rect(fp, pcbnew.F_SilkS, -3.62, -3.62, 3.62, 3.52)
    line(fp, pcbnew.F_SilkS, -3.62, -1.87, 3.62, -1.87)
    for x in (-1.75, 1.75):  # wire-entry windows on the +Y face
        rect(fp, pcbnew.F_SilkS, x - 0.95, 1.6, x + 0.95, 3.52)
    rect(fp, pcbnew.F_Fab, -3.5, -3.5, 3.5, 3.4, 0.1)
    rect(fp, pcbnew.F_CrtYd, -3.9, -3.9, 3.9, 3.8, 0.05)
    text(fp, pcbnew.F_Fab, "WIRE IN", 0, 4.4, 0.6)
    fp.Reference().SetPosition(pcbnew.VECTOR2I(MM(0), MM(-4.6)))
    fp.SetAttributes(pcbnew.FP_THROUGH_HOLE)
    finish(fp, "TerminalBlock_KF350-3.5-2P_JLC", "Cixi Kefa KF350-3.5-2P screw terminal 3.5 mm (LCSC C474892), wire entry +Y; origin = JLC footprint", "terminal block screw")


if __name__ == "__main__":
    main()
