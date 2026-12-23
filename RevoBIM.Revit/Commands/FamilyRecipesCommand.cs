using System;
using System.Diagnostics;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Family Recipes, in the Family Tools dropdown. Opens the Revit Family Recipes app, which is its own exe because it needs
    /// .NET 8 or later. The model is not touched.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FamilyRecipesCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "FamilyRecipesApp", "RevitFamilyRecipes.exe");
            if (!File.Exists(exe))
            {
                // Not in the RevoBIM Tools installer yet, so the message must not send anyone there.
                TaskDialog.Show("Family Recipes", "The Revit Family Recipes app is not on this PC.\n\nThe RevoBIM Tools installer does not include it yet. " +
                                                  "To add it, run this in the RevoBIM.Revit source folder:\n\nRevoBIM.FamilyRecipes\\tools\\publish.ps1 -Deploy");
                return Result.Cancelled;
            }
            try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) }); }
            catch (Exception error)
            {
                TaskDialog.Show("Family Recipes", "The app could not be started: " + error.Message);
                return Result.Cancelled;
            }
            return Result.Succeeded;
        }
    }
}
