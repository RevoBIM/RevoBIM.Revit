using System;
using System.Collections.Generic;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.ViewManager;
using RevoBIM.UI.ViewManager;

namespace RevoBIM.Commands
{
    /// <summary>
    /// "Duplicate Selected Views" on the right-click menu (Revit 2025 and later, RevoBimContextMenu): the views selected in the
    /// Project Browser are duplicated by View Manager's rule (VmDuplicate: each copy named "Duplicate_" + the view's name) and the
    /// copies are left selected. No window opens; it speaks up only when something was skipped or failed.
    /// Not a pyRevit tool: added here (View Manager 1.18.0).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class DuplicateViewsCommand : IExternalCommand
    {
        private const string Title = "RevoBIM View Manager";

        /// <summary>Duplicate with Detailing instead of Duplicate.</summary>
        protected virtual bool Detailing { get { return false; } }

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "starting up";
            try
            {
                stage = "reaching Revit";
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null)
                {
                    TaskDialog.Show(Title, "Open a project first.");
                    return Result.Cancelled;
                }
                stage = "reading the selection";
                ICollection<ElementId> ids = uidoc.Selection.GetElementIds();
                stage = "duplicating the views";
                var log = new List<string> { VmCore.BuildInfo() };
                VmDuplicate.Outcome outcome = VmDuplicate.Run(uidoc.Document, ids, Detailing, log.Add);
                if (outcome.Made.Count == 0 && outcome.Skipped.Count == 0 && outcome.Error.Length == 0)
                {
                    TaskDialog.Show(Title, "Select one or more views in the Project Browser first.");
                    return Result.Cancelled;
                }
                stage = "selecting the copies";
                if (outcome.Made.Count > 0)
                {
                    try { uidoc.Selection.SetElementIds(outcome.Made); } catch (Exception) { }
                    VmWindow.ModelChanged();
                }
                if (outcome.Skipped.Count > 0 || outcome.Error.Length > 0)
                {
                    new TaskDialog(Title)
                    {
                        MainInstruction = outcome.Summary(),
                        MainContent = string.Join("\n", outcome.Skipped.GetRange(0, Math.Min(12, outcome.Skipped.Count)))
                                      + (outcome.Skipped.Count > 12 ? "\n... and " + (outcome.Skipped.Count - 12) + " more" : ""),
                        ExpandedContent = string.Join("\n", log),
                    }.Show();
                }
                return outcome.Made.Count > 0 ? Result.Succeeded : Result.Cancelled;
            }
            catch (Exception err)
            {
                ViewManagerCommand.Report(stage, err.ToString());
                return Result.Failed;
            }
        }
    }

    /// <summary>"Duplicate Selected Views with Detailing" on the right-click menu: as <see cref="DuplicateViewsCommand"/>, detailing kept.</summary>
    [Transaction(TransactionMode.Manual)]
    public class DuplicateViewsDetailingCommand : DuplicateViewsCommand
    {
        protected override bool Detailing { get { return true; } }
    }
}
