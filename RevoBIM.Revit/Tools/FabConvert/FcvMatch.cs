using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RevoBIM.Tools.FabConvert
{
    /// <summary>Works out what a part is from its name, suggests matches, and keeps them in a file. No Revit API.</summary>
    public static class FcvMatch
    {
        // ------------------------------------------------------------------ names

        public static List<string> Words(string text)
        {
            var words = new List<string>();
            var sb = new StringBuilder();
            foreach (char c in (text ?? "").Replace("DW/144", "DW144") + " ")
            {
                if (char.IsLetterOrDigit(c)) { sb.Append(char.ToLowerInvariant(c)); continue; }
                if (sb.Length > 0) words.Add(sb.ToString());
                sb.Length = 0;
            }
            return words;
        }

        /// <summary>The kind of part a service button is, from its name. Order matters: a "bend with damper" is a damper.</summary>
        public static FcvKind KindOf(string name)
        {
            string n = " " + string.Join(" ", Words(name)) + " ";
            Func<string[], bool> has = keys => keys.Any(k => n.Contains(k));
            if (has(new[] { "damper", " vcd ", " fd ", " fsd ", " mfd ", " nrd " })) return FcvKind.Damper;
            if (has(new[] { "valve", "strainer" })) return FcvKind.Valve;
            if (has(new[] { "access door", "attenuator", "silencer", "test point", "test hole", "smoke detector", "sensor", " coil ", " filter ", " louvre " })) return FcvKind.Accessory;
            if (has(new[] { "flex" })) return FcvKind.Flex;
            if (has(new[] { "end cap", " cap ", "blank", "stop end", "stopend", "capped" })) return FcvKind.Cap;
            if (has(new[] { "cross", "double branch" })) return FcvKind.Cross;
            if (has(new[] { " tap ", "take off", "takeoff", " shoe ", "spigot", "saddle", "collar", "branch connection", "boot" })) return FcvKind.Tap;
            if (has(new[] { " tee ", " t piece ", "twin bend", "breech", "breeches", " wye ", " y piece ", "branch", "lateral" })) return FcvKind.Tee;
            if (has(new[] { "offset", "swan neck", " set " })) return FcvKind.Offset;
            if (has(new[] { "taper", "transition", "reducer", "transformation", "square to round", "sq to rd", "rect to round", "concentric", "eccentric", "change piece" })) return FcvKind.Transition;
            if (has(new[] { "bend", "elbow", "segmented" })) return FcvKind.Bend;
            if (has(new[] { "coupling", "coupler", "union", "connector", "nipple", "flange", " joint " })) return FcvKind.Union;
            if (has(new[] { "straight", " duct ", " pipe ", "spiral" })) return FcvKind.Straight;
            return FcvKind.Other;
        }

        public static FcvShape ShapeIn(string name)
        {
            HashSet<string> w = Meaning(name);
            int n = (w.Contains("rectangular") ? 1 : 0) + (w.Contains("round") ? 1 : 0) + (w.Contains("oval") ? 1 : 0);
            if (n != 1) return FcvShape.Any;     // none named, or a change between two
            return w.Contains("rectangular") ? FcvShape.Rect : w.Contains("round") ? FcvShape.Round : FcvShape.Oval;
        }

        private static readonly string[][] Same =
        {
            new[] { "supply", "sa", "sup" }, new[] { "extract", "exhaust", "ea", "ext", "exh" }, new[] { "return", "ra", "ret" },
            new[] { "fresh", "outside", "outdoor", "intake", "fa", "oa" }, new[] { "rectangular", "rect" }, new[] { "round", "circular", "spiral", "circ" },
            new[] { "oval" }, new[] { "kitchen" }, new[] { "smoke" }, new[] { "toilet", "wc" }, new[] { "radius", "radiused" }, new[] { "square", "mitred" },
            new[] { "chilled", "chw", "chws", "chwr" }, new[] { "heating", "lthw", "hws", "lphw" }, new[] { "condensate" }, new[] { "domestic", "dcw", "mcws" },
            new[] { "gas" }, new[] { "fire" }, new[] { "volume", "vcd" },
        };

        private static readonly HashSet<string> Noise = new HashSet<string> { "air", "duct", "ductwork", "pipe", "pipework", "system", "the", "and", "standard", "with", "dw144", "m", "type", "default", "mm" };

        private static HashSet<string> Meaning(string text)
        {
            var set = new HashSet<string>();
            foreach (string w in Words(text))
            {
                if (Noise.Contains(w)) continue;
                string[] group = Same.FirstOrDefault(s => s.Contains(w));
                set.Add(group == null ? w : group[0]);
            }
            return set;
        }

        private static int Common(string a, string b) { return Meaning(a).Intersect(Meaning(b)).Count(); }

        // ------------------------------------------------------------------ suggestions

        /// <summary>
        /// Fills the gaps in the matches and leaves what is already there alone. A system gets the service of its kind whose
        /// name fits best; a tie between different names is left for the user. A fitting is only matched when one part stands
        /// out, because a match also stops Revit using the other parts of that kind. Returns how many matches were made.
        /// </summary>
        public static int Suggest(FcvGraph g, FcvRules rules)
        {
            int made = 0;
            foreach (FcvSystem s in g.Model.Systems)
            {
                if (g.ServiceOf(s) == null)
                {
                    List<FcvService> fit = g.Model.Services.Where(x => s.Pipe ? x.Pipe : x.Duct).ToList();
                    string cls = s.Pipe ? "" : rules.ClassOf(g, s);
                    FcvShape main = s.Elements.Where(e => e.Kind == FcvKind.Straight).GroupBy(e => e.Shape).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault();
                    var ranked = fit.Select(x => new { Service = x, Score = ServiceScore(s, x, cls, main) }).OrderByDescending(x => x.Score).ToList();
                    bool clear = ranked.Count == 1 || ranked.Count > 1 && ranked[0].Score > ranked[1].Score && ranked[0].Score > 0;
                    if (clear)
                    {
                        g.SystemService[s.Key] = ranked[0].Service.Id;
                        g.ShownServices.Add(ranked[0].Service.Id);
                        made++;
                    }
                }
                FcvService service = g.ServiceOf(s);
                if (service == null) continue;
                foreach (FcvRow r in s.Rows)
                {
                    if (r.Kind == FcvKind.Straight || r.Kind == FcvKind.Flex || r.Kind == FcvKind.Other) continue;
                    if (g.ButtonsOf(s, r).Count > 0) continue;
                    List<FcvButton> same = service.Buttons.Where(b => b.Kind == r.Kind && FcvText.SameShape(b.Shape, r.Shape) && (r.Inline || !b.Excluded)).ToList();
                    if (same.Count == 0) continue;
                    var ranked = same.Select(b => new { Button = b, Score = PartScore(s, r, b) }).OrderByDescending(x => x.Score).ToList();
                    // The only part of its kind needs no wire for a fitting (Revit has no choice), but an in-line item does.
                    if (ranked.Count == 1 ? r.Inline : ranked[0].Score > ranked[1].Score && ranked[0].Score > 0)
                    {
                        g.Wire(s, r, ranked[0].Button);
                        made++;
                    }
                }
            }
            return made;
        }

        private static int ServiceScore(FcvSystem s, FcvService x, string cls, FcvShape main)
        {
            int score = 4 * Common(s.Name, x.Name);
            string named = FcvRules.ClassInName(x.Name);
            if (cls != "" && named != "") score += named == cls ? 2 : -2;
            var words = Meaning(x.Name);
            if (main == FcvShape.Rect && words.Contains("rectangular") || main == FcvShape.Round && words.Contains("round") || main == FcvShape.Oval && words.Contains("oval")) score += 2;
            return score;
        }

        private static int PartScore(FcvSystem s, FcvRow r, FcvButton b)
        {
            int score = 2 * Common(r.Label, b.Name);
            if (r.Kind == FcvKind.Bend)
            {
                List<double> throats = s.Elements.Where(e => e.FamilyKey == r.FamilyKey && !double.IsNaN(e.ThroatMm)).Select(e => e.ThroatMm).ToList();
                if (throats.Count > 0 && r.Shape == FcvShape.Rect)
                {
                    bool square = throats.Average() < 20;
                    HashSet<string> w = Meaning(b.Name);
                    if (w.Contains("square")) score += square ? 2 : -2;
                    if (w.Contains("radius")) score += square ? -2 : 2;
                }
            }
            return score;
        }

        // ------------------------------------------------------------------ files

        private static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }
        private static string N(double v) { return v.ToString("0.#", CultureInfo.InvariantCulture); }

        /// <summary>
        /// Written by name, not by id, so one file can serve every project on the same fabrication configuration. keepOthers
        /// leaves in the file what it says about systems not read this time (another view, or already converted).
        /// </summary>
        public static void Save(FcvGraph g, string path, bool keepOthers)
        {
            var lines = new List<string> { "# RevoBIM FAB Convert matches" };
            foreach (FcvSystem s in g.Model.Systems)
            {
                FcvService service = g.ServiceOf(s);
                string cls;
                g.SystemClass.TryGetValue(s.Key, out cls);
                lines.Add(string.Join("\t", "system", Clean(s.Key), Clean(service == null ? "" : service.Name), cls ?? "", g.SystemOff.Contains(s.Key) ? "off" : "on"));
                foreach (FcvRow r in s.Rows)
                    foreach (FcvButton b in g.ButtonsOf(s, r))
                        lines.Add(string.Join("\t", "part", Clean(s.Key), Clean(r.FamilyKey), Clean(b.ServiceName), Clean(b.PaletteName), Clean(b.Name)));
            }
            foreach (var p in g.Positions) lines.Add(string.Join("\t", "place", Clean(PlaceName(g, p.Key)), N(p.Value[0]), N(p.Value[1])));
            if (keepOthers && File.Exists(path))
            {
                var here = new HashSet<string>(g.Model.Systems.Select(s => Clean(s.Key)));
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string[] p = line.Split('\t');
                    if (p.Length > 2 && (p[0] == "system" || p[0] == "part") && !here.Contains(p[1])) lines.Add(line);
                    else if (p.Length > 3 && p[0] == "place" && PlaceKey(g, p[1]) == null) lines.Add(line);
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllLines(path, lines.ToArray(), new UTF8Encoding(false));
        }

        /// <summary>Puts a file's matches on the model now read. Whatever it names that is not here is counted and skipped.</summary>
        public static int Load(FcvGraph g, string path, out int missing)
        {
            missing = 0;
            int made = 0;
            if (!File.Exists(path)) return 0;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                string[] p = line.Split('\t');
                if (p[0] == "system" && p.Length >= 5)
                {
                    FcvSystem s = g.Model.Systems.FirstOrDefault(x => Clean(x.Key) == p[1]);
                    if (s == null) continue;
                    if (p[3].Length == 1) g.SystemClass[s.Key] = p[3];
                    if (p[4] == "off") g.SystemOff.Add(s.Key);
                    if (p[2].Length == 0) continue;
                    FcvService service = g.Model.Services.FirstOrDefault(x => Clean(x.Name) == p[2]);
                    if (service == null) { missing++; continue; }
                    g.SystemService[s.Key] = service.Id;
                    g.ShownServices.Add(service.Id);
                    made++;
                }
                else if (p[0] == "part" && p.Length >= 6)
                {
                    FcvSystem s = g.Model.Systems.FirstOrDefault(x => Clean(x.Key) == p[1]);
                    FcvRow r = s == null ? null : s.Rows.FirstOrDefault(x => Clean(x.FamilyKey) == p[2]);
                    if (r == null) continue;
                    FcvButton b = g.Model.Services.Where(x => Clean(x.Name) == p[3]).SelectMany(x => x.Buttons)
                                   .FirstOrDefault(x => Clean(x.PaletteName) == p[4] && Clean(x.Name) == p[5]);
                    if (b == null) { missing++; continue; }
                    g.Wire(s, r, b);
                    made++;
                }
                else if (p[0] == "place" && p.Length >= 4)
                {
                    string key = PlaceKey(g, p[1]);
                    double x, y;
                    if (key != null && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                        double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) g.Positions[key] = new[] { x, y };
                }
            }
            return made;
        }

        // Node keys: "s:" system key, "v:" service id, "b:" button key. In a file the ids are replaced by names.
        private static string PlaceName(FcvGraph g, string key)
        {
            if (key.StartsWith("v:"))
            {
                FcvService s = g.Model.Services.FirstOrDefault(x => "v:" + x.Id == key);
                return s == null ? key : "v:" + s.Name;
            }
            if (key.StartsWith("b:"))
            {
                FcvButton b = g.Button(key.Substring(2));
                return b == null ? key : "b:" + b.ServiceName + "|" + b.PaletteName + "|" + b.Name;
            }
            return key;
        }

        private static string PlaceKey(FcvGraph g, string name)
        {
            if (name.StartsWith("v:"))
            {
                FcvService s = g.Model.Services.FirstOrDefault(x => "v:" + Clean(x.Name) == name);
                return s == null ? null : "v:" + s.Id;
            }
            if (name.StartsWith("b:"))
            {
                FcvButton b = g.Model.Services.SelectMany(x => x.Buttons).FirstOrDefault(x => "b:" + Clean(x.ServiceName + "|" + x.PaletteName + "|" + x.Name) == name);
                return b == null ? null : "b:" + b.Key;
            }
            FcvSystem sys = g.Model.Systems.FirstOrDefault(x => "s:" + Clean(x.Key) == name);
            return sys == null ? null : "s:" + sys.Key;
        }
    }
}
