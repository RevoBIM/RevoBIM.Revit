using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.ParaManager
{
    /// <summary>What the window works on: the project's parameters and the lists its dropdowns offer.</summary>
    public sealed class PmProjectData
    {
        public readonly List<Rec> Recs = new List<Rec>();
        /// <summary>{label: Category} for everything that can carry a project parameter ("Parent | Sub" for a subcategory).</summary>
        public Dictionary<string, Category> Cats = new Dictionary<string, Category>();
        /// <summary>{label: group id} for Group Under.</summary>
        public Dictionary<string, ForgeTypeId> Groups = new Dictionary<string, ForgeTypeId>();
        /// <summary>{discipline: {label: spec}} for typing a new parameter in.</summary>
        public Dictionary<string, Dictionary<string, ForgeTypeId>> Specs = new Dictionary<string, Dictionary<string, ForgeTypeId>>();
    }

    public sealed class PmApplyResult
    {
        public int Landed;
        public readonly List<KeyValuePair<string, string>> Failed = new List<KeyValuePair<string, string>>();

        public void Fail(string name, string reason)
        {
            Failed.Add(new KeyValuePair<string, string>(name, reason));
        }

        public override string ToString()
        {
            return "landed " + Landed + ", failed " + Failed.Count +
                   (Failed.Count > 0 ? ": " + string.Join(" | ", Failed.Take(20).Select(f => f.Key + ": " + f.Value)) : "");
        }
    }

    /// <summary>Everything that touches the Revit API (port of pm_revit.py).</summary>
    public static class PmRevit
    {
        public const string OtherGroup = "Other";
        public const string TempGroup = "ParaManager";

        private static string Label(Func<string> call, string fallback = "")
        {
            try
            {
                return call() ?? fallback;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        public static string CatLabel(Category cat)
        {
            Category parent = null;
            try
            {
                parent = cat.Parent;
            }
            catch (Exception)
            {
            }
            return parent != null ? parent.Name + " | " + cat.Name : cat.Name;
        }

        public static Dictionary<string, Category> ReadCategories(Document doc)
        {
            var found = new Dictionary<string, Category>();
            foreach (Category cat in doc.Settings.Categories)
            {
                try
                {
                    if (cat.AllowsBoundParameters) found[CatLabel(cat)] = cat;
                    foreach (Category sub in cat.SubCategories)
                        if (sub.AllowsBoundParameters) found[CatLabel(sub)] = sub;
                }
                catch (Exception)
                {
                }
            }
            return found;
        }

        public static Dictionary<string, ForgeTypeId> ReadGroups()
        {
            var groups = new Dictionary<string, ForgeTypeId> { { OtherGroup, new ForgeTypeId("") } };
            foreach (ForgeTypeId gid in ParameterUtils.GetAllBuiltInGroups())
            {
                string label = Label(() => LabelUtils.GetLabelForGroup(gid));
                if (label.Length > 0) groups[label] = gid;
            }
            return groups;
        }

        public static string SpecDiscipline(ForgeTypeId spec)
        {
            try
            {
                if (UnitUtils.IsMeasurableSpec(spec))
                    return Label(() => LabelUtils.GetLabelForDiscipline(UnitUtils.GetDiscipline(spec)), "Common");
            }
            catch (Exception)
            {
            }
            return "Common";
        }

        public static string SpecLabel(ForgeTypeId spec)
        {
            try
            {
                if (Category.IsBuiltInCategory(spec))
                    return "Family Type: " + LabelUtils.GetLabelFor(Category.GetBuiltInCategory(spec));
            }
            catch (Exception)
            {
            }
            return Label(() => LabelUtils.GetLabelForSpec(spec), "Text");
        }

        public static Dictionary<string, Dictionary<string, ForgeTypeId>> ReadSpecs()
        {
            var specs = new Dictionary<string, Dictionary<string, ForgeTypeId>>();
            foreach (ForgeTypeId spec in SpecUtils.GetAllSpecs())
            {
                string label = SpecLabel(spec);
                if (label.Length == 0) continue;
                string disc = SpecDiscipline(spec);
                Dictionary<string, ForgeTypeId> list;
                if (!specs.TryGetValue(disc, out list)) specs[disc] = list = new Dictionary<string, ForgeTypeId>();
                list[label] = spec;
            }
            return specs;
        }

        public static PmProjectData ReadProject(Document doc, Action<string> log = null)
        {
            var data = new PmProjectData { Cats = ReadCategories(doc), Groups = ReadGroups(), Specs = ReadSpecs() };
            DefinitionBindingMapIterator walker = doc.ParameterBindings.ForwardIterator();
            walker.Reset();
            int rid = 0;
            while (walker.MoveNext())
            {
                rid++;
                try
                {
                    data.Recs.Add(ReadBinding(doc, data, rid, walker.Key, walker.Current as ElementBinding));
                }
                catch (Exception error)
                {
                    if (log != null) log("read: could not read a parameter:\n" + error);
                }
            }
            List<Rec> sorted = data.Recs.OrderBy(r => r.Name, PmCore.NaturalComparer.Instance).ToList();
            data.Recs.Clear();
            data.Recs.AddRange(sorted);
            return data;
        }

        private static Rec ReadBinding(Document doc, PmProjectData data, int rid, Definition defn, ElementBinding binding)
        {
            var internalDefn = defn as InternalDefinition;
            Element element = internalDefn != null ? doc.GetElement(internalDefn.Id) : null;
            var sharedElement = element as SharedParameterElement;
            ForgeTypeId spec = defn.GetDataType();
            var labels = new List<string>();
            foreach (Category cat in binding.Categories)
            {
                string label = CatLabel(cat);
                if (!data.Cats.ContainsKey(label)) data.Cats[label] = cat;
                labels.Add(label);
            }
            ForgeTypeId groupId = defn.GetGroupTypeId();
            string group = Label(() => LabelUtils.GetLabelForGroup(groupId), OtherGroup);
            if (group.Length == 0) group = OtherGroup;
            if (!data.Groups.ContainsKey(group)) data.Groups[group] = groupId;
            string disc = SpecDiscipline(spec);
            string ptype = SpecLabel(spec);
            Dictionary<string, ForgeTypeId> list;
            if (!data.Specs.TryGetValue(disc, out list)) data.Specs[disc] = list = new Dictionary<string, ForgeTypeId>();
            if (!list.ContainsKey(ptype)) list[ptype] = spec;
            return new Rec(rid, defn.Name, sharedElement != null ? PmCore.KindShared : PmCore.KindProject, disc, ptype, group,
                           binding is InstanceBinding ? PmCore.Instance : PmCore.Type, labels,
                           sharedElement != null ? sharedElement.GuidValue.ToString() : "", "", "", defn);
        }

        /// <summary>Warnings are deleted. Errors are kept, in Revit's own words, for the report.</summary>
        private sealed class Swallow : IFailuresPreprocessor
        {
            public readonly List<string> Errors = new List<string>();

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                foreach (FailureMessageAccessor message in accessor.GetFailureMessages())
                {
                    if (message.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(message);
                    else Errors.Add(message.GetDescriptionText());
                }
                return FailureProcessingResult.Continue;
            }
        }

        private static ElementBinding BindingFor(Document doc, Rec rec, Dictionary<string, Category> cats)
        {
            Autodesk.Revit.ApplicationServices.Application app = doc.Application;
            CategorySet set = app.Create.NewCategorySet();
            foreach (string label in rec.Cats.OrderBy(c => c, StringComparer.Ordinal))
            {
                Category cat;
                if (cats.TryGetValue(label, out cat)) set.Insert(cat);
            }
            if (rec.Scope == PmCore.Instance) return app.Create.NewInstanceBinding(set);
            return app.Create.NewTypeBinding(set);
        }

        /// <summary>{rid: ExternalDefinition}. The file Revit points at is always put back.</summary>
        private static Dictionary<int, ExternalDefinition> ExternalDefinitions(Autodesk.Revit.ApplicationServices.Application app, PmCore.Plan plan,
                                                                               PmProjectData data, Dictionary<int, string> errors, Action<string> log)
        {
            var found = new Dictionary<int, ExternalDefinition>();
            string original = app.SharedParametersFilename;
            string folder = Path.Combine(Path.GetTempPath(), "parama" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string temp = Path.Combine(folder, "new_parameters.txt");
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(temp, "");
                foreach (Rec rec in plan.Create)
                {
                    try
                    {
                        ExternalDefinition defn;
                        if (rec.Source == "file")
                        {
                            app.SharedParametersFilename = rec.SpPath;
                            defn = FindDefinition(app.OpenSharedParameterFile(), rec.Guid);
                        }
                        else
                        {
                            app.SharedParametersFilename = temp;
                            DefinitionFile opened = app.OpenSharedParameterFile();
                            DefinitionGroup group = opened.Groups.get_Item(TempGroup) ?? opened.Groups.Create(TempGroup);
                            var options = new ExternalDefinitionCreationOptions(rec.Name, data.Specs[rec.Disc][rec.Ptype]);
                            defn = group.Definitions.Create(options) as ExternalDefinition;
                        }
                        if (defn == null) errors[rec.Rid] = "not found in its shared parameter file";
                        else found[rec.Rid] = defn;
                        log("apply: definition for " + rec.Name + " (" + rec.Source + "): " + (defn == null ? "not found" : defn.GUID.ToString()));
                    }
                    catch (Exception error)
                    {
                        errors[rec.Rid] = error.Message;
                        log("apply: definition for " + rec.Name + " failed: " + error.Message);
                    }
                }
            }
            finally
            {
                try
                {
                    app.SharedParametersFilename = original ?? "";
                }
                catch (Exception error)
                {
                    log("apply: could not put the shared parameter file back to " + original + ": " + error.Message);
                }
                try
                {
                    File.Delete(temp);
                    Directory.Delete(folder);
                }
                catch (Exception)
                {
                }
            }
            return found;
        }

        private static ExternalDefinition FindDefinition(DefinitionFile opened, string guid)
        {
            if (opened == null) return null;
            string wanted = (guid ?? "").ToLowerInvariant();
            foreach (DefinitionGroup group in opened.Groups)
                foreach (Definition defn in group.Definitions)
                {
                    var external = defn as ExternalDefinition;
                    if (external != null && external.GUID.ToString().ToLowerInvariant() == wanted) return external;
                }
            return null;
        }

        /// <summary>Workshared: take the parameter elements first. Anything held elsewhere is refused below.</summary>
        private static void Borrow(Document doc, PmCore.Plan plan, Action<string> log)
        {
            if (!doc.IsWorkshared) return;
            var ids = new List<ElementId>();
            foreach (Rec rec in plan.Delete.Concat(plan.Modify))
            {
                var defn = rec.Handle as InternalDefinition;
                if (defn != null) ids.Add(defn.Id);
            }
            if (ids.Count == 0) return;
            try
            {
                ICollection<ElementId> taken = WorksharingUtils.CheckoutElements(doc, ids);
                log("apply: borrowed " + (taken == null ? 0 : taken.Count) + " of " + ids.Count + " parameter element(s)");
            }
            catch (Exception error)
            {
                log("apply: borrow failed: " + error.Message);
            }
        }

        private static bool One(Document doc, Func<bool> step, string name, PmApplyResult result, Action<string> log, string what)
        {
            using (var sub = new SubTransaction(doc))
            {
                sub.Start();
                try
                {
                    if (!step()) throw new InvalidOperationException("Revit refused the change");
                    sub.Commit();
                    log("apply: " + what + " " + name + ": ok");
                    return true;
                }
                catch (Exception error)
                {
                    try
                    {
                        sub.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    result.Fail(name, error.Message);
                    log("apply: " + what + " " + name + ": " + error.Message);
                    return false;
                }
            }
        }

        /// <summary>Delete, create, change, in one undo step. Counts come from reading the model back.</summary>
        public static PmApplyResult ApplyPlan(Document doc, PmCore.Plan plan, PmProjectData data, Action<int, int> progress, Action<string> log)
        {
            log = log ?? (s => { });
            Dictionary<string, Category> cats = data.Cats;
            Dictionary<string, ForgeTypeId> groups = data.Groups;
            var result = new PmApplyResult();
            var bad = new Dictionary<int, string>();
            Dictionary<int, ExternalDefinition> external = ExternalDefinitions(doc.Application, plan, data, bad, log);
            foreach (Rec rec in plan.Create)
                if (bad.ContainsKey(rec.Rid)) result.Fail(rec.Name, bad[rec.Rid]);
            Borrow(doc, plan, log);
            int total = Math.Max(1, plan.Total);
            int done = 0;
            Action tick = () =>
            {
                done++;
                if (progress != null) progress(done, total);
            };

            var swallow = new Swallow();
            using (var tx = new Transaction(doc, "ParaManager"))
            {
                FailureHandlingOptions options = tx.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(swallow);
                options.SetClearAfterRollback(true);
                tx.SetFailureHandlingOptions(options);
                tx.Start();
                try
                {
                    BindingMap bindings = doc.ParameterBindings;
                    foreach (Rec rec in plan.Delete)
                    {
                        Rec r = rec;
                        One(doc, () => doc.Delete(((InternalDefinition)r.Handle).Id) != null, r.Name, result, log, "delete");
                        tick();
                    }
                    foreach (Rec rec in plan.Create)
                    {
                        Rec r = rec;
                        ExternalDefinition defn;
                        if (external.TryGetValue(r.Rid, out defn))
                            One(doc, () => bindings.Insert(defn, BindingFor(doc, r, cats), groups[r.Group]), r.Name, result, log, "create");
                        tick();
                    }
                    foreach (Rec rec in plan.Modify)
                    {
                        Rec r = rec;
                        var defn = (InternalDefinition)r.Handle;
                        if (r.NeedsRebind())
                            One(doc, () => bindings.ReInsert(defn, BindingFor(doc, r, cats), groups[r.Group]), r.Name, result, log, "rebind");
                        else
                            One(doc, () =>
                            {
                                defn.SetGroupTypeId(groups[r.Group]);
                                return true;
                            }, r.Name, result, log, "regroup");
                        tick();
                    }
                    TransactionStatus status = tx.Commit();
                    log("apply: transaction " + status);
                    if (status != TransactionStatus.Committed) result.Fail("Revit", "the transaction did not commit: " + status);
                }
                catch (Exception)
                {
                    if (tx.HasStarted() && !tx.HasEnded()) tx.RollBack();
                    throw;
                }
            }
            foreach (string text in swallow.Errors) result.Fail("Revit", text);
            return Verify(doc, plan, result, log);
        }

        /// <summary>A void API call is not evidence: compare the model against the plan after commit.</summary>
        public static PmApplyResult Verify(Document doc, PmCore.Plan plan, PmApplyResult result, Action<string> log)
        {
            PmProjectData fresh = ReadProject(doc, log);
            var current = new Dictionary<string, Rec>();
            foreach (Rec r in fresh.Recs) current[r.Name] = r;
            var refused = new HashSet<string>(result.Failed.Select(f => f.Key));
            foreach (Rec rec in plan.Delete)
            {
                if (!current.ContainsKey(rec.Name)) result.Landed++;
                else if (!refused.Contains(rec.Name)) result.Fail(rec.Name, "still in the project after the delete");
            }
            foreach (Rec rec in plan.Create.Concat(plan.Modify))
            {
                Rec found;
                if (!current.TryGetValue(rec.Name, out found))
                {
                    if (!refused.Contains(rec.Name)) result.Fail(rec.Name, "not found after the change");
                }
                else if (found.Group == rec.Group && found.Scope == rec.Scope && found.Cats.SetEquals(rec.Cats))
                {
                    result.Landed++;
                }
                else if (!refused.Contains(rec.Name))
                {
                    result.Fail(rec.Name, "reads back differently: " + found.Group + ", " + found.Scope);
                }
            }
            log("apply: read back " + result);
            return result;
        }
    }

    /// <summary>All writes go through here. Pending keeps the job, only a refusal drops it (port of pm_revit.Runner).</summary>
    public sealed class PmRunner : IExternalEventHandler
    {
        private sealed class Job
        {
            public Func<UIApplication, PmApplyResult> Work;
            public Action<PmApplyResult> Done;
        }

        private readonly List<Job> queue = new List<Job>();
        private readonly Dispatcher dispatcher;
        private readonly Action onStuck;
        private readonly DispatcherTimer dog;
        public ExternalEvent Event;

        public PmRunner(Dispatcher dispatcher, Action onStuck)
        {
            this.dispatcher = dispatcher;
            this.onStuck = onStuck;
            dog = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromSeconds(20) };
            dog.Tick += (s, a) =>
            {
                dog.Stop();
                onStuck();
            };
        }

        public string GetName()
        {
            return "ParaManager";
        }

        public bool Submit(Func<UIApplication, PmApplyResult> work, Action<PmApplyResult> done)
        {
            var job = new Job { Work = work, Done = done };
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
            if (status == ExternalEventRequest.Accepted || status == ExternalEventRequest.Pending)
            {
                dog.Start();
                return true;
            }
            queue.Remove(job);
            return false;
        }

        public void Execute(UIApplication uiapp)
        {
            dog.Stop();
            while (queue.Count > 0)
            {
                Job job = queue[0];
                queue.RemoveAt(0);
                PmApplyResult result;
                try
                {
                    result = job.Work(uiapp);
                }
                catch (Exception error)
                {
                    result = new PmApplyResult();
                    result.Fail("ParaManager", error.ToString());
                }
                Action<PmApplyResult> done = job.Done;
                dispatcher.BeginInvoke(new Action(() => done(result)));
            }
        }
    }
}
