using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

using Wire = Autodesk.Revit.DB.Electrical.Wire;

namespace RevoBIM.Tools.Wires
{
    /// <summary>
    /// Selection on New Circuit: takes the selected fittings off the circuit they are on, deletes their wires (and any wire selected with them), and leaves the
    /// fittings selected so Power can put them straight onto a new circuit. A circuit left with nothing on it is deleted rather than left empty.
    /// </summary>
    public static class CircuitRelease
    {
        private sealed class OnCircuitFilter : ISelectionFilter
        {
            public bool AllowElement(Element element)
            {
                return element is FamilyInstance && WiresModel.ElementCircuits(element).Count > 0;
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                return false;
            }
        }

        public static Report Run(UIApplication uiapp, Dictionary<string, string> settings)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            var report = new Report("Selection on New Circuit");

            var fittings = new List<Element>();
            var pickedWires = new List<Wire>();
            var seen = new HashSet<long>();
            int circuitsInSelection = 0;
            try
            {
                foreach (ElementId id in uidoc.Selection.GetElementIds())
                {
                    Element element = doc.GetElement(id);
                    if (element == null || !seen.Add(element.Id.Value)) continue;
                    var wire = element as Wire;
                    if (wire != null)
                    {
                        pickedWires.Add(wire);
                        continue;
                    }
                    if (element is ElectricalSystem)
                    {
                        circuitsInSelection++;
                        continue;
                    }
                    if (WiresModel.ElementCircuits(element).Count > 0) fittings.Add(element);
                }
            }
            catch (Exception)
            {
            }
            if (fittings.Count == 0 && pickedWires.Count == 0 && circuitsInSelection == 0)
            {
                try
                {
                    IList<Reference> picked = uidoc.Selection.PickObjects(ObjectType.Element, new OnCircuitFilter(),
                                                                          "Select the fittings to take off their circuit, then Finish");
                    foreach (Reference reference in picked)
                    {
                        Element element = doc.GetElement(reference.ElementId);
                        if (element != null && seen.Add(element.Id.Value)) fittings.Add(element);
                    }
                }
                catch (Exception)
                {
                    return null;
                }
            }
            if (circuitsInSelection > 0)
                report.InfoLine(circuitsInSelection + " circuit(s) in the selection were ignored - select the fittings to take off, not the circuit.");
            if (fittings.Count == 0)
            {
                report.SkipLine("Nothing selected is a fitting on a circuit. Select the lights or fixtures to take off their circuit and run again.");
                return report;
            }

            // circuit -> the selected fittings on it (a panel is never taken off the circuits it feeds)
            var byCircuit = new Dictionary<long, KeyValuePair<ElectricalSystem, List<Element>>>();
            foreach (Element fitting in fittings)
            {
                foreach (ElectricalSystem circuit in WiresModel.ElementCircuits(fitting))
                {
                    try
                    {
                        FamilyInstance board = circuit.BaseEquipment;
                        if (board != null && board.Id == fitting.Id) continue;
                    }
                    catch (Exception)
                    {
                    }
                    KeyValuePair<ElectricalSystem, List<Element>> entry;
                    if (!byCircuit.TryGetValue(circuit.Id.Value, out entry))
                    {
                        entry = new KeyValuePair<ElectricalSystem, List<Element>>(circuit, new List<Element>());
                        byCircuit[circuit.Id.Value] = entry;
                    }
                    entry.Value.Add(fitting);
                }
            }
            if (byCircuit.Count == 0)
            {
                report.SkipLine("The selection is only the panel the circuits start from. Select the fittings to take off.");
                return report;
            }

            // the wires to go: every wire joined to a fitting being taken off, and every wire selected with them
            var wireIds = new Dictionary<long, ElementId>();
            foreach (Wire wire in pickedWires) wireIds[wire.Id.Value] = wire.Id;
            foreach (Element fitting in fittings)
                foreach (Connector connector in WiresModel.ElectricalConnectors(fitting))
                    foreach (Element owner in WiresModel.ConnectedOwners(connector))
                        if (WiresModel.IsWire(owner)) wireIds[owner.Id.Value] = owner.Id;

            var released = new List<ElementId>();
            var changed = new List<ElectricalSystem>();
            int wiresDeleted = 0, circuitsDeleted = 0;
            using (var transaction = new Transaction(doc, "RevoBIM Selection on New Circuit"))
            {
                WiresModel.ApplyFailureHandler(transaction);
                transaction.Start();
                try
                {
                    // wires first: a wire still joined to a fitting is what Revit holds the fitting on the circuit by
                    foreach (ElementId id in wireIds.Values)
                    {
                        try
                        {
                            if (doc.GetElement(id) == null) continue;
                            doc.Delete(id);
                            wiresDeleted++;
                        }
                        catch (Exception error)
                        {
                            report.NoteLine("A wire (id " + id.Value + ") could not be deleted: " + error.Message);
                        }
                    }
                    foreach (var entry in byCircuit.Values.OrderBy(e => WiresModel.CircuitLabel(e.Key), StringComparer.Ordinal))
                    {
                        ElectricalSystem circuit = entry.Key;
                        string label = WiresModel.CircuitLabel(circuit);
                        if (!circuit.IsValidObject)
                        {
                            foreach (Element fitting in entry.Value) released.Add(fitting.Id);
                            continue;
                        }
                        var wanted = new HashSet<long>(entry.Value.Select(f => f.Id.Value));
                        int members = 0;
                        try
                        {
                            foreach (Element member in circuit.Elements) members++;
                        }
                        catch (Exception)
                        {
                        }
                        try
                        {
                            if (members > 0 && members <= wanted.Count)
                            {
                                // every member is going: a circuit cannot be left empty, so it is deleted and the fittings come off with it
                                doc.Delete(circuit.Id);
                                circuitsDeleted++;
                                report.InfoLine(label + ": every fitting on it was selected, so the circuit itself was deleted.");
                            }
                            else
                            {
                                var set = new ElementSet();
                                foreach (Element fitting in entry.Value) set.Insert(fitting);
                                circuit.RemoveFromCircuit(set);
                                changed.Add(circuit);
                                report.InfoLine(label + ": " + entry.Value.Count + " fitting(s) taken off, " + (members - entry.Value.Count) + " left on it.");
                            }
                            foreach (Element fitting in entry.Value) released.Add(fitting.Id);
                        }
                        catch (Exception error)
                        {
                            report.SkipLine(label + ": Revit would not take the fitting(s) off - " + error.Message);
                        }
                    }
                    CircuitWorkset.Assign(doc, settings, changed, report);
                    transaction.Commit();
                }
                catch (Exception error)
                {
                    try { transaction.RollBack(); } catch (Exception) { }
                    report.SkipLine("The run was rolled back: " + error.Message);
                    return report;
                }
            }

            List<ElementId> keep = released.GroupBy(i => i.Value).Select(g => g.First()).Where(i => doc.GetElement(i) != null).ToList();
            try
            {
                uidoc.Selection.SetElementIds(keep);
            }
            catch (Exception)
            {
            }
            report.OkLine(keep.Count + " fitting(s) taken off " + byCircuit.Count + " circuit(s)" + (wiresDeleted > 0 ? ", " + wiresDeleted + " wire(s) deleted" : "") +
                          (circuitsDeleted > 0 ? ", " + circuitsDeleted + " empty circuit(s) deleted" : "") +
                          ". They are still selected: press Power to put them on a new circuit, then Auto Wire.");
            if (changed.Count > 0 && wiresDeleted > 0)
                report.InfoLine("The circuit(s) they came off may now have a gap in their wiring: " + string.Join(", ", changed.Select(WiresModel.CircuitLabel)) +
                                ". Re-Route Wires redraws one.");
            return report;
        }
    }
}
