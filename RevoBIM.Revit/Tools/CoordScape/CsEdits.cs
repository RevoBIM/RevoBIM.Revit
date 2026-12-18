using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.CoordScape
{
    /// <summary>
    /// The changes the viewer asks for (CsAsk): which ones each element allows, and moving, copying, rotating and splitting host elements, and
    /// placing a coordination issue family. Each change is one transaction named after it; nothing is kept of one that fails.
    /// </summary>
    internal static partial class CsEdits
    {
        /// <summary>The coordination issue family looked for when the viewer names none.</summary>
        internal const string IssueFamily = "BGL_GEN_Clash Sphere";

        internal static CsAnswer Do(Document doc, CsAsk ask)
        {
            var answer = new CsAnswer { Verb = ask.Verb, Number = ask.Number };
            try
            {
                switch (ask.Verb)
                {
                    case "can": answer.Can = Can(doc, ask.Ids, out string why) + InsertionOf(doc, ask.Ids); answer.Text = why; answer.Ok = true; answer.Lines = Properties(doc, ask.Ids); break;
                    case "families": Families(doc, answer); break;
                    case "previews": Previews(doc, ask, answer); break;
                    case "place": Place(doc, ask, answer); break;
                    case "move": case "copy": Move(doc, ask, answer); break;
                    case "rotate": Rotate(doc, ask, answer); break;
                    case "split": Split(doc, ask, answer); break;
                    case "rejoin": Rejoin(doc, ask, answer); break;
                    case "issue": Issue(doc, ask, answer); break;
                    case "param": SetParameter(doc, ask, answer); break;
                    case "spheres": Spheres(doc, ask, answer); break;
                    default: answer.Text = "Revit does not know \"" + ask.Verb + "\". Install the same RevoBIM version for Revit and the viewer."; break;
                }
            }
            catch (Exception error)
            {
                answer.Ok = false;
                answer.Text = Nice(ask.Verb) + " could not be done: " + error.Message;
                CsSession.Log("EDIT FAILED " + ask.Verb + " " + string.Join(",", ask.Ids) + ": " + error);
            }
            CsSession.Log("edit " + ask.Verb + " " + ask.Number + " of " + ask.Ids.Count + " elements: " + (answer.Ok ? "done" : "not done") + (answer.Can.Length > 0 ? " [" + answer.Can + "]" : "") + " " + answer.Text);
            return answer;
        }

        private static string Nice(string verb)
        {
            switch (verb)
            {
                case "move": return "The move";
                case "copy": return "The copy";
                case "rotate": return "The rotation";
                case "split": return "The split";
                case "rejoin": return "Rejoining";
                case "issue": return "The coordination issue";
                case "place": return "Placing it";
                case "families": return "Listing the families";
                case "param": return "Changing the parameter";
                case "spheres": return "Placing the clash spheres";
                default: return "It";
            }
        }

        private static List<Element> Elements(Document doc, IEnumerable<long> ids)
        {
            return ids.Select(id => doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(id))).Where(element => element != null).ToList();
        }

        // ============================================================ what each element allows

        /// <summary>
        /// What all the elements allow, as "move,copy,rotate:xyz,split" (rotate only about the axes listed); why some are missing in words.
        /// Pinned elements allow nothing; walls and hosted families turn only about Z; only straight walls and MEP runs split.
        /// </summary>
        internal static string Can(Document doc, IList<long> ids, out string why)
        {
            List<Element> all = Elements(doc, ids);
            var reasons = new List<string>();
            if (all.Count == 0 || all.Count < ids.Count) { why = "Elements of a linked model are changed in their own model."; return ""; }
            bool move = true, split = all.Count == 1;
            string axes = "xyz";
            foreach (Element element in all)
            {
                string name = element.Category?.Name ?? element.GetType().Name;
                if (element.Pinned) { move = false; axes = ""; reasons.Add(name + " is pinned"); continue; }
                if (element is ElementType || element.Category == null || element.ViewSpecific) { move = false; axes = ""; reasons.Add(name + " cannot be moved from here"); continue; }
                if (element.GroupId != null && element.GroupId != ElementId.InvalidElementId) { move = false; axes = ""; reasons.Add(name + " is in a group"); continue; }
                bool loose = element is MEPCurve || element is FabricationPart && ((FabricationPart)element).IsAStraight();
                if (element is Wall) axes = Keep(axes, "z");
                else if (element is FamilyInstance instance)
                {
                    if (instance.Host != null && !(instance.Host is Level)) { axes = Keep(axes, instance.Host is Wall ? "" : "z"); reasons.Add(name + " is hosted: it turns with its host"); }
                    else if (!loose) axes = Keep(axes, "z");
                }
                else if (!loose) axes = Keep(axes, "z");
                if (!IsSplittable(element)) split = false;
            }
            if (all.Count > 1) reasons.Add("one element at a time is split");
            else if (!split) reasons.Add("only straight walls, pipes, ducts, cable trays and conduits split");
            var can = new List<string>();
            if (move) { can.Add("move"); can.Add("copy"); }
            if (move && axes.Length > 0) can.Add("rotate:" + axes);
            if (move && split) can.Add("split");
            if (move && all.Count == 2 && Rejoinable(all[0], all[1]) == null) can.Add("rejoin");
            why = string.Join("; ", reasons.Distinct().Take(4));
            return string.Join(",", can);
        }

        private static string Keep(string axes, string allowed) { return new string(axes.Where(allowed.Contains).ToArray()); }

        /// <summary>
        /// ",at:x;y;z": the insertion point of the first element when it is a family placed at a point, feet. The viewer moves it from there
        /// (a cabinet from the middle of its base, say) and snaps it to what it comes up against.
        /// </summary>
        private static string InsertionOf(Document doc, IList<long> ids)
        {
            if (ids.Count == 0 || !(doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(ids[0])) is FamilyInstance one) || !(one.Location is LocationPoint at)) return "";
            XYZ p = at.Point;
            return ",at:" + string.Join(";", new[] { p.X, p.Y, p.Z }.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
        }

        private static bool IsSplittable(Element element)
        {
            if (!(element is Wall || element is MEPCurve)) return false;
            return element.Location is LocationCurve place && place.Curve is Line;
        }

        // ============================================================ move, copy, rotate

        private static void Move(Document doc, CsAsk ask, CsAnswer answer)
        {
            if (ask.Numbers.Length < 3) throw new ArgumentException("no distance came with it");
            var by = new XYZ(ask.Numbers[0], ask.Numbers[1], ask.Numbers[2]);
            if (by.GetLength() < 1e-6) { answer.Text = "Nothing to " + ask.Verb + ": the distance is nought."; return; }
            if (!Allowed(doc, ask, "move", answer)) return;
            bool copy = ask.Verb == "copy";
            using (var t = new Transaction(doc, copy ? "CoordScape copy" : "CoordScape move"))
            {
                t.Start();
                Quiet(t);
                ICollection<ElementId> made = null;
                List<ElementId> ids = ask.Ids.Select(id => RevoBIM.Helpers.RevitCompat.Id(id)).ToList();
                if (copy) made = ElementTransformUtils.CopyElements(doc, ids, by);
                else ElementTransformUtils.MoveElements(doc, ids, by);
                Commit(t);
                answer.Ok = true;
                answer.Text = (copy ? "Copied " : "Moved ") + Count(ids.Count) + " by " + Mm(by.X) + ", " + Mm(by.Y) + ", " + Mm(by.Z) + " mm (X, Y, Z)" + (copy ? ": " + made.Count + " new" : "") + ".";
            }
        }

        private static void Rotate(Document doc, CsAsk ask, CsAnswer answer)
        {
            if (ask.Numbers.Length < 2) throw new ArgumentException("no axis or angle came with it");
            int axis = (int)Math.Round(ask.Numbers[0]);
            double angle = ask.Numbers[1];
            if (axis < 0 || axis > 2) throw new ArgumentException("the axis is not X, Y or Z");
            if (Math.Abs(angle) < 1e-6) { answer.Text = "Nothing to turn: the angle is nought."; return; }
            if (!Allowed(doc, ask, "rotate:" + "xyz"[axis], answer)) return;
            List<Element> all = Elements(doc, ask.Ids);
            XYZ way = axis == 0 ? XYZ.BasisX : axis == 1 ? XYZ.BasisY : XYZ.BasisZ;
            // Each about its own middle (Space in the viewer), or all together about the middle of them all.
            bool each = ask.Numbers.Length > 2 && ask.Numbers[2] > 0.5;
            using (var t = new Transaction(doc, "CoordScape rotate"))
            {
                t.Start();
                Quiet(t);
                if (each) foreach (Element one in all) ElementTransformUtils.RotateElement(doc, one.Id, Line.CreateUnbound(Middle(new[] { one }), way), angle);
                else ElementTransformUtils.RotateElements(doc, all.Select(element => element.Id).ToList(), Line.CreateUnbound(Middle(all), way), angle);
                Commit(t);
            }
            answer.Ok = true;
            answer.Text = "Turned " + Count(all.Count) + " " + (angle * 180 / Math.PI).ToString("0.#", CultureInfo.InvariantCulture) + "° about " + "XYZ"[axis] + (each ? (all.Count > 1 ? ", each about its own middle" : " about its middle") : "") + ".";
        }

        /// <summary>The middle of the elements' boxes together.</summary>
        private static XYZ Middle(IEnumerable<Element> all)
        {
            XYZ low = null, high = null;
            foreach (Element element in all)
            {
                BoundingBoxXYZ box = element.get_BoundingBox(null);
                if (box == null) continue;
                low = low == null ? box.Min : new XYZ(Math.Min(low.X, box.Min.X), Math.Min(low.Y, box.Min.Y), Math.Min(low.Z, box.Min.Z));
                high = high == null ? box.Max : new XYZ(Math.Max(high.X, box.Max.X), Math.Max(high.Y, box.Max.Y), Math.Max(high.Z, box.Max.Z));
            }
            if (low == null) throw new InvalidOperationException("the elements have no extent to turn about");
            return (low + high) / 2;
        }

        /// <summary>Asked again here: the model may have changed since the viewer asked what the elements allow.</summary>
        private static bool Allowed(Document doc, CsAsk ask, string what, CsAnswer answer)
        {
            string can = Can(doc, ask.Ids, out string why);
            string[] has = can.Split(',');
            bool ok = what.StartsWith("rotate:", StringComparison.Ordinal)
                ? has.Any(one => one.StartsWith("rotate:", StringComparison.Ordinal) && one.Substring(7).Contains(what.Substring(7)))
                : has.Contains(what);
            if (!ok) { answer.Ok = false; answer.Can = can; answer.Text = "Revit does not allow it: " + (why.Length > 0 ? why : "these elements cannot be changed that way") + "."; }
            return ok;
        }

        // ============================================================ split with a gap

        /// <summary>
        /// One straight wall or MEP run split at the point, with the gap between the two halves. The first keeps its start and what is joined
        /// there; a copy takes the rest and what was joined at the end.
        /// </summary>
        private static void Split(Document doc, CsAsk ask, CsAnswer answer)
        {
            if (ask.Ids.Count != 1 || ask.Numbers.Length < 4) throw new ArgumentException("one element and a point are needed");
            if (!Allowed(doc, ask, "split", answer)) return;
            Element element = doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(ask.Ids[0]));
            var line = (Line)((LocationCurve)element.Location).Curve;
            XYZ a = line.GetEndPoint(0), b = line.GetEndPoint(1), way = (b - a).Normalize();
            double length = line.Length, gap = Math.Max(0, ask.Numbers[3]);
            double at = (new XYZ(ask.Numbers[0], ask.Numbers[1], ask.Numbers[2]) - a).DotProduct(way);
            const double least = 1.0 / 12; // an inch left either side
            if (at - gap / 2 < least || at + gap / 2 > length - least)
            {
                answer.Text = "That is too near an end of the " + (element.Category?.Name ?? "element").ToLowerInvariant() + " to split there with a " + Mm(gap) + " mm gap.";
                return;
            }
            XYZ end1 = a + way * (at - gap / 2), start2 = a + way * (at + gap / 2);
            using (var t = new Transaction(doc, "CoordScape split"))
            {
                t.Start();
                Quiet(t);
                // What is joined at the end goes to the second half.
                Connector endOld = element is MEPCurve run ? Nearest(run.ConnectorManager, b) : null;
                List<Connector> joined = endOld != null && endOld.IsConnected ? endOld.AllRefs.Cast<Connector>().Where(c => c.Owner.Id != element.Id && c.ConnectorType != ConnectorType.Logical).ToList() : new List<Connector>();
                foreach (Connector other in joined) endOld.DisconnectFrom(other);
                ElementId copyId = ElementTransformUtils.CopyElement(doc, element.Id, XYZ.Zero).First();
                Element copy = doc.GetElement(copyId);
                ((LocationCurve)element.Location).Curve = Line.CreateBound(a, end1);
                ((LocationCurve)copy.Location).Curve = Line.CreateBound(start2, b);
                int rejoined = 0;
                if (copy is MEPCurve copyRun)
                {
                    Connector endNew = Nearest(copyRun.ConnectorManager, b);
                    foreach (Connector other in joined) { try { endNew.ConnectTo(other); rejoined++; } catch (Exception) { /* left apart: said below */ } }
                }
                Commit(t);
                answer.Ok = true;
                answer.Can = "made:" + copyId.Value;
                answer.Text = "Split the " + (element.Category?.Name ?? "element").ToLowerInvariant() + " " + element.Id.Value + " with a " + Mm(gap) + " mm gap: the second half is " + copyId.Value +
                              (joined.Count > rejoined ? "; " + (joined.Count - rejoined) + " joint at its end could not be made again" : "") + ".";
            }
        }

        private static Connector Nearest(ConnectorManager manager, XYZ point)
        {
            Connector best = null;
            foreach (Connector one in manager.Connectors)
                if (one.ConnectorType == ConnectorType.End && (best == null || one.Origin.DistanceTo(point) < best.Origin.DistanceTo(point))) best = one;
            return best;
        }

        // ============================================================ rejoin

        /// <summary>Why two elements cannot be made one again; null when they can: two straight runs of one type, end to end on one line.</summary>
        private static string Rejoinable(Element one, Element two)
        {
            if (!(one is MEPCurve) || !(two is MEPCurve)) return "only pipes, ducts, cable trays and conduits are rejoined";
            if (one.GetType() != two.GetType() || one.GetTypeId() != two.GetTypeId()) return "the two are not of one type";
            if (!(((LocationCurve)one.Location).Curve is Line a) || !(((LocationCurve)two.Location).Curve is Line b)) return "only straight runs are rejoined";
            if (Math.Abs(a.Direction.DotProduct(b.Direction)) < 0.99999) return "the two do not run the same way";
            // On one line: the other's ends lie on this one's line, within a millimetre or so.
            Line along = Line.CreateUnbound(a.GetEndPoint(0), a.Direction);
            if (along.Distance(b.GetEndPoint(0)) > 0.005 || along.Distance(b.GetEndPoint(1)) > 0.005) return "the two are not on one line";
            if (one is MEPCurve r1 && two is MEPCurve r2 && (Math.Abs(Size(r1) - Size(r2)) > 1e-4)) return "the two are not the same size";
            return null;
        }

        private static double Size(MEPCurve run)
        {
            try { return run.Diameter; } catch (Exception) { }
            try { return run.Width * 1000 + run.Height; } catch (Exception) { }
            return 0;
        }

        /// <summary>
        /// Two halves of a run (as Split with gap leaves them, or any two in line) made one again: the first runs on to the second's far end, takes
        /// what was joined there, and the second goes with any union or coupling left between them. One transaction.
        /// </summary>
        private static void Rejoin(Document doc, CsAsk ask, CsAnswer answer)
        {
            List<Element> all = Elements(doc, ask.Ids);
            if (all.Count != 2) { answer.Text = "Select the two halves to rejoin, and only them."; return; }
            if (!Allowed(doc, ask, "rejoin", answer)) return;
            string why = Rejoinable(all[0], all[1]);
            if (why != null) { answer.Text = "Cannot rejoin: " + why + "."; return; }
            var keep = (MEPCurve)all[0];
            var gone = (MEPCurve)all[1];
            Line a = (Line)((LocationCurve)keep.Location).Curve, b = (Line)((LocationCurve)gone.Location).Curve;
            // The two ends furthest apart stay; the two near each other are the gap.
            XYZ[] ka = { a.GetEndPoint(0), a.GetEndPoint(1) }, kb = { b.GetEndPoint(0), b.GetEndPoint(1) };
            int bestA = 0, bestB = 0;
            double most = -1;
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    if (ka[i].DistanceTo(kb[j]) > most) { most = ka[i].DistanceTo(kb[j]); bestA = i; bestB = j; }
            XYZ stays = ka[bestA], reach = kb[bestB], nearA = ka[1 - bestA], nearB = kb[1 - bestB];
            double gap = nearA.DistanceTo(nearB);
            using (var t = new Transaction(doc, "CoordScape rejoin"))
            {
                t.Start();
                Quiet(t);
                // What the second was joined to at its far end; a union or coupling between the two, which goes.
                Connector farEnd = Nearest(gone.ConnectorManager, reach);
                List<Connector> joined = farEnd != null && farEnd.IsConnected ? farEnd.AllRefs.Cast<Connector>().Where(c => c.Owner.Id != gone.Id && c.ConnectorType != ConnectorType.Logical).ToList() : new List<Connector>();
                var between = new HashSet<ElementId>();
                Connector nearEnd = Nearest(keep.ConnectorManager, nearA);
                if (nearEnd != null && nearEnd.IsConnected)
                    foreach (Connector other in nearEnd.AllRefs.Cast<Connector>())
                        if (other.Owner is FamilyInstance fitting && fitting.MEPModel?.ConnectorManager?.Connectors.Size == 2) between.Add(fitting.Id);
                foreach (Connector other in joined) farEnd.DisconnectFrom(other);
                doc.Delete(gone.Id);
                foreach (ElementId id in between) if (doc.GetElement(id) != null) doc.Delete(id);
                // The first keeps its own direction, so its connectors keep their meaning.
                ((LocationCurve)keep.Location).Curve = bestA == 0 ? Line.CreateBound(stays, reach) : Line.CreateBound(reach, stays);
                Connector newEnd = Nearest(keep.ConnectorManager, reach);
                int made = 0;
                foreach (Connector other in joined)
                {
                    try { if (other.Owner.IsValidObject && !other.IsConnectedTo(newEnd)) { newEnd.ConnectTo(other); made++; } }
                    catch (Exception) { /* left apart: said below */ }
                }
                Commit(t);
                answer.Ok = true;
                answer.Text = "Rejoined the " + (keep.Category?.Name ?? "run").ToLowerInvariant() + " " + keep.Id.Value + " over a " + Mm(gap) + " mm gap" + (between.Count > 0 ? ", the union between them taken out" : "") +
                              (joined.Count > made ? "; " + (joined.Count - made) + " joint at the far end could not be made again" : "") + ".";
            }
        }

        // ============================================================ RevoBIM tools started from the viewer

        /// <summary>
        /// A RevoBIM tool from the viewer's ribbon: the viewer's selection made Revit's, the tool's button pressed (PostCommand, as a click on the
        /// ribbon does), and Revit brought to the front for the tool's clicks. The tool runs once this ends; what it changes goes to the viewer.
        /// ask.Text: the button's panel and its name, as in installer\shortcuts.txt ("Coordination%RevoBIM_ModelTools|RevoBIM_Align3D").
        /// </summary>
        internal static CsAnswer Run(UIApplication uiapp, Document doc, CsAsk ask, View3D shown = null)
        {
            var answer = new CsAnswer { Verb = ask.Verb, Number = ask.Number };
            try
            {
                string[] parts = (ask.Text ?? "").Split('|');
                if (parts.Length != 2 || !parts[1].StartsWith("RevoBIM_", StringComparison.Ordinal) || parts[0].IndexOfAny(new[] { '\\', '/' }) >= 0)
                    throw new ArgumentException("no RevoBIM button was named");
                string panel = parts[0], button = parts[1];
                string id = string.Concat(Enumerable.Repeat("CustomCtrl_%", 2 + panel.Count(c => c == '%'))) + "RevoBIM%" + panel + "%" + button;
                RevitCommandId command = RevitCommandId.LookupCommandId(id);
                if (command == null) throw new InvalidOperationException("Revit has no button " + button + " (" + id + ")");
                UIDocument open = uiapp.ActiveUIDocument;
                if (open == null || !open.Document.Equals(doc)) throw new InvalidOperationException("the model is not the one open in Revit now");
                var ids = ask.Ids.Select(one => RevoBIM.Helpers.RevitCompat.Id(one)).Where(one => doc.GetElement(one) != null).ToList();
                open.Selection.SetElementIds(ids);
                RevoBIM.Helpers.Preselect.HandOver(doc, ids);
                bool clicks = ask.Numbers.Length > 0 && ask.Numbers[0] > 0.5;
                // Clicks wanted in Revit: its 3D view zoomed in on the selection first, so what is to be clicked is there.
                if (clicks) { try { ZoomTo(open, ids, shown); } catch (Exception error) { CsSession.Log("zoom before the tool failed: " + error.Message); } }
                uiapp.PostCommand(command);
                if (clicks) Front(uiapp.MainWindowHandle);
                answer.Ok = true;
                answer.Can = "revit";
                answer.Text = (ask.About.Length > 0 ? ask.About : "The tool") + (clicks ? " is running in Revit with " + Count(ids.Count) + " selected: finish it there. What it changes comes back here." : " is done in Revit on " + Count(ids.Count) + ". The change comes back here.");
                CsSession.Log("run " + id + " with " + ids.Count + " selected");
            }
            catch (Exception error)
            {
                answer.Ok = false;
                answer.Text = "The tool could not be started: " + error.Message;
                CsSession.Log("RUN FAILED " + ask.Text + ": " + error);
            }
            return answer;
        }

        /// <summary>
        /// Show in 3D view: the viewer's selection made Revit's, Revit's 3D view (the one shown here, when another view is active) zoomed in on it,
        /// and Revit brought to the front. The viewer stops keeping itself in front.
        /// </summary>
        internal static CsAnswer Show(UIApplication uiapp, Document doc, CsAsk ask, View3D shown)
        {
            var answer = new CsAnswer { Verb = ask.Verb, Number = ask.Number };
            try
            {
                UIDocument open = uiapp.ActiveUIDocument;
                if (open == null || !open.Document.Equals(doc)) throw new InvalidOperationException("the model is not the one open in Revit now");
                var ids = ask.Ids.Select(one => RevoBIM.Helpers.RevitCompat.Id(one)).Where(one => doc.GetElement(one) != null).ToList();
                if (ids.Count == 0) throw new InvalidOperationException("none of the elements is in the model");
                open.Selection.SetElementIds(ids);
                string where = ZoomTo(open, ids, shown);
                Front(uiapp.MainWindowHandle);
                answer.Ok = true;
                answer.Can = "revit";
                answer.Text = "Shown in Revit (" + where + "), " + Count(ids.Count) + " selected. Always in front is off.";
                CsSession.Log("show " + ids.Count + " in " + where);
            }
            catch (Exception error)
            {
                answer.Ok = false;
                answer.Text = "Revit could not show them: " + error.Message;
                CsSession.Log("SHOW FAILED: " + error);
            }
            return answer;
        }

        /// <summary>
        /// Revit's view zoomed in on the elements: the 3D view the viewer shows made active when another view is, then zoomed to the elements'
        /// boxes with some room round them. A view that is not 3D shows them as Revit's own Show Elements does. Returns the view's name.
        /// </summary>
        internal static string ZoomTo(UIDocument open, ICollection<ElementId> ids, View3D shown)
        {
            Document doc = open.Document;
            if (!(open.ActiveView is View3D) && shown != null && shown.IsValidObject && !shown.IsTemplate)
            {
                try { open.ActiveView = shown; } catch (Exception error) { CsSession.Log("the 3D view could not be made active: " + error.Message); }
            }
            View view = open.ActiveView;
            XYZ low = null, high = null;
            foreach (ElementId id in ids)
            {
                BoundingBoxXYZ box = doc.GetElement(id)?.get_BoundingBox(null);
                if (box == null) continue;
                XYZ a = box.Transform.OfPoint(box.Min), b = box.Transform.OfPoint(box.Max);
                XYZ lo = new XYZ(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)), hi = new XYZ(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
                low = low == null ? lo : new XYZ(Math.Min(low.X, lo.X), Math.Min(low.Y, lo.Y), Math.Min(low.Z, lo.Z));
                high = high == null ? hi : new XYZ(Math.Max(high.X, hi.X), Math.Max(high.Y, hi.Y), Math.Max(high.Z, hi.Z));
            }
            UIView ui = view is View3D ? open.GetOpenUIViews().FirstOrDefault(one => one.ViewId == view.Id) : null;
            if (ui == null || low == null) { open.ShowElements(ids); return view.Name; }
            // Room round them: as much again as they are big, and at least 3 ft, so what they meet is seen too.
            XYZ size = high - low, room = new XYZ(Math.Max(size.X * 0.6, 3), Math.Max(size.Y * 0.6, 3), Math.Max(size.Z * 0.6, 3));
            ui.ZoomAndCenterRectangle(low - room, high + room);
            return view.Name;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);

        /// <summary>
        /// A tool started from the viewer is done (Revit is idle again): the viewer is told, so it comes back to the front. Not over another
        /// answer the viewer has not read yet: false, and it is told at the next idle.
        /// </summary>
        internal static bool TellRan(string live)
        {
            string file = CsLive.DoneOf(live);
            if (File.Exists(file)) return false;
            AllowSetForegroundWindow(-1);
            new CsAnswer { Verb = "ran", Number = 0, Ok = true, Text = "The tool is done in Revit." }.Write(file);
            return true;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

        /// <summary>Ctrl and a key pressed and let go, for the window in front. Ctrl is not pressed again while it is still held down.</summary>
        private static void PressKeys(byte key)
        {
            const byte Ctrl = 0x11; const uint Up = 0x0002;
            bool held = (GetAsyncKeyState(Ctrl) & 0x8000) != 0;
            if (!held) keybd_event(Ctrl, 0x1D, 0, UIntPtr.Zero);
            keybd_event(key, 0, 0, UIntPtr.Zero);
            keybd_event(key, 0, Up, UIntPtr.Zero);
            if (!held) keybd_event(Ctrl, 0x1D, Up, UIntPtr.Zero);
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int how);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);

        /// <summary>Revit's window in front, restored when it was minimised, for the tool's clicks.</summary>
        private static void Front(IntPtr window)
        {
            if (window == IntPtr.Zero) return;
            if (IsIconic(window)) ShowWindow(window, 9);
            SetForegroundWindow(window);
        }

        // ============================================================ undo and redo (CoordScape 1.10)

        /// <summary>Revit's own Undo or Redo pressed (ask.Verb "undo" or "redo"), as Ctrl + Z does in Revit: the last change, whoever made it.</summary>
        internal static CsAnswer Undo(UIApplication uiapp, Document doc, CsAsk ask)
        {
            var answer = new CsAnswer { Verb = ask.Verb, Number = ask.Number };
            try
            {
                UIDocument open = uiapp.ActiveUIDocument;
                if (open == null || !open.Document.Equals(doc)) throw new InvalidOperationException("the model is not the one open in Revit now");
                bool back = ask.Verb == "undo";
                // Revit lets no add-in post its Undo or Redo (they are not PostableCommands), so they are pressed as Ctrl + Z and Ctrl + Y are in
                // Revit (CoordScape 1.10.2): Revit brought to the front, the keys sent, and Revit does them once this ask is done. The viewer comes
                // back when Revit is idle again, as after a RevoBIM tool.
                IntPtr main = uiapp.MainWindowHandle;
                if (main == IntPtr.Zero) throw new InvalidOperationException("Revit's window was not found");
                Front(main);
                PressKeys(back ? (byte)0x5A : (byte)0x59);
                answer.Ok = true;
                answer.Can = "revit";
                answer.Text = back ? "Undoing the last change in Revit: it comes back here." : "Redoing in Revit: it comes back here.";
                CsSession.Log(ask.Verb + " pressed in Revit (Ctrl + " + (back ? "Z" : "Y") + ")");
            }
            catch (Exception error)
            {
                answer.Ok = false;
                answer.Text = (ask.Verb == "undo" ? "Undo" : "Redo") + " could not be done: " + error.Message + ".";
                CsSession.Log(ask.Verb.ToUpperInvariant() + " FAILED: " + error.Message);
            }
            return answer;
        }

        // ============================================================ clash spheres (CoordScape 1.10)

        /// <summary>
        /// The coordination issue family at each clash Clash Analysis sends: Numbers, whether it may be loaded, then each point (feet, Revit's);
        /// About, a line for each: the group it goes in (the clash test and the time), a tab, its comment. The spheres of each test are made one
        /// group, named so; the family is loaded from the file in Text when the project does not have it.
        /// </summary>
        private static void Spheres(Document doc, CsAsk ask, CsAnswer answer)
        {
            if (doc.IsFamilyDocument) { answer.Text = "Clash spheres go in a project, not a family."; return; }
            // One line for each clash: the ask file keeps About on one line, so they are separated by U+001E (CoordScape 1.10.1).
            string[] lines = (ask.About ?? "").Split(new[] { '\u001e', '\n' }, StringSplitOptions.None);
            int count = (ask.Numbers.Length - 1) / 3;
            if (count < 1) throw new ArgumentException("no clashes came with it");
            string file = Environment.ExpandEnvironmentVariables((ask.Text ?? "").Trim().Trim('"'));
            string name = file.Length > 0 ? Path.GetFileNameWithoutExtension(file) : IssueFamily;
            bool mayLoad = ask.Numbers[0] > 0.5;
            FamilySymbol symbol = Symbol(doc, name);
            List<Level> levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(one => one.ProjectElevation).ToList();
            var groups = new Dictionary<string, List<ElementId>>();
            using (var t = new Transaction(doc, "CoordScape clash spheres"))
            {
                t.Start();
                Quiet(t);
                if (symbol == null)
                {
                    if (!mayLoad || file.Length == 0 || !File.Exists(file)) { answer.Can = "nofamily"; answer.Text = "The family " + name + " is not loaded in " + doc.Title + (file.Length > 0 && !File.Exists(file) ? ", and " + file + " is not there" : "") + ". Choose it in the viewer's Settings."; return; }
                    if (!doc.LoadFamily(file, out Family family) || family == null) { answer.Text = "Revit could not load " + file + "."; return; }
                    symbol = family.GetFamilySymbolIds().Select(id => doc.GetElement(id) as FamilySymbol).FirstOrDefault(one => one != null);
                    if (symbol == null) { answer.Text = name + " was loaded but has no type to place."; return; }
                }
                if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
                for (int k = 0; k < count; k++)
                {
                    var point = new XYZ(ask.Numbers[1 + k * 3], ask.Numbers[2 + k * 3], ask.Numbers[3 + k * 3]);
                    Level level = levels.LastOrDefault(one => one.ProjectElevation <= point.Z + 1e-6) ?? levels.FirstOrDefault();
                    FamilyInstance placed = null;
                    try { placed = level != null ? doc.Create.NewFamilyInstance(point, symbol, level, StructuralType.NonStructural) : doc.Create.NewFamilyInstance(point, symbol, StructuralType.NonStructural); }
                    catch (Exception) { try { placed = doc.Create.NewFamilyInstance(point, symbol, StructuralType.NonStructural); } catch (Exception error) { CsSession.Log("clash sphere " + (k + 1) + " not placed: " + error.Message); continue; } }
                    doc.Regenerate();
                    if (placed.Location is LocationPoint at && at.Point.DistanceTo(point) > 1e-3) ElementTransformUtils.MoveElement(doc, placed.Id, point - at.Point);
                    string[] parts = (k < lines.Length ? lines[k] : "Clash spheres").Split(new[] { '\t' }, 2);
                    string comment = parts.Length > 1 ? parts[1] : "";
                    Parameter comments = placed.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                    if (comments != null && !comments.IsReadOnly && comment.Length > 0) comments.Set(comment.Length > 250 ? comment.Substring(0, 247) + "..." : comment);
                    string group = parts[0].Trim();
                    if (!groups.TryGetValue(group, out List<ElementId> some)) groups[group] = some = new List<ElementId>();
                    some.Add(placed.Id);
                }
                doc.Regenerate();
                var made = new List<string>();
                foreach (var pair in groups)
                {
                    if (pair.Value.Count == 0) continue;
                    Group g = doc.Create.NewGroup(pair.Value);
                    string wanted = GroupName(pair.Key), named = wanted;
                    var taken = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(GroupType)).Select(one => one.Name), StringComparer.OrdinalIgnoreCase);
                    for (int n = 2; taken.Contains(named); n++) named = wanted + " (" + n + ")";
                    try { g.GroupType.Name = named; } catch (Exception error) { CsSession.Log("group not named " + named + ": " + error.Message); }
                    made.Add(named + " (" + pair.Value.Count + ")");
                }
                Commit(t);
                int placedAll = groups.Values.Sum(v => v.Count);
                answer.Ok = placedAll > 0;
                answer.Text = placedAll == 0 ? "No clash sphere could be placed." : Count(placedAll).Replace("element", "clash sphere") + " placed, grouped as " + string.Join(", ", made) + ".";
            }
        }

        /// <summary>A group type name Revit takes: no characters it refuses.</summary>
        private static string GroupName(string text)
        {
            string clean = new string((text ?? "").Select(c => "\\:{}[]|;<>?`~".IndexOf(c) >= 0 ? '-' : c).ToArray()).Trim();
            return clean.Length > 0 ? clean : "Clash spheres";
        }

        // ============================================================ coordination issue

        /// <summary>
        /// The coordination issue family placed at the point the viewer worked out (where the elements' boxes overlap, or the middle of them all),
        /// with the elements named in its Comments. When the family is not in the project the answer says "nofamily", and the viewer asks
        /// whether to load it; asked again with leave to, it is loaded from the file named.
        /// </summary>
        private static void Issue(Document doc, CsAsk ask, CsAnswer answer)
        {
            if (ask.Numbers.Length < 3) throw new ArgumentException("no point came with it");
            if (doc.IsFamilyDocument) { answer.Text = "A coordination issue goes in a project, not a family."; return; }
            string file = Environment.ExpandEnvironmentVariables((ask.Text ?? "").Trim().Trim('"'));
            string name = file.Length > 0 ? Path.GetFileNameWithoutExtension(file) : IssueFamily;
            bool mayLoad = ask.Numbers.Length > 3 && ask.Numbers[3] > 0.5;
            FamilySymbol symbol = Symbol(doc, name);
            using (var t = new Transaction(doc, "CoordScape coordination issue"))
            {
                t.Start();
                Quiet(t);
                if (symbol == null)
                {
                    if (!mayLoad)
                    {
                        answer.Can = "nofamily";
                        answer.Text = "The family " + name + " is not loaded in " + doc.Title + ".";
                        return;
                    }
                    if (file.Length == 0 || !File.Exists(file)) { answer.Can = "nofamily"; answer.Text = "The family file " + (file.Length > 0 ? file : name + ".rfa") + " is not there. Choose it in the viewer's Settings."; return; }
                    if (!doc.LoadFamily(file, out Family family) || family == null) { answer.Text = "Revit could not load " + file + "."; return; }
                    symbol = family.GetFamilySymbolIds().Select(id => doc.GetElement(id) as FamilySymbol).FirstOrDefault(one => one != null);
                    if (symbol == null) { answer.Text = name + " was loaded but has no type to place."; return; }
                    CsSession.Log("coordination issue family loaded from " + file);
                }
                if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
                var point = new XYZ(ask.Numbers[0], ask.Numbers[1], ask.Numbers[2]);
                Level level = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(one => one.Elevation)
                                  .LastOrDefault(one => one.Elevation <= point.Z + 1e-6)
                              ?? new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(one => one.Elevation).FirstOrDefault();
                FamilyInstance placed = null;
                Exception trouble = null;
                if (level != null)
                {
                    try { placed = doc.Create.NewFamilyInstance(point, symbol, level, StructuralType.NonStructural); }
                    catch (Exception error) { trouble = error; }
                }
                if (placed == null)
                {
                    try { placed = doc.Create.NewFamilyInstance(point, symbol, StructuralType.NonStructural); }
                    catch (Exception error) { trouble = error; }
                }
                if (placed == null) throw new InvalidOperationException("Revit placed nothing: " + trouble?.Message);
                doc.Regenerate();
                // Where Revit put it is checked: some families take the level's height and not the point's.
                if (placed.Location is LocationPoint at && at.Point.DistanceTo(point) > 1e-3) ElementTransformUtils.MoveElement(doc, placed.Id, point - at.Point);
                string comment = "CoordScape coordination issue: " + (ask.About.Length > 0 ? ask.About : string.Join(", ", ask.Ids));
                Parameter comments = placed.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                if (comments != null && !comments.IsReadOnly) comments.Set(comment.Length > 250 ? comment.Substring(0, 247) + "..." : comment);
                Commit(t);
                answer.Ok = true;
                answer.Text = "Coordination issue " + placed.Id.Value + " (" + name + ") placed" + (level != null ? " on " + level.Name : "") + ".";
            }
        }

        private static FamilySymbol Symbol(Document doc, string family)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Where(one => string.Equals(one.FamilyName, family, StringComparison.OrdinalIgnoreCase)).OrderBy(one => one.Name).FirstOrDefault();
        }

        // ============================================================ small things

        private static void Commit(Transaction t)
        {
            if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit undid it: " + (lastError ?? "it gave no reason"));
        }

        [ThreadStatic] private static string lastError;

        /// <summary>No dialog in Revit while the viewer is in front: warnings are cleared, and an error undoes the change and is told in the viewer.</summary>
        private static void Quiet(Transaction t)
        {
            lastError = null;
            FailureHandlingOptions options = t.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(new Quietly());
            options.SetClearAfterRollback(true);
            t.SetFailureHandlingOptions(options);
        }

        private sealed class Quietly : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor failures)
            {
                bool error = false;
                foreach (FailureMessageAccessor one in failures.GetFailureMessages())
                {
                    if (one.GetSeverity() == FailureSeverity.Warning) failures.DeleteWarning(one);
                    else { error = true; if (lastError == null) lastError = one.GetDescriptionText(); }
                }
                return error ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }
        }

        private static string Mm(double feet) { return (feet * 304.8).ToString("0.#", CultureInfo.InvariantCulture); }

        private static string Count(int n) { return n == 1 ? "1 element" : n + " elements"; }

        /// <summary>
        /// One element's parameters, then its type's, in the order and the groups of Revit's Properties palette: group, name, value as Revit
        /// shows it, 1 for a type parameter, how it can be changed from the viewer (s text, n number with units, i whole number, b yes/no,
        /// "" not) and the parameter's id. For several elements (CoordScape 1.9): the instance parameters they all have, the value where they
        /// agree, else "<varies>". None for one of a link.
        /// </summary>
        private static List<string> Properties(Document doc, List<long> ids)
        {
            var lines = new List<string>();
            List<Element> all = Elements(doc, ids.Take(500));
            if (all.Count == 0 || all.Count < Math.Min(ids.Count, 500)) return lines;
            string Clean(string text) { return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }
            string GroupOf(Parameter one)
            {
                string group = "";
                try
                {
                    ForgeTypeId kind = one.Definition.GetGroupTypeId();
                    if (kind != null && !string.IsNullOrEmpty(kind.TypeId)) group = LabelUtils.GetLabelForGroup(kind);
                }
                catch (Exception) { group = ""; }
                return string.IsNullOrEmpty(group) ? "Other" : group;
            }
            string ValueOf(Parameter one) { try { return Value(doc, one); } catch (Exception) { return ""; } }
            void Add(Element owner, bool type)
            {
                foreach (Parameter one in Ordered(owner))
                {
                    if (one == null || one.Definition == null) continue;
                    string edit = type ? "" : Editable(one);
                    lines.Add(Clean(GroupOf(one)) + "\t" + Clean(one.Definition.Name) + "\t" + Clean(ValueOf(one)) + "\t" + (type ? "1" : "0") + "\t" + edit + "\t" + one.Id.Value.ToString(CultureInfo.InvariantCulture) + (edit == "w" ? "\t" + Worksets(doc) : ""));
                }
            }
            if (all.Count == 1)
            {
                Add(all[0], false);
                Element itsType = doc.GetElement(all[0].GetTypeId());
                if (itsType != null) Add(itsType, true);
                return lines;
            }
            // Several: those of the first that every other has too, by id.
            var others = all.Skip(1).Select(e => Ordered(e).Where(p => p != null && p.Definition != null).GroupBy(p => p.Id.Value).ToDictionary(g => g.Key, g => g.First())).ToList();
            foreach (Parameter one in Ordered(all[0]))
            {
                if (one == null || one.Definition == null) continue;
                long key = one.Id.Value;
                if (!others.All(o => o.ContainsKey(key))) continue;
                string value = ValueOf(one);
                if (others.Any(o => ValueOf(o[key]) != value)) value = "<varies>";
                string edit = Editable(one);
                if (others.Any(o => Editable(o[key]) != edit)) edit = "";
                lines.Add(Clean(GroupOf(one)) + "\t" + Clean(one.Definition.Name) + "\t" + Clean(value) + "\t0\t" + edit + "\t" + key.ToString(CultureInfo.InvariantCulture) + (edit == "w" ? "\t" + Worksets(doc) : ""));
            }
            return lines;
        }

        private static IList<Parameter> Ordered(Element owner)
        {
            try { return owner.GetOrderedParameters(); }
            catch (Exception) { return owner.Parameters.Cast<Parameter>().ToList(); }
        }

        /// <summary>The model's own worksets, for the Workset parameter's list (CoordScape 1.10): "id=name" each, separated by "|".</summary>
        private static string Worksets(Document doc)
        {
            try
            {
                return string.Join("|", new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).ToWorksets().OrderBy(w => w.Name)
                    .Select(w => w.Id.IntegerValue.ToString(CultureInfo.InvariantCulture) + "=" + w.Name.Replace("|", "/").Replace("=", "-").Replace("\t", " ")));
            }
            catch (Exception) { return ""; }
        }

        private static bool IsWorkset(Parameter one)
        {
            return one.Definition is InternalDefinition own && own.BuiltInParameter == BuiltInParameter.ELEM_PARTITION_PARAM;
        }

        /// <summary>How the viewer may change it: s text, n number with units, i whole number, b yes/no, w a workset (a list); "" read-only or an element.</summary>
        private static string Editable(Parameter one)
        {
            try
            {
                if (one.IsReadOnly) return "";
                if (IsWorkset(one)) return one.Element != null && one.Element.Document.IsWorkshared ? "w" : "";
                switch (one.StorageType)
                {
                    case StorageType.String: return "s";
                    case StorageType.Double: return "n";
                    case StorageType.Integer: return one.Definition.GetDataType() == SpecTypeId.Boolean.YesNo ? "b" : "i";
                    default: return "";
                }
            }
            catch (Exception) { return ""; }
        }

        /// <summary>
        /// Sets an instance parameter on the elements (Text: the parameter's id, a tab, the value as typed: with or without units for a number,
        /// 1/0 or yes/no for yes/no). One transaction; the properties come back as they are now.
        /// </summary>
        private static void SetParameter(Document doc, CsAsk ask, CsAnswer answer)
        {
            string[] parts = (ask.Text ?? "").Split(new[] { '\t' }, 2);
            if (parts.Length < 2 || !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long key)) throw new ArgumentException("no parameter came with it");
            string text = parts[1].Trim();
            List<Element> all = Elements(doc, ask.Ids);
            if (all.Count == 0) { answer.Text = "Elements of a linked model are changed in their own model."; return; }
            int done = 0;
            string name = "", trouble = "";
            using (var t = new Transaction(doc, "CoordScape parameter"))
            {
                t.Start();
                Quiet(t);
                foreach (Element element in all)
                {
                    Parameter one = Ordered(element).FirstOrDefault(p => p != null && p.Id.Value == key);
                    if (one == null) { trouble = "it is not on every element"; continue; }
                    name = one.Definition.Name;
                    if (one.IsReadOnly) { trouble = name + " is read-only"; continue; }
                    bool ok;
                    switch (one.StorageType)
                    {
                        case StorageType.String: ok = one.Set(text); break;
                        case StorageType.Double:
                            ok = false;
                            try { ok = one.SetValueString(text); } catch (Exception) { ok = false; }
                            if (!ok && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double raw)) ok = one.Set(raw);
                            break;
                        case StorageType.Integer:
                            if (IsWorkset(one))
                            {
                                ok = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int workset) && one.Set(workset);
                                if (ok) text = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).ToWorksets().FirstOrDefault(w => w.Id.IntegerValue == workset)?.Name ?? text;
                            }
                            else if (one.Definition.GetDataType() == SpecTypeId.Boolean.YesNo)
                            {
                                string low = text.ToLowerInvariant();
                                ok = one.Set(low == "1" || low == "yes" || low == "true" || low == "on" ? 1 : 0);
                            }
                            else
                            {
                                ok = false;
                                try { ok = one.SetValueString(text); } catch (Exception) { ok = false; }
                                if (!ok && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int whole)) ok = one.Set(whole);
                            }
                            break;
                        default: ok = false; break;
                    }
                    if (ok) done++; else trouble = "Revit did not take \"" + text + "\" for " + name;
                }
                if (done == 0) { t.RollBack(); answer.Text = "Nothing changed: " + (trouble.Length > 0 ? trouble : "no such parameter") + "."; answer.Lines = Properties(doc, ask.Ids); return; }
                Commit(t);
            }
            answer.Ok = true;
            answer.Text = name + " set to \"" + text + "\" on " + Count(done) + (trouble.Length > 0 ? "; " + trouble : "") + ".";
            answer.Lines = Properties(doc, ask.Ids);
        }

        /// <summary>A parameter's value as Revit shows it, with its units; an element it names by that element's name.</summary>
        private static string Value(Document doc, Parameter one)
        {
            if (!one.HasValue) return "";
            switch (one.StorageType)
            {
                case StorageType.String: return one.AsString() ?? "";
                case StorageType.ElementId:
                    string shown = one.AsValueString();
                    if (!string.IsNullOrEmpty(shown)) return shown;
                    ElementId id = one.AsElementId();
                    return id == null || id == ElementId.InvalidElementId ? "" : doc.GetElement(id)?.Name ?? "";
                case StorageType.Integer: return one.AsValueString() ?? one.AsInteger().ToString(System.Globalization.CultureInfo.InvariantCulture);
                case StorageType.Double: return one.AsValueString() ?? one.AsDouble().ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                default: return "";
            }
        }
    }
}
