using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MegaJockey
{
    /// <summary>The Light show page: the user's own show, picture by picture.</summary>
    partial class MainWindow
    {
        readonly ToggleButton[] showLamps = new ToggleButton[Lights.LampCount];
        readonly Rect[] lampAt = new Rect[Lights.LampCount];
        int frame;                                        // being edited
        bool showPlaying, frameFull;
        int showSent;                                     // when the controller last heard from this page
        byte[] sentShow = new Lights().EncodeShow(0), keptShow = new Lights().EncodeShow(0);

        bool OnShow { get { return Get<RadioButton>("ShowPage").IsChecked == true; } }

        // ---- Presets ------------------------------------------------------

        static readonly string[] ShowPresets = { "Scanner", "Stripes", "Heartbeat", "Checkers", "Count in", "Footsteps", "Breathing", "Curtain", "Sparks", "Reload", "Empty" };
        // How far to the right each light is: the same numbers as in the driver. No picture asks for more
        // lights than it shows at once.
        static readonly int[] Across = { 240, 243, 243, 243, 184, 206, 184, 206, 184, 206, 160, 160, 160, 102, 128, 152, 147, 147, 147, 134, 134, 134, 102, 128, 152, 95, 101, 108, 115, 122, -1, 29, 29, 29, 29, 29, 29, 29 };
        const ulong AllLamps = ((1UL << Lights.LampCount) - 1) & ~(1UL << 30);

        static ulong Where(Func<int, bool> which) { ulong v = 0; for (int i = 0; i < Lights.LampCount; i++) if (Across[i] >= 0 && which(i)) v |= 1UL << i; return v; }
        static List<Frame> ShowPreset(string name)
        {
            var f = new List<Frame>();
            Action<ulong, int, int, bool> add = (lamps, level, time, fade) => f.Add(new Frame { Lamps = lamps, Level = level, Time = time, Fade = fade });
            int[] stops = { 29, 100, 118, 134, 156, 184, 206, 243 };
            Func<int, ulong> near = i => Where(l => Math.Abs(Across[l] - stops[i]) == stops.Min(s => Math.Abs(Across[l] - s)));
            switch (name)
            {
                case "Scanner": // there and back
                    for (int i = 0; i < stops.Length; i++) add(near(i), 15, 4, true);
                    for (int i = stops.Length - 2; i > 0; i--) add(near(i), 15, 4, true);
                    break;
                case "Stripes":
                    for (int i = 0; i < 3; i++) add(Where(l => l % 3 == i), 12, 8, true);
                    break;
                case "Heartbeat":
                    add(AllLamps, 15, 3, true); add(0, 15, 5, true); add(AllLamps, 10, 3, true); add(0, 15, 24, true);
                    break;
                case "Checkers":
                    add(Where(l => l % 2 == 0), 15, 15, false); add(Where(l => l % 2 == 1), 15, 15, false);
                    break;
                case "Count in": // Comm 1 to 5, then everything
                    for (int i = 0; i < 5; i++) add(((1UL << i + 1) - 1) << 25, 15, 20, false);
                    add(AllLamps, 15, 6, false); add(0, 15, 30, true);
                    break;
                case "Footsteps": // left, right
                    foreach (bool left in new[] { true, false }) { add(Where(l => Across[l] < 134 == left), 15, 2, false); add(0, 15, 12, true); }
                    break;
                case "Breathing":
                    add(AllLamps, 12, 25, true); add(AllLamps, 2, 25, true);
                    break;
                case "Curtain": // from the sides to the middle, and open again
                    ulong drawn = 0;
                    for (int i = 0; i < 4; i++) add(drawn |= near(i) | near(7 - i), 15, 4, true);
                    add(AllLamps, 15, 10, false);
                    for (int i = 3; i >= 0; i--) add(drawn &= ~(near(i) | near(7 - i)), 15, 4, true);
                    break;
                case "Sparks":
                    for (int i = 0; i < 13; i++) add(Where(l => (l * 7 + i * 5) % 13 < 2), 15, 3, true);
                    break;
                case "Reload": // the gear lights fill up, then the weapons are ready
                    for (int i = 0; i < 7; i++) add(((1UL << i + 1) - 1) << 31, 12, 5, false);
                    for (int i = 0; i < 3; i++) { add(AllLamps & ~(127UL << 31), 15, 2, false); add(127UL << 31, 12, 2, false); }
                    break;
            }
            foreach (var x in f) x.Lamps = Lights.Fit(x.Lamps);
            return f;
        }
        static bool SameFrames(List<Frame> a, List<Frame> b) { return new Lights { Frames = a }.EncodeShow(0).SequenceEqual(new Lights { Frames = b }.EncodeShow(0)); }

        // ---- The page -----------------------------------------------------

        Frame CurrentFrame { get { return frame >= 0 && frame < live.Frames.Count ? live.Frames[frame] : null; } }

        void BuildShow()
        {
            var c = Get<Canvas>("ShowPanel");
            c.RenderTransform = new TranslateTransform(0, -122);
            DrawBlocks(c, (row, label, lx, ly, lw, align, x, y, w, h, round) =>
            {
                int lamp = row >= Controls.FirstGear && row < Controls.FirstTuner ? 31 + row - Controls.FirstGear : row < AxisRow ? Array.IndexOf(Lights.ButtonNames, Controls.Names[row]) : -1;
                if (row >= AxisRow) return Write(c, label, 168, ly, 168, 11.5, Unlighted);
                var name = Write(c, label, lx, ly, lw, 11.5, lamp >= 0 ? Ink : Unlighted, align);
                if (lamp < 0) { Put(c, new Border { Width = w - 2, Height = h - 2, CornerRadius = new CornerRadius(round ? 40 : 5), BorderThickness = new Thickness(1), BorderBrush = Dim, IsHitTestVisible = false }, x + 1, y + 1); return name; }
                var b = showLamps[lamp] = new ToggleButton { Width = w, Height = h, Style = (Style)Window.Resources["Lamp"], ToolTip = Say.T(Controls.Names[row]), Background = new SolidColorBrush(Unlit) };
                AutomationProperties.SetName(b, Say.T(Controls.Names[row]));
                lampAt[lamp] = new Rect(x, y - 122, w, h);
                b.Click += (o, e) =>
                {
                    showPlaying = false;
                    if (live.Frames.Count == 0) { live.Frames.Add(new Frame()); frame = 0; }
                    ulong then = CurrentFrame.Lamps ^ 1UL << lamp;
                    // One more than the controller may light: say so instead. Fewer is always fine.
                    if ((then >> lamp & 1) != 0 && Lights.Fit(then) != then) { frameFull = true; Refresh(); return; }
                    CurrentFrame.Lamps = then;
                    Changed();
                };
                Put(c, b, x, y);
                return name;
            }).Move(new Status());

            var list = Get<ListBox>("Frames");
            list.SelectionChanged += (o, e) => { if (!filling && list.SelectedIndex >= 0) { showPlaying = false; frame = list.SelectedIndex; showSent = 0; Refresh(); } };
            Action<string, Action<Frame>> button = (name, act) => Get<Button>(name).Click += (o, e) => { act(CurrentFrame); Changed(); };
            button("FrameAll", f => f.Lamps = Lights.Fit(AllLamps)); button("FrameNone", f => f.Lamps = 0); button("FrameSwap", f => f.Lamps = Lights.Fit(AllLamps & ~f.Lamps));
            Action<int> move = by => { var f = CurrentFrame; live.Frames.RemoveAt(frame); frame += by; live.Frames.Insert(frame, f); };
            button("FrameLeft", f => move(-1)); button("FrameRight", f => move(1));
            button("FrameRemove", f => { live.Frames.RemoveAt(frame); frame = Math.Max(0, Math.Min(frame, live.Frames.Count - 1)); });
            Edit<Slider>("FrameLevel", s => s.ValueChanged += (o, e) => { if (!filling) { CurrentFrame.Level = (int)s.Value; Changed(); } });
            Edit<Slider>("FrameTime", s => s.ValueChanged += (o, e) => { if (!filling) { CurrentFrame.Time = (int)s.Value; Changed(); } });
            Edit<CheckBox>("FrameFade", b => b.Click += (o, e) => { CurrentFrame.Fade = b.IsChecked == true; Changed(); });
            Get<Button>("FrameAdd").Click += (o, e) =>
            {
                // A copy: most pictures differ little from the one before.
                var f = CurrentFrame == null ? new Frame() : CurrentFrame.Clone();
                frame = live.Frames.Count == 0 ? 0 : frame + 1;
                live.Frames.Insert(frame, f);
                showPlaying = false;
                Changed();
            };
            Get<Button>("ShowPlay").Click += (o, e) => { showPlaying = !showPlaying; showSent = 0; if (!showPlaying) StopShow(); Refresh(); };
        }

        /// <summary>Passes the show on to the controller, if it is a new one.</summary>
        void SendShow()
        {
            var now = live.EncodeShow(0);
            if (now.SequenceEqual(sentShow)) return;
            sentShow = now;
            showSent = 0;
            Send(live.EncodeShow(0));
        }

        void StopShow() { showPlaying = false; Send(new byte[] { 18, 0, (byte)MegaJockey.Show.Own }); }

        static string FrameTime(int t) { return Seconds(t / 30.0); }

        /// <summary>Called from Refresh, with filling set.</summary>
        void RefreshShow()
        {
            if (!OnShow) { if (showPlaying) StopShow(); return; }
            frame = Math.Max(0, Math.Min(frame, live.Frames.Count - 1));
            var list = Get<ListBox>("Frames");
            while (list.Items.Count > live.Frames.Count) list.Items.RemoveAt(list.Items.Count - 1);
            while (list.Items.Count < live.Frames.Count) list.Items.Add(new ListBoxItem());
            for (int i = 0; i < live.Frames.Count; i++)
            {
                var item = (ListBoxItem)list.Items[i];
                var f = live.Frames[i];
                string look = f.Lamps + " " + f.Level + " " + f.Time + " " + f.Fade + " " + i;
                var old = item.Content as FrameworkElement;
                if (old != null && look.Equals(old.Tag)) continue;
                item.Content = Thumbnail(f, i, look);
                AutomationProperties.SetName(item, Say.T("Picture " + (i + 1) + ", " + FrameTime(f.Time) + (f.Fade ? ", fades" : "")));
            }
            list.SelectedIndex = live.Frames.Count > 0 && !showPlaying ? frame : -1;
            Show(Get<TextBlock>("NoFrames"), live.Frames.Count == 0);
            var now = CurrentFrame;
            bool ready = state == LinkState.Ready;
            Get<Button>("FrameAdd").IsEnabled = live.Frames.Count < Lights.MaxFrames;
            Get<Button>("ShowPlay").IsEnabled = ready && live.Frames.Count > 0;
            Get<Button>("ShowPlay").Content = Say.T(showPlaying ? "Stop" : "Play");
            Get<TextBlock>("ShowSummary").Text = Say.T(live.Frames.Count == 0 ? "" : live.Frames.Count + (live.Frames.Count == 1 ? " picture, " : " pictures, ") + FrameTime(live.Frames.Sum(f => f.Time)) + ", then from the start again");
            Get<TextBlock>("FrameTitle").Text = Say.T(now == null ? "Your own light show" : showPlaying ? "Playing" : "Picture " + (frame + 1) + " of " + live.Frames.Count);
            Get<TextBlock>("FrameNote").Text = Say.T(now == null ? "Made of pictures that follow each other, like a flip book." : "Click the lights you want on.");
            bool over = now != null && Lights.Fit(now.Lamps) != now.Lamps;
            Get<TextBlock>("FrameLimit").Text = Say.T(over ? "This picture has too many lights, so some will stay dark. At most 18 can be on at once, and 6 that share a chip. Switch some off."
                : "That one stays off: at most 18 lights can be on at once, and 6 that share a chip. Switch another one off first.");
            Show(Get<TextBlock>("FrameLimit"), over || frameFull);
            frameFull = false;
            Show(Get<StackPanel>("FrameBox"), now != null && !showPlaying);
            if (now == null) { foreach (var b in showLamps) if (b != null) Paint(b, 0); return; }
            Get<Slider>("FrameLevel").Value = now.Level; Get<TextBlock>("FrameLevelText").Text = Say.T(now.Level == 1 ? "1 (flickers)" : now.Level.ToString());
            var time = Get<Slider>("FrameTime");
            time.Maximum = Math.Max(90, now.Time); time.Value = now.Time; Get<TextBlock>("FrameTimeText").Text = Say.T(FrameTime(now.Time));
            Get<CheckBox>("FrameFade").IsChecked = now.Fade;
            Get<Button>("FrameLeft").IsEnabled = frame > 0; Get<Button>("FrameRight").IsEnabled = frame < live.Frames.Count - 1;
            if (!showPlaying) for (int i = 0; i < showLamps.Length; i++) if (showLamps[i] != null) Paint(showLamps[i], (now.Lamps >> i & 1) != 0 ? now.Level : 0);
        }

        static void Paint(ToggleButton b, int level)
        {
            b.IsChecked = false; // its light shows whether it is on
            ((SolidColorBrush)(b.Background = new SolidColorBrush())).Color = level == 0 ? Unlit : Mix(Unlit, Lit, Math.Pow(level / 15.0, 0.6));
        }

        UIElement Thumbnail(Frame f, int index, string look)
        {
            var c = new Canvas { Width = 113, Height = 37 };
            double z = 113 / 1080.0;
            for (int i = 0; i < lampAt.Length; i++)
            {
                if (showLamps[i] == null) continue;
                bool on = (f.Lamps >> i & 1) != 0;
                Put(c, new Rectangle { Width = Math.Max(3, lampAt[i].Width * z - 0.6), Height = Math.Max(2, lampAt[i].Height * z - 0.6), Fill = new SolidColorBrush(on ? Mix(Unlit, Lit, Math.Pow(f.Level / 15.0, 0.6)) : Color.FromRgb(0x1D, 0x33, 0x45)) }, lampAt[i].X * z, lampAt[i].Y * z);
            }
            var all = new StackPanel { Tag = look, Margin = new Thickness(-1, -2, -1, 0) };
            all.Children.Add(c);
            all.Children.Add(new TextBlock { Text = (index + 1) + "   " + Say.T(FrameTime(f.Time)) + (f.Fade ? "   " + Say.T("fades") : ""), FontSize = 11, Foreground = Quiet });
            return all;
        }

        /// <summary>Keeps the controller on this page's picture, for as long as the page is open.</summary>
        void WatchShow(Status s)
        {
            if (!OnShow || s.State != LinkState.Ready || !Window.IsVisible) return;
            if (showPlaying) foreach (int i in Enumerable.Range(0, showLamps.Length)) if (showLamps[i] != null) Paint(showLamps[i], s.Lamps[i + FirstLamp]);
            if (live.Frames.Count == 0 || showSent != 0 && Environment.TickCount - showSent < 500) return;
            showSent = Environment.TickCount | 1;
            if (showPlaying) { Send(new byte[] { 18, 15, (byte)MegaJockey.Show.Own }); return; }
            var r = new byte[22];
            r[0] = 2; r[1] = 10;
            for (int i = 0; i < Lights.LampCount; i++) if ((CurrentFrame.Lamps >> i & 1) != 0) r[(i + FirstLamp) / 2] |= (byte)(CurrentFrame.Level << ((i + FirstLamp) % 2 * 4));
            Send(r);
        }
    }
}
