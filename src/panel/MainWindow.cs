using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace MegaJockey
{
    /// <summary>The window. Edits go to the controller at once; saving makes them stick.</summary>
    partial class MainWindow
    {
        public readonly Window Window;
        public event Action<byte[]> Send = delegate { };

        Lights live = Lights.Game(), saved = Lights.Game();
        LinkState state = LinkState.Searching;
        bool filling;                                    // controls are being set from code
        int playing = 255;
        readonly ToggleButton[] lamps = new ToggleButton[42];  // by lamp number
        readonly int[] shown = new int[42];
        readonly List<Action> refresh = new List<Action>();

        static readonly Color Unlit = Color.FromRgb(0x06, 0x20, 0x3F);
        // The buttons' light in the pictures: like the test screen, green or blue
        static readonly Color[][] Glows = { new[] { Color.FromRgb(0xD2, 0xF6, 0xFF), Color.FromRgb(0x6F, 0xD8, 0xF0) }, new[] { Color.FromRgb(0xB4, 0xFF, 0xA8), Color.FromRgb(0x3E, 0xE0, 0x5A) }, new[] { Color.FromRgb(0x9C, 0xC8, 0xFF), Color.FromRgb(0x3C, 0x86, 0xFF) } };
        static Color Lit = Glows[0][0], Halo = Glows[0][1];
        const int GearR = 35, FirstLamp = 4;

        T Get<T>(string name) where T : class { return (T)Window.FindName(name); }

        public MainWindow()
        {
            using (var s = typeof(MainWindow).Assembly.GetManifestResourceStream("MainWindow.xaml")) Window = (Window)XamlReader.Load(s);
            using (var s = typeof(MainWindow).Assembly.GetManifestResourceStream("app.ico"))
                Window.Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Darken(Window);
            QuietWheel();
            BuildKeys();
            BuildPanel();
            BuildSide();
            BuildStartup();
            BuildControls();
            BuildBars();
            Select(new[] { FirstLamp });
            Refresh();
            ShowStatus(new Status());
            Say.Translate(Window);
        }

        /// <summary>Turning the wheel over a closed list would change it unnoticed. It scrolls the page instead.</summary>
        void QuietWheel()
        {
            Window.PreviewMouseWheel += (o, e) =>
            {
                var at = e.OriginalSource as DependencyObject;
                while (at is Visual && !(at is ComboBox)) at = VisualTreeHelper.GetParent(at);
                var list = at as ComboBox;
                if (list == null || list.IsDropDownOpen) return;
                e.Handled = true;
                var above = VisualTreeHelper.GetParent(list) as UIElement;
                if (above != null) above.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = list });
            };
        }

        // ---- The panel --------------------------------------------------

        /// <summary>The same drawing as on the Controls page. Controls without a light are only outlines.</summary>
        void BuildPanel()
        {
            var c = Get<Canvas>("Panel");
            // Only the blocks have lights, so the lever tops and pedals are left out.
            c.RenderTransform = new TranslateTransform(0, -122);
            lightBlocks = DrawBlocks(c, (row, label, lx, ly, lw, align, x, y, w, h, round) =>
            {
                int lamp = row >= Controls.FirstGear && row < Controls.FirstTuner ? GearR + row - Controls.FirstGear
                    : row < AxisRow && Lights.ButtonNames.Contains(Controls.Names[row]) ? row + 1 : 0;
                if (row >= AxisRow) return Write(c, label, 168, ly, 168, 11.5, Unlighted); // no box, so centred
                var name = Write(c, label, lx, ly, lw, 11.5, lamp > 0 ? Ink : Unlighted, align);
                if (lamp > 0) AddLamp(lamp, Controls.Names[row], x, y, w, h);
                else Put(c, new Border { Width = w - 2, Height = h - 2, CornerRadius = new CornerRadius(round ? 40 : 5), BorderThickness = new Thickness(1), BorderBrush = Dim, IsHitTestVisible = false }, x + 1, y + 1);
                return name;
            });
        }

        void AddLamp(int lamp, string name, double x, double y, double width, double height)
        {
            var b = new ToggleButton { Width = width, Height = height, Style = (Style)Window.Resources["Lamp"], ToolTip = Say.T(name), Background = new SolidColorBrush(Unlit) };
            AutomationProperties.SetName(b, Say.T(name));
            b.Click += (o, e) =>
            {
                bool add = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
                var keep = add ? Selected().Where(l => l != lamp).ToList() : new List<int>();
                if (!add || b.IsChecked == true) keep.Add(lamp);
                if (keep.Count == 0) keep.Add(lamp);
                Select(keep);
            };
            Put(Get<Canvas>("Panel"), b, x, y);
            lamps[lamp] = b;
        }

        IEnumerable<int> Selected() { return Enumerable.Range(FirstLamp, 38).Where(l => lamps[l] != null && lamps[l].IsChecked == true); }
        List<int> SelectedButtons() { return Selected().Where(l => l < GearR).Select(l => l - FirstLamp).ToList(); }

        void Select(IEnumerable<int> which)
        {
            var set = new HashSet<int>(which);
            for (int l = FirstLamp; l < lamps.Length; l++) if (lamps[l] != null) lamps[l].IsChecked = set.Contains(l);
            Get<ListBox>("Steps").SelectedIndex = -1;
            Refresh();
        }

        static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }

        void Glow(int lamp, int level)
        {
            if (shown[lamp] == level) return;
            shown[lamp] = level;
            // Lamps look much brighter than their number at the low end.
            double t = Math.Pow(level / 15.0, 0.6);
            var b = lamps[lamp];
            b.Background = new SolidColorBrush(Mix(Unlit, Lit, t));
            b.Effect = level == 0 ? null : new DropShadowEffect { Color = Halo, ShadowDepth = 0, BlurRadius = 6 + 16 * t, Opacity = 0.9 * t };
        }

        // ---- Side panel -------------------------------------------------

        static readonly Does[] BehaviourOrder = { Does.Flare, Does.Toggle, Does.PulseHeld, Does.TogglePulse, Does.Invert, Does.Steady, Does.Pulse, Does.Blink, Does.Dark };
        static readonly string[] BehaviourNames = { "Lights while held, then fades", "Stays lit until pressed again", "Pulses while held", "Pulses until pressed again",
            "Goes dark while held", "Always lit", "Always pulses", "Always blinks", "Never lit" };

        /// <summary>A list that edits every selected button's light.</summary>
        void LightChoice(string name, IList<string> items, Func<Light, int> get, Action<Light, int> set)
        {
            Choice(name, items,
                () => { var b = SelectedButtons(); return b.Count == 0 || b.Any(i => get(live.Buttons[i]) != get(live.Buttons[b[0]])) ? -1 : get(live.Buttons[b[0]]); },
                v => SelectedButtons().ForEach(i => set(live.Buttons[i], v)));
        }

        /// <summary>Fills a list, and calls set when the person picks something.</summary>
        void Choice(string name, IList<string> items, Func<int> get, Action<int> set)
        {
            var c = Get<ComboBox>(name);
            foreach (var i in items) c.Items.Add(Say.T(i));
            refresh.Add(() => c.SelectedIndex = get());
            c.SelectionChanged += (o, e) => { if (!filling && c.SelectedIndex >= 0) { set(c.SelectedIndex); Changed(); } };
        }

        static string Seconds(double s) { return s < 0.095 ? s.ToString("0.00") + " s" : s < 10 ? s.ToString("0.0") + " s" : s.ToString("0") + " s"; }

        // Rates the sliders step through, slowest first; see Lights.Attack.
        static readonly int[] Rates = { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 80, 120, 240 };
        static int Nearest(int rate) { return Enumerable.Range(0, Rates.Length).OrderBy(i => Math.Abs(Rates[i] - rate)).First(); }

        void AddSlider(string label, int max, Func<int> get, Action<int> set, Func<int, string> text)
        {
            var grid = Get<Grid>("Sliders");
            int row = grid.RowDefinitions.Count;
            if (row == 0)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            }
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            var name = new TextBlock { Text = Say.T(label), VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider { Maximum = max, IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, LargeChange = 3, VerticalAlignment = VerticalAlignment.Center };
            var value = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            AutomationProperties.SetName(slider, Say.T(label));
            foreach (var pair in new[] { Tuple.Create((UIElement)name, 0), Tuple.Create((UIElement)slider, 1), Tuple.Create((UIElement)value, 2) })
            {
                Grid.SetRow(pair.Item1, row); Grid.SetColumn(pair.Item1, pair.Item2);
                grid.Children.Add(pair.Item1);
            }
            refresh.Add(() => { slider.Value = get(); value.Text = Say.T(text(get())); });
            slider.ValueChanged += (o, e) => { if (!filling) { set((int)slider.Value); Changed(); } };
        }

        static readonly int[] IdleTimes = { 0, 1, 2, 5, 10, 15, 30, 60 };

        void BuildSide()
        {
            LightChoice("Behaviour", BehaviourNames, l => Array.IndexOf(BehaviourOrder, l.Does), (l, v) => l.Does = BehaviourOrder[v]);
            LightChoice("Follows", new[] { "nothing else" }.Concat(Controls.Linkable).ToList(), l => l.Follows + 1, (l, v) => l.Follows = v - 1);
            LightChoice("Dim", new[] { "As for all lights", "Off" }.Concat(Enumerable.Range(1, 15).Select(i => i == 1 ? "1 (flickers)" : i.ToString())).ToList(), l => l.Dim + 1, (l, v) => l.Dim = v - 1);
            // Quickest first, like the sliders below.
            Func<double, IList<string>> times = frames => new[] { "As for all lights" }.Concat(Rates.Reverse().Select(r => Seconds(frames / r))).ToList();
            Func<int, int> toItem = rate => rate == 0 ? 0 : Rates.Length - Nearest(rate), fromItem = v => v == 0 ? 0 : Rates[Rates.Length - v];
            LightChoice("OwnAttack", times(8), l => toItem(l.Attack), (l, v) => l.Attack = fromItem(v));
            LightChoice("OwnRelease", times(8), l => toItem(l.Release), (l, v) => l.Release = fromItem(v));
            LightChoice("OwnPulse", times(16), l => toItem(l.Pulse), (l, v) => l.Pulse = fromItem(v));
            var bright = Get<Slider>("Brightness");
            bright.ValueChanged += (o, e) => { if (!filling) { SelectedButtons().ForEach(i => live.Buttons[i].Brightness = (int)bright.Value); Changed(); } };
            Get<Button>("SelectAll").Click += (o, e) => Select(Enumerable.Range(FirstLamp, Lights.ButtonCount));
            Get<Button>("Find").Click += (o, e) => LightUp(Selected());
            turnTimer.Tick += (o, e) => NextTurn();

            Choice("LightMode", new[] { "Off", "Simple: lit while held", "Full effects" }, () => (int)live.Mode, v => live.Mode = (Mode)v);
            Func<int, string> level = v => v == 0 ? "off" : v.ToString();
            AddSlider("When pressed", 15, () => live.Pressed, v => live.Pressed = v, level);
            AddSlider("Otherwise", 15, () => live.IdleLevel, v => live.IdleLevel = v, level);
            AddSlider("Current gear", 15, () => live.Gear, v => live.Gear = v, level);
            int last = Rates.Length - 1; // times run left to right from quick to slow
            AddSlider("Light up in", last, () => last - Nearest(live.Attack), v => live.Attack = Rates[last - v], v => Seconds(8.0 / Rates[last - v]));
            AddSlider("Fade out in", last, () => last - Nearest(live.Release), v => live.Release = Rates[last - v], v => Seconds(8.0 / Rates[last - v]));
            AddSlider("Pulse every", last, () => last - Nearest(live.Pulse), v => live.Pulse = Rates[last - v], v => Seconds(16.0 / Rates[last - v]));

            foreach (var pair in new[] { Tuple.Create("ShowSwitches", (Func<bool>)(() => live.ShowsSwitches), (Action<bool>)(v => live.ShowSwitches(v))), Tuple.Create("ShowAim", (Func<bool>)(() => live.ShowsAim), (Action<bool>)(v => live.ShowAim(v))) })
            {
                var tick = Get<CheckBox>(pair.Item1);
                refresh.Add(() => tick.IsChecked = pair.Item2());
                tick.Click += (o, e) => { pair.Item3(tick.IsChecked == true); Changed(); };
            }

            BuildAim();

            Choice("IdleAfter", IdleTimes.Select(m => m == 0 ? "Never" : m == 1 ? "After 1 minute" : "After " + m + " minutes").ToList(),
                () => Enumerable.Range(0, IdleTimes.Length).OrderBy(i => Math.Abs(IdleTimes[i] - live.IdleMinutes)).First(),
                v => { live.IdleMinutes = IdleTimes[v]; if (v > 0 && live.IdleEffect == Idle.Nothing) live.IdleEffect = Idle.Dark; });
            var effects = new[] { Idle.Dark, Idle.Breathe, Idle.Wave, Idle.Flicker, Idle.Radar, Idle.Alarm, Idle.LowAmmo, Idle.Own };
            Choice("IdleEffect", new[] { "go dark", "breathe", "title screen", "flicker", "radar sweep", "alarm", "low ammo", "my light show" }, () => Math.Max(0, Array.IndexOf(effects, live.IdleEffect)), v => live.IdleEffect = effects[v]);
            Get<Button>("TryIdle").Click += (o, e) =>
            {
                if (live.IdleEffect == Idle.Nothing) { live.IdleEffect = Idle.Dark; Changed(); }
                Send(live.EncodeProfile(Lights.IdleNow));
            };
        }

        // ---- Lights that show the aiming lever ----------------------------

        static readonly int[] AimRests = { 0, 1, 2, 3, 5, 10, 30, Lights.AimStays };
        Polyline aimLine;
        Ellipse aimDot;

        void BuildAim()
        {
            var g = Get<Canvas>("AimGraph");
            for (int i = 1; i < 3; i++) g.Children.Add(new Line { Y1 = i * g.Height / 3, Y2 = i * g.Height / 3, X2 = g.Width, Stroke = Paint(0x14283A), StrokeThickness = 1 });
            aimLine = new Polyline { Stroke = Bright, StrokeThickness = 2 }; g.Children.Add(aimLine);
            aimDot = Put(g, new Ellipse { Width = 9, Height = 9, Fill = Green }, 0, 0);
            var start = Get<Slider>("AimStart"); var bend = Get<Slider>("AimBend");
            start.ValueChanged += (o, e) => { if (!filling) { live.AimStart = (int)start.Value; Changed(); } };
            var dead = Get<Slider>("AimDead");
            dead.ValueChanged += (o, e) => { if (!filling) { live.AimDead = (int)dead.Value; Changed(); } };
            bend.ValueChanged += (o, e) => { if (!filling) { live.AimBend = (int)bend.Value; Changed(); } };
            Choice("AimRest", AimRests.Select(t => t == 0 ? "Not at all" : t == Lights.AimStays ? "For as long as it is there" : t == 1 ? "For 1 second" : "For " + t + " seconds").ToList(),
                () => Enumerable.Range(0, AimRests.Length).OrderBy(i => Math.Abs(AimRests[i] - live.AimRest)).First(), v => live.AimRest = AimRests[v]);
            refresh.Add(() =>
            {
                Get<StackPanel>("AimBox").Visibility = live.FollowsAim ? Visibility.Visible : Visibility.Collapsed;
                start.Value = live.AimStart; bend.Value = live.AimBend; dead.Value = live.AimDead;
                Get<TextBlock>("AimDeadText").Text = Say.T(live.AimDead + "%");
                Get<TextBlock>("AimStartText").Text = Say.T(live.AimStart.ToString());
                Get<TextBlock>("AimBendText").Text = Say.T(BendText(live.AimBend));
                aimLine.Points = new PointCollection(Enumerable.Range(0, 73).Select(i => new Point(i / 72.0 * g.Width, g.Height - 2 - (g.Height - 6) * live.AimLevel(Math.Max(0.0001, i / 72.0)) / 15)));
            });
        }

        void WatchAim(Status s)
        {
            if (!OnLights || !live.FollowsAim) return;
            var g = Get<Canvas>("AimGraph");
            double x = cal.Lean(s.Raw, live.AimDead);
            Canvas.SetLeft(aimDot, x * g.Width - 4.5);
            Canvas.SetTop(aimDot, g.Height - 2 - (g.Height - 6) * live.AimLevel(x) / 15 - 4.5);
        }
        static string BendText(int bend) { return bend == 0 ? "even" : bend > 0 ? bend + "% finer" : -bend + "% quicker"; }

        /// <summary>Lights lamps for a moment whatever the settings, so they can be found.</summary>
        readonly System.Windows.Threading.DispatcherTimer turnTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        readonly Queue<ulong> turns = new Queue<ulong>();
        /// <summary>Shows where lights are. More than can be on at once take turns.</summary>
        void LightUp(IEnumerable<int> which)
        {
            turns.Clear();
            foreach (ulong t in Lights.Turns(which.Aggregate(0UL, (v, l) => v | 1UL << l - FirstLamp))) turns.Enqueue(t);
            NextTurn();
        }
        void NextTurn()
        {
            turnTimer.Stop();
            if (turns.Count == 0) return;
            ulong now = turns.Dequeue();
            var r = new byte[22];
            r[0] = 2; r[1] = 12; // tenths of a second
            for (int i = 0; i < Lights.LampCount; i++) if ((now >> i & 1) != 0) r[(i + FirstLamp) / 2] |= (byte)(15 << ((i + FirstLamp) % 2 * 4));
            Send(r);
            if (turns.Count > 0) turnTimer.Start();
        }

        // ---- Start-up ---------------------------------------------------

        static readonly string[] StepNames = { "Wait for a button", "Pause", "Sweep", "Everything on", "Light show", "Flash" };
        static readonly string[] SweepNames = { "As in the game", "Backwards", "Scattered" };
        static readonly string[] ShowNames = { "Title screen (Line of Contact)", "Flicker (Line of Contact)", "Radar sweep", "Alarm", "Low ammo", "My light show" };
        static readonly int[] StepDefaults = { 0, 10, 4, 3, 30, 5 };
        // Where a step's slider stops matter more than its full range.
        static readonly int[] StepMax = { 60, 100, 30, 3, 150, 5 };

        static string Describe(Step s)
        {
            switch (s.Type)
            {
                case StepType.Press: return Lights.ButtonNames[s.Arg];
                case StepType.Sweep: return SweepNames[s.Arg];
                case StepType.Wave: return ShowNames[s.Arg].Split('(')[0].TrimEnd() + ", " + (s.Time == 0 ? "any button ends it" : StepTimeText(s));
                default: return StepTimeText(s);
            }
        }
        static string StepTimeText(Step s)
        {
            s = new Step(s.Type, s.Arg, Math.Min(s.Time, Lights.Longest(s.Type)));
            switch (s.Type)
            {
                case StepType.Press: return s.Time == 0 ? "as long as it takes" : s.Time + " s, then goes on";
                case StepType.Wave: return s.Time == 0 ? "until any button is pressed" : Seconds(s.Time / 10.0);
                case StepType.Sweep: return Seconds((21 * s.Time + 16) / 30.0);
                case StepType.Flash: return Seconds(2.3 * s.Time / 30.0);
                default: return Seconds(s.Time / 10.0);
            }
        }

        Step CurrentStep() { int i = Get<ListBox>("Steps").SelectedIndex; return i >= 0 && i < live.Steps.Count ? live.Steps[i] : null; }

        void BuildStartup()
        {
            var list = Get<ListBox>("Steps");
            var time = Get<Slider>("StepTime");
            var on = Get<CheckBox>("Startup");
            var arg = Get<ComboBox>("StepArg");

            refresh.Add(() => on.IsChecked = live.Startup);
            on.Click += (o, e) => { live.Startup = on.IsChecked == true; Changed(); };
            Choice("RestartWith", new[] { "nothing" }.Concat(Lights.ButtonNames).ToList(), () => live.RestartButton + 1, v => live.RestartButton = v - 1);

            list.SelectionChanged += (o, e) =>
            {
                if (filling || list.SelectedIndex < 0) return;
                foreach (var l in lamps) if (l != null) l.IsChecked = false;
                Refresh();
            };
            list.KeyDown += (o, e) => { if (e.Key == Key.Delete) RemoveStep(); };

            Choice("StepKind", StepNames, () => { var s = CurrentStep(); return s == null ? -1 : (int)s.Type; }, v =>
            {
                var s = CurrentStep();
                s.Type = (StepType)v;
                s.Arg = s.Type == StepType.Press ? Lights.Button("Start") : 0;
                s.Time = StepDefaults[v];
            });
            arg.SelectionChanged += (o, e) => { if (!filling && arg.SelectedIndex >= 0) { CurrentStep().Arg = arg.SelectedIndex; Changed(); } };
            time.ValueChanged += (o, e) => { if (!filling) { CurrentStep().Time = (int)time.Value; Changed(); } };
            Get<Button>("StepLeft").Click += (o, e) => MoveStep(-1);
            Get<Button>("StepRight").Click += (o, e) => MoveStep(1);
            Get<Button>("StepRemove").Click += (o, e) => RemoveStep();
            Get<Button>("AddStep").Click += (o, e) =>
            {
                int at = list.SelectedIndex < 0 ? live.Steps.Count : list.SelectedIndex + 1;
                live.Steps.Insert(at, new Step(StepType.Sweep, 0, StepDefaults[(int)StepType.Sweep]));
                foreach (var l in lamps) if (l != null) l.IsChecked = false;
                Changed(at);
            };
            Get<Button>("SkipStartup").Click += (o, e) => Send(live.EncodeProfile(Lights.Skip));
            Get<Button>("Play").Click += (o, e) =>
            {
                // Playing a start-up that is switched off would do nothing.
                if (!live.Startup) { live.Startup = true; Changed(); }
                Send(live.EncodeProfile(Lights.Restart));
            };
        }

        void MoveStep(int by)
        {
            int i = Get<ListBox>("Steps").SelectedIndex, to = i + by;
            if (i < 0 || to < 0 || to >= live.Steps.Count) return;
            var s = live.Steps[i];
            live.Steps.RemoveAt(i);
            live.Steps.Insert(to, s);
            Changed(to);
        }

        void RemoveStep()
        {
            int i = Get<ListBox>("Steps").SelectedIndex;
            if (i < 0) return;
            live.Steps.RemoveAt(i);
            if (live.Steps.Count == 0) { Changed(); Select(new[] { FirstLamp }); }
            else Changed(Math.Min(i, live.Steps.Count - 1));
        }

        void RefreshSteps(int select)
        {
            var list = Get<ListBox>("Steps");
            // Items are reused so that the list keeps keyboard focus.
            while (list.Items.Count > live.Steps.Count) list.Items.RemoveAt(list.Items.Count - 1);
            while (list.Items.Count < live.Steps.Count) list.Items.Add(new ListBoxItem());
            for (int i = 0; i < live.Steps.Count; i++)
            {
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = i + 1 + "  " + Say.T(StepNames[(int)live.Steps[i].Type]), FontWeight = FontWeights.SemiBold, FontSize = 12 });
                text.Children.Add(new TextBlock { Text = Say.T(Describe(live.Steps[i])), FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA8, 0xB3)), TextWrapping = TextWrapping.Wrap });
                var item = (ListBoxItem)list.Items[i];
                item.Content = text;
                item.Tag = i == playing ? "playing" : null;
                AutomationProperties.SetName(item, Say.T("Step " + (i + 1) + ", " + StepNames[(int)live.Steps[i].Type] + ", " + Describe(live.Steps[i])));
            }
            list.SelectedIndex = select < live.Steps.Count ? select : -1;
            Get<TextBlock>("NoSteps").Visibility = live.Steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("AddStep").IsEnabled = live.Steps.Count < Lights.MaxSteps;
            Get<Button>("Play").IsEnabled = live.Steps.Count > 0 && state == LinkState.Ready && live.Mode == Mode.Effects;
        }

        void RefreshEditors()
        {
            var step = CurrentStep();
            Get<StackPanel>("StepEditor").Visibility = step != null ? Visibility.Visible : Visibility.Collapsed;
            Get<StackPanel>("ButtonEditor").Visibility = step == null ? Visibility.Visible : Visibility.Collapsed;
            if (step != null)
            {
                int i = Get<ListBox>("Steps").SelectedIndex;
                var arg = Get<ComboBox>("StepArg");
                Get<TextBlock>("StepTitle").Text = Say.T("Step " + (i + 1) + " of " + live.Steps.Count);
                Get<StackPanel>("StepArgBox").Visibility = step.Type == StepType.Press || step.Type == StepType.Sweep || step.Type == StepType.Wave ? Visibility.Visible : Visibility.Collapsed;
                Get<TextBlock>("StepArgLabel").Text = Say.T(step.Type == StepType.Press ? "Button that pulses until pressed" : step.Type == StepType.Wave ? "Which one" : "Order");
                AutomationProperties.SetName(arg, Say.T(Get<TextBlock>("StepArgLabel").Text));
                arg.Items.Clear();
                foreach (var n in step.Type == StepType.Press ? Lights.ButtonNames : step.Type == StepType.Wave ? ShowNames : SweepNames) arg.Items.Add(Say.T(n));
                arg.SelectedIndex = step.Arg < arg.Items.Count ? step.Arg : -1;
                Get<TextBlock>("StepTimeLabel").Text = Say.T(step.Type == StepType.Press ? "Waits" : "Takes");
                Get<TextBlock>("StepTimeText").Text = Say.T(StepTimeText(step));
                var time = Get<Slider>("StepTime");
                time.Minimum = Lights.MinTime(step.Type);
                int longest = Lights.Longest(step.Type);
                time.Maximum = Math.Max(StepMax[(int)step.Type], Math.Min(step.Time, longest));
                time.Value = Math.Min(step.Time, longest);
                Show(Get<TextBlock>("StepNote"), step.Type == StepType.Glow || step.Type == StepType.Flash);
                Get<Button>("StepLeft").IsEnabled = i > 0;
                Get<Button>("StepRight").IsEnabled = i < live.Steps.Count - 1;
                return;
            }
            var picked = Selected().ToList();
            var b = SelectedButtons();
            Get<TextBlock>("ButtonTitle").Text = Say.T(picked.Count == 1 ? (string)lamps[picked[0]].ToolTip : picked.Count + " lights");
            Get<TextBlock>("ButtonNote").Text = Say.T(b.Count == 0 ? "Gear lights follow the lever. Set their brightness below." : "Ctrl+click the panel to pick several.");
            Get<StackPanel>("ButtonFields").Visibility = b.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (b.Count == 0) return;
            int first = live.Buttons[b[0]].Brightness;
            Get<Slider>("Brightness").Value = b.Max(i => live.Buttons[i].Brightness);
            Get<TextBlock>("BrightnessText").Text = Say.T(b.Any(i => live.Buttons[i].Brightness != first) ? "mixed" : first == 0 ? "off" : first.ToString());
            Get<TextBlock>("ButtonFlicker").Visibility = b.Any(live.Flickers) ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("Find").IsEnabled = state == LinkState.Ready;
        }

        // ---- Bars -------------------------------------------------------

        void BuildBars()
        {
            var presets = Get<ComboBox>("Presets");
            refresh.Add(() =>
            {
                var names = OnControls ? Controls.PresetNames : OnShow ? ShowPresets : Lights.PresetNames;
                Get<TextBlock>("PresetLabel").Text = Say.T(OnControls ? "Controls presets" : OnShow ? "Light show presets" : "Lights presets");
                Fill(presets, names);
                presets.SelectedIndex = OnShow ? Array.FindIndex(names, n => SameFrames(ShowPreset(n), live.Frames)) : OnControls ? Array.FindIndex(names, n => Controls.Preset(n).Same(controls)) : Array.FindIndex(names, n => SameLook(Lights.Preset(n), live));
            });
            presets.SelectionChanged += (o, e) =>
            {
                if (filling || presets.SelectedIndex < 0) return;
                if (OnShow) { live.Frames = ShowPreset(ShowPresets[presets.SelectedIndex]); frame = 0; Changed(); }
                else if (OnControls) { controls = Controls.Preset(Controls.PresetNames[presets.SelectedIndex]); ShowFittingPicture(); Refresh(); }
                else Replace(Lights.Preset(Lights.PresetNames[presets.SelectedIndex]).WithOwnOf(live));
            };

            Func<string> filter = () => OnControls ? "Mega Jockey controls (*.mjcontrols)|*.mjcontrols" : "Mega Jockey lights (*.mjlights)|*.mjlights";
            Get<Button>("OpenFile").Click += (o, e) =>
            {
                var d = new OpenFileDialog { Filter = filter() };
                if (d.ShowDialog(Window) != true) return;
                try
                {
                    if (OnControls) { controls = Controls.FromJson(File.ReadAllText(d.FileName)); ShowFittingPicture(); Refresh(); }
                    else Replace(Lights.FromJson(File.ReadAllText(d.FileName)).WithOwnOf(live));
                }
                catch (FormatException x) { Tell("Could not open the file. " + x.Message); }
                catch (IOException x) { Tell("Could not open the file. " + x.Message); }
                catch (UnauthorizedAccessException x) { Tell("Could not open the file. " + x.Message); }
            };
            Get<Button>("SaveFile").Click += (o, e) =>
            {
                var d = new SaveFileDialog { Filter = filter(), FileName = OnControls ? "My controls" : "My lights" };
                if (d.ShowDialog(Window) != true) return;
                try { File.WriteAllText(d.FileName, OnControls ? controls.ToJson() : live.ToJson()); }
                catch (IOException x) { Tell("Could not save the file. " + x.Message); }
                catch (UnauthorizedAccessException x) { Tell("Could not save the file. " + x.Message); }
            };
            Get<Button>("Revert").Click += (o, e) => Undo();
            Get<Button>("SaveController").Click += (o, e) => Save();
            Get<Button>("Switch").Click += (o, e) => SwitchMode(state == LinkState.RawMode);
            Window.Closing += Closing;
        }

        void Undo()
        {
            controls = Kept.Clone();
            if (!cal.Same(savedCal)) { cal = savedCal.Clone(); Send(cal.Encode(0)); }
            SendCurves();
            Replace(saved.Clone());
        }

        void Tell(string text) { Ask(text, "OK"); }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);
        /// <summary>A dark title bar, on versions of Windows that have one.</summary>
        static void Darken(Window w)
        {
            w.SourceInitialized += (o, e) =>
            {
                int on = 1; var handle = new WindowInteropHelper(w).Handle;
                if (DwmSetWindowAttribute(handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(handle, 19, ref on, 4); // 19 before Windows 10 2004
            };
        }

        /// <summary>A message in the look of the program. Returns the button chosen, or the last one when closed.</summary>
        int Ask(string text, params string[] answers)
        {
            int answer = answers.Length - 1;
            var box = MessageWindow(text, answers, i => answer = i);
            if (Window.IsVisible) box.Owner = Window; else box.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            box.ShowDialog();
            return answer;
        }
        internal Window MessageWindow(string text, string[] answers, Action<int> chosen)
        {
            var box = new Window { Title = Window.Title, Resources = Window.Resources, Background = Window.Background, Foreground = Window.Foreground, FontFamily = Window.FontFamily, FontSize = Window.FontSize,
                Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, UseLayoutRounding = true };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            for (int i = 0; i < answers.Length; i++)
            {
                int n = i;
                var b = new Button { Content = Say.T(answers[i]), MinWidth = 80, Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0), IsDefault = i == 0, IsCancel = i == answers.Length - 1 };
                b.Click += (o, e) => { chosen(n); box.Close(); };
                row.Children.Add(b);
            }
            var all = new StackPanel { Margin = new Thickness(20) };
            all.Children.Add(new TextBlock { Text = Say.T(text), TextWrapping = TextWrapping.Wrap });
            all.Children.Add(row);
            box.Content = all;
            Darken(box);
            return box;
        }

        void Save()
        {
            if (editing != null) { StopEditing(true); if (!Unsaved) return; }
            Send(live.EncodeSettings(Lights.Save));
            Send(live.EncodeProfile(Lights.Save));
            Send(cal.Encode(Lights.Save));
            saved = live.Clone();
            savedCal = cal.Clone();
            // Last, because the controller may restart after this one.
            if (!live.EncodeShow(0).SequenceEqual(keptShow)) { Send(live.EncodeShow(Lights.Save)); keptShow = live.EncodeShow(0); }
            if (!controls.Same(savedControls)) foreach (var part in controls.EncodeAll()) Send(part);
            savedControls = controls.Clone();
            SavedForGame();
            Refresh();
        }

        bool Unsaved { get { return !(live.Same(saved) && controls.Same(Kept) && cal.Same(savedCal)); } }

        void Closing(object o, CancelEventArgs e)
        {
            int answer = state != LinkState.Ready || !Unsaved ? 1 : Ask("Save your changes? Otherwise lights and calibration last until the controller is unplugged, and controls are not changed.", "Save", "Don't save", "Cancel");
            if (answer == 0) Save();
            e.Cancel = answer == 2;
            if (answer != 2 && showPlaying) StopShow();
        }

        /// <summary>Asks the service that comes with the driver; without it, asks for administrator rights.</summary>
        void SwitchMode(bool native)
        {
            try
            {
                using (var service = new ServiceController("MegaJockeySwitch")) service.ExecuteCommand(native ? 129 : 128);
                Get<Button>("Switch").IsEnabled = false; // until the controller is back
                Get<TextBlock>("Connection").Text = Say.T("Switching…");
                return;
            }
            catch (InvalidOperationException) { }
            var tool = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mjctl.exe");
            try { Process.Start(new ProcessStartInfo(tool, native ? "native" : "raw") { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden }); }
            catch (Win32Exception x) { if (x.NativeErrorCode != 1223) Tell("Could not start mjctl.exe. " + x.Message); } // 1223: declined
        }

        // ---- Keeping it all together -------------------------------------

        void Replace(Lights l)
        {
            live = l;
            Changed();
        }

        void Changed() { Changed(Get<ListBox>("Steps").SelectedIndex); }
        void Changed(int step)
        {
            SendShow();
            Send(live.EncodeSettings(0));
            Send(live.EncodeProfile(0));
            Refresh(step);
        }

        void Refresh() { Refresh(Get<ListBox>("Steps").SelectedIndex); }
        void Refresh(int step)
        {
            filling = true;
            RefreshSteps(step);
            if (CurrentStep() == null && !Selected().Any()) lamps[FirstLamp].IsChecked = true;
            foreach (var r in refresh) r();
            RefreshSettings();
            RefreshEditors();
            bool ready = state == LinkState.Ready, remap = !controls.Same(Kept), changed = !live.Same(saved) || remap || !cal.Same(savedCal);
            Get<Button>("TryIdle").IsEnabled = ready && live.Mode == Mode.Effects;
            var notes = new List<string>();
            if (live.Mode != Mode.Off)
            {
                if (live.Pressed == 1 || live.IdleLevel == 1 || live.Gear == 1) notes.Add("Lights flicker at brightness 1. From 2 up they are steady.");
                if (live.Gear == 0) notes.Add("The gear lights are off.");
                ulong always = live.AlwaysOn();
                if (Lights.Fit(always) != always) notes.Add("Too many lights are set to stay on, so some will stay dark. Set “Otherwise” to off, or have fewer lights always on.");
            }
            Get<TextBlock>("AllNote").Text = Say.T(string.Join(" ", notes));
            Get<TextBlock>("AllNote").Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshControls();
            RefreshControlsBar(ready, remap);
            Get<Button>("Revert").IsEnabled = changed;
            Get<Button>("SaveController").IsEnabled = changed && ready;
            Get<TextBlock>("Message").Text = Say.T(!ready ? "You can edit and save files without the controller."
                : OnTest ? !cal.Same(savedCal) ? "Trying the new calibration. Save it to keep it after unplugging." : "What you press here still reaches Windows and running games."
                : OnSettings || OnGames ? changed ? "You have changes that are not saved yet." : ""
                : OnShow ? state == LinkState.Ready && live.Frames.Count > 0 ? "The controller shows the picture you are editing." : ""
                : OnControls ? editing != null ? "Choose Done above to keep these for " + editing.Title + "." : remap ? "Save to use these controls. The controller may restart for a moment." : !cal.Same(savedCal) ? "Trying the new dead zone. Save to keep it." : needsRestart ? "Unplug the controller and plug it in again to finish." : "These controls are in use."
                : live.Mode != Mode.Effects ? "Start-up, idle and per-button settings only show with Full effects."
                : changed ? "Showing your changes. Save them to keep them after unplugging." : "Saved on this PC. Nothing is stored in the controller itself.");
            filling = false;
        }

        /// <summary>What the controller is using, when it is found. Edits made while it
        /// was away are kept, and shown on it.</summary>
        public void ShowLoaded(Lights l, Controls c, Calibration k = null)
        {
            cal = k ?? new Calibration(); savedCal = cal.Clone(); tracker = null;
            bool edited = !live.Same(saved);
            if (editing == null && controls.Same(savedControls)) { bool other = !controls.Same(c); controls = c.Clone(); if (other) ShowFittingPicture(); }
            savedControls = c.Clone();
            sentCurves = c.EncodeCurves(0); SendCurves(); // where they were changed while it was away
            keptShow = sentShow = l.EncodeShow(0);
            saved = l.Clone();
            if (edited) { Changed(); return; }
            live = l;
            Refresh();
        }

        public void ShowFailure(string text) { Get<TextBlock>("Message").Text = Say.T(text); }

        bool separatePad;
        public void ShowStatus(Status s)
        {
            if (state != s.State || s.State == LinkState.Searching || s.State == LinkState.Ready && separatePad != s.SeparatePad)
            {
                separatePad = s.SeparatePad;
                state = s.State;
                string text = "Looking for the controller…", color = "#7E939E";
                switch (state)
                {
                    case LinkState.Ready: text = "Controller connected"; color = "#49EBA4"; break;
                    case LinkState.Missing: text = "Controller not connected. Plug it in to see your changes live."; break;
                    case LinkState.RawMode: text = "Ready for Steelbound / xemu. The lights are not limited now."; color = "#F0B45A"; break;
                    case LinkState.OldDriver: text = "The installed driver is too old for this program. Run the newest setup file."; color = "#F0B45A"; break;
                }
                Get<TextBlock>("Connection").Text = Say.T(text);
                Get<Ellipse>("Dot").Fill = (Brush)new BrushConverter().ConvertFromString(color);
                var sw = Get<Button>("Switch");
                sw.Content = Say.T(state == LinkState.RawMode ? "Back to games" : "Use with Steelbound / xemu");
                sw.Visibility = state == LinkState.RawMode || state == LinkState.Ready ? Visibility.Visible : Visibility.Collapsed;
                sw.IsEnabled = true;
                FitTopBar();
                Refresh();
            }
            if (!OnControls) lightBlocks.Move(s);
            ShowGuide();
            TellTray();
            for (int l = FirstLamp; l < 42; l++)
            {
                if (lamps[l] == null) continue;
                Glow(l, s.Lamps[l]);
                bool down = l < GearR && (s.Controls >> (l - 1) & 1) != 0;
                if ((lamps[l].Tag != null) != down) lamps[l].Tag = down ? "down" : null;
            }
            if (s.Step != playing)
            {
                playing = s.Step;
                var items = Get<ListBox>("Steps").Items;
                for (int i = 0; i < items.Count; i++) ((ListBoxItem)items[i]).Tag = i == playing ? "playing" : null;
            }
            ShowWaiting(s);
            ShowControls(s);
            if (s.NeedsRestart != needsRestart) { needsRestart = s.NeedsRestart; Refresh(); }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            using (var one = OnlyOne.Start("MegaJockeyPanel", typeof(MainWindow).Assembly.GetName().Version, 120000))
            {
                if (one == null) return;
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Say.Use(GameSettings.Load(GameSettings.File).Language);
                var main = new MainWindow();
                main.Window.Width = Math.Min(1480, SystemParameters.WorkArea.Width * 0.95);
                main.Window.Height = Math.Min(900, SystemParameters.WorkArea.Height * 0.95);
                main.Window.WindowStartupLocation = WindowStartupLocation.CenterScreen; // or it may start with Save off the screen
                main.Window.Closed += (o, e) => app.Shutdown();
                using (var link = new Link())
                {
                    Func<Action, object> ui = a => main.Window.Dispatcher.BeginInvoke(a);
                    int unseen = 0;
                    link.StatusChanged += s => { if (!main.Hidden || unseen++ % 20 == 0) ui(() => main.ShowStatus(s)); };
                    link.Loaded += (l, c, k) => ui(() => main.ShowLoaded(l, c, k));
                    link.Failed += t => ui(() => main.ShowFailure(t));
                    main.Send += link.Send;
                    main.StartGames(GameSettings.File);
                    link.Start();
                    one.Listen(() => ui(main.Reopen), () => ui(main.Quit));
                    if (args.Contains("--tray")) main.ShowTray(); else main.Window.Show();
                    app.Run();
                    main.CloseTray();
                }
            }
        }
    }
}
