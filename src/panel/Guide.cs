using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MegaJockey
{
    /// <summary>The welcome: a strip across the top that leads through the real pages, so
    /// that people know afterwards where things are.</summary>
    partial class MainWindow
    {
        enum Welcome { No, Plug, Press, Measure, Measuring, Play, Raw, End }
        Welcome guide;

        void BuildGuide()
        {
            Get<Button>("GuideNo").Click += (o, e) => { if (guide == Welcome.End || guide <= Welcome.Press) EndGuide(); else Go(guide == Welcome.Measure || guide == Welcome.Measuring ? Welcome.Play : Welcome.End); };
            Get<Button>("GuideYes").Click += (o, e) =>
            {
                switch (guide)
                {
                    case Welcome.Press: Go(Welcome.Measure); break;
                    case Welcome.Measure: if (tracker == null) Click("Calibrate"); Go(Welcome.Measuring); break;
                    case Welcome.Measuring: if (tracker != null) Click("Calibrate"); Save(); Go(Welcome.Play); break;
                    case Welcome.Play: Play("Xbox controller"); break;
                    case Welcome.Raw: Go(Welcome.End); break;
                    default: settings.LookForNew = Get<CheckBox>("GuideNew").IsChecked == true; EndGuide(); LookForNew(false); break;
                }
            };
            Get<Button>("GuideStick").Click += (o, e) => Play("Joystick");
            Get<Button>("GuideRaw").Click += (o, e) => Go(Welcome.Raw);
        }

        void Click(string button) { Get<Button>(button).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }

        internal void StartGuide()
        {
            Get<CheckBox>("GuideNew").IsChecked = !settings.Welcomed || settings.LookForNew;
            Go(state == LinkState.Ready ? Welcome.Press : Welcome.Plug);
        }
        void EndGuide()
        {
            if (guide == Welcome.Measuring && tracker != null) Click("CalibrateDefault");
            settings.Welcomed = true; settings.Save();
            Go(Welcome.No);
        }

        void Play(string preset)
        {
            // Somebody's own work is not to be lost by a click
            if (!Controls.PresetNames.Any(n => Controls.Preset(n).Same(controls)) && Ask(Say.T("This replaces the controls you made yourself. Save them as a file first if you want to keep them."), Say.T("Replace"), Say.T("Cancel")) != 0) return;
            controls = Controls.Preset(preset);
            SendCurves();
            Save();
            ShowFittingPicture();
            Go(Welcome.End);
        }

        void Go(Welcome to)
        {
            if (guide == Welcome.Measuring && to != guide && tracker != null) Click("CalibrateDefault"); // left early: nothing changes
            guide = to;
            if (to == Welcome.Press || to == Welcome.Measure) Get<RadioButton>("TestPage").IsChecked = true;
            if (to == Welcome.Play) Get<RadioButton>("ControlsPage").IsChecked = true;
            if (to == Welcome.End) Get<RadioButton>("LightsPage").IsChecked = true;
            ShowGuide();
        }

        /// <summary>Also called with every state of the controller.</summary>
        void ShowGuide()
        {
            if (guide == Welcome.Plug && state == LinkState.Ready) { Go(Welcome.Press); return; }
            if (guide > Welcome.Plug && guide < Welcome.Play && state != LinkState.Ready) { Go(Welcome.Plug); return; }
            Show(Get<Border>("GuideBar"), guide != Welcome.No);
            if (guide == Welcome.No) return;
            string head = "Welcome", text = "", yes = null, no = "Skip the welcome";
            int step = 0;
            switch (guide)
            {
                case Welcome.Plug: text = state == LinkState.RawMode ? "The controller is set up for Steelbound or xemu. Choose “Back to games” above to go on." : "Plug in the controller to begin."; break;
                case Welcome.Press: step = 1; head = "Try everything"; text = "Press every button, flip every switch, and move every lever and pedal once. What works turns green."; yes = "Next"; break;
                case Welcome.Measure: step = 2; head = "Measure the levers and pedals"; text = "No two controllers are the same. This takes about a minute and makes yours exact."; yes = "Start measuring"; no = "Skip this"; break;
                case Welcome.Measuring:
                    int done = tracker == null ? 0 : Enumerable.Range(0, Controls.AxisCount).Count(tracker.Done);
                    step = 2; head = "Measure the levers and pedals"; text = string.Format(Say.T("Move each lever and pedal to both ends, then back to rest. {0} of {1} done."), done, Controls.AxisCount); yes = "Finish"; no = "Skip this"; break;
                case Welcome.Play: step = 3; head = "What will you play?"; text = "Most games want an Xbox controller, sims a joystick. You can choose again for each game later."; yes = "Most PC games"; no = "Decide later"; break;
                case Welcome.Raw: step = 3; head = "Steelbound and xemu"; text = "They need the controller to themselves. When you want to play, choose “Use with Steelbound / xemu” above, and “Back to games” afterwards. The limit of 18 lights does not apply there: the other program decides."; yes = "Next"; no = null; break;
                case Welcome.End: step = 4; head = "Ready"; text = "Here you change the lights. Controls and Games are next to it. Minimize this window to keep it next to the clock."; yes = "Done"; no = null; break;
            }
            Get<TextBlock>("GuideHead").Text = (step > 0 ? string.Format(Say.T("{0} of {1}"), step, 4) + "   " : "") + Say.T(head);
            var t = Get<TextBlock>("GuideText"); text = Say.T(text); if (t.Text != text) t.Text = text;
            var y = Get<Button>("GuideYes"); Show(y, yes != null); if (yes != null) y.Content = Say.T(yes);
            var n = Get<Button>("GuideNo"); Show(n, no != null); if (no != null) n.Content = Say.T(no);
            y.IsEnabled = guide != Welcome.Measuring || tracker == null || Enumerable.Range(0, Controls.AxisCount).Any(tracker.Done);
            Show(Get<Button>("GuideStick"), guide == Welcome.Play); Show(Get<Button>("GuideRaw"), guide == Welcome.Play);
            Show(Get<CheckBox>("GuideNew"), guide == Welcome.End);
        }
    }
}
