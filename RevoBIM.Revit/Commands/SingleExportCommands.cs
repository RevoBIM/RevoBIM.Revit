using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.ModelCleanup;
using RevoBIM.UI.ModelCleanup;

namespace RevoBIM.Commands
{
    /// <summary>IFC Export: 3D views to IFC with the setups, classes and family rules of Pro Sheets and Model Cleanup, and nothing else.</summary>
    [Transaction(TransactionMode.Manual)]
    public class IfcExportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return SingleExport.Run(data, true);
        }
    }

    /// <summary>NWC Export: 3D views to Navisworks with Model Cleanup's NWC settings, and nothing else.</summary>
    [Transaction(TransactionMode.Manual)]
    public class NwcExportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return SingleExport.Run(data, false);
        }
    }

    internal static class SingleExport
    {
        public static Result Run(ExternalCommandData data, bool ifc)
        {
            string title = ifc ? "IFC Export" : "NWC Export";
            UIDocument uidoc = data.Application.ActiveUIDocument;
            if (uidoc == null || uidoc.Document.IsFamilyDocument)
            {
                TaskDialog.Show(title, "Open a project model first.");
                return Result.Cancelled;
            }
            try
            {
                new SingleExportWindow(data.Application, ifc).Show();
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                string text = McuCore.FormatException(error);
                McuCore.WriteError(title, text);
                new TaskDialog(title)
                {
                    MainInstruction = title + " stopped.",
                    MainContent = error.Message + "\n\nThe full text is in\n" + McuCore.ErrorPath(),
                    ExpandedContent = text.Length > 3000 ? text.Substring(text.Length - 3000) : text,
                }.Show();
                return Result.Failed;
            }
        }
    }
}
