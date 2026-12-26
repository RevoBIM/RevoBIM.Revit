using System;
using System.Diagnostics;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Redline, in the Sheet Tools dropdown. Opens the RevoBIM Redline app, which is its own exe because it needs a newer .NET
    /// than Revit 2023 to 2026 run on. One already open comes forward. The model is not touched.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class RedlineCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "RedlineApp", "Redline.exe");
            if (!File.Exists(exe))
            {
                TaskDialog.Show("Redline", "The RevoBIM Redline app is not installed.\n\nRun the RevoBIM Tools installer again and tick RevoBIM Redline.");
                return Result.Cancelled;
            }
            try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) }); }
            catch (Exception error)
            {
                TaskDialog.Show("Redline", "The app could not be started: " + error.Message);
                return Result.Cancelled;
            }
            return Result.Succeeded;
        }
    }
}