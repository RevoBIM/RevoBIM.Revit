using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabSpec
{
    /// <summary>One rule: parts whose largest side (or diameter) is in [From, To) and of the shape get these values. Empty = keep.</summary>
    public sealed class FspcRule
    {
        public double From, To = 100000;
        public string Shape = "Any";
        public string Spec = "", Material = "", Insulation = "", Seam = "", Stiffener = "";

        public string Save()
        {
            return string.Join("|", new[] { From.ToString(CultureInfo.InvariantCulture), To.ToString(CultureInfo.InvariantCulture), Shape, Spec, Material, Insulation, Seam, Stiffener });
        }

        public static FspcRule Load(string text)
        {
            string[] p = (text ?? "").Split('|');
            var r = new FspcRule();
            double d;
            if (p.Length > 0 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out d)) r.From = d;
            if (p.Length > 1 && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out d)) r.To = d;
            if (p.Length > 2) r.Shape = p[2];
            if (p.Length > 3) r.Spec = p[3];
            if (p.Length > 4) r.Material = p[4];
            if (p.Length > 5) r.Insulation = p[5];
            if (p.Length > 6) r.Seam = p[6];
            if (p.Length > 7) r.Stiffener = p[7];
            return r;
        }
    }

    /// <summary>The names the fabrication configuration offers, each with its id.</summary>
    public sealed class FspcCatalog
    {
        public Dictionary<string, int> Specs = new Dictionary<string, int>(), Materials = new Dictionary<string, int>(),
                                       Insulations = new Dictionary<string, int>(), Seams = new Dictionary<string, int>(),
                                       Stiffeners = new Dictionary<string, int>();
        public bool HasSeams;

        public static FspcCatalog Read(Document doc)
        {
            var c = new FspcCatalog();
            FabricationConfiguration cfg = Fab.Config(doc);
            if (cfg == null) return c;
            try { foreach (int id in cfg.GetAllSpecifications(null)) Add(c.Specs, Join(cfg.GetSpecificationGroup(id), cfg.GetSpecificationName(id)), id); } catch (Exception) { }
            try { foreach (int id in cfg.GetAllMaterials(null)) Add(c.Materials, Join(cfg.GetMaterialGroup(id), cfg.GetMaterialName(id)), id); } catch (Exception) { }
            c.Insulations["Off"] = 0;
            try { foreach (int id in cfg.GetAllInsulationSpecifications(null)) Add(c.Insulations, Join(cfg.GetInsulationSpecificationGroup(id), cfg.GetInsulationSpecificationName(id)), id); } catch (Exception) { }
#if REVIT2027
            c.HasSeams = true;
            try { foreach (int id in cfg.GetAllSeamIds()) Add(c.Seams, cfg.GetSeamName(id), id); } catch (Exception) { }
            try { foreach (int id in cfg.GetAllStiffenerIds()) Add(c.Stiffeners, cfg.GetStiffenerName(id), id); } catch (Exception) { }
#endif
            return c;
        }

        private static string Join(string group, string name)
        {
            return string.IsNullOrEmpty(group) ? name : group + ": " + name;
        }

        private static void Add(Dictionary<string, int> d, string name, int id)
        {
            if (string.IsNullOrEmpty(name)) return;
            string n = name;
            for (int i = 2; d.ContainsKey(n); i++) n = name + " (" + i + ")";
            d[n] = id;
        }

        public static string NameOf(Dictionary<string, int> d, int id)
        {
            foreach (KeyValuePair<string, int> kv in d) if (kv.Value == id) return kv.Key;
            return "#" + id;
        }
    }

    public sealed class FspcFinding
    {
        public FabricationPart Part;
        public List<string> Changes = new List<string>();
    }

    /// <summary>
    /// FAB Spec Setter (new, not in pyRevit): size rules (largest side or diameter, from-to mm, shape) give each
    /// fabrication part its specification, material and insulation specification, and on Revit 2027 its seams and
    /// stiffeners (the API for those arrived in 2027). Check lists what does not follow the rules; Apply sets it.
    /// </summary>
    public static class FspcCore
    {
        public const string Version = "1.0.1";
        public const string Tool = "FAB Spec Setter";
        public const string SettingsFile = "fab_spec.txt";
        public const string DebugFile = "fab_spec_debug.txt";
        public const string ErrorFile = "fab_spec_last_error.txt";

        public static readonly string[] Shapes = { "Any", "Rectangular", "Round", "Oval" };

        private static string ShapeOf(FabricationPart p)
        {
            Connector c = Fab.Ends(p).FirstOrDefault();
            if (c == null) return "";
            return c.Shape == ConnectorProfileType.Round ? "Round" : c.Shape == ConnectorProfileType.Oval ? "Oval" : "Rectangular";
        }

        public static FspcRule RuleFor(FabricationPart p, List<FspcRule> rules)
        {
            double size = Fab.LargestSideMm(p);
            string shape = ShapeOf(p);
            return rules.FirstOrDefault(r => size >= r.From && size < r.To && (r.Shape == "Any" || r.Shape == shape));
        }

        /// <summary>What would change on each part; with apply, changes it. One transaction.</summary>
        public static List<FspcFinding> Run(Document doc, List<FabricationPart> parts, List<FspcRule> rules, FspcCatalog cat, bool apply, List<string> notes, FabLog log)
        {
            var findings = new List<FspcFinding>();
            Transaction t = null;
            if (apply)
            {
                t = new Transaction(doc, "RevoBIM FAB Spec Setter");
                Fab.Quiet(t);
                t.Start();
            }
            try
            {
                foreach (FabricationPart p in parts.Where(p => !Fab.IsHanger(p)))
                {
                    FspcRule r = RuleFor(p, rules);
                    if (r == null) continue;
                    var f = new FspcFinding { Part = p };
                    Want(f, p, "specification", r.Spec, cat.Specs, () => p.Specification, v => p.Specification = v, apply, notes);
                    Want(f, p, "material", r.Material, cat.Materials, () => p.Material, v => p.Material = v, apply, notes);
                    Want(f, p, "insulation", r.Insulation, cat.Insulations, () => p.InsulationSpecification, v => p.InsulationSpecification = v, apply, notes);
#if REVIT2027
                    int seams = 0, stiffeners = 0;
                    try { seams = p.GetSeamCount(); } catch (Exception) { }
                    try { stiffeners = p.GetStiffenerCount(); } catch (Exception) { }
                    for (int i = 0; i < seams; i++)
                    {
                        int idx = i;
                        bool locked;
                        Want(f, p, "seam " + (i + 1), r.Seam, cat.Seams, () => p.GetSeamInfo(idx, out locked), v => p.SetSeamInfo(idx, v, false), apply, notes);
                    }
                    for (int i = 0; i < stiffeners; i++)
                    {
                        int idx = i;
                        bool locked;
                        Want(f, p, "stiffener " + (i + 1), r.Stiffener, cat.Stiffeners, () => p.GetStiffenerInfo(idx, out locked), v => p.SetStiffenerInfo(idx, v, false), apply, notes);
                    }
#endif
                    if (f.Changes.Count > 0)
                    {
                        findings.Add(f);
                        log.Write((apply ? "set: " : "differs: ") + p.Id + " " + Fab.F(Fab.LargestSideMm(p)) + " mm: " + string.Join("; ", f.Changes));
                    }
                }
                if (t != null) t.CommitOrThrow();
            }
            finally
            {
                if (t != null) { if (t.HasStarted() && !t.HasEnded()) t.RollBack(); t.Dispose(); }
            }
            return findings;
        }

        private static void Want(FspcFinding f, FabricationPart p, string what, string wanted, Dictionary<string, int> names,
                                 Func<int> get, Action<int> set, bool apply, List<string> notes)
        {
            int id;
            if (string.IsNullOrEmpty(wanted) || !names.TryGetValue(wanted, out id)) return;
            int now;
            try { now = get(); } catch (Exception) { return; }
            if (now == id) return;
            if (apply)
            {
                try { set(id); }
                catch (Exception err)
                {
                    notes.Add(p.Id + " " + what + ": " + err.Message.Trim());
                    return;   // refused: not a change
                }
            }
            f.Changes.Add(what + " " + FspcCatalog.NameOf(names, now) + " -> " + wanted);
        }
    }
}
