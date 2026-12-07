using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using RevoBIM.Tools.Wires;

namespace RevoBIM.Tools.FindInView
{
    /// <summary>What a set of circuits amounts to in one view: per circuit, its elements, its wires drawn there and the tags on either.</summary>
    public sealed class CircuitParts
    {
        public readonly Dictionary<long, List<ElementId>> Members = new Dictionary<long, List<ElementId>>();
        public readonly Dictionary<long, List<ElementId>> Wires = new Dictionary<long, List<ElementId>>();
        public readonly Dictionary<long, List<ElementId>> Tags = new Dictionary<long, List<ElementId>>();

        public int MemberCount { get { return Members.Values.Sum(l => l.Count); } }
        public int WireCount { get { return Wires.Values.Sum(l => l.Count); } }
        public int TagCount { get { return Tags.Values.Sum(l => l.Count); } }

        private HashSet<long> drawnMembers;

        /// <summary>
        /// The member ids the view draws (all of them where Revit could not be asked). Read once and kept:
        /// the in-view check, the isolate and the zoom of one request all ask.
        /// </summary>
        public HashSet<long> DrawnMembers(Document doc, View view)
        {
            if (drawnMembers == null) drawnMembers = FivCircuits.Drawn(doc, view, Members.Values.SelectMany(l => l).ToList());
            return drawnMembers;
        }

        /// <summary>Every id, once.</summary>
        public List<ElementId> All()
        {
            var seen = new HashSet<long>();
            var all = new List<ElementId>();
            foreach (var group in new[] { Members, Wires, Tags })
                foreach (List<ElementId> list in group.Values)
                    foreach (ElementId id in list)
                        if (seen.Add(id.Value)) all.Add(id);
            return all;
        }
    }

    /// <summary>
    /// Circuits as something Find in View can find. A circuit (ElectricalSystem) has no geometry of its own, so
    /// it stands for the elements on it; in the view that opens, those elements, the wires of the circuit drawn
    /// there and the tags on either are isolated with Revit's temporary hide / isolate (nothing permanent).
    /// </summary>
    public static class FivCircuits
    {
        /// <summary>"DB-A / 3  Lighting": panel, circuit number and load name.</summary>
        public static string Label(ElectricalSystem circuit)
        {
            string panel = "", number = "", load = "";
            try { panel = circuit.PanelName ?? ""; } catch (Exception) { }
            try { number = circuit.CircuitNumber ?? ""; } catch (Exception) { }
            try { load = circuit.LoadName ?? ""; } catch (Exception) { }
            string text = panel.Length > 0 ? panel + " / " + number : (number.Length > 0 ? "Circuit " + number : "Circuit " + circuit.Id.Value);
            return load.Length > 0 ? text + "  " + load : text;
        }

        /// <summary>The elements on a circuit (the loads; the panel is not one of them).</summary>
        public static List<Element> Members(ElectricalSystem circuit)
        {
            var found = new List<Element>();
            try
            {
                foreach (Element e in circuit.Elements)
                    if (e != null) found.Add(e);
            }
            catch (Exception)
            {
            }
            return found;
        }

        /// <summary>
        /// Takes the circuits out of a selection and puts the elements on them in their place, so the rest of the
        /// tool (levels, the zoom) works on things that can be drawn. Returns the circuits found.
        /// </summary>
        public static List<ElectricalSystem> Expand(ref List<Element> elements, ref List<ElementId> ids)
        {
            var circuits = new List<ElectricalSystem>();
            if (elements == null || !elements.Any(e => e is ElectricalSystem)) return circuits;
            var seen = new HashSet<long>();
            var outElements = new List<Element>();
            foreach (Element e in elements)
            {
                var circuit = e as ElectricalSystem;
                if (circuit == null)
                {
                    if (seen.Add(e.Id.Value)) outElements.Add(e);
                    continue;
                }
                circuits.Add(circuit);
                foreach (Element member in Members(circuit))
                    if (seen.Add(member.Id.Value)) outElements.Add(member);
            }
            elements = outElements;
            ids = outElements.Select(e => e.Id).ToList();
            FivLog.Write("circuits: " + circuits.Count + " in the selection -> " + outElements.Count + " element(s) [" +
                         string.Join("; ", circuits.Take(12).Select(Label)) + "]");
            return circuits;
        }

        /// <summary>One line per circuit for the selection card: "DB-A / 3  Lighting - Level 01, Level 02 (14 elements)".</summary>
        public static List<string> Describe(Document doc, IEnumerable<ElectricalSystem> circuits)
        {
            var lines = new List<string>();
            foreach (ElectricalSystem circuit in circuits)
            {
                List<Element> members = Members(circuit);
                List<string> levels = FivModel.SelectionLevels(doc, members);
                lines.Add(Label(circuit) + " - " + (levels.Count > 0 ? string.Join(", ", levels) : "no level") +
                          " (" + FivCore.Plural(members.Count, "element") + ")");
            }
            return lines;
        }

        /// <summary>The circuits' elements, the wires of each drawn in the view, and the tags in the view on either. Reads only.</summary>
        public static CircuitParts PartsInView(Document doc, View view, IEnumerable<ElectricalSystem> circuits)
        {
            var parts = new CircuitParts();
            var circuitOf = new Dictionary<long, long>();   // element or wire id -> circuit id (the first circuit that claims it)
            foreach (ElectricalSystem circuit in circuits)
            {
                long key = circuit.Id.Value;
                if (parts.Members.ContainsKey(key)) continue;
                parts.Members[key] = new List<ElementId>();
                parts.Wires[key] = new List<ElementId>();
                parts.Tags[key] = new List<ElementId>();
                foreach (Element member in Members(circuit))
                {
                    parts.Members[key].Add(member.Id);
                    if (!circuitOf.ContainsKey(member.Id.Value)) circuitOf[member.Id.Value] = key;
                }
            }

            // wires are drawn per view: one pass over the view's wires, each asked which circuit it is on
            try
            {
                var cache = new Dictionary<string, object>();
                foreach (Element e in new FilteredElementCollector(doc, view.Id).OfClass(typeof(Wire)))
                {
                    var wire = (Wire)e;
                    ElectricalSystem owner = null;
                    try
                    {
                        owner = WiresModel.WireCircuit(doc, wire, cache);
                    }
                    catch (Exception)
                    {
                    }
                    if (owner == null || !parts.Wires.ContainsKey(owner.Id.Value)) continue;
                    parts.Wires[owner.Id.Value].Add(wire.Id);
                    circuitOf[wire.Id.Value] = owner.Id.Value;
                }
            }
            catch (Exception err)
            {
                FivLog.Write("circuits: wires could not be read in '" + FivModel.SafeViewName(view) + "': " + err.Message);
            }

            // tags of any category, found through what they tag
            try
            {
                foreach (Element e in new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)))
                {
                    var tag = (IndependentTag)e;
                    try
                    {
                        foreach (ElementId hostId in tag.GetTaggedLocalElementIds())
                        {
                            long key;
                            if (!circuitOf.TryGetValue(hostId.Value, out key)) continue;
                            parts.Tags[key].Add(tag.Id);
                            break;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception err)
            {
                FivLog.Write("circuits: tags could not be read in '" + FivModel.SafeViewName(view) + "': " + err.Message);
            }
            return parts;
        }

        /// <summary>How many of these the view actually draws, or -1 where that could not be asked.</summary>
        public static int DrawnCount(Document doc, View view, List<ElementId> ids)
        {
            if (ids.Count == 0) return 0;
            var elements = new List<Element>();
            foreach (ElementId id in ids)
            {
                Element e = doc.GetElement(id);
                if (e != null) elements.Add(e);
            }
            List<ElementId> categoryIds;
            List<string> categoryNames;
            FivModel.CategoriesOf(elements, out categoryIds, out categoryNames);
            HashSet<long> drawn = FivModel.DrawnInView(doc, view, ids, categoryIds);
            return drawn == null ? -1 : drawn.Count;
        }

        /// <summary>The ids of these that the view draws; all of them where that could not be asked.</summary>
        internal static HashSet<long> Drawn(Document doc, View view, List<ElementId> ids)
        {
            var elements = new List<Element>();
            foreach (ElementId id in ids)
            {
                Element e = doc.GetElement(id);
                if (e != null) elements.Add(e);
            }
            List<ElementId> categoryIds;
            List<string> categoryNames;
            FivModel.CategoriesOf(elements, out categoryIds, out categoryNames);
            HashSet<long> drawn = ids.Count == 0 ? new HashSet<long>() : FivModel.DrawnInView(doc, view, ids, categoryIds);
            return drawn ?? new HashSet<long>(ids.Select(i => i.Value));
        }

        /// <summary>
        /// Does the view show every one of these circuits - at least one of its elements drawn there, or one of
        /// its wires? Circuit Manager's Isolate in view isolates straight away where it does. Reads only.
        /// </summary>
        public static bool AllInView(Document doc, View view, List<ElectricalSystem> circuits)
        {
            CircuitParts parts;
            return AllInView(doc, view, circuits, out parts);
        }

        /// <summary>As above, and hands back what it read of the view, so the isolate and the zoom need not read it again.</summary>
        public static bool AllInView(Document doc, View view, List<ElectricalSystem> circuits, out CircuitParts parts)
        {
            parts = null;
            if (view == null || circuits.Count == 0) return false;
            try
            {
                if (!view.CanUseTemporaryVisibilityModes()) return false;
                parts = PartsInView(doc, view, circuits);
                HashSet<long> drawn = parts.DrawnMembers(doc, view);
                foreach (long key in parts.Members.Keys)
                    if (parts.Wires[key].Count == 0 && !parts.Members[key].Any(id => drawn.Contains(id.Value))) return false;
                return true;
            }
            catch (Exception err)
            {
                FivLog.Write("circuits: in-view check failed: " + err.Message);
                return false;
            }
        }

        /// <summary>
        /// Fits the view's window around what it draws of these circuits (their elements there and their
        /// wires). The view must be open. Returns whether it zoomed.
        /// </summary>
        public static bool Zoom(Autodesk.Revit.UI.UIDocument uidoc, View view, List<ElectricalSystem> circuits, CircuitParts parts = null)
        {
            try
            {
                Document doc = uidoc.Document;
                if (parts == null) parts = PartsInView(doc, view, circuits);
                HashSet<long> drawn = parts.DrawnMembers(doc, view);
                var elements = new List<Element>();
                foreach (ElementId id in parts.Members.Values.SelectMany(l => l).Where(i => drawn.Contains(i.Value))
                                              .Concat(parts.Wires.Values.SelectMany(l => l)))
                {
                    Element e = doc.GetElement(id);
                    if (e != null) elements.Add(e);
                }
                if (elements.Count == 0) return false;
                string note;
                bool ok = FivModel.ZoomToElements(uidoc, view, elements, FivCore.LoadSettings(), false, out note);
                FivLog.Write("circuits: zoom to " + elements.Count + " element(s) -> " + ok + (note.Length > 0 ? " (" + note + ")" : ""));
                return ok;
            }
            catch (Exception err)
            {
                FivLog.Write("circuits: zoom failed: " + err.Message);
                return false;
            }
        }

        /// <summary>
        /// Takes Revit's temporary hide / isolate off these views (one transaction). Returns how many views had
        /// it on; problem is "" or what went wrong. A view that has gone, or has no isolate on, is skipped.
        /// </summary>
        public static int Unisolate(Document doc, IEnumerable<long> viewIds, out string problem)
        {
            problem = "";
            var views = new List<View>();
            foreach (long id in viewIds)
            {
                try
                {
                    var view = doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(id)) as View;
                    if (view != null && view.IsTemporaryHideIsolateActive()) views.Add(view);
                }
                catch (Exception)
                {
                }
            }
            if (views.Count == 0) return 0;
            using (var transaction = new Transaction(doc, "RevoBIM - reset temporary isolate"))
            {
                try
                {
                    transaction.Start();
                    foreach (View view in views) view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                    transaction.Commit();
                }
                catch (Exception err)
                {
                    try
                    {
                        if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    problem = "Revit would not reset the temporary isolate: " + err.Message;
                    return 0;
                }
            }
            return views.Count;
        }

        /// <summary>
        /// Isolates the circuits in the view with Revit's temporary hide / isolate: their elements, their wires
        /// drawn there and the tags on either. One transaction; nothing is isolated where the view draws none of
        /// it (that would leave an empty view). Returns whether it isolated, and says what happened.
        /// </summary>
        public static bool Isolate(Document doc, View view, List<ElectricalSystem> circuits, out string summary, CircuitParts parts = null)
        {
            string viewName = FivModel.SafeViewName(view);
            string what = circuits.Count == 1 ? "circuit " + Label(circuits[0]) : circuits.Count + " circuits";
            // parts: what a caller has already read of this view for these circuits
            if (parts == null) parts = PartsInView(doc, view, circuits);
            int drawn = parts.DrawnMembers(doc, view).Count;
            FivLog.Write("isolate: view '" + viewName + "', " + circuits.Count + " circuit(s), members " + parts.MemberCount +
                         " (drawn " + drawn + "), wires " + parts.WireCount + ", tags " + parts.TagCount);

            if (drawn == 0 && parts.WireCount == 0)
            {
                summary = "Nothing on " + what + " is drawn in \"" + viewName + "\", so nothing was isolated. " +
                          "Pick a plan on one of the circuit's levels.";
                FivLog.Write("isolate: nothing drawn -> skipped");
                return false;
            }
            bool allowed = true;
            try
            {
                allowed = view.CanUseTemporaryVisibilityModes();
            }
            catch (Exception)
            {
            }
            if (!allowed)
            {
                summary = "\"" + viewName + "\" does not take Revit's temporary hide / isolate, so " + what + " was not isolated.";
                FivLog.Write("isolate: view refuses temporary visibility modes");
                return false;
            }

            List<ElementId> ids = parts.All();
            using (var transaction = new Transaction(doc, "RevoBIM Find in View - isolate circuit"))
            {
                try
                {
                    transaction.Start();
                    // an isolate already on would be narrowed further; start from the whole view
                    if (view.IsTemporaryHideIsolateActive()) view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                    view.IsolateElementsTemporary(ids);
                    transaction.Commit();
                }
                catch (Exception err)
                {
                    try
                    {
                        if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    summary = "Revit would not isolate " + what + " in \"" + viewName + "\": " + err.Message;
                    FivLog.Write("isolate: failed: " + err);
                    return false;
                }
            }

            string elementsText = drawn >= 0 && drawn < parts.MemberCount
                ? drawn + " of " + FivCore.Plural(parts.MemberCount, "element") + " drawn here"
                : FivCore.Plural(parts.MemberCount, "element");
            summary = "Isolated " + what + " in \"" + viewName + "\": " + elementsText + ", " + FivCore.Plural(parts.WireCount, "wire") +
                      ", " + FivCore.Plural(parts.TagCount, "tag") + ". Revit's Temporary Hide/Isolate > Reset (HR) brings the rest back.";
            FivLog.Write("isolate: done, " + ids.Count + " id(s)");
            return true;
        }
    }
}
