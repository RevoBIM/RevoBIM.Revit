using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabHealthCheck
{
    /// <summary>One problem found: what kind, which parts, which floor, and the detail.</summary>
    public sealed class FhcIssue
    {
        public string Check = "";
        public List<ElementId> Ids = new List<ElementId>();
        public string Level = "";
        public string Detail = "";
        public double Z;
    }

    public sealed class FhcOptions
    {
        public Fab.Scope Scope = Fab.Scope.ActiveView;
        public ElementId LevelId = ElementId.InvalidElementId;
        public Fab.Cats Cats = new Fab.Cats();
        public bool OpenEnds = true, NearMiss = true, Loose = true, Short, DupGuid = true, Hangers = true, Invalid = true;
        public double NearMm = 100, ShortMm = 150;
    }

    /// <summary>
    /// FAB Health Check (new, not in pyRevit): scans fabrication parts in the project, the active view or one floor for
    /// open ends, near-misses (open ends close together that are not connected - FAB Connect joins them), parts connected
    /// to nothing, straights shorter than a set length (closing pieces), duplicate part GUIDs, hangers on no host and
    /// parts Revit marks as not valid for fabrication.
    /// </summary>
    public static class FhcCore
    {
        public const string Version = "1.0.0";
        public const string Tool = "FAB Health Check";
        public const string SettingsFile = "fab_health_check.txt";
        public const string DebugFile = "fab_health_check_debug.txt";
        public const string ErrorFile = "fab_health_check_last_error.txt";

        public const string COpen = "Open end";
        public const string CNear = "Near-miss";
        public const string CLoose = "Connected to nothing";
        public const string CShort = "Short straight";
        public const string CGuid = "Duplicate part GUID";
        public const string CHanger = "Hanger on no host";
        public const string CInvalid = "Not valid for fabrication";

        public static List<FhcIssue> Scan(Document doc, View view, FhcOptions o, FabLog log)
        {
            var issues = new List<FhcIssue>();
            List<FabricationPart> parts = Fab.Collect(doc, view, o.Scope, o.LevelId, o.Cats);
            List<FabricationPart> body = parts.Where(p => !Fab.IsHanger(p)).ToList();
            log.Write("scan: scope " + o.Scope + (o.Scope == Fab.Scope.Level ? " " + Fab.LevelName(doc, o.LevelId) : "") +
                      ", " + body.Count + " part(s), near-miss " + Fab.F(o.NearMm) + " mm");

            // Open ends, and which of them sit close to another open end.
            var ends = new List<KeyValuePair<FabricationPart, Connector>>();
            var loose = new HashSet<ElementId>();
            foreach (FabricationPart p in body)
            {
                bool none = false;
                try { none = p.HasNoConnections(); } catch (Exception) { }
                if (none) loose.Add(p.Id);
                foreach (Connector c in Fab.Ends(p, true)) ends.Add(new KeyValuePair<FabricationPart, Connector>(p, c));
            }

            var nearEnds = new HashSet<string>();
            if (o.NearMiss && ends.Count > 1)
            {
                double cell = Math.Max(Fab.Ft(o.NearMm), Fab.Ft(10));
                var grid = new Dictionary<string, List<int>>();
                Func<XYZ, int, int, int, string> key = (p, dx, dy, dz) =>
                    ((long)Math.Floor(p.X / cell) + dx) + "," + ((long)Math.Floor(p.Y / cell) + dy) + "," + ((long)Math.Floor(p.Z / cell) + dz);
                for (int i = 0; i < ends.Count; i++)
                {
                    string k = key(ends[i].Value.Origin, 0, 0, 0);
                    List<int> l;
                    if (!grid.TryGetValue(k, out l)) grid[k] = l = new List<int>();
                    l.Add(i);
                }
                var paired = new HashSet<string>();
                for (int i = 0; i < ends.Count; i++)
                {
                    Connector ci = ends[i].Value;
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dz = -1; dz <= 1; dz++)
                            {
                                List<int> l;
                                if (!grid.TryGetValue(key(ci.Origin, dx, dy, dz), out l)) continue;
                                foreach (int j in l)
                                {
                                    if (j <= i || ends[j].Key.Id == ends[i].Key.Id) continue;
                                    Connector cj = ends[j].Value;
                                    double d = ci.Origin.DistanceTo(cj.Origin);
                                    if (d > Fab.Ft(o.NearMm)) continue;
                                    double facing = ci.CoordinateSystem.BasisZ.DotProduct(cj.CoordinateSystem.BasisZ);
                                    if (facing > -0.5 && d > Fab.Ft(5)) continue; // side by side, not end to end
                                    string pk = Pair(ends[i].Key.Id, ends[j].Key.Id);
                                    if (!paired.Add(pk)) continue;
                                    nearEnds.Add(ends[i].Key.Id + ":" + ci.Id);
                                    nearEnds.Add(ends[j].Key.Id + ":" + cj.Id);
                                    double angle = Math.Acos(Math.Max(-1, Math.Min(1, -facing))) * 180 / Math.PI;
                                    issues.Add(new FhcIssue
                                    {
                                        Check = CNear,
                                        Ids = new List<ElementId> { ends[i].Key.Id, ends[j].Key.Id },
                                        Level = Fab.LevelName(doc, Fab.LevelOf(doc, ends[i].Key)),
                                        Detail = Fab.F(Fab.Mm(d)) + " mm apart, " + angle.ToString("0.#") + " deg off facing, " +
                                                 Fab.Kind(ends[i].Key) + " to " + Fab.Kind(ends[j].Key),
                                        Z = ci.Origin.Z,
                                    });
                                }
                            }
                }
            }

            if (o.Loose)
                foreach (FabricationPart p in body.Where(p => loose.Contains(p.Id)))
                    issues.Add(Issue(doc, CLoose, p, Fab.Kind(p) + " '" + Fab.Name(p) + "' has no connection at any end"));

            if (o.OpenEnds)
                foreach (KeyValuePair<FabricationPart, Connector> e in ends)
                {
                    if (loose.Contains(e.Key.Id) && o.Loose) continue;
                    if (nearEnds.Contains(e.Key.Id + ":" + e.Value.Id)) continue;
                    FhcIssue i = Issue(doc, COpen, e.Key, Fab.Kind(e.Key) + " '" + Fab.Name(e.Key) + "' open at " + Fab.Pt(e.Value.Origin));
                    i.Z = e.Value.Origin.Z;
                    issues.Add(i);
                }

            // Short straights (closing pieces). Revit's own "is this a standard length" check is not public in its API.
            if (o.Short)
                foreach (FabricationPart p in body.Where(Fab.IsStraight))
                {
                    double len = Fab.Mm(Length(p));
                    if (len > 0 && len < o.ShortMm)
                        issues.Add(Issue(doc, CShort, p, "straight " + Fab.F(len) + " mm long, under " + Fab.F(o.ShortMm) + " mm"));
                }

            if (o.DupGuid)
            {
                var byGuid = new Dictionary<Guid, List<FabricationPart>>();
                foreach (FabricationPart p in parts)
                {
                    Guid g;
                    try { g = p.PartGuid; } catch (Exception) { continue; }
                    if (g == Guid.Empty) continue;
                    List<FabricationPart> l;
                    if (!byGuid.TryGetValue(g, out l)) byGuid[g] = l = new List<FabricationPart>();
                    l.Add(p);
                }
                foreach (KeyValuePair<Guid, List<FabricationPart>> kv in byGuid.Where(kv => kv.Value.Count > 1))
                    issues.Add(new FhcIssue
                    {
                        Check = CGuid,
                        Ids = kv.Value.Select(p => p.Id).ToList(),
                        Level = Fab.LevelName(doc, Fab.LevelOf(doc, kv.Value[0])),
                        Detail = kv.Value.Count + " parts share " + kv.Key,
                    });
            }

            if (o.Hangers)
            {
                var hc = new Fab.Cats { Duct = false, Pipe = false, Containment = false, Hangers = true };
                foreach (FabricationPart h in Fab.Collect(doc, view, o.Scope, o.LevelId, hc))
                {
                    bool hosted = false;
                    try
                    {
                        FabricationHostedInfo hi = h.GetHostedInfo();
                        hosted = hi != null && hi.HostId != null && hi.HostId != ElementId.InvalidElementId && doc.GetElement(hi.HostId) != null;
                    }
                    catch (Exception) { }
                    if (!hosted) issues.Add(Issue(doc, CHanger, h, "hanger '" + Fab.Name(h) + "' is not on a part"));
                }
            }

            if (o.Invalid)
                foreach (FabricationPart p in body)
                {
                    string status = "";
                    try { status = p.ValidationStatus.ToString(); } catch (Exception) { }
                    if (status.Length > 0 && status != "Valid")
                        issues.Add(Issue(doc, CInvalid, p, Fab.Kind(p) + " '" + Fab.Name(p) + "': " + status));
                }

            foreach (IGrouping<string, FhcIssue> g in issues.GroupBy(i => i.Check)) log.Write("found: " + g.Key + " x" + g.Count());
            return issues.OrderBy(i => Order(i.Check)).ThenBy(i => i.Level).ThenBy(i => i.Z).ToList();
        }

        private static double Length(FabricationPart p)
        {
            try { return p.CenterlineLength; } catch (Exception) { return 0; }
        }

        private static string Pair(ElementId a, ElementId b)
        {
            return a.Value < b.Value ? a + "-" + b : b + "-" + a;
        }

        private static FhcIssue Issue(Document doc, string check, FabricationPart p, string detail)
        {
            BoundingBoxXYZ bb = p.get_BoundingBox(null);
            return new FhcIssue
            {
                Check = check, Ids = new List<ElementId> { p.Id }, Level = Fab.LevelName(doc, Fab.LevelOf(doc, p)), Detail = detail,
                Z = bb == null ? 0 : bb.Min.Z,
            };
        }

        public static int Order(string check)
        {
            string[] order = { CNear, CLoose, COpen, CHanger, CInvalid, CGuid, CShort };
            int i = Array.IndexOf(order, check);
            return i < 0 ? 99 : i;
        }
    }
}
