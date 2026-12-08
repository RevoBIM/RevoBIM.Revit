using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.UI.FamilyHarvester;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Family Harvester (a new RevoBIM tool, no pyRevit original): run it in the family container model. It mirrors every
    /// loadable family into a repository folder as Category\Family.rfa, each stamped with its version, creator and date and
    /// saved with a clean thumbnail, and deletes whatever else is in the repository. The container model is only read.
    /// Flow and window in UI\FamilyHarvester\FhvWindow.cs, the work in Tools\FamilyHarvester\ (thumbnails by Tools\FamilyThumbnail\).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FamilyHarvesterCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                FhvWindow.Run(data.Application);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                FhvWindow.Report(err);
                return Result.Failed;
            }
        }
    }
}
