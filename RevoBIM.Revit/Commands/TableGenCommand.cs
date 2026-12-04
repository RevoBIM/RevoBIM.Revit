using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.TableGen;
using RevoBIM.UI.TableGen;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Table Gen: links ranges of Excel workbooks to drafting views, legends and schedules, keeps the links in the model
    /// and draws the views again when the workbook has changed. New RevoBIM tool, no pyRevit original. Modeless; every
    /// write goes through an ExternalEvent. With Ctrl held the button updates every table whose range has changed without
    /// opening the window. Code in Tools\TableGen\, window in UI\TableGen\; the sync on open is hooked in App.cs.
    /// A failure names its stage and writes %APPDATA%\RevoBIM\table_gen_last_error.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class TableGenCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the project";
            try
            {
                UIApplication uiapp = data.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null || uidoc.Document.IsFamilyDocument)
                {
                    Fail(stage, "Open a project and run the tool again.", "");
                    return Result.Cancelled;
                }
                Document doc = uidoc.Document;
                TgSettings.Load();
                TgWindow live = TgWindow.Current;

                if (RevoChrome.CtrlDown())
                {
                    stage = "updating every changed table";
                    UpdateAll(doc);
                    if (live != null && !live.Closed) live.Reload(uiapp);
                    return Result.Succeeded;
                }

                stage = "existing window";
                if (live != null && !live.Closed)
                {
                    live.Reload(uiapp);
                    live.BringBack();
                    return Result.Succeeded;
                }

                stage = "checking the linked workbooks";
                TgSnapshot snapshot = TgSync.Snapshot(doc);

                stage = "showing the window";
                var window = new TgWindow(uiapp, snapshot);
                TgWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                TgLog.Write("error at stage '" + stage + "': " + err);
                Fail(stage, "Table Gen failed while " + stage + ".", err.ToString());
                return Result.Failed;
            }
        }

        /// <summary>Ctrl + click: every table whose Excel range has changed is drawn again, and a notice says what happened.</summary>
        private static void UpdateAll(Document doc)
        {
            List<TgLink> links = TgStore.ReadAll(doc);
            if (links.Count == 0)
            {
                TgToast.Show("No Excel tables are linked to this project", new List<string> { "Click the button without Ctrl to add one." }, false);
                return;
            }
            if (doc.IsReadOnly)
            {
                TgToast.Show("The model is read-only", new List<string> { "Nothing can be updated in it." }, true);
                return;
            }
            List<TgResult> results = TgSync.Update(doc, links, true);
            List<TgResult> updated = results.Where(r => r.Ok && !r.Skipped).ToList();
            List<TgResult> failed = results.Where(r => !r.Ok).ToList();
            TgLog.Write("ctrl-click: " + links.Count + " links, " + updated.Count + " updated, " + results.Count(r => r.Skipped) + " unchanged, " + failed.Count + " failed");

            var lines = new List<string>();
            foreach (TgResult r in updated.Take(6)) lines.Add("Updated  " + r.ViewName);
            if (updated.Count > 6) lines.Add("... and " + (updated.Count - 6) + " more updated");
            foreach (TgResult r in failed.Take(4)) lines.Add("Not updated  " + r.ViewName + ": " + FirstLine(r.Note));
            if (failed.Count > 4) lines.Add("... and " + (failed.Count - 4) + " more not updated");
            string title = updated.Count > 0
                ? updated.Count + TgCore.Plural(updated.Count, " table", " tables") + " updated from Excel"
                : failed.Count > 0
                    ? failed.Count + TgCore.Plural(failed.Count, " table", " tables") + " could not be updated"
                    : "All " + links.Count + TgCore.Plural(links.Count, " table is", " tables are") + " up to date";
            TgToast.Show(title, lines, failed.Count > 0);
        }

        private static string FirstLine(string text)
        {
            string line = (text ?? "").Split('\n')[0].Trim();
            return line.Length > 90 ? line.Substring(0, 90) + "..." : line;
        }

        private static void Fail(string stage, string text, string detail)
        {
            try
            {
                Directory.CreateDirectory(TgSettings.Dir());
                File.WriteAllText(TgSettings.ErrorPath(), TgSettings.BuildInfo() + "\nStage: " + stage + "\n\n" + text + "\n\n" + detail, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                string content = detail ?? "";
                new TaskDialog("RevoBIM - Table Gen")
                {
                    MainInstruction = text,
                    MainContent = content.Length > 1800 ? content.Substring(0, 1800) : content,
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
