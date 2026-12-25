using System;
using System.Linq;

namespace MegaJockey
{
    /// <summary>One axis, in raw units. A centre equal to the low end marks a pedal.</summary>
    struct AxisCal { public int Min, Center, Max, Dead; }

    /// <summary>The travel of every axis: report 4 in docs/HID.md. Measures the way
    /// sbc_track_*() in the driver's core does.</summary>
    class Calibration
    {
        public readonly AxisCal[] Axes = Enumerable.Range(0, Controls.AxisCount).Select(Default).ToArray();

        static bool Pedal(int axis) { return axis >= Controls.FirstPedal; }
        static bool Aim(int axis) { return axis < 2; }

        public static AxisCal Default(int axis)
        {
            return new AxisCal { Min = 0, Center = Pedal(axis) ? 0 : 0x8000, Max = 0xFFC0, Dead = Pedal(axis) ? 0x200 : Aim(axis) ? 0x600 : 0xC00 };
        }

        public static bool Valid(AxisCal c)
        {
            if (c.Min < 0 || c.Max > 0xFFFF || c.Dead < 0 || c.Min >= c.Max) return false;
            if (c.Center == c.Min) return c.Min + c.Dead < c.Max;
            return c.Center > c.Min && c.Center < c.Max && c.Dead < c.Center - c.Min && c.Dead < c.Max - c.Center;
        }

        public static Calibration Decode(byte[] b)
        {
            var r = new Calibration();
            for (int i = 0; i < r.Axes.Length; i++)
            {
                Func<int, int> at = n => b[2 + 8 * i + 2 * n] | b[3 + 8 * i + 2 * n] << 8;
                r.Axes[i] = new AxisCal { Min = at(0), Center = at(1), Max = at(2), Dead = at(3) };
            }
            return r;
        }

        public byte[] Encode(byte flags)
        {
            var b = new byte[66];
            b[0] = 4; b[1] = flags;
            for (int i = 0; i < Axes.Length; i++)
            {
                var v = new[] { Axes[i].Min, Axes[i].Center, Axes[i].Max, Axes[i].Dead };
                for (int n = 0; n < 4; n++) { b[2 + 8 * i + 2 * n] = (byte)v[n]; b[3 + 8 * i + 2 * n] = (byte)(v[n] >> 8); }
            }
            return b;
        }

        public Calibration Clone() { return Decode(Encode(0)); }
        public bool Same(Calibration c) { return Encode(0).SequenceEqual(c.Encode(0)); }

        /// <summary>As sbc_cal_apply() in the driver does it: 0..65535.</summary>
        public int Apply(int axis, int v)
        {
            var c = Axes[axis];
            if (v >= c.Max) return 0xFFFF;
            if (c.Center == c.Min) return v <= c.Min + c.Dead ? 0 : (int)((v - c.Min - c.Dead) * 65535L / (c.Max - c.Min - c.Dead));
            if (v <= c.Min) return 0;
            if (v < c.Center - c.Dead) return (int)((v - c.Min) * 32768L / (c.Center - c.Dead - c.Min));
            if (v <= c.Center + c.Dead) return 0x8000;
            return (int)(0x8000 + (v - c.Center - c.Dead) * 32767L / (c.Max - c.Center - c.Dead));
        }

        /// <summary>How far the aiming lever leans, 0..1, with a dead zone of its own; as sbc_aim() in the driver does it.</summary>
        public double Lean(int[] raw, int dead)
        {
            var c = Clone();
            double far = 0;
            for (int i = 0; i < 2; i++)
            {
                var a = c.Axes[i];
                c.Axes[i].Dead = Math.Min(dead * 32768 / 100, Math.Min(a.Center - a.Min, a.Max - a.Center) * 3 / 4);
                far = Math.Max(far, Math.Abs(c.Apply(i, raw[i]) - 0x8000) / 32767.0);
            }
            return far < 0.03 ? 0 : Math.Min(1, far * 33 / 32);
        }

        /// <summary>Dead zones are shown as a share of the way from rest to the end.</summary>
        static double Span(int axis) { return Pedal(axis) ? 65536 : 32768; }
        public int DeadPercent(int axis) { return (int)Math.Round(Axes[axis].Dead * 100 / Span(axis)); }
        public void SetDeadPercent(int axis, int percent)
        {
            var c = Axes[axis];
            c.Dead = (int)(percent * Span(axis) / 100);
            if (Valid(c)) Axes[axis] = c;
        }

        /// <summary>Watches the controls move, with no need to be told what the person
        /// is doing. An axis is done once it has been to its ends and, if it has a
        /// spring, has come to rest after each of them.</summary>
        public class Tracker
        {
            const int Edge = 0x6000, Rest = 0x1800, Jitter = 0x180, Still = 50; // reports of 4 ms

            class Axis { public int Lo = 0xFFFF, Hi, RestLo = 0xFFFF, RestHi, StillAt, From, Settled; public long StillFor; }
            readonly Axis[] axes = Enumerable.Range(0, Controls.AxisCount).Select(i => new Axis()).ToArray();

            public void Feed(int[] raw, uint reports)
            {
                for (int i = 0; i < axes.Length; i++)
                {
                    var t = axes[i];
                    int v = raw[i], off = v - (Pedal(i) ? 0 : 0x8000);
                    t.Lo = Math.Min(t.Lo, v); t.Hi = Math.Max(t.Hi, v);
                    if (off >= Edge) t.From = 1; else if (off <= -Edge) t.From = -1;
                    if (Math.Abs(v - t.StillAt) > Jitter) { t.StillAt = v; t.StillFor = 0; } else t.StillFor += reports;
                    // Count each return from an end once, when it has come to a stop.
                    if (t.From == 0 || t.StillFor < Still || Math.Abs(off) >= Rest) continue;
                    t.RestLo = Math.Min(t.RestLo, v); t.RestHi = Math.Max(t.RestHi, v);
                    t.Settled |= t.From < 0 ? 1 : 2;
                    t.From = 0;
                }
            }

            public bool Done(int axis)
            {
                var t = axes[axis];
                return Aim(axis) ? t.Lo <= 0x8000 - Edge && t.Hi >= 0x8000 + Edge : t.Settled == (Pedal(axis) ? 2 : 3);
            }

            /// <summary>False, leaving c alone, if there is too little to go on.</summary>
            public bool Result(int axis, ref AxisCal c)
            {
                var t = axes[axis];
                if (t.Hi - t.Lo < 0x4000) return false;
                int margin = (t.Hi - t.Lo) / 64; // so that full travel is reachable
                var r = new AxisCal { Min = t.Lo + margin, Max = t.Hi - margin };
                if (Aim(axis)) { r.Center = (r.Min + r.Max) / 2; r.Dead = c.Dead; } // nothing to measure one from, so it keeps what it has
                else
                {
                    if (t.Settled == 0) return false;
                    int slop = Pedal(axis) ? t.RestHi - t.RestLo + 0x100 : (t.RestHi - t.RestLo) / 2 + 0x100;
                    if (Pedal(axis)) r.Min = r.Center = t.RestLo; else r.Center = (t.RestLo + t.RestHi) / 2;
                    r.Dead = Math.Max(slop, Default(axis).Dead);
                }
                if (!Valid(r)) return false;
                c = r;
                return true;
            }
        }
    }
}
