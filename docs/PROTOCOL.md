# Steel Battalion controller USB protocol

Sources: **[M]** measured on a real controller for this project, **[W]** taken
from [xboxdevwiki](https://xboxdevwiki.net/XID).

## Device [M]

`0A7B:D000`, USB 1.1, bus powered, 500 mA. One interface of class 58h/42h (Xbox
XID, not HID) with two 32-byte interrupt endpoints at 4 ms: `82h` in, `01h` out.
No start-up command is needed. The controller sends 250 reports per second,
whether or not anything changed.

## Input report, 26 bytes

| Byte | Content |
|---|---|
| 0-1 | `00 1A` [M] |
| 2-6 | Buttons, bit 0 of byte 2 first. Numbering: [HID.md](HID.md) minus 1 [W], all 39 seen [M] |
| 6, bit 7 | Always 1, whatever is pressed; meaning unknown [M] |
| 7 | Always 0 [M] |
| 8, 10 | Aim X (left = 0), aim Y (top = 0). Unsigned |
| 12 | Rotation lever. Signed |
| 14, 16 | Sight change X, Y. Signed |
| 18, 20, 22 | Left, middle, right pedal. Unsigned, 0 = released [M] |
| 24 | Tuner dial, low 4 bits: 0 at 9 o'clock, clockwise [W]; all 16 seen [M] |
| 25 | Gear: R = -2, N = -1, 1 to 5, and 0 between two gears [W] [M] |

Axes are 16-bit little-endian, with 10 significant bits at the top [M].

The aiming lever has no spring and stays where it is put. The rotation lever and
thumbstick spring back, but only to within about 8% of the middle, and to a
slightly different place each time [M].

**Offsets differ from the wiki.** It lists the axes at bytes 9, 11, ... 23, which
makes the right pedal overlap the tuner dial. In captured data the fast-changing
low byte of every axis comes first, at the even offset, so they start at byte 8.

## Output report, 22 bytes

`00 16`, then one nibble per lamp, low nibble first; 0 is off, 15 brightest. Lamp
*n* is nibble *n* counted from the start of the report. [W], confirmed by eye [M]

| Lamp | |
|---|---|
| 4-33 | Eject to Comm 5, in button order (lamp = bit number + 1) |
| 34 | Not used |
| 35-41 | Gear R, N, 1, 2, 3, 4, 5 |

**Do not light more than about half the lamps at once,** however dim, and fade them. The controller does not limit
it, and it may be too much for its chips. See [LIGHTS.md](LIGHTS.md#never-too-many-lights-at-once).
