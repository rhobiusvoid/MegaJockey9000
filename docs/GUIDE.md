# Guide

English | [日本語](GUIDE.ja.md)

How to set up the Steel Battalion controller on Windows, and answers to common questions.

## 1. Plug it in

The controller has the plug of the original Xbox. You need an adapter from that plug to USB;
the plain cable kind is enough. Connect the pedals to the controller, then the controller to
the PC. A port of the PC itself is better than a hub.

## 2. Install

Download `MegaJockey9000-Setup-….exe` and open it.

![The setup program](images/setup.png)

Windows does not know who made it, and warns you up to twice:

- **"Windows protected your PC"**: choose *More info*, then *Run anyway*.
- **"Unknown publisher"**: choose *Yes*.

Being known costs money every year, and this is a free project by fans. The source is all
here, so anybody can look at what it does.

It takes about ten seconds. When it is done, open **Mega Jockey Panel**.

## 3. The welcome

The first time, the panel leads you through four steps. *Skip* any of them; you can do it
again from the Settings page.

![The first step of the welcome](images/welcome.png)

1. **Try everything.** Press, flip and move it all once. What works turns green, so an old
   controller's bad contacts show up right here.
2. **Measure the levers and pedals.** Move each to both ends. Worn ones often stop short.
3. **What will you play?** Most games want an Xbox controller. Sims are better with a joystick.
4. **Ready.**

## 4. Lights

![The Lights page](images/lights.png)

As in the game, Cockpit Hatch pulses when you plug the controller in. Press it, then
Ignition, watch the panel boot, and press Start. If you would rather not, untick *Play when
plugged in*.

Click a button in the picture to choose what its light does. Changes show on the controller at
once; **Save** keeps them. The presets at the top right are a quick way to begin.

## 5. Controls

![The Controls page](images/controls.png)

Click a control, then choose what it sends: a joystick button, a key, an Xbox button, a mouse
movement or a macro. These wait until you choose **Use them now**.

## 6. Games

![The Games page](images/games.png)

Start your game and pick it from the list. From then on its controls come on by themselves
when it runs, and your usual ones come back afterwards. Mega Jockey Panel has to run for that:
**minimize** it and it waits next to the clock. **X** closes it for good.

## 7. Steelbound and xemu

They need the controller to themselves. Choose **Use with Steelbound / xemu** at the top of the
panel, or hold Eject, Cockpit Hatch, Ignition and Start for 1.5 seconds. To go back, leave the
game and do the same again; the launcher can stay open, and it may take a second longer.

In Steelbound, turn on **Original controller (USB)** on its Controls page. It may ask you to
install WinUSB with Zadig. **You do not need to**: that would replace this driver. If it cannot
find the controller, hold the four buttons.

Your calibration and dead zones here do not count there. Steelbound has its own, under *Test &
calibrate*. Keep your feet off the pedals while the game starts.

## Questions

**Does it change the controller?** No. Nothing is written to it, and it works on an original
Xbox as before.

**Nothing lights up except Cockpit Hatch.** It is waiting for you, as in the game. Press it, then
Ignition, then Start.

**Do I need Zadig or WinUSB first?** No. Setup brings everything, also for a controller that was never
on this PC. Leftovers from Zadig or SBC v3.1 can stay; they are not used.

**My view keeps turning.** The aiming lever has no spring: it stays where you leave it, and
many games take that as still turning. Move it back to the middle, give it a larger dead zone on
the Controls page, or try the *Joystick with mouse* preset.

**A light touch already counts as a direction.** Raise the dead zone on the Controls page. The
lights that show the aiming lever have one of their own, on the Lights page.

**A light flickers.** At brightness 1 the controller itself does that. From 2 up it is steady.

**Not all lights come on.** That protects the controller: its main chip is old, and nobody has spares. At most 18
lights, half the panel, are on at any moment, and buttons you hold go first. Only the start-up flashes and the two
light shows from Line of Contact have more, as in the games. If you ask for too many, the panel program tells
you. In Steelbound and xemu mode this limit does not apply: the other program decides.

**The game sees a joystick and an Xbox controller.** Tick *Hide the joystick* on the Controls
page.

**The game does not notice the controller.** Start the game after plugging it in. Many games
only look once.

**Can I use another USB port?** Yes, your settings come along.

**How do I move everything to another PC, or keep a copy?** Settings, *Back up…*.

**How do I share my lights or controls?** *Save as…* at the top right makes a small file.
Others open it with *Open…*. To have yours added to the project, choose *Share a
preset* under [issues](https://github.com/rhobiusvoid/MegaJockey9000/issues/new/choose).

**Can a game light the buttons?** Yes, if the game or a mod does its part. The [kit](../kit/README.md)
has what they need, in Python and C, with an example.

**Does it vibrate?** The controller has no motors.

**I used another driver before.** This one takes its place. When you remove it, Windows goes
back to the other.

**Windows 7 or 8, Mac, Linux?** No. It needs 64-bit Windows 10, version 1809, or later.

**How do I remove it?** Windows Settings, Apps, *Mega Jockey 9000 driver*. Your settings stay
unless you tick the box to delete them.

**Something is wrong.** Open the Test page and choose *Copy report*. Paste that into an
[issue](https://github.com/rhobiusvoid/MegaJockey9000/issues), with what you did and what
happened. It has versions, settings and error numbers, and does not name you.
