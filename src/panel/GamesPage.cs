using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace MegaJockey
{
    class Game
    {
        public string Program = "";                       // without .exe
        public string Title = "";
        public string Controls = "", Lights = "";         // as in their files; empty = the usual ones
        public string Own = "", OwnLights = "";           // made by hand for it, kept when a preset is chosen instead
    }

    /// <summary>What this program itself remembers, for this user.</summary>
    class GameSettings
    {
        public List<Game> Games = new List<Game>();
        public bool ToldAboutMinimize, Welcomed, LookForNew;
        public int Glow, TextSize = 100;
        public string NotThisOne = "", Looked = "", Language = "";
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
        WindowState openAs = WindowState.Normal;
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
            running.DropDownOpened += (o, e) => { Show(Get<TextBlock>("GameHint"), false); ListPrograms(); };
            running.DropDownClosed += (o, e) =>
            {
                var c = running.SelectedItem as ComboBoxItem;
                running.Items.Clear(); // so that it never holds yesterday's list
                Show(Get<TextBlock>("GameHint"), true);
                if (c != null) AddGame((string)c.Tag, (string)c.Content);
            };
            Get<Button>("GameBrowse").Click += (o, e) =>
            {
                var d = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe" };
                if (d.ShowDialog(Window) == true) AddGame(Path.GetFileNameWithoutExtension(d.FileName), Path.GetFileNameWithoutExtension(d.FileName));
            };
            Edit<ComboBox>("GameControls", c => c.SelectionChanged += (o, e) =>
            {
                if (filling || c.SelectedIndex < 0) return;
                var g = PickedGame; int i = c.SelectedIndex;
                g.Controls = i == 0 ? "" : i <= Controls.PresetNames.Length ? Controls.Preset(Controls.PresetNames[i - 1]).ToJson() : g.Own;
                GameChanged(g);
            });
            Edit<ComboBox>("GameLights", c => c.SelectionChanged += (o, e) =>
            {
                if (filling || c.SelectedIndex < 0) return;
                var g = PickedGame; int i = c.SelectedIndex, presets = Lights.PresetNames.Length;
                if (i == c.Items.Count - 1) g.Lights = g.OwnLights = live.ToJson();
                else g.Lights = i == 0 ? "" : i <= presets ? Lights.Preset(Lights.PresetNames[i - 1]).WithOwnOf(live).ToJson() : g.OwnLights;
                GameChanged(g);
            });
            Get<Button>("GameEdit").Click += (o, e) => EditGame(PickedGame);
            Get<Button>("GameRemove").Click += (o, e) =>
            {
                var g = PickedGame;
                if (g == editing) StopEditing(false);
                if (g.Program == settings.Active) GoBack();
                settings.Games.Remove(g);
                settings.Save();
                Refresh();
            };
        }

        // ---- A game's own -------------------------------------------------

        Game editing;                                     // the Controls page is changing this game's controls, not the usual ones

        Controls ControlsOf(Game g) { try { return g.Controls == "" ? UsualControls() : Controls.FromJson(g.Controls); } catch (FormatException) { return UsualControls(); } }
        Lights LightsOf(Game g) { try { return g.Lights == "" ? UsualLights() : Lights.FromJson(g.Lights); } catch (FormatException) { return UsualLights(); } }

        /// <summary>Another choice for a game: kept at once, and used at once if it is running.</summary>
        void GameChanged(Game g)
        {
            settings.Save();
            if (g.Program == settings.Active && state == LinkState.Ready && !Unsaved) Use(ControlsOf(g), LightsOf(g));
            Refresh();
        }

        /// <summary>Shows a game's controls on the Controls page, to be changed there.</summary>
        internal void EditGame(Game g)
        {
            if (editing != null) StopEditing(true);
            // While it runs, what is saved belongs to it anyway.
            if (g.Program != settings.Active)
            {
                if (!controls.Same(savedControls))
                {
                    int answer = Ask("The changes to your usual controls are not in use yet. Use them first?", "Use them", "Undo them", "Cancel");
                    if (answer == 2) return;
                    if (answer == 0 && state == LinkState.Ready) Save(); else if (answer == 1) { controls = savedControls.Clone(); SendCurves(); } else return;
                }
                var c = ControlsOf(g);
                editing = g;
                controls = c;
            }
            second = false;
            Get<RadioButton>("ControlsPage").IsChecked = true;
            ShowFittingPicture();
            Refresh();
        }

        void StopEditing(bool keep)
        {
            var g = editing;
            if (g == null) return;
            if (keep && !controls.Same(ControlsOf(g))) { g.Controls = controls.ToJson(); Remember(g); settings.Save(); }
            editing = null;
            controls = savedControls.Clone();
            second = false;
            ShowFittingPicture();
            Refresh();
        }

        /// <summary>What is not a preset was made by hand, and stays on the list.</summary>
        static void Remember(Game g)
        {
            if (g.Controls != "" && PresetOf(g.Controls) < 0) g.Own = g.Controls;
            if (g.Lights != "" && LightsPresetOf(g.Lights) < 0) g.OwnLights = g.Lights;
        }
        static int PresetOf(string json) { try { var c = Controls.FromJson(json); return Array.FindIndex(Controls.PresetNames, n => Controls.Preset(n).Same(c)); } catch (FormatException) { return -1; } }
        static int LightsPresetOf(string json) { try { var l = Lights.FromJson(json); return Array.FindIndex(Lights.PresetNames, n => SameLook(Lights.Preset(n), l)); } catch (FormatException) { return -1; } }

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
                settings.Games.Add(new Game { Program = program, Title = title, Controls = Controls.Preset("Xbox controller").ToJson() });
                at = settings.Games.Count - 1;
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
                item.Content = g.Title + (g.Title == g.Program ? "" : "   (" + g.Program + ".exe)") + (active ? "   " + Say.T("in use now") : "");
                item.Tag = active ? "on" : null;
            }
            if (at < 0 && settings.Games.Count > 0) at = 0;
            list.SelectedIndex = Math.Min(at, settings.Games.Count - 1);
            Show(Get<TextBlock>("NoGames"), settings.Games.Count == 0);
            var now = PickedGame;
            Get<TextBlock>("GameTitle").Text = Say.T(now == null ? "No game selected" : now.Title);
            Get<TextBlock>("GameNote").Text = Say.T(now == null ? "" : now.Program == settings.Active ? "In use now. What you change on the other pages belongs to this game until you quit it. If the game does not notice the controller, start it again." : "Comes on by itself when " + now.Program + ".exe runs.");
            Show(Get<StackPanel>("GameBox"), now != null);
            if (now == null) return;
            Remember(now);
            bool free = !(now.Program == settings.Active && Unsaved); // or the choice would throw those changes away
            var mine = Get<ComboBox>("GameControls");
            Fill(mine, new[] { "My usual controls" }.Concat(Controls.PresetNames).Concat(now.Own != "" ? new[] { "Made for this game" } : new string[0]).ToList());
            mine.SelectedIndex = now.Controls == "" ? 0 : PresetOf(now.Controls) >= 0 ? PresetOf(now.Controls) + 1 : mine.Items.Count - 1;
            mine.IsEnabled = free;
            var its = Get<ComboBox>("GameLights");
            Fill(its, new[] { "My usual lights" }.Concat(Lights.PresetNames).Concat(now.OwnLights != "" ? new[] { "Made for this game" } : new string[0]).Concat(new[] { "Copy the Lights page as it is now" }).ToList());
            its.SelectedIndex = now.Lights == "" ? 0 : LightsPresetOf(now.Lights) >= 0 ? LightsPresetOf(now.Lights) + 1 : its.Items.Count - 2;
            its.IsEnabled = free;
        }

        // ---- Changing over ------------------------------------------------

        public void StartGames(string file)
        {
            settings = GameSettings.Load(file);
            UseGlow(); UseTextSize(false);
            if (settings.Welcomed) LookForNew(false); else StartGuide();
            Window.IsVisibleChanged += (o, e) => { Hidden = !Window.IsVisible; if (!Hidden && tray != null) tray.Visible = false; };
            Window.StateChanged += (o, e) => { if (Window.WindowState == WindowState.Minimized) PutAway(); else openAs = Window.WindowState; };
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
                if (waitingFor != name)
                {
                    string text = "Save or undo your changes to change over" + (want == null ? " to your usual controls." : " to the controls for " + want.Title + ".");
                    Get<TextBlock>("Message").Text = Say.T(text);
                    if (tray != null && tray.Visible) tray.ShowBalloonTip(5000, "Mega Jockey Panel", Say.T(text), Forms.ToolTipIcon.None);
                }
                waitingFor = name;
                return;
            }
            waitingFor = "";
            StopEditing(false); // nothing was changed yet, or it would be unsaved
            if (want == null) { GoBack(); return; }
            if (settings.Active == "") { settings.UsualControls = savedControls.ToJson(); settings.UsualLights = saved.ToJson(); }
            settings.Active = name;
            settings.Save(); // before anything changes, so that the usual ones cannot get lost
            Use(ControlsOf(want), LightsOf(want));
        }

        /// <summary>Those for when no game has its own in use.</summary>
        Lights UsualLights() { try { return settings.Active == "" ? saved.Clone() : Lights.FromJson(settings.UsualLights); } catch (FormatException) { return saved.Clone(); } }
        Controls UsualControls() { try { return settings.Active == "" ? savedControls.Clone() : Controls.FromJson(settings.UsualControls); } catch (FormatException) { return savedControls.Clone(); } }

        void GoBack()
        {
            var l = UsualLights();
            var c = UsualControls();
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
            if (g.Controls != "") g.Controls = savedControls.ToJson(); else settings.UsualControls = savedControls.ToJson();
            if (g.Lights != "") g.Lights = live.ToJson(); else settings.UsualLights = live.ToJson();
            Remember(g);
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

        /// <summary>The icon is there only while the window is not: neither of them means that
        /// the program does not run.</summary>
        public void ShowTray()
        {
            if (tray != null) { tray.Visible = true; return; }
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(Say.T("Open Mega Jockey Panel"), null, (o, e) => Reopen());
            trayMode = menu.Items.Add("", null, (o, e) => SwitchMode(state == LinkState.RawMode));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(Say.T("Quit"), null, (o, e) => Quit());
            using (var icon = typeof(MainWindow).Assembly.GetManifestResourceStream("app.ico")) tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(icon), ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (o, e) => { if (e.Button == Forms.MouseButtons.Left) Reopen(); };
            tray.BalloonTipClicked += (o, e) => Reopen();
            TellTray();
        }

        public void CloseTray() { if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; } }

        void TellTray()
        {
            if (tray == null) return;
            var g = ActiveGame;
            string text = "Mega Jockey: " + (state == LinkState.RawMode ? "Steelbound / xemu" : state != LinkState.Ready ? "not connected" : g != null ? g.Title : "ready");
            if (text.Length > 63) text = text.Substring(0, 62) + "…"; // all that Windows takes
            text = Say.T(text);
            if (tray.Text != text) tray.Text = text;
            string mode = state == LinkState.RawMode ? "Back to games" : "Use with Steelbound / xemu";
            mode = Say.T(mode);
            if (trayMode.Text != mode) trayMode.Text = mode;
            bool can = state == LinkState.RawMode || state == LinkState.Ready;
            if (trayMode.Enabled != can) trayMode.Enabled = can;
        }

        public void Reopen()
        {
            Window.Show();
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = openAs;
            Window.Activate();
        }

        /// <summary>Minimizing puts the window away, next to the clock. Closing it quits.</summary>
        void PutAway()
        {
            if (ComponentDispatcher.IsThreadModal) return; // a question is open: it stays on the taskbar
            if (showPlaying) { StopShow(); Refresh(); }
            ShowTray();
            TellTray();
            Window.Hide();
            if (settings.ToldAboutMinimize) return;
            settings.ToldAboutMinimize = true;
            settings.Save();
            tray.ShowBalloonTip(5000, Say.T("Mega Jockey Panel is here now"), Say.T("Click its icon to open it again. To quit it, close its window, or right-click the icon."), Forms.ToolTipIcon.None);
        }

        /// <summary>From the icon's menu, or for a newer version that is about to start.</summary>
        public void Quit()
        {
            if (ComponentDispatcher.IsThreadModal) { Reopen(); return; } // something is being asked already
            if (Unsaved && state == LinkState.Ready) Reopen(); // it will ask about that
            if (Window.IsVisible) Window.Close(); else Application.Current.Shutdown();
        }
    }
}
