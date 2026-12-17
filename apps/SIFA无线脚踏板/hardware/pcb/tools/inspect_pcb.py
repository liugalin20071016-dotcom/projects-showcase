"""Print a summary of the generated board (for review): rules, vias, zone fill, nets per pad."""
import os
import sys
import pcbnew

b = pcbnew.LoadBoard(sys.argv[1])
ds = b.GetDesignSettings()
print("edge clearance", pcbnew.ToMM(ds.m_CopperEdgeClearance), "min clearance", pcbnew.ToMM(ds.m_MinClearance),
      "min track", pcbnew.ToMM(ds.m_TrackMinWidth), "layers", ds.GetCopperLayerCount(),
      "thickness", pcbnew.ToMM(ds.GetBoardThickness()))
bb = b.GetBoardEdgesBoundingBox()
print("board bbox mm", pcbnew.ToMM(bb.GetWidth()), "x", pcbnew.ToMM(bb.GetHeight()))
for t in b.GetTracks():
    if t.GetClass() == "PCB_VIA":
        p = t.GetPosition()
        print("via", round(pcbnew.ToMM(p.x), 2), round(pcbnew.ToMM(p.y), 2), t.GetNetname())
for z in b.Zones():
    if z.GetIsRuleArea():
        print("rule area", z.GetZoneName())
    else:
        print("zone", z.GetNetname(), pcbnew.LayerName(z.GetLayer()), "filled" if z.IsFilled() else "NOT FILLED",
              "area mm2 %.0f" % (z.GetFilledArea() / 1e12))
for fp in sorted(b.GetFootprints(), key=lambda f: f.GetReference()):
    pads = ", ".join(f"{p.GetNumber() or '-'}:{p.GetNetname().lstrip('/') or 'nc'}" for p in fp.Pads())
    print(fp.GetReference(), fp.GetValue(), "|", pads)
