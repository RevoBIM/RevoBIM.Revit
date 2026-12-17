using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace RevoBIM.Tools.TableGen
{
    /// <summary>What happened to one link in a run.</summary>
    public sealed class TgResult
    {
        public TgLink Link;
        public string ViewName = "";
        public bool Ok;
        /// <summary>Looked at and left alone: the workbook has not changed.</summary>
        public bool Skipped;
        public string Note = "";
        /// <summary>The view made or drawn (an element id), for opening it afterwards.</summary>
        public long ViewId = -1;
    }

    /// <summary>One link as the window shows it: the record, its view and what the workbook check found.</summary>
    public sealed class TgStatus
    {
        public TgLink Link;
        public TgCheck Check;
        public string ViewName = "";
        public bool ViewExists;
    }

    public sealed class TgSnapshot
    {
        public string DocKey = "";
        public string DocTitle = "";
        public string ModelDir = "";
        public bool HasLegend;
        public List<TgStatus> Items = new List<TgStatus>();
    }

    /// <summary>
    /// Everything Table Gen does to the model: reading the links with their state, creating a linked view, updating views
    /// from their workbooks, relinking, unlinking and deleting. API context only (the command, the window's ExternalEvent
    /// or the open-document sync). Each link is written in its own transaction, so one failure leaves the others done.
    /// </summary>
    public static class TgSync
    {
        private sealed class Swallower : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor a)
            {
                foreach (FailureMessageAccessor f in a.GetFailureMessages())
                    if (f.GetSeverity() == FailureSeverity.Warning) a.DeleteWarning(f);
                return FailureProcessingResult.Continue;
            }
        }

        private static Transaction Start(Document doc, string name)
        {
            var t = new Transaction(doc, name);
            t.Start();
            FailureHandlingOptions options = t.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(new Swallower());
            options.SetClearAfterRollback(true);
            t.SetFailureHandlingOptions(options);
            return t;
        }

        public static string DocKey(Document doc)
        {
            return (doc.PathName ?? "") + "|" + doc.Title;
        }

        /// <summary>
        /// The folder relative paths are measured from: the central model's for a workshared file (everyone's local copy
        /// is somewhere else), the file's own otherwise. "" for an unsaved, cloud or Revit Server model.
        /// </summary>
        public static string ModelDir(Document doc)
        {
            string path = "";
            try
            {
                if (doc.IsWorkshared)
                {
                    ModelPath central = doc.GetWorksharingCentralModelPath();
                    if (central != null) path = ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
                }
            }
            catch (Exception)
            {
            }
            if (!IsFilePath(path)) path = doc.PathName ?? "";
            if (!IsFilePath(path)) return "";
            try
            {
                return Path.GetDirectoryName(path) ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static bool IsFilePath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 3) return false;
            return (char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/')) || path.StartsWith("\\\\", StringComparison.Ordinal);
        }

        public static View FindView(Document doc, TgLink link)
        {
            if (string.IsNullOrEmpty(link.ViewUid)) return null;
            try
            {
                var view = doc.GetElement(link.ViewUid) as View;
                return view != null && view.IsValidObject && !view.IsTemplate ? view : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string User(Document doc)
        {
            try
            {
                return doc.Application.Username ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>The links in the model with their views and what each workbook looks like now.</summary>
        public static TgSnapshot Snapshot(Document doc, Action<int, int, string> progress = null)
        {
            var snap = new TgSnapshot { DocKey = DocKey(doc), DocTitle = doc.Title, ModelDir = ModelDir(doc) };
            snap.HasLegend = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Any(v => v.ViewType == ViewType.Legend && !v.IsTemplate);
            List<TgLink> links = TgStore.ReadAll(doc);
            for (int i = 0; i < links.Count; i++)
            {
                TgLink link = links[i];
                if (progress != null) progress(i, links.Count, "Checking " + link.ViewName);
                View view = FindView(doc, link);
                var status = new TgStatus { Link = link, ViewExists = view != null, ViewName = view != null ? view.Name : link.ViewName };
                status.Check = TgCore.Check(link, snap.ModelDir);
                if (view == null && status.Check.State != TgCheck.NoFile)
                {
                    status.Check.State = TgCheck.NoView;
                    status.Check.Note = "The view \"" + link.ViewName + "\" is no longer in the model. Update draws it again in a new view; Unlink removes the entry.";
                }
                snap.Items.Add(status);
            }
            TgBook.Release();
            TgLog.Write("snapshot: '" + snap.DocTitle + "', " + links.Count + " links, model dir '" + snap.ModelDir + "'; " +
                        string.Join(", ", snap.Items.GroupBy(s => s.Check.State).Select(g => g.Key + " " + g.Count())));
            return snap;
        }

        private static void Stamp(Document doc, TgLink link, View view, TgCheck check, TgTable table)
        {
            link.ViewUid = view.UniqueId;
            link.ViewName = view.Name;
            if (link.RangeKind != TgRange.Custom) link.RangeRef = table.Ref.ToString();
            link.SyncedFileUtc = check.FileUtc == null ? "" : TgCore.Stamp(check.FileUtc.Value);
            link.SyncedHash = table.Hash;
            link.SyncedAt = TgCore.NowText();
            link.SyncedBy = User(doc);
        }

        /// <summary>Reads the link's range, or fills the result with why it cannot be read.</summary>
        private static bool Read(TgLink link, string modelDir, TgResult result, out TgCheck check)
        {
            check = TgCore.Check(link, modelDir, true);
            if (check.Table != null) return true;
            result.Note = check.Note.Length > 0 ? check.Note : TgCheck.Label(check.State);
            return false;
        }

        /// <summary>A new view for the link, drawn from its workbook, and the link stored in the model. One transaction.</summary>
        public static TgResult Create(Document doc, TgLink link)
        {
            var result = new TgResult { Link = link, ViewName = link.ViewName };
            string dir = ModelDir(doc);
            // the relative form is worked out from where the model is now
            link.RelPath = TgCore.MakeRelative(dir, link.Path);
            if (link.RelPath.Length == 0) link.UseRelative = false;
            TgCheck check;
            bool read = Read(link, dir, result, out check);
            TgBook.Release();
            if (!read) return result;

            TgLink work = link.Copy();
            using (Transaction t = Start(doc, "Table Gen - " + link.ViewName))
            {
                try
                {
                    var builder = new TgBuilder(doc);
                    View view = builder.CreateView(work.ViewType, work.ViewName);
                    int made = builder.Draw(view, check.Table, work.SizePct);
                    Stamp(doc, work, view, check, check.Table);
                    TgStore.Write(doc, work);
                    if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit rolled the change back.");
                    link.TakeFrom(work);
                    result.Ok = true;
                    result.ViewName = work.ViewName;
                    result.ViewId = view.Id.Value;
                    result.Note = string.Join(" ", builder.Notes);
                    TgLog.Write("create: '" + work.ViewName + "' (" + work.ViewType + ") from '" + check.ResolvedPath + "' [" + work.Sheet + "!" +
                                check.Table.Ref + "] " + check.Table.Rows + "x" + check.Table.Cols + ", " + made + " written" + (check.Table.Images.Count > 0 ? ", " + check.Table.Images.Count + " pictures" : "") +
                                (builder.Notes.Count > 0 ? "; notes: " + result.Note : ""));
                }
                catch (Exception err)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    result.Note = err is TgException ? err.Message : "Revit refused the change: " + err.Message;
                    TgLog.Write("create: '" + link.ViewName + "' failed: " + err);
                }
            }
            return result;
        }

        /// <summary>
        /// Draws each link's view again from its workbook. With <paramref name="onlyChanged"/>, a link whose range is the
        /// same as when it was last drawn is skipped (the open-document sync). A link whose view was deleted gets a new one.
        /// </summary>
        public static List<TgResult> Update(Document doc, IList<TgLink> links, bool onlyChanged,
                                            Action<int, int, string> progress = null, Func<bool> cancelled = null)
        {
            var results = new List<TgResult>();
            string dir = ModelDir(doc);
            var builder = new TgBuilder(doc);
            using (var group = new TransactionGroup(doc, "Table Gen - Update " + links.Count + TgCore.Plural(links.Count, " table", " tables")))
            {
                bool wrote = false;
                group.Start();
                for (int i = 0; i < links.Count; i++)
                {
                    TgLink link = links[i];
                    var result = new TgResult { Link = link, ViewName = link.ViewName };
                    results.Add(result);
                    if (cancelled != null && cancelled())
                    {
                        result.Skipped = true;
                        result.Note = "Cancelled";
                        continue;
                    }
                    if (progress != null) progress(i, links.Count, "Updating " + link.ViewName);

                    TgCheck check;
                    if (!Read(link, dir, result, out check)) continue;
                    View view = FindView(doc, link);
                    if (onlyChanged && view != null && check.State == TgCheck.Ok)
                    {
                        result.Skipped = true;
                        result.Ok = true;
                        continue;
                    }

                    TgLink work = link.Copy();
                    builder.Notes.Clear();
                    using (Transaction t = Start(doc, "Table Gen - " + link.ViewName))
                    {
                        try
                        {
                            bool remade = view == null;
                            if (remade) view = builder.CreateView(work.ViewType, work.ViewName);
                            int made = builder.Draw(view, check.Table, work.SizePct);
                            Stamp(doc, work, view, check, check.Table);
                            TgStore.Write(doc, work);
                            if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit rolled the change back.");
                            link.TakeFrom(work);
                            wrote = true;
                            result.Ok = true;
                            result.ViewName = work.ViewName;
                            result.ViewId = view.Id.Value;
                            result.Note = (remade ? "The view had been deleted: drawn in a new one. " : "") + string.Join(" ", builder.Notes);
                            TgLog.Write("update: '" + work.ViewName + "' [" + work.Sheet + "!" + check.Table.Ref + "] " + check.Table.Rows + "x" +
                                        check.Table.Cols + ", " + made + " written" + (check.Table.Images.Count > 0 ? ", " + check.Table.Images.Count + " pictures" : "") + (remade ? ", new view" : "") +
                                        (builder.Notes.Count > 0 ? "; notes: " + string.Join(" ", builder.Notes) : ""));
                        }
                        catch (Exception err)
                        {
                            if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                            builder = new TgBuilder(doc);   // the types it made went with the rollback
                            result.Note = err is TgException ? err.Message : "Revit refused the change: " + err.Message;
                            TgLog.Write("update: '" + link.ViewName + "' failed: " + err);
                        }
                    }
                }
                if (progress != null) progress(links.Count, links.Count, "Done");
                if (wrote) group.Assimilate();
                else group.RollBack();
            }
            TgBook.Release();
            return results;
        }

        /// <summary>Stores changes to links that need no redraw (Auto Sync, absolute / relative path). One transaction.</summary>
        public static string Save(Document doc, IList<TgLink> links, string what)
        {
            using (Transaction t = Start(doc, "Table Gen - " + what))
            {
                try
                {
                    foreach (TgLink link in links) TgStore.Write(doc, link);
                    return t.Commit() == TransactionStatus.Committed ? "" : "Revit rolled the change back.";
                }
                catch (Exception err)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    TgLog.Write("save: " + what + " failed: " + err);
                    return err.Message;
                }
            }
        }

        /// <summary>Removes links from the model; with <paramref name="deleteViews"/>, their views too. One transaction.</summary>
        public static string Remove(Document doc, IList<TgLink> links, bool deleteViews)
        {
            using (Transaction t = Start(doc, "Table Gen - " + (deleteViews ? "Delete " : "Unlink ") + links.Count + TgCore.Plural(links.Count, " table", " tables")))
            {
                try
                {
                    foreach (TgLink link in links)
                    {
                        if (deleteViews)
                        {
                            View view = FindView(doc, link);
                            if (view != null) doc.Delete(view.Id);
                        }
                        TgStore.Delete(doc, link);
                    }
                    if (t.Commit() != TransactionStatus.Committed) return "Revit rolled the change back.";
                    TgLog.Write((deleteViews ? "delete: " : "unlink: ") + string.Join(", ", links.Select(l => "'" + l.ViewName + "'")));
                    return "";
                }
                catch (Exception err)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    TgLog.Write("remove: failed: " + err);
                    return err.Message;
                }
            }
        }

        /// <summary>Renames a link's view (a number is added if the name is taken) and stores the name. One transaction.</summary>
        public static string RenameView(Document doc, TgLink link, string name)
        {
            View view = FindView(doc, link);
            if (view == null) return "";
            using (Transaction t = Start(doc, "Table Gen - Rename view"))
            {
                try
                {
                    new TgBuilder(doc).Rename(view, name);
                    link.ViewName = view.Name;
                    TgStore.Write(doc, link);
                    return t.Commit() == TransactionStatus.Committed ? "" : "Revit rolled the change back.";
                }
                catch (Exception err)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    return err.Message;
                }
            }
        }
    }

    /// <summary>
    /// Sync on open. When a project is opened its links are looked at, and every table set to Auto Sync whose range has
    /// changed in Excel is drawn again. The work is not done inside Revit's DocumentOpened event but on the first idle
    /// moment after it, when the model is fully open and a transaction is always allowed. A model with no links costs one
    /// schema lookup. Switched off per PC with autosync=0 in table_gen.txt (the Auto sync on open tick in the window).
    /// </summary>
    public static class TgAutoSync
    {
        private static readonly List<Document> Pending = new List<Document>();
        private static UIControlledApplication host;
        private static bool idling;

        /// <summary>Shows the outcome: title, lines, and whether anything failed. Set by the UI layer.</summary>
        public static Action<string, List<string>, bool> Notify;

        public static void Register(UIControlledApplication app)
        {
            host = app;
            app.ControlledApplication.DocumentOpened += OnOpened;
        }

        private static void OnOpened(object sender, DocumentOpenedEventArgs args)
        {
            try
            {
                Document doc = args.Document;
                if (doc == null || doc.IsFamilyDocument || doc.IsLinked || doc.IsReadOnly) return;
                if (!TgSettings.GetBool("autosync")) return;
                if (!TgStore.HasAny(doc)) return;
                Pending.Add(doc);
                if (!idling && host != null)
                {
                    host.Idling += OnIdling;
                    idling = true;
                }
            }
            catch (Exception err)
            {
                TgLog.Write("autosync: open hook failed: " + err.Message);
            }
        }

        private static void OnIdling(object sender, IdlingEventArgs args)
        {
            try
            {
                host.Idling -= OnIdling;
            }
            catch (Exception)
            {
            }
            idling = false;
            List<Document> docs = Pending.ToList();
            Pending.Clear();
            foreach (Document doc in docs)
            {
                try
                {
                    if (doc == null || !doc.IsValidObject || doc.IsReadOnly || doc.IsModifiable) continue;
                    Run(doc);
                }
                catch (Exception err)
                {
                    TgLog.Write("autosync: failed: " + err);
                }
            }
        }

        public static void Run(Document doc)
        {
            List<TgLink> links = TgStore.ReadAll(doc).Where(l => l.AutoSync).ToList();
            if (links.Count == 0) return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            List<TgResult> results = TgSync.Update(doc, links, true);
            List<TgResult> updated = results.Where(r => r.Ok && !r.Skipped).ToList();
            List<TgResult> failed = results.Where(r => !r.Ok).ToList();
            TgLog.Write("autosync: '" + doc.Title + "': " + links.Count + " auto-sync links, " + updated.Count + " updated, " +
                        results.Count(r => r.Skipped) + " unchanged, " + failed.Count + " failed, " + clock.Elapsed.TotalSeconds.ToString("0.00") + " s");
            if (updated.Count == 0 && failed.Count == 0) return;

            var lines = new List<string>();
            foreach (TgResult r in updated.Take(6)) lines.Add("Updated  " + r.ViewName);
            if (updated.Count > 6) lines.Add("... and " + (updated.Count - 6) + " more updated");
            foreach (TgResult r in failed.Take(4)) lines.Add("Not updated  " + r.ViewName + ": " + FirstLine(r.Note));
            if (failed.Count > 4) lines.Add("... and " + (failed.Count - 4) + " more not updated");
            string title = updated.Count > 0
                ? updated.Count + TgCore.Plural(updated.Count, " table", " tables") + " updated from Excel"
                : failed.Count + TgCore.Plural(failed.Count, " table", " tables") + " could not be updated";
            try
            {
                if (Notify != null) Notify(title, lines, failed.Count > 0);
            }
            catch (Exception err)
            {
                TgLog.Write("autosync: notice failed: " + err.Message);
            }
        }

        private static string FirstLine(string text)
        {
            string line = (text ?? "").Split('\n')[0].Trim();
            return line.Length > 90 ? line.Substring(0, 90) + "..." : line;
        }
    }
}
