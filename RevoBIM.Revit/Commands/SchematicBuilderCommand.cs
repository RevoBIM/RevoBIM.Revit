using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.SchematicBuilder;
using RevoBIM.UI.SchematicBuilder;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Schematic Builder: builds MEP schematics in drafting views from the model. Level lines, equipment as detail
    /// items clustered by room, and the model's own connections drawn between them: LV feeders from the circuits
    /// between boards, duct and pipe risers and branches from the networks joining the items. A tab per schematic
    /// type (Ventilation, LV, Drainage, Rainwater, Water Services) and the Married Element List. Port of the pyRevit
    /// tool (version 3.4.0) as 4.0.0, staged like script.py: a failure names its stage, shows the text and writes it
    /// to %APPDATA%\RevoBIM\sb_last_error.txt. Modeless; every later read and write goes through an ExternalEvent.
    /// Code in Tools\SchematicBuilder\, windows in UI\SchematicBuilder\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class SchematicBuilderCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the model";
            try
            {
                UIApplication uiapp = data.Application;
                if (uiapp.ActiveUIDocument == null || uiapp.ActiveUIDocument.Document.IsFamilyDocument)
                {
                    TaskDialog.Show("RevoBIM Schematic Builder", "Open a project first.");
                    return Result.Cancelled;
                }
                stage = "reading the model and showing the window";
                SbMainWindow.Launch(uiapp);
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
            SbLogic.WriteError(stage, text);
            try
            {
                new TaskDialog("RevoBIM Schematic Builder")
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
