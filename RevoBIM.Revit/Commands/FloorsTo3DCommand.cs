using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FloorsTo3D;
using RevoBIM.UI.FloorsTo3D;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Floors to 3D (new, not in pyRevit): pick plan views, and each becomes a 3D view with a section box round its floor,
    /// named from a prefix and its level, on a view template. The window is modal, so it reads and writes in this command.
    /// Code in Tools\FloorsTo3D\, window in UI\FloorsTo3D\. A failure is written to %APPDATA%\RevoBIM\floors_to_3d_last_error.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FloorsTo3DCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the project";
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null || uidoc.Document.IsFamilyDocument)
                {
                    TaskDialog.Show("RevoBIM Floors to 3D", "Open a project and run the tool again.");
                    return Result.Cancelled;
                }
                Document doc = uidoc.Document;
                F3dLog.Start();
                F3dSettings.Load();
                F3dProject project = F3dRevit.Read(doc, uidoc.Selection.GetElementIds());

                stage = "opening the window";
                var window = new F3dWindow(project, (rows, options) => F3dRevit.Make(doc, rows, options));
                RevoChrome.OwnToRevit(window.Win, data.Application);
                window.Win.ShowDialog();

                stage = "opening the 3D view";
                if (window.OpenId != 0)
                {
                    var view = doc.GetElement(RevitCompat.Id(window.OpenId)) as View;
                    if (view != null) uidoc.ActiveView = view;
                }
                // Cancelled would undo what was made: the views are in the project whatever way the window was closed
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                string text = "Floors to 3D failed while " + stage + ".\n\n" + err;
                try
                {
                    Directory.CreateDirectory(RevoBuild.DataDir());
                    File.WriteAllText(Path.Combine(RevoBuild.DataDir(), "floors_to_3d_last_error.txt"),
                                      F3dLog.Text() + "\n\n" + text, new UTF8Encoding(false));
                }
                catch (Exception)
                {
                }
                TaskDialog.Show("RevoBIM Floors to 3D", text.Length > 1800 ? text.Substring(0, 1800) : text);
                // Failed would undo views already made, so only when there can be none
                return stage == "opening the 3D view" ? Result.Succeeded : Result.Failed;
            }
        }
    }
}
