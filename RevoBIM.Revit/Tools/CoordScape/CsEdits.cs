using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace RevoBIM.Tools.CoordScape
{
    /// <summary>
    /// The changes the viewer asks for (CsAsk): which ones each element allows, and moving, copying, rotating and splitting host elements, and
    /// placing a coordination issue family. Each change is one transaction named after it; nothing is kept of one that fails.
    /// </summary>
    internal static class CsEdits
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
                    case "can": answer.Can = Can(doc, ask.Ids, out string why); answer.Text = why; answer.Ok = true; answer.Lines = Properties(doc, ask.Ids); break;
                    case "move": case "copy": Move(doc, ask, answer); break;
                    case "rotate": Rotate(doc, ask, answer); break;
                    case "split": Split(doc, ask, answer); break;
                    case "issue": Issue(doc, ask, answer); break;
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
                case "issue": return "The coordination issue";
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
            why = string.Join("; ", reasons.Distinct().Take(4));
            return string.Join(",", can);
        }

        private static string Keep(string axes, string allowed) { return new string(axes.Where(allowed.Contains).ToArray()); }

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
            XYZ middle = Middle(all);
            XYZ way = axis == 0 ? XYZ.BasisX : axis == 1 ? XYZ.BasisY : XYZ.BasisZ;
            using (var t = new Transaction(doc, "CoordScape rotate"))
            {
                t.Start();
                Quiet(t);
                ElementTransformUtils.RotateElements(doc, all.Select(element => element.Id).ToList(), Line.CreateUnbound(middle, way), angle);
                Commit(t);
            }
            answer.Ok = true;
            answer.Text = "Turned " + Count(all.Count) + " " + (angle * 180 / Math.PI).ToString("0.#", CultureInfo.InvariantCulture) + "° about " + "XYZ"[axis] + ".";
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
        /// shows it, and 1 for a type parameter. None for several elements, or one of a link.
        /// </summary>
        private static List<string> Properties(Document doc, List<long> ids)
        {
            var lines = new List<string>();
            if (ids.Count != 1) return lines;
            Element element = doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(ids[0]));
            if (element == null) return lines;
            string Clean(string text) { return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }
            void Add(Element owner, bool type)
            {
                IList<Parameter> all;
                try { all = owner.GetOrderedParameters(); }
                catch (Exception) { all = owner.Parameters.Cast<Parameter>().ToList(); }
                foreach (Parameter one in all)
                {
                    if (one == null || one.Definition == null) continue;
                    string group = "";
                    try
                    {
                        ForgeTypeId kind = one.Definition.GetGroupTypeId();
                        if (kind != null && !string.IsNullOrEmpty(kind.TypeId)) group = LabelUtils.GetLabelForGroup(kind);
                    }
                    catch (Exception) { group = ""; }
                    if (string.IsNullOrEmpty(group)) group = "Other";
                    string value;
                    try { value = Value(doc, one); }
                    catch (Exception) { value = ""; }
                    lines.Add(Clean(group) + "\t" + Clean(one.Definition.Name) + "\t" + Clean(value) + "\t" + (type ? "1" : "0"));
                }
            }
            Add(element, false);
            Element itsType = doc.GetElement(element.GetTypeId());
            if (itsType != null) Add(itsType, true);
            return lines;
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
