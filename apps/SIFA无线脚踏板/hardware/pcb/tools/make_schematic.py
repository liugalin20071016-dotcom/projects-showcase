"""Generate hardware/pcb/sifa_pedal_jlc.kicad_sch (single sheet) from the netlist below.

Symbols are copied (and flattened) from the KiCad 10 standard libraries and the Seeed
OPL_Kicad_Library, then every pin gets a net label (or a no-connect flag), so the drawing
is readable and the netlist is unambiguous.  The PCB is built from the netlist that
kicad-cli exports from this schematic (make_pcb.py), and DRC is run with schematic parity.
"""
import os
import uuid
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from sexpr import Q, loads, dumps, find, first  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
PCB = os.path.normpath(os.path.join(HERE, ".."))
SYMDIR = os.environ.get("KICAD_SYM_DIR", r"D:/Agent/Apps/kicad/share/kicad/symbols")
SEEED_SYM = os.environ.get("SEEED_XIAO_SYM", r"D:/Agent/Apps/downloads/seeed-opl-kicad/Seeed Studio XIAO Series Library/Seeed_Studio_XIAO_Series.kicad_sym")
PROJECT = "sifa_pedal_jlc"
NS = uuid.UUID("5f1f6a4e-0c39-4d2c-9a57-51fa0000beef")


def uid(*parts):
    return Q(str(uuid.uuid5(NS, "/".join(parts))))


ROOT = uid("root")

# ref, lib_id, value, footprint, LCSC, (x, y), {pin: net or None(=no connect)}
PARTS = [
    ("U1", "Seeed_Studio_XIAO_Series:XIAO-nRF52840-SMD", "XIAO nRF52840 (or Sense)", "SIFA_JLC:XIAO_nRF52840_SMD_JLC", "C17209540", (148.59, 101.6),
     {"1": "PEDAL", "2": "PAIR", "3": "MODE_A", "4": "MODE_B", "5": None, "6": None, "7": None, "8": None, "9": None,
      "10": None, "11": None, "12": None, "13": "GND", "14": None, "15": None, "16": None, "17": None, "18": "GND",
      "19": "XIAO_BAT", "20": "GND", "21": None, "22": None}),
    ("J1", "Connector_Generic:Conn_01x02", "BATTERY 1S LiPo (JST PH2.0)", "SIFA_JLC:JST_PH_B2B-PH-SM4-TB_Vertical_JLC", "C160352", (30.48, 60.96),
     {"1": "VBAT_IN", "2": "GND"}),
    ("Q1", "Transistor_FET:AO3401A", "AO3401A", "SIFA_JLC:SOT-23_JLC", "C15127", (60.96, 58.42),
     {"1": "GATE", "2": "BSRC", "3": "VBAT_IN"}),
    ("Q2", "Transistor_FET:AO3401A", "AO3401A", "SIFA_JLC:SOT-23_JLC", "C15127", (86.36, 58.42),
     {"1": "GATE", "2": "BSRC", "3": "XIAO_BAT"}),
    ("SW1", "Switch:SW_SPDT", "POWER MSK12C02", "SIFA_JLC:SW_SPDT_MSK12C02_JLC", "C431540", (73.66, 81.28),
     {"1": "GND", "2": "GATE", "3": "BSRC"}),
    ("J2", "Connector:Screw_Terminal_01x02", "PEDAL SWITCH (NO)", "SIFA_JLC:TerminalBlock_KF350-3.5-2P_JLC", "C474892", (30.48, 137.16),
     {"1": "PEDAL_EXT", "2": "GND"}),
    ("D1", "Device:D_TVS", "RLSD32A051LC", "Diode_SMD:D_SOD-323", "C20884", (55.88, 147.32),
     {"1": "PEDAL_EXT", "2": "GND"}),
    ("R1", "Device:R", "1k", "Resistor_SMD:R_0603_1608Metric", "C21190", (76.2, 134.62),
     {"1": "PEDAL", "2": "PEDAL_EXT"}),
    ("C1", "Device:C", "100nF", "Capacitor_SMD:C_0603_1608Metric", "C14663", (96.52, 147.32),
     {"1": "PEDAL", "2": "GND"}),
    ("SW3", "Switch:SW_Push", "PAIR TS-1187A-B-A-B", "Button_Switch_SMD:SW_Push_1P1T_XKB_TS-1187A", "C318884", (220.98, 68.58),
     {"1": "PAIR", "2": "GND"}),
    ("SW2", "Switch:SW_SP3T", "MODE MSK13C02", "SIFA_JLC:SW_SP3T_MSK13C02_JLC", "C2681567", (220.98, 109.22),
     {"1": "MODE_A", "2": None, "3": "GND", "4": "MODE_B"}),
]

NOTES = [
    ((20.32, 25.4), "SIFA Wireless pedal - JLC SMT carrier board for XIAO nRF52840 / nRF52840 Sense   (v0.9, NOT YET BUILT OR TESTED)"),
    ((20.32, 31.75), "Pins as firmware/transmitter/boards/xiao_ble_nrf52840.overlay: PEDAL=D0 PAIR=D1 MODE_A=D2 MODE_B=D3, all to GND, internal pull-ups."),
    ((20.32, 38.1), "Q1/Q2 back-to-back P-MOSFETs: reverse-battery protection + power switch.  SW1 only drives the gates (no load current):"),
    ((20.32, 42.16), "SW1 1-2 (GATE=GND) = ON;  SW1 2-3 (GATE=BSRC) = OFF, battery fully disconnected (also no charging, same as before)."),
    ((20.32, 46.22), "J1: pin 1 = BAT+ (red), pin 2 = BAT- . Chinese PH2.0 packs are wired both ways: CHECK WITH A MULTIMETER. Reversed = board stays off (protected)."),
    ((20.32, 118.11), "Pedal input: J2 to a normally-open foot switch (COM + NO, polarity free).  R1 + C1 low-pass, D1 bidirectional ESD (IR <= 1 uA)."),
    ((185.42, 88.9), "SW2 positions: 1-3 = BLE (MODE_A), 2-3 = 2.4G (none), 3-4 = USB (MODE_B)."),
]


def load_lib(path):
    return loads(open(path, encoding="utf-8").read())


def get_symbol(libtree, name):
    for s in find(libtree, "symbol"):
        if s[1] == name:
            return s
    raise KeyError(name)


def flatten(libtree, name, libnick):
    """Return a lib_symbols entry 'libnick:name', resolving (extends ...)."""
    s = get_symbol(libtree, name)
    ext = first(s, "extends")
    if ext:
        parent = flatten(libtree, ext[1], libnick)
        out = [e for e in parent]
        out[1] = Q(libnick + ":" + name)
        # override properties from the child
        child_props = {p[1]: p for p in find(s, "property")}
        out = [child_props.get(e[1], e) if isinstance(e, list) and e and e[0] == "property" else e for e in out]
        # rename sub-symbols NAMEPARENT_u_b -> NAME_u_b
        pname = ext[1]
        fixed = []
        for e in out:
            if isinstance(e, list) and e and e[0] == "symbol":
                e = list(e)
                e[1] = Q(str(e[1]).replace(pname + "_", name + "_", 1))
            fixed.append(e)
        return fixed
    out = list(s)
    out[1] = Q(libnick + ":" + name)
    return out


def pins_of(sym):
    pins = {}
    for sub in find(sym, "symbol"):
        parts = str(sub[1]).rsplit("_", 2)
        unit = parts[-2]
        if unit not in ("0", "1"):
            continue
        for p in find(sub, "pin"):
            at = first(p, "at")
            num = first(p, "number")[1]
            pins[str(num)] = (float(at[1]), float(at[2]), float(at[3]) if len(at) > 3 else 0.0)
    return pins


def font(size=1.27):
    return ["effects", ["font", ["size", size, size]]]


def prop(name, value, x, y, hide=False):
    p = ["property", Q(name), Q(value), ["at", x, y, 0]]
    if hide:
        p.append(["hide", "yes"])
    p.append(font())
    return p


def main():
    libs = {
        "Device": load_lib(os.path.join(SYMDIR, "Device.kicad_sym")),
        "Switch": load_lib(os.path.join(SYMDIR, "Switch.kicad_sym")),
        "Connector": load_lib(os.path.join(SYMDIR, "Connector.kicad_sym")),
        "Connector_Generic": load_lib(os.path.join(SYMDIR, "Connector_Generic.kicad_sym")),
        "Transistor_FET": load_lib(os.path.join(SYMDIR, "Transistor_FET.kicad_sym")),
        "Seeed_Studio_XIAO_Series": load_lib(SEEED_SYM),
    }
    lib_symbols = ["lib_symbols"]
    symdefs = {}
    for ref, lib_id, *_ in PARTS:
        if lib_id in symdefs:
            continue
        nick, name = lib_id.split(":")
        sd = flatten(libs[nick], name, nick)
        symdefs[lib_id] = sd
        lib_symbols.append(sd)

    body = []
    netlist_check = {}
    for ref, lib_id, value, fpname, lcsc, (X, Y), conn in PARTS:
        sd = symdefs[lib_id]
        pins = pins_of(sd)
        if set(pins) != set(conn):
            raise SystemExit(f"{ref}: pins {sorted(pins)} != netlist {sorted(conn)}")
        inst = ["symbol", ["lib_id", Q(lib_id)], ["at", X, Y, 0], ["unit", 1],
                ["exclude_from_sim", "no"], ["in_bom", "yes"], ["on_board", "yes"], ["dnp", "no"],
                ["uuid", uid("sym", ref)],
                prop("Reference", ref, X, Y - 3.81 if not ref.startswith("U") else Y - 30.48),
                prop("Value", value, X, Y + 3.81 if not ref.startswith("U") else Y + 15.24),
                prop("Footprint", fpname, X, Y, True),
                prop("Datasheet", "", X, Y, True),
                prop("Description", "", X, Y, True),
                prop("LCSC", lcsc, X, Y, True)]
        for num in sorted(pins, key=lambda s: int(s)):
            inst.append(["pin", Q(num), ["uuid", uid("pin", ref, num)]])
        inst.append(["instances", ["project", Q(PROJECT), ["path", Q("/" + ROOT), ["reference", Q(ref)], ["unit", 1]]]])
        body.append(inst)
        for num, (px, py, pa) in pins.items():
            x, y = round(X + px, 4), round(Y - py, 4)
            net = conn[num]
            if net is None:
                body.append(["no_connect", ["at", x, y], ["uuid", uid("nc", ref, num)]])
                continue
            netlist_check.setdefault(net, []).append(f"{ref}.{num}")
            la = (pa + 180) % 360
            just = ["justify", "left", "bottom"] if la in (0, 90) else ["justify", "right", "bottom"]
            body.append(["label", Q(net), ["at", x, y, la], ["fields_autoplaced", "yes"],
                         ["effects", ["font", ["size", 1.27, 1.27]], just], ["uuid", uid("lbl", ref, num)]])
    for i, ((x, y), s) in enumerate(NOTES):
        body.append(["text", Q(s), ["exclude_from_sim", "no"], ["at", x, y, 0],
                     ["effects", ["font", ["size", 1.524, 1.524]], ["justify", "left", "bottom"]], ["uuid", uid("note", str(i))]])

    sch = ["kicad_sch", ["version", 20250114], ["generator", Q("sifa_make_schematic")], ["generator_version", Q("10.0")],
           ["uuid", ROOT], ["paper", Q("A3")],
           ["title_block", ["title", Q("SIFA Wireless pedal - JLC carrier board")], ["date", Q("2026-12-13")], ["rev", Q("0.9-jlc1")],
            ["company", Q("SIFA Wireless")], ["comment", 1, Q("Generated by hardware/pcb/tools/make_schematic.py - edit the script, not this file")],
            ["comment", 2, Q("NOT VERIFIED ON REAL HARDWARE")]],
           lib_symbols] + body + [["sheet_instances", ["path", Q("/"), ["page", Q("1")]]], ["embedded_fonts", "no"]]
    out = os.path.join(PCB, PROJECT + ".kicad_sch")
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        f.write(dumps(sch) + "\n")
    print("wrote", out)
    for net in sorted(netlist_check):
        print(f"  {net:10s} {' '.join(sorted(netlist_check[net]))}")


if __name__ == "__main__":
    main()
