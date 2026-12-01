using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.SpaceNameToElement;
using RevoBIM.UI.SpaceNameToElement;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Space Name To Element: writes "Space Name - Space Number" from every intersecting space onto the picked elements,
    /// into an instance text parameter. Port of the pyRevit tool (version 2.0.2), staged like script.py: a failure names
    /// its stage, shows the text and writes %APPDATA%\RevoBIM\snte_last_error.txt. Modeless; every write goes through an
    /// ExternalEvent. Code in Tools\SpaceNameToElement\, window in UI\SpaceNameToElement\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class SpaceNameToElementCommand : IExternalCommand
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
                    Fail(stage, "No project is open.", "Open a project and run the tool again.");
                    return Result.Cancelled;
                }
                Document doc = uidoc.Document;
                if (doc.IsFamilyDocument)
                {
                    Fail(stage, "Run this tool in a project, not the family editor.", "");
                    return Result.Cancelled;
                }

                SnteSettings.Load();
                if (SnteCore.GetPlacedSpaces(doc).Count == 0)
                {
                    Fail(stage, "No placed Spaces were found in this model.", "Spaces must be placed and have an area greater than zero.");
                    return Result.Cancelled;
                }

                stage = "existing window";
                // a second press brings the open window back; on another project it starts again there
                SnteWindow live = SnteWindow.Current;
                if (live != null && !live.Closed)
                {
                    if (live.SameDocument(doc))
                    {
                        live.BringBack();
                        return Result.Succeeded;
                    }
                    live.Win.Close();
                    if (!live.Closed)
                    {
                        live.BringBack();
                        return Result.Succeeded; // a run is still going on the other project
                    }
                }

                stage = "showing the window";
                var window = new SnteWindow(uiapp, doc);
                SnteWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                SnteWindow.Current = null;
                SnteLog.Write("error at stage '" + stage + "': " + err);
                Fail(stage, "Space Name To Element failed while " + stage + ".", err.ToString());
                return Result.Failed;
            }
        }

        private static void Fail(string stage, string text, string detail)
        {
            try
            {
                Directory.CreateDirectory(SnteSettings.Dir());
                File.WriteAllText(SnteSettings.ErrorPath(), SnteSettings.BuildInfo() + "\nStage: " + stage + "\n\n" + text + "\n\n" + detail, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                string content = detail ?? "";
                new TaskDialog("RevoBIM - Space Name To Element")
                {
                    MainInstruction = text,
                    MainContent = content.Length > 1800 ? content.Substring(0, 1800) : content,
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
