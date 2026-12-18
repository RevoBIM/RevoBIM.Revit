using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.FabConnect
{
    /// <summary>
    /// FAB Connect (new, not in pyRevit): version, settings and the debug log. Settings are plain key=value lines in
    /// %APPDATA%\RevoBIM\fab_connect.txt; the debug log fab_connect_debug.txt is written fresh on every run.
    /// </summary>
    public static class FcnCore
    {
        public const string Version = "1.2.0";
        public const string Title = "RevoBIM FAB Connect";

        public static string SettingsPath() { return Path.Combine(RevoBuild.DataDir(), "fab_connect.txt"); }
        public static string DebugPath() { return Path.Combine(RevoBuild.DataDir(), "fab_connect_debug.txt"); }
        public static string ErrorPath() { return Path.Combine(RevoBuild.DataDir(), "fab_connect_last_error.txt"); }

        /// <summary>Defaults, written to the settings file the first time so they can be edited by hand.</summary>
        private static readonly string[][] Defaults =
        {
            new[] { "max_gap_mm", "500", "the furthest apart two open ends can be and still be joined" },
            new[] { "aligned_mm", "1", "ends closer than this, and in line, are joined where they are" },
            new[] { "allow_fill", "1", "1 = a fitting may be stretched and new straights added to bridge the gap (Revit's Stretch and Fit)" },
            new[] { "allow_move_loose", "1", "1 = a part connected to nothing (or a loose duct or pipe accessory) may be moved onto the other end" },
            new[] { "move_equipment", "0", "1 = equipment, air terminals and other families connected to nothing may be moved too" },
        };

        public static Dictionary<string, string> Load()
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] d in Defaults) values[d[0]] = d[1];
            string path = SettingsPath();
            try
            {
                if (File.Exists(path))
                {
                    var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string raw in File.ReadAllLines(path))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                        found.Add(line.Substring(0, eq).Trim());
                    }
                    // Settings newer than the file are added to it, so they can be found and edited.
                    var more = new StringBuilder();
                    foreach (string[] d in Defaults)
                        if (!found.Contains(d[0])) more.Append("\r\n# ").Append(d[2]).Append("\r\n").Append(d[0]).Append('=').Append(d[1]).Append("\r\n");
                    if (more.Length > 0) File.AppendAllText(path, more.ToString(), new UTF8Encoding(false));
                }
                else
                {
                    Directory.CreateDirectory(RevoBuild.DataDir());
                    var sb = new StringBuilder("# RevoBIM FAB Connect settings\r\n");
                    foreach (string[] d in Defaults) sb.Append("# ").Append(d[2]).Append("\r\n").Append(d[0]).Append('=').Append(d[1]).Append("\r\n");
                    File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                }
            }
            catch (Exception) { /* defaults stand */ }
            return values;
        }

        public static double Mm(Dictionary<string, string> s, string key, double fallback)
        {
            string v;
            double d;
            if (s.TryGetValue(key, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d >= 0) return d;
            return fallback;
        }

        public static bool On(Dictionary<string, string> s, string key)
        {
            string v;
            return s.TryGetValue(key, out v) && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase));
        }

        public static string BuildInfo() { return "FAB Connect " + Version + " | " + RevoBuild.Info(); }

        public static string F(double mm) { return mm.ToString("0.#", CultureInfo.InvariantCulture); }
    }

    /// <summary>The debug log: restarted each run, one compact line per step so a pasted file settles the next question.</summary>
    public sealed class FcnLog
    {
        private bool _started;

        public FcnLog()
        {
            Write("build: " + FcnCore.BuildInfo());
            Write("time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        }

        public void Write(string line)
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                if (_started) File.AppendAllText(FcnCore.DebugPath(), line + "\r\n", new UTF8Encoding(false));
                else File.WriteAllText(FcnCore.DebugPath(), line + "\r\n", new UTF8Encoding(false));
                _started = true;
            }
            catch (Exception) { }
        }
    }
}
