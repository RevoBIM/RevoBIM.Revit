using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RevoBIM.Tools.SchematicMarriage
{
    /// <summary>
    /// Schematic Marriage settings and debug log (the settings half of sm_store.py). Plain key=value text at
    /// %APPDATA%\RevoBIM\schematic_marriage.txt, the same file the pyRevit tool used, so the theme, window sizes, the
    /// Debug tick and the library folder carry over. DEFAULTS is also the whitelist.
    /// </summary>
    public static class SmSettings
    {
        public const int SettingsVersion = 1;

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", SettingsVersion.ToString(CultureInfo.InvariantCulture) },
            { "theme", "follow" },          // follow / dark / light
            { "debug", "0" },
            { "main_w", "1220" }, { "main_h", "780" },
            { "tpl_w", "1220" }, { "tpl_h", "800" },
            { "tpl_list_w", "600" }, { "tpl_edit_w", "720" }, { "tpl_pinned", "0" },
            { "library_folder", "" },
        };

        public static string Dir()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(root)) root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(root, "RevoBIM");
        }

        public static string SettingsPath()
        {
            return Path.Combine(Dir(), "schematic_marriage.txt");
        }

        public static string DebugPath()
        {
            return Path.Combine(Dir(), "schematic_marriage_debug.txt");
        }

        public static string ErrorPath()
        {
            return Path.Combine(Dir(), "schematic_marriage_last_error.txt");
        }

        public static Dictionary<string, string> Load()
        {
            var values = new Dictionary<string, string>(Defaults);
            try
            {
                string path = SettingsPath();
                if (File.Exists(path))
                {
                    string text = File.ReadAllText(path, Encoding.UTF8);
                    foreach (var p in SmStore.Parse(text))
                        if (Defaults.ContainsKey(p.Key)) values[p.Key] = p.Value;
                }
            }
            catch (Exception)
            {
                return new Dictionary<string, string>(Defaults);
            }
            values["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
            string theme;
            values.TryGetValue("theme", out theme);
            if (theme != "follow" && theme != "dark" && theme != "light") values["theme"] = "follow";
            return values;
        }

        public static bool Save(Dictionary<string, string> values)
        {
            try
            {
                Directory.CreateDirectory(Dir());
                var pairs = Defaults.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k =>
                {
                    string v;
                    if (!values.TryGetValue(k, out v)) v = Defaults[k];
                    return new KeyValuePair<string, string>(k, v);
                });
                File.WriteAllText(SettingsPath(), SmStore.Serialize(pairs), new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static double Number(Dictionary<string, string> values, string key, double fallback)
        {
            string text;
            double v;
            if (values.TryGetValue(key, out text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0) return v;
            return fallback;
        }

        /// <summary>Which build wrote a log or an error file.</summary>
        public static string BuildInfo()
        {
            try
            {
                System.Reflection.Assembly asm = typeof(SmSettings).Assembly;
                string path = asm.Location;
                string written = File.Exists(path) ? File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "?";
                return "Schematic Marriage v" + SmStore.Version + ", add-in " + asm.GetName().Version + ", DLL " + path + " (" + written + ")";
            }
            catch (Exception)
            {
                return "Schematic Marriage v" + SmStore.Version;
            }
        }

        private static bool headerWritten;

        /// <summary>Appends lines to schematic_marriage_debug.txt; the first line of a session says which build wrote it.</summary>
        public static void Append(IEnumerable<string> lines)
        {
            try
            {
                Directory.CreateDirectory(Dir());
                var sb = new StringBuilder();
                if (!headerWritten)
                {
                    headerWritten = true;
                    try
                    {
                        var info = new FileInfo(DebugPath());
                        if (info.Exists && info.Length > 2 * 1024 * 1024) info.Delete();
                    }
                    catch (Exception)
                    {
                    }
                    sb.Append("---- ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("  ")
                      .Append(BuildInfo()).Append('\n');
                }
                foreach (string line in lines) sb.Append(line ?? "").Append('\n');
                File.AppendAllText(DebugPath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static void WriteError(string stage, string text)
        {
            try
            {
                Directory.CreateDirectory(Dir());
                File.WriteAllText(ErrorPath(), BuildInfo() + "\nStage: " + stage + "\n\n" + text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
