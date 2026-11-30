using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.Extend3D;
using RevoBIM.UI.Extend3D;

namespace RevoBIM.Commands
{
    /// <summary>
    /// 3D Extend (pyRevit: 3D Extend Tools.pulldown, 4.1.0): extend the selected cable trays, pipes or ducts up or down onto the run
    /// picked next. Code in Tools\Extend3D\, the settings window in UI\Extend3D\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class Extend3DCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null)
                {
                    TaskDialog.Show("3D Extend", "Open a project first.");
                    return Result.Cancelled;
                }
                new ExtEngine(uidoc).Run();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                Extend3DReport.Show("running", err.ToString());
                return Result.Failed;
            }
        }
    }

    /// <summary>3D Extend Settings: angles, connect options, the summary and both buttons' keyboard shortcuts.</summary>
    [Transaction(TransactionMode.Manual)]
    public class Extend3DSettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                ExtSettingsWindow.Show(data.Application);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                Extend3DReport.Show("showing the settings", err.ToString());
                return Result.Failed;
            }
        }
    }

    internal static class Extend3DReport
    {
        public static void Show(string stage, string text)
        {
            string message = "3D Extend stopped while " + stage + ".\n\n" + text;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(ExtSettings.ErrorPath(), message + "\n\n" + RevoBuild.Info(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try { TaskDialog.Show("3D Extend", message); } catch (Exception) { }
        }
    }
}
