using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.SpaceCreator;
using RevoBIM.UI.SpaceCreator;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Space Creator: creates and manages MEP spaces from rooms in this model and in linked models. Automatic fills every
    /// room in the view or project, Manual places spaces from rooms picked, box selected or listed, Manage edits Base /
    /// Limit offsets and pushes spaces up to the floor above. Port of the pyRevit tool (version 4.0.0), staged like
    /// script.py: a failure names its stage, shows the text and writes %APPDATA%\RevoBIM\space_creator_last_error.txt.
    /// Modeless; every pick and write goes through an ExternalEvent. Code in Tools\SpaceCreator\, windows in UI\SpaceCreator\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class SpaceCreatorCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the active document";
            try
            {
                UIApplication uiapp = data.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null)
                {
                    Fail(stage, "No project open.", "Open a project and run the tool again.");
                    return Result.Cancelled;
                }
                Document doc = uidoc.Document;
                if (doc.IsFamilyDocument)
                {
                    Fail(stage, "This is a family document.", "Spaces live in projects. Open a project and try again.");
                    return Result.Cancelled;
                }

                stage = "existing window";
                // a second press brings the open window back; on another project it starts again there
                ScMainWindow live = ScMainWindow.Current;
                if (live != null && !live.Closed)
                {
                    if (live.SameDocument(doc))
                    {
                        live.BringBack();
                        return Result.Succeeded;
                    }
                    live.Chrome.Win.Close();
                }

                stage = "window";
                var window = new ScMainWindow(uiapp, doc);
                ScMainWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                ScMainWindow.Current = null;
                ScLog.Write("error at stage '" + stage + "': " + err);
                Fail(stage, "Space Creator could not start.", err.ToString());
                return Result.Failed;
            }
        }

        private static void Fail(string stage, string text, string detail)
        {
            try
            {
                Directory.CreateDirectory(ScSettings.Dir());
                File.WriteAllText(ScSettings.ErrorPath(), ScSettings.BuildInfo() + "\nStage: " + stage + "\n\n" + text + "\n\n" + detail, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                string content = "Stage: " + stage + "\n\n" + detail;
                new TaskDialog("RevoBIM Space Creator")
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
