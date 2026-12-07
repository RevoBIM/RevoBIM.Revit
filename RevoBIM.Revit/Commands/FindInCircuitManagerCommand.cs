using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using RevoBIM.Tools.CircuitManager;
using RevoBIM.Tools.Wires;
using RevoBIM.UI.CircuitManager;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Find in Circuit Manager: with a lighting fixture, an electrical fixture, a wire or a circuit selected,
    /// opens Circuit Manager (or brings the open one forward) and takes its table to the circuit(s) the
    /// selection is on: rows selected, panel group opened, scrolled into view. New in the C# add-in (not in
    /// pyRevit). The button is on the Modify tab's "Electrical Wire" panel, which shows for those selections.
    /// Reads only; the window is Circuit Manager's own.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FindInCircuitManagerCommand : IExternalCommand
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

                stage = "reading the selection";
                int picked = uidoc.Selection.GetElementIds().Count;
                // the same reading the Wires tools use: a wire through its circuit, a circuit as itself, a fixture through its connectors
                List<ElectricalSystem> circuits = CircuitRuns.SelectedCircuits(uidoc);
                CmSettings.Log("find-in-cm: " + picked + " selected -> " + circuits.Count + " circuit(s)");
                if (circuits.Count == 0)
                {
                    Tell(picked == 0
                        ? "Select a lighting fixture, an electrical fixture, a wire or a circuit first."
                        : "Nothing in the selection is on a circuit, so there is no circuit to find.");
                    return Result.Cancelled;
                }
                List<long> ids = circuits.Select(c => c.Id.Value).ToList();

                stage = "opening Circuit Manager";
                CmWindow window = CmWindow.Current;
                if (window != null)
                {
                    bool usable = false;
                    try
                    {
                        usable = window.IsFor(doc);
                        if (usable)
                        {
                            if (window.Drawer.Parked) window.Drawer.Expand();
                            window.Win.Activate();
                        }
                    }
                    catch (Exception)
                    {
                        usable = false;
                    }
                    if (!usable)
                    {
                        // open on another project (or gone): close it and open here
                        try { window.Win.Close(); } catch (Exception) { }
                        // a close that was refused (staged changes kept) leaves the window where it is
                        if (CmWindow.Current != null)
                        {
                            Tell("Circuit Manager is open on another project with changes not applied. Apply or close it there first.");
                            return Result.Cancelled;
                        }
                        window = null;
                    }
                }
                if (window == null)
                {
                    CmSettings.Log("open: Revit " + uiapp.Application.VersionName + " " + uiapp.Application.VersionBuild + ", " + doc.Title +
                                   " (from Find in Circuit Manager)");
                    window = new CmWindow(uiapp);
                    CmWindow.Current = window;
                    window.Show();
                }

                stage = "going to the circuit";
                window.GoTo(ids);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                CmSettings.Log("find-in-cm: error at stage '" + stage + "': " + err);
                Tell("Find in Circuit Manager failed while " + stage + ".\n\n" + err.Message);
                return Result.Failed;
            }
        }

        private static void Tell(string text)
        {
            try
            {
                new TaskDialog("RevoBIM Find in Circuit Manager")
                {
                    MainInstruction = "Find in Circuit Manager",
                    MainContent = text,
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
