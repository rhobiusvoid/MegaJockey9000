"""Tests for the kit that need no controller: python tests/test_kit.py"""
import re
import sys
from pathlib import Path

root = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(root / "kit"))
import elite_dangerous as elite  # noqa: E402
import megajockey as mj  # noqa: E402

core = (root / "src/core/sbc.c").read_text(encoding="utf-8")
names = re.findall(r'"([^"]+)"', core[core.index("sbc_button_names[SBC_BTN_COUNT]"):core.index("sbc_axis_names[SBC_AXIS_COUNT]")])
assert [n for n in mj.LAMPS[:30]] == names[3:33], "lamp names are the driver's"

assert mj.light_report(["Eject"], 15, mj.BLINK, 5) == bytes([17, 50, 0x1F, 1, 0, 0, 0, 0])
assert mj.light_report(["Gear 5", "Comm 1"], 3, mj.STEADY, mj.FOREVER) == bytes([17, 255, 3, 0, 0, 0, 2, 0x20])
assert mj.light_report([], 0, mj.STEADY, 0)[1] == 0 and mj.show_report("alarm", 2) == bytes([18, 20, 3])
for bad in (lambda: mj.light_report(["Horn"]), lambda: mj.light_report(["Eject"], 16), lambda: mj.show_report("disco")):
    try:
        bad()
    except ValueError:
        continue
    raise AssertionError("accepted something impossible")

header = (root / "kit/megajockey.h").read_text(encoding="utf-8")
for name, lamp in (("MJ_EJECT", "Eject"), ("MJ_NIGHT_SCOPE", "Night Scope"), ("MJ_MAGAZINE_CHANGE", "Magazine Change"), ("MJ_GEAR_R", "Gear R"), ("MJ_GEAR_N", "Gear N")):
    assert int(re.search(rf"{name}\s+MJ_LAMP\((\d+)\)", header).group(1)) == mj.LAMPS.index(lamp), name
assert mj.LAMPS.index("F1") == 19 and mj.LAMPS.index("Comm 1") == 25 and mj.LAMPS.index("Gear 1") == 33

ship = elite.IN_SHIP | elite.SHIELDS
assert elite.wanted(ship | 1 << 2) == [(["Open/Close"], 15, mj.STEADY)] and elite.wanted(0) == []
assert elite.events(ship, elite.IN_SHIP) == [("alarm", 3)] and elite.events(0, elite.IN_SHIP) == [] and elite.events(ship, ship) == []
for lamps, level, effect in elite.LIGHTS.values():
    mj.light_report(lamps, level, effect)
print("kit ok")
