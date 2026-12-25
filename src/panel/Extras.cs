using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MegaJockey
{
    /// <summary>The Controls page's finer points: macros, the mouse, gear lever and
    /// tuner by their moves, the second set, and how levers respond.</summary>
    partial class MainWindow
    {
        /// <summary>Two lists that edit an action: what kind, and which one.</summary>
        class Picker { public ComboBox Kind, Code; public Button Key; public List<Sends> Kinds; public string Nothing; public Func<ControlAction> Target; }
        Picker macroPick, dialUp, dialDown;
        int macroAt = -1, macroStep;
        Dial dial;                                       // shown right now, or null
        int curveAxis;
        Polyline curveLine;
        Ellipse curveDot;
        byte[] sentCurves = new Controls().EncodeCurves(0);

        // ---- What an action can be ----------------------------------------

        const string NewMacroName = "New macro…";
        IList<string> CodeNames(Sends s, bool canAdd)
        {
            switch (s)
            {
                case Sends.Joystick: return JoystickButtons;
                case Sends.Key: return Controls.Keys.Select(k => k.Name).ToList();
                case Sends.Gamepad: return Controls.PadButtons;
                case Sends.Mouse: return Controls.MouseButtons;
                default:
                    var names = Enumerable.Range(0, controls.Macros.Count).Select(i => (i + 1) + "  " + controls.MacroName(i)).ToList();
                    if (canAdd && controls.Macros.Count < Controls.MaxMacros && controls.MacroSteps < Controls.MaxMacroSteps) names.Add(NewMacroName);
                    return names;
            }
        }
        static int CodeIndex(Sends s, int code) { return s == Sends.Joystick ? code - 1 : s == Sends.Key ? Controls.KeyIndex(code) : code; }
        void SetCode(ControlAction a, int index)
        {
            if (a.Sends == Sends.Macro && index == controls.Macros.Count) { controls.Macros.Add(NewMacro()); macroStep = 0; }
            a.Code = a.Sends == Sends.Joystick ? index + 1 : a.Sends == Sends.Key ? Controls.Keys[index].Usage : index;
        }
        static Macro NewMacro() { var m = new Macro(); m.Steps.Add(new MacroStep(Sends.Key, 0x2C, 5)); return m; }
        static int FirstCode(Sends s) { return s == Sends.Joystick ? 1 : s == Sends.Key ? 0x2C : 0; }

        Picker MakePicker(string host, string name, string nothing, IEnumerable<Sends> kinds, Func<ControlAction> target)
        {
            var p = new Picker { Kind = new ComboBox(), Code = new ComboBox { Margin = new Thickness(0, 6, 0, 0) }, Key = new Button { Content = Say.T("Press a key"), Margin = new Thickness(8, 6, 0, 0) }, Kinds = kinds.ToList(), Nothing = nothing, Target = target };
            AutomationProperties.SetName(p.Kind, Say.T(name + ": what it sends")); AutomationProperties.SetName(p.Code, Say.T(name + ": which one"));
            var line = new DockPanel();
            DockPanel.SetDock(p.Key, Dock.Right);
            line.Children.Add(p.Key); line.Children.Add(p.Code);
            var box = Get<StackPanel>(host);
            box.Children.Add(p.Kind); box.Children.Add(line);
            p.Kind.SelectionChanged += (o, e) =>
            {
                if (filling || p.Kind.SelectedIndex < 0) return;
                var a = target();
                a.Sends = p.Kinds[p.Kind.SelectedIndex]; a.Code = FirstCode(a.Sends);
                if (a.Sends == Sends.Macro && controls.Macros.Count == 0) controls.Macros.Add(NewMacro());
                if (a.Sends == Sends.Mouse && controls.MouseSwitch < 0 && !savedControls.Any(Sends.Mouse)) controls.MouseSwitch = Controls.Index("VT Location switch");
                Refresh();
            };
            p.Code.SelectionChanged += (o, e) => { if (!filling && p.Code.SelectedIndex >= 0) { SetCode(target(), p.Code.SelectedIndex); Refresh(); } };
            Catch(p.Key, u => target().Code = u);
            return p;
        }

        void RefreshPicker(Picker p)
        {
            var a = p.Target();
            Fill(p.Kind, p.Kinds.Select(k => k == Sends.Nothing ? p.Nothing : SendsNames[(int)k]).ToList());
            p.Kind.SelectedIndex = p.Kinds.IndexOf(a.Sends);
            Show(p.Code, a.Sends != Sends.Nothing); Show(p.Key, a.Sends == Sends.Key);
            if (a.Sends == Sends.Nothing) return;
            Fill(p.Code, CodeNames(a.Sends, true));
            p.Code.SelectedIndex = CodeIndex(a.Sends, a.Code);
        }

        // ---- Building -----------------------------------------------------

        void BuildExtras()
        {
            foreach (var set in new[] { "FirstSet", "SecondSet" })
            {
                bool mine = set == "SecondSet";
                Get<RadioButton>(set).Checked += (o, e) => { if (filling) return; second = mine; slot = -1; Refresh(); };
            }

            // Mouse
            Fill(Get<ComboBox>("MouseWay"), new[] { "The further, the faster", "Follows the lever", "Each place is a place on the screen" });
            Edit<ComboBox>("MouseWay", c => c.SelectionChanged += (o, e) =>
            {
                if (filling || c.SelectedIndex < 0) return;
                foreach (int i in PickedAxes()) if (c.SelectedIndex != (int)MouseWay.Place || Axs[i].A < 2)
                {
                    if (((MouseWay)c.SelectedIndex == MouseWay.Place) != (Axs[i].Way == MouseWay.Place)) Axs[i].Level = c.SelectedIndex == (int)MouseWay.Place ? 100 : 35;
                    Axs[i].Way = (MouseWay)c.SelectedIndex;
                }
                Refresh();
            });
            Edit<Slider>("MouseSpeed", v => v.ValueChanged += (o, e) => { if (!filling) { foreach (int i in PickedAxes()) Axs[i].Level = (int)v.Value; Refresh(); } });

            // The two that put something on
            var none = Controls.Names.ToList();
            Fill(Get<ComboBox>("Shift"), new[] { "Not used" }.Concat(none).ToList());
            Fill(Get<ComboBox>("MouseSwitch"), new[] { "Always on" }.Concat(none).ToList());
            foreach (var n in new[] { "ShiftWay", "MouseSwitchWay" }) Fill(Get<ComboBox>(n), new[] { "For as long as it is on", "On and off at each press" });
            Edit<ComboBox>("Shift", c => c.SelectionChanged += (o, e) =>
            {
                if (filling || c.SelectedIndex < 0) return;
                controls.Shift = c.SelectedIndex - 1;
                Refresh();
            });
            Edit<ComboBox>("ShiftWay", c => c.SelectionChanged += (o, e) => { if (!filling && c.SelectedIndex >= 0) { controls.ShiftWay = (PutOn)c.SelectedIndex; Refresh(); } });
            Edit<ComboBox>("MouseSwitch", c => c.SelectionChanged += (o, e) => { if (!filling && c.SelectedIndex >= 0) { controls.MouseSwitch = c.SelectedIndex - 1; Refresh(); } });
            Edit<ComboBox>("MouseSwitchWay", c => c.SelectionChanged += (o, e) => { if (!filling && c.SelectedIndex >= 0) { controls.MouseSwitchWay = (PutOn)c.SelectedIndex; Refresh(); } });

            // Macros
            var plain = new[] { Sends.Key, Sends.Joystick, Sends.Gamepad, Sends.Mouse, Sends.Nothing };
            macroPick = MakePicker("MacroPick", "Step", "Wait", plain, () => controls.Macros[macroAt].Steps[macroStep]);
            var steps = Get<ListBox>("MacroSteps");
            steps.SelectionChanged += (o, e) => { if (!filling && steps.SelectedIndex >= 0) { macroStep = steps.SelectedIndex; Refresh(); } };
            Func<List<MacroStep>> list = () => controls.Macros[macroAt].Steps;
            Get<Button>("MacroAdd").Click += (o, e) => { list().Insert(Math.Min(macroStep + 1, list().Count), new MacroStep(Sends.Key, 0x2C, 5)); macroStep = Math.Min(macroStep + 1, list().Count - 1); Refresh(); };
            Get<Button>("MacroCut").Click += (o, e) => { list().RemoveAt(macroStep); Refresh(); };
            Action<int> move = by => { var t = list()[macroStep]; list().RemoveAt(macroStep); macroStep += by; list().Insert(macroStep, t); Refresh(); };
            Get<Button>("MacroUp").Click += (o, e) => move(-1);
            Get<Button>("MacroDown").Click += (o, e) => move(1);
            Edit<CheckBox>("MacroHold", c => c.Click += (o, e) => { list()[macroStep].Hold = c.IsChecked == true; Refresh(); });
            Edit<Slider>("MacroTime", v => v.ValueChanged += (o, e) => { if (!filling) { list()[macroStep].Time = (int)v.Value; Refresh(); } });
            Fill(Get<ComboBox>("MacroEnds"), new[] { "Stop", "Start again while held", "Keep what is held until I let go" });
            Edit<ComboBox>("MacroEnds", c => c.SelectionChanged += (o, e) => { if (!filling && c.SelectedIndex >= 0) { controls.Macros[macroAt].End = (MacroEnd)c.SelectedIndex; Refresh(); } });
            Get<Button>("MacroDelete").Click += (o, e) => { controls.RemoveMacro(macroAt); Refresh(); };

            // Gear lever and tuner
            var kinds = new[] { Sends.Nothing, Sends.Joystick, Sends.Key, Sends.Gamepad, Sends.Mouse, Sends.Macro };
            dialUp = MakePicker("DialUp", "One up", "Nothing", kinds, () => dial.Up);
            dialDown = MakePicker("DialDown", "One down", "Nothing", kinds, () => dial.Down);
            Edit<ComboBox>("DialWay", c => c.SelectionChanged += (o, e) =>
            {
                if (filling || c.SelectedIndex < 0 || dial == null) return;
                dial.Way = (DialWay)c.SelectedIndex;
                Refresh();
            });

            Edit<Slider>("AxisDead", v => v.ValueChanged += (o, e) => { if (!filling) { foreach (int i in PickedAxes()) cal.SetDeadPercent(i, (int)v.Value); CalibrationChanged(); } });

            // Response
            var g = Get<Canvas>("CurveGraph");
            for (int i = 1; i < 4; i++)
            {
                g.Children.Add(new Line { X1 = i * g.Width / 4, X2 = i * g.Width / 4, Y2 = g.Height, Stroke = Paint(0x14283A), StrokeThickness = 1 });
                g.Children.Add(new Line { Y1 = i * g.Height / 4, Y2 = i * g.Height / 4, X2 = g.Width, Stroke = Paint(0x14283A), StrokeThickness = 1 });
            }
            g.Children.Add(new Line { Y1 = g.Height, X2 = g.Width, Stroke = Dim, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 4 } });
            curveLine = new Polyline { Stroke = Bright, StrokeThickness = 2 }; g.Children.Add(curveLine);
            curveDot = Put(g, new Ellipse { Width = 9, Height = 9, Fill = Green }, 0, 0);
            Action<string, Action<Curve, int>> bend = (name, set) => Edit<Slider>(name, v => v.ValueChanged += (o, e) => { if (!filling) { foreach (int i in PickedAxes()) set(controls.Curves[i], (int)v.Value); SendCurves(); Refresh(); } });
            bend("Bend", (c, v) => c.Bend = v); bend("CurveStart", (c, v) => c.Start = v); bend("CurveEnd", (c, v) => c.End = v);
            Get<Button>("CurvePlain").Click += (o, e) => { foreach (int i in PickedAxes()) controls.Curves[i] = new Curve(); SendCurves(); Refresh(); };
        }

        /// <summary>Curves can be felt at once; everything else about controls waits for Save.</summary>
        void SendCurves()
        {
            if (editing != null) return; // they are for a game that is not running
            var now = controls.EncodeCurves(0);
            if (now.SequenceEqual(sentCurves)) return;
            sentCurves = now;
            Send(controls.EncodeCurves(0));
        }

        // ---- Showing ------------------------------------------------------

        static string Hundredths(int t) { return (t / 100.0).ToString("0.00") + " s"; }

        /// <summary>Called from Refresh, with filling set.</summary>
        void RefreshExtras(bool one, Sends sends, List<int> buttons, List<int> axes)
        {
            bool mouseAxis = one && axes.Count > 0 && sends == Sends.Mouse;
            Show(Get<StackPanel>("MouseBox"), mouseAxis);
            if (mouseAxis)
            {
                int way = Common(axes.Select(i => (int)Axs[i].Way)), level = Axs[axes[0]].Level;
                Get<ComboBox>("MouseWay").SelectedIndex = way;
                Get<TextBlock>("MouseWayNote").Text = Say.T(way == 0 ? "For anything that springs back: the sight stick, the rotation lever, a pedal."
                    : way == 1 ? "The pointer moves as far as the lever does. Good for the aiming lever, which stays where you leave it."
                    : way == 2 ? "Left edge is the left of the screen, right edge the right. Many games ignore this; it is meant for menus and strategy games." : "");
                Get<TextBlock>("MouseSpeedLabel").Text = Say.T(way == 2 ? "Share of the screen" : "Speed");
                Get<TextBlock>("MouseSpeedText").Text = Say.T(level + (way == 2 ? "%" : ""));
                Get<Slider>("MouseSpeed").Value = level;
            }

            Get<ComboBox>("Shift").SelectedIndex = controls.Shift + 1;
            Get<ComboBox>("ShiftWay").SelectedIndex = (int)controls.ShiftWay;
            Show(Get<ComboBox>("ShiftWay"), controls.Shift >= 0);
            Get<TextBlock>("ShiftNote").Text = Say.T(controls.Shift < 0 ? "Pick a button or switch that gives all the others a second meaning while it is on." : "Choose what it changes under Second set, above the picture.");
            bool mouse = controls.Any(Sends.Mouse);
            Show(Get<StackPanel>("MouseSwitchBox"), mouse);
            Get<ComboBox>("MouseSwitch").SelectedIndex = controls.MouseSwitch + 1;
            Get<ComboBox>("MouseSwitchWay").SelectedIndex = (int)controls.MouseSwitchWay;
            Show(Get<ComboBox>("MouseSwitchWay"), controls.MouseSwitch >= 0);
            Get<TextBlock>("MouseNote").Text = Say.T(controls.MouseSwitch < 0 ? "A lever left off centre keeps moving the pointer. A switch lets you stop it." : "Until it is on, the controller leaves the mouse alone.");

            int code = one && sends == Sends.Macro && buttons.Count > 0 ? Common(buttons.Select(i => Btn[i].Code)) : -1;
            macroAt = code < controls.Macros.Count ? code : -1;
            Show(Get<StackPanel>("MacroBox"), macroAt >= 0);
            if (macroAt >= 0) RefreshMacro(controls.Macros[macroAt]);

            bool gears = buttons.Count > 0 && buttons.All(i => i >= Controls.FirstGear && i < Controls.FirstTuner), tuner = buttons.Count > 0 && buttons.All(i => i >= Controls.FirstTuner);
            dial = gears || tuner ? DialOf(buttons[0]) : null;
            Show(Get<StackPanel>("DialBox"), dial != null);
            if (dial != null)
            {
                Get<TextBlock>("DialTitle").Text = Say.T(gears ? "Gear lever" : "Tuner");
                var ways = new List<string> { gears ? "Each gear sends its own" : "Each place sends its own", "Each move sends something" };
                if (second) ways.Add("The same as in the first set");
                Fill(Get<ComboBox>("DialWay"), ways);
                Get<ComboBox>("DialWay").SelectedIndex = (int)dial.Way;
                Show(Get<StackPanel>("DialMoves"), dial.Way == DialWay.Moves);
                Get<TextBlock>("DialUpLabel").Text = Say.T(gears ? "One gear up" : "One click clockwise");
                Get<TextBlock>("DialDownLabel").Text = Say.T(gears ? "One gear down" : "One click back");
                RefreshPicker(dialUp); RefreshPicker(dialDown);
            }

            bool dead = one && axes.Count > 0 && sends != Sends.Nothing && editing == null; // the same for every game, so not while changing one
            Show(Get<StackPanel>("DeadBox"), dead);
            if (dead)
            {
                int percent = Common(axes.Select(i => cal.DeadPercent(i)));
                Get<Slider>("AxisDead").Value = axes.Max(i => cal.DeadPercent(i));
                Get<TextBlock>("AxisDeadText").Text = Say.T(percent < 0 ? "mixed" : percent + "%");
                Get<Slider>("AxisDead").IsEnabled = state == LinkState.Ready && tracker == null;
            }

            bool curved = one && axes.Count > 0 && (sends == Sends.Joystick || sends == Sends.Gamepad || sends == Sends.Mouse || sends == Sends.Same);
            Show(Get<StackPanel>("CurveBox"), curved);
            if (curved)
            {
                curveAxis = axes[0];
                var c = controls.Curves[curveAxis];
                Get<Slider>("Bend").Value = c.Bend; Get<Slider>("CurveStart").Value = c.Start; Get<Slider>("CurveEnd").Value = c.End;
                Get<TextBlock>("BendText").Text = Say.T(BendText(c.Bend));
                Get<TextBlock>("CurveStartText").Text = Say.T(c.Start + "%"); Get<TextBlock>("CurveEndText").Text = Say.T(c.End + "%");
                Get<Button>("CurvePlain").IsEnabled = axes.Any(i => !controls.Curves[i].Plain);
                var g = Get<Canvas>("CurveGraph");
                curveLine.Points = new PointCollection(new[] { new Point(0, g.Height) }.Concat(Enumerable.Range(0, 52).Select(i => { double x = i == 0 ? 0.0001 : i / 51.0; return new Point(x * g.Width, g.Height * (1 - c.At(x))); })));
            }
        }

        void RefreshMacro(Macro m)
        {
            var list = Get<ListBox>("MacroSteps");
            macroStep = Math.Max(0, Math.Min(macroStep, m.Steps.Count - 1));
            while (list.Items.Count > m.Steps.Count) list.Items.RemoveAt(list.Items.Count - 1);
            while (list.Items.Count < m.Steps.Count) list.Items.Add(new ListBoxItem());
            for (int i = 0; i < m.Steps.Count; i++)
            {
                var t = m.Steps[i];
                ((ListBoxItem)list.Items[i]).Content = (i + 1) + "  " + Say.T(t.Sends == Sends.Nothing ? "Wait" : controls.What(t)) + ", " + (t.Hold ? Say.T("keep down") : Hundredths(t.Time));
            }
            list.SelectedIndex = m.Steps.Count > 0 ? macroStep : -1;
            bool any = m.Steps.Count > 0;
            Show(Get<StackPanel>("MacroStepBox"), any);
            Get<Button>("MacroAdd").IsEnabled = controls.MacroSteps < Controls.MaxMacroSteps;
            Get<Button>("MacroUp").IsEnabled = macroStep > 0; Get<Button>("MacroDown").IsEnabled = macroStep < m.Steps.Count - 1;
            Get<Button>("MacroCut").IsEnabled = any;
            Get<ComboBox>("MacroEnds").SelectedIndex = (int)m.End;
            if (!any) return;
            var s = m.Steps[macroStep];
            RefreshPicker(macroPick);
            Show(Get<CheckBox>("MacroHold"), s.Sends != Sends.Nothing);
            Get<CheckBox>("MacroHold").IsChecked = s.Hold;
            var time = Get<Slider>("MacroTime");
            time.Maximum = Math.Max(100, s.Time); time.Value = s.Time;
            Get<TextBlock>("MacroTimeText").Text = Say.T(s.Hold ? Hundredths(s.Time) + " before the next step" : Hundredths(s.Time));
        }

        void WatchExtras(Status s)
        {
            if (!OnControls || Get<StackPanel>("CurveBox").Visibility != Visibility.Visible) return;
            double x = curveAxis >= Controls.FirstPedal ? s.Axes[curveAxis] / 65535.0 : Math.Min(1, Math.Abs(s.Axes[curveAxis] - 0x8000) / 32767.0);
            var g = Get<Canvas>("CurveGraph");
            Canvas.SetLeft(curveDot, x * g.Width - 4.5);
            Canvas.SetTop(curveDot, g.Height * (1 - controls.Curves[curveAxis].At(x)) - 4.5);
        }
    }
}
