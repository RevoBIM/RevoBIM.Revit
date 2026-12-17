using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.Extend3D
{
    /// <summary>Restricts picking to one class, so the target matches the sources.</summary>
    internal sealed class ExtCategoryFilter : ISelectionFilter
    {
        private readonly Type wanted;
        public ExtCategoryFilter(Type wanted) { this.wanted = wanted; }
        public bool AllowElement(Element elem) { return elem != null && wanted.IsInstanceOfType(elem); }
        public bool AllowReference(Reference reference, XYZ point) { return false; }
    }

    /// <summary>Stops Revit throwing warning dialogs mid-run.</summary>
    internal sealed class ExtSwallowWarnings : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
        {
            foreach (FailureMessageAccessor f in fa.GetFailureMessages())
                if (f.GetSeverity() == FailureSeverity.Warning) fa.DeleteWarning(f);
            return FailureProcessingResult.Continue;
        }
    }

    /// <summary>
    /// 3D Extend (port of 3D Extend.pushbutton\script.py 4.1.0). Select the runs to extend - all of one category - then click the
    /// run they should reach. Each source is trimmed to where the two centrelines cross in plan, and a branch is modelled with a
    /// bend landing on the target's centreline. Pipes get a tee, ducts a shoe or a tee, trays a direct joint or a takeoff, or are
    /// run up close and left loose; a target that stops short is joined at its open end with a bend instead.
    /// </summary>
    public sealed class ExtEngine
    {
        // Stop this far short of the target centreline. 0.0 = dead on it.
        private const double ClearanceMm = 0.0;
        // Keep a vertical tray branch's width facing the same way as the horizontal run.
        private const bool AlignSection = true;
        // Set to 90.0 if a vertical tray branch ever comes in flipped.
        private const double ExtraRotationDeg = 0.0;
        // How close a target connector has to be before a tray branch will be connected into it digitally.
        private const double ConnectSnapMm = 15.0;
        // How far past its own end the source may be stretched to reach a node.
        private const double MaxSourceExtendMm = 3000.0;

        private const double MM = 304.8;      // feet -> mm
        private const double TOL = 0.0016;    // ~0.5mm in feet

        private static readonly string[][] PWidth = { new[] { "RBS_CABLETRAY_WIDTH_PARAM" }, new[] { "Width" } };
        private static readonly string[][] PHeight = { new[] { "RBS_CABLETRAY_HEIGHT_PARAM" }, new[] { "Height" } };
        private static readonly string[][] PBend = { new[] { "RBS_CABLETRAY_BENDRADIUS_PARAM", "RBS_CURVE_BEND_RADIUS_PARAM" }, new[] { "Bend Radius" } };
        private static readonly string[][] PService = { new[] { "RBS_CTC_SERVICE_TYPE" }, new[] { "Service Type" } };
        private static readonly string[][] PWorkset = { new[] { "ELEM_PARTITION_PARAM" }, Array.Empty<string>() };
        private static readonly string[][] PDiameter = { new[] { "RBS_PIPE_DIAMETER_PARAM" }, new[] { "Diameter" } };
        private static readonly string[][] PPipeSystem = { new[] { "RBS_PIPING_SYSTEM_TYPE_PARAM" }, new[] { "System Type" } };
        private static readonly string[][] PDuctWidth = { new[] { "RBS_CURVE_WIDTH_PARAM" }, new[] { "Width" } };
        private static readonly string[][] PDuctHeight = { new[] { "RBS_CURVE_HEIGHT_PARAM" }, new[] { "Height" } };
        private static readonly string[][] PDuctDiameter = { new[] { "RBS_CURVE_DIAMETER_PARAM" }, new[] { "Diameter" } };
        private static readonly string[][] PDuctSystem = { new[] { "RBS_DUCT_SYSTEM_TYPE_PARAM" }, new[] { "System Type" } };

        private readonly Document doc;
        private readonly UIDocument uidoc;
        private readonly StringBuilder log = new StringBuilder();

        public ExtEngine(UIDocument uidoc)
        {
            this.uidoc = uidoc;
            doc = uidoc.Document;
        }

        private void Log(string line) { log.Append(line).Append('\n'); }

        private static string F0(double v) { return v.ToString("0", CultureInfo.InvariantCulture); }
        private static string F1(double v) { return v.ToString("0.0", CultureInfo.InvariantCulture); }
        private static string F2(double v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
        private static string G(double v) { return ExtSettings.G(v); }

        // ------------------------------------------------------------------ utilities

        private static Parameter GetParam(Element elem, string[][] spec)
        {
            foreach (string name in spec[0])
            {
                BuiltInParameter bip;
                if (!Enum.TryParse(name, out bip)) continue;
                Parameter p = null;
                try { p = elem.get_Parameter(bip); } catch (Exception) { }
                if (p != null) return p;
            }
            foreach (string name in spec[1])
            {
                Parameter p = elem.LookupParameter(name);
                if (p != null) return p;
            }
            return null;
        }

        private static double SizeOf(Element elem)
        {
            if (elem is CableTray) return ReadDouble(elem, PWidth, 0.0);
            if (elem is Duct)
            {
                double width = ReadDouble(elem, PDuctWidth, 0.0);
                return width > 0.0 ? width : ReadDouble(elem, PDuctDiameter, 0.0);
            }
            return ReadDouble(elem, PDiameter, 0.0);
        }

        private static ElementId SystemTypeId(Element elem, string[][] spec)
        {
            Parameter param = GetParam(elem, spec);
            if (param != null)
            {
                try { return param.AsElementId(); } catch (Exception) { }
            }
            return ElementId.InvalidElementId;
        }

        /// <summary>Split a pipe or duct at a point, returning the new element's id.</summary>
        private ElementId BreakCurve(Element elem, XYZ point)
        {
            if (elem is Duct) return MechanicalUtils.BreakCurve(doc, elem.Id, point);
            return PlumbingUtils.BreakCurve(doc, elem.Id, point);
        }

        private static double ReadDouble(Element elem, string[][] spec, double fallback = 0.0)
        {
            Parameter p = GetParam(elem, spec);
            if (p != null && p.HasValue)
            {
                try { return p.AsDouble(); } catch (Exception) { return fallback; }
            }
            return fallback;
        }

        private static string ReadString(Element elem, string[][] spec)
        {
            Parameter p = GetParam(elem, spec);
            if (p != null && p.HasValue)
            {
                try { return p.AsString(); } catch (Exception) { return null; }
            }
            return null;
        }

        private static void WriteDouble(Element elem, string[][] spec, double value)
        {
            Parameter p = GetParam(elem, spec);
            if (p != null && !p.IsReadOnly)
            {
                try { p.Set(value); } catch (Exception) { }
            }
        }

        private static void WriteString(Element elem, string[][] spec, string value)
        {
            if (value == null) return;
            Parameter p = GetParam(elem, spec);
            if (p != null && !p.IsReadOnly)
            {
                try { p.Set(value); } catch (Exception) { }
            }
        }

        private static void CopyWorkset(Element source, Element target)
        {
            Parameter sp = GetParam(source, PWorkset), tp = GetParam(target, PWorkset);
            if (sp != null && tp != null && !tp.IsReadOnly)
            {
                try { tp.Set(sp.AsInteger()); } catch (Exception) { }
            }
        }

        private static Curve CurveOf(Element elem)
        {
            if (elem == null) return null;
            var loc = elem.Location as LocationCurve;
            return loc == null ? null : loc.Curve;
        }

        private static IEnumerable<Connector> Connectors(Element elem)
        {
            ConnectorManager cm = null;
            try { cm = (elem as MEPCurve)?.ConnectorManager; } catch (Exception) { }
            if (cm == null) yield break;
            foreach (Connector c in cm.Connectors) yield return c;
        }

        private static Connector ConnectorAt(Element elem, XYZ point, double? limit = null)
        {
            Connector best = null;
            double bestDist = 1.0e9;
            List<Connector> all;
            try { all = Connectors(elem).ToList(); } catch (Exception) { return null; }
            foreach (Connector con in all)
            {
                double d;
                try { d = con.Origin.DistanceTo(point); } catch (Exception) { continue; }
                if (d < bestDist)
                {
                    bestDist = d;
                    best = con;
                }
            }
            if (limit != null && bestDist > limit.Value) return null;
            return best;
        }

        /// <summary>Where the two centrelines cross in plan: x, y and the fractions along each curve (may sit outside 0-1). Null if parallel.</summary>
        private static double[] PlanIntersection(Curve src, Curve tgt)
        {
            XYZ a0 = src.GetEndPoint(0), a1 = src.GetEndPoint(1), b0 = tgt.GetEndPoint(0), b1 = tgt.GetEndPoint(1);
            double dax = a1.X - a0.X, day = a1.Y - a0.Y, dbx = b1.X - b0.X, dby = b1.Y - b0.Y;
            double denom = dax * dby - day * dbx;
            if (Math.Abs(denom) < 1.0e-9) return null;
            double wx = b0.X - a0.X, wy = b0.Y - a0.Y;
            double tSrc = (wx * dby - wy * dbx) / denom;
            double sTgt = (wx * day - wy * dax) / denom;
            return new[] { a0.X + tSrc * dax, a0.Y + tSrc * day, tSrc, sTgt };
        }

        private void AlignVerticalSection(Element branch, XYZ wantDir, XYZ point)
        {
            Connector con = ConnectorAt(branch, point);
            if (con == null) return;
            XYZ basis;
            try { basis = con.CoordinateSystem.BasisX; } catch (Exception) { return; }
            var flat = new XYZ(basis.X, basis.Y, 0.0);
            if (flat.GetLength() < 1.0e-6) return;
            flat = flat.Normalize();
            double angle = flat.AngleOnPlaneTo(wantDir, XYZ.BasisZ);
            while (angle > Math.PI / 2.0) angle -= Math.PI;
            while (angle < -Math.PI / 2.0) angle += Math.PI;
            angle += ExtraRotationDeg * Math.PI / 180.0;
            if (Math.Abs(angle) < 1.0e-6) return;
            Line axis = Line.CreateBound(point, new XYZ(point.X, point.Y, point.Z + 1.0));
            try { ElementTransformUtils.RotateElement(doc, branch.Id, axis, angle); } catch (Exception) { }
        }

        // ------------------------------------------------------------------ branch making

        /// <summary>Create the sloped or vertical run, matching the source element.</summary>
        private Element MakeBranch(Element source, XYZ start, XYZ end)
        {
            ElementId levelId = ElementId.InvalidElementId;
            try
            {
                Level level = (source as MEPCurve)?.ReferenceLevel;
                if (level != null) levelId = level.Id;
            }
            catch (Exception)
            {
            }
            if (levelId == ElementId.InvalidElementId)
            {
                try { levelId = doc.ActiveView.GenLevel.Id; } catch (Exception) { }
            }

            Element branch;
            if (source is CableTray)
            {
                branch = CableTray.Create(doc, source.GetTypeId(), start, end, levelId);
                doc.Regenerate();
                double width = ReadDouble(source, PWidth), height = ReadDouble(source, PHeight), bend = ReadDouble(source, PBend);
                if (width > 0.0) WriteDouble(branch, PWidth, width);
                if (height > 0.0) WriteDouble(branch, PHeight, height);
                if (bend > 0.0) WriteDouble(branch, PBend, bend);
                WriteString(branch, PService, ReadString(source, PService));
            }
            else if (source is Duct)
            {
                branch = Duct.Create(doc, SystemTypeId(source, PDuctSystem), source.GetTypeId(), levelId, start, end);
                doc.Regenerate();
                double width = ReadDouble(source, PDuctWidth), height = ReadDouble(source, PDuctHeight), dia = ReadDouble(source, PDuctDiameter);
                if (width > 0.0 && height > 0.0)
                {
                    WriteDouble(branch, PDuctWidth, width);
                    WriteDouble(branch, PDuctHeight, height);
                }
                else if (dia > 0.0) WriteDouble(branch, PDuctDiameter, dia);
            }
            else
            {
                branch = Pipe.Create(doc, SystemTypeId(source, PPipeSystem), source.GetTypeId(), levelId, start, end);
                doc.Regenerate();
                double dia = ReadDouble(source, PDiameter);
                if (dia > 0.0) WriteDouble(branch, PDiameter, dia);
            }
            CopyWorkset(source, branch);
            doc.Regenerate();
            return branch;
        }

        /// <summary>Which of the target's segments contains this point (a tee leaves two pieces behind).</summary>
        private static Element SegmentHolding(List<Element> segments, XYZ point)
        {
            Element best = null;
            double bestDist = 1.0e9;
            foreach (Element seg in segments)
            {
                Curve curve = CurveOf(seg);
                if (curve == null) continue;
                IntersectionResult result;
                try { result = curve.Project(point); } catch (Exception) { continue; }
                if (result == null) continue;
                if (result.Distance < bestDist)
                {
                    bestDist = result.Distance;
                    best = seg;
                }
            }
            if (best == null || bestDist > 10.0 / MM) return null;
            return best;
        }

        /// <summary>Break the right target segment and drop a tee in (pipes and ducts). Adds the new half to segments.</summary>
        private bool PlaceTee(List<Element> segments, Element branch, XYZ point, List<string> notes)
        {
            Element host = SegmentHolding(segments, point);
            if (host == null)
            {
                notes.Add("no target segment found at the crossing point - an earlier tee may have consumed it");
                return false;
            }
            Curve hostCurve = CurveOf(host);
            if (hostCurve != null)
            {
                double gap = Math.Min(hostCurve.GetEndPoint(0).DistanceTo(point), hostCurve.GetEndPoint(1).DistanceTo(point));
                if (gap < TOL)
                {
                    notes.Add("the crossing point lands on the very end of the target, too close to break for a tee");
                    return false;
                }
            }
            ElementId newId;
            try { newId = BreakCurve(host, point); }
            catch (Exception err)
            {
                notes.Add("could not break the target for a tee (" + err.Message + ")");
                return false;
            }
            doc.Regenerate();
            Element otherHalf = doc.GetElement(newId);
            if (otherHalf == null)
            {
                notes.Add("breaking the target did not produce a second element");
                return false;
            }
            Connector mainA = ConnectorAt(host, point), mainB = ConnectorAt(otherHalf, point), cBranch = ConnectorAt(branch, point);
            if (mainA == null || mainB == null || cBranch == null)
            {
                notes.Add("tee not placed, connectors not found at the break");
                return false;
            }
            try { if (mainA.IsConnectedTo(mainB)) mainA.DisconnectFrom(mainB); } catch (Exception) { }
            try
            {
                doc.Create.NewTeeFitting(mainA, mainB, cBranch);
                doc.Regenerate();
            }
            catch (Exception err)
            {
                notes.Add("tee not placed (" + err.Message + ")");
                return false;
            }
            segments.Add(otherHalf);
            return true;
        }

        /// <summary>Tap the branch into the main duct with a shoe from the duct type's Tap routing preference; the main is left whole.</summary>
        private bool PlaceTakeoff(List<Element> segments, Element target, Element branch, XYZ point, List<string> notes)
        {
            Element host = SegmentHolding(segments, point) ?? target;
            Connector con = ConnectorAt(branch, point);
            if (con == null)
            {
                notes.Add("branch connector not found for the shoe");
                return false;
            }
            try
            {
                if (con.IsConnected)
                {
                    notes.Add("branch end is already connected, no shoe placed");
                    return false;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                doc.Create.NewTakeoffFitting(con, (MEPCurve)host);
                doc.Regenerate();
                return true;
            }
            catch (Exception err)
            {
                notes.Add("shoe not placed - check the duct type has a tap in its routing preferences (" + err.Message + ")");
                return false;
            }
        }

        /// <summary>The unconnected end of elem nearest a point - its open node.</summary>
        private static Connector FreeConnector(Element elem, XYZ nearPoint)
        {
            Connector best = null;
            double bestDist = 1.0e9;
            try
            {
                foreach (Connector con in Connectors(elem))
                {
                    double distance;
                    try
                    {
                        if (con.IsConnected) continue;
                        distance = con.Origin.DistanceTo(nearPoint);
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (distance < bestDist)
                    {
                        bestDist = distance;
                        best = con;
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }
            return best;
        }

        /// <summary>
        /// Where on the source the bend goes so the branch reaches node at the angle asked for: a bisection between the far end
        /// and the point of closest approach. Point is null (with the reason) when the angle cannot be met.
        /// </summary>
        private static XYZ BendForNode(XYZ other, XYZ runDir, double planLen, double zSrc, double gradient, XYZ node, double angleDeg, out string why)
        {
            why = null;
            double reach = planLen + MaxSourceExtendMm / MM;
            Func<double, XYZ> pointAt = t => new XYZ(other.X - runDir.X * t, other.Y - runDir.Y * t, zSrc + gradient * (planLen - t));
            Func<double, double> angleAt = t =>
            {
                XYZ spot = pointAt(t);
                double flat = Math.Sqrt(Math.Pow(spot.X - node.X, 2) + Math.Pow(spot.Y - node.Y, 2));
                double drop = Math.Abs(spot.Z - node.Z);
                if (flat < 1.0e-9) return 90.0;
                return Math.Atan2(drop, flat) * 180.0 / Math.PI;
            };

            // plan distance along the source at which it passes closest to the node
            double closest = (node.X - other.X) * -runDir.X + (node.Y - other.Y) * -runDir.Y;
            closest = Math.Max(0.0, Math.Min(reach, closest));

            double low = 0.0, high = closest;
            if (angleAt(high) < angleDeg - 0.01)
            {
                why = "the node is too far out for a " + G(angleDeg) + " deg branch - the steepest this source can reach it at is " + F0(angleAt(high)) + " deg";
                return null;
            }
            if (angleAt(low) > angleDeg + 0.01)
            {
                why = "the node sits too close under the source for a " + G(angleDeg) + " deg branch - it would need at least " + F0(angleAt(low)) + " deg";
                return null;
            }
            for (int i = 0; i < 80; i++)
            {
                double mid = (low + high) / 2.0;
                if (angleAt(mid) < angleDeg) low = mid;
                else high = mid;
            }
            return pointAt((low + high) / 2.0);
        }

        /// <summary>Join the branch onto the target's open end: an elbow, or a straight connection if the two line up.</summary>
        private bool JoinAtNode(Element target, Element branch, XYZ point, List<string> notes)
        {
            Connector targetCon = ConnectorAt(target, point, 50.0 / MM), branchCon = ConnectorAt(branch, point);
            if (targetCon == null || branchCon == null)
            {
                notes.Add("could not find the connectors at the node");
                return false;
            }
            try
            {
                doc.Create.NewElbowFitting(targetCon, branchCon);
                doc.Regenerate();
                return true;
            }
            catch (Exception)
            {
            }
            try
            {
                branchCon.ConnectTo(targetCon);
                doc.Regenerate();
                return true;
            }
            catch (Exception err)
            {
                notes.Add("could not join at the node - no bend placed and Revit refused a straight connection (" + err.Message + ")");
                return false;
            }
        }

        /// <summary>
        /// Join a tray branch onto the target, leaving the target whole: 1. a free end - connect directly; 2. mid-run - a takeoff
        /// from the tray type's routing preferences; 3. neither - trim the branch just short of the main tray and leave it loose.
        /// </summary>
        private bool ConnectTray(List<Element> segments, Element target, Element branch, XYZ point, List<string> notes)
        {
            double snap = ConnectSnapMm / MM;
            if (ConnectorAt(branch, point) == null)
            {
                notes.Add("branch connector not found");
                return false;
            }
            Element host = SegmentHolding(segments, point) ?? target;

            // 1. landing on an open end
            Connector endCon = null;
            double endDist = 1.0e9;
            try
            {
                foreach (Connector con in Connectors(host))
                {
                    double distance;
                    try
                    {
                        if (con.IsConnected) continue;
                        distance = con.Origin.DistanceTo(point);
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (distance < endDist)
                    {
                        endDist = distance;
                        endCon = con;
                    }
                }
            }
            catch (Exception)
            {
            }
            if (endCon != null && endDist <= snap)
            {
                try
                {
                    Curve line = ((LocationCurve)branch.Location).Curve;
                    XYZ far = line.GetEndPoint(0);
                    if (far.DistanceTo(point) < line.GetEndPoint(1).DistanceTo(point)) far = line.GetEndPoint(1);
                    ((LocationCurve)branch.Location).Curve = Line.CreateBound(far, endCon.Origin);
                    doc.Regenerate();
                    ConnectorAt(branch, endCon.Origin).ConnectTo(endCon);
                    doc.Regenerate();
                    return true;
                }
                catch (Exception err)
                {
                    notes.Add("connection at the tray end refused by Revit (" + err.Message + ")");
                    return false;
                }
            }

            // 2. tap into the run, main tray left whole
            try
            {
                doc.Create.NewTakeoffFitting(ConnectorAt(branch, point), (MEPCurve)host);
                doc.Regenerate();
                return true;
            }
            catch (Exception)
            {
            }

            // 3. stop the branch just short of the main tray
            if (TrimClearOf(host, branch, point, notes))
                notes.Add("branch could not be connected without cutting the main tray, so it was run up close to it and left loose - " +
                          "add a tee or takeoff to the tray type to have it connect");
            return false;
        }

        /// <summary>Pull the branch back so it stops at the face of the main tray rather than running through it.</summary>
        private bool TrimClearOf(Element host, Element branch, XYZ point, List<string> notes)
        {
            double clear = 0.0;
            double height = ReadDouble(host, PHeight);
            if (height > 0.0) clear = height / 2.0;
            if (clear <= 0.0) return true;
            try
            {
                Curve line = ((LocationCurve)branch.Location).Curve;
                XYZ a = line.GetEndPoint(0), b = line.GetEndPoint(1);
                XYZ far = a.DistanceTo(point) > b.DistanceTo(point) ? a : b;
                XYZ direction = point - far;
                double length = direction.GetLength();
                if (length <= clear + TOL) return true;
                direction = direction.Normalize();
                var stop = new XYZ(point.X - direction.X * clear, point.Y - direction.Y * clear, point.Z - direction.Z * clear);
                ((LocationCurve)branch.Location).Curve = Line.CreateBound(far, stop);
                doc.Regenerate();
                return true;
            }
            catch (Exception err)
            {
                notes.Add("could not trim the branch clear of the main tray (" + err.Message + ")");
                return false;
            }
        }

        // ------------------------------------------------------------------ worker

        /// <summary>
        /// Run source onto the target. targetCurve is the target's ORIGINAL centreline, captured before any tees were placed, so the
        /// geometry stays consistent across a whole selection.
        /// </summary>
        private bool BuildExtend(Element source, Element target, Curve targetCurve, List<Element> segments, double angleDeg, bool trayConnect,
                                 bool ductTap, out string message)
        {
            if (source == null) { message = "Missing element."; return false; }
            if (source.Id == target.Id) { message = "Source and target are the same element."; return false; }

            bool isTray = source is CableTray, isDuct = source is Duct;
            Curve cSrc = CurveOf(source);
            if (cSrc == null || targetCurve == null) { message = "One of the elements has no location line."; return false; }

            double[] hit = PlanIntersection(cSrc, targetCurve);
            if (hit == null) { message = "Runs parallel to the target in plan, no crossing point."; return false; }
            double ix = hit[0], iy = hit[1], tSrc = hit[2], sTgt = hit[3];

            XYZ p0 = cSrc.GetEndPoint(0), p1 = cSrc.GetEndPoint(1), b0 = targetCurve.GetEndPoint(0), b1 = targetCurve.GetEndPoint(1);

            // keep the far end, move the near end towards the crossing
            XYZ pick = tSrc <= 0.5 ? p0 : p1, other = tSrc <= 0.5 ? p1 : p0;
            double zSrc = p0.Z + tSrc * (p1.Z - p0.Z);
            double zTgt = b0.Z + sTgt * (b1.Z - b0.Z);

            // crossing point lands beyond the ends of the target
            bool targetShort = sTgt < -0.001 || sTgt > 1.001;
            double clearance = ClearanceMm / MM;

            var planRun = new XYZ(other.X - ix, other.Y - iy, 0.0);
            double planLen = planRun.GetLength();
            if (planLen < 1.0e-6) { message = "Source element has no length in plan."; return false; }
            XYZ runDir = planRun.Normalize();
            double gradient = (other.Z - zSrc) / planLen;

            double extended = 0.0, skew;
            XYZ landing, bendPoint;
            if (targetShort)
            {
                // the crossing sits off the end of the target: the branch goes to the target's nearest open end, and the bend is placed
                // wherever on the source gives the angle asked for
                Connector node = FreeConnector(target, pick);
                if (node == null)
                {
                    message = "the crossing point is off the end of the target, and the target has no free end to connect to";
                    return false;
                }
                landing = node.Origin;
                string why;
                bendPoint = BendForNode(other, runDir, planLen, zSrc, gradient, landing, angleDeg, out why);
                if (bendPoint == null) { message = why; return false; }
                double reached = Math.Sqrt(Math.Pow(bendPoint.X - other.X, 2) + Math.Pow(bendPoint.Y - other.Y, 2));
                extended = Math.Max(0.0, reached - planLen);
                // how far the node sits off to the side of the source's own line (a compound angle most fittings will not take)
                skew = Math.Abs((landing.X - other.X) * -runDir.Y + (landing.Y - other.Y) * runDir.X);
            }
            else
            {
                skew = 0.0;
                double zEnd;
                if (zTgt > zSrc + TOL) zEnd = zTgt - clearance;
                else if (zTgt < zSrc - TOL) zEnd = zTgt + clearance;
                else { message = "Both elements are at the same height."; return false; }
                landing = new XYZ(ix, iy, zEnd);

                // for anything shallower than vertical the bend sits back along the source; a sloped source changes the drop the
                // branch has to make, so the two are solved together
                double setback;
                if (angleDeg >= 89.999) setback = 0.0;
                else
                {
                    double tanA = Math.Tan(angleDeg * Math.PI / 180.0);
                    double drop = Math.Abs(zEnd - zSrc);
                    double denom = zEnd < zSrc ? tanA - gradient : tanA + gradient;
                    if (denom <= 1.0e-9)
                    {
                        message = "the source slopes too steeply for a " + G(angleDeg) + " deg branch - raise the angle in Settings.";
                        return false;
                    }
                    setback = drop / denom;
                }
                if (setback >= planLen)
                {
                    message = "the source is not long enough for a " + G(angleDeg) + " deg branch - the bend would sit " +
                              F0((setback - planLen) * MM) + "mm past its far end. Use a steeper angle.";
                    return false;
                }
                bendPoint = new XYZ(ix + runDir.X * setback, iy + runDir.Y * setback, zSrc + gradient * setback);
            }

            double rise = Math.Abs(landing.Z - bendPoint.Z);
            string direction = landing.Z < bendPoint.Z ? "down" : "up";
            if (rise < TOL) { message = "No vertical distance between the elements."; return false; }

            // sizes and the room the bend needs
            double size = SizeOf(source), bendR;
            if (isTray)
            {
                bendR = ReadDouble(source, PBend);
                if (bendR <= 0.0) bendR = size > 0.0 ? size : 100.0 / MM;
            }
            else bendR = size > 0.0 ? size : 50.0 / MM;
            double needed = bendR + size / 2.0;

            var notes = new List<string>();
            if (skew > 5.0 / MM)
                notes.Add("the node sits " + F0(skew * MM) + "mm off the side of the source, so the bend is a compound angle and may not place");
            double branchLen = bendPoint.DistanceTo(landing);
            if (branchLen < needed) notes.Add("the branch is only " + F0(branchLen * MM) + "mm long, the bend needs about " + F0(needed * MM) + "mm");
            double keptLength = other.DistanceTo(bendPoint);
            if (keptLength < needed)
                notes.Add("source would be only " + F0(keptLength * MM) + "mm long at the bend, which needs about " + F0(needed * MM) + "mm");

            // is the end we need to move free?
            Connector srcCon = ConnectorAt(source, pick);
            if (srcCon == null) { message = "No connector found on the source element."; return false; }
            try
            {
                if (srcCon.IsConnected) { message = "The end that needs moving is already connected."; return false; }
            }
            catch (Exception)
            {
            }

            var run = new XYZ(other.X - bendPoint.X, other.Y - bendPoint.Y, 0.0);
            XYZ wantDir = run.GetLength() < 1.0e-6 ? XYZ.BasisY : run.Normalize().CrossProduct(XYZ.BasisZ).Normalize();

            // the turn the elbow actually has to make
            double bendAngle = 90.0;
            try
            {
                XYZ incoming = (bendPoint - other).Normalize(), outgoing = (landing - bendPoint).Normalize();
                bendAngle = incoming.AngleTo(outgoing) * 180.0 / Math.PI;
            }
            catch (Exception)
            {
            }
            string notesSlope = Math.Abs(gradient) > 1.0e-6
                ? "source slopes " + F2(Math.Abs(gradient)) + " in 1, so the bend works out at " + F1(bendAngle) + " deg"
                : null;

            Log("  " + Describe(source) + ": crossing " + (targetShort ? "off the end of the target (node)" : "on the target") + ", run " + direction +
                " " + F0(rise * MM) + "mm, bend at " + F0(bendPoint.X * MM) + "," + F0(bendPoint.Y * MM) + "," + F0(bendPoint.Z * MM) + "mm, elbow " +
                F1(bendAngle) + " deg, gradient " + F2(gradient));

            // build
            bool bendOk = false, joined = false;
            using (var t = new Transaction(doc, "3D Extend"))
            {
                FailureHandlingOptions opts = t.GetFailureHandlingOptions();
                opts.SetFailuresPreprocessor(new ExtSwallowWarnings());
                opts.SetClearAfterRollback(true);
                t.SetFailureHandlingOptions(opts);
                t.Start();
                try
                {
                    if (pick.DistanceTo(bendPoint) > TOL)
                    {
                        try
                        {
                            ((LocationCurve)source.Location).Curve = Line.CreateBound(other, bendPoint);
                            doc.Regenerate();
                        }
                        catch (Exception trimErr)
                        {
                            t.RollBack();
                            message = "Could not trim the source to the bend point: " + trimErr.Message;
                            return false;
                        }
                    }

                    Element branch = MakeBranch(source, bendPoint, landing);
                    if (AlignSection && isTray && angleDeg >= 89.999)
                    {
                        AlignVerticalSection(branch, wantDir, bendPoint);
                        doc.Regenerate();
                    }

                    // the bend, in its own sub transaction so a failure here does not throw away the branch
                    using (var st = new SubTransaction(doc))
                    {
                        st.Start();
                        try
                        {
                            Connector a = ConnectorAt(source, bendPoint), b = ConnectorAt(branch, bendPoint);
                            if (a != null && b != null)
                            {
                                doc.Create.NewElbowFitting(a, b);
                                doc.Regenerate();
                                bendOk = true;
                                st.Commit();
                            }
                            else
                            {
                                st.RollBack();
                                notes.Add("bend not placed, connectors not found");
                            }
                        }
                        catch (Exception bendErr)
                        {
                            if (st.GetStatus() == TransactionStatus.Started) st.RollBack();
                            notes.Add("bend not placed (" + bendErr.Message + ")");
                        }
                    }

                    // the landing end
                    using (var st2 = new SubTransaction(doc))
                    {
                        st2.Start();
                        bool keep = false;
                        string how = "none";
                        try
                        {
                            if (targetShort)
                            {
                                if (!isTray || trayConnect)
                                {
                                    how = "bend at the node";
                                    joined = JoinAtNode(target, branch, landing, notes);
                                }
                            }
                            else if (isDuct && ductTap)
                            {
                                how = "shoe";
                                joined = PlaceTakeoff(segments, target, branch, landing, notes);
                            }
                            else if (!isTray)
                            {
                                how = "tee";
                                joined = PlaceTee(segments, branch, landing, notes);
                            }
                            else if (trayConnect)
                            {
                                how = "tray connect";
                                joined = ConnectTray(segments, target, branch, landing, notes);
                                // a trim clear of the main tray is wanted either way, so its work is kept
                                keep = true;
                            }
                            if (joined || keep) st2.Commit();
                            else st2.RollBack();
                        }
                        catch (Exception joinErr)
                        {
                            if (st2.GetStatus() == TransactionStatus.Started) st2.RollBack();
                            notes.Add("connection not made (" + joinErr.Message + ")");
                        }
                        Log("    branch " + branch.Id.Value + ", bend " + (bendOk ? "placed" : "NOT placed") + ", landing: " + how + " -> " + (joined ? "joined" : "not joined"));
                    }
                    t.Commit();
                }
                catch (Exception err)
                {
                    try { if (t.GetStatus() == TransactionStatus.Started) t.RollBack(); } catch (Exception) { }
                    message = "Could not model the branch: " + err.Message;
                    return false;
                }
            }

            if (extended > TOL) notes.Add("source stretched " + F0(extended * MM) + "mm past its own end to reach the node");

            if (bendOk && notes.Count == 0)
            {
                message = "Ran " + direction + " " + F0(rise * MM) + "mm at " + F0(angleDeg) + " deg.";
                return true;
            }
            string msg = "Ran " + direction + " " + F0(rise * MM) + "mm at " + F0(angleDeg) + " deg";
            if (notesSlope != null && !bendOk) notes.Add(notesSlope);
            if (notes.Count > 0) msg += " - " + string.Join("; ", notes);
            message = msg;
            return false;
        }

        private static string Describe(Element e)
        {
            string kind = e is CableTray ? "tray" : e is Duct ? "duct" : e is Pipe ? "pipe" : "element";
            return kind + " " + e.Id.Value;
        }

        // ------------------------------------------------------------------ selection

        private static readonly Tuple<string, Type>[] Kinds =
        {
            Tuple.Create("cable tray", typeof(CableTray)), Tuple.Create("pipe", typeof(Pipe)), Tuple.Create("duct", typeof(Duct)),
        };

        private void ClearSelection()
        {
            try { uidoc.Selection.SetElementIds(new List<ElementId>()); } catch (Exception) { }
        }

        /// <summary>Work along the target so the tees go in in a predictable order.</summary>
        private static List<Element> OrderAlong(List<Element> sources, Curve targetCurve)
        {
            XYZ origin = targetCurve.GetEndPoint(0);
            XYZ direction = targetCurve.GetEndPoint(1) - origin;
            Func<Element, double> key = elem =>
            {
                Curve curve = CurveOf(elem);
                if (curve == null) return 0.0;
                XYZ mid = (curve.GetEndPoint(0) + curve.GetEndPoint(1)) / 2.0;
                return (mid - origin).DotProduct(direction);
            };
            try { return sources.OrderBy(key).ToList(); } catch (Exception) { return sources; }
        }

        // ------------------------------------------------------------------ main

        public void Run()
        {
            ExtValues settings = ExtSettings.Read();
            Log("3D Extend v" + ExtSettings.Version + " | " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            Log(RevoBuild.Info());
            Log("settings: " + settings.Describe() + " (" + ExtSettings.SettingsFile() + ")");
            Log("model: " + doc.Title + " | view: " + doc.ActiveView.Name);
            string title = "3D Extend  v" + ExtSettings.Version;
            try
            {
                var groups = Kinds.Select(k => Tuple.Create(k.Item1, k.Item2, new List<Element>())).ToList();
                ICollection<ElementId> ids;
                try { ids = uidoc.Selection.GetElementIds(); } catch (Exception) { ids = new List<ElementId>(); }
                foreach (ElementId eid in ids)
                {
                    Element el = doc.GetElement(eid);
                    foreach (var g in groups)
                    {
                        if (g.Item2.IsInstanceOfType(el))
                        {
                            g.Item3.Add(el);
                            break;
                        }
                    }
                }
                var filled = groups.Where(g => g.Item3.Count > 0).ToList();
                Log("selection: " + ids.Count + " element(s); " + string.Join(", ", groups.Select(g => g.Item3.Count + " " + g.Item1)));

                if (filled.Count > 1)
                {
                    Warn(title, string.Join(" and ", filled.Select(g => g.Item1 + "s")) + " are all selected.\n\n" +
                                "Select one category to work with, then run 3D Extend again.");
                    return;
                }
                if (filled.Count == 0)
                {
                    Warn(title, "Nothing to extend.\n\nSelect the cable trays, pipes or ducts you want to extend, then run 3D Extend and pick the run you want them to reach.");
                    return;
                }

                string label = filled[0].Item1;
                Type wanted = filled[0].Item2;
                List<Element> sources = filled[0].Item3;
                double angleDeg = wanted == typeof(CableTray) ? settings.TrayAngle : wanted == typeof(Pipe) ? settings.PipeAngle : settings.DuctAngle;

                ClearSelection();
                Element target;
                try
                {
                    Reference reference = uidoc.Selection.PickObject(ObjectType.Element, new ExtCategoryFilter(wanted),
                        sources.Count + " " + label + "(s) selected - now pick the " + label + " to extend them onto.");
                    target = doc.GetElement(reference.ElementId);
                }
                catch (Exception)
                {
                    Log("pick: cancelled");
                    return;
                }

                // capture the target's centreline BEFORE anything is broken: each tee splits the target in two
                Curve original = CurveOf(target);
                if (original == null) return;
                Curve targetCurve = Line.CreateBound(original.GetEndPoint(0), original.GetEndPoint(1));
                Log("target: " + Describe(target) + ", angle " + G(angleDeg) + " deg");

                // every piece the target gets broken into, so each source can find the piece its own crossing falls on
                var segments = new List<Element> { target };
                bool ductTap = settings.DuctFitting != "tee";

                var skipped = new List<string>();
                int made = 0;
                foreach (Element src in OrderAlong(sources, targetCurve))
                {
                    bool ok;
                    string message;
                    try
                    {
                        ok = BuildExtend(src, target, targetCurve, segments, angleDeg, settings.TrayConnect, ductTap, out message);
                    }
                    catch (Exception err)
                    {
                        ok = false;
                        message = "Unexpected error: " + err.Message;
                        Log("    " + err);
                    }
                    Log("  " + Describe(src) + ": " + (ok ? "ok" : "needs a look") + " | " + message);
                    if (ok) made++;
                    else skipped.Add("Id " + src.Id.Value + ": " + message);
                }
                ClearSelection();
                Log("result: " + made + " branch(es) modelled at " + G(angleDeg) + " deg, " + skipped.Count + " skipped");

                // nothing is reported on completion unless Settings asks for it
                if (settings.ShowReport)
                {
                    var td = new TaskDialog("RevoBIM PY - 3D Extend  v" + ExtSettings.Version)
                    {
                        MainInstruction = made + " modelled at " + G(angleDeg) + " deg, " + skipped.Count + " needing a look.",
                    };
                    var body = new List<string> { "Settings read from:\n" + ExtSettings.SettingsFile() };
                    body.AddRange(skipped.Take(12));
                    td.MainContent = string.Join("\n\n", body);
                    td.Show();
                }
            }
            finally
            {
                SaveLog();
            }
        }

        private static void Warn(string title, string text)
        {
            var td = new TaskDialog(title) { MainInstruction = text, MainIcon = TaskDialogIcon.TaskDialogIconWarning };
            td.Show();
        }

        private void SaveLog()
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(ExtSettings.DebugPath(), log.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
