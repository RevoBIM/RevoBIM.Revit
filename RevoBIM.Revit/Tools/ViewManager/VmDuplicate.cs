using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.ViewManager
{
    /// <summary>
    /// Duplicate views, each copy named "Duplicate_" + the view's name (and " (2)", " (3)"... if that is taken). One rule for the
    /// View Manager tab's Batch menu and the right-click "Duplicate Selected Views" entries. Not in the pyRevit tool: added in 1.18.0.
    /// </summary>
    public static class VmDuplicate
    {
        public const string Prefix = "Duplicate_";

        public sealed class Outcome
        {
            public readonly List<ElementId> Made = new List<ElementId>();
            public readonly List<string> Names = new List<string>();
            /// <summary>"view name - why", one per view left alone.</summary>
            public readonly List<string> Skipped = new List<string>();
            /// <summary>Set when the whole run was undone.</summary>
            public string Error = "";

            public string Summary()
            {
                if (Error.Length > 0) return "Nothing was duplicated: " + Error;
                string text = "Duplicated " + Made.Count + " view(s)";
                if (Made.Count > 0) text += ", named " + Prefix + "...";
                if (Skipped.Count > 0) text += "  -  " + Skipped.Count + " skipped (" + Skipped[0] + ")";
                return text + ".";
            }
        }

        /// <summary>
        /// Duplicates the views among <paramref name="ids"/> in one transaction. <paramref name="detailing"/> asks for Duplicate with
        /// Detailing; a view that cannot be duplicated the way asked (a legend needs detailing, a schedule has none) is duplicated the
        /// other way. Sheets, view templates and anything that is not a view are skipped and named in the outcome.
        /// </summary>
        public static Outcome Run(Document doc, IEnumerable<ElementId> ids, bool detailing, Action<string> log)
        {
            var outcome = new Outcome();
            Action<string> say = text => { try { if (log != null) log(text); } catch (Exception) { } };
            var views = new List<View>();
            var seen = new HashSet<long>();
            foreach (ElementId id in ids ?? new List<ElementId>())
            {
                Element element = null;
                try { element = doc.GetElement(id); } catch (Exception) { }
                var view = element as View;
                if (view == null) continue;
                if (!seen.Add(VmRevit.Key(view))) continue;
                if (view is ViewSheet) { outcome.Skipped.Add(view.Name + " - a sheet cannot be duplicated"); continue; }
                if (view.IsTemplate) { outcome.Skipped.Add(view.Name + " - a view template"); continue; }
                views.Add(view);
            }
            say("Duplicate views: " + views.Count + " view(s), " + (detailing ? "with detailing" : "without detailing") + ", prefix " + Prefix);
            if (views.Count == 0) return outcome;

            HashSet<string> taken = VmRevit.ExistingViewNames(doc);
            ViewDuplicateOption wanted = detailing ? ViewDuplicateOption.WithDetailing : ViewDuplicateOption.Duplicate;
            ViewDuplicateOption other = detailing ? ViewDuplicateOption.Duplicate : ViewDuplicateOption.WithDetailing;
            try
            {
                TransactionStatus status = RevoTransaction.Run(doc, "Duplicate views", () =>
                {
                    foreach (View view in views)
                    {
                        string name = "?";
                        try
                        {
                            name = view.Name;
                            ViewDuplicateOption option;
                            if (view.CanViewBeDuplicated(wanted)) option = wanted;
                            else if (view.CanViewBeDuplicated(other)) option = other;
                            else
                            {
                                outcome.Skipped.Add(name + " - Revit cannot duplicate this view");
                                say("SKIP  " + name + " - cannot be duplicated");
                                continue;
                            }
                            var copy = doc.GetElement(view.Duplicate(option)) as View;
                            if (copy == null) throw new Exception("Duplicate returned nothing usable");
                            string final = VmCore.UniqueName(VmCore.Sanitise(Prefix + name), taken);
                            string why;
                            if (!VmRevit.SetName(copy, final, out why))
                            {
                                say("WARN  " + name + " - the copy kept Revit's name '" + copy.Name + "': " + why);
                                final = copy.Name;
                            }
                            taken.Add(final);
                            outcome.Made.Add(copy.Id);
                            outcome.Names.Add(final);
                            say("OK    " + final + "  [" + VmRevit.Key(copy) + "] from [" + VmRevit.Key(view) + "] " + name + "  (" + option + ")");
                        }
                        catch (Exception ex)
                        {
                            outcome.Skipped.Add(name + " - " + VmCore.Describe(ex));
                            say("FAIL  " + name + " - " + VmCore.Describe(ex));
                        }
                    }
                });
                if (status != TransactionStatus.Committed)
                {
                    outcome.Made.Clear();
                    outcome.Names.Clear();
                    outcome.Error = "Revit did not accept the change (" + status + ")";
                }
            }
            catch (Exception ex)
            {
                outcome.Made.Clear();
                outcome.Names.Clear();
                outcome.Error = VmCore.Describe(ex);
            }
            if (outcome.Error.Length > 0) say("ROLLED BACK  " + outcome.Error);
            say("Result: made=" + outcome.Made.Count + ", skipped=" + outcome.Skipped.Count);
            return outcome;
        }
    }
}
