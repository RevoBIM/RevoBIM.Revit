using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.DataLink;
using RevoBIM.UI.DataLink;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Data Link (new RevoBIM tool, no pyRevit original; after Ideate BIMLink and DiRoots SheetLink, built on Excel for Revit; Schedule Exporter before 2.0.0): push any
    /// number of schedules (per element, per type or both), the elements of any categories, or project data, to one Excel workbook, and pull
    /// the edited workbook back with a preview of every change. The window is modal, so it reads and writes the model in
    /// this command's own context. Logic in Tools\DataLink\, windows in UI\DataLink\; every run rewrites
    /// %APPDATA%\RevoBIM\logs\data_link.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class DataLinkCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "starting up";
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null || uidoc.Document.IsFamilyDocument)
                {
                    TaskDialog.Show("RevoBIM " + DlCore.ToolName, "Open a project to link its data to Excel.");
                    return Result.Cancelled;
                }
                DlCore.StartLog("open: Revit " + data.Application.Application.VersionName + " " + data.Application.Application.VersionBuild +
                                ", model " + uidoc.Document.Title + ", active view " + (uidoc.ActiveView != null ? uidoc.ActiveView.Name : "-") +
                                ", selection " + uidoc.Selection.GetElementIds().Count);
                stage = "reading the project and opening the window";
                var window = new DlWindow(uidoc);
                stage = "running the window";
                window.Win.ShowDialog();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                DlCore.Log("FAILED at stage '" + stage + "': " + err);
                TaskDialog.Show("RevoBIM " + DlCore.ToolName, DlCore.ToolName + " failed while " + stage + ".\n\n" + err.Message +
                                                              "\n\nDetails: " + DlCore.LogPath());
                return Result.Failed;
            }
        }
    }
}
