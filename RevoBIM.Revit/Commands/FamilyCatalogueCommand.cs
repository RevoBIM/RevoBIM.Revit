using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FamilyCatalogue;
using RevoBIM.UI.FamilyCatalogue;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Family Catalogue (a new RevoBIM tool, no pyRevit original): the family library that Family Harvester publishes,
    /// browsed by group, discipline and category with keyword search, and loaded into the project from there. Revit 2024
    /// and later only (the library is built in 2024); the button is not on the 2023 ribbon. The library is organised in
    /// the standalone RevoBIM Family Catalogue app (RevoBIM.Catalogue\), which shares this tool's window and code.
    /// Window in UI\FamilyCatalogue\ (FcBrowser shared with the app, FcRevitWindow the Revit host), the work in
    /// Tools\FamilyCatalogue\ (FcCore and RfaFile shared, FcRevit the loading).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FamilyCatalogueCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                FcRevitWindow.Run(data.Application);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                FcCore.Log("command failed: " + err);
                new TaskDialog("RevoBIM Family Catalogue")
                {
                    MainInstruction = "Family Catalogue could not open.",
                    MainContent = err.Message,
                    FooterText = "Details are in " + FcCore.LogPath(),
                }.Show();
                return Result.Failed;
            }
        }
    }
}
