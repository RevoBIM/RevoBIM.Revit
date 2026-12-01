using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.MepSystemManager;
using RevoBIM.UI.MepSystemManager;

namespace RevoBIM.Commands
{
    /// <summary>
    /// MEP System Manager: pipes, ducts and containment, each on its own tab, grouped by service type; checks and type standards;
    /// isolate a selection in 3D; change its type keeping chosen parameter data; resize containment runs; the Workset Assigner;
    /// Excel export. Port of the pyRevit tool (version 3.9.0), staged like script.py: a failure names its stage and is written to
    /// %APPDATA%\RevoBIM\mep_system_manager_last_error.txt. Modeless (Settings can make it modal); every write goes through an
    /// ExternalEvent. Code in Tools\MepSystemManager\, windows in UI\MepSystemManager\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class MepSystemManagerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "loading modules";
            try
            {
                UIApplication uiapp = data.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null)
                {
                    MsmUi.Message(null, MsmCore.ToolName, "Open a project first.");
                    return Result.Cancelled;
                }
                if (uidoc.Document.IsFamilyDocument)
                {
                    MsmUi.Message(null, MsmCore.ToolName, "This works in a project, not the family editor.");
                    return Result.Cancelled;
                }
                MsmWindow live = MsmWindow.Current;
                if (live != null && !live.Closed && live.Win.IsVisible)
                {
                    live.BringBack();
                    return Result.Succeeded;
                }
                stage = "reading the project and opening the window";
                bool modal = MsmCore.LoadSettings()["window_mode"] == "modal";
                var window = new MsmWindow(uiapp, modal);
                if (!modal) MsmWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                MsmWindow.Current = null;
                string path = "";
                try
                {
                    Directory.CreateDirectory(MsmCore.SettingsDir());
                    path = Path.Combine(MsmCore.SettingsDir(), MsmCore.ErrorName);
                    File.WriteAllText(path, MsmCore.ToolName + " " + MsmCore.Version + " failed while " + stage + "\n" + RevoBuild.Info() + "\n\n" + err + "\n",
                                      new UTF8Encoding(false));
                }
                catch (Exception)
                {
                }
                try
                {
                    string text = err.ToString();
                    var dialog = new TaskDialog("RevoBIM MEP System Manager")
                    {
                        MainInstruction = "The tool stopped while " + stage + ".",
                        MainContent = "Details were written to:\n" + path,
                        ExpandedContent = text.Length > 1800 ? text.Substring(text.Length - 1800) : text,
                    };
                    dialog.Show();
                }
                catch (Exception)
                {
                }
                return Result.Failed;
            }
        }
    }
}
