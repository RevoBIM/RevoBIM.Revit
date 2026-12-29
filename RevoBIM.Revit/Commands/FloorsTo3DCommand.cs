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
    /// named from a prefix and its level, on a view template. The window stays open beside Revit (UI\FloorsTo3D\F3dHost.cs).
    /// Code in Tools\FloorsTo3D\, window in UI\FloorsTo3D\. A failure is written to %APPDATA%\RevoBIM\floors_to_3d_last_error.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FloorsTo3DCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null || uidoc.Document.IsFamilyDocument)
                {
                    TaskDialog.Show("RevoBIM Floors to 3D", "Open a project and run the tool again.");
                    return Result.Cancelled;
                }
                F3dHost.Show(data.Application);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                string text = "Floors to 3D could not open.\n\n" + err;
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
                return Result.Failed;
            }
        }
    }
}
