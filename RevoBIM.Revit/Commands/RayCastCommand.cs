using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.RayCast;
using RevoBIM.UI.RayCast;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Ray Cast (new, not in pyRevit; after RushForth Tools' Raytrace Move tools): moves the elements of the categories picked
    /// onto the nearest surface along a ray - up to the underside of ceilings, down onto floors, across to walls, along the
    /// facing or the view's axes - in this model and in links, with a preview before anything moves. Modeless; every read
    /// and write after the first goes through an ExternalEvent. Code in Tools\RayCast\, window in UI\RayCast\.
    /// A failure names its stage and is written to %APPDATA%\RevoBIM\ray_cast_last_error.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class RayCastCommand : IExternalCommand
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

                RcWindow live = RcWindow.Current;
                if (live != null && !live.Closed && live.Win.IsVisible)
                {
                    live.BringBack();
                    return Result.Succeeded;
                }

                stage = "opening the window";
                RcWindow window = RcWindow.Create(uiapp);
                RcWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                RcWindow.Current = null;
                Report(stage, err.ToString());
                return Result.Failed;
            }
        }

        private static void Report(string stage, string detail)
        {
            string text = "RevoBIM Ray Cast failed while " + stage + ".\n\n" + detail;
            try
            {
                string path = RcLog.ErrorPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, RevoBuild.Info() + "\nRay Cast v" + RcCore.Version + "\n" + text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                TaskDialog.Show("RevoBIM Ray Cast", text.Length > 1800 ? text.Substring(0, 1800) : text);
            }
            catch (Exception)
            {
            }
        }
    }
}
