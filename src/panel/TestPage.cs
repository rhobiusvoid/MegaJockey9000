using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace MegaJockey
{
    /// <summary>The Test page: ticks off every control as it works, and measures the
    /// levers and pedals. Also the printable sheet of the Controls page.</summary>
    partial class MainWindow
    {
        class Spot { public Border Box; public TextBlock Mark; }
        readonly Spot[] spots = new Spot[Controls.Count + Controls.AxisCount];
        Blocks testBlocks;
        Status last = new Status();
        ulong seenOn, seenOff;
        readonly bool[] seenLow = new bool[Controls.AxisCount], seenHigh = new bool[Controls.AxisCount];

        Calibration cal = new Calibration(), savedCal = new Calibration();
        Calibration.Tracker tracker;                     // while calibrating
        uint lastReports;
        class Bar { public TextBlock Name; public Rectangle Dead, Now; public Line Rest; }
        readonly Bar[] bars = new Bar[Controls.AxisCount];
        const double BarWidth = 150;

        bool OnTest { get { return Get<RadioButton>("TestPage").IsChecked == true; } }

        void BuildTest()
        {
            testBlocks = DrawController(Get<Canvas>("Check"), (row, label, lx, ly, lw, align, x, y, w, h, round) =>
            {
                var c = Get<Canvas>("Check");
                var name = Write(c, label, lx, ly, lw, 11.5, Ink, align);
                var s = spots[row] = new Spot();
                bool tuner = row >= Controls.FirstTuner && row < AxisRow;
                s.Mark = new TextBlock { Text = tuner ? (row - Controls.FirstTuner).ToString() : "", FontSize = tuner ? 11 : 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                s.Box = Put(c, new Border { Width = w - 2, Height = h - 2, CornerRadius = new CornerRadius(round ? 40 : 5), BorderThickness = new Thickness(1), Child = s.Mark, ToolTip = Say.T(RowName(row)) }, x + 1, y + 1);
                return name;
            });

            Get<Button>("TestAgain").Click += (o, e) => { seenOn = seenOff = 0; Array.Clear(seenLow, 0, 8); Array.Clear(seenHigh, 0, 8); ShowTest(); };
            Get<Button>("AllLights").Click += (o, e) => LightUp(Enumerable.Range(FirstLamp, 38));
            Get<Button>("CopyReport").Click += (o, e) =>
            {
                var b = Get<Button>("CopyReport");
                b.IsEnabled = false;
                var s = last; var l = live.Clone(); var c = controls.Clone(); var k = cal.Clone(); string tested = TestSummary();
                // Reading Windows' event log can take a moment.
                new Thread(() =>
                {
                    string text = Report.Write(s, l, c, k, tested);
                    Window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        b.IsEnabled = true;
                        try { Clipboard.SetText(text); Get<TextBlock>("ReportNote").Text = Say.T("Copied. Paste it where you describe the problem."); }
                        catch (COMException) { Get<TextBlock>("ReportNote").Text = Say.T("Another program is using the clipboard. Try again."); }
                    }));
                }) { IsBackground = true }.Start();
            };
            // Controls set to keys would press the page's own buttons.
            Window.PreviewKeyDown += (o, e) => { if (OnTest && savedControls.Any(Sends.Key) && (e.Key == Key.Space || e.Key == Key.Enter)) e.Handled = true; };

            var grid = Get<Grid>("Bars");
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(BarWidth) });
            for (int i = 0; i < Controls.AxisCount; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(25) });
                var b = bars[i] = new Bar { Name = new TextBlock { VerticalAlignment = VerticalAlignment.Center } };
                var c = new Canvas { Width = BarWidth, Height = 12, Background = Paint(0x06203F), VerticalAlignment = VerticalAlignment.Center };
                b.Dead = Put(c, new Rectangle { Height = 12, Fill = Dim }, 0, 0);
                b.Rest = new Line { Y2 = 12, Stroke = Wire, StrokeThickness = 1 }; c.Children.Add(b.Rest);
                b.Now = Put(c, new Rectangle { Width = 3, Height = 12, Fill = Bright }, 0, 0);
                AutomationProperties.SetName(c, Say.T(Controls.AxisNames[i]));
                Grid.SetRow(b.Name, i); Grid.SetRow(c, i); Grid.SetColumn(c, 1);
                grid.Children.Add(b.Name); grid.Children.Add(c);
            }
            var axis = Get<ComboBox>("DeadAxis");
            foreach (var n in Controls.AxisNames) axis.Items.Add(Say.T(n));
            axis.SelectedIndex = 2;
            axis.SelectionChanged += (o, e) => { if (!filling) Refresh(); };
            var dead = Get<Slider>("DeadZone");
            dead.ValueChanged += (o, e) => { if (!filling) { cal.SetDeadPercent(axis.SelectedIndex, (int)dead.Value); CalibrationChanged(); } };
            Get<Button>("Calibrate").Click += (o, e) =>
            {
                if (tracker == null) { tracker = new Calibration.Tracker(); lastReports = last.Reports; Refresh(); return; }
                var t = tracker;
                tracker = null;
                for (int i = 0; i < Controls.AxisCount; i++) if (t.Done(i)) t.Result(i, ref cal.Axes[i]);
                CalibrationChanged();
            };
            Get<Button>("CalibrateDefault").Click += (o, e) => { if (tracker != null) { tracker = null; Refresh(); } else { cal = new Calibration(); CalibrationChanged(); } };

            Get<Button>("SaveSheet").Click += (o, e) =>
            {
                var d = new SaveFileDialog { Filter = "Picture (*.png)|*.png", FileName = "My controls" };
                if (d.ShowDialog(Window) != true) return;
                try
                {
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(Sheet()));
                    using (var f = File.Create(d.FileName)) png.Save(f);
                }
                catch (IOException x) { Tell("Could not save the picture. " + x.Message); }
                catch (UnauthorizedAccessException x) { Tell("Could not save the picture. " + x.Message); }
            };
            Get<Button>("PrintSheet").Click += (o, e) =>
            {
                var d = new PrintDialog();
                d.PrintTicket.PageOrientation = System.Printing.PageOrientation.Landscape;
                if (d.ShowDialog() != true) return;
                const double margin = 40;
                var page = new DrawingVisual();
                var sheet = Sheet();
                double z = Math.Min((d.PrintableAreaWidth - 2 * margin) / sheet.PixelWidth, (d.PrintableAreaHeight - 2 * margin) / sheet.PixelHeight);
                using (var g = page.RenderOpen()) g.DrawImage(sheet, new Rect((d.PrintableAreaWidth - z * sheet.PixelWidth) / 2, margin, z * sheet.PixelWidth, z * sheet.PixelHeight));
                try { d.PrintVisual(page, "Mega Jockey controls"); }
                catch (System.Printing.PrintQueueException x) { Tell("Could not print. " + x.Message); }
            };
        }

        void CalibrationChanged() { Send(cal.Encode(0)); Refresh(); }

        /// <summary>Whether a control has shown everything it can do.</summary>
        bool Works(int row)
        {
            if (row >= AxisRow) return seenLow[row - AxisRow] && seenHigh[row - AxisRow];
            bool on = (seenOn >> row & 1) != 0;
            // One of the gears and tuner positions is always on; the rest must also let go.
            return row >= Controls.FirstGear ? on : on && (seenOff >> row & 1) != 0;
        }

        string TestSummary() { int n = Enumerable.Range(0, spots.Length).Count(Works); return n + " of " + spots.Length + " controls seen working"; }

        static readonly Brush On = Paint(0x187A58), Tested = Paint(0x0C3B34), Untested = Paint(0x06203F);

        /// <summary>Takes in a new state of the controller.</summary>
        void WatchTest(Status s)
        {
            last = s;
            if (s.State == LinkState.Ready && tracker != null) { tracker.Feed(s.Raw, s.Reports - lastReports); lastReports = s.Reports; }
            if (OnTest && s.State == LinkState.Ready)
            {
                seenOn |= s.Controls; seenOff |= ~s.Controls;
                for (int i = 0; i < Controls.AxisCount; i++) { seenLow[i] |= s.Axes[i] < 0x800; seenHigh[i] |= s.Axes[i] > 0xF7FF; }
                testBlocks.Move(s);
            }
            ShowTest();
        }

        void ShowTest()
        {
            if (!OnTest) return;
            var s = last;
            for (int r = 0; r < spots.Length; r++)
            {
                bool on = s.State == LinkState.Ready && items[r].Tag != null, done = Works(r);
                var p = spots[r];
                p.Box.Background = on ? On : done ? Tested : Untested;
                p.Box.BorderBrush = on || done ? Green : Wire;
                p.Mark.Foreground = done ? Green : Ink;
                if (r < Controls.FirstTuner || r >= AxisRow) p.Mark.Text = done ? "✓" : "";
            }
            var left = Enumerable.Range(0, spots.Length).Where(r => !Works(r)).ToList();
            Get<TextBlock>("TestProgress").Text = Say.T(left.Count == 0 ? "Every control works." : TestSummary() + ".");
            Get<TextBlock>("TestLeft").Text = Say.T(left.Count == 0 ? "" : left.Count > 12 ? "Press every button, flip every switch both ways, go through all gears and tuner positions, and move the levers and pedals to their ends."
                : "Still to do: " + string.Join(", ", left.Select(RowName)) + ".");
            for (int i = 0; i < bars.Length; i++)
            {
                Canvas.SetLeft(bars[i].Now, s.Raw[i] / 65535.0 * (BarWidth - 3));
                string name = (tracker != null && tracker.Done(i) ? "✓ " : "") + Say.T(Controls.AxisNames[i]);
                if (bars[i].Name.Text != name) { bars[i].Name.Text = name; bars[i].Name.Foreground = name[0] == '✓' ? Green : (Brush)Window.Foreground; }
            }
            if (tracker != null) ShowCalibrateButton();
        }

        void ShowCalibrateButton()
        {
            int done = tracker == null ? 0 : Enumerable.Range(0, Controls.AxisCount).Count(tracker.Done);
            var b = Get<Button>("Calibrate");
            b.Content = Say.T(tracker == null ? "Calibrate…" : done == Controls.AxisCount ? "Finish" : "Finish (" + done + " of " + Controls.AxisCount + ")");
            b.IsEnabled = state == LinkState.Ready && (tracker == null || done > 0);
        }

        /// <summary>Called from Refresh, with filling set.</summary>
        void RefreshTest()
        {
            if (state != LinkState.Ready) tracker = null;
            Get<TextBlock>("CalibrateNote").Text = Say.T(tracker == null ? "Teaches the driver how far your levers and pedals really go. Worn ones often stop short."
                : "Move each one to its ends and let go, in any order. The aiming lever stays where you leave it. Each is ticked off when it has been measured.");
            ShowCalibrateButton();
            var reset = Get<Button>("CalibrateDefault");
            reset.Content = Say.T(tracker == null ? "Use the default" : "Cancel");
            reset.IsEnabled = state == LinkState.Ready && (tracker != null || !cal.Same(new Calibration()));
            int axis = Get<ComboBox>("DeadAxis").SelectedIndex;
            Get<Slider>("DeadZone").Value = cal.DeadPercent(axis);
            Get<TextBlock>("DeadText").Text = Say.T(cal.DeadPercent(axis) + "%");
            Get<Slider>("DeadZone").IsEnabled = Get<ComboBox>("DeadAxis").IsEnabled = state == LinkState.Ready && tracker == null;
            Get<Button>("AllLights").IsEnabled = state == LinkState.Ready;
            for (int i = 0; i < bars.Length; i++)
            {
                var c = cal.Axes[i];
                bool pedal = i >= Controls.FirstPedal;
                double at = c.Center / 65535.0 * BarWidth, dead = c.Dead / 65535.0 * BarWidth;
                Canvas.SetLeft(bars[i].Dead, pedal ? at : at - dead);
                bars[i].Dead.Width = pedal ? dead : 2 * dead;
                bars[i].Rest.X1 = bars[i].Rest.X2 = at;
            }
            ShowTest();
        }

        // ---- The sheet ----------------------------------------------------

        /// <summary>The controls as a picture for paper: dark lines on white.</summary>
        internal BitmapSource Sheet()
        {
            const double zoom = 3;
            var c = new Canvas { Width = 1080, Height = 704, Background = Navy };
            System.Windows.Documents.TextElement.SetFontFamily(c, new FontFamily("Bahnschrift, Segoe UI"));
            System.Windows.Documents.TextElement.SetFontStretch(c, FontStretches.Condensed);
            var blocks = DrawController(c, (row, label, lx, ly, lw, align, x, y, w, h, round) =>
            {
                bool none = SendsNothing(row);
                var text = new TextBlock { Text = none ? "–" : ShortSends(row), FontSize = round ? 11 : 14, FontWeight = FontWeights.SemiBold, Foreground = Bright };
                Put(c, new Border { Width = w - 2, Height = h - 2, CornerRadius = new CornerRadius(round ? 40 : 5), BorderThickness = new Thickness(1), BorderBrush = Bright, Background = Navy,
                    Child = new Viewbox { Child = text, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(round ? 0 : 3, 1, round ? 0 : 3, 1) } }, x + 1, y + 1);
                return Write(c, label, lx, ly, lw, 11.5, Bright, align);
            });
            blocks.Move(new Status()); // everything at rest
            Write(c, second ? "With " + Controls.Names[controls.Shift] + (controls.ShiftWay == PutOn.WhileOn ? " held" : " pressed") : Controls.PresetNames.FirstOrDefault(n => Controls.Preset(n).Same(controls)) ?? "Own controls", 390, 84, 300, 14, Bright);
            var plain = Enumerable.Range(0, Controls.Count).Any(i => UsedButton(i).Sends == Sends.Joystick);
            if (plain) Write(c, "A plain number is a joystick button.", 800, 676, 270, 13, Bright, TextAlignment.Right);
            c.Measure(new Size(c.Width, c.Height)); c.Arrange(new Rect(0, 0, c.Width, c.Height)); c.UpdateLayout();
            var shot = new RenderTargetBitmap((int)(c.Width * zoom), (int)(c.Height * zoom), 96 * zoom, 96 * zoom, PixelFormats.Pbgra32);
            shot.Render(c);
            var grey = new FormatConvertedBitmap(shot, PixelFormats.Gray8, null, 0);
            var px = new byte[grey.PixelWidth * grey.PixelHeight];
            grey.CopyPixels(px, grey.PixelWidth, 0);
            // The drawing's own background becomes white, its brightest lines nearly black.
            for (int i = 0; i < px.Length; i++) px[i] = (byte)Math.Max(0, Math.Min(255, 255 - (px[i] - 24) * 1.35));
            return BitmapSource.Create(grey.PixelWidth, grey.PixelHeight, 96 * zoom, 96 * zoom, PixelFormats.Gray8, null, px, grey.PixelWidth);
        }
    }
}
