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
    /// View Range: opens View Manager straight on its View Range tab (or brings the open window to it). With plan views
    /// selected in Revit - in the Project Browser, as viewports, or through their sheets - the tab shows only those, ticked.
    /// Also the "Open in View Range Manager" entry of the right-click menu (Revit 2025 and later, RevoBimContextMenu).
    /// Not a pyRevit tool: added here (View Manager 1.16.0).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ViewRangeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "starting up";
            try
            {
                stage = "reaching Revit";
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null)
                {
                    TaskDialog.Show("RevoBIM View Manager", "Open a project first.");
                    return Result.Cancelled;
                }
                stage = "reading the selection";
                ICollection<ElementId> ids = new List<ElementId>();
                try { ids = uidoc.Selection.GetElementIds(); } catch (Exception) { }
                List<long> picked = VmRange.PickedViews(uidoc.Document, ids);
                stage = "opening the window";
                VmWindow.OpenRange(data.Application, picked, ids.Count);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                ViewManagerCommand.Report(stage, err.ToString());
                return Result.Failed;
            }
        }
    }
}
