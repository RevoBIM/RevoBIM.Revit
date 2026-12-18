using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.NightShift
{
    /// <summary>Opening a model for Night Shift and leaving it again: a new local file of a central model, synchronised and relinquished at the end.</summary>
    internal static class NsModels
    {
        /// <summary>What this user had borrowed in the central model before the run touched it: work that is somewhere else, not synchronised yet.</summary>
        internal sealed class Borrowed
        {
            internal int Count;
            /// <summary>Every element was looked at.</summary>
            internal bool Whole;
            internal bool Nothing { get { return Whole && Count == 0; } }
            public override string ToString() { return "already borrowed by this user: " + Count + (Whole ? "" : " so far, and not everything could be checked"); }
        }

        internal static Document Open(UIApplication uiapp, NsJob job, Action<string> say)
        {
            var app = uiapp.Application;
            NsModel model = job.Model;
            var options = new OpenOptions();
            if (model.IsCloud)
            {
                if (!Autodesk.Revit.ApplicationServices.Application.IsLoggedIn) throw new InvalidOperationException("Revit is not signed in to Autodesk. Open Revit, sign in, and keep it signed in.");
                ModelPath cloud = ModelPathUtils.ConvertCloudGUIDsToCloudPath(model.Region, new Guid(model.Project), new Guid(model.Model));
                options.SetOpenWorksetsConfiguration(Worksets(app, cloud, job.Shift, model, new LeaveConflicts(), job.Log, say));
                return app.OpenDocumentFile(cloud, options, new LeaveConflicts());
            }

            string path = model.Path;
            bool server = path.StartsWith("RSN:", StringComparison.OrdinalIgnoreCase);
            bool workshared = server;
            if (!server)
            {
                if (!File.Exists(path)) throw new FileNotFoundException("The model is not there: " + path);
                BasicFileInfo info = BasicFileInfo.Extract(path);
                job.Log("saved in Revit " + info.Format + ", central " + info.IsCentral + ", local " + info.IsLocal + ", workshared " + info.IsWorkshared + ", " + (new FileInfo(path).Length >> 20) + " MB");
                workshared = info.IsWorkshared;
                if (info.IsLocal)
                {
                    // Somebody's own local file: theirs is left alone and a new one is made from its central.
                    string central = info.CentralPath ?? "";
                    if (!central.StartsWith("RSN:", StringComparison.OrdinalIgnoreCase) && !File.Exists(central))
                        throw new InvalidOperationException("This is a local file and its central model could not be reached: " + (central.Length > 0 ? central : "no path in the file") + ". For a model on Autodesk Docs, add it with the Night Shift button in Revit.");
                    job.Log("a local file, so its central is used: " + central);
                    path = central;
                    if (File.Exists(central)) info = BasicFileInfo.Extract(central);
                }
                // Saving it would upgrade it for everyone, which is not something to do at night.
                if (info.Format.Length > 0 && info.Format != app.VersionNumber)
                    throw new InvalidOperationException("The model is saved in Revit " + info.Format + " and this is Revit " + app.VersionNumber + ". It was not opened, so it is not upgraded.");
            }
            ModelPath source = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
            if (!workshared) return app.OpenDocumentFile(source, options);

            // Named as the central is, so file names and folders that use the model's name come out the same every night.
            say("Making a new local file");
            Directory.CreateDirectory(job.LocalFolder);
            ModelPath local = ModelPathUtils.ConvertUserVisiblePathToModelPath(Path.Combine(job.LocalFolder, path.Substring(path.LastIndexOfAny(new[] { '\\', '/' }) + 1)));
            WorksharingUtils.CreateNewLocal(source, local);
            say("Opening " + model.Name);
            options.DetachFromCentralOption = DetachFromCentralOption.DoNotDetach;
            options.SetOpenWorksetsConfiguration(Worksets(app, source, job.Shift, model, new LeaveConflicts(), job.Log, say));
            return app.OpenDocumentFile(local, options);
        }

        /// <summary>
        /// Which worksets to open. Choosing by name needs the model's worksets before it opens: they are kept from the last time it was open
        /// (Ns.KeptWorksets), as asking Revit for them (GetUserWorksetInfo) downloads the model from Autodesk Docs first, with Revit frozen
        /// and no progress bar while it does. Only the first time, with nothing kept, is Revit asked.
        /// </summary>
        internal static WorksetConfiguration Worksets(Autodesk.Revit.ApplicationServices.Application app, ModelPath path, NsShift shift, NsModel model, IOpenFromCloudCallback conflicts, Action<string> log, Action<string> say)
        {
            switch (shift.Worksets)
            {
                case NsShift.AllClosed: return new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets);
                case NsShift.LastViewed: return new WorksetConfiguration(WorksetConfigurationOption.OpenLastViewed);
                case NsShift.Filter:
                case NsShift.Only:
                    List<KeyValuePair<int, string>> every = Known(app, path, model, conflicts, log, say);
                    List<KeyValuePair<int, string>> opened;
                    if (shift.Worksets == NsShift.Filter)
                    {
                        opened = every.Where(one => shift.Opens(one.Value)).ToList();
                        log(shift.WorksetsText() + ": " + opened.Count + " of " + every.Count + " opened. Open: " + string.Join(", ", opened.Select(one => one.Value)) + ". Closed: " + string.Join(", ", every.Where(one => !shift.Opens(one.Value)).Select(one => one.Value)));
                        if (opened.Count == 0 && every.Count > 0) log("NO WORKSET is opened by the filter, so every one is closed");
                    }
                    else
                    {
                        var wanted = new HashSet<string>(shift.WorksetNames.Split(';').Select(name => name.Trim()).Where(name => name.Length > 0), StringComparer.OrdinalIgnoreCase);
                        opened = every.Where(one => wanted.Contains(one.Value)).ToList();
                        foreach (string name in wanted.Where(name => opened.All(one => !string.Equals(one.Value, name, StringComparison.OrdinalIgnoreCase)))) log("NO WORKSET CALLED " + name);
                        if (opened.Count == 0) throw new InvalidOperationException("None of the chosen worksets is in this model: " + shift.WorksetNames);
                    }
                    var chosen = new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets);
                    if (opened.Count > 0) chosen.Open(opened.Select(one => new WorksetId(one.Key)).ToList());
                    return chosen;
                default: return new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets);
            }
        }

        private static List<KeyValuePair<int, string>> Known(Autodesk.Revit.ApplicationServices.Application app, ModelPath path, NsModel model, IOpenFromCloudCallback conflicts, Action<string> log, Action<string> say)
        {
            List<KeyValuePair<int, string>> kept = Ns.KeptWorksets(model);
            if (kept != null && kept.Count > 0)
            {
                log("worksets as kept from the last time it was open: " + kept.Count);
                return kept;
            }
            Stopwatch clock = Stopwatch.StartNew();
            List<KeyValuePair<int, string>> read;
            if (model.IsCloud)
            {
                // Not GetUserWorksetInfo: on Autodesk Docs it downloads the model's whole permission history first, piece by piece, with
                // Revit frozen for many minutes (a wake-up was closed as Not Responding). Opened once with every workset closed, which
                // is quick and shows Revit's own progress, its worksets are read and it is closed again, to be opened with the chosen ones.
                say("Opening it once with every workset closed, to see which worksets it has (only the first time)");
                var look = new OpenOptions();
                look.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets));
                Document doc = app.OpenDocumentFile(path, look, conflicts);
                try { read = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).Select(one => new KeyValuePair<int, string>(one.Id.IntegerValue, one.Name)).ToList(); }
                finally { doc.Close(false); }
            }
            else
            {
                say("Reading the model's worksets");
                read = WorksharingUtils.GetUserWorksetInfo(path).Select(one => new KeyValuePair<int, string>(one.Id.IntegerValue, one.Name)).ToList();
            }
            log("worksets read from the model in " + clock.Elapsed.TotalSeconds.ToString("0.0", Ns.Inv) + " s: " + read.Count);
            Ns.KeepWorksets(model, read);
            return read;
        }

        /// <summary>
        /// Once it is open: its worksets now, for next time. One that is new since they were kept was closed this time, as it was not known;
        /// the log says so, and next time it is opened or not by its name.
        /// </summary>
        internal static void RememberWorksets(Document doc, NsModel model, NsShift shift, Action<string> log)
        {
            try
            {
                if (!doc.IsWorkshared) return;
                List<KeyValuePair<int, string>> now = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).Select(one => new KeyValuePair<int, string>(one.Id.IntegerValue, one.Name)).ToList();
                List<KeyValuePair<int, string>> kept = Ns.KeptWorksets(model) ?? new List<KeyValuePair<int, string>>();
                List<string> fresh = now.Where(one => kept.All(old => old.Key != one.Key)).Select(one => one.Value).ToList();
                if (kept.Count > 0 && fresh.Count > 0 && (shift.Worksets == NsShift.Filter || shift.Worksets == NsShift.Only))
                    log("NEW WORKSETS since last time, closed this time and chosen by name from the next: " + string.Join(", ", fresh));
                Ns.KeepWorksets(model, now);
            }
            catch (Exception error) { log("the worksets could not be kept for next time: " + error.Message); }
        }

        /// <summary>A cloud model with changes of its own on this computer that clash with the central: not for a program to decide.</summary>
        private sealed class LeaveConflicts : IOpenFromCloudCallback
        {
            public OpenConflictResult OnOpenConflict(OpenConflictScenario scenario) { return OpenConflictResult.Cancel; }
        }

        internal static Borrowed ReadBorrowed(Document doc)
        {
            var found = new Borrowed { Whole = true };
            Stopwatch clock = Stopwatch.StartNew();
            try
            {
                var everything = new FilteredElementCollector(doc).WherePasses(new LogicalOrFilter(new ElementIsElementTypeFilter(true), new ElementIsElementTypeFilter(false)));
                foreach (ElementId id in everything.ToElementIds())
                {
                    if (WorksharingUtils.GetCheckoutStatus(doc, id) == CheckoutStatus.OwnedByCurrentUser) found.Count++;
                    if (clock.Elapsed < TimeSpan.FromMinutes(2)) continue;
                    found.Whole = false;
                    break;
                }
            }
            catch (Exception) { found.Whole = false; }
            return found;
        }

        internal static NsOutcome Leave(Document doc, NsShift shift, Borrowed before, bool stopped, Action<string> log)
        {
            if (!doc.IsWorkshared)
            {
                if (shift.Finish != NsShift.Sync || stopped) return new NsOutcome { Ok = true, Message = "Closed without saving" + (stopped ? ", as the shift was stopped" : "") };
                if (!doc.IsModified) return new NsOutcome { Ok = true, Message = "Closed. Nothing had changed, so there was nothing to save" };
                if (doc.IsReadOnly) return new NsOutcome { Message = "Not saved: the file is read only or open somewhere else" };
                doc.Save(new SaveOptions { Compact = shift.Compact });
                return new NsOutcome { Ok = true, Message = "Saved" };
            }

            bool mine = before == null || !before.Nothing;
            var keep = new RelinquishOptions(!mine);
            var waiting = new TransactWithCentralOptions();
            waiting.SetLockCallback(new WaitAWhile());
            string kept = "You had elements borrowed before it began (" + (before == null ? "not checked" : before.Count.ToString("N0", Ns.Inv)) + (before != null && before.Whole ? "" : " found, not everything could be checked") + "), so nothing was relinquished: synchronise your own copy first";
            if (shift.Finish != NsShift.Sync || stopped)
            {
                // Exports undo their changes but can leave elements borrowed.
                if (!mine)
                    try { WorksharingUtils.RelinquishOwnership(doc, keep, waiting); }
                    catch (Exception error) { log("nothing relinquished: " + error.Message); }
                return new NsOutcome { Ok = true, Message = "Closed without synchronising" + (stopped ? ", as the shift was stopped" : "") };
            }
            // The local copy of a cloud model is the one the user works in, so a sync would send their unfinished work too.
            if (mine && doc.IsModelInCloud) return new NsOutcome { Message = "Not synchronised. " + kept };
            var options = new SynchronizeWithCentralOptions { Comment = shift.Comment, Compact = shift.Compact, SaveLocalBefore = true, SaveLocalAfter = true };
            options.SetRelinquishOptions(keep);
            doc.SynchronizeWithCentral(waiting, options);
            return mine ? new NsOutcome { Message = "Synchronised. " + kept } : new NsOutcome { Ok = true, Message = "Synchronised with central and relinquished" };
        }

        /// <summary>Somebody else is synchronising: wait, but not all night.</summary>
        private sealed class WaitAWhile : ICentralLockedCallback
        {
            private readonly Stopwatch clock = Stopwatch.StartNew();
            public bool ShouldWaitForLockAvailability() { return clock.Elapsed < TimeSpan.FromMinutes(20); }
        }
    }
}
