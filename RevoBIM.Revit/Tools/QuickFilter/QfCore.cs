using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.QuickFilter
{
    /// <summary>
    /// Quick Filter's rules, with no Revit in them (port of qf_logic.py): filter names, the rows of the table, the
    /// graphics each filter carries, the filters Test and Apply will make, and when each button may be pressed.
    /// </summary>
    public static class QfCore
    {
        public const string ToolName = "Quick Filter";
        public const string Version = "1.5.0";

        public const string LinkPrefix = "L_";
        public const string RuleFamily = "family";
        public const string RuleType = "type";
        /// <summary>One filter, every ticked value OR'd.</summary>
        public const string GroupOne = "one";
        /// <summary>One filter per ticked row.</summary>
        public const string GroupEach = "each";
        /// <summary>The key of the one filter in <see cref="GroupOne"/>; a row's key otherwise.</summary>
        public const string OneKey = "__one__";
        public const string TestName = "QF test";
        public const string NameNeeded = "Type a name after L_ to continue";
        public const string NoOverride = "Override...";
        /// <summary>Characters Revit refuses in a filter name.</summary>
        public const string InvalidNameChars = "\\:{}[]|;<>?`~";

        /// <summary>BuiltInParameter names a rule may use, in order of preference.</summary>
        public static readonly Dictionary<string, string[]> RuleParams = new Dictionary<string, string[]>
        {
            { RuleFamily, new[] { "ALL_MODEL_FAMILY_NAME", "SYMBOL_FAMILY_NAME_PARAM" } },
            { RuleType, new[] { "ALL_MODEL_TYPE_NAME", "SYMBOL_NAME_PARAM" } },
        };

        public static string RuleLabel(string ruleMode)
        {
            return ruleMode == RuleType ? "Type Name" : "Family Name";
        }

        private static string Lower(string text)
        {
            return (text ?? "").ToLowerInvariant();
        }

        // ------------------------------------------------------------------ names

        /// <summary>The characters in the name that Revit refuses, in order, without repeats.</summary>
        public static List<char> BadCharsIn(string name)
        {
            return (name ?? "").Where(c => InvalidNameChars.IndexOf(c) >= 0).Distinct().ToList();
        }

        /// <summary>The name with every character Revit refuses taken out, trimmed.</summary>
        public static string Sanitise(string name)
        {
            return new string((name ?? "").Where(c => InvalidNameChars.IndexOf(c) < 0).ToArray()).Trim();
        }

        /// <summary>Someone typing "L_Pipes" into the box beside a fixed "L_" means "L_Pipes", not "L_L_Pipes".</summary>
        public static string StripLinkPrefix(string typed)
        {
            string text = (typed ?? "").Trim();
            while (text.StartsWith(LinkPrefix, StringComparison.OrdinalIgnoreCase)) text = text.Substring(LinkPrefix.Length).TrimStart();
            return text;
        }

        public static string FullName(bool isLinked, string typed)
        {
            return isLinked ? LinkPrefix + StripLinkPrefix(typed) : (typed ?? "").Trim();
        }

        /// <summary>What a host filter is called when the window opens: the one value, "first +N", or the category.</summary>
        public static string DefaultName(IEnumerable<string> values, IEnumerable<string> categories)
        {
            List<string> vals = DedupeValues(values);
            if (vals.Count == 1) return Sanitise(vals[0]);
            if (vals.Count > 1) return Sanitise(vals[0]) + " +" + (vals.Count - 1);
            string category = (categories ?? new string[0]).FirstOrDefault(c => !string.IsNullOrEmpty(c));
            return category == null ? "" : Sanitise(category);
        }

        /// <summary>The name, or "name (1)", "name (2)"... whichever is free. Revit compares filter names without case.</summary>
        public static string UniqueName(string name, ICollection<string> takenLower)
        {
            if (takenLower == null || !takenLower.Contains(Lower(name))) return name;
            int n = 1;
            while (takenLower.Contains(Lower(name + " (" + n + ")"))) n++;
            return name + " (" + n + ")";
        }

        /// <summary>A row's own filter name: base and value joined with _, L_ in front for a link. A host row with no base is its value.</summary>
        public static string RowDefaultName(bool isLinked, string baseName, string value)
        {
            string b = isLinked ? StripLinkPrefix(baseName) : (baseName ?? "").Trim();
            string v = Sanitise(value);
            if (isLinked) return b.Length == 0 ? "" : LinkPrefix + b + "_" + v;
            return b.Length == 0 ? v : b + "_" + v;
        }

        /// <summary>
        /// "" when the name can be used, else why not. A name already in the project is not refused here:
        /// <see cref="BuildSpecs"/> gives it a (1) suffix.
        /// </summary>
        public static string CheckFullName(string name, bool isLinked)
        {
            string n = (name ?? "").Trim();
            string rest = isLinked ? StripLinkPrefix(n) : n;
            if (rest.Length == 0) return isLinked ? NameNeeded : "Give the filter a name to continue";
            List<char> bad = BadCharsIn(n);
            return bad.Count == 0 ? "" : "A filter name cannot contain  " + string.Join(" ", bad);
        }

        // ------------------------------------------------------------------ values and rules

        /// <summary>
        /// Trimmed, blanks and repeats dropped (first spelling and order kept). Revit's "contains" ignores case, so
        /// "Pipe" and "PIPE" are the same rule.
        /// </summary>
        public static List<string> DedupeValues(IEnumerable<string> values)
        {
            var seen = new HashSet<string>();
            var result = new List<string>();
            foreach (string value in values ?? new string[0])
            {
                string text = (value ?? "").Trim();
                if (text.Length > 0 && seen.Add(Lower(text))) result.Add(text);
            }
            return result;
        }

        /// <summary>One row per category and value (the family or the type name), sorted by category then value, with how many elements each holds.</summary>
        public static List<QfGroup> GroupRows(IEnumerable<QfItem> items, string ruleMode)
        {
            var groups = new Dictionary<string, QfGroup>();
            foreach (QfItem item in items ?? new QfItem[0])
            {
                string category = (item.Category ?? "").Trim();
                string value = ((ruleMode == RuleType ? item.Type : item.Family) ?? "").Trim();
                if (value.Length == 0) continue;
                string key = RowKey(category, value);
                QfGroup group;
                if (!groups.TryGetValue(key, out group))
                    groups[key] = group = new QfGroup { Key = key, Category = category, CategoryId = item.CategoryId, Value = value };
                group.Count++;
            }
            return groups.Values.OrderBy(g => Lower(g.Category), StringComparer.Ordinal).ThenBy(g => Lower(g.Value), StringComparer.Ordinal).ToList();
        }

        public static string RowKey(string category, string value)
        {
            return Lower(category) + "|" + Lower(value);
        }

        public static string RulePreview(string ruleMode, IEnumerable<string> values)
        {
            List<string> vals = DedupeValues(values);
            if (vals.Count == 0) return "No values ticked";
            return RuleLabel(ruleMode) + " " + string.Join("  OR  ", vals.Select(v => "contains \"" + v + "\""));
        }

        /// <summary>The first preferred parameter every one of the categories can be filtered by, or null.</summary>
        public static string ChooseParam(string ruleMode, IDictionary<long, HashSet<string>> paramsByCat, IEnumerable<long> categoryIds)
        {
            HashSet<string> common = null;
            foreach (long id in categoryIds)
            {
                HashSet<string> names;
                if (paramsByCat == null || !paramsByCat.TryGetValue(id, out names)) names = new HashSet<string>();
                if (common == null) common = new HashSet<string>(names);
                else common.IntersectWith(names);
            }
            if (common == null) return null;
            return RuleParams[ruleMode == RuleType ? RuleType : RuleFamily].FirstOrDefault(common.Contains);
        }

        /// <summary>A category id read from a linked model means the same in the host only when it is built in (negative).</summary>
        public static bool LinkedCategoryOk(long categoryId)
        {
            return categoryId < 0;
        }

        // ------------------------------------------------------------------ what the footer buttons may do

        public static QfTargetState TargetState(QfViewInfo view)
        {
            var state = new QfTargetState();
            if (view == null || !view.OverridesAllowed)
            {
                state.ViewReason = state.TemplateReason = "This view cannot take filters";
                return state;
            }
            state.CanTest = true;
            state.CanTemplate = view.TemplateValid;
            if (!view.TemplateValid) state.TemplateReason = "This view has no view template";
            if (view.TemplateValid && view.TemplateControlsFilters)
                state.ViewReason = "View template \"" + view.TemplateName + "\" controls filters - apply to the template";
            else state.CanView = true;
            // with a template on the view the template is the usual target; without one, the view
            state.TemplatePrimary = view.TemplateValid;
            return state;
        }

        /// <summary>
        /// What a test proved: the categories, rule, values and graphics of every filter, not their names, so typing the
        /// final L_ name after a test (or renaming a row) does not ask for another test. Null with nothing to test.
        /// </summary>
        public static string SpecSignature(IList<QfSpec> specs)
        {
            if (specs == null || specs.Count == 0) return null;
            return string.Join("\n", specs
                .Select(s => s.Key + "\t" + string.Join("|", s.CategoryNames) + "\t" + s.ParamName + "\t" +
                             string.Join("|", s.Values.Select(Lower)) + "\t" + s.Graphics.Signature())
                .OrderBy(line => line, StringComparer.Ordinal));
        }

        /// <summary>
        /// Why Apply to View (or View Template) is locked; empty when it is not. Apply unlocks only once Test in View has
        /// run on exactly what is in the table now.
        /// </summary>
        public static List<string> ApplyReasons(bool template, IEnumerable<string> nameErrors, QfTargetState state, bool busy,
                                                string testedSignature, string signature)
        {
            var reasons = new List<string>();
            if (!(template ? state.CanTemplate : state.CanView))
            {
                string why = template ? state.TemplateReason : state.ViewReason;
                reasons.Add(why.Length > 0 ? why : "Not available on this view");
            }
            if (testedSignature == null) reasons.Add("Press Test in View first - apply unlocks after a successful test");
            else if (signature != testedSignature) reasons.Add("The table has changed since the test - press Update Test, then apply");
            foreach (string error in nameErrors ?? new string[0])
                if (!reasons.Contains(error)) reasons.Add(error);
            if (busy) reasons.Add("Revit is still working on the last request");
            return reasons;
        }

        // ------------------------------------------------------------------ the filters Test and Apply will make

        /// <summary>
        /// The filters the table describes. With <paramref name="forTest"/> a linked filter that has no name yet gets a
        /// temporary "L_QF test" name so it can be tried before it is named; Apply always needs the real name. A name
        /// already used in the project (by a filter this window did not make) or twice in one batch becomes "name (1)",
        /// "name (2)"...; Notes says which.
        /// </summary>
        public static QfBuild BuildSpecs(string group, bool isLinked, string baseName, IEnumerable<QfRowInput> rows, QfGraphics allGraphics,
                                         string ruleMode, IDictionary<long, HashSet<string>> paramsByCat, IEnumerable<string> existingLower,
                                         IEnumerable<string> ownLower, bool forTest)
        {
            var build = new QfBuild();
            var taken = new HashSet<string>(existingLower ?? new string[0]);
            taken.ExceptWith(ownLower ?? new string[0]);
            List<QfRowInput> live = (rows ?? new QfRowInput[0]).Where(r => r.Ticked && (r.Value ?? "").Trim().Length > 0).ToList();
            if (live.Count == 0)
            {
                build.Errors.Add("No values ticked");
                return build;
            }

            if (group != GroupEach)
            {
                var ids = new List<long>();
                var names = new List<string>();
                foreach (QfRowInput row in live)
                {
                    if (ids.Contains(row.CategoryId)) continue;
                    ids.Add(row.CategoryId);
                    names.Add(row.Category);
                }
                string name = FullName(isLinked, baseName);
                string why = CheckFullName(name, isLinked);
                if (why.Length > 0 && forTest && isLinked && StripLinkPrefix(baseName).Length == 0)
                {
                    name = UniqueName(LinkPrefix + TestName, taken);
                    why = "";
                }
                if (why.Length > 0) build.Errors.Add(why);
                else name = Free(name, taken, build.Notes);
                string param = ChooseParam(ruleMode, paramsByCat, ids);
                if (param == null) build.Errors.Add(RuleLabel(ruleMode) + " cannot be filtered across " + string.Join(", ", names));
                build.Specs.Add(new QfSpec
                {
                    Key = OneKey, Name = name, CategoryIds = ids, CategoryNames = names, ParamName = param,
                    Values = DedupeValues(live.Select(r => r.Value)), Graphics = (allGraphics ?? new QfGraphics()).Clone(),
                });
                return build;
            }

            // one filter per row: a name used by an earlier row of this batch is taken too
            foreach (QfRowInput row in live)
            {
                bool typed = (row.Name ?? "").Trim().Length > 0;
                string name = typed ? FullName(isLinked, row.Name) : RowDefaultName(isLinked, baseName, row.Value);
                string why = CheckFullName(name, isLinked);
                if (why.Length > 0 && forTest && isLinked && StripLinkPrefix(name).Length == 0)
                {
                    name = UniqueName(LinkPrefix + TestName + "_" + Sanitise(row.Value), taken);
                    why = "";
                }
                if (why.Length == 0) name = Free(name, taken, build.Notes);
                taken.Add(Lower(name));
                string param = ChooseParam(ruleMode, paramsByCat, new[] { row.CategoryId });
                if (why.Length == 0 && param == null) why = RuleLabel(ruleMode) + " cannot be filtered on " + row.Category;
                if (why.Length > 0) build.RowErrors[row.Key] = why;
                build.Specs.Add(new QfSpec
                {
                    Key = row.Key, Name = name, CategoryIds = new List<long> { row.CategoryId }, CategoryNames = new List<string> { row.Category },
                    ParamName = param, Values = new List<string> { row.Value.Trim() }, Graphics = (row.Graphics ?? new QfGraphics()).Clone(),
                });
            }
            if (build.RowErrors.Count > 0) build.Errors.Add(build.RowErrors.Count + " row(s) need attention");
            return build;
        }

        private static string Free(string name, ICollection<string> taken, List<string> notes)
        {
            string free = UniqueName(name, taken);
            if (free != name) notes.Add("\"" + name + "\" already exists - will be \"" + free + "\"");
            return free;
        }

        /// <summary>
        /// Row selection as in Revit's own tables. A plain click selects one row (and clears it when it was the only one);
        /// Ctrl toggles; Shift selects the range from the anchor, added to the selection with Ctrl.
        /// </summary>
        public static List<string> SelectRows(IList<string> keys, IList<string> selected, string clicked, string anchor, bool ctrl, bool shift)
        {
            var current = new List<string>(selected ?? new string[0]);
            if (shift && anchor != null && keys.Contains(anchor) && keys.Contains(clicked))
            {
                int a = keys.IndexOf(anchor), b = keys.IndexOf(clicked);
                List<string> range = keys.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1).ToList();
                return ctrl ? current.Concat(range.Where(k => !current.Contains(k))).ToList() : range;
            }
            if (ctrl)
            {
                if (!current.Remove(clicked)) current.Add(clicked);
                return current;
            }
            if (current.Count == 1 && current[0] == clicked) return new List<string>();
            return new List<string> { clicked };
        }

        /// <summary>
        /// Filters this window made for a test that match nothing on screen any more (the grouping changed, a row was
        /// unticked) and were never applied: removed, so tests do not litter the project.
        /// </summary>
        public static List<string> StaleKeys(IEnumerable<string> created, ICollection<string> applied, ICollection<string> current)
        {
            return created.Where(k => !applied.Contains(k) && !current.Contains(k)).ToList();
        }

        // ------------------------------------------------------------------ cells of the table

        /// <summary>(ok, value) for what was typed in a transparency box. Blank is no override.</summary>
        public static bool ParseTransparency(string text, out int? value)
        {
            value = null;
            string t = (text ?? "").Trim().TrimEnd('%').Trim();
            if (t.Length == 0) return true;
            double number;
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out number)) return false;
            if (double.IsNaN(number) || number < 0 || number > 100) return false;
            value = (int)number;
            return true;
        }

        /// <summary>What a Lines or Patterns cell shows: its text, a colour to draw beside it (or none), and whether anything is overridden.</summary>
        public static string CellSummary(QfGraphics g, QfCell cell, IDictionary<long, string> patternNames, out QfRgb? colour, out bool overridden)
        {
            colour = null;
            overridden = g.Overridden(cell);
            if (!overridden) return NoOverride;
            QfLine line = g.Line(cell);
            if (line != null)
            {
                var parts = new List<string>();
                if (line.Weight != null) parts.Add("w" + line.Weight);
                if (line.Pattern != null) parts.Add(PatternName(patternNames, line.Pattern.Value, "pattern"));
                colour = line.Color;
                return parts.Count == 0 ? "Colour" : string.Join(" ", parts);
            }
            QfFill[] fills = g.Fills(cell);
            if (fills[0].Visible == false && fills[1].Visible == false) return "Hidden";
            foreach (QfFill fill in fills)
            {
                if (fill.Pattern == null && fill.Color == null) continue;
                colour = fill.Color;
                string label = fill.Pattern == null ? "" : PatternName(patternNames, fill.Pattern.Value, "");
                return label.Length == 0 ? "Colour" : label;
            }
            return fills[0].Visible == true || fills[1].Visible == true ? "Shown" : "Hidden";
        }

        private static string PatternName(IDictionary<long, string> names, long id, string fallback)
        {
            string name;
            return names != null && names.TryGetValue(id, out name) ? name : fallback;
        }
    }

    // ---------------------------------------------------------------------- graphics

    /// <summary>A colour as Revit takes it.</summary>
    public struct QfRgb : IEquatable<QfRgb>
    {
        public readonly byte R, G, B;

        public QfRgb(byte r, byte g, byte b)
        {
            R = r;
            G = g;
            B = b;
        }

        /// <summary>RRGGBB, no hash.</summary>
        public string Code()
        {
            return R.ToString("X2", CultureInfo.InvariantCulture) + G.ToString("X2", CultureInfo.InvariantCulture) + B.ToString("X2", CultureInfo.InvariantCulture);
        }

        public string Hex()
        {
            return "#" + Code();
        }

        /// <summary>#RRGGBB or RRGGBB; null for anything else.</summary>
        public static QfRgb? Parse(string text)
        {
            string t = (text ?? "").Trim().TrimStart('#');
            byte r, g, b;
            if (t.Length != 6 || !Part(t, 0, out r) || !Part(t, 2, out g) || !Part(t, 4, out b)) return null;
            return new QfRgb(r, g, b);
        }

        private static bool Part(string text, int at, out byte value)
        {
            return byte.TryParse(text.Substring(at, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        public bool Equals(QfRgb other)
        {
            return R == other.R && G == other.G && B == other.B;
        }

        public override bool Equals(object obj)
        {
            return obj is QfRgb && Equals((QfRgb)obj);
        }

        public override int GetHashCode()
        {
            return (R << 16) | (G << 8) | B;
        }
    }

    /// <summary>The Lines and Patterns cells of the table (Revit's Visibility/Graphics, Filters tab).</summary>
    public enum QfCell
    {
        ProjLine,
        ProjPattern,
        CutLine,
        CutPattern,
    }

    /// <summary>A line override. A null field is "no override", as in Revit's own dialog. A pattern is its element id.</summary>
    public sealed class QfLine
    {
        public QfRgb? Color;
        public long? Pattern;
        public int? Weight;

        public bool Any
        {
            get { return Color != null || Pattern != null || Weight != null; }
        }

        public void Clear()
        {
            Color = null;
            Pattern = null;
            Weight = null;
        }

        public QfLine Clone()
        {
            return (QfLine)MemberwiseClone();
        }
    }

    /// <summary>A foreground or background pattern override. A null field is "no override".</summary>
    public sealed class QfFill
    {
        public bool? Visible;
        public QfRgb? Color;
        public long? Pattern;

        public bool Any
        {
            get { return Visible != null || Color != null || Pattern != null; }
        }

        public void Clear()
        {
            Visible = null;
            Color = null;
            Pattern = null;
        }

        public QfFill Clone()
        {
            return (QfFill)MemberwiseClone();
        }
    }

    /// <summary>
    /// What a filter does in a view. Fresh, nothing is overridden: what a newly added filter gets in Revit, except
    /// visibility, which this tool starts switched off.
    /// </summary>
    public sealed class QfGraphics
    {
        public bool Enabled = true;
        public bool Visible;
        public bool Halftone;
        public int? Transparency;
        public QfLine ProjLine = new QfLine(), CutLine = new QfLine();
        public QfFill ProjFg = new QfFill(), ProjBg = new QfFill(), CutFg = new QfFill(), CutBg = new QfFill();

        /// <summary>The line a Lines cell edits; null for a Patterns cell.</summary>
        public QfLine Line(QfCell cell)
        {
            return cell == QfCell.ProjLine ? ProjLine : cell == QfCell.CutLine ? CutLine : null;
        }

        /// <summary>The foreground and background a Patterns cell edits; null for a Lines cell.</summary>
        public QfFill[] Fills(QfCell cell)
        {
            return cell == QfCell.ProjPattern ? new[] { ProjFg, ProjBg } : cell == QfCell.CutPattern ? new[] { CutFg, CutBg } : null;
        }

        public bool Overridden(QfCell cell)
        {
            QfLine line = Line(cell);
            return line != null ? line.Any : Fills(cell).Any(f => f.Any);
        }

        public void Clear(QfCell cell)
        {
            QfLine line = Line(cell);
            if (line != null) line.Clear();
            else foreach (QfFill fill in Fills(cell)) fill.Clear();
        }

        public QfGraphics Clone()
        {
            var copy = (QfGraphics)MemberwiseClone();
            copy.ProjLine = ProjLine.Clone();
            copy.CutLine = CutLine.Clone();
            copy.ProjFg = ProjFg.Clone();
            copy.ProjBg = ProjBg.Clone();
            copy.CutFg = CutFg.Clone();
            copy.CutBg = CutBg.Clone();
            return copy;
        }

        private IEnumerable<KeyValuePair<string, QfLine>> Lines()
        {
            yield return new KeyValuePair<string, QfLine>("proj_line", ProjLine);
            yield return new KeyValuePair<string, QfLine>("cut_line", CutLine);
        }

        private IEnumerable<KeyValuePair<string, QfFill>> AllFills()
        {
            yield return new KeyValuePair<string, QfFill>("proj_fg", ProjFg);
            yield return new KeyValuePair<string, QfFill>("proj_bg", ProjBg);
            yield return new KeyValuePair<string, QfFill>("cut_fg", CutFg);
            yield return new KeyValuePair<string, QfFill>("cut_bg", CutBg);
        }

        private List<string> Parts(bool withPatterns)
        {
            var parts = new List<string> { "enabled:" + (Enabled ? "1" : "0"), "visible:" + (Visible ? "1" : "0"), "halftone:" + (Halftone ? "1" : "0") };
            if (Transparency != null) parts.Add("transparency:" + Transparency);
            foreach (var pair in Lines())
            {
                if (pair.Value.Color != null) parts.Add(pair.Key + ".color:" + pair.Value.Color.Value.Code());
                if (pair.Value.Weight != null) parts.Add(pair.Key + ".weight:" + pair.Value.Weight);
                if (withPatterns && pair.Value.Pattern != null) parts.Add(pair.Key + ".pattern:" + pair.Value.Pattern);
            }
            foreach (var pair in AllFills())
            {
                if (pair.Value.Color != null) parts.Add(pair.Key + ".color:" + pair.Value.Color.Value.Code());
                if (pair.Value.Visible != null) parts.Add(pair.Key + ".visible:" + (pair.Value.Visible.Value ? "1" : "0"));
                if (withPatterns && pair.Value.Pattern != null) parts.Add(pair.Key + ".pattern:" + pair.Value.Pattern);
            }
            return parts;
        }

        /// <summary>Everything, patterns included: two filters with the same signature draw the same.</summary>
        public string Signature()
        {
            return string.Join(",", Parts(true));
        }

        /// <summary>Compact text for the settings file. Patterns are element ids of one project, so they are not carried between sessions.</summary>
        public string ToText()
        {
            return string.Join(",", Parts(false));
        }

        public static QfGraphics FromText(string text, bool visibleDefault)
        {
            var g = new QfGraphics { Visible = visibleDefault };
            Dictionary<string, QfLine> lines = g.Lines().ToDictionary(p => p.Key, p => p.Value);
            Dictionary<string, QfFill> fills = g.AllFills().ToDictionary(p => p.Key, p => p.Value);
            foreach (string part in (text ?? "").Split(','))
            {
                int colon = part.IndexOf(':');
                if (colon < 0) continue;
                string key = part.Substring(0, colon).Trim(), value = part.Substring(colon + 1).Trim();
                int dot = key.IndexOf('.');
                if (dot < 0)
                {
                    int? transparency;
                    if (key == "enabled") g.Enabled = value == "1";
                    else if (key == "visible") g.Visible = value == "1";
                    else if (key == "halftone") g.Halftone = value == "1";
                    else if (key == "transparency" && QfCore.ParseTransparency(value, out transparency)) g.Transparency = transparency;
                    continue;
                }
                string group = key.Substring(0, dot), field = key.Substring(dot + 1);
                QfLine line;
                QfFill fill;
                int weight;
                if (lines.TryGetValue(group, out line))
                {
                    if (field == "color") line.Color = QfRgb.Parse(value);
                    else if (field == "weight" && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out weight) && weight >= 1 && weight <= 16)
                        line.Weight = weight;
                }
                else if (fills.TryGetValue(group, out fill))
                {
                    if (field == "color") fill.Color = QfRgb.Parse(value);
                    else if (field == "visible") fill.Visible = value == "1";
                }
            }
            return g;
        }
    }

    // ---------------------------------------------------------------------- what passes between the window and Revit

    /// <summary>One selected element, as far as a filter is concerned.</summary>
    public sealed class QfItem
    {
        public string Category = "";
        public long CategoryId;
        public string Family = "";
        public string Type = "";
        /// <summary>Inside a linked model.</summary>
        public bool Linked;
        /// <summary>Which element this is (link instance and element id), so the same one added twice counts once. "" when not known.</summary>
        public string Ref = "";
    }

    /// <summary>
    /// What the filter is based on: the elements selected when the tool opened plus any added since, in this model, inside
    /// links, or both. A view filter catches host and linked elements alike; only the name differs.
    /// </summary>
    public sealed class QfSelection
    {
        /// <summary>Every element is inside a link: the filters are named L_... With any host element they are named as host filters.</summary>
        public bool IsLinked
        {
            get { return Items.Count > 0 && Items.All(i => i.Linked); }
        }

        public bool HasLinked
        {
            get { return Items.Any(i => i.Linked); }
        }

        public List<QfItem> Items = new List<QfItem>();

        /// <summary>Adds what was picked to what is here; an element already here is not counted again. Returns how many were new.</summary>
        public int Add(QfSelection more)
        {
            if (more == null) return 0;
            var have = new HashSet<string>(Items.Where(i => i.Ref.Length > 0).Select(i => i.Ref));
            int added = 0;
            foreach (QfItem item in more.Items)
            {
                if (item.Ref.Length > 0 && !have.Add(item.Ref)) continue;
                Items.Add(item);
                added++;
            }
            foreach (string link in more.Links)
                if (!Links.Contains(link)) Links.Add(link);
            foreach (KeyValuePair<long, HashSet<string>> pair in more.ParamsByCat)
                if (!ParamsByCat.ContainsKey(pair.Key)) ParamsByCat[pair.Key] = pair.Value;
            return added;
        }

        /// <summary>The titles of the linked models the elements are in.</summary>
        public List<string> Links = new List<string>();
        /// <summary>Why elements were left out, and how many for each reason.</summary>
        public Dictionary<string, int> Skipped = new Dictionary<string, int>();
        /// <summary>Per category, the rule parameters (<see cref="QfCore.RuleParams"/>) it can be filtered by.</summary>
        public Dictionary<long, HashSet<string>> ParamsByCat = new Dictionary<long, HashSet<string>>();

        public void Skip(string why, int count = 1)
        {
            int n;
            Skipped.TryGetValue(why, out n);
            Skipped[why] = n + count;
        }
    }

    /// <summary>A row of the table before it is drawn: a category and a family or type name in it.</summary>
    public sealed class QfGroup
    {
        public string Key = "";
        public string Category = "";
        public long CategoryId;
        public string Value = "";
        public int Count;
    }

    /// <summary>A row of the table as <see cref="QfCore.BuildSpecs"/> reads it.</summary>
    public sealed class QfRowInput
    {
        public string Key = "";
        public string Category = "";
        public long CategoryId;
        public string Value = "";
        public bool Ticked;
        /// <summary>The filter name typed on the row; blank to use the default.</summary>
        public string Name;
        public QfGraphics Graphics;
    }

    /// <summary>One filter to make: its name, categories, rule and graphics.</summary>
    public sealed class QfSpec
    {
        public string Key = "";
        public string Name = "";
        public List<long> CategoryIds = new List<long>();
        public List<string> CategoryNames = new List<string>();
        /// <summary>The BuiltInParameter name the rule tests; null when the categories share none.</summary>
        public string ParamName;
        public List<string> Values = new List<string>();
        public QfGraphics Graphics = new QfGraphics();
    }

    public sealed class QfBuild
    {
        public List<QfSpec> Specs = new List<QfSpec>();
        public List<string> Errors = new List<string>();
        public Dictionary<string, string> RowErrors = new Dictionary<string, string>();
        public List<string> Notes = new List<string>();
    }

    /// <summary>The view the filters go on, and its view template.</summary>
    public sealed class QfViewInfo
    {
        public long? ViewId;
        public string Name = "";
        public bool OverridesAllowed;
        public bool TemplateValid;
        public long? TemplateId;
        public string TemplateName = "";
        public bool TemplateControlsFilters;
    }

    public sealed class QfTargetState
    {
        public bool CanTest, CanView, CanTemplate;
        public string ViewReason = "", TemplateReason = "";
        /// <summary>Apply to View Template is the green button (the view has a template); otherwise Apply to View.</summary>
        public bool TemplatePrimary;
    }

    public sealed class QfPattern
    {
        public long Id;
        public string Name = "";
        public bool Solid;
        /// <summary>Drafting or Model, for a fill pattern.</summary>
        public string Target = "";
    }

    /// <summary>The project's line and fill patterns, for the override editor.</summary>
    public sealed class QfPatterns
    {
        public List<QfPattern> Lines = new List<QfPattern>();
        public List<QfPattern> Fills = new List<QfPattern>();
    }

    /// <summary>What a request to Revit came back with.</summary>
    public sealed class QfResult
    {
        public bool Ok;
        public string Message = "";
        /// <summary>Every filter name in the project, lower case; null when the request did not read them.</summary>
        public HashSet<string> Names;
        /// <summary>The names of the filters this window made, lower case.</summary>
        public HashSet<string> Own;
        public QfViewInfo View;
        public QfSelection Data;

        public static QfResult Fail(string message)
        {
            return new QfResult { Message = message ?? "" };
        }

        public static QfResult Done(string message = "")
        {
            return new QfResult { Ok = true, Message = message ?? "" };
        }
    }

    // ---------------------------------------------------------------------- settings and log

    /// <summary>
    /// %APPDATA%\RevoBIM\quick_filter.txt, key=value lines: the file and keys of the pyRevit tool, so its choices carry
    /// over. A missing or damaged file falls back key by key.
    /// </summary>
    public static class QfSettings
    {
        public const string FileName = "quick_filter.txt";
        private const string SettingsVersion = "2";

        private static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", SettingsVersion },
            { "theme_mode", "auto" },
            { "rule_mode", QfCore.RuleFamily },
            { "group_mode", QfCore.GroupOne },
            { "visible", "0" },
            { "all_graphics", "" },
            { "debug", "1" },
        };

        private static Dictionary<string, string> values = new Dictionary<string, string>(Defaults);

        public static string FilePath()
        {
            return Path.Combine(RevoBuild.DataDir(), FileName);
        }

        public static void Load()
        {
            var read = new Dictionary<string, string>(Defaults);
            try
            {
                if (File.Exists(FilePath()))
                {
                    foreach (string raw in File.ReadAllLines(FilePath(), Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        int eq = line.IndexOf('=');
                        if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || eq < 0) continue;
                        string key = line.Substring(0, eq).Trim();
                        if (Defaults.ContainsKey(key)) read[key] = line.Substring(eq + 1).Trim();
                    }
                }
            }
            catch (Exception)
            {
            }
            if (read["theme_mode"] != "dark" && read["theme_mode"] != "light") read["theme_mode"] = "auto";
            if (read["rule_mode"] != QfCore.RuleType) read["rule_mode"] = QfCore.RuleFamily;
            if (read["group_mode"] != QfCore.GroupEach) read["group_mode"] = QfCore.GroupOne;
            if (read["visible"] != "1") read["visible"] = "0";
            read["settings_version"] = SettingsVersion;
            values = read;
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                IEnumerable<string> lines = Defaults.Keys.OrderBy(k => k, StringComparer.Ordinal)
                    .Select(k => k + "=" + Get(k).Replace("\r", " ").Replace("\n", " "));
                File.WriteAllText(FilePath(), string.Join("\n", lines) + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static string Get(string key)
        {
            string value;
            return values.TryGetValue(key, out value) ? value ?? "" : "";
        }

        public static void Set(string key, string value)
        {
            values[key] = value ?? "";
        }

        /// <summary>The graphics the Filter settings (or All rows) line opens with. Before 1.1.0 only the visibility was kept.</summary>
        public static QfGraphics AllGraphics()
        {
            return QfGraphics.FromText(Get("all_graphics"), Get("visible") == "1");
        }

        public static void SetAllGraphics(QfGraphics graphics)
        {
            Set("all_graphics", graphics.ToText());
            Set("visible", graphics.Visible ? "1" : "0");
        }
    }

    /// <summary>
    /// The debug log, %APPDATA%\RevoBIM\quick_filter_debug.txt: a fresh file each time the window opens, each line
    /// written as it happens so a crash loses nothing. On unless the settings file says debug=0.
    /// </summary>
    public static class QfLog
    {
        public const string DebugFile = "quick_filter_debug.txt";
        public const string ErrorFile = "quick_filter_last_error.txt";

        public static bool Enabled = true;

        public static string FilePath()
        {
            return Path.Combine(RevoBuild.DataDir(), DebugFile);
        }

        public static string ErrorPath()
        {
            return Path.Combine(RevoBuild.DataDir(), ErrorFile);
        }

        public static void Begin(params string[] header)
        {
            if (!Enabled) return;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(FilePath(), string.Join("\n", header) + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static void Add(string text)
        {
            if (!Enabled) return;
            try
            {
                File.AppendAllText(FilePath(), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + (text ?? "") + "\n",
                                   new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
