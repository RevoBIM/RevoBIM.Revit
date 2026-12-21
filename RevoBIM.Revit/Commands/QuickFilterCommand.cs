using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.QuickFilter;
using RevoBIM.UI.QuickFilter;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Quick Filter (port of the pyRevit tool, 1.3.0): select elements (in this model, or Tab into a link), press the
    /// button, and it makes a view filter on their categories, Family Name (or Type Name) contains each one, OR'd, or a
    /// filter per row. Linked selections are named L_ + your name. Test in View tries it under Temporary View Properties;
    /// Apply puts it on the view template or the view. Modeless: every read and write after the first goes through an
    /// ExternalEvent. Code in Tools\QuickFilter\, window in UI\QuickFilter\.
    /// A failure names its stage and is written to %APPDATA%\RevoBIM\quick_filter_last_error.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class QuickFilterCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the project";
            try
            {
                UIApplication uiapp = data.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null)
                {
                    Report(stage, "No project is open. Open a project and run the tool again.");
                    return Result.Cancelled;
                }
                if (uidoc.Document.IsFamilyDocument)
                {
                    Report(stage, "Run this tool in a project, not the family editor.");
                    return Result.Cancelled;
                }
                stage = "opening the window";
                QfWindow.Open(uiapp);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                Report(stage, err.ToString());
                return Result.Failed;
            }
        }

        private static void Report(string stage, string detail)
        {
            string text = "RevoBIM Quick Filter stopped while " + stage + ".\n\n" + detail;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(QfLog.ErrorPath(), RevoBuild.Info() + "\nQuick Filter v" + QfCore.Version + "\n" + text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                TaskDialog.Show("RevoBIM Quick Filter", text.Length > 1800 ? text.Substring(0, 1800) : text);
            }
            catch (Exception)
            {
            }
        }
    }
}
