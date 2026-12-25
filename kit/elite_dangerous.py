"""Elite Dangerous on the Mega Jockey 9000's lights.

Elite writes what your ship is doing to a file, for programs like this one. This
script reads it and lights the panel to match. Start it, then play:

    python elite_dangerous.py

Change LIGHTS to taste. The flags are Elite's own; its Player Journal manual lists
them all. Nothing here touches the game: it only reads that file.
"""
import json
import os
import sys
import time
from pathlib import Path

from megajockey import BLINK, PULSE, STEADY, NotFound, Panel

STATUS = Path(os.environ.get("USERPROFILE", ".")) / "Saved Games" / "Frontier Developments" / "Elite Dangerous" / "Status.json"

# Bit in Elite's Flags: the lamps, how bright, and how
LIGHTS = {
    2: (["Open/Close"], 15, STEADY),                                      # landing gear down
    6: (["Main Weapon Control", "Sub Weapon Control"], 15, STEADY),       # hardpoints out
    8: (["Night Scope"], 15, STEADY),                                     # lights on
    9: (["Manipulator"], 15, STEADY),                                     # cargo scoop out
    10: (["Override"], 15, STEADY),                                       # silent running
    11: (["Tank Detach"], 15, PULSE),                                     # scooping fuel
    16: (["Forecast Shooting System"], 15, BLINK),                        # mass locked
    17: (["Ignition"], 15, PULSE),                                        # frame shift drive charging
    18: (["Ignition"], 8, STEADY),                                        # ... cooling down
    19: (["Magazine Change"], 15, BLINK),                                 # low fuel
    20: (["Washing", "Extinguisher"], 15, BLINK),                         # overheating
    23: (["Chaff"], 15, BLINK),                                           # being interdicted
}
DANGER = 1 << 22      # in danger
SHIELDS = 1 << 3      # shields up
IN_SHIP = 1 << 24     # in the main ship

HOLD = 2.0            # lights go back to normal this long after the script stops


def wanted(flags):
    """What the panel should show for these flags."""
    return [LIGHTS[bit] for bit in sorted(LIGHTS) if flags >> bit & 1]


def events(before, now):
    """Shows to play once, because something has just happened."""
    if not now & IN_SHIP or not before & IN_SHIP:
        return []
    if before & SHIELDS and not now & SHIELDS:
        return [("alarm", 3)]
    return [("flicker", 0.6)] if now & DANGER and not before & DANGER else []


def read(path):
    try:
        return int(json.loads(path.read_text(encoding="utf-8")).get("Flags", 0))
    except (OSError, ValueError):
        return None  # not there yet, or caught while Elite was writing it


def main(path=STATUS):
    print(f"Watching {path}\nStop with Ctrl+C.")
    panel, before = None, 0
    while True:
        try:
            panel = panel or Panel()
            flags = read(path)
            if flags is not None:
                for show, seconds in events(before, flags):
                    panel.play(show, seconds)
                before = flags
                off = {lamp for bit, (lamps, *_) in LIGHTS.items() for lamp in lamps}
                for lamps, level, effect in wanted(flags):
                    panel.light(lamps, level, effect, HOLD)
                    off -= set(lamps)
                if off and flags:
                    panel.release(sorted(off))
        except NotFound:
            panel = None
            time.sleep(2)
        time.sleep(0.25)


if __name__ == "__main__":
    try:
        main(Path(sys.argv[1]) if len(sys.argv) > 1 else STATUS)
    except KeyboardInterrupt:
        pass
