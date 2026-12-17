using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.FamilyViewer
{
    /// <summary>One staged edit: the element (a type, or an instance), the column it is in and the new text.</summary>
    public sealed class FvEdit
    {
        public long Id;
        public string Kind = "type";
        public string Key;
        public string Value;
        public string Label = "";
    }

    /// <summary>A job for Revit's thread (Job in fv_ops): the kind, what it needs, and where the answer goes.</summary>
    public sealed class FvJob
    {
        public string Kind;
        public string Scope = FvModel.ScopeProject;
        public List<long> Categories;
        public List<string> Columns;
        public bool IncludeSystem, IncludeAnnotation, IgnoreNested = true, Zoom;
        public long PhaseId;
        public string PhaseMode = "existing";
        public Action<double, string> ReadProgress;
        public Action<int, string> ApplyProgress;
        public List<long> Ids = new List<long>();
        public List<long> TypeIds = new List<long>();
        public List<long> ElementIds = new List<long>();
        public int Size = 48;
        public int Cap = 20000;
        public long TypeId;
        public List<FvEdit> Edits = new List<FvEdit>();
        public Action<object> Done;
        public Action<string> Failed;
        /// <summary>Preview jobs: the last ask for these types, so a sibling type's picture is accepted.</summary>
        public bool LastTry;
    }

    public sealed class FvApplyResult
    {
        public int Written;
        public List<KeyValuePair<string, string>> Problems = new List<KeyValuePair<string, string>>();
        public List<long> Locked = new List<long>();
    }

    /// <summary>
    /// Everything that has to happen on Revit's own thread (FamilyViewerHandler in fv_ops). The window is modeless: every read,
    /// preview and write goes out through one IExternalEventHandler and its queue.
    /// </summary>
    public sealed class FvHandler : IExternalEventHandler
    {
        public const int PreviewBatch = 10;
        private readonly List<FvJob> queue = new List<FvJob>();
        public ExternalEvent Event;
        private FvModel.InstanceIndex index;
        private Dictionary<string, int> worksets;
        private Document readDoc;   // the model the rows on show came from

        public string GetName()
        {
            return "RevoBIM Family Viewer";
        }

        /// <summary>Queue a job and raise the event. False where Revit refused the request outright.</summary>
        public bool Submit(FvJob job)
        {
            queue.Add(job);
            ExternalEventRequest status;
            try
            {
                status = Event.Raise();
            }
            catch (Exception)
            {
                status = ExternalEventRequest.Denied;
            }
            if (status == ExternalEventRequest.Accepted || status == ExternalEventRequest.Pending) return true;
            queue.Remove(job);
            FvCore.Log("job \"" + job.Kind + "\": Raise() refused (" + status + ")");
            return false;
        }

        public void Execute(UIApplication uiapp)
        {
            while (queue.Count > 0)
            {
                FvJob job = queue[0];
                queue.RemoveAt(0);
                object result;
                try
                {
                    result = Run(uiapp, job);
                }
                catch (Exception error)
                {
                    FvCore.Log("job \"" + job.Kind + "\" failed:\n" + error);
                    if (job.Failed != null)
                    {
                        try
                        {
                            job.Failed(error.ToString());
                        }
                        catch (Exception)
                        {
                        }
                    }
                    continue;
                }
                if (job.Done == null) continue;
                try
                {
                    job.Done(result);
                }
                catch (Exception error)
                {
                    FvCore.Log("callback for \"" + job.Kind + "\" failed:\n" + error);
                }
            }
        }

        private object Run(UIApplication uiapp, FvJob job)
        {
            switch (job.Kind)
            {
                case "read": return Read(uiapp, job);
                case "preview": return Preview(uiapp, job);
                case "select": return Select(uiapp, job);
                case "lists": return Lists(uiapp, job);
                case "apply": return Apply(uiapp, job);
                case "place": return Place(uiapp, job);
                case "view_categories": return ViewCategories(uiapp);
                case "debug": return DebugInfo(uiapp);
                case "instances": return Instances(uiapp, job);
                case "isolate": return Isolate(uiapp, job);
                case "restore_view": return RestoreView(uiapp);
                case "type_params": return TypeParams(uiapp, job);
            }
            throw new ArgumentException("unknown job: " + job.Kind);
        }

        private static UIDocument Doc(UIApplication uiapp, out Document doc)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null) throw new InvalidOperationException("There is no open document.");
            doc = uidoc.Document;
            return uidoc;
        }

        private static View ActiveView(UIDocument uidoc)
        {
            try
            {
                return uidoc.ActiveView;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private Dictionary<string, object> DebugInfo(UIApplication uiapp)
        {
            Document doc;
            UIDocument uidoc = Doc(uiapp, out doc);
            var found = new Dictionary<string, object>();
            try
            {
                found["revit"] = uiapp.Application.VersionName + " (" + uiapp.Application.VersionNumber + ", build " + uiapp.Application.VersionBuild + ")";
            }
            catch (Exception)
            {
                found["revit"] = "(could not be read)";
            }
            var calls = new List<KeyValuePair<string, Func<string>>>
            {
                new KeyValuePair<string, Func<string>>("document", () => doc.Title), new KeyValuePair<string, Func<string>>("path", () => doc.PathName),
                new KeyValuePair<string, Func<string>>("workshared", () => doc.IsWorkshared.ToString()),
                new KeyValuePair<string, Func<string>>("active view", () => uidoc.ActiveView.Name),
                new KeyValuePair<string, Func<string>>("view type", () => uidoc.ActiveView.ViewType.ToString()),
            };
            foreach (var call in calls)
            {
                try
                {
                    found[call.Key] = call.Value();
                }
                catch (Exception)
                {
                    found[call.Key] = "(could not be read)";
                }
            }
            var tally = new Dictionary<string, int>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc, uidoc.ActiveView.Id).WhereElementIsNotElementType())
                {
                    Category cat = FvModel.CategoryOf(element);
                    string name = cat != null ? cat.Name : "(no category)";
                    int n;
                    tally.TryGetValue(name, out n);
                    tally[name] = n + 1;
                }
            }
            catch (Exception)
            {
            }
            found["view_categories"] = tally;
            return found;
        }

        public sealed class InstancesResult
        {
            public Dictionary<long, List<FvRow>> Rows;
            public int Seen, Cap;
        }

        private InstancesResult Instances(UIApplication uiapp, FvJob job)
        {
            Document doc;
            UIDocument uidoc = Doc(uiapp, out doc);
            View view = job.Scope == FvModel.ScopeView ? ActiveView(uidoc) : null;
            int seen;
            Dictionary<long, List<FvRow>> rows = FvModel.ReadInstances(doc, job.TypeIds, job.Columns, view, job.IgnoreNested, job.PhaseId, job.PhaseMode, job.Cap, out seen);
            return new InstancesResult { Rows = rows, Seen = seen, Cap = job.Cap };
        }

        private List<ElementId> Targets(Document doc, FvJob job, View view)
        {
            if (job.ElementIds != null && job.ElementIds.Count > 0) return job.ElementIds.Select(RevitCompat.Id).ToList();
            return FvModel.InstanceIds(doc, job.TypeIds, view, job.IgnoreNested, job.PhaseId, job.PhaseMode);
        }

        private Dictionary<string, object> Isolate(UIApplication uiapp, FvJob job)
        {
            Document doc;
            UIDocument uidoc = Doc(uiapp, out doc);
            View view = ActiveView(uidoc);
            if (view == null) throw new InvalidOperationException("There is no active view to isolate in.");
            List<ElementId> collection = Targets(doc, job, view);
            if (collection.Count == 0) return new Dictionary<string, object> { { "count", 0 }, { "view_name", view.Name } };
            try
            {
                uidoc.Selection.SetElementIds(collection);
            }
            catch (Exception)
            {
            }
            try
            {
                uidoc.ShowElements(collection);
            }
            catch (Exception)
            {
            }
            using (var t = new Transaction(doc, "RevoBIM Family Viewer - isolate"))
            {
                t.Start();
                try
                {
                    view.IsolateElementsTemporary(collection);
                    t.Commit();
                }
                catch (Exception)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    throw;
                }
            }
            return new Dictionary<string, object> { { "count", collection.Count }, { "view_name", view.Name } };
        }

        private Dictionary<string, object> RestoreView(UIApplication uiapp)
        {
            Document doc;
            UIDocument uidoc = Doc(uiapp, out doc);
            View view = ActiveView(uidoc);
            if (view == null) return new Dictionary<string, object> { { "view_name", "" } };
            using (var t = new Transaction(doc, "RevoBIM Family Viewer - restore view"))
            {
                t.Start();
                try
                {
                    view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                    t.Commit();
                }
                catch (Exception)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    throw;
                }
            }
            return new Dictionary<string, object> { { "view_name", view.Name } };
        }

        private Dictionary<string, object> ViewCategories(UIApplication uiapp)
        {
            Document doc;
            UIDocument uidoc = Doc(uiapp, out doc);
            View view = ActiveView(uidoc);
            return new Dictionary<string, object>
            {
                { "ids", FvModel.CategoriesInView(doc, view).OrderBy(i => i).ToList() }, { "view_name", view != null ? view.Name : "" },
            };
        }

        /// <summary>
        /// Write the staged edits: one transaction for the whole run (warnings deleted), elements borrowed first, every value read back.
        /// </summary>
        private FvApplyResult Apply(UIApplication uiapp, FvJob job)
        {
            Document doc;
            Doc(uiapp, out doc);
            var result = new FvApplyResult();
            List<FvEdit> edits = job.Edits;
            if (edits.Count == 0) return result;
            ModelGuard.RequireSame(readDoc, doc);
            var wantedIds = new HashSet<long>(edits.Select(e => e.Id));
            var meter = new FvProgressMeter(job.ApplyProgress, edits.Count);
            meter.Update("borrow", 0);
            HashSet<long> locked = Borrow(doc, wantedIds);
            meter.Update("index", 0);
            index = new FvModel.InstanceIndex(doc, edits.Where(e => e.Kind == "type").Select(e => e.Id));
            worksets = null;
            int written = 0;
            using (var t = new Transaction(doc, "RevoBIM Family Viewer - apply changes"))
            {
                try
                {
                    t.Start();
                    try
                    {
                        FailureHandlingOptions options = t.GetFailureHandlingOptions();
                        options.SetFailuresPreprocessor(new Swallower());
                        options.SetClearAfterRollback(true);
                        t.SetFailureHandlingOptions(options);
                    }
                    catch (Exception)
                    {
                    }
                    for (int done = 0; done < edits.Count; done++)
                    {
                        meter.Update("write", done);
                        FvEdit edit = edits[done];
                        if (locked.Contains(edit.Id)) continue;
                        Element element = null;
                        try
                        {
                            element = doc.GetElement(RevitCompat.Id(edit.Id));
                        }
                        catch (Exception)
                        {
                        }
                        if (element == null)
                        {
                            result.Problems.Add(new KeyValuePair<string, string>(edit.Label, "the element is no longer there"));
                            continue;
                        }
                        bool ok;
                        string why;
                        if (edit.Key == FvModel.KeyName) ok = FvModel.RenameElement(element, edit.Value, out why);
                        else if (edit.Key == FvModel.WorksetKey) ok = WriteWorkset(doc, element, edit, out why);
                        else ok = WriteValue(doc, element, edit, out why);
                        if (ok) written++;
                        else result.Problems.Add(new KeyValuePair<string, string>(edit.Label, why));
                    }
                    meter.Update("write", edits.Count);
                    meter.Update("commit", 0);
                    TransactionStatus status = t.Commit();
                    meter.Update("done");
                    if (status != TransactionStatus.Committed)
                        return new FvApplyResult
                        {
                            Problems = { new KeyValuePair<string, string>("the whole run", "Revit did not commit the transaction") }, Locked = locked.OrderBy(i => i).ToList(),
                        };
                }
                catch (Exception)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    throw;
                }
            }
            result.Written = written;
            result.Locked = locked.OrderBy(i => i).ToList();
            return result;
        }

        private bool WriteWorkset(Document doc, Element element, FvEdit edit, out string why)
        {
            if (worksets == null) worksets = FvModel.WorksetIds(doc);
            if (FvModel.SetWorkset(element, edit.Value, doc, worksets, out why)) return true;
            if (!why.Contains("does not sit on a workset")) return false;
            List<Element> instances = index.Of(edit.Id);
            if (instances.Count == 0)
            {
                why = "nothing is placed, so there is nothing to move";
                return false;
            }
            int done = 0;
            string last = "";
            foreach (Element instance in instances)
            {
                string said;
                if (FvModel.SetWorkset(instance, edit.Value, doc, worksets, out said)) done++;
                else last = said;
            }
            if (done > 0)
            {
                why = "";
                return true;
            }
            why = last.Length > 0 ? last : "no instance would move";
            return false;
        }

        private bool WriteValue(Document doc, Element element, FvEdit edit, out string why)
        {
            if (FvModel.SetParam(element, edit.Key, edit.Value, doc, out why)) return true;
            if (!why.Contains("does not carry")) return false;
            List<Element> instances = index.Of(edit.Id);
            if (instances.Count == 0)
            {
                why = "nothing carries that parameter";
                return false;
            }
            int done = 0;
            string last = "";
            foreach (Element instance in instances)
            {
                string said;
                if (FvModel.SetParam(instance, edit.Key, edit.Value, doc, out said)) done++;
                else last = said;
            }
            if (done > 0)
            {
                why = "";
                return true;
            }
            why = last.Length > 0 ? last : "no instance would take that value";
            return false;
        }

        /// <summary>Revit's own placement command, started on the chosen type (activated first).</summary>
        private Dictionary<string, object> Place(UIApplication uiapp, FvJob job)
        {
            Document doc;
            UIDocument uidoc = Doc(uiapp, out doc);
            if (job.TypeId == 0) throw new InvalidOperationException("No type was picked.");
            var element = doc.GetElement(RevitCompat.Id(job.TypeId)) as ElementType;
            if (element == null) throw new InvalidOperationException("That type is no longer in the project.");
            string name = FvModel.TypeNameOf(element), family = FvModel.FamilyNameOf(element);
            bool activated = false;
            var symbol = element as FamilySymbol;
            try
            {
                if (symbol != null && !symbol.IsActive)
                {
                    using (var t = new Transaction(doc, "RevoBIM Family Viewer - activate type"))
                    {
                        t.Start();
                        symbol.Activate();
                        doc.Regenerate();
                        t.Commit();
                        activated = true;
                    }
                }
            }
            catch (Exception error)
            {
                FvCore.Log("could not activate the symbol:\n" + error);
            }
            uidoc.PostRequestForElementTypePlacement(element);
            return new Dictionary<string, object> { { "name", name }, { "family", family }, { "activated", activated } };
        }

        public sealed class ListsResult
        {
            public List<FvCategory> Categories;
            public List<FvPhase> Phases;
            public List<FvModel.FvWorkset> Worksets;
            public string ViewName, DocTitle;
        }

        private ListsResult Lists(UIApplication uiapp, FvJob job)
        {
            Document doc;
            UIDocument uidoc = Doc(uiapp, out doc);
            View view = ActiveView(uidoc);
            return new ListsResult
            {
                Categories = FvModel.ListCategories(doc, job.IncludeSystem, job.IncludeAnnotation), Phases = FvModel.ListPhases(doc),
                Worksets = FvModel.ListWorksets(doc), ViewName = view != null ? view.Name : "", DocTitle = doc.Title ?? "",
            };
        }

        public sealed class ReadOutcome
        {
            public FvReadResult Result;
            public string ViewName = "";
            /// <summary>How long Revit took over the read, in milliseconds.</summary>
            public long Ms;
        }

        /// <summary>Every parameter of one type, for the details window: group, name, value. Sorted by group, then name.</summary>
        private List<string[]> TypeParams(UIApplication uiapp, FvJob job)
        {
            Document doc;
            Doc(uiapp, out doc);
            var found = new List<string[]>();
            Element element = doc.GetElement(RevitCompat.Id(job.TypeId));
            if (element == null) return found;
            foreach (Parameter parameter in element.Parameters)
            {
                try
                {
                    if (parameter == null || parameter.Definition == null) continue;
                    string name = parameter.Definition.Name ?? "";
                    if (name.Length == 0) continue;
                    string value = null;
                    if (parameter.HasValue)
                    {
                        value = parameter.StorageType == StorageType.String ? parameter.AsString() : parameter.AsValueString();
                        if (value == null && parameter.StorageType == StorageType.String) value = parameter.AsValueString();
                    }
                    string group = "";
                    try
                    {
                        group = LabelUtils.GetLabelForGroup(parameter.Definition.GetGroupTypeId()) ?? "";
                    }
                    catch (Exception)
                    {
                    }
                    found.Add(new[] { group.Length == 0 ? "Other" : group, name, value ?? "" });
                }
                catch (Exception)
                {
                }
            }
            return found.OrderBy(p => p[0], StringComparer.OrdinalIgnoreCase).ThenBy(p => p[1], StringComparer.OrdinalIgnoreCase).ToList();
        }

        private ReadOutcome Read(UIApplication uiapp, FvJob job)
        {
            Document doc;
            UIDocument uidoc = Doc(uiapp, out doc);
            View view = job.Scope == FvModel.ScopeView ? ActiveView(uidoc) : null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            FvReadResult result = FvModel.Read(doc, view, job.Scope, job.Categories, job.Columns, job.IncludeSystem, job.IncludeAnnotation, job.IgnoreNested,
                                               job.PhaseId, job.PhaseMode, job.ReadProgress);
            watch.Stop();
            readDoc = doc;
            FvCore.Trace("read took " + watch.ElapsedMilliseconds + " ms in Revit");
            return new ReadOutcome { Result = result, ViewName = view != null ? view.Name : "", Ms = watch.ElapsedMilliseconds };
        }

        /// <summary>Preview images, a handful at a time.</summary>
        private Dictionary<long, BitmapImage> Preview(UIApplication uiapp, FvJob job)
        {
            Document doc;
            Doc(uiapp, out doc);
            var made = new Dictionary<long, BitmapImage>();
            foreach (long typeId in job.Ids.Take(PreviewBatch))
            {
                ElementType element = null;
                try
                {
                    element = doc.GetElement(RevitCompat.Id(typeId)) as ElementType;
                }
                catch (Exception)
                {
                }
                BitmapImage image = element == null ? null : PreviewBitmap(element, job.Size);
                if (image == null && element != null && job.LastTry) image = SiblingPreview(doc, element, job.Size);
                made[typeId] = image;
            }
            return made;
        }

        /// <summary>Where Revit has no picture for a type, one of the family's other types stands in for it (the first few are tried).</summary>
        private static BitmapImage SiblingPreview(Document doc, ElementType element, int size)
        {
            try
            {
                var symbol = element as FamilySymbol;
                if (symbol == null || symbol.Family == null) return null;
                int tried = 0;
                foreach (ElementId id in symbol.Family.GetFamilySymbolIds())
                {
                    if (id == element.Id) continue;
                    if (++tried > 5) break;
                    var other = doc.GetElement(id) as ElementType;
                    BitmapImage image = other == null ? null : PreviewBitmap(other, size);
                    if (image != null) return image;
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        private Dictionary<string, object> Select(UIApplication uiapp, FvJob job)
        {
            Document doc;
            UIDocument uidoc = Doc(uiapp, out doc);
            View view = job.Scope == "view" ? ActiveView(uidoc) : null;
            bool picked = job.ElementIds != null && job.ElementIds.Count > 0;
            List<ElementId> collection = Targets(doc, job, view);
            uidoc.Selection.SetElementIds(collection);
            if (job.Zoom && collection.Count > 0)
            {
                try
                {
                    uidoc.ShowElements(collection);
                }
                catch (Exception)
                {
                }
            }
            return new Dictionary<string, object>
            {
                { "count", collection.Count }, { "scope", job.Scope }, { "picked", picked }, { "view_name", view != null ? view.Name : "" },
            };
        }

        // ---------------- worksharing and warnings

        /// <summary>
        /// Check the elements out before the transaction starts; anything somebody else holds, by element or by workset, is reported by
        /// id instead of being refused silently.
        /// </summary>
        private static HashSet<long> Borrow(Document doc, HashSet<long> elementIds)
        {
            var locked = new HashSet<long>();
            if (elementIds.Count == 0) return locked;
            try
            {
                if (!doc.IsWorkshared) return locked;
            }
            catch (Exception)
            {
                return locked;
            }
            try
            {
                WorksharingUtils.CheckoutElements(doc, elementIds.Select(RevitCompat.Id).ToList());
            }
            catch (Exception error)
            {
                FvCore.Log("CheckoutElements refused:\n" + error);
            }
            string me = "";
            try
            {
                me = doc.Application.Username ?? "";
            }
            catch (Exception)
            {
            }
            foreach (long value in elementIds)
            {
                ElementId id = RevitCompat.Id(value);
                try
                {
                    if (WorksharingUtils.GetCheckoutStatus(doc, id) == CheckoutStatus.OwnedByOtherUser)
                    {
                        locked.Add(value);
                        continue;
                    }
                }
                catch (Exception)
                {
                }
                try
                {
                    Element element = doc.GetElement(id);
                    Workset workset = doc.GetWorksetTable().GetWorkset(element.WorksetId);
                    if (!string.IsNullOrEmpty(workset.Owner) && !string.Equals(workset.Owner, me, StringComparison.OrdinalIgnoreCase)) locked.Add(value);
                }
                catch (Exception)
                {
                }
            }
            return locked;
        }

        private sealed class Swallower : IFailuresPreprocessor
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

        // ---------------- preview images

        /// <summary>ElementType.GetPreviewImage as a frozen BitmapImage (saved to PNG in memory, read back OnLoad).</summary>
        public static BitmapImage PreviewBitmap(ElementType elementType, int size)
        {
            System.Drawing.Bitmap bitmap = null;
            try
            {
                bitmap = elementType.GetPreviewImage(new System.Drawing.Size(size, size));
            }
            catch (Exception)
            {
                bitmap = null;
            }
            if (bitmap == null) return null;
            try
            {
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Png);
                    stream.Position = 0;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                bitmap.Dispose();
            }
        }
    }
}
