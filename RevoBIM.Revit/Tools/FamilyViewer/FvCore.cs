using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.FamilyViewer
{
    /// <summary>Family Viewer - version, settings, paths and small helpers (port of fv_core.py). Nothing in here touches the document.</summary>
    public static class FvCore
    {
        /// <summary>The tool's own version: the pyRevit 2.0.2 port.</summary>
        public const string Version = "2.3.1";
        public const string ToolName = "Family Viewer";
        /// <summary>The dockable pane's id - fixed, Revit remembers the pane's position against it (the pyRevit pane used the same).</summary>
        /// <summary>
        /// The C# add-in's own pane id. Not the pyRevit tool's (7C4B1E62-...): while that extension is still loaded its startup.py registers
        /// that id first with its own empty host, and the pane showed black.
        /// </summary>
        public const string DockGuid = "3E9A5D27-6B41-4C8F-A2D0-8F17C5B6E204";
        public const string SettingsFile = "family_viewer.txt";
        public const string LogFile = "family_viewer.log";
        public const string ErrorFile = "family_viewer_last_error.txt";
        public const int SettingsVersion = 3;

        private static readonly Dictionary<int, string[]> Migrations = new Dictionary<int, string[]> { { 2, new[] { "theme", "phase_mode" } }, { 3, new[] { "families_open" } } };

        /// <summary>The defaults, in the order the file is written.</summary>
        public static readonly List<KeyValuePair<string, string>> DefaultList = new List<KeyValuePair<string, string>>
        {
            P("settings_version", SettingsVersion.ToString()), P("theme", "follow"),
            P("ui_scale", "100"), P("preview_size", "48"), P("show_previews", "1"), P("preview_on", "family"),
            P("categories", ""), P("include_system", "0"), P("include_annotation", "0"), P("ignore_nested", "1"), P("families_open", "0"),
            P("family_row_shade", ""), P("family_row_size", "14"),
            P("default_scope", "project"), P("default_phase", ""), P("phase_mode", "existing"),
            P("columns", ""),
            P("watch_model", "0"), P("settle_ms", "1200"), P("zoom_after_select", "0"), P("max_instances", "20000"), P("max_rows", "4000"),
            P("show_results", "auto"),
            P("debug", "0"), P("scope_open", "1"),
            P("open_in", "pane"), P("dock_side", "float"), P("dock_width", "420"), P("dock_top_inset", "0"), P("follow_revit", "1"), P("snap_on_drag", "1"),
        };

        public static readonly Dictionary<string, string> Defaults = DefaultList.ToDictionary(p => p.Key, p => p.Value);

        public static readonly int[] PreviewSizes = { 24, 32, 48, 64, 96, 128 };
        public static readonly int[] UiScales = { 60, 70, 80, 90, 100, 110, 125, 150 };

        private static KeyValuePair<string, string> P(string key, string value)
        {
            return new KeyValuePair<string, string>(key, value);
        }

        // ---------------- paths

        public static string AppdataDir()
        {
            string folder = RevoBuild.DataDir();
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception)
            {
            }
            return folder;
        }

        public static string SettingsPath()
        {
            return Path.Combine(AppdataDir(), SettingsFile);
        }

        public static string LogPath()
        {
            return Path.Combine(AppdataDir(), LogFile);
        }

        public static string ErrorPath()
        {
            return Path.Combine(AppdataDir(), ErrorFile);
        }

        public static string DebugPath()
        {
            return Path.Combine(AppdataDir(), "family_viewer_debug.txt");
        }

        public static List<string> LogTail(int lines = 120)
        {
            try
            {
                string[] found = File.ReadAllLines(LogPath());
                return found.Skip(Math.Max(0, found.Length - lines)).ToList();
            }
            catch (Exception)
            {
                return new List<string> { "(no log file yet)" };
            }
        }

        public static string WriteDebug(IEnumerable<string> lines)
        {
            string path = DebugPath();
            File.WriteAllText(path, string.Join("\n", lines), new UTF8Encoding(false));
            return path;
        }

        /// <summary>The debug switch (setting "debug"): timings and the steps of each read, rebuild and preview batch go to the log.</summary>
        public static bool DebugOn;

        /// <summary>A line for the log only while the debug switch is on.</summary>
        public static void Trace(string message)
        {
            if (DebugOn) Log("debug " + DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message);
        }

        private static bool sessionLogged;

        /// <summary>Never allowed to raise. The first line of each session is the build line.</summary>
        public static void Log(string message)
        {
            try
            {
                var text = new StringBuilder();
                if (!sessionLogged)
                {
                    sessionLogged = true;
                    text.Append("---- " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + ToolName + " " + Version + " | " + RevoBuild.Info() + "\n");
                }
                text.Append((message ?? "").TrimEnd() + "\n");
                File.AppendAllText(LogPath(), text.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static void WriteError(string stage, string text)
        {
            try
            {
                File.WriteAllText(ErrorPath(), "stage: " + stage + "\n" + RevoBuild.Info() + "\n\n" + text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        // ---------------- settings

        private static Dictionary<string, string> Parse(string text)
        {
            var found = new Dictionary<string, string>();
            foreach (string raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                found[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            return found;
        }

        public static Dictionary<string, string> LoadSettings()
        {
            var values = new Dictionary<string, string>(Defaults);
            string text = "";
            try
            {
                string path = SettingsPath();
                if (File.Exists(path)) text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception)
            {
                text = "";
            }
            Dictionary<string, string> found = Parse(text);
            int saved;
            string v;
            if (!found.TryGetValue("settings_version", out v) || !int.TryParse(v, out saved)) saved = 0;
            var reset = new HashSet<string>();
            foreach (int version in Migrations.Keys.OrderBy(k => k))
                if (saved < version) reset.UnionWith(Migrations[version]);
            foreach (string key in Defaults.Keys)
            {
                if (reset.Contains(key)) continue;
                if (found.TryGetValue(key, out v)) values[key] = v;
            }
            values["settings_version"] = SettingsVersion.ToString();
            return values;
        }

        public static bool SaveSettings(Dictionary<string, string> values)
        {
            var lines = new List<string>();
            foreach (var pair in DefaultList)
            {
                string value;
                lines.Add(pair.Key + "=" + (values.TryGetValue(pair.Key, out value) ? value : pair.Value));
            }
            foreach (string key in values.Keys.Where(k => !Defaults.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal))
                lines.Add(key + "=" + values[key]);
            try
            {
                File.WriteAllText(SettingsPath(), string.Join("\n", lines) + "\n", new UTF8Encoding(false));
                return true;
            }
            catch (Exception error)
            {
                Log("could not write settings: " + error);
                return false;
            }
        }

        public static string Get(Dictionary<string, string> values, string key)
        {
            string value;
            if (values != null && values.TryGetValue(key, out value) && value != null) return value;
            return Defaults.TryGetValue(key, out value) ? value : "";
        }

        public static bool AsBool(Dictionary<string, string> values, string key)
        {
            string raw = Get(values, key).Trim().ToLowerInvariant();
            if (raw.Length == 0 && !values.ContainsKey(key)) raw = Defaults.ContainsKey(key) ? Defaults[key] : "0";
            return raw == "1" || raw == "true" || raw == "yes" || raw == "on";
        }

        public static int AsInt(Dictionary<string, string> values, string key, int? low = null, int? high = null)
        {
            int number;
            if (!int.TryParse(Get(values, key).Trim(), out number))
            {
                string d;
                if (!Defaults.TryGetValue(key, out d) || !int.TryParse(d, out number)) number = 0;
            }
            if (low != null && number < low) number = low.Value;
            if (high != null && number > high) number = high.Value;
            return number;
        }

        public static List<string> AsList(Dictionary<string, string> values, string key)
        {
            string raw;
            if (values == null || !values.TryGetValue(key, out raw) || raw == null) raw = "";
            return raw.Split('|').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        }

        public static void SetList(Dictionary<string, string> values, string key, IEnumerable<string> items)
        {
            values[key] = string.Join("|", items.Where(i => i != null && i.Trim().Length > 0));
        }

        // ---------------- helpers

        private static readonly Regex NaturalRe = new Regex(@"(\d+)");

        /// <summary>natural_key in fv_core: '10' after '9', case blind; a number piece sorts after a text piece at the same place.</summary>
        public static int NaturalCompare(string a, string b)
        {
            string[] x = NaturalRe.Split(a ?? ""), y = NaturalRe.Split(b ?? "");
            var kx = Key(x);
            var ky = Key(y);
            int n = Math.Min(kx.Count, ky.Count);
            for (int i = 0; i < n; i++)
            {
                int c = kx[i].Item1.CompareTo(ky[i].Item1);
                if (c != 0) return c;
                if (kx[i].Item1 == 1)
                {
                    string ta = kx[i].Item2.TrimStart('0'), tb = ky[i].Item2.TrimStart('0');
                    c = ta.Length.CompareTo(tb.Length);
                    if (c == 0) c = string.CompareOrdinal(ta, tb);
                }
                else c = string.CompareOrdinal(kx[i].Item2, ky[i].Item2);
                if (c != 0) return c;
            }
            return kx.Count.CompareTo(ky.Count);
        }

        private static List<Tuple<int, string>> Key(string[] parts)
        {
            var key = new List<Tuple<int, string>>();
            for (int i = 0; i < parts.Length; i++)
            {
                if (i % 2 == 1) key.Add(Tuple.Create(1, parts[i]));
                else if (parts[i].Length > 0) key.Add(Tuple.Create(0, parts[i].ToLowerInvariant()));
            }
            return key;
        }

        public static readonly IComparer<string> Natural = Comparer<string>.Create(NaturalCompare);

        public static bool MatchesSearch(string text, string needle)
        {
            if (string.IsNullOrEmpty(needle)) return true;
            string hay = (text ?? "").ToLowerInvariant();
            foreach (string word in needle.ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                if (!hay.Contains(word)) return false;
            return true;
        }

        public const string Varies = "(varies)";
        public const string Blank = "";

        /// <summary>One value where every entry agrees, '(varies)' where they do not, blank where there is nothing.</summary>
        public static string Agree(IEnumerable<string> values)
        {
            var seen = new List<string>();
            foreach (string value in values)
            {
                if (value == null) continue;
                if (!seen.Contains(value)) seen.Add(value);
                if (seen.Count > 1) return Varies;
            }
            return seen.Count == 0 ? Blank : seen[0];
        }

        /// <summary>Python's str() of a float: 2400.0, 0.1, 1e-05.</summary>
        public static string PyFloat(double value)
        {
            string text = value.ToString("R", CultureInfo.InvariantCulture);
            if (text.IndexOf('.') < 0 && text.IndexOf('E') < 0 && !double.IsInfinity(value) && !double.IsNaN(value)) text += ".0";
            return text;
        }

        // ---------------- progress for a long write

        public static readonly Dictionary<string, double[]> ApplyBands = new Dictionary<string, double[]>
        {
            { "borrow", new[] { 0.00, 0.06 } }, { "index", new[] { 0.06, 0.10 } }, { "write", new[] { 0.10, 0.95 } }, { "commit", new[] { 0.95, 1.00 } },
        };
    }

    /// <summary>
    /// Turns "done 1240 of 3000" into a percentage and decides when it is worth telling the window (ProgressMeter in fv_core):
    /// at least one per cent and 0.12 s apart, or a stage change, or the end.
    /// </summary>
    public sealed class FvProgressMeter
    {
        private Action<int, string> report;
        private readonly int total;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly int minStep;
        private readonly double minInterval;
        private int lastPercent = -1;
        private double? lastTime;
        private string lastStage;
        public int Reports;

        public FvProgressMeter(Action<int, string> report, int total, int minStep = 1, double minInterval = 0.12)
        {
            this.report = report;
            this.total = Math.Max(0, total);
            this.minStep = minStep;
            this.minInterval = minInterval;
        }

        public int PercentOf(string stage, int done)
        {
            double[] band;
            if (!FvCore.ApplyBands.TryGetValue(stage, out band)) band = new[] { 0.0, 1.0 };
            double fraction;
            if (total <= 0 || stage != "write") fraction = done <= 0 ? band[0] : band[1];
            else fraction = band[0] + (band[1] - band[0]) * ((double)Math.Min(Math.Max(done, 0), total) / total);
            return (int)Math.Round(fraction * 100, MidpointRounding.ToEven);
        }

        public string TextOf(string stage, int done)
        {
            if (stage == "borrow") return "Checking out the elements";
            if (stage == "index") return "Finding the instances behind the types";
            if (stage == "commit") return "Committing - Revit is regenerating the model";
            if (stage == "done") return "Done";
            return "Writing " + Math.Min(done, total).ToString("N0", CultureInfo.InvariantCulture) + " of " + total.ToString("N0", CultureInfo.InvariantCulture) +
                   " change" + (total == 1 ? "" : "s");
        }

        public bool Update(string stage, int done = 0)
        {
            int percent = stage == "done" ? 100 : PercentOf(stage, done);
            double now = clock.Elapsed.TotalSeconds;
            bool forced = stage != lastStage || percent >= 100 || lastTime == null;
            if (!forced)
            {
                if (percent - lastPercent < minStep) return false;
                if (now - lastTime.Value < minInterval) return false;
            }
            if (percent < lastPercent) percent = lastPercent;
            lastPercent = percent;
            lastTime = now;
            lastStage = stage;
            Reports++;
            if (report != null)
            {
                try
                {
                    report(percent, TextOf(stage, done));
                }
                catch (Exception)
                {
                    report = null;
                }
            }
            return true;
        }
    }
}
