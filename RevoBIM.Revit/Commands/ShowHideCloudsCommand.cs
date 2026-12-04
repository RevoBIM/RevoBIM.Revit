using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.ShowHideClouds;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Show/Hide Clouds: one click hides every point cloud in the active view (Hide in View > Elements, so a view template never
    /// blocks it); if they are all hidden, it shows them. Port of the pyRevit ShowHideClouds script.py.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ShowHideCloudsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "run";
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null) return Result.Cancelled;
                ShcCore.LogHeader();
                ShcRevit.Run(uidoc);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                ShcCore.Log("failed at stage " + stage + ": " + err.Message);
                ShcCore.WriteError(stage, err.ToString());
                try
                {
                    TaskDialog.Show(ShcCore.Title, "Failed at stage: " + stage + "\n\nDetails: " + ShcCore.ErrorPath());
                }
                catch (Exception)
                {
                }
                return Result.Failed;
            }
        }
    }
}
