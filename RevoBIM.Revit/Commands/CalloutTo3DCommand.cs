using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.CalloutTo3D;
using RevoBIM.UI.CalloutTo3D;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Callout to 3D: every callout in the project in one table. Pick the callouts, set how many sections to cut
    /// across each one, and the tool creates a 3D cropped to the callout, the section array, and a new sheet with
    /// all of it laid out. Port of the pyRevit tool (version 2.7.0), staged like script.py: a failure names its
    /// stage, shows the text and writes it to %APPDATA%\RevoBIM\callout_to_3d_last_error.txt.
    /// The window is modeless, so every write goes through an ExternalEvent created here, in the command context.
    /// Code in Tools\CalloutTo3D\, windows in UI\CalloutTo3D\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class CalloutTo3DCommand : IExternalCommand
    {
        // ExternalEvent.Create has to be called from the command context, never from a WPF button click;
        // made once per Revit session and reused by every window after.
        private static C3dRunHandler _runHandler;
        private static C3dOpenViewHandler _openHandler;
        private static ExternalEvent _runEvent;
        private static ExternalEvent _openEvent;

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "start";
            try
            {
                stage = "the project";
                UIApplication uiapp = data.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null) throw new InvalidOperationException("no document is open");
                Document doc = uidoc.Document;
                if (doc.IsFamilyDocument) throw new InvalidOperationException("this tool runs in a project, not in the family editor");

                stage = "the external events";
                if (_runEvent == null)
                {
                    _runHandler = new C3dRunHandler();
                    _openHandler = new C3dOpenViewHandler();
                    _runEvent = ExternalEvent.Create(_runHandler);
                    _openEvent = ExternalEvent.Create(_openHandler);
                }

                stage = "the window";
                C3dWindow existing = C3dWindow.Current;
                if (existing != null)
                {
                    try
                    {
                        if (existing.Window.IsLoaded)
                        {
                            existing.Window.Activate();
                            return Result.Succeeded;
                        }
                    }
                    catch (Exception)
                    {
                    }
                    C3dWindow.Current = null;
                }

                var tool = new C3dWindow(uidoc, _runEvent, _runHandler, _openEvent, _openHandler);
                tool.Window.Closed += (s, e) =>
                {
                    if (ReferenceEquals(C3dWindow.Current, tool)) C3dWindow.Current = null;
                };
                C3dWindow.Current = tool;
                tool.Show(uiapp);
                C3dCore.Log("opened v" + C3dCore.Version);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                try
                {
                    C3dCore.Log("error at stage '" + stage + "': " + err);
                }
                catch (Exception)
                {
                }
                Report(stage, err.ToString());
                return Result.Failed;
            }
        }

        /// <summary>Says which stage failed, on screen and on disk.</summary>
        private static void Report(string stage, string error)
        {
            string text = "Callout to 3D could not start.\n\nStage: " + stage + "\n\n" + error;
            try
            {
                Directory.CreateDirectory(C3dCore.AppDataDir());
                File.WriteAllText(C3dCore.ErrorPath(), text + "\n\n" + C3dCore.BuildInfo(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                new TaskDialog("RevoBIM Callout to 3D")
                {
                    MainInstruction = "Could not start - stage: " + stage,
                    MainContent = error.Length > 2000 ? error.Substring(0, 2000) : error,
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
