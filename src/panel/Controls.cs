using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Input;

namespace MegaJockey
{
    enum Sends { Joystick, Nothing, Key, Gamepad }
    enum When { WhileOn, TapOn, TapBoth }

    class ControlAction
    {
        public Sends Sends;
        public When When;
        public int Code;            // joystick button 1..62, HID key usage, or index into PadButtons
        public ControlAction(Sends sends, int code, When when = When.WhileOn) { Sends = sends; Code = code; When = when; }
    }

    class AxisAction
    {
        public Sends Sends;
        public int A, B;            // keys for the low and high end (0 = none), or index into PadAxes and 1 = reversed
        public int Level = 50;      // keys: percent of the way before they count
        public AxisAction(Sends sends, int a = 0, int b = 0, int level = 50) { Sends = sends; A = a; B = b; Level = level; }
    }

    class KeyName
    {
        public readonly int Usage; public readonly string Name; public readonly Key Key;
        public KeyName(int usage, string name, Key key) { Usage = usage; Name = name; Key = key; }
    }

    /// <summary>What each control sends to Windows: report 8 in docs/HID.md.</summary>
    class Controls
    {
        public const int Count = 62, AxisCount = 8, ReportLength = 159;

        /// <summary>Everything that is on or off, in the driver's order; also the joystick button order.</summary>
        public static readonly string[] Names =
            new[] { "Main Weapon", "Fire", "Lock On" }.Concat(Lights.ButtonNames)
            .Concat(new[] { "Sight Change", "Filter Control switch", "Oxygen Supply switch", "Fuel Flow Rate switch", "Buffer Material switch", "VT Location switch",
                "Gear R", "Gear N", "Gear 1", "Gear 2", "Gear 3", "Gear 4", "Gear 5" })
            .Concat(Enumerable.Range(0, 16).Select(i => "Tuner " + i)).ToArray();
        public const int FirstSwitch = 34, FirstGear = 39, FirstTuner = 46;

        public static readonly string[] AxisNames = {
            "Aiming lever left/right", "Aiming lever up/down", "Rotation lever", "Sight stick left/right", "Sight stick up/down", "Left pedal", "Middle pedal", "Right pedal" };
        public const int FirstPedal = 5;
        public const int DPadUp = 11, DPadRight = 14, LeftTrigger = 15;

        public static readonly string[] PadButtons = { "A", "B", "X", "Y", "LB", "RB", "Back", "Start", "Left stick click", "Right stick click", "Guide",
            "D-pad up", "D-pad down", "D-pad left", "D-pad right", "Left trigger", "Right trigger" };
        public static readonly string[] PadAxes = { "Left stick X", "Left stick Y", "Right stick X", "Right stick Y", "Left trigger", "Right trigger" };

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

        public static int Index(string name) { return Array.IndexOf(Names, name); }

        public static readonly string[] PresetNames = { "Joystick", "Joystick, gears and tuner off", "Xbox controller" };
        public static Controls Preset(string name)
        {
            var c = new Controls();
            if (name == "Joystick") return c;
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

        public Controls Clone() { return Decode(Encode()); }
        public bool Same(Controls o) { return Encode().SequenceEqual(o.Encode()); }

        public bool Any(Sends s) { return Buttons.Any(b => b.Sends == s) || Axes.Any(a => a.Sends == s); }
        /// <summary>What appears in Windows with these controls.</summary>
        public string Devices()
        {
            var d = new List<string>();
            if (!HideJoystick) d.Add("a joystick");
            if (Any(Sends.Gamepad)) d.Add("an Xbox controller");
            if (Any(Sends.Key)) d.Add("a keyboard");
            return d.Count == 0 ? "nothing" : d.Count == 1 ? d[0] : string.Join(", ", d.Take(d.Count - 1)) + " and " + d.Last();
        }

        public string Describe(int i)
        {
            var b = Buttons[i];
            string tap = b.When == When.WhileOn || b.Sends == Sends.Nothing ? "" : b.When == When.TapOn ? " (tap)" : " (2 taps)";
            switch (b.Sends)
            {
                case Sends.Joystick: return "Button " + b.Code + tap;
                case Sends.Key: return KeyText(b.Code) + tap;
                case Sends.Gamepad: return "Pad " + PadButtons[b.Code] + tap;
                default: return "–";
            }
        }
        public string DescribeAxis(int i)
        {
            var a = Axes[i];
            switch (a.Sends)
            {
                case Sends.Joystick: return "Axis";
                case Sends.Key: return i >= FirstPedal ? KeyOrNone(a.B) : KeyOrNone(a.A) + " / " + KeyOrNone(a.B);
                case Sends.Gamepad: return "Pad " + PadAxes[a.A] + (a.B != 0 ? " (rev.)" : "");
                default: return "–";
            }
        }
        static string KeyOrNone(int usage) { return usage == 0 ? "–" : KeyText(usage); }

        public byte[] Encode()
        {
            var b = new byte[ReportLength];
            b[0] = 8; b[1] = 1; b[2] = (byte)(HideJoystick ? 1 : 0);
            for (int i = 0; i < Count; i++) { b[3 + 2 * i] = (byte)((int)Buttons[i].Sends | (int)Buttons[i].When << 4); b[4 + 2 * i] = (byte)Buttons[i].Code; }
            for (int i = 0; i < AxisCount; i++)
            {
                int at = 3 + 2 * Count + 4 * i;
                b[at] = (byte)Axes[i].Sends; b[at + 1] = (byte)Axes[i].A; b[at + 2] = (byte)Axes[i].B; b[at + 3] = (byte)Axes[i].Level;
            }
            return b;
        }

        public static Controls Decode(byte[] b)
        {
            var c = new Controls { HideJoystick = (b[2] & 1) != 0 };
            for (int i = 0; i < Count; i++) c.Buttons[i] = new ControlAction((Sends)(b[3 + 2 * i] & 15), b[4 + 2 * i], (When)(b[3 + 2 * i] >> 4));
            for (int i = 0; i < AxisCount; i++) { int at = 3 + 2 * Count + 4 * i; c.Axes[i] = new AxisAction((Sends)b[at], b[at + 1], b[at + 2], b[at + 3]); }
            return c;
        }

        // ---- Files ------------------------------------------------------

        public string ToJson()
        {
            var buttons = new Dictionary<string, object>();
            for (int i = 0; i < Count; i++) buttons[Names[i]] = new Dictionary<string, object> {
                { "sends", Buttons[i].Sends.ToString() }, { "code", Buttons[i].Code }, { "when", Buttons[i].When.ToString() } };
            var axes = new Dictionary<string, object>();
            for (int i = 0; i < AxisCount; i++) axes[AxisNames[i]] = new Dictionary<string, object> {
                { "sends", Axes[i].Sends.ToString() }, { "a", Axes[i].A }, { "b", Axes[i].B }, { "level", Axes[i].Level } };
            return new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                { "format", "mega-jockey-controls" }, { "version", 1 }, { "hideJoystick", HideJoystick }, { "buttons", buttons }, { "axes", axes } });
        }

        public static Controls FromJson(string text)
        {
            try
            {
                var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
                if (d == null || !"mega-jockey-controls".Equals(d["format"])) throw new FormatException("This is not a controls file.");
                if (Convert.ToInt32(d["version"]) != 1) throw new FormatException("This file was made by a newer version of this program.");
                var c = new Controls { HideJoystick = (bool)d["hideJoystick"] };
                foreach (var e in (Dictionary<string, object>)d["buttons"])
                {
                    var v = (Dictionary<string, object>)e.Value;
                    int i = Index(e.Key == "Main Weapon trigger" ? "Main Weapon" : e.Key); // its name in early versions
                    if (i < 0) throw new FormatException("Unknown control \"" + e.Key + "\".");
                    var sends = Lights.Enum<Sends>(v["sends"]);
                    int code = Lights.Int(v["code"], 0, 255);
                    if (sends == Sends.Joystick && (code < 1 || code > Count) || sends == Sends.Key && KeyIndex(code) < 0 || sends == Sends.Gamepad && code >= PadButtons.Length)
                        throw new FormatException("A value in this file is out of range.");
                    c.Buttons[i] = new ControlAction(sends, code, Lights.Enum<When>(v["when"]));
                }
                foreach (var e in (Dictionary<string, object>)d["axes"])
                {
                    var v = (Dictionary<string, object>)e.Value;
                    int i = Array.IndexOf(AxisNames, e.Key);
                    if (i < 0) throw new FormatException("Unknown control \"" + e.Key + "\".");
                    var a = new AxisAction(Lights.Enum<Sends>(v["sends"]), Lights.Int(v["a"], 0, 255), Lights.Int(v["b"], 0, 255), Lights.Int(v["level"], 5, 95));
                    if (a.Sends == Sends.Gamepad && (a.A >= PadAxes.Length || a.B > 1) ||
                        a.Sends == Sends.Key && (a.A != 0 && KeyIndex(a.A) < 0 || a.B != 0 && KeyIndex(a.B) < 0))
                        throw new FormatException("A value in this file is out of range.");
                    c.Axes[i] = a;
                }
                return c;
            }
            catch (FormatException) { throw; }
            catch (Exception) { throw new FormatException("This controls file is damaged or incomplete."); }
        }
    }
}
