using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace MegaJockey
{
    /// <summary>For those who use the keyboard, a screen reader or a small screen.</summary>
    partial class MainWindow
    {
        static readonly string[] Pages = { "LightsPage", "ControlsPage", "ShowPage", "GamesPage", "TestPage", "SettingsPage" };

        void BuildKeys()
        {
            Window.PreviewKeyDown += (o, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Control) return;
                int page = e.Key >= Key.D1 && e.Key <= Key.D6 ? e.Key - Key.D1 : -1;
                if (page >= 0) { var p = Get<RadioButton>(Pages[page]); p.IsChecked = true; p.Focus(); }
                else if (e.Key == Key.S) { if (Get<Button>("SaveController").IsEnabled) Click("SaveController"); }
                else return;
                e.Handled = true;
            };
            for (int i = 0; i < Pages.Length; i++) { var p = Get<RadioButton>(Pages[i]); p.ToolTip = "Ctrl+" + (i + 1); AutomationProperties.SetAcceleratorKey(p, "Ctrl+" + (i + 1)); }
            Get<Button>("SaveController").ToolTip = "Ctrl+S";
            // Windows does not read a changed text aloud unless it is told
            foreach (var t in Below<TextBlock>(Window).Where(t => AutomationProperties.GetLiveSetting(t) != AutomationLiveSetting.Off))
            {
                var text = t;
                DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(text, (o, e) =>
                {
                    if (!text.IsVisible || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
                    var peer = UIElementAutomationPeer.CreatePeerForElement(text);
                    if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                });
            }
            Window.SizeChanged += (o, e) => FitTopBar();
        }

        /// <summary>Everything of a kind inside, shown or not.</summary>
        internal static IEnumerable<T> Below<T>(DependencyObject d) where T : DependencyObject
        {
            foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
            {
                if (c is T) yield return (T)c;
                foreach (var x in Below<T>(c)) yield return x;
            }
        }

        /// <summary>What there is no room for gives way: first the words beside the presets, then
        /// the state, while its dot and the button next to it still tell it.</summary>
        void FitTopBar()
        {
            double room = Window.ActualWidth / (((FrameworkElement)Window.Content).LayoutTransform.Value.M11);
            if (room <= 0) return;
            var words = Get<TextBlock>("Connection");
            bool button = Get<Button>("Switch").Visibility == Visibility.Visible;
            Show(Get<TextBlock>("PresetLabel"), room > 1400);
            Show(words, room > 1260 || !button);
            Get<System.Windows.Shapes.Ellipse>("Dot").ToolTip = words.Text;
        }
    }
}
