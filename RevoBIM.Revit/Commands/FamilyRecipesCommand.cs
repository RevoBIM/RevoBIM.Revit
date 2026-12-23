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
    /// a newer .NET than Revit 2023 to 2026 run on. The model is not touched.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FamilyRecipesCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "FamilyRecipesApp", "RevitFamilyRecipes.exe");
            if (!File.Exists(exe))
            {
                TaskDialog.Show("Family Recipes", "The Revit Family Recipes app is not installed.\n\nRun the RevoBIM Tools installer again and tick Revit Family Recipes.");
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
