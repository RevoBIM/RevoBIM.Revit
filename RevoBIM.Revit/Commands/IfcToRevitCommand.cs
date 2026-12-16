using System;
using System.Diagnostics;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.Commands
{
    /// <summary>
    /// IFC to Revit: pick an IFC, say where the RVT goes, and it is imported, its categories put right by rule, and saved with
    /// a report. No window of its own: the RevoBIM IFC Converter app does many at once, with matching and 3D. The engine is in Tools\IfcToRevit\. New, not from pyRevit.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class IfcToRevitCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                string source, target;
                using (var open = new System.Windows.Forms.OpenFileDialog
                {
                    Title = "IFC to Revit - choose the IFC file",
                    Filter = "IFC files (*.ifc;*.ifczip;*.ifcxml)|*.ifc;*.ifczip;*.ifcxml",
                })
                {
                    if (open.ShowDialog() != System.Windows.Forms.DialogResult.OK) return Result.Cancelled;
                    source = open.FileName;
                }
                using (var save = new System.Windows.Forms.SaveFileDialog
                {
                    Title = "IFC to Revit - save the Revit model as",
                    Filter = "Revit model (*.rvt)|*.rvt",
                    InitialDirectory = Path.GetDirectoryName(source),
                    FileName = Path.GetFileNameWithoutExtension(source) + ".rvt",
                })
                {
                    if (save.ShowDialog() != System.Windows.Forms.DialogResult.OK) return Result.Cancelled;
                    target = save.FileName;
                }
                foreach (Document doc in data.Application.Application.Documents)
                {
                    if (string.Equals(doc.PathName, target, StringComparison.OrdinalIgnoreCase))
                    {
                        TaskDialog.Show(I2rConvert.ToolName, "That model is open in Revit. Close it, or save under another name.");
                        return Result.Cancelled;
                    }
                }

                I2rResult result = I2rConvert.Run(data.Application, source, target);
                if (result.Error != null)
                {
                    Failed(result);
                    return Result.Cancelled;
                }
                Finish(data.Application, result);
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                new TaskDialog(I2rConvert.ToolName)
                {
                    MainInstruction = "The IFC file was not converted.",
                    MainContent = error.Message,
                    ExpandedContent = error.ToString(),
                }.Show();
                return Result.Failed;
            }
        }

        private static void Failed(I2rResult result)
        {
            var dialog = new TaskDialog(I2rConvert.ToolName)
            {
                MainInstruction = "The IFC file was not converted.",
                MainContent = result.Error.Message + "\n\nSave your work and restart Revit before trying again: a failed import can leave it unstable.",
                ExpandedContent = "Report: " + result.ReportPath + "\nRunning log: " + I2rConvert.DebugPath(),
                CommonButtons = TaskDialogCommonButtons.Close,
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Open the debug report",
                                  "What each way of importing did, with the lines from Revit's journal and its importer's log.");
            if (dialog.Show() == TaskDialogResult.CommandLink1 && result.ReportPath.Length > 0)
                Process.Start(new ProcessStartInfo(result.ReportPath) { UseShellExecute = true });
        }

        private static void Finish(UIApplication uiapp, I2rResult result)
        {
            var dialog = new TaskDialog(I2rConvert.ToolName)
            {
                MainInstruction = result.Moved + " of " + result.Elements + " elements moved to another category.",
                MainContent = "Generic Models: " + result.GenericBefore + " before, " + result.GenericAfter + " after.\n" +
                              "No rule matched: " + result.Unresolved + ".\n" +
                              "Could not be moved: " + result.Failed + ".\n" +
                              "Parameter values lost: " + result.ValuesLost + ".\n\n" + result.RvtPath,
                CommonButtons = TaskDialogCommonButtons.Close,
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Open the model and the report");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Open the report only");
            TaskDialogResult answer = dialog.Show();
            if (answer != TaskDialogResult.CommandLink1 && answer != TaskDialogResult.CommandLink2) return;
            if (result.ReportPath.Length > 0) Process.Start(new ProcessStartInfo(result.ReportPath) { UseShellExecute = true });
            if (answer == TaskDialogResult.CommandLink1) uiapp.OpenAndActivateDocument(result.RvtPath);
        }
    }
}
