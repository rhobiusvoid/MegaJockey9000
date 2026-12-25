using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace MegaJockey
{
    /// <summary>Everything of somebody's, in one file.</summary>
    class Backup
    {
        public Lights Lights;
        public Controls Controls;
        public Calibration Calibration;
        public List<Game> Games = new List<Game>();
        const string Format = "mega jockey backup";

        public string ToJson()
        {
            return new JavaScriptSerializer { MaxJsonLength = 50000000 }.Serialize(new Dictionary<string, object> {
                { "format", Format }, { "version", 1 }, { "lights", Lights.ToJson() }, { "controls", Controls.ToJson() },
                { "calibration", Convert.ToBase64String(Calibration.Encode(0)) }, { "games", Games } });
        }

        /// <summary>All of it or nothing: a FormatException if any part is not right.</summary>
        public static Backup FromJson(string text)
        {
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = 50000000 };
                var d = js.DeserializeObject(text) as Dictionary<string, object>;
                if (d == null || !d.ContainsKey("format") || !Format.Equals(d["format"])) throw new FormatException("This is not a backup of Mega Jockey Panel.");
                if (!1.Equals(d["version"])) throw new FormatException("This backup is from a newer version. Update Mega Jockey Panel first.");
                var b = new Backup { Lights = Lights.FromJson((string)d["lights"]), Controls = Controls.FromJson((string)d["controls"]),
                    Calibration = Calibration.Decode(Convert.FromBase64String((string)d["calibration"])), Games = js.ConvertToType<List<Game>>(d["games"]) };
                foreach (var g in b.Games)
                {
                    if (string.IsNullOrEmpty(g.Program)) throw new FormatException("This backup is damaged.");
                    foreach (var c in new[] { g.Controls, g.Own }) if (!string.IsNullOrEmpty(c)) Controls.FromJson(c);
                    foreach (var l in new[] { g.Lights, g.OwnLights }) if (!string.IsNullOrEmpty(l)) Lights.FromJson(l);
                }
                return b;
            }
            catch (Exception x)
            {
                if (x is FormatException && x.Message.StartsWith("This ")) throw;
                if (x is FormatException || x is ArgumentException || x is InvalidCastException || x is InvalidOperationException || x is KeyNotFoundException || x is NullReferenceException || x is IndexOutOfRangeException) throw new FormatException("This backup is damaged.");
                throw;
            }
        }
    }

    /// <summary>The Settings page, and the notice about new versions.</summary>
    partial class MainWindow
    {
        public const string Project = "https://github.com/rhobiusvoid/MegaJockey9000";
        static readonly string[] Languages = { "", "en", "ja" };
        static readonly int[] TextSizes = { 100, 115, 130, 150 };
        bool OnSettings { get { return Get<RadioButton>("SettingsPage").IsChecked == true; } }
        static Version Mine { get { var v = typeof(MainWindow).Assembly.GetName().Version; return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); } }
        string found = "";                                // a newer version

        void BuildSettings()
        {
            Edit<CheckBox>("StartWithWindows", c => c.Click += (o, e) => { StartsWithWindows = c.IsChecked == true; Refresh(); });
            Edit<CheckBox>("LookForNew", c => c.Click += (o, e) => { settings.LookForNew = c.IsChecked == true; settings.Save(); if (settings.LookForNew) LookForNew(true); Refresh(); });
            Get<Button>("LookNow").Click += (o, e) => LookForNew(true);
            Get<Button>("NewYes").Click += (o, e) => { Open(Project + "/releases/latest"); Show(Get<Border>("NewBar"), false); };
            Get<Button>("NewNo").Click += (o, e) => { settings.NotThisOne = found; settings.Save(); Show(Get<Border>("NewBar"), false); };

            Fill(Get<ComboBox>("Glow"), new[] { Say.T("Like the game's test screen"), Say.T("Green, the first version"), Say.T("Blue, the Line of Contact version") });
            Edit<ComboBox>("Glow", c => c.SelectionChanged += (o, e) => { if (filling || c.SelectedIndex < 0) return; settings.Glow = c.SelectedIndex; settings.Save(); UseGlow(); });
            Fill(Get<ComboBox>("Language"), new[] { "Same as Windows", "English", "日本語" });
            Edit<ComboBox>("Language", c => c.SelectionChanged += (o, e) => { if (filling || c.SelectedIndex < 0) return; settings.Language = Languages[c.SelectedIndex]; settings.Save(); SettingsNote("The language changes when you open this program again."); });
            Fill(Get<ComboBox>("TextSize"), TextSizes.Select(t => t + "%").ToList());
            Edit<ComboBox>("TextSize", c => c.SelectionChanged += (o, e) => { if (filling || c.SelectedIndex < 0) return; settings.TextSize = TextSizes[c.SelectedIndex]; settings.Save(); UseTextSize(true); });

            Get<Button>("BackUp").Click += (o, e) =>
            {
                var d = new SaveFileDialog { Filter = Say.T("Mega Jockey backup") + " (*.mjbackup)|*.mjbackup", FileName = "Mega Jockey " + DateTime.Now.ToString("yyyy-MM-dd") };
                if (d.ShowDialog(Window) != true) return;
                try { File.WriteAllText(d.FileName, MakeBackup().ToJson()); SettingsNote("Backed up."); }
                catch (IOException x) { Tell(Say.T("Could not save the file.") + " " + x.Message); }
                catch (UnauthorizedAccessException x) { Tell(Say.T("Could not save the file.") + " " + x.Message); }
            };
            Get<Button>("Restore").Click += (o, e) =>
            {
                var d = new OpenFileDialog { Filter = Say.T("Mega Jockey backup") + " (*.mjbackup)|*.mjbackup" };
                if (d.ShowDialog(Window) != true) return;
                Backup b;
                try { b = Backup.FromJson(File.ReadAllText(d.FileName)); }
                catch (FormatException x) { Tell(Say.T(x.Message)); return; }
                catch (IOException x) { Tell(Say.T("Could not open the file.") + " " + x.Message); return; }
                catch (UnauthorizedAccessException x) { Tell(Say.T("Could not open the file.") + " " + x.Message); return; }
                if (Ask(Say.T("Replace your lights, controls, calibration and games with those from the backup?"), Say.T("Replace"), Say.T("Cancel")) != 0) return;
                UseBackup(b);
                SettingsNote("Everything from the backup is in use.");
            };
            Get<Button>("GuideAgain").Click += (o, e) => StartGuide();
            Get<Button>("ProjectPage").Click += (o, e) => Open(Project + "/blob/main/docs/GUIDE.md");
            Get<TextBlock>("AboutVersion").Text = "Mega Jockey Panel " + Mine;
        }

        static void Open(string address) { try { using (Process.Start(address)) { } } catch (System.ComponentModel.Win32Exception) { } }
        void SettingsNote(string text) { Get<TextBlock>("SettingsNote").Text = Say.T(text); }

        void RefreshSettings()
        {
            if (!OnSettings) return;
            Get<CheckBox>("StartWithWindows").IsChecked = StartsWithWindows;
            Get<CheckBox>("LookForNew").IsChecked = settings.LookForNew;
            Get<ComboBox>("Glow").SelectedIndex = settings.Glow;
            Get<ComboBox>("Language").SelectedIndex = Math.Max(0, Array.IndexOf(Languages, settings.Language));
            Get<ComboBox>("TextSize").SelectedIndex = Math.Max(0, Array.IndexOf(TextSizes, settings.TextSize));
            // Not in the middle of a game: what is in use then is that game's
            bool can = state == LinkState.Ready && settings.Active == "" && editing == null;
            Get<Button>("BackUp").IsEnabled = Get<Button>("Restore").IsEnabled = can;
            Get<TextBlock>("BackupNote").Text = Say.T(can ? "One file with your lights, controls, light show, calibration and games. Saved changes only." : settings.Active != "" ? "Quit your game first." : editing != null ? "Finish the controls for your game first." : "Plug in the controller first.");
        }

        internal Backup MakeBackup() { return new Backup { Lights = saved.Clone(), Controls = savedControls.Clone(), Calibration = savedCal.Clone(), Games = settings.Games.ToList() }; }
        internal void UseBackup(Backup b)
        {
            controls = b.Controls.Clone(); cal = b.Calibration.Clone();
            settings.Games = b.Games.ToList(); settings.Save();
            SendCurves();
            Replace(b.Lights.Clone());
            Save();
            ShowFittingPicture();
        }

        // ---- Looks ---------------------------------------------------------

        void UseGlow()
        {
            var g = Glows[settings.Glow >= 0 && settings.Glow < Glows.Length ? settings.Glow : 0];
            Lit = g[0]; Halo = g[1];
            for (int i = 0; i < shown.Length; i++) shown[i] = -1; // all of them anew
            ShowStatus(last);
            Refresh();
        }

        /// <summary>Larger text means everything larger, as far as the screen has room.</summary>
        void UseTextSize(bool grow)
        {
            double z = Math.Max(1, Math.Min(settings.TextSize / 100.0, Math.Min(SystemParameters.WorkArea.Width / 1080, SystemParameters.WorkArea.Height / 640)));
            ((FrameworkElement)Window.Content).LayoutTransform = new ScaleTransform(z, z);
            Window.MinWidth = 1080 * z; Window.MinHeight = 640 * z;
            if (!grow || Window.WindowState != WindowState.Normal) return;
            Window.Left = Math.Max(SystemParameters.WorkArea.Left, Math.Min(Window.Left, SystemParameters.WorkArea.Right - Math.Max(Window.ActualWidth, Window.MinWidth)));
            Window.Top = Math.Max(SystemParameters.WorkArea.Top, Math.Min(Window.Top, SystemParameters.WorkArea.Bottom - Math.Max(Window.ActualHeight, Window.MinHeight)));
        }

        // ---- New versions --------------------------------------------------

        /// <summary>What GitHub answers, to a version; null if it is not one.</summary>
        internal static Version Released(string json)
        {
            try
            {
                var d = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
                Version v;
                return d != null && d.ContainsKey("tag_name") && Version.TryParse(((d["tag_name"] as string) ?? "").TrimStart('v'), out v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        internal void ShowReleased(Version v, bool asked)
        {
            bool newer = v != null && v > Mine;
            if (newer && (asked || settings.NotThisOne != v.ToString()))
            {
                found = v.ToString();
                Get<TextBlock>("NewText").Text = string.Format(Say.T("Version {0} is out. You have {1}."), v, Mine);
                Show(Get<Border>("NewBar"), true);
            }
            if (asked) SettingsNote(v == null ? "Could not find out. Try again later." : newer ? "There is a new version." : "You have the newest version.");
        }

        /// <summary>Asks GitHub which version is the newest. Nothing about the user goes along.</summary>
        void LookForNew(bool asked)
        {
            string today = DateTime.UtcNow.ToString("yyyy-MM-dd");
            if (!asked && (!settings.LookForNew || settings.Looked == today)) return;
            if (asked) SettingsNote("Looking…");
            new Thread(() =>
            {
                Version v = null;
                try
                {
                    ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2, which this .NET does not use by itself
                    var r = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/rhobiusvoid/MegaJockey9000/releases/latest");
                    r.UserAgent = "MegaJockeyPanel"; r.Accept = "application/vnd.github+json"; r.Timeout = r.ReadWriteTimeout = 10000;
                    using (var a = r.GetResponse()) using (var t = new StreamReader(a.GetResponseStream())) v = Released(t.ReadToEnd());
                }
                catch (WebException) { }
                catch (IOException) { }
                Window.Dispatcher.BeginInvoke(new Action(() => { if (v != null) { settings.Looked = today; settings.Save(); } ShowReleased(v, asked); }));
            }) { IsBackground = true }.Start();
        }
    }
}
