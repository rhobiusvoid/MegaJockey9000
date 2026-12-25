using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Input;

namespace MegaJockey
{
    enum Sends { Joystick, Nothing, Key, Gamepad, Mouse, Macro /* not for levers */, Same /* second set only */ }
    enum When { WhileOn, TapOn, TapBoth }
    enum PutOn { WhileOn, EachPress }
    enum MouseWay { Speed, Follow, Place }
    enum DialWay { Places, Moves, Same /* second set only */ }
    enum MacroEnd { Once, Repeat, Hold }

    class ControlAction
    {
        public Sends Sends;
        public When When;
        public int Code;            // joystick button 1..62, HID key usage, or index into PadButtons, MouseButtons or Macros
        public ControlAction(Sends sends, int code, When when = When.WhileOn) { Sends = sends; Code = code; When = when; }
        public ControlAction Clone() { return (ControlAction)MemberwiseClone(); }
    }

    class AxisAction
    {
        public Sends Sends;
        public int A, B;            // keys for the low and high end (0 = none), or index into PadAxes or MouseAxes, and 1 = reversed
        public int Level = 50;      // keys: percent of the way before they count; mouse: speed or share of the screen
        public bool Reversed { get { return (B & 1) != 0; } set { B = B & ~1 | (value ? 1 : 0); } }
        public MouseWay Way { get { return (MouseWay)(B >> 1); } set { B = B & 1 | (int)value << 1; } }
        public AxisAction(Sends sends, int a = 0, int b = 0, int level = 50) { Sends = sends; A = a; B = b; Level = level; }
    }

    /// <summary>Gear lever or tuner: sends something for each place, or for each move.</summary>
    class Dial
    {
        public DialWay Way;
        public ControlAction Up = new ControlAction(Sends.Nothing, 0), Down = new ControlAction(Sends.Nothing, 0);
    }

    /// <summary>One thing a macro presses. Sends.Nothing waits.</summary>
    class MacroStep : ControlAction
    {
        public bool Hold;           // stays down until the macro ends
        public int Time;            // hundredths of a second
        public MacroStep(Sends sends, int code, int time, bool hold = false) : base(sends, code) { Time = time; Hold = hold; }
    }
    class Macro
    {
        public MacroEnd End;
        public List<MacroStep> Steps = new List<MacroStep>();
    }

    /// <summary>How a lever answers: percent. Mirrors sbc_curve_apply().</summary>
    class Curve
    {
        public int Bend, Start, End = 100;
        public bool Plain { get { return Bend == 0 && Start == 0 && End == 100; } }
        /// <summary>From how far it is out, 0..1, to how far that counts.</summary>
        public double At(double x)
        {
            if (x <= 0) return 0;
            double k = Math.Abs(Bend) / 100.0, u = Bend < 0 ? 1 - x : x, y = u * (1 - k) + u * u * u * k;
            return Start / 100.0 + (Bend < 0 ? 1 - y : y) * (End - Start) / 100.0;
        }
    }

    class KeyName
    {
        public readonly int Usage; public readonly string Name; public readonly Key Key;
        public KeyName(int usage, string name, Key key) { Usage = usage; Name = name; Key = key; }
    }

    /// <summary>What each control sends to Windows: reports 8, 11, 12 and 15 in docs/HID.md.</summary>
    class Controls
    {
        public const int Count = 62, AxisCount = 8, ReportLength = 159, MaxMacros = 16, MaxMacroSteps = 72;
        public const byte Save = 1, More = 16;

        /// <summary>Everything that is on or off, in the driver's order; also the joystick button order.</summary>
        public static readonly string[] Names =
            new[] { "Main Weapon", "Fire", "Lock On" }.Concat(Lights.ButtonNames)
            .Concat(new[] { "Sight Change", "Filter Control switch", "Oxygen Supply switch", "Fuel Flow Rate switch", "Buffer Material switch", "VT Location switch",
                "Gear R", "Gear N", "Gear 1", "Gear 2", "Gear 3", "Gear 4", "Gear 5" })
            .Concat(Enumerable.Range(0, 16).Select(i => "Tuner " + i)).ToArray();
        public const int FirstSwitch = 34, FirstGear = 39, FirstTuner = 46;
        /// <summary>What a light can follow: all of them, two states, and the nine ways the aiming lever can point.</summary>
        public static readonly string[] Linkable = Names.Concat(new[] { "Second set in use", "Mouse switched on",
            "Aiming lever up and left", "Aiming lever up", "Aiming lever up and right", "Aiming lever left", "Aiming lever at rest", "Aiming lever right",
            "Aiming lever down and left", "Aiming lever down", "Aiming lever down and right" }).ToArray();
        public const int FirstAim = 64;

        public static readonly string[] AxisNames = {
            "Aiming lever left/right", "Aiming lever up/down", "Rotation lever", "Sight stick left/right", "Sight stick up/down", "Left pedal", "Middle pedal", "Right pedal" };
        public const int FirstPedal = 5;
        public const int DPadUp = 11, DPadRight = 14, LeftTrigger = 15;

        public static readonly string[] PadButtons = { "A", "B", "X", "Y", "LB", "RB", "Back", "Start", "Left stick click", "Right stick click", "Guide",
            "D-pad up", "D-pad down", "D-pad left", "D-pad right", "Left trigger", "Right trigger" };
        public static readonly string[] PadAxes = { "Left stick X", "Left stick Y", "Right stick X", "Right stick Y", "Left trigger", "Right trigger" };
        public static readonly string[] MouseButtons = { "Left button", "Right button", "Middle button", "Back button", "Forward button", "Wheel up", "Wheel down", "Wheel left", "Wheel right" };
        public static readonly string[] MouseAxes = { "Left and right", "Up and down", "Wheel", "Wheel sideways" };

        public static readonly List<KeyName> Keys = MakeKeys();
        static List<KeyName> MakeKeys()
        {
            var k = new List<KeyName>();
            Action<int, string, Key> add = (u, n, key) => k.Add(new KeyName(u, n, key));
            for (int i = 0; i < 26; i++) add(0x04 + i, ((char)('A' + i)).ToString(), Key.A + i);
            for (int i = 1; i <= 10; i++) add(0x1D + i, (i % 10).ToString(), Key.D0 + i % 10);
            add(0x28, "Enter", Key.Enter); add(0x29, "Esc", Key.Escape); add(0x2A, "Backspace", Key.Back); add(0x2B, "Tab", Key.Tab); add(0x2C, "Space", Key.Space);
            add(0xE0, "Left Ctrl", Key.LeftCtrl); add(0xE1, "Left Shift", Key.LeftShift); add(0xE2, "Left Alt", Key.LeftAlt);
            add(0xE4, "Right Ctrl", Key.RightCtrl); add(0xE5, "Right Shift", Key.RightShift); add(0xE6, "Right Alt", Key.RightAlt);
            add(0x52, "Up", Key.Up); add(0x51, "Down", Key.Down); add(0x50, "Left", Key.Left); add(0x4F, "Right", Key.Right);
            for (int i = 0; i < 12; i++) add(0x3A + i, "F" + (i + 1), Key.F1 + i);
            for (int i = 0; i < 12; i++) add(0x68 + i, "F" + (i + 13), Key.F13 + i);
            add(0x2D, "-", Key.OemMinus); add(0x2E, "=", Key.OemPlus); add(0x2F, "[", Key.OemOpenBrackets); add(0x30, "]", Key.OemCloseBrackets); add(0x31, "\\", Key.OemPipe);
            add(0x33, ";", Key.OemSemicolon); add(0x34, "'", Key.OemQuotes); add(0x35, "`", Key.OemTilde); add(0x36, ",", Key.OemComma); add(0x37, ".", Key.OemPeriod); add(0x38, "/", Key.OemQuestion);
            add(0x39, "Caps Lock", Key.CapsLock); add(0x46, "Print Screen", Key.PrintScreen); add(0x47, "Scroll Lock", Key.Scroll); add(0x48, "Pause", Key.Pause);
            add(0x49, "Insert", Key.Insert); add(0x4A, "Home", Key.Home); add(0x4B, "Page Up", Key.PageUp); add(0x4C, "Delete", Key.Delete); add(0x4D, "End", Key.End); add(0x4E, "Page Down", Key.PageDown);
            for (int i = 1; i <= 10; i++) add(0x58 + i, "Num " + i % 10, Key.NumPad0 + i % 10);
            add(0x54, "Num /", Key.Divide); add(0x55, "Num *", Key.Multiply); add(0x56, "Num -", Key.Subtract); add(0x57, "Num +", Key.Add); add(0x58, "Num Enter", Key.None); add(0x63, "Num .", Key.Decimal);
            return k;
        }
        public static int KeyIndex(int usage) { return Keys.FindIndex(k => k.Usage == usage); }
        public static string KeyText(int usage) { int i = KeyIndex(usage); return i < 0 ? "key " + usage.ToString("X2") : Keys[i].Name; }

        public bool HideJoystick;
        public ControlAction[] Buttons = Enumerable.Range(1, Count).Select(i => new ControlAction(Sends.Joystick, i)).ToArray();
        public AxisAction[] Axes = Enumerable.Range(0, AxisCount).Select(i => new AxisAction(Sends.Joystick)).ToArray();

        /// <summary>The second set, in use while the shift control is on.</summary>
        public ControlAction[] Shifted = Enumerable.Range(1, Count).Select(i => new ControlAction(Sends.Same, 0)).ToArray();
        public AxisAction[] ShiftedAxes = Enumerable.Range(0, AxisCount).Select(i => new AxisAction(Sends.Same, 0, 0, 0)).ToArray();
        public int Shift = -1, MouseSwitch = -1;    // index into Names, -1 = none; without a switch the mouse is always on
        public PutOn ShiftWay, MouseSwitchWay;
        public readonly Dial[,] Dials = { { new Dial(), new Dial() }, { new Dial { Way = DialWay.Same }, new Dial { Way = DialWay.Same } } }; // set; gear lever, tuner
        public List<Macro> Macros = new List<Macro>();
        public Curve[] Curves = Enumerable.Range(0, AxisCount).Select(i => new Curve()).ToArray();

        public static int Index(string name) { return Array.IndexOf(Names, name); }

        public static readonly string[] PresetNames = { "Joystick", "Joystick, gears and tuner off", "Joystick with mouse", "Xbox controller" };
        public static Controls Preset(string name)
        {
            var c = new Controls();
            if (name == "Joystick") return c;
            if (name == "Joystick with mouse")
            {
                // The aiming lever is the pointer while the VT Location switch is on. It has no
                // spring, so the pointer moves as it does; or it would run off as soon as that is on.
                c.MouseSwitch = Index("VT Location switch");
                c.Axes[0] = new AxisAction(Sends.Mouse, 0, 0, 50) { Way = MouseWay.Follow }; c.Axes[1] = new AxisAction(Sends.Mouse, 1, 0, 50) { Way = MouseWay.Follow };
                c.Buttons[Index("Main Weapon")] = new ControlAction(Sends.Mouse, 0);
                c.Buttons[Index("Lock On")] = new ControlAction(Sends.Mouse, 1);
                c.Dials[0, 1] = new Dial { Way = DialWay.Moves, Up = new ControlAction(Sends.Mouse, 6), Down = new ControlAction(Sends.Mouse, 5) };
                return c;
            }
            for (int i = FirstGear; i < Count; i++) c.Buttons[i] = new ControlAction(Sends.Nothing, 0);
            if (name != "Xbox controller") return c;

            c.HideJoystick = true;
            foreach (var b in c.Buttons) { b.Sends = Sends.Nothing; b.Code = 0; }
            Action<string, string> map = (control, pad) => c.Buttons[Index(control)] = new ControlAction(Sends.Gamepad, Array.IndexOf(PadButtons, pad));
            map("Main Weapon", "RB"); map("Fire", "A"); map("Lock On", "X"); map("Sight Change", "Right stick click");
            map("Start", "Start"); map("Eject", "Back"); map("Ignition", "Guide"); map("Cockpit Hatch", "Y");
            // F1 to F3 may be held together, which the directions of a D-pad cannot.
            map("F1", "B"); map("F2", "LB"); map("F3", "Left stick click");
            map("Main Weapon Control", "D-pad up"); map("Magazine Change", "D-pad right"); map("Sub Weapon Control", "D-pad down"); map("Tank Detach", "D-pad left");
            Action<int, string, int> axis = (from, pad, reversed) => c.Axes[from] = new AxisAction(Sends.Gamepad, Array.IndexOf(PadAxes, pad), reversed);
            axis(0, "Right stick X", 0); axis(1, "Right stick Y", 0); axis(3, "Left stick X", 0); axis(4, "Left stick Y", 0);
            axis(6, "Left trigger", 0); axis(7, "Right trigger", 0);
            c.Axes[2] = new AxisAction(Sends.Nothing); c.Axes[5] = new AxisAction(Sends.Nothing);
            return c;
        }

        public Controls Clone() { return Decode(Encode(), EncodeLayer(0), EncodeMacros(0), EncodeCurves(0)); }
        public bool Same(Controls o)
        {
            return Encode().SequenceEqual(o.Encode()) && EncodeLayer(0).SequenceEqual(o.EncodeLayer(0)) && EncodeMacros(0).SequenceEqual(o.EncodeMacros(0)) && EncodeCurves(0).SequenceEqual(o.EncodeCurves(0));
        }

        // ---- What it all comes to ----------------------------------------

        IEnumerable<ControlAction> Actions()
        {
            var all = Buttons.Concat(Dials[0, 0].Way == DialWay.Moves ? new[] { Dials[0, 0].Up, Dials[0, 0].Down } : new ControlAction[0]).Concat(Dials[0, 1].Way == DialWay.Moves ? new[] { Dials[0, 1].Up, Dials[0, 1].Down } : new ControlAction[0]);
            if (Shift < 0) return all;
            for (int d = 0; d < 2; d++) if (Dials[1, d].Way == DialWay.Moves) all = all.Concat(new[] { Dials[1, d].Up, Dials[1, d].Down });
            return all.Concat(Shifted);
        }
        public bool Any(Sends s)
        {
            var used = Actions().ToList();
            return used.Any(b => b.Sends == s) || Axes.Any(a => a.Sends == s) || Shift >= 0 && ShiftedAxes.Any(a => a.Sends == s)
                || used.Any(b => b.Sends == Sends.Macro && b.Code < Macros.Count && Macros[b.Code].Steps.Any(t => t.Sends == s));
        }
        /// <summary>What appears in Windows with these controls.</summary>
        public string Devices()
        {
            var d = new List<string>();
            if (!HideJoystick) d.Add("a joystick");
            if (Any(Sends.Gamepad)) d.Add("an Xbox controller");
            if (Any(Sends.Key)) d.Add("a keyboard");
            if (Any(Sends.Mouse)) d.Add("a mouse");
            return d.Count == 0 ? "nothing" : d.Count == 1 ? d[0] : string.Join(", ", d.Take(d.Count - 1)) + " and " + d.Last();
        }

        /// <summary>Takes a macro out, and everything that uses it.</summary>
        public void RemoveMacro(int index)
        {
            Macros.RemoveAt(index);
            foreach (var a in Buttons.Concat(Shifted).Concat(Dials.Cast<Dial>().SelectMany(d => new[] { d.Up, d.Down })).Where(a => a.Sends == Sends.Macro))
                if (a.Code == index) { a.Sends = Sends.Nothing; a.Code = 0; } else if (a.Code > index) a.Code--;
        }
        public int MacroSteps { get { return Macros.Sum(m => m.Steps.Count); } }

        public string MacroName(int index)
        {
            if (index >= Macros.Count) return "Macro " + (index + 1);
            var steps = Macros[index].Steps.Where(t => t.Sends != Sends.Nothing).ToList();
            if (steps.Count == 0) return "Macro " + (index + 1) + " (empty)";
            string text = "";
            for (int i = 0; i < steps.Count; i++) text += (i == 0 ? "" : steps[i - 1].Hold ? " + " : ", ") + What(steps[i]);
            return text.Length > 34 ? text.Substring(0, 33) + "…" : text;
        }

        /// <summary>What an action presses, without how.</summary>
        public string What(ControlAction b)
        {
            switch (b.Sends)
            {
                case Sends.Joystick: return "Button " + b.Code;
                case Sends.Key: return KeyText(b.Code);
                case Sends.Gamepad: return "Pad " + PadButtons[b.Code];
                case Sends.Mouse: return b.Code < 5 ? "Mouse " + MouseButtons[b.Code].ToLowerInvariant() : MouseButtons[b.Code];
                case Sends.Macro: return MacroName(b.Code);
                case Sends.Same: return "as first set";
                default: return "–";
            }
        }
        public string Describe(ControlAction b)
        {
            return What(b) + (b.When == When.WhileOn || b.Sends == Sends.Nothing || b.Sends == Sends.Same ? "" : b.When == When.TapOn ? " (tap)" : " (2 taps)");
        }
        public static string DescribeAxis(int i, AxisAction a)
        {
            switch (a.Sends)
            {
                case Sends.Joystick: return "Axis";
                case Sends.Key: return i >= FirstPedal ? KeyOrNone(a.B) : KeyOrNone(a.A) + " / " + KeyOrNone(a.B);
                case Sends.Gamepad: return "Pad " + PadAxes[a.A] + (a.Reversed ? " (rev.)" : "");
                case Sends.Mouse: return "Mouse " + new[] { "left/right", "up/down", "wheel", "wheel sideways" }[a.A] + (a.Reversed ? " (rev.)" : "");
                case Sends.Same: return "as first set";
                default: return "–";
            }
        }
        static string KeyOrNone(int usage) { return usage == 0 ? "–" : KeyText(usage); }

        // ---- Reports -----------------------------------------------------

        /// <summary>Everything, to be kept, in the order the driver wants it.</summary>
        public IEnumerable<byte[]> EncodeAll() { return new[] { EncodeCurves(Save), EncodeMacros(More), EncodeLayer(More), Encode() }; }

        static void PutSet(byte[] b, int at, ControlAction[] buttons, AxisAction[] axes)
        {
            foreach (var x in buttons) { b[at++] = (byte)((int)x.Sends | (int)x.When << 4); b[at++] = (byte)x.Code; }
            foreach (var x in axes) { b[at++] = (byte)x.Sends; b[at++] = (byte)x.A; b[at++] = (byte)x.B; b[at++] = (byte)x.Level; }
        }
        static void GetSet(byte[] b, int at, ControlAction[] buttons, AxisAction[] axes)
        {
            for (int i = 0; i < Count; i++, at += 2) buttons[i] = new ControlAction((Sends)(b[at] & 15), b[at + 1], (When)(b[at] >> 4));
            for (int i = 0; i < AxisCount; i++, at += 4) axes[i] = new AxisAction((Sends)b[at], b[at + 1], b[at + 2], b[at + 3]);
        }

        public byte[] Encode()
        {
            var b = new byte[ReportLength];
            b[0] = 8; b[1] = Save; b[2] = (byte)(HideJoystick ? 1 : 0);
            PutSet(b, 3, Buttons, Axes);
            return b;
        }
        public byte[] EncodeLayer(byte flags)
        {
            var b = new byte[182];
            b[0] = 11; b[1] = flags; b[2] = (byte)(Shift + 1); b[3] = (byte)ShiftWay; b[4] = (byte)(MouseSwitch + 1); b[5] = (byte)MouseSwitchWay;
            int at = 6;
            foreach (var d in Dials) { b[at++] = (byte)d.Way; b[at++] = (byte)d.Up.Sends; b[at++] = (byte)d.Up.Code; b[at++] = (byte)d.Down.Sends; b[at++] = (byte)d.Down.Code; }
            PutSet(b, at, Shifted, ShiftedAxes);
            return b;
        }
        public byte[] EncodeMacros(byte flags)
        {
            var b = new byte[250];
            b[0] = 12; b[1] = flags;
            int at = 34;
            for (int i = 0; i < Macros.Count; i++)
            {
                b[2 + 2 * i] = (byte)Macros[i].Steps.Count; b[3 + 2 * i] = (byte)Macros[i].End;
                foreach (var t in Macros[i].Steps) { b[at++] = (byte)((int)t.Sends | (t.Hold ? 16 : 0)); b[at++] = (byte)t.Code; b[at++] = (byte)t.Time; }
            }
            return b;
        }
        public byte[] EncodeCurves(byte flags)
        {
            var b = new byte[26];
            b[0] = 15; b[1] = flags;
            for (int i = 0; i < AxisCount; i++) { b[2 + 3 * i] = (byte)(sbyte)Curves[i].Bend; b[3 + 3 * i] = (byte)Curves[i].Start; b[4 + 3 * i] = (byte)Curves[i].End; }
            return b;
        }

        public static Controls Decode(byte[] map, byte[] layer = null, byte[] macros = null, byte[] curves = null)
        {
            var c = new Controls { HideJoystick = (map[2] & 1) != 0 };
            GetSet(map, 3, c.Buttons, c.Axes);
            if (layer != null)
            {
                c.Shift = layer[2] - 1; c.ShiftWay = (PutOn)layer[3]; c.MouseSwitch = layer[4] - 1; c.MouseSwitchWay = (PutOn)layer[5];
                for (int i = 0; i < 4; i++)
                {
                    int at = 6 + 5 * i;
                    c.Dials[i / 2, i % 2] = new Dial { Way = (DialWay)layer[at], Up = new ControlAction((Sends)layer[at + 1], layer[at + 2]), Down = new ControlAction((Sends)layer[at + 3], layer[at + 4]) };
                }
                GetSet(layer, 26, c.Shifted, c.ShiftedAxes);
            }
            if (macros != null)
            {
                int last = Enumerable.Range(0, MaxMacros).Where(i => macros[2 + 2 * i] > 0).DefaultIfEmpty(-1).Last();
                for (int i = 0, at = 34; i <= last; i++)
                {
                    var m = new Macro { End = (MacroEnd)macros[3 + 2 * i] };
                    for (int n = 0; n < macros[2 + 2 * i]; n++, at += 3) m.Steps.Add(new MacroStep((Sends)(macros[at] & 15), macros[at + 1], macros[at + 2], macros[at] >> 4 != 0));
                    c.Macros.Add(m);
                }
            }
            for (int i = 0; curves != null && i < AxisCount; i++) c.Curves[i] = new Curve { Bend = (sbyte)curves[2 + 3 * i], Start = curves[3 + 3 * i], End = curves[4 + 3 * i] };
            return c;
        }

        // ---- Files ------------------------------------------------------

        static Dictionary<string, object> Json(ControlAction a) { return new Dictionary<string, object> { { "sends", a.Sends.ToString() }, { "code", a.Code }, { "when", a.When.ToString() } }; }
        static Dictionary<string, object> SetToJson(ControlAction[] buttons, AxisAction[] axes)
        {
            var b = new Dictionary<string, object>();
            for (int i = 0; i < Count; i++) b[Names[i]] = Json(buttons[i]);
            var x = new Dictionary<string, object>();
            for (int i = 0; i < AxisCount; i++) x[AxisNames[i]] = new Dictionary<string, object> { { "sends", axes[i].Sends.ToString() }, { "a", axes[i].A }, { "b", axes[i].B }, { "level", axes[i].Level } };
            return new Dictionary<string, object> { { "buttons", b }, { "axes", x } };
        }

        public string ToJson()
        {
            var d = SetToJson(Buttons, Axes);
            d["format"] = "mega-jockey-controls"; d["version"] = 2; d["hideJoystick"] = HideJoystick;
            d["second"] = SetToJson(Shifted, ShiftedAxes);
            d["shift"] = Shift < 0 ? "" : Names[Shift]; d["shiftWay"] = ShiftWay.ToString();
            d["mouse"] = MouseSwitch < 0 ? "" : Names[MouseSwitch]; d["mouseWay"] = MouseSwitchWay.ToString();
            d["dials"] = Dials.Cast<Dial>().Select(x => new Dictionary<string, object> { { "way", x.Way.ToString() }, { "up", Json(x.Up) }, { "down", Json(x.Down) } }).ToArray();
            d["macros"] = Macros.Select(m => new Dictionary<string, object> { { "end", m.End.ToString() },
                { "steps", m.Steps.Select(t => new Dictionary<string, object> { { "sends", t.Sends.ToString() }, { "code", t.Code }, { "time", t.Time }, { "hold", t.Hold } }).ToArray() } }).ToArray();
            d["curves"] = Curves.Select(x => new Dictionary<string, object> { { "bend", x.Bend }, { "start", x.Start }, { "end", x.End } }).ToArray();
            return new JavaScriptSerializer().Serialize(d);
        }

        static readonly FormatException OutOfRange = new FormatException("A value in this file is out of range.");
        static int CheckedCode(Sends sends, object value, int macros)
        {
            int code = Lights.Int(value, 0, 255);
            if (sends == Sends.Joystick && (code < 1 || code > Count) || sends == Sends.Key && KeyIndex(code) < 0 || sends == Sends.Gamepad && code >= PadButtons.Length ||
                sends == Sends.Mouse && code >= MouseButtons.Length || sends == Sends.Macro && code >= macros) throw OutOfRange;
            return code;
        }
        static ControlAction ActionFrom(object from, int macros, bool second = false)
        {
            var v = (Dictionary<string, object>)from;
            var sends = Lights.Enum<Sends>(v["sends"]);
            if (sends == Sends.Same && !second) throw OutOfRange;
            return new ControlAction(sends, CheckedCode(sends, v["code"], macros), Lights.Enum<When>(v["when"]));
        }
        static int Named(object name)
        {
            if ((string)name == "") return -1;
            int i = Index((string)name == "Main Weapon trigger" ? "Main Weapon" : (string)name); // its name in early versions
            if (i < 0) throw new FormatException("Unknown control \"" + name + "\".");
            return i;
        }
        static void SetFrom(object from, ControlAction[] buttons, AxisAction[] axes, int macros, bool second)
        {
            var d = (Dictionary<string, object>)from;
            foreach (var e in (Dictionary<string, object>)d["buttons"])
            {
                int i = Named(e.Key);
                if (i < 0) throw OutOfRange;
                buttons[i] = ActionFrom(e.Value, macros, second);
            }
            foreach (var e in (Dictionary<string, object>)d["axes"])
            {
                var v = (Dictionary<string, object>)e.Value;
                int i = Array.IndexOf(AxisNames, e.Key);
                if (i < 0) throw new FormatException("Unknown control \"" + e.Key + "\".");
                var a = new AxisAction(Lights.Enum<Sends>(v["sends"]), Lights.Int(v["a"], 0, 255), Lights.Int(v["b"], 0, 255), Lights.Int(v["level"], second ? 0 : 1, 100));
                if (a.Sends == Sends.Macro || a.Sends == Sends.Same && !second ||
                    a.Sends == Sends.Gamepad && (a.A >= PadAxes.Length || a.B > 1) ||
                    a.Sends == Sends.Mouse && (a.A >= MouseAxes.Length || a.B > 5 || a.Way == MouseWay.Place && a.A > 1 || a.Level < 1) ||
                    a.Sends == Sends.Key && (a.A != 0 && KeyIndex(a.A) < 0 || a.B != 0 && KeyIndex(a.B) < 0 || a.Level < 5 || a.Level > 95))
                    throw OutOfRange;
                axes[i] = a;
            }
        }

        public static Controls FromJson(string text)
        {
            try
            {
                var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
                if (d == null || !"mega-jockey-controls".Equals(d["format"])) throw new FormatException("This is not a controls file.");
                int version = Convert.ToInt32(d["version"]);
                if (version < 1 || version > 2) throw new FormatException("This file was made by a newer version of this program.");
                var c = new Controls { HideJoystick = (bool)d["hideJoystick"] };
                if (version > 1)
                {
                    foreach (Dictionary<string, object> m in (object[])d["macros"])
                    {
                        var macro = new Macro { End = Lights.Enum<MacroEnd>(m["end"]) };
                        foreach (Dictionary<string, object> t in (object[])m["steps"])
                        {
                            var sends = Lights.Enum<Sends>(t["sends"]);
                            if (sends == Sends.Macro || sends == Sends.Same) throw OutOfRange;
                            macro.Steps.Add(new MacroStep(sends, CheckedCode(sends, t["code"], 0), Lights.Int(t["time"], 0, 255), (bool)t["hold"]));
                        }
                        c.Macros.Add(macro);
                    }
                    if (c.Macros.Count > MaxMacros || c.MacroSteps > MaxMacroSteps) throw new FormatException("This file has more macros than the driver can hold.");
                    SetFrom(d["second"], c.Shifted, c.ShiftedAxes, c.Macros.Count, true);
                    c.Shift = Named(d["shift"]); c.ShiftWay = Lights.Enum<PutOn>(d["shiftWay"]);
                    c.MouseSwitch = Named(d["mouse"]); c.MouseSwitchWay = Lights.Enum<PutOn>(d["mouseWay"]);
                    var dials = (object[])d["dials"]; var curves = (object[])d["curves"];
                    if (dials.Length != 4 || curves.Length != AxisCount) throw OutOfRange;
                    for (int i = 0; i < 4; i++)
                    {
                        var x = (Dictionary<string, object>)dials[i];
                        c.Dials[i / 2, i % 2] = new Dial { Way = Lights.Enum<DialWay>(x["way"]), Up = ActionFrom(x["up"], c.Macros.Count), Down = ActionFrom(x["down"], c.Macros.Count) };
                        if (i < 2 && c.Dials[0, i].Way == DialWay.Same) throw OutOfRange;
                    }
                    for (int i = 0; i < AxisCount; i++)
                    {
                        var x = (Dictionary<string, object>)curves[i];
                        c.Curves[i] = new Curve { Bend = Lights.Int(x["bend"], -100, 100), Start = Lights.Int(x["start"], 0, 50), End = Lights.Int(x["end"], 50, 100) };
                        if (c.Curves[i].Start >= c.Curves[i].End) throw OutOfRange;
                    }
                }
                SetFrom(d, c.Buttons, c.Axes, c.Macros.Count, false);
                return c;
            }
            catch (FormatException) { throw; }
            catch (Exception) { throw new FormatException("This controls file is damaged or incomplete."); }
        }
    }
}
