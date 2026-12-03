using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.ViewTemplateManager;
using RevoBIM.UI.ViewTemplateManager;

namespace RevoBIM.Commands
{
    /// <summary>
    /// View Template Manager: every view template in the project as an editable table - what each is set to, how many
    /// views use it, which settings it controls - with staged edits, copy and paste, include / exclude, view ranges and
    /// delete unused. Port of the pyRevit tool (version 1.5.1), staged like script.py: a failure names its stage, shows
    /// the text and writes it to %APPDATA%\RevoBIM\view_template_manager_error.txt. Modeless; every later read and
    /// write goes through an ExternalEvent. Code in Tools\ViewTemplateManager\, windows in UI\ViewTemplateManager\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ViewTemplateManagerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return Open(data.Application, null, "ribbon");
        }

        /// <summary>
        /// Opens the tool (or brings the open window back) and, given template ids, clears its filters and selects
        /// those rows. Must run in Revit's API context: the ribbon command, or another tool's ExternalEvent
        /// (View Manager hands its templates over this way).
        /// </summary>
        public static Result Open(UIApplication uiapp, ICollection<long> focus, string from)
        {
            string stage = "reading the active document";
            try
            {
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null)
                {
                    Fail(stage, "No project open.", "Open a project and run the tool again.");
                    return Result.Cancelled;
                }
                Document doc = uidoc.Document;
                if (doc.IsFamilyDocument)
                {
                    Fail(stage, "This is a family document.", "View templates live in projects. Open a project and try again.");
                    return Result.Cancelled;
                }

                // running it again brings back the open window; on another project with nothing staged it starts again there
                VtmWindow live = VtmWindow.Current;
                if (live != null && !live.Closed)
                {
                    if (live.SameDocument(doc) || live.PendingCount() > 0)
                    {
                        live.BringBack();
                        if (focus != null && live.SameDocument(doc)) live.FocusTemplates(focus, from);
                        return Result.Succeeded;
                    }
                    live.Win.Close();
                }

                stage = "reading the project and opening the window";
                VtmSettings.Log("open: Revit " + uiapp.Application.VersionName + " " + uiapp.Application.VersionBuild + ", " + VtmWindow.DocTitle(doc) +
                                (doc.IsWorkshared ? " (workshared)" : "") + ", from " + from);
                VtmWindow.HookDocumentChanged(uiapp);
                var window = new VtmWindow(uiapp, doc);
                VtmWindow.Current = window;
                window.Show();
                if (focus != null) window.FocusTemplates(focus, from);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                VtmWindow.Current = null;
                VtmSettings.Log("error at stage '" + stage + "': " + err);
                Fail(stage, "The tool could not open.", err.ToString());
                return Result.Failed;
            }
        }

        private static void Fail(string stage, string text, string detail)
        {
            try
            {
                Directory.CreateDirectory(VtmSettings.Dir());
                File.WriteAllText(VtmSettings.ErrorPath(), VtmSettings.BuildInfo() + "\nStage: " + stage + "\n\n" + text + "\n\n" + detail,
                                  new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                string content = "Stage: " + stage + "\n\n" + detail;
                new TaskDialog("RevoBIM - View Template Manager")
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
