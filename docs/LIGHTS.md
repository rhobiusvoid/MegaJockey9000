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
waits for its screens to load; Start always succeeds first time; the flash is
capped at full brightness, where the game's value overflows for two frames; and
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

## Shows of our own

These are not from the game: a radar beam that turns over the panel, an alarm, a low
ammunition warning on the weapon buttons, and one that the user makes from up to 36 pictures.

Nor is this: the three rows from F1 to Line Color Change can show which way the aiming lever
points, from level 2 for the slightest tilt to 15 at the end of its travel, along a curve that
can be changed. Override, in the middle, comes on for three seconds when the lever is back
within the dead zone of these lights, which is apart from the one games feel. The other eight share the directions equally. A lamp that stays lit until pressed again keeps doing so meanwhile.

At level 1 the lamps flicker, on the hardware itself. From 2 up they are steady.
