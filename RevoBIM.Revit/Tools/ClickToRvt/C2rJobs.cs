using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.ClickToRvt
{
    /// <summary>
    /// Click to RVT Element - the jobs the window sends out through its ExternalEvent. Every Revit write in the tool is here,
    /// one transaction per placement, warnings swallowed, errors rolled back and reported in Revit's own words. Port of c2r_jobs.py.
    /// </summary>
    public static class C2rJobs
    {
        /// <summary>Warnings deleted; errors recorded so the status line can name them.</summary>
        internal sealed class Swallow : IFailuresPreprocessor
        {
            public readonly List<string> Errors = new List<string>();

            public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
            {
                try
                {
                    foreach (FailureMessageAccessor f in fa.GetFailureMessages())
                    {
                        if (f.GetSeverity() == FailureSeverity.Warning)
                        {
                            fa.DeleteWarning(f);
                        }
                        else
                        {
                            try
                            {
                                Errors.Add(f.GetDescriptionText());
                            }
                            catch (Exception)
                            {
                                Errors.Add("Revit error");
                            }
                        }
                    }
                }
                catch (Exception)
                {
                }
                return FailureProcessingResult.Continue;
            }
        }

        private static List<ElementId> Alive(Document doc, IEnumerable<ElementId> ids)
        {
            var output = new List<ElementId>();
            if (ids == null) return output;
            foreach (ElementId i in ids)
            {
                try
                {
                    if (doc.GetElement(i) != null) output.Add(i);
                }
                catch (Exception)
                {
                }
            }
            return output;
        }

        /// <summary>One undoable transaction: remove replace (a swap), create the candidate. Returns the ids that exist afterwards.</summary>
        public static List<ElementId> Place(Document doc, Candidate cand, Rec rec, Catalogue cat, Opts opts, C2rSettings st, Action<string> log, IEnumerable<ElementId> replace = null, List<string> notes = null)
        {
            // the placement and the joins to the runs already there are one undo step
            using (var tg = new TransactionGroup(doc, "RevoBIM Click to RVT Element"))
            {
                tg.Start();
                try
                {
                    List<ElementId> ids = PlaceOnly(doc, cand, rec, cat, opts, st, log, replace);
                    if (opts.Connect && C2rConnect.IsRunKind(cand.Kind))
                    {
                        try
                        {
                            C2rConnect.Outcome joined = C2rConnect.Run(doc, ids, st, log);
                            ids.AddRange(joined.Added);
                            if (notes != null) notes.AddRange(joined.Notes);
                        }
                        catch (Exception ex)
                        {
                            log("connect failed: " + ex);
                        }
                        ids = Alive(doc, ids);
                    }
                    tg.Assimilate();
                    return ids;
                }
                catch (Exception)
                {
                    try
                    {
                        if (tg.HasStarted() && !tg.HasEnded()) tg.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    throw;
                }
            }
        }

        private static List<ElementId> PlaceOnly(Document doc, Candidate cand, Rec rec, Catalogue cat, Opts opts, C2rSettings st, Action<string> log, IEnumerable<ElementId> replace)
        {
            var sw = new Swallow();
            List<ElementId> ids;
            TransactionStatus status;
            using (var t = new Transaction(doc, "RevoBIM Click to RVT Element"))
            {
                FailureHandlingOptions opt = t.GetFailureHandlingOptions();
                opt.SetFailuresPreprocessor(sw);
                t.SetFailureHandlingOptions(opt);
                t.Start();
                try
                {
                    List<ElementId> old = Alive(doc, replace);
                    if (old.Count > 0) doc.Delete(old);
                    var pl = new C2rBuild.Placement(doc, cat, opts, st, log);
                    ids = C2rBuild.Create(pl, cand, rec);
                    status = t.Commit();
                }
                catch (Exception)
                {
                    try
                    {
                        if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    throw;
                }
            }
            if (status != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit refused it: " + (sw.Errors.Count > 0 ? string.Join("; ", sw.Errors) : status.ToString()));
            ids = Alive(doc, ids);
            if (ids.Count == 0) throw new InvalidOperationException("Revit accepted the transaction but the element is not there");
            return ids;
        }

        /// <summary>What the type chooser may offer: the kind that was named, or on Auto every kind the model has a type for.</summary>
        public static Opts FitOpts(Opts opts, Catalogue cat)
        {
            string kind = string.IsNullOrEmpty(opts.Kind) ? "auto" : opts.Kind;
            Opts output = opts.Copy();
            if (kind == "auto")
            {
                output.Enabled = C2rCore.KindKeys.Where(cat.Has).ToList();
                output.Told = false;
            }
            else
            {
                output.Enabled = new List<string> { kind };
                output.Told = true;
            }
            return output;
        }

        private static string Msg(Exception ex) => ex.Message;

        /// <summary>
        /// Drag a box round some scan points, work out what they are (or take the user's word for it), choose the closest type
        /// and size, (place). Cancelled on Escape.
        /// </summary>
        public static RunResult BoxJob(UIApplication uiapp, Opts opts, C2rSettings st, Action<string> log)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null) return new RunResult { Error = "No model is open" };
            Document doc = uidoc.Document;
            View view = uidoc.ActiveGraphicalView ?? uidoc.ActiveView;
            List<Autodesk.Revit.DB.PointCloudInstance> clouds = C2rCloud.VisibleClouds(doc, view);
            if (clouds.Count == 0)
            {
                if (C2rCloud.CloudsIn(doc).Count > 0) return new RunResult { Error = "No point cloud is showing in this view" };
                return new RunResult { Error = "There is no point cloud in this model" };
            }
            string kind = string.IsNullOrEmpty(opts.Kind) ? "auto" : opts.Kind;
            string vkind;
            try
            {
                vkind = C2rCloud.ViewKind(view);
            }
            catch (CloudError ex)
            {
                // nothing has been asked of the user yet: this must not ask to be tried again
                log("view refused: " + Msg(ex));
                return new RunResult { Error = Msg(ex) };
            }
            Region region;
            ViewInfo frame;
            try
            {
                Tuple<Region, ViewInfo> rf = C2rCloud.PickFence(uidoc, doc, view, vkind, clouds, st, log);
                region = rf.Item1;
                frame = rf.Item2;
            }
            catch (CloudError ex)
            {
                log("selection refused: " + Msg(ex));
                return new RunResult { Error = Msg(ex), Retry = true };
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return new RunResult { Cancelled = true };
            }
            Stopwatch t0 = Stopwatch.StartNew();
            var harv = new C2rCloud.MultiHarvester(doc, clouds, (int)st.Num("max_points"), log);
            List<Vec> pts;
            double spacing;
            try
            {
                pts = C2rCore.ReadSelection(harv.Fence, ref region, st.Num("spacing_mm"), out spacing, log);
            }
            catch (CloudError ex)
            {
                log("cloud: " + Msg(ex));
                return new RunResult { Error = Msg(ex) };
            }
            log(string.Format(CultureInfo.InvariantCulture, "selection: {0} points at {1:0} mm from {2} cloud(s), told it is: {3}", pts.Count, spacing, clouds.Count, kind));
            Catalogue cat = C2rBuild.ReadCatalogue(doc, st);
            List<double> widths = cat.Get("wall").Select(t => t.Width).ToList();
            List<Rec> recs;
            try
            {
                recs = C2rFit.FitSelection(pts, region, frame, kind, cat.Levels, st, widths, harv.Harvest, opts.Follow, log, opts.Square);
            }
            catch (RecogniseError ex)
            {
                log("not recognised: " + Msg(ex));
                return new RunResult { Error = Msg(ex), Retry = true, Npts = pts.Count };
            }
            log(string.Format(CultureInfo.InvariantCulture, "recognised in {0:0.0} s, {1} harvests: {2}", t0.Elapsed.TotalSeconds, harv.Calls,
                string.Join(" | ", recs.Select(C2rCore.Describe))));
            List<Candidate> cands = C2rFit.Rank(recs, cat, FitOpts(opts, cat), st);
            foreach (Candidate c in cands)
                log(string.Format(CultureInfo.InvariantCulture, "  candidate {0}: {1} [{2}] err {3:0.0} score {4:0.0}", c.Kind, c.Text, c.Type.Name, c.Err, c.Score));
            var res = new RunResult { Doc = doc, Recs = recs, Cands = cands, Cat = cat, Placed = null, Npts = pts.Count };
            if (cands.Count == 0)
            {
                string what = kind == "auto" ? "element" : C2rCore.KindLabel(kind).ToLowerInvariant();
                res.Error = C2rCore.Describe(recs[0]) + " - but this model has no " + what + " type to place it with";
                return res;
            }
            if (opts.AutoPlace)
            {
                try
                {
                    res.Ids = Place(doc, cands[0], cands[0].Rec, cat, opts, st, log, null, res.Notes);
                    res.Placed = 0;
                }
                catch (Exception ex)
                {
                    res.Error = cands[0].Text + " not placed: " + Msg(ex);
                    log("place failed: " + ex);
                }
            }
            return res;
        }

        /// <summary>Place (or swap to) candidate index of the last recognition.</summary>
        public static RunResult PlaceJob(UIApplication uiapp, RunResult last, int index, Opts opts, C2rSettings st, Action<string> log)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            ModelGuard.RequireSame(last.Doc, doc);
            Candidate cand = last.Cands[index];
            var notes = new List<string>();
            List<ElementId> ids = Place(doc, cand, cand.Rec, last.Cat, opts, st, log, last.Ids, notes);
            return new RunResult { Ids = ids, Placed = index, Notes = notes };
        }

        /// <summary>Join the open ends of the runs selected in Revit to the runs near them: one undo step.</summary>
        public static C2rConnect.Outcome ConnectJob(UIApplication uiapp, C2rSettings st, Action<string> log)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null) throw new InvalidOperationException("No model is open");
            Document doc = uidoc.Document;
            List<ElementId> runs = uidoc.Selection.GetElementIds().Where(i => C2rConnect.IsRun(doc.GetElement(i))).ToList();
            if (runs.Count == 0) throw new InvalidOperationException("Select the pipes, ducts, trays or conduits to connect in Revit first");
            log("connect selected: " + runs.Count + " runs");
            using (var tg = new TransactionGroup(doc, "RevoBIM Click to RVT Element - connect runs"))
            {
                tg.Start();
                try
                {
                    C2rConnect.Outcome output = C2rConnect.Run(doc, runs, st, log);
                    if (output.Made > 0) tg.Assimilate();
                    else tg.RollBack();
                    return output;
                }
                catch (Exception)
                {
                    try
                    {
                        if (tg.HasStarted() && !tg.HasEnded()) tg.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    throw;
                }
            }
        }

        public static int SelectJob(UIApplication uiapp, Document readFrom, IEnumerable<ElementId> ids)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            ModelGuard.RequireSame(readFrom, uidoc.Document);
            List<ElementId> alive = Alive(uidoc.Document, ids);
            uidoc.Selection.SetElementIds(alive);
            if (alive.Count > 0)
            {
                try
                {
                    uidoc.ShowElements(alive);
                }
                catch (Exception)
                {
                }
            }
            return alive.Count;
        }

        public static int DeleteJob(UIApplication uiapp, Document readFrom, IEnumerable<ElementId> ids)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            ModelGuard.RequireSame(readFrom, doc);
            List<ElementId> alive = Alive(doc, ids);
            if (alive.Count == 0) return 0;
            using (var t = new Transaction(doc, "RevoBIM Click to RVT Element - delete"))
            {
                t.Start();
                try
                {
                    doc.Delete(alive);
                    t.Commit();
                }
                catch (Exception)
                {
                    t.RollBack();
                    throw;
                }
            }
            return alive.Count;
        }
    }
}
