using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.ShowHideClouds
{
    /// <summary>
    /// Revit side of Show/Hide Clouds (port of the pyRevit shc_revit.py): hides or unhides the PointCloudInstance elements in the
    /// active view (the same as Hide in View > Elements), so a view template never gets in the way - templates control the
    /// Visibility/Graphics switch, not which elements a view hides. If that switch itself is off, the click switches it back on;
    /// a template that locks it is named and nothing is changed. Clouds inside linked Revit models are not reachable.
    /// </summary>
    public static class ShcRevit
    {
        public const string TxName = "Show/Hide Point Clouds";

        public sealed class RunResult
        {
            public string Status;
            public string Action;
            public int Done;
            public int Total;
            public string View;
        }

        // ------------------------------------------------------------------ helpers

        private static string SafeName(Element element)
        {
            try
            {
                return element.Name ?? "(unnamed)";
            }
            catch (Exception)
            {
                return "(unnamed)";
            }
        }

        /// <summary>True/False for the Visibility/Graphics point cloud switch, null if unreadable.</summary>
        private static bool? ReadHidden(View view)
        {
            try
            {
                return view.ArePointCloudsHidden;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Every point cloud instance in the host model (linked models are not reachable).</summary>
        private static List<PointCloudInstance> FindClouds(Document doc)
        {
            try
            {
                return new FilteredElementCollector(doc).OfClass(typeof(PointCloudInstance)).Cast<PointCloudInstance>().ToList();
            }
            catch (Exception)
            {
                return new List<PointCloudInstance>();
            }
        }

        private static bool CanHide(Element element, View view)
        {
            try
            {
                return element.CanBeHidden(view);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsHidden(Element element, View view)
        {
            try
            {
                return element.IsHidden(view);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Name of another user holding the element on a workshared model, else null.</summary>
        private static string OtherOwner(Document doc, Element element)
        {
            try
            {
                if (!doc.IsWorkshared) return null;
                string owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, element.Id).Owner;
                if (!string.IsNullOrEmpty(owner) && owner != doc.Application.Username) return owner;
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>Only ever shown when the click could not do its job.</summary>
        private static void Info(string message)
        {
            try
            {
                TaskDialog.Show(ShcCore.Title, message);
            }
            catch (Exception)
            {
                ShcCore.Log("dialog failed: " + message);
            }
        }

        // ------------------------------------------------------------------ writes

        /// <summary>Run work() in one transaction. (true, "") or (false, why).</summary>
        private static bool Attempt(Document doc, Action work, out string why)
        {
            why = "";
            using (var t = new Transaction(doc, TxName))
            {
                try
                {
                    t.Start();
                }
                catch (Exception ex)
                {
                    why = ex.Message;
                    return false;
                }
                bool committed;
                try
                {
                    work();
                    committed = t.Commit() == TransactionStatus.Committed;
                }
                catch (Exception ex)
                {
                    Rollback(t);
                    why = ex.Message;
                    return false;
                }
                if (!committed)
                {
                    Rollback(t);
                    why = "Revit refused the change";
                    return false;
                }
                return true;
            }
        }

        private static void Rollback(Transaction t)
        {
            try
            {
                if (t.HasStarted() && !t.HasEnded()) t.RollBack();
            }
            catch (Exception)
            {
            }
        }

        private static List<ElementId> Ids(IEnumerable<Element> elements)
        {
            return elements.Select(e => e.Id).ToList();
        }

        /// <summary>Batch first, then one at a time, so one refused element does not lose the rest.</summary>
        private static void HideWork(View view, List<Element> elements)
        {
            try
            {
                view.HideElements(Ids(elements));
            }
            catch (Exception)
            {
                foreach (Element e in elements)
                {
                    try
                    {
                        view.HideElements(new List<ElementId> { e.Id });
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        private static void ShowWork(View view, List<Element> elements)
        {
            try
            {
                view.UnhideElements(Ids(elements));
            }
            catch (Exception)
            {
                foreach (Element e in elements)
                {
                    try
                    {
                        view.UnhideElements(new List<ElementId> { e.Id });
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        private static void Refresh(UIDocument uidoc)
        {
            try
            {
                uidoc.RefreshActiveView();
            }
            catch (Exception)
            {
            }
        }

        private static RunResult Finish(RunResult result, string status, int done = 0, int total = 0)
        {
            result.Status = status;
            result.Done = done;
            result.Total = total;
            return result;
        }

        /// <summary>Toggle the point clouds in the active view.</summary>
        public static RunResult Run(UIDocument uidoc)
        {
            Document doc = uidoc.Document;
            View view = doc.ActiveView;
            string vname = SafeName(view);
            var result = new RunResult { View = vname };

            string vtype = view.ViewType.ToString();
            if (!ShcCore.CanShowClouds(vtype, view.IsTemplate))
            {
                ShcCore.Log(string.Format("skipped '{0}' ({1}): cannot show point clouds", vname, vtype));
                Info(string.Format("'{0}' is a {1} view, which cannot show point clouds.\n\n" +
                                   "Open a plan, section, elevation or 3D view and try again.", vname, vtype));
                return Finish(result, "skipped");
            }

            List<PointCloudInstance> clouds = FindClouds(doc);
            var states = clouds.Select(c => (Can: CanHide(c, view), Hidden: IsHidden(c, view))).ToList();
            bool flagHidden = ReadHidden(view) == true;
            string action = ShcCore.Decide(flagHidden, states);
            result.Action = action;
            ShcCore.Log(string.Format("'{0}' ({1}): {2} point clouds, {3} hidden here, switch off={4} -> {5}",
                vname, vtype, clouds.Count, states.Count(s => s.Hidden), flagHidden ? "True" : "False", action));

            if (action == "none")
            {
                if (clouds.Count > 0)
                    Info(string.Format("None of the point clouds in this model can be hidden in '{0}'.", vname));
                else
                    Info("This model has no point clouds to show or hide.\n\n" +
                         "Point clouds inside linked Revit models are not covered.");
                return Finish(result, "nothing", 0, clouds.Count);
            }

            if (action == "flag")
                return FlagRoute(uidoc, view, result, clouds.Count);

            List<Element> targets;
            bool ok;
            string why;
            bool wantHidden;
            if (action == "hide")
            {
                targets = clouds.Where((c, i) => states[i].Can && !states[i].Hidden).Cast<Element>().ToList();
                ok = Attempt(doc, () => HideWork(view, targets), out why);
                wantHidden = true;
            }
            else
            {
                targets = clouds.Where((c, i) => states[i].Hidden).Cast<Element>().ToList();
                ok = Attempt(doc, () => ShowWork(view, targets), out why);
                wantHidden = false;
            }

            int done = targets.Count(c => IsHidden(c, view) == wantHidden);
            ShcCore.Log(ShcCore.ResultText(action, done, targets.Count) + (ok ? "" : " (transaction failed: " + why + ")"));
            if (done == targets.Count && ok)
            {
                Refresh(uidoc);
                return Finish(result, "done", done, targets.Count);
            }

            string owner = OtherOwner(doc, view);
            string message;
            if (owner != null)
                message = owner + " has this view checked out.";
            else if (done > 0 && ok)
                message = string.Format("{0} of {1} point clouds changed; Revit would not change the rest.", done, targets.Count);
            else if (ok)
                message = "Revit accepted the change but nothing moved.";
            else
                message = string.IsNullOrEmpty(why) ? "Revit refused the change." : why;
            Info(string.Format("Could not {0} all the point clouds in '{1}'.\n\n{2}", wantHidden ? "hide" : "show", vname, message));
            if (done > 0) Refresh(uidoc);
            return Finish(result, done > 0 ? "partial" : "failed", done, targets.Count);
        }

        /// <summary>Clouds are off in Visibility/Graphics: switch that back on, never touch a template.</summary>
        private static RunResult FlagRoute(UIDocument uidoc, View view, RunResult result, int total)
        {
            Document doc = uidoc.Document;
            bool ok = Attempt(doc, () => view.ArePointCloudsHidden = false, out string why);
            bool? now = ReadHidden(view);
            ShcCore.Log(string.Format("Visibility/Graphics switch back on: ok={0}, read back hidden={1}{2}",
                ok ? "True" : "False", now == null ? "None" : (now.Value ? "True" : "False"), ok ? "" : ", " + why));
            if (ok && now == false)
            {
                Refresh(uidoc);
                return Finish(result, "done", total, total);
            }
            Info(string.Format("Point clouds are switched off for '{0}' in Visibility/Graphics, and " +
                               "the view's template controls that setting.\n\n" +
                               "This tool does not change view templates. Turn it back on in the " +
                               "template, or detach the template from this view.", result.View));
            return Finish(result, "template", 0, total);
        }
    }
}
