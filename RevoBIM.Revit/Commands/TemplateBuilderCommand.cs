using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.TemplateBuilder;
using RevoBIM.UI.TemplateBuilder;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Project Template Builder (new, not in pyRevit): publishes the open project as clean Revit templates for the ticked years.
    /// A background Revit for each year works on a copy in a staging folder (Tools\TemplateBuilder\, through Night Shift's worker),
    /// and the set is only swapped into the masters folder once every year has been checked. Modeless. A failure is written to
    /// %APPDATA%\RevoBIM\template_builder_last_error.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class TemplateBuilderCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the project";
            try
            {
                UIApplication uiapp = data.Application;
                Document doc = uiapp.ActiveUIDocument == null ? null : uiapp.ActiveUIDocument.Document;
                int year = int.Parse(uiapp.Application.VersionNumber);
                string wrong = year < TbCore.FirstYear ? "This tool needs Revit 2024 or later. Open the main file in Revit 2024, the oldest year it can make."
                    : doc == null ? "No project is open. Open the project to publish and run the tool again."
                    : doc.IsFamilyDocument ? "Run this tool in a project, not the family editor." : "";
                if (wrong.Length > 0)
                {
                    TaskDialog.Show("RevoBIM " + TbCore.ToolName, wrong);
                    return Result.Cancelled;
                }
                TbWindow live = TbWindow.Current;
                if (live != null && !live.Closed)
                {
                    live.BringBack();
                    return Result.Succeeded;
                }

                TbLog.ToFile = TbUserSettings.Get("debug", "1") == "1";
                TbLog.Start(TbCore.ToolName + " " + TbCore.Version, RevoBuild.Info(), "Revit " + uiapp.Application.VersionNumber + " build " + uiapp.Application.VersionBuild + ", " + Environment.OSVersion);
                var main = new TbMain(doc);
                TbMain.Reading reading = main.Read(false);
                stage = "opening the window";
                var window = new TbWindow(uiapp, main, reading, TbYear.Find(year, TbMain.RevitExe));
                TbWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                TbWindow.Current = null;
                TbLog.Add("failed while " + stage + ": " + error);
                try
                {
                    Directory.CreateDirectory(TbLog.DataDir);
                    File.WriteAllText(Path.Combine(TbLog.DataDir, "template_builder_last_error.txt"), RevoBuild.Info() + "\n" + stage + "\n" + error, new UTF8Encoding(false));
                }
                catch (Exception) { }
                TaskDialog.Show("RevoBIM " + TbCore.ToolName, "It failed while " + stage + ".\n\n" + error.Message);
                return Result.Failed;
            }
        }
    }
}
