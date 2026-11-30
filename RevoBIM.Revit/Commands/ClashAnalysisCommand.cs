using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.UI.ClashAnalysis;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Clash Analysis (pyRevit: ClashAnalysis.pushbutton, 1.4.0): build clash tests from categories and families (Set A vs Set B) in
    /// the host and linked models, run them, place a clash family at each clash grouped per floor, and review the groups. Modeless;
    /// a second press brings the open window back. Code in Tools\ClashAnalysis\, the window in UI\ClashAnalysis\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ClashAnalysisCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "checking for an open window";
            try
            {
                if (data.Application.ActiveUIDocument == null)
                {
                    TaskDialog.Show("RevoBIM Clash Analysis", "Open a project first.");
                    return Result.Cancelled;
                }
                if (CaWindow.BringBack()) return Result.Succeeded;
                stage = "reading the project";
                CaWindow window = CaWindow.Create(data.Application);
                stage = "showing the window";
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                string text = "Clash Analysis stopped while " + stage + ".\n\n" + err;
                try
                {
                    Directory.CreateDirectory(RevoBuild.DataDir());
                    File.WriteAllText(CaWindow.ErrorPath(), text + "\n\n" + RevoBuild.Info(), new UTF8Encoding(false));
                }
                catch (Exception)
                {
                }
                try { TaskDialog.Show("RevoBIM Clash Analysis", text); } catch (Exception) { }
                return Result.Failed;
            }
        }
    }
}
