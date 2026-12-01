using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace RevoBIM.Tools.SheetManager
{
    /// <summary>A duplicate job the builder window puts together.</summary>
    public sealed class ShtmDupJob
    {
        public List<ShtmBatch> Batches;
        public List<string> NameParams;
        public Action<int, int, int, string> Progress;
        public Action<ShtmCore.SheetPreview, long?, string> OnSheet;
        public Action<ShtmDupReport> Done;
        public bool Debug;
        public Document Doc;
    }

    public sealed class ShtmEditJob
    {
        public List<ShtmEditStore.Job> Edits;
        public Document Doc;
        public bool Debug;
    }

    public static class ShtmJobs
    {
        /// <summary>
        /// The document a job was worked out against. A window can sit open while another project is made active; ids from one
        /// document name the wrong elements in another, so a closed one is refused rather than swapped.
        /// </summary>
        public static Document JobDocument(UIApplication app, Document doc, out string refused)
        {
            refused = null;
            if (doc == null)
            {
                try
                {
                    return app.ActiveUIDocument.Document;
                }
                catch (Exception)
                {
                    refused = "no document is open";
                    return null;
                }
            }
            try
            {
                if (!doc.IsValidObject)
                {
                    refused = "the project this was set up in has been closed - nothing was written";
                    return null;
                }
            }
            catch (Exception)
            {
            }
            return doc;
        }
    }

    /// <summary>Every duplicate leaves the window through here.</summary>
    public sealed class ShtmDuplicateHandler : IExternalEventHandler
    {
        public ShtmDupJob Job;
        public Action<ShtmDupReport> Done;
        public Action<int, int, int, string> Progress;

        public void Execute(UIApplication app)
        {
            ShtmDupJob job = Job;
            Job = null;
            if (job == null) return;
            ShtmDupReport report;
            try
            {
                string refused;
                Document doc = ShtmJobs.JobDocument(app, job.Doc, out refused);
                if (refused != null) throw new InvalidOperationException(refused);
                var duplicator = new ShtmDuplicator(doc) { Debug = job.Debug, OnSheet = job.OnSheet, Progress = job.Progress ?? Progress };
                report = duplicator.RunBatches(job.Batches, job.NameParams);
            }
            catch (Exception error)
            {
                ShtmCore.Log("duplicate failed: " + error);
                report = ShtmDupReport.Failed(error.Message);
            }
            foreach (Action<ShtmDupReport> callback in new[] { job.Done, Done })
            {
                if (callback == null) continue;
                try
                {
                    callback(report);
                }
                catch (Exception error)
                {
                    ShtmCore.Log("a results callback failed: " + error);
                }
            }
        }

        public string GetName()
        {
            return "RevoBIM Sheet Manager";
        }
    }

    /// <summary>Changing the active view is a request Revit only takes in its own context.</summary>
    public sealed class ShtmOpenSheetHandler : IExternalEventHandler
    {
        public long SheetId;

        public void Execute(UIApplication app)
        {
            long wanted = SheetId;
            SheetId = 0;
            if (wanted == 0) return;
            try
            {
                UIDocument uidoc = app.ActiveUIDocument;
                var element = uidoc.Document.GetElement(ShtmModel.NewId(wanted)) as View;
                if (element != null) uidoc.RequestViewChange(element);
            }
            catch (Exception error)
            {
                ShtmCore.Log("could not open the sheet: " + error.Message);
            }
        }

        public string GetName()
        {
            return "RevoBIM Sheet Manager - open a sheet";
        }
    }

    /// <summary>Writes the pending edits, in one transaction.</summary>
    public sealed class ShtmEditHandler : IExternalEventHandler
    {
        public ShtmEditJob Job;
        public Action<ShtmWrite.EditReport> Done;

        public void Execute(UIApplication app)
        {
            ShtmEditJob job = Job;
            Job = null;
            if (job == null) return;
            var report = new ShtmWrite.EditReport();
            try
            {
                string refused;
                Document doc = ShtmJobs.JobDocument(app, job.Doc, out refused);
                if (refused != null) throw new InvalidOperationException(refused);
                report = ShtmWrite.ApplyEdits(doc, job.Edits, job.Debug);
            }
            catch (Exception error)
            {
                report.Problems.Add("the edits were not applied: " + error.Message);
            }
            if (Done != null)
            {
                try
                {
                    Done(report);
                }
                catch (Exception error)
                {
                    ShtmCore.Log("edit results failed: " + error);
                }
            }
        }

        public string GetName()
        {
            return "RevoBIM Sheet Manager - apply edits";
        }
    }

    /// <summary>Revit's own dialogs, answered during a run and named afterwards. Hooked once and switched with a flag.</summary>
    public sealed class ShtmDialogGuard
    {
        public bool Active;
        public readonly List<string> Suppressed = new List<string>();
        private readonly UIApplication app;

        public ShtmDialogGuard(UIApplication app)
        {
            this.app = app;
            try
            {
                app.DialogBoxShowing += OnShowing;
            }
            catch (Exception)
            {
            }
        }

        private void OnShowing(object sender, DialogBoxShowingEventArgs args)
        {
            if (!Active) return;
            try
            {
                Suppressed.Add(args.DialogId);
            }
            catch (Exception)
            {
            }
            try
            {
                args.OverrideResult(1);
            }
            catch (Exception)
            {
            }
        }

        public void Unhook()
        {
            try
            {
                app.DialogBoxShowing -= OnShowing;
            }
            catch (Exception)
            {
            }
        }
    }
}
