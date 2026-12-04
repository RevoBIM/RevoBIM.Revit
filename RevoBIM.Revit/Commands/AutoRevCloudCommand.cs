using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.AutoRevCloud;
using RevoBIM.UI.AutoRevCloud;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Auto RevCloud: compares views of this model with a linked previous version of it and draws revision clouds round
    /// what changed, grouped where the changes sit close together. Version 3 of the tool: the pyRevit original (2.13.0)
    /// reworked around one automatic comparison - see Tools\AutoRevCloud\ArcRun.cs for how a view is compared.
    /// Staged: a failure names its stage, shows the text and writes %APPDATA%\RevoBIM\auto_revcloud_last_error.txt.
    /// Modeless; every read after the first and every write goes through an ExternalEvent. Code in
    /// Tools\AutoRevCloud\, window in UI\AutoRevCloud\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class AutoRevCloudCommand : IExternalCommand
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

                stage = "existing window";
                // a second press brings the open window back; on another project it starts again there
                ArcWindow live = ArcWindow.Current;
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

                stage = "loading the settings";
                ArcSettings.Load();
                ArcLog.Session();

                stage = "reading the project";
                ArcProject project = ArcModel.Read(doc, uidoc.ActiveView);
                ArcLog.Write("read: " + project.Links.Count + " link(s), " + project.Sheets.Count + " sheet(s) with views, " + project.Views.Count +
                             " view(s), " + project.Revisions.Count + " revision(s), " + project.Categories.Count + " model categories");

                stage = "showing the window";
                var window = new ArcWindow(uiapp, doc, project);
                ArcWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                ArcWindow.Current = null;
                ArcLog.Write("error at stage '" + stage + "': " + err);
                Fail(stage, "Auto RevCloud failed while " + stage + ".", err.ToString());
                return Result.Failed;
            }
        }

        private static void Fail(string stage, string text, string detail)
        {
            try
            {
                Directory.CreateDirectory(ArcSettings.Dir());
                File.WriteAllText(ArcSettings.ErrorPath(), ArcSettings.BuildInfo() + "\nStage: " + stage + "\n\n" + text + "\n\n" + detail, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                string content = detail ?? "";
                new TaskDialog("RevoBIM - Auto RevCloud")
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
