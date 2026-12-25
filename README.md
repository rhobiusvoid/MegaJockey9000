# Mega Jockey 9000 driver

A native Windows driver for the original Xbox **Steel Battalion controller**
(USB `0A7B:D000`). Plug it in and Windows has a real game controller called
"Steel Battalion Controller", with every button, lever, pedal, gear and dial
position, and panel lights that behave as they do in the game.

- **No tray program, vJoy or ViGEm.** One small Windows service switches modes.
- **Your own controls.** Any control can send a joystick button, a keyboard key, an
  Xbox controller button or nothing at all.
- **No test-signing mode.** The driver runs in user mode on top of components
  that ship with Windows. Nothing of ours is loaded into the kernel.
- **Nothing is written to the controller.** All settings stay on the PC, so it works
  on an original Xbox exactly as before.
- **Programs can drive the lights** with an ordinary HID output report.
- **Hold four buttons to switch to raw USB** for Steelbound, xemu passthrough and
  SBC v3.1, which need the controller to themselves, and again to switch back.

Status: 0.4, early. See [What has been tested](#what-has-been-tested).

## Install

Needs 64-bit Windows 10 version 1809 or later. In an administrator PowerShell,
from the unpacked release folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Windows only accepts driver packages signed by a certificate it trusts, and this
project does not have a Microsoft-issued signature. The installer therefore
creates a certificate **on your PC**, signs the package with it, adds it to the
machine's Trusted Root and Trusted Publisher stores, and deletes its private key
so that nothing else can ever be signed with it.

It also adds a Windows service, `MegaJockeySwitch`, which switches modes and
restarts the controller when its keyboard or Xbox controller comes or goes. While the
controller is in raw mode it looks for the button combo about twice a second, except
while Steelbound, xemu or SBC is running.

To remove the driver, the service and the certificate:

```powershell
powershell -ExecutionPolicy Bypass -File "$env:ProgramFiles\MegaJockey9000\uninstall.ps1"
```

## Controls

| Control | Axis | | Control | Button |
|---|---|---|---|---|
| Aiming lever | X, Y | | Physical buttons and toggles | 1-39 |
| Rotation lever | Z | | Gear lever R, N, 1-5 | 40-46 |
| Sight change stick | Rx, Ry | | Tuner dial 0-15 | 47-62 |
| Middle pedal (brake) | Rz | | | |
| Left pedal | Slider | | | |
| Right pedal (throttle) | Dial | | | |

The gear and tuner buttons are held for as long as the control is in that
position. Between two gears, no gear button is held. The layout matches
[mxpbxb/SteelBattalionDriver](https://github.com/mxpbxb/SteelBattalionDriver).
The full button list is in [docs/HID.md](docs/HID.md).

Windows' own test page (`joy.cpl`) shows only the first 32 buttons. Use
`mjctl monitor` to see all of them.

This is the default. Everything can be changed on the Controls page of Mega Jockey
Panel.

## Mega Jockey Panel

In the Start menu.

**Lights** shows the panel live, and changes appear on the controller as you make them.

- Choose what each button's light does, and how bright it is
- Let another control work a light too, such as the toggle switches lighting Comm 1-5
- Build your own start-up: wait for a button, pause, sweep, everything on, flash, or the
  light show from Line of Contact's title screen
- Set how fast lights rise, fade and pulse, and what happens when nobody plays
- Start from a preset, and share your lights as an `.mjlights` file

**Controls** sets what each control sends: click it in the picture, then choose.

- A lever or switch that stays in place can send a single tap instead of holding a key
- Levers and pedals can press keys, or act as sticks and triggers
- The *Xbox controller* preset turns it into an Xbox controller. Some games list that a
  second time as a plain gamepad; use the Xbox one
- *Joystick, gears and tuner off* stops those two from always holding a button
- Print the controls on one page, or save them as a picture

**Test** ticks off every button, switch, lever and pedal as it works. It also measures how
far your levers and pedals really go, sets their dead zones, and copies a problem report
to paste where you ask for help. The report has versions, settings and error numbers, and
does not name you.

**Save** stores everything on this PC, so the program does not need to run. Without
saving, lights last until the controller is unplugged, and controls do not change. To
move your setup to another PC, use **Save as**.

**Switching to Steelbound or xemu:** press the button at the top, or hold Eject, Cockpit
Hatch, Ignition and Start for 1.5 seconds. Their lights blink while you hold them. To
switch back, close Steelbound or xemu and do the same. You can choose other buttons on
the Controls page.

## mjctl

Installed in `C:\Program Files\MegaJockey9000`.

| Command | |
|---|---|
| `mjctl status` | What the controller is running on |
| `mjctl raw` / `mjctl native` | Switch mode |
| `mjctl restart` | Restart the controller, as if replugged (administrator) |
| `mjctl monitor` | Print controls as they move |
| `mjctl calibrate` | Measure and save each axis's travel and resting position |
| `mjctl lights defaults save` | Everything about the lights as in the game |
| `mjctl lights game save` | Full effects: the game's, or your own from Mega Jockey Panel |
| `mjctl lights simple save` | A button is lit only while held |
| `mjctl lights startup off save` | Skip the start-up sequence |
| `mjctl lights idle 3 save` | Keep the panel dimly lit |
| `mjctl lightshow` | Try every lamp |

**Lights.** Plug the controller in and Cockpit Hatch pulses. Press it, then
Ignition, watch the panel boot, and press Start. After that buttons flare and
fade, and systems such as Night Scope stay lit until switched off. Eject starts
over. None of this affects what games receive. [docs/LIGHTS.md](docs/LIGHTS.md)
has the details, including the warning lights a game or mod could add.

**The aiming lever stays where you leave it.** It has no spring, so a game that
treats it as a self-centring stick keeps turning until you move it back by hand.
In such games, look for an absolute or mouse-like aiming mode, or set a deadzone.

**Raw or native?** A USB device has one driver at a time. If Steelbound, xemu
passthrough or SBC v3.1 cannot open the controller, run `mjctl raw`. If you move
the controller to another USB port, Windows may start it in native mode again.

## What has been tested

On one controller, on Windows 10 22H2 with test signing off:

- 250 input reports per second, the most the controller sends
- Every button, toggle, gear, dial position and axis, by hand, and that each
  button and gear lights its own lamp
- The game light mode, judged by eye against the real thing
- Guided calibration of all 8 axes, kept across a reinstall
- DirectInput sees 8 axes and 62 buttons
- The Xbox controller through XInput, the keyboard with one key, and switching either
  on and off while a program is using it
- Saved settings, invalid reports, light timeouts, ten disable/enable cycles,
  switching to raw USB and back, reinstalling over an existing copy

Not tested: Windows 11, Secure Boot turned on (the design should not depend on
it), sleep and resume, the Xbox controller inside a game, and Steelbound or xemu
themselves in raw mode.

## Building

Install Visual Studio 2022 Build Tools with the C++ x64 compiler, then:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

It fetches the Windows SDK and WDK from NuGet, runs the unit tests, and leaves
an installable package in `package`.

| | |
|---|---|
| `src/core` | Protocol, calibration, lights and HID reports. Portable C, unit tested |
| `src/driver` | UMDF 2 HID minidriver and the three INF files |
| `src/panel` | Mega Jockey Panel. C#, built with the compiler that is part of Windows |
| `src/mjctl` | Control tool, and sample code for the HID interface |
| `docs` | [USB protocol](docs/PROTOCOL.md), [HID interface](docs/HID.md), [lights](docs/LIGHTS.md) |

## Related projects

- [Steelbound](https://steelbound.dev/): play Steel Battalion on PC
- [steel-battalion-bridge](https://github.com/chrissands/steel-battalion-bridge):
  Xbox controller and keyboard mapping, Windows and Linux
- [SteelBattalionMapper](https://github.com/Shopcreeper/SteelBattalionMapper):
  keyboard and mouse mapping
- [caosdoar/SteelBattalionDriver](https://github.com/caosdoar/SteelBattalionDriver)
  and [mxpbxb's fork](https://github.com/mxpbxb/SteelBattalionDriver): the earlier
  kernel-mode HID driver, and a vJoy/ViGEm feeder

An unofficial fan project, not affiliated with Capcom or Microsoft. MIT licence.
