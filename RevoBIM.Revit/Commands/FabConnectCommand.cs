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
using RevoBIM.Tools.FabConnect;

namespace RevoBIM.Commands
{
    /// <summary>
    /// FAB Connect (new, not in pyRevit): click two fabrication parts whose ends sit close together but are not
    /// connected, and they are joined into one run. Select exactly two parts first to join just those. Otherwise it
    /// keeps asking for pairs until Escape. No window, so it can go on a keyboard shortcut. Code in Tools\FabConnect\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FabConnectCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "starting up";
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null)
                {
                    TaskDialog.Show(FcnCore.Title, "Open a project first.");
                    return Result.Cancelled;
                }
                Document doc = uidoc.Document;
                stage = "reading the settings";
                Dictionary<string, string> settings = FcnCore.Load();
                var log = new FcnLog();
                log.Write("model: " + doc.Title + " | view: " + (doc.ActiveView == null ? "?" : doc.ActiveView.Name));
                log.Write("settings: " + string.Join(", ", settings.Select(kv => kv.Key + "=" + kv.Value).ToArray()));

                // Two parts selected first: join just those, and say how it went.
                List<FabricationPart> pre = uidoc.Selection.GetElementIds()
                    .Select(id => doc.GetElement(id)).Where(FcnRevit.IsJoinable).Cast<FabricationPart>().ToList();
                log.Write("selection: " + pre.Count + " fabrication part(s)");
                if (pre.Count == 2)
                {
                    stage = "joining the selected parts";
                    FcnResult r = FcnRevit.Join(doc, pre[0], pre[1], settings, log);
                    TaskDialog.Show(FcnCore.Title, r.Ok ? "Connected (" + r.Method + ")." : "Not connected.\n\n" + r.Reason);
                    return Result.Succeeded;
                }

                // One part selected (as when the button is pressed on the Modify tab): it is the first part of the first pair.
                FabricationPart first = pre.Count == 1 ? pre[0] : null;
                int joined = 0;
                while (true)
                {
                    stage = "picking";
                    FabricationPart a = first ?? Pick(uidoc, null, "FAB Connect: click the first fabrication part (Esc to finish)");
                    first = null;
                    if (a == null) break;
                    FabricationPart b = Pick(uidoc, a.Id, "FAB Connect: click the part to connect it to (Esc to finish)");
                    if (b == null) break;
                    stage = "joining " + a.Id + " and " + b.Id;
                    FcnResult r = FcnRevit.Join(doc, a, b, settings, log);
                    if (r.Ok) joined++;
                    else
                    {
                        var td = new TaskDialog(FcnCore.Title)
                        {
                            MainInstruction = "These two parts were not connected",
                            MainContent = r.Reason,
                            FooterText = "Details: " + FcnCore.DebugPath(),
                        };
                        td.Show();
                    }
                }
                log.Write("finished: " + joined + " pair(s) joined");
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                string text = "FAB Connect stopped while " + stage + ".\n\n" + err;
                try { File.WriteAllText(FcnCore.ErrorPath(), text + "\n\n" + FcnCore.BuildInfo(), new UTF8Encoding(false)); } catch (Exception) { }
                try { TaskDialog.Show(FcnCore.Title, text); } catch (Exception) { }
                return Result.Failed;
            }
        }

        /// <summary>One pick of a fabrication part (hangers excluded); null on Escape.</summary>
        private static FabricationPart Pick(UIDocument uidoc, ElementId exclude, string prompt)
        {
            try
            {
                Reference r = uidoc.Selection.PickObject(ObjectType.Element, new PartFilter(exclude), prompt);
                return uidoc.Document.GetElement(r) as FabricationPart;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return null;
            }
        }

        private sealed class PartFilter : ISelectionFilter
        {
            private readonly ElementId _exclude;
            public PartFilter(ElementId exclude) { _exclude = exclude; }
            public bool AllowElement(Element e) { return FcnRevit.IsJoinable(e) && (_exclude == null || e.Id != _exclude); }
            public bool AllowReference(Reference r, XYZ p) { return false; }
        }
    }
}
