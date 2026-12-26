using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.LegendScaler
{
    internal static class LsCore
    {
        public const string ToolName = "Legend Scaler";
        /// <summary>1.1.3 was the last pyRevit version.</summary>
        public const string Version = "1.2.2";
    }

    /// <summary>The user's choices, in the pyRevit version's own file: %APPDATA%\RevoBIM\legend_scaler.txt.</summary>
    internal static class LsSettings
    {
        private static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "debug", "1" },
            { "height", "720" },
            { "hold_sheets", "1" },
            { "theme", "follow" },
            { "width", "900" },
        };

        private static Dictionary<string, string> values = new Dictionary<string, string>(Defaults);

        private static string FilePath { get { return Path.Combine(RevoBuild.DataDir(), "legend_scaler.txt"); } }

        public static void Load()
        {
            values = new Dictionary<string, string>(Defaults);
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0 && Defaults.ContainsKey(line.Substring(0, eq).Trim())) values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception)
            {
            }
            if (!RevoChrome.ThemeCycle.Contains(values["theme"])) values["theme"] = Defaults["theme"];
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllLines(FilePath, new[] { "version=1" }.Concat(Defaults.Keys.Select(k => k + "=" + values[k])), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static string Get(string key) { return values[key]; }
        public static bool On(string key) { return values[key] == "1"; }

        public static void Set(string key, string value)
        {
            values[key] = value;
            Save();
        }

        /// <summary>A size kept in the file, or the default when it is missing or out of range.</summary>
        public static double Size(string key, double low, double high)
        {
            double value;
            if (!double.TryParse(values[key], NumberStyles.Float, CultureInfo.InvariantCulture, out value) || value < low || value > high)
                value = double.Parse(Defaults[key], CultureInfo.InvariantCulture);
            return value;
        }

        public static string Describe() { return string.Join(", ", values.Select(p => p.Key + "=" + p.Value)); }
    }

    /// <summary>Kept in memory; written to %APPDATA%\RevoBIM\legend_scaler_debug.txt only while the Debug tick is on.</summary>
    internal sealed class LsLog
    {
        private readonly List<string> lines = new List<string>();
        public bool On;

        public LsLog(bool on) { On = on; }

        public void Add(string text)
        {
            lines.Add(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + text);
        }

        public void Error(string where, Exception problem)
        {
            Add("! " + where + ": " + problem.GetType().Name + ": " + problem.Message);
        }

        public string Text() { return string.Join("\r\n", lines) + "\r\n"; }

        public void Write()
        {
            if (!On) return;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(Path.Combine(RevoBuild.DataDir(), "legend_scaler_debug.txt"), Text(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
