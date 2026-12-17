using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.SchematicBuilder
{
    /// <summary>One schematic type (a tab). Kind: "lv" (circuits), "duct" or "pipe" (system networks).</summary>
    public sealed class SbTab
    {
        public string Key, Label, Prefix, Kind, Systems;
    }

    /// <summary>The key=value settings file, %APPDATA%\RevoBIM\schematic_builder.txt, shared with the pyRevit tool.</summary>
    public sealed class SbSettings
    {
        public readonly Dictionary<string, string> Data = new Dictionary<string, string>(StringComparer.Ordinal);

        public string Get(string key, string fallback = "")
        {
            string value;
            return Data.TryGetValue(key, out value) ? value ?? "" : fallback;
        }

        public void Set(string key, string value)
        {
            Data[key] = value ?? "";
        }

        public bool On(string key, bool fallback = true)
        {
            string value = Get(key, fallback ? "1" : "0");
            return value != "0";
        }

        public double Num(string key, double fallback)
        {
            return SbLogic.ToDouble(Get(key), fallback);
        }

        public SbSettings Clone()
        {
            var copy = new SbSettings();
            foreach (KeyValuePair<string, string> pair in Data) copy.Data[pair.Key] = pair.Value;
            return copy;
        }
    }

    /// <summary>
    /// Schematic Builder: everything that touches neither WPF nor Revit. Port of sb_logic.py (3.4.0): settings and their
    /// row encodings, level abbreviations, view naming, and the paper layout of the level lines and room clusters.
    /// All layout arithmetic is in PAPER millimetres; the caller converts with the view scale.
    /// </summary>
    public static class SbLogic
    {
        public const string Version = "4.0.0";
        public const string ToolName = "Schematic Builder";
        public const int SettingsVersion = 3;

        public static readonly SbTab[] Tabs =
        {
            new SbTab { Key = "ventilation", Label = "Ventilation", Prefix = "SCH_M_Ventilation Schematic", Kind = "duct", Systems = "" },
            new SbTab { Key = "lv", Label = "LV", Prefix = "SCH_E_LV Schematic", Kind = "lv", Systems = "" },
            new SbTab { Key = "drainage", Label = "Drainage", Prefix = "SCH_P_Drainage Schematic", Kind = "pipe",
                        Systems = "sanitary, soil, waste, foul, drain, vent, -rain, -storm" },
            new SbTab { Key = "rainwater", Label = "Rainwater", Prefix = "SCH_P_Rainwater Schematic", Kind = "pipe",
                        Systems = "rain, storm, surface water" },
            new SbTab { Key = "water", Label = "Water Services", Prefix = "SCH_P_Water Service Schematic", Kind = "pipe",
                        Systems = "domestic, cold water, hot water, mains, potable, boosted" },
        };

        public static SbTab Tab(string key)
        {
            foreach (SbTab tab in Tabs) if (tab.Key == key) return tab;
            return null;
        }

        public static readonly Dictionary<string, double[]> Sheets = new Dictionary<string, double[]>
        {
            { "A0", new[] { 1189.0, 841.0 } }, { "A1", new[] { 841.0, 594.0 } },
            { "A2", new[] { 594.0, 420.0 } }, { "A3", new[] { 420.0, 297.0 } },
        };

        public static readonly string[] LevelLabelFormats = { "{name}", "{abbr}", "{abbr} - {name}", "{name} ({abbr})" };

        // ------------------------------------------------------------------ text and numbers

        public static double ToDouble(string text, double fallback)
        {
            double value;
            return double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        public static int ToInt(string text, int fallback)
        {
            double value;
            if (!double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return fallback;
            return (int)value;
        }

        public static string Num(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------ settings

        public static string SettingsDir() { return RevoBuild.DataDir(); }
        public static string SettingsFile() { return Path.Combine(SettingsDir(), "schematic_builder.txt"); }
        public static string LogFile() { return Path.Combine(SettingsDir(), "schematic_builder.log"); }
        public static string ErrorFile() { return Path.Combine(SettingsDir(), "sb_last_error.txt"); }

        private static Dictionary<string, string> defaults;

        public static Dictionary<string, string> Defaults()
        {
            if (defaults != null) return defaults;
            var d = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "settings_version", SettingsVersion.ToString(CultureInfo.InvariantCulture) },
                { "theme", "follow" },
                { "active_tab", "ventilation" },
                { "scale", "1" },
                { "sheet_size", "A1" },
                { "margin_mm", "20" },
                { "open_view", "1" },
                { "show_results", "issues" },          // issues | always | never
                { "level_line_style", "" },
                { "room_line_style", "" },
                { "level_text_type", "" },
                { "room_text_type", "" },
                { "room_source", "room" },             // room | element
                { "room_name_param", "Name" },
                { "room_element_param", "" },
                { "level_label", "{name}" },
                { "levels", "" },                      // name=>abbr=>1|...
                { "room_offset_mm", "10" },
                { "room_text_dx_mm", "3" },
                { "room_text_dy_mm", "3" },
                { "item_gap_mm", "5" },
                { "room_gap_mm", "15" },
                { "level_clear_mm", "8" },
                { "text_gap_mm", "2" },
                { "transfer", "BGL_Instance Mark=>BGL_Instance Mark|Mark=>Mark|Type Mark=>Type Mark" },
                { "link_param", "BGL_Linked Element ID" },
                { "lv_panels_only", "1" },
                { "lv_line_gap_mm", "18" },
                { "lv_jog_mm", "6" },
                { "lv_jog_step_mm", "4" },
                { "lv_lane_clear_mm", "4" },
                { "lv_level_clear_mm", "30" },
                { "lv_circuit_line_style", "" },
                { "lv_row_gap_mm", "28" },
                { "lv_main_panel", "" },
                { "lv_stretch_main", "1" },
                { "lv_stretch_over_mm", "9" },
                { "templates", "" },
                { "active_template", "" },
                { "assignments", "" },
                // ---- 4.0.0: what the model's own connectivity adds to the drawing
                { "lv_scope", "all" },                 // all | downstream (of the Main LV board)
                { "lv_feeder_label", "{number}, {rating}, {wire}" },
                { "line_text_type", "" },              // feeder and riser labels; the room text type when blank
                { "net_label", "{abbr}, {system}" },
                { "net_riser_gap_mm", "8" },
                { "net_stub_gap_mm", "4" },
                { "net_jog_mm", "5" },
                { "net_jog_step_mm", "3" },
            };
            foreach (SbTab tab in Tabs)
            {
                d["name_" + tab.Key] = tab.Prefix;
                d["browser_" + tab.Key] = "";
                d["equipment_" + tab.Key] = "";
                if (tab.Kind == "lv") continue;
                d["connect_" + tab.Key] = "1";
                d["systems_" + tab.Key] = tab.Systems;
                d["net_line_style_" + tab.Key] = "";
            }
            defaults = d;
            return d;
        }

        // settings version -> keys reset to default when a file older than it is read
        private static readonly Dictionary<int, string[]> Migrations = new Dictionary<int, string[]>
        {
            { 2, Array.Empty<string>() },
            { 3, new[] { "theme" } },
        };

        public static SbSettings LoadSettings(string path = null)
        {
            path = path ?? SettingsFile();
            var stored = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(path))
                {
                    foreach (string raw in File.ReadAllText(path, Encoding.UTF8).Replace("\r", "").Split('\n'))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                        int at = line.IndexOf('=');
                        if (at < 0) continue;
                        stored[line.Substring(0, at).Trim()] = line.Substring(at + 1).Trim();
                    }
                }
            }
            catch (Exception)
            {
                stored.Clear();
            }
            string versionText;
            int fileVersion = ToInt(stored.TryGetValue("settings_version", out versionText) ? versionText : "", 1);
            foreach (int version in Migrations.Keys.OrderBy(v => v))
            {
                if (fileVersion >= version) continue;
                foreach (string key in Migrations[version]) stored.Remove(key);
            }
            var settings = new SbSettings();
            foreach (KeyValuePair<string, string> pair in Defaults())
            {
                string value;
                settings.Data[pair.Key] = stored.TryGetValue(pair.Key, out value) ? value : pair.Value;
            }
            settings.Data["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
            return settings;
        }

        public static bool SaveSettings(SbSettings settings, string path = null)
        {
            path = path ?? SettingsFile();
            var lines = new List<string> { "# RevoBIM - Schematic Builder settings" };
            foreach (string key in settings.Data.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (!Defaults().ContainsKey(key)) continue;
                lines.Add(key + "=" + (settings.Data[key] ?? "").Replace("\r", "").Replace("\n", " "));
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(SettingsDir());
                File.AppendAllText(LogFile(), "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "] " + message + "\n",
                    new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Writes the failure beside the settings file, with the build it happened in; returns the text.</summary>
        public static string WriteError(string stage, string detail)
        {
            string body = ToolName + " v" + Version + "\n" + RevoBuild.Info() + "\nstage: " + stage + "\n" +
                          DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + "\n" + detail;
            try
            {
                Directory.CreateDirectory(SettingsDir());
                File.WriteAllText(ErrorFile(), body, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            string last = (detail ?? "").Trim().Split('\n').LastOrDefault() ?? "?";
            Log("ERROR in " + stage + ": " + last.Trim());
            return body;
        }

        // ------------------------------------------------------------------ row encoding (rows by | , fields by =>)

        public const string Rec = "|";
        public const string Fld = "=>";
        public const string Sub = ";;";      // between the family::type pairs inside one field
        public const string Pair = "::";     // between a family and its type

        /// <summary>Scrubs the record and field separators only: an already encoded pair list is passed through here.</summary>
        public static string CleanField(string value)
        {
            return (value ?? "").Replace(Rec, " ").Replace(Fld, "-").Trim();
        }

        public static string CleanName(string value)
        {
            return CleanField(value).Replace(Sub, " ").Replace(Pair, " ").Trim();
        }

        public static string EncodeRows(IEnumerable<string[]> rows)
        {
            return string.Join(Rec, rows.Select(row => string.Join(Fld, row.Select(CleanField))));
        }

        public static List<string[]> DecodeRows(string text, int width)
        {
            var rows = new List<string[]>();
            foreach (string record in (text ?? "").Split(new[] { Rec }, StringSplitOptions.None))
            {
                if (record.Trim().Length == 0) continue;
                string[] fields = record.Split(new[] { Fld }, StringSplitOptions.None);
                var row = new string[width];
                for (int i = 0; i < width; i++) row[i] = i < fields.Length ? fields[i].Trim() : "";
                rows.Add(row);
            }
            return rows;
        }

        public static string EncodePairs(IEnumerable<KeyValuePair<string, string>> pairs)
        {
            var parts = new List<string>();
            foreach (KeyValuePair<string, string> pair in pairs)
            {
                string family = CleanName(pair.Key);
                if (family.Length == 0) continue;
                string type = CleanName(pair.Value);
                parts.Add(family + Pair + (type.Length > 0 ? type : "*"));
            }
            return string.Join(Sub, parts);
        }

        public static List<KeyValuePair<string, string>> DecodePairs(string text)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (string raw in (text ?? "").Split(new[] { Sub }, StringSplitOptions.None))
            {
                string chunk = raw.Trim();
                if (chunk.Length == 0) continue;
                string family = chunk, type = "*";
                int at = chunk.IndexOf(Pair, StringComparison.Ordinal);
                if (at >= 0)
                {
                    family = chunk.Substring(0, at);
                    type = chunk.Substring(at + Pair.Length);
                }
                family = family.Trim();
                type = type.Trim();
                if (family.Length > 0) pairs.Add(new KeyValuePair<string, string>(family, type.Length > 0 ? type : "*"));
            }
            return pairs;
        }

        /// <summary>Elements whose room parameter reads the same share one room box.</summary>
        public static string RoomKeyOf(string text)
        {
            string key = (text ?? "").Trim();
            return key.Length > 0 ? key.ToLowerInvariant() : null;
        }

        // an equipment row is [equipment, families, (legacy type), detail_family, detail_type, transfer, stretch]
        public const int RowWidth = 7;
        public const string TransferNone = "*none*";
        public const string TemplateMark = "@";

        public static readonly string[] Tokens =
        {
            "{level}", "{level_abbr}", "{room}", "{mark}", "{type_mark}", "{equipment}", "{family}", "{type}",
            // LV: the circuit feeding the board.  Duct and pipe: the systems the item is drawn on.
            "{panel}", "{supply_from}", "{circuit}", "{rating}", "{wire}", "{load}", "{systems}",
        };

        /// <summary>The model families of an equipment row (a 2.0.0 row held one family in field 1 and its type in field 2).</summary>
        public static List<KeyValuePair<string, string>> RowFamilies(string[] row)
        {
            string field = row.Length > 1 ? row[1] ?? "" : "";
            if (field.Contains(Sub) || field.Contains(Pair)) return DecodePairs(field);
            string family = field.Trim();
            var list = new List<KeyValuePair<string, string>>();
            if (family.Length == 0) return list;
            string type = row.Length > 2 ? (row[2] ?? "").Trim() : "";
            list.Add(new KeyValuePair<string, string>(family, type.Length > 0 ? type : "*"));
            return list;
        }

        public static string PairText(string family, string type)
        {
            if (string.IsNullOrEmpty(family)) return "";
            if (string.IsNullOrEmpty(type) || type == "*") return family + " : (all types)";
            return family + " : " + type;
        }

        public static string PairsText(List<KeyValuePair<string, string>> pairs)
        {
            if (pairs.Count == 0) return "";
            if (pairs.Count == 1) return PairText(pairs[0].Key, pairs[0].Value);
            var names = new List<string>();
            foreach (KeyValuePair<string, string> pair in pairs) if (!names.Contains(pair.Key)) names.Add(pair.Key);
            string shown = string.Join(", ", names.Take(3));
            if (names.Count > 3) shown += ", +" + (names.Count - 3) + " more";
            return pairs.Count + " selected: " + shown;
        }

        // ------------------------------------------------------------------ parameter templates

        public sealed class Template
        {
            public string Name;
            public List<KeyValuePair<string, string>> Pairs = new List<KeyValuePair<string, string>>();
        }

        public static List<Template> DecodeTemplates(string text)
        {
            var list = new List<Template>();
            foreach (string[] row in DecodeRows(text, 2))
                if (row[0].Length > 0) list.Add(new Template { Name = row[0], Pairs = DecodePairs(row[1]) });
            return list;
        }

        public static string EncodeTemplates(IEnumerable<Template> templates)
        {
            var rows = new List<string[]>();
            foreach (Template template in templates)
            {
                string name = CleanName(template.Name);
                if (name.Length > 0) rows.Add(new[] { name, EncodePairs(template.Pairs) });
            }
            return EncodeRows(rows);
        }

        public static List<Template> UpsertTemplate(List<Template> templates, string name, List<KeyValuePair<string, string>> pairs)
        {
            name = CleanName(name);
            var list = new List<Template>();
            bool replaced = false;
            foreach (Template existing in templates)
            {
                if (existing.Name == name)
                {
                    list.Add(new Template { Name = name, Pairs = pairs.ToList() });
                    replaced = true;
                }
                else list.Add(existing);
            }
            if (!replaced) list.Add(new Template { Name = name, Pairs = pairs.ToList() });
            return list;
        }

        public static List<KeyValuePair<string, string>> TemplatePairs(List<Template> templates, string name)
        {
            foreach (Template template in templates ?? new List<Template>()) if (template.Name == name) return template.Pairs.ToList();
            return new List<KeyValuePair<string, string>>();
        }

        /// <summary>{detail id: template name} for one project.</summary>
        public static Dictionary<long, string> DecodeAssignments(string text, string project)
        {
            var map = new Dictionary<long, string>();
            foreach (string[] row in DecodeRows(text, 2))
            {
                if (row[0] != CleanName(project)) continue;
                foreach (KeyValuePair<string, string> pair in DecodePairs(row[1]))
                {
                    long id;
                    if (long.TryParse(pair.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) map[id] = pair.Value;
                }
            }
            return map;
        }

        /// <summary>Puts this project's assignments back, leaving other projects alone.</summary>
        public static string EncodeAssignments(string text, string project, Dictionary<long, string> mapping)
        {
            project = CleanName(project);
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (long id in mapping.Keys.OrderBy(k => k))
            {
                string template = CleanName(mapping[id]);
                if (template.Length > 0) pairs.Add(new KeyValuePair<string, string>(id.ToString(CultureInfo.InvariantCulture), template));
            }
            var rows = new List<string[]>();
            bool replaced = false;
            foreach (string[] row in DecodeRows(text, 2))
            {
                if (row[0] == project)
                {
                    if (pairs.Count > 0) rows.Add(new[] { row[0], EncodePairs(pairs) });
                    replaced = true;
                }
                else rows.Add(row);
            }
            if (!replaced && pairs.Count > 0) rows.Add(new[] { project, EncodePairs(pairs) });
            return EncodeRows(rows);
        }

        public sealed class Batch
        {
            public string Template;
            public List<KeyValuePair<string, string>> Pairs;
            public List<long> DetailIds = new List<long>();
        }

        /// <summary>Groups the ticked detail items by the template assigned to them; one with none falls back to the one on screen.</summary>
        public static List<Batch> BatchByTemplate(IEnumerable<long> detailIds, Dictionary<long, string> assignments, List<Template> templates,
            string fallback, out List<long> orphans)
        {
            var order = new List<Batch>();
            var grouped = new Dictionary<string, Batch>();
            orphans = new List<long>();
            foreach (long id in detailIds)
            {
                string name;
                if (!assignments.TryGetValue(id, out name) || string.IsNullOrEmpty(name)) name = fallback;
                List<KeyValuePair<string, string>> pairs = string.IsNullOrEmpty(name) ? new List<KeyValuePair<string, string>>() : TemplatePairs(templates, name);
                if (pairs.Count == 0)
                {
                    orphans.Add(id);
                    continue;
                }
                Batch batch;
                if (!grouped.TryGetValue(name, out batch))
                {
                    batch = new Batch { Template = name, Pairs = pairs };
                    grouped[name] = batch;
                    order.Add(batch);
                }
                batch.DetailIds.Add(id);
            }
            return order;
        }

        /// <summary>Every word typed has to appear somewhere in the entry; empty text matches everything.</summary>
        public static bool KeywordMatch(string item, string text)
        {
            string hay = (item ?? "").ToLowerInvariant();
            foreach (string word in (text ?? "").ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                if (hay.IndexOf(word, StringComparison.Ordinal) < 0) return false;
            return true;
        }

        public static string RowTransferMode(string[] row)
        {
            string field = row.Length > 5 ? (row[5] ?? "").Trim() : "";
            if (field.Length == 0) return "inherit";
            if (field == TransferNone) return "none";
            if (field.StartsWith(TemplateMark, StringComparison.Ordinal)) return "template";
            return "custom";
        }

        public static string RowTemplateName(string[] row)
        {
            string field = row.Length > 5 ? (row[5] ?? "").Trim() : "";
            return field.StartsWith(TemplateMark, StringComparison.Ordinal) ? field.Substring(TemplateMark.Length) : "";
        }

        public static string EncodeRowTemplate(string name)
        {
            name = CleanName(name);
            return name.Length > 0 ? TemplateMark + name : "";
        }

        public static string RowStretchParam(string[] row)
        {
            return row.Length > 6 ? (row[6] ?? "").Trim() : "";
        }

        /// <summary>What this equipment row actually writes onto its detail items.</summary>
        public static List<KeyValuePair<string, string>> EffectiveTransfer(string[] row, List<KeyValuePair<string, string>> shared, List<Template> templates)
        {
            switch (RowTransferMode(row))
            {
                case "none": return new List<KeyValuePair<string, string>>();
                case "custom": return DecodePairs(row[5]);
                case "template": return TemplatePairs(templates, RowTemplateName(row));
                default: return shared.ToList();
            }
        }

        public static string TransferSummary(string[] row, int sharedCount, List<Template> templates)
        {
            switch (RowTransferMode(row))
            {
                case "none": return "none - skipped";
                case "template":
                    string name = RowTemplateName(row);
                    int count = TemplatePairs(templates, name).Count;
                    return count > 0 ? name + " (" + count + ")" : name + " - missing";
                case "custom": return DecodePairs(row[5]).Count + " of its own";
                default: return "shared (" + sharedCount + ")";
            }
        }

        /// <summary>The element id stored in a link parameter, or null if it is not one.</summary>
        public static long? LinkIdOf(string text)
        {
            double value;
            if (!double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return null;
            long id = (long)value;
            return id > 0 ? id : (long?)null;
        }

        /// <summary>'src=>dst|src=>dst' or one pair per line.</summary>
        public static List<KeyValuePair<string, string>> ParseTransfer(string text)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (string chunk in (text ?? "").Replace("\r", "").Replace("\n", Rec).Split(new[] { Rec }, StringSplitOptions.None))
            {
                int at = chunk.IndexOf(Fld, StringComparison.Ordinal);
                if (at < 0) continue;
                string src = chunk.Substring(0, at).Trim(), dst = chunk.Substring(at + Fld.Length).Trim();
                if (src.Length > 0 && dst.Length > 0) pairs.Add(new KeyValuePair<string, string>(src, dst));
            }
            return pairs;
        }

        /// <summary>
        /// A drawn label from a template of comma separated parts, each holding {tokens}. A part whose tokens all come
        /// back empty is left out, so "{number}, {rating}, {wire}" reads "L1  63 A" on a circuit with no wire size.
        /// </summary>
        public static string FormatLabel(string template, Func<string, string> resolve)
        {
            var parts = new List<string>();
            foreach (string raw in (template ?? "").Split(','))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                bool hadToken = false, anyValue = false;
                string text = Regex.Replace(part, @"\{([^{}]+)\}", m =>
                {
                    hadToken = true;
                    string value = (resolve(m.Groups[1].Value.Trim()) ?? "").Trim();
                    if (value.Length > 0) anyValue = true;
                    return value;
                }).Trim();
                if (text.Length == 0 || (hadToken && !anyValue)) continue;
                parts.Add(text);
            }
            return string.Join("  ", parts);
        }

        /// <summary>
        /// Whether a system is one this tab draws. Keywords are comma separated and matched anywhere in the system's
        /// name, type, classification and abbreviation; one starting with - rules a system out. No keywords: every system.
        /// </summary>
        public static bool SystemMatches(string keywords, string haystack)
        {
            string hay = (haystack ?? "").ToLowerInvariant();
            bool anyPositive = false, hit = false;
            foreach (string raw in (keywords ?? "").Split(','))
            {
                string word = raw.Trim().ToLowerInvariant();
                if (word.Length == 0) continue;
                if (word.StartsWith("-", StringComparison.Ordinal))
                {
                    word = word.Substring(1).Trim();
                    if (word.Length > 0 && hay.IndexOf(word, StringComparison.Ordinal) >= 0) return false;
                    continue;
                }
                anyPositive = true;
                if (hay.IndexOf(word, StringComparison.Ordinal) >= 0) hit = true;
            }
            return !anyPositive || hit;
        }

        // ------------------------------------------------------------------ levels

        /// <summary>'Level 02' -> 'L02', 'Ground Floor' -> 'GF', 'Roof' -> 'RO', 'Basement 1' -> 'B1'.</summary>
        public static string Abbreviate(string name)
        {
            var letters = new List<string>();
            var digits = new List<string>();
            foreach (Match m in Regex.Matches(name ?? "", @"[A-Za-z]+|\d+"))
            {
                if (char.IsDigit(m.Value[0])) digits.Add(m.Value);
                else letters.Add(m.Value);
            }
            string head;
            if (letters.Count >= 2) head = string.Concat(letters.Select(w => char.ToUpperInvariant(w[0]).ToString()));
            else if (letters.Count == 1)
                head = digits.Count > 0 ? char.ToUpperInvariant(letters[0][0]).ToString()
                    : letters[0].Substring(0, Math.Min(2, letters[0].Length)).ToUpperInvariant();
            else head = "";
            return head + string.Concat(digits);
        }

        public sealed class LevelRow
        {
            public string Name, Abbr;
            public bool Include;
        }

        /// <summary>The saved level table merged with the levels actually in the model, in the model's order.</summary>
        public static List<LevelRow> LevelRows(SbSettings settings, IEnumerable<string> levelNames)
        {
            var saved = new Dictionary<string, string[]>();
            foreach (string[] row in DecodeRows(settings.Get("levels"), 3)) saved[row[0]] = row;
            var rows = new List<LevelRow>();
            foreach (string name in levelNames)
            {
                string[] row;
                string abbr = "";
                bool include = true;
                if (saved.TryGetValue(name, out row))
                {
                    abbr = row[1];
                    include = row[2] != "0";
                }
                if (abbr.Length == 0) abbr = Abbreviate(name);
                rows.Add(new LevelRow { Name = name, Abbr = abbr, Include = include });
            }
            return rows;
        }

        public static string FormatLevelLabel(string format, string name, string abbr)
        {
            string text = string.IsNullOrEmpty(format) ? "{name}" : format;
            return text.Replace("{name}", name ?? "").Replace("{abbr}", abbr ?? "");
        }

        // ------------------------------------------------------------------ naming

        public static string NextViewName(string prefix, IEnumerable<string> existing)
        {
            var used = new HashSet<string>(existing.Select(n => (n ?? "").Trim().ToLowerInvariant()));
            prefix = (prefix ?? "").Trim();
            if (prefix.Length == 0) prefix = "Schematic";
            for (int index = 1; ; index++)
            {
                string candidate = prefix + " " + index;
                if (!used.Contains(candidate.ToLowerInvariant())) return candidate;
            }
        }

        /// <summary>Natural order: 'DB-2' before 'DB-10'.</summary>
        public sealed class NaturalComparer : IComparer<string>
        {
            public static readonly NaturalComparer Instance = new NaturalComparer();

            public int Compare(string a, string b)
            {
                string[] ca = Regex.Split(a ?? "", @"(\d+)").Where(c => c.Length > 0).ToArray();
                string[] cb = Regex.Split(b ?? "", @"(\d+)").Where(c => c.Length > 0).ToArray();
                for (int i = 0; i < Math.Min(ca.Length, cb.Length); i++)
                {
                    bool da = char.IsDigit(ca[i][0]), db = char.IsDigit(cb[i][0]);
                    if (da != db) return da ? 1 : -1;        // text sorts before a number, as (0, ..) < (1, ..)
                    int cmp;
                    if (da)
                    {
                        decimal na, nb;
                        decimal.TryParse(ca[i], NumberStyles.None, CultureInfo.InvariantCulture, out na);
                        decimal.TryParse(cb[i], NumberStyles.None, CultureInfo.InvariantCulture, out nb);
                        cmp = na.CompareTo(nb);
                    }
                    else cmp = string.CompareOrdinal(ca[i].ToLowerInvariant(), cb[i].ToLowerInvariant());
                    if (cmp != 0) return cmp;
                }
                return ca.Length.CompareTo(cb.Length);
            }
        }

        // ------------------------------------------------------------------ text metrics (estimates, paper mm)

        public static double TextWidth(string text, double sizeMm, double widthFactor = 1.0)
        {
            return (text ?? "").Length * sizeMm * 0.62 * widthFactor;
        }

        public static double TextHeight(double sizeMm)
        {
            return sizeMm * 1.35;
        }

        // ------------------------------------------------------------------ layout

        /// <summary>left, bottom, right, top of the drawing area on the sheet.</summary>
        public static double[] SheetFrame(string sheet, double marginMm)
        {
            double[] size;
            if (!Sheets.TryGetValue((sheet ?? "").ToUpperInvariant(), out size)) size = Sheets["A1"];
            return new[] { marginMm, marginMm, size[0] - marginMm, size[1] - marginMm };
        }

        public static SbParams LayoutParams(SbSettings s)
        {
            return new SbParams
            {
                Offset = s.Num("room_offset_mm", 10.0),
                ItemGap = s.Num("item_gap_mm", 5.0),
                RoomGap = s.Num("room_gap_mm", 15.0),
                LevelClear = s.Num("level_clear_mm", 8.0),
                TextGap = s.Num("text_gap_mm", 2.0),
                TextDx = s.Num("room_text_dx_mm", 3.0),
                TextDy = s.Num("room_text_dy_mm", 3.0),
            };
        }

        /// <summary>Rows of items no wider than maxW (an oversize single item is allowed a row of its own).</summary>
        public static List<List<SbItem>> PackRows(List<SbItem> items, double maxW, double gap)
        {
            var rows = new List<List<SbItem>> { new List<SbItem>() };
            double width = 0.0;
            foreach (SbItem item in items)
            {
                List<SbItem> last = rows[rows.Count - 1];
                if (last.Count > 0 && width + gap + item.W > maxW)
                {
                    last = new List<SbItem>();
                    rows.Add(last);
                    width = 0.0;
                }
                if (last.Count > 0) width += gap;
                last.Add(item);
                width += item.W;
            }
            return rows;
        }

        /// <summary>
        /// Sizes one room cluster. The room name sits in the top left corner of the box, set in by its own x and y
        /// offsets, and the equipment is centred in the room beneath it.
        /// </summary>
        public static SbBlock BlockForGroup(SbGroup group, double maxInnerW, SbParams p)
        {
            bool boxed = group.Key != null;
            double gap = p.ItemGap;
            double offset = boxed ? p.Offset : 0.0;
            double textDx = boxed ? p.TextDx : 0.0, textDy = boxed ? p.TextDy : 0.0;
            List<List<SbItem>> rows = PackRows(group.Items, Math.Max(maxInnerW, 1.0), gap);

            var laid = new List<KeyValuePair<List<SbItem>, double[]>>();
            double innerW = 0.0, y = 0.0;
            for (int index = 0; index < rows.Count; index++)
            {
                List<SbItem> row = rows[index];
                double rowH = row.Max(i => i.H);
                double rowW = row.Sum(i => i.W) + gap * (row.Count - 1);
                laid.Add(new KeyValuePair<List<SbItem>, double[]>(row, new[] { rowW, y }));
                innerW = Math.Max(innerW, rowW);
                y += rowH;
                if (index < rows.Count - 1) y += gap;
            }
            double innerH = y;
            double labelW = boxed ? group.LabelW : 0.0, labelH = boxed ? group.LabelH : 0.0;
            // the right hand edge keeps the room offset, so a long name widens the room
            double blockW = Math.Max(innerW + 2.0 * offset, labelW + textDx + offset);
            double blockH = innerH + offset;
            if (boxed) blockH += p.TextGap + labelH + textDy;
            else blockH += offset;

            var block = new SbBlock { W = blockW, H = blockH, Boxed = boxed, LabelX = textDx, LabelY = blockH - textDy };
            foreach (KeyValuePair<List<SbItem>, double[]> entry in laid)
            {
                double x = (blockW - entry.Value[0]) / 2.0;        // the equipment is centred in the room
                foreach (SbItem item in entry.Key)
                {
                    block.Rel[item.Id] = new[] { x, entry.Value[1] + offset };
                    x += item.W + gap;
                }
            }
            return block;
        }

        /// <summary>
        /// One level's room clusters along its line, wrapping into rows upwards when the sheet width runs out.
        /// Coordinates are relative to the level line (y = 0).
        /// </summary>
        public static SbBand LayoutBand(List<SbGroup> groups, double xStart, double right, SbParams p)
        {
            double maxInnerW = Math.Max(right - xStart - 2.0 * p.Offset, 10.0);
            double cursorX = xStart, cursorY = p.LevelClear, rowH = 0.0;
            var band = new SbBand { Rows = groups.Count > 0 ? 1 : 0, Right = xStart };
            foreach (SbGroup group in groups)
            {
                SbBlock block = BlockForGroup(group, maxInnerW, p);
                if (cursorX > xStart && cursorX + block.W > right)
                {
                    cursorX = xStart;
                    cursorY += rowH + p.RoomGap;
                    rowH = 0.0;
                    band.Rows++;
                }
                band.Add(group, block, cursorX, cursorY);
                cursorX += block.W + p.RoomGap;
                rowH = Math.Max(rowH, block.H);
            }
            return band;
        }

        /// <summary>How far the next level line has to sit above this one.</summary>
        public static double LevelPitch(double bandHeight, double labelHeight, SbParams p)
        {
            return Math.Max(bandHeight, labelHeight + p.TextGap) + p.RoomGap;
        }

        /// <summary>
        /// Level line heights from the space each level needs. Spare room is shared out evenly; a level that has wrapped
        /// into several rows pushes everything above it up.
        /// </summary>
        public static List<double> StackLevels(List<double> pitches, double[] frame, out double usedTop, out bool fits)
        {
            double bottom = frame[1], top = frame[3];
            var ys = new List<double>();
            if (pitches.Count == 0)
            {
                usedTop = bottom;
                fits = true;
                return ys;
            }
            double total = pitches.Sum(), available = top - bottom;
            double slack = available > total ? (available - total) / pitches.Count : 0.0;
            double y = bottom;
            foreach (double pitch in pitches)
            {
                ys.Add(y);
                y += pitch + slack;
            }
            usedTop = y;
            fits = y <= top + 0.001;
            return ys;
        }

        public static double LabelStart(List<SbLevelRow> levels, double left)
        {
            double widest = levels.Count > 0 ? levels.Max(l => l.LabelW) : 0.0;
            return left + Math.Max(widest + 10.0, 25.0);
        }

        /// <summary>The plain schematic: level lines, room clusters, no connections.</summary>
        public static SbLayout LayoutSchematic(List<SbLevelRow> levels, Dictionary<long, List<SbGroup>> groupsByLevel, double[] frame, SbParams p)
        {
            double left = frame[0], right = frame[2];
            double xStart = LabelStart(levels, left);
            var bands = new List<SbBand>();
            var pitches = new List<double>();
            foreach (SbLevelRow level in levels)
            {
                SbBand band = LayoutBand(GroupsOf(groupsByLevel, level.Key), xStart, right, p);
                bands.Add(band);
                pitches.Add(LevelPitch(band.Height, level.LabelH, p));
            }
            double usedTop;
            bool fits;
            List<double> ys = StackLevels(pitches, frame, out usedTop, out fits);
            var layout = new SbLayout { Height = usedTop - frame[1], Fits = fits, Right = right };
            for (int index = 0; index < levels.Count; index++) layout.AddBand(levels[index], bands[index], ys[index], left, right, p);
            return layout;
        }

        public static List<SbGroup> GroupsOf(Dictionary<long, List<SbGroup>> groupsByLevel, long key)
        {
            List<SbGroup> groups;
            return groupsByLevel.TryGetValue(key, out groups) ? groups : new List<SbGroup>();
        }

        public sealed class LayoutRecord
        {
            public long Id, LevelKey;
            public string RoomKey, RoomLabel = "", Sort = "";
            public double W, H;
        }

        /// <summary>{level: room clusters} sorted by room label then mark; unroomed items stand alone, no box each.</summary>
        public static Dictionary<long, List<SbGroup>> BuildGroups(List<LayoutRecord> records, double roomLabelSize, double roomWidthFactor)
        {
            var byLevel = new Dictionary<long, List<SbGroup>>();
            var index = new Dictionary<string, SbGroup>();
            foreach (LayoutRecord rec in records)
            {
                List<SbGroup> level;
                if (!byLevel.TryGetValue(rec.LevelKey, out level)) byLevel[rec.LevelKey] = level = new List<SbGroup>();
                string lookup = rec.LevelKey + "\n" + (rec.RoomKey ?? "\u0001");
                SbGroup group;
                if (!index.TryGetValue(lookup, out group))
                {
                    group = new SbGroup { Key = rec.RoomKey, Label = rec.RoomLabel ?? "" };
                    index[lookup] = group;
                    level.Add(group);
                }
                group.Items.Add(new SbItem { Id = rec.Id, W = rec.W, H = rec.H, Sort = rec.Sort ?? "" });
            }
            var result = new Dictionary<long, List<SbGroup>>();
            foreach (KeyValuePair<long, List<SbGroup>> entry in byLevel)
            {
                var groups = new List<SbGroup>();
                foreach (SbGroup group in entry.Value)
                {
                    group.Items = group.Items.OrderBy(i => i.Sort, NaturalComparer.Instance).ToList();
                    if (group.Key == null)
                    {
                        foreach (SbItem item in group.Items)
                        {
                            var single = new SbGroup { Key = null, Label = "" };
                            single.Items.Add(item);
                            groups.Add(single);
                        }
                    }
                    else
                    {
                        group.LabelW = TextWidth(group.Label, roomLabelSize, roomWidthFactor);
                        group.LabelH = TextHeight(roomLabelSize);
                        groups.Add(group);
                    }
                }
                result[entry.Key] = groups.OrderBy(g => g.Key == null ? 1 : 0)
                    .ThenBy(g => g.Label, NaturalComparer.Instance)
                    .ThenBy(g => g.Items[0].Sort, NaturalComparer.Instance).ToList();
            }
            return result;
        }
    }

    // ---------------------------------------------------------------------- layout data

    public sealed class SbItem
    {
        public long Id;
        public double W, H;
        public string Sort = "";
        /// <summary>The symbol's own width once W has been widened into a slot for its lines; negative until then.</summary>
        public double SymW = -1.0;
        public double SlotPad;
    }

    public sealed class SbGroup
    {
        public string Key;                  // null: no room, so no box
        public string Label = "";
        public List<SbItem> Items = new List<SbItem>();
        public double LabelW, LabelH;
    }

    public sealed class SbParams
    {
        public double Offset, ItemGap, RoomGap, LevelClear, TextGap, TextDx, TextDy;
        // lines between items: LV feeders, duct and pipe risers
        public double Gap, JogBase, JogStep, LaneClear, RowGap, RiserGap;

        public SbParams Clone()
        {
            return (SbParams)MemberwiseClone();
        }
    }

    public sealed class SbBlock
    {
        public double W, H, LabelX, LabelY;
        public bool Boxed;
        public readonly Dictionary<long, double[]> Rel = new Dictionary<long, double[]>();
    }

    public sealed class SbLevelRow
    {
        public long Key;
        public string Label;
        public double LabelW, LabelH;
    }

    public sealed class SbLabel
    {
        public double X, Y;
        public string Text;
    }

    /// <summary>One level's contents, relative to its line.</summary>
    public sealed class SbBand
    {
        public readonly Dictionary<long, double[]> Items = new Dictionary<long, double[]>();
        public readonly List<double[]> Boxes = new List<double[]>();
        public readonly List<SbLabel> Labels = new List<SbLabel>();
        public int Rows;
        public double Height, Right;

        public void Add(SbGroup group, SbBlock block, double x, double y)
        {
            foreach (KeyValuePair<long, double[]> rel in block.Rel) Items[rel.Key] = new[] { x + rel.Value[0], y + rel.Value[1] };
            if (block.Boxed)
            {
                Boxes.Add(new[] { x, y, x + block.W, y + block.H });
                Labels.Add(new SbLabel { X = x + block.LabelX, Y = y + block.LabelY, Text = group.Label });
            }
            Right = Math.Max(Right, x + block.W);
            Height = Math.Max(Height, y + block.H);
        }
    }

    public sealed class SbRoute
    {
        public string Label;
        public long Src, Dst;
        public object Tag;
        public List<double[]> Points = new List<double[]>();
    }

    /// <summary>The finished drawing in paper millimetres.</summary>
    public sealed class SbLayout
    {
        public readonly List<double[]> Lines = new List<double[]>();              // x0, y, x1
        public readonly List<SbLabel> LevelLabels = new List<SbLabel>();          // top left corner
        public readonly Dictionary<long, double[]> Items = new Dictionary<long, double[]>();
        public readonly List<double[]> Boxes = new List<double[]>();
        public readonly List<SbLabel> Labels = new List<SbLabel>();
        public readonly Dictionary<long, double> Ys = new Dictionary<long, double>();
        public readonly Dictionary<long, int> Rows = new Dictionary<long, int>();
        public double Height, Right;
        public bool Fits;
        // lines between items
        public readonly List<SbRoute> Routes = new List<SbRoute>();               // LV: one dog leg per circuit
        public readonly List<double[]> Segments = new List<double[]>();           // duct and pipe: x0, y0, x1, y1
        public readonly List<SbLabel> LineLabels = new List<SbLabel>();           // written upwards, beside a vertical line
        public readonly List<KeyValuePair<string, long>> Clashes = new List<KeyValuePair<string, long>>();
        public readonly Dictionary<long, double> Pads = new Dictionary<long, double>();
        public readonly Dictionary<long, double> Widths = new Dictionary<long, double>();
        public Dictionary<long, int> Depth = new Dictionary<long, int>();
        public int Risers;

        public void AddBand(SbLevelRow level, SbBand band, double y, double left, double right, SbParams p)
        {
            Ys[level.Key] = y;
            Rows[level.Key] = band.Rows;
            Lines.Add(new[] { left, y, right });
            LevelLabels.Add(new SbLabel { X = left, Y = y + p.TextGap + level.LabelH, Text = level.Label });
            foreach (KeyValuePair<long, double[]> item in band.Items) Items[item.Key] = new[] { item.Value[0], y + item.Value[1] };
            foreach (double[] box in band.Boxes) Boxes.Add(new[] { box[0], y + box[1], box[2], y + box[3] });
            foreach (SbLabel label in band.Labels) Labels.Add(new SbLabel { X = label.X, Y = y + label.Y, Text = label.Text });
        }
    }
}
