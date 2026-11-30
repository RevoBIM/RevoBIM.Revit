using System;
using System.Collections.Generic;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.LevelManager;
using RevoBIM.UI.LevelManager;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Level Manager: every level in the project with the elements associated to it, grouped by category. Tick or
    /// Shift/Ctrl-select elements and assign them to another level - nothing moves, only the level they are associated with
    /// changes. Port of the pyRevit tool (version 1.3.0), staged like script.py: a failure names its stage, shows the text and
    /// writes it to %APPDATA%\RevoBIM\level_manager_error.txt. Modeless; every later read and write goes through an
    /// ExternalEvent. Code in Tools\LevelManager\, windows in UI\LevelManager\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class LevelManagerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the active document";
            try
            {
                UIApplication uiapp = data.Application;

                // running it again brings back the open window
                LvmWindow live = LvmWindow.Current;
                if (live != null && !live.Closed && live.Win.IsVisible)
                {
                    live.BringBack();
                    return Result.Succeeded;
                }

                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null)
                {
                    Show("Open a project first.");
                    return Result.Cancelled;
                }
                Document doc = uidoc.Document;
                if (doc.IsFamilyDocument)
                {
                    Show("Level Manager works on projects, not families.");
                    return Result.Cancelled;
                }

                stage = "reading the model";
                Dictionary<string, string> settings = LvmCore.LoadSettings();
                List<long> startIds = LvmRevit.CurrentSelection(uidoc);
                LvmProjectData project = LvmRevit.ReadProject(doc, LvmCore.SplitParams(LvmCore.Setting(settings, "params")));

                stage = "opening the window";
                var runner = new LvmRunner();
                runner.Event = ExternalEvent.Create(runner);
                // a SelectionChanged hook its window could not remove: we are in API context now, so it can go
                if (LvmWindow.StaleWatch != null)
                {
                    try
                    {
                        LvmWindow.StaleWatch.Unhook();
                    }
                    catch (Exception)
                    {
                    }
                    LvmWindow.StaleWatch = null;
                }
                var window = new LvmWindow(uiapp, runner, project, settings, startIds);
                LvmWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                LvmWindow.Current = null;
                string body = "Level Manager failed while " + stage + ".\n\n" + err;
                LvmCore.WriteText(LvmCore.ErrorName, LvmCore.BuildInfo() + "\n\n" + body);
                Show(body.Length > 1800 ? body.Substring(0, 1800) : body);
                return Result.Failed;
            }
        }

        private static void Show(string text)
        {
            try
            {
                TaskDialog.Show("RevoBIM Level Manager", text);
            }
            catch (Exception)
            {
            }
        }
    }
}
