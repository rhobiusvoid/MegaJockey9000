# Panel lights

How Steel Battalion drives the panel, and what the driver's `game` light mode
does with it. Worked out by studying the original program (title 43430002); the
driver is a new implementation and contains no code or data from the game. Line
of Contact (43430009) uses the same lamp logic.

## The lamp engine

Each lamp has a level from 0 to 15, updated once per game frame, 30 times a second.

| Lamp state | Per frame |
|---|---|
| Its button is held | +4. This beats every other state |
| Fade (normal) | -1, so a full lamp glows for half a second after release |
| Ramp up / ramp down at speed *n* | +*n* / -*n*, then stays |
| Pulse at speed *n* | +*n* up to 15, then -*n* down to 0, and so on |
| Current gear / other gears | about +8 / -5 |

A pulse at speed 1, 2 or 3 repeats roughly every 1, 0.5 or 0.33 seconds.

## What the driver reproduces

Everything that follows from the controls alone. This is the default; every part of
it can be changed in Mega Jockey Panel, or with [feature report 6](HID.md).

**Start-up**, when the controller is plugged in or the PC starts or wakes:

1. Cockpit Hatch pulses (speed 2) until pressed.
2. Ignition pulses (speed 2) until pressed.
3. A sweep crosses the panel: every 4 frames the next buttons come on for 6
   frames, from Comm 1 to Eject. At frame 100 the whole panel lights; at 110 it fades.
4. Start pulses (speed 2) until pressed.
5. The engine catches: the whole panel flashes and dies down by a fifth per frame.

**Running**: buttons flare and fade. Forecast Shooting System, Manipulator,
Override and Night Scope stay lit until pressed again. Eject begins the start-up
again. Controls always reach games normally, whatever the lights are doing.

Differences from the game: the pauses between steps are fixed, where the game
waits for its screens to load; Start always succeeds first time; the flashes are
much dimmer, [on purpose](#never-too-much-light-at-once); and
the Manipulator is a plain toggle.

## What needs a game's help

These depend on the state of the machine, so only the game can know them. A game
or mod can send them with [output report 17 or 18](HID.md), most easily through
[the kit](../kit/README.md). Conditions are as read from
the program, so treat the wording as approximate.

| Lamp | Pulses when | Speed |
|---|---|---|
| Eject | The VT is destroyed | 3 |
| Chaff | Under missile threat | 3 |
| Extinguisher | On fire | 3 |
| Magazine Change | Magazine empty, spares left | 2 |
| Main / Sub Weapon Control | That weapon is out of ammunition | 1 |
| Washing | The screen is dirty | 1 |
| Tank Detach | Sub tank empty but still attached | 1 |
| Comm 1-5 | A transmission is waiting on that channel | 2 |

Heavy shocks also flash the whole panel, in proportion to their strength.

## Line of Contact's title screen

While nobody plays, Line of Contact runs a wave over all 38 lamps, the gears included.
In every frame, lamp *k* gets the level `15.99 × sin(0.2 × frame + 0.6 × k)`, cut off at 0,
about one wave a second. Another screen uses 3.7 instead of 0.6, which looks like flicker.
The driver has both, as a start-up step and as an idle effect; the preset *With title
screen* uses the first as the game does.

## Never too much light at once

An owner who works on these controllers warned us: every lamp draws its current through the
controller's own chips, and too many bright ones at once can burn them out. That goes for an Xbox as
much as for a PC. The main chip is a Panasonic MN102H797BB with a program nobody has a copy of, so
it cannot be replaced.

So since 0.8.2 all lamp levels together may add up to **138**. That is a quarter of the 37 lamps at
full brightness, the share that owner suggested. Up to nine full lamps are untouched. Above that, all
are dimmed by the same share, but none below 2, where they would flicker. The whole panel at once
comes out at level 3.

`sbc_out_limit` does this as the last step before the controller, so it holds for the effects, for the
user's own shows, for programs and games, and for the mode switch combo. It is not a setting.

| | Before, at most | Now |
|---|---|---|
| Start-up, both flashes | 100 % | 23 % |
| Alarm, breathe | 100 % | 20 % |
| Radar | 39 % | 24 % |
| Line of Contact's two shows | 34-36 % | 24 % |

What is known, and what is not:

- A slow-motion video of bare boards shows Line of Contact's flicker: each lamp follows half a sine
  wave, at its own time. The cycling comes from the game. The controller does not
  limit anything by itself, and a lamp at 15 looks steady.
- The game's own shows reach about a third of full power, with up to 21 lamps lit, so a quarter is on the
  careful side. The game also lights the whole panel in its start-up, for a moment.
- The limit is on the average current. Lamps are dimmed by switching them on and off
  quickly, so many dim lamps may still be on in the same instant. Whether that matters is not known.
- Not known either: the current of one lamp, and which lamps share a chip. Nine full lamps on one chip
  would pass this limit. Somebody with a board and a meter could settle both.
- In raw mode the other program drives the lamps, and nothing here can limit it.

## Shows of our own

These are not from the game: a radar beam that turns over the panel, an alarm, a low
ammunition warning on the weapon buttons, and one that the user makes from up to 36 pictures.

Nor is this: the three rows from F1 to Line Color Change can show which way the aiming lever
points, from level 2 for the slightest tilt to 15 at the end of its travel, along a curve that
can be changed. Override, in the middle, comes on for three seconds when the lever is back
within the dead zone of these lights, which is apart from the one games feel. The other eight share the directions equally. A lamp that stays lit until pressed again keeps doing so meanwhile.

At level 1 the lamps flicker, on the hardware itself. From 2 up they are steady.
