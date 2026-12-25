using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MegaJockey
{
    /// <summary>What the programs say, in the user's language. The code is in English; ja.txt
    /// has a line for each text: English, a tab, Japanese. {0} stands for whatever changes, and
    /// is looked up in turn; {#0} for a number. A line that starts with = is only for where the
    /// code fills in {0} itself. A line without a tab stays as it is.</summary>
    static class Say
    {
        static Dictionary<string, string> words;
        static List<KeyValuePair<Regex, string>> patterns;
        static readonly Dictionary<string, string> known = new Dictionary<string, string>();
        /// <summary>For the tests: what was asked for and is not in the list.</summary>
        internal static HashSet<string> Missing = null;
        /// <summary>For the tests: looks everything up, but still says it in English.</summary>
        internal static bool Echo = false;

        public static bool Japanese { get { return words != null; } }

        /// <summary>"en", "ja", or empty for what Windows uses.</summary>
        public static void Use(string language)
        {
            words = null; known.Clear();
            if ((string.IsNullOrEmpty(language) ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : language) != "ja") return;
            words = new Dictionary<string, string>(); patterns = new List<KeyValuePair<Regex, string>>();
            using (var s = typeof(Say).Assembly.GetManifestResourceStream("ja.txt")) using (var t = new StreamReader(s, Encoding.UTF8))
                for (string line; (line = t.ReadLine()) != null; )
                {
                    if (line == "" || line.StartsWith("# ")) continue;
                    var p = line.Split('\t');
                    if (p.Length < 2) { words[line] = line; continue; }
                    if (p[0][0] == '=') { words[p[0].Substring(1)] = p[1]; continue; }
                    if (!p[0].Contains("0}")) { words[p[0]] = p[1]; continue; }
                    words[p[0]] = p[1];
                    string r = Regex.Replace(Regex.Escape(p[0]), @"\\\{(\d)}", "(?<a$1>.+?)");
                    r = Regex.Replace(r, @"\\\{\\\#(\d)}", @"(?<a$1>\d[\d.]*)");
                    patterns.Add(new KeyValuePair<Regex, string>(new Regex("^" + r + "$", RegexOptions.Singleline | RegexOptions.CultureInvariant), p[1]));
                }
            // The most exact one first
            patterns = patterns.OrderByDescending(p => p.Key.ToString().Length).ToList();
        }

        public static string T(string english)
        {
            if (words == null || string.IsNullOrEmpty(english)) return english;
            string to;
            if (known.TryGetValue(english, out to)) return to;
            to = Find(english);
            if (Echo) to = english;
            if (known.Count > 5000) known.Clear(); // names of games and the like
            return known[english] = to;
        }

        static string Find(string s)
        {
            string to;
            if (words.TryGetValue(s, out to)) return to;
            // Several sentences: each by itself
            var parts = Regex.Split(s, @"(?<=[.?!])\s+(?=[^a-z])");
            if (parts.Length > 1) return string.Concat(parts.Select(T));
            if (Try(s, out to)) return to;
            if (Missing != null) Missing.Add(s);
            return s;
        }

        static bool Try(string s, out string to)
        {
            to = s;
            if (words.TryGetValue(s, out to)) return true;
            to = s;
            if (!s.Any(c => c < 128 && char.IsLetter(c))) return true; // numbers, or done already
            foreach (var p in patterns)
            {
                var m = p.Key.Match(s);
                if (m.Success) { to = Regex.Replace(p.Value, @"\{(\d)}", x => T(m.Groups["a" + x.Groups[1].Value].Value)); return true; }
            }
            // Lists, if everything in them is known
            foreach (var by in new[] { ": ", "   ", "  ", " + ", ", " })
            {
                var parts = s.Split(new[] { by }, StringSplitOptions.None);
                if (parts.Length < 2) continue;
                bool all = true;
                for (int i = 0; i < parts.Length; i++) { string one; all &= Try(parts[i], out one); parts[i] = one; }
                if (all) { to = string.Join(by == ", " ? "、" : by, parts); return true; }
            }
            return false;
        }

        /// <summary>What a window's own file says.</summary>
        public static void Translate(DependencyObject all)
        {
            if (words == null) return;
            foreach (var d in Below(all))
            {
                var t = d as TextBlock; var c = d as ContentControl; var h = d as HeaderedContentControl; var f = d as FrameworkElement;
                if (t != null && t.Inlines.Count <= 1) t.Text = T(t.Text);
                if (c != null && c.Content is string) c.Content = T((string)c.Content);
                if (h != null && h.Header is string) h.Header = T((string)h.Header);
                if (f != null && f.ToolTip is string) f.ToolTip = T((string)f.ToolTip);
                string n = AutomationProperties.GetName(d);
                if (n != "") AutomationProperties.SetName(d, T(n));
            }
        }
        static IEnumerable<DependencyObject> Below(DependencyObject d)
        {
            foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) { yield return c; foreach (var x in Below(c)) yield return x; }
        }
    }
}
