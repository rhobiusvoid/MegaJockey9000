// Tests on the real controller, with the installed driver. Run them with tests\live.ps1,
// which also checks that the owner's settings are the same afterwards.
//
//   aim    the lights that show the aiming lever, and their dead zone (about 45 s)
//   pad    the Xbox controller: coming and going, raw mode, a service that crashes (about 35 s)
//   share  how often the service has the controller open in raw mode (about 45 s)
//
// Nobody has to touch the controller. Where a lever should lean, the calibration is moved
// instead, so that where the lever happens to stand counts as leaning.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MegaJockey
{
    static class LiveTests
    {
        const string Tool = @"C:\Program Files\MegaJockey9000\mjctl.exe";
        const string Service = "MegaJockeySwitch";
        const int One = 0x4000; // how far a lever goes to one side, in these tests

        [DllImport("xinput1_4.dll")] static extern int XInputGetState(int index, byte[] state);
        [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid g, string id, char[] list, int length, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
        [DllImport("winusb.dll")] static extern bool WinUsb_Initialize(SafeFileHandle file, out IntPtr usb);
        [DllImport("winusb.dll")] static extern bool WinUsb_Free(IntPtr usb);

        static Link link;
        static volatile Status last = new Status();
        static Lights lights;
        static Controls controls;
        static Calibration calibration;
        static volatile int loads;
        static int failed;

        static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) failed++; }
        static bool Until(Func<bool> done, int ms)
        {
            for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < ms; Thread.Sleep(5)) if (done()) return true;
            return done();
        }
        static int Lamp(string button) { return last.Lamps[Lights.Button(button) + 4]; }

        static int Main(string[] args)
        {
            string which = args.Length > 0 ? args[0] : "";
            if (which == "share") { Share(); Console.WriteLine(failed + " failed"); return failed; }
            if (which != "aim" && which != "pad") { Console.WriteLine("aim, pad or share?"); return 2; }
            using (link = new Link())
            {
                link.Loaded += (l, c, t) => { lights = l; controls = c; calibration = t; loads++; };
                link.StatusChanged += s => last = s;
                link.Failed += s => Check(false, s);
                link.Start();
                if (!Until(() => loads > 0 && last.State == LinkState.Ready, 8000)) { Check(false, "no controller, or it is in raw mode"); return 1; }
                var myLights = lights.Clone(); var myControls = controls.Clone(); var mine = calibration.Clone();
                try { if (which == "aim") Aim(myLights, mine); else Pad(mine); }
                finally
                {
                    link.Send(mine.Encode(0));
                    if (which == "pad") { Use(myControls); Check(controls.Same(myControls), "the controls are back"); }
                    link.Send(myLights.EncodeSettings(0));
                    link.Send(myLights.EncodeProfile(Lights.Skip));
                    Thread.Sleep(400);
                }
            }
            Console.WriteLine(failed + " failed");
            return failed;
        }

        // ---- aim -----------------------------------------------------------------

        /// <summary>Makes the aiming lever count as leaning this far, in percent. If somebody moves it meanwhile, again.</summary>
        static void Lean(Calibration mine, double right, double down, double gameDeadZone)
        {
            for (int n = 0; n < 5; n++)
            {
                int x = last.Raw[0], y = last.Raw[1];
                Func<int, double, AxisCal> put = (raw, percent) =>
                {
                    int center = (int)(raw - percent / 100 * One);
                    return new AxisCal { Min = Math.Max(0, center - One), Center = center, Max = Math.Min(65535, center + One), Dead = (int)(gameDeadZone * 327.68) };
                };
                var c = mine.Clone(); c.Axes[0] = put(x, right); c.Axes[1] = put(y, down);
                link.Send(c.Encode(0));
                Thread.Sleep(700);
                if (Math.Abs(last.Raw[0] - x) < 0x140 && Math.Abs(last.Raw[1] - y) < 0x140) return;
            }
        }

        static void Aim(Lights saved, Calibration mine)
        {
            var t = saved.Clone();
            t.Startup = false; t.Mode = Mode.Effects; t.IdleMinutes = 0; t.Pressed = 15; t.IdleLevel = 0;
            t.ShowAim(true); t.AimDead = 0; t.AimStart = 2; t.AimBend = 50; t.AimRest = 3;
            foreach (var b in t.Buttons) b.Brightness = 15;
            link.Send(t.EncodeSettings(0)); link.Send(t.EncodeProfile(Lights.Skip)); Thread.Sleep(200);

            int was = 0; bool grows = true, asDrawn = true; var levels = new List<string>();
            foreach (double percent in new[] { 6.0, 30, 60, 90, 105 })
            {
                Lean(mine, percent, 0, 3);
                int v = Lamp("Manipulator");
                levels.Add(Math.Min(100, percent) + "%: " + v);
                grows &= v >= was; was = v;
                asDrawn &= Math.Abs(v - t.AimLevel(Math.Min(1, percent / 100))) <= 1.6;
            }
            Check(grows && was == 15, "brighter the further it leans: " + string.Join("  ", levels));
            Check(asDrawn, "as the panel draws it");
            Check(Lights.AimButtons.Count(n => Lamp(n) > 0) == 1, "one light only");

            Lean(mine, 50, 0, 3);
            int low = Lamp("Manipulator"), high = low;
            Until(() => { low = Math.Min(low, Lamp("Manipulator")); high = Math.Max(high, Lamp("Manipulator")); return false; }, 3000);
            Check(low == high, "held still it stays at " + low + (low == high ? "" : " to " + high));

            Lean(mine, 0, 0, 3);
            var clock = Stopwatch.StartNew();
            Check(Until(() => Lamp("Override") == 15, 600), "Override comes on at rest");
            Check(Until(() => Lamp("Override") == 0, 6000) && clock.ElapsedMilliseconds > 1900, "and is out " + (clock.ElapsedMilliseconds + 700) / 1000.0 + " s after coming to rest");

            t.AimRest = 0;
            Func<int, double, double, double, int> lit = (own, game, percent, way) =>
            {
                t.AimDead = own; link.Send(t.EncodeSettings(0));
                percent *= 32768.0 / One; // dead zones count in the whole scale, not in what this lever covers
                Lean(mine, way == 0 ? percent : 0, way == 0 ? 0 : percent, game);
                return Lamp(way == 0 ? "Manipulator" : "Night Scope");
            };
            foreach (int way in new[] { 0, 1 })
            {
                int below = lit(15, 0, 10, way), above = lit(15, 0, 22, way);
                Check(below == 0 && above >= 2, (way == 0 ? "left/right" : "up/down") + ", dead zone 15%: " + below + " at 10%, " + above + " at 22%");
            }
            Check(lit(5, 30, 14, 0) >= 2 && Math.Abs(last.Axes[0] - 0x8000) < 8, "30% for games, 5% for the lights: at 14% games feel nothing, the light is on");
            Check(lit(30, 0, 20, 0) == 0 && last.Axes[0] > 0x9000, "and the other way round");
        }

        // ---- pad -----------------------------------------------------------------

        static int Pads() { return Enumerable.Range(0, 4).Count(i => XInputGetState(i, new byte[16]) == 0); }
        static int Stick()
        {
            for (int i = 0; i < 4; i++) { var b = new byte[16]; if (XInputGetState(i, b) == 0) return BitConverter.ToInt16(b, 12); }
            return 99999;
        }
        static void Use(Controls c) { foreach (var r in c.EncodeAll()) link.Send(r); Until(() => controls.Same(c) && last.State == LinkState.Ready && !last.NeedsRestart, 6000); Thread.Sleep(300); controls = c.Clone(); }
        static void Run(string arguments)
        {
            using (var p = Process.Start(new ProcessStartInfo(Tool, arguments) { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit();
        }
        static int Parameter(string name) { return (int)Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + Service + @"\Parameters", name, -1); }
        static void Switch(bool on)
        {
            using (var s = new ServiceController(Service))
            {
                if (on) s.Start(); else s.Stop();
                s.WaitForStatus(on ? ServiceControllerStatus.Running : ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
            }
        }

        static void Pad(Calibration mine)
        {
            Func<bool, bool> ready = separate => last.State == LinkState.Ready && last.SeparatePad == separate && Pads() == 1;
            var xbox = Controls.Preset("Xbox controller");
            Use(xbox);
            // The first time after an installation Windows takes about 8 s, and it goes and comes back once.
            Check(Until(() => ready(true), 15000), "one Xbox controller, a device of its own");
            for (int i = 0; i < 2; i++)
            {
                Use(new Controls()); bool gone = Until(() => Pads() == 0, 4000);
                Use(xbox); Check(gone && Until(() => ready(true), 8000), "plain joystick and back");
            }
            foreach (int center in new[] { 20000, 45000 })
            {
                var c = mine.Clone(); c.Axes[0].Center = center; link.Send(c.Encode(0)); Thread.Sleep(300);
                int want = last.Axes[0] - 32768, got = Stick();
                Check(Math.Abs(want - got) < 400, "the right stick follows the aiming lever: " + got + " of " + want);
            }
            link.Send(mine.Encode(0));
            int seen = loads;
            Run("restart");
            Check(Until(() => loads > seen && ready(true), 8000), "replugged");
            Run("raw"); Check(Until(() => last.State == LinkState.RawMode && Pads() == 0, 12000), "raw mode: no Xbox controller");
            Run("native"); Check(Until(() => ready(true), 15000), "and back with one");
            Thread.Sleep(2500); Check(ready(true), "which stays");

            Switch(false); Check(Until(() => Pads() == 0, 5000) && Parameter("PadStarting") == 0, "service stopped: gone, and no crash suspected");
            Switch(true); Check(Until(() => ready(true), 10000), "started: back");
            foreach (var p in Process.GetProcessesByName("mjctl")) p.Kill();
            Check(Until(() => Pads() == 0, 6000) && Parameter("PadStarting") == 1, "service killed: gone, and it looks like a crash"); Thread.Sleep(1000);
            Switch(true); Check(Until(() => ready(false), 20000) && Parameter("SeparatePad") == 0, "so the next start uses the built-in one");
            Thread.Sleep(2500); Check(ready(false), "which stays");
            Run("pad separate"); Check(Until(() => ready(true), 20000), "and the separate one again");
        }

        // ---- share ---------------------------------------------------------------

        static bool Open(string path)
        {
            using (var h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero))
            {
                IntPtr usb;
                if (h.IsInvalid || !WinUsb_Initialize(h, out usb)) return false;
                WinUsb_Free(usb);
                return true;
            }
        }

        /// <summary>Opens the controller hundreds of times a second. It is refused while the service has
        /// it. Under a name with "sbc" in it, the service takes this for a program like Steelbound.</summary>
        static void Share()
        {
            bool known = Process.GetCurrentProcess().ProcessName.IndexOf("sbc", StringComparison.OrdinalIgnoreCase) >= 0;
            var raw = new Guid("5C2B3F1A-E9B8-4BD6-9D19-8A283B85726E");
            var list = new char[1024];
            CM_Get_Device_Interface_ListW(ref raw, null, list, list.Length, 0);
            string path = new string(list).Split('\0')[0];
            if (path == "") { Check(false, "the controller is not in raw mode"); return; }
            timeBeginPeriod(1); // or every pause would last 15 ms, and miss most of it
            int early = 0, late = 0; double longest = 0; Stopwatch busy = null;
            var born = Process.GetCurrentProcess().StartTime;
            for (double age; (age = (DateTime.Now - born).TotalSeconds) < 20; Thread.Sleep(1))
            {
                bool open = Open(path);
                if (!open && busy == null) { busy = Stopwatch.StartNew(); if (age < 9.5) early++; else late++; }
                if (open && busy != null) { longest = Math.Max(longest, busy.Elapsed.TotalMilliseconds); busy = null; }
            }
            string seen = early + " times in the first 9.5 s, " + late + " in the next 10.5, at most " + longest.ToString("0") + " ms";
            if (known) Check(early == 0 && late >= 6 && late <= 12, "beside a program like Steelbound: " + seen);
            else Check(early >= 14 && late >= 14, "with none of those running: " + seen);
        }
    }
}
