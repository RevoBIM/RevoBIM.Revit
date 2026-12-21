using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.TransferSingle
{
    /// <summary>The one ExternalEvent of the modeless window: every model read after the first and every write runs here.</summary>
    public sealed class TsEventHandler : IExternalEventHandler
    {
        public Action<UIApplication> Job;
        public Action<string> OnError;
        public readonly ExternalEvent Event;

        public TsEventHandler()
        {
            Event = ExternalEvent.Create(this);
        }

        public void Execute(UIApplication app)
        {
            Action<UIApplication> job = Job;
            Job = null;
            if (job == null) return;
            try
            {
                job(app);
            }
            catch (Exception err)
            {
                TsLog.Write("error: handler: " + err);
                try
                {
                    if (OnError != null) OnError(err.ToString());
                }
                catch (Exception)
                {
                }
            }
        }

        public string GetName()
        {
            return "RevoBIM Transfer Single";
        }
    }

    /// <summary>What was ticked on one tab, with the model it comes from.</summary>
    public sealed class TsBatch
    {
        public Document Source;
        public string SourceTitle;
        public List<TsItem> Items = new List<TsItem>();
    }

    /// <summary>A publish setting whose name the target already has: replace the target's, add the source's as "Name (1)", or leave it.</summary>
    public enum TsNameChoice { Overwrite, AddCopy, Skip }

    public sealed class TsOptions
    {
        /// <summary>Replace what already exists in the target under the same name (otherwise it is left alone).</summary>
        public bool Replace;

        /// <summary>Publish tab: the source set (by name) that becomes the target's default (current) view/sheet set.</summary>
        public string DefaultSet;

        /// <summary>Publish tab: the answer per name clash, under <see cref="NameKey"/>.</summary>
        public readonly Dictionary<string, TsNameChoice> Names = new Dictionary<string, TsNameChoice>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Publish tab: the views and sheets (target title | view key) to overwrite with the source's; the rest use the target's own.</summary>
        public readonly HashSet<string> OverwriteViews = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static string NameKey(string target, TsKind kind, string name)
        {
            return target + "|" + kind + "|" + name;
        }

        /// <summary>No answer means there was no clash when the run was checked: the target's one is left alone.</summary>
        public TsNameChoice NameChoice(string target, TsKind kind, string name)
        {
            TsNameChoice c;
            return Names.TryGetValue(NameKey(target, kind, name), out c) ? c : TsNameChoice.Skip;
        }
    }

    /// <summary>Used: the target's own view or sheet went into the set (it already had one by that name).</summary>
    public enum TsStatus { Added, Updated, Used, Skipped, Failed }

    /// <summary>A publish setting the target already has under that name.</summary>
    public sealed class TsNameClash
    {
        public string Target;
        public TsKind Kind;
        public string Name;
        /// <summary>The name an added copy would get, e.g. "Name (1)".</summary>
        public string Suggested;
    }

    /// <summary>A view or sheet of a ticked set that the target already has, and that could be overwritten with the source's.</summary>
    public sealed class TsViewClash
    {
        public string Target;
        public string Key;
        public string Label;
        public string Set;
    }

    public sealed class TsPublishScan
    {
        public readonly List<TsNameClash> Names = new List<TsNameClash>();
        public readonly List<TsViewClash> Views = new List<TsViewClash>();
        /// <summary>Per target, the ticked model views it does not have: Revit cannot copy those, so they are left out of the set.</summary>
        public readonly List<string> Missing = new List<string>();
    }

    public sealed class TsLine
    {
        public TsItem Item;
        public TsStatus Status;
        public string Note = "";

        public string Text()
        {
            string where = Item.Group == null ? TsCore.KindLabel(Item.Kind) : Item.Group.Name;
            return where + " / " + Item.Name + (string.IsNullOrEmpty(Note) ? "" : " - " + Note);
        }
    }

    public sealed class TsTargetResult
    {
        public string Title;
        /// <summary>The view/sheet set (its name in the target) made the default set there, null when none was.</summary>
        public string DefaultSet;
        public readonly List<TsLine> Lines = new List<TsLine>();

        public int Count(TsStatus s)
        {
            return Lines.Count(l => l.Status == s);
        }

        public void Add(TsItem item, TsStatus status, string note)
        {
            Lines.Add(new TsLine { Item = item, Status = status, Note = note ?? "" });
        }
    }

    public sealed class TsResult
    {
        public readonly List<TsTargetResult> Targets = new List<TsTargetResult>();
        public bool Cancelled;
        public double Seconds;

        public TsTargetResult For(string title)
        {
            TsTargetResult r = Targets.FirstOrDefault(t => t.Title == title);
            if (r == null)
            {
                r = new TsTargetResult { Title = title };
                Targets.Add(r);
            }
            return r;
        }

        public int Count(TsStatus s)
        {
            return Targets.Sum(t => t.Count(s));
        }
    }

    /// <summary>Warnings deleted, errors resolved where Revit offers a resolution, so a run is not stopped by dialogs.</summary>
    internal sealed class TsFailures : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            try
            {
                bool resolved = false, stuck = false;
                foreach (FailureMessageAccessor f in accessor.GetFailureMessages())
                {
                    if (f.GetSeverity() == FailureSeverity.Warning)
                    {
                        accessor.DeleteWarning(f);
                    }
                    else if (f.HasResolutions())
                    {
                        accessor.ResolveFailure(f);
                        resolved = true;
                    }
                    else
                    {
                        stuck = true;
                    }
                }
                // an error with no way out rolls back quietly (no dialog); the run then retries item by item
                if (stuck) return FailureProcessingResult.ProceedWithRollBack;
                return resolved ? FailureProcessingResult.ProceedWithCommit : FailureProcessingResult.Continue;
            }
            catch (Exception)
            {
                return FailureProcessingResult.Continue;
            }
        }
    }

    /// <summary>Duplicate type names: keep the target's own type (Revit's "use destination types").</summary>
    internal sealed class TsUseDestinationTypes : IDuplicateTypeNamesHandler
    {
        public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args)
        {
            return DuplicateTypeAction.UseDestinationTypes;
        }
    }

    /// <summary>A family reloaded over the target's copy: the source's version and its parameter values win.</summary>
    internal sealed class TsOverwriteFamily : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
        {
            overwriteParameterValues = true;
            return true;
        }

        public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
        {
            source = FamilySource.Family;
            overwriteParameterValues = true;
            return true;
        }
    }

    /// <summary>
    /// The transfer. Per target one TransactionGroup ("RevoBIM Transfer Single", one undo); inside it one transaction per kind,
    /// each item in its own SubTransaction so one refusal does not cost the others. A kind whose transaction will not commit
    /// is run again item by item. Families that already exist and are to be replaced are reloaded afterwards, outside any
    /// transaction (LoadFamily needs that).
    /// </summary>
    public static class TsOps
    {
        private sealed class Outcome
        {
            public TsStatus Status;
            public string Note;
            public bool Reload;

            public static Outcome Of(TsStatus s, string note)
            {
                return new Outcome { Status = s, Note = note };
            }
        }

        private sealed class Reload
        {
            public Document Source;
            public TsItem Item;
            public Document Target;
            public TsTargetResult Result;
        }

        /// <summary>Per source/target pair: the target indexes and the name maps, built once.</summary>
        private sealed class Ctx
        {
            public Document Src, Tgt;
            public TsOptions Opt;
            /// <summary>The set made current by the last kind run (its name in the target).</summary>
            public string MadeCurrent;
            private readonly Dictionary<TsKind, Dictionary<string, Element>> indexes = new Dictionary<TsKind, Dictionary<string, Element>>();
            private readonly Dictionary<TsKind, Dictionary<ElementId, string>> srcKeys = new Dictionary<TsKind, Dictionary<ElementId, string>>();

            public Element Find(TsKind kind, string key)
            {
                Dictionary<string, Element> map;
                if (!indexes.TryGetValue(kind, out map))
                {
                    map = TsCore.Index(Tgt, kind);
                    indexes[kind] = map;
                }
                Element el;
                if (map.TryGetValue(key, out el) && el != null && el.IsValidObject) return el;
                return null;
            }

            public void Forget(TsKind kind)
            {
                indexes.Remove(kind);
            }

            /// <summary>After a rolled-back transaction the indexes may point at elements that are gone, or have lost a rename.</summary>
            public void ForgetAll()
            {
                indexes.Clear();
                views = null;
            }

            /// <summary>Publish tab: source view or sheet -> the target's one going into the sets (its own or a copy).</summary>
            public readonly Dictionary<ElementId, ElementId> ViewMap = new Dictionary<ElementId, ElementId>();
            private Dictionary<string, View> views;

            public View FindView(string key)
            {
                if (views == null) views = TsCore.ViewIndex(Tgt);
                View v;
                return views.TryGetValue(key, out v) && v != null && v.IsValidObject ? v : null;
            }

            /// <summary>"Name (1)", "Name (2)" ... : the first no view of that type in the target has.</summary>
            public string FreeViewName(ViewType type, string name)
            {
                for (int n = 1; n < 1000; n++)
                {
                    string candidate = name + " (" + n + ")";
                    if (FindView("view|" + type + "|" + candidate) == null) return candidate;
                }
                return name + " (" + DateTime.Now.ToString("yyMMdd-HHmmss") + ")";
            }

            public void RememberView(string key, View v)
            {
                if (views != null && v != null) views[key] = v;
            }

            public void ForgetView(string key)
            {
                if (views != null) views.Remove(key);
            }

            /// <summary>
            /// Puts a new element into an index already built, instead of throwing the index away: copying 500 types used to
            /// read every type in the target 500 times. An index not built yet is read fresh when first needed.
            /// </summary>
            public void Remember(TsKind kind, string key, Element el)
            {
                Dictionary<string, Element> map;
                if (key != null && el != null && indexes.TryGetValue(kind, out map)) map[key] = el;
            }

            /// <summary>The key a source element has (to find its twin in the target). One reverse map per kind.</summary>
            public string SourceKey(TsKind kind, ElementId id)
            {
                Dictionary<ElementId, string> map;
                if (!srcKeys.TryGetValue(kind, out map))
                {
                    map = new Dictionary<ElementId, string>();
                    foreach (KeyValuePair<string, Element> kv in TsCore.Index(Src, kind))
                        if (!map.ContainsKey(kv.Value.Id)) map[kv.Value.Id] = kv.Key;
                    srcKeys[kind] = map;
                }
                string key;
                return map.TryGetValue(id, out key) ? key : null;
            }

            public CopyPasteOptions CopyOptions()
            {
                var o = new CopyPasteOptions();
                o.SetDuplicateTypeNamesHandler(new TsUseDestinationTypes());
                return o;
            }

            public ICollection<ElementId> Copy(ICollection<ElementId> ids)
            {
                return ElementTransformUtils.CopyElements(Src, ids, Tgt, Transform.Identity, CopyOptions());
            }

            /// <summary>The target's twin of a source element, copied over when it is missing. Invalid id when it cannot be had.</summary>
            public ElementId MapOrCopy(TsKind kind, ElementId sourceId)
            {
                if (sourceId == null || sourceId.Equals(ElementId.InvalidElementId)) return ElementId.InvalidElementId;
                string key = SourceKey(kind, sourceId);
                if (key == null) return ElementId.InvalidElementId;
                Element twin = Find(kind, key);
                if (twin != null) return twin.Id;
                try
                {
                    ICollection<ElementId> made = Copy(new List<ElementId> { sourceId });
                    if (made.Count == 0) return ElementId.InvalidElementId;
                    Remember(kind, key, Tgt.GetElement(made.First()));
                    return made.First();
                }
                catch (Exception)
                {
                    return ElementId.InvalidElementId;
                }
            }
        }

        public static TsResult Run(List<TsBatch> batches, List<Document> targets, TsOptions opt, Action<int, int, string> report, Func<bool> cancelled)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var result = new TsResult();
            var reloads = new List<Reload>();
            int total = targets.Count * batches.Sum(b => b.Items.Count);
            int done = 0;

            foreach (Document target in targets)
            {
                TsTargetResult tr = result.For(target.Title);
                if (result.Cancelled)
                {
                    foreach (TsBatch b in batches)
                        foreach (TsItem i in b.Items) tr.Add(i, TsStatus.Skipped, "cancelled");
                    continue;
                }
                TsLog.Write("run: target '" + target.Title + "', workshared " + target.IsWorkshared);
                using (var tg = new TransactionGroup(target, "RevoBIM Transfer Single"))
                {
                    tg.Start();
                    foreach (TsBatch b in batches)
                    {
                        if (b.Source.Equals(target))
                        {
                            foreach (TsItem i in b.Items) tr.Add(i, TsStatus.Skipped, "this is the model it comes from");
                            done += b.Items.Count;
                            continue;
                        }
                        var ctx = new Ctx { Src = b.Source, Tgt = target, Opt = opt };
                        foreach (IGrouping<TsKind, TsItem> kind in b.Items.GroupBy(i => i.Kind).OrderBy(g => TsCore.RunOrder(g.Key)))
                        {
                            List<TsItem> items = kind.ToList();
                            if (cancelled())
                            {
                                result.Cancelled = true;
                                foreach (TsItem i in items) tr.Add(i, TsStatus.Skipped, "cancelled");
                                done += items.Count;
                                continue;
                            }
                            if (report != null) report(done, total, target.Title + ": " + TsCore.KindLabel(kind.Key));
                            RunKind(ctx, kind.Key, items, tr, reloads, b.Source);
                            done += items.Count;
                        }
                    }
                    if (tg.GetStatus() == TransactionStatus.Started) tg.Assimilate();
                }
            }

            if (reloads.Count > 0) RunReloads(reloads, result, report, total);
            result.Seconds = clock.Elapsed.TotalSeconds;
            if (report != null) report(total, total, "Done");
            TsLog.Write("run: added " + result.Count(TsStatus.Added) + ", updated " + result.Count(TsStatus.Updated) + ", skipped " +
                        result.Count(TsStatus.Skipped) + ", failed " + result.Count(TsStatus.Failed) + ", " + result.Seconds.ToString("0.0") + " s" +
                        (result.Cancelled ? ", cancelled" : ""));
            foreach (TsTargetResult t in result.Targets)
                foreach (TsLine l in t.Lines)
                    if (l.Status == TsStatus.Failed) TsLog.Write("failed: [" + t.Title + "] " + l.Text());
            return result;
        }

        private static void Start(Transaction t)
        {
            t.Start();
            FailureHandlingOptions fho = t.GetFailureHandlingOptions();
            fho.SetFailuresPreprocessor(new TsFailures());
            fho.SetClearAfterRollback(true);
            t.SetFailureHandlingOptions(fho);
        }

        private static void RunKind(Ctx ctx, TsKind kind, List<TsItem> items, TsTargetResult tr, List<Reload> reloads, Document source)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool retried = false;
            var outcomes = new List<KeyValuePair<TsItem, Outcome>>();
            TransactionStatus status = TransactionStatus.Uninitialized;
            string commitError = null;
            ctx.MadeCurrent = null;
            using (var t = new Transaction(ctx.Tgt, "RevoBIM Transfer Single - " + TsCore.KindLabel(kind)))
            {
                try
                {
                    Start(t);
                    foreach (TsItem item in items) outcomes.Add(new KeyValuePair<TsItem, Outcome>(item, ApplyGuarded(ctx, item)));
                    status = t.Commit();
                }
                catch (Exception err)
                {
                    commitError = err.Message;
                    if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                }
            }

            if (status != TransactionStatus.Committed)
            {
                // one bad item spoiled the lot: again, one item per transaction
                TsLog.Write("run: " + kind + " did not commit (" + (commitError ?? status.ToString()) + "), retrying item by item");
                outcomes.Clear();
                ctx.ForgetAll();
                ctx.MadeCurrent = null;
                // the views copied in that rolled-back transaction are gone; the sets' own retry keeps what the views phase made
                if (kind == TsKind.PublishView) ctx.ViewMap.Clear();
                retried = true;
                foreach (TsItem item in items)
                {
                    Outcome o;
                    using (var t = new Transaction(ctx.Tgt, "RevoBIM Transfer Single - " + item.Name))
                    {
                        try
                        {
                            Start(t);
                            string before = ctx.MadeCurrent;
                            o = ApplyGuarded(ctx, item);
                            TransactionStatus s = t.Commit();
                            if (s != TransactionStatus.Committed && o.Status != TsStatus.Failed && o.Status != TsStatus.Skipped)
                                o = Outcome.Of(TsStatus.Failed, "Revit refused the change (" + s + ")");
                            if (s != TransactionStatus.Committed) ctx.MadeCurrent = before;
                        }
                        catch (Exception err)
                        {
                            if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                            o = Outcome.Of(TsStatus.Failed, err.Message);
                        }
                    }
                    outcomes.Add(new KeyValuePair<TsItem, Outcome>(item, o));
                }
            }

            if (ctx.MadeCurrent != null) tr.DefaultSet = ctx.MadeCurrent;
            foreach (KeyValuePair<TsItem, Outcome> kv in outcomes)
            {
                if (kv.Value.Reload) reloads.Add(new Reload { Source = source, Item = kv.Key, Target = ctx.Tgt, Result = tr });
                else tr.Add(kv.Key, kv.Value.Status, kv.Value.Note);
            }
            TsLog.Write("kind: " + kind + ", " + items.Count + " " + TsCore.Plural(items.Count, "item", "items") + " in " +
                        clock.Elapsed.TotalSeconds.ToString("0.00") + " s" + (retried ? " (retried one by one)" : "") + " -> " +
                        string.Join(", ", outcomes.GroupBy(o => o.Value.Reload ? "reload" : o.Value.Status.ToString().ToLowerInvariant())
                                                  .Select(g => g.Key + " " + g.Count())));
            // one line per item, so a pasted log says exactly what happened to each (failures are repeated at the end)
            foreach (KeyValuePair<TsItem, Outcome> kv in outcomes.Take(400))
                TsLog.Write("  " + (kv.Value.Reload ? "reload" : kv.Value.Status.ToString().ToLowerInvariant()) + ": " + kv.Key.Name +
                            (string.IsNullOrEmpty(kv.Value.Note) ? "" : " - " + kv.Value.Note));
            if (outcomes.Count > 400) TsLog.Write("  ... " + (outcomes.Count - 400) + " more");
        }

        /// <summary>One item in a SubTransaction: what it changed is undone when it throws.</summary>
        private static Outcome ApplyGuarded(Ctx ctx, TsItem item)
        {
            using (var st = new SubTransaction(ctx.Tgt))
            {
                try
                {
                    st.Start();
                    Outcome o = Apply(ctx, item);
                    if (o.Status == TsStatus.Failed) st.RollBack();
                    else st.Commit();
                    return o;
                }
                catch (Exception err)
                {
                    try
                    {
                        if (st.GetStatus() == TransactionStatus.Started) st.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    return Outcome.Of(TsStatus.Failed, err.Message);
                }
            }
        }

        private static Outcome Apply(Ctx ctx, TsItem item)
        {
            switch (item.Kind)
            {
                case TsKind.Units:
                    ctx.Tgt.SetUnits(ctx.Src.GetUnits());
                    return Outcome.Of(TsStatus.Updated, "");
                case TsKind.ObjectStyle:
                case TsKind.LineStyle:
                    return ApplyStyle(ctx, item);
                case TsKind.Family:
                    return ApplyFamily(ctx, item);
                case TsKind.DwgSetup:
                    return ApplyDwg(ctx, item);
                case TsKind.PrintSetting:
                    return ApplyPrintSetting(ctx, item);
                case TsKind.ViewSheetSet:
                    return ApplySheetSet(ctx, item);
                case TsKind.PublishView:
                    return ApplyPublishView(ctx, item);
                case TsKind.View:
                    return ApplyView(ctx, item);
            }

            Element src = ctx.Src.GetElement(item.SourceId);
            if (src == null) return Outcome.Of(TsStatus.Failed, "no longer in the source model");
            Element existing = ctx.Find(item.Kind, item.Key);
            if (existing == null)
            {
                ICollection<ElementId> made = ctx.Copy(new List<ElementId> { item.SourceId });
                if (made.Count == 0) return Outcome.Of(TsStatus.Failed, "Revit copied nothing");
                ctx.Remember(item.Kind, item.Key, ctx.Tgt.GetElement(made.First()));
                return Outcome.Of(TsStatus.Added, "");
            }
            if (!ctx.Opt.Replace) return Outcome.Of(TsStatus.Skipped, "already in the target");

            switch (item.Kind)
            {
                case TsKind.LinePattern:
                    ((LinePatternElement)existing).SetLinePattern(((LinePatternElement)src).GetLinePattern());
                    return Outcome.Of(TsStatus.Updated, "");
                case TsKind.FillPattern:
                    ((FillPatternElement)existing).SetFillPattern(((FillPatternElement)src).GetFillPattern());
                    return Outcome.Of(TsStatus.Updated, "");
                case TsKind.Material:
                    return UpdateMaterial(ctx, (Material)src, (Material)existing);
                case TsKind.SystemType:
                case TsKind.ViewTemplate:
                case TsKind.Filter:
                    return Swap(ctx, item, src, existing);
                default:
                    return Outcome.Of(TsStatus.Skipped, "already in the target (replacing " + TsCore.KindLabel(item.Kind).ToLowerInvariant() + " is not supported)");
            }
        }

        // ------------------------------------------------------------------
        //  Object styles and line styles
        // ------------------------------------------------------------------

        private static Outcome ApplyStyle(Ctx ctx, TsItem item)
        {
            Category srcCat = Category.GetCategory(ctx.Src, item.SourceId);
            if (srcCat == null) return Outcome.Of(TsStatus.Failed, "no longer in the source model");
            Category tgt;
            bool made = false;
            if (item.ParentId.Equals(ElementId.InvalidElementId))
            {
                tgt = Category.GetCategory(ctx.Tgt, item.SourceId);
                if (tgt == null) return Outcome.Of(TsStatus.Failed, "the target has no such category");
            }
            else
            {
                Category parent = Category.GetCategory(ctx.Tgt, item.ParentId);
                if (parent == null) return Outcome.Of(TsStatus.Failed, "the target has no parent category");
                tgt = null;
                foreach (Category s in parent.SubCategories)
                    if (string.Equals(s.Name, srcCat.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        tgt = s;
                        break;
                    }
                if (tgt == null)
                {
                    if (!parent.CanAddSubcategory)
                        return Outcome.Of(TsStatus.Failed, "Revit does not allow a new subcategory of " + parent.Name);
                    tgt = ctx.Tgt.Settings.Categories.NewSubcategory(parent, srcCat.Name);
                    made = true;
                }
            }
            if (!made && !ctx.Opt.Replace && item.Kind == TsKind.LineStyle)
                return Outcome.Of(TsStatus.Skipped, "already in the target");

            var problems = new List<string>();
            foreach (GraphicsStyleType gst in new[] { GraphicsStyleType.Projection, GraphicsStyleType.Cut })
            {
                try
                {
                    int? w = srcCat.GetLineWeight(gst);
                    if (w.HasValue) tgt.SetLineWeight(w.Value, gst);
                }
                catch (Exception)
                {
                }
                try
                {
                    ElementId pid = srcCat.GetLinePatternId(gst);
                    if (pid != null && !pid.Equals(ElementId.InvalidElementId))
                    {
                        ElementId mapped = pid.Equals(LinePatternElement.GetSolidPatternId()) ? pid : ctx.MapOrCopy(TsKind.LinePattern, pid);
                        if (!mapped.Equals(ElementId.InvalidElementId)) tgt.SetLinePatternId(mapped, gst);
                        else if (gst == GraphicsStyleType.Projection) problems.Add("line pattern not found");
                    }
                }
                catch (Exception)
                {
                }
            }
            try
            {
                Color c = srcCat.LineColor;
                if (c != null && c.IsValid) tgt.LineColor = new Color(c.Red, c.Green, c.Blue);
            }
            catch (Exception)
            {
            }
            try
            {
                Material m = srcCat.Material;
                if (m != null)
                {
                    ElementId mapped = ctx.MapOrCopy(TsKind.Material, m.Id);
                    Material tm = mapped.Equals(ElementId.InvalidElementId) ? null : ctx.Tgt.GetElement(mapped) as Material;
                    if (tm != null) tgt.Material = tm;
                    else problems.Add("material not found");
                }
            }
            catch (Exception)
            {
            }
            return Outcome.Of(made ? TsStatus.Added : TsStatus.Updated, string.Join(", ", problems));
        }

        // ------------------------------------------------------------------
        //  Materials, replace in place: graphics and identity (the appearance asset where it can be had)
        // ------------------------------------------------------------------

        private static Outcome UpdateMaterial(Ctx ctx, Material src, Material tgt)
        {
            Try(() => tgt.Color = src.Color);
            Try(() => tgt.Transparency = src.Transparency);
            Try(() => tgt.Shininess = src.Shininess);
            Try(() => tgt.Smoothness = src.Smoothness);
            Try(() => tgt.MaterialClass = src.MaterialClass);
            Try(() => tgt.MaterialCategory = src.MaterialCategory);
            Try(() => tgt.UseRenderAppearanceForShading = src.UseRenderAppearanceForShading);
            Try(() => tgt.SurfaceForegroundPatternId = ctx.MapOrCopy(TsKind.FillPattern, src.SurfaceForegroundPatternId));
            Try(() => tgt.SurfaceForegroundPatternColor = src.SurfaceForegroundPatternColor);
            Try(() => tgt.SurfaceBackgroundPatternId = ctx.MapOrCopy(TsKind.FillPattern, src.SurfaceBackgroundPatternId));
            Try(() => tgt.SurfaceBackgroundPatternColor = src.SurfaceBackgroundPatternColor);
            Try(() => tgt.CutForegroundPatternId = ctx.MapOrCopy(TsKind.FillPattern, src.CutForegroundPatternId));
            Try(() => tgt.CutForegroundPatternColor = src.CutForegroundPatternColor);
            Try(() => tgt.CutBackgroundPatternId = ctx.MapOrCopy(TsKind.FillPattern, src.CutBackgroundPatternId));
            Try(() => tgt.CutBackgroundPatternColor = src.CutBackgroundPatternColor);
            string note = "";
            try
            {
                ElementId asset = src.AppearanceAssetId;
                var srcAsset = asset == null || asset.Equals(ElementId.InvalidElementId) ? null : ctx.Src.GetElement(asset) as AppearanceAssetElement;
                if (srcAsset != null)
                {
                    // the target's asset of that name, or a copy of the source's when it has none
                    AppearanceAssetElement twin = AppearanceAssetElement.GetAppearanceAssetElementByName(ctx.Tgt, srcAsset.Name);
                    ElementId id = twin != null ? twin.Id : ctx.Copy(new List<ElementId> { asset }).FirstOrDefault();
                    if (id != null && !id.Equals(ElementId.InvalidElementId)) tgt.AppearanceAssetId = id;
                }
            }
            catch (Exception)
            {
                note = "appearance asset kept";
            }
            return Outcome.Of(TsStatus.Updated, note);
        }

        // ------------------------------------------------------------------
        //  Types, view templates and filters, replaced: the old one renamed, the source's copied in under the real
        //  name, everything that used the old one pointed at the new one, then the old one deleted where nothing else
        //  goes with it (otherwise kept, renamed, and said so)
        // ------------------------------------------------------------------

        private static Outcome Swap(Ctx ctx, TsItem item, Element src, Element existing)
        {
            string name = existing.Name;
            string parked = name + " (replaced " + DateTime.Now.ToString("yyMMdd-HHmmss") + ")";
            existing.Name = parked;

            ICollection<ElementId> made = ctx.Copy(new List<ElementId> { src.Id });
            Element fresh = null;
            foreach (ElementId id in made)
            {
                Element e = ctx.Tgt.GetElement(id);
                if (e != null && e.GetType() == existing.GetType())
                {
                    fresh = e;
                    break;
                }
            }
            if (fresh == null) return Outcome.Of(TsStatus.Failed, "Revit copied nothing");
            ctx.Remember(item.Kind, item.Key, fresh);
            if (fresh.Name != name)
            {
                try
                {
                    fresh.Name = name;
                }
                catch (Exception)
                {
                }
            }

            int moved = 0;
            bool stillUsed;
            if (item.Kind == TsKind.ViewTemplate) moved = RepointTemplate(ctx.Tgt, existing.Id, fresh.Id, out stillUsed);
            else if (item.Kind == TsKind.Filter) moved = RepointFilter(ctx.Tgt, existing.Id, fresh.Id, out stillUsed);
            else moved = RepointType(ctx.Tgt, (ElementType)existing, fresh.Id, out stillUsed);

            string users = moved > 0 ? moved + " " + TsCore.Plural(moved, "user", "users") + " moved across" : "";
            if (!stillUsed && TryDelete(ctx.Tgt, existing.Id))
                return Outcome.Of(TsStatus.Updated, users);
            return Outcome.Of(TsStatus.Updated, (users.Length > 0 ? users + "; " : "") + "the old one is kept as '" + parked + "' (still in use)");
        }

        private static int RepointType(Document doc, ElementType old, ElementId fresh, out bool stillUsed)
        {
            int moved = 0;
            stillUsed = false;
            var coll = new FilteredElementCollector(doc).WhereElementIsNotElementType();
            if (old.Category != null) coll = coll.OfCategoryId(old.Category.Id);
            foreach (Element e in coll.ToElements())
            {
                ElementId tid;
                try
                {
                    tid = e.GetTypeId();
                }
                catch (Exception)
                {
                    continue;
                }
                if (tid == null || !tid.Equals(old.Id)) continue;
                try
                {
                    e.ChangeTypeId(fresh);
                    moved++;
                }
                catch (Exception)
                {
                    stillUsed = true;
                }
            }
            return moved;
        }

        private static int RepointTemplate(Document doc, ElementId old, ElementId fresh, out bool stillUsed)
        {
            int moved = 0;
            stillUsed = false;
            foreach (View v in TsCore.Of<View>(doc).ToList())
            {
                try
                {
                    if (!v.ViewTemplateId.Equals(old)) continue;
                    v.ViewTemplateId = fresh;
                    moved++;
                }
                catch (Exception)
                {
                    stillUsed = true;
                }
            }
            foreach (ViewFamilyType vft in TsCore.Of<ViewFamilyType>(doc).ToList())
            {
                try
                {
                    if (vft.DefaultTemplateId.Equals(old)) vft.DefaultTemplateId = fresh;
                }
                catch (Exception)
                {
                }
            }
            return moved;
        }

        /// <summary>Every view and template with the old filter gets the new one in the same place in its order, with the same settings.</summary>
        private static int RepointFilter(Document doc, ElementId old, ElementId fresh, out bool stillUsed)
        {
            int moved = 0;
            stillUsed = false;
            foreach (View v in TsCore.Of<View>(doc).ToList())
            {
                try
                {
                    if (!v.AreGraphicsOverridesAllowed()) continue;
                    IList<ElementId> ordered = v.GetOrderedFilters();
                    if (!ordered.Any(id => id.Equals(old))) continue;
                    var snap = ordered.Select(id => new
                    {
                        Id = id,
                        Over = v.GetFilterOverrides(id),
                        Visible = v.GetFilterVisibility(id),
                        Enabled = v.GetIsFilterEnabled(id),
                    }).ToList();
                    foreach (ElementId id in ordered) v.RemoveFilter(id);
                    foreach (var s in snap)
                    {
                        ElementId id = s.Id.Equals(old) ? fresh : s.Id;
                        v.AddFilter(id);
                        v.SetFilterOverrides(id, s.Over);
                        v.SetFilterVisibility(id, s.Visible);
                        v.SetIsFilterEnabled(id, s.Enabled);
                    }
                    moved++;
                }
                catch (Exception)
                {
                    stillUsed = true;
                }
            }
            return moved;
        }

        /// <summary>Deletes one element, and only that one: if Revit would take anything else with it, nothing is deleted.</summary>
        private static bool TryDelete(Document doc, ElementId id)
        {
            using (var st = new SubTransaction(doc))
            {
                try
                {
                    st.Start();
                    ICollection<ElementId> gone = doc.Delete(id);
                    if (gone != null && gone.Count <= 1)
                    {
                        st.Commit();
                        return true;
                    }
                }
                catch (Exception)
                {
                }
                try
                {
                    if (st.GetStatus() == TransactionStatus.Started) st.RollBack();
                }
                catch (Exception)
                {
                }
                return false;
            }
        }

        // ------------------------------------------------------------------
        //  Families
        // ------------------------------------------------------------------

        private static Outcome ApplyFamily(Ctx ctx, TsItem item)
        {
            var fam = ctx.Src.GetElement(item.SourceId) as Family;
            if (fam == null) return Outcome.Of(TsStatus.Failed, "no longer in the source model");
            Element existing = ctx.Find(TsKind.Family, item.Key);
            if (existing != null)
            {
                if (!ctx.Opt.Replace) return Outcome.Of(TsStatus.Skipped, "already in the target");
                return new Outcome { Status = TsStatus.Updated, Reload = true };
            }
            ICollection<ElementId> symbols = fam.GetFamilySymbolIds();
            ICollection<ElementId> made = ctx.Copy(symbols);
            Family copied = made.Select(id => ctx.Tgt.GetElement(id) as FamilySymbol).Where(s => s != null).Select(s => s.Family).FirstOrDefault();
            if (copied == null) return Outcome.Of(TsStatus.Failed, "Revit copied nothing");
            ctx.Remember(TsKind.Family, item.Key, copied);
            return Outcome.Of(TsStatus.Added, symbols.Count + " " + TsCore.Plural(symbols.Count, "type", "types"));
        }

        /// <summary>Families to replace: opened once from the source, loaded into every target that asked, closed.</summary>
        private static void RunReloads(List<Reload> reloads, TsResult result, Action<int, int, string> report, int total)
        {
            var done = new HashSet<Reload>();
            foreach (Reload first in reloads)
            {
                if (done.Contains(first)) continue;
                List<Reload> same = reloads.Where(r => !done.Contains(r) && r.Source.Equals(first.Source) && r.Item.SourceId.Equals(first.Item.SourceId)).ToList();
                foreach (Reload r in same) done.Add(r);
                if (report != null) report(total, total, "Reloading " + first.Item.Name);

                var fam = first.Source.GetElement(first.Item.SourceId) as Family;
                Document famDoc = null;
                string openError = null;
                try
                {
                    if (fam == null) openError = "no longer in the source model";
                    else famDoc = first.Source.EditFamily(fam);
                }
                catch (Exception err)
                {
                    openError = "could not open it from the source to reload (" + err.Message + ")" +
                                (first.Source.IsLinked ? " - open that model in its own right, not as a link, and try again" : "");
                }
                if (famDoc == null)
                {
                    foreach (Reload r in same) r.Result.Add(r.Item, TsStatus.Failed, openError ?? "could not open it from the source");
                    continue;
                }
                try
                {
                    foreach (Reload r in same)
                    {
                        try
                        {
                            Family loaded = famDoc.LoadFamily(r.Target, new TsOverwriteFamily());
                            r.Result.Add(r.Item, loaded != null ? TsStatus.Updated : TsStatus.Failed, loaded != null ? "reloaded over the target's copy" : "Revit did not load it");
                        }
                        catch (Exception err)
                        {
                            r.Result.Add(r.Item, TsStatus.Failed, err.Message);
                        }
                    }
                }
                finally
                {
                    try
                    {
                        famDoc.Close(false);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        // ------------------------------------------------------------------
        //  Publish settings: export setups, print settings, view/sheet sets
        // ------------------------------------------------------------------

        /// <summary>
        /// A publish setting the target already has: what the user chose for it. Overwrite keeps the element (updated in
        /// place); add-copy clears it and hands back the free "Name (n)" to create under; skip says so.
        /// </summary>
        private static Outcome NameClash(Ctx ctx, TsKind kind, string key, ref Element existing, ref string name)
        {
            if (existing == null) return null;
            switch (ctx.Opt.NameChoice(ctx.Tgt.Title, kind, key))
            {
                case TsNameChoice.Overwrite:
                    return null;
                case TsNameChoice.AddCopy:
                    name = TsCore.FreeName(key, TsCore.NamesOf(ctx.Tgt, kind));
                    existing = null;
                    return null;
                default:
                    return Outcome.Of(TsStatus.Skipped, "already in the target, left as it is");
            }
        }

        private static Outcome ApplyDwg(Ctx ctx, TsItem item)
        {
            var src = ctx.Src.GetElement(item.SourceId) as ExportDWGSettings;
            if (src == null) return Outcome.Of(TsStatus.Failed, "no longer in the source model");
            DWGExportOptions options = src.GetDWGExportOptions();
            Element found = ctx.Find(TsKind.DwgSetup, item.Key);
            string name = src.Name;
            Outcome stop = NameClash(ctx, TsKind.DwgSetup, item.Key, ref found, ref name);
            if (stop != null) return stop;
            var existing = found as ExportDWGSettings;
            if (existing != null)
            {
                existing.SetDWGExportOptions(options);
                return Outcome.Of(TsStatus.Updated, "overwritten");
            }
            ctx.Remember(TsKind.DwgSetup, name, ExportDWGSettings.Create(ctx.Tgt, name, options));
            return Outcome.Of(TsStatus.Added, name == src.Name ? "" : "added as '" + name + "'");
        }

        private static Outcome ApplyPrintSetting(Ctx ctx, TsItem item)
        {
            var src = ctx.Src.GetElement(item.SourceId) as PrintSetting;
            if (src == null) return Outcome.Of(TsStatus.Failed, "no longer in the source model");
            Element found = ctx.Find(TsKind.PrintSetting, item.Key);
            string name = src.Name;
            Outcome stop = NameClash(ctx, TsKind.PrintSetting, item.Key, ref found, ref name);
            if (stop != null) return stop;
            var existing = found as PrintSetting;

            PrintManager pm = ctx.Tgt.PrintManager;
            PrintSetup setup = pm.PrintSetup;
            if (existing != null) setup.CurrentPrintSetting = existing;
            else setup.CurrentPrintSetting = setup.InSession;
            var missed = new List<string>();
            CopyPrintParameters(src.PrintParameters, setup.CurrentPrintSetting.PrintParameters, pm, missed);
            if (existing != null) setup.Save();
            else setup.SaveAs(name);
            ctx.Forget(TsKind.PrintSetting);
            var notes = new List<string>();
            if (existing != null) notes.Add("overwritten");
            else if (name != src.Name) notes.Add("added as '" + name + "'");
            // the transferred print setting becomes the target's current one
            try
            {
                var saved = ctx.Find(TsKind.PrintSetting, name) as PrintSetting;
                if (saved != null)
                {
                    pm.PrintSetup.CurrentPrintSetting = saved;
                    notes.Add("now the current print setting");
                }
            }
            catch (Exception err)
            {
                TsLog.Write("run: could not make print setting '" + name + "' current: " + err.Message);
            }
            if (missed.Count > 0) notes.Add("not set: " + string.Join(", ", missed));
            return Outcome.Of(existing != null ? TsStatus.Updated : TsStatus.Added, string.Join("; ", notes));
        }

        private static void CopyPrintParameters(PrintParameters s, PrintParameters t, PrintManager pm, List<string> missed)
        {
            try
            {
                string paper = s.PaperSize == null ? null : s.PaperSize.Name;
                if (!string.IsNullOrEmpty(paper))
                {
                    PaperSize match = null;
                    foreach (PaperSize p in pm.PaperSizes)
                        if (string.Equals(p.Name, paper, StringComparison.OrdinalIgnoreCase))
                        {
                            match = p;
                            break;
                        }
                    if (match != null) t.PaperSize = match;
                    else missed.Add("paper size '" + paper + "' (not on this printer)");
                }
            }
            catch (Exception)
            {
                missed.Add("paper size");
            }
            Try(() => t.PageOrientation = s.PageOrientation);
            Try(() => t.PaperPlacement = s.PaperPlacement);
            Try(() => t.MarginType = s.MarginType);
            Try(() => t.OriginOffsetX = s.OriginOffsetX);
            Try(() => t.OriginOffsetY = s.OriginOffsetY);
            Try(() => t.ZoomType = s.ZoomType);
            Try(() => t.Zoom = s.Zoom);
            Try(() => t.HiddenLineViews = s.HiddenLineViews);
            Try(() => t.ColorDepth = s.ColorDepth);
            Try(() => t.RasterQuality = s.RasterQuality);
            Try(() => t.ViewLinksinBlue = s.ViewLinksinBlue);
            Try(() => t.HideReforWorkPlanes = s.HideReforWorkPlanes);
            Try(() => t.HideUnreferencedViewTags = s.HideUnreferencedViewTags);
            Try(() => t.HideScopeBoxes = s.HideScopeBoxes);
            Try(() => t.HideCropBoundaries = s.HideCropBoundaries);
            Try(() => t.MaskCoincidentLines = s.MaskCoincidentLines);
            Try(() => t.ReplaceHalftoneWithThinLines = s.ReplaceHalftoneWithThinLines);
        }

        /// <summary>
        /// A view or sheet of a ticked set. The target's own (same sheet number, or same view type and name) is used unless
        /// the user chose to overwrite it; a missing one is copied in where Revit can copy it (sheets, drafting views,
        /// schedules, legends). What goes into the sets is kept in ctx.ViewMap.
        /// </summary>
        private static Outcome ApplyPublishView(Ctx ctx, TsItem item)
        {
            var src = ctx.Src.GetElement(item.SourceId) as View;
            if (src == null) return Outcome.Of(TsStatus.Failed, "no longer in the source model");
            bool copyable = TsCore.CopyableView(src);
            View twin = ctx.FindView(item.Key);
            bool overwrite = false;
            if (twin != null)
            {
                if (!copyable || !ctx.Opt.OverwriteViews.Contains(ctx.Tgt.Title + "|" + item.Key))
                {
                    ctx.ViewMap[src.Id] = twin.Id;
                    return Outcome.Of(TsStatus.Used, copyable ? "the target's own" : "the target's own (Revit cannot copy model views between models)");
                }
                // overwrite: the target's one goes, the source's comes in under the same name or number
                ctx.Tgt.Delete(twin.Id);
                ctx.ForgetView(item.Key);
                overwrite = true;
            }
            else if (!copyable)
            {
                if (!TsViews.CanRecreate(src))
                    return Outcome.Of(TsStatus.Skipped, "not in the target, and Revit cannot copy or make again a " +
                                                        TsCore.ViewKindLabel(src).ToLowerInvariant() + " between models - left out of the set");
                // Revit will not copy a model view: it is made again in the target from the source view's settings
                var notes = new List<string>();
                View remade = TsViews.Recreate(ctx.Src, ctx.Tgt, src, ctx.MapOrCopy, notes);
                ctx.ViewMap[src.Id] = remade.Id;
                ctx.RememberView(TsCore.ViewKey(remade), remade);
                notes.Insert(0, "made again in the target from the source's settings");
                return Outcome.Of(TsStatus.Added, string.Join("; ", notes));
            }

            if (src.ViewType == ViewType.DraftingView || src.ViewType == ViewType.Legend)
            {
                // with what is drawn in it, as on the Transfer Settings tab
                var said = new List<string>();
                View drawn = TsViews.CopyWithContents(ctx.Src, ctx.Tgt, src, ctx.CopyOptions(), src.Name, said);
                ctx.ViewMap[src.Id] = drawn.Id;
                ctx.RememberView(TsCore.ViewKey(drawn), drawn);
                said.Insert(0, overwrite ? "overwritten with the source's" : "copied in");
                return Outcome.Of(overwrite ? TsStatus.Updated : TsStatus.Added, string.Join("; ", said));
            }

            ICollection<ElementId> made = ctx.Copy(new List<ElementId> { src.Id });
            View fresh = made.Select(id => ctx.Tgt.GetElement(id) as View).FirstOrDefault(v => v != null && v.GetType() == src.GetType())
                         ?? made.Select(id => ctx.Tgt.GetElement(id) as View).FirstOrDefault(v => v != null);
            if (fresh == null) return Outcome.Of(TsStatus.Failed, "Revit copied nothing");
            var srcSheet = src as ViewSheet;
            var freshSheet = fresh as ViewSheet;
            try
            {
                if (srcSheet != null && freshSheet != null && freshSheet.SheetNumber != srcSheet.SheetNumber) freshSheet.SheetNumber = srcSheet.SheetNumber;
                if (fresh.Name != src.Name) fresh.Name = src.Name;
            }
            catch (Exception)
            {
            }
            ctx.ViewMap[src.Id] = fresh.Id;
            ctx.RememberView(TsCore.ViewKey(fresh), fresh);
            return Outcome.Of(overwrite ? TsStatus.Updated : TsStatus.Added, overwrite ? "overwritten with the source's" : "copied in");
        }

        /// <summary>
        /// A view under Views or Legends on the Transfer Settings tab. Drafting views and legends are copied with what is
        /// drawn in them; model views (3D, plans, sections) are made again from the source's settings; elevations and
        /// callouts cannot be. A name the target already has for that view type: the source's comes in beside it as
        /// "Name (1)". With Replace a model view the target has takes the source's settings instead (template,
        /// visibility, filters, crop...), the view itself staying so its place on sheets is kept.
        /// </summary>
        private static Outcome ApplyView(Ctx ctx, TsItem item)
        {
            var src = ctx.Src.GetElement(item.SourceId) as View;
            if (src == null) return Outcome.Of(TsStatus.Failed, "no longer in the source model");
            View twin = ctx.FindView(item.Key);
            var notes = new List<string>();
            bool copyable = TsCore.CopyableView(src);
            if (twin != null && ctx.Opt.Replace && !copyable)
            {
                TsViews.CopySettings(ctx.Src, ctx.Tgt, src, twin, ctx.MapOrCopy, notes, false);
                notes.Insert(0, "settings taken from the source");
                return Outcome.Of(TsStatus.Updated, string.Join("; ", notes));
            }
            if (!copyable && !TsViews.CanRecreate(src))
                return Outcome.Of(TsStatus.Skipped, (twin != null ? "already in the target" : "not in the target") + ", and Revit cannot copy or make again a " +
                                                    TsCore.ViewKindLabel(src).ToLowerInvariant() + " between models (it hangs off a marker or a parent view)");

            string name = twin == null ? src.Name : ctx.FreeViewName(src.ViewType, src.Name);
            View made;
            if (copyable)
            {
                made = TsViews.CopyWithContents(ctx.Src, ctx.Tgt, src, ctx.CopyOptions(), name, notes);
            }
            else
            {
                made = TsViews.Recreate(ctx.Src, ctx.Tgt, src, ctx.MapOrCopy, notes, name);
                notes.Insert(0, "made again from the source's settings");
            }
            ctx.RememberView(TsCore.ViewKey(made), made);
            if (twin != null && !notes.Any(n => n.StartsWith("named '", StringComparison.Ordinal)))
                notes.Insert(0, "added as '" + made.Name + "' (the name was taken)");
            TsLog.Write("view: '" + src.Name + "' (" + src.ViewType + ") -> '" + made.Name + "', twin " + (twin != null) + ", " + (copyable ? "copied" : "made again"));
            return Outcome.Of(TsStatus.Added, string.Join("; ", notes));
        }

        /// <summary>
        /// A view/sheet set made in the target from the views ticked in it (ctx.ViewMap holds what each became). Its name
        /// follows the user's answer when the target already has one: overwrite that set, or add "Name (1)".
        /// </summary>
        private static Outcome ApplySheetSet(Ctx ctx, TsItem item)
        {
            Element found = ctx.Find(TsKind.ViewSheetSet, item.Key);
            string name = item.Key;
            Outcome stop = NameClash(ctx, TsKind.ViewSheetSet, item.Key, ref found, ref name);
            if (stop != null) return stop;
            var existing = found as ViewSheetSet;

            var set = new ViewSet();
            int wanted = 0, missing = 0;
            foreach (ElementId id in item.Members ?? new List<ElementId>())
            {
                wanted++;
                ElementId tid;
                View v = ctx.ViewMap.TryGetValue(id, out tid) ? ctx.Tgt.GetElement(tid) as View : null;
                if (v != null && v.IsValidObject) set.Insert(v);
                else missing++;
            }
            if (set.Size == 0) return Outcome.Of(TsStatus.Failed, "none of its " + wanted + " ticked views or sheets could be had in the target");

            PrintManager pm = ctx.Tgt.PrintManager;
            pm.PrintRange = PrintRange.Select;
            ViewSheetSetting vss = pm.ViewSheetSetting;
            if (existing != null) vss.CurrentViewSheetSet = existing;
            else vss.CurrentViewSheetSet = vss.InSession;
            vss.CurrentViewSheetSet.Views = set;
            if (existing != null) vss.Save();
            else vss.SaveAs(name);
            ctx.Forget(TsKind.ViewSheetSet);
            // the set chosen as default (the only one, or the one picked before the run) becomes the target's current set
            bool current = false;
            bool isDefault = string.IsNullOrEmpty(ctx.Opt.DefaultSet) || string.Equals(ctx.Opt.DefaultSet, item.Key, StringComparison.OrdinalIgnoreCase);
            if (isDefault)
            {
                try
                {
                    var saved = ctx.Find(TsKind.ViewSheetSet, name) as ViewSheetSet;
                    if (saved != null)
                    {
                        pm.PrintRange = PrintRange.Select;
                        pm.ViewSheetSetting.CurrentViewSheetSet = saved;
                        ctx.MadeCurrent = name;
                        current = true;
                    }
                }
                catch (Exception err)
                {
                    TsLog.Write("run: could not make set '" + name + "' current: " + err.Message);
                }
            }
            string note = set.Size + " of " + wanted + " views/sheets" + (missing > 0 ? " (" + missing + " left out)" : "") +
                          (existing != null ? ", overwritten" : name != item.Key ? ", added as '" + name + "'" : "") +
                          (current ? ", now the default set" : "");
            return Outcome.Of(existing != null ? TsStatus.Updated : TsStatus.Added, note);
        }

        /// <summary>
        /// What the Publish tab's ticks become in a run: each ticked view or sheet once (it may be in several sets), then
        /// one item per set holding the views ticked in it, then the ticked export setups and print settings.
        /// </summary>
        public static List<TsItem> PublishItems(List<TsItem> ticked)
        {
            var list = new List<TsItem>();
            var seen = new HashSet<ElementId>();
            foreach (TsItem i in ticked)
                if (i.Kind == TsKind.PublishView && seen.Add(i.SourceId)) list.Add(i);
            foreach (IGrouping<TsGroup, TsItem> g in ticked.Where(i => i.Kind == TsKind.PublishView && i.Group != null).GroupBy(i => i.Group))
            {
                list.Add(new TsItem
                {
                    Name = "View/Sheet Set: " + g.Key.Name,
                    Kind = TsKind.ViewSheetSet,
                    SourceId = g.Key.SetId,
                    Key = g.Key.Name,
                    Group = g.Key,
                    Members = g.Select(i => i.SourceId).ToList(),
                    Extra = g.Count() + " of " + g.Key.Items.Count,
                });
            }
            list.AddRange(ticked.Where(i => i.Kind == TsKind.DwgSetup || i.Kind == TsKind.PrintSetting));
            return list;
        }

        /// <summary>
        /// Before a run with publish settings: per target, which ticked set / setup / print setting names it already has,
        /// and which ticked views and sheets it already has that could be overwritten. API context.
        /// </summary>
        public static TsPublishScan ScanPublish(TsBatch batch, List<Document> targets)
        {
            var scan = new TsPublishScan();
            int remade = 0;
            foreach (Document tgt in targets)
            {
                if (tgt.Equals(batch.Source)) continue;
                var names = new Dictionary<TsKind, List<string>>();
                foreach (TsItem i in batch.Items)
                {
                    if (i.Kind != TsKind.ViewSheetSet && i.Kind != TsKind.DwgSetup && i.Kind != TsKind.PrintSetting) continue;
                    List<string> taken;
                    if (!names.TryGetValue(i.Kind, out taken))
                    {
                        taken = TsCore.NamesOf(tgt, i.Kind);
                        names[i.Kind] = taken;
                    }
                    if (taken.Contains(i.Key, StringComparer.OrdinalIgnoreCase))
                        scan.Names.Add(new TsNameClash { Target = tgt.Title, Kind = i.Kind, Name = i.Key, Suggested = TsCore.FreeName(i.Key, taken) });
                }
                Dictionary<string, View> views = null;
                foreach (TsItem i in batch.Items)
                {
                    if (i.Kind != TsKind.PublishView) continue;
                    if (views == null) views = TsCore.ViewIndex(tgt);
                    var src = batch.Source.GetElement(i.SourceId) as View;
                    bool has = views.ContainsKey(i.Key);
                    if (has && TsCore.CopyableView(src))
                        scan.Views.Add(new TsViewClash { Target = tgt.Title, Key = i.Key, Label = i.Extra + ": " + i.Name, Set = i.Group == null ? "" : i.Group.Name });
                    else if (!has && !TsCore.CopyableView(src))
                    {
                        if (TsViews.CanRecreate(src)) remade++;
                        else scan.Missing.Add(tgt.Title + ": " + i.Extra + " '" + i.Name + "'");
                    }
                }
            }
            TsLog.Write("scan: " + scan.Names.Count + " name clashes, " + scan.Views.Count + " views already in a target, " + remade +
                        " model views to make again, " + scan.Missing.Count + " that cannot be");
            return scan;
        }

        private static void Try(Action a)
        {
            try
            {
                a();
            }
            catch (Exception)
            {
            }
        }
    }
}
