using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.ServiceSpacing
{
    /// <summary>One element in the spaced string, for the report.</summary>
    public sealed class SsRow
    {
        public Element Element;
        public string Label;
        public string Klass = "service";
        public double Half, Bottom, Top;
        public int Row;
        public double Start, Target, Move, Lift, Gap, Raw, Spacing;
        public string GapLabel = "";
        public int Carried;

        public SsRow(Element element, SsSettings settings)
        {
            Element = element;
            Label = SsCore.Describe(element, settings);
        }
    }

    public sealed class SsResult
    {
        public List<SsRow> Rows = new List<SsRow>();
        public List<string> Skipped = new List<string>();
        public List<string> Notes = new List<string>();
        public string AxisLabel = "";
        public int RowCount = 1;
        public int Moved;
        public bool Ok;

        public bool NeedsALook() { return Skipped.Count > 0 || Notes.Count > 0; }
    }

    internal sealed class SsWarningSwallower : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            try
            {
                foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
                    if (failure.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(failure);
            }
            catch (Exception)
            {
            }
            return FailureProcessingResult.Continue;
        }
    }

    /// <summary>Answers any Revit dialog that comes up during the run (OverrideResult(1)), for as long as it is in scope.</summary>
    public sealed class SsDialogSuppressor : IDisposable
    {
        private readonly UIApplication uiapp;
        private readonly EventHandler<DialogBoxShowingEventArgs> handler;

        public SsDialogSuppressor(UIApplication uiapp)
        {
            this.uiapp = uiapp;
            handler = (s, a) => { try { a.OverrideResult(1); } catch (Exception) { } };
            try { uiapp.DialogBoxShowing += handler; } catch (Exception) { this.uiapp = null; }
        }

        public void Dispose()
        {
            try { if (uiapp != null) uiapp.DialogBoxShowing -= handler; } catch (Exception) { }
        }
    }

    /// <summary>
    /// Service Spacing (port of service_spacing_core.py 1.2.0): spaces the selected services centre to centre, square to the run.
    /// Centre to centre = half width + half width + clear gap (+ insulation), rounded up. Cable tray edge to edge, trunking on its own
    /// gap; a part of the selection at another level is its own row. One transaction, so a failure rolls back clean.
    /// </summary>
    public static class SsCore
    {
        public const double FtToMm = 304.8;
        public static double MmToFt(double mm) { return mm / FtToMm; }
        public static double ToMm(double ft) { return ft * FtToMm; }

        private static readonly BuiltInCategory[] ContainmentBics = { BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting };

        // ------------------------------------------------------------------ element classification

        private static bool CategoryIs(Element element, BuiltInCategory[] bics)
        {
            try
            {
                Category cat = element.Category;
                if (cat == null) return false;
                long value = cat.Id.Value;
                return bics.Any(b => (long)(int)b == value);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Cable tray (and tray fittings) are spaced edge to edge, not on the service clear-gap rule.</summary>
        public static bool IsContainment(Element element)
        {
            if (element is CableTray) return true;
            return CategoryIs(element, ContainmentBics);
        }

        /// <summary>The family, type and element names: trunking and basket are tray system types identified by their family naming.</summary>
        private static string FamilyName(Element element)
        {
            var names = new List<string>();
            try
            {
                var fi = element as FamilyInstance;
                if (fi != null && fi.Symbol != null && fi.Symbol.Family != null) names.Add(fi.Symbol.Family.Name);
            }
            catch (Exception)
            {
            }
            try
            {
                var type = element.Document.GetElement(element.GetTypeId()) as ElementType;
                if (type != null)
                {
                    try { if (!string.IsNullOrEmpty(type.FamilyName)) names.Add(type.FamilyName); } catch (Exception) { }
                    try { names.Add(type.Name); } catch (Exception) { }
                }
            }
            catch (Exception)
            {
            }
            try { names.Add(element.Name); } catch (Exception) { }
            return string.Join(" ", names.Where(n => !string.IsNullOrEmpty(n)));
        }

        /// <summary>Trunking / TrunkingTray / Trunking Tray / trunking_tray all resolve to the same token.</summary>
        private static string Squash(string text)
        {
            return new string((text ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        }

        public static bool IsTrunking(Element element, SsSettings settings)
        {
            string token = "trunking";
            if (settings != null)
            {
                string s = Squash(settings.Text("trunking_token"));
                if (s.Length > 0) token = s;
            }
            if (!IsContainment(element)) return false;
            return Squash(FamilyName(element)).Contains(token);
        }

        public static string GapClass(Element element, SsSettings settings)
        {
            if (IsContainment(element)) return IsTrunking(element, settings) ? "trunking" : "containment";
            return "service";
        }

        public static string KindLabel(Element element, SsSettings settings)
        {
            if (IsContainment(element)) return IsTrunking(element, settings) ? "Trunking" : "Cable tray";
            if (element is Pipe) return "Pipe";
            if (element is Duct) return "Duct";
            if (element is Conduit) return "Conduit";
            try { return element.Category.Name; } catch (Exception) { return "Element"; }
        }

        public static string Describe(Element element, SsSettings settings)
        {
            string name = "";
            try { name = element.Name; } catch (Exception) { }
            return KindLabel(element, settings) + " " + name + " [" + element.Id.Value + "]";
        }

        // ------------------------------------------------------------------ geometry helpers

        private static Curve LocationCurveOf(Element element)
        {
            try { return (element.Location as LocationCurve)?.Curve; } catch (Exception) { return null; }
        }

        public static XYZ LocationPoint(Element element)
        {
            Curve curve = LocationCurveOf(element);
            if (curve != null)
            {
                try { return curve.Evaluate(0.5, true); } catch (Exception) { }
            }
            try
            {
                var lp = element.Location as LocationPoint;
                if (lp != null) return lp.Point;
            }
            catch (Exception)
            {
            }
            try
            {
                BoundingBoxXYZ box = element.get_BoundingBox(null);
                if (box != null) return (box.Min + box.Max) * 0.5;
            }
            catch (Exception)
            {
            }
            return null;
        }

        public static XYZ ElementDirection(Element element)
        {
            Curve curve = LocationCurveOf(element);
            if (curve == null) return null;
            try
            {
                XYZ vector = curve.GetEndPoint(1) - curve.GetEndPoint(0);
                if (vector.GetLength() < 1e-9) return null;
                return vector.Normalize();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Majority wins where they are not all parallel; the sign is normalised so the axis comes out the same way round.</summary>
        public static XYZ DominantDirection(IEnumerable<Element> elements)
        {
            var vectors = new List<XYZ>();
            foreach (Element element in elements)
            {
                XYZ direction = ElementDirection(element);
                if (direction == null) continue;
                if (direction.Z < 0) direction = direction.Negate();
                vectors.Add(direction);
            }
            if (vectors.Count == 0) return null;
            XYZ best = null;
            int bestCount = -1;
            foreach (XYZ candidate in vectors)
            {
                int count = vectors.Count(other => Math.Abs(candidate.DotProduct(other)) > 0.996);   // ~5 degrees
                if (count > bestCount)
                {
                    bestCount = count;
                    best = candidate;
                }
            }
            if (best == null) return null;
            if (best.X < -1e-9 || (Math.Abs(best.X) < 1e-9 && best.Y < -1e-9)) best = best.Negate();
            return best;
        }

        /// <summary>The axis the elements are spread along: square to the run in plan, or world Z for a stacked bank.</summary>
        public static XYZ SpacingAxis(List<Element> elements, SsSettings settings, out string label)
        {
            string mode = settings.Text("spacing_axis");
            label = "horizontal";
            if (mode == "vertical")
            {
                label = "vertical";
                return new XYZ(0, 0, 1);
            }
            XYZ run = DominantDirection(elements);
            if (run == null) return new XYZ(1, 0, 0);
            var flat = new XYZ(run.X, run.Y, 0);
            if (flat.GetLength() < 1e-6)
            {
                // a bank of vertical risers has no plan direction to be square to
                if (mode == "horizontal") return new XYZ(1, 0, 0);
                label = "vertical";
                return new XYZ(0, 0, 1);
            }
            XYZ axis = flat.Normalize().CrossProduct(new XYZ(0, 0, 1));
            if (axis.GetLength() < 1e-6) return new XYZ(1, 0, 0);
            axis = axis.Normalize();
            if (axis.X < -1e-9 || (Math.Abs(axis.X) < 1e-9 && axis.Y < -1e-9)) axis = axis.Negate();
            return axis;
        }

        /// <summary>Steps into GeometryInstance, which is what makes the same code work on family instances as on MEP curves.</summary>
        private static void WalkGeometry(IEnumerable<GeometryObject> geometry, List<Solid> solids)
        {
            if (geometry == null) return;
            foreach (GeometryObject item in geometry)
            {
                try
                {
                    var solid = item as Solid;
                    if (solid != null)
                    {
                        if (solid.Volume > 1e-9) solids.Add(solid);
                        continue;
                    }
                    var instance = item as GeometryInstance;
                    if (instance != null)
                    {
                        WalkGeometry(instance.GetInstanceGeometry(), solids);
                        continue;
                    }
                    var nested = item as GeometryElement;
                    if (nested != null) WalkGeometry(nested, solids);
                }
                catch (Exception)
                {
                }
            }
        }

        private static List<Solid> ElementSolids(Element element)
        {
            var solids = new List<Solid>();
            foreach (ViewDetailLevel detail in new[] { ViewDetailLevel.Fine, ViewDetailLevel.Medium })
            {
                try
                {
                    var options = new Options { DetailLevel = detail, IncludeNonVisibleObjects = false };
                    WalkGeometry(element.get_Geometry(options), solids);
                }
                catch (Exception)
                {
                    solids = new List<Solid>();
                }
                if (solids.Count > 0) break;
            }
            return solids;
        }

        /// <summary>Insulation is a separate element, so its thickness has to be added to the solid extent rather than read from it.</summary>
        private static double InsulationMm(Document document, Element element)
        {
            double thickness = 0.0;
            try
            {
                foreach (ElementId id in InsulationLiningBase.GetInsulationIds(document, element.Id))
                {
                    Element item = document.GetElement(id);
                    if (item == null) continue;
                    Parameter parameter = item.get_Parameter(BuiltInParameter.RBS_INSULATION_THICKNESS_FOR_DUCT) ?? item.LookupParameter("Insulation Thickness");
                    if (parameter != null) thickness = Math.Max(thickness, ToMm(parameter.AsDouble()));
                }
            }
            catch (Exception)
            {
            }
            if (thickness <= 0.0)
            {
                foreach (string name in new[] { "Insulation Thickness", "Lining Thickness" })
                {
                    try
                    {
                        Parameter parameter = element.LookupParameter(name);
                        if (parameter != null) thickness = Math.Max(thickness, ToMm(parameter.AsDouble()));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return thickness;
        }

        /// <summary>Fallback when there is no solid geometry - a Coarse view, a line-only symbol, or a family that gives none up.</summary>
        private static double ParamHalfWidthMm(Element element)
        {
            BuiltInParameter[] names =
            {
                BuiltInParameter.RBS_PIPE_OUTER_DIAMETER, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM,
                BuiltInParameter.RBS_CONDUIT_OUTER_DIAM_PARAM, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM,
            };
            foreach (BuiltInParameter bip in names)
            {
                try
                {
                    Parameter parameter = element.get_Parameter(bip);
                    if (parameter != null && parameter.HasValue)
                    {
                        double value = ToMm(parameter.AsDouble());
                        if (value > 0.0) return value / 2.0;
                    }
                }
                catch (Exception)
                {
                }
            }
            try
            {
                BoundingBoxXYZ box = element.get_BoundingBox(null);
                if (box != null)
                {
                    double width = Math.Max(ToMm(box.Max.X - box.Min.X), ToMm(box.Max.Y - box.Min.Y));
                    if (width > 0.0) return width / 2.0;
                }
            }
            catch (Exception)
            {
            }
            return 0.0;
        }

        private static IEnumerable<XYZ> EdgePoints(Solid solid)
        {
            foreach (Edge edge in solid.Edges)
            {
                Curve curve = edge.AsCurve();
                yield return curve.GetEndPoint(0);
                yield return curve.GetEndPoint(1);
            }
        }

        /// <summary>Half the element's own width square to the run, from the solids' vertices (a rotated tray is measured correctly).</summary>
        private static double HalfExtentMm(Document document, Element element, XYZ axis, SsSettings settings, List<Solid> solids)
        {
            XYZ centre = LocationPoint(element);
            double extent = 0.0;
            if (centre != null && solids.Count > 0)
            {
                foreach (Solid solid in solids)
                {
                    try
                    {
                        foreach (XYZ point in EdgePoints(solid))
                        {
                            double offset = Math.Abs((point - centre).DotProduct(axis));
                            if (offset > extent) extent = offset;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
                extent = ToMm(extent);
            }
            if (extent <= 0.0) extent = ParamHalfWidthMm(element);
            if (settings.Flag("include_insulation")) extent += InsulationMm(document, element);
            return extent;
        }

        /// <summary>The element's real top and bottom in world Z (mm): rows are decided on the clear distance between edges.</summary>
        private static void VerticalSpanMm(Document document, Element element, SsSettings settings, List<Solid> solids, out double low, out double high)
        {
            double? lo = null, hi = null;
            foreach (Solid solid in solids)
            {
                try
                {
                    foreach (XYZ point in EdgePoints(solid))
                    {
                        double z = ToMm(point.Z);
                        if (lo == null || z < lo) lo = z;
                        if (hi == null || z > hi) hi = z;
                    }
                }
                catch (Exception)
                {
                }
            }
            if (lo == null || hi == null)
            {
                try
                {
                    BoundingBoxXYZ box = element.get_BoundingBox(null);
                    if (box != null)
                    {
                        lo = ToMm(box.Min.Z);
                        hi = ToMm(box.Max.Z);
                    }
                }
                catch (Exception)
                {
                }
            }
            if (lo == null || hi == null)
            {
                XYZ point = LocationPoint(element);
                double centre = point != null ? ToMm(point.Z) : 0.0;
                double half = ParamHalfWidthMm(element);
                lo = centre - half;
                hi = centre + half;
            }
            low = lo.Value;
            high = hi.Value;
            if (settings.Flag("include_insulation"))
            {
                double thickness = InsulationMm(document, element);
                low -= thickness;
                high += thickness;
            }
        }

        /// <summary>
        /// Group the string into rows by elevation: two services share a row while the clear distance between the lower's top edge
        /// and the upper's bottom edge is no more than the row clearance.
        /// </summary>
        private static List<List<SsRow>> SplitIntoRows(List<SsRow> rows, SsSettings settings)
        {
            if (!settings.Flag("row_split") || rows.Count < 2)
            {
                foreach (SsRow row in rows) row.Row = 0;
                return new List<List<SsRow>> { new List<SsRow>(rows) };
            }
            double clearance = settings.Number("row_clear_mm");
            List<SsRow> ordered = rows.OrderBy(r => r.Bottom).ToList();
            var groups = new List<List<SsRow>>();
            var current = new List<SsRow> { ordered[0] };
            double ceiling = ordered[0].Top;
            foreach (SsRow row in ordered.Skip(1))
            {
                if (row.Bottom - ceiling > clearance)
                {
                    groups.Add(current);
                    current = new List<SsRow> { row };
                    ceiling = row.Top;
                }
                else
                {
                    current.Add(row);
                    if (row.Top > ceiling) ceiling = row.Top;
                }
            }
            groups.Add(current);
            for (int index = 0; index < groups.Count; index++)
                foreach (SsRow row in groups[index]) row.Row = index;
            return groups;
        }

        // ------------------------------------------------------------------ the rule

        public static double RoundUp(double valueMm, double stepMm)
        {
            if (stepMm <= 0) return valueMm;
            return Math.Ceiling(valueMm / stepMm - 1e-9) * stepMm;
        }

        /// <summary>The clear gap a pair is entitled to. Trunking takes precedence where either is trunking.</summary>
        public static double PairGapMm(string classA, string classB, SsSettings settings, out string label)
        {
            double services = settings.Number("gap_services"), containment = settings.Number("gap_containment"), trunking = settings.Number("gap_trunking");
            if (settings.Flag("trunking_gap_wins") && (classA == "trunking" || classB == "trunking"))
            {
                label = "trunking";
                return trunking;
            }
            bool aC = classA == "containment" || classA == "trunking", bC = classB == "containment" || classB == "trunking";
            if (aC && bC)
            {
                label = "cable tray";
                return containment;
            }
            if (aC || bC)
            {
                string mode = settings.Text("mixed_gap");
                if (mode == "services") { label = "service"; return services; }
                if (mode == "containment") { label = "cable tray"; return containment; }
                if (services >= containment) { label = "service"; return services; }
                label = "cable tray";
                return containment;
            }
            label = "service";
            return services;
        }

        /// <summary>Centre to centre = w1/2 + w2/2 + clear gap (insulation already inside the halves), rounded up to the step.</summary>
        private static double RequiredSpacingMm(double halfA, double halfB, string classA, string classB, SsSettings settings, out double gap, out double raw, out string label)
        {
            gap = PairGapMm(classA, classB, settings, out label);
            raw = halfA + halfB + gap;
            return RoundUp(raw, settings.Number("round_to"));
        }

        // ------------------------------------------------------------------ run collection

        private static List<Connector> Connectors(Element element)
        {
            var list = new List<Connector>();
            try
            {
                ConnectorManager manager = (element as MEPCurve)?.ConnectorManager ?? (element as FamilyInstance)?.MEPModel?.ConnectorManager;
                if (manager == null) return list;
                foreach (Connector c in manager.Connectors) list.Add(c);
            }
            catch (Exception)
            {
            }
            return list;
        }

        /// <summary>
        /// Everything that travels with the picked element: itself, the fittings and accessories joined to it, and any inline segment
        /// running the same way. The walk stops at anything that turns off the run. hitLimit when it reaches more than the limit.
        /// </summary>
        private static List<Element> CollectRun(Element element, int limit, out bool hitLimit)
        {
            hitLimit = false;
            XYZ seedDirection = ElementDirection(element);
            var found = new Dictionary<long, Element> { { element.Id.Value, element } };
            var stack = new Stack<Element>();
            stack.Push(element);
            int guard = 0;
            while (stack.Count > 0)
            {
                guard++;
                if (guard > limit)
                {
                    hitLimit = true;
                    return found.Values.ToList();
                }
                Element current = stack.Pop();
                foreach (Connector connector in Connectors(current))
                {
                    try
                    {
                        if (!connector.IsConnected) continue;
                        foreach (Connector other in connector.AllRefs)
                        {
                            Element owner;
                            try { owner = other.Owner; } catch (Exception) { continue; }
                            if (owner == null) continue;
                            long key = owner.Id.Value;
                            if (found.ContainsKey(key) || key == 0) continue;
                            try { if (owner.Category == null) continue; } catch (Exception) { continue; }
                            XYZ direction = ElementDirection(owner);
                            if (direction == null)
                            {
                                // a fitting: it has no run direction, it belongs to whatever it joins, so it travels
                                found[key] = owner;
                                stack.Push(owner);
                                continue;
                            }
                            if (seedDirection == null) continue;
                            if (Math.Abs(direction.DotProduct(seedDirection)) > 0.996)
                            {
                                found[key] = owner;
                                stack.Push(owner);
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return found.Values.ToList();
        }

        // ------------------------------------------------------------------ the routine

        private static int PickAnchor(List<SsRow> group, SsSettings settings, long firstId)
        {
            string mode = settings.Text("anchor");
            if (mode == "first_selected")
            {
                for (int i = 0; i < group.Count; i++) if (group[i].Element.Id.Value == firstId) return i;
                return 0;
            }
            if (mode == "largest")
            {
                int index = 0;
                double widest = -1.0;
                for (int i = 0; i < group.Count; i++)
                {
                    if (group[i].Half > widest)
                    {
                        widest = group[i].Half;
                        index = i;
                    }
                }
                return index;
            }
            return 0;
        }

        /// <summary>Set the target of every element in one row, from the anchor outwards both ways, so the anchor stays put.</summary>
        private static void LayOut(List<SsRow> group, SsSettings settings, long firstId)
        {
            int anchor = PickAnchor(group, settings, firstId);
            group[anchor].Target = group[anchor].Start;
            for (int i = anchor + 1; i < group.Count; i++)
            {
                SsRow previous = group[i - 1], current = group[i];
                double gap, raw;
                string label;
                double spacing = RequiredSpacingMm(previous.Half, current.Half, previous.Klass, current.Klass, settings, out gap, out raw, out label);
                current.Target = previous.Target + spacing;
                current.Spacing = spacing;
                current.Gap = gap;
                current.Raw = raw;
                current.GapLabel = label;
            }
            for (int i = anchor - 1; i >= 0; i--)
            {
                SsRow following = group[i + 1], current = group[i];
                double gap, raw;
                string label;
                double spacing = RequiredSpacingMm(current.Half, following.Half, current.Klass, following.Klass, settings, out gap, out raw, out label);
                current.Target = following.Target - spacing;
                following.Spacing = spacing;
                following.Gap = gap;
                following.Raw = raw;
                following.GapLabel = label;
            }
            foreach (SsRow row in group) row.Move = row.Target - row.Start;
        }

        /// <summary>Space the rows apart vertically, bottom row held, by the widest gap any pair across them is entitled to.</summary>
        private static void LayOutRows(List<List<SsRow>> groups, SsSettings settings)
        {
            if (groups.Count < 2) return;
            List<List<SsRow>> ordered = groups.OrderBy(g => g.Min(r => r.Bottom)).ToList();
            for (int i = 1; i < ordered.Count; i++)
            {
                List<SsRow> below = ordered[i - 1], above = ordered[i];
                double gap = 0.0;
                foreach (SsRow lower in below)
                {
                    foreach (SsRow upper in above)
                    {
                        string label;
                        double value = PairGapMm(lower.Klass, upper.Klass, settings, out label);
                        if (value > gap) gap = value;
                    }
                }
                double belowTop = below.Max(r => r.Top + r.Lift);
                double aboveBottom = above.Min(r => r.Bottom);
                double wanted = RoundUp(belowTop + gap, settings.Number("round_to"));
                double lift = wanted - aboveBottom;
                foreach (SsRow row in above) row.Lift = lift;
            }
        }

        /// <summary>Space the given elements centre to centre along the axis square to the run, one row at a time, in one transaction.</summary>
        public static SsResult SpaceElements(UIDocument uidoc, List<Element> elements, SsSettings settings, StringBuilder log)
        {
            Document document = uidoc.Document;
            var result = new SsResult();
            var usable = new List<Element>();
            foreach (Element element in elements)
            {
                if (element == null) continue;
                if (LocationPoint(element) == null)
                {
                    result.Skipped.Add(Describe(element, settings) + " - no location to space from");
                    continue;
                }
                usable.Add(element);
            }
            if (usable.Count < 2)
            {
                result.Notes.Add("Two or more services are needed - " + usable.Count + " usable in the selection.");
                return result;
            }

            string axisLabel;
            XYZ axis = SpacingAxis(usable, settings, out axisLabel);
            result.AxisLabel = axisLabel;
            log.Append("axis: ").Append(axisLabel).Append(" (").Append(SsSettings.Fmt(axis.X, 3)).Append(", ").Append(SsSettings.Fmt(axis.Y, 3))
               .Append(", ").Append(SsSettings.Fmt(axis.Z, 3)).Append(")\n");

            // anything well off the dominant direction would sit across the string rather than in it
            XYZ run = DominantDirection(usable);
            double tolerance = Math.Cos(Math.Max(0.0, settings.Number("angle_tolerance_deg")) * Math.PI / 180.0);
            var kept = new List<Element>();
            foreach (Element element in usable)
            {
                XYZ direction = ElementDirection(element);
                if (direction == null || run == null)
                {
                    kept.Add(element);          // point-placed: taken as picked
                    continue;
                }
                if (Math.Abs(direction.DotProduct(run)) < tolerance)
                {
                    result.Skipped.Add(Describe(element, settings) + " - more than " + SsSettings.Fmt(settings.Number("angle_tolerance_deg")) +
                                       " degrees off the run direction");
                    continue;
                }
                kept.Add(element);
            }
            if (kept.Count < 2)
            {
                result.Notes.Add("Fewer than two services share a run direction.");
                return result;
            }

            var rows = new List<SsRow>();
            foreach (Element element in kept)
            {
                var row = new SsRow(element, settings) { Klass = GapClass(element, settings) };
                List<Solid> solids = ElementSolids(element);
                row.Half = HalfExtentMm(document, element, axis, settings, solids);
                VerticalSpanMm(document, element, settings, solids, out row.Bottom, out row.Top);
                row.Start = ToMm(LocationPoint(element).DotProduct(axis));
                if (row.Half <= 0.0) result.Notes.Add(Describe(element, settings) + " - no width could be measured; spaced on its centreline only");
                rows.Add(row);
            }

            // rows: a bank at a different level is spaced on its own
            List<List<SsRow>> groups = SplitIntoRows(rows, settings);
            result.RowCount = groups.Count;
            if (groups.Count > 1)
                result.Notes.Add("The selection sits at " + groups.Count + " levels more than " + SsSettings.Fmt(settings.Number("row_clear_mm")) +
                                 "mm apart top edge to bottom edge; each was spaced as its own row.");

            long firstId = kept[0].Id.Value;
            for (int g = 0; g < groups.Count; g++)
            {
                List<SsRow> group = groups[g];
                if (settings.Text("order") == "spatial")
                {
                    List<SsRow> sorted = group.OrderBy(r => r.Start).ToList();
                    group.Clear();
                    group.AddRange(sorted);
                }
                if (group.Count < 2)
                {
                    group[0].Target = group[0].Start;
                    continue;
                }
                LayOut(group, settings, firstId);
            }
            if (settings.Flag("space_rows")) LayOutRows(groups, settings);

            var orderedRows = groups.SelectMany(g => g).ToList();

            // what travels with each element
            bool moveRun = settings.Flag("move_run");
            int limit = (int)settings.Number("max_run_elements");
            var claimed = new HashSet<long>();
            var plan = new List<Tuple<SsRow, List<Element>>>();
            foreach (SsRow row in orderedRows)
            {
                if (!moveRun)
                {
                    plan.Add(Tuple.Create(row, new List<Element> { row.Element }));
                    row.Carried = 0;
                    continue;
                }
                bool hitLimit;
                List<Element> members = CollectRun(row.Element, limit, out hitLimit);
                if (hitLimit)
                {
                    result.Notes.Add(Describe(row.Element, settings) + " - run reaches more than " + limit + " elements; only the element itself was moved");
                    members = new List<Element> { row.Element };
                }
                var clean = new List<Element>();
                foreach (Element member in members)
                {
                    long key = member.Id.Value;
                    if (claimed.Contains(key) && key != row.Element.Id.Value) continue;
                    claimed.Add(key);
                    clean.Add(member);
                }
                plan.Add(Tuple.Create(row, clean));
                row.Carried = Math.Max(0, clean.Count - 1);
            }

            foreach (SsRow row in orderedRows)
                log.Append("row ").Append(row.Row + 1).Append(": ").Append(row.Label).Append(" | class ").Append(row.Klass).Append(" | half ")
                   .Append(SsSettings.Fmt(row.Half, 1)).Append(" | z ").Append(SsSettings.Fmt(row.Bottom, 0)).Append("..").Append(SsSettings.Fmt(row.Top, 0))
                   .Append(" | start ").Append(SsSettings.Fmt(row.Start, 1)).Append(" -> ").Append(SsSettings.Fmt(row.Target, 1)).Append(" | move ")
                   .Append(SsSettings.Fmt(row.Move, 1)).Append(" | lift ").Append(SsSettings.Fmt(row.Lift, 1)).Append(" | gap ").Append(SsSettings.Fmt(row.Gap, 0))
                   .Append(" (").Append(row.GapLabel).Append(") | carried ").Append(row.Carried).Append('\n');

            // move
            using (var transaction = new Transaction(document, "RevoBIM Service Spacing"))
            {
                try
                {
                    transaction.Start();
                    FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
                    options.SetFailuresPreprocessor(new SsWarningSwallower());
                    options.SetClearAfterRollback(true);
                    transaction.SetFailureHandlingOptions(options);

                    bool unpin = settings.Flag("unpin");
                    var repin = new List<Element>();
                    int moved = 0;
                    foreach (Tuple<SsRow, List<Element>> step in plan)
                    {
                        SsRow row = step.Item1;
                        if (Math.Abs(row.Move) < 1e-4 && Math.Abs(row.Lift) < 1e-4) continue;
                        XYZ translation = axis.Multiply(MmToFt(row.Move));
                        if (Math.Abs(row.Lift) > 1e-4) translation = translation + new XYZ(0, 0, MmToFt(row.Lift));
                        var ids = new List<ElementId>();
                        foreach (Element member in step.Item2)
                        {
                            try
                            {
                                if (member.Pinned)
                                {
                                    if (!unpin)
                                    {
                                        result.Skipped.Add(Describe(member, settings) + " - pinned");
                                        continue;
                                    }
                                    member.Pinned = false;
                                    repin.Add(member);
                                }
                            }
                            catch (Exception)
                            {
                            }
                            ids.Add(member.Id);
                        }
                        if (ids.Count == 0) continue;
                        try
                        {
                            ElementTransformUtils.MoveElements(document, ids, translation);
                            moved++;
                        }
                        catch (Exception error)
                        {
                            result.Skipped.Add(row.Label + " - Revit refused the move (" + (error.Message ?? "").Split('\n')[0] + ")");
                        }
                    }
                    foreach (Element member in repin)
                    {
                        try { member.Pinned = true; } catch (Exception) { }
                    }
                    transaction.CommitOrThrow();
                    result.Moved = moved;
                    result.Ok = true;
                }
                catch (Exception error)
                {
                    try { if (transaction.HasStarted() && transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack(); } catch (Exception) { }
                    result.Notes.Add("The run was rolled back: " + error.Message);
                    result.Ok = false;
                }
            }
            result.Rows = orderedRows;
            return result;
        }
    }
}
