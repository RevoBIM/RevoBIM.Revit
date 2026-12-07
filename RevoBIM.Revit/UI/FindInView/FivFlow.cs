using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FindInView;

namespace RevoBIM.UI.FindInView
{
    /// <summary>
    /// The second half of a Find in View run - the view list, the window, opening the chosen view, the zoom
    /// and, for circuits, the isolate - in one place, because two things start it: the ribbon button
    /// (FindInViewCommand) and Circuit Manager's Isolate in view. Must run in Revit's API context.
    /// </summary>
    internal static class FivFlow
    {
        public sealed class Outcome
        {
            public bool Cancelled;
            public string Summary = "";   // what happened, for a status line; "" where there is nothing to say
            public long IsolatedViewId;   // the view a circuit was isolated in, or 0
        }

        /// <summary>
        /// Shows the window for this selection and acts on the view picked. circuits (may be empty) are isolated
        /// in that view with their wires and tags. stage is kept current so a failure can name where it was.
        /// </summary>
        public static Outcome PickAndShow(UIApplication uiapp, UIDocument uidoc, Dictionary<string, string> settings, string palette,
                                          List<Element> selected, List<ElementId> selectedIds, List<ElementId> categoryIds,
                                          List<string> categoryNames, List<ElectricalSystem> circuits, long? hostViewId, ref string stage)
        {
            Document doc = uidoc.Document;
            var outcome = new Outcome();

            stage = "reading the views";
            List<ViewRow> rows = FivModel.ReadViews(doc);
            FivLog.Write("views: " + rows.Count + " listable");
            if (rows.Count == 0)
            {
                FivUi.Message("This project has no views the tool can open and zoom.\n\n" +
                              "Drafting views, legends, schedules and sheets are left out because they cannot show model elements.",
                              palette, uiapp);
                outcome.Cancelled = true;
                return outcome;
            }

            stage = "showing the window";
            List<FivCore.WinRect> rects = FivModel.ReadWindowRects(uidoc);
            bool alreadyTiled = FivCore.LooksTiled(rects);
            var window = new FivWindow(uidoc, uiapp, settings, rows, selected, selectedIds, categoryIds, categoryNames,
                                       alreadyTiled, rects.Select(r => r.ViewId), circuits);
            ViewRow chosen = window.Show();
            if (chosen == null)
            {
                FivLog.Write("window: closed without a view");
                outcome.Cancelled = true;
                return outcome;
            }

            // the selection can have been changed from inside the window, by id, so the zoom has to use
            // what the window ended up with rather than what it opened with
            // The window is closed by now: the active view cannot be changed while a modal dialog is open.
            stage = "opening the view";
            settings = FivCore.LoadSettings();
            string note;
            bool ok = FivModel.ActivateAndZoom(uidoc, chosen.View, window.Elements, window.ElementIds, settings, uiapp,
                                               hostViewId, window.CategoryIds, out note);
            FivLog.Write("result: ok " + ok + (note.Length > 0 ? ", note: " + note.Replace("\n", " / ") : ""));

            var notes = new List<string>();
            if (note.Length > 0) notes.Add(note);
            if (ok && window.Circuits.Count > 0)
            {
                stage = "isolating the circuit";
                string summary;
                bool isolated = FivCircuits.Isolate(doc, chosen.View, window.Circuits, out summary);
                outcome.Summary = summary;
                // a circuit that was not isolated needs saying; one that was is plain to see
                if (!isolated) notes.Add(summary);
                else outcome.IsolatedViewId = chosen.ViewId.Value;
                try
                {
                    uidoc.RefreshActiveView();
                }
                catch (Exception)
                {
                }
            }
            // report only when there is something that needs a look
            if (!ok || notes.Count > 0) FivUi.Message(string.Join("\n\n", notes), palette, uiapp);
            return outcome;
        }

        /// <summary>
        /// Find in View for circuits, started from another tool: the window opens on the circuits' elements, says
        /// which levels each circuit is on, and isolates them in the view picked. Returns the outcome; throws
        /// with a plain message where it cannot start.
        /// </summary>
        public static Outcome RunCircuits(UIApplication uiapp, Document doc, IEnumerable<ElementId> circuitIds)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null || uidoc.Document == null || !uidoc.Document.Equals(doc))
                throw new InvalidOperationException("Switch Revit back to the project these circuits are in, then try again.");
            FivLog.Begin(uiapp.Application.VersionName + " " + uiapp.Application.VersionBuild, doc.Title);
            Dictionary<string, string> settings = FivCore.LoadSettings();
            string palette = FivUi.PaletteFor(settings);

            var selected = new List<Element>();
            foreach (ElementId id in circuitIds)
            {
                var circuit = doc.GetElement(id) as ElectricalSystem;
                if (circuit != null) selected.Add(circuit);
            }
            FivLog.Write("circuits: started from Circuit Manager with " + selected.Count + " circuit(s)");
            if (selected.Count == 0) throw new InvalidOperationException("Those circuits are no longer in the model. Press Refresh.");
            List<ElementId> selectedIds = selected.Select(e => e.Id).ToList();
            List<ElectricalSystem> circuits = FivCircuits.Expand(ref selected, ref selectedIds);
            if (selected.Count == 0)
                throw new InvalidOperationException("The selected circuit" + (circuits.Count == 1 ? " has" : "s have") + " no elements on " +
                                                    (circuits.Count == 1 ? "it" : "them") + ", so there is nothing to find in a view.");
            List<ElementId> categoryIds;
            List<string> categoryNames;
            FivModel.CategoriesOf(selected, out categoryIds, out categoryNames);

            long? hostViewId = null;
            try
            {
                hostViewId = doc.ActiveView.Id.Value;
            }
            catch (Exception)
            {
            }
            string stage = "starting";
            try
            {
                return PickAndShow(uiapp, uidoc, settings, palette, selected, selectedIds, categoryIds, categoryNames, circuits, hostViewId, ref stage);
            }
            catch (Exception err)
            {
                FivLog.Write("error at stage '" + stage + "': " + err);
                throw new InvalidOperationException("Find in View failed while " + stage + ": " + err.Message, err);
            }
        }
    }
}
