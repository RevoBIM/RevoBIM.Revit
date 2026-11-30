using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;

namespace RevoBIM.Tools.SystemOffset
{
    /// <summary>What two clicks mean, before anything is decided (analyse): the cuts, the room, the default distance and the directions.</summary>
    public sealed class SoAnalysis
    {
        public bool Ok;
        public string Reason = "";
        public List<string> Notes = new List<string>();
        public string Mode = SoModel.ModeJog;
        public int Bends = 2;
        public long ElementId;
        public string Kind = "";
        public Element Element;
        public XYZ Axis, Start, CutA, CutB;
        public double SpanMm, LengthMm, WidthMm, AngleDeg = 45.0, DefaultDistanceMm;
        public double? MaxDistanceMm;
        public Dictionary<string, XYZ> Vectors = new Dictionary<string, XYZ>();
        public List<string> DirectionKeys = new List<string>();
        public List<Tuple<Element, XYZ>> Bank = new List<Tuple<Element, XYZ>>();
    }

    /// <summary>Deletes warnings raised inside the transaction, and counts them.</summary>
    public sealed class SoWarningSwallower : IFailuresPreprocessor
    {
        public readonly List<string> Seen = new List<string>();

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            try
            {
                foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
                {
                    try { Seen.Add(failure.GetDescriptionText()); } catch (Exception) { }
                    try { accessor.DeleteWarning(failure); } catch (Exception) { }
                }
            }
            catch (Exception)
            {
            }
            return FailureProcessingResult.Continue;
        }
    }

    /// <summary>
    /// System Offset - reading and rewriting the model (port of so_model.py 5.5.0): categories, geometry, the four directions,
    /// connectors, splitting a run (which half is which is measured, never assumed), copying legs, elbows, and the jog / break
    /// builders inside one TransactionGroup.
    /// </summary>
    public static class SoModel
    {
        public const string ModeJog = "jog";
        public const string ModeBreak = "break";

        /// <summary>Revit shortens the two pieces either side of a bend, so each elbow needs the model caught up first.</summary>
        private const bool RegenBetweenBends = true;

        public static int BendsAlongRun(string mode) { return mode == ModeBreak ? 1 : 2; }
        public static string Label(string mode) { return mode == ModeBreak ? "RevoBIM Offset Break" : "RevoBIM System Offset"; }

        private static readonly Dictionary<long, string> KindById = new Dictionary<long, string>
        {
            { (long)(int)BuiltInCategory.OST_PipeCurves, "pipe" },
            { (long)(int)BuiltInCategory.OST_DuctCurves, "duct" },
            { (long)(int)BuiltInCategory.OST_CableTray, "tray" },
            { (long)(int)BuiltInCategory.OST_Conduit, "conduit" },
        };

        /// <summary>'pipe', 'duct', 'tray', 'conduit' or '' - on the category id (flex pipe and flex duct are deliberately out).</summary>
        public static string KindOf(Element element)
        {
            try
            {
                string kind;
                return element != null && element.Category != null && KindById.TryGetValue(element.Category.Id.Value, out kind) ? kind : "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static bool IsSupported(Element element) { return KindOf(element).Length > 0; }

        public static string CategoryName(Element element)
        {
            try { return element.Category.Name; } catch (Exception) { return ""; }
        }

        // ------------------------------------------------------------------ geometry basics

        /// <summary>The element's own straight centreline (start, end), or null.</summary>
        public static XYZ[] LocationLine(Element element)
        {
            try
            {
                var line = (element.Location as LocationCurve)?.Curve as Line;
                if (line == null) return null;
                return new[] { line.GetEndPoint(0), line.GetEndPoint(1) };
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static XYZ AxisOf(Element element)
        {
            XYZ[] ends = LocationLine(element);
            if (ends == null) return null;
            XYZ vector = ends[1] - ends[0];
            if (vector.GetLength() < SoCore.ParallelTol) return null;
            return vector.Normalize();
        }

        private static double ProjectOntoAxis(XYZ point, XYZ start, XYZ direction) { return (point - start).DotProduct(direction); }

        /// <summary>Diameter for round, the wider side for rectangular, from the element's own parameters.</summary>
        public static double WidthMm(Element element)
        {
            BuiltInParameter[] names =
            {
                BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, BuiltInParameter.RBS_CURVE_WIDTH_PARAM,
                BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM, BuiltInParameter.RBS_CONDUIT_OUTER_DIAM_PARAM,
            };
            double best = 0.0;
            foreach (BuiltInParameter name in names)
            {
                try
                {
                    Parameter parameter = element.get_Parameter(name);
                    if (parameter == null) continue;
                    double value = SoCore.FtToMm(parameter.AsDouble());
                    if (value > best) best = value;
                }
                catch (Exception)
                {
                }
            }
            if (best <= 0.0)
            {
                // the bounding box's middle side: the honest answer for a family that carries no size parameter at all
                try
                {
                    BoundingBoxXYZ box = element.get_BoundingBox(null);
                    if (box != null)
                    {
                        double[] sides = { SoCore.FtToMm(box.Max.X - box.Min.X), SoCore.FtToMm(box.Max.Y - box.Min.Y), SoCore.FtToMm(box.Max.Z - box.Min.Z) };
                        Array.Sort(sides);
                        best = sides[1];
                    }
                }
                catch (Exception)
                {
                    best = 0.0;
                }
            }
            return best;
        }

        // ------------------------------------------------------------------ the four offset directions

        /// <summary>
        /// Up, down, left and right as vectors square to the run. Up and down are elevation; left and right are the hands of somebody
        /// walking the run the way it reads on screen. A vertical run has no up or down.
        /// </summary>
        public static Dictionary<string, XYZ> DirectionVectors(XYZ axis, View view)
        {
            XYZ upWorld = XYZ.BasisZ;
            bool vertical = Math.Abs(axis.DotProduct(upWorld)) > 0.999;
            XYZ screenRight = null, screenUp = null;
            try
            {
                if (view != null)
                {
                    XYZ r = view.RightDirection, u = view.UpDirection;
                    if (r != null && r.GetLength() >= SoCore.ParallelTol) screenRight = r.Normalize();
                    if (u != null && u.GetLength() >= SoCore.ParallelTol) screenUp = u.Normalize();
                }
            }
            catch (Exception)
            {
                screenRight = null;
                screenUp = null;
            }

            var vectors = new Dictionary<string, XYZ>();
            if (!vertical)
            {
                XYZ along = axis.Multiply(axis.DotProduct(upWorld));
                XYZ up = upWorld - along;
                if (up.GetLength() > SoCore.ParallelTol)
                {
                    up = up.Normalize();
                    vectors["up"] = up;
                    vectors["down"] = up.Negate();
                }
                XYZ side = SoCore.SideOfTravel(axis, upWorld, screenRight, screenUp);
                if (side != null)
                {
                    vectors["right"] = side;
                    vectors["left"] = side.Negate();
                }
            }
            else
            {
                XYZ side = screenRight ?? XYZ.BasisX;
                side = side - axis.Multiply(axis.DotProduct(side));
                side = side.GetLength() > SoCore.ParallelTol ? side.Normalize() : XYZ.BasisX;
                vectors["right"] = side;
                vectors["left"] = side.Negate();
            }
            return vectors;
        }

        // ------------------------------------------------------------------ connectors

        private static List<Connector> EndConnectors(Element element)
        {
            var found = new List<Connector>();
            ConnectorManager manager = null;
            try { manager = (element as MEPCurve)?.ConnectorManager; } catch (Exception) { }
            if (manager == null) return found;
            try
            {
                foreach (Connector connector in manager.Connectors)
                {
                    try { if (connector.ConnectorType == ConnectorType.End) found.Add(connector); }
                    catch (Exception) { found.Add(connector); }
                }
            }
            catch (Exception)
            {
            }
            return found;
        }

        /// <summary>The end connector nearest a point, re-fetched every time (a handle held across a Regenerate goes stale).</summary>
        public static Connector ConnectorNear(Element element, XYZ point, double toleranceMm = SoCore.ConnTolMm)
        {
            double limit = SoCore.MmToFt(toleranceMm);
            Connector best = null;
            double bestDistance = double.MaxValue;
            foreach (Connector connector in EndConnectors(element))
            {
                double distance;
                try { distance = connector.Origin.DistanceTo(point); } catch (Exception) { continue; }
                if (distance < bestDistance)
                {
                    best = connector;
                    bestDistance = distance;
                }
            }
            if (best == null || bestDistance > limit) return null;
            return best;
        }

        /// <summary>Break any join between two elements.</summary>
        public static int DisconnectAll(Element first, Element second)
        {
            int broken = 0;
            foreach (Connector connector in EndConnectors(first))
            {
                List<Connector> refs;
                try { refs = connector.AllRefs.Cast<Connector>().ToList(); } catch (Exception) { continue; }
                foreach (Connector other in refs)
                {
                    try
                    {
                        if (other.Owner.Id.Value != second.Id.Value) continue;
                        if (connector.IsConnectedTo(other))
                        {
                            connector.DisconnectFrom(other);
                            broken++;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return broken;
        }

        // ------------------------------------------------------------------ breaking a run

        public static XYZ Midpoint(Element element)
        {
            XYZ[] ends = LocationLine(element);
            if (ends == null) return null;
            return ends[0] + (ends[1] - ends[0]).Multiply(0.5);
        }

        /// <summary>Revit's own split, where the category has one (cable tray and conduit have none).</summary>
        private static Element NativeBreak(Document doc, Element element, XYZ point)
        {
            string kind = KindOf(element);
            ElementId newId;
            try
            {
                if (kind == "pipe") newId = PlumbingUtils.BreakCurve(doc, element.Id, point);
                else if (kind == "duct") newId = MechanicalUtils.BreakCurve(doc, element.Id, point);
                else return null;
            }
            catch (Exception)
            {
                return null;
            }
            if (newId == null || newId.Value <= 0) return null;
            doc.Regenerate();
            return doc.GetElement(newId);
        }

        /// <summary>Cut a run at a point. Returns behind and ahead, measured, and how it was split.</summary>
        public static Element[] SplitAt(Document doc, Element element, XYZ point, XYZ direction, out string how)
        {
            XYZ[] ends = LocationLine(element);
            if (ends == null)
            {
                how = "no straight centreline";
                return null;
            }
            XYZ start = ends[0], end = ends[1];
            if ((end - start).DotProduct(direction) < 0)
            {
                XYZ t = start;
                start = end;
                end = t;
            }
            double reach = (point - start).DotProduct(direction), total = (end - start).DotProduct(direction);
            double floor = SoCore.MmToFt(SoCore.MinSegmentMm);
            if (reach < floor || reach > total - floor)
            {
                how = "the cut lands at the end of the run";
                return null;
            }
            Element other = NativeBreak(doc, element, point);
            how = "BreakCurve";
            if (other == null)
            {
                other = CopyBreak(doc, element, point, start, end, out how);
                if (other == null) return null;
            }
            doc.Regenerate();
            XYZ first = Midpoint(element), second = Midpoint(other);
            if (first == null || second == null)
            {
                how = "a half of the run lost its centreline";
                return null;
            }
            int[] order = SoCore.HalvesInOrder(first, second, start, direction);
            var pieces = new[] { element, other };
            return new[] { pieces[order[0]], pieces[order[1]] };
        }

        /// <summary>Split by copy and re-cut, for anything with no BreakCurve; the halves are joined again so the run stays continuous.</summary>
        private static Element CopyBreak(Document doc, Element element, XYZ point, XYZ start, XYZ end, out string how)
        {
            ElementId newId = ElementTransformUtils.CopyElement(doc, element.Id, XYZ.Zero).FirstOrDefault();
            if (newId == null)
            {
                how = "copy refused";
                return null;
            }
            Element far = doc.GetElement(newId);
            try
            {
                ((LocationCurve)element.Location).Curve = Line.CreateBound(start, point);
                ((LocationCurve)far.Location).Curve = Line.CreateBound(point, end);
            }
            catch (Exception)
            {
                how = "the halves would not re-cut";
                return null;
            }
            doc.Regenerate();
            try
            {
                Connector nearConn = ConnectorNear(element, point), farConn = ConnectorNear(far, point);
                if (nearConn != null && farConn != null) nearConn.ConnectTo(farConn);
            }
            catch (Exception)
            {
            }
            how = "copy and re-cut";
            return far;
        }

        public static bool SetLine(Element element, XYZ start, XYZ end)
        {
            try
            {
                ((LocationCurve)element.Location).Curve = Line.CreateBound(start, end);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>A new length of the same thing on a given line: copied, so size, type, insulation and lining come along. No regenerate.</summary>
        public static Element CopyPiece(Document doc, Element element, XYZ start, XYZ end)
        {
            ElementId newId = ElementTransformUtils.CopyElement(doc, element.Id, XYZ.Zero).FirstOrDefault();
            if (newId == null) return null;
            Element piece = doc.GetElement(newId);
            if (piece == null || !SetLine(piece, start, end))
            {
                try { if (piece != null) doc.Delete(piece.Id); } catch (Exception) { }
                return null;
            }
            return piece;
        }

        // ------------------------------------------------------------------ fittings

        /// <summary>The angle between two connectors, for the record.</summary>
        private static double? ConnectorAngle(Connector first, Connector second)
        {
            try
            {
                double dot = Math.Max(-1.0, Math.Min(1.0, first.CoordinateSystem.BasisZ.DotProduct(second.CoordinateSystem.BasisZ)));
                return 180.0 - Math.Acos(dot) * 180.0 / Math.PI;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>An elbow across two pieces meeting at a point. A refused elbow joins the pieces directly and says why.</summary>
        public static FamilyInstance PlaceElbow(Document doc, Element first, Element second, XYZ point, out string trouble)
        {
            trouble = "";
            Connector a = ConnectorNear(first, point), b = ConnectorNear(second, point);
            if (a == null || b == null)
            {
                trouble = "no connector within " + SoCore.F0(SoCore.ConnTolMm) + "mm of the bend";
                return null;
            }
            try { if (a.IsConnectedTo(b)) a.DisconnectFrom(b); } catch (Exception) { }
            double? measured = ConnectorAngle(a, b);
            try
            {
                FamilyInstance fitting = doc.Create.NewElbowFitting(a, b);
                if (fitting != null) return fitting;
            }
            catch (Exception error)
            {
                string message = error.Message ?? "";
                if (measured != null) message = message + " [measured " + SoCore.F1(measured.Value) + " degrees]";
                try
                {
                    a = ConnectorNear(first, point);
                    b = ConnectorNear(second, point);
                    if (a != null && b != null)
                    {
                        a.ConnectTo(b);
                        trouble = "no elbow family would take this bend, so the pieces are joined directly (" + Cut(message, 120) + ")";
                        return null;
                    }
                }
                catch (Exception)
                {
                }
                trouble = "the bend would not take a fitting (" + Cut(message, 160) + ")";
                return null;
            }
            trouble = "the bend would not take a fitting";
            return null;
        }

        private static string Cut(string text, int length) { return text.Length > length ? text.Substring(0, length) : text; }

        // ------------------------------------------------------------------ copying values onto the new pieces

        private static readonly string[] ServiceParamNames = { "BGL_Service Type", "Service Type", "BGL_Function", "BGL_Type Mark", "Type Mark" };

        /// <summary>Push a value from one element onto others by name (GetParameters: a family can carry two of the same name).</summary>
        private static List<string> CopyTextParams(Element source, IEnumerable<Element> targets, IEnumerable<string> names)
        {
            var written = new List<string>();
            List<Element> list = targets.ToList();
            foreach (string name in names)
            {
                IList<Parameter> found;
                try { found = source.GetParameters(name); } catch (Exception) { found = null; }
                if (found == null || found.Count == 0) continue;
                string value = null;
                foreach (Parameter parameter in found)
                {
                    try { value = parameter.AsString(); } catch (Exception) { value = null; }
                    if (!string.IsNullOrEmpty(value)) break;
                }
                if (string.IsNullOrEmpty(value)) continue;
                foreach (Element target in list)
                {
                    IList<Parameter> slots;
                    try { slots = target.GetParameters(name); } catch (Exception) { slots = null; }
                    if (slots == null) continue;
                    foreach (Parameter slot in slots)
                    {
                        try
                        {
                            if (slot.IsReadOnly) continue;
                            slot.Set(value);
                            written.Add(name);
                            break;
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
            }
            return written;
        }

        public static Transaction GuardedTransaction(Document doc, string name, out SoWarningSwallower swallower)
        {
            var transaction = new Transaction(doc, name);
            swallower = new SoWarningSwallower();
            try
            {
                FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(swallower);
                options.SetClearAfterRollback(true);
                transaction.SetFailureHandlingOptions(options);
            }
            catch (Exception)
            {
            }
            return transaction;
        }

        private static void RollBack(Transaction transaction)
        {
            try { if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack(); } catch (Exception) { }
        }

        // ------------------------------------------------------------------ the offset itself

        /// <summary>
        /// What the two clicks mean. Writes nothing. A click at or past an end of the run is CLAMPED inward rather than refused.
        /// </summary>
        public static SoAnalysis Analyse(Element element, XYZ pointA, XYZ pointB, Dictionary<string, string> settings, View view,
                                         string mode = ModeJog, List<Element> bank = null)
        {
            int bends = BendsAlongRun(mode);
            var result = new SoAnalysis { Mode = mode, Bends = bends, ElementId = element.Id.Value, Kind = KindOf(element) };
            if (!IsSupported(element))
            {
                string name = CategoryName(element);
                result.Reason = (string.IsNullOrEmpty(name) ? "That element" : name) + " is not a pipe, duct, cable tray or conduit.";
                return result;
            }
            XYZ[] ends = LocationLine(element);
            if (ends == null)
            {
                result.Reason = "Only straight runs can be offset - that one is an arc or has no straight centreline.";
                return result;
            }
            XYZ start = ends[0], end = ends[1];
            XYZ axis = AxisOf(element);
            if (axis == null)
            {
                result.Reason = "That run has no length to work along.";
                return result;
            }
            double lengthMm = SoCore.FtToMm(ProjectOntoAxis(end, start, axis));
            double alongA = SoCore.FtToMm(ProjectOntoAxis(pointA, start, axis));
            double alongB = SoCore.FtToMm(ProjectOntoAxis(pointB, start, axis));
            if (alongB < alongA)
            {
                double t = alongA;
                alongA = alongB;
                alongB = t;
            }
            double floor = SoCore.MinSegmentMm, ceiling = lengthMm - SoCore.MinSegmentMm;
            if (ceiling <= floor)
            {
                result.Reason = "That run is only " + SoCore.F0(lengthMm) + "mm long, which is not enough to cut an offset into.";
                return result;
            }
            bool clamped = false;
            if (alongA < floor)
            {
                alongA = floor;
                clamped = true;
            }
            if (alongB > ceiling)
            {
                alongB = ceiling;
                clamped = true;
            }
            if (alongB <= alongA)
            {
                result.Reason = "Both clicks landed at the same place along the run. Click the start and the end of the offset.";
                return result;
            }
            if (clamped)
                result.Notes.Add("A click landed at the end of the run, so the cut was moved " + SoCore.F0(SoCore.MinSegmentMm) +
                                 "mm in to leave the existing joint something to hold.");

            double spanMm = alongB - alongA;
            double angle = SoCore.SnapAngle(SoCore.AsFloat(SoCore.Get(settings, "angle"), 45.0));
            Dictionary<string, XYZ> vectors = DirectionVectors(axis, view);
            if (vectors.Count == 0)
            {
                result.Reason = "There is no direction square to that run to offset in.";
                return result;
            }
            result.Ok = true;
            result.Element = element;
            result.Axis = axis;
            result.Start = start;
            result.CutA = start + axis.Multiply(SoCore.MmToFt(alongA));
            result.CutB = start + axis.Multiply(SoCore.MmToFt(alongB));
            result.SpanMm = spanMm;
            result.LengthMm = lengthMm;
            result.WidthMm = WidthMm(element);
            result.AngleDeg = angle;
            result.Vectors = vectors;
            result.DirectionKeys = vectors.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            result.MaxDistanceMm = SoCore.MaxOffsetMm(spanMm, angle, bends);
            result.DefaultDistanceMm = SoCore.OffsetDistanceMm(settings, result.WidthMm);
            // each run's position in the bank, worked out once against the leader
            foreach (Element other in bank ?? new List<Element> { element })
                result.Bank.Add(Tuple.Create(other, BankOffset(element, other, axis)));
            return result;
        }

        /// <summary>Where a run sits relative to the leader, square to them.</summary>
        private static XYZ BankOffset(Element leader, Element other, XYZ axis)
        {
            XYZ[] lead = LocationLine(leader), line = LocationLine(other);
            if (lead == null || line == null) return XYZ.Zero;
            XYZ gap = line[0] - lead[0];
            return gap - axis.Multiply(gap.DotProduct(axis));
        }

        /// <summary>Do it, in the direction the prompt was answered with. Both modes share the fit test, the group and the rollback.</summary>
        public static SoRecord ApplyOffset(Document doc, SoAnalysis analysis, double distanceMm, string direction, Dictionary<string, string> settings)
        {
            var record = new SoRecord
            {
                ElementId = analysis.ElementId, Kind = analysis.Kind, Notes = new List<string>(analysis.Notes), DistanceMm = distanceMm,
                AngleDeg = analysis.AngleDeg, Direction = direction, Mode = analysis.Mode,
            };
            XYZ sideways;
            if (analysis.Vectors == null || !analysis.Vectors.TryGetValue(direction ?? "", out sideways))
            {
                record.Reason = "A " + direction + " offset is not available on that run.";
                return record;
            }
            SoPlan plan = SoCore.PlanOffset(distanceMm, analysis.AngleDeg, analysis.SpanMm, SoCore.MinSegmentMm, analysis.Bends);
            if (!plan.Ok)
            {
                record.Reason = string.IsNullOrEmpty(plan.Reason) ? "That offset will not fit." : plan.Reason;
                return record;
            }

            XYZ axis = analysis.Axis;
            XYZ offsetVector = sideways.Multiply(SoCore.MmToFt(distanceMm));
            double back = SoCore.MmToFt(plan.RunBackMm);
            XYZ normal = axis.CrossProduct(sideways).Normalize();
            XYZ cutA = analysis.CutA, cutB = analysis.CutB;
            XYZ innerA = cutA + axis.Multiply(back) + offsetVector;

            // a sloped run keeps its fall through a sideways offset (up and down exist to change level)
            XYZ up = XYZ.BasisZ;
            double? grade = SoCore.Gradient(axis, up);
            bool levelOffset = Math.Abs(sideways.DotProduct(up)) < 1.0e-3;
            bool holdFall = SoCore.IsSloped(grade) && levelOffset;

            List<XYZ> corners, legs;
            var freeEnds = new List<Tuple<XYZ, XYZ>>();
            if (record.Mode == ModeBreak)
            {
                XYZ endB = cutB + offsetVector;
                if (holdFall)
                {
                    innerA = SoCore.WithFall(cutA, innerA, up, grade.Value);
                    endB = SoCore.WithFall(innerA, endB, up, grade.Value);
                    record.Note("Held at " + SoCore.DescribeGradient(grade) + " throughout.");
                }
                corners = new List<XYZ> { cutA, innerA };
                legs = new List<XYZ> { axis, (innerA - cutA).Normalize(), axis };
                freeEnds.Add(Tuple.Create(endB, axis));
                freeEnds.Add(Tuple.Create(cutB, axis));
            }
            else
            {
                XYZ innerB = cutB - axis.Multiply(back) + offsetVector;
                // a jog cannot hold its gradient and rejoin the run it left: the ends and the long middle hold the fall, the two
                // short bend legs carry the difference
                if (holdFall)
                {
                    double lowMm = SoCore.JogFallShortfall(distanceMm, analysis.AngleDeg, grade);
                    record.Note(SoCore.DescribeGradient(grade) + " held on the straight lengths. The two bend legs are " + SoCore.F0(lowMm) +
                                "mm shallower over their length between them, which is what lets the run rejoin its own line.");
                }
                corners = new List<XYZ> { cutA, innerA, innerB, cutB };
                legs = new List<XYZ> { axis, (innerA - cutA).Normalize(), axis, (cutB - innerB).Normalize(), axis };
            }

            string why;
            List<Tuple<Element, List<XYZ>>> strands = LayOutBank(analysis, corners, legs, freeEnds, normal, sideways, axis, record.Mode, out why);
            if (strands == null)
            {
                record.Reason = why;
                return record;
            }

            using (var group = new TransactionGroup(doc, Label(record.Mode)))
            {
                group.Start();
                try
                {
                    int placed = 0;
                    foreach (Tuple<Element, List<XYZ>> strand in strands)
                    {
                        SoRecord own = record.Copy();
                        own.Problems = new List<string>();
                        own.ElementId = strand.Item1.Id.Value;
                        own.Kind = KindOf(strand.Item1);
                        bool built = record.Mode == ModeBreak
                            ? BuildBreak(doc, strand.Item1, strand.Item2, axis, own)
                            : BuildJog(doc, strand.Item1, strand.Item2, axis, own);
                        if (built)
                        {
                            placed++;
                            record.Notes = own.Notes;
                            record.Fittings += own.Fittings;
                            record.Created.AddRange(own.Created);
                            foreach (string trouble in own.Problems) record.Problem(trouble);
                        }
                        else
                        {
                            record.Reason = own.Reason ?? "";
                            group.RollBack();
                            return record;
                        }
                    }
                    group.Assimilate();
                    record.Ok = true;
                    if (placed > 1) record.Note(placed + " runs offset together, parallel and evenly spaced.");
                }
                catch (Exception error)
                {
                    try { if (group.HasStarted() && !group.HasEnded()) group.RollBack(); } catch (Exception) { }
                    record.Reason = "The offset was rolled back: " + error.Message;
                }
            }
            return record;
        }

        /// <summary>Every run's own corners, and whether they all fit. A strand is a parallel OFFSET of the leader's route.</summary>
        private static List<Tuple<Element, List<XYZ>>> LayOutBank(SoAnalysis analysis, List<XYZ> corners, List<XYZ> legs, List<Tuple<XYZ, XYZ>> freeEnds,
                                                                  XYZ normal, XYZ sideways, XYZ axis, string mode, out string reason)
        {
            reason = "";
            var output = new List<Tuple<Element, List<XYZ>>>();
            foreach (Tuple<Element, XYZ> entry in analysis.Bank)
            {
                double lateral, through;
                SoCore.BankSplit(entry.Item2, axis, sideways, normal, out lateral, out through);
                List<XYZ> points = SoCore.BankCorners(corners, legs, normal, lateral, through);
                foreach (Tuple<XYZ, XYZ> free in freeEnds) points.Add(SoCore.OffsetEnd(free.Item1, free.Item2, normal, lateral, through));
                string problem = StrandFits(entry.Item1, points, axis, mode);
                if (problem.Length > 0)
                {
                    reason = problem;
                    return null;
                }
                output.Add(Tuple.Create(entry.Item1, points));
            }
            return output;
        }

        /// <summary>Enough of this run left either side of its own cuts (checked per run: staggering moves the outer strand's cuts).</summary>
        private static string StrandFits(Element element, List<XYZ> points, XYZ axis, string mode)
        {
            XYZ[] ends = LocationLine(element);
            if (ends == null) return "One of the selected runs has no straight centreline.";
            XYZ start = ends[0], end = ends[1];
            if ((end - start).DotProduct(axis) < 0)
            {
                XYZ t = start;
                start = end;
                end = t;
            }
            XYZ first = points[0], last = points[points.Count - 1];
            double leadMm = SoCore.FtToMm((first - start).DotProduct(axis));
            double tailMm = SoCore.FtToMm((end - last).DotProduct(axis));
            if (leadMm < SoCore.MinSegmentMm || tailMm < SoCore.MinSegmentMm)
                return "Make second click further away.\n\nKeeping the bends parallel moves each run's bend along its own length, and there is not " +
                       "enough run left on one of them to hold its existing joints. Click the two points further apart, or further in from the ends.";
            if (mode != ModeBreak)
            {
                double middleMm = SoCore.FtToMm((points[2] - points[1]).GetLength());
                if (middleMm < SoCore.MinSegmentMm)
                    return "Make second click further away.\n\nKeeping the bends parallel leaves only " + SoCore.F0(middleMm) +
                           "mm between them on one of the runs. Click the two points further apart, or take a squarer angle.";
            }
            return "";
        }

        private static bool Unpin(Element element)
        {
            try
            {
                if (element.Pinned)
                {
                    element.Pinned = false;
                    return true;
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        /// <summary>Out and back: four pieces moved or made, four elbows. Regenerates batched to one per bend.</summary>
        private static bool BuildJog(Document doc, Element element, List<XYZ> points, XYZ axis, SoRecord record)
        {
            XYZ cutA = points[0], innerA = points[1], innerB = points[2], cutB = points[3];
            SoWarningSwallower swallower;
            using (Transaction transaction = GuardedTransaction(doc, "System Offset", out swallower))
            {
                transaction.Start();
                try
                {
                    bool pinned = Unpin(element);
                    string how, howB;
                    Element[] first = SplitAt(doc, element, cutA, axis, out how);
                    if (first == null)
                    {
                        record.Reason = "The run would not split at the first click (" + how + ").";
                        RollBack(transaction);
                        return false;
                    }
                    Element lead = first[0];
                    Element[] second = SplitAt(doc, first[1], cutB, axis, out howB);
                    if (second == null)
                    {
                        record.Reason = "The run would not split at the second click (" + howB + ").";
                        RollBack(transaction);
                        return false;
                    }
                    Element middle = second[0], tail = second[1];
                    record.Note("Split by " + how + ".");

                    DisconnectAll(lead, middle);
                    DisconnectAll(middle, tail);
                    if (!SetLine(middle, innerA, innerB))
                    {
                        record.Reason = "The middle length would not move onto the offset.";
                        RollBack(transaction);
                        return false;
                    }
                    Element firstLeg = CopyPiece(doc, middle, cutA, innerA);
                    Element secondLeg = CopyPiece(doc, middle, innerB, cutB);
                    if (firstLeg == null || secondLeg == null)
                    {
                        record.Reason = "The bend legs would not be created.";
                        RollBack(transaction);
                        return false;
                    }
                    doc.Regenerate();
                    record.Created = new List<long> { middle.Id.Value, firstLeg.Id.Value, secondLeg.Id.Value, tail.Id.Value };

                    List<string> written = CopyTextParams(lead, new[] { middle, firstLeg, secondLeg, tail }, ServiceParamNames);
                    if (written.Count > 0) record.Note("Copied " + string.Join(", ", written.Distinct().OrderBy(n => n, StringComparer.Ordinal)) + ".");

                    int placed = 0;
                    foreach (Tuple<Element, Element, XYZ> bend in new[]
                    {
                        Tuple.Create(lead, firstLeg, cutA), Tuple.Create(firstLeg, middle, innerA),
                        Tuple.Create(middle, secondLeg, innerB), Tuple.Create(secondLeg, tail, cutB),
                    })
                    {
                        if (RegenBetweenBends) doc.Regenerate();
                        string trouble;
                        if (PlaceElbow(doc, bend.Item1, bend.Item2, bend.Item3, out trouble) != null) placed++;
                        else if (trouble.Length > 0) record.Problem(trouble);
                    }
                    record.Fittings = placed;
                    if (placed < 4) record.Problem(placed + " of 4 bends took a fitting.");
                    doc.Regenerate();

                    if (pinned)
                        foreach (Element piece in new[] { lead, middle, firstLeg, secondLeg, tail })
                        {
                            try { piece.Pinned = true; } catch (Exception) { }
                        }
                    if (swallower.Seen.Count > 0) record.Note(swallower.Seen.Count + " Revit warning(s) were cleared.");

                    if (transaction.Commit() != TransactionStatus.Committed)
                    {
                        record.Reason = "Revit did not commit the offset.";
                        return false;
                    }
                    return true;
                }
                catch (Exception error)
                {
                    RollBack(transaction);
                    record.Reason = error.Message;
                    return false;
                }
            }
        }

        /// <summary>Out and stop: the piece between the clicks is cranked onto the offset line; what lies beyond the cut stays put and open.</summary>
        private static bool BuildBreak(Document doc, Element element, List<XYZ> points, XYZ axis, SoRecord record)
        {
            XYZ cutA = points[0], innerA = points[1], endB = points[2], cutB = points[3];
            SoWarningSwallower swallower;
            using (Transaction transaction = GuardedTransaction(doc, "Offset Break", out swallower))
            {
                transaction.Start();
                try
                {
                    bool pinned = Unpin(element);
                    string how, howB;
                    Element[] first = SplitAt(doc, element, cutA, axis, out how);
                    if (first == null)
                    {
                        record.Reason = "The run would not split at the first click (" + how + ").";
                        RollBack(transaction);
                        return false;
                    }
                    Element lead = first[0];
                    Element[] second = SplitAt(doc, first[1], cutB, axis, out howB);
                    if (second == null)
                    {
                        record.Reason = "The run would not split at the second click (" + howB + ").";
                        RollBack(transaction);
                        return false;
                    }
                    Element middle = second[0], tail = second[1];
                    record.Note("Split by " + how + ".");

                    // the tail is let go here and never reconnected: that disconnection IS the gap
                    DisconnectAll(lead, middle);
                    DisconnectAll(middle, tail);
                    if (!SetLine(middle, innerA, endB))
                    {
                        record.Reason = "The run would not step onto the offset.";
                        RollBack(transaction);
                        return false;
                    }
                    Element leg = CopyPiece(doc, middle, cutA, innerA);
                    if (leg == null)
                    {
                        record.Reason = "The bend leg would not be created.";
                        RollBack(transaction);
                        return false;
                    }
                    doc.Regenerate();
                    record.Created = new List<long> { middle.Id.Value, leg.Id.Value, tail.Id.Value };

                    List<string> written = CopyTextParams(lead, new[] { middle, leg, tail }, ServiceParamNames);
                    if (written.Count > 0) record.Note("Copied " + string.Join(", ", written.Distinct().OrderBy(n => n, StringComparer.Ordinal)) + ".");

                    int placed = 0;
                    foreach (Tuple<Element, Element, XYZ> bend in new[] { Tuple.Create(lead, leg, cutA), Tuple.Create(leg, middle, innerA) })
                    {
                        if (RegenBetweenBends) doc.Regenerate();
                        string trouble;
                        if (PlaceElbow(doc, bend.Item1, bend.Item2, bend.Item3, out trouble) != null) placed++;
                        else if (trouble.Length > 0) record.Problem(trouble);
                    }
                    record.Fittings = placed;
                    if (placed < 2) record.Problem(placed + " of 2 bends took a fitting.");
                    record.Note("The run is cut at the second click. What lies beyond it is unchanged and now open.");
                    doc.Regenerate();

                    if (pinned)
                        foreach (Element piece in new[] { lead, middle, leg, tail })
                        {
                            try { piece.Pinned = true; } catch (Exception) { }
                        }
                    if (swallower.Seen.Count > 0) record.Note(swallower.Seen.Count + " Revit warning(s) were cleared.");

                    if (transaction.Commit() != TransactionStatus.Committed)
                    {
                        record.Reason = "Revit did not commit the offset.";
                        return false;
                    }
                    return true;
                }
                catch (Exception error)
                {
                    RollBack(transaction);
                    record.Reason = error.Message;
                    return false;
                }
            }
        }
    }
}
