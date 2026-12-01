using System;
using System.Collections.Generic;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.ParaManager;
using RevoBIM.UI.ParaManager;

namespace RevoBIM.Commands
{
    /// <summary>
    /// ParaManager: project parameters, their categories and shared parameter file editing, in one window. Port of the pyRevit
    /// tool (version 1.0.0), staged like script.py: a failure names its stage, shows the text and writes it to
    /// %APPDATA%\RevoBIM\para_manager_last_error.txt. Modeless; Apply runs through an ExternalEvent. Code in Tools\ParaManager\,
    /// windows in UI\ParaManager\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ParaManagerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "loading modules";
            try
            {
                UIApplication uiapp = data.Application;
                PmWindow live = PmWindow.Current;
                if (live != null && !live.Closed)
                {
                    live.BringBack();
                    return Result.Succeeded;
                }
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null || uidoc.Document.IsFamilyDocument)
                {
                    TaskDialog.Show("ParaManager", "Open a project first. Project parameters do not exist in a family.");
                    return Result.Cancelled;
                }
                stage = "opening the window";
                Dictionary<string, string> settings = PmCore.LoadSettings(PmCore.SettingsPath());
                var window = new PmWindow(uiapp, settings);
                PmWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                PmWindow.Current = null;
                string text = "ParaManager failed at: " + stage + "\n\n" + err;
                try
                {
                    PmCore.Write(PmCore.ErrorPath(), PmCore.BuildInfo() + "\n\n" + text);
                }
                catch (Exception)
                {
                }
                try
                {
                    TaskDialog.Show("ParaManager", text.Length > 1800 ? text.Substring(0, 1800) : text);
                }
                catch (Exception)
                {
                }
                return Result.Failed;
            }
        }
    }
}
