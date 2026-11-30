using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.ServiceSpacing
{
    /// <summary>
    /// Service Spacing settings (port of the settings part of service_spacing_core.py 1.2.0). Plain key=value text at
    /// %APPDATA%\RevoBIM\service_spacing.txt, shared with the pyRevit version. A missing or damaged file falls back to the
    /// defaults key by key; keys whose meaning changed since the saved version are reset (MIGRATIONS).
    /// </summary>
    public sealed class SsSettings
    {
        public const string Version = "1.2.1";
        public const int SettingsVersion = 3;

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", SettingsVersion.ToString(CultureInfo.InvariantCulture) },
            // the rule
            { "gap_services", "75" },           // clear gap, service to service (mm)
            { "gap_containment", "50" },        // clear gap where a cable tray is involved
            { "gap_trunking", "70" },           // clear gap where trunking is involved
            { "trunking_token", "Trunking" },   // family name token that means trunking
            { "trunking_gap_wins", "1" },       // trunking overrides the mixed rule
            { "mixed_gap", "larger" },          // larger | services | containment
            { "round_to", "5" },                // round centre-to-centre up to (mm), 0 = off
            { "include_insulation", "1" },      // add insulation / lining thickness
            // geometry
            { "spacing_axis", "auto" },         // auto | horizontal | vertical
            { "anchor", "first_along_axis" },   // first_along_axis | first_selected | largest
            { "order", "spatial" },             // spatial | selection
            { "angle_tolerance_deg", "5" },
            // rows
            { "row_split", "1" },               // split the selection into rows by level
            { "row_clear_mm", "60" },           // more than this top-to-bottom = a new row
            { "space_rows", "0" },              // also space the rows apart vertically
            // behaviour
            { "move_run", "1" },                // carry connected fittings and inline runs
            { "max_run_elements", "400" },
            { "unpin", "1" },
            { "show_results", "auto" },         // auto | always | never
        };

        /// <summary>The keys each settings version resets on load (1.1.0 raised the service gap from 25 to 75).</summary>
        private static readonly Dictionary<int, string[]> Migrations = new Dictionary<int, string[]>
        {
            { 2, new[] { "gap_services" } },
        };

        public readonly Dictionary<string, string> Data;

        public SsSettings(Dictionary<string, string> data = null)
        {
            Data = new Dictionary<string, string>(Defaults);
            if (data != null) foreach (KeyValuePair<string, string> pair in data) Data[pair.Key] = pair.Value;
        }

        public static string SettingsPath() { return Path.Combine(RevoBuild.DataDir(), "service_spacing.txt"); }
        public static string DebugPath() { return Path.Combine(RevoBuild.DataDir(), "service_spacing_debug.txt"); }
        public static string ErrorPath() { return Path.Combine(RevoBuild.DataDir(), "service_spacing_last_error.txt"); }

        public string Text(string key)
        {
            string v;
            if (Data.TryGetValue(key, out v)) return v;
            return Defaults.TryGetValue(key, out v) ? v : "";
        }

        public double Number(string key)
        {
            double value;
            if (double.TryParse(Text(key), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return value;
            string fallback;
            if (Defaults.TryGetValue(key, out fallback) && double.TryParse(fallback, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return value;
            return 0.0;
        }

        public bool Flag(string key)
        {
            string v = Text(key).Trim();
            return v == "1" || v == "true" || v == "True" || v == "yes" || v == "on";
        }

        public void Set(string key, string value) { Data[key] = value; }

        public string Describe()
        {
            return string.Join(" ", Data.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value));
        }

        public static SsSettings Load()
        {
            var data = new Dictionary<string, string>(Defaults);
            var raw = new Dictionary<string, string>();
            try
            {
                if (File.Exists(SettingsPath()))
                {
                    foreach (string rawLine in File.ReadAllLines(SettingsPath(), Encoding.UTF8))
                    {
                        string line = rawLine.Trim();
                        if (line.Length == 0 || line.StartsWith("#") || line.IndexOf('=') < 0) continue;
                        int eq = line.IndexOf('=');
                        string key = line.Substring(0, eq).Trim();
                        if (key.Length > 0) raw[key] = line.Substring(eq + 1).Trim();
                    }
                }
            }
            catch (Exception)
            {
                raw.Clear();
            }
            int found;
            string saved;
            if (!raw.TryGetValue("settings_version", out saved) || !int.TryParse(saved, out found)) found = 0;
            foreach (string key in Defaults.Keys)
                if (raw.ContainsKey(key)) data[key] = raw[key];
            foreach (int version in Migrations.Keys.OrderBy(v => v))
                if (found < version)
                    foreach (string key in Migrations[version]) data[key] = Defaults[key];
            data["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
            return new SsSettings(data);
        }

        public static bool Save(SsSettings settings)
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                var sb = new StringBuilder("# RevoBIM PY - Service Spacing settings\n");
                foreach (string key in settings.Data.Keys.OrderBy(k => k, StringComparer.Ordinal)) sb.Append(key).Append('=').Append(settings.Data[key]).Append('\n');
                File.WriteAllText(SettingsPath(), sb.ToString(), new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Python's "{0:.Nf}".</summary>
        public static string Fmt(double value, int places = 0)
        {
            return value.ToString("F" + places, CultureInfo.InvariantCulture);
        }
    }
}
