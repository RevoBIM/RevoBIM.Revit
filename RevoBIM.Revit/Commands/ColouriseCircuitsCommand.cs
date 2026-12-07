using System;
using System.Collections.Generic;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.ColouriseCircuits;
using RevoBIM.UI.ColouriseCircuits;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Colourise Circuits in View: gives every circuit with something in the active view its own temporary
    /// colour there (elements, wires and tags) and opens a small window listing each circuit with its colour,
    /// level, element count (red over 20) and wires. Clicking circuits in the list isolates them in the view;
    /// Unisolate shows the view again; Done - reset view puts the view back exactly and closes. New in the C#
    /// add-in (not in pyRevit). Code in Tools\ColouriseCircuits\, window in UI\ColouriseCircuits\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ColouriseCircuitsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "starting up";
            try
            {
                UIApplication uiapp = data.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null)
                {
                    Tell("No document is open.");
                    return Result.Failed;
                }
                Document doc = uidoc.Document;

                // pressed again with the window open: put that view back and start afresh on the view now active
                stage = "closing the window already open";
                CcWindow existing = CcWindow.Current;
                if (existing != null)
                {
                    existing.ResetAndCloseNow();
                    CcWindow.Current = null;
                }

                CcLog.Begin(uiapp.Application.VersionName + " " + uiapp.Application.VersionBuild, doc.Title);
                stage = "reading the active view";
                View view = uidoc.ActiveView;
                if (view == null)
                {
                    Tell("There is no active view to colour.");
                    return Result.Cancelled;
                }

                stage = "colouring the circuits";
                var memory = new Dictionary<long, Dictionary<long, OverrideGraphicSettings>>();
                CcStart start = CcModel.Start(doc, view, memory);
                if (start.Problem != null)
                {
                    CcLog.Write("start: " + start.Problem);
                    Tell(start.Problem);
                    return Result.Cancelled;
                }
                try
                {
                    uidoc.RefreshActiveView();
                }
                catch (Exception)
                {
                }

                stage = "opening the window";
                try
                {
                    var window = new CcWindow(uiapp, doc, start, memory);
                    CcWindow.Current = window;
                    window.Show();
                }
                catch (Exception)
                {
                    // no window to reset the view from: put it back now
                    CcModel.Reset(doc, start.ViewId, memory);
                    CcWindow.Current = null;
                    throw;
                }
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                CcLog.Write("error at stage '" + stage + "': " + err);
                Tell("Colourise Circuits in View failed while " + stage + ".\n\n" + err.Message);
                return Result.Failed;
            }
        }

        private static void Tell(string text)
        {
            try
            {
                new TaskDialog("RevoBIM Colourise Circuits in View")
                {
                    MainInstruction = "Colourise Circuits in View",
                    MainContent = text,
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
