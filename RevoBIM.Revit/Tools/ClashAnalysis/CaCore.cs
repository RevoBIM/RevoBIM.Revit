using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RevoBIM.Tools.ClashAnalysis
{
    /// <summary>One saved clash test (one key=value file per test, per project).</summary>
    public sealed class CaTest
    {
        public string Name = "New clash test";
        public List<string> AModels = new List<string> { "HOST" };
        public List<string> AKeys = new List<string>();
        public List<string> BModels = new List<string> { "HOST" };
        public List<string> BKeys = new List<string>();
        public string Mode = "solid";
        public double TouchMm = 5.0;
        public bool SkipConnected = true;
        public string Scope = "view";
        public int LastCount = -1;
        public string LastRun = "";

        public CaTest Copy()
        {
            var t = (CaTest)MemberwiseClone();
            t.AModels = new List<string>(AModels);
            t.AKeys = new List<string>(AKeys);
            t.BModels = new List<string>(BModels);
            t.BKeys = new List<string>(BKeys);
            return t;
        }

        public List<string> Models(string side) { return side == "a" ? AModels : BModels; }
        public List<string> Keys(string side) { return side == "a" ? AKeys : BKeys; }
    }

    /// <summary>The tool's settings (%APPDATA%\RevoBIM\clash_analysis.txt).</summary>
    public sealed class CaSettings
    {
        public int SettingsVersion = CaCore.SettingsVersion;
        public string Theme = "follow";
        public string MarkerFamily = "";
        public string Workset = "";
        public string CommentFormat = "family_type";
        public bool Debug = true;
        public string LastTest = "";
        public double WinWidth = 1280.0;
        public double WinHeight = 800.0;
        public bool TestsOpen = true;
        public bool SetsOpen = true;
        public double ModelsHeight = 0.0;
    }

    /// <summary>One side of a clash: which element, in which model, and its names.</summary>
    public sealed class CaSide
    {
        public string Uid = "", ModelKey = "", Model = "", Category = "", Family = "", Type = "";
        public long Id;
        public Autodesk.Revit.DB.ElementId Eid;
    }

    /// <summary>One clash found: the two sides, the intersection centre, its volume and size (feet), and whether it came from boxes.</summary>
    public sealed class CaClash
    {
        public CaSide A, B;
        public double[] Point;
        public double Volume;
        public double[] Size;
        public bool Approx;
    }

    /// <summary>One row of the category > family tick tree.</summary>
    public sealed class CaTreeRow
    {
        public string Kind, Cat, Fam, Label;
        public int Count;
        public bool? State;
        public bool Open;
    }

    /// <summary>
    /// Clash Analysis - pure logic (port of ca_core.py 1.4.0): names, group names and level codes, comments, the category tree,
    /// boxes and pair finding, saved tests, settings, worksets, the schedule column width, review status and the 3D section box.
    /// Nothing here touches the Revit API.
    /// </summary>
    public static class CaCore
    {
        public const string Version = "1.4.3";
        public const string ToolName = "Clash Analysis";
        public const double MmPerFt = 304.8;
        public static double MmToFt(double mm) { return mm / MmPerFt; }
        public static double FtToMm(double ft) { return ft * MmPerFt; }

        public static string G(double v) { return v.ToString("0.######", CultureInfo.InvariantCulture); }
        private static string PyFloat(double v) { return v.ToString("0.0###########", CultureInfo.InvariantCulture); }

        // ------------------------------------------------------------------ text

        private const string Forbidden = "\\:{}[]|;<>?`~";

        /// <summary>A name Revit will accept: forbidden characters become '-', runs of whitespace collapse, ends trimmed.</summary>
        public static string SanitizeName(string text)
        {
            var sb = new StringBuilder();
            foreach (char ch in text ?? "") sb.Append(Forbidden.IndexOf(ch) >= 0 ? '-' : ch);
            return string.Join(" ", sb.ToString().Split((char[])null, StringSplitOptions.RemoveEmptyEntries)).Trim();
        }

        public static string SafeFilename(string text)
        {
            const string bad = "\\/:*?\"<>|";
            var sb = new StringBuilder();
            foreach (char ch in text ?? "") sb.Append(bad.IndexOf(ch) >= 0 || ch < 32 ? '_' : ch);
            string name = sb.ToString().Trim().Trim('.');
            return name.Length > 0 ? name : "unnamed";
        }

        /// <summary>name, or name (2), name (3)... whichever is not in existing.</summary>
        public static string UniqueName(string name, IEnumerable<string> existing)
        {
            var taken = new HashSet<string>((existing ?? Enumerable.Empty<string>()).Select(e => (e ?? "").ToLowerInvariant()));
            if (!taken.Contains((name ?? "").ToLowerInvariant())) return name;
            for (int n = 2; ; n++)
            {
                string candidate = name + " (" + n + ")";
                if (!taken.Contains(candidate.ToLowerInvariant())) return candidate;
            }
        }

        // ------------------------------------------------------------------ clash group names

        public const string GroupPrefix = "CLASH-";
        private static readonly Regex GroupRe = new Regex(@"^CLASH-(\d{4})_(\d{2})_(\d{2})_(\d{2})-(\d{2})(?:_([^-\s]+))?-(.+)$");

        /// <summary>A level code safe inside a group name: letters, digits and '.' only.</summary>
        public static string LevelToken(string code)
        {
            return new string((code ?? "").Where(ch => char.IsLetterOrDigit(ch) || ch == '.').ToArray());
        }

        /// <summary>CLASH-YYYY_MM_DD_HH-MM[_LEVEL]-Name.</summary>
        public static string ClashGroupName(int[] stamp, string clashName, string levelCode = "")
        {
            string clean = SanitizeName(clashName);
            if (clean.Length == 0) clean = "Clash";
            string token = LevelToken(levelCode);
            return string.Format(CultureInfo.InvariantCulture, "CLASH-{0:0000}_{1:00}_{2:00}_{3:00}-{4:00}{5}-{6}",
                                 stamp[0], stamp[1], stamp[2], stamp[3], stamp[4], token.Length > 0 ? "_" + token : "", clean);
        }

        public sealed class GroupName
        {
            public int[] Stamp;
            public string Level = "", Clash = "", Sort = "", DisplayDate = "";
        }

        /// <summary>The parts of a clash group name, or null when the name is not in the clash group format.</summary>
        public static GroupName ParseClashGroupName(string name)
        {
            Match match = GroupRe.Match(name ?? "");
            if (!match.Success) return null;
            int[] parts = Enumerable.Range(1, 5).Select(i => int.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
            if (!(parts[1] >= 1 && parts[1] <= 12 && parts[2] >= 1 && parts[2] <= 31 && parts[3] >= 0 && parts[3] <= 23 && parts[4] >= 0 && parts[4] <= 59)) return null;
            // UniqueName may have added " (2)" to keep the type name free
            string clash = Regex.Replace(match.Groups[7].Value, @" \(\d+\)$", "");
            return new GroupName
            {
                Stamp = parts,
                Level = match.Groups[6].Success ? match.Groups[6].Value : "",
                Clash = clash,
                Sort = string.Format(CultureInfo.InvariantCulture, "{0:0000}{1:00}{2:00}{3:00}{4:00}", parts[0], parts[1], parts[2], parts[3], parts[4]),
                DisplayDate = string.Format(CultureInfo.InvariantCulture, "{2:00}/{1:00}/{0:0000} {3:00}:{4:00}", parts[0], parts[1], parts[2], parts[3], parts[4]),
            };
        }

        // ------------------------------------------------------------------ level codes

        private static readonly Tuple<string, int>[] Ordinals =
        {
            Tuple.Create("first", 1), Tuple.Create("second", 2), Tuple.Create("third", 3), Tuple.Create("fourth", 4), Tuple.Create("fifth", 5),
            Tuple.Create("sixth", 6), Tuple.Create("seventh", 7), Tuple.Create("eighth", 8), Tuple.Create("ninth", 9), Tuple.Create("tenth", 10),
            Tuple.Create("eleventh", 11), Tuple.Create("twelfth", 12),
        };

        private static readonly Tuple<string, string>[] Words =
        {
            Tuple.Create("lower ground", "LG"), Tuple.Create("upper ground", "UG"), Tuple.Create("ground", "GF"), Tuple.Create("mezzanine", "MZ"),
            Tuple.Create("podium", "PD"), Tuple.Create("roof", "RF"), Tuple.Create("parapet", "PP"), Tuple.Create("plant", "PL"), Tuple.Create("foundation", "FDN"),
        };

        /// <summary>
        /// Short code for a level name: 'L02 - First Floor' -> L02, 'Level 2' -> L02, 'Level -1' -> B01, 'Ground Floor' -> GF,
        /// 'Basement 2' -> B2, '3rd Floor' -> L03, 'Second Floor' -> L02, 'Roof' -> RF, otherwise the initials.
        /// </summary>
        public static string LevelAbbreviation(string name)
        {
            string text = string.Join(" ", (name ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            string low = text.ToLowerInvariant();
            Match m = Regex.Match(text, @"^([A-Za-z]{0,3}\d{1,3}[A-Za-z]?)(?=$|[\s\-_.:,])");
            if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
            m = Regex.Match(text, @"^([A-Z]{1,3})(?=\s*[-_:,]|$)");
            if (m.Success) return m.Groups[1].Value;
            m = Regex.Match(low, @"\blevel\s*(-?)\s*(\d{1,3})\b");
            if (m.Success)
            {
                int n = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                return (m.Groups[1].Value.Length > 0 ? "B" : "L") + n.ToString("00", CultureInfo.InvariantCulture);
            }
            m = Regex.Match(low, @"\bbasement\s*(\d{0,2})\b");
            if (m.Success) return "B" + m.Groups[1].Value;
            foreach (Tuple<string, string> word in Words)
                if (Regex.IsMatch(low, @"\b" + word.Item1 + @"\b")) return word.Item2;
            m = Regex.Match(low, @"\b(\d{1,3})(st|nd|rd|th)\b");
            if (m.Success) return "L" + int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture).ToString("00", CultureInfo.InvariantCulture);
            foreach (Tuple<string, int> ord in Ordinals)
                if (Regex.IsMatch(low, @"\b" + ord.Item1 + @"\b")) return "L" + ord.Item2.ToString("00", CultureInfo.InvariantCulture);
            string initials = string.Concat(Regex.Matches(text, @"[A-Za-z]+|\d+").Cast<Match>()
                                                 .Select(b => char.IsDigit(b.Value[0]) ? b.Value : b.Value.Substring(0, 1))).ToUpperInvariant();
            string token = LevelToken(initials);
            if (token.Length > 6) token = token.Substring(0, 6);
            return token.Length > 0 ? token : "LVL";
        }

        /// <summary>{level name: code}, every code different; levels sharing a code fall back to their full name.</summary>
        public static Dictionary<string, string> LevelCodes(IList<string> names)
        {
            var codes = new Dictionary<string, string>();
            foreach (string n in names) codes[n] = LevelToken(LevelAbbreviation(n));
            var seen = new Dictionary<string, List<string>>();
            foreach (string n in names)
            {
                string key = codes[n].ToLowerInvariant();
                if (!seen.ContainsKey(key)) seen[key] = new List<string>();
                seen[key].Add(n);
            }
            foreach (List<string> group in seen.Values)
            {
                if (group.Count <= 1) continue;
                foreach (string n in group)
                {
                    string token = LevelToken(n);
                    if (token.Length > 16) token = token.Substring(0, 16);
                    if (token.Length > 0) codes[n] = token;
                }
            }
            var taken = new HashSet<string>();
            foreach (string n in names.Distinct().OrderBy(s => s, StringComparer.Ordinal))
            {
                string code = codes[n], bse = code;
                int k = 2;
                while (taken.Contains(code.ToLowerInvariant())) code = bse + "." + k++;
                taken.Add(code.ToLowerInvariant());
                codes[n] = code;
            }
            return codes;
        }

        // ------------------------------------------------------------------ clash families already in place

        public const double DuplicateMm = 100.0;

        /// <summary>Points on a grid: Near(p) is true when a stored point lies within tol of p.</summary>
        public sealed class PointIndex
        {
            private readonly double tol;
            private readonly Dictionary<(long, long, long), List<double[]>> cells = new Dictionary<(long, long, long), List<double[]>>();

            public PointIndex(IEnumerable<double[]> points, double tol)
            {
                this.tol = Math.Max(tol, 1e-9);
                foreach (double[] p in points) Add(p);
            }

            private (long, long, long) Cell(double[] p)
            {
                return ((long)Math.Floor(p[0] / tol), (long)Math.Floor(p[1] / tol), (long)Math.Floor(p[2] / tol));
            }

            public void Add(double[] p)
            {
                var c = Cell(p);
                List<double[]> list;
                if (!cells.TryGetValue(c, out list)) cells[c] = list = new List<double[]>();
                list.Add(new[] { p[0], p[1], p[2] });
            }

            public bool Near(double[] p)
            {
                var c = Cell(p);
                double t2 = tol * tol;
                for (long dx = -1; dx <= 1; dx++)
                    for (long dy = -1; dy <= 1; dy++)
                        for (long dz = -1; dz <= 1; dz++)
                        {
                            List<double[]> list;
                            if (!cells.TryGetValue((c.Item1 + dx, c.Item2 + dy, c.Item3 + dz), out list)) continue;
                            foreach (double[] q in list)
                                if ((q[0] - p[0]) * (q[0] - p[0]) + (q[1] - p[1]) * (q[1] - p[1]) + (q[2] - p[2]) * (q[2] - p[2]) <= t2) return true;
                        }
                return false;
            }
        }

        /// <summary>Escape a term for a DataView RowFilter LIKE, so an apostrophe or a bracket cannot break it.</summary>
        public static string SqlLikeEscape(string term)
        {
            var sb = new StringBuilder();
            foreach (char ch in term ?? "")
            {
                if (ch == '\'') sb.Append("''");
                else if ("[]%*".IndexOf(ch) >= 0) sb.Append('[').Append(ch).Append(']');
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        public static string RowFilter(string term, string column = "search")
        {
            term = (term ?? "").Trim();
            if (term.Length == 0) return "";
            return "[" + column + "] LIKE '%" + SqlLikeEscape(term.ToLowerInvariant()) + "%'";
        }

        public static bool IsClashGroupName(string name) { return ParseClashGroupName(name) != null; }

        // ------------------------------------------------------------------ comments written to each placed clash family

        public static readonly string[][] CommentFormats =
        {
            new[] { "family_type", "Family : Type" }, new[] { "family", "Family" }, new[] { "category", "Category" }, new[] { "category_family", "Category - Family" },
        };

        public const string Vs = "-vs-";

        public static string Describe(CaSide side, string fmt)
        {
            string cat = (side.Category ?? "").Trim();
            string fam = (side.Family ?? "").Trim();
            if (fam.Length == 0) fam = cat;
            string typ = (side.Type ?? "").Trim();
            if (fmt == "category") return cat.Length > 0 ? cat : fam;
            if (fmt == "family") return fam;
            if (fmt == "category_family") return cat.Length > 0 && cat != fam ? cat + " - " + fam : fam;
            if (typ.Length > 0 && typ != fam) return fam + " : " + typ;
            return fam;
        }

        public static string CommentText(CaSide a, CaSide b, string fmt = "family_type") { return Describe(a, fmt) + Vs + Describe(b, fmt); }

        /// <summary>[(comment, count)] most frequent first, blanks as '(blank)'.</summary>
        public static List<Tuple<string, int>> CommentReport(IEnumerable<string> comments)
        {
            var counts = new Dictionary<string, int>();
            foreach (string c in comments)
            {
                string key = (c ?? "").Trim();
                if (key.Length == 0) key = "(blank)";
                counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
            }
            return counts.Select(p => Tuple.Create(p.Key, p.Value)).OrderBy(r => -r.Item2).ThenBy(r => r.Item1.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        // ------------------------------------------------------------------ category / family keys and the picker tree

        public const string KeySep = "|";
        public const string Whole = "*";

        public static string CfKey(string category, string family) { return (category ?? "") + KeySep + (family ?? ""); }

        public static string[] SplitKey(string key)
        {
            key = key ?? "";
            int at = key.IndexOf(KeySep, StringComparison.Ordinal);
            return at < 0 ? new[] { key, Whole } : new[] { key.Substring(0, at), key.Substring(at + 1) };
        }

        public static bool KeyMatches(ISet<string> keys, string category, string family)
        {
            return keys.Contains(CfKey(category, family)) || keys.Contains(CfKey(category, Whole));
        }

        private static readonly string[] ImportExtensions = { ".dwg", ".dxf", ".dgn", ".sat", ".skp", ".ifc", ".3dm", ".rvt", ".nwc", ".nwd", ".pdf", ".jpg", ".png" };

        /// <summary>Revit's own model categories only: no user-made (import) categories, sub-categories, &lt;names&gt; or file-like names.</summary>
        public static bool IsModelCategory(string name, bool builtin, bool hasParent, bool modelType)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || !modelType || !builtin || hasParent) return false;
            if (name.StartsWith("<") || name.EndsWith(">")) return false;
            string low = name.ToLowerInvariant();
            foreach (string ext in ImportExtensions)
                if (low.EndsWith(ext) || low.Contains(ext + " ")) return false;
            return true;
        }

        /// <summary>Height of a Models list that shows rows models without scrolling.</summary>
        public static double ModelsListHeight(int rows = 7, double rowPx = 24.0, double chromePx = 6.0) { return rows * rowPx + chromePx; }

        public static Dictionary<string, Dictionary<string, int>> MergeCatalogs(IEnumerable<Dictionary<string, Dictionary<string, int>>> catalogs)
        {
            var output = new Dictionary<string, Dictionary<string, int>>();
            foreach (Dictionary<string, Dictionary<string, int>> map in catalogs)
                foreach (KeyValuePair<string, Dictionary<string, int>> cat in map)
                {
                    if (!output.TryGetValue(cat.Key, out Dictionary<string, int> slot)) output[cat.Key] = slot = new Dictionary<string, int>();
                    foreach (KeyValuePair<string, int> fam in cat.Value) slot[fam.Key] = (slot.TryGetValue(fam.Key, out int n) ? n : 0) + fam.Value;
                }
            return output;
        }

        /// <summary>Category &gt; family tick list with collapse and search. Pure state: the window draws whatever Rows() returns.</summary>
        public sealed class CatalogTree
        {
            public Dictionary<string, Dictionary<string, int>> Catalog = new Dictionary<string, Dictionary<string, int>>();
            public HashSet<string> Ticked = new HashSet<string>();
            public HashSet<string> Collapsed = new HashSet<string>();
            private readonly HashSet<string> seen = new HashSet<string>();

            public CatalogTree(Dictionary<string, Dictionary<string, int>> catalog = null, IEnumerable<string> ticked = null)
            {
                SetCatalog(catalog ?? new Dictionary<string, Dictionary<string, int>>(), ticked ?? Array.Empty<string>());
            }

            public void SetCatalog(Dictionary<string, Dictionary<string, int>> catalog, IEnumerable<string> ticked = null)
            {
                Catalog = catalog.ToDictionary(p => p.Key, p => new Dictionary<string, int>(p.Value));
                var keep = new HashSet<string>(ticked ?? Ticked);
                Ticked = new HashSet<string>();
                foreach (string key in keep)
                {
                    string[] cf = SplitKey(key);
                    if (cf[1] == Whole)
                    {
                        if (Catalog.TryGetValue(cf[0], out Dictionary<string, int> fams)) foreach (string f in fams.Keys) Ticked.Add(CfKey(cf[0], f));
                        else Ticked.Add(key);   // keep a choice for a model not loaded right now
                    }
                    else Ticked.Add(key);
                }
                // categories arrive collapsed; ones the user has opened stay open
                foreach (string fresh in Catalog.Keys.Where(k => !seen.Contains(k)).ToList())
                {
                    Collapsed.Add(fresh);
                    seen.Add(fresh);
                }
            }

            public List<string> Families(string cat)
            {
                return Catalog.TryGetValue(cat, out Dictionary<string, int> fams)
                    ? fams.Keys.OrderBy(s => s.ToLowerInvariant(), StringComparer.Ordinal).ToList()
                    : new List<string>();
            }

            public List<string> Categories() { return Catalog.Keys.OrderBy(s => s.ToLowerInvariant(), StringComparer.Ordinal).ToList(); }

            /// <summary>true all, false none, null some.</summary>
            public bool? CatState(string cat)
            {
                List<string> fams = Families(cat);
                if (fams.Count == 0) return Ticked.Contains(CfKey(cat, Whole));
                int n = fams.Count(f => Ticked.Contains(CfKey(cat, f)));
                if (n == 0) return false;
                if (n == fams.Count) return true;
                return null;
            }

            public void ToggleCategory(string cat)
            {
                bool? state = CatState(cat);
                foreach (string f in Families(cat))
                {
                    if (state == true) Ticked.Remove(CfKey(cat, f));
                    else Ticked.Add(CfKey(cat, f));
                }
            }

            public void ToggleFamily(string cat, string fam)
            {
                string key = CfKey(cat, fam);
                if (!Ticked.Remove(key)) Ticked.Add(key);
            }

            public void ToggleCollapse(string cat)
            {
                if (!Collapsed.Remove(cat)) Collapsed.Add(cat);
            }

            public void SetAllCollapsed(bool collapsed) { Collapsed = collapsed ? new HashSet<string>(Catalog.Keys) : new HashSet<string>(); }

            public void Clear() { Ticked = new HashSet<string>(); }

            public List<CaTreeRow> Rows(string search)
            {
                string term = (search ?? "").Trim().ToLowerInvariant();
                var output = new List<CaTreeRow>();
                foreach (string cat in Categories())
                {
                    List<string> fams = Families(cat);
                    bool catHit = term.Length == 0 || cat.ToLowerInvariant().Contains(term);
                    List<string> famHits = fams.Where(f => catHit || f.ToLowerInvariant().Contains(term)).ToList();
                    if (term.Length > 0 && !catHit && famHits.Count == 0) continue;
                    bool isOpen = !Collapsed.Contains(cat) || term.Length > 0;
                    output.Add(new CaTreeRow { Kind = "cat", Cat = cat, Fam = Whole, Label = cat, Count = Catalog[cat].Values.Sum(), State = CatState(cat), Open = isOpen });
                    if (!isOpen) continue;
                    foreach (string fam in famHits)
                        output.Add(new CaTreeRow { Kind = "fam", Cat = cat, Fam = fam, Label = fam, Count = Catalog[cat][fam], State = Ticked.Contains(CfKey(cat, fam)), Open = true });
                }
                return output;
            }

            /// <summary>Ticked keys, collapsed to cat|* where a whole category is ticked.</summary>
            public List<string> ChosenKeys()
            {
                var output = new HashSet<string>();
                foreach (string cat in Categories())
                    if (CatState(cat) == true && Families(cat).Count > 0) output.Add(CfKey(cat, Whole));
                foreach (string key in Ticked)
                {
                    string[] cf = SplitKey(key);
                    if (output.Contains(CfKey(cf[0], Whole))) continue;
                    output.Add(key);
                }
                return output.OrderBy(s => s, StringComparer.Ordinal).ToList();
            }

            /// <summary>(families ticked, categories they are in).</summary>
            public int[] Summary()
            {
                var cats = new HashSet<string>();
                foreach (string key in Ticked) cats.Add(SplitKey(key)[0]);
                return new[] { Ticked.Count, cats.Count };
            }
        }

        // ------------------------------------------------------------------ boxes and pair finding (Revit feet)

        public static double[] BoxFromPoints(IEnumerable<double[]> points)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
            foreach (double[] p in points)
            {
                x0 = Math.Min(x0, p[0]); y0 = Math.Min(y0, p[1]); z0 = Math.Min(z0, p[2]);
                x1 = Math.Max(x1, p[0]); y1 = Math.Max(y1, p[1]); z1 = Math.Max(z1, p[2]);
            }
            return new[] { x0, y0, z0, x1, y1, z1 };
        }

        public static IEnumerable<double[]> BoxCorners(double[] b)
        {
            foreach (double x in new[] { b[0], b[3] })
                foreach (double y in new[] { b[1], b[4] })
                    foreach (double z in new[] { b[2], b[5] })
                        yield return new[] { x, y, z };
        }

        public static double[] TransformBox(double[] box, Func<double[], double[]> fn)
        {
            return fn == null ? box : BoxFromPoints(BoxCorners(box).Select(fn));
        }

        public static bool BoxesOverlap(double[] a, double[] b, double pad = 0.0)
        {
            return a[0] - pad <= b[3] && b[0] - pad <= a[3] && a[1] - pad <= b[4] && b[1] - pad <= a[4] && a[2] - pad <= b[5] && b[2] - pad <= a[5];
        }

        public static double[] OverlapBox(double[] a, double[] b)
        {
            var box = new[] { Math.Max(a[0], b[0]), Math.Max(a[1], b[1]), Math.Max(a[2], b[2]), Math.Min(a[3], b[3]), Math.Min(a[4], b[4]), Math.Min(a[5], b[5]) };
            return box[0] > box[3] || box[1] > box[4] || box[2] > box[5] ? null : box;
        }

        public static double[] BoxCentre(double[] b) { return new[] { (b[0] + b[3]) / 2.0, (b[1] + b[4]) / 2.0, (b[2] + b[5]) / 2.0 }; }
        public static double[] BoxExtents(double[] b) { return new[] { b[3] - b[0], b[4] - b[1], b[5] - b[2] }; }
        public static double MinExtent(double[] b) { return BoxExtents(b).Min(); }

        private static int[] Cells(double[] b, double cell)
        {
            return new[]
            {
                (int)Math.Floor(b[0] / cell), (int)Math.Floor(b[1] / cell), (int)Math.Floor(b[2] / cell),
                (int)Math.Floor(b[3] / cell), (int)Math.Floor(b[4] / cell), (int)Math.Floor(b[5] / cell),
            };
        }

        /// <summary>A cell about twice the median box size.</summary>
        public static double GridCellSize(IList<double[]> boxes, double floor = 1.0, double ceiling = 50.0)
        {
            if (boxes.Count == 0) return floor;
            List<double> sizes = boxes.Select(b => BoxExtents(b).Max()).OrderBy(v => v).ToList();
            double median = sizes[sizes.Count / 2];
            return Math.Max(floor, Math.Min(ceiling, median * 2.0));
        }

        /// <summary>Index pairs (ia, ib) whose boxes overlap: a uniform grid over set B keeps it near linear.</summary>
        public static List<int[]> CandidatePairs(IList<double[]> boxesA, IList<double[]> boxesB, double pad = 0.0, double? cellSize = null)
        {
            var output = new List<int[]>();
            if (boxesA.Count == 0 || boxesB.Count == 0) return output;
            double cell = cellSize ?? GridCellSize(boxesA.Concat(boxesB).ToList());
            // a huge element (a slab) goes in a separate list and is checked against everything
            var grid = new Dictionary<(int, int, int), List<int>>();
            var big = new List<int>();
            for (int ib = 0; ib < boxesB.Count; ib++)
            {
                int[] c = Cells(boxesB[ib], cell);
                if ((long)(c[3] - c[0] + 1) * (c[4] - c[1] + 1) * (c[5] - c[2] + 1) > 4096)
                {
                    big.Add(ib);
                    continue;
                }
                for (int i = c[0]; i <= c[3]; i++)
                    for (int j = c[1]; j <= c[4]; j++)
                        for (int k = c[2]; k <= c[5]; k++)
                        {
                            if (!grid.TryGetValue((i, j, k), out List<int> list)) grid[(i, j, k)] = list = new List<int>();
                            list.Add(ib);
                        }
            }
            for (int ia = 0; ia < boxesA.Count; ia++)
            {
                double[] box = boxesA[ia];
                var padded = new[] { box[0] - pad, box[1] - pad, box[2] - pad, box[3] + pad, box[4] + pad, box[5] + pad };
                var seenB = new HashSet<int>();
                int[] c = Cells(padded, cell);
                IEnumerable<int> pool;
                if ((long)(c[3] - c[0] + 1) * (c[4] - c[1] + 1) * (c[5] - c[2] + 1) > 4096) pool = Enumerable.Range(0, boxesB.Count);
                else
                {
                    var list = new List<int>();
                    for (int i = c[0]; i <= c[3]; i++)
                        for (int j = c[1]; j <= c[4]; j++)
                            for (int k = c[2]; k <= c[5]; k++)
                                if (grid.TryGetValue((i, j, k), out List<int> found)) list.AddRange(found);
                    list.AddRange(big);
                    pool = list;
                }
                foreach (int ib in pool)
                {
                    if (!seenB.Add(ib)) continue;
                    if (BoxesOverlap(box, boxesB[ib], pad)) output.Add(new[] { ia, ib });
                }
            }
            return output;
        }

        /// <summary>The same two elements give the same key whichever set each came from.</summary>
        public static string PairKey(string uidA, string uidB)
        {
            return string.CompareOrdinal(uidA, uidB) <= 0 ? uidA + "\n" + uidB : uidB + "\n" + uidA;
        }

        /// <summary>An intersection thinner than touchFt in any direction is two faces touching, not a clash.</summary>
        public static bool IsTouching(double[] intersectionBox, double touchFt)
        {
            return intersectionBox == null || MinExtent(intersectionBox) < touchFt;
        }

        public static double[] WeightedCentroid(IEnumerable<Tuple<double[], double>> parts)
        {
            double total = 0, sx = 0, sy = 0, sz = 0;
            foreach (Tuple<double[], double> part in parts)
            {
                double w = part.Item2;
                if (w <= 0) continue;
                total += w;
                sx += part.Item1[0] * w;
                sy += part.Item1[1] * w;
                sz += part.Item1[2] * w;
            }
            return total <= 0 ? null : new[] { sx / total, sy / total, sz / total };
        }

        /// <summary>The highest level at or below z, or the lowest when it is below them all. levels: (index, elevation).</summary>
        public static int? ChooseLevel(IList<Tuple<int, double>> levels, double z)
        {
            if (levels == null || levels.Count == 0) return null;
            List<Tuple<int, double>> ordered = levels.OrderBy(l => l.Item2).ToList();
            int best = ordered[0].Item1;
            foreach (Tuple<int, double> l in ordered) if (l.Item2 <= z + 1e-6) best = l.Item1;
            return best;
        }

        /// <summary>The view's level when the test ran on a floor plan, otherwise the closest level at or below the clash.</summary>
        public static int? MarkerLevel(int? fixedLevel, IList<Tuple<int, double>> levelPairs, double z)
        {
            return fixedLevel ?? ChooseLevel(levelPairs, z);
        }

        // ------------------------------------------------------------------ results

        public static string SideLabel(CaSide side) { return Describe(side, "family_type"); }

        /// <summary>[(label A, label B, count)] most clashes first.</summary>
        public static List<Tuple<string, string, int>> Summarise(IEnumerable<CaClash> clashes)
        {
            var counts = new Dictionary<Tuple<string, string>, int>();
            foreach (CaClash c in clashes)
            {
                var key = Tuple.Create(SideLabel(c.A), SideLabel(c.B));
                counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
            }
            return counts.Select(p => Tuple.Create(p.Key.Item1, p.Key.Item2, p.Value))
                         .OrderBy(r => -r.Item3).ThenBy(r => r.Item1.ToLowerInvariant(), StringComparer.Ordinal).ThenBy(r => r.Item2.ToLowerInvariant(), StringComparer.Ordinal)
                         .ToList();
        }

        // ------------------------------------------------------------------ saved clash tests

        public const string ListSep = "||";
        public static readonly string[][] DetectModes = { new[] { "solid", "Solid intersection" }, new[] { "box", "Bounding box (fast)" } };
        public static readonly string[][] RunScopes = { new[] { "view", "Current view" }, new[] { "project", "Whole project" } };

        public static CaTest NewTest(string name = null)
        {
            var test = new CaTest();
            if (!string.IsNullOrEmpty(name)) test.Name = name;
            return test;
        }

        public static string DumpTest(CaTest test)
        {
            var lines = new List<string>
            {
                "version=1",
                "a_keys=" + string.Join(ListSep, test.AKeys),
                "a_models=" + string.Join(ListSep, test.AModels),
                "b_keys=" + string.Join(ListSep, test.BKeys),
                "b_models=" + string.Join(ListSep, test.BModels),
                "last_count=" + test.LastCount.ToString(CultureInfo.InvariantCulture),
                "last_run=" + test.LastRun,
                "mode=" + test.Mode,
                "name=" + test.Name,
                "scope=" + test.Scope,
                "skip_connected=" + (test.SkipConnected ? "1" : "0"),
                "touch_mm=" + PyFloat(test.TouchMm),
            };
            return string.Join("\n", lines) + "\n";
        }

        public static CaTest ParseTest(string text)
        {
            CaTest test = NewTest();
            foreach (string raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                int eq = raw.IndexOf('=');
                if (eq < 0) continue;
                string key = raw.Substring(0, eq).Trim(), value = raw.Substring(eq + 1);
                Func<List<string>> list = () => value.Split(new[] { ListSep }, StringSplitOptions.None).Where(v => v.Trim().Length > 0).ToList();
                try
                {
                    switch (key)
                    {
                        case "name": test.Name = value; break;
                        case "a_models": test.AModels = list(); break;
                        case "a_keys": test.AKeys = list(); break;
                        case "b_models": test.BModels = list(); break;
                        case "b_keys": test.BKeys = list(); break;
                        case "mode": test.Mode = value; break;
                        case "touch_mm": test.TouchMm = double.Parse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture); break;
                        case "skip_connected": test.SkipConnected = value.Trim() == "1" || value.Trim() == "true" || value.Trim() == "True"; break;
                        case "scope": test.Scope = value; break;
                        case "last_count": test.LastCount = int.Parse(value.Trim(), CultureInfo.InvariantCulture); break;
                        case "last_run": test.LastRun = value; break;
                    }
                }
                catch (Exception)
                {
                }
            }
            if (!DetectModes.Any(m => m[0] == test.Mode)) test.Mode = "solid";
            if (!RunScopes.Any(s => s[0] == test.Scope)) test.Scope = "view";
            return test;
        }

        /// <summary>The tidied name for renaming saved test old to new, and the problem with it (null when fine).</summary>
        public static string CheckTestName(string newName, string old, IEnumerable<string> existing, out string clean)
        {
            clean = string.Join(" ", (newName ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            if (clean.Length == 0) return "The name cannot be blank.";
            if (clean.Contains(ListSep)) return "The name cannot contain \"||\".";
            string oldKey = (old ?? "").ToLowerInvariant();
            foreach (string o in existing)
            {
                if (o.ToLowerInvariant() == oldKey) continue;
                if (o.ToLowerInvariant() == clean.ToLowerInvariant()) return "There is already a clash test called \"" + o + "\".";
                if (SafeFilename(o).ToLowerInvariant() == SafeFilename(clean).ToLowerInvariant())
                    return "\"" + clean + "\" would be saved over the clash test \"" + o + "\" - change a character other than \\ / : * ? \" < > |";
            }
            return null;
        }

        /// <summary>One folder of saved tests per project, whoever's local copy is open.</summary>
        public static string ProjectKey(string title, string centralPath)
        {
            string name = (centralPath ?? "").Replace('/', '\\').Split('\\').Last();
            if (name.Length == 0) name = title ?? "";
            if (name.ToLowerInvariant().EndsWith(".rvt")) name = name.Substring(0, name.Length - 4);
            return SafeFilename(name);
        }

        // ------------------------------------------------------------------ worksets offered for clash families

        public const string SuggestedWorkset = "Z_BIM_Clash_Sphere";
        public const string WsCreate = "<create>";
        public const string WsCustom = "<custom>";

        /// <summary>(kind, name): kind is 'create', 'custom', 'existing' or null.</summary>
        public static string[] ParseWsTag(string tag)
        {
            tag = tag ?? "";
            if (tag.Length == 0) return new[] { null, "" };
            if (tag == WsCustom) return new[] { "custom", "" };
            if (tag.StartsWith(WsCreate, StringComparison.Ordinal)) return new[] { "create", tag.Substring(WsCreate.Length) };
            return new[] { "existing", tag };
        }

        /// <summary>What the workset lists offer: the suggested workset to create, pending names, 'Custom workset...', then the model's. [kind, name, tag]</summary>
        public static List<string[]> WorksetEntries(IList<string> existing, IEnumerable<string> pending)
        {
            var taken = new HashSet<string>(existing.Select(n => n.ToLowerInvariant()));
            var output = new List<string[]>();
            var offered = new HashSet<string>();
            foreach (string name in new[] { SuggestedWorkset }.Concat(pending ?? Enumerable.Empty<string>()))
            {
                string key = name.ToLowerInvariant();
                if (taken.Contains(key) || !offered.Add(key)) continue;
                output.Add(new[] { "create", name, WsCreate + name });
            }
            output.Add(new[] { "custom", "Custom workset...", WsCustom });
            foreach (string name in existing) output.Add(new[] { "existing", name, name });
            return output;
        }

        /// <summary>The saved workset when it is still offered, else the suggested workset, whether it exists or not.</summary>
        public static string DefaultWsTag(string saved, List<string[]> entries)
        {
            foreach (string wanted in new[] { saved, SuggestedWorkset })
            {
                string key = (wanted ?? "").ToLowerInvariant();
                if (key.Length == 0) continue;
                foreach (string[] e in entries)
                    if (e[0] != "custom" && e[1].ToLowerInvariant() == key) return e[2];
            }
            foreach (string[] e in entries) if (e[0] != "custom") return e[2];
            return null;
        }

        /// <summary>The tidied name and the problem with it; existingName is set when the model already has it (use it, create nothing).</summary>
        public static string CheckWorksetName(string text, IEnumerable<string> existing, out string clean, out string existingName)
        {
            existingName = null;
            clean = string.Join(" ", (text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            if (clean.Length == 0) return "The workset name cannot be blank.";
            List<char> bad = clean.Where(ch => Forbidden.IndexOf(ch) >= 0 || ch < 32).Distinct().OrderBy(c => c).ToList();
            if (bad.Count > 0) return "A workset name cannot contain " + string.Join(" ", bad);
            if (clean.StartsWith("<")) return "A workset name cannot start with \"<\".";
            foreach (string name in existing)
                if (name.ToLowerInvariant() == clean.ToLowerInvariant())
                {
                    existingName = name;
                    return null;
                }
            return null;
        }

        // ------------------------------------------------------------------ the clash schedule

        public const string ScheduleName = "BIM_Clash Analysis Schedule";
        private const double ScheduleMmPerChar = 2.0, SchedulePadMm = 8.0, ScheduleMinMm = 60.0, ScheduleMaxMm = 400.0, ScheduleEmptyMm = 120.0;
        public const double ScheduleLevelMm = 40.0;

        /// <summary>Width of the Comments column so the longest comment shows in full.</summary>
        public static double CommentColumnMm(IEnumerable<string> comments)
        {
            int longest = comments.Select(c => (c ?? "").Trim().Length).DefaultIfEmpty(0).Max();
            if (longest == 0) return ScheduleEmptyMm;
            return Math.Max(ScheduleMinMm, Math.Min(ScheduleMaxMm, longest * ScheduleMmPerChar + SchedulePadMm));
        }

        // ------------------------------------------------------------------ settings

        public const int SettingsVersion = 1;
        public static readonly string[] Themes = { "follow", "dark", "light" };

        public static CaSettings ParseSettings(string text)
        {
            var s = new CaSettings();
            var d = new CaSettings();
            foreach (string raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                int eq = raw.IndexOf('=');
                if (eq < 0 || raw.Trim().StartsWith("#")) continue;
                string key = raw.Substring(0, eq).Trim(), value = raw.Substring(eq + 1);
                try
                {
                    switch (key)
                    {
                        case "settings_version": s.SettingsVersion = int.Parse(value.Trim(), CultureInfo.InvariantCulture); break;
                        case "theme": s.Theme = value; break;
                        case "marker_family": s.MarkerFamily = value; break;
                        case "workset": s.Workset = value; break;
                        case "comment_format": s.CommentFormat = value; break;
                        case "debug": s.Debug = Bool(value); break;
                        case "last_test": s.LastTest = value; break;
                        case "win_width": s.WinWidth = double.Parse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture); break;
                        case "win_height": s.WinHeight = double.Parse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture); break;
                        case "tests_open": s.TestsOpen = Bool(value); break;
                        case "sets_open": s.SetsOpen = Bool(value); break;
                        case "models_height": s.ModelsHeight = double.Parse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture); break;
                    }
                }
                catch (Exception)
                {
                    // a damaged value falls back to its default, key by key
                    switch (key)
                    {
                        case "debug": s.Debug = d.Debug; break;
                        case "tests_open": s.TestsOpen = d.TestsOpen; break;
                        case "sets_open": s.SetsOpen = d.SetsOpen; break;
                    }
                }
            }
            if (!Themes.Contains(s.Theme)) s.Theme = d.Theme;
            if (!CommentFormats.Any(f => f[0] == s.CommentFormat)) s.CommentFormat = d.CommentFormat;
            s.SettingsVersion = SettingsVersion;
            return s;
        }

        private static bool Bool(string value)
        {
            string v = value.Trim().ToLowerInvariant();
            if (v == "1" || v == "true" || v == "yes") return true;
            if (v == "0" || v == "false" || v == "no") return false;
            throw new FormatException(value);
        }

        public static string DumpSettings(CaSettings s)
        {
            var lines = new List<string>
            {
                "comment_format=" + s.CommentFormat,
                "debug=" + (s.Debug ? "1" : "0"),
                "last_test=" + s.LastTest,
                "marker_family=" + s.MarkerFamily,
                "models_height=" + PyFloat(s.ModelsHeight),
                "sets_open=" + (s.SetsOpen ? "1" : "0"),
                "settings_version=" + SettingsVersion.ToString(CultureInfo.InvariantCulture),
                "tests_open=" + (s.TestsOpen ? "1" : "0"),
                "theme=" + s.Theme,
                "win_height=" + PyFloat(s.WinHeight),
                "win_width=" + PyFloat(s.WinWidth),
                "workset=" + s.Workset,
            };
            return string.Join("\n", lines) + "\n";
        }

        // ------------------------------------------------------------------ theme

        public static readonly Dictionary<string, string> PaletteDark = new Dictionary<string, string>
        {
            // Revit's own dark theme, sampled from its dark Project Browser
            { "WindowBg", "#3C4454" }, { "BarBg", "#222933" }, { "FieldBg", "#2D3441" }, { "ToolbarBg", "#1B1F24" }, { "HeadBg", "#323C48" },
            { "CardBg", "#353D4B" }, { "HoverBg", "#444E5E" }, { "SelBg", "#3A7392" }, { "Edge", "#515C6B" }, { "Text", "#EEF0F4" }, { "Muted", "#B4BAC2" },
            { "Blue", "#5AAEEB" }, { "Orange", "#E8912D" }, { "Green", "#3FA75A" }, { "GreenHover", "#4EC06D" }, { "Red", "#D9534F" }, { "OnAccent", "#FFFFFF" },
        };

        public static readonly Dictionary<string, string> PaletteLight = new Dictionary<string, string>
        {
            { "WindowBg", "#F4F5F7" }, { "BarBg", "#E1E5EA" }, { "FieldBg", "#FFFFFF" }, { "ToolbarBg", "#D7DCE2" }, { "HeadBg", "#E7EAEE" },
            { "CardBg", "#FFFFFF" }, { "HoverBg", "#DCE3EA" }, { "SelBg", "#BFD9EE" }, { "Edge", "#B3BAC4" }, { "Text", "#1E2228" }, { "Muted", "#555C66" },
            { "Blue", "#1B72BE" }, { "Orange", "#B96A12" }, { "Green", "#2E8546" }, { "GreenHover", "#379A53" }, { "Red", "#B83B37" }, { "OnAccent", "#FFFFFF" },
        };

        public static string NextTheme(string setting)
        {
            int i = Array.IndexOf(Themes, setting);
            return i < 0 ? "follow" : Themes[(i + 1) % Themes.Length];
        }

        /// <summary>canvas: Revit's canvas theme, true dark, false light, null unknown.</summary>
        public static string ResolveTheme(string setting, bool? canvasDark)
        {
            if (setting == "dark") return "dark";
            if (setting == "light") return "light";
            if (canvasDark == null) return "dark";
            return canvasDark.Value ? "dark" : "light";
        }

        public static Dictionary<string, string> PaletteFor(string name) { return name == "light" ? PaletteLight : PaletteDark; }

        public static string ThemeChipLabel(string setting, string resolved)
        {
            if (setting == "follow") return "Auto (" + (resolved == "dark" ? "Dark" : "Light") + ")";
            return setting == "dark" ? "Dark" : "Light";
        }

        // ------------------------------------------------------------------ the drawer slide and the collapsible sections

        public const int DrawerFrames = 14;
        public const int DrawerTickMs = 15;
        public const double ChevronOpen = 0.0, ChevronShut = -90.0;

        /// <summary>Ease out cubic, 0..1.</summary>
        public static double Ease(double t)
        {
            t = Math.Max(0.0, Math.Min(1.0, t));
            return 1.0 - Math.Pow(1.0 - t, 3);
        }

        public static double ChevronAngle(bool opening, double t)
        {
            t = Ease(t);
            return opening ? ChevronShut + (ChevronOpen - ChevronShut) * t : ChevronOpen + (ChevronShut - ChevronOpen) * t;
        }

        // ------------------------------------------------------------------ Isolate Clash Sphere

        public sealed class PlanView
        {
            public Autodesk.Revit.DB.ElementId Id;
            public string Name = "", Level = "", Kind = "";
            public long? LevelKey;
        }

        /// <summary>Every word of term must appear in the plan's name or its level name.</summary>
        public static bool PlanMatches(PlanView view, string term, long? levelKey, bool onLevelOnly)
        {
            if (onLevelOnly && levelKey != null && view.LevelKey != levelKey) return false;
            string hay = (view.Name + " " + view.Level).ToLowerInvariant();
            foreach (string word in (term ?? "").ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                if (!hay.Contains(word)) return false;
            return true;
        }

        /// <summary>Plans to offer, the group's level first, then by level and name.</summary>
        public static List<PlanView> PlanChoices(IEnumerable<PlanView> views, string term, long? levelKey, bool onLevelOnly)
        {
            return views.Where(v => PlanMatches(v, term, levelKey, onLevelOnly))
                        .OrderBy(v => levelKey != null && v.LevelKey == levelKey ? 0 : 1)
                        .ThenBy(v => v.Level.ToLowerInvariant(), StringComparer.Ordinal)
                        .ThenBy(v => v.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static bool IsolateHere(long? activeLevelKey, long? groupLevelKey)
        {
            return activeLevelKey != null && groupLevelKey != null && activeLevelKey == groupLevelKey;
        }

        /// <summary>The value seen most often (first seen wins a tie), or null.</summary>
        public static long? MostCommon(IEnumerable<long> keys)
        {
            var counts = new Dictionary<long, int>();
            var order = new List<long>();
            foreach (long k in keys)
            {
                if (!counts.ContainsKey(k))
                {
                    order.Add(k);
                    counts[k] = 0;
                }
                counts[k]++;
            }
            long? best = null;
            foreach (long k in order) if (best == null || counts[k] > counts[best.Value]) best = k;
            return best;
        }

        // ------------------------------------------------------------------ review status

        /// <summary>key, label, palette brush, the number the table sorts and colours by.</summary>
        public static readonly Tuple<string, string, string, int>[] ReviewStates =
        {
            Tuple.Create("not", "Not reviewed", "Red", 0), Tuple.Create("reviewed", "Reviewed", "Orange", 1), Tuple.Create("ok", "OK", "Green", 2),
        };

        public const string ReviewFile = "_review_status.dat";

        private static bool IsReviewKey(string state) { return ReviewStates.Any(r => r.Item1 == state); }

        public static string ReviewState(Dictionary<string, string> store, string uid)
        {
            return store.TryGetValue(uid ?? "", out string state) && IsReviewKey(state) ? state : "not";
        }

        public static int ReviewNumber(string state) { return ReviewStates.Where(r => r.Item1 == state).Select(r => r.Item4).DefaultIfEmpty(0).First(); }
        public static string ReviewLabel(string state) { return ReviewStates.Where(r => r.Item1 == state).Select(r => r.Item2).DefaultIfEmpty(ReviewStates[0].Item2).First(); }

        /// <summary>Zooming marks a family Reviewed; OK is only ever set (or taken away) by hand.</summary>
        public static string AfterZoom(string state) { return string.IsNullOrEmpty(state) || state == "not" ? "reviewed" : state; }

        /// <summary>Set every uid to state (Not reviewed is stored as no entry). Returns how many changed.</summary>
        public static int SetReviews(Dictionary<string, string> store, IEnumerable<string> uids, string state)
        {
            if (!IsReviewKey(state)) throw new ArgumentException(state);
            int changed = 0;
            foreach (string raw in uids)
            {
                string uid = raw ?? "";
                if (uid.Length == 0 || ReviewState(store, uid) == state) continue;
                if (state == "not") store.Remove(uid);
                else store[uid] = state;
                changed++;
            }
            return changed;
        }

        public static Dictionary<string, string> ParseReviews(string text)
        {
            var store = new Dictionary<string, string>();
            foreach (string raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                int eq = raw.IndexOf('=');
                if (eq < 0) continue;
                string uid = raw.Substring(0, eq).Trim(), state = raw.Substring(eq + 1).Trim();
                if (uid.Length > 0 && IsReviewKey(state) && state != "not") store[uid] = state;
            }
            return store;
        }

        public static string DumpReviews(Dictionary<string, string> store)
        {
            List<string> lines = store.Keys.OrderBy(k => k, StringComparer.Ordinal).Where(k => IsReviewKey(store[k]) && store[k] != "not").Select(k => k + "=" + store[k]).ToList();
            return string.Join("\n", lines) + (lines.Count > 0 ? "\n" : "");
        }

        public static string ReviewSummary(IEnumerable<string> states)
        {
            int ok = 0, reviewed = 0, not = 0;
            foreach (string s in states)
            {
                if (s == "ok") ok++;
                else if (s == "reviewed") reviewed++;
                else not++;
            }
            return ok + " OK - " + reviewed + " reviewed - " + not + " not reviewed";
        }

        // ------------------------------------------------------------------ View in 3D

        public const double SectionPadMm = 1000.0;
        public const string New3DName = "Clash Analysis 3D";

        /// <summary>The 3D view to offer first: {3D - user}, then {3D}, then any {3D...}, then the first.</summary>
        public static string Default3D(IList<string> names, string user)
        {
            if (names.Count == 0) return null;
            var low = new Dictionary<string, string>();
            foreach (string n in names) low[n.ToLowerInvariant()] = n;
            foreach (string w in new[] { "{3D - " + user + "}", "{3D}" })
                if (low.TryGetValue(w.ToLowerInvariant(), out string found)) return found;
            foreach (string n in names) if (n.StartsWith("{3D")) return n;
            return names[0];
        }

        /// <summary>One box round every box, grown by pad each way; null when there are none.</summary>
        public static double[] SectionBoxAround(IEnumerable<double[]> boxes, double pad)
        {
            List<double[]> list = boxes.Where(b => b != null).ToList();
            if (list.Count == 0) return null;
            return new[]
            {
                list.Min(b => b[0]) - pad, list.Min(b => b[1]) - pad, list.Min(b => b[2]) - pad,
                list.Max(b => b[3]) + pad, list.Max(b => b[4]) + pad, list.Max(b => b[5]) + pad,
            };
        }
    }
}
