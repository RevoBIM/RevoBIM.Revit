using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.RayCast
{
    /// <summary>
    /// The Revit side of Ray Cast: reads the scope (movable elements by category and family, the links), casts the rays and
    /// moves the elements. Every cast runs against a throw-away 3D view made inside a transaction that is rolled back, so
    /// what the user's views hide, crop or section-box never changes what a ray sees; the move is one transaction inside
    /// a group, one undo step.
    /// </summary>
    public static class RcRevit
    {
        /// <summary>Categories never offered for moving: spatial elements and things that cannot travel on their own.</summary>
        private static readonly HashSet<BuiltInCategory> NotMovable = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_Rooms, BuiltInCategory.OST_MEPSpaces, BuiltInCategory.OST_Areas, BuiltInCategory.OST_HVAC_Zones,
            BuiltInCategory.OST_RvtLinks, BuiltInCategory.OST_CurtainWallPanels, BuiltInCategory.OST_CurtainWallMullions,
            BuiltInCategory.OST_Cameras, BuiltInCategory.OST_Viewers, BuiltInCategory.OST_SectionBox,
            BuiltInCategory.OST_PointClouds, BuiltInCategory.OST_ElectricalCircuit, BuiltInCategory.OST_Wire,
        };

        /// <summary>Rays round the element for the nearest wall, every 10 degrees.</summary>
        private const int WallRays = 36;
        /// <summary>The ray starts this far behind the point, so a surface the point already touches is found at 0.</summary>
        private const double BackOffFt = 1.0 / RcCore.MmPerFoot;

        public static string DocKey(Document doc)
        {
            if (doc == null) return "";
            return (doc.PathName ?? "") + "|" + (doc.Title ?? "");
        }

        public static IEnumerable<string> Environment(UIApplication uiapp)
        {
            var lines = new List<string>();
            try
            {
                lines.Add("revit: " + uiapp.Application.VersionName + " (" + uiapp.Application.VersionBuild + ")");
                Document doc = uiapp.ActiveUIDocument != null ? uiapp.ActiveUIDocument.Document : null;
                if (doc != null)
                {
                    lines.Add("model: " + doc.Title + " | workshared: " + doc.IsWorkshared + " | path: " + doc.PathName);
                    View v = doc.ActiveView;
                    if (v != null) lines.Add("active view: " + v.Name + " (" + v.ViewType + ")");
                }
            }
            catch (Exception err)
            {
                lines.Add("environment unreadable: " + err.Message);
            }
            return lines;
        }

        // ------------------------------------------------------------------ the scope

        public static RcScan Scan(UIDocument uidoc, string scope, RcLog log)
        {
            Document doc = uidoc.Document;
            var scan = new RcScan { DocKey = DocKey(doc), DocTitle = doc.Title, Scope = scope };
            View active = doc.ActiveView;
            scan.ViewName = active != null ? active.Name : "";

            IEnumerable<Element> elements;
            if (scope == RcCore.ScopeSelection)
            {
                elements = uidoc.Selection.GetElementIds().Select(id => doc.GetElement(id)).Where(e => e != null).ToList();
                if (!elements.Any()) scan.Note = "Nothing is selected in Revit - select elements and press Refresh, or choose Active view.";
            }
            else if (scope == RcCore.ScopeView && active != null && !(active is ViewSheet) && !active.IsTemplate)
            {
                elements = new FilteredElementCollector(doc, active.Id).WhereElementIsNotElementType().ToElements();
            }
            else
            {
                if (scope == RcCore.ScopeView) scan.Note = "The active view cannot hold model elements - the whole project is listed.";
                elements = new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElements();
            }

            Group(doc, elements, scan);
            ReadLinksAndTargets(doc, scan);

            if (log != null)
                log.Add("scan: scope=" + scope + " view='" + scan.ViewName + "' categories=" + scan.Categories.Count + " elements="
                        + scan.Categories.Sum(c => c.Count) + " skipped=" + scan.Skipped + " links=" + scan.Links.Count + " ("
                        + scan.Links.Count(l => l.Loaded) + " loaded) targets=" + scan.Targets.Count);
            return scan;
        }

        /// <summary>The ids selected in Revit now.</summary>
        public static List<long> SelectedIds(UIDocument uidoc)
        {
            try
            {
                return uidoc.Selection.GetElementIds().Select(i => i.Value).ToList();
            }
            catch (Exception)
            {
                return new List<long>();
            }
        }

        /// <summary>The movable elements among the ids given (the Revit selection group), by category and family.</summary>
        public static RcScan ScanIds(Document doc, IEnumerable<long> ids, RcLog log)
        {
            var scan = new RcScan { DocKey = DocKey(doc), DocTitle = doc.Title, Scope = RcCore.ScopeSelection };
            List<Element> elements = ids.Select(i => doc.GetElement(RevitCompat.Id(i))).Where(e => e != null).ToList();
            Group(doc, elements, scan);
            if (log != null) log.Add("scan selection: " + scan.Categories.Sum(c => c.Count) + " movable in " + scan.Categories.Count + " categories, " + scan.Skipped + " skipped");
            return scan;
        }

        private static void Group(Document doc, IEnumerable<Element> elements, RcScan scan)
        {
            var cats = new Dictionary<long, RcCategory>();
            var fams = new Dictionary<string, RcFamily>();
            foreach (Element e in elements)
            {
                if (!Movable(e))
                {
                    scan.Skipped++;
                    continue;
                }
                Category cat = e.Category;
                long cid = cat.Id.Value;
                RcCategory rc;
                if (!cats.TryGetValue(cid, out rc))
                {
                    rc = new RcCategory { Id = cid, Name = cat.Name };
                    cats[cid] = rc;
                }
                string fam = FamilyName(doc, e);
                string key = cid + "|" + fam;
                RcFamily rf;
                if (!fams.TryGetValue(key, out rf))
                {
                    rf = new RcFamily { Name = fam };
                    fams[key] = rf;
                    rc.Families.Add(rf);
                }
                rf.Ids.Add(e.Id.Value);
            }
            scan.Categories = cats.Values.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (RcCategory c in scan.Categories) c.Families.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        }

        private static void ReadLinksAndTargets(Document doc, RcScan scan)
        {
            foreach (RevitLinkInstance li in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                Document ld = null;
                try
                {
                    ld = li.GetLinkDocument();
                }
                catch (Exception)
                {
                }
                scan.Links.Add(new RcLink { Id = li.Id.Value, Name = li.Name, Loaded = ld != null });
            }
            scan.Links.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

            foreach (string ost in RcCore.TargetCategories)
            {
                BuiltInCategory bic;
                if (!Enum.TryParse(ost, out bic)) continue;
                string name = null;
                try
                {
                    Category c = Category.GetCategory(doc, bic);
                    if (c != null) name = c.Name;
                }
                catch (Exception)
                {
                }
                if (name == null) continue;
                scan.Targets.Add(new KeyValuePair<string, string>(ost, name));
            }
        }

        /// <summary>A model element that has a point or a line to move by, and is not part of another element.</summary>
        public static bool Movable(Element e)
        {
            if (e == null || e is ElementType || e is RevitLinkInstance || e is ImportInstance) return false;
            if (e.ViewSpecific) return false;
            Category cat = e.Category;
            if (cat == null || cat.CategoryType != CategoryType.Model) return false;
            if (NotMovable.Contains((BuiltInCategory)(int)cat.Id.Value)) return false;
            if (!(e.Location is LocationPoint) && !(e.Location is LocationCurve)) return false;
            var fi = e as FamilyInstance;
            if (fi != null && fi.SuperComponent != null) return false;
            return true;
        }

        private static string FamilyName(Document doc, Element e)
        {
            try
            {
                var fi = e as FamilyInstance;
                if (fi != null && fi.Symbol != null) return fi.Symbol.FamilyName;
                var type = doc.GetElement(e.GetTypeId()) as ElementType;
                if (type != null) return type.FamilyName;
            }
            catch (Exception)
            {
            }
            return "(no family)";
        }

        private static string TypeName(Document doc, Element e)
        {
            try
            {
                var type = doc.GetElement(e.GetTypeId()) as ElementType;
                if (type != null) return type.FamilyName + " : " + type.Name;
            }
            catch (Exception)
            {
            }
            return e.Name ?? "";
        }

        private static string LevelName(Document doc, Element e)
        {
            try
            {
                ElementId lid = e.LevelId;
                if (lid == null || lid == ElementId.InvalidElementId)
                {
                    var curve = e as MEPCurve;
                    if (curve != null && curve.ReferenceLevel != null) return curve.ReferenceLevel.Name;
                    Parameter p = e.get_Parameter(BuiltInParameter.FAMILY_LEVEL_PARAM) ?? e.get_Parameter(BuiltInParameter.SCHEDULE_LEVEL_PARAM);
                    if (p != null && p.StorageType == StorageType.ElementId) lid = p.AsElementId();
                }
                Element level = lid != null ? doc.GetElement(lid) : null;
                return level != null ? level.Name : "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        // ------------------------------------------------------------------ casting and moving

        /// <summary>What one element will do: the move and turn, worked out while the probe view exists.</summary>
        private sealed class Plan
        {
            public RcRow Row;
            public ElementId Id;
            public XYZ Move;
            public XYZ Pivot;
            public double Turn;
            /// <summary>The base point before the move, to check where Revit really put it.</summary>
            public XYZ Before;
        }

        /// <summary>The nearest surface a ray found.</summary>
        private sealed class Hit
        {
            public double Distance;
            public XYZ Point;
            public XYZ Normal;
            public XYZ Origin;
            public XYZ Direction;
            public bool Inside;
            public string What = "";
            public long HitId;
            public long LinkId;
        }

        public static RcResult Run(UIApplication uiapp, RcRequest req, RcLog log)
        {
            var watch = Stopwatch.StartNew();
            var result = new RcResult();
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc != null ? uidoc.Document : null;
            if (doc == null || DocKey(doc) != req.DocKey)
            {
                result.DocChanged = true;
                result.Note = "The active model is not the one listed - the list has been read again.";
                return result;
            }
            log.Section(req.Move ? "move" : "preview");
            log.Add("request: " + req.Describe());

            View active = doc.ActiveView;
            XYZ right = XYZ.BasisX, up = XYZ.BasisY;
            try
            {
                if (active != null && active.RightDirection != null && active.UpDirection != null)
                {
                    right = active.RightDirection.Normalize();
                    up = active.UpDirection.Normalize();
                }
            }
            catch (Exception)
            {
            }
            log.Add("view axes: right=" + FmtV(right) + " up=" + FmtV(up));

            var plans = new List<Plan>();
            using (var group = new TransactionGroup(doc, "RevoBIM Ray Cast"))
            {
                group.Start();
                using (var probe = new Transaction(doc, "RevoBIM Ray Cast - probe view"))
                {
                    Quiet(probe, null);
                    probe.Start();
                    try
                    {
                        View3D view = ProbeView(doc, req, log);
                        doc.Regenerate();
                        var targets = new HashSet<long>();
                        foreach (string ost in req.Targets)
                        {
                            BuiltInCategory bic;
                            if (Enum.TryParse(ost, out bic)) targets.Add((long)(int)bic);
                        }
                        var filterCats = targets.Select(t => RevitCompat.Id(t)).ToList();
                        ElementFilter filter = filterCats.Count > 0
                            ? (ElementFilter)new LogicalOrFilter(new ElementMulticategoryFilter(filterCats), new ElementClassFilter(typeof(RevitLinkInstance)))
                            : new ElementClassFilter(typeof(RevitLinkInstance));
                        var ri = new ReferenceIntersector(filter, FindReferenceTarget.Face, view) { FindReferencesInRevitLinks = req.LinksOn.Count > 0 };
                        var exclude = new HashSet<long>(req.Ids);
                        foreach (long id in req.Ids)
                        {
                            Plan plan = PlanOne(doc, RevitCompat.Id(id), req, ri, targets, exclude, right, up, log);
                            plans.Add(plan);
                            result.Rows.Add(plan.Row);
                        }
                    }
                    finally
                    {
                        probe.RollBack();
                    }
                }

                List<Plan> moving = plans.Where(p => p.Row.Movable && p.Move != null).ToList();
                if (req.Move && moving.Count > 0)
                {
                    MoveAll(doc, moving, log, result);
                    group.Assimilate();
                    try
                    {
                        uidoc.Selection.SetElementIds(moving.Where(p => p.Row.State == "flipok").Select(p => p.Id).ToList());
                    }
                    catch (Exception)
                    {
                    }
                }
                else
                {
                    group.RollBack();
                }
            }
            result.Ms = watch.ElapsedMilliseconds;
            log.Add("done in " + result.Ms + " ms: " + Summary(result.Rows) + (req.Move ? " | moved " + result.Moved + ", short " + result.Short + ", failed " + result.Failed : ""));
            return result;
        }

        public static string Summary(List<RcRow> rows)
        {
            int move = rows.Count(r => r.Movable);
            int there = rows.Count(r => !r.Movable && r.State == "");
            int skipped = rows.Count(r => r.State == "orange");
            int failed = rows.Count(r => r.State == "red");
            int moved = rows.Count(r => r.State == "flipok");
            var parts = new List<string>();
            if (moved > 0) parts.Add(moved + " moved");
            if (move - moved > 0) parts.Add((move - moved) + " will move");
            if (there > 0) parts.Add(there + " already there");
            if (skipped > 0) parts.Add(skipped + " skipped");
            if (failed > 0) parts.Add(failed + " failed");
            return parts.Count == 0 ? "nothing to do" : string.Join(" | ", parts);
        }

        /// <summary>
        /// A plain isometric view with nothing hidden: every workset shown, the target categories switched on, no section
        /// box, fine detail - made inside the probe transaction and thrown away with it.
        /// </summary>
        private static View3D ProbeView(Document doc, RcRequest req, RcLog log)
        {
            ViewFamilyType vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft == null) throw new InvalidOperationException("this model has no 3D view type, so no ray can be cast");
            View3D view = View3D.CreateIsometric(doc, vft.Id);
            try
            {
                view.ViewTemplateId = ElementId.InvalidElementId;
            }
            catch (Exception)
            {
            }
            try
            {
                view.IsSectionBoxActive = false;
            }
            catch (Exception)
            {
            }
            try
            {
                view.DetailLevel = ViewDetailLevel.Fine;
            }
            catch (Exception)
            {
            }
            int shown = 0;
            if (doc.IsWorkshared)
            {
                foreach (Workset ws in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
                {
                    try
                    {
                        view.SetWorksetVisibility(ws.Id, WorksetVisibility.Visible);
                        shown++;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            foreach (string ost in req.Targets.Concat(new[] { "OST_RvtLinks" }))
            {
                BuiltInCategory bic;
                if (!Enum.TryParse(ost, out bic)) continue;
                try
                {
                    ElementId cid = RevitCompat.Id((long)(int)bic);
                    if (view.CanCategoryBeHidden(cid)) view.SetCategoryHidden(cid, false);
                }
                catch (Exception)
                {
                }
            }
            log.Add("probe view: " + view.Id.Value + " (worksets shown " + shown + ")");
            return view;
        }

        private static Plan PlanOne(Document doc, ElementId id, RcRequest req, ReferenceIntersector ri, HashSet<long> targets,
                                    HashSet<long> exclude, XYZ right, XYZ up, RcLog log)
        {
            var row = new RcRow { Id = id.Value };
            var plan = new Plan { Row = row, Id = id };
            Element e = doc.GetElement(id);
            if (e == null)
            {
                Skip(row, "Deleted since the list was read");
                return plan;
            }
            row.Category = e.Category != null ? e.Category.Name : "";
            row.FamilyType = TypeName(doc, e);
            row.Level = LevelName(doc, e);

            XYZ basePt = BasePoint(e);
            if (basePt == null)
            {
                Skip(row, "No location point or line to move by");
                return plan;
            }
            BoundingBoxXYZ box = null;
            try
            {
                box = e.get_BoundingBox(null);
            }
            catch (Exception)
            {
            }

            var fi = e as FamilyInstance;
            List<XYZ> dirs = Directions(req.Direction, fi, right, up);
            if (dirs.Count == 0)
            {
                Skip(row, "Has no facing direction to cast along (not a family instance)");
                return plan;
            }

            double maxFt = req.MaxMm / RcCore.MmPerFoot;
            Hit best = null;
            foreach (XYZ d in dirs)
            {
                XYZ origin = Anchor(req.Anchor, basePt, box, d);
                Hit h = Cast(doc, ri, origin, d, maxFt, targets, exclude, req);
                if (h != null && (best == null || h.Distance < best.Distance)) best = h;
            }
            if (best == null)
            {
                Skip(row, "Nothing it can land on within " + RcCore.Mm(req.MaxMm) + " mm " + RcCore.DirectionLabel(req.Direction));
                log.Add("  " + id.Value + " " + row.Category + ": no hit");
                return plan;
            }
            row.Hit = best.What;
            row.HitId = best.HitId;
            row.HitLink = best.LinkId;
            if (best.Point != null)
            {
                row.HitX = best.Point.X;
                row.HitY = best.Point.Y;
                row.HitZ = best.Point.Z;
            }
            if (best.Inside)
            {
                Skip(row, "Its point starts inside " + best.What + " - choose another element point");
                return plan;
            }

            double gapFt = req.GapMm / RcCore.MmPerFoot;
            XYZ move = best.Direction.Multiply(best.Distance - gapFt);
            // Searching round the element finds the wall to within 5 degrees of square; with the face normal the move is made
            // square to it, so the element lands at the true nearest point, not one a few millimetres off along the face.
            bool searching = req.Direction == RcCore.DirWall || req.Direction == RcCore.DirAny;
            if (searching && best.Normal != null)
            {
                XYZ n = best.Normal.DotProduct(best.Direction) > 0 ? best.Normal.Negate() : best.Normal;
                bool flat = req.Direction != RcCore.DirWall || Math.Abs(n.Z) < 0.05;
                if (flat)
                {
                    if (req.Direction == RcCore.DirWall) n = new XYZ(n.X, n.Y, 0).Normalize();
                    double square = best.Origin.Subtract(best.Point).DotProduct(n);
                    if (square > -BackOffFt && square <= best.Distance + 1e-6) move = n.Negate().Multiply(square - gapFt);
                }
            }
            if (req.Direction == RcCore.DirWall) move = new XYZ(move.X, move.Y, 0);

            // turn the element so its back sits against the surface (its facing points out of it)
            if (req.Turn && RcCore.CanTurn(req.Direction) && fi != null && e.Location is LocationPoint && best.Normal != null)
            {
                XYZ n = best.Normal.DotProduct(best.Direction) > 0 ? best.Normal.Negate() : best.Normal;
                XYZ want = new XYZ(n.X, n.Y, 0);
                XYZ have = new XYZ(fi.FacingOrientation.X, fi.FacingOrientation.Y, 0);
                if (want.GetLength() > 0.5 && have.GetLength() > 1e-6)
                {
                    double angle = have.Normalize().AngleOnPlaneTo(want.Normalize(), XYZ.BasisZ);
                    if (angle > Math.PI) angle -= 2 * Math.PI;
                    if (Math.Abs(angle) > 0.1 * Math.PI / 180.0)
                    {
                        plan.Turn = angle;
                        plan.Pivot = basePt;
                    }
                }
            }

            double mm = move.GetLength() * RcCore.MmPerFoot;
            row.MoveMm = mm;
            row.MoveText = MoveText(move, mm);
            string turnText = plan.Turn != 0 ? ", turns " + Math.Round(plan.Turn * 180.0 / Math.PI) + "°" : "";
            if (mm < RcCore.AlreadyThereMm && plan.Turn == 0)
            {
                row.State = "";
                row.Status = "Already there";
                row.MoveText = "0";
                return plan;
            }
            plan.Move = move;
            plan.Before = basePt;

            // what stops it moving, said before anything is tried
            if (e.Pinned)
            {
                Skip(row, "Pinned - unpin it to move it", keepHit: true);
                return plan;
            }
            if (e.GroupId != null && e.GroupId != ElementId.InvalidElementId)
            {
                Skip(row, "In a group - edit the group to move it", keepHit: true);
                return plan;
            }
            if (fi != null && fi.HostFace != null && mm >= RcCore.AlreadyThereMm)
            {
                Skip(row, "Hosted on a face - it can only slide along that face", keepHit: true);
                return plan;
            }

            row.Movable = true;
            row.State = "green";
            row.Status = "Will move " + RcCore.Mm(mm) + " mm onto " + best.What + turnText;
            row.Tip = "Lands on " + best.What + " at " + Fmt(best.Point) + "; cast from " + Fmt(best.Origin) + " along " + FmtV(best.Direction);
            log.Add("  " + id.Value + " " + row.Category + ": " + RcCore.Mm(mm) + " mm onto " + best.What + " from " + Fmt(best.Origin)
                    + " dir " + FmtV(best.Direction) + (best.Normal != null ? " n " + FmtV(best.Normal) : " n ?") + turnText);
            return plan;
        }

        private static void Skip(RcRow row, string why, bool keepHit = false)
        {
            row.Movable = false;
            row.State = "orange";
            row.Status = why;
            if (!keepHit) row.MoveText = "";
        }

        private static string MoveText(XYZ move, double mm)
        {
            string arrow;
            if (Math.Abs(move.Z) >= Math.Sqrt(move.X * move.X + move.Y * move.Y)) arrow = move.Z >= 0 ? "Up " : "Down ";
            else arrow = "Across ";
            return arrow + RcCore.Mm(mm);
        }

        private static XYZ BasePoint(Element e)
        {
            var lp = e.Location as LocationPoint;
            if (lp != null) return lp.Point;
            var lc = e.Location as LocationCurve;
            if (lc != null && lc.Curve != null) return lc.Curve.Evaluate(0.5, true);
            return null;
        }

        private static List<XYZ> Directions(string dir, FamilyInstance fi, XYZ right, XYZ up)
        {
            var list = new List<XYZ>();
            switch (dir)
            {
                case RcCore.DirUp:
                    list.Add(XYZ.BasisZ);
                    break;
                case RcCore.DirDown:
                    list.Add(XYZ.BasisZ.Negate());
                    break;
                case RcCore.DirWall:
                    for (int i = 0; i < WallRays; i++)
                    {
                        double a = 2 * Math.PI * i / WallRays;
                        list.Add(new XYZ(Math.Cos(a), Math.Sin(a), 0));
                    }
                    break;
                case RcCore.DirAny:
                    for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                        if (x != 0 || y != 0 || z != 0) list.Add(new XYZ(x, y, z).Normalize());
                    // finer round the horizon, where walls are
                    for (int i = 0; i < WallRays; i++)
                    {
                        double a = 2 * Math.PI * i / WallRays;
                        list.Add(new XYZ(Math.Cos(a), Math.Sin(a), 0));
                    }
                    break;
                case RcCore.DirFacing:
                case RcCore.DirBack:
                    if (fi == null) break;
                    XYZ f = fi.FacingOrientation;
                    if (f == null || f.GetLength() < 1e-9) break;
                    f = f.Normalize();
                    list.Add(dir == RcCore.DirFacing ? f : f.Negate());
                    break;
                case RcCore.DirViewRight:
                    list.Add(right);
                    break;
                case RcCore.DirViewLeft:
                    list.Add(right.Negate());
                    break;
                case RcCore.DirViewUp:
                    list.Add(up);
                    break;
                case RcCore.DirViewDown:
                    list.Add(up.Negate());
                    break;
            }
            return list;
        }

        /// <summary>The point of the element that lands: the ray starts here.</summary>
        private static XYZ Anchor(string anchor, XYZ basePt, BoundingBoxXYZ box, XYZ d)
        {
            if (box == null || anchor == RcCore.AnchorBase) return basePt;
            List<XYZ> corners = Corners(box);
            switch (anchor)
            {
                case RcCore.AnchorCentre:
                    return (box.Transform ?? Transform.Identity).OfPoint((box.Min + box.Max) / 2.0);
                case RcCore.AnchorTop:
                    return new XYZ(basePt.X, basePt.Y, corners.Max(c => c.Z));
                case RcCore.AnchorBottom:
                    return new XYZ(basePt.X, basePt.Y, corners.Min(c => c.Z));
                case RcCore.AnchorLead:
                    double reach = corners.Max(c => c.DotProduct(d)) - basePt.DotProduct(d);
                    return basePt + d.Multiply(Math.Max(0.0, reach));
                default:
                    return basePt;
            }
        }

        private static List<XYZ> Corners(BoundingBoxXYZ box)
        {
            Transform t = box.Transform ?? Transform.Identity;
            var list = new List<XYZ>(8);
            foreach (double x in new[] { box.Min.X, box.Max.X })
            foreach (double y in new[] { box.Min.Y, box.Max.Y })
            foreach (double z in new[] { box.Min.Z, box.Max.Z })
                list.Add(t.OfPoint(new XYZ(x, y, z)));
            return list;
        }

        /// <summary>
        /// The nearest surface of a target category along one ray, in this model or a ticked link. The element itself and
        /// the others being moved are looked through. A surface met from behind means the point starts inside a solid.
        /// </summary>
        private static Hit Cast(Document doc, ReferenceIntersector ri, XYZ origin, XYZ d, double maxFt, HashSet<long> targets,
                                HashSet<long> exclude, RcRequest req)
        {
            IList<ReferenceWithContext> found;
            try
            {
                found = ri.Find(origin - d.Multiply(BackOffFt), d);
            }
            catch (Exception)
            {
                return null;
            }
            foreach (ReferenceWithContext rwc in found.OrderBy(r => r.Proximity))
            {
                double dist = rwc.Proximity - BackOffFt;
                if (dist > maxFt) break;
                Reference r = rwc.GetReference();
                if (r == null) continue;
                bool linked = r.LinkedElementId != null && r.LinkedElementId != ElementId.InvalidElementId;
                Element hitElem;
                Transform tf = null;
                string model;
                if (linked)
                {
                    var li = doc.GetElement(r.ElementId) as RevitLinkInstance;
                    if (li == null || !req.LinksOn.Contains(li.Id.Value)) continue;
                    Document ld = li.GetLinkDocument();
                    if (ld == null) continue;
                    hitElem = ld.GetElement(r.LinkedElementId);
                    tf = li.GetTotalTransform();
                    model = ld.Title;
                }
                else
                {
                    if (!req.HostOn) continue;
                    if (exclude.Contains(r.ElementId.Value)) continue;
                    hitElem = doc.GetElement(r.ElementId);
                    var sub = hitElem as FamilyInstance;
                    if (sub != null && sub.SuperComponent != null && exclude.Contains(sub.SuperComponent.Id.Value)) continue;
                    model = "this model";
                }
                if (hitElem == null || hitElem.Category == null || !targets.Contains(hitElem.Category.Id.Value)) continue;

                XYZ point = r.GlobalPoint ?? origin + d.Multiply(dist);
                XYZ normal = Normal(hitElem, r, linked, tf, point);
                var hit = new Hit
                {
                    Distance = Math.Max(0.0, dist),
                    Point = point,
                    Normal = normal,
                    Origin = origin,
                    Direction = d,
                    What = hitElem.Category.Name + " '" + (hitElem.Name ?? "") + "' (" + model + ")",
                    HitId = hitElem.Id.Value,
                    LinkId = linked ? r.ElementId.Value : 0,
                };
                // a face that looks the same way as the ray is the far side of a solid the point is already in
                if (normal != null && normal.DotProduct(d) > 0.3) hit.Inside = true;
                return hit;
            }
            return null;
        }

        /// <summary>
        /// The face normal at the hit, in this model's coordinates; null where Revit cannot give it. Only walls, floors,
        /// ceilings, roofs and other host objects are asked: a family instance's face can come back in its family's own
        /// coordinates, so for those the ray direction stands in.
        /// </summary>
        private static XYZ Normal(Element hitElem, Reference r, bool linked, Transform tf, XYZ globalPoint)
        {
            if (!(hitElem is HostObject)) return null;
            try
            {
                Reference local = linked ? r.CreateReferenceInLink() : r;
                var face = hitElem.GetGeometryObjectFromReference(local) as Face;
                if (face == null) return null;
                XYZ p = linked && tf != null ? tf.Inverse.OfPoint(globalPoint) : globalPoint;
                XYZ n = null;
                IntersectionResult ir = face.Project(p);
                if (ir != null) n = face.ComputeNormal(ir.UVPoint);
                if (n == null)
                {
                    var planar = face as PlanarFace;
                    if (planar != null) n = planar.FaceNormal;
                }
                if (n == null || n.GetLength() < 1e-9) return null;
                if (linked && tf != null) n = tf.OfVector(n);
                return n.Normalize();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Every move in one transaction. Should Revit refuse it (an error it cannot fix on its own), the moves are made again
        /// one element at a time, so one stuck element does not stop the rest and its own reason is shown on its row.
        /// </summary>
        private static void MoveAll(Document doc, List<Plan> moving, RcLog log, RcResult result)
        {
            var failures = new RcFailures();
            bool committed = false;
            using (var t = new Transaction(doc, "RevoBIM Ray Cast - move " + moving.Count + " element" + (moving.Count == 1 ? "" : "s")))
            {
                Quiet(t, failures);
                t.Start();
                foreach (Plan p in moving) MoveOne(doc, p);
                TransactionStatus status = t.Commit();
                committed = status == TransactionStatus.Committed;
                log.Add("move all: " + status + (failures.Errors.Count > 0 ? " | errors: " + string.Join(" / ", failures.Errors.Distinct()) : "")
                        + (failures.Warnings > 0 ? " | warnings cleared: " + failures.Warnings : ""));
            }
            if (!committed)
            {
                log.Add("moving one at a time");
                foreach (Plan p in moving)
                {
                    if (p.Row.State == "red") continue;
                    var one = new RcFailures();
                    using (var t = new Transaction(doc, "RevoBIM Ray Cast - move " + p.Id.Value))
                    {
                        Quiet(t, one);
                        t.Start();
                        MoveOne(doc, p);
                        if (p.Row.State == "red")
                        {
                            t.RollBack();
                            continue;
                        }
                        if (t.Commit() != TransactionStatus.Committed)
                        {
                            p.Row.State = "red";
                            p.Row.Movable = false;
                            p.Row.Status = "Revit refused: " + (one.Errors.Count > 0 ? string.Join(" / ", one.Errors.Distinct()) : "the move was rolled back");
                            log.Add("  " + p.Id.Value + " refused: " + p.Row.Status);
                        }
                    }
                }
            }
            foreach (Plan p in moving)
            {
                if (p.Row.State == "red")
                {
                    result.Failed++;
                    continue;
                }
                p.Row.Movable = false;
                // Revit can keep an element on its host (a wall-hosted family moved off its wall): say how far it really went
                double got = Travelled(doc, p);
                double want = p.Move != null ? p.Move.GetLength() * RcCore.MmPerFoot : 0.0;
                if (got >= 0 && want >= RcCore.AlreadyThereMm && Math.Abs(got - want) > 1.0)
                {
                    p.Row.State = "orange";
                    p.Row.Status = "Revit moved it " + RcCore.Mm(got) + " of " + RcCore.Mm(want) + " mm" + HostNote(doc, p.Id);
                    log.Add("  " + p.Id.Value + " short: moved " + RcCore.Mm(got) + " of " + RcCore.Mm(want) + " mm" + HostNote(doc, p.Id));
                    result.Short++;
                    continue;
                }
                p.Row.State = "flipok";
                p.Row.Status = "Moved " + RcCore.Mm(p.Row.MoveMm) + " mm" + (p.Turn != 0 ? ", turned " + Math.Round(p.Turn * 180.0 / Math.PI) + "°" : "");
                result.Moved++;
            }
        }

        /// <summary>How far (mm) the element's base point really travelled; -1 where it cannot be read.</summary>
        private static double Travelled(Document doc, Plan p)
        {
            try
            {
                if (p.Before == null) return -1;
                XYZ now = BasePoint(doc.GetElement(p.Id));
                if (now == null) return -1;
                return now.DistanceTo(p.Before) * RcCore.MmPerFoot;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private static string HostNote(Document doc, ElementId id)
        {
            try
            {
                var fi = doc.GetElement(id) as FamilyInstance;
                if (fi != null && fi.Host != null && !(fi.Host is Level))
                    return " - it is hosted on " + (fi.Host.Category != null ? fi.Host.Category.Name + " " : "") + "'" + fi.Host.Name + "' and stays with it";
            }
            catch (Exception)
            {
            }
            return " - Revit held it back";
        }

        private static void MoveOne(Document doc, Plan p)
        {
            try
            {
                if (p.Turn != 0 && p.Pivot != null)
                    ElementTransformUtils.RotateElement(doc, p.Id, Line.CreateBound(p.Pivot, p.Pivot + XYZ.BasisZ), p.Turn);
                if (p.Move != null && p.Move.GetLength() * RcCore.MmPerFoot >= RcCore.AlreadyThereMm)
                    ElementTransformUtils.MoveElement(doc, p.Id, p.Move);
            }
            catch (Exception err)
            {
                p.Row.State = "red";
                p.Row.Movable = false;
                p.Row.Status = "Revit refused: " + err.Message;
            }
        }

        private static void Quiet(Transaction t, RcFailures failures)
        {
            FailureHandlingOptions o = t.GetFailureHandlingOptions();
            o.SetFailuresPreprocessor(failures ?? new RcFailures());
            o.SetClearAfterRollback(true);
            o.SetForcedModalHandling(false);
            t.SetFailureHandlingOptions(o);
        }

        // ------------------------------------------------------------------ Preview in 3D

        private static readonly Color Green = new Color(46, 170, 80);
        private static readonly Color Orange = new Color(240, 140, 30);
        private static readonly Color Red = new Color(215, 60, 55);
        private static readonly Color Target = new Color(60, 140, 235);

        /// <summary>The view Preview in 3D draws in: one per user in a workshared model, so two people never fight over it.</summary>
        public static string PreviewViewName(Document doc, string user)
        {
            string name = "RevoBIM Ray Cast 3D";
            if (doc.IsWorkshared && !string.IsNullOrWhiteSpace(user))
            {
                string clean = new string(user.Where(ch => "\\:{}[]|;<>?`~".IndexOf(ch) < 0).ToArray()).Trim();
                if (clean.Length > 0) name += " - " + clean;
            }
            return name;
        }

        /// <summary>
        /// Draws the preview in the tool's own 3D view: the previous preview's colours off, every row's element coloured
        /// (green: has a surface to land on, orange: none or skipped, red: refused), the elements it lands on in blue
        /// (this model only - Revit cannot colour one element inside a link), their categories switched on, ceilings and
        /// walls opaque, a section box round the elements and their landing points, and the camera looking up from below
        /// for an Up cast. One transaction; the view is then made active and zoomed to the box.
        /// </summary>
        public static Rc3DResult Preview3D(UIApplication uiapp, List<Rc3DItem> items, List<long> previous, string direction, RcLog log)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            var res = new Rc3DResult();
            log.Section("preview in 3D");
            View3D view;
            using (var t = new Transaction(doc, "RevoBIM Ray Cast - 3D preview"))
            {
                Quiet(t, null);
                t.Start();
                bool made;
                view = PreviewView(doc, PreviewViewName(doc, uiapp.Application.Username), out made);
                res.Made = made;
                res.ViewId = view.Id.Value;
                res.ViewName = view.Name;

                foreach (long id in previous)
                {
                    try
                    {
                        if (doc.GetElement(RevitCompat.Id(id)) != null) view.SetElementOverrides(RevitCompat.Id(id), new OverrideGraphicSettings());
                    }
                    catch (Exception)
                    {
                    }
                }

                ElementId solid = SolidFill(doc);
                var cats = new HashSet<long>();
                var targets = new HashSet<long>();
                var linked = new HashSet<long>();
                XYZ min = null, max = null;
                Action<XYZ> grow = p =>
                {
                    if (p == null) return;
                    min = min == null ? p : new XYZ(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
                    max = max == null ? p : new XYZ(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
                };

                foreach (Rc3DItem item in items)
                {
                    Element e = doc.GetElement(RevitCompat.Id(item.Id));
                    if (e == null) continue;
                    Color colour;
                    if (item.State == "red")
                    {
                        colour = Red;
                        res.Red++;
                    }
                    else if (item.State == "orange")
                    {
                        // a pinned or grouped element with a surface found still shows where it would go, in orange
                        colour = Orange;
                        res.Orange++;
                    }
                    else
                    {
                        colour = Green;
                        res.Green++;
                    }
                    try
                    {
                        view.SetElementOverrides(e.Id, Paint(colour, solid));
                        res.Overridden.Add(item.Id);
                    }
                    catch (Exception err)
                    {
                        log.Add("  " + item.Id + " could not be coloured: " + err.Message);
                    }
                    if (e.Category != null) cats.Add(e.Category.Id.Value);
                    try
                    {
                        BoundingBoxXYZ bb = e.get_BoundingBox(null);
                        if (bb != null)
                            foreach (XYZ c in Corners(bb)) grow(c);
                    }
                    catch (Exception)
                    {
                    }
                    if (!double.IsNaN(item.HitX)) grow(new XYZ(item.HitX, item.HitY, item.HitZ));
                    if (item.HitId <= 0) continue;
                    if (item.HitLink != 0)
                    {
                        if (linked.Add(item.HitLink))
                        {
                            var li = doc.GetElement(RevitCompat.Id(item.HitLink)) as RevitLinkInstance;
                            if (li != null) res.LinkedNames.Add(li.Name);
                        }
                        continue;
                    }
                    if (!targets.Add(item.HitId)) continue;
                    Element target = doc.GetElement(RevitCompat.Id(item.HitId));
                    if (target == null) continue;
                    try
                    {
                        view.SetElementOverrides(target.Id, Paint(Target, solid));
                        res.Overridden.Add(item.HitId);
                        if (target.Category != null) cats.Add(target.Category.Id.Value);
                    }
                    catch (Exception err)
                    {
                        log.Add("  target " + item.HitId + " could not be coloured: " + err.Message);
                    }
                }
                res.Targets = targets.Count;
                res.LinkedTargets = linked.Count;

                // the categories in the preview are switched on; ceilings and walls drawn solid, not see-through
                cats.Add((long)(int)BuiltInCategory.OST_RvtLinks);
                foreach (long cid in cats)
                {
                    try
                    {
                        ElementId id = RevitCompat.Id(cid);
                        if (view.CanCategoryBeHidden(id)) view.SetCategoryHidden(id, false);
                    }
                    catch (Exception)
                    {
                    }
                }
                foreach (BuiltInCategory bic in new[] { BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_Walls })
                {
                    try
                    {
                        var opaque = new OverrideGraphicSettings();
                        opaque.SetSurfaceTransparency(0);
                        view.SetCategoryOverrides(RevitCompat.Id((long)(int)bic), opaque);
                    }
                    catch (Exception)
                    {
                    }
                }

                if (min != null)
                {
                    double pad = 600.0 / RcCore.MmPerFoot;
                    var box = new BoundingBoxXYZ
                    {
                        Min = new XYZ(min.X - pad, min.Y - pad, min.Z - pad),
                        Max = new XYZ(max.X + pad, max.Y + pad, max.Z + pad),
                    };
                    try
                    {
                        view.SetSectionBox(box);
                        view.IsSectionBoxActive = true;
                    }
                    catch (Exception err)
                    {
                        log.Add("section box refused: " + err.Message);
                    }
                    // Up casts are seen from below, so the lights under a ceiling are not hidden by it
                    try
                    {
                        if (!view.IsLocked)
                        {
                            bool below = direction == RcCore.DirUp;
                            XYZ forward = (below ? new XYZ(-1, 1, 1) : new XYZ(-1, 1, -1)).Normalize();
                            XYZ up = (below ? new XYZ(1, -1, 2) : new XYZ(-1, 1, 2)).Normalize();
                            XYZ centre = (box.Min + box.Max) / 2.0;
                            XYZ eye = centre - forward.Multiply(box.Min.DistanceTo(box.Max) + 30.0);
                            view.SetOrientation(new ViewOrientation3D(eye, up, forward));
                        }
                    }
                    catch (Exception err)
                    {
                        log.Add("camera refused: " + err.Message);
                    }
                }
                TransactionStatus status = t.Commit();
                log.Add("3D preview: " + status + " view='" + view.Name + "' (" + (res.Made ? "made" : "reused") + ") green=" + res.Green
                        + " orange=" + res.Orange + " red=" + res.Red + " targets=" + res.Targets + " linked targets=" + res.LinkedTargets
                        + " cleared=" + previous.Count);
            }

            try
            {
                if (uidoc.ActiveView == null || uidoc.ActiveView.Id != view.Id) uidoc.ActiveView = view;
            }
            catch (Exception err)
            {
                res.Note = "Open the view '" + view.Name + "' in the Project Browser to see it";
                log.Add("could not open the view: " + err.Message);
            }
            try
            {
                UIView ui = uidoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == view.Id);
                if (ui != null) ui.ZoomToFit();
            }
            catch (Exception)
            {
            }
            return res;
        }

        /// <summary>Takes the preview's colours off again (the window closing). The section box stays.</summary>
        public static int Clear3D(UIApplication uiapp, long viewId, List<long> ids, RcLog log)
        {
            Document doc = uiapp.ActiveUIDocument != null ? uiapp.ActiveUIDocument.Document : null;
            if (doc == null || ids.Count == 0) return 0;
            var view = doc.GetElement(RevitCompat.Id(viewId)) as View3D;
            if (view == null) return 0;
            int n = 0;
            using (var t = new Transaction(doc, "RevoBIM Ray Cast - clear 3D preview"))
            {
                Quiet(t, null);
                t.Start();
                foreach (long id in ids)
                {
                    try
                    {
                        if (doc.GetElement(RevitCompat.Id(id)) == null) continue;
                        view.SetElementOverrides(RevitCompat.Id(id), new OverrideGraphicSettings());
                        n++;
                    }
                    catch (Exception)
                    {
                    }
                }
                t.Commit();
            }
            log.Add("3D preview colours cleared: " + n);
            return n;
        }

        private static View3D PreviewView(Document doc, string name, out bool made)
        {
            made = false;
            View3D view = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .FirstOrDefault(v => !v.IsTemplate && v.Name == name);
            if (view == null)
            {
                ViewFamilyType vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                    .FirstOrDefault(v => v.ViewFamily == ViewFamily.ThreeDimensional);
                if (vft == null) throw new InvalidOperationException("this model has no 3D view type");
                view = View3D.CreateIsometric(doc, vft.Id);
                try
                {
                    view.Name = name;
                }
                catch (Exception)
                {
                }
                made = true;
            }
            try
            {
                if (view.ViewTemplateId != ElementId.InvalidElementId) view.ViewTemplateId = ElementId.InvalidElementId;
            }
            catch (Exception)
            {
            }
            try
            {
                view.DetailLevel = ViewDetailLevel.Fine;
                view.DisplayStyle = DisplayStyle.ShadingWithEdges;
            }
            catch (Exception)
            {
            }
            if (doc.IsWorkshared)
            {
                foreach (Workset ws in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
                {
                    try
                    {
                        view.SetWorksetVisibility(ws.Id, WorksetVisibility.Visible);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return view;
        }

        private static ElementId SolidFill(Document doc)
        {
            try
            {
                FillPatternElement solid = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                    .FirstOrDefault(f => f.GetFillPattern().IsSolidFill);
                return solid != null ? solid.Id : ElementId.InvalidElementId;
            }
            catch (Exception)
            {
                return ElementId.InvalidElementId;
            }
        }

        private static OverrideGraphicSettings Paint(Color colour, ElementId solid)
        {
            var o = new OverrideGraphicSettings();
            if (solid != ElementId.InvalidElementId)
            {
                o.SetSurfaceForegroundPatternId(solid);
                o.SetSurfaceForegroundPatternColor(colour);
                o.SetSurfaceForegroundPatternVisible(true);
                o.SetCutForegroundPatternId(solid);
                o.SetCutForegroundPatternColor(colour);
                o.SetCutForegroundPatternVisible(true);
            }
            o.SetProjectionLineColor(colour);
            o.SetSurfaceTransparency(0);
            return o;
        }

        public static void Select(UIDocument uidoc, IEnumerable<long> ids)
        {
            Document doc = uidoc.Document;
            uidoc.Selection.SetElementIds(ids.Select(i => RevitCompat.Id(i)).Where(i => doc.GetElement(i) != null).ToList());
        }

        /// <summary>A direction, as plain numbers (not millimetres).</summary>
        private static string FmtV(XYZ v)
        {
            if (v == null) return "?";
            return "(" + v.X.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ", " + v.Y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ", " + v.Z.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ")";
        }

        private static string Fmt(XYZ p)
        {
            if (p == null) return "?";
            return "(" + Math.Round(p.X * RcCore.MmPerFoot) + ", " + Math.Round(p.Y * RcCore.MmPerFoot) + ", " + Math.Round(p.Z * RcCore.MmPerFoot) + ")";
        }
    }

    /// <summary>Clears warnings; collects errors and rolls back, so the caller can say why.</summary>
    internal sealed class RcFailures : IFailuresPreprocessor
    {
        public readonly List<string> Errors = new List<string>();
        public int Warnings;

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            bool error = false;
            foreach (FailureMessageAccessor m in accessor.GetFailureMessages())
            {
                if (m.GetSeverity() == FailureSeverity.Warning)
                {
                    accessor.DeleteWarning(m);
                    Warnings++;
                }
                else
                {
                    error = true;
                    try
                    {
                        Errors.Add(m.GetDescriptionText());
                    }
                    catch (Exception)
                    {
                        Errors.Add("an error");
                    }
                }
            }
            return error ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }
}
