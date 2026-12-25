# Working on this project

What you need to know before changing something, and what is not obvious from the code.
The formats are in [HID.md](HID.md), [PROTOCOL.md](PROTOCOL.md) and [LIGHTS.md](LIGHTS.md).

## How it fits together

```
controller --USB-- WinUSB --- mj9000.dll (user-mode HID driver) --- Windows, games
                                 |                    |
                    Mega Jockey Panel, mjctl      shared memory
                    (HID feature reports)             |
                                                  mjpad.dll (Xbox controller, a device of its own)
                                 MegaJockeySwitch service (mjctl.exe): modes, restarts, mjpad's device
```

- `src/core` has all the logic, without anything of Windows, so that it can be tested alone.
- **Native mode** uses `mj9000.inf`; **raw mode** uses `mj9000raw.inf`, which only binds the
  WinUSB driver that is part of Windows. Both come with Setup. Zadig is not needed.
- Settings are in `HKLM\SOFTWARE\MegaJockey9000\Controller`, shared by all USB ports. A copy is
  in the port's own key, for when the shared one is lost. The panel's own settings are in
  `%APPDATA%\Mega Jockey Panel\settings.json`.
- Setup only unpacks and runs `install.ps1` and `uninstall.ps1`.

## Rules

1. **No kernel code, and no filter drivers.** Attaching Windows' `xinputhid` to the controller's USB
   device, to make games see an Xbox controller, crashed Windows (0x10D, WDF_VIOLATION). The
   separate device in `src/mjctl/vpad.c` does the same job without that.
2. **Never write anything to the controller except lamp levels.** It has to go on working on an
   original Xbox.
3. **Nothing from the games** goes in here: no code, pictures, sounds or data. What the driver knows
   about them is behaviour, described in LIGHTS.md.
4. **Stay out of the way of Steelbound, xemu and SBC** in raw mode. Only one program can have the
   controller open. See `raw_may_look` in `mjctl.c`; `tests\live.ps1 share` measures it.
5. **Reports only grow at the end.** Older programs and saved settings are shorter; zeros stand for
   the usual value.
6. **Never create the shared settings key anew with `New-Item -Force`** if it exists: that empties it.
7. **Every lamp report goes through `sbc_out_guard` last**, right before it is sent, once per USB report. The limit
   does not become a setting. Too many lamps at once may be too much for the controller's chips, however dim they are, see
   [LIGHTS.md](LIGHTS.md#never-too-many-lights-at-once).

## Things that look like bugs

- The **aiming lever has no spring**. It stays where it is, so there is no rest position to measure.
  The rotation lever, sight stick and pedals do spring back.
- Lamps **flicker at brightness 1**. The controller does that.
- **Only 18 lamps are lit** although more should be, a lamp waits a moment for its turn, or a start-up
  played again right away flashes only half the panel. That is rule 7.
- The **first Xbox controller after an installation** comes, goes, and comes back after about 8
  seconds. That is Windows setting it up. Later it takes about 2.
- If the PC or the service goes down within 20 seconds of creating the Xbox controller, the next start
  uses one built into the main driver instead, which some programs list twice.
  `mjctl pad separate` goes back.
- The buttons for switching modes do nothing while a game or a test window has the controller open.
- The driver's version shows as `0.8` although the package is `0.8.3`: only `SBC_DRIVER_VERSION_*` in
  `sbc.h` is in the driver.

## How the panel should be

- "Another person isn't going to understand this" is the measure. If something takes several steps or
  another page, make it simpler.
- The picture of the controller stays in one colour, like the test screen in the game. There are two
  versions of the controller, with green and with blue buttons.
- Every text needs a line in `src/panel/ja.txt`, or the tests fail. Names printed on the controller stay
  English. `python tests/japanese_form.py check.html` makes a page for somebody who can correct them.
- `docs/GUIDE.ja.md` is the Japanese guide: change it along with `docs/GUIDE.md`. It names buttons as `ja.txt` does.
- Every control needs a name for screen readers. The tests check that too.
- Dead zones are each player's own business: never change saved ones.

## Building and testing

`build.ps1` builds everything into `package`, runs the tests that need no controller, and makes the
setup file in `release`. It cannot replace `package` while a panel from there is running.

| | |
|---|---|
| `tests/test_sbc.c` | The core. In every build |
| `tests/fuzz_sbc.c` | Random reports thrown at the core. In every build |
| `tests/PanelTests.cs` | Every page of the panel, without a window. In every build |
| `tests/live.ps1` | The installed driver on a real controller, about three minutes. Before every release |
| `tests/test_kit.py` | The kit |
| `tests/pictures.ps1` | Draws the pictures in the guide again |

By hand, before a release: open the panel from the Start menu, hold the four buttons to raw mode and
back, once also with Steelbound's launcher open, and move the controller to another USB port.

## For the next version

Small things found after 0.8.1 came out:

- The welcome only counts as done when the button on its last page is pressed, or *Skip the welcome*.
  Somebody who gets that far, picks another preset and closes the panel sees it again next time.
  Reaching the last page should be enough (`Guide.cs`, `EndGuide`).
- In Japanese, *Guide and questions* on the Settings page still opens the English guide. It should open
  `docs/GUIDE.ja.md`, and its line in `ja.txt` should no longer say that it is in English.

## A release

1. Raise `$Version` in `build.ps1`. The panel only replaces an older one that is still running if this
   went up. If the driver changed, raise `SBC_DRIVER_VERSION_*` in `src/core/sbc.h` too.
2. `build.ps1`, install the setup file over the last version, `tests\live.ps1`.
3. Commit and push. Make a release on GitHub with the tag `v` and the version, such as `v0.8.3`, and
   attach the setup file. **Do not mark it as a pre-release**: the panel's notice about new versions
   asks for the latest release, and GitHub leaves pre-releases out of that.

## Reading a problem report

It comes from the panel's Test page, *Copy report*.

| In the report | Likely |
|---|---|
| *Switch service: not installed* or *stopped* | Setup did not finish, or something blocks it. Install again |
| *Controller: in Steelbound / xemu mode* | Raw mode. Switch back with the four buttons or the button at the top of the panel |
| Far fewer than 250 reports a second | A hub or a bad adapter. Try a port of the PC itself |
| *Xbox controller: built into the controller's driver* | The separate one gave up after a crash, see above |
| Windows 11 or Secure Boot on | Neither had been tried when 0.8 came out. Any result is worth noting in the README |

## For programs that use raw mode

If you find `0A7B:D000` but cannot open it with WinUSB, this driver may simply be in native mode: the
device's service is then `mshidumdf`. Please do not send people to Zadig, which would replace the driver,
but tell them to hold Eject, Cockpit Hatch, Ignition and Start for 1.5 seconds.
