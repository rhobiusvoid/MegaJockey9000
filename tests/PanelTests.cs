using System;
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
            Rejects(good.Replace("\"version\":2", "\"version\":3"), "newer version");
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

            // Controls
            Check(Controls.Names.Length == Controls.Count && Controls.Names.Distinct().Count() == Controls.Count && Controls.Names[27] == "Magazine Change" && Controls.Names[45] == "Gear 5" && Controls.Names[61] == "Tuner 15", "control names");
            Check(Controls.Keys.Select(k => k.Usage).Distinct().Count() == Controls.Keys.Count && Controls.Keys.All(k => k.Usage >= 0x04 && k.Usage <= 0x73 || k.Usage >= 0xE0 && k.Usage <= 0xE7), "keys are ones the driver takes");
            foreach (var name in Controls.PresetNames)
            {
                var c = Controls.Preset(name);
                Check(Controls.Decode(c.Encode()).Same(c) && Controls.FromJson(c.ToJson()).Same(c) && c.Encode().Length == Controls.ReportLength, "controls: " + name);
            }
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
            Get<ComboBox>(w, "Presets").SelectedItem = "Light show";
            sent.Clear();
            w.ShowStatus(new Status { State = LinkState.Ready });
            w.ShowLoaded(Lights.Game(), new Controls());
            Check(sent.Count == 2 && sent[1].SequenceEqual(Lights.Preset("Light show").EncodeProfile(0)) && Get<Button>(w, "SaveController").IsEnabled, "offline edits are kept");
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
            pick("Fire"); Get<ComboBox>(w, "Sends").SelectedIndex = (int)Sends.Joystick; Get<Button>(w, "Revert").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Get<ComboBox>(w, "Sends").SelectedIndex == (int)Sends.Key, "undo on the controls page");
            Get<CheckBox>(w, "SelectPressed").IsChecked = true;
            w.ShowStatus(new Status { State = LinkState.Ready, Controls = 1UL << 46 }); w.ShowStatus(new Status { State = LinkState.Ready, Controls = 1UL << 46 | 1UL << 28 });
            Check(Get<TextBlock>(w, "ControlTitle").Text == "Comm 1", "selects what is pressed");
            Get<CheckBox>(w, "SelectPressed").IsChecked = false;

            // Pictures
            Action<string> click = n => Get<Button>(w, n).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Func<string, string, System.Windows.Controls.Primitives.ToggleButton> part = (canvas, tip) => Get<Canvas>(w, canvas).Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().First(b => ((string)b.ToolTip).StartsWith(tip));
            Action<string, string> tap = (canvas, tip) => { var b = part(canvas, tip); b.IsChecked = true; b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); };
            Check(Controls.FromJson(new Controls().ToJson().Replace("\"Main Weapon\"", "\"Main Weapon trigger\"")).Same(new Controls()), "controls files with the old name open");
            Check(Get<Canvas>(w, "Mega").Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Count() == 70, "every control is in the picture");
            Get<ComboBox>(w, "Presets").SelectedItem = "Xbox controller";
            Check(Get<Border>(w, "XboxBox").Visibility == Visibility.Visible && Get<Border>(w, "MegaBox").Visibility == Visibility.Collapsed, "Xbox preset shows the Xbox controller");
            tap("Xbox", "RB"); Check(Get<TextBlock>(w, "ControlTitle").Text == "Main Weapon", "RB leads to its control");
            tap("Xbox", "D-pad up"); Check(Get<TextBlock>(w, "ControlNote").Text.Contains("D-pad"), "D-pad note");
            Get<ComboBox>(w, "Presets").SelectedItem = "Joystick, gears and tuner off";
            Check(Get<Border>(w, "MegaBox").Visibility == Visibility.Visible && part("Mega", "Gear 3").ToolTip.ToString().EndsWith("nothing"), "and back, gears crossed out");
            tap("Mega", "Comm 2"); Check(Get<TextBlock>(w, "ControlTitle").Text == "Comm 2" && part("Mega", "Comm 2").IsChecked == true && part("Mega", "Comm 1").IsChecked == false, "clicking the picture selects");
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

            // The drawings: every word stays clear of lines, boxes, other words and the edge
            foreach (var name in new[] { "Mega", "Panel", "Check" }) foreach (var clash in Clashes(Get<Canvas>(w, name))) Check(false, name + ": " + clash);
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
            Check(worn.Axes[2].Min == 0x1000 + 0x380 && worn.Axes[2].Max == 0xF000 - 0x380 && worn.Axes[2].Center == 0x8300 && worn.Axes[2].Dead == 0xC00 && worn.Axes[7].Min == 0x300 && worn.Axes[7].Center == 0x300 && worn.Axes[0].Dead == 0, "measured travel: " + string.Join(" ", new[] { 2, 7, 0 }.Select(i => string.Format("{0:X}/{1:X}/{2:X}/{3:X}", worn.Axes[i].Min, worn.Axes[i].Center, worn.Axes[i].Max, worn.Axes[i].Dead))));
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
            Check(Get<TextBlock>(w, "ComboText").Text == "F1 + F2" && sent[sent.Count - 2][7] == 0 && sent[sent.Count - 2][10] == 0xC0 && sent[sent.Count - 2].Length == 13, "own combo");
            Get<RadioButton>(w, "LightsPage").IsChecked = true; Get<ComboBox>(w, "Presets").SelectedItem = "Night"; Check(sent[sent.Count - 2][10] == 0xC0 && (string)Get<ComboBox>(w, "Presets").SelectedItem == "Night", "presets keep it");
            Get<RadioButton>(w, "ControlsPage").IsChecked = true; click("ComboDefault"); Check(sent[sent.Count - 2][8] == 0x78 && !Get<Button>(w, "ComboDefault").IsEnabled, "default brought back");
            click("Revert");
            Get<RadioButton>(w, "LightsPage").IsChecked = true;

            if (args.Length > 0) Draw(w, args[0]); else Reveal(w);

            // Closing with changes asks first
            Get<RadioButton>(w, "LightsPage").IsChecked = true;
            Get<ComboBox>(w, "Presets").SelectedItem = "Night"; if (!Get<Button>(w, "SaveController").IsEnabled) Get<ComboBox>(w, "Presets").SelectedItem = "Light show";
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
            if (args2 != "step") { w.Window.Width = 1480; w.Window.Height = 900; }
            w.Window.Show();
        }

        static void Save(MainWindow w, FrameworkElement content, string file)
        {
            w.Window.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var bmp = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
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
