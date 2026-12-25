using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MegaJockey
{
    /// <summary>One file that installs everything, and removes it again. The work itself is
    /// done by install.ps1 and uninstall.ps1, which are inside and can be read by anybody.</summary>
    sealed class Setup
    {
        const string Name = "Mega Jockey 9000 driver", Entry = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MegaJockey9000";
        static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Home = Path.Combine(Programs, "MegaJockey9000");
        static string Me { get { return typeof(Setup).Assembly.Location; } }
        static string Version { get { var v = typeof(Setup).Assembly.GetName().Version; return v.Major + "." + v.Minor + "." + v.Build; } }

        public readonly Window Window;
        readonly StackPanel page = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
        readonly StringBuilder log = new StringBuilder();
        readonly bool removing;
        bool busy;

        public Setup(bool removing)
        {
            this.removing = removing;
            // Dressed like the panel program
            Window look;
            using (var s = typeof(Setup).Assembly.GetManifestResourceStream("MainWindow.xaml")) look = (Window)XamlReader.Load(s);
            Window = new Window { Title = Say.T("Mega Jockey 9000 setup"), Width = 560, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.CanMinimize, WindowStartupLocation = WindowStartupLocation.CenterScreen, UseLayoutRounding = true,
                Resources = look.Resources, Background = look.Background, Foreground = look.Foreground, FontFamily = look.FontFamily, FontSize = 14, Content = page };
            using (var s = typeof(Setup).Assembly.GetManifestResourceStream("app.ico")) Window.Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Window.SourceInitialized += (o, e) => { int on = 1; var h = new WindowInteropHelper(Window).Handle; if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4); };
            Window.Closing += (o, e) => e.Cancel = busy; // half a driver helps nobody
            look.Close();
            if (removing) AskToRemove(); else Welcome();
        }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);

        // ---- Pages ---------------------------------------------------------

        void Clear(string title) { page.Children.Clear(); page.Children.Add(new TextBlock { Text = Say.T(title), FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) }); }
        void Write(string text) { page.Children.Add(new TextBlock { Text = Say.T(text), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) }); }
        void Head(string text) { page.Children.Add(new TextBlock { Text = Say.T(text), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) }); }
        void More(string title, UIElement what) { page.Children.Add(new Expander { Header = Say.T(title), Content = what, Margin = new Thickness(0, 0, 0, 12) }); }
        void Buttons(params object[] pairs)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            for (int i = 0; i < pairs.Length; i += 2)
            {
                var act = (Action)pairs[i + 1];
                var b = new Button { Content = Say.T((string)pairs[i]), MinWidth = 96, MinHeight = 32, Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0), IsDefault = i == 0 };
                b.Click += (o, e) => act();
                row.Children.Add(b);
            }
            page.Children.Add(row);
        }
        UIElement Lines(params string[] lines)
        {
            var all = new StackPanel { Margin = new Thickness(18, 6, 0, 0) };
            foreach (var l in lines) all.Children.Add(new TextBlock { Text = "•  " + Say.T(l), Style = (Style)Window.Resources["Note"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
            return all;
        }
        void Details()
        {
            var box = new TextBox { Text = log.ToString(), IsReadOnly = true, Height = 200, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas"), FontSize = 12,
                Background = (Brush)Window.Resources["Raised"], Foreground = Window.Foreground, BorderBrush = (Brush)Window.Resources["Outline"], Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(6) };
            AutomationProperties.SetName(box, Say.T("Details"));
            More("Details", box);
        }
        void Copy() { try { Clipboard.SetText("Mega Jockey 9000 setup " + Version + ", " + Environment.OSVersion.VersionString + "\r\n\r\n" + log); } catch (COMException) { } }

        void Welcome() { Welcome(Directory.Exists(Home)); }
        internal void Welcome(bool there)
        {
            Clear(there ? "Update the Mega Jockey 9000 driver" : "Install the Mega Jockey 9000 driver");
            Write("Makes the Steel Battalion controller work in Windows, with its lights, and adds Mega Jockey Panel to set it up.");
            if (there) Write("Your settings are kept.");
            Head("Why does Windows say “unknown publisher”?");
            Write("That name costs money every year, and this is a free project by fans. Windows only takes drivers that carry a signature, so Setup makes one that counts on this PC alone, and then destroys the key. Nobody can sign anything else with it, not even us.");
            Head("Is it safe for the controller?");
            Write("Nothing is written to the controller. It keeps working on an original Xbox.");
            More("What exactly changes on this PC", Lines(
                "The programs go to " + Home + ", and Mega Jockey Panel into the Start menu.",
                "The driver is added to Windows. It runs outside the core of Windows, like any program.",
                "A certificate named “Mega Jockey 9000 local driver signing” is added to the trusted ones. Its key is deleted right away.",
                "A small service, “Mega Jockey 9000 mode switch”, starts with Windows. It hands the controller to Steelbound or xemu when you ask for it.",
                "To remove all of it: Windows Settings, Apps, Mega Jockey 9000 driver."));
            Buttons(there ? "Update" : "Install", new Action(Install), "Cancel", new Action(Window.Close));
        }

        internal void AskToRemove()
        {
            Clear("Remove the Mega Jockey 9000 driver?");
            Write("This also removes Mega Jockey Panel, the service and the certificate. If the controller had another driver before, Windows goes back to that one.");
            var all = new CheckBox { Content = Say.T("Delete my settings too"), Margin = new Thickness(0, 0, 0, 8) };
            page.Children.Add(all);
            Buttons("Remove", new Action(() => Remove(all.IsChecked == true)), "Cancel", new Action(Window.Close));
        }

        void Working(string title)
        {
            busy = true;
            Clear(title);
            var now = new TextBlock { Text = Say.T("Getting ready…"), Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetLiveSetting(now, AutomationLiveSetting.Polite);
            page.Children.Add(now);
            page.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 6, Foreground = (Brush)Window.Resources["Accent"], Background = (Brush)Window.Resources["Raised"], BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 0, 12) });
            page.Children.Add(new TextBlock { Text = Say.T("This takes about half a minute. The lights of the controller may go off and on."), Style = (Style)Window.Resources["Note"] });
            said = line =>
            {
                string step = Step(line);
                if (step != null) Window.Dispatcher.BeginInvoke(new Action(() => now.Text = Say.T(step)));
            };
        }
        Action<string> said = line => { };

        /// <summary>What the scripts write, in words for everybody; null for the rest.</summary>
        internal static string Step(string line)
        {
            return line.StartsWith("Closing Mega Jockey Panel") ? "Closing Mega Jockey Panel. If it asks about your changes, answer it there."
                : line.StartsWith("Copying files") ? "Copying files…"
                : line.StartsWith("Signing for this PC") ? "Signing the driver for this PC…"
                : line.StartsWith("Adding the driver") ? "Adding the driver to Windows…"
                : line.StartsWith("Switched to") ? "Starting the controller…" : null;
        }

        void Install()
        {
            Working("Installing…");
            Run(() => Do(false, false), ok =>
            {
                if (!ok) { Failed("The driver could not be installed"); return; }
                Clear("Done");
                Write(log.ToString().Contains("when the controller is plugged in") ? "The driver starts by itself when you plug in the controller." : "The controller is ready.");
                Write("Mega Jockey Panel is in the Start menu. Open it to try every button and to choose what the controller does.");
                Buttons("Open Mega Jockey Panel", new Action(() => { OpenPanel(); Window.Close(); }), "Close", new Action(Window.Close));
            });
        }

        void Remove(bool settings)
        {
            Working("Removing…");
            Run(() => Do(true, settings), ok =>
            {
                if (!ok) { Failed("Not everything could be removed"); return; }
                Clear("Removed");
                Write(settings ? "Nothing of it is left on this PC." : "Your settings are still here, in case you install it again.");
                Buttons("Close", new Action(Window.Close));
            });
        }

        void Failed(string title)
        {
            Clear(title);
            string text = log.ToString();
            Write(text.Contains("Close Mega Jockey Panel first") ? "Mega Jockey Panel is still open. Close it, and then try again."
                : text.Contains("needs 64-bit Windows") ? "It needs 64-bit Windows 10, version 1809 or later."
                : text.Contains("running scripts is disabled") || text.Contains("UnauthorizedAccess") && text.Contains("about_Execution_Policies") ? "This PC is managed, and its administrator does not allow scripts."
                : "Trying again often helps, also after a restart of the PC. If not, copy the details and paste them where you ask for help.");
            Details();
            Buttons("Try again", new Action(() => { log.Clear(); if (removing) AskToRemove(); else Welcome(); }), "Copy details", new Action(Copy), "Close", new Action(Window.Close));
        }

        void Run(Func<bool> work, Action<bool> then)
        {
            new Thread(() =>
            {
                bool ok = false;
                try { ok = work(); }
                catch (Exception x) { lock (log) log.AppendLine(x.ToString()); }
                Window.Dispatcher.BeginInvoke(new Action(() => { busy = false; then(ok); }));
            }) { IsBackground = false }.Start();
        }

        /// <summary>Through Explorer, or it would run as administrator like this program.</summary>
        static void OpenPanel() { Process.Start("explorer.exe", "\"" + Path.Combine(Home, "MegaJockeyPanel.exe") + "\"").Dispose(); }

        // ---- The work ------------------------------------------------------

        bool Do(bool remove, bool settings)
        {
            // Unpacked where only administrators can write, so that nobody can swap a
            // script before it runs with their rights.
            string at = Path.Combine(Programs, "MegaJockey9000.setup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(at);
            try
            {
                using (var s = typeof(Setup).Assembly.GetManifestResourceStream("package.zip")) using (var z = new ZipArchive(s))
                    foreach (var e in z.Entries.Where(e => !e.FullName.EndsWith("/") && !e.FullName.EndsWith("\\")))
                    {
                        string to = Path.Combine(at, e.FullName.Replace('/', '\\'));
                        Directory.CreateDirectory(Path.GetDirectoryName(to));
                        using (var from = e.Open()) using (var f = File.Create(to)) from.CopyTo(f);
                    }
                if (!Script(Path.Combine(at, remove ? "uninstall.ps1" : "install.ps1"), remove && settings ? " -Settings" : "")) return false;
                if (!remove) Register();
                return true;
            }
            finally { try { Directory.Delete(at, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        bool Script(string file, string more)
        {
            string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            using (var p = new Process { StartInfo = new ProcessStartInfo(shell, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + file + "\"" + more) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = oem, StandardErrorEncoding = oem, WorkingDirectory = Path.GetDirectoryName(file) } })
            {
                DataReceivedEventHandler take = (o, e) => { if (e.Data == null) return; lock (log) log.AppendLine(e.Data); said(e.Data); };
                p.OutputDataReceived += take; p.ErrorDataReceived += take;
                p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
                p.WaitForExit();
                return p.ExitCode == 0;
            }
        }

        /// <summary>In the list of apps in Windows' settings, with this file to remove it again.</summary>
        static void Register()
        {
            string copy = Path.Combine(Home, "Setup.exe");
            File.Copy(Me, copy, true);
            using (var k = Registry.LocalMachine.CreateSubKey(Entry))
            {
                k.SetValue("DisplayName", Name); k.SetValue("DisplayVersion", Version); k.SetValue("Publisher", "Mega Jockey 9000 project");
                k.SetValue("DisplayIcon", Path.Combine(Home, "MegaJockeyPanel.exe")); k.SetValue("InstallLocation", Home);
                k.SetValue("UninstallString", "\"" + copy + "\" --uninstall"); k.SetValue("QuietUninstallString", "\"" + copy + "\" --uninstall --quiet");
                k.SetValue("NoModify", 1); k.SetValue("NoRepair", 1);
                k.SetValue("EstimatedSize", (int)(new DirectoryInfo(Home).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024));
            }
        }

        // ---- Start ---------------------------------------------------------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool MoveFileEx(string from, string to, int flags);

        [STAThread]
        static int Main(string[] args)
        {
            Say.Use("");
            bool remove = args.Contains("--uninstall"), quiet = args.Contains("--quiet");
            if (string.Equals(Path.GetDirectoryName(Me), Home, StringComparison.OrdinalIgnoreCase)) // the installed one only removes
            {
                // A program cannot delete itself, so a copy does it. Windows clears that away when it next starts.
                string at = Path.Combine(Programs, "MegaJockey9000.setup-" + Guid.NewGuid().ToString("N")), copy = Path.Combine(at, "Setup.exe");
                Directory.CreateDirectory(at);
                File.Copy(Me, copy);
                MoveFileEx(copy, null, 4); MoveFileEx(at, null, 4);
                Process.Start(new ProcessStartInfo(copy, string.Join(" ", args.Concat(new[] { "--uninstall" }))) { UseShellExecute = false }).Dispose();
                return 0;
            }
            bool first;
            using (var one = new Mutex(true, "MegaJockeySetup", out first))
            {
                if (!first) return 2;
                if (quiet)
                {
                    var s = new Setup(remove);
                    bool ok = false;
                    try { ok = s.Do(remove, args.Contains("--settings")); } catch (Exception x) { s.log.AppendLine(x.ToString()); }
                    Console.Error.Write(s.log);
                    return ok ? 0 : 1;
                }
                new Application().Run(new Setup(remove).Window);
                return 0;
            }
        }
    }
}
