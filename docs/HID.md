# HID interface

The driver always exposes a control interface (usage `FF00:01`), and, depending on the
[controls](#controls-feature-report-8-159-bytes), a joystick (`01:04`), a keyboard (`01:06`) and a gamepad
(`01:05`). Windows lists each as a device of its own.
Opening one never blocks the other, and no administrator rights are needed.
`src/core/sbc.h` has these layouts as C constants, and `src/mjctl/mjctl.c` is a
working client. All 16-bit values are little-endian.

## Joystick: input report 1 (25 bytes)

| Byte | |
|---|---|
| 0 | `01` |
| 1-16 | X, Y, Z, Rx, Ry, Rz, Slider, Dial: 0-65535 each, after calibration |
| 17-24 | Buttons 1-62, then two padding bits |

Buttons: 1 Main Weapon, 2 Fire, 3 Lock On, 4 Eject, 5 Cockpit Hatch, 6 Ignition,
7 Start, 8 Open/Close, 9 Map Zoom, 10 Mode Select, 11 Sub Monitor Mode, 12 Zoom In,
13 Zoom Out, 14 Forecast Shooting System, 15 Manipulator, 16 Line Color Change,
17 Washing, 18 Extinguisher, 19 Chaff, 20 Tank Detach, 21 Override, 22 Night Scope,
23 F1, 24 F2, 25 F3, 26 Main Weapon Control, 27 Sub Weapon Control, 28 Magazine
Change, 29-33 Comm 1-5, 34 Sight Change, 35 Filter Control, 36 Oxygen Supply,
37 Fuel Flow Rate, 38 Buffer Material, 39 VT Location Measurement, 40-46 gear
R, N, 1-5, 47-62 tuner 0-15.

## Lights: output report 2 (22 bytes)

| Byte | |
|---|---|
| 0 | `02` |
| 1 | Hold: 0 gives the lights back to the driver, 1-254 keeps them for that many tenths of a second, 255 keeps them until released |
| 2-21 | Lamp nibbles, exactly as bytes 2-21 of the [USB output report](PROTOCOL.md) |

Prefer a hold of a second or so, refreshed while your program runs: if it
crashes, the panel then goes back to normal by itself.

## Keyboard: input report 7 (16 bytes)

`07`, a byte with modifiers E0-E7, then one bit per key usage 04-73.

## Gamepad: input report 9 (16 bytes)

`09`, X, Y, Rx, Ry (centre 8000h), Z and Rz (0-1023), hat (1-8, 0 = centred), then 11 button
bits: A, B, X, Y, LB, RB, Back, Start, left and right stick, Guide. Windows' own
`xinputhid.sys` turns this into an XInput controller. That filter insists on a vibration
report (output report 10, 9 bytes), which the driver accepts and ignores.

## Settings: feature report 3 (13 bytes)

`03`, flags, mode (0 off, 1 simple, 2 [game](LIGHTS.md)), pressed, idle and gear
brightness (0-15), start-up sequence (0 or 1), 1 to turn the mode switch combo off, and
the combo's buttons as 5 bytes, bit 0 = button 1. It takes two or more of buttons 1-34; all
zero means Eject, Cockpit Hatch, Ignition and Start. Changing the mode
or the start-up setting restarts the lights. Flag bit 0 also saves them across replugging and restarts.

## Calibration: feature report 4 (66 bytes)

`04`, flags as above, then minimum, centre, maximum and deadzone for each of aim X,
aim Y, rotation, sight X, sight Y, left, middle and right pedal. Rotation and
sight are offset by 8000h so that they are unsigned. Centre equal to minimum
marks a one-sided axis. Reports with impossible values are rejected whole.

## Status: feature report 5 (58 bytes, read only)

`05`, driver version major, minor, 1 if a program holds the lights, start-up
step being played (255 = finished), 32-bit USB report counter, the last 26-byte USB
report untouched, the 20 bytes of lamp nibbles now showing, how often the combo has been
held, the devices Windows knows (1 joystick, 2 gamepad, 4 keyboard, added up), and 1 if the
controls need others: the USB device then has to restart, which the service does.

## Light profile: feature report 6 (255 bytes)

What mode 2 does. Speeds are sixteenths of a brightness level per frame, at 30
frames a second.

| Byte | |
|---|---|
| 0 | `06` |
| 1 | Flags: bit 0 saves, bit 1 plays the start-up again, bit 2 shows the idle effect until something is touched, bit 3 skips the start-up |
| 2-4 | Speed lights rise, fade and pulse at: 1-240 |
| 5 | Button that replays the start-up, counted from 1 in USB order (Eject = 4); 0 = none |
| 6-7 | Minutes until idle (0 = never); idle effect: 0 nothing, 1 dark, 2 title screen, 3 breathe, 4 flicker |
| 8 | Number of start-up steps, 0-12 |
| 9-44 | 12 steps of type, argument, time |
| 45-254 | 7 bytes per button from Eject to Comm 5: behaviour; brightness lit (0-15); brightness unlit (0-15, 16 = as in report 3); own speeds to rise, fade and pulse (0 = bytes 2-4); another control that works it too (0 = none, 1-62) |

| Step | Argument | Time |
|---|---|---|
| 0 wait for a button | Button, USB order from 0 (3-32) | Seconds before going on anyway, 0 = never |
| 1 pause | | Tenths of a second |
| 2 sweep | 0 as in the game, 1 backwards, 2 scattered | Frames per move, 1-30 |
| 3 everything on | | Tenths of a second |
| 4 light show | 0 title screen, 1 flicker | Tenths of a second, 0 = until any button |
| 5 flash | | Loses 1/time of its strength per frame, 2-60 |

Behaviours: 0 lights while held, 1 stays lit until pressed again, 2 always lit,
3 pulses, 4 never lit, 5 blinks, 6 pulses until pressed again, 7 goes dark while held,
8 pulses while held. A profile with any impossible value is rejected whole.

## Controls: feature report 8 (159 bytes)

What each control sends. Always saved.

| Byte | |
|---|---|
| 0-1 | `08`, 0 |
| 2 | 1 hides the joystick |
| 3-126 | Two bytes for each of the 62 on/off controls, in joystick button order: kind plus 16 × when, then code |
| 127-158 | Four bytes for each axis, in the order of report 4: kind, a, b, level |

| Kind | Code of a control | a, b of an axis |
|---|---|---|
| 0 joystick | Button 1-62 | |
| 1 nothing | | |
| 2 keyboard | Key usage 04-73 or E0-E7 | Keys for the low and the high end (0 = none), pressed from *level* percent of the way |
| 3 gamepad | 0-10 as in report 9, 11-14 D-pad up, down, left, right, 15-16 left and right trigger | a: 0-3 left X, left Y, right X, right Y, 4-5 triggers; b: 1 reverses it |

When: 0 for as long as the control is on, 1 one tap when it goes on, 2 one tap when it
goes on or off.

Windows wants every feature transfer to use a 255-byte buffer, the longest report.
