using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.DuctAccessoryResize
{
    /// <summary>
    /// Duct Accessory Resize - version, settings, the rules for a row, the parameter picker's ranking, formula drivers,
    /// type names and batching (port of dar_core.py). Nothing in here touches Revit: the Revit side (DarRevit) hands in
    /// rows and gets decisions back. Sizes are mm, keyed "w", "h", "d"; a dimension that could not be read is absent.
    /// Theme, drawer and easter egg arithmetic are not here: the window uses the house chrome (Helpers\RevoChrome.cs).
    /// </summary>
    public static class DarCore
    {
        public const string Version = "1.5.0";
        public const string ToolName = "Duct Accessory Resize";

        public const double MmPerFoot = 304.8;
        public const double ToleranceMm = 0.5;
        public const double MinSizeMm = 1.0;
        public const double MaxSizeMm = 10000.0;

        public const string ShapeRect = "rect";
        public const string ShapeRound = "round";

        public const string KindDuct = "duct";
        public const string KindAcc = "accessory";
        public const string KindTerm = "terminal";
        public static readonly string[] FamilyKinds = { KindAcc, KindTerm };
        public static readonly string[] AllDims = { "w", "h", "d" };

        public static readonly Dictionary<string, string> KindLabel = new Dictionary<string, string>
        {
            { KindAcc, "Duct Accessory" }, { KindTerm, "Air Terminal" },
        };
        public static readonly Dictionary<string, string> KindWord = new Dictionary<string, string>
        {
            { KindAcc, "duct accessory" }, { KindTerm, "air terminal" },
        };
        public static readonly Dictionary<string, string> KindInclude = new Dictionary<string, string>
        {
            { KindAcc, "include_accessories" }, { KindTerm, "include_terminals" },
        };
        public static readonly Dictionary<string, string> DimNames = new Dictionary<string, string>
        {
            { "w", "Width" }, { "h", "Height" }, { "d", "Diameter" },
        };
        /// <summary>kind -> dimension -> the setting holding that dimension's parameter name.</summary>
        public static readonly Dictionary<string, Dictionary<string, string>> KindSetting = new Dictionary<string, Dictionary<string, string>>
        {
            { KindAcc, new Dictionary<string, string> { { "w", "acc_width" }, { "h", "acc_height" }, { "d", "acc_diameter" } } },
            { KindTerm, new Dictionary<string, string> { { "w", "term_width" }, { "h", "term_height" }, { "d", "term_diameter" } } },
        };

        /// <summary>The parameter sections start folded every time the tool opens; opening one lasts the session.</summary>
        public const bool SectionsStartOpen = false;

        private static readonly Dictionary<string, Dictionary<string, string[]>> ParamCandidates = new Dictionary<string, Dictionary<string, string[]>>
        {
            {
                KindAcc, new Dictionary<string, string[]>
                {
                    { "w", new[] { "Duct Width", "Width", "BGL_Duct Width", "BGL_Width", "W" } },
                    { "h", new[] { "Duct Height", "Height", "BGL_Duct Height", "BGL_Height", "H" } },
                    { "d", new[] { "Duct Diameter", "Diameter", "BGL_Duct Diameter", "BGL_Diameter", "D" } },
                }
            },
            {
                // an air terminal is sized at its neck, so the neck names come first
                KindTerm, new Dictionary<string, string[]>
                {
                    { "w", new[] { "Neck Width", "Duct Width", "BGL_Neck Width", "BGL_Duct Width", "Width", "BGL_Width" } },
                    { "h", new[] { "Neck Height", "Duct Height", "BGL_Neck Height", "BGL_Duct Height", "Height", "BGL_Height" } },
                    { "d", new[] { "Neck Diameter", "Duct Diameter", "BGL_Neck Diameter", "BGL_Duct Diameter", "Diameter", "BGL_Diameter" } },
                }
            },
        };
        private static readonly Dictionary<string, string> ParamKeyword = new Dictionary<string, string>
        {
            { "w", "width" }, { "h", "height" }, { "d", "diameter" },
        };
        /// <summary>Names containing these are never a size, even if they contain "width".</summary>
        private static readonly string[] ParamNotSize = { "offset", "elevation", "length", "insulation", "lining", "radius", "clearance", "access" };

        /// <summary>The states Resize acts on: orange will change, flip will change turned to match the segment.</summary>
        public static readonly string[] ChangeStates = { "orange", "flip" };

        public static string[] Dims(string shape)
        {
            return shape == ShapeRound ? new[] { "d" } : new[] { "w", "h" };
        }

        // ============================================================
        // small helpers
        // ============================================================

        public static double MmToFt(double mm) { return mm / MmPerFoot; }

        public static double FtToMm(double ft) { return ft * MmPerFoot; }

        public static bool SameMm(double? a, double? b)
        {
            if (a == null || b == null) return false;
            return Math.Abs(a.Value - b.Value) <= ToleranceMm;
        }

        public static double? Get(Dictionary<string, double> sizes, string dim)
        {
            double value;
            if (sizes != null && sizes.TryGetValue(dim, out value)) return value;
            return null;
        }

        public static string FmtMm(double? value)
        {
            if (value == null) return "-";
            double v = value.Value;
            double rounded = Math.Round(v, MidpointRounding.AwayFromZero);
            if (Math.Abs(v - rounded) < 0.05) return ((long)rounded).ToString(CultureInfo.InvariantCulture);
            return v.ToString("0.0", CultureInfo.InvariantCulture);
        }

        /// <summary>600 x 400 for a rectangle, Ø300 for a circle; a dimension that could not be read shows as a dash.</summary>
        public static string FmtSize(string shape, Dictionary<string, double> sizes)
        {
            if (shape == ShapeRound) return "Ø" + FmtMm(Get(sizes, "d"));
            return FmtMm(Get(sizes, "w")) + " x " + FmtMm(Get(sizes, "h"));
        }

        /// <summary>A typed size. Blank is (null, null): keep the dimension as it is. Accepts 300, 300mm, 300.5 and 300,5.</summary>
        public static double? ParseMm(string text, out string error)
        {
            error = null;
            string t = (text ?? "").Trim().ToLowerInvariant();
            if (t.Length == 0) return null;
            if (t.EndsWith("mm", StringComparison.Ordinal)) t = t.Substring(0, t.Length - 2).Trim();
            t = t.Replace(",", ".");
            double value;
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || double.IsNaN(value) || double.IsInfinity(value))
            {
                error = "not a number";
                return null;
            }
            if (value < MinSizeMm)
            {
                error = "must be more than 0";
                return null;
            }
            if (value > MaxSizeMm)
            {
                error = "over " + (int)MaxSizeMm + "mm";
                return null;
            }
            return value;
        }

        /// <summary>texts is {dim: typed text}. new only holds the dimensions the user typed; errors is {dim: message}.</summary>
        public static Dictionary<string, double> ParseNewSizes(string shape, Dictionary<string, string> texts, out Dictionary<string, string> errors)
        {
            var result = new Dictionary<string, double>();
            errors = new Dictionary<string, string>();
            foreach (string dim in Dims(shape))
            {
                string text;
                texts.TryGetValue(dim, out text);
                string error;
                double? value = ParseMm(text, out error);
                if (error != null) errors[dim] = error;
                else if (value != null) result[dim] = value.Value;
            }
            return result;
        }

        /// <summary>What the element should end up as: the typed value where there is one, the current one where the box was left blank.</summary>
        public static Dictionary<string, double> TargetSizes(string shape, Dictionary<string, double> current, Dictionary<string, double> typed)
        {
            var result = new Dictionary<string, double>();
            foreach (string dim in Dims(shape))
            {
                double? v = typed != null && typed.ContainsKey(dim) ? typed[dim] : Get(current, dim);
                if (v != null) result[dim] = v.Value;
            }
            return result;
        }

        public static bool SizesMatch(string shape, Dictionary<string, double> a, Dictionary<string, double> b)
        {
            foreach (string dim in Dims(shape))
                if (!SameMm(Get(a, dim), Get(b, dim))) return false;
            return true;
        }

        /// <summary>'600 x 400 (9), 500 x 300 (2)' - the current sizes of the rows given, most common first.</summary>
        public static string Summarise(string shape, IEnumerable<DarRow> rows)
        {
            var counts = new Dictionary<string, int>();
            var order = new List<string>();
            foreach (DarRow row in rows)
            {
                string label = FmtSize(shape, row.Current);
                if (!counts.ContainsKey(label))
                {
                    counts[label] = 0;
                    order.Add(label);
                }
                counts[label]++;
            }
            IEnumerable<string> ranked = order.Select((k, i) => new { k, i }).OrderBy(x => -counts[x.k]).ThenBy(x => x.i).Select(x => x.k);
            return string.Join(", ", ranked.Select(k => k + " (" + counts[k] + ")"));
        }

        /// <summary>
        /// The current-size line describes what can actually be resized: rows that will change, are already right, or are
        /// waiting for a size - not red rows and not a category switched off.
        /// </summary>
        public static bool CountsInSummary(string state, string note)
        {
            if (state == "orange" || state == "green" || state == "flip" || state == "flipok") return true;
            return state == "idle" && note == "enter a new size";
        }

        public static string ShapeWord(string shape)
        {
            return shape == ShapeRound ? "Circular" : "Rectangular";
        }

        // ============================================================
        // the rule for one row
        // ============================================================

        /// <summary>Why a row cannot be resized in this shape, or an empty list.</summary>
        public static List<string> RowProblems(DarRow row, string shape)
        {
            var problems = new List<string>(row.ReadProblems);
            if (row.Kind == KindDuct)
            {
                string el = row.ElShape;
                if (el == "oval") problems.Add("oval duct - not resized by this tool");
                else if (!string.IsNullOrEmpty(el) && el != shape)
                    problems.Add((el == ShapeRound ? "round" : "rectangular") + " duct - switch the tool to " + ShapeWord(el));
            }
            else if (IsFamilyKind(row.Kind))
            {
                string clash = ParamClash(row.ParamNames, shape);
                if (clash.Length > 0)
                {
                    problems.Add(clash);
                    return problems;
                }
                foreach (string dim in Dims(shape))
                {
                    DarSource src;
                    row.Sources.TryGetValue(dim, out src);
                    string name;
                    row.ParamNames.TryGetValue(dim, out name);
                    if (string.IsNullOrEmpty(name)) problems.Add("choose the " + DimNames[dim] + " parameter");
                    else if (src == null) problems.Add("no " + DimNames[dim] + " parameter '" + name + "'");
                    else if (!src.Writable)
                    {
                        string reason;
                        row.RoReason.TryGetValue(dim, out reason);
                        if (string.IsNullOrEmpty(reason)) reason = "formula or connector driven";
                        problems.Add(DimNames[dim] + " is read-only - " + reason);
                    }
                }
            }
            return problems;
        }

        public static bool IsFamilyKind(string kind)
        {
            return kind == KindAcc || kind == KindTerm;
        }

        /// <summary>
        /// The size a row should end up as, turned to match the way the segment runs. A run that turns on its side has
        /// segments at 800 x 500 and others at 500 x 800; typing 1000 x 600 means the same duct, so a segment running the
        /// other way gets 600 x 1000. Only a full size flips: a single typed dimension keeps its literal meaning, and a
        /// square on either side has no way round.
        /// </summary>
        public static Dictionary<string, double> OrientTarget(string shape, Dictionary<string, double> current, Dictionary<string, double> typed,
                                                              bool flip, out bool flipped)
        {
            flipped = false;
            Dictionary<string, double> target = TargetSizes(shape, current, typed);
            if (!flip || shape != ShapeRect) return target;
            if (!typed.ContainsKey("w") || !typed.ContainsKey("h")) return target;
            double? curW = Get(current, "w"), curH = Get(current, "h");
            if (curW == null || curH == null) return target;
            double newW = typed["w"], newH = typed["h"];
            if (SameMm(newW, newH) || SameMm(curW, curH)) return target;
            if ((curW.Value > curH.Value) != (newW > newH))
            {
                flipped = true;
                return new Dictionary<string, double> { { "w", newH }, { "h", newW } };
            }
            return target;
        }

        private static readonly Regex SizeSplit = new Regex("[xX*×]");

        /// <summary>
        /// A size typed into the New cell by hand. Blank is (null, null) and clears the override. Rectangular takes 800x500,
        /// 800 x 500, 800*500 or 800 500; circular takes 300, Ø300 or 300 dia.
        /// </summary>
        public static Dictionary<string, double> ParseOverride(string shape, string text, out string error)
        {
            error = null;
            string raw = (text ?? "").Trim();
            if (raw.Length == 0) return null;
            string ignored;
            if (shape == ShapeRound)
            {
                string clean = raw.Replace("Ø", "").Replace("ø", "");
                clean = Regex.Replace(clean, "(?i)\\s*(dia\\.?|mm)\\s*$", "").Trim();
                double? value = ParseMm(clean, out ignored);
                if (ignored != null || value == null)
                {
                    error = "type a diameter, e.g. 315";
                    return null;
                }
                return new Dictionary<string, double> { { "d", value.Value } };
            }
            List<string> parts = SizeSplit.Split(raw).Where(p => p.Trim().Length > 0).ToList();
            if (parts.Count == 1) parts = raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (parts.Count != 2)
            {
                error = "type width x height, e.g. 800x500";
                return null;
            }
            var result = new Dictionary<string, double>();
            string[] dims = { "w", "h" };
            for (int i = 0; i < 2; i++)
            {
                double? value = ParseMm(parts[i], out ignored);
                if (ignored != null || value == null)
                {
                    error = "type width x height, e.g. 800x500";
                    return null;
                }
                result[dims[i]] = value.Value;
            }
            return result;
        }

        /// <summary>
        /// (state, note, target) for one row - the one place that decides what Resize will do to it, so what the table shows
        /// and what is written can never disagree. red cannot be done; idle nothing to do yet; green already that size;
        /// orange will change; flip will change, turned to match the segment; flipok already that size the other way round.
        /// A size set by hand in the New cell wins over the typed size and is never flipped.
        /// </summary>
        public static string RowPlan(DarRow row, string shape, Dictionary<string, double> typed, DarFlags flags,
                                     out string note, out Dictionary<string, double> target)
        {
            target = null;
            Dictionary<string, double> current = row.Current;
            if (row.Result != null)
            {
                note = row.Result.Item2;
                return row.Result.Item1;
            }
            if (row.Kind == KindDuct && !flags.IncludeDucts)
            {
                note = "ducts switched off";
                return "idle";
            }
            if (row.Kind == KindAcc && !flags.IncludeAccessories)
            {
                note = "duct accessories switched off";
                return "idle";
            }
            if (row.Kind == KindTerm && !flags.IncludeTerminals)
            {
                note = "air terminals switched off";
                return "idle";
            }
            List<string> problems = RowProblems(row, shape);
            if (problems.Count > 0)
            {
                note = string.Join("; ", problems);
                return "red";
            }
            if (row.Override != null)
            {
                target = TargetSizes(shape, current, row.Override);
                if (SizesMatch(shape, current, target))
                {
                    note = "set by hand - already this size";
                    return "green";
                }
                note = "set by hand: " + FmtSize(shape, current) + " -> " + FmtSize(shape, target);
                return "orange";
            }
            if (typed == null || typed.Count == 0)
            {
                note = "enter a new size";
                return "idle";
            }
            bool flipped;
            target = OrientTarget(shape, current, typed, flags.Flip, out flipped);
            if (SizesMatch(shape, current, target))
            {
                if (flipped)
                {
                    note = "already this size, the other way round";
                    return "flipok";
                }
                note = "already this size";
                return "green";
            }
            if (flipped)
            {
                note = FmtSize(shape, current) + " -> " + FmtSize(shape, target) + ", turned to match this segment";
                return "flip";
            }
            note = FmtSize(shape, current) + " -> " + FmtSize(shape, target);
            return "orange";
        }

        /// <summary>
        /// Whether a row's New cell can be set by hand: any row that could be resized at all. A red row cannot, and nor can
        /// one whose category is switched off - setting a size on something Resize will skip would be a promise it does not keep.
        /// </summary>
        public static bool CanOverride(DarRow row, string shape, DarFlags flags)
        {
            if (row == null) return false;
            if (row.Kind == KindDuct && !flags.IncludeDucts) return false;
            if (row.Kind == KindAcc && !flags.IncludeAccessories) return false;
            if (row.Kind == KindTerm && !flags.IncludeTerminals) return false;
            return RowProblems(row, shape).Count == 0;
        }

        // ============================================================
        // parameters
        // ============================================================

        /// <summary>
        /// The parameter to offer first for a dimension: an exact name from the candidate list, then anything carrying the
        /// keyword that is not an offset, length or similar.
        /// </summary>
        public static string PickDefault(IEnumerable<string> available, string dim, string kind)
        {
            List<string> names = available.ToList();
            var lowered = new Dictionary<string, string>();
            foreach (string n in names) lowered[(n ?? "").ToLowerInvariant()] = n;
            foreach (string cand in ParamCandidates[kind][dim])
            {
                string hit;
                if (lowered.TryGetValue(cand.ToLowerInvariant(), out hit)) return hit;
            }
            string word = ParamKeyword[dim];
            foreach (string name in names.OrderBy(n => n.Length).ThenBy(n => n.ToLowerInvariant(), StringComparer.Ordinal))
            {
                string low = name.ToLowerInvariant();
                if (low.Contains(word) && !ParamNotSize.Any(bad => low.Contains(bad))) return name;
            }
            return "";
        }

        /// <summary>Offer only parameters that can hold a size: lengths and duct sizes. An unreadable spec is let through rather than hiding a parameter.</summary>
        public static bool IsSizeSpec(string typeId)
        {
            string text = (typeId ?? "").ToLowerInvariant();
            if (text.Length == 0) return true;
            return text.Contains(":length") || text.Contains("ductsize");
        }

        /// <summary>
        /// Two dimensions pointed at one parameter write both sizes into it - v1.0.0 put 625 then 450 into BGL_Duct Width
        /// and the damper could never match its ducts. names is {dim: parameter name}.
        /// </summary>
        public static string ParamClash(Dictionary<string, string> names, string shape)
        {
            var seen = new Dictionary<string, string>();
            foreach (string dim in Dims(shape))
            {
                string name;
                names.TryGetValue(dim, out name);
                name = (name ?? "").Trim();
                if (name.Length == 0) continue;
                string low = name.ToLowerInvariant();
                if (seen.ContainsKey(low))
                    return DimNames[seen[low]] + " and " + DimNames[dim] + " both use '" + name + "' - pick a different parameter for " + DimNames[dim];
                seen[low] = dim;
            }
            return "";
        }

        public static Dictionary<string, string> SettingsNames(Dictionary<string, string> settings, string kind)
        {
            var result = new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> entry in KindSetting[kind])
            {
                string value;
                settings.TryGetValue(entry.Value, out value);
                result[entry.Key] = value ?? "";
            }
            return result;
        }

        /// <summary>The clash message for each family kind that is switched on.</summary>
        public static Dictionary<string, string> AllClashes(Dictionary<string, string> settings, string shape)
        {
            var result = new Dictionary<string, string>();
            foreach (string kind in FamilyKinds)
            {
                if (!DarSettings.Flag(settings, KindInclude[kind])) continue;
                string message = ParamClash(SettingsNames(settings, kind), shape);
                if (message.Length > 0) result[kind] = KindLabel[kind] + ": " + message;
            }
            return result;
        }

        public static string JoinClashes(Dictionary<string, string> clashes)
        {
            return string.Join("  ", clashes.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => clashes[k]));
        }

        // ============================================================
        // the parameter picker - search lives in the dropdown
        // ============================================================

        private static readonly Regex WordSplit = new Regex("[^0-9a-z]+");

        /// <summary>Lower case, every run of punctuation a space - so BGL_Duct Width, bgl duct width and BGL-Duct-Width are the same three words.</summary>
        public static List<string> NormWords(string text)
        {
            return WordSplit.Split((text ?? "").ToLowerInvariant()).Where(w => w.Length > 0).ToList();
        }

        /// <summary>
        /// How well a parameter name answers what was typed, or null. Every word typed has to land somewhere: a whole word
        /// scores most, the start of a word next, anywhere inside a word least. Typing across the gaps (ductwidth) still finds
        /// BGL_Duct Width, and so do its initials (bdw). An empty query matches everything with no score.
        /// </summary>
        public static int? MatchScore(string name, string query)
        {
            List<string> typed = NormWords(query);
            if (typed.Count == 0) return 0;
            List<string> words = NormWords(name);
            string compact = string.Concat(words);
            int total = 0;
            foreach (string token in typed)
            {
                int best = 0;
                foreach (string word in words)
                {
                    if (word == token) best = Math.Max(best, 4);
                    else if (word.StartsWith(token, StringComparison.Ordinal)) best = Math.Max(best, 3);
                    else if (word.Contains(token)) best = Math.Max(best, 1);
                }
                if (best == 0 && compact.Contains(token)) best = 1;
                if (best == 0)
                {
                    string initials = string.Concat(words.Select(w => w[0]));
                    string joined = string.Concat(typed);
                    if (joined.Length >= 2 && initials.StartsWith(joined, StringComparison.Ordinal)) return 2;
                    return null;
                }
                total += best;
            }
            if (compact.StartsWith(string.Concat(typed), StringComparison.Ordinal)) total += 3;
            return total;
        }

        /// <summary>How much a name looks like the dimension being picked - used only to order the list, never to hide anything.</summary>
        public static int DimBonus(string name, string dim)
        {
            if (string.IsNullOrEmpty(dim)) return 0;
            string low = (name ?? "").ToLowerInvariant();
            List<string> words = NormWords(name);
            int bonus = 0;
            string keyword;
            if (ParamKeyword.TryGetValue(dim, out keyword) && low.Contains(keyword)) bonus += 2;
            if (words.Contains(dim)) bonus += 1;
            if (ParamNotSize.Any(bad => low.Contains(bad))) bonus -= 3;
            return bonus;
        }

        /// <summary>
        /// What the dropdown shows: (name, matches) pairs, and how many matched. Typed: best match first, then the more likely
        /// size parameter, then the one more families carry. Empty: the likely size parameters first, then the rest, each
        /// alphabetical. The chosen parameter is always in the list, at the top, even when it does not match - it is greyed
        /// rather than dropped, so the choice is never lost to a search.
        /// </summary>
        public static List<KeyValuePair<string, bool>> PickerList(IEnumerable<string> names, string query, string dim, string current,
                                                                  Dictionary<string, DarParamInfo> info, out int matched)
        {
            info = info ?? new Dictionary<string, DarParamInfo>();
            var scored = new List<Tuple<string, int, int, int>>();
            foreach (string name in names)
            {
                int? score = MatchScore(name, query);
                if (score == null) continue;
                DarParamInfo entry;
                int carried = info.TryGetValue(name, out entry) ? entry.Types : 0;
                scored.Add(Tuple.Create(name, score.Value, DimBonus(name, dim), carried));
            }
            IEnumerable<Tuple<string, int, int, int>> ordered;
            if (NormWords(query).Count > 0)
                ordered = scored.OrderBy(r => -r.Item2).ThenBy(r => -r.Item3).ThenBy(r => -r.Item4).ThenBy(r => r.Item1.ToLowerInvariant(), StringComparer.Ordinal);
            else
                ordered = scored.OrderBy(r => r.Item3 > 0 ? 0 : 1).ThenBy(r => r.Item1.ToLowerInvariant(), StringComparer.Ordinal);
            List<KeyValuePair<string, bool>> shown = ordered.Select(r => new KeyValuePair<string, bool>(r.Item1, true)).ToList();
            matched = shown.Count;
            if (!string.IsNullOrEmpty(current))
            {
                int hit = shown.FindIndex(p => p.Key == current);
                if (hit >= 0)
                {
                    KeyValuePair<string, bool> item = shown[hit];
                    shown.RemoveAt(hit);
                    shown.Insert(0, item);
                }
                else shown.Insert(0, new KeyValuePair<string, bool>(current, false));
            }
            return shown;
        }

        /// <summary>
        /// The small grey note beside a name in the dropdown: where it lives and how many of the model's types carry it, and
        /// driven where a formula sets it everywhere it was seen.
        /// </summary>
        public static string ParamTag(DarParamInfo entry, int total)
        {
            entry = entry ?? new DarParamInfo();
            string where = entry.Instance > 0 && entry.Type == 0 ? "instance" : entry.Type > 0 && entry.Instance == 0 ? "type" : "instance + type";
            string tag = where + " · " + entry.Types + " of " + total;
            if (entry.Types > 0 && entry.Driven >= entry.Types) tag += " · driven";
            return tag;
        }

        // ============================================================
        // formula-driven parameters
        // ============================================================

        public const int SolvePasses = 4;

        /// <summary>
        /// The parameter names a family formula reads, longest name first so Width inside Duct Width is not counted twice. A
        /// name counts only as a whole token - Width does not match inside Widths or BGL_Width.
        /// </summary>
        public static List<string> FormulaRefs(string formula, IEnumerable<string> names)
        {
            string text = formula ?? "";
            var found = new List<string>();
            if (text.Trim().Length == 0) return found;
            var taken = new bool[text.Length];
            foreach (string name in names.Where(n => !string.IsNullOrEmpty(n)).Distinct()
                                         .OrderBy(n => -n.Length).ThenBy(n => n, StringComparer.Ordinal))
            {
                int start = 0;
                while (true)
                {
                    int at = text.IndexOf(name, start, StringComparison.Ordinal);
                    if (at < 0) break;
                    int end = at + name.Length;
                    char before = at > 0 ? text[at - 1] : ' ';
                    char after = end < text.Length ? text[end] : ' ';
                    bool free = true;
                    for (int i = at; i < end; i++)
                        if (taken[i]) free = false;
                    bool edge = !(char.IsLetterOrDigit(before) || before == '_') && !(char.IsLetterOrDigit(after) || after == '_');
                    if (free && edge)
                    {
                        for (int i = at; i < end; i++) taken[i] = true;
                        if (!found.Contains(name)) found.Add(name);
                    }
                    start = end;
                }
            }
            return found;
        }

        /// <summary>
        /// Which of the parameters a formula reads is the one to write; reason is why not, when the name is empty. One length
        /// parameter read: that one. Several: the one named for the dimension (width, height, diameter, or a bare W / H / D).
        /// </summary>
        public static string PickDriver(List<string> refs, string dim, ICollection<string> lengths, out string reason)
        {
            reason = "";
            List<string> usable = refs.Where(r => lengths == null || lengths.Contains(r)).ToList();
            if (usable.Count == 0)
            {
                reason = refs.Count > 0 ? "its formula reads no length parameter" : "its formula reads no other parameter";
                return "";
            }
            if (usable.Count == 1) return usable[0];
            List<string> named = usable.Where(r => DimBonus(r, dim) > 0).ToList();
            if (named.Count == 1) return named[0];
            reason = "its formula reads " + string.Join(", ", usable.Select(r => "'" + r + "'"));
            return "";
        }

        /// <summary>
        /// Follow a read-only parameter to the one that sets it. formulas is {parameter name: (formula, reporting)} as read
        /// from the family. chain lists every step, so 'BGL_Duct Width &lt;- Width' can be shown; reason is why there is no
        /// driver, when there is none.
        /// </summary>
        public static string ResolveDriver(string name, string dim, Dictionary<string, Tuple<string, bool>> formulas, ICollection<string> lengths,
                                           out List<string> chain, out string reason, int depth = 4)
        {
            formulas = formulas ?? new Dictionary<string, Tuple<string, bool>>();
            chain = new List<string> { name };
            reason = "";
            string current = name;
            for (int step = 0; step < depth; step++)
            {
                Tuple<string, bool> entry;
                if (!formulas.TryGetValue(current, out entry))
                {
                    if (current == name)
                    {
                        reason = "not found in the family";
                        return "";
                    }
                    return current;
                }
                string formula = entry.Item1 ?? "";
                if (entry.Item2)
                {
                    reason = current == name ? "a reporting parameter, measured from the family's geometry" : "'" + current + "' is a reporting parameter";
                    return "";
                }
                if (formula.Trim().Length == 0)
                {
                    if (current == name)
                    {
                        reason = "read-only with no formula in the family";
                        return "";
                    }
                    return current;
                }
                string cur = current;
                List<string> refs = FormulaRefs(formula, formulas.Keys.Where(n => n != cur));
                string why;
                string next = PickDriver(refs, dim, lengths, out why);
                if (next.Length == 0)
                {
                    reason = why;
                    return "";
                }
                if (chain.Contains(next))
                {
                    reason = "its formulas go round in a circle";
                    return "";
                }
                chain.Add(next);
                current = next;
            }
            reason = "too many formulas deep";
            return "";
        }

        /// <summary>
        /// The next value to write to a driver so the parameter it drives lands on target. xs are the driver values written,
        /// ys what the driven parameter read after each. The first correction assumes the formula only adds or takes away
        /// (Width + 50 and the like) and shifts by the miss; after that a secant through the last two tries handles a scale
        /// too. Null where the driven value does not follow the driver at all.
        /// </summary>
        public static double? SolveStep(List<double> xs, List<double?> ys, double target)
        {
            if (ys.Count == 0 || ys[ys.Count - 1] == null) return null;
            double lastX = xs[xs.Count - 1], lastY = ys[ys.Count - 1].Value;
            double step;
            if (ys.Count == 1 || xs.Count < 2) step = lastX + (target - lastY);
            else
            {
                double? prevY = ys[ys.Count - 2];
                if (prevY == null) return null;
                double dx = lastX - xs[xs.Count - 2];
                double dy = lastY - prevY.Value;
                if (Math.Abs(dx) < 1e-9 || Math.Abs(dy) < 1e-9) return null;
                step = lastX + (target - lastY) * dx / dy;
            }
            if (step < MinSizeMm || step > MaxSizeMm) return null;
            return step;
        }

        // ============================================================
        // type names, for type-sized families
        // ============================================================

        private static readonly Regex RectRx = new Regex("([0-9]+(?:\\.[0-9]+)?)\\s*[xX×]\\s*([0-9]+(?:\\.[0-9]+)?)");
        private static readonly Regex RoundRx = new Regex("(Ø\\s*[0-9]+(?:\\.[0-9]+)?)|(\\b[0-9]+(?:\\.[0-9]+)?\\s*(?:mm\\s*)?dia\\b\\.?)",
                                                          RegexOptions.IgnoreCase);

        public static string SizeLabel(string shape, Dictionary<string, double> target)
        {
            if (shape == ShapeRound) return "Ø" + FmtMm(Get(target, "d"));
            return FmtMm(Get(target, "w")) + "x" + FmtMm(Get(target, "h"));
        }

        /// <summary>The type name with its size token taken out - used to recognise two types as the same thing in different sizes.</summary>
        public static string StripSize(string shape, string name)
        {
            Regex rx = shape == ShapeRound ? RoundRx : RectRx;
            string result = rx.Replace(name ?? "", "");
            return Regex.Replace(result, "\\s+", " ").Trim(' ', '-', '_');
        }

        /// <summary>The name a new size of a type gets: its size token swapped for the new one, or the new size appended where it carried none.</summary>
        public static string TypeNameFor(string shape, string baseName, Dictionary<string, double> target)
        {
            baseName = baseName ?? "";
            string label = SizeLabel(shape, target);
            Regex rx = shape == ShapeRound ? RoundRx : RectRx;
            Match last = null;
            foreach (Match m in rx.Matches(baseName)) last = m;
            if (last != null) return baseName.Substring(0, last.Index) + label + baseName.Substring(last.Index + last.Length);
            return (baseName + " " + label).Trim();
        }

        public static string UniqueName(string name, IEnumerable<string> taken)
        {
            var low = new HashSet<string>(taken.Select(t => (t ?? "").ToLowerInvariant()));
            if (!low.Contains(name.ToLowerInvariant())) return name;
            for (int n = 2; ; n++)
            {
                string cand = name + " (" + n + ")";
                if (!low.Contains(cand.ToLowerInvariant())) return cand;
            }
        }

        // ============================================================
        // connections - detached round the resize, then put back
        // ============================================================

        public const double ReconnectTolMm = 10.0;

        private static string PointKey(double[] p)
        {
            return string.Join(",", p.Select(v => Math.Round(v * MmPerFoot, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)));
        }

        /// <summary>One key for a connection whichever end it was found from.</summary>
        public static string PairKey(long idA, double[] pointA, long idB, double[] pointB)
        {
            string a = idA.ToString(CultureInfo.InvariantCulture) + "@" + PointKey(pointA);
            string b = idB.ToString(CultureInfo.InvariantCulture) + "@" + PointKey(pointB);
            bool aFirst = idA < idB || (idA == idB && string.CompareOrdinal(a, b) <= 0);
            return aFirst ? a + "|" + b : b + "|" + a;
        }

        public static double DistanceMm(double[] a, double[] b)
        {
            double sum = 0;
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++) sum += (a[i] - b[i]) * (a[i] - b[i]);
            return Math.Sqrt(sum) * MmPerFoot;
        }

        /// <summary>Index of the point nearest target within tolerance, or -1.</summary>
        public static int Nearest(IList<double[]> points, double[] target, double toleranceMm = ReconnectTolMm)
        {
            int best = -1;
            double bestD = double.MaxValue;
            for (int i = 0; i < points.Count; i++)
            {
                double d = DistanceMm(points[i], target);
                if (d < bestD)
                {
                    best = i;
                    bestD = d;
                }
            }
            return best < 0 || bestD > toleranceMm ? -1 : best;
        }

        // ============================================================
        // batching - try everything together, halve what Revit refuses
        // ============================================================

        /// <summary>
        /// attempt(chunk) commits the chunk or rolls it back. Everything is tried together first, because neighbours resized
        /// one at a time leave fittings half old and half new between steps. A refused chunk is halved until the element at
        /// fault is on its own; refused elements get one more go at the end, since resized neighbours can unblock them.
        /// </summary>
        public static void RunBatches<T>(List<T> items, Func<List<T>, Tuple<bool, string>> attempt, DarLog log,
                                         out List<T> accepted, out List<KeyValuePair<T, string>> refused)
        {
            var ok = new List<T>();
            var bad = new List<KeyValuePair<T, string>>();
            Action<List<T>> go = null;
            go = chunk =>
            {
                if (chunk.Count == 0) return;
                Tuple<bool, string> answer = attempt(new List<T>(chunk));
                if (log != null)
                    log.Add("batch of " + chunk.Count + ": " + (answer.Item1 ? "committed" : "refused - " + answer.Item2));
                if (answer.Item1)
                {
                    ok.AddRange(chunk);
                    return;
                }
                if (chunk.Count == 1)
                {
                    bad.Add(new KeyValuePair<T, string>(chunk[0], string.IsNullOrEmpty(answer.Item2) ? "refused by Revit" : answer.Item2));
                    return;
                }
                int mid = chunk.Count / 2;
                go(chunk.GetRange(0, mid));
                go(chunk.GetRange(mid, chunk.Count - mid));
            };
            go(new List<T>(items));
            foreach (KeyValuePair<T, string> entry in bad.ToList())
            {
                Tuple<bool, string> answer = attempt(new List<T> { entry.Key });
                if (log != null) log.Add("retry " + entry.Key + ": " + (answer.Item1 ? "committed" : "refused"));
                if (answer.Item1)
                {
                    ok.Add(entry.Key);
                    bad.Remove(entry);
                }
            }
            accepted = ok;
            refused = bad;
        }

        public static string UniqueJoin(IEnumerable<string> messages, string separator)
        {
            var result = new List<string>();
            foreach (string m in messages)
                if (!result.Contains(m)) result.Add(m);
            return string.Join(separator, result);
        }

        public static string Text(object value)
        {
            if (value == null) return "";
            try
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static string SizesText(Dictionary<string, double> sizes)
        {
            if (sizes == null || sizes.Count == 0) return "{}";
            return "{" + string.Join(", ", sizes.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + ": " + FmtMm(p.Value))) + "}";
        }
    }

    /// <summary>The include and flip switches RowPlan takes, from the settings.</summary>
    public struct DarFlags
    {
        public bool IncludeDucts, IncludeAccessories, IncludeTerminals, Flip;

        public static DarFlags From(Dictionary<string, string> settings)
        {
            return new DarFlags
            {
                IncludeDucts = DarSettings.Flag(settings, "include_ducts"),
                IncludeAccessories = DarSettings.Flag(settings, "include_accessories"),
                IncludeTerminals = DarSettings.Flag(settings, "include_terminals"),
                Flip = DarSettings.Flag(settings, "flip_orientation"),
            };
        }
    }

    /// <summary>Where a family's size for one dimension lives ("instance" or "type") and whether it can be written there.</summary>
    public sealed class DarSource
    {
        public string Where;
        public bool Writable;

        public override string ToString() { return "(" + Where + ", " + Writable + ")"; }
    }

    /// <summary>A read-only size parameter's driver: the parameter its formula reads, which is written instead.</summary>
    public sealed class DarDriver
    {
        public string Name;
        public string Where;
        public List<string> Chain = new List<string>();
        public string Formula = "";
    }

    /// <summary>How the model's families carry one parameter: how many types, as instance or type, and on how many it is read-only.</summary>
    public sealed class DarParamInfo
    {
        public int Types, Instance, Type, Driven;
    }

    /// <summary>One element on the table (dar_revit.describe's dict).</summary>
    public sealed class DarRow
    {
        public long Id;
        public long TypeId;
        /// <summary>duct, accessory or terminal.</summary>
        public string Kind;
        public string Category = "";
        public string Family = "";
        public string Type = "";
        /// <summary>A duct's own shape: rect, round, oval, or null.</summary>
        public string ElShape;
        public Dictionary<string, double> Current = new Dictionary<string, double>();
        public Dictionary<string, DarSource> Sources = new Dictionary<string, DarSource>();
        public Dictionary<string, string> ParamNames = new Dictionary<string, string>();
        public List<string> ReadProblems = new List<string>();
        public Dictionary<string, DarDriver> Drivers = new Dictionary<string, DarDriver>();
        public Dictionary<string, string> RoReason = new Dictionary<string, string>();
        /// <summary>(state, note) after a resize: resized, or refused and why.</summary>
        public Tuple<string, string> Result;
        /// <summary>A size set by hand in the New cell.</summary>
        public Dictionary<string, double> Override;
        // what the table shows, worked out by the window
        public string State = "idle";
        public string Note = "";
        public Dictionary<string, double> Target;
    }

    /// <summary>The picker's state, kept out of WPF. Typing narrows the list and moves the highlight - it NEVER changes the value.</summary>
    public sealed class DarPickerState
    {
        public readonly string Dim;
        public List<string> Items = new List<string>();
        public Dictionary<string, DarParamInfo> Info = new Dictionary<string, DarParamInfo>();
        public string Value = "";
        public string Query = "";
        public List<KeyValuePair<string, bool>> Shown = new List<KeyValuePair<string, bool>>();
        public int Matched;
        public int Cursor;

        public DarPickerState(string dim)
        {
            Dim = dim;
        }

        public void Load(IEnumerable<string> items, Dictionary<string, DarParamInfo> info)
        {
            Items = items.ToList();
            Info = info ?? new Dictionary<string, DarParamInfo>();
            Refresh();
        }

        public void Refresh()
        {
            Shown = DarCore.PickerList(Items, Query, Dim, Value, Info, out Matched);
            Cursor = 0;
            if (DarCore.NormWords(Query).Count > 0)
            {
                for (int i = 0; i < Shown.Count; i++)
                {
                    if (!Shown[i].Value) continue;
                    Cursor = i;
                    break;
                }
            }
        }

        public void TypeText(string text)
        {
            Query = text ?? "";
            Refresh();
        }

        public void Move(int step)
        {
            if (Shown.Count == 0)
            {
                Cursor = 0;
                return;
            }
            Cursor = Math.Max(0, Math.Min(Shown.Count - 1, Cursor + step));
        }

        public string Highlighted()
        {
            return Cursor >= 0 && Cursor < Shown.Count ? Shown[Cursor].Key : "";
        }

        public bool Pick(string name)
        {
            if (!Items.Contains(name)) return false;
            Value = name;
            return true;
        }

        /// <summary>Pick the highlighted row; "" when there was nothing to pick - a search that matched nothing picks nothing.</summary>
        public string Enter()
        {
            if (DarCore.NormWords(Query).Count > 0 && Matched == 0) return "";
            string name = Highlighted();
            if (name.Length > 0 && Pick(name)) return name;
            return "";
        }

        public void Reset()
        {
            Query = "";
            Refresh();
        }
    }

    /// <summary>
    /// The settings file, %APPDATA%\RevoBIM\duct_accessory_resize.txt, shared with the pyRevit tool: key=value lines.
    /// Missing or damaged falls back key by key; keys nobody knows are ignored; keys a newer version reset go back to the default.
    /// </summary>
    public static class DarSettings
    {
        public const string File = "duct_accessory_resize.txt";
        public const int SettingsVersion = 1;

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", "1" },
            { "shape", DarCore.ShapeRect },
            { "acc_width", "" }, { "acc_height", "" }, { "acc_diameter", "" },
            { "term_width", "" }, { "term_height", "" }, { "term_diameter", "" },
            { "include_ducts", "1" }, { "include_accessories", "1" }, { "include_terminals", "1" },
            { "flip_orientation", "1" },
            { "type_mode", "switch" },
            { "theme", "auto" },
            { "debug", "1" },
            { "new_w", "" }, { "new_h", "" }, { "new_d", "" },
        };

        /// <summary>version -> keys whose meaning changed and must go back to the default.</summary>
        private static readonly Dictionary<int, string[]> Migrations = new Dictionary<int, string[]>();

        /// <summary>The settings the open window works with.</summary>
        public static Dictionary<string, string> Values = new Dictionary<string, string>(Defaults);

        public static string Path()
        {
            return System.IO.Path.Combine(RevoBuild.DataDir(), File);
        }

        public static Dictionary<string, string> Load(string path = null)
        {
            path = path ?? Path();
            var values = new Dictionary<string, string>(Defaults);
            var raw = new Dictionary<string, string>();
            try
            {
                foreach (string line0 in System.IO.File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = line0.TrimEnd('\r', '\n');
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.IndexOf('=') < 0) continue;
                    int eq = line.IndexOf('=');
                    raw[line.Substring(0, eq).Trim()] = line.Substring(eq + 1);
                }
            }
            catch (Exception)
            {
                Values = values;
                return values;
            }
            int saved;
            string savedText;
            if (!raw.TryGetValue("settings_version", out savedText) || !int.TryParse(savedText.Trim(), out saved)) saved = 0;
            var reset = new HashSet<string>();
            foreach (KeyValuePair<int, string[]> m in Migrations)
                if (saved < m.Key) reset.UnionWith(m.Value);
            foreach (KeyValuePair<string, string> entry in raw)
                if (Defaults.ContainsKey(entry.Key) && !reset.Contains(entry.Key) && entry.Key != "settings_version")
                    values[entry.Key] = entry.Value;
            values["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
            if (values["shape"] != DarCore.ShapeRect && values["shape"] != DarCore.ShapeRound) values["shape"] = Defaults["shape"];
            if (values["theme"] != "auto" && values["theme"] != "dark" && values["theme"] != "light") values["theme"] = Defaults["theme"];
            if (values["type_mode"] != "switch" && values["type_mode"] != "edit") values["type_mode"] = Defaults["type_mode"];
            Values = values;
            return values;
        }

        public static bool Save(Dictionary<string, string> values = null, string path = null)
        {
            values = values ?? Values;
            path = path ?? Path();
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                var lines = new List<string> { "# RevoBIM " + DarCore.ToolName + " v" + DarCore.Version };
                foreach (string key in Defaults.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    string value;
                    if (!values.TryGetValue(key, out value)) value = Defaults[key];
                    value = (value ?? "").Replace("\r", " ").Replace("\n", " ");
                    lines.Add(key + "=" + value);
                }
                System.IO.File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string Get(string key)
        {
            string value;
            if (Values.TryGetValue(key, out value)) return value ?? "";
            return Defaults.TryGetValue(key, out value) ? value : "";
        }

        public static void Set(string key, string value)
        {
            Values[key] = value ?? "";
        }

        /// <summary>
        /// A tick-box setting. A key the dict does not carry means its default, not off - a switch added in a later version
        /// must not read as off for anything handed a partial set of settings.
        /// </summary>
        public static bool Flag(Dictionary<string, string> values, string key)
        {
            string raw;
            if (!values.TryGetValue(key, out raw) && !Defaults.TryGetValue(key, out raw)) raw = "";
            raw = (raw ?? "").Trim();
            return raw == "1" || raw == "true" || raw == "True";
        }

        public static Dictionary<string, string> Snapshot()
        {
            return new Dictionary<string, string>(Values);
        }
    }

    /// <summary>
    /// Everything worth sending back when something goes wrong. Kept in memory for Copy debug and written to
    /// %APPDATA%\RevoBIM\duct_accessory_resize_debug.txt when Debug is ticked.
    /// </summary>
    public sealed class DarLog
    {
        public const string DebugFile = "duct_accessory_resize_debug.txt";
        public const string ErrorFile = "duct_accessory_resize_last_error.txt";

        public bool Enabled;
        private readonly List<string> lines = new List<string>();

        public DarLog(bool enabled)
        {
            Enabled = enabled;
        }

        public void Add(string text)
        {
            lines.Add(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + (text ?? ""));
        }

        public void Section(string title)
        {
            lines.Add("");
            lines.Add("==== " + title + " ====");
        }

        public string Text()
        {
            return string.Join("\n", lines);
        }

        public static string FilePath()
        {
            return System.IO.Path.Combine(RevoBuild.DataDir(), DebugFile);
        }

        public static string ErrorPath()
        {
            return System.IO.Path.Combine(RevoBuild.DataDir(), ErrorFile);
        }

        /// <summary>The path written, or null when Debug is off or the write failed.</summary>
        public string Write()
        {
            if (!Enabled) return null;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                System.IO.File.WriteAllText(FilePath(), Text() + "\n", new UTF8Encoding(false));
                return FilePath();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
