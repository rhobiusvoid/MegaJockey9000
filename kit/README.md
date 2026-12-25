# Lights from your game or script

Light up the Mega Jockey 9000's panel from anything that can open a file: a mod, a
telemetry script, a batch file. Needs driver 0.5 or later.

What you light goes **on top of** what the panel does by itself, and only for as long as
you say. The rest carries on, so there is nothing to clean up, and a crash cannot leave
the panel stuck.

| | |
|---|---|
| [megajockey.py](megajockey.py) | Python 3, nothing to install. Run it to see it work |
| [megajockey.h](megajockey.h) | C and C++, a single header. [example.c](example.c) uses it |
| `mjctl light`, `mjctl play` | Command line, for batch files and the like |
| [elite_dangerous.py](elite_dangerous.py) | A complete example: Elite Dangerous shows landing gear, weapons, heat and more |

```python
from megajockey import Panel, BLINK

with Panel() as panel:
    panel.light(["Main Weapon Control"], level=15, effect=BLINK, seconds=3)
    panel.play("alarm", seconds=2)
```

```
mjctl light "Comm 1,Comm 2" 15 blink 5s
mjctl play alarm 2
```

**Lights** can be steady, blink or pulse at any brightness from 2 to 15 (1 flickers).
**Shows** are `title`, `flicker`, `radar`, `alarm`, `ammo` (three lamps only) and `own`,
which the user makes in Mega Jockey Panel.

The driver lights at most 18 lamps at any moment, to protect the controller, and fades each one in and out.
Lamps you ask for by name get a place before the panel's own. A show gets its 18 brightest; `title` and `flicker` get 21 while you hold no lamp yourself.
[Why](../docs/LIGHTS.md#never-too-many-lights-at-once).

For a state that lasts, such as landing gear, send it again every second with a hold of
two. Then it ends by itself when your program does.

Other languages: open the HID device `VID_0A7B&PID_D000` whose usage page is FF00 and
write a 22-byte output report, filled up with zeros.

| Byte | Light some lamps | Play a show |
|---|---|---|
| 0 | 17 | 18 |
| 1 | Tenths of a second; 0 = give back, 255 = until told | the same |
| 2 | Brightness 0-15, plus 16 to blink or 32 to pulse | 0 title, 1 flicker, 2 radar, 3 alarm, 4 ammo, 5 own |
| 3-7 | One bit per lamp: Eject is bit 0, in the order of `LAMPS` in megajockey.py | |

The driver does this in both light modes, and when lights are off. The mode switch combo
still blinks over it.
