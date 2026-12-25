using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MegaJockey
{
    /// <summary>The Controls page: what each control sends. Unlike lights this is not
    /// applied while editing, because the controller may have to restart for it.</summary>
    partial class MainWindow
    {
        Controls controls = new Controls(), savedControls = new Controls();
        bool needsRestart;
        ulong wasOn;
        readonly int[] aimAt = new int[2], aimLit = new int[2];
        // Rows of the list: 0..61 controls, 62.. axes; -1 headings.
        readonly List<int> rows = new List<int>();
        readonly TextBlock[] sendsText = new TextBlock[Controls.Count + Controls.AxisCount];
        readonly ListBoxItem[] items = new ListBoxItem[Controls.Count + Controls.AxisCount];
        const int AxisRow = Controls.Count;

        static readonly string[] SendsNames = { "Joystick button", "Nothing", "Keyboard key", "Gamepad button", "Mouse", "Macro", "The same as in the first set" };
        static readonly string[] AxisSendsNames = { "Joystick axis", "Nothing", "Keyboard keys", "Gamepad stick or trigger", "Mouse", "", "The same as in the first set" };
        /// <summary>What can be chosen, in the order of the list.</summary>
        List<Sends> Kinds(bool axes) { return Enum.GetValues(typeof(Sends)).Cast<Sends>().Where(k => !(axes && k == Sends.Macro) && (second || k != Sends.Same)).ToList(); }

        bool second;                                      // the second set is being edited
        ControlAction[] Btn { get { return second ? controls.Shifted : controls.Buttons; } }
        AxisAction[] Axs { get { return second ? controls.ShiftedAxes : controls.Axes; } }
        ControlAction UsedButton(int i) { return UsedButton(i, second); }
        ControlAction UsedButton(int i, bool shifted) { return shifted && controls.Shifted[i].Sends != Sends.Same ? controls.Shifted[i] : controls.Buttons[i]; }
        AxisAction UsedAxis(int i) { return UsedAxis(i, second); }
        AxisAction UsedAxis(int i, bool shifted) { return shifted && controls.ShiftedAxes[i].Sends != Sends.Same ? controls.ShiftedAxes[i] : controls.Axes[i]; }
        Dial DialOf(int row) { return controls.Dials[second ? 1 : 0, row < Controls.FirstTuner ? 0 : 1]; }
        /// <summary>What the gear lever or tuner does as a whole, wherever that was chosen.</summary>
        Dial MovesOf(int row) { var d = DialOf(row); return d.Way == DialWay.Same ? controls.Dials[0, row < Controls.FirstTuner ? 0 : 1] : d; }
        bool Switches(int row) { return row == controls.Shift || row == controls.MouseSwitch; }
        bool SendsNothing(int row)
        {
            if (row >= AxisRow) return UsedAxis(row - AxisRow).Sends == Sends.Nothing;
            return !Switches(row) && !(row >= Controls.FirstGear && MovesOf(row).Way == DialWay.Moves) && UsedButton(row).Sends == Sends.Nothing;
        }

        bool OnControls { get { return Get<RadioButton>("ControlsPage").IsChecked == true; } }
        bool OnLights { get { return Get<RadioButton>("LightsPage").IsChecked == true; } }

        /// <summary>What the controls being edited are measured against.</summary>
        Controls Kept { get { return editing != null ? ControlsOf(editing) : savedControls; } }

        static readonly Brush NotUsedYet = Paint(0x5A3D0C), ForGame = Paint(0x14405C);
        /// <summary>Lights show at once but controls do not, so that has to be impossible to miss.</summary>
        void RefreshControlsBar(bool ready, bool remap)
        {
            Show(Get<Border>("ControlsBar"), editing != null || remap);
            Get<Border>("ControlsBar").Background = editing != null ? ForGame : NotUsedYet;
            Get<TextBlock>("ControlsBarText").Text = Say.T(editing != null ? "These are the controls for " + editing.Title + ". Your usual ones stay as they are."
                : ready ? "The controller is not using these yet." : "Connect the controller to use these.");
            Get<Button>("ControlsBarYes").Content = Say.T(editing != null ? "Done" : "Use them now");
            Get<Button>("ControlsBarNo").Content = Say.T(editing != null ? "Cancel" : "Undo");
            Get<Button>("ControlsBarYes").IsEnabled = editing != null || ready;
        }

        static bool SameLook(Lights a, Lights b) { return a.WithOwnOf(b).Same(b); }

        void BuildControls()
        {
            var list = Get<ListBox>("ControlList");
            Action<string, IEnumerable<int>> group = (title, members) =>
            {
                var all = members.ToList();
                var head = new ListBoxItem { Content = new TextBlock { Text = Say.T(title), FontWeight = FontWeights.SemiBold, FontSize = 12 }, Focusable = false, Cursor = Cursors.Hand };
                head.Template = HeadTemplate();
                head.PreviewMouseLeftButtonDown += (o, e) => { SelectRows(all); e.Handled = true; };
                list.Items.Add(head); rows.Add(-1);
                foreach (int m in all)
                {
                    var line = new DockPanel();
                    var sends = sendsText[m] = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA8, 0xB3)), Margin = new Thickness(6, 0, 0, 0), MaxWidth = 100, TextTrimming = TextTrimming.CharacterEllipsis };
                    DockPanel.SetDock(sends, Dock.Right);
                    line.Children.Add(sends);
                    line.Children.Add(new TextBlock { Text = RowName(m), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
                    items[m] = new ListBoxItem { Content = line, ToolTip = Say.T(RowName(m)) };
                    list.Items.Add(items[m]); rows.Add(m);
                }
            };
            Func<string, int> at = Controls.Index;
            group("Levers and pedals", Enumerable.Range(AxisRow, Controls.AxisCount));
            group("On the levers", new[] { 0, 1, 2, at("Sight Change") });
            group("Toggle switches", Enumerable.Range(Controls.FirstSwitch, 5));
            group("Machine", new[] { at("Eject"), at("Cockpit Hatch"), at("Ignition"), at("Start") });
            group("Monitors", Enumerable.Range(at("Open/Close"), 6));
            group("Functions", new[] { at("F1"), at("F2"), at("F3"), at("Tank Detach"), at("Override"), at("Night Scope"), at("Forecast Shooting System"), at("Manipulator"), at("Line Color Change") });
            group("Weapons and systems", new[] { at("Washing"), at("Extinguisher"), at("Chaff"), at("Main Weapon Control"), at("Sub Weapon Control"), at("Magazine Change") });
            group("Comm", Enumerable.Range(at("Comm 1"), 5));
            group("Gear lever", Enumerable.Range(Controls.FirstGear, 7));
            group("Tuner", Enumerable.Range(Controls.FirstTuner, 16));
            BuildPictures();
            BuildCombo();
            BuildExtras();
            BuildShow();
            BuildGames();
            BuildTest();
            BuildSettings();
            BuildGuide();
            foreach (var b in new[] { megaBlocks, testBlocks, lightBlocks }) b.Move(new Status()); // at rest until the controller says more
            list.SelectionChanged += (o, e) => { if (!filling) { slot = -1; Refresh(); } };
            SelectRows(new[] { AxisRow });

            Get<Button>("ControlsBarYes").Click += (o, e) => { if (editing != null) { StopEditing(true); Get<RadioButton>("GamesPage").IsChecked = true; } else Save(); };
            Get<Button>("ControlsBarNo").Click += (o, e) => { if (editing != null) { StopEditing(false); Get<RadioButton>("GamesPage").IsChecked = true; } else Undo(); };

            foreach (var page in new[] { "LightsPage", "ControlsPage", "ShowPage", "GamesPage", "TestPage", "SettingsPage" }) Get<RadioButton>(page).Checked += (o, e) =>
            {
                Show(Get<Grid>("LightsMain"), OnLights); Show(Get<ScrollViewer>("Side"), OnLights);
                Show(Get<Grid>("ShowMain"), OnShow); Show(Get<ScrollViewer>("ShowSide"), OnShow);
                Show(Get<DockPanel>("GamesMain"), OnGames); Show(Get<ScrollViewer>("GamesSide"), OnGames);
                Show(Get<DockPanel>("ControlsMain"), OnControls); Show(Get<ScrollViewer>("ControlsSide"), OnControls);
                Show(Get<Border>("TestMain"), OnTest); Show(Get<ScrollViewer>("TestSide"), OnTest);
                Show(Get<ScrollViewer>("SettingsMain"), OnSettings); Show(Get<StackPanel>("SettingsSide"), OnSettings);
                Show(Get<StackPanel>("FileBar"), !OnTest && !OnGames && !OnSettings); // presets and files hold lights or controls
                Refresh();
            };

            var kinds = Get<ComboBox>("Sends");
            kinds.SelectionChanged += (o, e) => { if (!filling && kinds.SelectedIndex >= 0) SetSends(Kinds(PickedAxes().Count > 0)[kinds.SelectedIndex]); };
            var code = Get<ComboBox>("Code");
            code.SelectionChanged += (o, e) => { if (!filling && code.SelectedIndex >= 0) SetCode(code.SelectedIndex); };
            foreach (var n in new[] { "For as long as it is on", "One tap when it goes on", "One tap when it goes on or off" }) Get<ComboBox>("When").Items.Add(Say.T(n));
            Edit<ComboBox>("When", c => c.SelectionChanged += (o, e) => { if (!filling && c.SelectedIndex >= 0) { foreach (int i in PickedButtons()) Btn[i].When = (When)c.SelectedIndex; Refresh(); } });
            foreach (var n in new[] { "LowKey", "HighKey" })
            {
                var c = Get<ComboBox>(n); bool low = n == "LowKey";
                c.Items.Add(Say.T("nothing"));
                foreach (var k in Controls.Keys) c.Items.Add(Say.T(k.Name));
                c.SelectionChanged += (o, e) => { if (!filling && c.SelectedIndex >= 0) SetAxisKey(low, c.SelectedIndex == 0 ? 0 : Controls.Keys[c.SelectedIndex - 1].Usage); };
            }
            var level = Get<Slider>("KeyLevel");
            level.ValueChanged += (o, e) => { if (!filling) { foreach (int i in PickedAxes()) Axs[i].Level = (int)level.Value; Refresh(); } };
            Edit<CheckBox>("Reversed", c => c.Click += (o, e) => { foreach (int i in PickedAxes()) Axs[i].Reversed = c.IsChecked == true; Refresh(); });
            Edit<CheckBox>("HideJoystick", c => c.Click += (o, e) => { controls.HideJoystick = c.IsChecked == true; Refresh(); });

            Catch("CatchKey", u => { foreach (int i in PickedButtons()) Btn[i].Code = u; });
            Catch("CatchLow", u => { foreach (int i in PickedAxes()) Axs[i].A = u; });
            Catch("CatchHigh", u => { foreach (int i in PickedAxes()) Axs[i].B = u; });
        }

        void Edit<T>(string name, Action<T> wire) where T : class { wire(Get<T>(name)); }

        static ControlTemplate HeadTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(FrameworkElement.WidthProperty, 206.0); border.SetValue(FrameworkElement.HeightProperty, 24.0);
            border.SetValue(Border.BackgroundProperty, Brushes.Transparent); border.SetValue(Border.PaddingProperty, new Thickness(2, 5, 0, 0));
            border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            return new ControlTemplate(typeof(ListBoxItem)) { VisualTree = border };
        }

        /// <summary>A button that takes the next key pressed.</summary>
        void Catch(string name, Action<int> set) { Catch(Get<Button>(name), set); }
        void Catch(Button b, Action<int> set)
        {
            bool waiting = false;
            Action done = () => { waiting = false; b.Content = Say.T("Press a key"); };
            b.Click += (o, e) => { waiting = true; b.Content = Say.T("Waiting…"); b.Focus(); };
            b.LostKeyboardFocus += (o, e) => done();
            b.PreviewKeyDown += (o, e) =>
            {
                if (!waiting) return;
                e.Handled = true;
                var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
                int i = Controls.Keys.FindIndex(k => k.Key == key && key != Key.None);
                if (i < 0) return; // keep waiting for one we know
                done();
                set(Controls.Keys[i].Usage);
                Refresh();
            };
        }

        static string RowName(int row) { return row >= AxisRow ? Controls.AxisNames[row - AxisRow] : Controls.Names[row]; }
        IEnumerable<int> Picked() { return Enumerable.Range(0, items.Length).Where(i => items[i].IsSelected); }
        List<int> PickedButtons() { return Picked().Where(r => r < AxisRow).ToList(); }
        /// <summary>Axes only count when no button is selected with them; the two have different settings.</summary>
        List<int> PickedAxes() { return PickedButtons().Count > 0 ? new List<int>() : Picked().Select(r => r - AxisRow).ToList(); }

        void SelectRows(IEnumerable<int> which)
        {
            slot = -1;
            var set = new HashSet<int>(which);
            bool was = filling;
            filling = true;
            for (int i = 0; i < items.Length; i++) items[i].IsSelected = set.Contains(i);
            filling = was;
            if (!was && LightsReady) Refresh();
        }
        bool LightsReady { get { return refresh.Count > 0 && lamps[FirstLamp] != null; } }

        void SetSends(Sends s)
        {
            bool hadMouse = controls.Any(Sends.Mouse);
            foreach (int i in PickedButtons())
            {
                var b = Btn[i];
                if (b.Sends == s) continue;
                b.Sends = s;
                b.Code = s == Sends.Joystick ? i + 1 : s == Sends.Key ? 0x2C : 0;
                // A lever that stays in place would hold the key down for good.
                b.When = i >= Controls.FirstSwitch && s != Sends.Joystick && s != Sends.Nothing && s != Sends.Same ? When.TapOn : When.WhileOn;
                if (s == Sends.Macro && controls.Macros.Count == 0) controls.Macros.Add(NewMacro());
            }
            foreach (int i in PickedAxes())
            {
                if (Axs[i].Sends == s) continue;
                int[] pad = { 2, 3, 0, 0, 1, 4, 4, 5 }, mouse = { 0, 1, 0, 0, 1, 2, 2, 2 };
                Axs[i] = new AxisAction(s, s == Sends.Gamepad ? pad[i] : s == Sends.Mouse ? mouse[i] : 0);
                if (s == Sends.Mouse) { Axs[i].Way = i < 2 ? MouseWay.Follow : MouseWay.Speed; Axs[i].Level = 35; } // the aiming lever has no spring
            }
            // A pointer that moves by itself is hard to stop with the pointer, so it starts out with a switch.
            if (s == Sends.Mouse && !hadMouse && controls.MouseSwitch < 0) { controls.MouseSwitch = Controls.Index("VT Location switch"); if (controls.Shift == controls.MouseSwitch) controls.MouseSwitch--; }
            Refresh();
        }

        void SetCode(int index)
        {
            foreach (int i in PickedButtons())
            {
                SetCode(Btn[i], index);
            }
            foreach (int i in PickedAxes()) { Axs[i].A = index; if (Axs[i].Sends == Sends.Mouse && index > 1 && Axs[i].Way == MouseWay.Place) Axs[i].Way = MouseWay.Speed; }
            Refresh();
        }

        void SetAxisKey(bool low, int usage)
        {
            foreach (int i in PickedAxes()) if (low) Axs[i].A = usage; else Axs[i].B = usage;
            Refresh();
        }

        static void Show(UIElement e, bool visible) { e.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; }

        static void Fill(ComboBox c, IList<string> names)
        {
            if (c.Items.Count == names.Count && names.Count > 0 && c.Items.Cast<object>().SequenceEqual(names.Select(Say.T))) return;
            c.Items.Clear();
            foreach (var n in names) c.Items.Add(Say.T(n));
        }

        /// <summary>-1 if the values differ, which shows as nothing chosen.</summary>
        static int Common(IEnumerable<int> values) { var v = values.Distinct().ToList(); return v.Count == 1 ? v[0] : -1; }

        static readonly List<string> JoystickButtons = Enumerable.Range(1, Controls.Count).Select(i => "Button " + i + "  (" + Controls.Names[i - 1] + ")").ToList();
        static readonly string[] LowNames = { "To the left", "Up", "To the left", "To the left", "Up", "", "", "" }, HighNames = { "To the right", "Down", "To the right", "To the right", "Down", "Pressed", "Pressed", "Pressed" };

        /// <summary>Called from Refresh, with filling set.</summary>
        void RefreshControls()
        {
            if (items[0] == null) return;
            if (controls.Shift < 0) second = false;
            Show(Get<StackPanel>("SetBox"), controls.Shift >= 0);
            Get<RadioButton>(second ? "SecondSet" : "FirstSet").IsChecked = true;
            for (int i = 0; i < Controls.Count; i++) sendsText[i].Text = Say.T(i == controls.Shift ? "second set" : i == controls.MouseSwitch ? "mouse on/off" : i >= Controls.FirstGear && MovesOf(i).Way == DialWay.Moves ? "each move" : controls.Describe(Btn[i]));
            for (int i = 0; i < Controls.AxisCount; i++) sendsText[AxisRow + i].Text = Say.T(Controls.DescribeAxis(i, Axs[i]));
            for (int i = 0; i < items.Length; i++) AutomationProperties.SetName(items[i], Say.T(RowName(i) + ", " + sendsText[i].Text));

            var picked = Picked().ToList();
            var buttons = PickedButtons();
            var axes = PickedAxes();
            bool any = picked.Count > 0;
            Get<TextBlock>("ControlTitle").Text = Say.T(!any ? "No control selected" : picked.Count == 1 ? RowName(picked[0]) : (buttons.Count > 0 ? buttons.Count : axes.Count) + " controls");
            bool stays = buttons.Count > 0 && buttons.All(i => i >= Controls.FirstSwitch);
            bool dpad = buttons.Any(i => Btn[i].Sends == Sends.Gamepad && Btn[i].Code >= Controls.DPadUp && Btn[i].Code <= Controls.DPadRight);
            bool moves = buttons.Any(i => i >= Controls.FirstGear && MovesOf(i).Way == DialWay.Moves), switches = buttons.Any(Switches);
            string note = switches ? "This one " + (buttons.Contains(controls.Shift) ? "brings in the second set" : "switches the mouse on and off") + ", so it sends nothing itself. Change that further down."
                : moves ? "Sent at each move instead. Change that under " + (buttons.Any(i => i < Controls.FirstTuner) ? "Gear lever" : "Tuner") + " below."
                : dpad ? "A D-pad can't hold up and down, or left and right, at the same time." : stays ? "This stays on by itself, so a tap is usually better than holding a key down." : "";
            if (!any && slot >= 0) { Get<TextBlock>("ControlTitle").Text = Say.T(SlotName(slot)); note = "Nothing sends this yet."; }
            Get<TextBlock>("ControlNote").Text = Say.T(note);
            Show(Get<TextBlock>("ControlNote"), note != "");
            var kinds = Get<ComboBox>("Sends");
            var kindList = Kinds(axes.Count > 0);
            Fill(kinds, kindList.Select(k => (axes.Count > 0 ? AxisSendsNames : SendsNames)[(int)k]).ToList());
            kinds.IsEnabled = any && !moves && !switches;
            int kind = moves || switches ? -1 : buttons.Count > 0 ? Common(buttons.Select(i => (int)Btn[i].Sends)) : axes.Count > 0 ? Common(axes.Select(i => (int)Axs[i].Sends)) : -1;
            kinds.SelectedIndex = kind < 0 ? -1 : kindList.IndexOf((Sends)kind);
            var sends = (Sends)kind;
            bool one = any && kinds.SelectedIndex >= 0, axisKeys = one && axes.Count > 0 && sends == Sends.Key;

            Show(Get<StackPanel>("CodeBox"), one && sends != Sends.Nothing && sends != Sends.Same && !axisKeys && !(axes.Count > 0 && sends == Sends.Joystick));
            Show(Get<Button>("CatchKey"), one && sends == Sends.Key);
            var code = Get<ComboBox>("Code");
            if (one && buttons.Count > 0 && sends != Sends.Nothing && sends != Sends.Same)
            {
                Get<TextBlock>("CodeLabel").Text = Say.T(sends == Sends.Key ? "Which key" : sends == Sends.Macro ? "Which macro" : sends == Sends.Mouse ? "What it does" : "Which button");
                Fill(code, CodeNames(sends, true));
                int c = Common(buttons.Select(i => Btn[i].Code));
                code.SelectedIndex = c < 0 ? -1 : CodeIndex(sends, c);
            }
            else if (one && axes.Count > 0 && (sends == Sends.Gamepad || sends == Sends.Mouse))
            {
                Get<TextBlock>("CodeLabel").Text = Say.T(sends == Sends.Mouse ? "Moves" : "Which one");
                Fill(code, sends == Sends.Mouse ? Controls.MouseAxes : Controls.PadAxes);
                code.SelectedIndex = Common(axes.Select(i => Axs[i].A));
            }
            Show(Get<StackPanel>("WhenBox"), one && buttons.Count > 0 && sends != Sends.Nothing && sends != Sends.Same);
            if (buttons.Count > 0) Get<ComboBox>("When").SelectedIndex = Common(buttons.Select(i => (int)Btn[i].When));

            Show(Get<StackPanel>("HighBox"), axisKeys);
            Show(Get<StackPanel>("LowBox"), axisKeys && axes.Any(i => i < Controls.FirstPedal));
            Show(Get<CheckBox>("Reversed"), one && axes.Count > 0 && (sends == Sends.Gamepad || sends == Sends.Mouse));
            if (axisKeys)
            {
                Get<TextBlock>("LowLabel").Text = Say.T(LowNames[axes[0]]); Get<TextBlock>("HighLabel").Text = Say.T(HighNames[axes[0]]);
                Func<int, int> item = u => u < 0 ? -1 : u == 0 ? 0 : Controls.KeyIndex(u) + 1;
                Get<ComboBox>("LowKey").SelectedIndex = item(Common(axes.Select(i => Axs[i].A)));
                Get<ComboBox>("HighKey").SelectedIndex = item(Common(axes.Select(i => Axs[i].B)));
                Get<Slider>("KeyLevel").Value = Axs[axes[0]].Level;
                Get<TextBlock>("LevelText").Text = Say.T(Axs[axes[0]].Level + "% of the way");
            }
            if (axes.Count > 0) Get<CheckBox>("Reversed").IsChecked = axes.All(i => Axs[i].Reversed);
            Get<CheckBox>("HideJoystick").IsChecked = controls.HideJoystick;
            Get<TextBlock>("DevicesText").Text = Say.T("Windows sees " + controls.Devices() + "." + (controls.Any(Sends.Gamepad) && !separatePad ? " Some games list the Xbox controller a second time, as a plain gamepad." : ""));
            RefreshExtras(one, sends, buttons, axes);
            RefreshPictures();
            RefreshShow();
            RefreshGames();
            RefreshTest();
        }

        // ---- Live state --------------------------------------------------

        void ShowControls(Status s)
        {
            if (state != LinkState.Ready) s = new Status();
            ulong pressed = s.Controls & ~wasOn;
            for (int i = 0; i < items.Length; i++)
            {
                bool on;
                if (i < AxisRow) on = (s.Controls >> i & 1) != 0;
                else
                {
                    int v = s.Axes[i - AxisRow];
                    on = i - AxisRow >= Controls.FirstPedal ? v > 0x1000 : Math.Abs(v - 0x8000) > 0x1000;
                    // The aiming lever stays where it is left, so only light it while it moves.
                    if (i - AxisRow < 2)
                    {
                        if (Math.Abs(v - aimAt[i - AxisRow]) > 0x300) { aimAt[i - AxisRow] = v; aimLit[i - AxisRow] = 15; }
                        on = aimLit[i - AxisRow] > 0;
                        if (on) aimLit[i - AxisRow]--;
                    }
                }
                if ((items[i].Tag != null) != on) items[i].Tag = on ? "on" : null;
            }
            WatchCombo(s);
            WatchExtras(s);
            WatchAim(s);
            WatchShow(s);
            MovePictures(s, pressed);
            WatchTest(s);
            if (OnControls && !choosing && wasOn != 0 && pressed != 0 && Get<CheckBox>("SelectPressed").IsChecked == true)
                SelectRows(Enumerable.Range(0, Controls.Count).Where(i => (pressed >> i & 1) != 0));
            wasOn = s.Controls;
        }

        void ShowWaiting(Status s)
        {
            string text = null;
            if (state == LinkState.Ready && live.Mode == Mode.Effects && s.Step < live.Steps.Count)
            {
                var step = live.Steps[s.Step];
                if (step.Type == StepType.Press && step.Time == 0) text = "The start-up is waiting for " + Lights.ButtonNames[step.Arg] + ". Everything else works as usual meanwhile.";
                if (step.Type == StepType.Wave && step.Time == 0) text = "The light show runs until you press any button on the controller.";
            }
            var bar = Get<Border>("Waiting");
            if ((bar.Visibility == Visibility.Visible) == (text != null) && (text == null || Get<TextBlock>("WaitingText").Text == text)) return;
            Show(bar, text != null);
            if (text != null) Get<TextBlock>("WaitingText").Text = Say.T(text);
        }
    }
}
