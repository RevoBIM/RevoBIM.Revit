using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.CoordScape;

namespace RevoBIM.Commands
{
    /// <summary>
    /// CoordScape, on the Coordination panel: the active 3D view, live in the RevoBIM Revit Viewer. The first press opens the viewer on it,
    /// every press after that updates it with what changed (Tools\CoordScape\CsSession.cs). The model is only read. Not in the pyRevit original.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class CoordScapeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            UIApplication uiapp = data.Application;
            Document doc = uiapp.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument)
            {
                TaskDialog.Show(CsSession.Title, "Open a project and a 3D view first.");
                return Result.Cancelled;
            }
            CsSession session = CsSession.For(uiapp, doc);
            View3D view = doc.ActiveView as View3D;
            if (view == null || view.IsTemplate)
            {
                // Pressed from a plan or a sheet: the 3D view last shown is updated, if there is one.
                view = doc.GetElement(session.LastView) as View3D;
                if (view == null)
                {
                    TaskDialog.Show(CsSession.Title, "CoordScape shows a 3D view. Open the 3D view to show and press CoordScape again.");
                    return Result.Cancelled;
                }
            }
            try
            {
                session.Update(uiapp, view);
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                CsSession.Log("UPDATE FAILED: " + error);
                TaskDialog.Show(CsSession.Title, "The view could not be sent to the viewer:\n\n" + error.Message + "\n\nThe log is " + CsSession.LogFile);
                return Result.Failed;
            }
        }
    }
}
