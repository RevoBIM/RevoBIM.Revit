using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FamilyManagementPlacer;
using RevoBIM.UI.FamilyManagementPlacer;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Family Management Placer: lays every ticked family and type out in tidy per-category columns on the active
    /// floor plan or drafting view, tags them with Multi-Category tags and heads each column with the category
    /// name. Built for family review sheets. Port of the pyRevit tool (version 2.0.1). The window is modeless;
    /// the placement runs from its ExternalEvent. Code in Tools\FamilyManagementPlacer\, windows in
    /// UI\FamilyManagementPlacer\. A second click replaces the open window.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FamilyManagementPlacerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "starting up";
            try
            {
                stage = "reaching Revit";
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null)
                {
                    new TaskDialog("RevoBIM Family Management Placer")
                    {
                        MainInstruction = "No project is open.",
                        MainContent = "Open the model you want to work in and run the tool again.",
                    }.Show();
                    return Result.Failed;
                }
                stage = "opening the window";
                PlacerWindow.Launch(data.Application);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                Report(stage, err.ToString());
                return Result.Failed;
            }
        }

        /// <summary>Says which stage failed, on screen and on disk.</summary>
        private static void Report(string stage, string errorText)
        {
            string text = "Family Management Placer stopped while " + stage + ".\n\n" + errorText;
            try
            {
                Directory.CreateDirectory(FmpCore.SettingsDir());
                File.WriteAllText(FmpCore.ErrorPath(), text + "\n\n" + FmpCore.BuildInfo(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                string shown = errorText.Length > 3000 ? errorText.Substring(errorText.Length - 3000) : errorText;
                new TaskDialog("RevoBIM Family Management Placer")
                {
                    MainInstruction = "Family Management Placer could not start",
                    MainContent = "Stage: " + stage,
                    ExpandedContent = shown,
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
