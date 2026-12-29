using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.LegendScaler
{
    /// <summary>What was asked for in the window.</summary>
    internal sealed class LsOptions
    {
        public int NewScale;
        /// <summary>Resize lines, regions and images.</summary>
        public bool Resize = true;
        public bool HoldSheets = true;
        /// <summary>Take the view template off first.</summary>
        public bool FreeTemplate;
        /// <summary>Redraw flat families as detail lines.</summary>
        public bool Redraw;
        /// <summary>Redraw CAD blocks as grouped detail lines.</summary>
        public bool Explode = true;
        /// <summary>The name to show in place of the scale; empty takes it off, null leaves it alone.</summary>
        public string Name;
    }

    internal sealed class LsReport
    {
        public bool Ok;
        public string Message = "";
        public int OldScale, NewScale, Placed, Sheets;
        public readonly List<string> Notes = new List<string>();
        /// <summary>Families that now touch what they were clear of.</summary>
        public List<long> Overlaps = new List<long>();
        /// <summary>Families that print at a very different size now.</summary>
        public List<long> Grown = new List<long>();
    }

    /// <summary>
    /// Changes one view's scale and puts everything back where it printed. Where an element goes is <see cref="LsPlan"/>'s to
    /// say and where a family's symbol is <see cref="LsHold"/>'s; this measures, asks, moves, then measures again. All of it is
    /// one undo step, and a commit Revit refuses puts everything back.
    /// </summary>
    internal sealed class LsScaler
    {
        /// <summary>0.2 mm on paper counts as landed.</summary>
        private const double PaperTolerance = 0.2 / LsPlan.Mm;
        private const int MostLines = 5000;

        /// <summary>A reason, in words, for stopping and putting everything back.</summary>
        private sealed class Refused : Exception
        {
            public Refused(string why) : base(why) { }
        }

        private sealed class OpenGroup
        {
            public string Name;
            public ElementId Type;
            public bool Pinned;
            public readonly List<ElementId> Ids = new List<ElementId>();
            public readonly List<OpenGroup> Inner = new List<OpenGroup>();
        }

        private sealed class HeldPort
        {
            public ElementId Id;
            public LsPoint Middle, Outline;
            public LsTurn Turn;
        }

        private readonly UIDocument uidoc;
        private readonly Document doc;
        private readonly View view;
        private readonly LsOptions options;
        private readonly LsLog log;
        private readonly LsReport report;
        private readonly int oldScale, newScale;

        private LsReading reading;
        private LsPlan plan;
        /// <summary>Elements that were replaced, by the key of the old one.</summary>
        private readonly Dictionary<long, ElementId> swapped = new Dictionary<long, ElementId>();
        /// <summary>Items that are now detail lines, drawn in their place.</summary>
        private readonly HashSet<long> redrawn = new HashSet<long>();
        /// <summary>Families held at their symbol, with their box at the new scale before anything moved.</summary>
        private readonly Dictionary<long, LsBox> probed = new Dictionary<long, LsBox>();
        /// <summary>Families whose insertion point can be read: which placement in their geometry it is, and the symbol's offset from it.</summary>
        private readonly Dictionary<long, KeyValuePair<int, LsPoint>> placed = new Dictionary<long, KeyValuePair<int, LsPoint>>();
        /// <summary>Insertion points read at the new scale before anything moved. Good for the first move only.</summary>
        private readonly Dictionary<long, LsPoint> justRead = new Dictionary<long, LsPoint>();
        /// <summary>The box of each family at the end of the run.</summary>
        private readonly Dictionary<long, LsBox> atEnd = new Dictionary<long, LsBox>();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly List<string> laps = new List<string>();
        /// <summary>CAD types already given their new scale.</summary>
        private readonly HashSet<long> rescaled = new HashSet<long>();
        /// <summary>Viewports somebody else is using.</summary>
        private readonly HashSet<long> closedPorts = new HashSet<long>();
        /// <summary>What could not be done as asked, in words, told after the run.</summary>
        private readonly List<string> kept = new List<string>();
        private int dropped, fills;

        public LsScaler(UIDocument uidoc, View view, LsOptions options, LsLog log)
        {
            this.uidoc = uidoc;
            this.view = view;
            this.options = options;
            this.log = log;
            doc = uidoc.Document;
            oldScale = view.Scale;
            newScale = options.NewScale;
            report = new LsReport { OldScale = oldScale, NewScale = newScale };
        }

        // ---------------------------------------------------------- the run

        public LsReport Run()
        {
            IList<XYZ> corners = Corners();
            using (var whole = new TransactionGroup(doc, "Legend Scaler " + LsText.Scale(oldScale) + " to " + LsText.Scale(newScale)))
            {
                try
                {
                    Borrow();
                    whole.Start();
                    if (newScale == oldScale) OnlyName();
                    else
                    {
                        List<OpenGroup> opened = OpenGroups();
                        List<HeldPort> ports = NoteViewports();
                        Scale();
                        CloseGroups(opened);
                        HoldViewports(ports);
                        Lap("groups and sheets");
                    }
                    whole.Assimilate();
                    Lap("finish");
                    log.Add("ms: " + string.Join(", ", laps));
                }
                catch (Exception problem)
                {
                    log.Add("run failed: " + problem);
                    if (whole.HasStarted() && !whole.HasEnded()) whole.RollBack();
                    report.Message = "Nothing was changed. " + (problem is Refused ? "" : "Revit said: ") + problem.Message;
                    return report;
                }
            }
            report.Ok = true;
            if (newScale != oldScale) Show(corners);
            return report;
        }

        /// <summary>One transaction that either commits or stops the run, with Revit's own words.</summary>
        private void Step(string title, Action body)
        {
            var failures = new RevoFailures();
            if (RevoTransaction.Run(doc, title, body, failures) != TransactionStatus.Committed)
                throw new Refused("Revit said: " + (failures.Errors.Count > 0 ? string.Join("; ", failures.Errors.Take(3)) : "it undid the change without saying why"));
        }

        /// <summary>One element in its own sub-transaction, so a refusal costs that element and nothing else.</summary>
        private bool Attempt(Action<LsItem, Element> job, LsItem item)
        {
            using (var part = new SubTransaction(doc))
            {
                part.Start();
                try
                {
                    job(item, Get(item));
                    part.Commit();
                    return true;
                }
                catch (Exception problem)
                {
                    log.Error("resizing " + item.Kind + " " + item.Key, problem);
                    if (part.HasStarted() && !part.HasEnded()) part.RollBack();
                    return false;
                }
            }
        }

        /// <summary>Notes how long the part of the run that just ended took, for the log.</summary>
        private void Lap(string what)
        {
            laps.Add(what + " " + clock.ElapsedMilliseconds);
            clock.Restart();
        }

        private void Quiet(string what, Action call)
        {
            try { call(); }
            catch (Exception problem) { log.Error(what, problem); }
        }

        private void Note(string text)
        {
            report.Notes.Add(text);
            log.Add("note: " + text);
        }

        private Element Get(LsItem item) { return doc.GetElement(reading.Ids[item.Key]); }

        private IEnumerable<LsItem> Of(LsKind kind) { return reading.Items.Where(i => i.Kind == kind); }

        // ---------------------------------------------------------- the scale and its name

        private void OnlyName()
        {
            Step("Name the scale", () =>
            {
                if (options.FreeTemplate) view.ViewTemplateId = ElementId.InvalidElementId;
                SetName();
            });
            CheckName();
        }

        /// <summary>
        /// A custom scale's Display Name. The tick is set on both sides of the name, since Revit can clear one when the other
        /// changes.
        /// </summary>
        private void SetName()
        {
            if (options.Name == null) return;
            Quiet("naming the scale", () =>
            {
                Parameter has = view.get_Parameter(BuiltInParameter.VIEW_SCALE_HAVENAME);
                if (options.Name != "")
                {
                    has.Set(1);
                    view.get_Parameter(BuiltInParameter.VIEW_SCALE_CUSTOMNAME).Set(options.Name);
                }
                has.Set(options.Name != "" ? 1 : 0);
            });
        }

        private void CheckName()
        {
            if (options.Name == null || LsReader.ScaleName(view) == options.Name) return;
            Note(options.Name != "" ? "Revit did not keep the scale name \"" + options.Name + "\"" : "Revit kept the old scale name");
        }

        // ---------------------------------------------------------- worksharing

        /// <summary>In a shared model, take the view and all it holds first. Moving half a legend is worse than moving none of it.</summary>
        private void Borrow()
        {
            if (!doc.IsWorkshared) return;
            List<ElementId> ports = options.HoldSheets ? LsReader.Viewports(doc, view).Select(p => p.Id).ToList() : new List<ElementId>();
            var wanted = new List<ElementId> { view.Id };
            wanted.AddRange(LsReader.Collect(doc, view).Select(e => e.Id));
            wanted.AddRange(ports);
            ICollection<ElementId> got = WorksharingUtils.CheckoutElements(doc, (ICollection<ElementId>)wanted);
            var have = new HashSet<long>(got.Select(i => i.Value));
            var optional = new HashSet<long>(ports.Select(i => i.Value));
            foreach (ElementId id in wanted.Where(i => !have.Contains(i.Value)))
            {
                string why = HeldBy(id);
                if (why == null) continue;   // Revit lends some ids with their view
                if (!optional.Contains(id.Value)) throw new Refused(why);
                closedPorts.Add(id.Value);
            }
        }

        /// <summary>Why an element cannot be edited here, or null if it can.</summary>
        private string HeldBy(ElementId id)
        {
            if (WorksharingUtils.GetCheckoutStatus(doc, id) == CheckoutStatus.OwnedByOtherUser)
            {
                string owner = "";
                Quiet("owner", () => owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, id).Owner);
                return (string.IsNullOrEmpty(owner) ? "Someone else" : owner) + " has part of this view.";
            }
            ModelUpdatesStatus updates = WorksharingUtils.GetModelUpdatesStatus(doc, id);
            return updates == ModelUpdatesStatus.UpdatedInCentral || updates == ModelUpdatesStatus.DeletedInCentral
                ? "This view has newer changes in the central model, so sync first." : null;
        }

        // ---------------------------------------------------------- groups

        /// <summary>
        /// Notes inside a detail group cannot be re-spaced while it is a group, so each is opened, scaled with the rest and
        /// grouped again.
        /// </summary>
        private List<OpenGroup> OpenGroups()
        {
            List<Group> groups = LsReader.Collect(doc, view).OfType<Group>().Where(g => g.GroupId.Value < 0).ToList();
            var opened = new List<OpenGroup>();
            if (groups.Count > 0) Step("Open detail groups", () => opened.AddRange(groups.Select(Open).ToList()));
            return opened;
        }

        private OpenGroup Open(Group group)
        {
            var node = new OpenGroup { Name = group.GroupType.Name, Type = group.GroupType.Id, Pinned = group.Pinned };
            if (group.Pinned) group.Pinned = false;
            foreach (ElementId id in group.UngroupMembers().ToList())
            {
                var inner = doc.GetElement(id) as Group;
                if (inner != null) node.Inner.Add(Open(inner));
                else node.Ids.Add(id);
            }
            return node;
        }

        private HashSet<string> GroupNames()
        {
            return new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(GroupType)).Select(t => t.Name));
        }

        private void CloseGroups(List<OpenGroup> opened)
        {
            if (opened.Count == 0) return;
            try
            {
                Step("Group again", () =>
                {
                    HashSet<string> taken = GroupNames();
                    foreach (OpenGroup node in opened) Close(node, taken);
                });
            }
            catch (Refused problem)
            {
                Note(LsText.Count(opened.Count, "detail group") + " left open: " + problem.Message);
            }
        }

        private ElementId Close(OpenGroup node, HashSet<string> taken)
        {
            List<ElementId> ids = node.Ids.Select(i => swapped.ContainsKey(i.Value) ? swapped[i.Value] : i).Where(i => doc.GetElement(i) != null).ToList();
            ids.AddRange(node.Inner.Select(inner => Close(inner, taken)).Where(i => i != null));
            if (ids.Count == 0) return null;
            Group group = doc.Create.NewGroup(ids);
            var oldType = doc.GetElement(node.Type) as GroupType;
            string name;
            if (oldType == null) name = LsText.FreeName(node.Name, taken);   // its last copy was in this view and has already been renamed
            else if (oldType.Groups.IsEmpty)
            {
                doc.Delete(oldType.Id);
                taken.Remove(node.Name);
                name = node.Name;
            }
            else
            {
                name = LsText.FreeName(node.Name + " 1-" + newScale, taken);
                Note("Group \"" + node.Name + "\" is used elsewhere, so this copy is now \"" + name + "\"");
            }
            Quiet("naming a group", () =>
            {
                group.GroupType.Name = name;
                taken.Add(name);
            });
            if (node.Pinned) group.Pinned = true;
            return group.Id;
        }

        // ---------------------------------------------------------- the view

        private void Scale()
        {
            Lap("prepare");
            reading = LsReader.ReadItems(doc, view, log, options.Redraw);
            plan = new LsPlan(reading.Items, oldScale, newScale, options.Resize, options.Redraw);
            log.Add("k = " + Num(plan.K) + ", fixed point " + Show(plan.Fixed) + ", " + plan.Pieces.Count + " piece(s)");
            Dictionary<long, double> widths = Of(LsKind.Text).ToDictionary(i => i.Key, i => ((TextNote)Get(i)).Width);
            List<long> order = DrawOrder();
            Lap("read");
            Step("Scale and lay out", () =>
            {
                if (options.FreeTemplate) view.ViewTemplateId = ElementId.InvalidElementId;
                Probe();
                Lap("find symbols");
                if (view.Scale != newScale) view.Scale = newScale;
                SetName();
                doc.Regenerate();
                foreach (long key in probed.Keys.ToList()) probed[key] = LsReader.BoxIn(doc.GetElement(reading.Ids[key]), view);
                List<long> pinned = Unpin();
                List<Action> locks = Unlock();
                ResizeDrawn();
                doc.Regenerate();
                Lap("rescale");
                Move();
                doc.Regenerate();
                Leaders();
                TextWidths(widths);
                doc.Regenerate();
                Lap("move");
                CheckPlaces();
                Sizes();
                Lap("check");
                Restack(order);
                foreach (Action relock in locks) Quiet("locking a dimension", relock);
                foreach (long key in pinned) Quiet("pinning", () => doc.GetElement(reading.Ids[key]).Pinned = true);   // by key: a region may be a new element
            });
            Lap("commit");
            CheckName();
            if (reading.Lost.Count > 0) Note(LsText.Count(reading.Lost.Count, "element is", "elements are") + " hidden in the view and stayed put");
            foreach (string words in kept) Note(words);
            report.Overlaps = plan.NewOverlaps(atEnd);
        }

        private List<long> Unpin()
        {
            var pinned = new List<long>();
            foreach (LsItem item in reading.Items)
                Quiet("unpinning", () =>
                {
                    Element element = Get(item);
                    if (!element.Pinned) return;
                    element.Pinned = false;
                    pinned.Add(item.Key);
                });
            return pinned;
        }

        /// <summary>A locked dimension holds its lines at their old spacing. Returns what puts each lock back.</summary>
        private List<Action> Unlock()
        {
            var locks = new List<Action>();
            if (!options.Resize) return locks;
            foreach (LsItem item in Of(LsKind.Dim))
                Quiet("unlocking " + item.Key, () =>
                {
                    var dimension = (Dimension)Get(item);
                    if (dimension.Segments != null && !dimension.Segments.IsEmpty)
                    {
                        foreach (DimensionSegment segment in dimension.Segments)   // a string of them is locked one by one
                        {
                            if (!segment.IsLocked) continue;
                            segment.IsLocked = false;
                            locks.Add(() => segment.IsLocked = true);
                        }
                    }
                    else if (dimension.IsLocked)
                    {
                        dimension.IsLocked = false;
                        locks.Add(() => dimension.IsLocked = true);
                    }
                });
            return locks;
        }

        // ---------------------------------------------------------- the symbol inside each family

        /// <summary>
        /// Find the symbol inside each family and hold that in place. The box round a family also takes in its body and its room
        /// calculation point, so the middle of the box is no guide to where the symbol is.
        /// </summary>
        private void Probe()
        {
            List<LsItem> items = reading.Items.Where(i => i.RealSize && i.Host == null && !plan.PieceOf.ContainsKey(i.Key)).ToList();
            if (items.Count == 0) return;
            Dictionary<long, bool?> dotted = items.ToDictionary(i => i.Key, i => HasCalculationPoint(Get(i)));
            // the scale the view is still at, then the two probe scales
            var looks = new List<Dictionary<long, LsLook>> { Look(items) };
            if (dotted.Values.All(d => d == true) && ReadDirectly(items, looks[0])) return;
            Dictionary<long, LsPins> pins = MeasurePins(items, looks);
            items = items.Where(i => pins.ContainsKey(i.Key)).ToList();
            List<LsFamily> families = items.Select(i => new LsFamily { Key = i.Key, Middle = i.Anchor, Pins = pins[i.Key], Dotted = dotted[i.Key] }).ToList();
            var loose = new HashSet<long>(items.Where(i => i.Loose).Select(i => i.Key));
            for (int n = 0; n < items.Count; n++)
            {
                LsFamily family = families[n];
                if (family.Pins.X.Count + family.Pins.Y.Count > 0) Quiet("insertion of " + family.Key, () => FindInsertion(family, looks.Select(l => l[family.Key]).ToList()));
            }
            if (families.Any(f => f.Insertion == null && loose.Contains(f.Key))) SwapTypes(families.Where(f => loose.Contains(f.Key)).ToList(), items);
            int unknown = families.Count(f => f.Dotted == true && f.Insertion == null);
            if (unknown > 0) Note("The insertion point of " + LsText.Count(unknown, "family", "families") + " could not be found, so check each symbol against its text");
            LsHold.Settle(families, Of(LsKind.Text).Select(i => i.Box.Centre.Y).ToList());
            for (int n = 0; n < items.Count; n++)
            {
                LsFamily f = families[n];
                items[n].Anchor = f.Held;
                if (!placed.ContainsKey(f.Key)) probed[f.Key] = null;
                log.Add("family " + f.Key + " \"" + Get(items[n]).Name + "\": pins x " + FromMiddle(f.Pins.X, f.Middle.X) + " y " + FromMiddle(f.Pins.Y, f.Middle.Y) +
                        ", insertion " + (f.Insertion == null ? "-" : FromMiddle(f.Insertion.Value, f.Middle)) + " (" + f.Source + "), calc point " +
                        (f.Dotted == null ? "?" : f.Dotted.Value ? "yes" : "no") + ", symbol off it " + (f.Off == null ? "-" : FromMiddle(f.Off.Value, new LsPoint(0, 0))) + ", held at " + FromMiddle(f.Held, f.Middle));
            }
        }

        /// <summary>
        /// The quick way, without the two probe scales, which take most of a run. A family with a calculation point is held at its
        /// insertion point whatever its pins are, so when every family has one that can be read at the old scale and at the new,
        /// there is nothing to probe for. False, with nothing noted, when any of them leaves room for doubt. Leaves the view at the
        /// new scale.
        /// </summary>
        private bool ReadDirectly(List<LsItem> items, Dictionary<long, LsLook> before)
        {
            if (!items.All(i => IsPlain(before[i.Key]))) return false;
            view.Scale = newScale;
            doc.Regenerate();
            Dictionary<long, LsLook> after = Look(items);
            // a box of the same size at both scales shows nothing sized on paper: leave that one to the probe
            if (!items.All(i => IsPlain(after[i.Key]) && !before[i.Key].Box.SameSize(after[i.Key].Box))) return false;
            foreach (LsItem item in items)
            {
                LsLook was = before[item.Key], now = after[item.Key];
                item.Anchor = was.Placements[0];
                placed[item.Key] = new KeyValuePair<int, LsPoint>(0, new LsPoint(0, 0));
                justRead[item.Key] = now.Placements[0];
                log.Add("family " + item.Key + " \"" + Get(item).Name + "\": read directly, mm from the middle of its box: 1:" + was.Scale + " " +
                        FromMiddle(was.Placements[0], was.Box.Centre) + " 1:" + now.Scale + " " + FromMiddle(now.Placements[0], now.Box.Centre));
            }
            return true;
        }

        /// <summary>One placement, and a believable one.</summary>
        private static bool IsPlain(LsLook look)
        {
            return look.Box != null && look.Placements.Count == 1 && LsPins.Within(look.Box, look.Placements[0], look.Scale);
        }

        /// <summary>Each family's pins, from its box at the two probe scales. What else was seen there is added to <paramref name="looks"/>.</summary>
        private Dictionary<long, LsPins> MeasurePins(List<LsItem> items, List<Dictionary<long, LsLook>> looks = null)
        {
            var seen = new List<Dictionary<long, LsBox>>();
            foreach (int scale in new[] { LsPins.ProbeLow, LsPins.ProbeHigh })
            {
                view.Scale = scale;
                doc.Regenerate();
                if (looks == null)
                {
                    seen.Add(items.ToDictionary(i => i.Key, i => LsReader.BoxIn(Get(i), view)));
                    continue;
                }
                looks.Add(Look(items));
                seen.Add(looks.Last().ToDictionary(l => l.Key, l => l.Value.Box));
            }
            return items.Where(i => seen[0][i.Key] != null && seen[1][i.Key] != null).ToDictionary(i => i.Key, i => LsPins.Of(seen[0][i.Key], seen[1][i.Key]));
        }

        /// <summary>
        /// For when the geometry does not give every insertion point. A legend component may keep its own when its family is
        /// changed, so all of them are lent one and the same family and measured, then given their own back by undoing the step.
        /// Whether Revit did keep it is judged from the answers.
        /// </summary>
        private void SwapTypes(List<LsFamily> families, List<LsItem> items)
        {
            LsFamily lender = LsHold.Lender(families.Where(f => doc.GetElement(reading.Ids[f.Key]).get_Parameter(BuiltInParameter.LEGEND_COMPONENT) != null));
            if (lender == null) return;
            string name = doc.GetElement(reading.Ids[lender.Key]).Name;
            var measured = new Dictionary<long, LsPins>();
            using (var part = new SubTransaction(doc))
            {
                part.Start();
                Quiet("finding insertion points", () =>
                {
                    Element from = doc.GetElement(reading.Ids[lender.Key]);
                    ElementId type = from.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).AsElementId();
                    Parameter facing = from.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW);
                    int? way = facing == null ? (int?)null : facing.AsInteger();
                    var keys = new HashSet<long>(families.Select(f => f.Key));
                    var lent = new List<LsItem>();
                    foreach (LsItem item in items.Where(i => keys.Contains(i.Key)))
                        Quiet("lending to " + item.Key, () =>
                        {
                            Element element = Get(item);
                            if (element.Pinned) element.Pinned = false;
                            element.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).Set(type);
                            if (way != null) element.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW).Set(way.Value);
                            lent.Add(item);
                        });
                    measured = MeasurePins(lent);
                });
                part.RollBack();
            }
            doc.Regenerate();
            int votes;
            string why;
            LsPoint? off = LsHold.TakeSwap(families, measured, out votes, out why);
            log.Add("stand-in \"" + name + "\": " + measured.Count + " lent, " + votes + " votes, out by " + (off == null ? "- (" + why + ")" : FromMiddle(off.Value, new LsPoint(0, 0))));
        }

        /// <summary>A family as it is at one scale: its box, and every placement its geometry gives.</summary>
        private sealed class LsLook
        {
            public int Scale;
            public LsBox Box;
            public List<LsPoint> Placements;
        }

        private Dictionary<long, LsLook> Look(List<LsItem> items)
        {
            return items.ToDictionary(i => i.Key, i => new LsLook { Scale = view.Scale, Box = LsReader.BoxIn(Get(i), view), Placements = Placements(Get(i)) });
        }

        /// <summary>Where a placed family is; else where the geometry of a legend component is placed, at the scale the view has now.</summary>
        private List<LsPoint> Placements(Element element)
        {
            LsPoint? at = LsReader.LocationPoint(element);
            if (at != null) return new List<LsPoint> { at.Value };
            try
            {
                GeometryElement things = element.get_Geometry(new Options { View = view });
                if (things != null) return things.OfType<GeometryInstance>().Select(g => LsReader.Flat(g.Transform.Origin)).ToList();
            }
            catch (Exception problem)
            {
                log.Error("geometry of " + element.Id.Value, problem);
            }
            return new List<LsPoint>();
        }

        /// <summary>
        /// Reads the insertion point at each scale. Revit 2024 keeps the middle of a legend component's box where it is when the scale
        /// changes, so the insertion point, and the symbol on it, slide away from there: 22.8 m for a fire panel at 1:12000. What
        /// was read at one scale says nothing about another.
        /// </summary>
        private void FindInsertion(LsFamily family, List<LsLook> looks)
        {
            string seen = "placement of " + family.Key + ", mm from the middle of its box:";
            foreach (LsLook look in looks)
                seen += " 1:" + look.Scale + " " + (look.Box == null || look.Placements.Count == 0 ? "-" : string.Join(" ", look.Placements.Take(4).Select(p => FromMiddle(p, look.Box.Centre))));
            int which = -1;
            if (looks.All(l => l.Box != null))
                which = Enumerable.Range(0, looks.Min(l => l.Placements.Count)).Cast<int?>().FirstOrDefault(n => looks.All(l => LsPins.Within(l.Box, l.Placements[n.Value], l.Scale))) ?? -1;
            if (which < 0)
            {
                log.Add(seen + ", not used");
                return;
            }
            LsPins off = LsPins.Of(From(looks[1], which), From(looks[2], which));
            log.Add(seen + "; symbol from it x " + FromMiddle(off.X, 0.0) + " y " + FromMiddle(off.Y, 0.0));
            family.Insertion = looks[0].Placements[which];
            family.Source = "geometry";
            family.Off = LsPins.OffInsertion(off, family.Dotted);
            placed[family.Key] = new KeyValuePair<int, LsPoint>(which, family.Off.Value);
        }

        /// <summary>The box, measured from the insertion point.</summary>
        private static LsBox From(LsLook look, int which)
        {
            LsPoint at = look.Placements[which];
            return new LsBox(look.Box.X0 - at.X, look.Box.Y0 - at.Y, look.Box.X1 - at.X, look.Box.Y1 - at.Y);
        }

        /// <summary>The family's own Room Calculation Point setting, or null when it cannot be read.</summary>
        private bool? HasCalculationPoint(Element element)
        {
            Parameter component = element.get_Parameter(BuiltInParameter.LEGEND_COMPONENT);
            var type = doc.GetElement(component != null ? component.AsElementId() : element.GetTypeId()) as FamilySymbol;
            Parameter told = type == null || type.Family == null ? null : type.Family.get_Parameter(BuiltInParameter.ROOM_CALCULATION_POINT);
            return told == null ? (bool?)null : told.AsInteger() == 1;
        }

        // ---------------------------------------------------------- resizing

        /// <summary>The plan's scaling, for a curve at height z in the view.</summary>
        private Transform Grow(double z, double toZ)
        {
            Transform grow = Transform.Identity.ScaleBasis(plan.K);
            grow.Origin = new XYZ(plan.Fixed.X * (1.0 - plan.K), plan.Fixed.Y * (1.0 - plan.K), toZ - plan.K * z);
            return grow;
        }

        private static double Height(Curve curve)
        {
            return curve.IsBound ? curve.GetEndPoint(0).Z : curve.Tessellate()[0].Z;   // a full circle has no ends
        }

        private Curve Grown(Curve curve)
        {
            double z = Height(curve);
            return curve.CreateTransformed(Grow(z, z));
        }

        private bool TooShort(Curve curve)
        {
            return curve.ApproximateLength * plan.K <= doc.Application.ShortCurveTolerance;
        }

        /// <summary>Lines, regions, line based items, images, CAD and the lengths of wall and pipe samples.</summary>
        private void ResizeDrawn()
        {
            var refused = new List<LsItem>();
            if (options.Resize)
            {
                // every line before anything can regenerate, so lines aligned or joined to each other are never seen at two
                // different sizes; regions last
                foreach (LsItem item in reading.Items.OrderBy(i => i.Kind == LsKind.Line ? 0 : i.Kind == LsKind.Region ? 2 : 1))
                {
                    Action<LsItem, Element> job = JobFor(item);
                    if (job != null && !Attempt(job, item)) refused.Add(item);
                }
            }
            foreach (LsKind kind in LsText.KindOrder)
            {
                List<LsItem> some = refused.Where(i => i.Kind == kind).ToList();
                if (some.Count == 0) continue;
                kept.Add(LsText.Count(some.Count, kind) + " would not resize, so now " + (some.Count == 1 ? "prints " : "print ") + LsText.Times(oldScale, newScale));
                log.Add("kept size: " + string.Join(", ", some.Select(i => i.Key)));
            }
            int cad = Of(LsKind.Import).Count(i => redrawn.Contains(i.Key));
            if (cad > 0) kept.Add(LsText.Count(cad, "CAD block") + " exploded, scaled and grouped again");
            if (fills > 0) kept.Add(LsText.Count(fills, "solid fill is", "solid fills are") + " in them now an outline");
            if (dropped > 0) kept.Add(LsText.Count(dropped, "tiny line was", "tiny lines were") + " too small for Revit to draw at this size");
        }

        private Action<LsItem, Element> JobFor(LsItem item)
        {
            switch (item.Kind)
            {
                case LsKind.Line: return ResizeLine;
                case LsKind.Region: return ResizeRegion;
                case LsKind.Span: return ResizeSpan;
                case LsKind.Image: return ResizeImage;
                case LsKind.Import: return ResizeImport;
            }
            if (plan.Resizes(item)) return DrawAgain;
            return item.Host != null ? ResizeHost : (Action<LsItem, Element>)null;
        }

        private void ResizeLine(LsItem item, Element element)
        {
            var line = (CurveElement)element;
            if (TooShort(line.GeometryCurve)) throw new InvalidOperationException("too short for Revit at the new size");
            line.SetGeometryCurve(Grown(line.GeometryCurve), true);
        }

        private void ResizeSpan(LsItem item, Element element)
        {
            var where = (LocationCurve)element.Location;
            where.Curve = Grown(where.Curve);
        }

        private void ResizeHost(LsItem item, Element element)
        {
            if (!element.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_LENGTH).Set(item.Host.Value * plan.K))
                throw new InvalidOperationException("its length was not taken");
        }

        /// <summary>Measured, so it does not matter whether Revit has already sized the picture to suit the new scale.</summary>
        private void ResizeImage(LsItem item, Element element)
        {
            var image = (ImageInstance)element;
            double factor = item.Box.Width * plan.K / LsReader.BoxIn(image, view).Width;
            double wide = image.Width * factor, high = image.Height * factor;
            image.Width = wide;
            if (!image.LockProportions) image.Height = high;
        }

        /// <summary>
        /// Exploded, scaled and grouped again when that was asked for. Otherwise by its own scale factor, or its type's. Those are
        /// measured, because a parameter that takes a value does not always act on it.
        /// </summary>
        private void ResizeImport(LsItem item, Element element)
        {
            if (options.Explode)
            {
                DrawAgain(item, element);
                return;
            }
            if (rescaled.Contains(element.GetTypeId().Value) && IsResized(item)) return;
            if (!Attempt(ScaleInstance, item) && !Attempt(ScaleType, item)) throw new InvalidOperationException("neither of its scale factors can be changed");
        }

        private bool IsResized(LsItem item)
        {
            LsBox now = LsReader.BoxIn(Get(item), view);
            double want = Math.Max(item.Box.Width, item.Box.Height) * plan.K;
            return now != null && Math.Abs(Math.Max(now.Width, now.Height) - want) <= 0.02 * want;
        }

        private void SetFactor(LsItem item, Element holder, BuiltInParameter which)
        {
            Parameter p = holder == null ? null : holder.get_Parameter(which);
            if (p == null || p.IsReadOnly) throw new InvalidOperationException(which + " cannot be changed");
            p.Set(p.AsDouble() * plan.K);
            doc.Regenerate();
            if (!IsResized(item)) throw new InvalidOperationException(which + " made no difference");
        }

        private void ScaleInstance(LsItem item, Element element)
        {
            SetFactor(item, element, BuiltInParameter.IMPORT_INSTANCE_SCALE);
        }

        private void ScaleType(LsItem item, Element element)
        {
            ElementId type = element.GetTypeId();
            if (new FilteredElementCollector(doc).OfClass(typeof(ImportInstance)).Any(o => o.GetTypeId().Value == type.Value && !reading.Ids.ContainsKey(o.Id.Value)))
                throw new InvalidOperationException("the same CAD import is used elsewhere");
            SetFactor(item, doc.GetElement(type), BuiltInParameter.IMPORT_SCALE);
            rescaled.Add(type.Value);
        }

        // ---------------------------------------------------------- drawn again as lines

        /// <summary>The same picture in detail lines at the new size, grouped so it is still one thing to pick up.</summary>
        private void DrawAgain(LsItem item, Element element)
        {
            LsDrawing seen = LsReader.DrawingOf(doc, element, view);
            if (seen.Solid) throw new InvalidOperationException("it is a 3D model, not a flat symbol");
            if (seen.Curves.Count + seen.Chains.Sum(c => c.Key.Count) > MostLines) throw new InvalidOperationException("it has too many lines to redraw");
            var made = new List<ElementId>();
            int lost = 0;
            foreach (KeyValuePair<Curve, ElementId> one in seen.Curves)
            {
                // landing on the plane of the view
                ElementId line = TooShort(one.Key) ? null : Detail(one.Key.CreateTransformed(Grow(Height(one.Key), 0.0)), one.Value);
                if (line == null) lost++;
                else made.Add(line);
            }
            foreach (KeyValuePair<List<LsPoint>, ElementId> chain in seen.Chains)
            {
                List<LsPoint> points = LsText.LongerSteps(chain.Key.Select(plan.Scaled).ToList(), doc.Application.ShortCurveTolerance * 1.05);
                if (points.Count == 0) lost++;
                for (int n = 0; n + 1 < points.Count; n++)
                {
                    ElementId line = Detail(Line.CreateBound(new XYZ(points[n].X, points[n].Y, 0.0), new XYZ(points[n + 1].X, points[n + 1].Y, 0.0)), chain.Value);
                    if (line != null) made.Add(line);
                }
            }
            if (made.Count == 0) throw new InvalidOperationException("nothing in it could be redrawn");
            bool hidden = element.IsHidden(view);
            string name = item.Kind == LsKind.Import ? LsText.BlockName(BlockOf(element)) : null;
            doc.Delete(element.Id);
            ElementId now = made[0];
            if (made.Count > 1 || name != null)
            {
                Group group = doc.Create.NewGroup(made);
                now = group.Id;
                if (name != null) Quiet("naming a block", () => group.GroupType.Name = LsText.FreeName(name, GroupNames()));
            }
            if (hidden) view.HideElements(new List<ElementId> { now });
            swapped[item.Key] = now;
            reading.Ids[item.Key] = now;
            redrawn.Add(item.Key);
            dropped += lost;
            fills += seen.Fills;
        }

        /// <summary>The CAD block's name, from wherever this import keeps it.</summary>
        private string BlockOf(Element element)
        {
            Element type = doc.GetElement(element.GetTypeId());
            foreach (Element holder in new[] { element, type })
            {
                Parameter p = holder == null ? null : holder.get_Parameter(BuiltInParameter.IMPORT_SYMBOL_NAME);   // not every import has one
                string told = p == null ? "" : LsText.Clean(string.IsNullOrEmpty(p.AsString()) ? p.AsValueString() : p.AsString());
                if (told != "") return told;
            }
            string name = type == null ? "" : type.Name;
            if (string.IsNullOrEmpty(name) && element.Category != null) name = element.Category.Name;
            log.Add("block " + element.Id.Value + ": named from \"" + name + "\"");
            return name;
        }

        /// <summary>A detail line with its CAD layer's look, or null when Revit will not draw it.</summary>
        private ElementId Detail(Curve curve, ElementId style)
        {
            ElementId line;
            try { line = doc.Create.NewDetailCurve(view, curve).Id; }
            catch (Exception problem)
            {
                log.Error("redrawing a line", problem);
                return null;
            }
            Quiet("line look", () => LookLike(line, style));
            return line;
        }

        /// <summary>
        /// The CAD layer's colour and weight. White and black are left to the line style: either would vanish on one canvas or
        /// the other.
        /// </summary>
        private void LookLike(ElementId line, ElementId style)
        {
            Category layer = LsReader.LayerOf(doc, style);
            if (layer == null) return;
            var look = new OverrideGraphicSettings();
            Color c = layer.LineColor;
            int light = c != null && c.IsValid ? c.Red + c.Green + c.Blue : 0;
            if (light > 60 && light < 705) look.SetProjectionLineColor(c);
            int? weight = layer.GetLineWeight(GraphicsStyleType.Projection);
            if (weight > 0) look.SetProjectionLineWeight(weight.Value);
            view.SetElementOverrides(line, look);
        }

        // ---------------------------------------------------------- filled regions

        /// <summary>
        /// A filled region's outline cannot be edited from outside, so it is drawn again at the new size and everything about the
        /// old one carried over.
        /// </summary>
        private void ResizeRegion(LsItem item, Element element)
        {
            var old = (FilledRegion)element;
            var loops = new List<CurveLoop>();
            foreach (CurveLoop loop in old.GetBoundaries())
            {
                var fresh = new CurveLoop();
                foreach (Curve curve in loop)
                {
                    if (TooShort(curve)) throw new InvalidOperationException("an edge is too short for Revit");
                    fresh.Append(Grown(curve));
                }
                loops.Add(fresh);
            }
            List<KeyValuePair<LsPoint, ElementId>> styles = Edges(old).Where(e => e.Key.LineStyle != null)
                .Select(e => new KeyValuePair<LsPoint, ElementId>(plan.Scaled(e.Value), e.Key.LineStyle.Id)).ToList();
            FilledRegion now = NewRegion(old, loops);
            CopyValues(old, now);
            SetEdgeStyles(now, styles);
            view.SetElementOverrides(now.Id, view.GetElementOverrides(old.Id));
            if (old.IsHidden(view)) view.HideElements(new List<ElementId> { now.Id });
            doc.Delete(old.Id);
            swapped[item.Key] = now.Id;
            reading.Ids[item.Key] = now.Id;
        }

        private FilledRegion NewRegion(FilledRegion old, List<CurveLoop> loops)
        {
#if !REVIT2023
            if (old.IsMasking)
            {
                try { return FilledRegion.CreateMaskingRegion(doc, view.Id, loops); }
                catch (Exception problem) { log.Error("masking region", problem); }
            }
#endif
            return FilledRegion.Create(doc, old.GetTypeId(), view.Id, loops);
        }

        /// <summary>A region's edge lines, each with its middle.</summary>
        private List<KeyValuePair<CurveElement, LsPoint>> Edges(FilledRegion region)
        {
            var edges = new List<KeyValuePair<CurveElement, LsPoint>>();
            Quiet("reading region edges", () => edges.AddRange(region.GetDependentElements(null).Select(doc.GetElement).OfType<CurveElement>()
                .Select(e => new KeyValuePair<CurveElement, LsPoint>(e, LsBox.Of(LsReader.CurvePoints(e.GeometryCurve)).Centre)).ToList()));
            return edges;
        }

        private void SetEdgeStyles(FilledRegion region, List<KeyValuePair<LsPoint, ElementId>> styles)
        {
            if (styles.Count == 0) return;
            if (styles.Select(s => s.Value.Value).Distinct().Count() == 1)
            {
                Quiet("region line style", () => region.SetLineStyleId(styles[0].Value));
                return;
            }
            doc.Regenerate();
            foreach (KeyValuePair<CurveElement, LsPoint> edge in Edges(region))
            {
                KeyValuePair<LsPoint, ElementId> nearest = styles.OrderBy(s => Math.Pow(s.Key.X - edge.Value.X, 2) + Math.Pow(s.Key.Y - edge.Value.Y, 2)).First();
                Quiet("region edge style", () => edge.Key.LineStyle = doc.GetElement(nearest.Value));
            }
        }

        private void CopyValues(Element from, Element to)
        {
            foreach (Parameter p in from.Parameters)
                Quiet("copying a region value", () =>
                {
                    Parameter other = p.IsReadOnly || !p.HasValue ? null : to.get_Parameter(p.Definition);
                    if (other == null || other.IsReadOnly) return;
                    if (p.StorageType == StorageType.String) other.Set(p.AsString() ?? "");
                    else if (p.StorageType == StorageType.Double) other.Set(p.AsDouble());
                    else if (p.StorageType == StorageType.Integer) other.Set(p.AsInteger());
                });
        }

        // ---------------------------------------------------------- draw order

        /// <summary>
        /// Back to front, noted before any region is drawn again: a new one lands on top of everything it used to sit behind.
        /// Null when there is nothing to put back, empty when Revit cannot say (2023).
        /// </summary>
        private List<long> DrawOrder()
        {
            if (!options.Resize || !Of(LsKind.Region).Any()) return null;
#if !REVIT2023
            try
            {
                var ids = new HashSet<ElementId>();
                foreach (ElementId id in reading.Ids.Values)
                {
                    try
                    {
                        if (DetailElementOrderUtils.IsDetailElement(doc, view, id)) ids.Add(id);
                    }
                    catch (Exception)
                    {
                    }
                }
                return DetailElementOrderUtils.GetDrawOrderForDetails(view, ids).Select(i => i.Value).ToList();
            }
            catch (Exception problem)
            {
                log.Error("reading the draw order", problem);
            }
#endif
            return new List<long>();
        }

        private void Restack(List<long> order)
        {
            List<long> regions = swapped.Keys.Where(k => !redrawn.Contains(k)).ToList();
            if (order == null || regions.Count == 0) return;
            try
            {
                if (order.Count > 0)
                {
                    foreach (long key in order.Skip(regions.Where(order.Contains).Min(k => order.IndexOf(k))))
                        if (!redrawn.Contains(key)) DetailElementOrderUtils.BringToFront(doc, view, reading.Ids[key]);
                }
                else
                    foreach (long key in regions.OrderByDescending(k => k)) DetailElementOrderUtils.SendToBack(doc, view, swapped[key]);
            }
            catch (Exception problem)
            {
                log.Error("draw order", problem);
                kept.Add("Check the filled regions sit behind their text");
            }
        }

        // ---------------------------------------------------------- placing

        /// <summary>
        /// Where the element's anchor is at this moment, measured the same way as before. Symbols nested in a family change size
        /// with the scale, so the middle of a component has to be taken again.
        /// </summary>
        private LsPoint AnchorNow(LsItem item)
        {
            Element element = Get(item);
            switch (item.Kind)
            {
                case LsKind.Text: return LsReader.Flat(((TextNote)element).Coord);
                case LsKind.Tag: return LsReader.Flat(((IndependentTag)element).TagHeadPosition);
                case LsKind.Line: return LsBox.Of(LsReader.CurvePoints(((CurveElement)element).GeometryCurve)).Centre;
                case LsKind.Region: return LsBox.Of(LsReader.Outline((FilledRegion)element).SelectMany(s => s)).Centre;
            }
            LsPoint? at = item.Kind == LsKind.Symbol ? LsReader.LocationPoint(element) : null;
            if (at != null) return at.Value;
            KeyValuePair<int, LsPoint> held;
            if (placed.TryGetValue(item.Key, out held))
            {
                LsPoint known;
                if (justRead.TryGetValue(item.Key, out known)) return known + held.Value;
                List<LsPoint> now = Placements(element);
                if (held.Key < now.Count) return now[held.Key] + held.Value;
                const string lost = "Some families could not be placed, so check each symbol against its text";
                if (!kept.Contains(lost)) kept.Add(lost);
                throw new InvalidOperationException("Its insertion point can no longer be read");
            }
            LsBox box = LsReader.BoxIn(element, view), first;
            if (box == null) return item.Anchor;
            // the symbol has gone as far as its box has
            return probed.TryGetValue(item.Key, out first) && first != null ? item.Anchor + new LsPoint(box.X0 - first.X0, box.Y0 - first.Y0) : box.Centre;
        }

        private LsPoint Gap(LsItem item) { return plan.Target(item) - AnchorNow(item); }

        private static double Size(LsPoint gap) { return Math.Max(Math.Abs(gap.X), Math.Abs(gap.Y)); }

        private void Shift(LsItem item, LsPoint gap)
        {
            var move = new XYZ(gap.X, gap.Y, 0.0);
            var tag = Get(item) as IndependentTag;
            if (tag != null) tag.TagHeadPosition = tag.TagHeadPosition + move;
            else ElementTransformUtils.MoveElement(doc, reading.Ids[item.Key], move);
        }

        private void Move()
        {
            var asOne = new HashSet<long>();
            foreach (LsPiece piece in plan.Pieces.Where(p => p.Keys.Count > 1))
                Quiet("moving a drawing in one", () =>
                {
                    ElementTransformUtils.MoveElements(doc, piece.Keys.Select(k => reading.Ids[k]).ToList(), new XYZ(piece.Delta.X, piece.Delta.Y, 0.0));
                    asOne.UnionWith(piece.Keys);
                });
            // every gap is measured before anything moves
            var gaps = new List<KeyValuePair<LsItem, LsPoint>>();
            foreach (LsItem item in reading.Items.Where(i => i.Kind != LsKind.Dim && !asOne.Contains(i.Key) && !redrawn.Contains(i.Key)))
                Quiet("measuring " + item.Key, () => gaps.Add(new KeyValuePair<LsItem, LsPoint>(item, Gap(item))));
            justRead.Clear();
            foreach (KeyValuePair<LsItem, LsPoint> one in gaps.Where(g => Size(g.Value) > 1e-9))
                Quiet("moving " + one.Key.Kind + " " + one.Key.Key, () => Shift(one.Key, one.Value));
            doc.Regenerate();
            MoveDimensions();
        }

        /// <summary>The ends of a dimension follow what it measures. Only the line itself has to be brought across, square to its own direction.</summary>
        private void MoveDimensions()
        {
            foreach (LsItem item in Of(LsKind.Dim).Where(i => i.Straight))
                Quiet("dimension " + item.Key, () =>
                {
                    var line = (Line)((Dimension)Get(item)).Curve;
                    LsPoint gap = plan.Target(item) - LsReader.Flat(line.Origin);
                    var across = new LsPoint(-line.Direction.Y, line.Direction.X);
                    double off = gap.X * across.X + gap.Y * across.Y;
                    if (Math.Abs(off) > 1e-9) Shift(item, new LsPoint(across.X * off, across.Y * off));
                });
            int curved = Of(LsKind.Dim).Count(i => !i.Straight);
            if (curved > 0) kept.Add(LsText.Count(curved, "dimension is", "dimensions are") + " not straight, so check where the text sits");
        }

        private void Leaders()
        {
            foreach (LsItem item in reading.Items.Where(i => i.Leaders.Count > 0))
            {
                try
                {
                    var tag = Get(item) as IndependentTag;
                    if (tag != null) TagLeaders(item, tag);
                    else NoteLeaders(item, LsReader.LeadersOf(Get(item)));
                }
                catch (Exception problem)
                {
                    log.Error("leader on " + item.Key, problem);
                    string words = "A leader on " + item.Key + " needs a look";
                    if (!kept.Contains(words)) kept.Add(words);
                }
            }
        }

        private XYZ LeaderTo(LsItem item, LsLeader leader, double z)
        {
            LsPoint to = plan.LeaderPoint(item, leader);
            return new XYZ(to.X, to.Y, z);
        }

        /// <summary>Ends first: moving an end can take the elbow with it.</summary>
        private void NoteLeaders(LsItem item, IList<Leader> leaders)
        {
            List<LsLeader> ends = item.Leaders.Where(l => !l.Elbow).ToList(), elbows = item.Leaders.Where(l => l.Elbow).ToList();
            for (int n = 0; n < Math.Min(leaders.Count, ends.Count); n++) leaders[n].End = LeaderTo(item, ends[n], leaders[n].End.Z);
            for (int n = 0; n < Math.Min(leaders.Count, elbows.Count); n++) leaders[n].Elbow = LeaderTo(item, elbows[n], leaders[n].Elbow.Z);
        }

        private void TagLeaders(LsItem item, IndependentTag tag)
        {
            var ends = new Queue<LsLeader>(item.Leaders.Where(l => !l.Elbow));
            var elbows = new Queue<LsLeader>(item.Leaders.Where(l => l.Elbow));
            foreach (Reference reference in tag.GetTaggedReferences())
            {
                if (ends.Count > 0) tag.SetLeaderEnd(reference, LeaderTo(item, ends.Dequeue(), tag.GetLeaderEnd(reference).Z));
                if (elbows.Count > 0 && tag.HasLeaderElbow(reference)) tag.SetLeaderElbow(reference, LeaderTo(item, elbows.Dequeue(), tag.GetLeaderElbow(reference).Z));
            }
        }

        /// <summary>
        /// Revit holds a text box's width on paper, so there should be nothing to do here. It is checked, not assumed: a note
        /// whose box has changed would wrap differently and push its row out of line.
        /// </summary>
        private void TextWidths(Dictionary<long, double> widths)
        {
            foreach (LsItem item in Of(LsKind.Text))
                Quiet("text width " + item.Key, () =>
                {
                    var note = (TextNote)Get(item);
                    double was = widths[item.Key];
                    if (Math.Abs(note.Width - was) <= 1e-6) return;
                    log.Add("text " + item.Key + ": width " + Num(note.Width) + " back to " + Num(was));
                    note.Width = Math.Min(Math.Max(was, note.GetMinimumAllowedWidth()), note.GetMaximumAllowedWidth());
                });
        }

        /// <summary>Measure everything again, put right whatever is off, and count only what is really in place.</summary>
        private void CheckPlaces()
        {
            List<KeyValuePair<LsItem, LsPoint>> off = OutOfPlace();
            if (off.Count > 0)
            {
                log.Add("second pass on " + string.Join(", ", off.Select(o => o.Key.Key)));
                foreach (KeyValuePair<LsItem, LsPoint> one in off) Quiet("second pass " + one.Key.Key, () => Shift(one.Key, one.Value));
                doc.Regenerate();
                Leaders();   // a note takes its leaders along when it moves
                off = OutOfPlace();
            }
            report.Placed = reading.Items.Count(i => i.Kind != LsKind.Dim) - off.Count;
            if (off.Count == 0) return;
            kept.Add(LsText.Count(off.Count, "element") + " would not go where it should");
            foreach (KeyValuePair<LsItem, LsPoint> one in off) log.Add("off: " + one.Key.Kind + " " + one.Key.Key + " by " + Show(one.Value));
        }

        private List<KeyValuePair<LsItem, LsPoint>> OutOfPlace()
        {
            var off = new List<KeyValuePair<LsItem, LsPoint>>();
            foreach (LsItem item in reading.Items.Where(i => i.Kind != LsKind.Dim && !redrawn.Contains(i.Key)))
                Quiet("checking " + item.Key, () =>
                {
                    LsPoint gap = Gap(item);
                    if (Size(gap) > PaperTolerance * newScale) off.Add(new KeyValuePair<LsItem, LsPoint>(item, gap));
                });
            return off;
        }

        /// <summary>
        /// How big each family really prints now. It cannot be worked out beforehand: a symbol nested in one is sized on paper,
        /// its body is not. The biggest are the ones that hide or swamp the rest.
        /// </summary>
        private void Sizes()
        {
            double most = 0;
            foreach (LsItem item in reading.Items.Where(i => i.RealSize && !redrawn.Contains(i.Key)))
            {
                LsBox box = atEnd[item.Key] = LsReader.BoxIn(Get(item), view);
                double was = Math.Max(item.Box.Width, item.Box.Height) / oldScale;
                if (box == null || was <= 0)
                {
                    log.Add(item.Key + " has nothing to show at this scale");
                    continue;
                }
                double now = Math.Max(box.Width, box.Height) / newScale;
                log.Add("family " + item.Key + " \"" + Get(item).Name + "\": " + Num(now * LsPlan.Mm) + " mm on paper, was " + Num(was * LsPlan.Mm));
                if (now <= 2.5 * was && was <= 2.5 * now) continue;   // no more than a step
                report.Grown.Add(item.Key);
                most = Math.Max(most, now / was);
            }
            if (report.Grown.Count == 0) return;
            kept.Add(LsText.Count(report.Grown.Count, LsKind.Component) + (report.Grown.Count == 1 ? " prints " : " print ") +
                     (most > 1 ? "up to " + most.ToString("0", CultureInfo.InvariantCulture) + " times larger" : "much smaller") + ", as families keep their real size");
        }

        // ---------------------------------------------------------- the sheets

        private LsPoint OutlineCentre()
        {
            BoundingBoxUV o = view.Outline;
            return new LsPoint((o.Min.U + o.Max.U) / 2.0, (o.Min.V + o.Max.V) / 2.0);
        }

        private List<HeldPort> NoteViewports()
        {
            var ports = new List<HeldPort>();
            if (!options.HoldSheets) return ports;
            foreach (Viewport port in LsReader.Viewports(doc, view))
            {
                if (closedPorts.Contains(port.Id.Value))
                {
                    Note("Sheet " + LsReader.SheetNumber(doc, port) + " is in use by someone else, so check the view on it");
                    continue;
                }
                Quiet("viewport", () => ports.Add(new HeldPort
                {
                    Id = port.Id, Middle = LsReader.Flat(port.GetBoxCenter()), Outline = OutlineCentre(),
                    Turn = port.Rotation == ViewportRotation.Clockwise ? LsTurn.Clockwise
                         : port.Rotation == ViewportRotation.Counterclockwise ? LsTurn.Anticlockwise : LsTurn.None,
                }));
            }
            return ports;
        }

        /// <summary>
        /// The viewport's middle is the middle of whatever the view holds, and that moves when families print at a new size. The
        /// layout's fixed point is what has to stay still on the sheet.
        /// </summary>
        private void HoldViewports(List<HeldPort> ports)
        {
            if (ports.Count == 0) return;
            // a point of the view measured the way View.Outline measures
            LsPoint still = plan.Fixed - LsReader.Flat(view.Origin);
            try
            {
                Step("Hold the view on its sheets", () =>
                {
                    doc.Regenerate();
                    LsPoint outline = OutlineCentre();
                    foreach (HeldPort held in ports)
                    {
                        var port = (Viewport)doc.GetElement(held.Id);
                        LsPoint to = LsSheet.ViewportCentre(LsSheet.OnSheet(held.Middle, held.Outline, oldScale, still, held.Turn), outline, newScale, still, held.Turn);
                        bool pinned = port.Pinned;
                        if (pinned) port.Pinned = false;
                        port.SetBoxCenter(new XYZ(to.X, to.Y, port.GetBoxCenter().Z));
                        if (pinned) port.Pinned = true;
                    }
                });
                report.Sheets = ports.Count;
            }
            catch (Exception problem)
            {
                log.Error("sheets", problem);
                Note("Check where the view sits on its sheets");
            }
        }

        // ---------------------------------------------------------- the screen

        private UIView OpenView() { return uidoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId.Value == view.Id.Value); }

        /// <summary>What the screen shows of the view; null when it is not open.</summary>
        private IList<XYZ> Corners()
        {
            try
            {
                UIView open = OpenView();
                return open == null ? null : open.GetZoomCorners();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Zoom by the same factor, so the screen looks as it did.</summary>
        private void Show(IList<XYZ> corners)
        {
            if (corners == null) return;
            Quiet("zoom", () =>
            {
                List<XYZ> to = corners.Select(c => new XYZ(plan.Scaled(LsReader.Flat(c)).X, plan.Scaled(LsReader.Flat(c)).Y, c.Z)).ToList();
                OpenView().ZoomAndCenterRectangle(to[0], to[1]);
            });
        }

        // ---------------------------------------------------------- for the log

        private static string Num(double value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }

        private static string Show(LsPoint p) { return "(" + Num(p.X) + ", " + Num(p.Y) + ")"; }

        private static string FromMiddle(IEnumerable<double> values, double middle)
        {
            return "[" + string.Join(", ", values.Select(v => Math.Round((v - middle) * LsPlan.Mm).ToString("0", CultureInfo.InvariantCulture))) + "]";
        }

        private static string FromMiddle(LsPoint p, LsPoint middle)
        {
            return FromMiddle(new[] { p.X - middle.X, p.Y - middle.Y }, 0.0);
        }
    }
}
