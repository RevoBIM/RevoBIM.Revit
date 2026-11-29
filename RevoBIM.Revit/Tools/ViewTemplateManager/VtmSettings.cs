using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RevoBIM.Tools.ViewTemplateManager
{
    /// <summary>
    /// View Template Manager: remembered settings (port of vtm_settings.py) and the debug log.
    /// Plain key=value text at %APPDATA%\RevoBIM\view_template_manager.txt, the same file the pyRevit tool used.
    /// DEFAULTS is also the whitelist. Columns are remembered by token: the tool's own as themselves, built-ins as
    /// b:&lt;id&gt;, anything else as n:&lt;name&gt;, since a project or shared parameter's id differs between models.
    /// </summary>
    public static class VtmSettings
    {
        public const int SettingsVersion = 1;
        public const string FileName = "view_template_manager.txt";

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", SettingsVersion.ToString(CultureInfo.InvariantCulture) },
            { "theme", "follow" },
            { "column_order", "" },
            { "visible_values", "" },
            { "visible_controlled", "" },
            { "column_widths", "" },
            { "include_colours", "1" },
            { "width", "1420" },
            { "height", "820" },
        };

        public static string Dir()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(root)) root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(root, "RevoBIM");
        }

        public static string SettingsPath()
        {
            return Path.Combine(Dir(), FileName);
        }

        public static string ErrorPath()
        {
            return Path.Combine(Dir(), "view_template_manager_error.txt");
        }

        public static string DebugPath()
        {
            return Path.Combine(Dir(), "view_template_manager_debug.txt");
        }

        public static Dictionary<string, string> Parse(string text)
        {
            var data = new Dictionary<string, string>(Defaults);
            if (string.IsNullOrEmpty(text)) return data;
            foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.IndexOf('=') < 0) continue;
                int at = line.IndexOf('=');
                string key = line.Substring(0, at).Trim();
                if (Defaults.ContainsKey(key)) data[key] = line.Substring(at + 1);
            }
            data["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
            return data;
        }

        public static string Render(Dictionary<string, string> data)
        {
            var sb = new StringBuilder("# RevoBIM - View Template Manager\n");
            foreach (string key in Defaults.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                string value;
                if (!data.TryGetValue(key, out value)) value = Defaults[key];
                value = (value ?? "").Replace("\r", " ").Replace("\n", " ");
                sb.Append(key).Append('=').Append(value).Append('\n');
            }
            return sb.ToString();
        }

        public static Dictionary<string, string> Load()
        {
            try
            {
                return Parse(File.ReadAllText(SettingsPath(), Encoding.UTF8));
            }
            catch (Exception)
            {
                return new Dictionary<string, string>(Defaults);
            }
        }

        public static bool Save(Dictionary<string, string> data)
        {
            try
            {
                Directory.CreateDirectory(Dir());
                File.WriteAllText(SettingsPath(), Render(data), new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>A yes/no setting. Anything but an explicit off counts as on.</summary>
        public static bool Flag(Dictionary<string, string> data, string key)
        {
            string value;
            if (!data.TryGetValue(key, out value) && !Defaults.TryGetValue(key, out value)) value = "1";
            string word = (value ?? "").Trim().ToLowerInvariant();
            return word != "0" && word != "false" && word != "no" && word != "off";
        }

        public static int AsInt(Dictionary<string, string> data, string key, int fallback)
        {
            string value;
            double number;
            if (data.TryGetValue(key, out value) && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                return (int)number;
            return fallback;
        }

        // ------------------------------------------------------------------ column tokens

        private static string Clean(string text)
        {
            text = text ?? "";
            foreach (string bad in new[] { "|", ";", "=", "\r", "\n" }) text = text.Replace(bad, " ");
            return text.Trim();
        }

        public static string KeyToken(string key, string label)
        {
            if (key.StartsWith("__", StringComparison.Ordinal)) return key;
            long number;
            if (long.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) && number < 0)
                return "b:" + number.ToString(CultureInfo.InvariantCulture);
            return "n:" + Clean(label);
        }

        /// <summary>{token: key} for the columns in this model. Where two share a name, the first keeps the token.</summary>
        public static Dictionary<string, string> TokenMap(Dictionary<string, string> columns)
        {
            var outMap = new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> entry in columns)
            {
                string token = KeyToken(entry.Key, entry.Value);
                if (!outMap.ContainsKey(token)) outMap[token] = entry.Key;
            }
            return outMap;
        }

        public static string EncodeList(IEnumerable<string> tokens)
        {
            return string.Join("|", tokens.Where(t => !string.IsNullOrEmpty(t)));
        }

        public static List<string> DecodeList(string text)
        {
            if (string.IsNullOrEmpty(text)) return new List<string>();
            return text.Split('|').Where(t => t.Length > 0).ToList();
        }

        public static List<string> TokensToKeys(IEnumerable<string> tokens, Dictionary<string, string> mapping)
        {
            var outList = new List<string>();
            foreach (string token in tokens)
            {
                string key;
                if (mapping.TryGetValue(token, out key) && !outList.Contains(key)) outList.Add(key);
            }
            return outList;
        }

        public static List<string> KeysToTokens(IEnumerable<string> keys, Dictionary<string, string> columns)
        {
            return keys.Where(columns.ContainsKey).Select(k => KeyToken(k, columns[k])).ToList();
        }

        public static Dictionary<string, double> DecodeWidths(string text, Dictionary<string, string> mapping)
        {
            var outMap = new Dictionary<string, double>();
            if (string.IsNullOrEmpty(text)) return outMap;
            foreach (string part in text.Split(';'))
            {
                int at = part.LastIndexOf(':');
                if (at < 0) continue;
                string key;
                if (!mapping.TryGetValue(part.Substring(0, at), out key)) continue;
                int number;
                if (!int.TryParse(part.Substring(at + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) continue;
                if (number >= 30 && number <= 2000) outMap[key] = number;
            }
            return outMap;
        }

        // ------------------------------------------------------------------ column order

        /// <summary>The saved order, with anything new slotted in after the column it follows in the default order.</summary>
        public static List<string> MergeOrder(IList<string> saved, IList<string> defaults)
        {
            var present = new HashSet<string>(defaults);
            var outList = new List<string>();
            foreach (string key in saved)
                if (present.Contains(key) && !outList.Contains(key)) outList.Add(key);
            for (int i = 0; i < defaults.Count; i++)
            {
                string key = defaults[i];
                if (outList.Contains(key)) continue;
                if (i == 0)
                {
                    outList.Insert(0, key);
                    continue;
                }
                int before = outList.IndexOf(defaults[i - 1]);
                if (before >= 0) outList.Insert(before + 1, key);
                else outList.Add(key);
            }
            return outList;
        }

        /// <summary>Apply a new order of the shown columns to the full order, leaving the hidden ones where they were.</summary>
        public static List<string> ReorderFull(IList<string> full, IList<string> shown)
        {
            var wanted = new HashSet<string>(shown);
            var fullSet = new HashSet<string>(full);
            var slots = new List<int>();
            for (int i = 0; i < full.Count; i++)
                if (wanted.Contains(full[i])) slots.Add(i);
            var outList = new List<string>(full);
            List<string> queue = shown.Where(fullSet.Contains).ToList();
            for (int i = 0; i < Math.Min(slots.Count, queue.Count); i++) outList[slots[i]] = queue[i];
            return outList;
        }

        /// <summary>How many columns to freeze: the run of identity columns at the left.</summary>
        public static int LeadingFrozen(IEnumerable<string> keys, int limit = 4)
        {
            int count = 0;
            foreach (string key in keys)
            {
                if (VtmCore.IsFixed(key) && count < limit) count++;
                else break;
            }
            return count;
        }

        /// <summary>Keep tokens from the last save that this model does not have, each after the token it followed last time.</summary>
        public static List<string> CarryUnknown(IList<string> fresh, IList<string> old, ICollection<string> known)
        {
            var outList = new List<string>(fresh);
            for (int i = 0; i < old.Count; i++)
            {
                string token = old[i];
                if (known.Contains(token) || outList.Contains(token)) continue;
                if (i == 0)
                {
                    outList.Insert(0, token);
                    continue;
                }
                int before = outList.IndexOf(old[i - 1]);
                if (before >= 0) outList.Insert(before + 1, token);
                else outList.Add(token);
            }
            return outList;
        }

        /// <summary>The saved widths with this model's columns updated and every other project's left alone.</summary>
        public static string MergeWidths(string oldText, Dictionary<string, double> widths, Dictionary<string, string> columns)
        {
            var merged = new Dictionary<string, int>();
            if (!string.IsNullOrEmpty(oldText))
            {
                foreach (string part in oldText.Split(';'))
                {
                    int at = part.LastIndexOf(':');
                    if (at < 0) continue;
                    int number;
                    if (int.TryParse(part.Substring(at + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                        merged[part.Substring(0, at)] = number;
                }
            }
            foreach (KeyValuePair<string, double> entry in widths)
            {
                if (!columns.ContainsKey(entry.Key)) continue;
                int value = (int)Math.Round(entry.Value, MidpointRounding.AwayFromZero);
                if (value >= 30 && value <= 2000) merged[KeyToken(entry.Key, columns[entry.Key])] = value;
            }
            return string.Join(";", merged.Keys.OrderBy(t => t, StringComparer.Ordinal)
                .Select(t => t + ":" + merged[t].ToString(CultureInfo.InvariantCulture)));
        }

        /// <summary>The saved widths without this model's columns, so a reset sticks.</summary>
        public static string ForgetWidths(string oldText, ICollection<string> known)
        {
            if (string.IsNullOrEmpty(oldText)) return "";
            var keep = new List<string>();
            foreach (string part in oldText.Split(';'))
            {
                int at = part.LastIndexOf(':');
                if (at < 0) continue;
                if (!known.Contains(part.Substring(0, at))) keep.Add(part);
            }
            return string.Join(";", keep);
        }

        /// <summary>A column wide enough for its longest value or its heading, between a floor and a ceiling.</summary>
        public static double FitWidth(IEnumerable<double> widths, double heading, double cellPad, double headPad, double floor, double ceiling)
        {
            double longest = 0;
            foreach (double w in widths) longest = Math.Max(longest, w);
            double wanted = Math.Max(longest + cellPad, heading + headPad);
            return Math.Round(Math.Max(floor, Math.Min(ceiling, wanted)), MidpointRounding.AwayFromZero);
        }

        // ------------------------------------------------------------------ debug log

        /// <summary>Which build wrote a log or an error file.</summary>
        public static string BuildInfo()
        {
            try
            {
                System.Reflection.Assembly asm = typeof(VtmSettings).Assembly;
                string path = asm.Location;
                string written = File.Exists(path) ? File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "?";
                return "View Template Manager v" + VtmCore.Version + ", add-in " + asm.GetName().Version + ", DLL " + path + " (" + written + ")";
            }
            catch (Exception)
            {
                return "View Template Manager v" + VtmCore.Version;
            }
        }

        private static bool headerWritten;

        /// <summary>Appends one line to view_template_manager_debug.txt; the first line of a session says which build wrote it.</summary>
        public static void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(Dir());
                var sb = new StringBuilder();
                if (!headerWritten)
                {
                    headerWritten = true;
                    // keep the file short: start again when it has grown past 1 MB
                    try
                    {
                        var info = new FileInfo(DebugPath());
                        if (info.Exists && info.Length > 1024 * 1024) info.Delete();
                    }
                    catch (Exception)
                    {
                    }
                    sb.Append("---- ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("  ")
                      .Append(BuildInfo()).Append('\n');
                }
                sb.Append(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append(' ').Append(text).Append('\n');
                File.AppendAllText(DebugPath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
