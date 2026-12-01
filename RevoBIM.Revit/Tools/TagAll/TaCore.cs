using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.TagAll
{
    /// <summary>A row of the view or sheet table: its key and its cells by column id (name, type, g1, g2 ...).</summary>
    public sealed class TaRow
    {
        public long Key;
        public Dictionary<string, string> Cells;

        public TaRow(long key, Dictionary<string, string> cells)
        {
            Key = key;
            Cells = cells;
        }

        public string Cell(string column)
        {
            string value;
            return Cells != null && Cells.TryGetValue(column, out value) ? value ?? "" : "";
        }
    }

    /// <summary>
    /// Tag All - version, settings, log and the rules (port of tagall_core.py). Nothing here reads the model or touches WPF:
    /// which tag suits a category, where a tag head lands, whether a room is cut by a view, what is tagged and what is deleted.
    /// </summary>
    public static class TaCore
    {
        public const string Version = "1.10.2";
        public const string ToolName = "Tag All";

        public const string SettingsName = "tag_all.txt";
        public const string LogName = "tag_all.log";
        public const string BreadcrumbName = "tag_all_last_error.txt";

        public const double MmPerFt = 304.8;
        public const int ChunkSize = 40;           // elements per transaction inside the TransactionGroup
        public const int LinkSettleMs = 400;       // ticking a link re-reads the tree after this quiet spell
        public const int MaxTagsPerRun = 20000;

        public const string HostKey = "host";
        public const string MultiCategory = "Multi-Category Tags";

        public const string ThemeAuto = "auto";
        public const string ThemeDark = "dark";
        public const string ThemeLight = "light";
        public static readonly string[] ThemeOrder = { ThemeAuto, ThemeDark, ThemeLight };

        public const string ShowProblems = "problems";
        public const string ShowAlways = "always";
        public const string ShowNever = "never";

        public const string NoneTag = "<None>";

        // ====================== paths and log ======================

        public static string AppDataDir()
        {
            string root = RevoBuild.DataDir();
            try
            {
                Directory.CreateDirectory(root);
            }
            catch (Exception)
            {
            }
            return root;
        }

        public static string SettingsPath() { return Path.Combine(AppDataDir(), SettingsName); }
        public static string LogPath() { return Path.Combine(AppDataDir(), LogName); }
        public static string BreadcrumbPath() { return Path.Combine(AppDataDir(), BreadcrumbName); }

        /// <summary>Append one line to the run log. Never throws.</summary>
        public static void Log(string message)
        {
            try
            {
                File.AppendAllText(LogPath(), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + (message ?? "") + "\n",
                                   new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static void RemoveFile(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
            }
        }

        public static string Plural(int count, string one = "", string many = "s")
        {
            return count == 1 ? one : many;
        }

        // ====================== element keys ======================

        /// <summary>The identity of a tagged thing: a host element (link 0), or an element inside one link instance.</summary>
        public struct ElemKey : IEquatable<ElemKey>
        {
            public readonly long Link;
            public readonly long Element;

            public ElemKey(long link, long element)
            {
                Link = link > 0 ? link : 0;
                Element = element;
            }

            public bool Equals(ElemKey other) { return Link == other.Link && Element == other.Element; }
            public override bool Equals(object obj) { return obj is ElemKey && Equals((ElemKey)obj); }
            public override int GetHashCode() { return Link.GetHashCode() * 397 ^ Element.GetHashCode(); }
        }

        // ====================== units ======================

        public static double MmToFt(double mm) { return mm / MmPerFt; }
        public static double FtToMm(double ft) { return ft * MmPerFt; }

        // ====================== settings ======================

        public const int SettingsVersion = 1;

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", "1" },
            { "theme_mode", ThemeAuto },
            { "tab", "family" },
            { "leader", "1" },
            { "offset_x", "600" },
            { "offset_y", "600" },
            { "elbow", "1" },
            { "elbow_mm", "300" },
            { "remove_previous", "0" },
            { "only_untagged", "1" },
            { "untangle", "0" },
            { "tidy", "1" },
            { "room_list", "views" },
            { "room_remove_unassigned", "1" },
            { "room_only_untagged", "1" },
            { "room_tag_type", "" },
            { "room_source", HostKey },
            { "links", "" },
            { "show_results", ShowProblems },
            { "window_w", "1560" },
            { "window_h", "880" },
            { "family_view_group_1", "" },
            { "family_view_group_2", "" },
            { "room_view_group_1", "" },
            { "room_view_group_2", "" },
            { "family_sheet_group_1", "" },
            { "family_sheet_group_2", "" },
            { "room_sheet_group_1", "" },
            { "room_sheet_group_2", "" },
            { "links_height", "" },
            { "family_sheet_widths", "" },
            { "room_sheet_widths", "" },
        };

        private static readonly string[] RemovedSettings = { "scope", "family_active_only", "room_active_only" };

        /// <summary>defaulttag:&lt;category&gt;=&lt;Family : Type&gt; and defaulttag:&lt;category&gt;|&lt;family&gt;=...</summary>
        public const string TagPrefix = "defaulttag:";

        /// <summary>key=value lines, split on the first = only. Blank lines and # comments are ignored.</summary>
        public static Dictionary<string, string> ParseSettingsText(string text)
        {
            var output = new Dictionary<string, string>();
            foreach (string raw in (text ?? "").Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string key = line.Substring(0, eq).Trim();
                if (key.Length == 0) continue;
                output[key] = line.Substring(eq + 1).Trim();
            }
            return output;
        }

        /// <summary>Defaults, overlaid key by key with the file. A missing or damaged file is the defaults.</summary>
        public static Dictionary<string, string> LoadSettings(string path = null)
        {
            var settings = new Dictionary<string, string>(Defaults);
            path = path ?? SettingsPath();
            try
            {
                if (File.Exists(path))
                {
                    Dictionary<string, string> loaded = ParseSettingsText(File.ReadAllText(path, Encoding.UTF8));
                    foreach (string key in RemovedSettings) loaded.Remove(key);
                    loaded["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
                    foreach (KeyValuePair<string, string> entry in loaded)
                        if (Defaults.ContainsKey(entry.Key) || entry.Key.StartsWith(TagPrefix, StringComparison.Ordinal)) settings[entry.Key] = entry.Value;
                }
            }
            catch (Exception)
            {
            }
            return settings;
        }

        public static bool SaveSettings(Dictionary<string, string> settings, string path = null)
        {
            path = path ?? SettingsPath();
            var copy = new Dictionary<string, string>(settings);
            copy["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
            var lines = new List<string> { "# RevoBIM Tag All settings - key=value, one per line" };
            foreach (string key in copy.Keys.OrderBy(k => k, StringComparer.Ordinal))
                lines.Add(key + "=" + (copy[key] ?? "").Replace("\n", " ").Replace("\r", ""));
            try
            {
                File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string Get(Dictionary<string, string> settings, string key, string fallback = "")
        {
            string value;
            return settings != null && settings.TryGetValue(key, out value) && value != null ? value : fallback;
        }

        public static bool ParseBool(string value, bool fallback = false)
        {
            string text = (value ?? "").Trim().ToLowerInvariant();
            if (text == "1" || text == "true" || text == "yes" || text == "on") return true;
            if (text == "0" || text == "false" || text == "no" || text == "off") return false;
            return fallback;
        }

        public static double ParseFloat(string value, double fallback = 0.0)
        {
            double result;
            if (double.TryParse((value ?? "").Trim().Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                && !double.IsNaN(result) && !double.IsInfinity(result)) return result;
            return fallback;
        }

        public static string BoolText(bool value) { return value ? "1" : "0"; }

        /// <summary>A number as Python's str(float) would write it: 600.0, 12.5.</summary>
        public static string FloatText(double value)
        {
            string text = value.ToString("R", CultureInfo.InvariantCulture);
            if (text.IndexOf('.') < 0 && text.IndexOf('E') < 0) text += ".0";
            return text;
        }

        public static string RememberedTag(Dictionary<string, string> settings, string category)
        {
            return Get(settings, TagPrefix + (category ?? ""));
        }

        /// <summary>Set a category's default tag; blank or &lt;None&gt; forgets it. Every family of it follows the category again.</summary>
        public static void RememberTag(Dictionary<string, string> settings, string category, string display)
        {
            string key = TagPrefix + (category ?? "");
            display = (display ?? "").Trim();
            if (display.Length == 0 || display == NoneTag) settings.Remove(key);
            else settings[key] = display;
            string familyPrefix = key + "|";
            foreach (string other in settings.Keys.Where(k => k.StartsWith(familyPrefix, StringComparison.Ordinal)).ToList()) settings.Remove(other);
        }

        public static string FamilyTagKey(string category, string family)
        {
            return TagPrefix + (category ?? "") + "|" + (family ?? "");
        }

        /// <summary>The tag a family's rows start on: its own default when set by hand, else its category's.</summary>
        public static string RememberedFamilyTag(Dictionary<string, string> settings, string category, string family)
        {
            string key = FamilyTagKey(category, family);
            if (settings.ContainsKey(key)) return settings[key] ?? "";
            return RememberedTag(settings, category);
        }

        public static bool FamilyFollowsCategory(Dictionary<string, string> settings, string category, string family)
        {
            return !settings.ContainsKey(FamilyTagKey(category, family));
        }

        /// <summary>Set one family's default. Picking what the category already gives forgets the family's own line.</summary>
        public static void RememberFamilyTag(Dictionary<string, string> settings, string category, string family, string display)
        {
            string key = FamilyTagKey(category, family);
            display = (display ?? "").Trim();
            if (display.Length == 0) display = NoneTag;
            string categoryTag = RememberedTag(settings, category).Trim();
            if (categoryTag.Length == 0) categoryTag = NoneTag;
            if (display == categoryTag) settings.Remove(key);
            else settings[key] = display;
        }

        public static List<string> SplitPipe(string text)
        {
            return (text ?? "").Split('|').Where(p => p.Length > 0).ToList();
        }

        public static string JoinPipe(IEnumerable<string> items)
        {
            return string.Join("|", items.Where(i => !string.IsNullOrEmpty(i)));
        }

        // ====================== text rules ======================

        private static readonly Regex Number = new Regex(@"(\d+)");

        /// <summary>P-9 before P-10 before P-100 (Python's natural_key, compared the same way).</summary>
        public static int NaturalCompare(string a, string b)
        {
            string[] pa = Number.Split((a ?? "").ToLowerInvariant());
            string[] pb = Number.Split((b ?? "").ToLowerInvariant());
            var la = pa.Where(p => p.Length > 0).ToList();
            var lb = pb.Where(p => p.Length > 0).ToList();
            int n = Math.Min(la.Count, lb.Count);
            for (int i = 0; i < n; i++)
            {
                bool da = char.IsDigit(la[i][0]) && la[i].All(char.IsDigit);
                bool db = char.IsDigit(lb[i][0]) && lb[i].All(char.IsDigit);
                if (da != db) return da ? 1 : -1;     // text parts sort before number parts
                int c;
                if (da)
                {
                    string x = la[i].TrimStart('0'), y = lb[i].TrimStart('0');
                    c = x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
                }
                else c = string.CompareOrdinal(la[i], lb[i]);
                if (c != 0) return c;
            }
            return la.Count.CompareTo(lb.Count);
        }

        public static readonly IComparer<string> Natural = Comparer<string>.Create(NaturalCompare);

        /// <summary>Every word typed has to appear somewhere in the text, in any order.</summary>
        public static bool MatchesKeywords(string text, string query)
        {
            string[] words = (query ?? "").ToLowerInvariant().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return true;
            string hay = (text ?? "").ToLowerInvariant();
            foreach (string word in words)
                if (hay.IndexOf(word, StringComparison.Ordinal) < 0) return false;
            return true;
        }

        /// <summary>A category name in the singular, the way Revit names its tag categories.</summary>
        public static string Singular(string name)
        {
            string text = (name ?? "").Trim();
            string low = text.ToLowerInvariant();
            if (low.EndsWith("ies", StringComparison.Ordinal))
                return text.Substring(0, text.Length - 3) + (char.IsUpper(text[text.Length - 3]) ? "Y" : "y");
            if (low.EndsWith("sses", StringComparison.Ordinal) || low.EndsWith("xes", StringComparison.Ordinal) || low.EndsWith("ches", StringComparison.Ordinal))
                return text.Substring(0, text.Length - 2);
            if (low.EndsWith("ss", StringComparison.Ordinal) || low.EndsWith("us", StringComparison.Ordinal)) return text;
            if (low.EndsWith("s", StringComparison.Ordinal)) return text.Substring(0, text.Length - 1);
            return text;
        }

        private static string Norm(string text)
        {
            return Regex.Replace((text ?? "").ToLowerInvariant(), "[^a-z0-9]+", " ").Trim();
        }

        public static readonly string[] UniversalTagCategories = { MultiCategory };
        public static readonly string[] IgnoredTagCategories = { "Material Tags", "Keynote Tags", "Room Tags", "Space Tags", "Area Tags" };

        public static string TagBaseName(string tagCategoryName)
        {
            string text = (tagCategoryName ?? "").Trim();
            foreach (string suffix in new[] { " Tags", " Tag" })
                if (text.ToLowerInvariant().EndsWith(suffix.ToLowerInvariant(), StringComparison.Ordinal))
                    return text.Substring(0, text.Length - suffix.Length).Trim();
            return text;
        }

        /// <summary>Does a tag category tag elements of a model category? Pipe Tags for Pipes, Multi-Category for all.</summary>
        public static bool TagCategoryMatches(string elementCategory, string tagCategory)
        {
            tagCategory = (tagCategory ?? "").Trim();
            if (UniversalTagCategories.Contains(tagCategory)) return true;
            if (IgnoredTagCategories.Contains(tagCategory)) return false;
            string tagBase = Norm(TagBaseName(tagCategory));
            if (tagBase.Length == 0) return false;
            elementCategory = (elementCategory ?? "").Trim();
            return tagBase == Norm(elementCategory) || tagBase == Norm(Singular(elementCategory));
        }

        public static string TypeDisplay(string family, string typeName)
        {
            family = (family ?? "").Trim();
            typeName = (typeName ?? "").Trim();
            if (family.Length > 0 && typeName.Length > 0 && family != typeName) return family + " : " + typeName;
            return family.Length > 0 ? family : typeName;
        }

        /// <summary>The tag a row starts on: its default when still loaded and offered, else &lt;None&gt;. Never a guess.</summary>
        public static string DefaultTagFor(string categoryDefault, IEnumerable<string> offered)
        {
            categoryDefault = (categoryDefault ?? "").Trim();
            if (categoryDefault.Length > 0 && offered.Contains(categoryDefault)) return categoryDefault;
            return NoneTag;
        }

        /// <summary>The same link placed twice gets numbered: 'ARCH', 'ARCH (2)'.</summary>
        public static List<string> UniqueNames(IEnumerable<string> names)
        {
            var seen = new Dictionary<string, int>();
            var output = new List<string>();
            foreach (string raw in names)
            {
                string name = raw ?? "";
                int count;
                seen.TryGetValue(name, out count);
                count++;
                seen[name] = count;
                output.Add(count == 1 ? name : name + " (" + count + ")");
            }
            return output;
        }

        // ====================== geometry rules ======================

        /// <summary>The tag head: the element's point moved X along the view's right and Y along its up, model mm.</summary>
        public static XYZ HeadPoint(XYZ point, XYZ right, XYZ up, double xMm, double yMm)
        {
            return point + right * MmToFt(xMm) + up * MmToFt(yMm);
        }

        /// <summary>Which side the elbow goes: the side facing the element. No sideways offset, no side.</summary>
        public static double ElbowSide(double xMm)
        {
            if (xMm > 0) return 1.0;
            if (xMm < 0) return -1.0;
            return 0.0;
        }

        public static XYZ ExtremeAlong(IList<XYZ> points, XYZ direction, bool furthestPositive)
        {
            if (points == null || points.Count == 0) return null;
            XYZ best = points[0];
            double bestValue = best.DotProduct(direction);
            foreach (XYZ p in points)
            {
                double v = p.DotProduct(direction);
                if (furthestPositive ? v > bestValue : v < bestValue)
                {
                    best = p;
                    bestValue = v;
                }
            }
            return best;
        }

        public static bool CornersBounds(IList<XYZ> points, out XYZ lo, out XYZ hi)
        {
            lo = hi = null;
            if (points == null || points.Count == 0) return false;
            lo = new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z));
            hi = new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z));
            return true;
        }

        public static XYZ CentreOf(IList<XYZ> points)
        {
            XYZ lo, hi;
            if (!CornersBounds(points, out lo, out hi)) return null;
            return (lo + hi) / 2.0;
        }

        /// <summary>
        /// Where the leader meets the tag: the middle of the outer edge on the side the leader comes from, built from the tag's
        /// measured box. With no box, the head.
        /// </summary>
        public static XYZ LeaderAnchor(XYZ head, XYZ right, XYZ up, IList<XYZ> corners, double xMm)
        {
            if (corners == null || corners.Count == 0) return head;
            double sign = ElbowSide(xMm);
            XYZ edge = ExtremeAlong(corners, right, sign < 0);
            XYZ centre = CentreOf(corners);
            if (edge == null || centre == null) return head;
            double alongRight = (edge - head).DotProduct(right);
            double alongUp = (centre - head).DotProduct(up);
            return head + right * alongRight + up * alongUp;
        }

        /// <summary>The elbow: straight back from the anchor along the view's right.</summary>
        public static XYZ ElbowPoint(XYZ anchor, XYZ right, double xMm, double elbowMm)
        {
            if (elbowMm <= 0) return anchor;
            double sign = ElbowSide(xMm);
            if (sign == 0.0) return anchor;
            return anchor + right * (-sign * MmToFt(elbowMm));
        }

        // ====================== untangling tags vertically ======================

        public const double UntangleGapMm = 1.0;

        /// <summary>A tag's box in the view's own axes: (left, right, bottom, top).</summary>
        public static double[] ViewBox(IList<XYZ> corners, XYZ right, XYZ up)
        {
            if (corners == null || corners.Count == 0) return null;
            double[] xs = corners.Select(p => p.DotProduct(right)).ToArray();
            double[] ys = corners.Select(p => p.DotProduct(up)).ToArray();
            return new[] { xs.Min(), xs.Max(), ys.Min(), ys.Max() };
        }

        /// <summary>Untangle and Tag Tidy are one or the other; a file holding both gives Tag Tidy.</summary>
        public static void AfterPlacing(bool untangle, bool tidy, out bool untangleOut, out bool tidyOut)
        {
            if (untangle && tidy)
            {
                untangleOut = false;
                tidyOut = true;
                return;
            }
            untangleOut = untangle;
            tidyOut = tidy;
        }

        public static double UntangleGapFt(double viewScale)
        {
            return MmToFt(UntangleGapMm * Math.Max(1.0, viewScale));
        }

        public static bool BoxesTouch(double[] a, double[] b, double gap)
        {
            return a[0] < b[1] + gap && b[0] < a[1] + gap && a[2] < b[3] + gap && b[2] < a[3] + gap;
        }

        /// <summary>
        /// How far to move each tag along the view's up so no two touch: top down, left to right where level; a tag that touches
        /// one already settled drops to just below the lowest it touches, and tries again. Only ever down.
        /// </summary>
        public static Dictionary<long, double> UntangleOffsets(IList<KeyValuePair<long, double[]>> boxes, double gap)
        {
            var order = boxes.Where(b => b.Value != null)
                             .OrderBy(b => -(b.Value[2] + b.Value[3]) / 2.0).ThenBy(b => b.Value[0]).ToList();
            var settled = new List<double[]>();
            var output = new Dictionary<long, double>();
            foreach (KeyValuePair<long, double[]> item in order)
            {
                double[] box = item.Value;
                double offset = 0.0;
                for (int attempt = 0; attempt < settled.Count + 1; attempt++)
                {
                    var moved = new[] { box[0], box[1], box[2] + offset, box[3] + offset };
                    var hits = settled.Where(o => BoxesTouch(moved, o, gap)).ToList();
                    if (hits.Count == 0) break;
                    double lowest = hits.Min(o => o[2]);
                    offset = lowest - gap - box[3];
                }
                settled.Add(new[] { box[0], box[1], box[2] + offset, box[3] + offset });
                output[item.Key] = offset;
            }
            return output;
        }

        public static List<XYZ> ShiftCorners(IList<XYZ> corners, XYZ up, double offset)
        {
            if (corners == null) return null;
            return corners.Select(p => p + up * offset).ToList();
        }

        public static bool ElbowIsHorizontal(XYZ anchor, XYZ elbow, XYZ up, double toleranceMm = 1.0)
        {
            return Math.Abs(FtToMm((elbow - anchor).DotProduct(up))) <= toleranceMm;
        }

        public static double OffLevelMm(XYZ anchor, XYZ elbow, XYZ up)
        {
            return FtToMm((elbow - anchor).DotProduct(up));
        }

        /// <summary>Axis-aligned boxes overlap on every axis. A null box is unbounded.</summary>
        public static bool BoundsOverlap(XYZ aMin, XYZ aMax, XYZ bMin, XYZ bMax)
        {
            if (aMin == null || bMin == null) return true;
            if (aMax.X < bMin.X || bMax.X < aMin.X) return false;
            if (aMax.Y < bMin.Y || bMax.Y < aMin.Y) return false;
            if (aMax.Z < bMin.Z || bMax.Z < aMin.Z) return false;
            return true;
        }

        public static bool ZContains(double minZ, double maxZ, double z, double slackMm = 10.0)
        {
            double slack = MmToFt(slackMm);
            return minZ - slack <= z && z <= maxZ + slack;
        }

        public static bool PointInXY(XYZ point, XYZ boxMin, XYZ boxMax)
        {
            if (boxMin == null || boxMax == null) return true;
            return boxMin.X <= point.X && point.X <= boxMax.X && boxMin.Y <= point.Y && point.Y <= boxMax.Y;
        }

        /// <summary>A room is in a plan when the cut plane passes through it and, where cropped, its point is inside the crop.</summary>
        public static bool RoomInView(double minZ, double maxZ, double? cutZ, XYZ roomPoint, XYZ cropMin, XYZ cropMax)
        {
            if (cutZ != null && !ZContains(minZ, maxZ, cutZ.Value)) return false;
            return PointInXY(roomPoint, cropMin, cropMax);
        }

        // ====================== planning ======================

        /// <summary>
        /// What a run does in one view: with only_untagged the tagged elements are left out; with remove_previous the tags on the
        /// elements being re-tagged are deleted. Both: nothing deleted.
        /// </summary>
        public static void PlanTargets<T>(IList<KeyValuePair<ElemKey, T>> candidates, Dictionary<ElemKey, List<ElementId>> tagged,
                                          bool onlyUntagged, bool removePrevious,
                                          out List<KeyValuePair<ElemKey, T>> toTag, out List<ElementId> toDelete)
        {
            toTag = new List<KeyValuePair<ElemKey, T>>();
            toDelete = new List<ElementId>();
            foreach (KeyValuePair<ElemKey, T> candidate in candidates)
            {
                List<ElementId> tags;
                bool hasTag = tagged.TryGetValue(candidate.Key, out tags) && tags.Count > 0;
                if (onlyUntagged && hasTag) continue;
                toTag.Add(candidate);
                if (removePrevious && hasTag) toDelete.AddRange(tags);
            }
        }

        public static List<List<T>> Chunks<T>(IList<T> items, int size)
        {
            size = Math.Max(1, size);
            var output = new List<List<T>>();
            for (int i = 0; i < items.Count; i += size) output.Add(items.Skip(i).Take(size).ToList());
            return output;
        }

        public static int Percent(int done, int total)
        {
            if (total <= 0) return 100;
            return (int)Math.Min(100, Math.Max(0, 100.0 * done / total));
        }

        public static bool ShouldRepaint(int done, int total, int lastPercent)
        {
            return Percent(done, total) != lastPercent;
        }

        /// <summary>A click on a row's highlight, Windows list conventions. Returns the new anchor.</summary>
        public static T PickRows<T>(HashSet<T> selected, T anchor, bool hasAnchor, T key, IList<T> keys, bool control, bool shift, out bool anchorSet)
        {
            if (shift && hasAnchor && keys.Contains(anchor) && keys.Contains(key))
            {
                int first = keys.IndexOf(anchor), last = keys.IndexOf(key);
                if (first > last)
                {
                    int t = first;
                    first = last;
                    last = t;
                }
                var run = keys.Skip(first).Take(last - first + 1).ToList();
                if (!control) selected.Clear();
                foreach (T k in run) selected.Add(k);
                anchorSet = true;
                return anchor;
            }
            if (control)
            {
                if (!selected.Remove(key)) selected.Add(key);
                anchorSet = true;
                return key;
            }
            selected.Clear();
            selected.Add(key);
            anchorSet = true;
            return key;
        }

        /// <summary>Ticking a highlighted row ticks every highlighted row; a row outside the highlight changes alone.</summary>
        public static void ApplyTick<T>(HashSet<T> ticked, HashSet<T> selected, T key, bool on)
        {
            IEnumerable<T> targets = selected.Contains(key) && selected.Count > 1 ? selected.ToList() : new List<T> { key };
            foreach (T t in targets)
            {
                if (on) ticked.Add(t);
                else ticked.Remove(t);
            }
        }

        // ====================== the linked models list ======================

        public const double LinksMinH = 40.0;
        public const double LinksMaxH = 600.0;

        public static double LinksHeight(double value) { return Math.Max(LinksMinH, Math.Min(LinksMaxH, value)); }

        public static double? SavedLinksHeight(string text)
        {
            double value;
            if (!double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return null;
            if (double.IsNaN(value) || value <= 0) return null;
            return LinksHeight(value);
        }

        // ====================== the Family Tags groups ======================

        public static readonly string[] GroupOrder = { "views", "categories", "families" };

        public static Dictionary<string, bool> GroupStart()
        {
            return new Dictionary<string, bool> { { "views", false }, { "categories", true }, { "families", false } };
        }

        public const string SourceCurrent = "current";
        public const string SourceTicked = "ticked";
        public const string SourceSheets = "sheets";

        public static Dictionary<string, bool> ShowFamiliesGroup(Dictionary<string, bool> open)
        {
            var result = new Dictionary<string, bool>(open);
            result["categories"] = false;
            result["families"] = true;
            return result;
        }

        public static bool FamilyOpen<T>(T key, HashSet<T> collapsed, string query)
        {
            return !string.IsNullOrEmpty(query) || !collapsed.Contains(key);
        }

        public static string ViewSource(int listIndex, bool currentOnly)
        {
            if (listIndex == 1) return SourceSheets;
            return currentOnly ? SourceCurrent : SourceTicked;
        }

        /// <summary>A header button pressed: (list tab index, current only or null to leave it, open groups).</summary>
        public static Dictionary<string, bool> PickViewSource(Dictionary<string, bool> open, string source, out int index, out bool? currentOnly)
        {
            var result = new Dictionary<string, bool>(open);
            if (source == SourceCurrent)
            {
                result["views"] = false;
                result["categories"] = true;
                index = 0;
                currentOnly = true;
                return result;
            }
            result["views"] = true;
            result["categories"] = false;
            result["families"] = false;
            if (source == SourceSheets)
            {
                index = 1;
                currentOnly = null;
                return result;
            }
            index = 0;
            currentOnly = false;
            return result;
        }

        /// <summary>Open or shut one group. The first time Categories opens, Views / Sheets shuts - once per window.</summary>
        public static Dictionary<string, bool> ToggleFamilyGroup(Dictionary<string, bool> open, string group, ref bool categoriesOpenedBefore)
        {
            var result = new Dictionary<string, bool>(open);
            bool now;
            result.TryGetValue(group, out now);
            now = !now;
            result[group] = now;
            if (group == "categories" && now)
            {
                if (!categoriesOpenedBefore) result["views"] = false;
                categoriesOpenedBefore = true;
            }
            return result;
        }

        public const int GroupSlideMs = 220;

        public static bool IsOpen(Dictionary<string, bool> open, string group)
        {
            bool value;
            return open.TryGetValue(group, out value) && value;
        }

        public static void GroupChanges(Dictionary<string, bool> before, Dictionary<string, bool> after,
                                        out List<string> opening, out List<string> closing, out List<string> steady)
        {
            opening = GroupOrder.Where(g => IsOpen(after, g) && !IsOpen(before, g)).ToList();
            closing = GroupOrder.Where(g => IsOpen(before, g) && !IsOpen(after, g)).ToList();
            steady = GroupOrder.Where(g => IsOpen(before, g) && IsOpen(after, g)).ToList();
        }

        public static double SlideHeight(double start, double end, double progress)
        {
            return Math.Max(0.0, Tween(start, end, progress));
        }

        /// <summary>Every Family Tags group shut: the window shrinks to its bars. Not on Room Tags, full screen or parked.</summary>
        public static bool FitWindow(Dictionary<string, bool> open, bool onFamilyTab, bool blocked)
        {
            if (blocked || !onFamilyTab) return false;
            return !GroupOrder.Any(g => IsOpen(open, g));
        }

        /// <summary>Row heights for the groups (true = star) and whether the filler takes the slack.</summary>
        public static bool[] GroupHeights(Dictionary<string, bool> open, out bool fillerStar)
        {
            bool[] heights = GroupOrder.Select(g => IsOpen(open, g)).ToArray();
            fillerStar = !heights.Any(h => h);
            return heights;
        }

        /// <summary>The views to tag from the sheets ticked, in sheet order, each once; and the ticked sheets carrying none.</summary>
        public static List<long> ViewsFromSheets(IEnumerable<KeyValuePair<long, List<long>>> sheetViews, ICollection<long> ticked, out List<long> empty)
        {
            var output = new List<long>();
            var seen = new HashSet<long>();
            empty = new List<long>();
            foreach (KeyValuePair<long, List<long>> sheet in sheetViews)
            {
                if (!ticked.Contains(sheet.Key)) continue;
                if (sheet.Value == null || sheet.Value.Count == 0)
                {
                    empty.Add(sheet.Key);
                    continue;
                }
                foreach (long view in sheet.Value)
                    if (seen.Add(view)) output.Add(view);
            }
            return output;
        }

        // ====================== the view table ======================

        public const string BlankLabel = "(blank)";

        /// <summary>Every keyword filter and every tick filter, except the one excluded. A null tick filter is no filter.</summary>
        public static bool RowMatches(TaRow row, Dictionary<string, string> keywords, Dictionary<string, HashSet<string>> ticks, string exclude = null)
        {
            foreach (KeyValuePair<string, string> k in keywords)
            {
                if (k.Key == exclude || string.IsNullOrEmpty(k.Value)) continue;
                if (!MatchesKeywords(row.Cell(k.Key), k.Value)) return false;
            }
            foreach (KeyValuePair<string, HashSet<string>> t in ticks)
            {
                if (t.Key == exclude || t.Value == null) continue;
                if (!t.Value.Contains(row.Cell(t.Key))) return false;
            }
            return true;
        }

        public static List<TaRow> FilterRows(IEnumerable<TaRow> rows, Dictionary<string, string> keywords, Dictionary<string, HashSet<string>> ticks, string exclude = null)
        {
            return rows.Where(r => RowMatches(r, keywords, ticks, exclude)).ToList();
        }

        /// <summary>The values a column's tick list offers, with counts. Its own filter is left out, Excel style; blanks last.</summary>
        public static List<KeyValuePair<string, int>> ColumnChoices(IEnumerable<TaRow> rows, string column, Dictionary<string, string> keywords,
                                                                    Dictionary<string, HashSet<string>> ticks)
        {
            var counts = new Dictionary<string, int>();
            foreach (TaRow row in FilterRows(rows, keywords, ticks, column))
            {
                string value = row.Cell(column);
                int c;
                counts.TryGetValue(value, out c);
                counts[value] = c + 1;
            }
            return counts.OrderBy(e => e.Key.Length == 0 ? 1 : 0).ThenBy(e => e.Key, Natural).ToList();
        }

        /// <summary>A column's tick filter after one value changes; every listed value ticked is no filter (null).</summary>
        public static HashSet<string> TickFilterAfter(HashSet<string> allowed, IEnumerable<string> listedIn, string value, bool on)
        {
            var listed = new HashSet<string>(listedIn);
            var current = allowed == null ? new HashSet<string>(listed) : new HashSet<string>(allowed);
            if (on) current.Add(value);
            else current.Remove(value);
            if (listed.Count > 0 && listed.IsSubsetOf(current)) return null;
            return current;
        }

        public static bool IsFiltered(string column, Dictionary<string, string> keywords, Dictionary<string, HashSet<string>> ticks)
        {
            string k;
            HashSet<string> t;
            return (keywords.TryGetValue(column, out k) && !string.IsNullOrEmpty(k)) || (ticks.TryGetValue(column, out t) && t != null);
        }

        public sealed class Group2
        {
            public string Label;
            public List<TaRow> Members;
        }

        public sealed class Group1
        {
            public string Label;
            public List<Group2> Inner;
        }

        private static int LabelCompare(string a, string b)
        {
            int ba = a.Length == 0 ? 1 : 0, bb = b.Length == 0 ? 1 : 0;
            if (ba != bb) return ba.CompareTo(bb);
            return NaturalCompare(a, b);
        }

        /// <summary>Rows grouped under both group columns, labels natural order with blanks last, rows by view name.</summary>
        public static List<Group1> GroupRows(IEnumerable<TaRow> rows, bool useG1, bool useG2)
        {
            var tree = new Dictionary<string, Dictionary<string, List<TaRow>>>();
            foreach (TaRow row in rows)
            {
                string first = useG1 ? row.Cell("g1") : "";
                string second = useG2 ? row.Cell("g2") : "";
                Dictionary<string, List<TaRow>> inner;
                if (!tree.TryGetValue(first, out inner)) tree[first] = inner = new Dictionary<string, List<TaRow>>();
                List<TaRow> members;
                if (!inner.TryGetValue(second, out members)) inner[second] = members = new List<TaRow>();
                members.Add(row);
            }
            var cmp = Comparer<string>.Create(LabelCompare);
            var output = new List<Group1>();
            foreach (string first in tree.Keys.OrderBy(k => k, cmp))
            {
                var g = new Group1 { Label = first, Inner = new List<Group2>() };
                foreach (string second in tree[first].Keys.OrderBy(k => k, cmp))
                    g.Inner.Add(new Group2 { Label = second, Members = tree[first][second].OrderBy(r => r.Cell("name"), Natural).ToList() });
                output.Add(g);
            }
            return output;
        }

        public static string GroupId(string first, string second = null)
        {
            return second == null ? "1\u0001" + first : "2\u0001" + first + "\u0001" + second;
        }

        public static HashSet<string> AllGroupIds(List<Group1> groups, bool useG1, bool useG2)
        {
            var output = new HashSet<string>();
            foreach (Group1 g in groups)
            {
                if (useG1) output.Add(GroupId(g.Label));
                foreach (Group2 s in g.Inner)
                    if (useG2) output.Add(GroupId(g.Label, s.Label));
            }
            return output;
        }

        /// <summary>The row keys a reader can see, in the order drawn - what a Shift+click run means.</summary>
        public static List<long> FlattenVisible(List<Group1> groups, HashSet<string> collapsed, bool useG1, bool useG2)
        {
            var output = new List<long>();
            foreach (Group1 g in groups)
            {
                if (useG1 && collapsed.Contains(GroupId(g.Label))) continue;
                foreach (Group2 s in g.Inner)
                {
                    if (useG2 && collapsed.Contains(GroupId(g.Label, s.Label))) continue;
                    output.AddRange(s.Members.Select(r => r.Key));
                }
            }
            return output;
        }

        /// <summary>A group heading's tick: ticks every view under it unless all are ticked, then unticks them.</summary>
        public static void ToggleGroup(HashSet<long> ticked, ICollection<long> keys)
        {
            if (keys.Count > 0 && keys.All(ticked.Contains))
            {
                foreach (long k in keys) ticked.Remove(k);
            }
            else
            {
                foreach (long k in keys) ticked.Add(k);
            }
        }

        public const string OpenSelection = "selection";
        public const string OpenSheetSelection = "sheet_selection";
        public const string OpenSheet = "sheet";
        public const string OpenSheetEmpty = "sheet_empty";
        public const string OpenView = "view";
        public const string OpenUnlisted = "unlisted";

        /// <summary>Where a view list starts: (current only, narrowed keys, reason). See tagall_core.opening_scope.</summary>
        public static bool OpeningScope(IEnumerable<long> listedIn, long activeKey, bool activeIsSheet, IEnumerable<long> sheetViews,
                                        IEnumerable<long> selectedViews, out HashSet<long> narrowed, out string reason)
        {
            var listed = new HashSet<long>(listedIn);
            var chosen = new HashSet<long>(selectedViews.Where(listed.Contains));
            if (chosen.Count > 0)
            {
                narrowed = chosen;
                reason = activeIsSheet ? OpenSheetSelection : OpenSelection;
                return false;
            }
            if (activeIsSheet)
            {
                var onSheet = new HashSet<long>(sheetViews.Where(listed.Contains));
                narrowed = onSheet;
                reason = onSheet.Count > 0 ? OpenSheet : OpenSheetEmpty;
                return false;
            }
            narrowed = new HashSet<long>();
            if (listed.Contains(activeKey))
            {
                reason = OpenView;
                return true;
            }
            reason = OpenUnlisted;
            return false;
        }

        public static string OpeningBackLabel(string reason)
        {
            return reason == OpenSheet ? "Show Sheet Views" : "Show Selected Views";
        }

        public static List<TaRow> RestrictToPreselection(IEnumerable<TaRow> rows, HashSet<long> preselected, bool showAll)
        {
            if (preselected == null || preselected.Count == 0 || showAll) return rows.ToList();
            return rows.Where(r => preselected.Contains(r.Key)).ToList();
        }

        // ====================== sorting ======================

        public const int MaxSortLevels = 6;

        /// <summary>The sort after a click on a heading: alone flips or restarts; Shift flips a level or adds one beneath.</summary>
        public static List<KeyValuePair<string, bool>> NextSortStack(List<KeyValuePair<string, bool>> stackIn, string column, bool shift)
        {
            var stack = new List<KeyValuePair<string, bool>>(stackIn ?? new List<KeyValuePair<string, bool>>());
            int index = stack.FindIndex(l => l.Key == column);
            if (!shift)
            {
                if (stack.Count == 1 && index == 0) return new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(column, !stack[0].Value) };
                return new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(column, false) };
            }
            if (index >= 0)
            {
                stack[index] = new KeyValuePair<string, bool>(column, !stack[index].Value);
                return stack;
            }
            if (stack.Count < MaxSortLevels) stack.Add(new KeyValuePair<string, bool>(column, false));
            return stack;
        }

        /// <summary>Rows sorted by the stack, natural order, blanks last whichever way a level runs.</summary>
        public static List<TaRow> SortRows(IEnumerable<TaRow> rows, List<KeyValuePair<string, bool>> stack)
        {
            List<TaRow> ordered = rows.ToList();
            if (stack == null || stack.Count == 0) return ordered;
            Comparison<TaRow> cmp = (a, b) =>
            {
                foreach (KeyValuePair<string, bool> level in stack)
                {
                    string x = a.Cell(level.Key), y = b.Cell(level.Key);
                    bool bx = x.Trim().Length == 0, by = y.Trim().Length == 0;
                    if (bx != by) return bx ? 1 : -1;
                    int c = NaturalCompare(x, y);
                    if (level.Value) c = -c;
                    if (c != 0) return c;
                }
                return 0;
            };
            // a stable sort, as Python's is: the original position breaks ties
            var index = new Dictionary<TaRow, int>();
            for (int i = 0; i < ordered.Count; i++) index[ordered[i]] = i;
            ordered.Sort((a, b) =>
            {
                int c = cmp(a, b);
                return c != 0 ? c : index[a].CompareTo(index[b]);
            });
            return ordered;
        }

        public static string SortBadge(List<KeyValuePair<string, bool>> stack, string column)
        {
            if (stack == null) return "";
            for (int i = 0; i < stack.Count; i++)
            {
                if (stack[i].Key != column) continue;
                string arrow = stack[i].Value ? "▼" : "▲";
                return stack.Count == 1 ? arrow : (i + 1) + arrow;
            }
            return "";
        }

        // ====================== column widths ======================

        /// <summary>Widths after the edge right of column index is dragged: it grows, its neighbour shrinks, total kept.</summary>
        public static double[] ResizeColumns(double[] widthsIn, int index, double delta, double[] minimums)
        {
            double[] widths = (double[])widthsIn.Clone();
            if (index < 0 || index + 1 >= widths.Length) return widths;
            int left = index, right = index + 1;
            double lowest = minimums[left] - widths[left];
            double highest = widths[right] - minimums[right];
            delta = Math.Max(lowest, Math.Min(highest, delta));
            widths[left] += delta;
            widths[right] -= delta;
            return widths;
        }

        public static string WidthsText(double[] widths)
        {
            return string.Join(",", widths.Select(w => ((long)Math.Round(w, MidpointRounding.ToEven)).ToString(CultureInfo.InvariantCulture)));
        }

        public static double[] ParseWidths(string text, double[] defaults, double[] minimums)
        {
            string[] parts = (text ?? "").Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
            if (parts.Length != defaults.Length) return (double[])defaults.Clone();
            var output = new double[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                double value;
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out value) || value <= 0) return (double[])defaults.Clone();
                output[i] = Math.Max(minimums[i], value);
            }
            return output;
        }

        // ====================== the shrink drawer ======================

        public const int DrawerMs = 280;
        public const int DrawerTickMs = 15;
        public const double DrawerMargin = 8;
        public const double DrawerGap = 4;
        public const double DrawerMoved = 2.0;

        public static bool EdgeFillsScreen(string gripName)
        {
            return gripName == "GripN" || gripName == "GripS";
        }

        public static double EaseOut(double progress)
        {
            progress = Math.Max(0.0, Math.Min(1.0, progress));
            return 1.0 - Math.Pow(1.0 - progress, 3);
        }

        public static double Tween(double start, double end, double progress)
        {
            return start + (end - start) * EaseOut(progress);
        }

        public static int FreeSlot(IEnumerable<int> takenIn)
        {
            var taken = new HashSet<int>(takenIn);
            int slot = 0;
            while (taken.Contains(slot)) slot++;
            return slot;
        }

        public static double ShrunkTop(double areaTop, double areaBottom, double barHeight, int slot)
        {
            double top = areaBottom - DrawerMargin - barHeight - slot * (barHeight + DrawerGap);
            return Math.Max(areaTop, top);
        }

        /// <summary>Where a window opens to from its bar: back where it was, or upward from where the bar was carried.</summary>
        public static void ExpandGeometry(double savedLeft, double savedTop, double savedHeight, double barLeft, double barTop, double landedTop,
                                          double barHeight, double areaTop, double areaBottom, out double left, out double top, out double height)
        {
            height = Math.Min(savedHeight, areaBottom - areaTop);
            if (Math.Abs(barTop - landedTop) <= DrawerMoved)
            {
                left = savedLeft;
                top = savedTop;
            }
            else
            {
                left = barLeft;
                top = barTop + barHeight - height;
            }
            top = Math.Max(areaTop, Math.Min(top, areaBottom - height));
        }

        // ====================== after a run from sheets ======================

        public const int ManySheets = 8;

        public static string OpenSheetsPrompt(string summary, int count)
        {
            string question;
            if (count == 1) question = "Would you like to open the sheet?";
            else
            {
                question = "Would you like to open the " + count + " sheets?";
                if (count > ManySheets) question += " Each one opens as its own view in Revit.";
            }
            return "Done - " + summary + ".\n\n" + question;
        }

        // ====================== the tag table ======================

        /// <summary>
        /// Choosing a tag on a highlighted row applies it to every highlighted row that can take it. A row outside the highlight
        /// changes alone. &lt;None&gt; can go anywhere.
        /// </summary>
        public static void ApplyTagToRows<T>(IList<KeyValuePair<T, List<string>>> choices, HashSet<T> selected, T rowKey, bool hasRowKey, string tag,
                                             out List<T> applied, out List<T> refused)
        {
            List<T> targets;
            if (hasRowKey && (!selected.Contains(rowKey) || selected.Count < 2)) targets = new List<T> { rowKey };
            else targets = choices.Select(c => c.Key).Where(selected.Contains).ToList();
            applied = new List<T>();
            refused = new List<T>();
            foreach (T key in targets)
            {
                List<string> offered = choices.Where(c => EqualityComparer<T>.Default.Equals(c.Key, key)).Select(c => c.Value).FirstOrDefault() ?? new List<string>();
                if (tag == NoneTag || offered.Contains(tag)) applied.Add(key);
                else refused.Add(key);
            }
        }

        /// <summary>Every tag at least one of the keys can take, first seen first.</summary>
        public static List<string> AnyTagChoices<T>(IList<KeyValuePair<T, List<string>>> choices, IEnumerable<T> keys)
        {
            var output = new List<string>();
            foreach (T key in keys)
                foreach (KeyValuePair<T, List<string>> c in choices)
                {
                    if (!EqualityComparer<T>.Default.Equals(c.Key, key)) continue;
                    foreach (string tag in c.Value)
                        if (!output.Contains(tag)) output.Add(tag);
                }
            return output;
        }

        // ====================== Tag Tidy ======================

        /// <summary>
        /// Tag Tidy is a separate RevoBIM tool that has not been converted to RevoBIM Tools yet, so the option finds nothing to
        /// call - as the pyRevit Tag All did on a machine without Tag Tidy installed.
        /// </summary>
        public const string TidyMissing = "Tag Tidy is not in RevoBIM Tools yet, so this does nothing until it is.";
        public const string TidyWhy = "Tag Tidy is not in RevoBIM Tools yet, so the new tags were left where Tag All put them";

        public static string Summarise(int created, int deleted, int skipped, int problems)
        {
            var parts = new List<string> { created + " tag" + Plural(created) + " placed" };
            if (deleted > 0) parts.Add(deleted + " removed");
            if (skipped > 0) parts.Add(skipped + " skipped");
            if (problems > 0) parts.Add(problems + " problem" + Plural(problems));
            return string.Join(", ", parts);
        }

        public static bool ShouldShowResults(string mode, int problems)
        {
            mode = (mode ?? "").Trim().ToLowerInvariant();
            if (mode.Length == 0) mode = ShowProblems;
            if (mode == ShowNever) return false;
            if (mode == ShowAlways) return true;
            return problems > 0;
        }

        // ====================== theme rules ======================

        public static string ResolveTheme(string mode, bool? canvasDark)
        {
            if (mode == ThemeDark || mode == ThemeLight) return mode;
            if (canvasDark == null) return ThemeDark;
            return canvasDark.Value ? ThemeDark : ThemeLight;
        }

        public static string NextThemeMode(string mode)
        {
            int i = Array.IndexOf(ThemeOrder, mode);
            if (i < 0) return ThemeAuto;
            return ThemeOrder[(i + 1) % ThemeOrder.Length];
        }

        public static string ThemeLabel(string mode)
        {
            if (mode == ThemeDark) return "Dark";
            if (mode == ThemeLight) return "Light";
            return "Auto";
        }

        public static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "WindowBrush", "#3C4454" }, { "CardBrush", "#353D4B" }, { "FieldBrush", "#2D3441" }, { "BarBrush", "#222933" },
            { "EdgeBrush", "#4A5464" }, { "ChromeEdgeBrush", "#515C6B" }, { "TextBrush", "#EEF0F4" }, { "MutedBrush", "#ACB2B9" },
            { "BlueBrush", "#5AAEEB" }, { "OrangeBrush", "#F2A452" }, { "GreenBrush", "#3FA75A" }, { "GreenHoverBrush", "#4EC06D" },
            { "RedBrush", "#F79A96" }, { "CloseHoverBrush", "#C42B1C" }, { "OnAccentBrush", "#1B1F24" }, { "SelectBrush", "#3A7392" },
            { "HoverBrush", "#444E5E" }, { "LinkBrush", "#D4A6FB" }, { "HeaderRowBrush", "#323C48" }, { "DisabledBrush", "#6E7684" },
        };

        public static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "WindowBrush", "#F3F3F5" }, { "CardBrush", "#FFFFFF" }, { "FieldBrush", "#FFFFFF" }, { "BarBrush", "#E6E6EA" },
            { "EdgeBrush", "#C9C9CF" }, { "ChromeEdgeBrush", "#B8B8C0" }, { "TextBrush", "#1E1E22" }, { "MutedBrush", "#66666C" },
            { "BlueBrush", "#1B72BE" }, { "OrangeBrush", "#B96A12" }, { "GreenBrush", "#2E8546" }, { "GreenHoverBrush", "#37A055" },
            { "RedBrush", "#C9302C" }, { "CloseHoverBrush", "#C42B1C" }, { "OnAccentBrush", "#FFFFFF" }, { "SelectBrush", "#CFE3F5" },
            { "HoverBrush", "#E9E9EE" }, { "LinkBrush", "#7A3FB8" }, { "HeaderRowBrush", "#ECECF0" }, { "DisabledBrush", "#B0B0B6" },
        };

        public static Dictionary<string, string> Palette(string name)
        {
            return name == ThemeLight ? Light : Dark;
        }
    }
}
