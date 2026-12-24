using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RevoBIM.Tools.FabConvert
{
    /// <summary>One DW/144 limit: a number that can be changed, a tick, and where the number came from.</summary>
    public sealed class FcvRule
    {
        public string Key = "";
        public bool On { get; set; }
        public string Title { get; set; }
        public double Value;
        public string Unit { get; set; }
        public string Use { get; set; }
        public string ValueText
        {
            get { return Value.ToString("0.###", CultureInfo.InvariantCulture); }
            set
            {
                double v;
                if (double.TryParse((value ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0) Value = v;
            }
        }
    }

    /// <summary>
    /// The DW/144 limits the preflight uses. The numbers were taken from public copies and summaries of DW/144, not from a
    /// copy bought from BESA, so every one can be edited and the window says so. Sheet thickness, stiffening and support
    /// spacing are not here: thickness bands could not be confirmed (and belong to the fabrication specification, see FAB
    /// Spec Setter), and supports are Hanger Automation's.
    /// </summary>
    public sealed class FcvRules
    {
        public const string Source =
            "DW/144 numbers come from public copies and summaries, not a BESA original. Check them against your own copy; each can be changed or switched off here.";

        public readonly List<FcvRule> All = new List<FcvRule>
        {
            R("pa_a", "Class A (low): highest static pressure", 500, "Pa", "Works out each system's class"),
            R("ms_a", "Class A (low): highest velocity", 10, "m/s", "Works out each system's class"),
            R("pa_b", "Class B (medium): highest static pressure", 1000, "Pa", "Works out each system's class"),
            R("ms_b", "Class B (medium): highest velocity", 20, "m/s", "Works out each system's class"),
            R("pa_c", "Class C (high): highest static pressure", 2000, "Pa", "Works out each system's class"),
            R("ms_c", "Class C (high): highest velocity", 40, "m/s", "Works out each system's class"),
            R("max_side", "Longest side of a rectangular duct", 3000, "mm", "Flags larger ducts"),
            R("aspect", "Longest to shortest side (advice, not a limit)", 4, ": 1", "Flags flatter ducts"),
            R("taper", "Steepest side of a taper without splitters", 22.5, "deg", "Flags steeper transitions"),
            R("throat", "Smallest inside radius of a bend", 100, "mm", "Flags tighter rectangular bends"),
            R("short_w", "Widest duct for a short radius bend", 400, "mm", "Wider bends need half the width as inside radius"),
            R("vanes", "Square bends need turning vanes above this side", 200, "mm", "Flags square bends"),
        };

        private static FcvRule R(string key, string title, double value, string unit, string use)
        {
            return new FcvRule { Key = key, Title = title, Value = value, Unit = unit, Use = use, On = true };
        }

        public FcvRule this[string key] { get { return All.First(r => r.Key == key); } }
        private double V(string key) { return this[key].Value; }
        private bool On(string key) { return this[key].On; }

        public void Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                foreach (string line in File.ReadAllLines(path))
                {
                    string[] p = line.Split('\t');
                    FcvRule r = p.Length < 3 ? null : All.FirstOrDefault(x => x.Key == p[0]);
                    if (r == null) continue;
                    r.On = p[1] == "1";
                    r.ValueText = p[2];
                }
            }
            catch (Exception) { }
        }

        public void Save(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllLines(path, All.Select(r => r.Key + "\t" + (r.On ? "1" : "0") + "\t" + r.ValueText).ToArray(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }

        /// <summary>The lowest class whose pressure and velocity limits hold; empty when even C does not. 0 means not known.</summary>
        public string ClassFor(double pa, double ms)
        {
            foreach (string c in new[] { "a", "b", "c" })
            {
                bool paOk = !On("pa_" + c) || Math.Abs(pa) <= V("pa_" + c);
                bool msOk = !On("ms_" + c) || ms <= V("ms_" + c);
                if (paOk && msOk) return c.ToUpperInvariant();
            }
            return "";
        }

        /// <summary>The class a service's name says it is for: A, B, C, or empty when the name does not say.</summary>
        public static string ClassInName(string name)
        {
            var words = new HashSet<string>(FcvMatch.Words(name));
            bool pressure = words.Contains("pressure") || words.Contains("class") || words.Contains("dw144") || words.Contains("dw");
            if (words.Contains("lp") || (words.Contains("low") && pressure)) return "A";
            if (words.Contains("mp") || (words.Contains("medium") && pressure)) return "B";
            if (words.Contains("hp") || (words.Contains("high") && pressure)) return "C";
            if (words.Contains("class"))
                foreach (string c in new[] { "a", "b", "c" })
                    if (words.Contains(c)) return c.ToUpperInvariant();
            return "";
        }

        // ------------------------------------------------------------------ preflight

        /// <summary>
        /// Everything worth knowing before the conversion. sizeOk asks Revit whether a part takes a size in mm (null: cannot say).
        /// designGaps are the disconnects already in the design model.
        /// </summary>
        public List<FcvIssue> Preflight(FcvGraph g, Func<FcvButton, double, double, bool?> sizeOk, List<FcvDisconnect> designGaps)
        {
            var issues = new List<FcvIssue>();
            FcvSnapshot m = g.Model;
            if (!m.HasConfiguration || m.Services.Count == 0)
            {
                Add(issues, FcvLevel.Blocker, "Fabrication configuration", null, "This project has no fabrication services loaded.",
                    "Revit: Systems > Fabrication Settings, choose a configuration and load the services, then press Read again.", null);
                return issues;
            }
            if (m.Systems.Count == 0)
                Add(issues, FcvLevel.Info, "Nothing to convert", null, "No design ducts or pipes were found in " + m.Scope + ".", "Change where to look and press Read.", null);

            foreach (FcvSystem s in m.Systems)
            {
                if (g.SystemOff.Contains(s.Key))
                {
                    Add(issues, FcvLevel.Info, "Switched off", s, "Unticked on its node, so it will be left as it is.", "", null);
                    continue;
                }
                FcvService service = g.ServiceOf(s);
                if (service == null)
                    Add(issues, FcvLevel.Warning, "No service", s, "Not joined to a fabrication service, so it will be left as it is.",
                        "Drag from the system's top right dot to a service.", null);
                else if (s.Pipe ? !service.Pipe : !service.Duct)
                    Add(issues, FcvLevel.Blocker, "Wrong kind of service", s, "'" + service.Name + "' has no " + (s.Pipe ? "pipe" : "duct") + " parts.",
                        "Join the system to a " + (s.Pipe ? "pipework" : "ductwork") + " service.", null);

                Model(issues, s, m);
                if (service != null) Parts(issues, g, s, service, sizeOk);
                if (!s.Pipe) Dw144(issues, g, s, service);
            }

            if (designGaps != null && designGaps.Count > 0)
            {
                int near = designGaps.Count(d => d.B != 0);
                if (near > 0)
                    Add(issues, FcvLevel.Warning, "Disconnected ends", null, near + " place(s) in the design where ends nearly meet but are not joined. They will still be apart after converting.",
                        "Fix them first on the Disconnects tab.", designGaps.Where(d => d.B != 0).SelectMany(d => new[] { d.A, d.B }).Distinct().ToList());
                if (designGaps.Count > near)
                    Add(issues, FcvLevel.Info, "Open ends", null, (designGaps.Count - near) + " open end(s) with nothing near them.", "Fine if they are meant to be open.",
                        designGaps.Where(d => d.B == 0).Select(d => d.A).Distinct().ToList());
            }
            return issues.OrderBy(i => i.Level).ThenBy(i => i.System).ToList();
        }

        private static void Model(List<FcvIssue> issues, FcvSystem s, FcvSnapshot m)
        {
            foreach (var h in s.Elements.Where(e => e.Hold.Length > 0).GroupBy(e => e.Hold))
                Add(issues, FcvLevel.Warning, "Left out", s, h.Count() + " element(s) will not be converted: " + h.Key + ".", "Put that right and press Read again.", Ids(h));
            var flex = s.Elements.Where(e => e.Kind == FcvKind.Flex).ToList();
            if (flex.Count > 0)
                Add(issues, FcvLevel.Info, "Flexible", s, flex.Count + " flexible run(s) stay as they are.", "", Ids(flex));
            var stub = s.Elements.Where(e => e.Kind == FcvKind.Straight && e.LengthMm > 0 && e.LengthMm < 50).ToList();
            if (stub.Count > 0)
                Add(issues, FcvLevel.Warning, "Very short straights", s, stub.Count + " straight(s) under 50 mm, which often do not convert.", "Lengthen them, or join the fittings directly.", Ids(stub));
            var outside = s.Elements.Where(e => e.OutsideScope).ToList();
            if (outside.Count > 0)
                Add(issues, FcvLevel.Info, "Edge of the view", s, outside.Count + " element(s) join on to elements outside this view, which stay as design.", "Use Whole project to convert the full run.", Ids(outside));
            var ins = s.Elements.Where(e => e.Insulated).ToList();
            if (ins.Count > 0)
                Add(issues, FcvLevel.Warning, "Insulation or lining", s, ins.Count + " element(s) carry Revit insulation or lining, which may not come across.", "Set it on the parts afterwards with FAB Spec Setter.", Ids(ins));
            var text = s.Elements.Where(e => e.HasText).ToList();
            if (text.Count > 0)
                Add(issues, FcvLevel.Warning, "Mark or Comments", s, text.Count + " element(s) have a Mark or Comments. FAB Convert does not copy these to the new parts.", "Export them first with Data Link if you need them.", Ids(text));
        }

        private static void Parts(List<FcvIssue> issues, FcvGraph g, FcvSystem s, FcvService service, Func<FcvButton, double, double, bool?> sizeOk)
        {
            foreach (FcvRow r in s.Rows)
            {
                List<FcvButton> wired = g.ButtonsOf(s, r);
                List<FcvElement> of = s.Elements.Where(e => e.FamilyKey == r.FamilyKey).ToList();
                if (r.Inline && wired.Count == 0)
                    Add(issues, FcvLevel.Warning, "In-line item not matched", s, "'" + r.Label + "' stays as a Revit family; Revit keeps it joined to the parts either side.",
                        "Drag from its dot to a part to convert it as well.", Ids(of));
                foreach (FcvButton b in wired)
                {
                    if (!r.Inline && b.ServiceId != service.Id)
                        Add(issues, FcvLevel.Warning, "Part from another service", s, "'" + b.Name + "' is in '" + b.ServiceName + "', but the system goes to '" + service.Name + "', so this match does nothing.",
                            "Use a part from '" + service.Name + "'.", Ids(of));
                    if (b.Kind != r.Kind && b.Kind != FcvKind.Other && r.Kind != FcvKind.Other && !r.Inline)
                        Add(issues, FcvLevel.Warning, "Different kind of part", s, "'" + r.Label + "' is a " + FcvText.Kind(r.Kind).ToLowerInvariant() + " but '" + b.Name + "' looks like a " + FcvText.Kind(b.Kind).ToLowerInvariant() + ".",
                            "Check this match.", Ids(of));
                    if (!FcvText.SameShape(b.Shape, r.Shape))
                        Add(issues, FcvLevel.Warning, "Different shape", s, "'" + r.Label + "' is " + FcvText.Shape(r.Shape) + " but '" + b.Name + "' is " + FcvText.Shape(b.Shape) + ".",
                            "Match it to a part of the same shape.", Ids(of));
                }
                if (wired.Count > 0 && !(r.Inline ? false : wired.All(b => b.ServiceId != service.Id)))
                    Sizes(issues, s, of, wired, "the part it is matched to", sizeOk);
                else if (r.Kind == FcvKind.Straight)
                    Sizes(issues, s, of, service.Buttons.Where(b => b.Kind == FcvKind.Straight && !b.Excluded && FcvText.SameShape(b.Shape, r.Shape)).ToList(),
                          "any straight in '" + service.Name + "'", sizeOk);
            }

            // Two families of one kind share one set of allowed parts: Revit has a single list per service.
            foreach (var k in s.Rows.Where(r => !r.Inline).GroupBy(r => new { r.Kind, r.Shape }).Where(k => k.Count() > 1))
            {
                var sets = k.Select(r => string.Join(",", g.ButtonsOf(s, r).Select(b => b.Key).OrderBy(x => x))).Distinct().ToList();
                if (sets.Count > 1)
                    Add(issues, FcvLevel.Info, "Shared matches", s, "Several " + FcvText.Shape(k.Key.Shape) + " " + FcvText.Kind(k.Key.Kind).ToLowerInvariant() + " families are matched differently. Revit picks from all the parts allowed for that kind, whichever family it was.",
                        "Use one match for all of them if it matters.", null);
            }
        }

        private static void Sizes(List<FcvIssue> issues, FcvSystem s, List<FcvElement> of, List<FcvButton> buttons, string what, Func<FcvButton, double, double, bool?> sizeOk)
        {
            if (sizeOk == null || of.Count == 0) return;
            if (buttons.Count == 0)
            {
                Add(issues, FcvLevel.Warning, "Size not offered", s, "'" + of[0].FamilyKey.Replace("|", ": ") + "': there is no " + FcvText.Shape(of[0].Shape) + " straight in this service.",
                    "Choose another service.", Ids(of));
                return;
            }
            var bad = new List<IGrouping<string, FcvElement>>();
            foreach (var size in of.Where(e => e.W > 0).GroupBy(e => e.Size))
            {
                FcvElement e = size.First();
                List<bool?> answers = buttons.Select(b => sizeOk(b, e.W, e.H)).ToList();
                if (answers.All(a => a == false)) bad.Add(size);
            }
            if (bad.Count == 0) return;
            Add(issues, FcvLevel.Warning, "Size not offered", s, "No match for " + string.Join(", ", bad.Take(8).Select(b => b.Key)) + (bad.Count > 8 ? "..." : "") + " in " + what + ".",
                "Change the size, or allow another part.", Ids(bad.SelectMany(b => b)));
        }

        /// <summary>The class a system is judged by: the one chosen on its node, else worked out.</summary>
        public string ClassOf(FcvGraph g, FcvSystem s)
        {
            string chosen;
            if (g.SystemClass.TryGetValue(s.Key, out chosen) && chosen.Length == 1) return chosen;
            return ClassFor(s.PressurePa, s.MaxVelocity);
        }

        private void Dw144(List<FcvIssue> issues, FcvGraph g, FcvSystem s, FcvService service)
        {
            const string C = "DW/144 ";
            string chosen;
            bool byHand = g.SystemClass.TryGetValue(s.Key, out chosen) && chosen.Length == 1;
            string cls = ClassOf(g, s);
            string known = (s.PressurePa != 0 ? FcvText.F(Math.Abs(s.PressurePa), "0") + " Pa" : "no pressure data") + ", " +
                           (s.MaxVelocity > 0 ? FcvText.F(s.MaxVelocity) + " m/s" : "no velocity data");
            if (cls == "")
                Add(issues, FcvLevel.Warning, C + "class", s, "Above every class limit (" + known + ").", "Check the flow and the duct sizes.", null);
            else if (!byHand && s.PressurePa == 0 && s.MaxVelocity == 0)
                Add(issues, FcvLevel.Info, C + "class", s, "Revit has no pressure or velocity for this system, so class A is only an assumption.", "Choose the class on the system's node.", null);
            else if (byHand)
            {
                string k = cls.ToLowerInvariant();
                if (On("pa_" + k) && Math.Abs(s.PressurePa) > V("pa_" + k) || On("ms_" + k) && s.MaxVelocity > V("ms_" + k))
                    Add(issues, FcvLevel.Warning, C + "class", s, "Set to class " + cls + " but the model shows " + known + ".", "Raise the class or check the design.",
                        Ids(s.Elements.Where(e => e.VelocityMs > V("ms_" + k))));
            }
            if (service != null && cls != "")
            {
                string named = ClassInName(service.Name);
                if (named != "" && string.CompareOrdinal(named, cls) < 0)
                    Add(issues, FcvLevel.Warning, C + "class", s, "Class " + cls + " system going to '" + service.Name + "', which reads as class " + named + ".", "Pick a service for class " + cls + " or above.", null);
            }

            List<FcvElement> rect = s.Elements.Where(e => e.Shape == FcvShape.Rect && e.W > 0 && e.H > 0).ToList();
            if (On("max_side"))
                Flag(issues, C + "size", s, rect.Where(e => Math.Max(e.W, e.H) > V("max_side")), "longer than " + this["max_side"].ValueText + " mm on one side", "Split the duct, or treat it as a special.", e => e.Size);
            if (On("aspect"))
                Flag(issues, C + "aspect ratio", s, rect.Where(e => e.Kind == FcvKind.Straight && Math.Max(e.W, e.H) > V("aspect") * Math.Min(e.W, e.H) + 0.5), "flatter than " + this["aspect"].ValueText + ":1 (advice: more noise and resistance)", "Use a squarer size where there is room.", e => e.Size, FcvLevel.Info);
            if (On("taper"))
                Flag(issues, C + "taper", s, s.Elements.Where(e => e.Kind == FcvKind.Transition && e.TaperDeg > V("taper") + 0.1), "steeper than " + this["taper"].ValueText + " deg on a side", "Lengthen it, or allow for splitters.", e => FcvText.F(e.TaperDeg) + " deg");
            List<FcvElement> bends = rect.Where(e => e.Kind == FcvKind.Bend && !double.IsNaN(e.ThroatMm)).ToList();
            // Under 20 mm the inside corner is taken as square: a different bend, with its own rule.
            List<FcvElement> square = bends.Where(e => e.ThroatMm < 20).ToList();
            if (On("vanes"))
                Flag(issues, C + "square bend", s, square.Where(e => Math.Max(e.W, e.H) > V("vanes")), "square inside with a side over " + this["vanes"].ValueText + " mm: turning vanes needed", "Match these to a square bend with vanes, or use a radius bend.", e => e.Size);
            if (On("throat"))
                Flag(issues, C + "bend radius", s, bends.Except(square).Where(e => e.ThroatMm < V("throat") - 1), "inside radius under " + this["throat"].ValueText + " mm", "Use a larger radius.", e => e.Size + " R" + FcvText.F(e.ThroatMm, "0"));
            if (On("short_w"))
                Flag(issues, C + "bend radius", s, bends.Except(square).Where(e => e.BendWidthMm > V("short_w") && e.ThroatMm >= V("throat") - 1 && e.ThroatMm < e.BendWidthMm / 2 - 1), "wider than " + this["short_w"].ValueText + " mm with an inside radius under half the width", "Use a medium radius bend.", e => e.Size + " R" + FcvText.F(e.ThroatMm, "0"));
        }

        private static void Flag(List<FcvIssue> issues, string check, FcvSystem s, IEnumerable<FcvElement> found, string what, string fix, Func<FcvElement, string> tell, FcvLevel level = FcvLevel.Warning)
        {
            List<FcvElement> l = found.ToList();
            if (l.Count == 0) return;
            List<string> seen = l.Select(tell).Distinct().ToList();
            Add(issues, level, check, s, l.Count + " element(s) " + what + ": " + string.Join(", ", seen.Take(6)) + (seen.Count > 6 ? "..." : "") + ".", fix, Ids(l));
        }

        private static List<long> Ids(IEnumerable<FcvElement> l) { return l.Select(e => e.Id).ToList(); }

        private static void Add(List<FcvIssue> l, FcvLevel level, string check, FcvSystem s, string detail, string fix, List<long> ids)
        {
            l.Add(new FcvIssue
            {
                Level = level, Check = check, System = s == null ? "" : s.Name, SystemKey = s == null ? "" : s.Key, Detail = detail, Fix = fix, Ids = ids ?? new List<long>(),
            });
        }
    }
}
