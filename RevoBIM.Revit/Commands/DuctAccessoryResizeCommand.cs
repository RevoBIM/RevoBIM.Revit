using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.DuctAccessoryResize;
using RevoBIM.UI.DuctAccessoryResize;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Duct Accessory Resize: resizes ducts, duct accessory families and air terminals to one new size in one go -
    /// rectangular or circular, with each family's own width/height or diameter parameters. Port of the pyRevit tool
    /// (version 1.4.2, Coordination > Routines; here in Management > BIM Tools), staged like script.py: a failure names its
    /// stage, shows the text and writes %APPDATA%\RevoBIM\duct_accessory_resize_last_error.txt. Modeless; every read and
    /// write after the first goes through an ExternalEvent. Code in Tools\DuctAccessoryResize\, window in
    /// UI\DuctAccessoryResize\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class DuctAccessoryResizeCommand : IExternalCommand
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

                // one window per session: a second press brings the open one forward
                DarWindow live = DarWindow.Current;
                if (live != null && !live.Closed && live.Win.IsVisible)
                {
                    live.BringBack();
                    return Result.Succeeded;
                }

                stage = "opening the window";
                DarWindow window = DarWindow.Create(uiapp);
                DarWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                DarWindow.Current = null;
                Report(stage, err.ToString());
                return Result.Failed;
            }
        }

        /// <summary>A failure arrives as a dialog naming the stage, and in a file.</summary>
        private static void Report(string stage, string detail)
        {
            string text = "RevoBIM Duct Accessory Resize failed while " + stage + ".\n\n" + detail;
            try
            {
                string path = DarLog.ErrorPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, RevoBuild.Info() + "\n" + text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                TaskDialog.Show("RevoBIM Duct Accessory Resize", text.Length > 1800 ? text.Substring(0, 1800) : text);
            }
            catch (Exception)
            {
            }
        }
    }
}
