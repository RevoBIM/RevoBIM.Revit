using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.SystemOffset
{
    /// <summary>The per-run debug file of one System Offset command: build line, settings, then one line per pick, answer and record.</summary>
    public sealed class SoLog
    {
        private readonly StringBuilder text = new StringBuilder();
        private readonly string tool;

        public SoLog(string tool, string title, Dictionary<string, string> settings)
        {
            this.tool = tool;
            Add(title + " v" + SoCore.Version + " | " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            Add(RevoBuild.Info());
            Add("settings: " + SoCore.Describe(settings) + " (" + SoCore.SettingsPath() + ")");
        }

        public void Add(string line) { text.Append(line).Append('\n'); }

        public void Records(IEnumerable<SoRecord> records)
        {
            foreach (SoRecord r in records) Add("record: " + r.Describe());
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(SoCore.DebugPath(tool), text.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static string Point(XYZ p)
        {
            return p == null ? "-" : SoCore.F0(SoCore.FtToMm(p.X)) + "," + SoCore.F0(SoCore.FtToMm(p.Y)) + "," + SoCore.F0(SoCore.FtToMm(p.Z));
        }
    }

    /// <summary>Pipes, ducts, cable tray and conduit, and nothing else (a dictionary lookup: AllowElement runs on every hover).</summary>
    internal sealed class SoOffsettableFilter : ISelectionFilter
    {
        public bool AllowElement(Element element) { try { return SoModel.IsSupported(element); } catch (Exception) { return false; } }
        public bool AllowReference(Reference reference, XYZ point) { return true; }
    }

    /// <summary>Only the runs already selected.</summary>
    internal sealed class SoChosenFilter : ISelectionFilter
    {
        private readonly HashSet<long> ids;
        public SoChosenFilter(IEnumerable<Element> elements) { ids = new HashSet<long>(elements.Select(e => e.Id.Value)); }
        public bool AllowElement(Element element) { try { return ids.Contains(element.Id.Value); } catch (Exception) { return false; } }
        public bool AllowReference(Reference reference, XYZ point) { return true; }
    }

    /// <summary>
    /// The pick loop of System Offset and Offset Break (port of so_run.py): click the start, click the end, answer the prompt, and
    /// the offset runs; Escape on the first click finishes. The prompt is a modal dialog raised from inside the command.
    /// </summary>
    public static class SoRun
    {
        /// <summary>Supported runs already selected, in a stable order.</summary>
        public static List<Element> SelectedRuns(UIDocument uidoc, Document doc)
        {
            var found = new List<Element>();
            ICollection<ElementId> ids;
            try { ids = uidoc.Selection.GetElementIds(); } catch (Exception) { return found; }
            foreach (ElementId id in ids)
            {
                Element element = doc.GetElement(id);
                if (element == null || !SoModel.IsSupported(element) || SoModel.AxisOf(element) == null) continue;
                found.Add(element);
            }
            return found.OrderBy(e => e.Id.Value).ToList();
        }

        /// <summary>All parallel, or the refusal to show.</summary>
        public static string CheckParallel(List<Element> elements)
        {
            double worst;
            if (SoCore.AxesParallel(elements.Select(SoModel.AxisOf), out worst)) return null;
            return "Elements not parallel. User must manually review them.\n\nThe worst pair is " + SoCore.F2(worst) + " degrees apart, and this tool allows " +
                   SoCore.F2(SoCore.ParallelDeg) + ". Nothing has been changed.";
        }

        public static SoRecord Refusal(Element element, string reason, string mode = SoModel.ModeJog)
        {
            return new SoRecord
            {
                Ok = false, ElementId = element != null ? element.Id.Value : 0, Kind = element != null ? SoModel.KindOf(element) : "", Reason = reason, Mode = mode,
            };
        }

        /// <summary>One click on a run (PickObject PointOnElement, an honest point on the element): element and point, or why not.</summary>
        private static Element Pick(UIDocument uidoc, string prompt, long? wantedId, ISelectionFilter chooser, out XYZ point, out string how)
        {
            point = null;
            Reference reference;
            try { reference = uidoc.Selection.PickObject(ObjectType.PointOnElement, chooser ?? new SoOffsettableFilter(), prompt); }
            catch (Exception)
            {
                how = "cancelled";
                return null;
            }
            if (reference == null)
            {
                how = "cancelled";
                return null;
            }
            if (wantedId != null && reference.ElementId.Value != wantedId.Value)
            {
                how = "different element";
                return null;
            }
            Element element = uidoc.Document.GetElement(reference.ElementId);
            try { point = reference.GlobalPoint; } catch (Exception) { point = null; }
            if (point == null)
            {
                how = "no point";
                return null;
            }
            how = "ok";
            return element;
        }

        /// <summary>
        /// One command press: System Offset (jog) or Offset Break. askOffset opens the prompt and returns the distance and the direction,
        /// or null when it was cancelled.
        /// </summary>
        public static List<SoRecord> Run(UIApplication uiapp, string mode, string toolName,
                                         Func<SoAnalysis, Dictionary<string, string>, string, Tuple<double, string>> askOffset, SoLog log)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null) return new List<SoRecord> { Refusal(null, "There is no open model.", mode) };
            Document doc = uidoc.Document;
            Dictionary<string, string> settings = SoCore.LoadSettings();
            View view = null;
            try { view = doc.ActiveView; } catch (Exception) { }
            log.Add("model: " + doc.Title + " | view: " + (view == null ? "-" : view.Name) + " | mode " + mode);

            var records = new List<SoRecord>();
            // a selection made first is offset as a bank: every run together, staying parallel and keeping its spacing
            List<Element> bank = SelectedRuns(uidoc, doc);
            log.Add("selection: " + bank.Count + " run(s) " + string.Join(",", bank.Select(e => e.Id.Value)));
            if (bank.Count > 1)
            {
                string complaint = CheckParallel(bank);
                if (complaint != null) return new List<SoRecord> { Refusal(bank[0], complaint, mode) };
            }
            ISelectionFilter chooser = bank.Count > 0 ? new SoChosenFilter(bank) : null;
            string what = mode == SoModel.ModeBreak ? "break" : "offset";

            while (true)
            {
                XYZ pointA, pointB;
                string how;
                Element element = Pick(uidoc,
                    bank.Count > 1
                        ? "Click where the " + what + " STARTS, on one of the " + bank.Count + " selected runs  -  Escape to finish"
                        : "Click where the " + what + " STARTS, on a pipe, duct, cable tray or conduit  -  Escape to finish",
                    null, chooser, out pointA, out how);
                if (element == null) break;

                Element second = Pick(uidoc,
                    mode == SoModel.ModeBreak ? "Click where to CUT the run  -  Escape to finish" : "Click the END of the offset on the same run  -  Escape to finish",
                    element.Id.Value, chooser, out pointB, out how);
                if (second == null)
                {
                    if (how == "different element")
                    {
                        records.Add(Refusal(element, "Both clicks have to be on the same run. Nothing was changed - click the start again.", mode));
                        log.Add("pick: second click on a different element");
                        continue;
                    }
                    break;
                }
                log.Add("pick: " + SoModel.KindOf(element) + " " + element.Id.Value + " at " + SoLog.Point(pointA) + " -> " + SoLog.Point(pointB));

                List<Element> others = bank.Where(e => e.Id.Value != element.Id.Value).ToList();
                SoAnalysis analysis = SoModel.Analyse(element, pointA, pointB, settings, view, mode,
                                                      others.Count > 0 ? new[] { element }.Concat(others).ToList() : null);
                if (!analysis.Ok)
                {
                    log.Add("analysis: refused | " + analysis.Reason);
                    records.Add(Refusal(element, analysis.Reason, mode));
                    continue;
                }
                log.Add("analysis: span " + SoCore.F0(analysis.SpanMm) + "mm of " + SoCore.F0(analysis.LengthMm) + "mm, width " + SoCore.F0(analysis.WidthMm) +
                        "mm, angle " + SoCore.G(analysis.AngleDeg) + ", default " + SoCore.F0(analysis.DefaultDistanceMm) + "mm, max " +
                        (analysis.MaxDistanceMm == null ? "any" : SoCore.F0(analysis.MaxDistanceMm.Value) + "mm") + ", directions " +
                        string.Join("/", analysis.DirectionKeys) + ", bank " + analysis.Bank.Count);

                Tuple<double, string> answer = askOffset(analysis, settings, toolName);
                if (answer == null)
                {
                    // cancelled at the prompt: nothing was written, so go back to waiting for the next first click
                    log.Add("prompt: cancelled");
                    continue;
                }
                log.Add("prompt: " + SoCore.F0(answer.Item1) + "mm " + answer.Item2);
                SoRecord record = SoModel.ApplyOffset(doc, analysis, answer.Item1, answer.Item2, settings);
                log.Add("record: " + record.Describe());
                records.Add(record);
            }
            return records;
        }
    }
}
