using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace RevoBIM.Tools.SystemOffset
{
    /// <summary>What the Click System prompt asked for: horizontal bends (angle, length) or a rise (way, height, angle, run on).</summary>
    public sealed class SoAngleAnswer
    {
        public bool Vertical;
        public double Angle = 90.0;
        public double? LegMm;
        public string Way = "up";
        public double HeightMm = 500.0, RiseAngle = 45.0, LeadMm = 500.0;
        public bool Keep = true;
    }

    /// <summary>The current state the Click System prompt opens on.</summary>
    public sealed class SoAngleState
    {
        public double Angle = 90.0;
        public bool Keep = true;
        public int Bank;
        public double? LegMm;
        public double HeightMm = 500.0, RiseAngle = 45.0, LeadMm = 500.0;
    }

    /// <summary>
    /// Click System (port of so_click.py): click a run, then keep clicking in space, and the service grows to each click with a bend
    /// at every corner, until Escape. Escape in Revit reopens the prompt; Finish ends it. A selection of several parallel runs is
    /// routed as a bank, each strand a parallel offset of the leader's route. Every click is one transaction.
    /// </summary>
    public sealed class SoClick
    {
        private const double MinLegMm = SoCore.MinLegMm;

        /// <summary>Bring a picked point onto the plane through the anchor, parallel to the view (PickPoint lands on the work plane).</summary>
        public static XYZ Flatten(XYZ point, XYZ anchor, View view)
        {
            XYZ normal;
            try
            {
                normal = view.ViewDirection;
                if (normal == null || normal.GetLength() < SoCore.ParallelTol) return point;
                normal = normal.Normalize();
            }
            catch (Exception)
            {
                return point;
            }
            return point - normal.Multiply((point - anchor).DotProduct(normal));
        }

        /// <summary>The gradient a route is carried at: worked out in plan, then dropped back on. Only in a plan view.</summary>
        private sealed class Fall
        {
            private readonly XYZ up = XYZ.BasisZ;
            private readonly double? grade;
            private readonly bool planView;

            public Fall(XYZ axis, View view)
            {
                try { planView = Math.Abs(view.ViewDirection.Normalize().DotProduct(up)) > 0.999; } catch (Exception) { planView = false; }
                if (planView && axis != null) grade = SoCore.Gradient(axis, up);
            }

            public bool Live { get { return planView && SoCore.IsSloped(grade); } }

            public XYZ Flat(XYZ point, XYZ anchor) { return !Live ? point : point + up.Multiply((anchor - point).DotProduct(up)); }

            public XYZ Drop(XYZ start, XYZ planPoint) { return !Live ? planPoint : SoCore.WithFall(start, planPoint, up, grade.Value); }

            public XYZ FlattenDirection(XYZ direction)
            {
                if (!Live) return direction;
                XYZ level = direction - up.Multiply(direction.DotProduct(up));
                return level.GetLength() < SoCore.ParallelTol ? direction : level.Normalize();
            }

            public string Describe() { return SoCore.DescribeGradient(grade); }
        }

        /// <summary>One run being routed, and where it sits in the bank.</summary>
        private sealed class Strand
        {
            public readonly Element Element;
            public double Lateral, ThroughPlane;
            public Element Current;
            public XYZ AnchorStart, CurrentEnd;
            public readonly SoRecord Record;
            // true while the end is the top or bottom of a riser: the next horizontal piece starts AT that end
            public bool OnRiser;

            public Strand(Element element)
            {
                Element = element;
                Current = element;
                Record = Blank(element);
                Record.Ok = true;
            }
        }

        private static SoRecord Blank(Element element = null, string reason = "")
        {
            return new SoRecord
            {
                Ok = false, ElementId = element != null ? element.Id.Value : 0, Kind = element != null ? SoModel.KindOf(element) : "", Reason = reason, Mode = "click",
            };
        }

        private readonly Document doc;
        private readonly UIDocument uidoc;
        private readonly View view;
        private readonly XYZ normal;
        private readonly SoLog log;
        private readonly Func<SoAngleState, SoAngleAnswer> ask;

        private SoClick(UIDocument uidoc, View view, XYZ normal, SoLog log, Func<SoAngleState, SoAngleAnswer> ask)
        {
            this.uidoc = uidoc;
            doc = uidoc.Document;
            this.view = view;
            this.normal = normal;
            this.log = log;
            this.ask = ask;
        }

        private static bool IsEndConnected(Element element, XYZ point)
        {
            Connector connector = SoModel.ConnectorNear(element, point);
            if (connector == null) return false;
            try { return connector.IsConnected; } catch (Exception) { return false; }
        }

        /// <summary>Move one end of a length, leaving the other alone.</summary>
        private static bool Extend(Element element, XYZ keepPoint, XYZ newEnd)
        {
            XYZ[] ends = SoModel.LocationLine(element);
            if (ends == null) return false;
            return ends[0].DistanceTo(keepPoint) <= ends[1].DistanceTo(keepPoint)
                ? SoModel.SetLine(element, ends[0], newEnd)
                : SoModel.SetLine(element, ends[1], newEnd);
        }

        private static XYZ BehindEnd(Element element, XYZ direction)
        {
            XYZ[] e = SoModel.LocationLine(element);
            return (e[0] - e[1]).DotProduct(direction) < 0 ? e[0] : e[1];
        }

        private static XYZ AheadEnd(Element element, XYZ direction)
        {
            XYZ[] e = SoModel.LocationLine(element);
            return (e[1] - e[0]).DotProduct(direction) > 0 ? e[1] : e[0];
        }

        /// <summary>
        /// Take the run over at the corner: where the corner falls inside the run it is cut there and what lies beyond is let go - the
        /// first leg IS the run carried on to the corner. Returns false having said why.
        /// </summary>
        private bool FirstStep(Element element, XYZ corner, XYZ direction, SoRecord record, out Element current, out XYZ anchorStart)
        {
            current = null;
            anchorStart = null;
            if (SoModel.LocationLine(element) == null)
            {
                record.Reason = "Only straight runs can be routed from - that one is an arc or has no centreline.";
                return false;
            }
            anchorStart = BehindEnd(element, direction);
            XYZ farEnd = AheadEnd(element, direction);
            double reach = (corner - anchorStart).DotProduct(direction), length = (farEnd - anchorStart).DotProduct(direction);
            if (reach > length)
            {
                // growing the run is right where that end is free, and wrong where it would drive through what it is joined to
                if (IsEndConnected(element, farEnd))
                {
                    record.Reason = "The corner lands " + SoCore.F0(SoCore.FtToMm(reach - length)) + "mm past the end of that run, and it is joined to something " +
                                    "there. Click the corner within this length, or start from the last run in the chain.";
                    return false;
                }
                record.Note("The run was grown to reach the corner.");
                current = element;
                return true;
            }
            if (SoCore.FtToMm(length - reach) < MinLegMm)
            {
                current = element;
                return true;
            }
            string how;
            Element[] halves = SoModel.SplitAt(doc, element, corner, direction, out how);
            if (halves == null)
            {
                record.Reason = "The run would not split at the corner (" + how + ").";
                return false;
            }
            SoModel.DisconnectAll(halves[0], halves[1]);
            if (IsEndConnected(halves[1], corner)) record.Note("The rest of that run is still joined onward and has been left where it is.");
            record.Note("Split at the corner; what lies beyond is let go.");
            current = halves[0];
            return true;
        }

        /// <summary>One command press. ask opens the Click System prompt (null = Finish).</summary>
        public static List<SoRecord> Run(UIApplication uiapp, SoLog log, Func<SoAngleState, SoAngleAnswer> ask)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null) return new List<SoRecord> { Blank(null, "There is no open model.") };
            Document doc = uidoc.Document;
            View view = null;
            try { view = doc.ActiveView; } catch (Exception) { }
            if (view == null) return new List<SoRecord> { Blank(null, "There is no active view to route in.") };
            XYZ normal;
            try { normal = view.ViewDirection.Normalize(); } catch (Exception) { return new List<SoRecord> { Blank(null, "This view has no direction to route across.") }; }
            log.Add("model: " + doc.Title + " | view: " + view.Name + " | view direction " + SoLog.Point(normal.Multiply(1.0 / SoCore.MmPerFt)));

            var click = new SoClick(uidoc, view, normal, log, ask);
            // a selection made first is the whole input; several parallel runs are routed together as a bank
            List<Element> chosen = SoRun.SelectedRuns(uidoc, doc);
            log.Add("selection: " + chosen.Count + " run(s) " + string.Join(",", chosen.Select(e => e.Id.Value)));
            if (chosen.Count > 1)
            {
                string complaint = SoRun.CheckParallel(chosen);
                if (complaint != null) return new List<SoRecord> { Blank(chosen[0], complaint) };
                return click.Route(chosen);
            }
            if (chosen.Count == 1) return click.Route(chosen);

            Reference reference;
            try { reference = uidoc.Selection.PickObject(ObjectType.PointOnElement, new SoOffsettableFilter(), "Click the run to route from  -  Escape to finish"); }
            catch (Exception) { return new List<SoRecord>(); }
            if (reference == null) return new List<SoRecord>();
            Element element = doc.GetElement(reference.ElementId);
            if (element == null) return new List<SoRecord>();
            log.Add("pick: " + SoModel.KindOf(element) + " " + element.Id.Value);
            return click.Route(new List<Element> { element });
        }

        /// <summary>Every click for this run or bank, until Finish.</summary>
        private List<SoRecord> Route(List<Element> elements)
        {
            Element leader = elements[0];
            List<Strand> strands = elements.Select(e => new Strand(e)).ToList();
            bool started = false;
            XYZ direction = null;
            var fall = new Fall(SoModel.AxisOf(leader), view);
            var state = new SoAngleState { Bank = strands.Count };
            SoAngleAnswer pending = null;
            bool askAgain = true;
            int segments = 0;

            while (true)
            {
                if (askAgain)
                {
                    SoAngleAnswer answer = ask(state);
                    if (answer == null)
                    {
                        log.Add("prompt: finish");
                        break;
                    }
                    state.Keep = answer.Keep;
                    askAgain = !answer.Keep;
                    if (answer.Vertical)
                    {
                        // nothing is placed yet: the next click says how far the straight runs before it rises
                        state.HeightMm = answer.HeightMm;
                        state.RiseAngle = answer.RiseAngle;
                        state.LeadMm = answer.LeadMm;
                        pending = answer;
                        log.Add("prompt: set " + answer.Way + " " + SoCore.F0(answer.HeightMm) + "mm at " + SoCore.G(answer.RiseAngle) + " deg, run on " +
                                SoCore.F0(answer.LeadMm) + "mm, keep " + answer.Keep);
                    }
                    else
                    {
                        state.Angle = answer.Angle;
                        state.LegMm = answer.LegMm;
                        pending = null;
                        log.Add("prompt: horizontal " + SoCore.G(answer.Angle) + " deg, length " + (answer.LegMm == null ? "to the click" : SoCore.F0(answer.LegMm.Value) + "mm") +
                                ", keep " + answer.Keep);
                    }
                }

                string prompt = !started
                    ? "Click where the service goes  -  Escape to change the angle or length"
                    : "Click again to carry on  -  Escape to change the angle or length";
                XYZ target;
                try { target = uidoc.Selection.PickPoint(prompt); }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    // Escape reopens the prompt rather than ending the run; Finish in the prompt is the way out
                    askAgain = true;
                    continue;
                }
                catch (Exception err)
                {
                    log.Add("pick point failed: " + err.Message);
                    if (!started)
                        foreach (Strand s in strands)
                        {
                            s.Record.Ok = false;
                            s.Record.Reason = "This view has no work plane to click points on. Route in a plan, a section or an elevation.";
                        }
                    break;
                }
                if (target == null) break;
                log.Add("click: " + SoLog.Point(target));

                SoWarningSwallower swallower;
                using (Transaction transaction = SoModel.GuardedTransaction(doc, "RevoBIM Click System", out swallower))
                {
                    transaction.Start();
                    try
                    {
                        if (!started)
                        {
                            direction = fall.FlattenDirection(BankDirection(leader, target));
                            if (fall.Live) strands[0].Record.Note("Carried on at " + fall.Describe() + ".");
                            Begin(strands, elements, leader, direction);
                        }

                        if (pending != null)
                        {
                            SoAngleAnswer rise = pending;
                            if (!started)
                            {
                                // from the CLICK, not from the screen
                                direction = fall.FlattenDirection(BankDirection(leader, target));
                                Begin(strands, elements, leader, direction);
                            }
                            if (!LevelChange(strands, target, fall, direction, rise.Way, rise.HeightMm, rise.RiseAngle, rise.LeadMm, started))
                            {
                                Abandon(transaction);
                                pending = null;
                                askAgain = true;
                                continue;
                            }
                            pending = null;
                            started = true;
                            segments++;
                            transaction.Commit();
                            askAgain = !state.Keep;
                            continue;
                        }

                        if (strands[0].OnRiser)
                        {
                            XYZ onward = LayFromRiser(strands, target, fall);
                            if (onward == null)
                            {
                                Abandon(transaction);
                                askAgain = !state.Keep;
                                continue;
                            }
                            direction = onward;
                            segments++;
                            transaction.Commit();
                            askAgain = !state.Keep;
                            continue;
                        }

                        XYZ anchor = strands[0].AnchorStart;
                        XYZ flat = fall.Flat(Flatten(target, anchor, view), anchor);
                        SoStep step = SoCore.PlanCorner(anchor, direction, flat, state.Angle, state.LegMm);
                        if (!step.Ok)
                        {
                            Abandon(transaction);
                            strands[0].Record.Problem(step.Reason);
                            log.Add("step: refused | " + step.Reason);
                            askAgain = !state.Keep;
                            continue;
                        }
                        log.Add("step: corner " + SoLog.Point(step.Corner) + ", target " + SoLog.Point(step.Target) + (step.Straight ? ", straight on" : ", bend " + SoCore.G(step.AngleDeg)) +
                                ", kept " + SoCore.F0(step.KeptMm) + "mm, leg " + SoCore.F0(step.LegMm) + "mm");
                        if (!Lay(strands, step, direction, started, fall))
                        {
                            Abandon(transaction);
                            askAgain = !state.Keep;
                            continue;
                        }
                        if (!step.Straight) direction = fall.FlattenDirection(step.Direction);
                        started = true;
                        segments++;
                        if (swallower.Seen.Count > 0) strands[0].Record.Note(swallower.Seen.Count + " Revit warning(s) were cleared.");
                        transaction.Commit();
                        askAgain = !state.Keep;
                    }
                    catch (Exception error)
                    {
                        Abandon(transaction);
                        strands[0].Record.Problem(error.Message);
                        log.Add("error: " + error);
                        break;
                    }
                }
            }
            log.Add("segments: " + segments);
            return strands.Select(s => s.Record).Where(r => r.Created.Count > 0 || !r.Ok || r.Problems.Count > 0).ToList();
        }

        private static void Abandon(Transaction transaction)
        {
            try { if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack(); } catch (Exception) { }
        }

        /// <summary>Take every strand up or down by the same height: a bank moves as one, so stacked services keep their spacing.</summary>
        private bool Rise(List<Strand> strands, XYZ planDirection, double heightMm, string way, double angle, SoRecord recordOf)
        {
            XYZ up = XYZ.BasisZ;
            foreach (Strand strand in strands)
            {
                XYZ start = strand.CurrentEnd;
                XYZ top = SoCore.RiseStep(start, planDirection, up, heightMm, angle, way == "up");
                Element leg = SoModel.CopyPiece(doc, strand.Current, start, top);
                if (leg == null)
                {
                    strand.Record.Problem("The rise would not be created.");
                    return false;
                }
                doc.Regenerate();
                string trouble;
                if (SoModel.PlaceElbow(doc, strand.Current, leg, start, out trouble) == null && trouble.Length > 0) strand.Record.Problem(trouble);
                strand.Record.Created.Add(leg.Id.Value);
                strand.Current = leg;
                strand.AnchorStart = start;
                strand.CurrentEnd = top;
                // the route now ends on a sloping leg, which cannot be stretched sideways, so the next click starts a new piece
                strand.OnRiser = true;
            }
            recordOf.Note("Ran straight, then " + way + " " + SoCore.F0(heightMm) + "mm at " + SoCore.G(angle) + " degrees.");
            return true;
        }

        /// <summary>Run on, turn up or down, then run straight to the click: three pieces and two bends, none of them in plan.</summary>
        private bool LevelChange(List<Strand> strands, XYZ target, Fall fall, XYZ direction, string way, double heightMm, double angle, double leadMm, bool started)
        {
            Strand leader = strands[0];
            XYZ flat = fall.Flat(Flatten(target, leader.CurrentEnd, view), leader.CurrentEnd);
            double totalMm = SoCore.FtToMm((flat - leader.CurrentEnd).DotProduct(direction));
            if (totalMm <= 0.0)
            {
                leader.Record.Problem("That click is behind the run. Click ahead of the way it is going.");
                return false;
            }
            // the height is never given up: the run on shortens, then the angle steepens
            SoFit fit = SoCore.FitLevelChange(totalMm, heightMm, angle, leadMm);
            if (!fit.Ok)
            {
                leader.Record.Problem(fit.Reason);
                return false;
            }
            leadMm = fit.LeadMm;
            angle = fit.AngleDeg;
            if (fit.Changed.Count > 0) leader.Record.Note("Fitted into the " + SoCore.F0(totalMm) + "mm there was: " + string.Join(", ", fit.Changed) + ".");
            log.Add("level change: " + way + " " + SoCore.F0(heightMm) + "mm at " + SoCore.G(angle) + " deg, run on " + SoCore.F0(leadMm) + "mm, landing " +
                    SoCore.F0(fit.LandingMm) + "mm of " + SoCore.F0(totalMm) + "mm");

            // 1 - run on
            if (leadMm > 0.0 || !started)
            {
                XYZ corner = fall.Drop(leader.CurrentEnd, leader.CurrentEnd + direction.Multiply(SoCore.MmToFt(leadMm)));
                var step = new SoStep { Ok = true, Straight = true, Corner = corner, Target = corner, Direction = direction, AngleDeg = 90.0, KeptMm = leadMm };
                if (!Lay(strands, step, direction, started, fall)) return false;
            }
            // 2 - up or down
            if (!Rise(strands, direction, heightMm, way, angle, leader.Record)) return false;
            // 3 - straight on to the click
            return RunOn(strands, direction, flat, fall);
        }

        /// <summary>The level piece that leaves a rise and runs to the click.</summary>
        private bool RunOn(List<Strand> strands, XYZ direction, XYZ flat, Fall fall)
        {
            Strand leader = strands[0];
            double reach = (flat - leader.CurrentEnd).DotProduct(direction);
            if (SoCore.FtToMm(reach) < MinLegMm)
            {
                leader.Record.Problem("There is no room left past the rise to land on.");
                return false;
            }
            foreach (Strand strand in strands)
            {
                XYZ start = strand.CurrentEnd;
                XYZ landing = fall.Drop(start, start + direction.Multiply(reach));
                Element leg = SoModel.CopyPiece(doc, strand.Current, start, landing);
                if (leg == null)
                {
                    strand.Record.Problem("The landing length would not be created.");
                    return false;
                }
                doc.Regenerate();
                string trouble;
                if (SoModel.PlaceElbow(doc, strand.Current, leg, start, out trouble) == null && trouble.Length > 0) strand.Record.Problem(trouble);
                strand.Record.Created.Add(leg.Id.Value);
                strand.Current = leg;
                strand.AnchorStart = start;
                strand.CurrentEnd = landing;
                strand.OnRiser = false;
            }
            return true;
        }

        /// <summary>The first horizontal piece after a riser: it starts AT the riser's end, with each strand's landing offset to match.</summary>
        private XYZ LayFromRiser(List<Strand> strands, XYZ target, Fall fall)
        {
            Strand leader = strands[0];
            XYZ start0 = leader.CurrentEnd;
            XYZ flat = fall.Flat(Flatten(target, start0, view), start0);
            if (SoCore.FtToMm((flat - start0).GetLength()) < MinLegMm)
            {
                leader.Record.Problem("That is too close to the riser to run from.");
                return null;
            }
            XYZ legDirection = fall.FlattenDirection((flat - start0).Normalize());
            foreach (Strand strand in strands)
            {
                XYZ start = strand.CurrentEnd;
                XYZ landing = flat;
                if (strand.Lateral != 0 || strand.ThroughPlane != 0)
                    landing = SoCore.OffsetEnd(flat, legDirection, normal, strand.Lateral, strand.ThroughPlane);
                landing = fall.Drop(start, landing);
                Element leg = SoModel.CopyPiece(doc, strand.Current, start, landing);
                if (leg == null)
                {
                    strand.Record.Problem("The new length would not be created.");
                    return null;
                }
                doc.Regenerate();
                string trouble;
                if (SoModel.PlaceElbow(doc, strand.Current, leg, start, out trouble) == null && trouble.Length > 0) strand.Record.Problem(trouble);
                strand.Record.Created.Add(leg.Id.Value);
                strand.Current = leg;
                strand.AnchorStart = start;
                strand.CurrentEnd = landing;
                strand.OnRiser = false;
            }
            return legDirection;
        }

        /// <summary>Where each strand sits (split into across and through the routing plane), and which end it leaves.</summary>
        private void Begin(List<Strand> strands, List<Element> elements, Element leader, XYZ direction)
        {
            XYZ side = normal.CrossProduct(direction);
            XYZ baseEnd = BehindEnd(leader, direction);
            for (int i = 0; i < strands.Count; i++)
            {
                XYZ gap = BehindEnd(elements[i], direction) - baseEnd;
                gap = gap - direction.Multiply(gap.DotProduct(direction));
                strands[i].Lateral = gap.DotProduct(side);
                strands[i].ThroughPlane = gap.DotProduct(normal);
                strands[i].AnchorStart = BehindEnd(strands[i].Element, direction);
                strands[i].CurrentEnd = AheadEnd(strands[i].Element, direction);
            }
        }

        /// <summary>Which way along the runs the route heads, decided by the first click.</summary>
        private XYZ BankDirection(Element leader, XYZ target)
        {
            XYZ axis = SoModel.AxisOf(leader);
            XYZ[] e = SoModel.LocationLine(leader);
            XYZ middle = e[0] + (e[1] - e[0]).Multiply(0.5);
            XYZ flat = Flatten(target, middle, view);
            return (flat - middle).DotProduct(axis) >= 0 ? axis : axis.Negate();
        }

        /// <summary>Extend, bend and run out - for every strand at once, each on its own gradient from its own fixed end.</summary>
        private bool Lay(List<Strand> strands, SoStep step, XYZ legIn, bool started, Fall fall)
        {
            XYZ legOut = step.Straight ? legIn : step.Direction;
            foreach (Strand strand in strands)
            {
                XYZ corner, target;
                if (strand.Lateral != 0 || strand.ThroughPlane != 0)
                {
                    XYZ[] route = SoCore.StrandRoute(step.Corner, step.Target, legIn, legOut, normal, strand.Lateral, strand.ThroughPlane);
                    corner = route[0];
                    target = route[1];
                }
                else
                {
                    corner = step.Corner;
                    target = step.Target;
                }
                if (fall.Live)
                {
                    corner = fall.Drop(strand.AnchorStart, corner);
                    target = fall.Drop(corner, target);
                }
                if (!started)
                {
                    Element current;
                    XYZ anchorStart;
                    if (!FirstStep(strand.Element, corner, legIn, strand.Record, out current, out anchorStart))
                    {
                        strand.Record.Ok = false;
                        return false;
                    }
                    strand.Current = current;
                    strand.AnchorStart = anchorStart;
                }
                if (!Extend(strand.Current, strand.AnchorStart, corner))
                {
                    strand.Record.Problem("That length would not stretch to the corner.");
                    return false;
                }
                if (step.Straight)
                {
                    strand.CurrentEnd = corner;
                    continue;
                }
                Element leg = SoModel.CopyPiece(doc, strand.Current, corner, target);
                if (leg == null)
                {
                    strand.Record.Problem("The new length would not be created.");
                    return false;
                }
                doc.Regenerate();
                string trouble;
                if (SoModel.PlaceElbow(doc, strand.Current, leg, corner, out trouble) == null && trouble.Length > 0) strand.Record.Problem(trouble);
                strand.Record.Created.Add(leg.Id.Value);
                strand.Current = leg;
                strand.AnchorStart = corner;
                strand.CurrentEnd = target;
                strand.OnRiser = false;
            }
            if (step.Straight)
            {
                doc.Regenerate();
                strands[0].Record.Note("Carried straight on.");
            }
            return true;
        }
    }
}
