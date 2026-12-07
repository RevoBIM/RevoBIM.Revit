using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using RevoBIM.Tools.CircuitManager;
using RevoBIM.Tools.FindInView;
using RevoBIM.Tools.Wires;

namespace RevoBIM.Tools.ColouriseCircuits
{
    /// <summary>One circuit in the summary window. Properties, because the list binds to them.</summary>
    public sealed class CcRow
    {
        public long Id { get; set; }
        public string Hex { get; set; }        // "#RRGGBB", the circuit's colour in the view
        public string Circuit { get; set; }    // "DB-A / 3"
        public string Load { get; set; }
        public string Level { get; set; }
        public string PathMode { get; set; }
        public string Length { get; set; }     // mm
        public int Elements { get; set; }      // on the circuit, in the whole model
        public int Wires { get; set; }         // drawn in the view
        public int Tags { get; set; }          // in the view
        public bool Over { get; set; }         // more elements than the limit
        public string SortText { get; set; }   // Circuit with its digits padded, so 10 sorts after 9
    }

    /// <summary>What starting the tool on a view found and did.</summary>
    public sealed class CcStart
    {
        public long ViewId;
        public string ViewName = "";
        public string Problem;   // set where the tool cannot run on this view
        public readonly List<CcRow> Rows = new List<CcRow>();
        public int Elements, Drawn, Wires, Tags;
    }

    /// <summary>Always-on debug log, started afresh by each run: %APPDATA%\RevoBIM\colourise_circuits_debug.txt.</summary>
    public static class CcLog
    {
        public static string LogPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "colourise_circuits_debug.txt");
        }

        public static void Begin(string revit, string project)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath()));
                File.WriteAllText(LogPath(), "Colourise Circuits in View v" + CcModel.Version + ", build " + typeof(CcLog).Assembly.GetName().Version +
                                             "\r\n" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + revit +
                                             "  " + project + "\r\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static void Write(string text)
        {
            try
            {
                File.AppendAllText(LogPath(), DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + text + "\r\n",
                                   new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// Colourise Circuits in View: every circuit with something in the active view gets its own colour there
    /// (elements, wires, tags), as per-element overrides that are remembered and put back on Done. New in the
    /// C# add-in (not in pyRevit). The colouring and the isolate are Circuit Manager's and Find in View's own.
    /// </summary>
    public static class CcModel
    {
        public const string Version = "1.1.1";
        public const int ElementLimit = 20;
        public const string ColourTransaction = "Colourise Circuits in View - colourise";
        public const string ClearTransaction = "Colourise Circuits in View - reset view";

        /// <summary>"DB-2 / 10" sorts after "DB-2 / 9": digits padded.</summary>
        private static string Natural(string text)
        {
            return Regex.Replace((text ?? "").ToUpperInvariant(), "[0-9]+", m => m.Value.PadLeft(8, '0'));
        }

        /// <summary>The circuits with an element or a wire in the view, by panel and circuit number.</summary>
        public static List<ElectricalSystem> CircuitsInView(Document doc, View view)
        {
            var inView = new HashSet<long>();
            foreach (ElementId id in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElementIds())
                inView.Add(id.Value);
            var found = new Dictionary<long, ElectricalSystem>();
            foreach (ElectricalSystem circuit in new FilteredElementCollector(doc).OfClass(typeof(ElectricalSystem)).Cast<ElectricalSystem>())
            {
                try
                {
                    foreach (Element member in circuit.Elements)
                    {
                        if (member == null || !inView.Contains(member.Id.Value)) continue;
                        found[circuit.Id.Value] = circuit;
                        break;
                    }
                }
                catch (Exception)
                {
                }
            }
            int byMember = found.Count;
            // a circuit shown only by its wires (its fixtures hidden or on another level)
            try
            {
                var cache = new Dictionary<string, object>();
                foreach (Element e in new FilteredElementCollector(doc, view.Id).OfClass(typeof(Wire)))
                {
                    try
                    {
                        ElectricalSystem owner = WiresModel.WireCircuit(doc, (Wire)e, cache);
                        if (owner != null && !found.ContainsKey(owner.Id.Value)) found[owner.Id.Value] = owner;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception err)
            {
                CcLog.Write("find: wires could not be read: " + err.Message);
            }
            CcLog.Write("find: " + inView.Count + " element(s) in the view, " + byMember + " circuit(s) by element, " + found.Count + " with wires counted");
            return found.Values.OrderBy(c => Natural(FivCircuits.Label(c)), StringComparer.Ordinal).ToList();
        }

        /// <summary>Colours every circuit in the view and returns the summary rows. One transaction. Must run in Revit's API context.</summary>
        public static CcStart Start(Document doc, View view, Dictionary<long, Dictionary<long, OverrideGraphicSettings>> memory)
        {
            var start = new CcStart { ViewId = view.Id.Value, ViewName = FivModel.SafeViewName(view) };
            CcLog.Write("start: view '" + start.ViewName + "' (" + start.ViewId + "), type " + view.ViewType);
            List<ElectricalSystem> circuits = CircuitsInView(doc, view);
            if (circuits.Count == 0)
            {
                start.Problem = "No circuit has an element or a wire in \"" + start.ViewName + "\". Open a view that shows circuited elements and try again.";
                return start;
            }
            ColourResult colour = CmColour.Apply(doc, view, circuits, memory, CcLog.Write, ColourTransaction);
            if (colour.Problem != null)
            {
                start.Problem = colour.Problem;
                return start;
            }
            start.Elements = colour.Elements;
            start.Drawn = colour.Drawn;
            start.Wires = colour.Wires;
            start.Tags = colour.Tags;

            var reader = new CmRevit.LevelReader(doc);
            var none = new List<string>();
            foreach (ElectricalSystem circuit in circuits)
            {
                long key = circuit.Id.Value;
                string hex;
                if (!colour.Hex.TryGetValue(key, out hex)) continue;
                CircuitRow read = CmRevit.ReadRow(circuit, none, reader);
                int elements;
                int.TryParse(read.V("nelem"), NumberStyles.Integer, CultureInfo.InvariantCulture, out elements);
                int wires, tags;
                colour.WiresOf.TryGetValue(key, out wires);
                colour.TagsOf.TryGetValue(key, out tags);
                string panel = read.V("panel"), number = read.V("num");
                start.Rows.Add(new CcRow
                {
                    Id = key,
                    Hex = hex,
                    Circuit = panel.Length > 0 ? panel + " / " + number : (number.Length > 0 ? number : "Circuit " + key),
                    Load = read.V("load"),
                    Level = read.V("level"),
                    PathMode = read.V("pm"),
                    Length = read.V("len"),
                    Elements = elements,
                    Wires = wires,
                    Tags = tags,
                    Over = elements > ElementLimit,
                    SortText = Natural(panel + " / " + number),
                });
            }
            CcLog.Write("start: " + start.Rows.Count + " circuit(s) coloured, " + start.Rows.Count(r => r.Over) + " over " + ElementLimit + " elements");
            return start;
        }

        /// <summary>Isolates these circuits in the view (elements, wires, tags). Returns what happened; ok says whether it isolated.</summary>
        public static string Isolate(Autodesk.Revit.UI.UIDocument uidoc, Document doc, long viewId, List<long> circuitIds, out bool ok)
        {
            ok = false;
            var view = doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(viewId)) as View;
            if (view == null) return "The view this window coloured is no longer in the project.";
            var circuits = new List<ElectricalSystem>();
            foreach (long id in circuitIds)
            {
                var circuit = doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(id)) as ElectricalSystem;
                if (circuit != null) circuits.Add(circuit);
            }
            if (circuits.Count == 0) return "Those circuits are no longer in the model.";
            string summary;
            // one reading of the view serves the isolate and the zoom
            CircuitParts parts = FivCircuits.PartsInView(doc, view, circuits);
            ok = FivCircuits.Isolate(doc, view, circuits, out summary, parts);
            bool zoomed = false;
            // fit the window around what was isolated (only where this project is the one in front)
            if (ok && uidoc != null && uidoc.Document != null && uidoc.Document.Equals(doc)) zoomed = FivCircuits.Zoom(uidoc, view, circuits, parts);
            CcLog.Write("isolate: " + circuits.Count + " circuit(s) -> " + (ok ? "ok, zoomed " + zoomed : "not isolated") + ": " + summary);
            return summary;
        }

        /// <summary>Takes the temporary isolate off the view. Returns "" or what went wrong.</summary>
        public static string Unisolate(Document doc, long viewId)
        {
            string problem;
            int n = FivCircuits.Unisolate(doc, new[] { viewId }, out problem);
            CcLog.Write("unisolate: " + n + " view(s)" + (problem.Length > 0 ? ", " + problem : ""));
            return problem;
        }

        /// <summary>Done - reset view: colours off (every element as it was) and the temporary isolate off. Returns "" or what went wrong.</summary>
        public static string Reset(Document doc, long viewId, Dictionary<long, Dictionary<long, OverrideGraphicSettings>> memory)
        {
            int views, elements;
            string problem = CmColour.Clear(doc, memory, CcLog.Write, out views, out elements, ClearTransaction);
            string isolateProblem = Unisolate(doc, viewId);
            CcLog.Write("reset: " + elements + " element(s) put back in " + views + " view(s)");
            return string.Join("\n", new[] { problem, isolateProblem }.Where(p => !string.IsNullOrEmpty(p)));
        }
    }
}
