using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabSpool
{
    public sealed class FspoOptions
    {
        public bool PerFloor = true;
        public int MaxParts;
        public string Pattern = "{level}-{service}-{n}";
        public int Start = 1, Digits = 2;
        public string Parameter = "";
        public bool Colour = true;
    }

    public sealed class FspoGroup
    {
        public string Name = "";
        public List<FabricationPart> Parts = new List<FabricationPart>();
    }

    /// <summary>
    /// FAB Spool / Section (new, not in pyRevit; Revit has no spool button): group fabrication parts into spools by
    /// connected run, optionally starting a new spool at each floor and capping the parts in one, name each from a
    /// pattern ({level}, {service}, {n}), write the name to the parts' Spool and optionally to a text parameter, and
    /// colour each spool in the active view.
    /// </summary>
    public static class FspoCore
    {
        public const string Version = "1.0.1";
        public const string Tool = "FAB Spool / Section";
        public const string SettingsFile = "fab_spool.txt";
        public const string DebugFile = "fab_spool_debug.txt";
        public const string ErrorFile = "fab_spool_last_error.txt";

        private static readonly Color[] Colours =
        {
            new Color(230, 25, 75), new Color(60, 180, 75), new Color(0, 130, 200), new Color(245, 130, 48), new Color(145, 30, 180),
            new Color(70, 200, 200), new Color(240, 50, 230), new Color(170, 170, 40), new Color(0, 128, 128), new Color(170, 110, 40),
            new Color(128, 0, 0), new Color(0, 0, 128),
        };

        public static List<FspoGroup> Group(Document doc, List<FabricationPart> parts, FspoOptions o)
        {
            var inScope = new Dictionary<ElementId, FabricationPart>();
            foreach (FabricationPart p in parts.Where(p => !Fab.IsHanger(p))) inScope[p.Id] = p;
            var seen = new HashSet<ElementId>();
            var groups = new List<FspoGroup>();
            foreach (FabricationPart seed in inScope.Values.OrderBy(p => Fab.ConnectedEnds(p)))
            {
                if (seen.Contains(seed.Id)) continue;
                // Breadth first from an end of the run, so a capped spool is a stretch of run, not a scatter.
                var run = new List<FabricationPart>();
                var q = new Queue<FabricationPart>();
                q.Enqueue(seed);
                seen.Add(seed.Id);
                while (q.Count > 0)
                {
                    FabricationPart p = q.Dequeue();
                    run.Add(p);
                    foreach (Element n in Fab.Neighbours(p))
                    {
                        FabricationPart np;
                        if (inScope.TryGetValue(n.Id, out np) && seen.Add(np.Id)) q.Enqueue(np);
                    }
                }
                IEnumerable<IGrouping<ElementId, FabricationPart>> byFloor = o.PerFloor
                    ? run.GroupBy(p => Fab.LevelOf(doc, p))
                    : run.GroupBy(p => ElementId.InvalidElementId);
                foreach (IGrouping<ElementId, FabricationPart> floor in byFloor)
                {
                    List<FabricationPart> list = floor.ToList();
                    int size = o.MaxParts > 0 ? o.MaxParts : list.Count;
                    for (int i = 0; i < list.Count; i += size)
                        groups.Add(new FspoGroup { Parts = list.Skip(i).Take(size).ToList() });
                }
            }

            // Lowest floor first, then across the plan; numbers count up per name prefix.
            var counters = new Dictionary<string, int>();
            groups = groups.OrderBy(g => Elevation(doc, g.Parts[0])).ThenBy(g => Min(g).X).ThenBy(g => Min(g).Y).ToList();
            foreach (FspoGroup g in groups)
            {
                FabricationPart first = g.Parts[0];
                string level = Fab.LevelName(doc, Fab.LevelOf(doc, first));
                string service = "";
                try { service = first.ServiceAbbreviation; } catch (Exception) { }
                if (string.IsNullOrEmpty(service)) try { service = first.ServiceName; } catch (Exception) { }
                string prefix = o.Pattern.Replace("{level}", level).Replace("{service}", service);
                int n;
                if (!counters.TryGetValue(prefix, out n)) n = o.Start;
                counters[prefix] = n + 1;
                g.Name = prefix.Replace("{n}", n.ToString().PadLeft(Math.Max(1, o.Digits), '0'));
            }
            return groups;
        }

        private static double Elevation(Document doc, FabricationPart p)
        {
            var l = doc.GetElement(Fab.LevelOf(doc, p)) as Level;
            return l == null ? double.MinValue : l.Elevation;
        }

        private static XYZ Min(FspoGroup g)
        {
            double x = double.MaxValue, y = double.MaxValue;
            foreach (FabricationPart p in g.Parts)
            {
                BoundingBoxXYZ bb = p.get_BoundingBox(null);
                if (bb == null) continue;
                x = Math.Min(x, bb.Min.X);
                y = Math.Min(y, bb.Min.Y);
            }
            return new XYZ(x, y, 0);
        }

        /// <summary>Writes the names (and colours). Returns how many parts were written; notes say what was refused.</summary>
        public static int Write(Document doc, View view, List<FspoGroup> groups, FspoOptions o, List<string> notes, FabLog log)
        {
            int written = 0;
            ElementId solid = SolidFill(doc);
            using (var t = new Transaction(doc, "RevoBIM FAB Spool / Section"))
            {
                Fab.Quiet(t);
                t.Start();
                for (int gi = 0; gi < groups.Count; gi++)
                {
                    FspoGroup g = groups[gi];
                    OverrideGraphicSettings ogs = null;
                    if (o.Colour && view != null)
                    {
                        Color c = Colours[gi % Colours.Length];
                        ogs = new OverrideGraphicSettings().SetProjectionLineColor(c).SetCutLineColor(c);
                        if (solid != ElementId.InvalidElementId)
                            ogs.SetSurfaceForegroundPatternId(solid).SetSurfaceForegroundPatternColor(c).SetCutForegroundPatternId(solid).SetCutForegroundPatternColor(c);
                    }
                    foreach (FabricationPart p in g.Parts)
                    {
                        try
                        {
                            p.SpoolName = g.Name;
                            if (o.Parameter.Length > 0)
                            {
                                Parameter prm = p.LookupParameter(o.Parameter);
                                if (prm == null || prm.IsReadOnly || prm.StorageType != StorageType.String) notes.Add(p.Id + ": no writable text parameter '" + o.Parameter + "'");
                                else prm.Set(g.Name);
                            }
                            if (ogs != null) view.SetElementOverrides(p.Id, ogs);
                            written++;
                        }
                        catch (Exception err) { notes.Add(p.Id + ": " + err.Message.Trim()); }
                    }
                    log.Write("spool: " + g.Name + " " + g.Parts.Count + " part(s)");
                }
                t.CommitOrThrow();
            }
            return written;
        }

        /// <summary>Takes the element colour overrides off every fabrication part in the view.</summary>
        public static int Clear(Document doc, View view)
        {
            int n = 0;
            using (var t = new Transaction(doc, "RevoBIM FAB Spool / Section: clear colours"))
            {
                t.Start();
                var cats = new Fab.Cats();
                foreach (FabricationPart p in Fab.Collect(doc, view, Fab.Scope.ActiveView, null, cats))
                {
                    view.SetElementOverrides(p.Id, new OverrideGraphicSettings());
                    n++;
                }
                t.CommitOrThrow();
            }
            return n;
        }

        private static ElementId SolidFill(Document doc)
        {
            foreach (FillPatternElement f in new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>())
            {
                try { if (f.GetFillPattern().IsSolidFill) return f.Id; } catch (Exception) { }
            }
            return ElementId.InvalidElementId;
        }
    }
}
