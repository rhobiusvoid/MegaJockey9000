using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace MegaJockey
{
    class Game
    {
        public string Program = "";                       // without .exe
        public string Title = "";
        public string Controls = "", Lights = "";         // as in their files; no lights = the usual ones
    }

    /// <summary>What this program itself remembers, for this user.</summary>
    class GameSettings
    {
        public List<Game> Games = new List<Game>();
        public bool KeepRunning, ToldAboutTray;
        /// <summary>The game whose controls are in use, and what to go back to after it.</summary>
        public string Active = "", UsualControls = "", UsualLights = "";

        string path;
        public static string File { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mega Jockey Panel", "settings.json"); } }

        public static GameSettings Load(string path)
        {
            GameSettings s = null;
            try { if (System.IO.File.Exists(path)) s = new JavaScriptSerializer { MaxJsonLength = 50000000 }.Deserialize<GameSettings>(System.IO.File.ReadAllText(path)); }
            catch (Exception x) { if (!(x is IOException || x is UnauthorizedAccessException || x is ArgumentException || x is InvalidOperationException)) throw; }
            s = s ?? new GameSettings();
            s.Games = (s.Games ?? new List<Game>()).Where(g => g != null && !string.IsNullOrEmpty(g.Program)).ToList();
            s.path = path;
            return s;
        }

        public void Save()
        {
            if (path == null) return;
            try
            {
                // Written beside it first, so that a crash cannot leave half a file.
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                System.IO.File.WriteAllText(path + ".new", new JavaScriptSerializer { MaxJsonLength = 50000000 }.Serialize(this));
                if (System.IO.File.Exists(path)) System.IO.File.Replace(path + ".new", path, null); else System.IO.File.Move(path + ".new", path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The Games page: controls that change over by themselves; and the icon
    /// next to the clock, since the program has to run for that.</summary>
    partial class MainWindow
    {
        GameSettings settings = new GameSettings();
        DispatcherTimer watch;
        Forms.NotifyIcon tray;
        Forms.ToolStripItem trayMode;
        bool quitting;
        string waitingFor = "";
        /// <summary>Not on the screen, so there is no need to draw every change.</summary>
        public volatile bool Hidden = true;

        bool OnGames { get { return Get<RadioButton>("GamesPage").IsChecked == true; } }
        Game PickedGame { get { int i = Get<ListBox>("Games").SelectedIndex; return i >= 0 && i < settings.Games.Count ? settings.Games[i] : null; } }
        Game ActiveGame { get { return settings.Games.FirstOrDefault(g => g.Program == settings.Active); } }

        void BuildGames()
        {
            var list = Get<ListBox>("Games");
            list.SelectionChanged += (o, e) => { if (!filling) Refresh(); };
            var running = Get<ComboBox>("GameRunning");
            running.DropDownOpened += (o, e) => ListPrograms();
            running.SelectionChanged += (o, e) => { if (!filling) Refresh(); };
            Get<Button>("GameAdd").Click += (o, e) => { var c = running.SelectedItem as ComboBoxItem; if (c != null) AddGame((string)c.Tag, (string)c.Content); };
            Get<Button>("GameBrowse").Click += (o, e) =>
            {
                var d = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe" };
                if (d.ShowDialog(Window) == true) AddGame(Path.GetFileNameWithoutExtension(d.FileName), Path.GetFileNameWithoutExtension(d.FileName));
            };
            Get<Button>("GameTakeControls").Click += (o, e) => { PickedGame.Controls = controls.ToJson(); settings.Save(); Refresh(); };
            Get<Button>("GameTakeLights").Click += (o, e) => { PickedGame.Lights = live.ToJson(); settings.Save(); Refresh(); };
            Edit<CheckBox>("GameLights", c => c.Click += (o, e) => { PickedGame.Lights = c.IsChecked == true ? live.ToJson() : ""; settings.Save(); Refresh(); });
            Get<Button>("GameRemove").Click += (o, e) =>
            {
                var g = PickedGame;
                if (g.Program == settings.Active) GoBack();
                settings.Games.Remove(g);
                settings.Save();
                Refresh();
            };
            Edit<CheckBox>("KeepRunning", c => c.Click += (o, e) =>
            {
                settings.KeepRunning = c.IsChecked == true;
                if (!settings.KeepRunning) StartsWithWindows = false;
                settings.Save(); ShowTray(); Refresh();
            });
            Edit<CheckBox>("StartWithWindows", c => c.Click += (o, e) =>
            {
                StartsWithWindows = c.IsChecked == true;
                if (StartsWithWindows) { settings.KeepRunning = true; settings.Save(); ShowTray(); }
                Refresh();
            });
        }

        void ListPrograms()
        {
            var c = Get<ComboBox>("GameRunning");
            c.Items.Clear();
            int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcesses().OrderBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase))
                using (p)
                {
                    // Only what has a window: that leaves games and a few others.
                    if (p.Id == me || p.MainWindowHandle == IntPtr.Zero || p.MainWindowTitle == "") continue;
                    c.Items.Add(new ComboBoxItem { Content = p.MainWindowTitle.Length > 60 ? p.MainWindowTitle.Substring(0, 60) + "…" : p.MainWindowTitle, Tag = p.ProcessName });
                }
        }

        internal void AddGame(string program, string title)
        {
            int at = settings.Games.FindIndex(g => g.Program.Equals(program, StringComparison.OrdinalIgnoreCase));
            if (at < 0)
            {
                settings.Games.Add(new Game { Program = program, Title = title, Controls = controls.ToJson() });
                at = settings.Games.Count - 1;
                if (at == 0) { settings.KeepRunning = true; ShowTray(); } // or nothing would ever change over
                settings.Save();
            }
            Refresh();
            Get<ListBox>("Games").SelectedIndex = at;
        }

        /// <summary>Called from Refresh, with filling set.</summary>
        void RefreshGames()
        {
            if (!OnGames) return;
            var list = Get<ListBox>("Games");
            int at = list.SelectedIndex;
            while (list.Items.Count > settings.Games.Count) list.Items.RemoveAt(list.Items.Count - 1);
            while (list.Items.Count < settings.Games.Count) list.Items.Add(new ListBoxItem());
            for (int i = 0; i < settings.Games.Count; i++)
            {
                var g = settings.Games[i]; var item = (ListBoxItem)list.Items[i];
                bool active = g.Program == settings.Active;
                item.Content = g.Title + (g.Title == g.Program ? "" : "   (" + g.Program + ".exe)") + (active ? "   in use now" : "");
                item.Tag = active ? "on" : null;
            }
            if (at < 0 && settings.Games.Count > 0) at = 0;
            list.SelectedIndex = Math.Min(at, settings.Games.Count - 1);
            Show(Get<TextBlock>("NoGames"), settings.Games.Count == 0);
            Get<Button>("GameAdd").IsEnabled = Get<ComboBox>("GameRunning").SelectedIndex >= 0;
            var now = PickedGame;
            Get<TextBlock>("GameTitle").Text = now == null ? "No game selected" : now.Title;
            Get<TextBlock>("GameNote").Text = now == null ? "" : now.Program == settings.Active ? "In use now. What you save on the other pages belongs to this game until it ends." : now.Program + ".exe";
            Show(Get<StackPanel>("GameBox"), now != null);
            Get<CheckBox>("KeepRunning").IsChecked = settings.KeepRunning;
            Get<CheckBox>("StartWithWindows").IsChecked = StartsWithWindows;
            if (now == null) return;
            string is_ = "Its own";
            try { var c = Controls.FromJson(now.Controls); is_ = Controls.PresetNames.FirstOrDefault(n => Controls.Preset(n).Same(c)) ?? (c.Same(controls) ? "The ones on the Controls page now" : "Its own"); }
            catch (FormatException) { is_ = "Damaged. Set them again."; }
            Get<TextBlock>("GameControls").Text = is_;
            Get<CheckBox>("GameLights").IsChecked = now.Lights != "";
            Show(Get<Button>("GameTakeLights"), now.Lights != "");
        }

        // ---- Changing over ------------------------------------------------

        public void StartGames(string file)
        {
            settings = GameSettings.Load(file);
            ShowTray();
            Window.IsVisibleChanged += (o, e) => Hidden = !Window.IsVisible;
            watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            watch.Tick += (o, e) =>
            {
                if (settings.Games.Count == 0 && settings.Active == "") return;
                var names = new List<string>();
                foreach (var p in Process.GetProcesses()) using (p) names.Add(p.ProcessName);
                CheckGames(names);
            };
            watch.Start();
        }
        internal void UseSettings(GameSettings s) { settings = s; }

        /// <summary>Changes over if a game has begun or ended.</summary>
        internal void CheckGames(ICollection<string> running)
        {
            Func<Game, bool> runs = g => running.Contains(g.Program, StringComparer.OrdinalIgnoreCase);
            // The first one stays in charge until it ends.
            var want = ActiveGame != null && runs(ActiveGame) ? ActiveGame : settings.Games.FirstOrDefault(runs);
            string name = want == null ? "" : want.Program;
            if (name == settings.Active) { waitingFor = ""; return; }
            if (state != LinkState.Ready) return;
            if (Unsaved)
            {
                // Never throw away what somebody is working on.
                if (waitingFor != name) Get<TextBlock>("Message").Text = "Save or undo your changes to change over" + (want == null ? " to your usual controls." : " to the controls for " + want.Title + ".");
                waitingFor = name;
                return;
            }
            waitingFor = "";
            if (want == null) { GoBack(); return; }
            Controls c; Lights l;
            try { c = Controls.FromJson(want.Controls); l = want.Lights == "" ? null : Lights.FromJson(want.Lights); }
            catch (FormatException) { return; }
            if (settings.Active == "") { settings.UsualControls = savedControls.ToJson(); settings.UsualLights = saved.ToJson(); }
            settings.Active = name;
            settings.Save(); // before anything changes, so that the usual ones cannot get lost
            Use(c, l ?? UsualLights());
        }

        Lights UsualLights() { try { return Lights.FromJson(settings.UsualLights); } catch (FormatException) { return saved.Clone(); } }

        void GoBack()
        {
            var l = UsualLights();
            Controls c;
            try { c = Controls.FromJson(settings.UsualControls); } catch (FormatException) { c = savedControls.Clone(); }
            settings.Active = "";
            settings.Save();
            Use(c, l);
        }

        void Use(Controls c, Lights l)
        {
            controls = c;
            live = l.WithOwnOf(live);
            Changed();
            Save();
            ShowFittingPicture();
        }

        /// <summary>What is saved while a game has its own controls belongs to that game.</summary>
        void SavedForGame()
        {
            var g = ActiveGame;
            if (g == null) return;
            g.Controls = controls.ToJson();
            if (g.Lights != "") g.Lights = live.ToJson(); else settings.UsualLights = live.ToJson();
            settings.Save();
        }

        // ---- Next to the clock ---------------------------------------------

        const string RunKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Mega Jockey Panel";
        static bool StartsWithWindows
        {
            get { return Registry.GetValue(RunKey, RunName, null) != null; }
            set
            {
                if (value) Registry.SetValue(RunKey, RunName, "\"" + typeof(MainWindow).Assembly.Location + "\" --tray");
                else using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)) if (k != null) k.DeleteValue(RunName, false);
            }
        }

        void ShowTray()
        {
            if (!settings.KeepRunning) { CloseTray(); return; }
            if (tray != null) return;
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open Mega Jockey Panel", null, (o, e) => Reopen());
            trayMode = menu.Items.Add("", null, (o, e) => SwitchMode(state == LinkState.RawMode));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Quit", null, (o, e) => { quitting = true; if (Window.IsVisible) Window.Close(); else { CloseTray(); Application.Current.Shutdown(); } quitting = false; });
            using (var icon = typeof(MainWindow).Assembly.GetManifestResourceStream("app.ico")) tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(icon), ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (o, e) => { if (e.Button == Forms.MouseButtons.Left) Reopen(); };
            TellTray();
        }

        public void CloseTray() { if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; } }

        void TellTray()
        {
            if (tray == null) return;
            var g = ActiveGame;
            string text = "Mega Jockey: " + (state == LinkState.RawMode ? "Steelbound / xemu" : state != LinkState.Ready ? "not connected" : g != null ? g.Title : "ready");
            if (text.Length > 63) text = text.Substring(0, 62) + "…"; // all that Windows takes
            if (tray.Text != text) tray.Text = text;
            string mode = state == LinkState.RawMode ? "Back to games" : "Use with Steelbound / xemu";
            if (trayMode.Text != mode) trayMode.Text = mode;
            bool can = state == LinkState.RawMode || state == LinkState.Ready;
            if (trayMode.Enabled != can) trayMode.Enabled = can;
        }

        public void Reopen()
        {
            Window.Show();
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
            Window.Activate();
        }

        /// <summary>Closing the window only puts it away, if that is what the user wants.</summary>
        void StayBehind(CancelEventArgs e)
        {
            if (showPlaying) StopShow();
            if (!settings.KeepRunning || quitting || tray == null) return;
            e.Cancel = true;
            if (Unsaved) Undo(); // "Don't save": there is no unplugging to wait for
            Window.Hide();
            if (settings.ToldAboutTray) return;
            settings.ToldAboutTray = true;
            settings.Save();
            tray.ShowBalloonTip(5000, "Mega Jockey Panel is still running", "It changes the controls over for your games. Click here to open it; right-click to quit.", Forms.ToolTipIcon.None);
        }
    }
}
