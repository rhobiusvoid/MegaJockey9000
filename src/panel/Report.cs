using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using Microsoft.Win32;

namespace MegaJockey
{
    /// <summary>A description of the setup for people who report a problem. Says
    /// nothing about who they are.</summary>
    static class Report
    {
        static object Read(string key, string value) { try { return Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + key, value, null); } catch (Exception) { return null; } }

        static string Windows()
        {
            const string at = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            int build;
            int.TryParse(Read(at, "CurrentBuild") as string, out build);
            object secure = Read(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
            // Windows 11 still calls itself 10 in the registry.
            return "Windows " + (build >= 22000 ? "11" : "10") + " " + Read(at, "DisplayVersion") + ", build " + build + "." + Read(at, "UBR") + ", Secure Boot " + (secure == null ? "not available" : (int)secure == 1 ? "on" : "off");
        }

        static string Service(string name)
        {
            try { using (var s = new ServiceController(name)) return s.Status.ToString().ToLowerInvariant(); }
            catch (InvalidOperationException) { return "not installed"; }
        }

        /// <summary>What Windows logged about the controller in the last week.</summary>
        static IEnumerable<string> Events()
        {
            var found = new List<string>();
            var seen = new Dictionary<string, int>();
            var latest = new Dictionary<string, DateTime?>();
            try
            {
                const string query = "*[System[(Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= 604800000]]]";
                using (var log = new EventLogReader(new EventLogQuery("System", PathType.LogName, query) { ReverseDirection = true }))
                    for (int n = 0; n < 3000; n++)
                        using (var e = log.ReadEvent())
                        {
                            if (e == null) break;
                            string text = string.Join(" ", e.Properties.Select(p => Convert.ToString(p.Value)));
                            if (text.IndexOf("VID_0A7B", StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf("mj9000", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            // Only the numbers: a message may hold paths or names.
                            string kind = e.ProviderName + " " + e.Id;
                            if (!seen.ContainsKey(kind)) { seen[kind] = 0; latest[kind] = e.TimeCreated; }
                            seen[kind]++;
                        }
            }
            catch (EventLogException) { found.Add("could not be read"); }
            catch (UnauthorizedAccessException) { found.Add("could not be read"); }
            foreach (var kind in seen.Keys) found.Add(string.Format("{0}, {1} times, last {2:yyyy-MM-dd HH:mm}", kind, seen[kind], latest[kind]));
            return found.Count > 0 ? found : new List<string> { "none" };
        }

        public static string Write(Status s, Lights lights, Controls controls, Calibration cal, string tested)
        {
            var t = new StringBuilder();
            Action<string, object> line = (name, value) => t.AppendFormat("{0,-16}{1}\r\n", name + ":", value);
            t.Append("Mega Jockey 9000 problem report\r\n\r\n");
            line("Program", "Mega Jockey Panel, built for driver 0.5");
            line("Controller", s.State == LinkState.Ready ? "connected, driver " + s.Version : s.State == LinkState.RawMode ? "in Steelbound / xemu mode" : s.State == LinkState.OldDriver ? "connected, driver too old" : "not found");
            line("Windows", Windows());
            line("Switch service", Service("MegaJockeySwitch"));
            line("HidHide", Service("HidHide"));
            line("ViGEmBus", Service("ViGEmBus"));
            line("Windows sees", controls.Devices() + (s.NeedsRestart ? " after a restart of the controller" : ""));
            if (controls.Any(Sends.Gamepad)) line("Xbox controller", s.SeparatePad ? "a device of its own" : "built into the controller's driver");
            line("Preset", Controls.PresetNames.FirstOrDefault(n => Controls.Preset(n).Same(controls)) ?? "own controls");
            line("Lights", lights.Mode + (s.AppHasLights ? ", held by another program" : ""));
            line("Tested", tested);
            t.Append("\r\n" + string.Format("{0,-24}{1,6}{2,7}{3,7}{4,7}{5,9}", "Travel", "low", "rest", "high", "dead", "now") + "\r\n");
            for (int i = 0; i < Controls.AxisCount; i++)
                t.AppendFormat("{0,-24}{1,6}{2,7}{3,7}{4,7}{5,9}\r\n", Controls.AxisNames[i], cal.Axes[i].Min, cal.Axes[i].Center, cal.Axes[i].Max, cal.Axes[i].Dead, s.State == LinkState.Ready ? s.Raw[i].ToString() : "-");
            t.Append("\r\nOn right now: ").Append(string.Join(", ", Enumerable.Range(0, Controls.Count).Where(i => (s.Controls >> i & 1) != 0).Select(i => Controls.Names[i]).DefaultIfEmpty("nothing"))).Append("\r\n");
            t.Append("\r\nWindows errors and warnings about it, last 7 days:\r\n");
            foreach (var e in Events()) t.Append("  ").Append(e).Append("\r\n");
            return t.ToString();
        }
    }
}
