# Mega Jockey 9000 driver

A native Windows driver for the original Xbox **Steel Battalion controller**
(USB `0A7B:D000`). Plug it in and Windows has a real game controller called
"Steel Battalion Controller", with every button, lever, pedal, gear and dial
position, and panel lights that behave as they do in the game.

- **No tray program, vJoy or ViGEm.** One small Windows service switches modes.
- **Your own controls.** Any control can send a joystick button, a key, an Xbox
  controller button, a mouse movement or a macro, and different ones for each game.
- **No test-signing mode.** The driver runs in user mode on top of components
  that ship with Windows. Nothing of ours is loaded into the kernel.
- **Nothing is written to the controller.** All settings stay on the PC, so it works
  on an original Xbox exactly as before.
- **Games and scripts can light the panel**, with a [kit](kit/README.md) and a working
  example for Elite Dangerous.
- **Hold four buttons to switch to raw USB** for Steelbound, xemu passthrough and
  SBC v3.1, which need the controller to themselves, and again to switch back.

Status: 0.8, early. See [What has been tested](#what-has-been-tested).

## Install

Needs 64-bit Windows 10 version 1809 or later. Open `MegaJockey9000-Setup-….exe` from the
releases page. The [guide](docs/GUIDE.md) shows each step, and answers common questions.
日本語の[ガイド](docs/GUIDE.ja.md)もあります。

![Mega Jockey Panel](docs/images/lights.png)

Windows only accepts driver packages signed by a certificate it trusts, and this
project does not have a Microsoft-issued signature. The installer therefore
creates a certificate **on your PC**, signs the package with it, adds it to the
machine's Trusted Root and Trusted Publisher stores, and deletes its private key
so that nothing else can ever be signed with it.

It also adds a Windows service, `MegaJockeySwitch`, which switches modes, creates the
Xbox controller while you use one, and restarts the controller when its joystick,
keyboard or mouse comes or goes. While the
controller is in raw mode it looks for the button combo about twice a second, or once while
Steelbound, xemu or SBC is open, and not at all while one of them starts or uses it.

To remove everything: Windows Settings, Apps, *Mega Jockey 9000 driver*.

Setup only runs the two scripts in [src/install](src/install). They can also be run by hand,
from an administrator PowerShell in the `package` folder that `build.ps1` makes. For many PCs,
`Setup.exe --quiet` installs without a window, and `--uninstall --quiet` removes.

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
- One tick each: the toggle switches light Comm 1-5, and the nine buttons from F1 to Line
  Color Change light up the way the aiming lever points, brighter the further it leans,
  with a dead zone of their own. Any other control can work a light too
- Build your own start-up: wait for a button, pause, sweep, everything on, flash, or the
  light show from Line of Contact's title screen, a radar sweep, an alarm or your own
- Set how fast lights rise, fade and pulse, and what happens when nobody plays
- Start from a preset, and share your lights as an `.mjlights` file

**Controls** sets what each control sends: click it in the picture, then choose. Unlike
lights, these wait: a bar at the top says so until you choose *Use them now*.

- A lever or switch that stays in place can send a single tap instead of holding a key
- Levers and pedals can press keys, or act as sticks and triggers
- **Mouse:** a lever can move the pointer three ways: faster the further you push, exactly
  as the lever moves, or each place of the lever as a place on the screen. A button or
  switch of your choice turns the mouse on, so nothing drifts by accident
- **Second set:** one button or switch gives every other control a second meaning
- **Macros:** up to 16, of keys, buttons and pauses
- **Gear lever and tuner** can send something for each place or for each move, such as
  Page Up for one gear up
- **Dead zone and response** of each lever and pedal, felt as you change them
- The *Xbox controller* preset turns it into an Xbox controller
- *Joystick with mouse* moves the pointer with the aiming lever while VT Location is on
- *Joystick, gears and tuner off* stops those two from always holding a button
- Print the controls on one page, or save them as a picture

**Light show** is where you make your own, picture by picture, while the controller shows it.

**Games:** start your game and pick it from the list. That is all: whenever it runs, the
controller is an Xbox controller, and afterwards your usual controls come back. Next to the
list you can choose another preset for it, make controls of its own, or give it its own
lights. Mega Jockey Panel has to run for this: minimize it and it waits next to the clock.
Closing its window quits it. It never throws away changes you have not saved.

**Test** ticks off every button, switch, lever and pedal as it works. It also measures how
far your levers and pedals really go, sets their dead zones, and copies a problem report
to paste where you ask for help. The report has versions, settings and error numbers, and
does not name you.

**Settings** has the language (English or Japanese), text size, green or blue buttons, a backup
of everything in one file, and a notice about new versions, which asks GitHub at most once a
day and only if you want it.

**Save** stores everything on this PC, so the program does not need to run. Without
saving, lights last until the controller is unplugged, and controls do not change. Your
settings follow the controller to any USB port. For another PC, back them up on the Settings page.

**Switching to Steelbound or xemu:** press the button at the top, or hold Eject, Cockpit
Hatch, Ignition and Start for 1.5 seconds. Their lights blink while you hold them. To
switch back, leave the game (its launcher can stay open) and do the same. You can choose other buttons on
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
| `mjctl light "Comm 1,Comm 2" 15 blink 5s` | Light some lamps on top of the rest. `mjctl light names` lists them |
| `mjctl play alarm 2` | Play a light show for some seconds |
| `mjctl pad builtin` / `separate` | How games get the Xbox controller, see below (administrator) |

**Lights.** Plug the controller in and Cockpit Hatch pulses. Press it, then
Ignition, watch the panel boot, and press Start. After that buttons flare and
fade, and systems such as Night Scope stay lit until switched off. Eject starts
over. None of this affects what games receive. [docs/LIGHTS.md](docs/LIGHTS.md)
has the details, including the warning lights a game or mod could add.

**Never more than half the panel at once.** The controller is over 20 years old, and nobody has spares for its main
chip. So since 0.8.3 the driver lights at most 18 of the 37 lights at any moment, fades every one in and out,
and gives buttons you hold a place first. Only what the games do themselves goes further: Line of Contact's light
shows have up to 21, and Steel Battalion's start-up flashes the whole panel, never for longer than in the
game. This cannot be switched off. Older versions have no such limit, so please update. In raw mode the other program
decides, and on an Xbox the game does.

**The aiming lever stays where you leave it.** It has no spring, so a game that
treats it as a self-centring stick keeps turning until you move it back by hand.
In such games, look for an absolute or mouse-like aiming mode, or raise its dead zone on the
Controls page. It starts out small, and what feels right differs from person to person.

**The Xbox controller** is a device of its own, which the service creates while a control
sends gamepad input. Games then see it once. If Windows ever goes down within 20 seconds of
creating it, the next start goes back to the older way, where some programs list the
controller twice. `mjctl pad separate` turns the new way on again.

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
- The Xbox controller through XInput and in a browser, seen once by both; through preset
  and mode changes, replugging, the service being stopped or killed, and a simulated crash
- By hand: the second set, the mouse, macros, gear moves, the light show editor, and a real
  game that brings its own controls and gives the usual ones back
- The third way to move the mouse, and the lights that show where the aiming lever points,
  with lever travel simulated through the calibration
- Lights from Python, C and the command line, and the Elite Dangerous example with a
  made-up game status
- Steelbound 0.10.1: found the controller without Zadig, two missions played, and switching back
  with its launcher still open
- Moving the controller to a USB port it was never on: it works at once, with all its settings
- A PC that knows nothing of the controller: no Zadig, no older driver, no settings. Ready in seconds,
  whether plugged in before or after installing, in both modes
- The limits on the lights, from what the driver sent to a real controller: a start-up played five times
  within 45 seconds flashes the whole panel the first time only, and Line of Contact's title screen stays at 21.
  By eye: the radar sweep, and every light in turn from the Test page
- Setup: installing, updating over a running panel, and removing it from Windows' list of apps
- Random and damaged reports by the hundred thousand, with memory guarded against overruns
- Saved settings, invalid reports, light timeouts, ten disable/enable cycles,
  switching to raw USB and back, reinstalling over an existing copy

Not tested: how much current the lights draw, the Japanese texts by somebody who speaks it, Windows 11,
Secure Boot turned on (the design should not depend on it), sleep and resume, more than one game, the Elite Dangerous
example with the game itself, and xemu itself in raw mode.

## Building

Install Visual Studio 2022 Build Tools with the C++ x64 compiler, then:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

It fetches the Windows SDK and WDK from NuGet, runs the tests, and leaves the setup file in
`release`.

| | |
|---|---|
| `src/core` | Protocol, calibration, lights and HID reports. Portable C, unit tested |
| `src/driver` | The two UMDF 2 HID minidrivers, controller and Xbox controller, and their INF files |
| `src/panel` | Mega Jockey Panel. C#, built with the compiler that is part of Windows |
| `src/mjctl` | Control tool, and sample code for the HID interface |
| `kit` | [Lights from your game or script](kit/README.md) |
| `src/setup` | The setup program |
| `docs` | [Guide](docs/GUIDE.md), [USB protocol](docs/PROTOCOL.md), [HID interface](docs/HID.md), [lights](docs/LIGHTS.md), [working on this project](docs/DEVELOPING.md) |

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
