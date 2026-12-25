using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MegaJockey
{
    /// <summary>The Controls page's two pictures, and the mode switch combo. The list
    /// holds the selection; the pictures show and change it.</summary>
    partial class MainWindow
    {
        // ---- Mega Jockey -------------------------------------------------
        // Laid out like the controller itself: the lever tops, the three blocks and
        // the pedals, in the manner of the test screen in Steel Battalion.

        class Part { public ToggleButton Button; public TextBlock Label, Sends; public Path Cross; }
        readonly Part[] parts = new Part[Controls.Count + Controls.AxisCount];

        /// <summary>The three blocks, drawn once for each page, with the parts that move.</summary>
        class Blocks
        {
            public UIElement Aim, Rotation, GearKnob, Sight;
            public Line Tuner;
            public RectangleGeometry[] Pedals; // null, like Sight, where only the blocks are drawn
            public void Move(Status s)
            {
                Func<int, double> at = i => s.Axes[i] / 65535.0 - 0.5;
                Canvas.SetLeft(Aim, 836 + 84 * at(0)); Canvas.SetTop(Aim, 236 + 58 * at(1));
                Canvas.SetLeft(Rotation, 252 + 108 * at(2));
                if (Sight != null) { Canvas.SetLeft(Sight, 258 + 36 * at(3)); Canvas.SetTop(Sight, 65 + 36 * at(4)); }
                for (int i = 0; Pedals != null && i < 3; i++) { double h = Pedals[i].Rect.Bottom, down = at(Controls.FirstPedal + i) + 0.5; Pedals[i].Rect = new Rect(0, h * (1 - down), 80, h * down); }
                for (int i = 0; i < 7; i++) if ((s.Controls >> (Controls.FirstGear + i) & 1) != 0) Canvas.SetTop(GearKnob, gearY[i]);
                for (int i = 0; i < 16; i++) if ((s.Controls >> (Controls.FirstTuner + i) & 1) != 0) ((RotateTransform)Tuner.RenderTransform).Angle = TunerAngle(i);
            }
        }
        /// <summary>Puts one control in a drawing and returns its label.</summary>
        delegate TextBlock Place(int row, string label, double lx, double ly, double lw, TextAlignment align, double x, double y, double w, double h, bool round = false);
        Blocks megaBlocks, lightBlocks;

        /// <summary>Position 0 of the dial is at 9 o'clock, and it counts clockwise.</summary>
        static double TunerAngle(int position) { return position * 22.5 - 90; }
        static readonly double[] gearY = { 383, 355.5, 328, 300.5, 273, 245.5, 218 }; // R N 1-5

        static SolidColorBrush Paint(uint rgb) { var p = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); p.Freeze(); return p; }
        static readonly Brush Navy = Paint(0x04152C), Dim = Paint(0x3F6676), Wire = Paint(0x7FB0BE), Bright = Paint(0xC6EEF3), Ink = Paint(0xA9D3DC),
            Green = Paint(0x49EBA4), Quiet = Paint(0x93A8B3), Edge = Paint(0x6C828E), SendsColor = Paint(0x8FC4F0),
            Off = Paint(0xFF9AAB), Unlighted = Paint(0x7FA3B0), Picking = Paint(0x0B6FC2), GreenGlass = new SolidColorBrush(Color.FromArgb(0xA0, 0x20, 0xD8, 0x90));

        static T Put<T>(Canvas c, T e, double x, double y) where T : UIElement { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); c.Children.Add(e); return e; }
        static Path Draw(Canvas c, string data, Brush stroke, double width = 1, Brush fill = null)
        {
            var p = new Path { Data = Geometry.Parse(data), Stroke = stroke, StrokeThickness = width, Fill = fill, IsHitTestVisible = false };
            c.Children.Add(p);
            return p;
        }
        static TextBlock Write(Canvas c, string text, double x, double y, double w, double size, Brush color, TextAlignment align = TextAlignment.Center, bool bold = false)
        {
            return Put(c, new TextBlock { Text = text, Width = w, FontSize = size, Foreground = color, TextAlignment = align, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                LineHeight = size + 0.5, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, IsHitTestVisible = false }, x, y);
        }

        /// <summary>The quartered disc that shows where a lever is.</summary>
        static UIElement Target(Canvas c, double r)
        {
            var g = new Canvas { IsHitTestVisible = false };
            g.Children.Add(new Path { Data = new EllipseGeometry(new Point(), r, r), Fill = Navy, Stroke = Bright, StrokeThickness = 1.5 });
            string s = r.ToString(System.Globalization.CultureInfo.InvariantCulture);
            g.Children.Add(new Path { Data = Geometry.Parse(string.Format("M0,0 L0,-{0} A{0},{0} 0 0 1 {0},0 Z M0,0 L0,{0} A{0},{0} 0 0 1 -{0},0 Z", s)), Fill = Bright });
            return Put(c, g, 0, 0);
        }

        /// <summary>The top of a lever, seen from the seat. The aiming lever's has a cross.</summary>
        static Canvas LeverHead(bool cross)
        {
            var g = new Canvas { IsHitTestVisible = false };
            Draw(g, "M-18,-41 H18 L28,-20 V31 L18,41 H-18 L-28,31 V-20 Z", Bright, 1.6, Navy);
            Draw(g, "M-18,-41 V10 H18 V-41 M-28,-20 L-18,-24 H18 L28,-20 M-18,10 L-28,31 M18,10 L28,31 M-17,14 H17 L24,30 L17,37 H-17 L-24,30 Z", Wire);
            Draw(g, cross ? "M0,-17 V-10 M0,9 V16 M-16,-3 H-9 M9,-3 H16" : "M0,-17 V-10 M0,9 V16", Bright, 2.4);
            return g;
        }

        /// <summary>A control: its name, and a box with what it sends.</summary>
        TextBlock AddPart(int row, string label, double lx, double ly, double lw, TextAlignment align, double x, double y, double w, double h, bool round = false)
        {
            var c = Get<Canvas>("Mega");
            var p = new Part();
            p.Label = Write(c, label, lx, ly, lw, 11.5, Ink, align);
            p.Sends = new TextBlock { FontSize = round ? 11 : 13, FontWeight = FontWeights.SemiBold, Foreground = Paint(0xE8FBFF) };
            p.Cross = new Path { Data = Geometry.Parse("M0,0 L1,1 M0,1 L1,0"), Stretch = Stretch.Fill, Stroke = Paint(0xE2566B), StrokeThickness = 1.6, Margin = new Thickness(round ? 4 : 3), IsHitTestVisible = false };
            var face = new Grid();
            face.Children.Add(p.Cross);
            if (round) p.Cross.Opacity = 0.35; // behind the number
            // Long key names shrink to fit.
            face.Children.Add(new Viewbox { Child = p.Sends, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(round ? 0 : 3, 1, round ? 0 : 3, 1) });
            p.Button = new ToggleButton { Width = w, Height = h, Content = face, Style = (Style)Window.Resources[round ? "RoundWire" : "Wire"] };
            p.Button.Click += (o, e) =>
            {
                bool add = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
                var keep = add ? Picked().Where(r => r != row).ToList() : new List<int>();
                if (!add || p.Button.IsChecked == true) keep.Add(row);
                SelectRows(keep);
            };
            parts[row] = p;
            Put(c, p.Button, x, y);
            return p.Label;
        }

        void BuildMega() { megaBlocks = DrawController(Get<Canvas>("Mega"), AddPart); }

        /// <summary>The whole controller: lever tops, blocks and pedals.</summary>
        Blocks DrawController(Canvas c, Place place)
        {
            const TextAlignment mid = TextAlignment.Center, right = TextAlignment.Right;
            Func<string, int> at = Controls.Index;

            Write(c, "MEGA JOCKEY 9000", 390, 40, 300, 25, Bright, mid, true);
            Draw(c, "M400,73 H680 M430,78 H650", Dim);

            // Left lever: rotation, with the sight change stick on top
            Draw(c, "M230,12 H286 L310,42 V88 L286,118 H230 L206,88 V42 Z", Wire, 1.2, Navy);
            Draw(c, "M233,17 H283 L305,44 V86 L283,113 H233 L211,86 V44 Z", Dim);
            Draw(c, "M258,37 a28,28 0 1 0 0.1,0 Z", Wire);
            Draw(c, "M258,28 V37 M258,93 V102 M221,65 H230 M286,65 H295", Bright, 2);
            Draw(c, "M196,32 H214 M196,65 H206 M196,98 H214", Dim);
            var sight = Target(c, 10);
            place(AxisRow + 3, "SIGHT  LEFT / RIGHT", 0, 25, 118, right, 124, 19, 72, 25);
            place(AxisRow + 4, "SIGHT  UP / DOWN", 0, 58, 118, right, 124, 52, 72, 25);
            place(at("Sight Change"), "SIGHT CHANGE", 0, 91, 118, right, 124, 85, 72, 25);

            // Right lever
            Draw(c, "M784,8 H842 L862,30 V96 L842,118 H780 L752,90 V42 Z", Wire, 1.2, Navy);
            Draw(c, "M786,13 H840 L857,32 V94 L840,113 H782 L757,88 V44 Z", Dim);
            place(0, "MAIN\nWEAPON", 795, 15, 60, mid, 808, 42, 34, 62);
            place(2, "LOCK ON", 756, 52, 50, mid, 766, 67, 29, 29, true);
            place(1, "FIRE", 866, 8, 54, mid, 874, 24, 38, 80);
            Draw(c, "M874,92 H912", Dim);
            place(AxisRow, "AIM  LEFT / RIGHT", 926, 36, 70, right, 1002, 30, 70, 25);
            place(AxisRow + 1, "AIM  UP / DOWN", 926, 70, 70, right, 1002, 64, 70, 25);

            var b = DrawBlocks(c, place);
            b.Sight = sight;
            b.Pedals = new RectangleGeometry[3];

            // Pedals
            Draw(c, "M300,524 L318,506 H440 L466,482 H762 L780,500 V674 L762,692 H586 L570,676 H386 L370,692 H318 L300,674 Z", Wire, 1.6, Navy);
            Draw(c, "M306,526 L321,512 H443 L469,488 H759 L774,503 V626 H306 Z M446,511 V626 M306,632 H774", Dim);
            Draw(c, "M330,684 H362 M598,684 H752", Dim);
            string[] shape = { "M9,0 H41 L63,46 Q66,52 66,59 V113 H35 L24,102 V72 Q24,65 20,58 L0,14 Z", "M3,0 H49 L52,3 L47,92 L44,95 H8 L5,92 L0,3 Z", "M0,0 H52 V111 H0 Z" };
            string[] holes = { "M28,25 h.1 M43,56 h.1 M45,89 h.1", "M16,16 h.1 M36,16 h.1 M16,47 h.1 M36,47 h.1 M16,77 h.1 M36,77 h.1", "M26,27 h.1 M26,55 h.1 M26,84 h.1" };
            string[] small = { "M12,10 h.1 M37,10 h.1 M20,37 h.1 M51,37 h.1 M29,60 h.1 M60,60 h.1 M30,83 h.1 M60,83 h.1 M38,107 h.1 M60,107 h.1", "", "M9,13 h.1 M43,13 h.1 M9,41 h.1 M43,41 h.1 M9,69 h.1 M43,69 h.1 M9,97 h.1 M43,97 h.1" };
            double[] px = { 343, 523, 660 }, py = { 517, 515, 502 }, high = { 113, 95, 111 };
            for (int i = 0; i < 3; i++)
            {
                var size = new ScaleTransform(i == 0 ? 0.92 : 1, i == 0 ? 0.92 : 1); // its part of the plate is lower
                b.Pedals[i] = new RectangleGeometry(new Rect(0, high[i], 80, 0));
                foreach (var brush in new[] { Navy, Green })
                {
                    var p = new Path { Data = Geometry.Parse(shape[i]), Stroke = Bright, StrokeThickness = 1.6, Fill = brush, IsHitTestVisible = false, StrokeLineJoin = PenLineJoin.Round, RenderTransform = size };
                    if (brush == Green) { p.Clip = b.Pedals[i]; p.Opacity = 0.75; }
                    Put(c, p, px[i], py[i]);
                }
                foreach (var ring in new[] { Bright, Navy }) foreach (bool big in new[] { true, false })
                    Put(c, new Path { Data = Geometry.Parse(big ? holes[i] : small[i]), Stroke = ring, StrokeThickness = (big ? 11 : 5.4) - (ring == Navy ? 2.6 : 0), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false, RenderTransform = size }, px[i], py[i]);
            }
            string[] pedals = { "LEFT", "MIDDLE", "RIGHT" };
            double[] bx = { 372, 535, 685 };
            for (int i = 0; i < 3; i++) place(AxisRow + Controls.FirstPedal + i, pedals[i], bx[i] - 62, 645, 44, right, bx[i] - 14, 639, 64, 25);
            return b;
        }

        Blocks DrawBlocks(Canvas c, Place place)
        {
            var b = new Blocks();
            const TextAlignment mid = TextAlignment.Center, left = TextAlignment.Left, right = TextAlignment.Right;
            Func<string, int> at = Controls.Index;
            Action<string, string, double, double, double, double, double> above = (name, label, x, y, w, h, up) => place(at(name), label, x - 12, y - up, w + 24, mid, x, y, w, h);
            Action<double> block = x =>
            {
                Draw(c, string.Format("M{0},128 h348 v342 h-348 Z", x), Wire, 1.6, Navy);
            };
            Action<double, double> screw = (x, y) => Draw(c, string.Format("M{0},{1} m0,-3.5 l3.5,3.5 l-3.5,3.5 l-3.5,-3.5 Z", x, y), Dim);

            // Left block
            block(8);
            Draw(c, "M16,136 H348 V336 H172 L146,462 H16 Z", Dim);
            Draw(c, "M356,342 H178 L152,470 M356,347 H182 L157,470", Dim);
            foreach (var p in new[] { new Point(23, 143), new Point(341, 143), new Point(23, 455), new Point(138, 455), new Point(341, 329), new Point(23, 300) }) screw(p.X, p.Y);
            Write(c, "LEFT BLOCK", 240, 146, 94, 14, Bright, right, true);
            Write(c, "GEAR LEVER", 38, 160, 110, 12.5, Bright, left);
            Draw(c, "M38,177 H146 V200", Dim);
            Draw(c, "M44,186 h34 v230 h-34 Z", Wire);
            Draw(c, "M50,206 a11,11 0 0 1 22,0 V396 a11,11 0 0 1 -22,0 Z", Wire);
            var ticks = new System.Text.StringBuilder("M36,218 V383");
            foreach (double y in gearY) ticks.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, " M{0},{1} H36", y == 218 || y > 350 ? 27 : 31, y);
            Draw(c, ticks.ToString(), Bright, 1.4);
            // The handle reaches out to the left of its slot
            var handle = new Canvas { IsHitTestVisible = false };
            Draw(handle, "M-42,-15 H20 V15 H-42 Z", Bright, 1.6, Navy);
            Draw(handle, "M-38,-15 V15 M16,-15 V15 M-38,-7.5 H16 M-38,7.5 H16", Wire);
            Target(handle, 6.5);
            b.GearKnob = Put(c, handle, 61, gearY[1]);
            string[] gears = { "R", "N", "1", "2", "3", "4", "5" };
            for (int i = 0; i < 7; i++)
            {
                var name = place(Controls.FirstGear + i, gears[i], 82, gearY[i] - 9, 16, mid, 101, gearY[i] - 11.5, 44, 23);
                name.FontSize = 16; name.FontWeight = FontWeights.Bold; name.LineHeight = 17;
            }
            Draw(c, "M168,174 H336 M168,284 H336", Wire, 1.6);
            Draw(c, "M210,198 V188 H294 V198 M210,256 V266 H294 V256", Bright, 1.6);
            Draw(c, "M166,221 h5 v12 h-5 Z M175,221 h9 v12 h-9 Z M188,221 h128 v12 h-128 Z M320,221 h9 v12 h-9 Z M333,221 h5 v12 h-5 Z", null, 0, Dim);
            Draw(c, "M224,207 H280 V247 H224 Z M224,207 L235,214 H269 L280,207 M224,247 L235,240 H269 L280,247", Dim);
            Canvas.SetLeft(Target(c, 8), 252); Canvas.SetTop(c.Children[c.Children.Count - 1], 227);
            b.Rotation = Put(c, LeverHead(false), 252, 227);
            place(AxisRow + 2, "ROTATION LEVER", 176, 304, 92, right, 274, 298, 62, 25);
            Write(c, "TOGGLE SWITCHES", 192, 353, 150, 12.5, Bright, left);
            string[] toggles = { "FILTER CONTROL", "OXYGEN SUPPLY", "FUEL FLOW RATE", "BUFFER MATERIAL", "VT LOCATION" };
            for (int i = 0; i < 5; i++)
            {
                double x = i < 2 ? 178 : 266, y = i < 2 ? 445 - i * 35 : 445 - (i - 2) * 35;
                place(Controls.FirstSwitch + i, toggles[i], x - 4, y - 14, 84, mid, x, y, 76, 19);
            }

            // Centre block
            block(366);
            Draw(c, "M374,136 H706 V338 H566 L542,358 H374 Z", Dim);
            foreach (var p in new[] { new Point(381, 143), new Point(534, 143), new Point(381, 350), new Point(534, 350) }) screw(p.X, p.Y);
            Write(c, "COMMUNICATION", 392, 142, 130, 12.5, Bright, left);
            Draw(c, "M401,164 V159 H517 V164 M430,159 V164 M459,159 V164 M488,159 V164", Dim);
            for (int i = 0; i < 5; i++) place(at("Comm 1") + i, (i + 1).ToString(), 386 + i * 29, 167, 30, mid, 388 + i * 29, 180, 26, 36);
            Write(c, "TUNER", 381, 222, 40, 12.5, Bright, left);
            Draw(c, "M462,252 a37,37 0 1 0 0.1,0 Z", Wire, 1.4);
            Draw(c, "M462,257 a32,32 0 1 0 0.1,0 Z", Dim);
            b.Tuner = new Line { X1 = 0, Y1 = -8, X2 = 0, Y2 = -30, Stroke = Bright, StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false, RenderTransform = new RotateTransform(TunerAngle(0)) };
            Put(c, b.Tuner, 462, 289);
            for (int i = 0; i < 16; i++)
            {
                double a = TunerAngle(i) * Math.PI / 180;
                place(Controls.FirstTuner + i, "", 0, 0, 10, mid, 462 + 54 * Math.Sin(a) - 9.5, 289 - 54 * Math.Cos(a) - 9.5, 19, 19, true);
            }
            Draw(c, "M541,184 H535 V318 H541 M535,251 H541", Wire, 1.6);
            string[,] f = { { "F1", "F1" }, { "Tank Detach", "TANK\nDETACH" }, { "Forecast Shooting System", "FORECAST\nSHOOTING" }, { "F2", "F2" }, { "Override", "OVERRIDE" }, { "Manipulator", "MANIPULATOR" },
                { "F3", "F3" }, { "Night Scope", "NIGHT\nSCOPE" }, { "Line Color Change", "LINE COLOR\nCHANGE" } };
            for (int i = 0; i < 9; i++)
            {
                bool two = f[i, 1].Contains("\n");
                above(f[i, 0], f[i, 1], 545 + i % 3 * 54, 167 + i / 3 * 66, 46, 36, two ? 28 : 16);
            }
            Write(c, "CENTER BLOCK", 600, 343, 104, 14, Bright, right, true);
            Draw(c, "M376,378 V363 H470 M480,363 H590 M704,376 V363 M704,384 V420 M704,430 V464 H684", Bright, 2);
            string[,] g = { { "Washing", "WASHING" }, { "Extinguisher", "EXTINGUISHER" }, { "Chaff", "CHAFF" }, { "Main Weapon Control", "MAIN WEAPON CONTROL" }, { "Sub Weapon Control", "SUB WEAPON CONTROL" }, { "Magazine Change", "MAGAZINE CHANGE" } };
            for (int i = 0; i < 6; i++) above(g[i, 0], g[i, 1], 385 + i % 3 * 106, 383 + i / 3 * 45, 98, 25, 14);

            // Right block
            block(724);
            Draw(c, "M732,136 H1064 V266 H938 L908,338 H732 Z", Dim);
            Draw(c, "M1072,272 H942 L912,344 H724 M1072,277 H946 L916,349 H724", Dim);
            foreach (var p in new[] { new Point(739, 143), new Point(925, 143), new Point(1057, 143), new Point(739, 331), new Point(898, 331), new Point(1057, 259) }) screw(p.X, p.Y);
            Write(c, "RIGHT BLOCK", 750, 146, 100, 14, Bright, left, true);
            Draw(c, "M828,170 H784 L770,184 V228 M770,244 V290 L784,304 H828 M844,304 H888 L902,290 V244 M902,228 V184 L888,170 H844", Bright, 2);
            Draw(c, "M836,162 V180 M836,294 V312 M762,236 H780 M892,236 H910", Bright, 3);
            Draw(c, "M803,203 h66 v66 h-66 Z M803,203 L869,269 M869,203 L803,269", Dim);
            Draw(c, "M836,218 a18,18 0 1 0 0.1,0 Z", Wire, 1, Navy);
            Canvas.SetLeft(Target(c, 9), 836); Canvas.SetTop(c.Children[c.Children.Count - 1], 236);
            b.Aim = Put(c, LeverHead(true), 836, 236);
            Write(c, "AIMING LEVER", 906, 176, 70, 12.5, Bright, left);
            Draw(c, "M903,196 L910,192 H966", Dim);
            // The striped surround of the eject button
            var stripes = new DrawingBrush { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 16, 16), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 16, 16), ViewboxUnits = BrushMappingMode.Absolute,
                Drawing = new GeometryDrawing(Dim, null, Geometry.Parse("M0,8 L8,0 H16 L0,16 Z M16,8 V16 H8 Z")) };
            Put(c, new Rectangle { Width = 82, Height = 104, Fill = stripes, IsHitTestVisible = false }, 978, 154);
            Put(c, new Rectangle { Width = 66, Height = 18, Fill = Navy, Stroke = Wire, IsHitTestVisible = false }, 986, 162);
            place(at("Eject"), "EJECT", 986, 165, 66, mid, 986, 186, 66, 64);
            Draw(c, "M994,300 V284 H1068 V330 M1068,342 V390 M1068,402 V464 H994 V452 M994,316 V360 M994,376 V436", Bright, 2);
            string[] machine = { "Cockpit Hatch", "Ignition", "Start" }, machineText = { "COCKPIT\nHATCH", "IGNITION", "START" };
            for (int i = 0; i < 3; i++)
            {
                double y = 291 + i * 58;
                place(at(machine[i]), machineText[i], 926, y + (i == 0 ? 11 : 17), 62, right, 1001, y, 60, 50);
            }
            string[,] m = { { "Open/Close", "OPEN / CLOSE" }, { "Map Zoom In/Out", "MAP ZOOM IN/OUT" }, { "Mode Select", "MODE SELECT" }, { "Sub Monitor Mode", "SUB MONITOR" }, { "Zoom In", "ZOOM IN" }, { "Zoom Out", "ZOOM OUT" } };
            for (int i = 0; i < 6; i++) above(m[i, 0], m[i, 1], 737 + i % 2 * 94, 367 + i / 2 * 37, 84, 21, 13);
            return b;
        }

        static readonly string[] PadShort = { "A", "B", "X", "Y", "LB", "RB", "BACK", "START", "LS", "RS", "GUIDE", "D ▲", "D ▼", "D ◀", "D ▶", "LT", "RT" },
            PadAxisShort = { "LS  X", "LS  Y", "RS  X", "RS  Y", "LT", "RT" }, MouseShort = { "M LEFT", "M RIGHT", "M MID", "M BACK", "M FWD", "WHEEL ▲", "WHEEL ▼", "WHEEL ◀", "WHEEL ▶" }, MouseAxisShort = { "MOUSE ↔", "MOUSE ↕", "WHEEL ↕", "WHEEL ↔" },
            JoyAxisShort = { "X", "Y", "Z", "Rx", "Ry", "Slider", "Rz", "Dial" };
        string ShortSends(int row)
        {
            if (row < AxisRow)
            {
                if (Switches(row)) return row == controls.Shift ? "SECOND SET" : "MOUSE ON";
                if (row >= Controls.FirstGear && MovesOf(row).Way == DialWay.Moves) return "▲ ▼";
                var b = UsedButton(row);
                return b.Sends == Sends.Joystick ? b.Code.ToString() : b.Sends == Sends.Gamepad ? PadShort[b.Code] : b.Sends == Sends.Key ? Controls.KeyText(b.Code)
                    : b.Sends == Sends.Mouse ? MouseShort[b.Code] : b.Sends == Sends.Macro ? "MACRO " + (b.Code + 1) : "";
            }
            var a = UsedAxis(row - AxisRow);
            return a.Sends == Sends.Joystick ? JoyAxisShort[row - AxisRow] : a.Sends == Sends.Gamepad ? PadAxisShort[a.A] : a.Sends == Sends.Key ? Controls.DescribeAxis(row - AxisRow, a) : a.Sends == Sends.Mouse ? MouseAxisShort[a.A] : "";
        }

        // ---- Xbox controller ---------------------------------------------

        // What the drawing shows: the 17 gamepad buttons, then the two sticks' four
        // axes. The triggers count as buttons and as axes.
        const int FirstStick = 17, Slots = 21;
        readonly List<ToggleButton>[] slotButtons = Enumerable.Range(0, Slots).Select(i => new List<ToggleButton>()).ToArray();
        readonly TextBlock[] slotText = new TextBlock[Slots];
        readonly Path[] slotShape = new Path[Slots];      // the outline that lights up, where it is not round
        readonly UIElement[] stickCap = new UIElement[2];
        readonly RectangleGeometry[] triggerLevel = new RectangleGeometry[2];
        static readonly Point[] stickAt = { new Point(236, 328), new Point(626, 484) };
        readonly int[] tapLit = new int[Controls.Count];
        int slot = -1;                                    // picked in the drawing, with or without anything sending it

        static string SlotName(int s) { return s < FirstStick ? Controls.PadButtons[s] : Controls.PadAxes[s - FirstStick]; }
        static int SlotAxis(int s) { return s >= FirstStick ? s - FirstStick : s >= Controls.LeftTrigger ? s - Controls.LeftTrigger + 4 : -1; }
        List<int> SlotRows(int s)
        {
            int axis = SlotAxis(s);
            return Enumerable.Range(0, items.Length).Where(r => r < AxisRow
                ? s < FirstStick && UsedButton(r).Sends == Sends.Gamepad && UsedButton(r).Code == s
                : axis >= 0 && UsedAxis(r - AxisRow).Sends == Sends.Gamepad && UsedAxis(r - AxisRow).A == axis).ToList();
        }

        void AddSlot(Canvas c, int s, UIElement content, double x, double y, double w, double h, string style)
        {
            var b = new ToggleButton { Width = w, Height = h, Content = content, Style = (Style)Window.Resources[style], ToolTip = Say.T(SlotName(s)) };
            b.Click += (o, e) => { SelectRows(SlotRows(s)); slot = s; Refresh(); };
            slotButtons[s].Add(b);
            Put(c, b, x, y);
        }

        static Brush Shade(double x1, double y1, double x2, double y2, params object[] stops)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2) };
            for (int i = 0; i < stops.Length; i += 2) g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString((string)stops[i + 1]), Convert.ToDouble(stops[i])));
            g.Freeze();
            return g;
        }
        static Brush Ball(double x, double y, params object[] stops)
        {
            var g = new RadialGradientBrush { GradientOrigin = new Point(x, y), RadiusX = 0.55, RadiusY = 0.55 };
            for (int i = 0; i < stops.Length; i += 2) g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString((string)stops[i + 1]), Convert.ToDouble(stops[i])));
            g.Freeze();
            return g;
        }
        static Ellipse Disc(Canvas c, double x, double y, double r, Brush fill, Brush stroke = null, double width = 1)
        {
            return Put(c, new Ellipse { Width = 2 * r, Height = 2 * r, Fill = fill, Stroke = stroke, StrokeThickness = width, IsHitTestVisible = false }, x - r, y - r);
        }

        /// <summary>An Xbox 360 controller, drawn on a field 1000 wide.</summary>
        void BuildXbox()
        {
            var c = Get<Canvas>("Xbox");
            var a = new Canvas { RenderTransform = new MatrixTransform(0.7, 0, 0, 0.7, 190, 28) };
            c.Children.Add(a);
            // Triggers and bumpers, behind the shell
            for (int i = 0; i < 2; i++)
            {
                var side = new Canvas { IsHitTestVisible = false, RenderTransform = i == 0 ? Transform.Identity : new MatrixTransform(-1, 0, 0, 1, 1000, 0) };
                a.Children.Add(side);
                const string trigger = "M196,212 C190,140 204,92 252,88 C300,86 316,112 318,190 Z";
                Draw(side, trigger, Paint(0x6B7075), 1.5, Shade(0, 0, 0, 1, 0, "#C9CDD1", 0.45, "#A6ABB0", 1, "#7B8086"));
                triggerLevel[i] = new RectangleGeometry(new Rect(180, 206, 150, 0));
                Draw(side, trigger, null, 0, Green).Clip = triggerLevel[i];
                Draw(side, "M222,108 C232,98 268,96 286,108", Paint(0xE6E9EB), 3);
                slotShape[15 + i] = Draw(side, trigger, null, 5);
                const string bumper = "M150,236 C166,164 236,128 317,138 L330,196 C260,176 200,190 168,232 Z";
                Draw(side, bumper, Paint(0x9DA2A7), 1.5, Shade(0, 0, 0, 1, 0, "#FFFFFF", 0.6, "#E4E7E9", 1, "#C2C7CB"));
                slotShape[4 + i] = Draw(side, bumper, null, 5);
            }
            // Underside, then the shell
            Draw(a, "M118,806 C176,812 214,770 262,722 C318,668 372,646 440,644 L560,644 C628,646 682,668 738,722 C786,770 824,812 882,806 L860,700 L720,600 H280 L140,700 Z", null, 0, Shade(0, 0, 0, 1, 0, "#6F7478", 1, "#A4A9AD"));
            const string shell = "M500,233 C442,233 404,228 374,213 C346,199 330,188 306,180 C254,170 196,186 164,226 C130,276 100,360 78,450 C58,540 46,630 52,700 C58,768 86,804 122,805 C168,805 196,766 242,715 C290,664 344,622 432,621 L568,621 C656,622 710,664 758,715 C804,766 832,805 878,805 C914,804 942,768 948,700 C954,630 942,540 922,450 C900,360 870,276 836,226 C804,186 746,170 694,180 C670,188 654,199 626,213 C596,228 558,233 500,233 Z";
            Draw(a, shell, Paint(0xB4B9BD), 1.5, Shade(0, 0, 0, 1, 0, "#FFFFFF", 0.35, "#FAFBFB", 0.7, "#E9ECEE", 1, "#C6CBCF"));
            Draw(a, shell, null, 0, Shade(0, 0, 1, 0, 0, "#50808890", 0.09, "#00808890", 0.91, "#00808890", 1, "#50808890"));
            Draw(a, "M170,232 C202,196 254,182 304,190 C330,198 346,210 372,223 C404,238 442,243 500,243 C558,243 596,238 628,223 C654,210 670,198 696,190 C746,182 798,196 830,232", Paint(0xFFFFFF), 4);

            // Raised rings around the sticks and the D-pad
            var rise = Ball(0.42, 0.36, 0, "#FFFFFF", 0.68, "#FDFDFD", 0.86, "#E9ECEE", 1, "#00E9ECEE");
            foreach (var p in new[] { new Point(238, 336), new Point(364, 492), new Point(628, 492) }) Disc(a, p.X, p.Y, 104, rise);

            for (int i = 0; i < 2; i++)
            {
                var p = stickAt[i];
                Disc(a, p.X, p.Y, 66, Shade(0, 0, 0, 1, 0, "#4F5356", 1, "#A7ABAE"));
                var cap = new Canvas { IsHitTestVisible = false };
                Disc(cap, 0, 0, 60, Shade(0, 0, 0, 1, 0, "#A9ACAE", 0.5, "#8B8E91", 1, "#6E7174"), Paint(0x5E6265), 1.5);
                Disc(cap, 0, 0, 47, Shade(0, 0, 0, 1, 0, "#7B7E81", 1, "#989B9E"));
                foreach (var d in new[] { new Point(0, -37), new Point(0, 37), new Point(-37, 0), new Point(37, 0) }) Disc(cap, d.X, d.Y, 4.5, Shade(0, 0, 0, 1, 0, "#C0C3C5", 1, "#7A7D80"));
                stickCap[i] = Put(a, cap, p.X, p.Y);
                AddSlot(a, 8 + i, null, p.X - 66, p.Y - 66, 132, 132, "Spot");
            }

            const double dx = 366, dy = 487;
            Disc(a, dx, dy, 79, Shade(0, 0, 0, 1, 0, "#5C6063", 1, "#C5C9CC"));
            Disc(a, dx, dy, 74, Shade(0.1, 0, 0.9, 1, 0, "#A4A8AB", 0.5, "#D9DCDE", 1, "#A9ADB0"));
            Draw(a, "M341,421 Q366,412 391,421 V456 Q391,462 397,462 H432 Q441,487 432,512 H397 Q391,512 391,518 V553 Q366,562 341,553 V518 Q341,512 335,512 H300 Q291,487 300,462 H335 Q341,462 341,456 Z",
                Paint(0x9A9EA1), 1.5, Shade(0.2, 0, 0.8, 1, 0, "#FFFFFF", 0.5, "#E3E6E8", 1, "#B9BDC0"));
            Draw(a, "M366,428 l9,13 h-18 Z M366,546 l9,-13 h-18 Z M307,487 l13,-9 v18 Z M425,487 l-13,-9 v18 Z", null, 0, Paint(0x9DA2A6));
            AddSlot(a, 11, null, dx - 27, dy - 76, 54, 52, "SpotBox"); AddSlot(a, 12, null, dx - 27, dy + 24, 54, 52, "SpotBox");
            AddSlot(a, 13, null, dx - 76, dy - 27, 52, 54, "SpotBox"); AddSlot(a, 14, null, dx + 24, dy - 27, 52, 54, "SpotBox");

            string[] letters = { "A", "B", "X", "Y" }, light = { "#A6DC5C", "#F2796B", "#6FB0F2", "#FFD75E" }, full = { "#5FA823", "#CF1F22", "#1B62C4", "#F2A20C" }, dark = { "#3E7A12", "#8E0E12", "#0F3F88", "#B87404" };
            Point[] face = { new Point(762, 402), new Point(831, 333), new Point(692, 333), new Point(761, 264) };
            for (int i = 0; i < 4; i++)
            {
                var p = face[i];
                Disc(a, p.X, p.Y + 1, 37, Shade(0, 0, 0, 1, 0, "#8D9296", 1, "#FFFFFF"));
                Disc(a, p.X, p.Y, 33, Ball(0.4, 0.3, 0, light[i], 0.55, full[i], 1, dark[i]));
                Put(a, new TextBlock { Text = letters[i], Width = 66, FontSize = 42, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Segoe UI"), TextAlignment = TextAlignment.Center, IsHitTestVisible = false,
                    Foreground = Paint(0xFFFFFF), Opacity = 0.88, LineHeight = 42, LineStackingStrategy = LineStackingStrategy.BlockLineHeight }, p.X - 33, p.Y - 23);
                Put(a, new Ellipse { Width = 44, Height = 22, IsHitTestVisible = false, Fill = Shade(0, 0, 0, 1, 0, "#B0FFFFFF", 1, "#00FFFFFF") }, p.X - 22, p.Y - 30);
                AddSlot(a, i, null, p.X - 37, p.Y - 37, 74, 74, "Spot");
            }

            for (int i = 0; i < 2; i++)
            {
                double x = i == 0 ? 405 : 595;
                Disc(a, x, 339, 23, Shade(0, 0, 0, 1, 0, "#9EA3A7", 1, "#FFFFFF"));
                Disc(a, x, 338, 20, Shade(0, 0, 0, 1, 0, "#FFFFFF", 1, "#D3D7DA"));
                Draw(a, i == 0 ? "M411,329 L396,338 L411,347 Z" : "M589,329 L604,338 L589,347 Z", Paint(0x85898D), 2);
                Write(a, i == 0 ? "BACK" : "START", x - 40, 292, 80, 17, Paint(0x7B8085));
                AddSlot(a, 6 + i, null, x - 27, 311, 54, 54, "Spot");
            }
            // The guide button, with its ring of four lights
            Disc(a, 500, 338, 60, Shade(0, 0, 0, 1, 0, "#A9AEB2", 1, "#FFFFFF"));
            Disc(a, 500, 338, 55, Paint(0x3D4144));
            Draw(a, "M505,288.3 A50,50 0 0 1 549.7,333 M549.7,343 A50,50 0 0 1 505,387.7 M495,387.7 A50,50 0 0 1 450.3,343 M450.3,333 A50,50 0 0 1 495,288.3", Paint(0xA5D62A), 8);
            Disc(a, 500, 338, 43, Ball(0.4, 0.28, 0, "#FFFFFF", 0.5, "#DADDDF", 0.85, "#A3A8AC", 1, "#84898D"));
            Put(a, new Ellipse { Width = 54, Height = 28, IsHitTestVisible = false, Fill = Shade(0, 0, 0, 1, 0, "#E0FFFFFF", 1, "#00FFFFFF") }, 473, 300);
            AddSlot(a, 10, null, 440, 278, 120, 120, "Spot");

            AddSlot(a, 15, null, 188, 78, 138, 74, "Unseen"); AddSlot(a, 16, null, 674, 78, 138, 74, "Unseen");
            AddSlot(a, 4, null, 150, 154, 182, 50, "Unseen"); AddSlot(a, 5, null, 668, 154, 182, 50, "Unseen");
            Write(a, "LT", 219, 101, 70, 24, Paint(0x3E4347), TextAlignment.Center, true); Write(a, "RT", 711, 101, 70, 24, Paint(0x3E4347), TextAlignment.Center, true);
            Write(a, "LB", 222, 147, 60, 20, Paint(0x5B6065), TextAlignment.Center, true); Write(a, "RB", 718, 147, 60, 20, Paint(0x5B6065), TextAlignment.Center, true);

            Brush[] named = { Paint(0x8FD257), Paint(0xF2796B), Paint(0x6FB0F2), Paint(0xF5C244) };
            Action<int, double, double> callout = (s, x, y) =>
            {
                slotText[s] = new TextBlock { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 8, 0) };
                text.Children.Add(new TextBlock { Text = SlotName(s), Foreground = s < 4 ? named[s] : Paint(0xE2E6E9), FontWeight = FontWeights.SemiBold, FontSize = 14 });
                text.Children.Add(slotText[s]);
                AddSlot(c, s, text, x, y, 206, 56, "Part");
            };
            int[] leftSide = { 15, 4, 17, 18, 8, 11, 12, 13, 14, 6 }, rightSide = { 16, 5, 3, 2, 1, 0, 19, 20, 9, 7 };
            for (int i = 0; i < 10; i++) { callout(leftSide[i], 4, 8 + i * 69); callout(rightSide[i], 870, 8 + i * 69); }
            callout(10, 437, 500);
        }

        // ---- Both ----------------------------------------------------------

        void BuildPictures()
        {
            BuildMega();
            BuildXbox();
            Action view = () =>
            {
                bool mega = Get<RadioButton>("MegaView").IsChecked == true, xbox = Get<RadioButton>("XboxView").IsChecked == true;
                Show(Get<Border>("MegaBox"), mega); Show(Get<Border>("XboxBox"), xbox); Show(Get<ListBox>("ControlList"), !mega && !xbox);
                Get<TextBlock>("ViewNote").Text = Say.T(xbox ? "Click a part to see or choose which Mega Jockey control sends it."
                    : mega ? "Each box shows what the control sends; a plain number is a joystick button. A red cross sends nothing, green is on right now. Ctrl+click to pick several." : "Click a heading to select its group. Ctrl+click to pick several.");
            };
            foreach (var n in new[] { "MegaView", "XboxView", "ListView" }) Get<RadioButton>(n).Checked += (o, e) => { view(); slot = -1; Refresh(); };
            view();
            var add = Get<ComboBox>("AddControl");
            add.SelectionChanged += (o, e) =>
            {
                if (filling || slot < 0 || add.SelectedIndex < 0) return;
                int row = (int)((ComboBoxItem)add.SelectedItem).Tag, s = slot;
                if (row < AxisRow) Btn[row] = new ControlAction(Sends.Gamepad, s, row >= Controls.FirstSwitch ? When.TapOn : When.WhileOn);
                else Axs[row - AxisRow] = new AxisAction(Sends.Gamepad, SlotAxis(s));
                SelectRows(SlotRows(s));
                slot = s;
                Refresh();
            };
        }

        /// <summary>The picture of whatever the controls make of the controller.</summary>
        void ShowFittingPicture()
        {
            Get<RadioButton>(controls.HideJoystick && controls.Any(Sends.Gamepad) ? "XboxView" : "MegaView").IsChecked = true;
        }

        /// <summary>Called from Refresh, with filling set.</summary>
        void RefreshPictures()
        {
            for (int r = 0; r < parts.Length; r++)
            {
                var p = parts[r];
                bool none = SendsNothing(r), same = second && (r < AxisRow ? Btn[r].Sends : Axs[r - AxisRow].Sends) == Sends.Same;
                p.Button.IsChecked = items[r].IsSelected;
                // The dial shows its own positions; there is no room for more.
                p.Sends.Text = r >= Controls.FirstTuner && r < AxisRow ? (r - Controls.FirstTuner).ToString() : none ? "" : ShortSends(r);
                p.Label.Opacity = none ? 0.6 : 1;
                p.Sends.Opacity = same ? 0.45 : 1; // as in the first set
                if (r >= Controls.FirstTuner && r < AxisRow) p.Sends.Foreground = none ? Off : Ink;
                p.Cross.Visibility = none ? Visibility.Visible : Visibility.Hidden;
                p.Button.ToolTip = Say.T(RowName(r)) + ": " + (none && !Switches(r) ? Say.T("sends nothing") : sendsText[r].Text);
                AutomationProperties.SetName(p.Button, Say.T((string)p.Button.ToolTip));
            }
            for (int s = 0; s < Slots; s++)
            {
                var from = SlotRows(s);
                foreach (var b in slotButtons[s])
                {
                    b.IsChecked = slot == s || from.Any(r => items[r].IsSelected);
                    AutomationProperties.SetName(b, Say.T(SlotName(s) + (from.Count == 0 ? ": not used" : ": " + string.Join(", ", from.Select(RowName)))));
                }
                if (slotShape[s] != null) slotShape[s].Stroke = slot == s || from.Any(q => items[q].IsSelected) ? Picking : null;
                slotText[s].Text = Say.T(from.Count == 0 ? "not used" : string.Join(", ", from.Select(RowName)));
                slotText[s].Foreground = from.Count == 0 ? Edge : SendsColor;
                slotText[s].Opacity = 1;
            }
            Show(Get<StackPanel>("AddBox"), slot >= 0);
            if (slot < 0) return;
            var add = Get<ComboBox>("AddControl");
            var have = SlotRows(slot);
            Get<TextBlock>("AddLabel").Text = Say.T(have.Count == 0 ? "Send it with" : "Send it with one more control");
            add.Items.Clear();
            for (int r = items.Length - 1; r >= 0; r--)
                if (!have.Contains(r) && (r < AxisRow ? slot < FirstStick : SlotAxis(slot) >= 0)) add.Items.Insert(r < AxisRow ? 0 : add.Items.Count, new ComboBoxItem { Content = Say.T(RowName(r)), Tag = r });
        }

        static void Light(ToggleButton b, bool on) { if ((b.Tag != null) != on) b.Tag = on ? "on" : null; }

        void MovePictures(Status s, ulong pressed)
        {
            if (!OnControls) return;
            for (int r = 0; r < parts.Length; r++) Light(parts[r].Button, items[r].Tag != null);
            Action<UIElement, double, double> move = (e, x, y) => { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); };
            Func<int, double> at = i => s.Axes[i] / 65535.0;
            megaBlocks.Move(s);

            // What the Xbox controller does with these controls.
            var axis = new[] { 0.5, 0.5, 0.5, 0.5, 0, 0 };
            for (int i = 0; i < Controls.AxisCount; i++)
            {
                var a = UsedAxis(i, s.SecondSet);
                if (a.Sends == Sends.Gamepad) axis[a.A] = a.Reversed ? 1 - at(i) : at(i);
            }
            var on = new bool[Slots];
            for (int r = 0; r < Controls.Count; r++)
            {
                var b = UsedButton(r, s.SecondSet);
                if ((pressed >> r & 1) != 0) tapLit[r] = 6; else if (tapLit[r] > 0) tapLit[r]--;
                if (b.Sends == Sends.Gamepad && (b.When == When.WhileOn ? (s.Controls >> r & 1) != 0 : tapLit[r] > 0)) on[b.Code] = true;
            }
            for (int i = 0; i < 2; i++)
            {
                double pull = Math.Max(axis[4 + i], on[Controls.LeftTrigger + i] ? 1 : 0);
                triggerLevel[i].Rect = new Rect(180, 206 - 120 * pull, 150, 120 * pull);
                on[Controls.LeftTrigger + i] |= axis[4 + i] > 0.05;
                move(stickCap[i], stickAt[i].X + 44 * (axis[2 * i] - 0.5), stickAt[i].Y + 44 * (axis[2 * i + 1] - 0.5));
            }
            for (int i = 0; i < 4; i++) on[FirstStick + i] = Math.Abs(axis[i] - 0.5) > 0.06;
            for (int i = 0; i < Slots; i++) 
            {
                foreach (var b in slotButtons[i]) Light(b, on[i]);
                if (slotShape[i] != null && i < Controls.LeftTrigger) slotShape[i].Fill = on[i] ? GreenGlass : null; // the triggers fill up instead
            }
        }

        // ---- The mode switch combo -------------------------------------------

        bool choosing;
        ulong chosen;

        static int Bits(ulong v) { int n = 0; for (; v != 0; v &= v - 1) n++; return n; }

        void BuildCombo()
        {
            Edit<CheckBox>("Combo", c => c.Click += (o, e) => { choosing = false; live.Combo = c.IsChecked == true; Changed(); });
            Get<Button>("ComboChoose").Click += (o, e) =>
            {
                choosing = !choosing;
                chosen = 0;
                Changed(); // without the old combo while choosing, or trying buttons might switch
                if (!choosing) return;
                var quiet = live.Clone(); quiet.Combo = false;
                Send(quiet.EncodeSettings(0));
            };
            Get<Button>("ComboDefault").Click += (o, e) => { choosing = false; live.ComboButtons = Lights.DefaultCombo; Changed(); };
            refresh.Add(() =>
            {
                Get<CheckBox>("Combo").IsChecked = live.Combo;
                Get<TextBlock>("ComboText").Text = Say.T(string.Join(" + ", Enumerable.Range(0, Controls.FirstSwitch).Where(i => (live.ComboButtons >> i & 1) != 0).Select(i => Controls.Names[i])));
                Get<TextBlock>("ComboText").Opacity = live.Combo ? 1 : 0.5;
                Get<TextBlock>("ComboNote").Text = Say.T(choosing ? "Hold the buttons you want together on the controller, then let go. At least two." : "Hold for 1.5 seconds. Their lights blink while you do.");
                Get<Button>("ComboChoose").Content = Say.T(choosing ? "Cancel" : "Choose…");
                Get<Button>("ComboChoose").IsEnabled = live.Combo && state == LinkState.Ready;
                Get<Button>("ComboDefault").IsEnabled = live.Combo && live.ComboButtons != Lights.DefaultCombo;
            });
        }

        void WatchCombo(Status s)
        {
            if (!choosing) return;
            if (state != LinkState.Ready) { choosing = false; Refresh(); return; }
            ulong held = s.Controls & Lights.ComboAllowed;
            if (Bits(held) > Bits(chosen)) chosen = held;
            if (held != 0 || chosen == 0) return;
            if (Bits(chosen) < 2) { chosen = 0; return; } // still waiting for two
            choosing = false;
            live.ComboButtons = chosen;
            Changed();
        }
    }
}
