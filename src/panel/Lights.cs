using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace MegaJockey
{
    enum Mode { Off, Simple, Effects }
    enum Does { Flare, Toggle, Steady, Pulse, Dark, Blink, TogglePulse, Invert, PulseHeld }
    enum StepType { Press, Pause, Sweep, Glow, Wave, Flash }
    enum Sweep { Game, Reverse, Scatter }
    enum Show { Title, Flicker, Radar, Alarm, LowAmmo, Own }
    enum Idle { Nothing, Dark, Wave, Breathe, Flicker, Radar, Alarm, LowAmmo, Own }

    class Step
    {
        public StepType Type;
        public int Arg, Time;
        public Step(StepType type, int arg, int time) { Type = type; Arg = arg; Time = time; }
        public Step Clone() { return new Step(Type, Arg, Time); }
    }

    /// <summary>One picture of the user's own light show.</summary>
    class Frame
    {
        public ulong Lamps;                     // bit n = lamp n + 4
        public int Level = 15, Time = 6;        // 0..15; thirtieths of a second
        public bool Fade;                       // changes over from the one before
        public Frame Clone() { return (Frame)MemberwiseClone(); }
    }

    /// <summary>One button's light.</summary>
    class Light
    {
        public Does Does;
        public int Brightness = 15;             // when lit
        public int Dim = -1;                    // when not lit, -1 = as set for all
        public int Attack, Release, Pulse;      // 0 = as set for all
        public int Follows = -1;                // index into Controls.Linkable that also works it
        public Light Clone() { return (Light)MemberwiseClone(); }
    }

    /// <summary>Everything the driver lets a program change about the lights.
    /// Report layouts are in docs/HID.md; limits mirror sbc_profile_valid().</summary>
    class Lights
    {
        public const int FirstButton = 3, ButtonCount = 30, MaxSteps = 12, MaxFrames = 36, LampCount = 38;
        public const int SettingsLength = 8, ProfileLength = 255;
        public const byte Save = 1, Restart = 2, IdleNow = 4, Skip = 8;

        public static readonly string[] ButtonNames = {
            "Eject", "Cockpit Hatch", "Ignition", "Start", "Open/Close", "Map Zoom In/Out", "Mode Select",
            "Sub Monitor Mode", "Zoom In", "Zoom Out", "Forecast Shooting System", "Manipulator",
            "Line Color Change", "Washing", "Extinguisher", "Chaff", "Tank Detach", "Override", "Night Scope",
            "F1", "F2", "F3", "Main Weapon Control", "Sub Weapon Control", "Magazine Change",
            "Comm 1", "Comm 2", "Comm 3", "Comm 4", "Comm 5"
        };

        public Mode Mode = Mode.Effects;
        public int Pressed = 15, IdleLevel = 0, Gear = 15;
        public bool Startup = true, Combo = true;
        /// <summary>The buttons of the combo that switches modes: bit n = Controls.Names[n].</summary>
        public const ulong DefaultCombo = 0x78, ComboAllowed = (1UL << Controls.FirstSwitch) - 1;
        public ulong ComboButtons = DefaultCombo;
        /// <summary>The user's own light show.</summary>
        public List<Frame> Frames = new List<Frame>();
        /// <summary>The combo is not part of a look, so presets and files leave it alone,
        /// and the user's own show unless they bring one.</summary>
        public Lights WithOwnOf(Lights o)
        {
            Combo = o.Combo; ComboButtons = o.ComboButtons;
            if (Frames.Count == 0) Frames = o.Frames.Select(f => f.Clone()).ToList();
            if (!FollowsAim) { AimStart = o.AimStart; AimBend = o.AimBend; AimRest = o.AimRest; AimDead = o.AimDead; } // no use to it, so it keeps yours for later
            return this;
        }
        public int Attack = 64, Release = 16, Pulse = 32;
        public int RestartButton = 0;               // index into ButtonNames, -1 = none
        public int IdleMinutes = 0;
        public Idle IdleEffect = Idle.Nothing;
        public List<Step> Steps = new List<Step>();
        public Light[] Buttons = Enumerable.Range(0, ButtonCount).Select(i => new Light()).ToArray();

        public static int Button(string name) { return Array.IndexOf(ButtonNames, name); }

        /// <summary>The driver's own defaults: the panel as it is in the game.</summary>
        public static Lights Game()
        {
            var l = new Lights();
            foreach (var n in new[] { "Forecast Shooting System", "Manipulator", "Override", "Night Scope" })
                l.Buttons[Button(n)].Does = Does.Toggle;
            l.Steps.AddRange(new[] {
                new Step(StepType.Press, Button("Cockpit Hatch"), 0), new Step(StepType.Pause, 0, 8),
                new Step(StepType.Press, Button("Ignition"), 0), new Step(StepType.Pause, 0, 10),
                new Step(StepType.Sweep, (int)Sweep.Game, 4), new Step(StepType.Glow, 0, 3),
                new Step(StepType.Press, Button("Start"), 0), new Step(StepType.Flash, 0, 5) });
            return l;
        }

        public static readonly string[] PresetNames = {
            "As in the game", "With title screen", "Switches on Comm", "Switches and aiming lever", "Quick start", "Night", "Flashy start", "Plain buttons" };

        public static Lights Preset(string name)
        {
            var l = Game();
            switch (name)
            {
                case "With title screen": // Line of Contact's attract mode comes first, and back when idle
                    l.Steps.Insert(0, new Step(StepType.Wave, (int)Show.Title, 0));
                    l.IdleMinutes = 5; l.IdleEffect = Idle.Wave;
                    break;
                case "Switches on Comm":  // the five toggle switches light Comm 1 to 5
                    l.ShowSwitches(true);
                    break;
                case "Switches and aiming lever": // and the nine around Override show where it points
                    l.ShowSwitches(true); l.ShowAim(true);
                    break;
                case "Quick start":   // one press and you are in
                    l.Steps = new List<Step> { new Step(StepType.Sweep, (int)Sweep.Game, 1),
                        new Step(StepType.Press, Button("Start"), 30), new Step(StepType.Flash, 0, 5) };
                    break;
                case "Night":         // dim and slow, for a dark room
                    l.Pressed = 6; l.Gear = 4; l.Release = 6;
                    l.IdleMinutes = 5; l.IdleEffect = Idle.Dark;
                    break;
                case "Flashy start":
                    l.Release = 6;
                    l.Steps = new List<Step> { new Step(StepType.Wave, (int)Show.Flicker, 40), new Step(StepType.Sweep, (int)Sweep.Scatter, 2),
                        new Step(StepType.Sweep, (int)Sweep.Reverse, 2), new Step(StepType.Glow, 0, 3), new Step(StepType.Flash, 0, 5) };
                    l.IdleMinutes = 2; l.IdleEffect = Idle.Wave;
                    break;
                case "Plain buttons":
                    l.Mode = Mode.Simple;
                    l.Startup = false;
                    break;
            }
            return l;
        }

        /// <summary>The nine buttons that stand like the nine ways the aiming lever can point.</summary>
        public static readonly string[] AimButtons = { "F1", "Tank Detach", "Forecast Shooting System", "F2", "Override", "Manipulator", "F3", "Night Scope", "Line Color Change" };
        /// <summary>They grow brighter the further it leans: from AimStart, bent like a Curve. The one
        /// for rest goes out after AimRest seconds, or not at all.</summary>
        public int AimStart = 2, AimBend = 50, AimRest = 3, AimDead = 15;
        public const int AimStays = 255;
        /// <summary>From how far it leans, 0..1, to a brightness; as aim_frame() in the driver does it.</summary>
        public double AimLevel(double x) { return x <= 0 ? 0 : AimStart + (15 - AimStart) * new Curve { Bend = AimBend }.At(Math.Min(1, x)); }
        public bool FollowsAim { get { return Buttons.Any(b => b.Follows >= Controls.FirstAim); } }
        public bool ShowsAim { get { return Enumerable.Range(0, 9).All(i => Buttons[Button(AimButtons[i])].Follows == Controls.FirstAim + i); } }
        public bool ShowsSwitches { get { return Enumerable.Range(0, 5).All(i => Buttons[Button("Comm 1") + i].Follows == Controls.FirstSwitch + i); } }
        public void ShowAim(bool on) { for (int i = 0; i < 9; i++) Buttons[Button(AimButtons[i])].Follows = on ? Controls.FirstAim + i : -1; }
        public void ShowSwitches(bool on) { for (int i = 0; i < 5; i++) Buttons[Button("Comm 1") + i].Follows = on ? Controls.FirstSwitch + i : -1; }

        public Lights Clone()
        {
            var l = (Lights)MemberwiseClone();
            l.Steps = Steps.Select(s => s.Clone()).ToList();
            l.Buttons = Buttons.Select(b => b.Clone()).ToArray();
            l.Frames = Frames.Select(f => f.Clone()).ToList();
            return l;
        }

        /// <summary>The lamps flicker at level 1, so warn before leaving one there.</summary>
        public bool Flickers(int button)
        {
            var l = Buttons[button];
            if (l.Does == Does.Dark) return false;
            return Pressed * l.Brightness / 15 == 1 || (l.Dim < 0 ? IdleLevel * l.Brightness / 15 : l.Dim) == 1;
        }

        // ---- How many at once -------------------------------------------

        public const int AtOnce = 18, OnChip = 6;
        /// <summary>The chip on the main board that lights a lamp, as in the driver's lamp_chip().</summary>
        static int Chip(int lamp) { return lamp < 2 ? 0 : lamp < 10 ? 1 : lamp < 14 ? 2 : lamp < 22 ? 3 : lamp < 30 ? 4 : 5; }
        /// <summary>Those of the lamps that the driver would light together, chosen as it does.</summary>
        public static ulong Fit(ulong lamps)
        {
            ulong fit = 0; int left = AtOnce; var chip = new int[6];
            foreach (int i in Enumerable.Range(0, LampCount).Where(i => i != 30 && (lamps >> i & 1) != 0).OrderByDescending(i => (i * 11 + 5) % 38))
                if (left > 0 && chip[Chip(i)] < OnChip) { fit |= 1UL << i; left--; chip[Chip(i)]++; }
            return fit;
        }
        /// <summary>The lamps in as many turns as it takes to see every one of them: one if they fit, or else three.</summary>
        public static ulong[] Turns(ulong lamps)
        {
            if (Fit(lamps) == lamps) return new[] { lamps };
            return Enumerable.Range(0, 3).Select(t => Enumerable.Range(0, LampCount).Where(i => i % 3 == t).Aggregate(0UL, (v, i) => v | lamps & 1UL << i)).ToArray();
        }
        /// <summary>The lamps that are lit, or blink, although nobody touches anything.</summary>
        public ulong AlwaysOn()
        {
            if (Mode == Mode.Off) return 0;
            ulong on = Gear > 0 ? 1UL << 32 : 0; // the lever is always in some gear
            for (int i = 0; i < ButtonCount; i++)
            {
                var b = Buttons[i];
                if (Mode == Mode.Simple) { if (IdleLevel > 0) on |= 1UL << i; continue; }
                bool lit = Pressed * b.Brightness / 15 > 0 && (b.Does == Does.Steady || b.Does == Does.Pulse || b.Does == Does.Blink || b.Does == Does.Invert);
                if (lit || (b.Dim < 0 ? IdleLevel * b.Brightness / 15 : b.Dim) > 0) on |= 1UL << i;
            }
            return on;
        }

        public bool Same(Lights o)
        {
            return EncodeSettings(0).SequenceEqual(o.EncodeSettings(0)) && EncodeProfile(0).SequenceEqual(o.EncodeProfile(0)) && EncodeShow(0).SequenceEqual(o.EncodeShow(0));
        }

        // ---- Reports ----------------------------------------------------

        public byte[] EncodeSettings(byte flags)
        {
            return new byte[] { 3, flags, (byte)Mode, (byte)Pressed, (byte)IdleLevel, (byte)Gear, (byte)(Startup ? 1 : 0), (byte)(Combo ? 0 : 1),
                (byte)ComboButtons, (byte)(ComboButtons >> 8), (byte)(ComboButtons >> 16), (byte)(ComboButtons >> 24), (byte)(ComboButtons >> 32),
                (byte)AimStart, (byte)(sbyte)AimBend, (byte)AimRest, (byte)(AimDead + 1) };
        }

        public byte[] EncodeProfile(byte flags)
        {
            var b = new byte[ProfileLength];
            b[0] = 6; b[1] = flags;
            b[2] = (byte)Attack; b[3] = (byte)Release; b[4] = (byte)Pulse;
            b[5] = (byte)(RestartButton < 0 ? 0 : RestartButton + FirstButton + 1);
            b[6] = (byte)IdleMinutes; b[7] = (byte)IdleEffect; b[8] = (byte)Steps.Count;
            for (int i = 0; i < Steps.Count; i++)
            {
                b[9 + 3 * i] = (byte)Steps[i].Type;
                b[10 + 3 * i] = (byte)(Steps[i].Type == StepType.Press ? Steps[i].Arg + FirstButton : Steps[i].Arg);
                b[11 + 3 * i] = (byte)Steps[i].Time;
            }
            for (int i = 0; i < ButtonCount; i++)
            {
                var l = Buttons[i];
                int at = 45 + 7 * i;
                b[at] = (byte)l.Does; b[at + 1] = (byte)l.Brightness; b[at + 2] = (byte)(l.Dim < 0 ? 16 : l.Dim);
                b[at + 3] = (byte)l.Attack; b[at + 4] = (byte)l.Release; b[at + 5] = (byte)l.Pulse; b[at + 6] = (byte)(l.Follows + 1);
            }
            return b;
        }

        public byte[] EncodeShow(byte flags)
        {
            var b = new byte[3 + 7 * MaxFrames];
            b[0] = 16; b[1] = flags; b[2] = (byte)Frames.Count;
            for (int i = 0; i < Frames.Count; i++)
            {
                var f = Frames[i];
                for (int n = 0; n < 5; n++) b[3 + 7 * i + n] = (byte)(f.Lamps >> 8 * n);
                b[8 + 7 * i] = (byte)(f.Level | (f.Fade ? 16 : 0)); b[9 + 7 * i] = (byte)f.Time;
            }
            return b;
        }

        public static Lights Decode(byte[] settings, byte[] profile, byte[] show = null)
        {
            var l = new Lights();
            for (int i = 0; show != null && i < Math.Min((int)show[2], MaxFrames); i++)
            {
                var f = new Frame { Level = show[8 + 7 * i] & 15, Fade = show[8 + 7 * i] >> 4 != 0, Time = show[9 + 7 * i] };
                for (int n = 0; n < 5; n++) f.Lamps |= (ulong)show[3 + 7 * i + n] << 8 * n;
                l.Frames.Add(f);
            }
            l.Mode = (Mode)settings[2]; l.Pressed = settings[3]; l.IdleLevel = settings[4]; l.Gear = settings[5]; l.Startup = settings[6] != 0; l.Combo = settings[7] == 0;
            ulong combo = 0;
            for (int i = 8; i < 13 && i < settings.Length; i++) combo |= (ulong)settings[i] << 8 * (i - 8);
            l.ComboButtons = combo == 0 ? DefaultCombo : combo;
            if (settings.Length > 15 && settings[13] != 0) { l.AimStart = settings[13]; l.AimBend = (sbyte)settings[14]; l.AimRest = settings[15]; }
            if (settings.Length > 16 && settings[16] != 0) l.AimDead = settings[16] - 1;
            l.Attack = profile[2]; l.Release = profile[3]; l.Pulse = profile[4];
            // The driver accepts any button here; this program offers those with a lamp.
            l.RestartButton = profile[5] == 0 ? -1 : profile[5] - 1 - FirstButton;
            if (l.RestartButton >= ButtonCount) l.RestartButton = -1;
            l.IdleMinutes = profile[6]; l.IdleEffect = (Idle)profile[7];
            for (int i = 0; i < Math.Min((int)profile[8], MaxSteps); i++)
            {
                var type = (StepType)profile[9 + 3 * i];
                l.Steps.Add(new Step(type, profile[10 + 3 * i] - (type == StepType.Press ? FirstButton : 0), profile[11 + 3 * i]));
            }
            for (int i = 0; i < ButtonCount; i++)
            {
                int at = 45 + 7 * i;
                l.Buttons[i] = new Light { Does = (Does)profile[at], Brightness = profile[at + 1], Dim = profile[at + 2] == 16 ? -1 : profile[at + 2],
                    Attack = profile[at + 3], Release = profile[at + 4], Pulse = profile[at + 5], Follows = profile[at + 6] - 1 };
            }
            return l;
        }

        // ---- Files ------------------------------------------------------

        public string ToJson()
        {
            var buttons = new Dictionary<string, object>();
            for (int i = 0; i < ButtonCount; i++)
            {
                var l = Buttons[i];
                buttons[ButtonNames[i]] = new Dictionary<string, object> { { "does", l.Does.ToString() }, { "brightness", l.Brightness }, { "dim", l.Dim },
                    { "attack", l.Attack }, { "release", l.Release }, { "pulse", l.Pulse }, { "follows", l.Follows < 0 ? "" : Controls.Linkable[l.Follows] } };
            }
            var steps = Steps.Select(s =>
            {
                var d = new Dictionary<string, object> { { "type", s.Type.ToString() } };
                if (s.Type == StepType.Press) d["button"] = ButtonNames[s.Arg];
                if (s.Type == StepType.Sweep) d["order"] = ((Sweep)s.Arg).ToString();
                if (s.Type == StepType.Wave) d["show"] = ((Show)s.Arg).ToString();
                d["time"] = s.Time;
                return d;
            }).ToArray();
            return new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                { "format", "mega-jockey-lights" }, { "version", 3 }, { "mode", Mode.ToString() },
                { "pressed", Pressed }, { "idle", IdleLevel }, { "gear", Gear }, { "startup", Startup }, { "combo", Combo }, { "aimStart", AimStart }, { "aimBend", AimBend }, { "aimRest", AimRest }, { "aimDead", AimDead },
                { "attack", Attack }, { "release", Release }, { "pulse", Pulse },
                { "restart", RestartButton < 0 ? "" : ButtonNames[RestartButton] },
                { "idleMinutes", IdleMinutes }, { "idleEffect", IdleEffect.ToString() }, { "steps", steps }, { "buttons", buttons },
                { "show", Frames.Select(f => new Dictionary<string, object> { { "lamps", LampNames.Where((n, i) => n != "" && (f.Lamps >> i & 1) != 0).ToArray() }, { "level", f.Level }, { "fade", f.Fade }, { "time", f.Time } }).ToArray() } });
        }

        /// <summary>The panel's lamps in the driver's order; one place has none.</summary>
        public static readonly string[] LampNames = ButtonNames.Concat(new[] { "", "Gear R", "Gear N", "Gear 1", "Gear 2", "Gear 3", "Gear 4", "Gear 5" }).ToArray();

        /// <summary>Reads a file somebody else may have made: anything out of range is an error.</summary>
        public static Lights FromJson(string text)
        {
            try
            {
                var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
                if (d == null || !"mega-jockey-lights".Equals(d["format"])) throw new FormatException("This is not a lights file.");
                int version = Convert.ToInt32(d["version"]);
                if (version < 1 || version > 3) throw new FormatException("This file was made by a newer version of this program.");
                var l = new Lights
                {
                    Mode = Enum<Mode>(d["mode"]), Pressed = Int(d["pressed"], 0, 15), IdleLevel = Int(d["idle"], 0, 15), Gear = Int(d["gear"], 0, 15),
                    Startup = (bool)d["startup"], Attack = Int(d["attack"], 1, 240), Release = Int(d["release"], 1, 240), Pulse = Int(d["pulse"], 1, 240),
                    RestartButton = (string)d["restart"] == "" ? -1 : Named(d["restart"]),
                    IdleMinutes = Int(d["idleMinutes"], 0, 255), IdleEffect = Enum<Idle>(d["idleEffect"]), Combo = version < 2 || (bool)d["combo"]
                };
                if (d.ContainsKey("aimStart")) { l.AimStart = Int(d["aimStart"], 1, 15); l.AimBend = Int(d["aimBend"], -100, 100); l.AimRest = Int(d["aimRest"], 0, AimStays); if (l.AimRest > 60 && l.AimRest != AimStays) throw new FormatException("A value in this file is out of range."); }
                if (d.ContainsKey("aimDead")) l.AimDead = Int(d["aimDead"], 0, 50);
                foreach (Dictionary<string, object> s in (object[])d["steps"])
                {
                    var type = Enum<StepType>(s["type"]);
                    int arg = type == StepType.Press ? Named(s["button"]) : type == StepType.Sweep ? (int)Enum<Sweep>(s["order"])
                        : type == StepType.Wave && version > 1 ? (int)Enum<Show>(s["show"]) : 0;
                    l.Steps.Add(new Step(type, arg, Math.Max(Int(s["time"], MinTime(type), MaxTime(type)), version < 2 && type == StepType.Wave ? 1 : 0)));
                }
                if (l.Steps.Count > MaxSteps) throw new FormatException("The start-up has more than " + MaxSteps + " steps.");
                foreach (var b in (Dictionary<string, object>)d["buttons"])
                {
                    var v = (Dictionary<string, object>)b.Value;
                    int i = Named(b.Key);
                    l.Buttons[i].Does = Enum<Does>(v["does"]);
                    l.Buttons[i].Brightness = Int(v["brightness"], 0, 15);
                    if (version < 2) continue;
                    l.Buttons[i].Dim = Int(v["dim"], -1, 15);
                    l.Buttons[i].Attack = Int(v["attack"], 0, 240); l.Buttons[i].Release = Int(v["release"], 0, 240); l.Buttons[i].Pulse = Int(v["pulse"], 0, 240);
                    if ((string)v["follows"] == "") continue;
                    l.Buttons[i].Follows = Array.IndexOf(Controls.Linkable, (string)v["follows"]);
                    if (l.Buttons[i].Follows < 0) throw new FormatException("Unknown control \"" + v["follows"] + "\".");
                }
                if (version < 3) return l;
                foreach (Dictionary<string, object> f in (object[])d["show"])
                {
                    var frame = new Frame { Level = Int(f["level"], 0, 15), Fade = (bool)f["fade"], Time = Int(f["time"], 1, 255) };
                    foreach (string name in (object[])f["lamps"])
                    {
                        int lamp = name == "" ? -1 : Array.IndexOf(LampNames, name);
                        if (lamp < 0) throw new FormatException("Unknown light \"" + name + "\".");
                        frame.Lamps |= 1UL << lamp;
                    }
                    l.Frames.Add(frame);
                }
                if (l.Frames.Count > MaxFrames) throw new FormatException("The light show has more than " + MaxFrames + " pictures.");
                return l;
            }
            catch (FormatException) { throw; }
            catch (Exception) { throw new FormatException("This lights file is damaged or incomplete."); }
        }

        public static int MinTime(StepType t) { return t == StepType.Sweep ? 1 : t == StepType.Flash ? 2 : 0; }
        /// <summary>The longest worth asking for: the driver cuts the two that light everything to what the game has.</summary>
        public static int Longest(StepType t) { return t == StepType.Flash ? 5 : t == StepType.Glow ? 3 : MaxTime(t); }
        public static int MaxTime(StepType t) { return t == StepType.Sweep ? 30 : t == StepType.Flash ? 60 : 255; }

        public static T Enum<T>(object v)
        {
            int number;
            var s = (string)v;
            if (int.TryParse(s, out number) || !System.Enum.IsDefined(typeof(T), s)) throw new FormatException("Unknown setting \"" + s + "\".");
            return (T)System.Enum.Parse(typeof(T), s);
        }
        public static int Int(object v, int min, int max)
        {
            if (!(v is int) || (int)v < min || (int)v > max) throw new FormatException("A value in this file is out of range.");
            return (int)v;
        }
        static int Named(object v)
        {
            int i = Button((string)v);
            if (i < 0) throw new FormatException("Unknown button \"" + v + "\".");
            return i;
        }
    }
}
