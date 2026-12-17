using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.ScheduleExporter;
using RevoBIM.UI.ScheduleExporter;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Schedule Exporter (new RevoBIM tool, no pyRevit original; after DiRoots SheetLink, built on Excel for Revit): push any
    /// number of schedules, or the elements of any categories with the parameters picked, to one Excel workbook, and pull
    /// the edited workbook back with a preview of every change. The window is modal, so it reads and writes the model in
    /// this command's own context. Logic in Tools\ScheduleExporter\, windows in UI\ScheduleExporter\; every run rewrites
    /// %APPDATA%\RevoBIM\logs\schedule_exporter.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ScheduleExporterCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "starting up";
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null || uidoc.Document.IsFamilyDocument)
                {
                    TaskDialog.Show("RevoBIM " + SxCore.ToolName, "Open a project to export its schedules.");
                    return Result.Cancelled;
                }
                SxCore.StartLog("open: Revit " + data.Application.Application.VersionName + " " + data.Application.Application.VersionBuild +
                                ", model " + uidoc.Document.Title + ", active view " + (uidoc.ActiveView != null ? uidoc.ActiveView.Name : "-") +
                                ", selection " + uidoc.Selection.GetElementIds().Count);
                stage = "reading the project and opening the window";
                var window = new SxWindow(uidoc);
                stage = "running the window";
                window.Win.ShowDialog();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                SxCore.Log("FAILED at stage '" + stage + "': " + err);
                TaskDialog.Show("RevoBIM " + SxCore.ToolName, SxCore.ToolName + " failed while " + stage + ".\n\n" + err.Message +
                                                              "\n\nDetails: " + SxCore.LogPath());
                return Result.Failed;
            }
        }
    }
}
