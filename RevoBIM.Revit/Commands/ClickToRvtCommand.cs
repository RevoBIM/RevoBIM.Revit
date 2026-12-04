using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.UI.ClickToRvt;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Click to RVT Element: drag a box round a group of scan points in a linked point cloud, say what they are - pipe, duct,
    /// cable tray, conduit, wall, floor, ceiling, column or beam - or let the tool work it out, and get that Revit element
    /// placed along the selection at the closest type and size the project has. Opens the modeless window (or brings back the
    /// open one). Port of the pyRevit ClickToRVT script.py.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ClickToRvtCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "Reading the project";
            try
            {
                UIApplication uiapp = data.Application;
                if (uiapp.ActiveUIDocument == null)
                {
                    C2rUi.ReportError(stage, "Open a model first.");
                    return Result.Cancelled;
                }
                stage = "Opening the window";
                C2rWindow.Launch(uiapp);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                try
                {
                    C2rUi.ReportError(stage, err.ToString());
                }
                catch (Exception)
                {
                }
                return Result.Failed;
            }
        }
    }
}
