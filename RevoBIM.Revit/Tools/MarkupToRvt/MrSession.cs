using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.MarkupToRvt
{
    /// <summary>
    /// An open project's link with the Markup to RVT app: sends plans and the catalogue into the project's job folder (MrJob.cs), opens the app
    /// on it, and answers what the app asks while the project is open. Everything here only reads the model.
    /// </summary>
    internal sealed class MrSession
    {
        private static readonly List<MrSession> Sessions = new List<MrSession>();
        private static bool hooked;

        private readonly Document doc;
        private ExternalEvent askEvent;
        private FileSystemWatcher watcher;
        internal string Folder { get; }

        private MrSession(Document doc) { this.doc = doc; Folder = MrJob.FolderFor(doc.Title, Where(doc)); }

        /// <summary>What tells this model from every other: the same for every user of a central or cloud model.</summary>
        private static string Where(Document doc)
        {
            try
            {
                if (doc.IsModelInCloud) return doc.GetCloudModelPath().GetModelGUID().ToString();
                if (doc.IsWorkshared && !doc.IsDetached)
                {
                    ModelPath central = doc.GetWorksharingCentralModelPath();
                    if (central != null) return ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException error) { MrLog.Write("where the model is: " + error.Message); }
            return string.IsNullOrEmpty(doc.PathName) ? "not saved: " + doc.Title : doc.PathName;
        }

        /// <summary>Must be called from a command.</summary>
        internal static MrSession For(UIApplication uiapp, Document doc)
        {
            End(one => !one.doc.IsValidObject);
            MrSession session = Sessions.FirstOrDefault(one => one.doc.Equals(doc));
            // Saved as another file since: a different job.
            if (session != null && session.Folder == MrJob.FolderFor(doc.Title, Where(doc))) { session.Listen(uiapp); return session; }
            if (session != null) End(one => one == session);
            if (!hooked)
            {
                // Closed, not Closing: the user can still say no to that.
                uiapp.Application.DocumentClosed += (s, e) => End(one => !one.doc.IsValidObject);
                hooked = true;
            }
            session = new MrSession(doc);
            session.askEvent = ExternalEvent.Create(new Answer(session));
            session.Listen(uiapp);
            Sessions.Add(session);
            MrLog.Write("==== " + MrLog.BuildInfo());
            MrLog.Write("link open: " + uiapp.Application.VersionName + " " + uiapp.Application.VersionBuild + " | " + doc.Title + " | " + session.Folder);
            return session;
        }

        private static void End(Func<MrSession, bool> which)
        {
            foreach (MrSession one in Sessions.Where(which).ToList())
            {
                Sessions.Remove(one);
                one.watcher?.Dispose();
                one.askEvent?.Dispose();
                MrFile.Delete(MrJob.LinkOf(one.Folder));
                MrLog.Write("link closed: " + one.Folder);
            }
        }

        private void Listen(UIApplication uiapp)
        {
            string asks = MrJob.AsksOf(Folder);
            if (watcher == null || !Directory.Exists(asks))
            {
                watcher?.Dispose();
                Directory.CreateDirectory(asks);
                MrAsk.Take(Folder); // what was asked while nobody listened
                watcher = new FileSystemWatcher(asks, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
                // An ask is written under another name and then renamed, so the rename is what counts.
                watcher.Created += (s, e) => askEvent?.Raise();
                watcher.Renamed += (s, e) => askEvent?.Raise();
                watcher.EnableRaisingEvents = true;
            }
            MrFile.Write(MrJob.LinkOf(Folder), MrLink.Mine(uiapp.Application.VersionName));
        }

        internal MrJob Job { get { return MrFile.Read<MrJob>(MrJob.FileOf(Folder)); } }

        /// <summary>When a plan was last sent, or null.</summary>
        internal string SentOn(ViewPlan view) { return MrFile.Read<MrPlan>(MrJob.PlanOf(Folder, MrJob.KeyFor(view.UniqueId)))?.Sent; }

        /// <summary>Sends plans, adding them to those already there, and the catalogue. Gives the plans that went; null when it was stopped.</summary>
        internal List<MrPlan> Send(UIApplication uiapp, List<ViewPlan> plans, Action<string> say, Func<bool> stopped)
        {
            var sent = new List<MrPlan>();
            foreach (ViewPlan view in plans)
            {
                say("Plan " + (sent.Count + 1) + " of " + plans.Count + ": " + view.Name);
                if (stopped()) return null;
                MrPlan plan = MrPlanReader.Send(doc, view, Folder, stopped);
                if (plan == null) return null;
                sent.Add(plan);
            }
            say("Reading the project's systems, types and families");
            if (stopped()) return null;
            MrFile.Write(MrJob.CatalogueOf(Folder), MrStockReader.Read(doc));

            // The job last: the app shows what it names.
            MrJob job = Job ?? new MrJob();
            job.Schema = MrJob.CurrentSchema;
            job.Project = doc.Title;
            job.Model = string.IsNullOrEmpty(doc.PathName) ? "Not saved yet" : doc.PathName;
            job.Revit = uiapp.Application.VersionName;
            job.Sent = MrJob.Now();
            foreach (string key in plans.Select(view => MrJob.KeyFor(view.UniqueId))) if (!job.Plans.Contains(key)) job.Plans.Add(key);
            MrFile.Write(MrJob.FileOf(Folder), job);
            return sent;
        }

        // ============================================================ the app

        private const string ExeName = "RevoBIM.MarkupToRvt.exe";

        /// <summary>Beside the per-version folders of the add-in. Empty when it is not installed.</summary>
        internal static string FindExe()
        {
            string beside = Path.GetDirectoryName(typeof(MrSession).Assembly.Location) ?? "", roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return new[] { Path.GetFullPath(Path.Combine(beside, "..", "MarkupToRvtApp", ExeName)), Path.Combine(roaming, "RevoBIM", "MarkupToRvtApp", ExeName) }.FirstOrDefault(File.Exists) ?? "";
        }

        /// <summary>Opens the app on this job. One that is open already is told to show it.</summary>
        internal void Open()
        {
            string exe = FindExe();
            if (exe.Length == 0) throw new FileNotFoundException("The Markup to RVT app is not on this computer. The plans were kept, and are there once it is installed.");
            Process.Start(new ProcessStartInfo(exe, "--job \"" + Folder + "\"") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })?.Dispose();
        }

        // ============================================================ answers

        private sealed class Answer : IExternalEventHandler
        {
            private readonly MrSession session;
            internal Answer(MrSession session) { this.session = session; }
            public string GetName() { return "RevoBIM Markup to RVT"; }

            public void Execute(UIApplication app)
            {
                try
                {
                    if (!session.doc.IsValidObject) return;
                    foreach (MrAsk ask in MrAsk.Take(session.Folder))
                    {
                        var answer = new MrAnswer { Id = ask.Id, Verb = ask.Verb };
                        try { session.Do(app, ask, answer); }
                        catch (Exception error) { answer.Ok = false; answer.Text = error.Message; MrLog.Write("asked for " + ask.Verb + ", failed: " + error); }
                        answer.Send(session.Folder);
                    }
                }
                catch (Exception error) { MrLog.Write("what the app asked for failed: " + error); }
            }
        }

        private void Do(UIApplication app, MrAsk ask, MrAnswer answer)
        {
            switch (ask.Verb)
            {
                case MrAsk.Pictures:
                    int made = 0;
                    foreach (long id in (ask.Ids ?? new List<long>()).Take(60))
                    {
                        try { if (MrStockReader.Picture(doc, id, MrJob.PictureOf(Folder, id))) made++; }
                        catch (Exception error) { MrLog.Write("no picture for " + id + ": " + error.Message); }
                    }
                    answer.Ok = true;
                    answer.Text = made + " pictures";
                    return;
                case MrAsk.Catalogue:
                    MrStock stock = MrStockReader.Read(doc);
                    // A family loaded again may look different: its picture is asked for again.
                    string pictures = Path.GetDirectoryName(MrJob.PictureOf(Folder, 0));
                    if (Directory.Exists(pictures)) foreach (string file in Directory.GetFiles(pictures, "*.png")) MrFile.Delete(file);
                    MrFile.Write(MrJob.CatalogueOf(Folder), stock);
                    answer.Ok = true;
                    answer.Text = stock.Families.Count + " family types and " + stock.Systems.Count + " system types read.";
                    return;
                case MrAsk.Plan:
                    var view = doc.GetElement(ask.View ?? "") as ViewPlan;
                    if (view == null || view.IsTemplate || view.GenLevel == null) { answer.Text = "That plan is no longer in the project."; return; }
                    MrPlan plan = MrPlanReader.Send(doc, view, Folder, () => false);
                    answer.Ok = true;
                    answer.Text = plan.Name + " is up to date.";
                    return;
                default:
                    answer.Text = "This add-in (Markup to RVT " + MrLog.Version + ") does not know \"" + ask.Verb + "\". Update RevoBIM Tools.";
                    return;
            }
        }
    }
}
