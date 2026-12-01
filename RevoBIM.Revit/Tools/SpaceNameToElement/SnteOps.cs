using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.SpaceNameToElement
{
    /// <summary>
    /// Every write, the transactions and the ExternalEvent (port of snte_ops.py). A modeless window cannot start a
    /// transaction, so everything that touches the model goes through an ExternalEvent whose handler runs in Revit's
    /// API context.
    /// </summary>
    public sealed class SnteEventHandler : IExternalEventHandler
    {
        public Action<UIApplication> Job;
        public Action<string> OnError;
        public readonly ExternalEvent Event;

        public SnteEventHandler()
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
                SnteLog.Write("error: handler: " + err);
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
            return "RevoBIM Space Name To Element";
        }
    }

    public sealed class RunResult
    {
        public int Written, Unchanged, Cleared, NoParam, SkippedFilled, NoSpace, Locked, SpacesNoGeometry, Spaces, Elements;
        public readonly SortedDictionary<string, int> MissingByCat = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> LockedNames = new List<string>();
        public readonly List<string> BoundAdded = new List<string>();
        public readonly List<string> BoundFailed = new List<string>();
        public bool Cancelled;
        public string Error;
        public double ScanSeconds, WriteSeconds;
    }

    /// <summary>Run options read off the window.</summary>
    public sealed class RunOptions
    {
        public bool Overwrite = true;
        public bool ClearEmpty;
        public bool AutoBind = true;
        public int ChunkSize = 200;
    }

    /// <summary>Warnings deleted so a run of thousands of writes is not stopped by dialogs.</summary>
    internal sealed class WarningSwallower : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            try
            {
                foreach (FailureMessageAccessor f in accessor.GetFailureMessages())
                    if (f.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(f);
            }
            catch (Exception)
            {
            }
            return FailureProcessingResult.Continue;
        }
    }

    public static class SnteOps
    {
        /// <summary>progress(done, total, label)</summary>
        public delegate void Progress(int done, int total, string label);

        private static Transaction StartTransaction(Document doc, string name)
        {
            var t = new Transaction(doc, name);
            t.Start();
            try
            {
                FailureHandlingOptions opts = t.GetFailureHandlingOptions();
                opts.SetFailuresPreprocessor(new WarningSwallower());
                opts.SetClearAfterRollback(true);
                t.SetFailureHandlingOptions(opts);
            }
            catch (Exception)
            {
            }
            return t;
        }

        // ------------------------------------------------------------------
        //  Binding the parameter to more categories
        // ------------------------------------------------------------------

        /// <summary>Adds the ticked categories to the parameter's existing instance binding.</summary>
        public static void BindMissingCategories(Document doc, ParamOption param, List<CategoryNode> catNodes, RunResult result)
        {
            List<CategoryNode> missing = catNodes.Where(c => !param.BoundTo(c.CatIdValue)).ToList();
            if (missing.Count == 0) return;

            if (param.Builtin || param.Definition == null)
            {
                // a built-in parameter has no project binding that can be edited
                result.BoundFailed.AddRange(missing.Select(c => c.Name));
                return;
            }

            BindingMap map = doc.ParameterBindings;
            Definition definition = param.Definition;
            InstanceBinding binding = null;
            try
            {
                binding = map.get_Item(definition) as InstanceBinding;
            }
            catch (Exception)
            {
            }
            if (binding == null)
            {
                result.BoundFailed.AddRange(missing.Select(c => c.Name));
                return;
            }

            CategorySet set = doc.Application.Create.NewCategorySet();
            try
            {
                foreach (Category cat in binding.Categories) set.Insert(cat);
            }
            catch (Exception)
            {
            }

            var added = new List<string>();
            foreach (CategoryNode c in missing)
            {
                Category cat = null;
                try
                {
                    cat = Category.GetCategory(doc, c.CatId);
                }
                catch (Exception)
                {
                }
                if (cat == null || !cat.AllowsBoundParameters)
                {
                    result.BoundFailed.Add(c.Name);
                    continue;
                }
                if (set.Insert(cat)) added.Add(c.Name);
                else result.BoundFailed.Add(c.Name);
            }
            if (added.Count == 0) return;

            using (Transaction t = StartTransaction(doc, "RevoBIM - Bind parameter to categories"))
            {
                bool ok = false;
                try
                {
                    InstanceBinding fresh = doc.Application.Create.NewInstanceBinding(set);
                    try
                    {
                        ok = map.ReInsert(definition, fresh, definition.GetGroupTypeId());
                    }
                    catch (Exception)
                    {
                        try
                        {
                            ok = map.ReInsert(definition, fresh);
                        }
                        catch (Exception)
                        {
                            ok = false;
                        }
                    }
                    if (ok && t.Commit() == TransactionStatus.Committed)
                    {
                        doc.Regenerate();
                        result.BoundAdded.AddRange(added);
                        foreach (CategoryNode c in catNodes) param.CatIds.Add(c.CatIdValue);
                    }
                    else
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                        result.BoundFailed.AddRange(added);
                    }
                }
                catch (Exception err)
                {
                    SnteLog.Write("bind: failed: " + err.Message);
                    try
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    result.BoundFailed.AddRange(added);
                }
            }
            SnteLog.Write("bind: '" + param.Name + "' added to [" + string.Join(", ", result.BoundAdded) + "], failed [" + string.Join(", ", result.BoundFailed) + "]");
        }

        // ------------------------------------------------------------------
        //  Phase 1: which spaces each element is in
        // ------------------------------------------------------------------

        public static Dictionary<long, List<string>> BuildSpaceMap(Document doc, List<SpatialElement> spaces, List<ElementId> elementIds,
                                                                    RunResult result, Action<int, int> progress, Func<bool> cancelled)
        {
            var mapping = new Dictionary<long, List<string>>();
            if (elementIds.Count == 0) return mapping;

            Options opts = SnteCore.GeometryOptions();
            int total = spaces.Count;
            for (int index = 0; index < total; index++)
            {
                if (cancelled())
                {
                    result.Cancelled = true;
                    return mapping;
                }
                progress(index + 1, total);
                SpatialElement space = spaces[index];

                string label = SnteCore.SpaceLabel(space);
                if (string.IsNullOrEmpty(label)) continue;
                BoundingBoxXYZ box = space.get_BoundingBox(null);
                if (box == null) continue;

                ICollection<ElementId> near;
                try
                {
                    var bbFilter = new BoundingBoxIntersectsFilter(new Outline(box.Min, box.Max));
                    near = new FilteredElementCollector(doc, elementIds).WherePasses(bbFilter).ToElementIds();
                }
                catch (Exception)
                {
                    continue;
                }
                if (near.Count == 0) continue;

                List<Solid> solids = SnteCore.GetSpaceSolids(space, opts);
                if (solids.Count == 0)
                {
                    result.SpacesNoGeometry++;
                    continue;
                }

                var hits = new HashSet<long>();
                foreach (Solid solid in solids)
                {
                    try
                    {
                        var filter = new ElementIntersectsSolidFilter(solid);
                        foreach (ElementId id in new FilteredElementCollector(doc, near).WherePasses(filter).ToElementIds())
                            hits.Add(SnteCore.IdValue(id));
                    }
                    catch (Exception)
                    {
                    }
                }
                foreach (long key in hits)
                {
                    List<string> labels;
                    if (!mapping.TryGetValue(key, out labels)) mapping[key] = new List<string> { label };
                    else if (!labels.Contains(label)) labels.Add(label);
                }
            }
            return mapping;
        }

        // ------------------------------------------------------------------
        //  Phase 2: write the values
        // ------------------------------------------------------------------

        /// <summary>
        /// Borrow the elements up front: a write to an element that has not been borrowed writes nothing and says
        /// nothing, because Revit asks in a dialog and a run suppressing dialogs answers it.
        /// </summary>
        private static void Checkout(Document doc, List<ElementId> ids)
        {
            try
            {
                if (!doc.IsWorkshared) return;
                ICollection<ElementId> got = WorksharingUtils.CheckoutElements(doc, ids);
                SnteLog.Write("checkout: asked " + ids.Count + ", borrowed or owned " + (got == null ? 0 : got.Count));
            }
            catch (Exception err)
            {
                SnteLog.Write("checkout: failed: " + err.Message);
            }
        }

        private static string LockedBy(Document doc, Element element)
        {
            try
            {
                if (!doc.IsWorkshared) return null;
                CheckoutStatus status = WorksharingUtils.GetCheckoutStatus(doc, element.Id);
                if (status == CheckoutStatus.OwnedByOtherUser)
                {
                    try
                    {
                        string owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, element.Id).Owner;
                        return string.IsNullOrEmpty(owner) ? "another user" : owner;
                    }
                    catch (Exception)
                    {
                        return "another user";
                    }
                }
                // nobody has borrowed it, but its workset may still be owned
                Workset ws = doc.GetWorksetTable().GetWorkset(element.WorksetId);
                string wsOwner = ws == null ? null : ws.Owner;
                if (!string.IsNullOrWhiteSpace(wsOwner) &&
                    !string.Equals(wsOwner.Trim(), (doc.Application.Username ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                    return wsOwner;
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static void NoteMissing(Element element, RunResult result)
        {
            string name;
            try
            {
                name = element.Category.Name;
            }
            catch (Exception)
            {
                name = "<unknown>";
            }
            int n;
            result.MissingByCat.TryGetValue(name, out n);
            result.MissingByCat[name] = n + 1;
        }

        public static void WriteValues(Document doc, List<ElementId> elementIds, Dictionary<long, List<string>> mapping, string paramName,
                                       RunOptions options, RunResult result, Action<int, int> progress, Func<bool> cancelled)
        {
            int total = elementIds.Count;
            if (total == 0) return;
            int chunkSize = Math.Max(1, options.ChunkSize);

            Checkout(doc, elementIds);

            using (var group = new TransactionGroup(doc, "RevoBIM - Space Name To Element"))
            {
                group.Start();
                try
                {
                    int done = 0;
                    for (int index = 0; index < total; index += chunkSize)
                    {
                        if (cancelled())
                        {
                            result.Cancelled = true;
                            break;
                        }
                        List<ElementId> chunk = elementIds.GetRange(index, Math.Min(chunkSize, total - index));

                        // no pumping between Start and Commit: letting Revit's message loop run inside an open
                        // transaction can leave the write with nothing committed
                        using (Transaction t = StartTransaction(doc, "Space name to element"))
                        {
                            try
                            {
                                foreach (ElementId id in chunk) WriteOne(doc, id, mapping, paramName, options, result);
                                if (t.Commit() != TransactionStatus.Committed)
                                {
                                    result.Error = "A chunk of " + chunk.Count + " elements did not commit.";
                                    SnteLog.Write("write: chunk at " + index + " did not commit");
                                }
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
                        }
                        done += chunk.Count;
                        progress(Math.Min(done, total), total); // between transactions only
                    }
                    group.Assimilate();
                }
                catch (Exception)
                {
                    try
                    {
                        if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    throw;
                }
            }
        }

        private static void WriteOne(Document doc, ElementId id, Dictionary<long, List<string>> mapping, string paramName, RunOptions options, RunResult result)
        {
            Element element = doc.GetElement(id);
            if (element == null) return;

            string value;
            List<string> labels;
            if (mapping.TryGetValue(SnteCore.IdValue(id), out labels) && labels.Count > 0)
            {
                var sorted = new List<string>(labels);
                sorted.Sort(SnteCore.NaturalCompare);
                value = string.Join(SnteCore.SpaceDelim, sorted);
            }
            else
            {
                result.NoSpace++;
                if (!options.ClearEmpty) return;
                value = "";
            }

            Parameter prm = SnteCore.GetTargetParam(element, paramName);
            if (prm == null)
            {
                result.NoParam++;
                NoteMissing(element, result);
                return;
            }

            string current = prm.AsString() ?? "";
            if (current == value)
            {
                result.Unchanged++;
                return;
            }
            if (current.Length > 0 && !options.Overwrite)
            {
                result.SkippedFilled++;
                return;
            }

            string owner = LockedBy(doc, element);
            if (owner != null)
            {
                result.Locked++;
                if (!result.LockedNames.Contains(owner)) result.LockedNames.Add(owner);
                return;
            }

            try
            {
                prm.Set(value);
            }
            catch (Exception)
            {
                result.NoParam++;
                NoteMissing(element, result);
                return;
            }

            // prove the write: Revit does not reliably raise when a value does not take
            Parameter check = SnteCore.GetTargetParam(element, paramName);
            string landed = check != null ? (check.AsString() ?? "") : null;
            if (landed != value)
            {
                result.NoParam++;
                NoteMissing(element, result);
                return;
            }
            if (value.Length > 0) result.Written++;
            else result.Cleared++;
        }

        // ------------------------------------------------------------------
        //  The whole run
        // ------------------------------------------------------------------

        /// <summary>Bind, scan and write.</summary>
        public static RunResult RunTransfer(Document doc, List<CategoryNode> catNodes, ParamOption param, RunOptions options,
                                            Progress progress, Func<bool> cancelled)
        {
            var result = new RunResult();
            SnteLog.Write("run: param '" + param.Name + "' (" + param.Kind + "), categories [" + string.Join(", ", catNodes.Select(c => c.Name)) +
                          "], overwrite " + options.Overwrite + ", clear " + options.ClearEmpty + ", bind " + options.AutoBind + ", chunk " + options.ChunkSize);

            if (options.AutoBind)
            {
                progress(0, 1, "Checking parameter bindings");
                BindMissingCategories(doc, param, catNodes, result);
            }

            List<SpatialElement> spaces = SnteCore.GetPlacedSpaces(doc);
            List<ElementId> ids = SnteCore.SelectedElementIds(catNodes);
            result.Spaces = spaces.Count;
            result.Elements = ids.Count;

            var clock = Stopwatch.StartNew();
            Dictionary<long, List<string>> mapping = BuildSpaceMap(doc, spaces, ids, result, (d, t) => progress(d, t, "Scanning spaces"), cancelled);
            result.ScanSeconds = clock.Elapsed.TotalSeconds;
            SnteLog.Write("scan: " + spaces.Count + " spaces, " + ids.Count + " elements, " + mapping.Count + " elements in a space, " +
                          result.SpacesNoGeometry + " spaces with no geometry, " + result.ScanSeconds.ToString("0.0") + " s" + (result.Cancelled ? ", cancelled" : ""));
            if (result.Cancelled) return result;

            clock.Restart();
            WriteValues(doc, ids, mapping, param.Name, options, result, (d, t) => progress(d, t, "Writing values"), cancelled);
            result.WriteSeconds = clock.Elapsed.TotalSeconds;
            SnteLog.Write("result: written " + result.Written + ", cleared " + result.Cleared + ", unchanged " + result.Unchanged +
                          ", kept " + result.SkippedFilled + ", no space " + result.NoSpace + ", no param " + result.NoParam +
                          ", locked " + result.Locked + ", " + result.WriteSeconds.ToString("0.0") + " s" + (result.Cancelled ? ", cancelled" : "") +
                          (result.Error != null ? ", error: " + result.Error : ""));
            foreach (var kv in result.MissingByCat) SnteLog.Write("result: no '" + param.Name + "' on " + kv.Key + ": " + kv.Value);
            return result;
        }
    }
}
