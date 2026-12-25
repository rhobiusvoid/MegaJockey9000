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
waits for its screens to load; Start always succeeds first time; the flashes cannot be
made longer or repeated at will, [on purpose](#never-too-many-lights-at-once); and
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

## Never too many lights at once

An owner who works on these controllers warned us: too many lamps at once can draw too much current from the
main chip, and possibly from the chips that switch the lamps. The lamps themselves are not the worry. That
goes for an Xbox as much as for a PC. The main chip is a Panasonic MN102H797BB with a program nobody has a
copy of, so it cannot be replaced. Their advice: half of the lamps at full brightness, all at once,
should be fine, and fade them in and out as the games do.

So since 0.8.3, in every report the driver sends:

- **At most 18 of the 37 lamps are lit,** however dim, and counting those still fading out. A new one has to
  wait for a place.
- **At most 6 of those are on one chip,** see below.
- **No lamp jumps.** From dark to full, and back, takes 120 ms or longer: as fast as a pressed button lights up in
  the game. Only when the driver stops does everything go dark at once.

Two things that the games themselves do go further, exactly as far as there:

- **Line of Contact's two shows** may have 21 lamps lit, still 6 on a chip, while they run by themselves. As soon
  as a program holds a lamp of its own on top, it is 18 again.
- **Steel Battalion's two start-up flashes** light the whole panel, and come on within a frame. The first has more
  than 21 lamps lit for 0.8 seconds, the second for 0.4. The driver allows 0.8 seconds in one go and 1.2 in all. After
  that a flash lights 18 lamps, until 30 seconds have passed without one. A start-up that asks for longer
  flashes gets these. For that moment there are 8 lamps on some chips, as in the game.

The same owner is fine with the games' own sequences. That the games do it is a reason to think it is safe, not
proof: nobody has measured it, and the controllers were new then.

If more lamps are wanted, buttons that are held and lamps a game asks for by name go first, then the
brightest, then those already lit.

Counting lamps is what matters, not adding up their brightness. The board dims a lamp by switching it on and
off quickly (PWM), always at full current, and it switches all of them on at the same moment. So dim lamps
draw as much together as bright ones, only for a shorter time.

`sbc_out_guard` does this as the last step before the controller, so it holds for the effects, for the
user's own shows, for programs and games, and for the mode switch combo. It is not a setting. Mega Jockey Panel
says so when somebody asks for more, and does not let a picture of a light show have too many.

| Lamps lit at once, at most | Wanted | Sent |
|---|---|---|
| Start-up, both flashes | 37 | 37, for 1.2 seconds in all |
| Line of Contact's two shows | 21 | 21 |
| Radar | 16 | 16 |
| Alarm, breathe | 37 | 18 |
| Your own show, or lights that stay on | up to 37 | 18 |

### Which lamps share a chip

All lamps, those on the side blocks too, are switched by six 74HC595 chips on the main board, up to eight on
each. The side blocks have no chips of their own.

| Chip | Lamps |
|---|---|
| IC7 | Ignition, Start, Open/Close, Map Zoom, Mode Select, Sub Monitor, Zoom In, Zoom Out |
| IC8 | Eject, Cockpit Hatch |
| IC11 | The gears |
| IC15 | Main and Sub Weapon Control, Magazine Change, Comm 1-5 |
| IC16 | Extinguisher, Chaff, Tank Detach, Override, Night Scope, F1, F2, F3 |
| IC17 | F.S.S., Manipulator, Line Color Change, Washing |

This comes from an owner's notes on the board, which are not complete and not all verified. They have
37 lamps, as we do. Gear 5 is not listed under any chip there; IC11 has the other gears and a free output.

### What is known, and what is not

- Neither game limits anything. Each lamp is worked out for itself, and the levels go to the controller as they
  are. Nor does Microsoft's library in between, or the controller.
- The sweep in Steel Battalion's start-up lights 9 lamps at most. The flashes light the whole panel, but briefly.
  Line of Contact's shows have about 18 lit all the time, 21 at most and 6 on one chip, but only as bright
  together as 12 full ones, 14 at most. No lamp stays on for longer than about half a second.
- Nobody has measured what the main chip can take. Half the panel is the advice of somebody who knows the board.
- The games fade the lamps themselves: they work out every level and send it, 30 times a second. So the controller
  does not seem to do it for them.
- The whole board runs at 3.3 V, says the same owner. Nobody knows which LEDs these are, and old ones may draw more
  than new ones. But each has a 330 ohm resistor, and that alone keeps any LED below 11 mA. An old red one
  should take about 5. That is worked out, not measured.
- A 74HC595 may carry 70 mA. Six lamps stay below 67 whatever the LED; eight might not.
- 18 lamps stay below 200 mA whatever the LED, and should be nearer 95. All 37 could be up to 410, and should be
  nearer 190.
- That they are switched on together comes from a video of bare boards at 240 frames a second. Nine lamps
  could be compared: at full brightness they are steady, below that they all flicker to the same beat, once the
  camera reading its picture line by line is allowed for.
- Whose current is it? The notes on the board trace the lamps to the 74HC595s: all eight pins they name are
  outputs of that chip, and there are 48 such outputs for 37 lamps. Then the main chip only tells those chips what
  to do. But the same owner has also said that it seems to drive the lamps directly. A continuity test, with
  the controller unplugged, from a lamp's resistor to pin 7 of IC7 (Ignition, R14) would settle it.
- Not known: what the main chip can take. We found no data sheet for it.
- In raw mode the other program drives the lamps, and nothing here can limit it.

## Shows of our own

These are not from the game: a radar beam that turns over the panel, an alarm, a low
ammunition warning on the weapon buttons, and one that the user makes from up to 36 pictures.

Nor is this: the three rows from F1 to Line Color Change can show which way the aiming lever
points, from level 2 for the slightest tilt to 15 at the end of its travel, along a curve that
can be changed. Override, in the middle, comes on for three seconds when the lever is back
within the dead zone of these lights, which is apart from the one games feel. The other eight share the directions equally. A lamp that stays lit until pressed again keeps doing so meanwhile.

At level 1 the lamps flicker, on the hardware itself. From 2 up they are steady.
