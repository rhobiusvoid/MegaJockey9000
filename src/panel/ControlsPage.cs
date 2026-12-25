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

        static readonly string[] SendsNames = { "Joystick button", "Nothing", "Keyboard key", "Gamepad button" };
        static readonly string[] AxisSendsNames = { "Joystick axis", "Nothing", "Keyboard keys", "Gamepad stick or trigger" };

        bool OnControls { get { return Get<RadioButton>("ControlsPage").IsChecked == true; } }

        static bool SameLook(Lights a, Lights b) { return a.WithComboOf(b).Same(b); }

        void BuildControls()
        {
            var list = Get<ListBox>("ControlList");
            Action<string, IEnumerable<int>> group = (title, members) =>
            {
                var all = members.ToList();
                var head = new ListBoxItem { Content = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 12 }, Focusable = false, Cursor = Cursors.Hand };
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
                    items[m] = new ListBoxItem { Content = line, ToolTip = RowName(m) };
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
            BuildTest();
            list.SelectionChanged += (o, e) => { if (!filling) { slot = -1; Refresh(); } };
            SelectRows(new[] { AxisRow });

            foreach (var page in new[] { "LightsPage", "ControlsPage", "TestPage" }) Get<RadioButton>(page).Checked += (o, e) =>
            {
                Show(Get<Grid>("LightsMain"), !OnControls && !OnTest); Show(Get<ScrollViewer>("Side"), !OnControls && !OnTest);
                Show(Get<DockPanel>("ControlsMain"), OnControls); Show(Get<ScrollViewer>("ControlsSide"), OnControls);
                Show(Get<Border>("TestMain"), OnTest); Show(Get<ScrollViewer>("TestSide"), OnTest);
                Show(Get<StackPanel>("FileBar"), !OnTest); // presets and files hold lights or controls
                Refresh();
            };

            var kinds = Get<ComboBox>("Sends");
            kinds.SelectionChanged += (o, e) => { if (!filling && kinds.SelectedIndex >= 0) SetSends((Sends)kinds.SelectedIndex); };
            var code = Get<ComboBox>("Code");
            code.SelectionChanged += (o, e) => { if (!filling && code.SelectedIndex >= 0) SetCode(code.SelectedIndex); };
            foreach (var n in new[] { "For as long as it is on", "One tap when it goes on", "One tap when it goes on or off" }) Get<ComboBox>("When").Items.Add(n);
            Edit<ComboBox>("When", c => c.SelectionChanged += (o, e) => { if (!filling && c.SelectedIndex >= 0) { foreach (int i in PickedButtons()) controls.Buttons[i].When = (When)c.SelectedIndex; Refresh(); } });
            foreach (var n in new[] { "LowKey", "HighKey" })
            {
                var c = Get<ComboBox>(n); bool low = n == "LowKey";
                c.Items.Add("nothing");
                foreach (var k in Controls.Keys) c.Items.Add(k.Name);
                c.SelectionChanged += (o, e) => { if (!filling && c.SelectedIndex >= 0) SetAxisKey(low, c.SelectedIndex == 0 ? 0 : Controls.Keys[c.SelectedIndex - 1].Usage); };
            }
            var level = Get<Slider>("KeyLevel");
            level.ValueChanged += (o, e) => { if (!filling) { foreach (int i in PickedAxes()) controls.Axes[i].Level = (int)level.Value; Refresh(); } };
            Edit<CheckBox>("Reversed", c => c.Click += (o, e) => { foreach (int i in PickedAxes()) controls.Axes[i].B = c.IsChecked == true ? 1 : 0; Refresh(); });
            Edit<CheckBox>("HideJoystick", c => c.Click += (o, e) => { controls.HideJoystick = c.IsChecked == true; Refresh(); });

            Catch("CatchKey", u => { foreach (int i in PickedButtons()) controls.Buttons[i].Code = u; });
            Catch("CatchLow", u => { foreach (int i in PickedAxes()) controls.Axes[i].A = u; });
            Catch("CatchHigh", u => { foreach (int i in PickedAxes()) controls.Axes[i].B = u; });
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
        void Catch(string name, Action<int> set)
        {
            var b = Get<Button>(name);
            bool waiting = false;
            Action done = () => { waiting = false; b.Content = "Press a key"; };
            b.Click += (o, e) => { waiting = true; b.Content = "Waiting…"; b.Focus(); };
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
            foreach (int i in PickedButtons())
            {
                var b = controls.Buttons[i];
                if (b.Sends == s) continue;
                b.Sends = s;
                b.Code = s == Sends.Joystick ? i + 1 : s == Sends.Key ? 0x2C : 0;
                // A lever that stays in place would hold the key down for good.
                b.When = i >= Controls.FirstSwitch && (s == Sends.Key || s == Sends.Gamepad) ? When.TapOn : When.WhileOn;
            }
            foreach (int i in PickedAxes())
            {
                if (controls.Axes[i].Sends == s) continue;
                int[] pad = { 2, 3, 0, 0, 1, 4, 4, 5 };
                controls.Axes[i] = new AxisAction(s, s == Sends.Gamepad ? pad[i] : 0);
            }
            Refresh();
        }

        void SetCode(int index)
        {
            foreach (int i in PickedButtons())
            {
                var b = controls.Buttons[i];
                b.Code = b.Sends == Sends.Joystick ? index + 1 : b.Sends == Sends.Key ? Controls.Keys[index].Usage : index;
            }
            foreach (int i in PickedAxes()) controls.Axes[i].A = index;
            Refresh();
        }

        void SetAxisKey(bool low, int usage)
        {
            foreach (int i in PickedAxes()) if (low) controls.Axes[i].A = usage; else controls.Axes[i].B = usage;
            Refresh();
        }

        static void Show(UIElement e, bool visible) { e.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; }

        static void Fill(ComboBox c, IList<string> names)
        {
            if (c.Items.Count == names.Count && names.Count > 0 && (string)c.Items[0] == names[0]) return;
            c.Items.Clear();
            foreach (var n in names) c.Items.Add(n);
        }

        /// <summary>-1 if the values differ, which shows as nothing chosen.</summary>
        static int Common(IEnumerable<int> values) { var v = values.Distinct().ToList(); return v.Count == 1 ? v[0] : -1; }

        static readonly List<string> JoystickButtons = Enumerable.Range(1, Controls.Count).Select(i => "Button " + i + "  (" + Controls.Names[i - 1] + ")").ToList();
        static readonly string[] LowNames = { "To the left", "Up", "To the left", "To the left", "Up", "", "", "" }, HighNames = { "To the right", "Down", "To the right", "To the right", "Down", "Pressed", "Pressed", "Pressed" };

        /// <summary>Called from Refresh, with filling set.</summary>
        void RefreshControls()
        {
            if (items[0] == null) return;
            for (int i = 0; i < Controls.Count; i++) sendsText[i].Text = controls.Describe(i);
            for (int i = 0; i < Controls.AxisCount; i++) sendsText[AxisRow + i].Text = controls.DescribeAxis(i);
            for (int i = 0; i < items.Length; i++) AutomationProperties.SetName(items[i], RowName(i) + ", " + sendsText[i].Text);

            var picked = Picked().ToList();
            var buttons = PickedButtons();
            var axes = PickedAxes();
            bool any = picked.Count > 0;
            Get<TextBlock>("ControlTitle").Text = !any ? "No control selected" : picked.Count == 1 ? RowName(picked[0]) : (buttons.Count > 0 ? buttons.Count : axes.Count) + " controls";
            bool stays = buttons.Count > 0 && buttons.All(i => i >= Controls.FirstSwitch);
            bool dpad = buttons.Any(i => controls.Buttons[i].Sends == Sends.Gamepad && controls.Buttons[i].Code >= Controls.DPadUp && controls.Buttons[i].Code <= Controls.DPadRight);
            string note = dpad ? "A D-pad can't hold up and down, or left and right, at the same time." : stays ? "This stays on by itself, so a tap is usually better than holding a key down." : "";
            if (!any && slot >= 0) { Get<TextBlock>("ControlTitle").Text = SlotName(slot); note = "Nothing sends this yet."; }
            Get<TextBlock>("ControlNote").Text = note;
            Show(Get<TextBlock>("ControlNote"), note != "");
            var kinds = Get<ComboBox>("Sends");
            Fill(kinds, axes.Count > 0 ? AxisSendsNames : SendsNames);
            kinds.IsEnabled = any;
            kinds.SelectedIndex = buttons.Count > 0 ? Common(buttons.Select(i => (int)controls.Buttons[i].Sends)) : axes.Count > 0 ? Common(axes.Select(i => (int)controls.Axes[i].Sends)) : -1;
            var sends = (Sends)kinds.SelectedIndex;
            bool one = any && kinds.SelectedIndex >= 0, axisKeys = one && axes.Count > 0 && sends == Sends.Key;

            Show(Get<StackPanel>("CodeBox"), one && sends != Sends.Nothing && !axisKeys && !(axes.Count > 0 && sends == Sends.Joystick));
            Show(Get<Button>("CatchKey"), one && sends == Sends.Key);
            var code = Get<ComboBox>("Code");
            if (one && buttons.Count > 0 && sends != Sends.Nothing)
            {
                Get<TextBlock>("CodeLabel").Text = sends == Sends.Joystick ? "Which button" : sends == Sends.Key ? "Which key" : "Which button";
                Fill(code, sends == Sends.Joystick ? JoystickButtons : sends == Sends.Key ? Controls.Keys.Select(k => k.Name).ToList() : (IList<string>)Controls.PadButtons);
                int c = Common(buttons.Select(i => controls.Buttons[i].Code));
                code.SelectedIndex = c < 0 ? -1 : sends == Sends.Joystick ? c - 1 : sends == Sends.Key ? Controls.KeyIndex(c) : c;
            }
            else if (one && axes.Count > 0 && sends == Sends.Gamepad)
            {
                Get<TextBlock>("CodeLabel").Text = "Which one";
                Fill(code, Controls.PadAxes);
                code.SelectedIndex = Common(axes.Select(i => controls.Axes[i].A));
            }
            Show(Get<StackPanel>("WhenBox"), one && buttons.Count > 0 && sends != Sends.Nothing);
            if (buttons.Count > 0) Get<ComboBox>("When").SelectedIndex = Common(buttons.Select(i => (int)controls.Buttons[i].When));

            Show(Get<StackPanel>("HighBox"), axisKeys);
            Show(Get<StackPanel>("LowBox"), axisKeys && axes.Any(i => i < Controls.FirstPedal));
            Show(Get<CheckBox>("Reversed"), one && axes.Count > 0 && sends == Sends.Gamepad);
            if (axisKeys)
            {
                Get<TextBlock>("LowLabel").Text = LowNames[axes[0]]; Get<TextBlock>("HighLabel").Text = HighNames[axes[0]];
                Func<int, int> item = u => u < 0 ? -1 : u == 0 ? 0 : Controls.KeyIndex(u) + 1;
                Get<ComboBox>("LowKey").SelectedIndex = item(Common(axes.Select(i => controls.Axes[i].A)));
                Get<ComboBox>("HighKey").SelectedIndex = item(Common(axes.Select(i => controls.Axes[i].B)));
                Get<Slider>("KeyLevel").Value = controls.Axes[axes[0]].Level;
                Get<TextBlock>("LevelText").Text = controls.Axes[axes[0]].Level + "% of the way";
            }
            if (axes.Count > 0) Get<CheckBox>("Reversed").IsChecked = axes.All(i => controls.Axes[i].B == 1);
            Get<CheckBox>("HideJoystick").IsChecked = controls.HideJoystick;
            Get<TextBlock>("DevicesText").Text = "Windows sees " + controls.Devices() + "." + (controls.Any(Sends.Gamepad) ? " Some games list the Xbox controller a second time, as a plain gamepad." : "");
            RefreshPictures();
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
            if (text != null) Get<TextBlock>("WaitingText").Text = text;
        }
    }
}
