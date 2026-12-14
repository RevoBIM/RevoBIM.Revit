using System;
using System.Windows;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FamilyViewer;
using RevoBIM.UI.FamilyViewer;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Family Viewer: every family and type in the project in one list, grouped family then type, with the family image, a live element
    /// count, any parameter as a column, staged editing written only by Apply, batch rename, Excel round trip, and Select, Isolate and
    /// Place. Port of the pyRevit tool (version 2.0.2), staged like script.py: a failure names its stage and is written to
    /// %APPDATA%\RevoBIM\family_viewer_last_error.txt. Opens in Revit's own dockable pane (registered in App.OnStartup) or a floating
    /// window, by the open_in setting. Code in Tools\FamilyViewer\, windows in UI\FamilyViewer\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FamilyViewerCommand : IExternalCommand
    {
        private static FvHandler handler;

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the project";
            try
            {
                UIApplication uiapp = data.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null)
                {
                    TaskDialog.Show("RevoBIM Family Viewer", "Open a project first - there is nothing to list.");
                    return Result.Cancelled;
                }
                if (uidoc.Document.IsFamilyDocument)
                {
                    TaskDialog.Show("RevoBIM Family Viewer",
                                    "This is a family document. Family Viewer lists the families in a project, so open a project and run it again.");
                    return Result.Cancelled;
                }
                FvUi.RevitHandle = uiapp.MainWindowHandle;
                DockablePane pane = FvDock.Pane(uiapp);

                // already open: bring it to the front rather than opening a second one
                FvWindow live = FvWindow.Current;
                if (live != null && !live.Closed)
                {
                    if (live.Docked)
                    {
                        if (pane != null)
                        {
                            pane.Show();
                            return Result.Succeeded;
                        }
                    }
                    else
                    {
                        live.BringToFront();
                        return Result.Succeeded;
                    }
                }

                var settings = FvCore.LoadSettings();
                stage = "building the window";
                if (handler == null)
                {
                    handler = new FvHandler();
                    handler.Event = ExternalEvent.Create(handler);
                }
                bool usePane = pane != null && FvCore.Get(settings, "open_in") != "window";
                Build(uiapp, settings, usePane, pane);
                if (usePane) pane.Show();
                FvCore.Log("Family Viewer " + FvCore.Version + " opened " + (usePane ? "docked" : "floating") + " on " + uidoc.Document.Title);
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                FvWindow.Current = null;
                Shout(stage, error.ToString());
                return Result.Failed;
            }
        }

        /// <summary>
        /// Starts the tool in the pane without the ribbon button, for a pane Revit put back on screen by itself (FvDock).
        /// Quiet: with no project open, or on any failure, the pane keeps its note and nothing is shown. True once the tool is running.
        /// </summary>
        public static bool StartInPane(UIApplication uiapp)
        {
            try
            {
                FvWindow live = FvWindow.Current;
                if (live != null && !live.Closed) return true;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null || uidoc.Document.IsFamilyDocument) return false;
                DockablePane pane = FvDock.Pane(uiapp);
                if (pane == null) return false;
                FvUi.RevitHandle = uiapp.MainWindowHandle;
                var settings = FvCore.LoadSettings();
                if (handler == null)
                {
                    handler = new FvHandler();
                    handler.Event = ExternalEvent.Create(handler);
                }
                Build(uiapp, settings, true, pane);
                FvCore.Log("Family Viewer " + FvCore.Version + " started by itself in the pane Revit had left open, on " + uidoc.Document.Title);
                return true;
            }
            catch (Exception error)
            {
                FvWindow.Current = null;
                FvCore.Log("Family Viewer could not start by itself in the pane:\n" + error);
                return false;
            }
        }

        /// <summary>
        /// Build the tool onto the pane or a window. Both run the same body, so moving into the pane is building it again there rather than
        /// two code paths that can drift apart.
        /// </summary>
        private static FvWindow Build(UIApplication uiapp, System.Collections.Generic.Dictionary<string, string> settings, bool usePane, DockablePane pane)
        {
            var view = new FvWindow(uiapp, handler, settings, usePane ? FvDock.Host : null);
            FvWindow.Current = view;
            if (!usePane && pane != null)
            {
                view.OnMoveToPane = () =>
                {
                    settings["open_in"] = "pane";
                    FvCore.SaveSettings(settings);
                    try
                    {
                        view.Window.Close();
                    }
                    catch (Exception)
                    {
                    }
                    Build(uiapp, settings, true, pane);
                    try
                    {
                        pane.Show();
                    }
                    catch (Exception)
                    {
                    }
                };
            }
            view.Show();
            return view;
        }

        /// <summary>Fail loudly: a TaskDialog naming the stage, and the same text on disk.</summary>
        private static void Shout(string stage, string text)
        {
            string where = "%APPDATA%\\RevoBIM\\";
            try
            {
                FvCore.WriteError(stage, text);
                where = FvCore.ErrorPath();
            }
            catch (Exception)
            {
            }
            try
            {
                new TaskDialog("RevoBIM Family Viewer")
                {
                    MainInstruction = "Family Viewer stopped while " + stage + ".",
                    MainContent = text.Length > 1800 ? text.Substring(text.Length - 1800) : text,
                    FooterText = "The same text is in " + where,
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
