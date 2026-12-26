using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;
using RevoBIM.Tools.ModelCleanup;

namespace RevoBIM.Tools.TemplateBuilder
{
    /// <summary>
    /// The removal, on the copy only. A deletion that would take something marked to stay is undone and tried again one element at a
    /// time (Model Cleanup's cascade guard, McuOps.DeleteIds), and what could not go is reported with the reason.
    /// </summary>
    public sealed class TbStrip
    {
        private readonly Document doc;
        private readonly TbJob job;
        private readonly Action<string, double> say;
        private readonly Action<string> log;

        /// <summary>What was meant to go and is still there, with why.</summary>
        public readonly List<string> Held = new List<string>();
        /// <summary>Uids removed, those found by the later unused passes included.</summary>
        public readonly HashSet<string> Removed = new HashSet<string>();
        public int LaterFound;

        /// <summary>Refuses any document that is not a file inside the staging folder. There is no way round this.</summary>
        public TbStrip(Document doc, TbJob job, Action<string, double> say, Action<string> log)
        {
            RequireStaging(doc.PathName, job.Staging);
            if (doc.IsWorkshared) throw new InvalidOperationException("The copy still has worksets, so it is not stripped");
            this.doc = doc;
            this.job = job;
            this.say = say;
            this.log = log;
        }

        public static void RequireStaging(string path, string staging)
        {
            if (!TbPublish.IsInside(staging, TbRun.StagingRoot) || !TbPublish.IsInside(path, staging))
                throw new InvalidOperationException("Only the staging copy is ever stripped, and this is not it: " + (string.IsNullOrEmpty(path) ? "(no path)" : path));
        }

        public void Run(TbProject project)
        {
            TbPlan.Apply(project, job.Settings);
            var agreed = new HashSet<string>(job.Remove);
            // Only what was shown before the run started goes; the two are worked out from the same file, so they should agree.
            foreach (TbItem item in project.Items.Where(i => i.Remove && !agreed.Contains(i.Uid)))
            {
                item.Remove = false;
                Held.Add(item.Name + " - left alone, it was not in the preview");
            }
            foreach (TbItem item in project.Items.Where(i => !i.Remove && agreed.Contains(i.Uid))) log("in the preview, but kept: " + item.Name + " " + item.Why);
            Take(project, 0.0, 0.75);

            int passes = job.Settings.Passes;
            double each = 0.25 / Math.Max(1, passes - 1);
            for (int pass = 2; pass <= passes && project.Categories.Any(c => c.Mode == TbMode.RemoveUnused); pass++)
            {
                say("Looking for what is unused now, pass " + pass + " of " + passes, 0.75 + each * (pass - 2));
                TbProject again = TbScan.Read(doc, log);
                TbPlan.Apply(again, job.Settings);
                foreach (TbCategory category in again.Categories)
                    foreach (TbItem item in category.Items) item.Remove = item.Remove && category.Mode == TbMode.RemoveUnused && !Removed.Contains(item.Uid) && !tried.Contains(item.Uid);
                int found = again.Items.Count(i => i.Remove);
                log("unused pass " + pass + ": " + found);
                if (found == 0) break;
                int before = Removed.Count;
                Take(again, 0.75 + each * (pass - 2), each);
                LaterFound += Removed.Count - before;
            }
        }

        private readonly HashSet<string> tried = new HashSet<string>();

        private void Take(TbProject project, double from, double share)
        {
            HashSet<long> guard = Guard(project);
            List<TbCategory> going = project.Categories.Where(c => c.Going > 0).OrderBy(c => c.Stage).ToList();
            double total = Math.Max(1, going.Sum(c => c.Going)), done = 0;
            foreach (TbCategory category in going)
            {
                List<TbItem> items = category.Items.Where(i => i.Remove).ToList();
                double at = from + share * done / total, part = share * items.Count / total;
                say("Removing " + category.Name.ToLowerInvariant() + " (" + items.Count.ToString("N0") + ")", at);
                var result = McuOps.DeleteIds(doc, items.SelectMany(i => i.Ids).Distinct().ToList(), category.Name, p => say("Removing " + category.Name.ToLowerInvariant() + " (" + items.Count.ToString("N0") + ")", at + part * p), guard);
                foreach (TbItem item in items)
                {
                    tried.Add(item.Uid);
                    if (item.Ids.All(id => doc.GetElement(McuModel.ToElementId(id)) == null)) { Removed.Add(item.Uid); continue; }
                    string why = item.Ids.Where(result.Failures.ContainsKey).Select(id => result.Failures[id]).FirstOrDefault() ?? "Revit kept it";
                    Held.Add(category.Name + ": " + item.Name + " - " + why);
                }
                log(category.Name + ": " + items.Count + " asked, " + result.Failures.Count + " element(s) refused");
                done += items.Count;
            }
        }

        /// <summary>
        /// Everything that stays. Not what is drawn in one view, which goes when its view does; but a kept legend's components, and
        /// the types of kept families, which are not items themselves.
        /// </summary>
        private HashSet<long> Guard(TbProject project)
        {
            var guard = new HashSet<long>();
            foreach (TbItem item in project.Items.Where(i => !i.Remove))
                foreach (long id in item.Ids)
                {
                    Element element = doc.GetElement(McuModel.ToElementId(id));
                    if (element == null || element.ViewSpecific) continue;
                    guard.Add(id);
                    if (element is Family family) foreach (ElementId symbol in family.GetFamilySymbolIds()) guard.Add(McuModel.Eid(symbol));
                }
            foreach (Element component in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_LegendComponents).WhereElementIsNotElementType())
                if (guard.Contains(McuModel.Eid(component.OwnerViewId))) guard.Add(McuModel.Eid(component.Id));
            return guard;
        }

        /// <summary>The Project Information fields, the new version, and the tool's own settings taken out.</summary>
        public void Finish()
        {
            RevoTransaction.Run(doc, "Template version", () =>
            {
                foreach (TbField field in job.Settings.Fields.Where(f => f.Action != TbField.Keep && f.Name != job.Settings.VersionParameter))
                {
                    try { TbStore.SetInfo(doc, field.Name, field.Action == TbField.Set ? field.Value : ""); }
                    catch (Exception error) { Held.Add("Project Information: " + error.Message); }
                }
                TbStore.WriteVersion(doc, job.Settings, job.NewVersion, job.User);
                TbStore.Remove(doc);
            });
            string now = TbScan.InfoValue(doc, job.Settings.VersionParameter);
            if (now != job.NewVersion) throw new InvalidOperationException("The version could not be written into the copy: it is \"" + now + "\"");
            if (TbStore.ReadText(doc).Length > 0) throw new InvalidOperationException("The tool's settings could not be taken out of the copy");
        }
    }
}
