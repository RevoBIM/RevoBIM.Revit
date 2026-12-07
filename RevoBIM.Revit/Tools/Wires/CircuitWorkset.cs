using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;

namespace RevoBIM.Tools.Wires
{
    /// <summary>
    /// The "circuit_workset" setting: every circuit a wiring tool draws or changes is moved onto that workset. Blank, or a model that is not workshared, and
    /// circuits stay where they are. Must be called inside an open transaction.
    /// </summary>
    public static class CircuitWorkset
    {
        /// <summary>The user worksets of a workshared model, by name. Empty for a model that is not workshared.</summary>
        public static List<string> WorksetNames(Document doc)
        {
            var names = new List<string>();
            if (doc == null) return names;
            try
            {
                if (!doc.IsWorkshared) return names;
                foreach (Workset workset in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
                    if (!string.IsNullOrEmpty(workset.Name)) names.Add(workset.Name);
            }
            catch (Exception)
            {
            }
            return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static Workset Find(Document doc, string name)
        {
            if (doc == null || string.IsNullOrWhiteSpace(name)) return null;
            try
            {
                if (!doc.IsWorkshared) return null;
                foreach (Workset workset in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
                    if (string.Equals(workset.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) return workset;
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>
        /// Moves the circuits onto the chosen workset. report may be null (a reshuffle says nothing twice). before, when given, collects each circuit's
        /// workset as it was before its first move, so a run undone by hand can put it back.
        /// </summary>
        public static int Assign(Document doc, Dictionary<string, string> settings, IEnumerable<ElectricalSystem> circuits, Report report,
                                 Dictionary<long, int> before = null)
        {
            string name = WiresSettings.Get(settings, "circuit_workset", "").Trim();
            if (name.Length == 0 || doc == null) return 0;
            bool workshared = false;
            try { workshared = doc.IsWorkshared; } catch (Exception) { }
            if (!workshared)
            {
                if (report != null) report.InfoLine("Circuit workset \"" + name + "\" is set, but this model is not workshared, so circuits stay where they are.");
                return 0;
            }
            Workset workset = Find(doc, name);
            if (workset == null)
            {
                if (report != null)
                    report.NoteLine("Circuit workset \"" + name + "\" is not in this project, so circuits were left on their own worksets. Pick another in Wire Settings.");
                return 0;
            }
            int target = workset.Id.IntegerValue;
            int moved = 0, already = 0;
            var owned = new List<string>();
            var refused = new List<string>();
            var seen = new HashSet<long>();
            foreach (ElectricalSystem circuit in circuits ?? Enumerable.Empty<ElectricalSystem>())
            {
                if (circuit == null) continue;
                try
                {
                    if (!circuit.IsValidObject || !seen.Add(circuit.Id.Value)) continue;
                }
                catch (Exception)
                {
                    continue;
                }
                string label = WiresModel.CircuitLabel(circuit);
                try
                {
                    Parameter parameter = circuit.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                    if (parameter == null || parameter.IsReadOnly)
                    {
                        refused.Add(label);
                        continue;
                    }
                    int was = parameter.AsInteger();
                    if (was == target)
                    {
                        already++;
                        continue;
                    }
                    try
                    {
                        if (WorksharingUtils.GetCheckoutStatus(doc, circuit.Id) == CheckoutStatus.OwnedByOtherUser)
                        {
                            owned.Add(label);
                            continue;
                        }
                    }
                    catch (Exception)
                    {
                    }
                    if (parameter.Set(target))
                    {
                        if (before != null && !before.ContainsKey(circuit.Id.Value)) before[circuit.Id.Value] = was;
                        moved++;
                    }
                    else refused.Add(label);
                }
                catch (Exception)
                {
                    refused.Add(label);
                }
            }
            if (report != null)
            {
                if (moved > 0) report.InfoLine("workset: " + moved + " circuit(s) moved to \"" + workset.Name + "\"" + (already > 0 ? ", " + already + " already on it" : "") + ".");
                else if (already > 0) report.InfoLine("workset: " + already + " circuit(s) already on \"" + workset.Name + "\".");
                if (owned.Count > 0)
                    report.NoteLine("Circuit(s) " + string.Join(", ", owned) + " are borrowed by someone else, so they were left off workset \"" + workset.Name + "\".");
                if (refused.Count > 0)
                    report.NoteLine("Revit would not move circuit(s) " + string.Join(", ", refused) + " to workset \"" + workset.Name + "\".");
            }
            return moved;
        }

        /// <summary>Puts circuits back on the worksets Assign recorded. Inside an open transaction.</summary>
        public static void Restore(Document doc, Dictionary<long, int> before)
        {
            if (doc == null || before == null) return;
            foreach (var pair in before)
            {
                try
                {
                    Element circuit = doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(pair.Key));
                    Parameter parameter = circuit == null ? null : circuit.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                    if (parameter != null && !parameter.IsReadOnly) parameter.Set(pair.Value);
                }
                catch (Exception)
                {
                }
            }
            before.Clear();
        }
    }
}
