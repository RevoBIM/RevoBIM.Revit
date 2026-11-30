using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Helpers;
using RevoBIM.Tools.ServiceSpacing;
using RevoBIM.UI.ServiceSpacing;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Service Spacing (pyRevit: Service Spacing.pulldown, 1.2.0): space the selected services centre to centre. Runs straight off the
    /// current selection with no window; with nothing selected it asks for the services (Return finishes). Code in
    /// Tools\ServiceSpacing\, windows in UI\ServiceSpacing\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ServiceSpacingCommand : IExternalCommand
    {
        private static readonly BuiltInCategory[] Pickable =
        {
            BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_FlexPipeCurves, BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_FlexDuctCurves,
            BuiltInCategory.OST_CableTray, BuiltInCategory.OST_Conduit, BuiltInCategory.OST_GenericModel,
        };

        private sealed class ServiceFilter : ISelectionFilter
        {
            public bool AllowElement(Element element)
            {
                try
                {
                    if (element.Category == null) return false;
                    long value = element.Category.Id.Value;
                    return Pickable.Any(b => (long)(int)b == value);
                }
                catch (Exception)
                {
                    return false;
                }
            }

            public bool AllowReference(Reference reference, XYZ position) { return false; }
        }

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var log = new StringBuilder();
            string stage = "starting up";
            try
            {
                UIApplication uiapp = data.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null)
                {
                    TaskDialog.Show("RevoBIM Service Spacing", "Open a project first.");
                    return Result.Cancelled;
                }
                Document doc = uidoc.Document;
                SsSettings settings = SsSettings.Load();
                log.Append("Service Spacing v").Append(SsSettings.Version).Append(" | ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
                log.Append(RevoBuild.Info()).Append('\n');
                log.Append("settings: ").Append(settings.Describe()).Append('\n');
                log.Append("model: ").Append(doc.Title).Append(" | view: ").Append(doc.ActiveView.Name).Append('\n');

                stage = "reading the selection";
                var picked = new List<Element>();
                foreach (ElementId id in uidoc.Selection.GetElementIds())
                {
                    Element element = doc.GetElement(id);
                    if (element == null) continue;
                    try { if (element.Category == null) continue; } catch (Exception) { continue; }
                    picked.Add(element);
                }
                string source = "selection";
                if (picked.Count == 0)
                {
                    // PickObjects cannot return without Return or Finish - that is the one keypress in the run
                    stage = "picking";
                    source = "picked";
                    try
                    {
                        foreach (Reference reference in uidoc.Selection.PickObjects(ObjectType.Element, new ServiceFilter(), "Pick the services to space, then press Return"))
                        {
                            Element element = doc.GetElement(reference.ElementId);
                            if (element != null) picked.Add(element);
                        }
                    }
                    catch (Exception)
                    {
                        picked.Clear();
                    }
                }
                log.Append(source).Append(": ").Append(picked.Count).Append(" element(s)\n");
                if (picked.Count == 0) return Result.Cancelled;

                stage = "spacing";
                SsResult result;
                using (new SsDialogSuppressor(uiapp))
                    result = SsCore.SpaceElements(uidoc, picked, settings, log);

                log.Append("result: ok=").Append(result.Ok).Append(", ").Append(result.Rows.Count).Append(" service(s) in ").Append(result.RowCount)
                   .Append(" row(s), ").Append(result.Moved).Append(" moved\n");
                foreach (string note in result.Notes) log.Append("note: ").Append(note).Append('\n');
                foreach (string skipped in result.Skipped) log.Append("skipped: ").Append(skipped).Append('\n');

                string mode = settings.Text("show_results");
                if (mode != "never" && (mode == "always" || result.NeedsALook() || !result.Ok))
                {
                    stage = "showing the results";
                    try { SsWindows.ShowResults(result, settings, uiapp); }
                    catch (Exception err) { log.Append("results window failed: ").Append(err).Append('\n'); }
                }
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                log.Append("error while ").Append(stage).Append(": ").Append(err).Append('\n');
                ServiceSpacingReport.Show(stage, err.ToString());
                return Result.Failed;
            }
            finally
            {
                ServiceSpacingReport.SaveLog(log.ToString());
            }
        }
    }

    /// <summary>Service Spacing Settings: clear gaps, rounding, insulation, the axis, the anchor and what travels with each service.</summary>
    [Transaction(TransactionMode.Manual)]
    public class ServiceSpacingSettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                SsWindows.ShowSettings(data.Application);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                ServiceSpacingReport.Show("showing the settings", err.ToString());
                return Result.Failed;
            }
        }
    }

    internal static class ServiceSpacingReport
    {
        public static void Show(string stage, string text)
        {
            string message = "Service Spacing stopped while " + stage + ".\n\n" + text;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(SsSettings.ErrorPath(), message + "\n\n" + RevoBuild.Info(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try { TaskDialog.Show("RevoBIM Service Spacing", message); } catch (Exception) { }
        }

        public static void SaveLog(string text)
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(SsSettings.DebugPath(), text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
