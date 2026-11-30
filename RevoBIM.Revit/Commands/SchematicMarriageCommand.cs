using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.SchematicMarriage;
using RevoBIM.UI.SchematicMarriage;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Schematic Marriage: marry a source element to a target element or detail item, keep the pairs in the model
    /// (Extensible Storage, the same records as the pyRevit tool) and push parameter values from each source to its
    /// target through Parameter Push Templates (Update Data). Port of the pyRevit tool (version 1.8.0), staged like
    /// script.py: a failure names its stage, shows the text and writes it to
    /// %APPDATA%\RevoBIM\schematic_marriage_last_error.txt. Modeless; every later read and write goes through an
    /// ExternalEvent. Code in Tools\SchematicMarriage\, windows in UI\SchematicMarriage\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class SchematicMarriageCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the model";
            try
            {
                UIApplication uiapp = data.Application;
                if (uiapp.ActiveUIDocument == null)
                {
                    TaskDialog.Show("RevoBIM Schematic Marriage", "Open a model first.");
                    return Result.Cancelled;
                }
                stage = "showing the window";
                SmMainWindow.Launch(uiapp);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                Report(stage, err.ToString());
                return Result.Failed;
            }
        }

        /// <summary>A failure arrives as a dialog naming the stage, and is written to disk, never as a blank window.</summary>
        private static void Report(string stage, string text)
        {
            SmSettings.WriteError(stage, text);
            try
            {
                new TaskDialog("RevoBIM Schematic Marriage")
                {
                    MainInstruction = "Stopped at stage: " + stage,
                    MainContent = text.Length > 1800 ? text.Substring(text.Length - 1800) : text,
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
