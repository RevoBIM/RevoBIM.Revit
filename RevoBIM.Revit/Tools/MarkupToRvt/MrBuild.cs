using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Structure;
using RevoBIM.Helpers;
using RevoBIM.Tools.MepSystemManager;
using RevoBIM.Tools.SystemOffset;

namespace RevoBIM.Tools.MarkupToRvt
{
    /// <summary>
    /// Builds a build list in a plan: the straights (those that go to an air terminal already cut back), the terminals, then the joins, and reads
    /// everything back from the model.
    ///
    /// Each item, and each try at a join, is a transaction of its own inside one TransactionGroup: a fitting Revit refuses, even when the
    /// transaction is committed, costs that join alone, and the whole build is one undo. A try is only kept when the two are really joined and
    /// neither has moved off its line or height. Nothing is made up: what cannot be done is reported with Revit's own words.
    /// </summary>
    internal sealed class MrBuild
    {
        private const double Mm = 304.8;
        /// <summary>How far, in mm, a size, height or line may be out and still be as asked.</summary>
        private const double Near = 1.0;

        private readonly Document doc;
        private readonly Level level;
        private readonly MrBuildList list;
        private readonly DuctType ductType, roundType;
        private readonly MechanicalSystemType system;
        private readonly FlexDuctType flexType;
        private readonly FamilySymbol terminal;
        private readonly double terminalHeight;
        private readonly double[] origin;
        private readonly MrResult result;

        /// <summary>The elements made, by the item's id, and the runs as they are to be (cut back where a flex takes over).</summary>
        private readonly Dictionary<string, ElementId> made = new Dictionary<string, ElementId>();
        private readonly Dictionary<string, double[][]> runs = new Dictionary<string, double[][]>();
        /// <summary>Of the last try: what a join made beside the two it joins.</summary>
        private readonly List<ElementId> extra = new List<ElementId>();

        internal MrBuild(Document doc, Level level, MrBuildList list, MrResult result, ElementId ductType, ElementId roundType, ElementId system, ElementId flexType, ElementId terminal, double terminalHeight, double[] origin)
        {
            this.doc = doc; this.level = level; this.list = list; this.result = result; this.terminalHeight = terminalHeight; this.origin = origin;
            this.ductType = (DuctType)doc.GetElement(ductType);
            this.roundType = (DuctType)doc.GetElement(roundType);
            this.system = (MechanicalSystemType)doc.GetElement(system);
            this.flexType = (FlexDuctType)doc.GetElement(flexType);
            this.terminal = (FamilySymbol)doc.GetElement(terminal);
        }

        internal List<ElementId> Elements { get { return result.All.SelectMany(one => one.Elements).Distinct().Select(RevitCompat.Id).Where(id => doc.GetElement(id) != null).ToList(); } }

        internal void Run()
        {
            using (var group = new TransactionGroup(doc, "Markup to RVT build"))
            {
                group.Start();
                try
                {
                    foreach (MrItem duct in list.Items.Where(one => one.Kind == "duct")) MakeDuct(duct);
                    foreach (MrItem one in list.Items.Where(one => one.Kind == "airTerminal")) MakeTerminal(one);
                    foreach (string kind in new[] { "bend", "reducer", "takeoff", "flex" })
                        foreach (MrJoin join in list.Joins.Where(one => one.Kind == kind)) MakeJoin(join);
                    if (made.Count > 0) group.Assimilate(); else group.RollBack();
                }
                catch (Exception)
                {
                    if (group.HasStarted() && !group.HasEnded()) group.RollBack();
                    throw;
                }
            }
            ReadBack();
        }

        // ============================================================ one change

        /// <summary>
        /// The body in a transaction of its own. Null when it was kept, else why not. Revit's warnings are cleared, and noted in
        /// <paramref name="warnings"/>.
        /// </summary>
        private string Change(string name, Action body, List<string> warnings)
        {
            var recorder = new MsmOps.FailureRecorder(false);
            string trouble = null;
            try
            {
                TransactionStatus status = RevoTransaction.Run(doc, "Markup to RVT " + name, body, recorder);
                if (status != TransactionStatus.Committed)
                    trouble = recorder.Errors.Count > 0 ? string.Join("; ", recorder.Errors.Select(one => one.Key).Distinct()) : "Revit rolled it back without a reason";
            }
            catch (Exception error)
            {
                trouble = error.Message.Replace("\r", "").Replace("\n", " ");
                if (!(error is MrRefused) && !(error is Autodesk.Revit.Exceptions.ApplicationException)) MrLog.Write("  " + name + ": " + error);
            }
            if (trouble == null) warnings.AddRange(recorder.Warnings.Select(one => one.Key).Distinct());
            MrLog.Write("  " + name + ": " + (trouble ?? "kept") + string.Concat(recorder.Warnings.Select(one => " | warning: " + one.Key + " [" + string.Join(",", one.Value) + "]")));
            return trouble;
        }

        /// <summary>A try that this code turned down, in its own words.</summary>
        private sealed class MrRefused : Exception { internal MrRefused(string why) : base(why) { } }

        // ============================================================ straights and terminals

        private XYZ Point(double[] at, double height) { return new XYZ((origin[0] + at[0]) / Mm, (origin[1] + at[1]) / Mm, level.ProjectElevation + height / Mm); }

        private void MakeDuct(MrItem item)
        {
            var outcome = new MrOutcome { Id = item.Id, Kind = item.Kind, Asked = (item.Size.Round ? "round " + N(item.Size.Across) : N(item.Size.Across) + "x" + N(item.Size.High)) + ", " + item.Height.Ref + " " + N(item.Height.Mm.Value) + ", " + system.Name };
            result.Items.Add(outcome);
            double[][] run = item.Points;
            foreach (MrJoin flex in list.Joins.Where(one => one.Kind == "flex" && one.A == item.Id))
            {
                double[][] cut = MrGeom.CutBack(run, list.Find(flex.B).At, flex.CutBack.Value);
                if (cut == null) { outcome.Messages.Add("Nothing would be left of it, cut back " + N(flex.CutBack.Value) + " mm for the flex."); return; }
                if (cut != run) outcome.Asked += ", cut back " + N(flex.CutBack.Value) + " for the flex";
                run = cut;
            }
            ElementId id = null;
            var warnings = new List<string>();
            string trouble = Change("duct " + item.Id, () =>
            {
                double height = MrGeom.Centre(item);
                Duct duct = Duct.Create(doc, system.Id, (item.Size.Round ? roundType : ductType).Id, level.Id, Point(run[0], height), Point(run[1], height));
                if (item.Size.Round) Set(duct, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, item.Size.Across, "diameter");
                else
                {
                    Set(duct, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, item.Size.Across, "width");
                    Set(duct, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM, item.Size.High, "height");
                }
                id = duct.Id;
            }, warnings);
            if (trouble != null) { outcome.Messages.Add(trouble); return; }
            Kept(outcome, warnings, id);
            made[item.Id] = id;
            runs[item.Id] = run;
        }

        private static void Set(Element element, BuiltInParameter which, double mm, string name)
        {
            Parameter parameter = element.get_Parameter(which);
            if (parameter == null || parameter.IsReadOnly || !parameter.Set(mm / Mm)) throw new MrRefused("Revit did not take the " + name + " " + N(mm) + ".");
        }

        private static void Kept(MrOutcome outcome, List<string> warnings, params ElementId[] ids)
        {
            outcome.State = "built";
            outcome.Elements.AddRange(ids.Select(id => id.Value).Where(id => !outcome.Elements.Contains(id)));
            foreach (string warning in warnings.Distinct()) outcome.Warn(warning);
        }

        private void MakeTerminal(MrItem item)
        {
            var outcome = new MrOutcome { Id = item.Id, Kind = item.Kind, Asked = result.Terminal + ", " + N(terminalHeight) + " above " + level.Name };
            result.Items.Add(outcome);
            ElementId id = null;
            var warnings = new List<string>();
            string trouble = Change("air terminal " + item.Id, () =>
            {
                if (!terminal.IsActive) { terminal.Activate(); doc.Regenerate(); }
                XYZ at = Point(item.At, terminalHeight);
                FamilyPlacementType places = terminal.Family.FamilyPlacementType;
                FamilyInstance placed;
                if (places == FamilyPlacementType.OneLevelBased) placed = doc.Create.NewFamilyInstance(at, terminal, level, StructuralType.NonStructural);
                else if (places == FamilyPlacementType.WorkPlaneBased) placed = doc.Create.NewFamilyInstance(level.GetPlaneReference(), new XYZ(at.X, at.Y, level.ProjectElevation), XYZ.BasisX, terminal);
                else throw new MrRefused("This family needs a host such as a ceiling (" + places + ").");
                doc.Regenerate();
                // On a level's plane a ceiling family comes in upside down: its neck should not look down.
                Connector neck = Necks(placed).FirstOrDefault();
                if (neck != null && neck.CoordinateSystem.BasisZ.Z < -0.5 && placed.CanFlipWorkPlane) { placed.IsWorkPlaneFlipped = !placed.IsWorkPlaneFlipped; doc.Regenerate(); }
                // A level based family can take the level's height and not the point's.
                XYZ now = ((LocationPoint)placed.Location).Point;
                if (now.DistanceTo(at) > Near / Mm) { ElementTransformUtils.MoveElement(doc, placed.Id, at - now); doc.Regenerate(); }
                if (Math.Abs(item.Rotation) > 1e-6) ElementTransformUtils.RotateElement(doc, placed.Id, Line.CreateUnbound(at, XYZ.BasisZ), item.Rotation * Math.PI / 180);
                id = placed.Id;
            }, warnings);
            if (trouble != null) { outcome.Messages.Add(trouble); return; }
            Kept(outcome, warnings, id);
            made[item.Id] = id;
        }

        /// <summary>The duct connectors of a family instance.</summary>
        private static List<Connector> Necks(FamilyInstance one)
        {
            ConnectorManager manager = one.MEPModel?.ConnectorManager;
            return manager == null ? new List<Connector>() : manager.Connectors.Cast<Connector>().Where(c => c.ConnectorType == ConnectorType.End && c.Domain == Domain.DomainHvac).ToList();
        }

        // ============================================================ joins

        private void MakeJoin(MrJoin join)
        {
            var outcome = new MrOutcome { Id = join.Id, Kind = join.Kind, Asked = join.A + " to " + join.B };
            result.Joins.Add(outcome);
            foreach (string id in new[] { join.A, join.B })
                if (!made.ContainsKey(id)) { outcome.Messages.Add(id + " was not built, so there is nothing to join."); return; }

            var tries = new List<KeyValuePair<string, Action>>();
            void Try(string how, Action body) { tries.Add(new KeyValuePair<string, Action>(how, body)); }
            switch (join.Kind)
            {
                case "bend": Try("ends together", () => Bend(join)); break;
                case "reducer":
                    // Some reducers want the two ends together, others room to stand in.
                    foreach (double gap in new[] { 0.0, 400, 800, 1200 }) { double room = gap; Try(room == 0 ? "ends together" : N(room) + " mm of room", () => Reducer(join, room)); }
                    break;
                case "takeoff":
                    Try("branch from the main's centreline", () => Takeoff(join, 0));
                    Try("branch from the main's side", () => Takeoff(join, Half(join.A)));
                    Try("branch 150 mm off the main's side", () => Takeoff(join, Half(join.A) + 150));
                    break;
                case "flex":
                    Try("Revit's own flex between the two", () => Flex(join));
                    Try("a flex drawn between the two, then joined", () => FlexDrawn(join));
                    break;
            }
            var troubles = new List<string>();
            foreach (var one in tries)
            {
                var warnings = new List<string>();
                extra.Clear();
                string trouble = Change(join.Kind + " " + join.Id + " (" + one.Key + ")", () => { one.Value(); doc.Regenerate(); Prove(join); }, warnings);
                if (trouble != null) { troubles.Add(one.Key + ": " + trouble); continue; }
                Kept(outcome, warnings, extra.ToArray());
                outcome.Got = one.Key;
                return;
            }
            outcome.Messages.AddRange(troubles);
        }

        private Duct DuctOf(string id) { return (Duct)doc.GetElement(made[id]); }
        private double Half(string id) { return list.Find(id).Size.Across / 2; }

        /// <summary>The duct's open end connector near where the run is to end.</summary>
        private Connector End(string id, double[] at)
        {
            Connector end = SoModel.ConnectorNear(DuctOf(id), Point(at, MrGeom.Centre(list.Find(id))), 2000);
            if (end == null) throw new MrRefused(id + " has no end there.");
            if (end.IsConnected) throw new MrRefused("the end of " + id + " is joined to something else already.");
            return end;
        }

        private void Bend(MrJoin join)
        {
            int[] meet = MrGeom.Meeting(runs[join.A], runs[join.B]);
            extra.Add(doc.Create.NewElbowFitting(End(join.A, runs[join.A][meet[0]]), End(join.B, runs[join.B][meet[1]])).Id);
        }

        private void Reducer(MrJoin join, double room)
        {
            int[] meet = MrGeom.Meeting(runs[join.A], runs[join.B]);
            double[] at = runs[join.B][meet[1]];
            if (room > 0) at = PullBack(join.B, meet[1], room);
            extra.Add(doc.Create.NewTransitionFitting(End(join.A, runs[join.A][meet[0]]), End(join.B, at)).Id);
        }

        /// <summary>The branch taken off the main, which is not cut. The branch starts so far from the main's centreline.</summary>
        private void Takeoff(MrJoin join, double from)
        {
            double[][] main = runs[join.A], branch = runs[join.B];
            var near = new double[2];
            for (int n = 0; n < 2; n++) { double along = MrGeom.Along(main, branch[n]), length = MrGeom.Distance(main[0], main[1]); near[n] = MrGeom.Distance(branch[n], At(main, Math.Max(0, Math.Min(length, along)))); }
            int end = near[0] <= near[1] ? 0 : 1;
            double[] at = branch[end];
            if (from > 0) at = PullBack(join.B, end, from);
            extra.Add(doc.Create.NewTakeoffFitting(End(join.B, at), DuctOf(join.A)).Id);
        }

        private static double[] At(double[][] run, double along)
        {
            double length = MrGeom.Distance(run[0], run[1]);
            return new[] { run[0][0] + (run[1][0] - run[0][0]) * along / length, run[0][1] + (run[1][1] - run[0][1]) * along / length };
        }

        /// <summary>One end of the duct drawn back along its own line; the other end stays where it is now. Undone with the try.</summary>
        private double[] PullBack(string id, int end, double by)
        {
            double[][] run = runs[id];
            double length = MrGeom.Distance(run[0], run[1]);
            if (length - by < 100) throw new MrRefused(id + " is too short to be drawn back " + N(by) + " mm.");
            double[] at = At(run, end == 0 ? by : length - by);
            var place = (LocationCurve)DuctOf(id).Location;
            // Which end of Revit's own line that is: the nearer one.
            XYZ to = Point(at, MrGeom.Centre(list.Find(id))), old = Point(run[end], MrGeom.Centre(list.Find(id))), a = place.Curve.GetEndPoint(0), b = place.Curve.GetEndPoint(1);
            place.Curve = a.DistanceTo(old) < b.DistanceTo(old) ? Line.CreateBound(to, b) : Line.CreateBound(a, to);
            doc.Regenerate();
            return at;
        }

        private void FlexEnds(MrJoin join, out Connector duct, out Connector neck)
        {
            double[] to = list.Find(join.B).At;
            double[][] run = runs[join.A];
            duct = End(join.A, run[MrGeom.EndNear(run, to)]);
            XYZ from = duct.Origin;
            neck = Necks((FamilyInstance)doc.GetElement(made[join.B])).Where(one => !one.IsConnected).OrderBy(one => one.Origin.DistanceTo(from)).FirstOrDefault();
            if (neck == null) throw new MrRefused("the air terminal family has no open duct connector.");
        }

        private void Flex(MrJoin join)
        {
            FlexEnds(join, out Connector duct, out Connector neck);
            FlexDuct flex = doc.Create.NewFlexDuct(duct, neck, flexType);
            if (flex == null) throw new MrRefused("Revit made no flex.");
            extra.Add(flex.Id);
        }

        /// <summary>The flex drawn first, sized to the terminal's neck, then joined to the neck and, by a transition when they differ, to the duct.</summary>
        private void FlexDrawn(MrJoin join)
        {
            FlexEnds(join, out Connector duct, out Connector neck);
            XYZ start = duct.Origin, end = neck.Origin;
            FlexDuct flex = FlexDuct.Create(doc, system.Id, flexType.Id, level.Id, duct.CoordinateSystem.BasisZ, neck.CoordinateSystem.BasisZ.Negate(), new List<XYZ> { start, end });
            if (neck.Shape == ConnectorProfileType.Round) Set(flex, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, neck.Radius * 2 * Mm, "flex diameter");
            else { Set(flex, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, neck.Width * Mm, "flex width"); Set(flex, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM, neck.Height * Mm, "flex height"); }
            doc.Regenerate();
            extra.Add(flex.Id);
            FlexEnds(join, out duct, out neck);
            SoModel.ConnectorNear(flex, end, 50).ConnectTo(neck);
            Connector other = SoModel.ConnectorNear(flex, start, 50);
            bool same = duct.Shape == other.Shape && (duct.Shape == ConnectorProfileType.Round ? Math.Abs(duct.Radius - other.Radius) < 1e-4 : Math.Abs(duct.Width - other.Width) < 1e-4 && Math.Abs(duct.Height - other.Height) < 1e-4);
            if (same) duct.ConnectTo(other);
            else extra.Add(doc.Create.NewTransitionFitting(duct, other).Id);
        }

        // ============================================================ proof

        /// <summary>Turns a try down unless the two are joined and still where they were asked to be.</summary>
        private void Prove(MrJoin join)
        {
            HashSet<ElementId> between = Between(made[join.A], made[join.B]);
            if (between == null) throw new MrRefused("Revit made it, but " + join.A + " and " + join.B + " are not joined.");
            // A transition Revit put in with the flex is part of the join.
            foreach (ElementId id in between) if (!extra.Contains(id)) extra.Add(id);
            foreach (string id in new[] { join.A, join.B })
            {
                string off = Off(id);
                if (off != null) throw new MrRefused("Revit moved " + id + ": " + off + ".");
            }
        }

        /// <summary>
        /// What lies between two elements joined through fittings and flex alone; null when they are not joined that way. Through another duct does
        /// not count, and neither does being in the same system.
        /// </summary>
        private HashSet<ElementId> Between(ElementId from, ElementId to)
        {
            var came = new Dictionary<ElementId, ElementId> { { from, null } };
            var next = new Queue<ElementId>();
            next.Enqueue(from);
            while (next.Count > 0)
            {
                ElementId id = next.Dequeue();
                if (id != from && doc.GetElement(id) is Duct) continue;
                foreach (Element other in Joined(doc.GetElement(id)))
                {
                    if (came.ContainsKey(other.Id)) continue;
                    came[other.Id] = id;
                    if (other.Id == to)
                    {
                        var between = new HashSet<ElementId>();
                        for (ElementId back = id; back != from; back = came[back]) between.Add(back);
                        return between;
                    }
                    next.Enqueue(other.Id);
                }
            }
            return null;
        }

        /// <summary>The elements physically joined to this one. A takeoff sits on the main by a connector that is not at an end.</summary>
        private static List<Element> Joined(Element element)
        {
            ConnectorManager manager = element is MEPCurve run ? run.ConnectorManager : (element as FamilyInstance)?.MEPModel?.ConnectorManager;
            var others = new List<Element>();
            if (manager == null) return others;
            foreach (Connector one in manager.Connectors)
            {
                if (one.ConnectorType == ConnectorType.Logical || !one.IsConnected) continue;
                foreach (Connector other in one.AllRefs)
                    if (other.ConnectorType != ConnectorType.Logical && other.Owner != null && other.Owner.Id != element.Id && !(other.Owner is MEPSystem)) others.Add(other.Owner);
            }
            return others;
        }

        /// <summary>How the element is off the line, height or place asked for; null when it is not.</summary>
        private string Off(string id)
        {
            MrItem item = list.Find(id);
            Element element = doc.GetElement(made[id]);
            if (item.Kind == "airTerminal")
            {
                double away = ((LocationPoint)element.Location).Point.DistanceTo(Point(item.At, terminalHeight)) * Mm;
                return away > Near ? N(away) + " mm from its place" : null;
            }
            Curve line = ((LocationCurve)element.Location).Curve;
            double height = MrGeom.Centre(item);
            XYZ a = Point(runs[id][0], height), way = (Point(runs[id][1], height) - a).Normalize();
            for (int n = 0; n < 2; n++)
            {
                XYZ by = line.GetEndPoint(n) - a;
                double up = by.Z * Mm;
                if (Math.Abs(up) > Near) return N(Math.Abs(up)) + " mm too " + (up > 0 ? "high" : "low");
                double aside = (by - way * by.DotProduct(way)).GetLength() * Mm;
                if (aside > Near) return N(aside) + " mm off its line";
            }
            return null;
        }

        // ============================================================ read back

        /// <summary>Everything as the model has it once the build is done, against what was asked.</summary>
        private void ReadBack()
        {
            foreach (MrOutcome one in result.Items.Where(one => made.ContainsKey(one.Id)))
            {
                Element element = doc.GetElement(made[one.Id]);
                if (element == null) { one.State = "refused"; one.Messages.Add("It is no longer in the model."); continue; }
                MrItem item = list.Find(one.Id);
                string off = Off(one.Id);
                if (off != null) one.Warn("It is " + off + ".");
                if (element is Duct duct)
                {
                    bool round = duct.DuctType.Shape == ConnectorProfileType.Round;
                    double w = (round ? duct.Diameter : duct.Width) * Mm, h = (round ? duct.Diameter : duct.Height) * Mm, bottom = (((LocationCurve)duct.Location).Curve.GetEndPoint(0).Z - level.ProjectElevation) * Mm - h / 2;
                    ElementId type = duct.get_Parameter(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM)?.AsElementId();
                    int open = duct.ConnectorManager.Connectors.Cast<Connector>().Count(c => c.ConnectorType == ConnectorType.End && !c.IsConnected);
                    one.Got = (round ? "round " + N(w) : N(w) + "x" + N(h)) + ", " + duct.DuctType.Name + ", bottom " + N(bottom) + ", " + Name(type) + ", length " + N(((LocationCurve)duct.Location).Curve.Length * Mm) + ", open ends " + open;
                    if (round != item.Size.Round || Math.Abs(w - item.Size.Across) > Near || Math.Abs(h - item.Size.High) > Near) one.Warn("The size is not the one asked for.");
                    if (type != system.Id) one.Warn("The system is not the one chosen.");
                }
                else if (element is FamilyInstance placed)
                {
                    Connector neck = Necks(placed).FirstOrDefault();
                    ElementId type = neck?.MEPSystem?.GetTypeId();
                    bool joins = list.Joins.Any(join => join.B == one.Id);
                    one.Got = "height " + N((((LocationPoint)placed.Location).Point.Z - level.ProjectElevation) * Mm) +
                              (neck == null ? ", no duct connector" : ", neck " + (neck.Shape == ConnectorProfileType.Round ? "round " + N(neck.Radius * 2 * Mm) : N(neck.Width * Mm) + "x" + N(neck.Height * Mm)) +
                              " at " + N((neck.Origin.Z - level.ProjectElevation) * Mm) + (neck.IsConnected ? ", joined" : ", open") + ", " + Name(type));
                    if (joins && neck != null && neck.IsConnected && type != system.Id) one.Warn("The system is not the one chosen.");
                }
            }
            foreach (MrOutcome one in result.Joins.Where(one => one.State != "refused"))
            {
                MrJoin join = list.Joins.First(j => j.Id == one.Id);
                if (Between(made[join.A], made[join.B]) == null) { one.State = "refused"; one.Messages.Add("It was made, but a later join took it apart."); continue; }
                foreach (long id in one.Elements)
                {
                    Element element = doc.GetElement(RevitCompat.Id(id));
                    if (element != null) one.Got += "; " + (element is FamilyInstance fitting ? fitting.Symbol.FamilyName + " : " : "") + element.Name + " [" + id + "]";
                }
            }
        }

        private string Name(ElementId type)
        {
            return type == null || type == ElementId.InvalidElementId ? "no system" : doc.GetElement(type)?.Name ?? "no system";
        }

        internal static string N(double value) { return Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture); }
    }
}
