using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Tools.OpenCadLink;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Update CAD Link (new, beside Open CAD Link): reloads the file behind each selected CAD link (DWG, DXF, DGN...) from
    /// where it is stored, as Manage Links > Reload does, keeping graphic overrides. Each CAD link type once however many
    /// instances are selected. With no CAD link selected it asks for one to be picked. Imports cannot be reloaded and are
    /// explained. Every run rewrites %APPDATA%\RevoBIM\logs\open_cad_link.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class UpdateCadLinkCommand : IExternalCommand
    {
        public const string Version = "1.0.0";
        private const string ToolName = "Update CAD Link";

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var log = new List<string>();
            string stage = "reading the selection";
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null)
                {
                    TaskDialog.Show(ToolName, "No model is open. Open a model, select a CAD link and run the tool again.");
                    return Result.Cancelled;
                }
                Document doc = uidoc.Document;
                log.Add(ToolName + " " + Version + " | model: " + doc.Title);

                ICollection<ElementId> ids = uidoc.Selection.GetElementIds();
                List<(CADLinkType Type, bool Imported)> types = CadTypes(doc, ids);
                log.Add("selected: " + ids.Count + " element(s), " + types.Count + " CAD type(s) among them");
                if (types.Count == 0)
                {
                    stage = "picking a CAD link";
                    Reference picked;
                    try
                    {
                        picked = uidoc.Selection.PickObject(ObjectType.Element, new OclRevit.CadFilter(),
                            ToolName + ": pick a linked CAD file in the view (Esc to cancel)");
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        log.Add("pick cancelled");
                        OclCore.WriteLog(log);
                        return Result.Cancelled;
                    }
                    types = CadTypes(doc, new[] { picked.ElementId });
                    log.Add("picked: " + picked.ElementId.Value);
                }

                stage = "reloading";
                var done = new List<string>();
                var problems = new List<string>();
                foreach (var item in types)
                {
                    string name = Safe(() => item.Type.Name);
                    if (item.Imported)
                    {
                        problems.Add(name + ": an import, not a link. An import is a copy held in the model and has no file to reload from.");
                        log.Add("SKIPPED import " + name);
                        continue;
                    }
                    LinkLoadResultType outcome;
                    string why = null;
                    using (var t = new Transaction(doc, "Update CAD Link"))
                    {
                        t.Start();
                        try
                        {
                            LinkLoadResult result = item.Type.Reload();
                            outcome = result.LoadResult;
                        }
                        catch (Exception err)
                        {
                            outcome = LinkLoadResultType.LinkNotFound;
                            why = err.Message;
                        }
                        if (why == null && outcome == LinkLoadResultType.LinkLoaded)
                        {
                            if (t.Commit() != TransactionStatus.Committed)
                                why = "Revit did not keep the reload";
                        }
                        else if (t.HasStarted() && !t.HasEnded())
                        {
                            t.RollBack();
                        }
                    }
                    if (why == null && outcome == LinkLoadResultType.LinkLoaded)
                    {
                        done.Add(name);
                        log.Add("reloaded " + name);
                    }
                    else
                    {
                        string text = why ?? Explain(outcome);
                        problems.Add(name + ": " + text);
                        log.Add("FAILED " + name + ": " + outcome + (why != null ? " / " + why : ""));
                    }
                }

                OclCore.WriteLog(log);
                if (problems.Count == 0)
                {
                    TaskDialog.Show(ToolName, done.Count == 1
                        ? "Reloaded " + done[0] + "."
                        : "Reloaded " + done.Count + " CAD links:\n\n" + string.Join("\n", done));
                    return Result.Succeeded;
                }
                var dialog = new TaskDialog(ToolName)
                {
                    MainInstruction = done.Count > 0
                        ? done.Count + " reloaded, " + problems.Count + " could not be"
                        : problems.Count == 1 ? "The CAD link could not be reloaded" : "None of the CAD links could be reloaded",
                    MainContent = (done.Count > 0 ? "Reloaded: " + string.Join(", ", done) + "\n\n" : "") +
                                  string.Join("\n\n", problems.Select(p => "• " + p)) +
                                  "\n\nOpen CAD File Folder shows where the file is looked for.",
                    FooterText = "Details: " + OclCore.LogPath(),
                    CommonButtons = TaskDialogCommonButtons.Close,
                };
                dialog.Show();
                return done.Count > 0 ? Result.Succeeded : Result.Cancelled;
            }
            catch (Exception err)
            {
                log.Add("FAILED while " + stage + ": " + err);
                OclCore.WriteLog(log);
                TaskDialog.Show(ToolName, ToolName + " failed while " + stage + ".\n\n" + err.Message +
                                          "\n\nDetails: " + OclCore.LogPath());
                return Result.Failed;
            }
        }

        /// <summary>Each CAD link type among the elements once, with whether it is an import.</summary>
        private static List<(CADLinkType Type, bool Imported)> CadTypes(Document doc, IEnumerable<ElementId> ids)
        {
            var seen = new HashSet<long>();
            var list = new List<(CADLinkType, bool)>();
            foreach (ElementId id in ids)
            {
                Element element = doc.GetElement(id);
                CADLinkType type = null;
                bool imported = false;
                if (element is ImportInstance instance)
                {
                    type = doc.GetElement(instance.GetTypeId()) as CADLinkType;
                    imported = !instance.IsLinked;
                }
                else if (element is CADLinkType linkType)
                {
                    type = linkType;
                    imported = !Safe(() => linkType.IsExternalFileReference());
                }
                if (type == null || !seen.Add(type.Id.Value)) continue;
                list.Add((type, imported));
            }
            return list;
        }

        private static string Explain(LinkLoadResultType outcome)
        {
            switch (outcome)
            {
                case LinkLoadResultType.LinkNotFound: return "the file was not found where the link points.";
                case LinkLoadResultType.LinkNotOpenable: return "the file is there but could not be opened (in use, damaged or a newer format).";
                case LinkLoadResultType.ExternalServerMissing: return "the cloud or external server holding the file is not available.";
                case LinkLoadResultType.CouldNotChangeViewReference: return "the view the link was first placed from has been deleted, so Revit cancelled the load.";
                default: return "Revit said " + outcome + ".";
            }
        }

        private static string Safe(Func<string> read)
        {
            try { return read() ?? ""; } catch (Exception) { return ""; }
        }

        private static bool Safe(Func<bool> read)
        {
            try { return read(); } catch (Exception) { return false; }
        }
    }
}
