using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using RevoBIM.Tools.FindInView;

namespace RevoBIM.Tools.CircuitManager
{
    /// <summary>What a Colourise run did, for the status line, the debug log and the swatches in the table.</summary>
    public sealed class ColourResult
    {
        public string ViewName = "";
        public string Problem;   // set where nothing was coloured
        public readonly Dictionary<long, string> Hex = new Dictionary<long, string>();   // circuit id -> "#RRGGBB"
        public int Elements, Drawn, Wires, Tags;
        public readonly Dictionary<long, int> WiresOf = new Dictionary<long, int>();   // circuit id -> wires drawn in the view
        public readonly Dictionary<long, int> TagsOf = new Dictionary<long, int>();    // circuit id -> tags in the view
    }

    /// <summary>
    /// Colourise selected circuits in the active view: each circuit gets its own colour on its elements, its
    /// wires and the tags on either, as per-element graphic overrides in that view. What each element looked
    /// like before is remembered, so Clear colours puts the view back exactly; a new Colourise in the same view
    /// puts the last one back first. Each run is one transaction, so one Ctrl+Z in Revit undoes it too.
    /// (Revit's temporary view properties mode was not used: the API can only enter it through a view template,
    /// so it is unavailable on a view without one.)
    /// </summary>
    public static class CmColour
    {
        // strong, well separated colours that read on a white and on a dark canvas
        private static readonly byte[][] Palette =
        {
            new byte[] { 230, 25, 75 }, new byte[] { 0, 130, 200 }, new byte[] { 60, 180, 75 }, new byte[] { 245, 130, 48 },
            new byte[] { 145, 30, 180 }, new byte[] { 0, 170, 190 }, new byte[] { 240, 50, 230 }, new byte[] { 128, 150, 0 },
            new byte[] { 154, 99, 36 }, new byte[] { 0, 128, 128 }, new byte[] { 128, 0, 0 }, new byte[] { 70, 70, 220 },
        };

        /// <summary>The colour for the n-th circuit: the palette first, then hues stepped by the golden angle so they keep apart.</summary>
        public static byte[] ColourFor(int index)
        {
            if (index < Palette.Length) return Palette[index];
            double hue = (index * 137.508) % 360.0;
            double s = 0.85, v = index % 2 == 0 ? 0.85 : 0.6;
            double c = v * s, x = c * (1 - Math.Abs(hue / 60.0 % 2 - 1)), m = v - c;
            double r, g, b;
            if (hue < 60) { r = c; g = x; b = 0; }
            else if (hue < 120) { r = x; g = c; b = 0; }
            else if (hue < 180) { r = 0; g = c; b = x; }
            else if (hue < 240) { r = 0; g = x; b = c; }
            else if (hue < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return new[] { (byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255) };
        }

        public static string Hex(byte[] rgb)
        {
            return "#" + rgb[0].ToString("X2", CultureInfo.InvariantCulture) + rgb[1].ToString("X2", CultureInfo.InvariantCulture) +
                   rgb[2].ToString("X2", CultureInfo.InvariantCulture);
        }

        private static ElementId SolidFill(Document doc)
        {
            try
            {
                foreach (FillPatternElement f in new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>())
                {
                    FillPattern p = f.GetFillPattern();
                    if (p != null && p.IsSolidFill) return f.Id;
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static OverrideGraphicSettings Settings(byte[] rgb, ElementId solid, bool fill)
        {
            var colour = new Color(rgb[0], rgb[1], rgb[2]);
            var o = new OverrideGraphicSettings();
            o.SetProjectionLineColor(colour);
            o.SetCutLineColor(colour);
            if (fill && solid != null)
            {
                o.SetSurfaceForegroundPatternId(solid);
                o.SetSurfaceForegroundPatternColor(colour);
                o.SetCutForegroundPatternId(solid);
                o.SetCutForegroundPatternColor(colour);
            }
            return o;
        }

        /// <summary>Puts back what Colourise changed in one view. Call inside a transaction. Returns how many elements were put back.</summary>
        private static int RestoreView(Document doc, View view, Dictionary<long, OverrideGraphicSettings> before)
        {
            int n = 0;
            foreach (var entry in before)
            {
                try
                {
                    ElementId id = RevoBIM.Helpers.RevitCompat.Id(entry.Key);
                    if (doc.GetElement(id) == null) continue;
                    view.SetElementOverrides(id, entry.Value ?? new OverrideGraphicSettings());
                    n++;
                }
                catch (Exception)
                {
                }
            }
            return n;
        }

        /// <summary>
        /// Colours the circuits in the view. memory is {view id: {element id: its overrides before the tool touched it}},
        /// kept by the window; this view's entry is put back first and then rebuilt for this run.
        /// </summary>
        public static ColourResult Apply(Document doc, View view, List<ElectricalSystem> circuits,
                                         Dictionary<long, Dictionary<long, OverrideGraphicSettings>> memory, Action<string> log,
                                         string transactionName = "Circuit Manager - colourise circuits")
        {
            var result = new ColourResult { ViewName = FivModel.SafeViewName(view) };
            bool allowed = true;
            try
            {
                allowed = view.AreGraphicsOverridesAllowed();
            }
            catch (Exception)
            {
            }
            if (!allowed)
            {
                result.Problem = "\"" + result.ViewName + "\" does not take graphic overrides. Open a plan, section or 3D view and try again.";
                return result;
            }

            CircuitParts parts = FivCircuits.PartsInView(doc, view, circuits);
            List<ElementId> memberIds = parts.Members.Values.SelectMany(l => l).ToList();
            result.Elements = parts.MemberCount;
            result.Wires = parts.WireCount;
            result.Tags = parts.TagCount;
            result.Drawn = FivCircuits.DrawnCount(doc, view, memberIds);
            if (log != null)
                log("colour: view '" + result.ViewName + "' (" + view.Id.Value + "), " + circuits.Count + " circuit(s), members " +
                    result.Elements + " (drawn " + result.Drawn + "), wires " + result.Wires + ", tags " + result.Tags);
            if (result.Drawn == 0 && result.Wires == 0)
            {
                result.Problem = "Nothing on the selected circuit" + (circuits.Count == 1 ? "" : "s") + " is drawn in \"" + result.ViewName +
                                 "\", so nothing was coloured. Open a view that shows them (Isolate in view finds one).";
                return result;
            }

            // a view somebody else has is reported by name rather than failing mid write
            try
            {
                WorksharingUtils.CheckoutElements(doc, new List<ElementId> { view.Id });
            }
            catch (Exception)
            {
            }

            ElementId solid = SolidFill(doc);
            long viewKey = view.Id.Value;
            using (var t = new Transaction(doc, transactionName))
            {
                try
                {
                    t.Start();
                    Dictionary<long, OverrideGraphicSettings> before;
                    if (memory.TryGetValue(viewKey, out before)) RestoreView(doc, view, before);
                    before = new Dictionary<long, OverrideGraphicSettings>();
                    int index = 0;
                    foreach (ElectricalSystem circuit in circuits)
                    {
                        long key = circuit.Id.Value;
                        if (result.Hex.ContainsKey(key) || !parts.Members.ContainsKey(key)) continue;
                        byte[] rgb = ColourFor(index++);
                        result.Hex[key] = Hex(rgb);
                        result.WiresOf[key] = parts.Wires[key].Count;
                        result.TagsOf[key] = parts.Tags[key].Count;
                        OverrideGraphicSettings filled = Settings(rgb, solid, true);
                        OverrideGraphicSettings lines = Settings(rgb, solid, false);
                        foreach (ElementId id in parts.Members[key]) Paint(view, id, filled, before);
                        foreach (ElementId id in parts.Wires[key]) Paint(view, id, lines, before);
                        foreach (ElementId id in parts.Tags[key]) Paint(view, id, lines, before);
                        if (log != null)
                            log("colour: " + FivCircuits.Label(circuit) + " -> " + result.Hex[key] + " (" + parts.Members[key].Count + " el, " +
                                parts.Wires[key].Count + " wires, " + parts.Tags[key].Count + " tags)");
                    }
                    if (t.Commit() != TransactionStatus.Committed)
                    {
                        result.Problem = "Revit rolled the colour change back.";
                        result.Hex.Clear();
                        return result;
                    }
                    memory[viewKey] = before;
                }
                catch (Exception err)
                {
                    try
                    {
                        if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    result.Problem = "Revit would not colour the view: " + err.Message;
                    result.Hex.Clear();
                    if (log != null) log("colour: failed: " + err);
                }
            }
            return result;
        }

        private static void Paint(View view, ElementId id, OverrideGraphicSettings settings, Dictionary<long, OverrideGraphicSettings> before)
        {
            try
            {
                // an element on two selected circuits keeps the first colour, and its true "before"
                if (before.ContainsKey(id.Value)) return;
                OverrideGraphicSettings was = view.GetElementOverrides(id);
                view.SetElementOverrides(id, settings);
                before[id.Value] = was;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Puts every coloured view back as it was (one transaction) and empties the memory. Returns "" or what went wrong.</summary>
        public static string Clear(Document doc, Dictionary<long, Dictionary<long, OverrideGraphicSettings>> memory, Action<string> log,
                                   out int views, out int elements, string transactionName = "Circuit Manager - clear circuit colours")
        {
            views = 0;
            elements = 0;
            if (memory.Count == 0) return "";
            using (var t = new Transaction(doc, transactionName))
            {
                try
                {
                    t.Start();
                    foreach (var entry in memory)
                    {
                        var view = doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(entry.Key)) as View;
                        if (view == null) continue;   // the view was deleted: nothing left to put back
                        try
                        {
                            WorksharingUtils.CheckoutElements(doc, new List<ElementId> { view.Id });
                        }
                        catch (Exception)
                        {
                        }
                        elements += RestoreView(doc, view, entry.Value);
                        views++;
                    }
                    if (t.Commit() != TransactionStatus.Committed) return "Revit rolled the change back - the colours are still on.";
                }
                catch (Exception err)
                {
                    try
                    {
                        if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    if (log != null) log("colour: clear failed: " + err);
                    return "Revit would not clear the colours: " + err.Message;
                }
            }
            memory.Clear();
            if (log != null) log("colour: cleared " + elements + " element(s) in " + views + " view(s)");
            return "";
        }
    }
}
