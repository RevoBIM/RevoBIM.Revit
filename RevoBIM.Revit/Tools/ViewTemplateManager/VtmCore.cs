using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;

namespace RevoBIM.Tools.ViewTemplateManager
{
    /// <summary>
    /// View Template Manager: the plain rules (port of the pure half of vtm_core.py). Cell kinds, rows and columns
    /// as read, the one staging rule for typing / dropdown picks / paste, include and exclude, the view range as data,
    /// keyword search and the clipboard maths. Nothing here touches WPF or writes to Revit.
    ///
    /// Column keys are strings: the tool's own columns are "__name__", "__type__", "__used__", "__default__" and
    /// "__viewrange__"; a parameter column is its parameter id as text ("-1005112" for a built-in).
    /// </summary>
    public static class VtmCore
    {
        public const string Version = "1.5.1";

        public const string KindText = "text";
        public const string KindInt = "int";
        public const string KindDouble = "double";
        public const string KindYesNo = "yesno";
        public const string KindChoice = "choice";
        public const string KindElement = "element";
        public const string KindReadOnly = "readonly";
        public const string KindFlagOnly = "flagonly";     // in the template's parameter list but holds no value
        public const string KindViewRange = "viewrange";   // a plan's view range - edited in its own window

        public const string KeyName = "__name__";
        public const string KeyType = "__type__";
        public const string KeyUsed = "__used__";
        public const string KeyDefault = "__default__";
        public static readonly string[] FixedKeys = { KeyName, KeyType, KeyUsed, KeyDefault };
        public const string KeyViewRange = "__viewrange__";

        public const double MmPerFoot = 304.8;

        /// <summary>The four planes of a plan's view range: (key, PlanViewPlane, label).</summary>
        public static readonly PlaneDef[] Planes =
        {
            new PlaneDef("top", PlanViewPlane.TopClipPlane, "Top"),
            new PlaneDef("cut", PlanViewPlane.CutPlane, "Cut plane"),
            new PlaneDef("bottom", PlanViewPlane.BottomClipPlane, "Bottom"),
            new PlaneDef("depth", PlanViewPlane.ViewDepthPlane, "View depth"),
        };

        /// <summary>The relative levels a view range can name: (PlanViewRange member, label).</summary>
        public static readonly string[][] SpecialLevels =
        {
            new[] { "Current", "Associated Level" },
            new[] { "LevelAbove", "Level Above" },
            new[] { "LevelBelow", "Level Below" },
            new[] { "Unlimited", "Unlimited" },
        };

        /// <summary>Which of them each plane offers, as Revit's own View Range dialog does.</summary>
        public static readonly Dictionary<string, string[]> PlaneChoices = new Dictionary<string, string[]>
        {
            { "top", new[] { "Current", "LevelAbove", "Unlimited" } },
            { "cut", new[] { "Current" } },
            { "bottom", new[] { "Current", "LevelBelow" } },
            { "depth", new[] { "Current", "LevelBelow", "Unlimited" } },
        };

        public const string ModeValues = "values";
        public const string ModeControlled = "controlled";

        public const string Staged = "staged";      // an edit is now held
        public const string Same = "same";          // the text matches the model; any held edit cleared
        public const string Skipped = "skipped";    // refused, with a reason

        public const string Tick = "✓";
        public const string Dash = "–";
        public const string Em = "—";

        public static bool IsFixed(string key)
        {
            return Array.IndexOf(FixedKeys, key) >= 0;
        }

        /// <summary>CamelCase enum name to spaced words.</summary>
        public static string Pretty(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder();
            char previous = '\0';
            foreach (char ch in text)
            {
                if (char.IsUpper(ch) && previous != '\0' && !char.IsUpper(previous)) sb.Append(' ');
                sb.Append(ch);
                previous = ch;
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ include

        /// <summary>The template parameter that decides whether a column is included.</summary>
        public static string IncludeKey(VtmModel model, string key)
        {
            if (model == null || key == null) return key;
            string flag;
            return model.FlagKeys.TryGetValue(key, out flag) ? flag : key;
        }

        /// <summary>True / false for included / excluded - staged ticks counted - or null when the template does not offer it.</summary>
        public static bool? IncludeState(TemplateRow row, string flagKey)
        {
            if (flagKey == null || !row.Controllable.Contains(flagKey)) return null;
            bool state;
            if (!row.FlagEdits.TryGetValue(flagKey, out state)) state = row.Controlled.Contains(flagKey);
            return state;
        }

        /// <summary>Stage a template to include (true) or exclude (false) a setting.</summary>
        public static string StageInclude(TemplateRow row, string flagKey, bool include, out string reason)
        {
            reason = "";
            if (IsFixed(flagKey) || !row.Controllable.Contains(flagKey))
            {
                reason = "this template does not offer that setting";
                return Skipped;
            }
            if (include == row.Controlled.Contains(flagKey))
            {
                row.FlagEdits.Remove(flagKey);
                return Same;
            }
            row.FlagEdits[flagKey] = include;
            return Staged;
        }

        // ------------------------------------------------------------------ view range

        /// <summary>Millimetres from what a user types: '1200', '-300', '1,200', '1200 mm'. Null when it is not a number.</summary>
        public static double? ParseMm(string text)
        {
            string word = (text ?? "").Trim().ToLowerInvariant();
            if (word.EndsWith("mm", StringComparison.Ordinal)) word = word.Substring(0, word.Length - 2).Trim();
            word = word.Replace(",", "");
            if (word.Length == 0) return null;
            double value;
            if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return value;
            return null;
        }

        /// <summary>An offset for display, in millimetres, whole where it is whole.</summary>
        public static string MmText(double feet)
        {
            double mm = Math.Round(feet * MmPerFoot, 1, MidpointRounding.AwayFromZero);
            if (mm == Math.Truncate(mm)) return ((long)mm).ToString(CultureInfo.InvariantCulture);
            return mm.ToString("0.0", CultureInfo.InvariantCulture);
        }

        public static string LevelLabel(IDictionary<long, string> labels, long value)
        {
            string label;
            return labels != null && labels.TryGetValue(value, out label) ? label : "Level " + value.ToString(CultureInfo.InvariantCulture);
        }

        private static string Special(IDictionary<long, string> specials, long value)
        {
            string member;
            return specials != null && specials.TryGetValue(value, out member) ? member : null;
        }

        /// <summary>One line for the cell. The associated level is taken as read and not named.</summary>
        public static string ViewRangeText(ViewRangeData vr, IDictionary<long, string> labels, IDictionary<long, string> specials)
        {
            if (vr == null || vr.Count == 0) return "";
            var parts = new List<string>();
            foreach (PlaneDef plane in Planes)
            {
                PlaneValue pv;
                if (!vr.TryGetValue(plane.Key, out pv)) continue;
                string shortName = plane.Key != "depth" ? plane.Label.Split(' ')[0] : "Depth";
                string sp = Special(specials, pv.Level);
                if (sp == "Unlimited") parts.Add(shortName + " Unlimited");
                else if (sp == "Current") parts.Add(shortName + " " + MmText(pv.Offset));
                else parts.Add(shortName + " " + LevelLabel(labels, pv.Level) + " " + MmText(pv.Offset));
            }
            return string.Join("  ·  ", parts);
        }

        /// <summary>
        /// What Revit would refuse that can be seen without the levels: on the same level, Top must not sit below the
        /// cut plane, the cut plane not below Bottom, nor Bottom below the view depth.
        /// </summary>
        public static List<string> ViewRangeProblems(ViewRangeData vr, IDictionary<long, string> specials)
        {
            var problems = new List<string>();
            for (int i = 0; i + 1 < Planes.Length; i++)
            {
                PlaneDef upper = Planes[i], lower = Planes[i + 1];
                PlaneValue up, low;
                if (!vr.TryGetValue(upper.Key, out up) || !vr.TryGetValue(lower.Key, out low)) continue;
                if (up.Level != low.Level || Special(specials, up.Level) == "Unlimited") continue;
                if (up.Offset < low.Offset - 1e-9)
                    problems.Add(upper.Label + " (" + MmText(up.Offset) + " mm) is below " + lower.Label.ToLowerInvariant() + " (" +
                                 MmText(low.Offset) + " mm) on the same level.");
            }
            return problems;
        }

        public const double RangeTolerance = 1e-6;   // feet: offsets come back through mm and Revit

        /// <summary>Equal planes. An Unlimited plane has no offset worth comparing.</summary>
        public static bool SameViewRange(ViewRangeData a, ViewRangeData b, IDictionary<long, string> specials)
        {
            bool aEmpty = a == null || a.Count == 0, bEmpty = b == null || b.Count == 0;
            if (aEmpty || bEmpty)
            {
                if (a == null || b == null) return a == null && b == null;
                return aEmpty && bEmpty;
            }
            if (a.Count != b.Count || a.Keys.Any(k => !b.ContainsKey(k))) return false;
            foreach (KeyValuePair<string, PlaneValue> entry in a)
            {
                PlaneValue other = b[entry.Key];
                if (entry.Value.Level != other.Level) return false;
                if (Special(specials, entry.Value.Level) == "Unlimited") continue;
                if (Math.Abs(entry.Value.Offset - other.Offset) > RangeTolerance) return false;
            }
            return true;
        }

        /// <summary>Apply the planes a user changed to one template's view range - its other planes stay its own.</summary>
        public static string StageViewRange(TemplateRow row, ViewRangeData changes, IDictionary<long, string> labels,
                                            IDictionary<long, string> specials, out string reason)
        {
            reason = "";
            if (row.ViewRange == null)
            {
                reason = "not a plan template - it has no view range";
                return Skipped;
            }
            Cell cell;
            if (row.Cells.TryGetValue(KeyViewRange, out cell) && !cell.Editable)
            {
                reason = "its view range is read only";
                return Skipped;
            }
            object held;
            ViewRangeData baseRange = row.Edits.TryGetValue(KeyViewRange, out held) && held is ViewRangeData ? (ViewRangeData)held : row.ViewRange;
            var merged = new ViewRangeData(baseRange);
            foreach (KeyValuePair<string, PlaneValue> entry in changes) merged[entry.Key] = entry.Value;
            List<string> problems = ViewRangeProblems(merged, specials);
            if (problems.Count > 0)
            {
                reason = problems[0];
                return Skipped;
            }
            if (SameViewRange(merged, row.ViewRange, specials))
            {
                row.Edits.Remove(KeyViewRange);
                row.EditText.Remove(KeyViewRange);
                return Same;
            }
            row.Edits[KeyViewRange] = merged;
            row.EditText[KeyViewRange] = ViewRangeText(merged, labels, specials);
            return Staged;
        }

        /// <summary>[(value, label)] a plane can be set to: the relative levels it offers, then any level already used there.</summary>
        public static List<Option> PlaneChoicesFor(VtmModel model, string plane, IEnumerable<long> currentValues)
        {
            var byMember = new Dictionary<string, long>();
            foreach (KeyValuePair<long, string> entry in model.LevelSpecial) byMember[entry.Value] = entry.Key;
            var outList = new List<Option>();
            string[] members;
            if (PlaneChoices.TryGetValue(plane, out members))
            {
                foreach (string member in members)
                {
                    long value;
                    if (byMember.TryGetValue(member, out value)) outList.Add(new Option(value, LevelLabel(model.LevelLabels, value)));
                }
            }
            if (currentValues != null)
            {
                foreach (long value in currentValues)
                    if (!outList.Any(o => o.Value == value)) outList.Add(new Option(value, LevelLabel(model.LevelLabels, value)));
            }
            return outList;
        }

        // ------------------------------------------------------------------ staging - one rule for typing, dropdowns and paste

        private static readonly HashSet<string> TrueWords = new HashSet<string> { "1", "yes", "y", "true", "on", "include", "included", "x", Tick, "✔" };
        private static readonly HashSet<string> FalseWords = new HashSet<string> { "0", "no", "n", "false", "off", "exclude", "excluded", "", Dash, "-", Em };
        private static readonly Regex Scale = new Regex("^\\s*1\\s*:\\s*([0-9][0-9,]*)\\s*$");

        /// <summary>True, false, or null when the text means neither.</summary>
        public static bool? ParseBool(string text)
        {
            string word = (text ?? "").Trim().ToLowerInvariant();
            if (TrueWords.Contains(word)) return true;
            if (FalseWords.Contains(word)) return false;
            return null;
        }

        /// <summary>A whole number from what a user types. '1 : 100' is a scale and means 100. Null when it is not a number.</summary>
        public static long? ParseInt(string text)
        {
            string word = (text ?? "").Trim();
            if (word.Length == 0) return null;
            Match m = Scale.Match(word);
            if (m.Success) word = m.Groups[1].Value;
            word = word.Replace(",", "");
            double value;
            if (!double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return null;
            if (double.IsNaN(value) || double.IsInfinity(value)) return null;
            return (long)Math.Round(value, MidpointRounding.AwayFromZero);
        }

        /// <summary>The option the text names, case-insensitively, or null. '(None)' and blank mean the none option where there is one.</summary>
        public static Option MatchOption(IList<Option> options, string text)
        {
            string word = (text ?? "").Trim().ToLowerInvariant();
            foreach (Option o in options)
                if ((o.Label ?? "").Trim().ToLowerInvariant() == word) return o;
            if (word == "" || word == "none" || word == "(none)")
                foreach (Option o in options)
                    if (o.Value == 0) return o;
            return null;
        }

        private static void Clear(TemplateRow row, string key)
        {
            row.Edits.Remove(key);
            row.EditText.Remove(key);
        }

        /// <summary>
        /// Stage text into one cell of one template. Returns Staged / Same / Skipped with a reason. It only moves the row's
        /// held edits, so it is the one place the rules live - for a typed value, a dropdown pick and a paste alike.
        /// </summary>
        public static string StageText(TemplateRow row, ColumnDef column, string key, string text, string mode, out string reason)
        {
            reason = "";
            text = (text ?? "").Trim();

            if (mode == ModeControlled)
            {
                if (IsFixed(key))
                {
                    reason = "not a template setting";
                    return Skipped;
                }
                if (!row.Controllable.Contains(key))
                {
                    reason = "this template does not offer that setting";
                    return Skipped;
                }
                bool? state = ParseBool(text);
                if (state == null)
                {
                    reason = "'" + text + "' is not a tick or a dash";
                    return Skipped;
                }
                if (state.Value == row.Controlled.Contains(key))
                {
                    row.FlagEdits.Remove(key);
                    return Same;
                }
                row.FlagEdits[key] = state.Value;
                return Staged;
            }

            if (key == KeyName)
            {
                if (text.Length == 0)
                {
                    reason = "a template needs a name";
                    return Skipped;
                }
                if (text == row.Name)
                {
                    Clear(row, key);
                    return Same;
                }
                row.Edits[key] = text;
                row.EditText[key] = text;
                return Staged;
            }

            if (IsFixed(key))
            {
                reason = "read only";
                return Skipped;
            }

            Cell cell;
            if (!row.Cells.TryGetValue(key, out cell))
            {
                reason = "not a parameter of this template";
                return Skipped;
            }
            if (!cell.Editable)
            {
                reason = "read only";
                return Skipped;
            }

            string kind = column != null ? column.Kind : cell.Kind;
            IList<Option> options = column != null ? column.Options : new List<Option>();

            if (kind == KindViewRange)
            {
                reason = "use the view range's Edit button";
                return Skipped;
            }

            if (kind == KindText)
            {
                if (text == (cell.Str ?? ""))
                {
                    Clear(row, key);
                    return Same;
                }
                row.Edits[key] = text;
                row.EditText[key] = text;
                return Staged;
            }

            if (kind == KindInt)
            {
                long? number = ParseInt(text);
                if (number == null)
                {
                    reason = "'" + text + "' is not a whole number";
                    return Skipped;
                }
                if (cell.Num != null && number.Value == cell.Num.Value)
                {
                    Clear(row, key);
                    return Same;
                }
                row.Edits[key] = number.Value;
                bool shown = Scale.IsMatch(cell.Text ?? "");
                row.EditText[key] = shown ? "1 : " + number.Value.ToString(CultureInfo.InvariantCulture) : number.Value.ToString(CultureInfo.InvariantCulture);
                return Staged;
            }

            if (kind == KindDouble)
            {
                if (text.Length == 0)
                {
                    reason = "a number is needed";
                    return Skipped;
                }
                if (text == (cell.Text ?? ""))
                {
                    Clear(row, key);
                    return Same;
                }
                row.Edits[key] = text;
                row.EditText[key] = text;
                return Staged;
            }

            if (kind == KindYesNo)
            {
                bool? state = ParseBool(text);
                if (state == null)
                {
                    reason = "'" + text + "' is not yes or no";
                    return Skipped;
                }
                long value = state.Value ? 1 : 0;
                long current = cell.Num != null && cell.Num.Value != 0 ? 1 : 0;
                if (value == current)
                {
                    Clear(row, key);
                    return Same;
                }
                row.Edits[key] = value;
                row.EditText[key] = state.Value ? "Yes" : "No";
                return Staged;
            }

            if (kind == KindChoice || kind == KindElement)
            {
                Option found = MatchOption(options, text);
                if (found == null)
                {
                    reason = "'" + text + "' is not one of the choices";
                    return Skipped;
                }
                if (cell.Num != null && found.Value == cell.Num.Value)
                {
                    Clear(row, key);
                    return Same;
                }
                row.Edits[key] = found.Value;
                row.EditText[key] = found.Label;
                return Staged;
            }

            reason = "cannot be edited from here";
            return Skipped;
        }

        // ------------------------------------------------------------------ keyword search

        public static List<string> KeywordWords(string query)
        {
            return (query ?? "").ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        /// <summary>Excel for Revit's rule: every word must appear somewhere in the cell, in any order, ignoring case.</summary>
        public static bool KeywordMatch(string text, string query)
        {
            List<string> words = KeywordWords(query);
            if (words.Count == 0) return true;
            string hay = (text ?? "").ToLowerInvariant();
            foreach (string w in words)
                if (hay.IndexOf(w, StringComparison.Ordinal) < 0) return false;
            return true;
        }

        // ------------------------------------------------------------------ clipboard - (row position, column position)

        /// <summary>Tab-separated text for a set of positions: the selected rows by the union of selected columns.</summary>
        public static string CopyText(ICollection<Pos> cells, Func<int, int, string> valueAt)
        {
            if (cells == null || cells.Count == 0) return "";
            List<int> rows = cells.Select(c => c.Row).Distinct().OrderBy(r => r).ToList();
            List<int> cols = cells.Select(c => c.Col).Distinct().OrderBy(c => c).ToList();
            var chosen = new HashSet<Pos>(cells);
            var lines = new List<string>();
            foreach (int r in rows)
            {
                var parts = new List<string>();
                foreach (int c in cols)
                {
                    if (chosen.Contains(new Pos(r, c)))
                    {
                        string value = valueAt(r, c) ?? "";
                        parts.Add(value.Replace("\t", " ").Replace("\r", " ").Replace("\n", " "));
                    }
                    else parts.Add("");
                }
                lines.Add(string.Join("\t", parts));
            }
            return string.Join("\r\n", lines);
        }

        /// <summary>Clipboard text into rows of cells. One trailing line break is what Excel adds, not an empty row.</summary>
        public static List<List<string>> ParseClipboard(string text)
        {
            var outList = new List<List<string>>();
            if (text == null) return outList;
            text = text.Replace("\r\n", "\n").Replace("\r", "\n");
            if (text.EndsWith("\n", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 1);
            if (text.Length == 0)
            {
                outList.Add(new List<string> { "" });
                return outList;
            }
            foreach (string line in text.Split('\n')) outList.Add(line.Split('\t').ToList());
            return outList;
        }

        /// <summary>
        /// Where each pasted value lands. One value: every selected cell. A block over a full rectangle it divides into
        /// evenly: tiled. Any other block: once, from the top-left of the selection. Nothing lands outside the grid.
        /// </summary>
        public static List<PasteCell> PastePlan(List<List<string>> block, ICollection<Pos> selected, int rowCount, int colCount)
        {
            var outList = new List<PasteCell>();
            if (block == null || block.Count == 0 || selected == null || selected.Count == 0) return outList;
            int height = block.Count;
            int width = block.Max(l => l.Count);
            if (width == 0) return outList;

            if (height == 1 && width == 1)
            {
                string value = block[0][0];
                foreach (Pos p in selected.OrderBy(p => p.Row).ThenBy(p => p.Col))
                    if (p.Row >= 0 && p.Row < rowCount && p.Col >= 0 && p.Col < colCount) outList.Add(new PasteCell(p.Row, p.Col, value));
                return outList;
            }

            int top = selected.Min(p => p.Row), left = selected.Min(p => p.Col);
            int selH = selected.Max(p => p.Row) - top + 1;
            int selW = selected.Max(p => p.Col) - left + 1;
            bool full = new HashSet<Pos>(selected).Count == selH * selW;

            if (full && selH % height == 0 && selW % width == 0 && (selH > height || selW > width))
            {
                for (int r = top; r < top + selH; r++)
                {
                    List<string> line = block[(r - top) % height];
                    for (int c = left; c < left + selW; c++)
                    {
                        int j = (c - left) % width;
                        if (j < line.Count && r < rowCount && c < colCount) outList.Add(new PasteCell(r, c, line[j]));
                    }
                }
                return outList;
            }

            for (int i = 0; i < block.Count; i++)
            {
                for (int j = 0; j < block[i].Count; j++)
                {
                    int r = top + i, c = left + j;
                    if (r < rowCount && c < colCount) outList.Add(new PasteCell(r, c, block[i][j]));
                }
            }
            return outList;
        }
    }

    public sealed class PlaneDef
    {
        public readonly string Key;
        public readonly PlanViewPlane Plane;
        public readonly string Label;

        public PlaneDef(string key, PlanViewPlane plane, string label)
        {
            Key = key;
            Plane = plane;
            Label = label;
        }
    }

    /// <summary>One plane of a view range: the level (id value) and the offset in feet.</summary>
    public struct PlaneValue : IEquatable<PlaneValue>
    {
        public readonly long Level;
        public readonly double Offset;

        public PlaneValue(long level, double offset)
        {
            Level = level;
            Offset = offset;
        }

        public bool Equals(PlaneValue other)
        {
            return Level == other.Level && Offset.Equals(other.Offset);
        }

        public override bool Equals(object obj)
        {
            return obj is PlaneValue && Equals((PlaneValue)obj);
        }

        public override int GetHashCode()
        {
            return Level.GetHashCode() * 397 ^ Offset.GetHashCode();
        }
    }

    /// <summary>A plan's view range: {plane key: (level value, offset in feet)}.</summary>
    public sealed class ViewRangeData : Dictionary<string, PlaneValue>
    {
        public ViewRangeData()
        {
        }

        public ViewRangeData(IDictionary<string, PlaneValue> other) : base(other)
        {
        }
    }

    public sealed class Option
    {
        public readonly long Value;
        public readonly string Label;

        public Option(long value, string label)
        {
            Value = value;
            Label = label;
        }
    }

    public struct Pos : IEquatable<Pos>
    {
        public readonly int Row;
        public readonly int Col;

        public Pos(int row, int col)
        {
            Row = row;
            Col = col;
        }

        public bool Equals(Pos other)
        {
            return Row == other.Row && Col == other.Col;
        }

        public override bool Equals(object obj)
        {
            return obj is Pos && Equals((Pos)obj);
        }

        public override int GetHashCode()
        {
            return Row * 7919 + Col;
        }
    }

    public struct PasteCell
    {
        public readonly int Row;
        public readonly int Col;
        public readonly string Text;

        public PasteCell(int row, int col, string text)
        {
            Row = row;
            Col = col;
            Text = text;
        }
    }

    public sealed class ColumnDef
    {
        public readonly string Key;
        public string Label;
        public string Group = "";
        public string Kind = VtmCore.KindReadOnly;
        /// <summary>[(value, label)] for choice / yesno / element.</summary>
        public List<Option> Options = new List<Option>();
        /// <summary>value to the ElementId it came from: writes use these, never an ElementId built from a number.</summary>
        public readonly Dictionary<long, ElementId> ElementIds = new Dictionary<long, ElementId>();
        public int Seen;            // templates carrying this parameter
        public int Controllable;    // templates listing it as controllable
        public double Width = 150;
        public bool Core;

        public ColumnDef(string key, string label)
        {
            Key = key;
            Label = label;
        }

        public string OptionLabel(long? value)
        {
            if (value == null) return null;
            foreach (Option o in Options)
                if (o.Value == value.Value) return o.Label;
            return null;
        }
    }

    /// <summary>One parameter on one template, as read.</summary>
    public sealed class Cell
    {
        public string Kind = VtmCore.KindReadOnly;
        public string Text = "";       // what the grid shows
        public string Str;             // text value
        public long? Num;              // int / yes-no / choice / element id value
        public double? Dbl;            // double value
        public bool Editable;
    }

    public sealed class TemplateRow
    {
        public readonly View View;
        public readonly ElementId Id;
        public readonly long IdValue;
        public string Name;
        public string ViewType = "";
        public int UsedViews;
        public int UsedDefaults;
        public List<string> UsedNames = new List<string>();
        public readonly Dictionary<string, Cell> Cells = new Dictionary<string, Cell>();
        public readonly HashSet<string> Controllable = new HashSet<string>();
        public HashSet<string> Controlled = new HashSet<string>();
        public readonly Dictionary<string, object> Edits = new Dictionary<string, object>();
        public readonly Dictionary<string, string> EditText = new Dictionary<string, string>();
        public readonly Dictionary<string, bool> FlagEdits = new Dictionary<string, bool>();
        public bool Marked;
        public ViewRangeData ViewRange;

        public TemplateRow(View view, string name)
        {
            View = view;
            Id = view.Id;
            IdValue = view.Id.Value;
            Name = name;
        }

        public int TotalUsed
        {
            get { return UsedViews + UsedDefaults; }
        }

        public bool Unused
        {
            get { return TotalUsed == 0; }
        }

        public bool Dirty
        {
            get { return Edits.Count > 0 || FlagEdits.Count > 0 || Marked; }
        }

        public string Display(string key, string mode)
        {
            string staged;
            if (key == VtmCore.KeyName) return EditText.TryGetValue(VtmCore.KeyName, out staged) ? staged : Name;
            if (key == VtmCore.KeyType) return ViewType;
            if (key == VtmCore.KeyUsed) return UsedViews.ToString(CultureInfo.InvariantCulture);
            if (key == VtmCore.KeyDefault) return UsedDefaults.ToString(CultureInfo.InvariantCulture);
            if (mode == VtmCore.ModeControlled)
            {
                if (!Controllable.Contains(key)) return "";
                bool state;
                if (!FlagEdits.TryGetValue(key, out state)) state = Controlled.Contains(key);
                return state ? VtmCore.Tick : VtmCore.Dash;
            }
            if (EditText.TryGetValue(key, out staged)) return staged;
            Cell cell;
            if (!Cells.TryGetValue(key, out cell)) return VtmCore.Em;
            return cell.Text;
        }

        public bool IsDirtyCell(string key, string mode)
        {
            if (mode == VtmCore.ModeControlled) return FlagEdits.ContainsKey(key);
            return Edits.ContainsKey(key);
        }

        public void ClearEdits()
        {
            Edits.Clear();
            EditText.Clear();
            FlagEdits.Clear();
            Marked = false;
        }
    }

    public sealed class VtmModel
    {
        public readonly List<TemplateRow> Rows = new List<TemplateRow>();
        public readonly Dictionary<string, ColumnDef> Columns = new Dictionary<string, ColumnDef>();
        public List<string> Order = new List<string>();
        public List<string> ViewTypes = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        /// <summary>Every view and view type read, so a delete in Revit that touches one can mark the table out of date.</summary>
        public readonly HashSet<long> KnownIds = new HashSet<long>();
        /// <summary>A column whose include tick is a different parameter's: View Range is included through PLAN_VIEW_RANGE.</summary>
        public readonly Dictionary<string, string> FlagKeys = new Dictionary<string, string>();
        public readonly Dictionary<long, ElementId> LevelIds = new Dictionary<long, ElementId>();
        public readonly Dictionary<long, string> LevelLabels = new Dictionary<long, string>();
        public readonly Dictionary<long, string> LevelSpecial = new Dictionary<long, string>();
    }
}
