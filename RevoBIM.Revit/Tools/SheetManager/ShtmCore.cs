using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.SheetManager
{
    /// <summary>
    /// One sheet as the table sees it (shtm_model.read_sheets' record), or one line of the Duplicate preview (shtm_batch.build's
    /// record). Key is what every lookup uses: the element id as text for a sheet, "set:sheet id" for a preview line.
    /// </summary>
    public sealed class ShtmSheet
    {
        public string Key = "";
        public long Id;
        public string Number = "";
        public string Name = "";
        public bool Placeholder;
        public int Views;
        public Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
        public HashSet<string> ReadOnly = new HashSet<string>(StringComparer.Ordinal);
        // preview records only
        public string Status = "";
        public int Batch;

        public string Value(string column)
        {
            string value;
            return Values.TryGetValue(column ?? "", out value) ? value ?? "" : "";
        }
    }

    /// <summary>
    /// Version, settings and the naming rules (port of shtm_core.py). Nothing here touches the Revit API.
    /// </summary>
    public static class ShtmCore
    {
        /// <summary>The C# port of pyRevit Sheet Manager 1.10.0.</summary>
        public const string Version = "1.10.1";
        public const string ToolName = "Sheet Manager";
        public const string SettingsFile = "sheet_manager.txt";

        // ====================== settings ======================

        public const string SettingsVersion = "3";

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "settings_version", SettingsVersion },
            { "theme", "auto" },
            { "include_placeholders", "1" },
            { "only_in_sheet_list", "0" },
            { "columns", "" },
            { "grouping_parameters", "" },
            { "group_by", "" },
            { "group_by_sort", "1" },
            { "debug", "0" },
            { "table_sorts", "" },
            { "preview_sorts", "" },
            { "template_presets", "" },
            { "name_parameters", "BGL_Sheet Name 1|BGL_Sheet Name 2|BGL_Sheet Name 3" },
            { "name_delimiter", "[_]" },
            { "confirm_before_write", "1" },
            { "show_results", "needed" },
            { "dup_number_find", "" },
            { "dup_number_replace", "" },
            { "dup_number_prefix", "" },
            { "dup_name_find", "" },
            { "dup_name_replace", "" },
            { "dup_name_prefix", "" },
            { "dup_sheet_match_case", "0" },
            { "dup_write_name_params", "1" },
            { "dup_copy_sheet_params", "1" },
            { "dup_copy_titleblock_params", "1" },
            { "dup_copy_revisions", "0" },
            { "dup_view_find", "" },
            { "dup_view_replace", "" },
            { "dup_view_prefix", "" },
            { "dup_view_match_case", "0" },
            { "dup_with_detailing", "1" },
            { "dup_retain_room_names", "1" },
            { "dup_grid_extents", "1" },
            { "dup_parents", "1" },
            { "dup_all_dependents", "1" },
            { "dup_place_new_parent", "1" },
            { "dup_legends", "reuse" },
            { "dup_include_legends", "0" },
            { "dup_strip_annotation", "0" },
            { "dup_strip_lines", "0" },
            { "dup_tag_rooms", "0" },
            { "find_presets", "" },
            { "dup_schedules", "reuse" },
            { "dup_drafting", "duplicate" },
            { "dup_templates", "" },
        };

        /// <summary>The keys each settings version resets on load.</summary>
        private static readonly Dictionary<string, string[]> Migrations = new Dictionary<string, string[]>
        {
            { "2", new[] { "name_parameters" } },
        };

        /// <summary>Keys whose default changed from blank: an older file takes the new default only where its value is blank.</summary>
        private static readonly Dictionary<string, string[]> FillIfBlank = new Dictionary<string, string[]>
        {
            { "3", new[] { "name_parameters" } },
        };

        public static readonly string[] DefaultGrouping = { "BGL_Sheet Stage", "BGL_Sheet Discipline", "BGL_Sheet Series", "BGL_WIP_Tag" };

        public static readonly Dictionary<string, string[]> ModeChoices = new Dictionary<string, string[]>
        {
            { "dup_legends", new[] { "reuse", "duplicate" } },
            { "dup_schedules", new[] { "reuse", "duplicate" } },
            { "dup_drafting", new[] { "duplicate", "reuse" } },
        };

        public static readonly Dictionary<string, string> ModeLabels = new Dictionary<string, string>
        {
            { "reuse", "Place the same view on the new sheet" },
            { "duplicate", "Duplicate it" },
        };

        public static readonly string[] ResultChoices = { "needed", "always", "never" };

        public static readonly Dictionary<string, string> ResultLabels = new Dictionary<string, string>
        {
            { "needed", "Only if something needs a look" },
            { "always", "Always" },
            { "never", "Never" },
        };

        public static string SettingsFolder()
        {
            return RevoBuild.DataDir();
        }

        public static string SettingsPath()
        {
            return Path.Combine(SettingsFolder(), SettingsFile);
        }

        public static string Get(Dictionary<string, string> settings, string key, string fallback = "")
        {
            string value;
            if (settings != null && settings.TryGetValue(key, out value) && value != null) return value;
            return fallback;
        }

        /// <summary>Plain key=value text. A missing or damaged file falls back to the defaults key by key.</summary>
        public static Dictionary<string, string> LoadSettings(string path = null)
        {
            var values = new Dictionary<string, string>(Defaults, StringComparer.Ordinal);
            path = path ?? SettingsPath();
            var raw = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(path))
                {
                    string text = Encoding.UTF8.GetString(File.ReadAllBytes(path));
                    foreach (string rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                    {
                        string line = rawLine.Trim();
                        if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.IndexOf('=') < 0) continue;
                        int at = line.IndexOf('=');
                        raw[line.Substring(0, at).Trim()] = line.Substring(at + 1).Trim();
                    }
                }
            }
            catch (Exception)
            {
                return values;
            }
            string found;
            if (!raw.TryGetValue("settings_version", out found)) found = "0";
            var reset = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in Migrations.OrderBy(p => p.Key, StringComparer.Ordinal))
                if (ToInt(found) < ToInt(pair.Key))
                    foreach (string key in pair.Value) reset.Add(key);
            foreach (var pair in FillIfBlank.OrderBy(p => p.Key, StringComparer.Ordinal))
                if (ToInt(found) < ToInt(pair.Key))
                    foreach (string key in pair.Value)
                    {
                        string held;
                        raw.TryGetValue(key, out held);
                        if ((held ?? "").Trim(' ', '|').Length == 0) reset.Add(key);
                    }
            foreach (string key in values.Keys.ToList())
            {
                string held;
                if (raw.TryGetValue(key, out held) && !reset.Contains(key)) values[key] = held;
            }
            values["settings_version"] = SettingsVersion;
            return values;
        }

        public static string SaveSettings(Dictionary<string, string> values, string path = null)
        {
            path = path ?? SettingsPath();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
            }
            catch (Exception)
            {
            }
            var lines = new List<string> { "# RevoBIM Sheet Manager settings" };
            foreach (string key in values.Keys.OrderBy(k => k, StringComparer.Ordinal))
                lines.Add(key + "=" + values[key]);
            File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(string.Join("\n", lines) + "\n"));
            return path;
        }

        /// <summary>Saved, or quietly not - a settings write is never a reason to stop.</summary>
        public static void TrySave(Dictionary<string, string> values)
        {
            try
            {
                SaveSettings(values);
            }
            catch (Exception)
            {
            }
        }

        public static void ResetDuplicateOptions(Dictionary<string, string> values)
        {
            foreach (var pair in Defaults)
                if (pair.Key.StartsWith("dup_", StringComparison.Ordinal)) values[pair.Key] = pair.Value;
        }

        public static int ToInt(string text)
        {
            int value;
            return int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        public static bool AsBool(string value)
        {
            string v = (value ?? "").Trim().ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        public static string BoolText(bool value)
        {
            return value ? "1" : "0";
        }

        /// <summary>Pipe separated list, blanks dropped, order kept, duplicates dropped.</summary>
        public static List<string> SplitList(string text)
        {
            var output = new List<string>();
            foreach (string raw in (text ?? "").Split('|'))
            {
                string part = raw.Trim();
                if (part.Length > 0 && !output.Contains(part)) output.Add(part);
            }
            return output;
        }

        public static string JoinList(IEnumerable<string> items)
        {
            return string.Join("|", items.Where(i => (i ?? "").Trim().Length > 0).Select(i => i.Trim()));
        }

        /// <summary>'1 sheet', '3 sheets' - no '(s)'.</summary>
        public static string Plural(int count, string word, string many = null)
        {
            if (count == 1) return "1 " + word;
            return count + " " + (many ?? word + "s");
        }

        public static string SortsToText(IEnumerable<KeyValuePair<string, bool>> sorts)
        {
            var parts = new List<string>();
            foreach (var pair in sorts ?? Enumerable.Empty<KeyValuePair<string, bool>>())
                if (!string.IsNullOrEmpty(pair.Key)) parts.Add(pair.Key + ":" + (pair.Value ? "asc" : "desc"));
            return string.Join("|", parts);
        }

        /// <summary>Split on the LAST colon, because a parameter name can have one in it. A column no longer carried is dropped.</summary>
        public static List<KeyValuePair<string, bool>> SortsFromText(string text, ICollection<string> columns = null)
        {
            var output = new List<KeyValuePair<string, bool>>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in (text ?? "").Split('|'))
            {
                string part = raw.Trim();
                int at = part.LastIndexOf(':');
                if (at < 0) continue;
                string column = part.Substring(0, at).Trim();
                string direction = part.Substring(at + 1).Trim().ToLowerInvariant();
                if (column.Length == 0 || (direction != "asc" && direction != "desc") || seen.Contains(column)) continue;
                if (columns != null && !columns.Contains(column)) continue;
                seen.Add(column);
                output.Add(new KeyValuePair<string, bool>(column, direction == "asc"));
            }
            return output;
        }

        // ====================== naming ======================

        /// <summary>Plain text find and replace - no regex, so a sheet number full of dots is not a wildcard.</summary>
        public static string ApplyFindReplace(string text, string find, string replace, bool matchCase)
        {
            text = text ?? "";
            if (string.IsNullOrEmpty(find)) return text;
            replace = replace ?? "";
            if (matchCase) return text.Replace(find, replace);
            return Regex.Replace(text, Regex.Escape(find), m => replace, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        /// <summary>Find and replace first, then the prefix on the front.</summary>
        public static string ApplyRule(string text, string find, string replace, string prefix, bool matchCase)
        {
            string output = ApplyFindReplace(text, find, replace, matchCase);
            if (!string.IsNullOrEmpty(prefix)) output = prefix + output;
            return output;
        }

        public const double LineTolerance = 0.003;

        /// <summary>Whether two lines (pairs of xyz) are the same line, either way round.</summary>
        public static bool SameLine(double[][] one, double[][] other, double tolerance = LineTolerance)
        {
            if (one == null || other == null) return one == null && other == null;
            bool forwards = Close(one[0], other[0], tolerance) && Close(one[1], other[1], tolerance);
            bool backwards = Close(one[0], other[1], tolerance) && Close(one[1], other[0], tolerance);
            return forwards || backwards;
        }

        private static bool Close(double[] one, double[] other, double tolerance)
        {
            for (int i = 0; i < 3; i++)
                if (Math.Abs(one[i] - other[i]) > tolerance) return false;
            return true;
        }

        /// <summary>
        /// Put the wanted line's ends onto the current line: each end projected onto it, handed back in the current line's own order.
        /// Null when the projection collapses to a point.
        /// </summary>
        public static double[][] FitLine(double[][] current, double[][] wanted)
        {
            if (current == null || wanted == null) return null;
            double[] origin = current[0];
            double[] direction = Minus(current[1], current[0]);
            double length = Length(direction);
            if (length < 1e-9) return null;
            direction = direction.Select(c => c / length).ToArray();
            var projected = new List<double[]>();
            foreach (double[] point in wanted)
            {
                double along = Dot(Minus(point, origin), direction);
                projected.Add(new[] { origin[0] + direction[0] * along, origin[1] + direction[1] * along, origin[2] + direction[2] * along });
            }
            double[] first = projected[0], second = projected[1];
            if (Length(Minus(second, first)) < 1e-6) return null;
            if (Dot(Minus(second, first), direction) < 0)
            {
                double[] swap = first;
                first = second;
                second = swap;
            }
            return new[] { first, second };
        }

        private static double[] Minus(double[] one, double[] other)
        {
            return new[] { one[0] - other[0], one[1] - other[1], one[2] - other[2] };
        }

        private static double Dot(double[] one, double[] other)
        {
            return one[0] * other[0] + one[1] * other[1] + one[2] * other[2];
        }

        private static double Length(double[] vector)
        {
            return Math.Sqrt(Dot(vector, vector));
        }

        /// <summary>Like SplitList, but a blank keeps its place; trailing blanks dropped.</summary>
        public static List<string> SplitSlots(string text)
        {
            var values = (text ?? "").Split('|').Select(v => v.Trim()).ToList();
            while (values.Count > 0 && values[values.Count - 1].Length == 0) values.RemoveAt(values.Count - 1);
            return values;
        }

        public static string JoinSlots(IEnumerable<string> values)
        {
            var output = (values ?? Enumerable.Empty<string>()).Select(v => v ?? "").ToList();
            while (output.Count > 0 && output[output.Count - 1].Length == 0) output.RemoveAt(output.Count - 1);
            return string.Join("|", output);
        }

        public const string DefaultDelimiter = "_";

        /// <summary>The delimiter as set (spaces included) or the default; reads the bracketed stored form too.</summary>
        public static string DelimiterOf(string text)
        {
            text = text ?? "";
            if (text.Length >= 2 && text.StartsWith("[", StringComparison.Ordinal) && text.EndsWith("]", StringComparison.Ordinal))
                text = text.Substring(1, text.Length - 2);
            return text.Length > 0 ? text : DefaultDelimiter;
        }

        public static string DelimiterStored(string text)
        {
            return "[" + DelimiterOf(text) + "]";
        }

        /// <summary>
        /// Which segment of the sheet name goes into which parameter. A parameter the grouping is writing (reserved) is skipped, and
        /// skipping does not shift the mapping.
        /// </summary>
        public static List<KeyValuePair<string, string>> NamePushPlan(string name, IList<string> nameParams, IEnumerable<string> reserved,
                                                                      string delimiter, List<string> skipped = null)
        {
            var parameters = (nameParams ?? new List<string>()).ToList();
            while (parameters.Count > 0 && string.IsNullOrEmpty(parameters[parameters.Count - 1])) parameters.RemoveAt(parameters.Count - 1);
            List<string> segments = SplitNameSegments(name, parameters.Count, delimiter);
            var held = new HashSet<string>(reserved ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var writes = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < parameters.Count; i++)
            {
                string parameter = parameters[i];
                if (string.IsNullOrEmpty(parameter)) continue;
                if (held.Contains(parameter))
                {
                    if (skipped != null) skipped.Add(parameter);
                    continue;
                }
                writes.Add(new KeyValuePair<string, string>(parameter, segments[i]));
            }
            return writes;
        }

        /// <summary>Which of a title block's parameters are its own - anything the sheet carries is the sheet's.</summary>
        public static List<string> TitleblockCopyNames(IEnumerable<string> titleblockNames, IEnumerable<string> sheetNames, IEnumerable<string> skip)
        {
            var sheet = new HashSet<string>(sheetNames ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            foreach (string name in skip ?? Enumerable.Empty<string>()) sheet.Add(name);
            return (titleblockNames ?? Enumerable.Empty<string>()).Where(n => !sheet.Contains(n)).ToList();
        }

        /// <summary>Revit will not take a name that already exists, so step it along.</summary>
        public static string UniqueName(string name, HashSet<string> taken, string separator = " ")
        {
            string baseName = name ?? "";
            if (baseName.Length == 0) baseName = "Unnamed";
            string key = baseName.Trim().ToLowerInvariant();
            if (!taken.Contains(key))
            {
                taken.Add(key);
                return baseName;
            }
            int index = 2;
            while (true)
            {
                string candidate = baseName + separator + index;
                if (!taken.Contains(candidate.Trim().ToLowerInvariant()))
                {
                    taken.Add(candidate.Trim().ToLowerInvariant());
                    return candidate;
                }
                index++;
                if (index > 9999)
                {
                    taken.Add(candidate.Trim().ToLowerInvariant());
                    return candidate;
                }
            }
        }

        /// <summary>Split a sheet name on the delimiter onto count parameters; the parts past the last join back onto it.</summary>
        public static List<string> SplitNameSegments(string name, int count, string delimiter)
        {
            name = name ?? "";
            delimiter = DelimiterOf(delimiter);
            if (count <= 0) return new List<string>();
            string[] parts = name.Split(new[] { delimiter }, StringSplitOptions.None);
            if (parts.Length <= count)
            {
                var output = parts.Select(p => p.Trim()).ToList();
                while (output.Count < count) output.Add("");
                return output;
            }
            var head = parts.Take(count - 1).Select(p => p.Trim()).ToList();
            head.Add(string.Join(delimiter, parts.Skip(count - 1)).Trim());
            return head;
        }

        // ====================== natural sort ======================

        private static readonly Regex Digits = new Regex(@"(\d+)", RegexOptions.CultureInvariant);

        /// <summary>Drawing numbers sort as people read them: A9 before A10 (shtm_core.natural_key).</summary>
        public static int NaturalCompare(string a, string b)
        {
            List<NatPart> x = NaturalKey(a), y = NaturalKey(b);
            int n = Math.Min(x.Count, y.Count);
            for (int i = 0; i < n; i++)
            {
                int c = x[i].CompareTo(y[i]);
                if (c != 0) return c;
            }
            return x.Count.CompareTo(y.Count);
        }

        public static readonly IComparer<string> Natural = Comparer<string>.Create(NaturalCompare);

        private struct NatPart
        {
            public int Kind;
            public string Number;   // digits, leading zeros stripped
            public string Text;

            public int CompareTo(NatPart other)
            {
                if (Kind != other.Kind) return Kind.CompareTo(other.Kind);
                if (Kind == 1)
                {
                    if (Number.Length != other.Number.Length) return Number.Length.CompareTo(other.Number.Length);
                    return string.CompareOrdinal(Number, other.Number);
                }
                return string.CompareOrdinal(Text, other.Text);
            }
        }

        private static List<NatPart> NaturalKey(string text)
        {
            text = text ?? "";
            string[] parts = Digits.Split(text);
            var key = new List<NatPart>();
            for (int i = 0; i < parts.Length; i++)
            {
                if (i % 2 == 1)
                {
                    string number = parts[i].TrimStart('0');
                    key.Add(new NatPart { Kind = 1, Number = number, Text = "" });
                }
                else if (parts[i].Length > 0)
                {
                    key.Add(new NatPart { Kind = 0, Number = "", Text = parts[i].ToLowerInvariant() });
                }
            }
            if (key.Count == 0) key.Add(new NatPart { Kind = 0, Number = "", Text = "" });
            return key;
        }

        public static List<string> NaturalSorted(IEnumerable<string> values)
        {
            return values.OrderBy(v => v, Natural).ToList();
        }

        // ====================== the preview ======================

        public sealed class SheetPreview
        {
            public long Id;
            public string OldNumber = "", NewNumber = "", OldName = "", NewName = "";
            public string Status = "ok", Note = "", Key = "";
        }

        public sealed class SheetRules
        {
            public string NumberFind, NumberReplace, NumberPrefix, NameFind, NameReplace, NamePrefix;
            public bool MatchCase;
        }

        /// <summary>
        /// Every new sheet number and name, clashes flagged red rather than renamed: a number is a decision. Names are never stepped.
        /// </summary>
        public static List<SheetPreview> PreviewSheets(IList<ShtmSheet> sources, SheetRules rules, IEnumerable<string> existingNumbers)
        {
            var taken = new HashSet<string>(existingNumbers.Select(n => (n ?? "").Trim().ToLowerInvariant()), StringComparer.Ordinal);
            var rows = new List<SheetPreview>();
            foreach (ShtmSheet source in sources)
            {
                string number = ApplyRule(source.Number, rules.NumberFind, rules.NumberReplace, rules.NumberPrefix, rules.MatchCase);
                string name = ApplyRule(source.Name, rules.NameFind, rules.NameReplace, rules.NamePrefix, rules.MatchCase);
                string status = "ok", note = "";
                string key = number.Trim().ToLowerInvariant();
                if (number.Trim().Length == 0)
                {
                    status = "bad";
                    note = "the new sheet number is empty";
                }
                else if (taken.Contains(key))
                {
                    status = "bad";
                    note = "sheet number already exists";
                }
                else if (key == (source.Number ?? "").Trim().ToLowerInvariant())
                {
                    status = "warn";
                    note = "same number as the source - set a find and replace or a prefix";
                }
                if (status != "bad") taken.Add(key);
                rows.Add(new SheetPreview
                {
                    Id = source.Id, OldNumber = source.Number, NewNumber = number, OldName = source.Name, NewName = name, Status = status,
                    Note = note,
                });
            }
            return rows;
        }

        // ====================== the found text, highlighted ======================

        /// <summary>text cut into (piece, found) pairs, every place needle appears marked found - the same case rule as the replace.</summary>
        public static List<KeyValuePair<string, bool>> HighlightSpans(string text, string needle, bool matchCase)
        {
            text = text ?? "";
            needle = needle ?? "";
            var spans = new List<KeyValuePair<string, bool>>();
            if (needle.Length == 0 || text.Length == 0)
            {
                if (text.Length > 0) spans.Add(new KeyValuePair<string, bool>(text, false));
                return spans;
            }
            string hay = matchCase ? text : text.ToLowerInvariant();
            string wanted = matchCase ? needle : needle.ToLowerInvariant();
            int start = 0;
            while (true)
            {
                int at = hay.IndexOf(wanted, start, StringComparison.Ordinal);
                if (at < 0) break;
                if (at > start) spans.Add(new KeyValuePair<string, bool>(text.Substring(start, at - start), false));
                spans.Add(new KeyValuePair<string, bool>(text.Substring(at, needle.Length), true));
                start = at + needle.Length;
            }
            if (start < text.Length) spans.Add(new KeyValuePair<string, bool>(text.Substring(start), false));
            return spans;
        }

        /// <summary>The ids among selected that are sheets the tool lists, in the tool's order.</summary>
        public static List<long> PickedSheetIds(IEnumerable<long> selected, IEnumerable<long> sheetIds)
        {
            var wanted = new HashSet<long>(selected ?? Enumerable.Empty<long>());
            return sheetIds.Where(wanted.Contains).ToList();
        }

        // ====================== the shrink-to-taskbar drawer ======================

        public const int DrawerMs = 280;
        public const int DrawerTickMs = 15;
        public const double DrawerMargin = 8;
        public const double DrawerGap = 4;

        public static double EaseOut(double progress)
        {
            progress = Math.Max(0.0, Math.Min(1.0, progress));
            return 1.0 - Math.Pow(1.0 - progress, 3);
        }

        public static double Between(double start, double end, double progress)
        {
            return start + (end - start) * EaseOut(progress);
        }

        public static int FreeSlot(IEnumerable<int> taken)
        {
            var set = new HashSet<int>(taken ?? Enumerable.Empty<int>());
            int slot = 0;
            while (set.Contains(slot)) slot++;
            return slot;
        }

        public static double ParkedTop(double workTop, double workHeight, double barHeight, IEnumerable<double> below)
        {
            double bottom = workTop + workHeight - DrawerMargin;
            foreach (double height in below ?? Enumerable.Empty<double>()) bottom -= height + DrawerGap;
            return bottom - barHeight;
        }

        public static double OpenedTop(double savedTop, double fullHeight, double parkedAt, double barTop, double workTop, double workHeight)
        {
            if (Math.Abs(barTop - parkedAt) <= 2) return savedTop;
            double top = barTop;
            if (top + fullHeight > workTop + workHeight) top = workTop + workHeight - fullHeight;
            return Math.Max(workTop, top);
        }

        /// <summary>A double click on a top or bottom edge: full height, then back. saved is null once it is back.</summary>
        public static double[] FullHeight(double workTop, double workHeight, double top, double height, ref double[] saved)
        {
            if (saved != null)
            {
                double[] back = { saved[0], saved[1] };
                saved = null;
                return back;
            }
            saved = new[] { top, height };
            return new[] { workTop, workHeight };
        }

        // ====================== view templates: names and values ======================

        public static string CopyName(string name, HashSet<string> taken, string word = "Copy")
        {
            return UniqueName((name + " " + word).Trim(), taken);
        }

        /// <summary>'1 : 50', '1:50' or '50' as 50; null for anything not a whole scale of 1 or more.</summary>
        public static int? ParseScale(string text)
        {
            text = (text ?? "").Replace(" ", "");
            int colon = text.IndexOf(':');
            if (colon >= 0)
            {
                string lead = text.Substring(0, colon);
                text = text.Substring(colon + 1);
                if (lead != "1" && lead != "") return null;
            }
            double number;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number)) return null;
            if (double.IsNaN(number) || double.IsInfinity(number)) return null;
            int value = (int)Math.Truncate(number);
            if (value < 1 || number != value) return null;
            return value;
        }

        public static string ScaleText(int value)
        {
            return "1 : " + value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Within a foot either way: a linked floor level is often a little off the host's own.</summary>
        public static bool NearLevel(double z, double elevation, double tolerance = 1.0)
        {
            return Math.Abs(z - elevation) <= tolerance;
        }

        public const double MmPerFoot = 304.8;

        /// <summary>A length typed in millimetres as feet, or null. '1200', '1200 mm', '-300', '2,300' all read.</summary>
        public static double? ParseMm(string text)
        {
            text = (text ?? "").Trim().ToLowerInvariant().Replace("mm", "").Replace(",", "").Replace(" ", "");
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return null;
            if (double.IsNaN(value) || double.IsInfinity(value)) return null;
            return value / MmPerFoot;
        }

        public static string MmText(double feet)
        {
            double value = feet * MmPerFoot;
            double rounded = Math.Round(value, 1, MidpointRounding.ToEven);
            if (rounded == Math.Truncate(rounded)) return ((long)rounded).ToString(CultureInfo.InvariantCulture);
            return rounded.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>A Python-style rendering of a double, for a parameter value shown as a number.</summary>
        public static string FloatText(double value)
        {
            if (value == Math.Truncate(value) && Math.Abs(value) < 1e15) return value.ToString("0.0", CultureInfo.InvariantCulture);
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>The short form of a parameter name for a narrow place: BGL_Sheet Discipline reads as Sheet Discipline.</summary>
        public static string ShortName(string parameter)
        {
            string text = parameter ?? "";
            int at = text.IndexOf('_');
            if (at >= 0) text = text.Substring(at + 1);
            return text.Replace("_", " ");
        }

        // ====================== logging ======================

        private static bool sessionLogged;

        /// <summary>sheet_manager.log, as the pyRevit tool kept it; the first line of each session is the build line.</summary>
        public static void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(SettingsFolder());
                var lines = new StringBuilder();
                if (!sessionLogged)
                {
                    sessionLogged = true;
                    lines.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + ToolName + " " + Version + " | " + RevoBuild.Info() + "\n");
                }
                lines.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + "\n");
                File.AppendAllText(Path.Combine(SettingsFolder(), "sheet_manager.log"), lines.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static void WriteError(string stage, string text)
        {
            try
            {
                Directory.CreateDirectory(SettingsFolder());
                File.WriteAllText(Path.Combine(SettingsFolder(), "sheet_manager_last_error.txt"),
                                  "stage: " + stage + "\n" + RevoBuild.Info() + "\n\n" + text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static string WriteText(string fileName, string text)
        {
            try
            {
                Directory.CreateDirectory(SettingsFolder());
                string path = Path.Combine(SettingsFolder(), fileName);
                File.WriteAllText(path, text, new UTF8Encoding(false));
                return path;
            }
            catch (Exception)
            {
                return "";
            }
        }
    }

    /// <summary>
    /// The smallest JSON that the presets need (json.loads / json.dumps(sort_keys, ensure_ascii, separators=(",", ":"))): objects,
    /// arrays, strings, numbers, true / false / null. Objects come back as ordinal dictionaries.
    /// </summary>
    public static class ShtmJson
    {
        public static object Parse(string text)
        {
            int at = 0;
            object value = ReadValue(text ?? "", ref at);
            SkipSpace(text, ref at);
            if (at != text.Length) throw new FormatException("text after the JSON value");
            return value;
        }

        private static void SkipSpace(string text, ref int at)
        {
            while (at < text.Length && (text[at] == ' ' || text[at] == '\t' || text[at] == '\r' || text[at] == '\n')) at++;
        }

        private static object ReadValue(string text, ref int at)
        {
            SkipSpace(text, ref at);
            if (at >= text.Length) throw new FormatException("unexpected end");
            char c = text[at];
            if (c == '{')
            {
                at++;
                var obj = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipSpace(text, ref at);
                if (at < text.Length && text[at] == '}')
                {
                    at++;
                    return obj;
                }
                while (true)
                {
                    SkipSpace(text, ref at);
                    string key = ReadString(text, ref at);
                    SkipSpace(text, ref at);
                    if (at >= text.Length || text[at] != ':') throw new FormatException("':' expected");
                    at++;
                    obj[key] = ReadValue(text, ref at);
                    SkipSpace(text, ref at);
                    if (at < text.Length && text[at] == ',')
                    {
                        at++;
                        continue;
                    }
                    if (at < text.Length && text[at] == '}')
                    {
                        at++;
                        return obj;
                    }
                    throw new FormatException("',' or '}' expected");
                }
            }
            if (c == '[')
            {
                at++;
                var list = new List<object>();
                SkipSpace(text, ref at);
                if (at < text.Length && text[at] == ']')
                {
                    at++;
                    return list;
                }
                while (true)
                {
                    list.Add(ReadValue(text, ref at));
                    SkipSpace(text, ref at);
                    if (at < text.Length && text[at] == ',')
                    {
                        at++;
                        continue;
                    }
                    if (at < text.Length && text[at] == ']')
                    {
                        at++;
                        return list;
                    }
                    throw new FormatException("',' or ']' expected");
                }
            }
            if (c == '"') return ReadString(text, ref at);
            if (string.CompareOrdinal(text, at, "true", 0, 4) == 0)
            {
                at += 4;
                return true;
            }
            if (string.CompareOrdinal(text, at, "false", 0, 5) == 0)
            {
                at += 5;
                return false;
            }
            if (string.CompareOrdinal(text, at, "null", 0, 4) == 0)
            {
                at += 4;
                return null;
            }
            int start = at;
            while (at < text.Length && "+-0123456789.eE".IndexOf(text[at]) >= 0) at++;
            double number;
            if (at == start || !double.TryParse(text.Substring(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                throw new FormatException("a value was expected");
            return number;
        }

        private static string ReadString(string text, ref int at)
        {
            if (at >= text.Length || text[at] != '"') throw new FormatException("'\"' expected");
            at++;
            var builder = new StringBuilder();
            while (at < text.Length)
            {
                char c = text[at++];
                if (c == '"') return builder.ToString();
                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }
                if (at >= text.Length) break;
                char e = text[at++];
                switch (e)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u':
                        builder.Append((char)int.Parse(text.Substring(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        at += 4;
                        break;
                    default: throw new FormatException("bad escape");
                }
            }
            throw new FormatException("unterminated string");
        }

        /// <summary>One line, keys sorted by code point, non-ASCII escaped - it can never break the key=value file it sits in.</summary>
        public static string Write(object value)
        {
            var builder = new StringBuilder();
            WriteValue(builder, value);
            return builder.ToString();
        }

        private static void WriteValue(StringBuilder builder, object value)
        {
            if (value == null)
            {
                builder.Append("null");
                return;
            }
            if (value is bool)
            {
                builder.Append((bool)value ? "true" : "false");
                return;
            }
            var text = value as string;
            if (text != null)
            {
                WriteString(builder, text);
                return;
            }
            var stringMap = value as IDictionary<string, string>;
            if (stringMap != null)
            {
                WriteValue(builder, stringMap.ToDictionary(p => p.Key, p => (object)p.Value, StringComparer.Ordinal));
                return;
            }
            var map = value as IDictionary<string, object>;
            if (map != null)
            {
                builder.Append('{');
                bool first = true;
                foreach (string key in map.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    if (!first) builder.Append(',');
                    first = false;
                    WriteString(builder, key);
                    builder.Append(':');
                    WriteValue(builder, map[key]);
                }
                builder.Append('}');
                return;
            }
            var list = value as System.Collections.IEnumerable;
            if (list != null)
            {
                builder.Append('[');
                bool first = true;
                foreach (object item in list)
                {
                    if (!first) builder.Append(',');
                    first = false;
                    WriteValue(builder, item);
                }
                builder.Append(']');
                return;
            }
            builder.Append(Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder builder, string text)
        {
            builder.Append('"');
            foreach (char c in text)
            {
                switch (c)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    case '\b': builder.Append("\\b"); break;
                    case '\f': builder.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c > 0x7E) builder.Append("\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else builder.Append(c);
                        break;
                }
            }
            builder.Append('"');
        }

        public static string Text(object value)
        {
            if (value == null) return "";
            if (value is bool) return (bool)value ? "True" : "False";
            if (value is double) return ((double)value).ToString("R", CultureInfo.InvariantCulture);
            return value.ToString();
        }

        /// <summary>Python truthiness of a parsed value.</summary>
        public static bool Truthy(object value)
        {
            if (value == null) return false;
            if (value is bool) return (bool)value;
            if (value is double) return (double)value != 0;
            var text = value as string;
            if (text != null) return text.Length > 0;
            var collection = value as System.Collections.ICollection;
            if (collection != null) return collection.Count > 0;
            return true;
        }
    }

    /// <summary>Fill, series, unique sequences and duplicates (port of shtm_fill.py).</summary>
    public static class ShtmFill
    {
        private static readonly Regex Number = new Regex(@"(?:(?<=^)|(?<=\s))-?\d+|\d+", RegexOptions.CultureInvariant);

        /// <summary>(before, number, after) for the rightmost number, or null. A minus is a sign only at the start or after a space.</summary>
        public static string[] SplitNumber(string text)
        {
            text = text ?? "";
            Match last = null;
            foreach (Match match in Number.Matches(text)) last = match;
            if (last == null) return null;
            return new[] { text.Substring(0, last.Index), last.Value, text.Substring(last.Index + last.Length) };
        }

        private static long ParseLong(string text)
        {
            long value;
            if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)) return value;
            decimal big;
            return decimal.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out big) ? (long)Math.Max(long.MinValue, Math.Min(long.MaxValue, big)) : 0;
        }

        /// <summary>The seed stepped count times by step, keeping the seed's padding only when it has some.</summary>
        public static string SeriesValue(string seed, long step, long count)
        {
            string[] parts = SplitNumber(seed);
            if (parts == null) return seed;
            long value = ParseLong(parts[1]) + step * count;
            string digits = parts[1].TrimStart('-');
            bool padded = digits.StartsWith("0", StringComparison.Ordinal) && digits.Length > 1;
            string body = padded ? Math.Abs(value).ToString(CultureInfo.InvariantCulture).PadLeft(digits.Length, '0')
                                 : Math.Abs(value).ToString(CultureInfo.InvariantCulture);
            return parts[0] + (value < 0 ? "-" : "") + body + parts[2];
        }

        public static long? InferStep(IList<string> seeds)
        {
            if (seeds.Count < 2) return null;
            var parsed = seeds.Select(SplitNumber).ToList();
            if (parsed.Any(p => p == null)) return null;
            foreach (string[] other in parsed.Skip(1))
                if (other[0] != parsed[0][0] || other[2] != parsed[0][2]) return null;
            var numbers = parsed.Select(p => ParseLong(p[1])).ToList();
            var gaps = new HashSet<long>();
            for (int i = 0; i < numbers.Count - 1; i++) gaps.Add(numbers[i + 1] - numbers[i]);
            if (gaps.Count != 1) return null;
            return gaps.First();
        }

        /// <summary>What count cells get when filled from seeds: copied, stepped, the gap kept, or repeated as a block.</summary>
        public static List<string> FillPlan(IList<string> seeds, int count, bool downward)
        {
            seeds = seeds.Select(s => s ?? "").ToList();
            var output = new List<string>();
            if (seeds.Count == 0 || count <= 0) return output;
            int direction = downward ? 1 : -1;
            if (seeds.Count == 1)
            {
                string seed = seeds[0];
                for (int i = 0; i < count; i++) output.Add(SplitNumber(seed) == null ? seed : SeriesValue(seed, direction, i + 1));
                return output;
            }
            long? step = InferStep(seeds);
            if (step == null)
            {
                for (int i = 0; i < count; i++) output.Add(seeds[i % seeds.Count]);
                return output;
            }
            string last = downward ? seeds[seeds.Count - 1] : seeds[0];
            for (int i = 0; i < count; i++) output.Add(SeriesValue(last, step.Value * direction, i + 1));
            return output;
        }

        /// <summary>Excel's Ctrl+E: a lone value with no number gets one appended and steps from there.</summary>
        public static List<string> FillSeries(IList<string> seeds, int count, bool downward)
        {
            seeds = seeds.Select(s => s ?? "").ToList();
            if (seeds.Count == 1 && SplitNumber(seeds[0]) == null)
            {
                string seed = seeds[0];
                string joiner = seed.Length == 0 || " -_.".IndexOf(seed[seed.Length - 1]) >= 0 ? "" : " ";
                string baseValue = seed + joiner + "1";
                var output = new List<string>();
                for (int i = 0; i < count; i++) output.Add(SeriesValue(baseValue, downward ? 1 : -1, i));
                return output;
            }
            return FillPlan(seeds, count, downward);
        }

        /// <summary>Renumber values so none clashes with taken or with each other. Returns (old, new) in order.</summary>
        public static List<KeyValuePair<string, string>> UniqueSequence(IList<string> values, IEnumerable<string> taken)
        {
            var used = new HashSet<string>(taken.Select(t => (t ?? "").Trim().ToLowerInvariant()), StringComparer.Ordinal);
            var output = new List<KeyValuePair<string, string>>();
            foreach (string raw in values)
            {
                string value = raw ?? "";
                string key = value.Trim().ToLowerInvariant();
                if (key.Length > 0 && !used.Contains(key))
                {
                    used.Add(key);
                    output.Add(new KeyValuePair<string, string>(value, value));
                    continue;
                }
                string candidate;
                if (SplitNumber(value) == null)
                {
                    string joiner = value.Length == 0 || " -_.".IndexOf(value[value.Length - 1]) >= 0 ? "" : " ";
                    candidate = value + joiner + "1";
                }
                else
                {
                    candidate = SeriesValue(value, 1, 1);
                }
                int guard = 0;
                while (used.Contains(candidate.Trim().ToLowerInvariant()) && guard < 100000)
                {
                    candidate = SeriesValue(candidate, 1, 1);
                    guard++;
                }
                used.Add(candidate.Trim().ToLowerInvariant());
                output.Add(new KeyValuePair<string, string>(value, candidate));
            }
            return output;
        }

        /// <summary>The values that appear more than once (blanks never), case-insensitive, trimmed, in first-seen order.</summary>
        public static List<string> DuplicateGroups(IList<string> values)
        {
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (string value in values)
            {
                string key = (value ?? "").Trim().ToLowerInvariant();
                if (key.Length == 0) continue;
                if (!seen.ContainsKey(key))
                {
                    seen[key] = 0;
                    order.Add(key);
                }
                seen[key]++;
            }
            return order.Where(k => seen[k] > 1).ToList();
        }

        /// <summary>Tab-separated lines, as Excel puts them on the clipboard, into rows.</summary>
        public static List<string[]> ParseBlock(string text)
        {
            text = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            if (text.EndsWith("\n", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 1);
            if (text.Length == 0) return new List<string[]>();
            return text.Split('\n').Select(line => line.Split('\t')).ToList();
        }

        public static string ToBlock(IEnumerable<IList<string>> rows)
        {
            return string.Join("\r\n", rows.Select(row => string.Join("\t", row.Select(c => c ?? ""))));
        }

        /// <summary>
        /// Where a pasted block lands: one value into every selected cell, or the block from the top-left selected cell across and
        /// down over the data rows that follow it.
        /// </summary>
        public static List<Tuple<ShtmSheet, string, string>> PastePlan(List<string[]> block, IList<KeyValuePair<ShtmSheet, string>> targets,
                                                                        IList<string> columns, IList<ShtmSheet> dataRows)
        {
            var output = new List<Tuple<ShtmSheet, string, string>>();
            if (block == null || block.Count == 0 || targets == null || targets.Count == 0) return output;
            if (block.Count == 1 && block[0].Length == 1)
            {
                foreach (var target in targets) output.Add(Tuple.Create(target.Key, target.Value, block[0][0]));
                return output;
            }
            ShtmSheet anchorSheet = targets[0].Key;
            string anchorColumn = targets[0].Value;
            int startRow = -1;
            for (int i = 0; i < dataRows.Count; i++)
                if (ReferenceEquals(dataRows[i], anchorSheet))
                {
                    startRow = i;
                    break;
                }
            if (startRow < 0) return output;
            int startColumn = Math.Max(0, columns.IndexOf(anchorColumn));
            for (int rowOffset = 0; rowOffset < block.Count; rowOffset++)
            {
                int rowIndex = startRow + rowOffset;
                if (rowIndex >= dataRows.Count) break;
                ShtmSheet sheet = dataRows[rowIndex];
                string[] line = block[rowOffset];
                for (int offset = 0; offset < line.Length; offset++)
                {
                    int columnIndex = startColumn + offset;
                    if (columnIndex >= columns.Count) break;
                    output.Add(Tuple.Create(sheet, columns[columnIndex], line[offset]));
                }
            }
            return output;
        }
    }
}
