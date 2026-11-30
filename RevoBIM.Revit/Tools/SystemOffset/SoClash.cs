using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace RevoBIM.Tools.SystemOffset
{
    /// <summary>One thing to go round: its points and solids in host coordinates, what kind of thing it is and its label.</summary>
    public sealed class SoObstruction
    {
        public Element Element;
        public List<XYZ> Points;
        public List<Solid> Solids;
        public string Kind = "";
        public string Label = "";
    }

    /// <summary>A clash worked out: the analysis the offset builder wants, the way out chosen and why, or why it cannot.</summary>
    public sealed class SoClashFound
    {
        public bool Ok;
        public string Reason = "";
        public SoAnalysis Analysis;
        public string Direction;
        public double DistanceMm;
        public Dictionary<string, double?> Required = new Dictionary<string, double?>();
        public bool Preferred;
        public double CheapestMm;
        public string Kind = "";
        public double SpanMm;
        public bool Touched;
        public double CutAMm, CutBMm;
        public string Label = "";
        public int Index;
    }

    /// <summary>
    /// Clash Offset (port of so_clash.py and so_clash_run.py): finds where the clash sits along the run, prices all four ways out,
    /// takes the one the obstruction's shape calls for unless it costs far more than the cheapest, and hands the cuts and distance to
    /// the System Offset jog, so a bank stays parallel and evenly spaced. Nothing is written until the window's button is pressed.
    /// </summary>
    public static class SoClash
    {
        // ------------------------------------------------------------------ what is in the way

        /// <summary>The element a pick landed on and its transform into this model (a pick inside a link is unpicked through the link).</summary>
        public static Element ResolveReference(Document doc, Reference reference, out Transform transform, out bool linked)
        {
            transform = Transform.Identity;
            linked = false;
            ElementId linkedId = null;
            try { linkedId = reference.LinkedElementId; } catch (Exception) { }
            if (linkedId != null && linkedId.Value > 0)
            {
                try
                {
                    var link = doc.GetElement(reference.ElementId) as RevitLinkInstance;
                    Document linkDoc = link.GetLinkDocument();
                    transform = link.GetTotalTransform();
                    linked = true;
                    return linkDoc.GetElement(linkedId);
                }
                catch (Exception)
                {
                    transform = null;
                    return null;
                }
            }
            return doc.GetElement(reference.ElementId);
        }

        private static Options FineOptions()
        {
            var options = new Options { ComputeReferences = false, IncludeNonVisibleObjects = false };
            try { options.DetailLevel = ViewDetailLevel.Fine; } catch (Exception) { }
            return options;
        }

        private static void Collect(IEnumerable<GeometryObject> geometry, List<Solid> found)
        {
            if (geometry == null) return;
            foreach (GeometryObject item in geometry)
            {
                var instance = item as GeometryInstance;
                if (instance != null)
                {
                    try { Collect(instance.GetInstanceGeometry(), found); } catch (Exception) { }
                    continue;
                }
                var solid = item as Solid;
                if (solid == null) continue;
                try { if (solid.Volume > 0) found.Add(solid); } catch (Exception) { }
            }
        }

        /// <summary>An element's solids, moved into host coordinates.</summary>
        public static List<Solid> ElementSolids(Element element, Transform transform)
        {
            var found = new List<Solid>();
            GeometryElement geometry;
            try { geometry = element.get_Geometry(FineOptions()); } catch (Exception) { return found; }
            if (geometry == null) return found;
            var raw = new List<Solid>();
            Collect(geometry, raw);
            bool identity;
            try { identity = transform == null || transform.IsIdentity; } catch (Exception) { identity = false; }
            foreach (Solid solid in raw)
            {
                if (identity)
                {
                    found.Add(solid);
                    continue;
                }
                try { found.Add(SolidUtils.CreateTransformed(solid, transform)); } catch (Exception) { found.Add(solid); }
            }
            return found;
        }

        /// <summary>Corner points of solids: edge endpoints, not a bounding box (a box overstates a beam at an angle).</summary>
        public static List<XYZ> SolidPoints(IEnumerable<Solid> solids)
        {
            var found = new List<XYZ>();
            foreach (Solid solid in solids ?? Enumerable.Empty<Solid>())
            {
                try
                {
                    foreach (Edge edge in solid.Edges)
                    {
                        Curve curve = edge.AsCurve();
                        found.Add(curve.GetEndPoint(0));
                        found.Add(curve.GetEndPoint(1));
                    }
                }
                catch (Exception)
                {
                }
            }
            return found;
        }

        /// <summary>A service's own body, insulation and lining included (they are separate elements).</summary>
        private static List<XYZ> ServicePoints(Document doc, Element element)
        {
            List<XYZ> points = SolidPoints(ElementSolids(element, Transform.Identity));
            foreach (Func<Document, ElementId, ICollection<ElementId>> getter in new Func<Document, ElementId, ICollection<ElementId>>[]
                     { InsulationLiningBase.GetInsulationIds, InsulationLiningBase.GetLiningIds })
            {
                ICollection<ElementId> ids;
                try { ids = getter(doc, element.Id); } catch (Exception) { continue; }
                foreach (ElementId wrapId in ids ?? new List<ElementId>())
                {
                    Element wrap = doc.GetElement(wrapId);
                    if (wrap != null) points.AddRange(SolidPoints(ElementSolids(wrap, Transform.Identity)));
                }
            }
            return points;
        }

        /// <summary>Just the part where the two actually overlap, where Revit will give it; null otherwise.</summary>
        private static List<XYZ> ClashPoints(Element service, List<Solid> obstructionSolids)
        {
            List<Solid> own;
            try { own = ElementSolids(service, Transform.Identity); } catch (Exception) { return null; }
            if (own.Count == 0 || obstructionSolids == null || obstructionSolids.Count == 0) return null;
            var found = new List<XYZ>();
            foreach (Solid mine in own)
            {
                foreach (Solid theirs in obstructionSolids)
                {
                    Solid cut;
                    try { cut = BooleanOperationsUtils.ExecuteBooleanOperation(mine, theirs, BooleanOperationsType.Intersect); } catch (Exception) { continue; }
                    if (cut == null) continue;
                    try { if (cut.Volume <= 0) continue; } catch (Exception) { continue; }
                    found.AddRange(SolidPoints(new[] { cut }));
                }
            }
            return found.Count > 0 ? found : null;
        }

        /// <summary>Corner points of an element's solids in host coordinates; the bounding box is the fallback, which only overstates.</summary>
        public static List<XYZ> GeometryPoints(Element element, Transform transform)
        {
            var found = new List<XYZ>();
            try
            {
                GeometryElement geometry = element.get_Geometry(FineOptions());
                var solids = new List<Solid>();
                Collect(geometry, solids);
                foreach (XYZ p in SolidPoints(solids)) found.Add(transform.OfPoint(p));
            }
            catch (Exception)
            {
            }
            if (found.Count == 0)
            {
                try
                {
                    BoundingBoxXYZ box = element.get_BoundingBox(null);
                    if (box != null)
                    {
                        Transform base_ = box.Transform;
                        foreach (double x in new[] { box.Min.X, box.Max.X })
                            foreach (double y in new[] { box.Min.Y, box.Max.Y })
                                foreach (double z in new[] { box.Min.Z, box.Max.Z })
                                    found.Add(transform.OfPoint(base_.OfPoint(new XYZ(x, y, z))));
                    }
                }
                catch (Exception)
                {
                }
            }
            return found;
        }

        // ------------------------------------------------------------------ what kind of thing it is

        private static readonly Tuple<BuiltInCategory, string>[] CategoryKinds =
        {
            Tuple.Create(BuiltInCategory.OST_StructuralColumns, "column"), Tuple.Create(BuiltInCategory.OST_Columns, "column"),
            Tuple.Create(BuiltInCategory.OST_StructuralFraming, "beam"), Tuple.Create(BuiltInCategory.OST_Floors, "slab"),
            Tuple.Create(BuiltInCategory.OST_StructuralFoundation, "slab"), Tuple.Create(BuiltInCategory.OST_Roofs, "slab"),
            Tuple.Create(BuiltInCategory.OST_Walls, "wall"), Tuple.Create(BuiltInCategory.OST_PipeCurves, "service"),
            Tuple.Create(BuiltInCategory.OST_DuctCurves, "service"), Tuple.Create(BuiltInCategory.OST_CableTray, "service"),
            Tuple.Create(BuiltInCategory.OST_Conduit, "service"),
        };

        /// <summary>'column', 'beam', 'slab', 'wall', 'service' or '' - the category first, because it is what the model says.</summary>
        public static string Classify(Element element)
        {
            long mine = 0;
            try { mine = element.Category.Id.Value; } catch (Exception) { }
            foreach (Tuple<BuiltInCategory, string> pair in CategoryKinds)
                if (mine == (long)(int)pair.Item1) return pair.Item2;
            return "";
        }

        /// <summary>A fallback for anything the category does not name: far taller than wide is a post, long and flat a beam.</summary>
        public static string ClassifyByShape(List<XYZ> points, XYZ up)
        {
            if (points == null || points.Count == 0) return "";
            double tall = points.Max(p => p.DotProduct(up)) - points.Min(p => p.DotProduct(up));
            double spread = 0.0;
            XYZ first = points[0];
            foreach (XYZ point in points)
            {
                XYZ flat = point - first;
                flat = flat - up.Multiply(flat.DotProduct(up));
                if (flat.GetLength() > spread) spread = flat.GetLength();
            }
            if (spread < 1.0e-9) return "";
            if (tall > spread * 1.5) return "column";
            if (spread > tall * 2.5) return "beam";
            return "";
        }

        // ------------------------------------------------------------------ the clash itself

        /// <summary>The point on the run closest to the middle of the clash, and the run's axis.</summary>
        private static XYZ NearestOnRun(Element element, List<XYZ> points, out XYZ axis)
        {
            XYZ[] ends = SoModel.LocationLine(element);
            axis = SoModel.AxisOf(element);
            if (ends == null || axis == null || points == null || points.Count == 0) return null;
            XYZ middle = points[0];
            foreach (XYZ point in points.Skip(1)) middle = middle + point;
            middle = middle.Multiply(1.0 / points.Count);
            double along = (middle - ends[0]).DotProduct(axis);
            return ends[0] + axis.Multiply(along);
        }

        /// <summary>
        /// How far to move each of the four ways to get clear: the obstruction's reach that way, plus the service's own half size THAT
        /// way (measured, insulation included), plus the clearance.
        /// </summary>
        private static Dictionary<string, double?> RequiredOffsets(Element element, List<XYZ> points, Dictionary<string, XYZ> vectors, XYZ origin,
                                                                   double clearanceMm, List<XYZ> ownPoints)
        {
            double fallback = SoModel.WidthMm(element) / 2.0;
            var output = new Dictionary<string, double?>();
            foreach (KeyValuePair<string, XYZ> pair in vectors)
            {
                double[] reach = SoCore.SpanAlong(points, origin, pair.Value);
                if (reach == null)
                {
                    output[pair.Key] = null;
                    continue;
                }
                double half = SoCore.HalfExtent(ownPoints, origin, pair.Value) ?? fallback;
                output[pair.Key] = reach[1] + half + clearanceMm;
            }
            return output;
        }

        /// <summary>Everything needed to jog a bank of services round one clash, or why it cannot be done.</summary>
        public static SoClashFound FindClash(Document doc, List<Element> services, SoObstruction obstruction, Dictionary<string, string> settings, View view,
                                             double clearanceMm, double leadMm, string direction)
        {
            Element leader = services[0];
            XYZ axis;
            XYZ origin = NearestOnRun(leader, obstruction.Points, out axis);
            if (origin == null) return new SoClashFound { Reason = "That run has no straight centreline to work along." };
            Dictionary<string, XYZ> vectors = SoModel.DirectionVectors(axis, view);
            if (vectors.Count == 0) return new SoClashFound { Reason = "There is no direction square to that run to move it in." };

            // a bank moves as one: the way out has to clear the service that needs the most room, each measured on its own size
            var measured = new List<Dictionary<string, double?>>();
            foreach (Element service in services)
            {
                XYZ ownAxis;
                XYZ point = NearestOnRun(service, obstruction.Points, out ownAxis);
                if (point == null) continue;
                measured.Add(RequiredOffsets(service, obstruction.Points, vectors, point, clearanceMm, ServicePoints(doc, service)));
            }
            var required = new Dictionary<string, double?>();
            foreach (string key in vectors.Keys)
            {
                double? worst = null;
                foreach (Dictionary<string, double?> one in measured)
                {
                    double? value;
                    if (!one.TryGetValue(key, out value) || value == null) continue;
                    if (worst == null || value > worst) worst = value;
                }
                required[key] = worst;
            }

            SoEscape chosen;
            if (!string.IsNullOrEmpty(direction))
            {
                double? distance;
                required.TryGetValue(direction, out distance);
                List<double> values = required.Values.Where(v => v != null).Select(v => v.Value).ToList();
                if (distance == null) return new SoClashFound { Reason = "A " + direction + " offset is not available on that run." };
                chosen = new SoEscape { Direction = direction, DistanceMm = distance.Value, Preferred = true, CheapestMm = values.Count > 0 ? values.Min() : 0.0 };
            }
            else
            {
                chosen = SoCore.ChooseEscape(required, obstruction.Kind);
                if (chosen == null) return new SoClashFound { Reason = "No way round that clash could be worked out." };
            }

            double distanceMm = SoCore.RoundTo(chosen.DistanceMm, SoCore.RoundMm);
            double angle = SoCore.SnapAngle(SoCore.AsFloat(SoCore.Get(settings, "angle"), 45.0));

            // cut to the real overlap where Revit will give it, and to the whole obstruction otherwise
            List<XYZ> overlap = ClashPoints(leader, obstruction.Solids);
            double[] reach = SoCore.SpanAlong(overlap ?? obstruction.Points, origin, axis);
            double[] cuts = SoCore.ClashCuts(reach[0], reach[1], distanceMm, angle, leadMm);
            XYZ pointA = origin + axis.Multiply(SoCore.MmToFt(cuts[0]));
            XYZ pointB = origin + axis.Multiply(SoCore.MmToFt(cuts[1]));

            List<Element> others = services.Skip(1).ToList();
            SoAnalysis analysis = SoModel.Analyse(leader, pointA, pointB, settings, view, SoModel.ModeJog,
                                                  others.Count > 0 ? new[] { leader }.Concat(others).ToList() : null);
            if (!analysis.Ok) return new SoClashFound { Reason = analysis.Reason };
            return new SoClashFound
            {
                Ok = true, Analysis = analysis, Direction = chosen.Direction, DistanceMm = distanceMm, Required = required, Preferred = chosen.Preferred,
                CheapestMm = chosen.CheapestMm, Kind = obstruction.Kind, SpanMm = reach[1] - reach[0], Touched = overlap != null, CutAMm = cuts[0], CutBMm = cuts[1],
            };
        }

        /// <summary>One line saying what it decided and why.</summary>
        public static string Explain(SoClashFound found)
        {
            string kind = string.IsNullOrEmpty(found.Kind) ? "obstruction" : found.Kind;
            string title = kind.Length > 0 ? char.ToUpperInvariant(kind[0]) + kind.Substring(1) : kind;
            string what = found.Touched ? "The overlap" : title + " is";
            string line = what + " " + SoCore.F0(found.SpanMm) + "mm across the run; going " + found.Direction + " " + SoCore.F0(found.DistanceMm) + "mm clears it.";
            if (!found.Touched) line += " Nothing was found actually overlapping, so the whole of it was cleared.";
            if (!found.Preferred) line += " The usual way round a " + kind + " would have cost far more, so the shorter way was taken.";
            if (kind == "wall") line += " A wall is usually penetrated rather than gone round - BWIC Penetration may be the better tool.";
            return line;
        }

        // ------------------------------------------------------------------ the picks and the run (so_clash_run.py)

        private sealed class ServiceFilter : ISelectionFilter
        {
            public bool AllowElement(Element element) { try { return SoModel.IsSupported(element); } catch (Exception) { return false; } }
            public bool AllowReference(Reference reference, XYZ point) { return true; }
        }

        private sealed class AnythingFilter : ISelectionFilter
        {
            public bool AllowElement(Element element) { return true; }
            public bool AllowReference(Reference reference, XYZ point) { return true; }
        }

        /// <summary>Anything in this model except the services being moved (and not a whole link, which is the entire building).</summary>
        private sealed class NotTheseFilter : ISelectionFilter
        {
            private readonly HashSet<long> ids;
            public NotTheseFilter(IEnumerable<Element> services) { ids = new HashSet<long>(services.Select(e => e.Id.Value)); }

            public bool AllowElement(Element element)
            {
                try { return !ids.Contains(element.Id.Value) && !(element is RevitLinkInstance); } catch (Exception) { return false; }
            }

            public bool AllowReference(Reference reference, XYZ point) { return true; }
        }

        private static string Label(Element element, bool linked)
        {
            string name;
            try { name = element.Category.Name; } catch (Exception) { name = "Element"; }
            string typeName = "";
            try { typeName = element.Document.GetElement(element.GetTypeId()).Name; } catch (Exception) { }
            var parts = new List<string> { name };
            if (!string.IsNullOrEmpty(typeName)) parts.Add(typeName);
            parts.Add("id " + element.Id.Value);
            if (linked) parts.Add("in a link");
            return string.Join("  -  ", parts);
        }

        /// <summary>Read one thing to go round, once.</summary>
        private static void AddObstruction(Element element, Transform transform, bool linked, List<SoObstruction> output, HashSet<string> seen)
        {
            string key = element.Id.Value + "|" + linked;
            if (!seen.Add(key)) return;
            List<Solid> solids = ElementSolids(element, transform);
            List<XYZ> points = SolidPoints(solids);
            if (points.Count == 0) points = GeometryPoints(element, transform);
            if (points.Count == 0) return;
            string kind = Classify(element);
            if (kind.Length == 0) kind = ClassifyByShape(points, XYZ.BasisZ);
            output.Add(new SoObstruction { Element = element, Points = points, Solids = solids, Kind = kind, Label = Label(element, linked) });
        }

        /// <summary>This model first, then links - two picks, either skippable (one pick cannot cover both).</summary>
        private static void PickObstructions(UIDocument uidoc, Document doc, List<Element> services, List<SoObstruction> output, HashSet<string> seen)
        {
            try
            {
                foreach (Reference reference in uidoc.Selection.PickObjects(ObjectType.Element, new NotTheseFilter(services),
                             "Pick what is in the way IN THIS MODEL, then Finish  -  Escape to skip to linked models"))
                {
                    Element element = doc.GetElement(reference.ElementId);
                    if (element != null) AddObstruction(element, Transform.Identity, false, output, seen);
                }
            }
            catch (Exception)
            {
            }
            try
            {
                foreach (Reference reference in uidoc.Selection.PickObjects(ObjectType.LinkedElement, new AnythingFilter(),
                             "Pick what is in the way IN A LINK, then Finish  -  Escape to skip"))
                {
                    Transform transform;
                    bool linked;
                    Element element = ResolveReference(doc, reference, out transform, out linked);
                    if (element != null && transform != null) AddObstruction(element, transform, linked, output, seen);
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// One command press. The selection may hold the services and the things to avoid together; otherwise it asks. ask shows what
        /// was worked out and returns the clashes to act on, or null.
        /// </summary>
        public static List<SoRecord> Run(UIApplication uiapp, SoLog log,
                                         Func<Document, View, List<Element>, List<SoObstruction>, Dictionary<string, string>, List<SoClashFound>> ask)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null) return new List<SoRecord> { SoRun.Refusal(null, "There is no open model.") };
            Document doc = uidoc.Document;
            Dictionary<string, string> settings = SoCore.LoadSettings();
            View view = null;
            try { view = doc.ActiveView; } catch (Exception) { }
            log.Add("model: " + doc.Title + " | view: " + (view == null ? "-" : view.Name));

            var services = new List<Element>();
            var selectedOthers = new List<Element>();
            try
            {
                foreach (ElementId id in uidoc.Selection.GetElementIds())
                {
                    Element element = doc.GetElement(id);
                    if (element == null) continue;
                    if (SoModel.IsSupported(element) && SoModel.AxisOf(element) != null) services.Add(element);
                    else if (!(element is RevitLinkInstance)) selectedOthers.Add(element);
                }
            }
            catch (Exception)
            {
            }
            services = services.OrderBy(e => e.Id.Value).ToList();
            selectedOthers = selectedOthers.OrderBy(e => e.Id.Value).ToList();

            if (services.Count == 0)
            {
                try
                {
                    foreach (Reference reference in uidoc.Selection.PickObjects(ObjectType.Element, new ServiceFilter(), "Pick the services to move, then Finish  -  Escape to stop"))
                    {
                        Element element = doc.GetElement(reference.ElementId);
                        if (element != null && SoModel.AxisOf(element) != null) services.Add(element);
                    }
                }
                catch (Exception)
                {
                    return new List<SoRecord>();
                }
            }
            log.Add("services: " + string.Join(",", services.Select(e => SoModel.KindOf(e) + " " + e.Id.Value)));
            if (services.Count == 0) return new List<SoRecord> { SoRun.Refusal(null, "No pipes, ducts, cable tray or conduit were picked.") };
            if (services.Count > 1)
            {
                string complaint = SoRun.CheckParallel(services);
                if (complaint != null) return new List<SoRecord> { SoRun.Refusal(services[0], complaint) };
            }

            var obstructions = new List<SoObstruction>();
            var seen = new HashSet<string>();
            foreach (Element element in selectedOthers) AddObstruction(element, Transform.Identity, false, obstructions, seen);
            if (obstructions.Count == 0) PickObstructions(uidoc, doc, services, obstructions, seen);
            foreach (SoObstruction o in obstructions) log.Add("obstruction: " + o.Label + " | kind " + (o.Kind.Length == 0 ? "-" : o.Kind) + " | " + o.Points.Count + " points, " + o.Solids.Count + " solids");
            if (obstructions.Count == 0)
                return new List<SoRecord>
                {
                    SoRun.Refusal(services[0], "Nothing was picked to go round. Select it with the services, or pick it when asked - this model and linked models are both offered."),
                };

            List<SoClashFound> chosen = ask(doc, view, services, obstructions, settings);
            if (chosen == null || chosen.Count == 0)
            {
                log.Add("window: cancelled");
                return new List<SoRecord>();
            }
            var records = new List<SoRecord>();
            foreach (SoClashFound found in chosen)
            {
                log.Add("clash: " + found.Label + " | go " + found.Direction + " " + SoCore.F0(found.DistanceMm) + "mm | cuts " + SoCore.F0(found.CutAMm) + ".." +
                        SoCore.F0(found.CutBMm) + "mm | touched " + found.Touched + " | preferred " + found.Preferred + " | required " +
                        string.Join(" ", found.Required.Select(p => p.Key + "=" + (p.Value == null ? "-" : SoCore.F0(p.Value.Value)))));
                SoRecord record = SoModel.ApplyOffset(doc, found.Analysis, found.DistanceMm, found.Direction, settings);
                log.Add("record: " + record.Describe());
                records.Add(record);
            }
            return records;
        }
    }
}
