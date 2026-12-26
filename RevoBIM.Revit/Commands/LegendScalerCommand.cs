using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.LegendScaler;
using RevoBIM.UI.LegendScaler;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Legend Scaler (port of the pyRevit tool, 1.1.3): changes the scale of a legend or drafting view and keeps its layout, so
    /// every text note, symbol and family stays where it was on paper. Modeless; every read and write after the first goes
    /// through an ExternalEvent. Code in Tools\LegendScaler\ (LsPlan, LsPins and LsText without Revit, checked by
    /// RevoBIM.Revit.Tests), window in UI\LegendScaler\. A failure is written to %APPDATA%\RevoBIM\legend_scaler_last_error.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class LegendScalerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                if (LsWindow.Current != null)
                {
                    LsWindow.Current.BringBack();
                    return Result.Succeeded;
                }
                LsWindow window = LsWindow.Create(data.Application);
                window.Show();
                LsWindow.Current = window;
                return Result.Succeeded;
            }
            catch (Exception problem)
            {
                LsWindow.Current = null;
                string text = "Legend Scaler could not open.\n\n" + problem;
                try
                {
                    Directory.CreateDirectory(RevoBuild.DataDir());
                    File.WriteAllText(System.IO.Path.Combine(RevoBuild.DataDir(), "legend_scaler_last_error.txt"),
                                      RevoBuild.Info() + "\n" + LsCore.ToolName + " v" + LsCore.Version + "\n" + text, new UTF8Encoding(false));
                }
                catch (Exception)
                {
                }
                TaskDialog.Show("RevoBIM Legend Scaler", text.Length > 1800 ? text.Substring(0, 1800) : text);
                return Result.Failed;
            }
        }
    }
}
