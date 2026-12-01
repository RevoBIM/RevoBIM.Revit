using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace RevoBIM.Tools.TagAll
{
    /// <summary>What a run reports: counts, problems (counted when repeated) and notes.</summary>
    public sealed class TaRunResult
    {
        public int Created, Deleted, Skipped, Untangled, Tidied, Views;
        public readonly List<string> Problems = new List<string>();
        public readonly List<string> Notes = new List<string>();
        private readonly Dictionary<string, int> problemCounts = new Dictionary<string, int>();
        private readonly List<string> problemOrder = new List<string>();
        public bool Cancelled;

        public void Problem(string text, int count = 1)
        {
            text = text ?? "";
            int c;
            if (!problemCounts.TryGetValue(text, out c)) problemOrder.Add(text);
            problemCounts[text] = c + count;
        }

        public void Note(string text)
        {
            text = text ?? "";
            if (!Notes.Contains(text)) Notes.Add(text);
        }

        public TaRunResult Finish()
        {
            Problems.Clear();
            foreach (string text in problemOrder.OrderBy(t => t, StringComparer.Ordinal))
            {
                int count = problemCounts[text];
                Problems.Add(count == 1 ? text : text + "  (x" + count + ")");
            }
            return this;
        }

        public string Summary
        {
            get
            {
                string text = TaCore.Summarise(Created, Deleted, Skipped, Problems.Count);
                if (Tidied > 0) text += ", " + Tidied + " tidied by Tag Tidy";
                return text;
            }
        }
    }

    public sealed class TaFamilyOptions
    {
        public bool Leader, Elbow, RemovePrevious, OnlyUntagged, Untangle, Tidy;
        public double OffsetX, OffsetY, ElbowMm;
    }

    /// <summary>One table row the run tags: the type node, the tag type and its display.</summary>
    public sealed class TaSpecRow
    {
        public TaTypeNode Node;
        public ElementId TagTypeId;
        public string TagDisplay;
    }

    public sealed class TaFamilySpec
    {
        public List<TaSpecRow> Rows;
        public List<TaViewRecord> Views;
        public TaFamilyOptions Options;
    }

    public sealed class TaRoomSpec
    {
        public TaSource Source;
        public ElementId TagTypeId;
        public string TagDisplay;
        public List<TaViewRecord> Views;
        public bool RemoveUnassigned, OnlyUntagged;
    }

    /// <summary>
    /// Every write the tool makes (port of tagall_ops.py). A run sits in a TransactionGroup and takes its transactions in chunks,
    /// so one element Revit refuses cannot roll back the rest; progress is reported only between transactions.
    /// </summary>
    public static class TaOps
    {
        // ====================== failures and dialogs ======================

        /// <summary>Warnings are deleted; anything worse rolls the transaction back and is reported by the caller.</summary>
        private sealed class WarningSwallower : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                try
                {
                    foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
                    {
                        try
                        {
                            if (failure.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(failure);
                            else return FailureProcessingResult.ProceedWithRollBack;
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                catch (Exception)
                {
                }
                return FailureProcessingResult.Continue;
            }
        }

        /// <summary>Hooked once and switched on with a flag; every dialog dismissed during a run is logged.</summary>
        private static class Suppressor
        {
            public static bool Active, Hooked;
            public static readonly List<string> Suppressed = new List<string>();

            public static void Hook(UIApplication uiapp)
            {
                if (Hooked) return;
                try
                {
                    uiapp.DialogBoxShowing += Showing;
                    Hooked = true;
                }
                catch (Exception)
                {
                    Hooked = false;
                }
            }

            private static void Showing(object sender, DialogBoxShowingEventArgs args)
            {
                if (!Active) return;
                try
                {
                    string text = args.DialogId ?? "";
                    var message = args as MessageBoxShowingEventArgs;
                    var task = args as TaskDialogShowingEventArgs;
                    if (message != null) text += " " + message.Message;
                    else if (task != null) text += " " + task.Message;
                    Suppressed.Add(text.Trim());
                    TaCore.Log("dialog suppressed: " + text.Trim());
                    args.OverrideResult(1);   // IDOK / the first button
                }
                catch (Exception)
                {
                }
            }
        }

        // ====================== transactions ======================

        /// <summary>One transaction. Throws if Revit refuses it, so the caller can retry one element at a time.</summary>
        public static void RunTransaction(Document doc, string name, Action work)
        {
            using (var t = new Transaction(doc, name))
            {
                t.Start();
                try
                {
                    FailureHandlingOptions options = t.GetFailureHandlingOptions();
                    options.SetFailuresPreprocessor(new WarningSwallower());
                    options.SetClearAfterRollback(true);
                    t.SetFailureHandlingOptions(options);
                }
                catch (Exception)
                {
                }
                try
                {
                    work();
                }
                catch (Exception)
                {
                    try
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    throw;
                }
                TransactionStatus status = t.Commit();
                if (status != TransactionStatus.Committed) throw new InvalidOperationException("Revit refused the transaction (" + status + ")");
            }
        }

        /// <summary>Who else holds an element on a workshared model, or null.</summary>
        public static string OwnedElsewhere(Document doc, ElementId id)
        {
            try
            {
                if (!doc.IsWorkshared) return null;
                if (WorksharingUtils.GetCheckoutStatus(doc, id) != CheckoutStatus.OwnedByOtherUser) return null;
                try
                {
                    string owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, id).Owner;
                    return string.IsNullOrEmpty(owner) ? "another user" : owner;
                }
                catch (Exception)
                {
                    return "another user";
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string ShortError(Exception error)
        {
            string[] lines = (error == null ? "" : error.Message ?? "").Trim().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            string text = lines.Length > 0 ? lines[lines.Length - 1] : "refused";
            if (text.Length > 160) text = text.Substring(0, 157) + "...";
            return text;
        }

        // ====================== the family run ======================

        private sealed class Item
        {
            public Element Element;
            public TaTypeNode Node;
            public ElementId TagTypeId;
            public string TagDisplay;
        }

        private sealed class Plan
        {
            public View View;
            public string Name;
            public XYZ Right, Up;
            public List<KeyValuePair<TaCore.ElemKey, Item>> ToTag;
            public List<ElementId> ToDelete;
            public int Candidates;
        }

        private sealed class Placed
        {
            public IndependentTag Tag;
            public Reference Ref;
            public string Category;
        }

        /// <summary>
        /// Create one tag with its head where it was asked for. The elbow is set later, after a regenerate, against the measured tag.
        /// </summary>
        private static Placed CreateFamilyTag(Document doc, View view, Element element, TaTypeNode node, ElementId tagTypeId, TaFamilyOptions o, XYZ right, XYZ up)
        {
            Reference reference = TaModel.ElementReference(element, node.Source);
            XYZ point = TaModel.ElementPoint(element, node.Source.Transform);
            if (point == null) throw new InvalidOperationException("the element has no location to tag from");
            XYZ head = TaCore.HeadPoint(point, right, up, o.OffsetX, o.OffsetY);
            IndependentTag tag = IndependentTag.Create(doc, tagTypeId, view.Id, reference, o.Leader, TagOrientation.Horizontal, head);
            if (tag == null) throw new InvalidOperationException("Revit returned no tag");
            try
            {
                tag.TagHeadPosition = head;
            }
            catch (Exception)
            {
            }
            if (o.Leader)
            {
                try
                {
                    tag.LeaderEndCondition = LeaderEndCondition.Attached;
                }
                catch (Exception)
                {
                }
            }
            return new Placed { Tag = tag, Ref = reference, Category = node.Category };
        }

        /// <summary>
        /// The box of each tag, measured with its leader switched off inside a SubTransaction that is rolled back - so a box is the tag
        /// itself, not its leader. Two regenerates per chunk.
        /// </summary>
        private static Dictionary<long, List<XYZ>> MeasureTagBoxes(Document doc, View view, IList<Placed> tags)
        {
            var boxes = new Dictionary<long, List<XYZ>>();
            using (var sub = new SubTransaction(doc))
            {
                sub.Start();
                try
                {
                    bool switched = false;
                    foreach (Placed p in tags)
                        if (TaModel.SetLeader(p.Tag, false)) switched = true;
                    if (switched) doc.Regenerate();
                    foreach (Placed p in tags)
                    {
                        List<XYZ> corners = TaModel.AnnotationCorners(p.Tag, view);
                        if (corners != null) boxes[p.Tag.Id.Value] = corners;
                    }
                }
                catch (Exception err)
                {
                    TaCore.Log("measuring tag boxes failed:\n" + err);
                    boxes.Clear();
                }
                finally
                {
                    try
                    {
                        sub.RollBack();   // every leader comes back with it
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            try
            {
                doc.Regenerate();
            }
            catch (Exception)
            {
            }
            return boxes;
        }

        /// <summary>Put the elbow level with where the leader meets the tag; read it back and measure it. Returns a note or null.</summary>
        private static string ApplyLeaderElbow(IndependentTag tag, Reference reference, string category, List<XYZ> corners, TaFamilyOptions o, XYZ right, XYZ up)
        {
            if (!o.Leader || !o.Elbow) return null;
            double x = o.OffsetX;
            if (o.ElbowMm <= 0) return null;
            if (TaCore.ElbowSide(x) == 0.0)
                return "The leader elbow needs a sideways offset. With X at 0 the leader runs straight to the tag and an elbow would only kink it.";
            XYZ head = TaModel.HeadPosition(tag);
            if (head == null) return category + ": Revit would not say where it put the tag head, so no elbow was set";
            XYZ anchor = TaCore.LeaderAnchor(head, right, up, corners, x);
            XYZ wanted = TaCore.ElbowPoint(anchor, right, x, o.ElbowMm);
            try
            {
                tag.SetLeaderElbow(reference, wanted);
            }
            catch (Exception)
            {
                return "Revit would not set a leader elbow on " + category + " tags in this view";
            }
            string note = null;
            if (corners == null || corners.Count == 0)
                note = category + ": the tag's own size could not be measured, so its elbow is levelled with the family origin rather than its centre";
            XYZ got = TaModel.LeaderElbow(tag, reference);
            if (got != null && !TaCore.ElbowIsHorizontal(anchor, got, up))
                return category + ": Revit moved the elbow " + TaCore.OffLevelMm(anchor, got, up).ToString("0") + "mm off level with the tag";
            return note;
        }

        private static Plan PlanFamilyView(Document doc, TaViewRecord record, TaFamilySpec spec, TaRunResult result)
        {
            View view = doc.GetElement(record.ViewId) as View;
            if (view == null)
            {
                result.Problem("View " + record.Name + " no longer exists");
                return null;
            }
            XYZ lo, hi, right, up;
            double? cut;
            TaModel.ViewBounds(view, out lo, out hi, out cut);
            TaModel.ViewDirections(view, out right, out up);
            Dictionary<TaCore.ElemKey, List<ElementId>> tagged = TaModel.ExistingTags(doc, view);
            var wanted = new HashSet<long>(spec.Rows.Where(r => !r.Node.Source.IsLink).Select(r => r.Node.TypeId.Value));
            Dictionary<long, List<Element>> hostLookup = TaModel.HostElementsByType(doc, view, wanted);
            var candidates = new List<KeyValuePair<TaCore.ElemKey, Item>>();
            foreach (TaSpecRow row in spec.Rows)
            {
                if (row.TagTypeId == null)
                {
                    result.Problem(row.Node.Display + " (" + row.Node.Category + "): no tag family chosen, so it was not tagged");
                    continue;
                }
                foreach (Element element in TaModel.ElementsOfNodeInView(row.Node, lo, hi, hostLookup))
                    candidates.Add(new KeyValuePair<TaCore.ElemKey, Item>(TaModel.ElementKeyOf(element, row.Node.Source),
                        new Item { Element = element, Node = row.Node, TagTypeId = row.TagTypeId, TagDisplay = row.TagDisplay }));
            }
            List<KeyValuePair<TaCore.ElemKey, Item>> toTag;
            List<ElementId> toDelete;
            TaCore.PlanTargets(candidates, tagged, spec.Options.OnlyUntagged, spec.Options.RemovePrevious, out toTag, out toDelete);
            return new Plan { View = view, Name = record.Name, Right = right, Up = up, ToTag = toTag, ToDelete = toDelete, Candidates = candidates.Count };
        }

        /// <summary>Delete the tags a plan asks for, skipping and naming any somebody else owns.</summary>
        private static void DeleteTags(Document doc, string name, List<ElementId> toDelete, TaRunResult result, Action<int> advance)
        {
            var ids = new List<ElementId>();
            foreach (ElementId id in toDelete)
            {
                string owner = OwnedElsewhere(doc, id);
                if (owner != null)
                {
                    result.Problem(name + ": a tag owned by " + owner + " was left in place");
                    continue;
                }
                ids.Add(id);
            }
            if (ids.Count == 0) return;
            try
            {
                RunTransaction(doc, "RevoBIM Tag All - remove tags", () => doc.Delete(ids));
                result.Deleted += ids.Count;
            }
            catch (Exception err)
            {
                result.Problem(name + ": could not remove " + ids.Count + " existing tags - " + ShortError(err));
            }
            advance(ids.Count);
        }

        /// <summary>Create every tag of a chunk, regenerate once, then set the elbows.</summary>
        private static List<ElementId> PlaceTags(Document doc, Plan plan, IList<KeyValuePair<TaCore.ElemKey, Item>> items, TaFamilyOptions o, List<string> notes)
        {
            var made = new List<Placed>();
            foreach (KeyValuePair<TaCore.ElemKey, Item> entry in items)
            {
                Item item = entry.Value;
                made.Add(CreateFamilyTag(doc, plan.View, item.Element, item.Node, item.TagTypeId, o, plan.Right, plan.Up));
            }
            if (made.Count == 0) return new List<ElementId>();
            doc.Regenerate();
            bool wantsElbow = o.Leader && o.Elbow && o.ElbowMm > 0 && TaCore.ElbowSide(o.OffsetX) != 0.0;
            Dictionary<long, List<XYZ>> boxes = wantsElbow ? MeasureTagBoxes(doc, plan.View, made) : new Dictionary<long, List<XYZ>>();
            foreach (Placed p in made)
            {
                List<XYZ> corners;
                boxes.TryGetValue(p.Tag.Id.Value, out corners);
                string note = ApplyLeaderElbow(p.Tag, p.Ref, p.Category, corners, o, plan.Right, plan.Up);
                if (note != null) notes.Add(note);
            }
            return made.Select(p => p.Tag.Id).ToList();
        }

        /// <summary>
        /// Move the tags just placed in one view apart along the view's up until none touch, then set their elbows again. One
        /// transaction for the view, after every chunk of it.
        /// </summary>
        private static int UntangleView(Document doc, Plan plan, List<ElementId> tagIds, TaFamilyOptions o, TaRunResult result)
        {
            var tags = new List<Placed>();
            foreach (ElementId id in tagIds)
            {
                var tag = doc.GetElement(id) as IndependentTag;
                if (tag != null) tags.Add(new Placed { Tag = tag, Ref = TaModel.TaggedReference(tag), Category = "An untangled tag" });
            }
            if (tags.Count < 2) return 0;
            View view = plan.View;
            XYZ right = plan.Right, up = plan.Up;
            var moved = new List<Tuple<Placed, List<XYZ>>>();
            try
            {
                RunTransaction(doc, "RevoBIM Tag All - untangle", () =>
                {
                    moved.Clear();
                    Dictionary<long, List<XYZ>> boxes = MeasureTagBoxes(doc, view, tags);
                    var items = tags.Select(p =>
                    {
                        List<XYZ> c;
                        boxes.TryGetValue(p.Tag.Id.Value, out c);
                        return new KeyValuePair<long, double[]>(p.Tag.Id.Value, TaCore.ViewBox(c, right, up));
                    }).ToList();
                    Dictionary<long, double> offsets = TaCore.UntangleOffsets(items, TaCore.UntangleGapFt(TaModel.ViewScale(view)));
                    foreach (Placed p in tags)
                    {
                        double offset;
                        if (!offsets.TryGetValue(p.Tag.Id.Value, out offset) || offset > -1e-6) continue;
                        XYZ head = TaModel.HeadPosition(p.Tag);
                        if (head == null) continue;
                        p.Tag.TagHeadPosition = head + up * offset;
                        List<XYZ> c;
                        boxes.TryGetValue(p.Tag.Id.Value, out c);
                        moved.Add(Tuple.Create(p, TaCore.ShiftCorners(c, up, offset)));
                    }
                    if (moved.Count == 0) return;
                    doc.Regenerate();
                    foreach (Tuple<Placed, List<XYZ>> m in moved)
                    {
                        if (m.Item1.Ref == null) continue;
                        string note = ApplyLeaderElbow(m.Item1.Tag, m.Item1.Ref, m.Item1.Category, m.Item2, o, right, up);
                        if (note != null) result.Note(note);
                    }
                });
            }
            catch (Exception err)
            {
                result.Problem(plan.Name + ": the tags were placed but could not be untangled - " + ShortError(err));
                return 0;
            }
            if (moved.Count > 0) result.Note(plan.Name + ": " + moved.Count + " tag" + TaCore.Plural(moved.Count) + " moved down to clear the others");
            return moved.Count;
        }

        /// <summary>One transaction for a chunk; a refused chunk is replayed one element at a time so the one at fault is named.</summary>
        private static List<ElementId> TagChunk(Document doc, Plan plan, List<KeyValuePair<TaCore.ElemKey, Item>> chunk, TaFamilyOptions o, TaRunResult result, List<string> notes)
        {
            var holder = new List<ElementId>();
            var chunkNotes = new List<string>();
            try
            {
                RunTransaction(doc, "RevoBIM Tag All", () => holder.AddRange(PlaceTags(doc, plan, chunk, o, chunkNotes)));
                notes.AddRange(chunkNotes);
                return holder;
            }
            catch (Exception)
            {
            }
            var created = new List<ElementId>();
            chunkNotes.Clear();
            foreach (KeyValuePair<TaCore.ElemKey, Item> entry in chunk)
            {
                var one = new List<ElementId>();
                try
                {
                    RunTransaction(doc, "RevoBIM Tag All", () => one.AddRange(PlaceTags(doc, plan, new[] { entry }, o, chunkNotes)));
                    created.AddRange(one);
                }
                catch (Exception err)
                {
                    result.Skipped++;
                    result.Problem(entry.Value.Node.Category + " in " + plan.Name + " with " + entry.Value.TagDisplay + ": " + ShortError(err));
                }
            }
            notes.AddRange(chunkNotes);
            return created;
        }

        /// <summary>The whole Family Tags run. progress(done, total, text) only between transactions; confirm asks before deleting.</summary>
        public static TaRunResult RunFamily(UIApplication uiapp, TaFamilySpec spec, Action<int, int, string> progress, Func<string, bool> confirm)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            var result = new TaRunResult();
            Suppressor.Hook(uiapp);
            var plans = new List<Plan>();
            foreach (TaViewRecord record in spec.Views)
            {
                Plan plan = PlanFamilyView(doc, record, spec, result);
                if (plan != null) plans.Add(plan);
            }
            int totalTags = plans.Sum(p => p.ToTag.Count);
            int totalDelete = plans.Sum(p => p.ToDelete.Count);
            result.Views = plans.Count;
            TaCore.Log("family run: " + spec.Rows.Count + " rows, " + spec.Views.Count + " views, " + totalTags + " to tag, " + totalDelete + " to remove; leader " +
                       spec.Options.Leader + ", offset " + spec.Options.OffsetX + "/" + spec.Options.OffsetY + ", elbow " + spec.Options.Elbow + " " + spec.Options.ElbowMm +
                       "mm, only untagged " + spec.Options.OnlyUntagged + ", remove previous " + spec.Options.RemovePrevious + ", untangle " + spec.Options.Untangle +
                       ", tidy " + spec.Options.Tidy);
            if (totalTags > TaCore.MaxTagsPerRun)
            {
                result.Problem(totalTags + " tags is more than one run will place (" + TaCore.MaxTagsPerRun + "). Narrow the views or the families.");
                return result.Finish();
            }
            if (totalDelete > 0 && !confirm(totalDelete + " existing tag" + TaCore.Plural(totalDelete) + " across " + plans.Count + " view" + TaCore.Plural(plans.Count) +
                                            " will be removed before " + totalTags + " new tag" + TaCore.Plural(totalTags) + " are placed. Continue?"))
            {
                result.Cancelled = true;
                return result.Finish();
            }
            if (totalTags == 0 && totalDelete == 0)
            {
                int candidates = plans.Sum(p => p.Candidates);
                if (candidates > 0) result.Note("Every one of the " + candidates + " matching elements already carries a tag in the chosen views.");
                else result.Note("None of the chosen families appear in the chosen views.");
                return result.Finish();
            }

            int total = totalTags + totalDelete, done = 0, last = -1, viewIndex = 0;
            string current = "";
            Action say = () => progress(done, total, "Tagging " + current + " - view " + viewIndex + " of " + plans.Count + " - " + done + " of " + total);
            Action<int> advance = count =>
            {
                done += count;
                if (TaCore.ShouldRepaint(done, total, last))
                {
                    last = TaCore.Percent(done, total);
                    say();
                }
            };

            using (var group = new TransactionGroup(doc, "RevoBIM Tag All"))
            {
                group.Start();
                Suppressor.Active = true;
                Suppressor.Suppressed.Clear();
                try
                {
                    for (int i = 0; i < plans.Count; i++)
                    {
                        Plan plan = plans[i];
                        current = plan.Name;
                        viewIndex = i + 1;
                        say();
                        if (plan.ToDelete.Count > 0) DeleteTags(doc, plan.Name, plan.ToDelete, result, advance);
                        var placedHere = new List<ElementId>();
                        foreach (List<KeyValuePair<TaCore.ElemKey, Item>> chunk in TaCore.Chunks(plan.ToTag, TaCore.ChunkSize))
                        {
                            var notes = new List<string>();
                            List<ElementId> created = TagChunk(doc, plan, chunk, spec.Options, result, notes);
                            // prove the write: the ids still resolve after the commit
                            List<ElementId> alive = created.Where(id => doc.GetElement(id) != null).ToList();
                            result.Created += alive.Count;
                            if (alive.Count != created.Count) result.Problem(plan.Name + ": " + (created.Count - alive.Count) + " tags did not survive their commit");
                            foreach (string note in notes) result.Note(note);
                            placedHere.AddRange(alive);
                            advance(chunk.Count);
                        }
                        if (spec.Options.Tidy && placedHere.Count > 0) result.Note(TaCore.TidyWhy);
                        else if (spec.Options.Untangle && placedHere.Count > 1) result.Untangled += UntangleView(doc, plan, placedHere, spec.Options, result);
                    }
                    if (spec.Options.Tidy && spec.Options.Untangle) result.Note("Untangle was skipped: Tag Tidy lays the new tags out instead.");
                    group.Assimilate();
                }
                catch (Exception err)
                {
                    TaCore.Log("family run failed:\n" + err);
                    try
                    {
                        if (group.HasStarted()) group.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    result.Problem("The run stopped early: " + ShortError(err));
                }
                finally
                {
                    Suppressor.Active = false;
                }
            }
            if (Suppressor.Suppressed.Count > 0) result.Note(Suppressor.Suppressed.Count + " Revit dialog(s) were dismissed during the run - see the log.");
            return result.Finish();
        }

        // ====================== the room run ======================

        private static ElementId CreateRoomTag(Document doc, View view, TaRoomRecord room, ElementId tagTypeId)
        {
            LinkElementId linkId = room.Source.IsLink ? new LinkElementId(room.Source.Instance.Id, room.RoomId) : new LinkElementId(room.RoomId);
            RoomTag tag = doc.Create.NewRoomTag(linkId, new UV(room.Point.X, room.Point.Y), view.Id);
            if (tag == null) throw new InvalidOperationException("Revit returned no tag");
            if (tagTypeId != null)
            {
                try
                {
                    if (tag.GetTypeId().Value != tagTypeId.Value) tag.ChangeTypeId(tagTypeId);
                }
                catch (Exception)
                {
                    try
                    {
                        tag.RoomTagType = doc.GetElement(tagTypeId) as RoomTagType;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return tag.Id;
        }

        private sealed class RoomPlan
        {
            public View View;
            public string Name;
            public List<KeyValuePair<TaCore.ElemKey, TaRoomRecord>> ToTag;
            public List<ElementId> ToDelete;
            public int Candidates;
        }

        private static RoomPlan PlanRoomView(Document doc, TaViewRecord record, List<TaRoomRecord> rooms, TaRoomSpec spec, TaRunResult result)
        {
            View view = doc.GetElement(record.ViewId) as View;
            if (view == null)
            {
                result.Problem("View " + record.Name + " no longer exists");
                return null;
            }
            if (!record.IsPlan)
            {
                result.Problem(record.Name + " is not a plan view, so rooms were not tagged in it");
                return null;
            }
            XYZ lo, hi;
            double? cutZ;
            TaModel.ViewBounds(view, out lo, out hi, out cutZ);
            string levelName = TaModel.ViewLevelName(view);
            List<ElementId> orphaned;
            Dictionary<TaCore.ElemKey, List<ElementId>> keyed = TaModel.ExistingRoomTags(doc, view, out orphaned);
            var candidates = new List<KeyValuePair<TaCore.ElemKey, TaRoomRecord>>();
            foreach (TaRoomRecord room in rooms)
            {
                bool inView = cutZ != null
                    ? TaCore.RoomInView(room.MinZ, room.MaxZ, cutZ, room.Point, lo, hi)
                    : levelName.Length > 0 && room.LevelName == levelName && TaCore.PointInXY(room.Point, lo, hi);
                if (inView) candidates.Add(new KeyValuePair<TaCore.ElemKey, TaRoomRecord>(room.Key, room));
            }
            List<KeyValuePair<TaCore.ElemKey, TaRoomRecord>> toTag;
            List<ElementId> ignored;
            TaCore.PlanTargets(candidates, keyed, spec.OnlyUntagged, false, out toTag, out ignored);
            if (cutZ == null && levelName.Length == 0) result.Problem(record.Name + " has no level and no cut plane, so no rooms were matched to it");
            return new RoomPlan
            {
                View = view, Name = record.Name, ToTag = toTag, ToDelete = spec.RemoveUnassigned ? orphaned : new List<ElementId>(), Candidates = candidates.Count,
            };
        }

        public static TaRunResult RunRoom(UIApplication uiapp, TaRoomSpec spec, Action<int, int, string> progress, Func<string, bool> confirm)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            var result = new TaRunResult();
            Suppressor.Hook(uiapp);
            List<TaRoomRecord> rooms = TaModel.CollectRooms(spec.Source);
            if (rooms.Count == 0)
            {
                result.Problem(spec.Source.Name + " holds no placed rooms");
                return result.Finish();
            }
            var plans = new List<RoomPlan>();
            foreach (TaViewRecord record in spec.Views)
            {
                RoomPlan plan = PlanRoomView(doc, record, rooms, spec, result);
                if (plan != null) plans.Add(plan);
            }
            int totalTags = plans.Sum(p => p.ToTag.Count);
            int totalDelete = plans.Sum(p => p.ToDelete.Count);
            result.Views = plans.Count;
            TaCore.Log("room run: " + spec.Source.Name + ", " + rooms.Count + " rooms, " + spec.Views.Count + " views, " + totalTags + " to tag, " + totalDelete +
                       " unassigned to remove, tag " + spec.TagDisplay);
            if (totalDelete > 0 && !confirm(totalDelete + " unassigned room tag" + TaCore.Plural(totalDelete) + " (showing ?) across " + plans.Count + " view" +
                                            TaCore.Plural(plans.Count) + " will be removed, then " + totalTags + " room tag" + TaCore.Plural(totalTags) + " placed. Continue?"))
            {
                result.Cancelled = true;
                return result.Finish();
            }
            if (totalTags == 0 && totalDelete == 0)
            {
                int candidates = plans.Sum(p => p.Candidates);
                if (candidates > 0) result.Note("Every one of the " + candidates + " rooms in the chosen views already carries a tag.");
                else result.Note("No rooms from " + spec.Source.Name + " are cut by the chosen views.");
                return result.Finish();
            }

            int total = totalTags + totalDelete, done = 0, last = -1, viewIndex = 0;
            string current = "";
            Action say = () => progress(done, total, "Tagging rooms " + current + " - view " + viewIndex + " of " + plans.Count + " - " + done + " of " + total);
            Action<int> advance = count =>
            {
                done += count;
                if (TaCore.ShouldRepaint(done, total, last))
                {
                    last = TaCore.Percent(done, total);
                    say();
                }
            };

            using (var group = new TransactionGroup(doc, "RevoBIM Tag All - rooms"))
            {
                group.Start();
                Suppressor.Active = true;
                Suppressor.Suppressed.Clear();
                try
                {
                    for (int i = 0; i < plans.Count; i++)
                    {
                        RoomPlan plan = plans[i];
                        current = plan.Name;
                        viewIndex = i + 1;
                        say();
                        if (plan.ToDelete.Count > 0) DeleteTags(doc, plan.Name, plan.ToDelete, result, advance);
                        foreach (List<KeyValuePair<TaCore.ElemKey, TaRoomRecord>> chunk in TaCore.Chunks(plan.ToTag, TaCore.ChunkSize))
                        {
                            var created = new List<ElementId>();
                            try
                            {
                                RunTransaction(doc, "RevoBIM Tag All - rooms", () =>
                                {
                                    foreach (KeyValuePair<TaCore.ElemKey, TaRoomRecord> entry in chunk)
                                        created.Add(CreateRoomTag(doc, plan.View, entry.Value, spec.TagTypeId));
                                });
                            }
                            catch (Exception)
                            {
                                created.Clear();
                                foreach (KeyValuePair<TaCore.ElemKey, TaRoomRecord> entry in chunk)
                                {
                                    var holder = new List<ElementId>();
                                    try
                                    {
                                        RunTransaction(doc, "RevoBIM Tag All - rooms", () => holder.Add(CreateRoomTag(doc, plan.View, entry.Value, spec.TagTypeId)));
                                        created.AddRange(holder);
                                    }
                                    catch (Exception err)
                                    {
                                        result.Skipped++;
                                        result.Problem(entry.Value.Label + " in " + plan.Name + ": " + ShortError(err));
                                    }
                                }
                            }
                            result.Created += created.Count(id => doc.GetElement(id) != null);
                            advance(chunk.Count);
                        }
                    }
                    group.Assimilate();
                }
                catch (Exception err)
                {
                    TaCore.Log("room run failed:\n" + err);
                    try
                    {
                        if (group.HasStarted()) group.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    result.Problem("The run stopped early: " + ShortError(err));
                }
                finally
                {
                    Suppressor.Active = false;
                }
            }
            if (Suppressor.Suppressed.Count > 0) result.Note(Suppressor.Suppressed.Count + " Revit dialog(s) were dismissed during the run - see the log.");
            return result.Finish();
        }
    }
}
