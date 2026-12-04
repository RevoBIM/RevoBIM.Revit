using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.AutoRevCloud
{
    /// <summary>
    /// Auto RevCloud: version, defaults and the small text helpers. Nothing here touches Revit.
    /// The C# tool is version 3: the pyRevit tool (2.13.0) reworked around one automatic comparison
    /// instead of a page of matching options.
    /// </summary>
    public static class ArcCore
    {
        public const string Version = "3.0.0";
        public const string ToolName = "Auto RevCloud";
        public const double MmPerFt = 304.8;

        /// <summary>
        /// The categories a change has to touch to be worth clouding: MEP services with the fittings and
        /// accessories that move with them, then Lines and Detail Items so a drafted schematic has something
        /// to compare.
        /// </summary>
        public static readonly string[] DefaultCategories =
        {
            "Pipes", "Pipe Fittings", "Pipe Accessories", "Pipe Insulations",
            "Flex Pipes", "Plumbing Fixtures", "Sprinklers",
            "Ducts", "Duct Fittings", "Duct Accessories", "Duct Insulations",
            "Duct Linings", "Flex Ducts", "Air Terminals",
            "Mechanical Equipment", "Mechanical Control Devices",
            "Cable Trays", "Cable Tray Fittings",
            "Conduits", "Conduit Fittings",
            "Electrical Equipment", "Electrical Fixtures",
            "Lighting Devices", "Lighting Fixtures",
            "Data Devices", "Fire Alarm Devices", "Communication Devices",
            "Security Devices", "Nurse Call Devices", "Telephone Devices",
            "Wires", "Electrical Circuits",
            "Generic Models", "Specialty Equipment",
            "Lines", "Detail Items",
        };

        /// <summary>The parameters compared when "parameter changes" is ticked. Editable in the settings file.</summary>
        public static readonly string[] DefaultParams =
        {
            "Reference Level", "Offset", "Middle Elevation",
            "System Type", "System Name", "System Classification",
            "Diameter", "Width", "Height", "Size",
            "Comments", "Mark",
        };

        /// <summary>Names from a settings value or a typed list: split on newlines, pipes and commas, blanks and repeats dropped.</summary>
        public static List<string> ParseList(string text)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in (text ?? "").Split(new[] { '\r', '\n', '|', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.Trim();
                if (name.Length == 0 || !seen.Add(name)) continue;
                result.Add(name);
            }
            return result;
        }

        public static string Plural(int count, string one, string many)
        {
            return count == 1 ? one : many;
        }

        /// <summary>"M-2" before "M-10": runs of digits compare as numbers, the rest without case.</summary>
        public static int NaturalCompare(string a, string b)
        {
            a = a ?? "";
            b = b ?? "";
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    string na = a.Substring(si, i - si).TrimStart('0');
                    string nb = b.Substring(sj, j - sj).TrimStart('0');
                    if (na.Length != nb.Length) return na.Length < nb.Length ? -1 : 1;
                    int cmp = string.CompareOrdinal(na, nb);
                    if (cmp != 0) return cmp;
                    continue;
                }
                char ca = char.ToLowerInvariant(a[i]), cb = char.ToLowerInvariant(b[j]);
                if (ca != cb) return ca < cb ? -1 : 1;
                i++;
                j++;
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }

        /// <summary>Type and message: Revit's own message is often "A managed exception was thrown", and the type says more.</summary>
        public static string DescribeException(Exception err)
        {
            if (err == null) return "";
            string message = (err.Message ?? "").Trim();
            return message.Length == 0 ? err.GetType().Name : err.GetType().Name + ": " + message;
        }

        /// <summary>Identical lines folded into one with a count, order kept.</summary>
        public static List<string> Collapse(IEnumerable<string> lines)
        {
            var order = new List<string>();
            var counts = new Dictionary<string, int>();
            foreach (string line in lines)
            {
                int n;
                if (counts.TryGetValue(line, out n)) counts[line] = n + 1;
                else
                {
                    counts[line] = 1;
                    order.Add(line);
                }
            }
            return order.Select(l => counts[l] > 1 ? l + "  (x" + counts[l] + ")" : l).ToList();
        }

        public static string Mm(double feet)
        {
            return (feet * MmPerFt).ToString("0.#", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// %APPDATA%\RevoBIM\auto_revcloud.txt, key=value, shared with the pyRevit tool. Keys this version does not
    /// know (the pyRevit tool's matching options, its settings_version) are kept as they were found, so the two
    /// versions do not strip each other's settings.
    /// </summary>
    public static class ArcSettings
    {
        private static readonly string[][] Defaults =
        {
            new[] { "theme", "follow" },                 // follow | dark | light (pyRevit wrote auto: read as follow)
            new[] { "move_tol_mm", "1" },                // model mm a move or a size change may go unnoticed
            new[] { "rotate_tol_deg", "0.5" },
            new[] { "cloud_removed", "1" },
            new[] { "check_params", "1" },
            new[] { "compare_params", string.Join("|", ArcCore.DefaultParams) },
            new[] { "only_visible", "0" },               // skip a move or resize that does not show in the view
            new[] { "visible_tol_mm", "0.5" },           // paper mm
            new[] { "write_comments", "1" },
            new[] { "comment_items", "4" },
            new[] { "merge_mm", "8" },                   // paper mm; changes closer than this share a cloud
            new[] { "offset_mm", "10" },                 // paper mm of clearance round a change
            new[] { "max_clouds", "250" },
            new[] { "cloud_arc_side", "out" },           // out | in
            new[] { "deep_check_limit", "2000" },        // shape checks per view
            new[] { "compare_categories", string.Join("|", ArcCore.DefaultCategories) },
            new[] { "last_link", "" },
        };

        private static readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly List<KeyValuePair<string, string>> Foreign = new List<KeyValuePair<string, string>>();
        private static bool loaded;

        public static string Dir()
        {
            return RevoBuild.DataDir();
        }

        public static string FilePath()
        {
            return Path.Combine(Dir(), "auto_revcloud.txt");
        }

        public static string LogPath()
        {
            return Path.Combine(Dir(), "auto_revcloud.log");
        }

        public static string ErrorPath()
        {
            return Path.Combine(Dir(), "auto_revcloud_last_error.txt");
        }

        public static string BuildInfo()
        {
            return ArcCore.ToolName + " " + ArcCore.Version + " | " + RevoBuild.Info();
        }

        private static string DefaultOf(string key)
        {
            foreach (string[] pair in Defaults)
                if (pair[0] == key) return pair[1];
            return "";
        }

        public static void Load()
        {
            Values.Clear();
            Foreign.Clear();
            foreach (string[] pair in Defaults) Values[pair[0]] = pair[1];
            try
            {
                if (File.Exists(FilePath()))
                {
                    foreach (string raw in File.ReadAllLines(FilePath()))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                        if (Values.ContainsKey(key)) Values[key] = value;
                        else Foreign.Add(new KeyValuePair<string, string>(key, value));
                    }
                }
            }
            catch (Exception)
            {
            }
            // a category list nobody edited follows the defaults (the first pyRevit list had no Lines / Detail Items)
            List<string> cats = ArcCore.ParseList(Values["compare_categories"]);
            var older = ArcCore.DefaultCategories.Take(ArcCore.DefaultCategories.Length - 2).ToList();
            if (cats.Count == 0 || cats.SequenceEqual(older, StringComparer.OrdinalIgnoreCase))
                Values["compare_categories"] = DefaultOf("compare_categories");
            if (ArcCore.ParseList(Values["compare_params"]).Count == 0) Values["compare_params"] = DefaultOf("compare_params");
            loaded = true;
        }

        private static void Ensure()
        {
            if (!loaded) Load();
        }

        public static string Get(string key)
        {
            Ensure();
            string value;
            return Values.TryGetValue(key, out value) ? value : DefaultOf(key);
        }

        public static void Set(string key, string value)
        {
            Ensure();
            Values[key] = (value ?? "").Replace("\r", " ").Replace("\n", " ");
        }

        public static bool GetBool(string key)
        {
            string v = Get(key).Trim().ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        public static void SetBool(string key, bool value)
        {
            Set(key, value ? "1" : "0");
        }

        public static double GetDouble(string key)
        {
            double value;
            if (TryNumber(Get(key), out value)) return value;
            TryNumber(DefaultOf(key), out value);
            return value;
        }

        public static int GetInt(string key)
        {
            return (int)Math.Round(GetDouble(key));
        }

        /// <summary>A number as a person types it: a comma is taken as the decimal point.</summary>
        public static bool TryNumber(string text, out double value)
        {
            return double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                   && !double.IsNaN(value) && !double.IsInfinity(value);
        }

        public static List<string> Categories()
        {
            return ArcCore.ParseList(Get("compare_categories"));
        }

        public static void Save()
        {
            Ensure();
            try
            {
                Directory.CreateDirectory(Dir());
                var text = new StringBuilder();
                foreach (string[] pair in Defaults) text.Append(pair[0]).Append('=').Append(Values[pair[0]]).Append('\n');
                foreach (KeyValuePair<string, string> other in Foreign) text.Append(other.Key).Append('=').Append(other.Value).Append('\n');
                File.WriteAllText(FilePath(), text.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The settings on one line, for the log.</summary>
        public static string Dump()
        {
            Ensure();
            return string.Join(", ", Defaults.Where(p => p[0] != "compare_categories" && p[0] != "compare_params")
                                             .Select(p => p[0] + "=" + Values[p[0]]));
        }
    }

    /// <summary>
    /// %APPDATA%\RevoBIM\auto_revcloud.log. Written and closed line by line, so if Revit goes down mid-view the
    /// last line names the view and the stage it was in. Kept under about 1 MB.
    /// </summary>
    public static class ArcLog
    {
        private const long MaxBytes = 1024 * 1024;

        public static void Write(string text)
        {
            try
            {
                Directory.CreateDirectory(ArcSettings.Dir());
                File.AppendAllText(ArcSettings.LogPath(), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text + "\n",
                                   new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The line every session opens with: tool version and the add-in build that is loaded.</summary>
        public static void Session()
        {
            Trim();
            Write("==== " + ArcSettings.BuildInfo());
        }

        private static void Trim()
        {
            try
            {
                var file = new FileInfo(ArcSettings.LogPath());
                if (!file.Exists || file.Length < MaxBytes) return;
                string[] lines = File.ReadAllLines(file.FullName);
                File.WriteAllLines(file.FullName, lines.Skip(lines.Length / 2), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
