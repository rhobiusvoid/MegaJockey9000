using System;
using System.Threading;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MegaJockey
{
    /// <summary>Tests for the panel program that need no controller. With a file name
    /// as argument, also draws the window to it.</summary>
    static class PanelTests
    {
        static int checks, fails;
        static uint reports;
        static void Check(bool ok, string what = "") { checks++; if (!ok) { fails++; Console.WriteLine("FAIL " + what); } }
        static void Rejects(string json, string what)
        {
            try { Lights.FromJson(json); Check(false, "accepted " + what); }
            catch (FormatException) { Check(true, what); }
        }
        static T Get<T>(MainWindow w, string name) where T : class { return (T)w.Window.FindName(name); }

        [STAThread]
        static int Main(string[] args)
        {
            Say.Use("ja"); Say.Echo = true; Say.Missing = new System.Collections.Generic.HashSet<string>(); // still in English, but everything is looked up
            foreach (var name in Lights.PresetNames)
            {
                var l = Lights.Preset(name);
                Check(Lights.Decode(l.EncodeSettings(0), l.EncodeProfile(0)).Same(l), "reports: " + name);
                Check(Lights.FromJson(l.ToJson()).Same(l), "file: " + name);
                Check(Lights.PresetNames.Count(n => Lights.Preset(n).Same(l)) == 1, "distinct: " + name);
            }
            // The driver's defaults, as sbc_profile_encode() writes them.
            Check(BitConverter.ToString(Lights.Game().EncodeProfile(0)).Replace("-", "").StartsWith("0600401020040000080004000100080005000100" + "0A020004030003000600" + "050005") && Lights.Game().EncodeProfile(0).Skip(45).Take(7).SequenceEqual(new byte[] { 0, 15, 16, 0, 0, 0, 0 }), "game preset matches the driver");

            var good = Lights.Game().ToJson();
            Rejects("", "empty"); Rejects("{}", "no format"); Rejects("[1]", "array"); Rejects("not json", "text");
            Rejects(good.Replace("\"version\":3", "\"version\":4"), "newer version");
            Rejects(good.Replace("\"pressed\":15", "\"pressed\":16"), "brightness 16");
            Rejects(good.Replace("\"attack\":64", "\"attack\":0"), "attack 0");
            Rejects(good.Replace("\"attack\":64", "\"attack\":\"64\""), "attack as text");
            Rejects(good.Replace("\"mode\":\"Effects\"", "\"mode\":\"7\""), "numeric mode");
            Rejects(good.Replace("\"restart\":\"Eject\"", "\"restart\":\"Horn\""), "unknown button");
            Rejects(good.Replace("\"type\":\"Glow\"", "\"type\":\"Flash\",\"x\":0").Replace("\"x\":0,\"time\":3", "\"time\":1"), "flash too short");
            var many = Lights.Game(); while (many.Steps.Count < 13) many.Steps.Add(new Step(StepType.Pause, 0, 1));
            Rejects(many.ToJson(), "13 steps");

            Rejects(good.Replace("\"follows\":\"\"", "\"follows\":\"Horn\""), "following an unknown control");
            var old = Lights.FromJson("{\"format\":\"mega-jockey-lights\",\"version\":1,\"mode\":\"Effects\",\"pressed\":15,\"idle\":0,\"gear\":2,\"startup\":true,\"attack\":48,\"release\":16,\"pulse\":32,\"restart\":\"Eject\",\"idleMinutes\":0,\"idleEffect\":\"Nothing\",\"steps\":[{\"type\":\"Wave\",\"time\":0}],\"buttons\":{\"F1\":{\"does\":\"Pulse\",\"brightness\":9}}}");
            Check(old.Gear == 2 && old.Steps[0].Time == 1 && old.Buttons[19].Does == Does.Pulse && old.Buttons[19].Brightness == 9 && old.Buttons[19].Dim == -1, "files from 0.3 open");
            var linked = Lights.Preset("Switches on Comm");
            Check(Controls.Names[linked.Buttons[25].Follows] == "Filter Control switch" && Controls.Names[linked.Buttons[29].Follows] == "VT Location switch", "switches on Comm");
            var dim = Lights.Game(); Check(!dim.Flickers(0)); dim.Buttons[0].Brightness = 1; Check(dim.Flickers(0)); dim.Buttons[0].Brightness = 15; dim.IdleLevel = 1; Check(dim.Flickers(0)); dim.Buttons[0].Dim = 0; Check(!dim.Flickers(0), "flicker warning");
            foreach (var n in Lights.PresetNames) { var p = Lights.Preset(n); Check(!Enumerable.Range(0, 30).Any(p.Flickers), "preset does not flicker: " + n); }

            // Never too many at once: the panel picks the same lamps as the driver, see test_sbc.c
            Func<ulong, int> count = v => Enumerable.Range(0, 64).Count(i => (v >> i & 1) != 0);
            Check(Lights.Fit((1UL << 38) - 1) == 0x362CD93264UL && Lights.Fit(0) == 0 && count(Lights.Fit(0xFFUL << 2)) == 6 && Lights.Fit(0x3FUL << 2) == 0x3FUL << 2, "as many as the driver lights");
            foreach (var n in Lights.PresetNames) { var p = Lights.Preset(n); Check(Lights.Fit(p.AlwaysOn()) == p.AlwaysOn(), "preset does not ask for too many: " + n); Check(p.Steps.All(x => x.Time <= Lights.Longest(x.Type)), "nor for too long: " + n); }
            var turns = Lights.Turns((1UL << 38) - 1); Check(turns.Length == 3 && turns.All(t => Lights.Fit(t) == (t & ~(1UL << 30))) && turns.Aggregate((a, b) => a | b) == (1UL << 38) - 1, "every light gets its turn"); Check(Lights.Turns(7).Single() == 7, "a few need none");
            var glowing = Lights.Game(); foreach (var b in glowing.Buttons) { b.Does = Does.Steady; b.Brightness = 1; } Check(count(glowing.AlwaysOn()) == 31, "steady lights count, however dim");
            foreach (var b in glowing.Buttons) b.Does = Does.Flare; glowing.IdleLevel = 0; Check(count(glowing.AlwaysOn()) == 1, "those that wait for a press do not"); glowing.Mode = Mode.Off; Check(glowing.AlwaysOn() == 0);

            // Controls
            Check(Controls.Names.Length == Controls.Count && Controls.Names.Distinct().Count() == Controls.Count && Controls.Names[27] == "Magazine Change" && Controls.Names[45] == "Gear 5" && Controls.Names[61] == "Tuner 15", "control names");
            Check(Controls.Keys.Select(k => k.Usage).Distinct().Count() == Controls.Keys.Count && Controls.Keys.All(k => k.Usage >= 0x04 && k.Usage <= 0x73 || k.Usage >= 0xE0 && k.Usage <= 0xE7), "keys are ones the driver takes");
            foreach (var name in Controls.PresetNames)
            {
                var c = Controls.Preset(name);
                Check(c.Clone().Same(c) && Controls.FromJson(c.ToJson()).Same(c) && c.Encode().Length == Controls.ReportLength, "controls: " + name);
            }
            // Everything 0.5 added, through the reports and through a file; byte places as in sbc.h
            var full = Controls.Preset("Joystick with mouse");
            full.Curves[3].Bend = 60; full.Shift = Controls.Index("Comm 5"); full.ShiftWay = PutOn.EachPress;
            full.Macros.Add(new Macro { End = MacroEnd.Hold, Steps = { new MacroStep(Sends.Key, 0xE0, 2, true), new MacroStep(Sends.Key, 0x06, 4) } }); full.Macros.Add(new Macro()); full.Macros.Add(new Macro { Steps = { new MacroStep(Sends.Nothing, 0, 255), new MacroStep(Sends.Gamepad, 3, 1) } });
            full.Shifted[1] = new ControlAction(Sends.Macro, 2, When.TapOn); full.ShiftedAxes[2] = new AxisAction(Sends.Mouse, 0, 5, 70); full.Curves[7] = new Curve { Bend = -40, Start = 10, End = 90 };
            Check(full.Clone().Same(full) && Controls.FromJson(full.ToJson()).Same(full), "all of 0.5 kept");
            var parts2 = full.EncodeAll().ToList(); byte[] layer = parts2[2], mac = parts2[1], cur = parts2[0];
            Check(string.Join(" ", parts2.Select(b => b[0] + ":" + b.Length + ":" + b[1])) == "15:26:1 12:250:16 11:182:16 8:159:1", "reports in order");
            Check(layer[2] == 33 && layer[3] == 1 && layer[4] == 39 && layer[5] == 0 && layer[6] == 0 && layer[11] == 1 && layer[12] == 4 && layer[13] == 6 && layer[14] == 4 && layer[15] == 5 && layer[16] == 2 && layer[26] == 6 && layer[28] == 0x15 && layer[29] == 2 && layer[150 + 8] == 4 && layer[150 + 10] == 5 && layer[150 + 11] == 70, "second set");
            Check(mac[2] == 2 && mac[3] == 2 && mac[4] == 0 && mac[6] == 2 && mac.Skip(34).Take(12).SequenceEqual(new byte[] { 0x12, 0xE0, 2, 2, 6, 4, 1, 0, 255, 3, 3, 1 }), "macros");
            var lever = Controls.Preset("Joystick with mouse"); Check(lever.MouseSwitch == Controls.Index("VT Location switch") && Enumerable.Range(0, 8).All(i => (lever.Axes[i].Sends == Sends.Mouse) == (i < 2)) && lever.Axes[0].Way == MouseWay.Follow && lever.Axes[1].A == 1, "the aiming lever moves the mouse");
            Check(cur[2 + 21] == 216 && cur[3 + 21] == 10 && cur[4 + 21] == 90 && cur[2 + 9] == 60, "curves");
            Check(full.Devices() == "a joystick, an Xbox controller, a keyboard and a mouse".Replace("a keyboard and ", "") || full.Devices() == "a joystick, an Xbox controller and a mouse", "only what is used: " + full.Devices());
            Check(full.MacroName(0) == "Left Ctrl + C" && full.MacroName(1) == "Macro 2 (empty)" && full.MacroName(2) == "Pad Y", "macros named by what they do");
            full.RemoveMacro(0); Check(full.Shifted[1].Code == 1 && full.Macros.Count == 2, "removing one moves the others up"); full.RemoveMacro(1); Check(full.Shifted[1].Sends == Sends.Nothing, "and lets go of what used it");
            var odd = Controls.Preset("Joystick with mouse"); odd.Curves[3].Bend = 60; odd.Axes[3] = new AxisAction(Sends.Mouse, 0, 0, 35);
            foreach (var bad in new[] { "\"bend\":60|\"bend\":101", "\"way\":\"Moves\"|\"way\":\"Same\"", "\"mouse\":\"VT Location switch\"|\"mouse\":\"Horn\"", "\"version\":2|\"version\":3", "\"level\":35|\"level\":101", "\"code\":6|\"code\":9" })
                try { string was = odd.ToJson(), now = was.Replace(bad.Split('|')[0], bad.Split('|')[1]); Check(was != now, "changes something: " + bad); Controls.FromJson(now); if (!bad.Contains("code\":6")) Check(false, "accepted " + bad); } catch (FormatException) { Check(true); }
            // Files from before there was a second set
            var v1 = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string, object>>(Controls.Preset("Xbox controller").ToJson());
            foreach (var n in new[] { "second", "shift", "shiftWay", "mouse", "mouseWay", "dials", "macros", "curves" }) v1.Remove(n); v1["version"] = 1;
            Check(Controls.FromJson(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(v1)).Same(Controls.Preset("Xbox controller")), "controls files from 0.4 open");
            foreach (int k in new[] { -100, -50, 0, 50, 100 }) { var c = new Curve { Bend = k }; Check(c.At(0) == 0 && Math.Abs(c.At(1) - 1) < 1e-9 && (k == 0 ? Math.Abs(c.At(0.4) - 0.4) < 1e-9 : (c.At(0.4) < 0.4) == (k > 0)), "curve " + k); }
            // The light show
            var show2 = Lights.Game(); show2.Frames.Add(new Frame { Lamps = 1UL | 1UL << 37, Level = 9, Time = 12, Fade = true }); show2.Frames.Add(new Frame());
            var sb = show2.EncodeShow(1); Check(sb.Length == 255 && sb[0] == 16 && sb[1] == 1 && sb[2] == 2 && sb[3] == 1 && sb[7] == 0x20 && sb[8] == 0x19 && sb[9] == 12, "light show report");
            Check(Lights.Decode(show2.EncodeSettings(0), show2.EncodeProfile(0), sb).Same(show2) && Lights.FromJson(show2.ToJson()).Same(show2), "light show kept"); Rejects(show2.ToJson().Replace("\"Eject\",\"Gear 5\"", "\"Horn\""), "a light that does not exist");
            Check(Lights.FromJson(show2.ToJson().Replace("\"version\":3", "\"version\":2")).Frames.Count == 0, "lights files from 0.4 open");
            var link2 = Lights.Game(); link2.Buttons[0].Follows = 63; Check(link2.EncodeProfile(0)[51] == 64 && Lights.FromJson(link2.ToJson()).Buttons[0].Follows == 63, "a light can show that the mouse is on");

            var xbox = Controls.Preset("Xbox controller");
            Check(xbox.Devices() == "an Xbox controller" && xbox.Buttons.Where(b => b.Sends == Sends.Gamepad).Select(b => b.Code).Distinct().Count() == 15, "Xbox preset uses each button once");
            foreach (var bad in new[] { "{}", "x", Lights.Game().ToJson(), xbox.ToJson().Replace("\"code\":5", "\"code\":17"), xbox.ToJson().Replace("\"level\":50", "\"level\":0"), xbox.ToJson().Replace("\"Fire\"", "\"Horn\"") })
                try { Controls.FromJson(bad); Check(false, "accepted broken controls file " + bad.Substring(0, Math.Min(30, bad.Length))); } catch (FormatException) { Check(true); }

            // The window: every edit reaches the controller, and loading sends nothing.
            var w = new MainWindow();
            var sent = new System.Collections.Generic.List<byte[]>();
            w.Send += sent.Add;
            w.ShowStatus(new Status { State = LinkState.Ready, Version = "0.3" });
            w.ShowLoaded(Lights.Game(), new Controls());
            Check(sent.Count == 0, "loading sends nothing");
            Check(!Get<Button>(w, "SaveController").IsEnabled && (string)Get<ComboBox>(w, "Presets").SelectedItem == "As in the game", "nothing to save after loading");
            Get<ComboBox>(w, "Behaviour").SelectedIndex = Array.IndexOf(new[] { Does.Flare, Does.Toggle, Does.PulseHeld }, Does.PulseHeld);
            Check(sent.Last()[0] == 6 && sent.Last()[45] == (byte)Does.PulseHeld && sent.Last()[46] == 15 && sent.Last()[1] == 0, "behaviour of Eject");
            Get<ComboBox>(w, "Follows").SelectedIndex = 1 + Controls.Index("Gear 5"); Get<ComboBox>(w, "OwnRelease").SelectedIndex = 1; Get<ComboBox>(w, "Dim").SelectedIndex = 4;
            Check(sent.Last()[51] == Controls.Index("Gear 5") + 1 && sent.Last()[49] == 240 && sent.Last()[47] == 3, "linked and fine-tuned");
            Get<ComboBox>(w, "OwnRelease").SelectedIndex = 0; Check(sent.Last()[49] == 0 && Get<ComboBox>(w, "OwnRelease").SelectedIndex == 0, "back to shared speed");
            Check(Get<Button>(w, "SaveController").IsEnabled && Get<ComboBox>(w, "Presets").SelectedIndex == -1, "can be saved");
            Get<Button>(w, "SelectAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Get<Slider>(w, "Brightness").Value = 7;
            Check(Enumerable.Range(0, 30).All(i => sent.Last()[46 + 7 * i] == 7), "brightness of all");
            Get<ListBox>(w, "Steps").SelectedIndex = 0;
            Check(Get<StackPanel>(w, "StepEditor").IsVisible || Get<StackPanel>(w, "StepEditor").Visibility == Visibility.Visible, "step editor opens");
            Get<Button>(w, "StepRight").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(sent.Last()[9] == (byte)StepType.Pause && sent.Last()[12] == (byte)StepType.Press && Get<ListBox>(w, "Steps").SelectedIndex == 1, "step moves later");
            foreach (StepType t in Enum.GetValues(typeof(StepType)))
            {
                Get<ComboBox>(w, "StepKind").SelectedIndex = (int)t;
                var time = Get<Slider>(w, "StepTime");
                foreach (double v in new[] { time.Minimum, time.Maximum }) { time.Value = v; Check(Lights.FromJson(Lights.Decode(new byte[] { 3, 0, 2, 15, 0, 15, 1, 0 }, sent.Last()).ToJson()) != null && sent.Last()[14] == v, "step " + t + " " + v); }
            }
            int before = sent.Count;
            for (int i = 0; i < 8; i++) Get<Button>(w, "StepRemove").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(sent.Last()[8] == 0 && Get<TextBlock>(w, "NoSteps").Visibility == Visibility.Visible, "all steps removed");
            for (int i = 0; i < 14; i++) if (Get<Button>(w, "AddStep").IsEnabled) Get<Button>(w, "AddStep").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(sent.Last()[8] == 12, "twelve steps at most");
            Get<Button>(w, "Revert").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(sent.Last().SequenceEqual(Lights.Game().EncodeProfile(0)), "undo restores what was loaded");
            Get<ComboBox>(w, "Presets").SelectedItem = "Night";
            Get<Button>(w, "SaveController").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(sent.Last()[1] == Lights.Save && sent[sent.Count - 2][1] == Lights.Save, "save flags");
            w.ShowStatus(new Status { State = LinkState.Missing });
            Check(!Get<Button>(w, "SaveController").IsEnabled && !Get<Button>(w, "Play").IsEnabled, "no saving without a controller");

            // Edits made without the controller survive plugging it in.
            Get<ComboBox>(w, "Presets").SelectedItem = "Flashy start";
            sent.Clear();
            w.ShowStatus(new Status { State = LinkState.Ready });
            w.ShowLoaded(Lights.Game(), new Controls());
            Check(sent.Count == 2 && sent[1].SequenceEqual(Lights.Preset("Flashy start").EncodeProfile(0)) && Get<Button>(w, "SaveController").IsEnabled, "offline edits are kept");
            Get<Button>(w, "Revert").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check((string)Get<ComboBox>(w, "Presets").SelectedItem == "As in the game", "and can be undone");
            var steps = Get<ListBox>(w, "Steps");
            var first = steps.Items[0];
            steps.SelectedIndex = 0;
            Check(ReferenceEquals(first, steps.Items[0]), "selecting a step keeps its list item");

            // Idle test and skipping
            sent.Clear();
            Get<Button>(w, "TryIdle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(sent.Last()[1] == Lights.IdleNow && sent.Last()[7] == (byte)Idle.Dark, "try idle lights");
            w.ShowStatus(new Status { State = LinkState.Ready, Step = 0 });
            Check(Get<Border>(w, "Waiting").Visibility == Visibility.Visible && Get<TextBlock>(w, "WaitingText").Text.Contains("Cockpit Hatch"), "says what start-up waits for");
            Get<Button>(w, "SkipStartup").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(sent.Last()[1] == Lights.Skip, "skip");
            w.ShowStatus(new Status { State = LinkState.Ready }); Check(Get<Border>(w, "Waiting").Visibility == Visibility.Collapsed, "and stops saying so");
            Get<Button>(w, "Revert").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // What the lights show, with one tick
            sent.Clear(); Get<CheckBox>(w, "ShowAim").IsChecked = true; Get<CheckBox>(w, "ShowAim").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Func<string, int> followed = n => sent.Last()[45 + 7 * Array.IndexOf(Lights.ButtonNames, n) + 6];
            Check(followed("F1") == 65 && followed("Tank Detach") == 66 && followed("Override") == 69 && followed("Manipulator") == 70 && followed("Line Color Change") == 73 && followed("Comm 1") == 0, "the aiming lever on nine buttons");
            Get<CheckBox>(w, "ShowSwitches").IsChecked = true; Get<CheckBox>(w, "ShowSwitches").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Check(followed("Comm 5") == Controls.Index("VT Location switch") + 1 && followed("F1") == 65, "together with the switches");
            { var both = Lights.Decode(sent.Last(m => m[0] == 3), sent.Last(m => m[0] == 6)); Check(both.ShowsAim && both.ShowsSwitches && Lights.FromJson(both.ToJson()).Same(both), "read back, also from a file"); both.ShowAim(false); Check(both.Same(Lights.Preset("Switches on Comm")), "and off again"); }
            // How they show it: from dim to bright, and the middle one for a while
            Func<byte[]> set3 = () => sent.Last(m => m[0] == 3); Check(set3().Length == 17 && set3()[16] == 16 && set3()[13] == 2 && set3()[14] == 50 && set3()[15] == 3 && Get<StackPanel>(w, "AimBox").Visibility == Visibility.Visible, "starts at 2, off after 3 seconds");
            Get<Slider>(w, "AimStart").Value = 4; Get<Slider>(w, "AimBend").Value = -30; Get<ComboBox>(w, "AimRest").SelectedItem = "For as long as it is there"; Check(set3()[13] == 4 && set3()[14] == 226 && set3()[15] == 255 && Get<TextBlock>(w, "AimBendText").Text == "30% quicker", "changed");
            Get<Slider>(w, "AimDead").Value = 25; Check(set3()[16] == 26 && Get<TextBlock>(w, "AimDeadText").Text == "25%" && !sent.Any(m => m[0] == 4), "their own dead zone, not the one games have"); Check(Lights.Decode(set3(), sent.Last(m => m[0] == 6)).AimDead == 25 && Lights.FromJson(Lights.Decode(set3(), sent.Last(m => m[0] == 6)).ToJson()).AimDead == 25, "kept"); Get<Slider>(w, "AimDead").Value = 15;
            { var l = Lights.Decode(set3(), sent.Last(m => m[0] == 6)); Check(l.AimStart == 4 && l.AimBend == -30 && l.AimRest == 255 && Lights.FromJson(l.ToJson()).Same(l), "read back, also from a file");
              Check(Lights.Preset("Night").WithOwnOf(l).AimStart == 4 && l.Clone().WithOwnOf(Lights.Game()).AimStart == 4, "a preset keeps the curve, a file brings its own");
              foreach (var bad in new[] { "\"aimStart\":4|\"aimStart\":16", "\"aimBend\":-30|\"aimBend\":-101", "\"aimRest\":255|\"aimRest\":61", "\"aimDead\":15|\"aimDead\":51" }) { string was = l.ToJson(), now = was.Replace(bad.Split('|')[0], bad.Split('|')[1]); bool refused = false; try { Lights.FromJson(now); } catch (FormatException) { refused = true; } Check(was != now && refused, "rejects " + bad.Split('|')[1]); }
              var older = Lights.FromJson(l.ToJson().Replace("\"aimStart\":4,\"aimBend\":-30,\"aimRest\":255,\"aimDead\":15,", "")); Check(older.AimStart == 2 && older.AimBend == 50 && older.AimRest == 3, "files from before 0.7"); Check(Lights.Decode(new byte[] { 3, 0, 2, 15, 0, 15, 1, 0 }, sent.Last(m => m[0] == 6)).AimStart == 2, "and drivers");
              l.AimStart = 2; l.AimBend = 50; Check(l.AimLevel(0) == 0 && l.AimLevel(0.001) >= 2 && l.AimLevel(0.001) < 2.1 && l.AimLevel(0.5) > 5 && l.AimLevel(0.5) < 7 && l.AimLevel(1) == 15, "gradual"); }
            w.ShowStatus(new Status { State = LinkState.Ready, Raw = new[] { 0xFFC0, 0x8000, 0x8000, 0x8000, 0x8000, 0, 0, 0 } }); Check(Canvas.GetLeft(Get<Canvas>(w, "AimGraph").Children.OfType<System.Windows.Shapes.Ellipse>().Single()) > 280, "the dot follows the lever"); w.ShowStatus(new Status { State = LinkState.Ready });
            { var c = new Calibration(); var at = new Func<int, int, double>((x, d) => c.Lean(new[] { x, 0x8000 }, d)); Check(at(0x8000 + 0x1300, 15) == 0 && at(0x8000 + 0x1900, 15) > 0 && at(0x8000 - 0x1900, 0) > 0.18 && at(0, 50) == 1 && at(0xFFC0, 30) == 1 && at(0x8000 + 0x3F00, 50) == 0, "lean"); }
            Check(Lights.AimButtons.Distinct().Count() == 9 && Controls.Linkable.Length == 73 && Controls.Linkable[Controls.FirstAim + 4] == "Aiming lever at rest", "nine ways"); Get<Button>(w, "Revert").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(Get<CheckBox>(w, "ShowAim").IsChecked == false, "undone");

            // Controls page: edits wait for Save
            Get<RadioButton>(w, "ControlsPage").IsChecked = true;
            Check((string)Get<ComboBox>(w, "Presets").SelectedItem == "Joystick", "controls presets");
            sent.Clear();
            var list = Get<ListBox>(w, "ControlList");
            Action<string> pick = n => { list.UnselectAll(); foreach (ListBoxItem i in list.Items) if (n.Equals(i.ToolTip)) i.IsSelected = true; };
            pick("Fire"); Get<ComboBox>(w, "Sends").SelectedIndex = (int)Sends.Key; Get<ComboBox>(w, "Code").SelectedItem = "Enter";
            pick("Gear 3"); Get<ComboBox>(w, "Sends").SelectedIndex = (int)Sends.Gamepad; Check(Get<ComboBox>(w, "When").SelectedIndex == (int)When.TapOn, "gears tap by default");
            pick("Rotation lever"); Get<ComboBox>(w, "Sends").SelectedIndex = (int)Sends.Key; Get<ComboBox>(w, "LowKey").SelectedItem = "A"; Get<ComboBox>(w, "HighKey").SelectedItem = "D"; Get<Slider>(w, "KeyLevel").Value = 30;
            Check(sent.Count == 0 && Get<Button>(w, "SaveController").IsEnabled, "nothing sent before saving");
            Get<Button>(w, "SaveController").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var map = sent.Last();
            Check(map[0] == 8 && map[3 + 2] == 2 && map[4 + 2] == 0x28 && map[3 + 2 * 43] == 0x13 && map[127 + 8] == 2 && map[127 + 9] == 0x04 && map[127 + 10] == 0x07 && map[127 + 11] == 30, "controls saved");
            Check(!Get<Button>(w, "SaveController").IsEnabled && Get<TextBlock>(w, "DevicesText").Text.Contains("joystick, an Xbox controller and a keyboard"), "devices named");
            Check(Get<TextBlock>(w, "DevicesText").Text.Contains("second time"), "a built-in gamepad is listed twice"); w.ShowStatus(new Status { State = LinkState.Ready, SeparatePad = true }); Check(!Get<TextBlock>(w, "DevicesText").Text.Contains("second time"), "a separate one is not"); w.ShowStatus(new Status { State = LinkState.Ready });
            pick("Fire"); Get<ComboBox>(w, "Sends").SelectedIndex = (int)Sends.Joystick; Get<Button>(w, "Revert").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Get<ComboBox>(w, "Sends").SelectedIndex == (int)Sends.Key, "undo on the controls page");
            Get<CheckBox>(w, "SelectPressed").IsChecked = true;
            w.ShowStatus(new Status { State = LinkState.Ready, Controls = 1UL << 46 }); w.ShowStatus(new Status { State = LinkState.Ready, Controls = 1UL << 46 | 1UL << 28 });
            Check(Get<TextBlock>(w, "ControlTitle").Text == "Comm 1", "selects what is pressed");
            Get<CheckBox>(w, "SelectPressed").IsChecked = false;

            // Pictures
            Action<string> click = n => Get<Button>(w, n).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Func<string, string, System.Windows.Controls.Primitives.ToggleButton> part = (canvas, tip) => Get<Canvas>(w, canvas).Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().First(b => ((string)b.ToolTip).StartsWith(tip));
            Action<string, string> tap = (canvas, tip) => { for (int i = 0; i < 200 && System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None; i++) { Thread.Sleep(25); w.Window.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle); } /* somebody is typing: Ctrl and Shift pick several */ var b = part(canvas, tip); b.IsChecked = true; b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); };
            Check(Controls.FromJson(new Controls().ToJson().Replace("\"Main Weapon\"", "\"Main Weapon trigger\"")).Same(new Controls()), "controls files with the old name open");
            Check(Get<Canvas>(w, "Mega").Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Count() == 70, "every control is in the picture");
            Get<ComboBox>(w, "Presets").SelectedItem = "Xbox controller";
            Check(Get<Border>(w, "XboxBox").Visibility == Visibility.Visible && Get<Border>(w, "MegaBox").Visibility == Visibility.Collapsed, "Xbox preset shows the Xbox controller");
            tap("Xbox", "RB"); Check(Get<TextBlock>(w, "ControlTitle").Text == "Main Weapon", "RB leads to its control");
            tap("Xbox", "D-pad up"); Check(Get<TextBlock>(w, "ControlNote").Text.Contains("D-pad"), "D-pad note");
            Get<ComboBox>(w, "Presets").SelectedItem = "Joystick, gears and tuner off";
            Check(Get<Border>(w, "MegaBox").Visibility == Visibility.Visible && part("Mega", "Gear 3").ToolTip.ToString().EndsWith("nothing"), "and back, gears crossed out");
            tap("Mega", "Comm 2"); Check(Get<TextBlock>(w, "ControlTitle").Text == "Comm 2" && part("Mega", "Comm 2").IsChecked == true && part("Mega", "Comm 1").IsChecked == false, "clicking the picture selects; keys held: " + System.Windows.Input.Keyboard.Modifiers);
            Get<RadioButton>(w, "XboxView").IsChecked = true; tap("Xbox", "Guide");
            Check(Get<TextBlock>(w, "ControlTitle").Text == "Guide" && Get<StackPanel>(w, "AddBox").Visibility == Visibility.Visible, "an unused part");
            var add = Get<ComboBox>(w, "AddControl"); add.SelectedItem = add.Items.OfType<ComboBoxItem>().First(i => "Chaff".Equals(i.Content));
            Check(Get<TextBlock>(w, "ControlTitle").Text == "Chaff" && Get<ComboBox>(w, "Code").SelectedIndex == 10, "gets a control");
            tap("Xbox", "Left stick X"); add.SelectedItem = add.Items.OfType<ComboBoxItem>().First(i => "Rotation lever".Equals(i.Content)); Check(Get<ComboBox>(w, "Sends").SelectedIndex == (int)Sends.Gamepad && Get<TextBlock>(w, "ControlTitle").Text == "Rotation lever", "a stick gets a lever");
            Func<string, bool> lit = n => ((ListBoxItem)list.Items.OfType<ListBoxItem>().First(i => n.Equals(i.ToolTip))).Tag != null;
            for (int i = 0; i < 40; i++) w.ShowStatus(new Status { State = LinkState.Ready });
            Check(!lit("Rotation lever") && !lit("Sight stick left/right") && !lit("Aiming lever up/down") && !lit("Left pedal"), "nothing lit at rest");
            var turned = new Status { State = LinkState.Ready }; turned.Axes[2] = 0xC000; w.ShowStatus(turned); Check(lit("Rotation lever") && !lit("Sight stick left/right"), "a turned lever is");
            click("Revert");

            // The mouse comes with a switch, macros can be made, gears can count
            Get<ComboBox>(w, "Presets").SelectedItem = "Joystick"; Get<RadioButton>(w, "MegaView").IsChecked = true;
            Action<string, string> choose = (box, item) => { var c = Get<ComboBox>(w, box); Check(c.Items.Contains(item), box + " offers " + item); c.SelectedItem = item; };
            pick("Sight stick left/right"); choose("Sends", "Mouse"); Check(Get<ComboBox>(w, "MouseSwitch").SelectedItem.Equals("VT Location switch") && Get<StackPanel>(w, "MouseBox").Visibility == Visibility.Visible && Get<ComboBox>(w, "Code").SelectedItem.Equals("Left and right"), "a mouse starts with a switch");
            choose("MouseSwitch", "Always on"); pick("Sight stick up/down"); choose("Sends", "Mouse"); Check(Get<ComboBox>(w, "MouseSwitch").SelectedIndex == 0, "which can be taken away for good");
            pick("Aiming lever left/right"); choose("Sends", "Mouse"); Check(Get<ComboBox>(w, "MouseWay").SelectedIndex == 1, "the aiming lever has no spring"); choose("MouseWay", "Each place is a place on the screen"); Check(Get<TextBlock>(w, "MouseSpeedText").Text == "100%", "all of the screen"); choose("Code", "Wheel"); Check(Get<ComboBox>(w, "MouseWay").SelectedIndex == 0, "a wheel has no places");
            choose("MouseSwitch", "Comm 5"); pick("Comm 5"); Check(!Get<ComboBox>(w, "Sends").IsEnabled && Get<TextBlock>(w, "ControlNote").Text.Contains("mouse"), "the switch does nothing else");
            pick("F1"); choose("Sends", "Macro"); Check(Get<StackPanel>(w, "MacroBox").Visibility == Visibility.Visible && Get<ListBox>(w, "MacroSteps").Items.Count == 1, "a first macro");
            Func<string, int, ComboBox> inBox = (host, i) => { var h = Get<StackPanel>(w, host); return i == 0 ? (ComboBox)h.Children[0] : ((DockPanel)h.Children[1]).Children.OfType<ComboBox>().Single(); };
            inBox("MacroPick", 1).SelectedItem = "Left Ctrl"; Get<CheckBox>(w, "MacroHold").IsChecked = true; Get<CheckBox>(w, "MacroHold").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); click("MacroAdd"); inBox("MacroPick", 1).SelectedItem = "S"; Get<Slider>(w, "MacroTime").Value = 9;
            Check((string)Get<ComboBox>(w, "Code").SelectedItem == "1  Left Ctrl + S" && Get<ListBox>(w, "MacroSteps").Items.Count == 2, "macro: " + Get<ComboBox>(w, "Code").SelectedItem);
            pick("F2"); choose("Sends", "Macro"); choose("Code", "New macro…"); Check(((string)Get<ComboBox>(w, "Code").SelectedItem).StartsWith("2  Space"), "a second one"); click("MacroDelete"); Check(Get<ComboBox>(w, "Sends").SelectedItem.Equals("Nothing"), "deleted");
            pick("Gear 2"); choose("DialWay", "Each move sends something"); inBox("DialUp", 0).SelectedItem = "Keyboard key"; inBox("DialUp", 1).SelectedItem = "Page Up"; Check(!Get<ComboBox>(w, "Sends").IsEnabled && ((string)part("Mega", "Gear 4").ToolTip).EndsWith("each move"), "gears by moves");
            Check(Get<StackPanel>(w, "SetBox").Visibility == Visibility.Collapsed, "no second set yet"); choose("Shift", "Lock On"); Get<RadioButton>(w, "SecondSet").IsChecked = true;
            pick("Fire"); Check(Get<ComboBox>(w, "Sends").SelectedItem.Equals("The same as in the first set"), "the second set starts as the first"); choose("Sends", "Keyboard key"); choose("Code", "R");
            Get<RadioButton>(w, "FirstSet").IsChecked = true; Check(Get<ComboBox>(w, "Sends").SelectedItem.Equals("Joystick button"), "and leaves the first alone");
            sent.Clear(); pick("Rotation lever"); Get<Slider>(w, "Bend").Value = 40; Check(sent.Count == 1 && sent[0][0] == 15 && sent[0][1] == 0 && sent[0][8] == 40, "a curve can be felt at once");
            click("SaveController"); var all05 = sent.Where(m => m[0] != 3 && m[0] != 6 && m[0] != 4).Skip(1).ToList();
            Check(string.Join(" ", all05.Select(m => m[0].ToString())) == "15 12 11 8" && all05[3][3 + 2] == 0 && all05[2][2] == 3 && all05[2][26 + 2] == 2 && all05[2][27 + 2] == 0x15 && all05[2][6] == 1 && all05[2][8] == 0x4B && all05[1][2] == 2, "all of it saved: " + string.Join(" ", all05.Select(m => m[0].ToString())));
            var kept05 = Controls.Decode(all05[3], all05[2], all05[1], all05[0]);
            sent.Clear(); Get<Slider>(w, "Bend").Value = 0; click("Revert"); Check(sent.Any(m => m[0] == 15 && m[8] == 40), "undo takes the curve back too");

            // Light show page
            Get<RadioButton>(w, "ShowPage").IsChecked = true; sent.Clear(); Check(Get<TextBlock>(w, "NoFrames").Visibility == Visibility.Visible, "no show yet");
            Func<string, System.Windows.Controls.Primitives.ToggleButton> bulb = n => Get<Canvas>(w, "ShowPanel").Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Single(b => n.Equals(b.ToolTip));
            Action<string> press = n => bulb(n).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            press("Eject"); press("Gear 5"); click("FrameAdd"); press("Eject"); Get<Slider>(w, "FrameLevel").Value = 6;
            var last16 = sent.Last(m => m[0] == 16); Check(last16[2] == 2 && last16[3] == 1 && last16[7] == 0x20 && last16[10] == 0 && last16[14] == 0x20 && last16[15] == 6, "two pictures"); Check(sent.Last()[0] == 6, "with the rest of the lights");
            click("FrameLeft"); Check(sent.Last(m => m[0] == 16)[8] == 6, "moved"); click("FrameRemove"); Check(Get<ListBox>(w, "Frames").Items.Count == 1, "removed");
            Func<string, bool> warns = n => Get<TextBlock>(w, n).Visibility == Visibility.Visible;
            click("FrameAll"); Check(!warns("FrameLimit"), "half of them is fine"); int before16 = sent.Count(m => m[0] == 16);
            var dark = Enumerable.Range(0, 30).First(i => (0x362CD93264UL >> i & 1) == 0); press(Lights.ButtonNames[dark]); Check(warns("FrameLimit") && sent.Count(m => m[0] == 16) == before16, "one more is refused, and it says why");
            press("Gear 5"); Check(!warns("FrameLimit"), "one fewer is not"); click("FrameNone");
            foreach (var n in new[] { "Start", "Ignition", "Cockpit Hatch", "Eject" }) press(n); Check(!warns("FrameLimit") && sent.Count(m => m[0] == 16) > before16, "and some room again"); click("FrameNone");
            foreach (var n in new[] { "Scanner", "Stripes", "Heartbeat", "Checkers", "Count in", "Footsteps", "Breathing", "Curtain", "Sparks", "Reload" }) { Get<ComboBox>(w, "Presets").SelectedItem = n; var m = sent.Last(b => b[0] == 16); Check(m[2] > 1 && Enumerable.Range(0, m[2]).All(i => m[9 + 7 * i] > 0 && (m[6 + 7 * i] & 0x40) == 0) && (string)Get<ComboBox>(w, "Presets").SelectedItem == n, "show preset " + n); }
            for (int i = 0; i < 40; i++) if (Get<Button>(w, "FrameAdd").IsEnabled) click("FrameAdd"); Check(sent.Last(m => m[0] == 16)[2] == 36, "36 pictures at most");
            Get<RadioButton>(w, "LightsPage").IsChecked = true; Get<ComboBox>(w, "Presets").SelectedItem = "Night"; Check(sent.Last(m => m[0] == 16)[2] == 36, "light presets leave the show alone"); click("SaveController"); Check(sent.Any(m => m[0] == 16 && m[1] == 1), "show saved"); click("Revert");

            // Games
            var games = new GameSettings(); w.UseSettings(games); w.ShowLoaded(Lights.Game(), new Controls());
            Get<RadioButton>(w, "ControlsPage").IsChecked = true; Get<ComboBox>(w, "Presets").SelectedItem = "Xbox controller"; Get<RadioButton>(w, "GamesPage").IsChecked = true;
            games.Games.Add(new Game { Program = "SpaceGame", Title = "Space Game", Controls = Controls.Preset("Xbox controller").ToJson(), Lights = Lights.Preset("Night").ToJson() }); games.Games.Add(new Game { Program = "Mech", Title = "Mech", Controls = kept05.ToJson() });
            var no = new[] { "explorer" }; var space = new[] { "explorer", "spacegame" };
            sent.Clear(); w.CheckGames(space); Check(sent.Count == 0 && games.Active == "" && Get<TextBlock>(w, "Message").Text.Contains("Save or undo"), "unsaved changes are never thrown away");
            click("Revert"); sent.Clear(); w.CheckGames(space);
            Check(games.Active == "SpaceGame" && sent.Last()[0] == 8 && sent.Last()[2] == 1 && sent.Any(m => m[0] == 3 && m[1] == 1 && m[3] == 6), "a game brings its controls and lights");
            sent.Clear(); w.CheckGames(new[] { "mech", "spacegame" }); Check(sent.Count == 0, "the first game stays in charge"); w.CheckGames(new[] { "mech" }); Check(games.Active == "Mech" && sent.Any(m => m[0] == 11 && m[2] == 3) && sent.Last(m => m[0] == 3)[3] == 15, "straight to another, with the usual lights");
            Get<RadioButton>(w, "ControlsPage").IsChecked = true; pick("Fire"); choose("Sends", "Nothing"); click("SaveController"); Check(Controls.FromJson(games.Games[1].Controls).Buttons[1].Sends == Sends.Nothing, "what is saved meanwhile belongs to the game");
            w.CheckGames(no); Check(games.Active == "" && sent.Last()[0] == 8 && sent.Last().SequenceEqual(new Controls().Encode()), "and the usual ones come back"); sent.Clear(); w.CheckGames(no); Check(sent.Count == 0, "once");
            w.ShowStatus(new Status { State = LinkState.Missing }); w.CheckGames(space); Check(games.Active == "", "not without the controller"); w.ShowStatus(new Status { State = LinkState.Ready });

            // Adding a game is all there is to do: it has the Xbox controls, and comes on by itself
            games.Games.Clear(); w.AddGame("Racer", "Racer 2"); Get<RadioButton>(w, "GamesPage").IsChecked = true;
            Check((string)Get<ComboBox>(w, "GameControls").SelectedItem == "Xbox controller" && (string)Get<ComboBox>(w, "GameLights").SelectedItem == "My usual lights", "a new game gets the Xbox controls");
            w.AddGame("racer", "again"); Check(games.Games.Count == 1, "not twice");
            sent.Clear(); choose("GameControls", "Joystick with mouse"); choose("GameLights", "Night"); Check(sent.Count == 0 && Controls.FromJson(games.Games[0].Controls).Same(Controls.Preset("Joystick with mouse")), "chosen right there, without touching the controller");
            // ... and changing them leaves the usual ones alone
            click("GameEdit"); Check(Get<RadioButton>(w, "ControlsPage").IsChecked == true && Get<Border>(w, "ControlsBar").Visibility == Visibility.Visible && Get<TextBlock>(w, "ControlsBarText").Text.Contains("Racer 2") && (string)Get<ComboBox>(w, "Presets").SelectedItem == "Joystick with mouse", "a game's controls on the Controls page");
            pick("Fire"); choose("Sends", "Nothing"); pick("Sight stick up/down"); Get<Slider>(w, "Bend").Value = 50; Check(sent.Count == 0 && Get<StackPanel>(w, "DeadBox").Visibility == Visibility.Collapsed, "nothing of it reaches the controller"); click("ControlsBarYes");
            Check(sent.Count == 0 && Get<RadioButton>(w, "GamesPage").IsChecked == true && (string)Get<ComboBox>(w, "GameControls").SelectedItem == "Made for this game" && Controls.FromJson(games.Games[0].Controls).Curves[4].Bend == 50 && !Get<Button>(w, "SaveController").IsEnabled, "kept for the game");
            choose("GameControls", "Xbox controller"); choose("GameControls", "Made for this game"); Check(Controls.FromJson(games.Games[0].Controls).Buttons[1].Sends == Sends.Nothing, "a preset does not lose what was made by hand");
            click("GameEdit"); pick("Lock On"); choose("Sends", "Nothing"); click("ControlsBarNo"); Check(Controls.FromJson(games.Games[0].Controls).Buttons[2].Sends != Sends.Nothing && Get<RadioButton>(w, "GamesPage").IsChecked == true, "Cancel changes nothing");
            click("GameEdit"); pick("Lock On"); choose("Sends", "Nothing"); w.CheckGames(new[] { "racer" }); Check(games.Active == "" && sent.Count == 0, "not in the middle of changes"); click("SaveController"); Check(Controls.FromJson(games.Games[0].Controls).Buttons[2].Sends == Sends.Nothing && sent.Count == 0, "Save means Done here");
            click("GameEdit"); w.CheckGames(new[] { "racer" }); Check(games.Active == "Racer" && Get<Border>(w, "ControlsBar").Visibility == Visibility.Collapsed && sent.Any(m => m[0] == 15 && m[3 * 4 + 2] == 50), "looking at them does not hold it up");
            Get<RadioButton>(w, "GamesPage").IsChecked = true; sent.Clear(); choose("GameControls", "Joystick"); Check(sent.Last()[0] == 8 && sent.Last().SequenceEqual(new Controls().Encode()), "used at once while it runs"); choose("GameControls", "My usual controls"); choose("GameLights", "My usual lights"); Check(games.Games[0].Controls == "", "the usual ones");
            Get<RadioButton>(w, "ControlsPage").IsChecked = true; pick("F1"); choose("Sends", "Nothing"); click("SaveController"); w.CheckGames(no); Check(games.Active == "" && Get<ComboBox>(w, "Presets").SelectedIndex == -1 && games.Games[0].Controls == "", "then what is saved meanwhile is usual too");
            choose("Presets", "Joystick"); click("ControlsBarYes"); Check(Get<Border>(w, "ControlsBar").Visibility == Visibility.Collapsed, "used from the bar");
            var early = GameSettings.Load(null); w.UseSettings(early); early.Games.Add(new Game { Program = "x", Title = "x", Controls = kept05.ToJson() }); early.Games.Add(new Game { Program = "y", Title = "y", Controls = "{broken" }); Get<RadioButton>(w, "GamesPage").IsChecked = true; Check((string)Get<ComboBox>(w, "GameControls").SelectedItem == "Made for this game", "games added by 0.5");
            Get<ListBox>(w, "Games").SelectedIndex = 1; Check(Get<ComboBox>(w, "GameControls").Items.Count > 1, "a damaged one can be set again"); w.UseSettings(games);

            string file2 = Path.Combine(Path.GetTempPath(), "mjpanel-test-" + Guid.NewGuid().ToString("N"), "settings.json"); var disk = GameSettings.Load(file2); disk.Games.Add(games.Games[0]); disk.Active = "SpaceGame"; disk.Save(); disk.Save();
            Check(GameSettings.Load(file2).Games[0].Controls == games.Games[0].Controls && GameSettings.Load(file2).Active == "SpaceGame", "remembered"); File.WriteAllText(file2, File.ReadAllText(file2).Replace("{\"Games\"", "{\"KeepRunning\":true,\"ToldAboutTray\":true,\"Games\"")); Check(File.ReadAllText(file2).Contains("KeepRunning") && GameSettings.Load(file2).Games.Count == 1, "from before 0.7.2"); File.WriteAllText(file2, "{broken"); Check(GameSettings.Load(file2).Games.Count == 0, "a damaged file does no harm"); File.Delete(file2); Directory.Delete(Path.GetDirectoryName(file2));
            w.UseSettings(new GameSettings()); w.ShowLoaded(Lights.Game(), new Controls()); click("Revert"); Get<RadioButton>(w, "MegaView").IsChecked = true;

            // The drawings: every word stays clear of lines, boxes, other words and the edge
            foreach (var name in new[] { "Mega", "Panel", "Check", "ShowPanel" }) foreach (var clash in Clashes(Get<Canvas>(w, name))) Check(false, name + ": " + clash);
            Check(Get<Canvas>(w, "Panel").Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Count() == 37, "every light is in the picture");
            var hands = new[] { "Mega", "Panel" }.Select(n => Get<Canvas>(w, n).Children.OfType<System.Windows.Shapes.Line>().Single()).ToList();
            for (int i = 0; i < 16; i++)
            {
                var dial = new Status { State = LinkState.Ready, Controls = 1UL << (Controls.FirstTuner + i) };
                foreach (var page in new[] { "LightsPage", "ControlsPage" }) { Get<RadioButton>(w, page).IsChecked = true; w.ShowStatus(dial); }
                // 0 points to 9 o'clock, 4 to 12, 8 to 3, 12 to 6
                foreach (var h in hands) { var tip = h.RenderTransform.Transform(new Point(0, -30)); double want = Math.PI + i * Math.PI / 8; Check((tip - new Point(30 * Math.Cos(want), 30 * Math.Sin(want))).Length < 0.01, "tuner " + i); }
            }

            // Testing: each control has to show everything it can do
            click("Revert"); Get<RadioButton>(w, "TestPage").IsChecked = true; w.ShowStatus(new Status { State = LinkState.Ready }); click("TestAgain");
            Func<string> progress = () => Get<TextBlock>(w, "TestProgress").Text;
            Action<ulong, int> show = (c, v) => { var t = new Status { State = LinkState.Ready, Controls = c }; for (int i = 0; i < 8; i++) t.Axes[i] = t.Raw[i] = v; w.ShowStatus(t); };
            show(1UL << 40 | 1UL << 46, 0x8000); Check(progress().StartsWith("2 of 70"), "a gear and a tuner position to begin with: " + progress());
            show(1UL << 40 | 1UL << 46 | 1, 0x8000); show(1UL << 40 | 1UL << 46, 0x8000); Check(progress().StartsWith("3 of 70"), "a pressed button");
            show(1UL << 40 | 1UL << 46, 0xFFFF); Check(progress().StartsWith("3 of 70"), "one end is not enough"); show(1UL << 40 | 1UL << 46, 0); Check(progress().StartsWith("11 of 70"), "both ends");
            for (int i = 0; i < 61; i++) show(1UL << i, 0); Check(Get<TextBlock>(w, "TestLeft").Text == "Still to do: Tuner 15.", "names what is left: " + Get<TextBlock>(w, "TestLeft").Text);
            show(1UL << 61, 0); Check(progress() == "Every control works.", "all of them");
            click("TestAgain"); Check(progress().StartsWith("0 of 70") || progress().StartsWith("1 of 70"), "start over");

            // Calibration, with a worn lever that stops short and rests off centre
            sent.Clear();
            Action<int, int> hold2 = (axis, v) => { for (int i = 0; i < 20; i++) { reports += 6; var t = new Status { State = LinkState.Ready, Reports = reports }; t.Raw[axis] = v; w.ShowStatus(t); } };
            click("Calibrate"); Check(!Get<Button>(w, "Calibrate").IsEnabled, "nothing measured yet");
            foreach (int v in new[] { 0x1000, 0x8400, 0xF000, 0x8200 }) hold2(2, v);
            hold2(7, 0xE000); hold2(7, 0x0300); hold2(0, 0x0800); hold2(0, 0xF800);
            Check((string)Get<Button>(w, "Calibrate").Content == "Finish (3 of 8)", "three measured: " + Get<Button>(w, "Calibrate").Content);
            click("Calibrate"); var worn = Calibration.Decode(sent.Last());
            Check(sent.Count == 1 && sent[0].Length == 66 && sent[0][0] == 4 && sent[0][1] == 0, "sent to try, not saved");
            Check(worn.Axes[2].Min == 0x1000 + 0x380 && worn.Axes[2].Max == 0xF000 - 0x380 && worn.Axes[2].Center == 0x8300 && worn.Axes[2].Dead == 0xC00 && worn.Axes[7].Min == 0x300 && worn.Axes[7].Center == 0x300 && worn.Axes[0].Dead == 0x600, "measured travel: " + string.Join(" ", new[] { 2, 7, 0 }.Select(i => string.Format("{0:X}/{1:X}/{2:X}/{3:X}", worn.Axes[i].Min, worn.Axes[i].Center, worn.Axes[i].Max, worn.Axes[i].Dead))));
            Check(worn.Axes[3].Equals(Calibration.Default(3)) && worn.Apply(2, 0x8200) == 0x8000 && worn.Apply(2, 0xF000) == 0xFFFF && worn.Apply(7, 0x300) == 0, "what was not measured stays");
            Get<ComboBox>(w, "DeadAxis").SelectedIndex = 3; Get<Slider>(w, "DeadZone").Value = 20; Check(Calibration.Decode(sent.Last()).Axes[3].Dead == 6553 && Get<TextBlock>(w, "DeadText").Text == "20%", "dead zone");
            click("SaveController"); Check(sent.Any(m => m[0] == 4 && m[1] == Lights.Save) && !Get<Button>(w, "SaveController").IsEnabled, "calibration saved");
            click("CalibrateDefault"); Check(sent.Last()[0] == 4 && Calibration.Decode(sent.Last()).Same(new Calibration()), "defaults"); click("Revert"); Check(sent.Any(m => m[0] == 4 && Calibration.Decode(m).Axes[3].Dead == 6553), "undone");
            click("Calibrate"); click("CalibrateDefault"); Check((string)Get<Button>(w, "Calibrate").Content == "Calibrate…", "cancelled");
            var random = new Random(1);
            for (int n = 0; n < 200; n++) { var c = Calibration.Default(n % 8); int v = random.Next(65536); int got = new Calibration().Apply(n % 8, v); Check(got >= 0 && got <= 0xFFFF && (v < c.Max || got == 0xFFFF)); }
            w.ShowLoaded(Lights.Game(), new Controls());

            // The report names no one, and the sheet is dark on white
            var text = Report.Write(new Status { State = LinkState.Ready, Version = "0.4" }, Lights.Game(), new Controls(), new Calibration(), "0 of 70");
            Check(text.Contains("driver 0.4") && text.Contains("build ") && text.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf(Environment.MachineName, StringComparison.OrdinalIgnoreCase) < 0, "report");
            if (args2 == "report") Console.WriteLine(text);
            var sheet = w.Sheet(); var dots = new byte[sheet.PixelWidth * sheet.PixelHeight]; sheet.CopyPixels(dots, sheet.PixelWidth, 0);
            Check(sheet.PixelWidth == 3240 && dots.Count(d => d > 250) > dots.Length * 0.8 && dots.Count(d => d < 80) > 20000, "sheet: " + dots.Count(d => d > 250) * 100 / dots.Length + "% white");

            // The combo: chosen by holding it
            Check(!Get<Button>(w, "ComboDefault").IsEnabled && Get<TextBlock>(w, "ComboText").Text == "Eject + Cockpit Hatch + Ignition + Start", "default combo");
            Action<ulong> hold = v => w.ShowStatus(new Status { State = LinkState.Ready, Controls = v | 1UL << 46 | 1UL << 35 });
            sent.Clear(); click("ComboChoose"); Check(sent.Last()[0] == 3 && sent.Last()[7] == 1, "the old combo is off meanwhile");
            hold(1 << 22); hold(0); Check(sent.Last()[7] == 1, "one button is not enough");
            hold(1 << 22); hold(1 << 22 | 1 << 23); hold(1 << 23); hold(0);
            Check(Get<TextBlock>(w, "ComboText").Text == "F1 + F2" && sent[sent.Count - 2][7] == 0 && sent[sent.Count - 2][10] == 0xC0 && sent[sent.Count - 2].Length == 17, "own combo");
            Get<RadioButton>(w, "LightsPage").IsChecked = true; Get<ComboBox>(w, "Presets").SelectedItem = "Night"; Check(sent[sent.Count - 2][10] == 0xC0 && (string)Get<ComboBox>(w, "Presets").SelectedItem == "Night", "presets keep it");
            Get<RadioButton>(w, "ControlsPage").IsChecked = true; click("ComboDefault"); Check(sent[sent.Count - 2][8] == 0x78 && !Get<Button>(w, "ComboDefault").IsEnabled, "default brought back");
            click("Revert");
            Get<RadioButton>(w, "LightsPage").IsChecked = true;

            if (args.Length > 0) { bool ja = Environment.GetEnvironmentVariable("PANEL_LANG") == "ja"; if (ja || args2 != null && args2.StartsWith("ja")) { Say.Echo = false; Say.Use("ja"); w = new MainWindow(); w.UseSettings(new GameSettings()); w.ShowLoaded(Lights.Preset("Switches and aiming lever"), ja ? new Controls() : Controls.Preset("Xbox controller")); } else { Say.Echo = false; Say.Use("en"); } Draw(w, args[0]); return 0; }
            Reveal(w);

            // Everything in one file, and back
            {
                w.ShowStatus(new Status { State = LinkState.Ready });
                var mine = Lights.Preset("Night"); mine.AimDead = 22; var keys = Controls.Preset("Xbox controller"); var bend = new Calibration(); bend.SetDeadPercent(0, 11);
                var set = new GameSettings(); w.UseSettings(set); set.Games.Add(new Game { Program = "Mech", Title = "Mech", Controls = keys.ToJson(), Lights = mine.ToJson() }); click("Revert"); w.ShowLoaded(mine, keys, bend);
                string file = w.MakeBackup().ToJson(); var b = Backup.FromJson(file);
                Check(b.Lights.Same(mine) && b.Controls.Same(keys) && b.Calibration.Same(bend) && b.Games.Count == 1 && b.Games[0].Lights == mine.ToJson(), "a backup holds everything");
                set.Games.Clear(); w.ShowLoaded(Lights.Game(), new Controls(), new Calibration()); sent.Clear(); w.UseBackup(b);
                Check(w.MakeBackup().ToJson() == file && set.Games.Count == 1 && sent.Any(m => m[0] == 3 && m[1] == 1 && m[16] == 23) && sent.Any(m => m[0] == 4 && m[1] == 1) && sent.Any(m => m[0] == 8), "and brings it back, saved");
                foreach (var bad in new[] { "", "{}", "[]", "not json", file.Replace("mega jockey backup", "x"), file.Replace("\"version\":1,\"lights\"", "\"version\":2,\"lights\""), file.Replace("\"calibration\":\"", "\"calibration\":\"!!"), file.Replace("\"Own\":\"\"", "\"Own\":\"{broken\""), "{\"format\":\"mega jockey backup\",\"version\":1}", Lights.Game().ToJson(), file.Substring(0, file.Length / 2) })
                    try { Backup.FromJson(bad); Check(false, "a bad backup is accepted: " + bad.Substring(0, Math.Min(40, bad.Length))); } catch (FormatException x) { Check(x.Message.StartsWith("This "), "bad backup"); }
                Get<RadioButton>(w, "SettingsPage").IsChecked = true; Check(Get<Button>(w, "BackUp").IsEnabled && Get<ScrollViewer>(w, "SettingsMain").Visibility == Visibility.Visible && Get<StackPanel>(w, "FileBar").Visibility == Visibility.Collapsed, "settings page");
                set.Active = "Mech"; click("Revert"); Get<RadioButton>(w, "LightsPage").IsChecked = true; Get<RadioButton>(w, "SettingsPage").IsChecked = true; Check(!Get<Button>(w, "Restore").IsEnabled, "not during a game"); set.Active = "";

                // New versions
                Check(MainWindow.Released("{\"tag_name\":\"v1.2.3\"}").Equals(new Version(1, 2, 3)) && MainWindow.Released("{\"tag_name\":\"1.2\"}").Equals(new Version(1, 2, 0)), "released");
                foreach (var bad in new[] { "", "[]", "{}", "{\"tag_name\":5}", "{\"tag_name\":\"next\"}", "<html>" }) Check(MainWindow.Released(bad) == null, "not a version: " + bad);
                Func<bool> bar = () => Get<Border>(w, "NewBar").Visibility == Visibility.Visible;
                w.ShowReleased(new Version(0, 0, 0), true); Check(!bar(), "not newer"); w.ShowReleased(null, true); Check(!bar() && Get<TextBlock>(w, "SettingsNote").Text.StartsWith("Could not"), "no answer");
                w.ShowReleased(new Version(99, 0, 0), false); Check(bar() && Get<TextBlock>(w, "NewText").Text.Contains("99.0.0"), "a newer one is shown"); click("NewNo"); Check(!bar(), "skipped"); w.ShowReleased(new Version(99, 0, 0), false); Check(!bar(), "and stays so"); w.ShowReleased(new Version(99, 0, 1), false); Check(bar(), "until the next"); click("NewNo");

                // The look
                foreach (int i in new[] { 1, 2, 0 }) { Get<ComboBox>(w, "Glow").SelectedIndex = i; Check(set.Glow == i, "glow"); }
                Get<ComboBox>(w, "TextSize").SelectedIndex = 1; Check(set.TextSize == 115 && w.Window.MinWidth >= 1080, "text size"); Get<ComboBox>(w, "TextSize").SelectedIndex = 0; Check(w.Window.MinWidth == 1080, "and back");

                // The welcome
                Func<string> head = () => Get<Border>(w, "GuideBar").Visibility == Visibility.Visible ? Get<TextBlock>(w, "GuideHead").Text : "";
                w.ShowStatus(new Status { State = LinkState.Missing }); w.StartGuide(); Check(head() == "Welcome" && Get<Button>(w, "GuideYes").Visibility == Visibility.Collapsed, "welcome without the controller");
                w.ShowStatus(new Status { State = LinkState.Ready }); Check(head().EndsWith("Try everything") && Get<RadioButton>(w, "TestPage").IsChecked == true, "goes on when it is plugged in");
                click("GuideYes"); click("GuideYes"); Check(head().EndsWith("Measure the levers and pedals") && !Get<Button>(w, "GuideYes").IsEnabled && Get<Button>(w, "Calibrate").Content.ToString().StartsWith("Finish"), "measuring");
                sent.Clear(); click("GuideNo"); Check(head().EndsWith("What will you play?") && Get<Button>(w, "Calibrate").Content.ToString().StartsWith("Calibrate") && !sent.Any(m => m[0] == 4), "skipping it changes nothing");
                click("GuideRaw"); Check(head().EndsWith("Steelbound and xemu"), "steelbound"); click("GuideYes"); Check(head().EndsWith("Ready") && Get<RadioButton>(w, "LightsPage").IsChecked == true && Get<CheckBox>(w, "GuideNew").IsChecked == true, "the end");
                Get<CheckBox>(w, "GuideNew").IsChecked = false; click("GuideYes"); Check(head() == "" && set.Welcomed && !set.LookForNew, "over, and no asking without leave");
                w.StartGuide(); click("GuideYes"); click("GuideNo"); sent.Clear(); click("GuideStick"); Check(sent.Any(m => m[0] == 8) && head().EndsWith("Ready"), "joystick"); w.ShowStatus(new Status { State = LinkState.Missing }); Check(head().EndsWith("Ready"), "stays while the controller restarts"); w.ShowStatus(new Status { State = LinkState.Ready }); click("GuideYes");
                Get<RadioButton>(w, "LightsPage").IsChecked = true; w.ShowLoaded(Lights.Game(), new Controls());
            }

            // Everything that takes a click or a key has a name for screen readers
            foreach (var c in MainWindow.Below<Control>(w.Window).Where(c => c is System.Windows.Controls.Primitives.ButtonBase || c is ComboBox || c is ListBox || c is Slider || c is TextBox || c is Expander))
            {
                var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(c); string n = peer == null ? "" : peer.GetName();
                Check(!string.IsNullOrEmpty(n) && !n.StartsWith("System."), "no name: " + c.GetType().Name + " " + c.Name);
            }

            // Only one at a time, and the newest
            {
                string name = "mjtest" + Guid.NewGuid().ToString("N"); var v2 = new Version(0, 7, 2, 0); int shows = 0, quits = 0;
                var one = OnlyOne.Start(name, v2, 0); one.Listen(() => Interlocked.Increment(ref shows), () => { Interlocked.Increment(ref quits); one.Dispose(); });
                Func<Func<bool>, bool> soon = f => { for (int i = 0; i < 100 && !f(); i++) Thread.Sleep(20); return f(); };
                Check(OnlyOne.Start(name, v2, 3000) == null && soon(() => shows == 1) && quits == 0, "starting it twice shows the first");
                Check(OnlyOne.Start(name, new Version(0, 7, 1, 0), 3000) == null && soon(() => shows == 2) && quits == 0, "an older one does not replace a newer");
                var next = OnlyOne.Start(name, new Version(0, 10, 0, 0), 3000); Check(next != null && quits == 1, "a newer one takes over");
                Check(OnlyOne.Start(name, new Version(0, 11, 0, 0), 300) == null, "but not if the first does not quit"); next.Dispose();
                using (new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show")) Check(OnlyOne.Start(name, v2, 3000) == null, "one that does not tell its version stays");
            }
            // Closing with changes asks first
            Get<RadioButton>(w, "LightsPage").IsChecked = true;
            Get<ComboBox>(w, "Presets").SelectedItem = "Night"; if (!Get<Button>(w, "SaveController").IsEnabled) Get<ComboBox>(w, "Presets").SelectedItem = "Flashy start";
            Action<string> closeAnd = label =>
            {
                w.Window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    var box = w.Window.OwnedWindows.Cast<Window>().Single();
                    var row = ((StackPanel)box.Content).Children.OfType<StackPanel>().Single();
                    row.Children.OfType<Button>().Single(b => label.Equals(b.Content)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                w.Window.Close();
            };
            sent.Clear();
            closeAnd("Cancel"); Check(w.Window.IsVisible && sent.Count == 0, "cancel keeps the window open");
            closeAnd("Save"); Check(!w.Window.IsVisible && sent.Any(m => m[1] == Lights.Save), "save, then close");
            // Japanese: all that was on the screen above has a line, and every line fits its English
            var own = new[] { "Racer", "Racer 2", "Space Game", "SpaceGame", "Mech", "x", "y" };
            foreach (var m in Say.Missing.Where(m => m != m.ToUpperInvariant() && !own.Contains(m))) Check(false, "no Japanese for: " + m);
            Say.Echo = false; Say.Use("ja"); Say.Missing = null;
            Check(Say.T("7 of 70 controls seen working.") == "70 個中 7 個の動作を確認しました。" && Say.T("Still to do: Tuner 4, Left pedal.") == "残り：チューナー 4、左ペダル" && Say.T("Chaff: sends nothing") == "Chaff: 何も送らない" && Say.T("Racer 2") == "Racer 2", "said in Japanese");
            using (var ja = new StreamReader(typeof(Say).Assembly.GetManifestResourceStream("ja.txt")))
            {
                var seen = new System.Collections.Generic.HashSet<string>(); Func<string, string> holes = t => string.Concat(System.Text.RegularExpressions.Regex.Matches(t, @"\{#?\d}").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value.Replace("#", "")).OrderBy(m => m));
                for (string line; (line = ja.ReadLine()) != null; )
                {
                    if (line == "" || line.StartsWith("# ")) continue;
                    var p = line.Split('\t'); Check(p.Length <= 2 && p[p.Length - 1] != "" && seen.Add(p[0]) && (p.Length == 1 || holes(p[0]) == holes(p[1])), "ja.txt: " + line);
                }
            }
            { var j = new MainWindow(); Check((string)Get<RadioButton>(j, "LightsPage").Content == "ライト" && ((string)Get<Button>(j, "SaveController").Content) == "保存", "the window in Japanese"); j.CloseTray(); }
            Say.Use("en"); Check(Say.T("Save") == "Save", "and in English");
            if (Environment.GetEnvironmentVariable("PANEL_MISSING") != null) File.WriteAllLines(Environment.GetEnvironmentVariable("PANEL_MISSING"), Say.Missing.OrderBy(s => s).ToArray());
            Console.WriteLine("{0} panel checks, {1} failed", checks, fails);
            return fails == 0 ? 0 : 1;
        }

        /// <summary>Where the letters of a text really are, line by line.</summary>
        static System.Collections.Generic.IEnumerable<Rect> Letters(TextBlock t)
        {
            // Of the first line; with more lines BaselineOffset means another one.
            var text = t.Text; t.Text = text.Split('\n')[0];
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double baseline = t.BaselineOffset; t.Text = text;
            int n = 0;
            foreach (var line in t.Text.Split('\n'))
            {
                var f = new FormattedText(line, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.Black, 1);
                double x = t.TextAlignment == TextAlignment.Left ? 0 : (t.Width - f.Width) / (t.TextAlignment == TextAlignment.Center ? 2 : 1);
                yield return f.BuildGeometry(new Point(Canvas.GetLeft(t) + x, Canvas.GetTop(t) + baseline + n++ * t.LineHeight - f.Baseline)).Bounds;
            }
        }

        static System.Collections.Generic.IEnumerable<string> Clashes(Canvas c)
        {
            var words = c.Children.OfType<TextBlock>().Where(t => t.Text != "").SelectMany(t => Letters(t).Select((r, i) => new { t, r, name = "\"" + t.Text.Split('\n')[i] + "\"" })).ToList();
            var view = new Rect(0, -((c.RenderTransform as TranslateTransform) ?? new TranslateTransform()).Y, c.Width, c.Height);
            foreach (var a in words)
            {
                var room = a.r; room.Inflate(1.5, 1);
                if (!view.Contains(room)) yield return a.name + " leaves the picture";
                foreach (var b in words) if (a.t != b.t && words.IndexOf(a) < words.IndexOf(b) && Rect.Intersect(room, b.r) != Rect.Empty) yield return a.name + " touches " + b.name;
                foreach (var e in c.Children.OfType<FrameworkElement>().Where(e => e is System.Windows.Controls.Primitives.ToggleButton || e is Border))
                    if (room.IntersectsWith(new Rect(Canvas.GetLeft(e), Canvas.GetTop(e), e.Width, e.Height))) yield return a.name + " touches the box of " + e.ToolTip;
                foreach (var l in c.Children.OfType<System.Windows.Shapes.Path>().Where(l => l.Stroke != null))
                    if (l.Data.GetWidenedPathGeometry(new Pen(Brushes.Black, l.StrokeThickness)).FillContainsWithDetail(new RectangleGeometry(new Rect(room.X - (double.IsNaN(Canvas.GetLeft(l)) ? 0 : Canvas.GetLeft(l)), room.Y - (double.IsNaN(Canvas.GetTop(l)) ? 0 : Canvas.GetTop(l)), room.Width, room.Height))) != IntersectionDetail.Empty)
                        yield return a.name + " crosses the line " + l.Data.ToString().Substring(0, Math.Min(40, l.Data.ToString().Length));
            }
        }

        static void Draw(MainWindow w, string file)
        {
            var s = new Status { State = LinkState.Ready, Step = args2 == "" || args2 == null ? 0 : 4, Controls = 1UL << 28 | 1UL << 40 | 1UL << 53 };
            for (int i = 0; i < 9; i++) s.Lamps[21 + i] = 15 - i;
            s.Lamps[4] = 15; s.Lamps[14] = 15; s.Lamps[37] = 15; s.Lamps[29] = 12;
            w.ShowStatus(s);
            w.ShowLoaded(Lights.Game(), new Controls());
            if (args2 == "mega" || args2 == "xbox")
            {
                Get<RadioButton>(w, "ControlsPage").IsChecked = true;
                Get<ComboBox>(w, "Presets").SelectedItem = args2 == "xbox" ? "Xbox controller" : "Joystick, gears and tuner off";
                s.Controls |= 1 | 1 << 3; s.Axes[0] = 0xD000; s.Axes[1] = 0x3000; s.Axes[7] = 0xA000; s.Axes[2] = 0x5000;
                foreach (ListBoxItem i in Get<ListBox>(w, "ControlList").Items) i.IsSelected = "F1".Equals(i.ToolTip);
                w.ShowStatus(s);
            }
            else if (args2 == "step") Get<ListBox>(w, "Steps").SelectedIndex = 2;
            else if (args2 == "flash") Get<ListBox>(w, "Steps").SelectedIndex = 7;
            else if (args2 == "many") { var l = Lights.Game(); l.IdleLevel = 5; w.ShowLoaded(l, new Controls()); Get<ScrollViewer>(w, "Side").ScrollToEnd(); }
            else if (args2 == "full")
            {
                Get<RadioButton>(w, "ShowPage").IsChecked = true;
                Action<UIElement> hit = b => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                hit(Get<Button>(w, "FrameAdd")); hit(Get<Button>(w, "FrameAll"));
                hit(Get<Canvas>(w, "ShowPanel").Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().First(b => "Eject".Equals(b.ToolTip)));
            }
            else
            {
                w.ShowLoaded(Lights.Preset("Switches on Comm"), new Controls());
                Get<Button>(w, "SelectAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                foreach (UIElement l in Get<Canvas>(w, "Panel").Children) { var t = l as System.Windows.Controls.Primitives.ToggleButton; if (t != null) t.IsChecked = "Comm 2".Equals(t.ToolTip); }
                Get<Slider>(w, "Brightness").Value = 2; Get<Slider>(w, "Brightness").Value = 1; Get<Expander>(w, "Fine").IsExpanded = true;
            }
            if (args2 == "sheet") { w.ShowLoaded(Lights.Game(), Controls.Preset("Xbox controller")); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(w.Sheet())); using (var f = File.Create(file)) e.Save(f); Reveal(w); return; }
            if (args2 == "test")
            {
                Get<RadioButton>(w, "TestPage").IsChecked = true;
                for (int i = 0; i < 44; i++) { w.ShowStatus(new Status { State = LinkState.Ready, Controls = 1UL << i | 1UL << 46 }); }
                s.Raw = new[] { 0x9000, 0x5000, 0x8100, 0x8000, 0x8000, 0, 0x100, 0xA000 }; s.Axes[7] = 0xA000; w.ShowStatus(s);
            }
            if (args2 == "controls5")
            {
                var c = Controls.Preset("Joystick with mouse"); c.Shift = Controls.Index("Comm 5"); c.Macros.Add(new Macro { Steps = { new MacroStep(Sends.Key, 0xE0, 2, true), new MacroStep(Sends.Key, 0x16, 5) } });
                c.Shifted[1] = new ControlAction(Sends.Macro, 0); c.Shifted[22] = new ControlAction(Sends.Key, 0x3A); c.Dials[0, 0].Way = DialWay.Moves; w.ShowLoaded(Lights.Game(), c);
                Get<RadioButton>(w, "ControlsPage").IsChecked = true; Get<RadioButton>(w, "MegaView").IsChecked = true;
                string which = Environment.GetEnvironmentVariable("PANEL_PICK") ?? "Fire"; if (which == "Fire") Get<RadioButton>(w, "SecondSet").IsChecked = true;
                foreach (ListBoxItem i in Get<ListBox>(w, "ControlList").Items) i.IsSelected = which.Equals(i.ToolTip); s.Axes[3] = 0xD000; w.ShowStatus(s);
            }
            if (args2 == "show") { Get<RadioButton>(w, "ShowPage").IsChecked = true; Get<ComboBox>(w, "Presets").SelectedItem = "Scanner"; }
            if (args2 == "bar") { Get<RadioButton>(w, "ControlsPage").IsChecked = true; Get<ComboBox>(w, "Presets").SelectedItem = "Joystick with mouse"; Get<RadioButton>(w, "MegaView").IsChecked = true; foreach (ListBoxItem i in Get<ListBox>(w, "ControlList").Items) i.IsSelected = "Aiming lever left/right".Equals(i.ToolTip); w.ShowStatus(s); }
            if (args2 == "aim") { var a = Lights.Preset("Switches on Comm"); a.ShowAim(true); Get<Button>(w, "Revert").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); w.ShowLoaded(a, new Controls()); Get<Expander>(w, "Fine").IsExpanded = false; s.Axes[0] = s.Raw[0] = 0xD000; w.ShowStatus(s); Reveal(w); w.Window.UpdateLayout(); Get<StackPanel>(w, "AimBox").BringIntoView(); }
            if (args2 == "edit") { var g = new GameSettings(); w.UseSettings(g); g.Games.Add(new Game { Program = "Mech", Title = "Mech", Controls = Controls.Preset("Xbox controller").ToJson() }); w.EditGame(g.Games[0]); w.ShowStatus(s); }
            if (args2 == "games") { var g = new GameSettings { Active = "Mech" }; g.Games.Add(new Game { Program = "EliteDangerous64", Title = "Elite Dangerous", Controls = Controls.Preset("Joystick with mouse").ToJson() }); g.Games.Add(new Game { Program = "Mech", Title = "Mech", Controls = Controls.Preset("Xbox controller").ToJson(), Lights = Lights.Game().ToJson() }); w.UseSettings(g); Get<RadioButton>(w, "GamesPage").IsChecked = true; w.ShowStatus(s); }
            if (args2 == "settings") { Get<Button>(w, "Revert").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Get<RadioButton>(w, "SettingsPage").IsChecked = true; w.ShowReleased(new Version(99, 0, 0), true); }
            if (args2 == "blue") { Get<RadioButton>(w, "SettingsPage").IsChecked = true; Get<ComboBox>(w, "Glow").SelectedIndex = 2; Get<RadioButton>(w, "LightsPage").IsChecked = true; w.ShowStatus(s); }
            if (args2 != null && args2.StartsWith("guide")) { w.StartGuide(); for (int i = 1; i < args2[5] - '0'; i++) Get<Button>(w, i == 3 ? "GuideNo" : "GuideYes").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); w.ShowStatus(s); }
            if (args2 != null && (args2.StartsWith("ja") || args2.StartsWith("p_"))) Get<RadioButton>(w, new[] { "LightsPage", "ControlsPage", "SettingsPage", "TestPage", "GamesPage" }[args2[2] - '0']).IsChecked = true;
            if (args2 == "narrow") { w.Window.Width = 1080; w.Window.Height = 640; w.ShowStatus(s); }
            if (args2 == "large") { w.UseSettings(new GameSettings { TextSize = 130 }); Get<RadioButton>(w, "SettingsPage").IsChecked = true; Get<ComboBox>(w, "TextSize").SelectedIndex = 1; Get<RadioButton>(w, "TestPage").IsChecked = true; }
            if (args2 == "list") { Get<RadioButton>(w, "ControlsPage").IsChecked = true; Get<RadioButton>(w, "ListView").IsChecked = true; w.ShowStatus(s); }
            var content = (FrameworkElement)w.Window.Content;
            Reveal(w);
            if (args2 == "dialog")
            {
                var box = w.MessageWindow("Save your changes? Otherwise lights last until the controller is unplugged, and controls are not changed.", new[] { "Save", "Don't save", "Cancel" }, i => { });
                box.WindowStartupLocation = WindowStartupLocation.Manual; box.Left = -5000; box.Show(); content = (FrameworkElement)box.Content;
            }
            if (args2 == "drop") { var c = Get<ComboBox>(w, "Behaviour"); c.IsDropDownOpen = true; content = (FrameworkElement)((System.Windows.Controls.Primitives.Popup)c.Template.FindName("PART_Popup", c)).Child; }
            Save(w, content, file);
        }

        static void Reveal(MainWindow w)
        {
            w.Window.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Window.Left = -5000; w.Window.ShowInTaskbar = false; w.Window.ShowActivated = false;
            if (args2 != "step" && args2 != "narrow") { w.Window.Width = 1480; w.Window.Height = 900; }
            w.Window.Show();
        }

        static void Save(MainWindow w, FrameworkElement content, string file)
        {
            w.Window.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            double z = ((content.LayoutTransform ?? Transform.Identity).Value.M11); var bmp = new RenderTargetBitmap((int)(content.ActualWidth * z), (int)(content.ActualHeight * z), 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var d = back.RenderOpen()) d.DrawRectangle(w.Window.Background, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            bmp.Render(back); bmp.Render(content);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(file)) png.Save(f);
        }
        static string args2 { get { return Environment.GetEnvironmentVariable("PANEL_SHOT"); } }
    }
}
