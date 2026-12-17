using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.AutoRevCloud
{
    /// <summary>The run's options, taken from the settings once so a run cannot change under itself.</summary>
    public sealed class ArcOptions
    {
        public double MoveTol;          // feet
        public double AngleTol;         // radians
        public bool CloudRemoved;
        public List<string> ParamNames = new List<string>();
        public bool OnlyVisible;
        public double VisibleTolMm;     // paper mm
        public bool WriteComments;
        public int CommentItems;
        public double MergeMm;          // paper mm
        public double OffsetMm;         // paper mm
        public int MaxClouds;
        public bool ArcsOutward;
        public int DeepLimit;

        public static ArcOptions FromSettings()
        {
            return new ArcOptions
            {
                MoveTol = Math.Max(0.0, ArcSettings.GetDouble("move_tol_mm")) / ArcCore.MmPerFt,
                AngleTol = Math.Max(0.0, ArcSettings.GetDouble("rotate_tol_deg")) * Math.PI / 180.0,
                CloudRemoved = ArcSettings.GetBool("cloud_removed"),
                ParamNames = ArcSettings.GetBool("check_params") ? ArcCore.ParseList(ArcSettings.Get("compare_params")) : new List<string>(),
                OnlyVisible = ArcSettings.GetBool("only_visible"),
                VisibleTolMm = Math.Max(0.0, ArcSettings.GetDouble("visible_tol_mm")),
                WriteComments = ArcSettings.GetBool("write_comments"),
                CommentItems = Math.Max(1, ArcSettings.GetInt("comment_items")),
                MergeMm = Math.Max(0.0, ArcSettings.GetDouble("merge_mm")),
                OffsetMm = Math.Max(1.0, ArcSettings.GetDouble("offset_mm")),
                MaxClouds = Math.Max(1, ArcSettings.GetInt("max_clouds")),
                ArcsOutward = ArcSettings.Get("cloud_arc_side").Trim().ToLowerInvariant() != "in",
                DeepLimit = Math.Max(0, ArcSettings.GetInt("deep_check_limit")),
            };
        }
    }

    public sealed class ArcPlan
    {
        public long LinkId;
        public long RevisionId;
        public List<ArcViewInfo> Views = new List<ArcViewInfo>();
        public List<string> Categories = new List<string>();
        public ArcOptions Options;
    }

    /// <summary>One view's worth of result. Notes need a look; Info is routine.</summary>
    public sealed class ArcViewResult
    {
        public long ViewId;
        public string Label = "";
        public int Clouds;
        public int Changes;
        public double Seconds;
        public string Error;
        public List<string> Notes = new List<string>();
        public List<string> Info = new List<string>();
    }

    public sealed class ArcRunResult
    {
        public List<ArcViewResult> Views = new List<ArcViewResult>();
        /// <summary>Facts about the whole run: the link, how it sits, whether the model was saved.</summary>
        public List<string> Header = new List<string>();
        /// <summary>Why the run could not start or was cut short, in words for the user.</summary>
        public string Error;
        public bool Cancelled;
        public List<long> CloudIds = new List<long>();
        public double Seconds;

        public int TotalClouds { get { return Views.Sum(v => v.Clouds); } }
        public bool NeedsLook { get { return Error != null || Views.Any(v => v.Error != null || v.Notes.Count > 0); } }
    }

    /// <summary>What the window hands the run so it can show progress. All of it is called outside transactions.</summary>
    public sealed class ArcCallbacks
    {
        /// <summary>(view index from 0, view count, view label, stage, fraction of this view done).</summary>
        public Action<int, int, string, string, double> Progress = (i, n, label, stage, step) => { };
        /// <summary>(view id, status text, tone: muted, green, orange or red).</summary>
        public Action<long, string, string> Row = (id, text, tone) => { };
        /// <summary>Called every few dozen elements while a view is being read, so the window can repaint and take a click.</summary>
        public Action Tick = () => { };
        public Func<bool> Cancelled = () => false;
    }

    /// <summary>A stop with a message meant for the user rather than a stack trace.</summary>
    public sealed class ArcStop : Exception
    {
        public ArcStop(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// The comparison of each view against the linked previous version, and every write to the model: the clouds, a new
    /// revision, taking a run's clouds off again. Called from the window's ExternalEvent.
    ///
    /// How a view is compared:
    ///  1. The elements of the chosen categories the view shows are read (by its crop and view range, never by
    ///     generating the view).
    ///  2. Each is looked up in the link by UniqueId, then by ElementId. Where Revit's own version stamp
    ///     (Element.VersionGuid) is the same on both, Autodesk guarantees the element is identical and it is skipped
    ///     unread. The rest are compared: position, size, rotation, flip, type, the listed parameters, and last the
    ///     shape itself.
    ///  3. What is in the link's copy of the view and not in this one is looked up in the model: gone means removed,
    ///     still there and moved means it left the view, still there and unmoved means it is only hidden here.
    ///  4. A new element with a like-for-like element removed from the same place was only redrawn, and is dropped.
    ///  5. What is left is grouped by distance on paper and clouded.
    /// </summary>
    public static class ArcRunner
    {
        /// <summary>More changes than this in one view is not a revision: it is the wrong link, or a link out of position.</summary>
        private const int TooManyChanges = 5000;

        /// <summary>Cancel was pressed while a view was being read. Only ever thrown outside a transaction.</summary>
        private sealed class CancelPressed : Exception
        {
        }

        private sealed class Pair
        {
            public Element Host;
            public Element Link;
            public ArcItem Item;
        }

        private sealed class Swallower : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                try
                {
                    foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
                        if (failure.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(failure);
                }
                catch (Exception)
                {
                }
                return FailureProcessingResult.Continue;
            }
        }

        private static void Quiet(Transaction transaction)
        {
            FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(new Swallower());
            options.SetClearAfterRollback(true);
            transaction.SetFailureHandlingOptions(options);
        }

        // ------------------------------------------------------------------
        //  the run
        // ------------------------------------------------------------------

        public static ArcRunResult Run(Document doc, ArcPlan plan, ArcCallbacks callbacks)
        {
            var run = new ArcRunResult();
            Stopwatch clock = Stopwatch.StartNew();
            try
            {
                if (doc == null || !doc.IsValidObject) throw new ArcStop("The project this window was opened on is closed.");
                if (doc.IsReadOnly) throw new ArcStop("This model is read-only, so no revision clouds can be drawn in it.");
                ArcLog.Write("run: " + plan.Views.Count + " view(s), link " + plan.LinkId + ", revision " + plan.RevisionId + ", " +
                             plan.Categories.Count + " categories");
                ArcLog.Write("settings: " + ArcSettings.Dump());

                RevitLinkInstance link = doc.GetElement(RevitCompat.Id(plan.LinkId)) as RevitLinkInstance;
                if (link == null) throw new ArcStop("That link is no longer in the project. Press Refresh and pick it again.");
                string trouble = ArcModel.LinkState(doc, link);
                if (trouble != null) throw new ArcStop(trouble);
                Document linkDoc = link.GetLinkDocument();
                Transform linkTransform = link.GetTotalTransform();

                Revision revision = doc.GetElement(RevitCompat.Id(plan.RevisionId)) as Revision;
                if (revision == null) throw new ArcStop("That revision is no longer in the project. Press Refresh and pick it again.");
                if (revision.Issued) throw new ArcStop("That revision is issued, and an issued revision cannot take new clouds. Pick another, or make a new one.");

                run.Header.Add("model: " + doc.Title + (doc.IsWorkshared ? " (workshared)" : ""));
                run.Header.Add("link: " + linkDoc.Title + " - " + PlacementNote(linkTransform));
                if (!linkTransform.IsTranslation)
                    run.Header.Add("NOTE: the link is rotated against this model. Sizes are compared along each model's own axes, so place " +
                                   "the link in the same position (origin to origin) for a dependable result.");

                // A version stamp covers the time between two saves: an element edited since the last save still carries
                // the old stamp. So the stamps are only believed when the model has nothing unsaved in it.
                bool trustStamps = !doc.IsModified;
                run.Header.Add(trustStamps
                    ? "version stamps: used (the model is saved, so an identical stamp means an identical element)"
                    : "version stamps: not used - the model has unsaved changes, so every element was compared in full. Save first for a faster run.");
                run.Header.Add(RevitChangeLog(doc, linkDoc));
                foreach (string line in run.Header) ArcLog.Write("  " + line);

                int total = plan.Views.Count;
                for (int index = 0; index < total; index++)
                {
                    ArcViewInfo info = plan.Views[index];
                    if (callbacks.Cancelled())
                    {
                        run.Cancelled = true;
                        break;
                    }
                    var result = new ArcViewResult { ViewId = info.Id, Label = info.Label() };
                    run.Views.Add(result);
                    Stopwatch viewClock = Stopwatch.StartNew();
                    int at = index;
                    Action<string, double> progress = (stage, step) =>
                    {
                        ArcLog.Write("[" + (at + 1) + "/" + total + "] " + result.Label + ": " + stage);
                        callbacks.Progress(at, total, result.Label, stage, step);
                    };
                    // The reading of a view stops the moment Cancel is pressed; the drawing of its clouds never does,
                    // so a view is either clouded whole or not at all.
                    Action tick = () =>
                    {
                        callbacks.Tick();
                        if (callbacks.Cancelled()) throw new CancelPressed();
                    };
                    callbacks.Row(info.Id, "working...", "muted");
                    bool stopped = false;
                    try
                    {
                        View view = doc.GetElement(RevitCompat.Id(info.Id)) as View;
                        if (view == null) throw new ArcStop("that view no longer exists");
                        List<ArcGroup> groups = CompareView(doc, linkDoc, linkTransform, view, plan, trustStamps, result, progress, tick);
                        if (groups.Count > 0)
                        {
                            // reported before the transaction opens, never inside it: the progress call lets the window repaint
                            progress("Clouding", 0.90);
                            run.CloudIds.AddRange(DrawClouds(doc, view, revision.Id, groups, plan.Options, result));
                        }
                    }
                    catch (CancelPressed)
                    {
                        stopped = true;
                    }
                    catch (ArcStop stop)
                    {
                        result.Error = stop.Message;
                    }
                    catch (Exception err)
                    {
                        result.Error = ArcCore.DescribeException(err);
                        ArcLog.Write(result.Label + " failed:\n" + err);
                    }
                    if (stopped)
                    {
                        run.Views.Remove(result);
                        run.Cancelled = true;
                        callbacks.Row(info.Id, "cancelled", "muted");
                        ArcLog.Write(result.Label + ": cancelled while being read - nothing drawn in it");
                        break;
                    }
                    result.Seconds = viewClock.Elapsed.TotalSeconds;
                    ArcLog.Write(result.Label + ": " + (result.Error != null ? "FAILED - " + result.Error : result.Clouds + " cloud(s)") + " in " +
                                 result.Seconds.ToString("0.0") + " s; " + string.Join("; ", result.Notes.Concat(result.Info)));
                    if (result.Error != null) callbacks.Row(info.Id, "failed", "red");
                    else if (result.Clouds > 0) callbacks.Row(info.Id, result.Clouds + " cloud" + ArcCore.Plural(result.Clouds, "", "s"), result.Notes.Count > 0 ? "orange" : "green");
                    else callbacks.Row(info.Id, result.Notes.Count > 0 ? "see details" : "no change", result.Notes.Count > 0 ? "orange" : "muted");
                }
            }
            catch (ArcStop stop)
            {
                run.Error = stop.Message;
                ArcLog.Write("run stopped: " + stop.Message);
            }
            catch (Exception err)
            {
                run.Error = "The run failed: " + ArcCore.DescribeException(err);
                ArcLog.Write("run failed:\n" + err);
            }
            run.Seconds = clock.Elapsed.TotalSeconds;
            ArcLog.Write("run done: " + run.Views.Count + " view(s), " + run.TotalClouds + " cloud(s), " + run.Seconds.ToString("0.0") + " s" +
                         (run.Cancelled ? ", cancelled" : ""));
            return run;
        }

        private static string PlacementNote(Transform t)
        {
            if (t.IsIdentity) return "placed origin to origin";
            XYZ o = t.Origin;
            string moved = "offset by " + ArcCore.Mm(o.X) + ", " + ArcCore.Mm(o.Y) + ", " + ArcCore.Mm(o.Z) + " mm";
            return t.IsTranslation ? moved : moved + " and rotated";
        }

        /// <summary>
        /// What Revit's own change history says has happened since the link's version, for the log. It only answers when
        /// the link's document version is one this model passed through, and its modified list is known to be loose,
        /// so it is evidence beside the comparison, not part of it.
        /// </summary>
        private static string RevitChangeLog(Document doc, Document linkDoc)
        {
            try
            {
                Guid version = Document.GetDocumentVersion(linkDoc).VersionGUID;
                using (DocumentDifference difference = doc.GetChangedElements(version))
                {
                    string deleted = difference.AreDeletedElementIdsAvailable ? difference.GetDeletedElementIds().Count.ToString() : "not tracked";
                    return "Revit's change history since the link's version: " + difference.GetCreatedElementIds().Count + " created, " +
                           difference.GetModifiedElementIds().Count + " modified, " + deleted + " deleted (every category, whole model)";
                }
            }
            catch (Exception err)
            {
                return "Revit's change history since the link's version: not available (" + err.GetType().Name +
                       ") - the link's version is not one this model's history holds";
            }
        }

        // ------------------------------------------------------------------
        //  one view
        // ------------------------------------------------------------------

        private static Element Counterpart(Document other, Element e, Document own, Dictionary<long, string> ownTypes,
                                           Dictionary<long, string> otherTypes, out bool byElementId)
        {
            byElementId = false;
            try
            {
                Element same = other.GetElement(e.UniqueId);
                if (same != null) return same;
            }
            catch (Exception)
            {
            }
            // An ElementId only means the same thing when the link is a copy of this model. Where it is not, a new element
            // can share an id with something unrelated, so the class, the category and the type all have to agree first.
            try
            {
                Element candidate = other.GetElement(e.Id);
                if (candidate == null || candidate.GetType() != e.GetType()) return null;
                Category a = e.Category, b = candidate.Category;
                if (a == null || b == null || a.Id.Value != b.Id.Value) return null;
                if (ArcModel.TypeLabel(own, e, ownTypes) != ArcModel.TypeLabel(other, candidate, otherTypes)) return null;
                byElementId = true;
                return candidate;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static List<ArcGroup> CompareView(Document doc, Document linkDoc, Transform linkTransform, View view, ArcPlan plan,
                                                  bool trustStamps, ArcViewResult result, Action<string, double> progress, Action tick)
        {
            int ticks = 0;
            var none = new List<ArcGroup>();
            ArcOptions o = plan.Options;
            if (!ArcModel.Comparable(view))
            {
                result.Notes.Add("this kind of view cannot be compared - use a plan, section, elevation, detail or drafting view");
                return none;
            }

            progress("Reading the view", 0.05);
            List<string> missing;
            List<ArcCat> cats = ArcModel.ResolveCategories(doc, plan.Categories, out missing);
            if (cats.Count == 0)
            {
                result.Notes.Add("none of the chosen categories exist in this model");
                return none;
            }
            var hostVisible = new ArcVisibility(doc, view);
            // A category the view does not draw is dropped from BOTH sides: read from the link and not from here,
            // every element of it would look deleted.
            List<ArcCat> drawn = cats.Where(c => !hostVisible.CategoryHidden(c.Id)).ToList();
            if (drawn.Count < cats.Count) result.Info.Add((cats.Count - drawn.Count) + " chosen categor" + ArcCore.Plural(cats.Count - drawn.Count, "y is", "ies are") + " switched off in this view");
            if (drawn.Count == 0)
            {
                result.Notes.Add("every chosen category is switched off in this view, so there is nothing to compare");
                return none;
            }

            ArcVolume volume = ArcModel.ViewVolume(doc, view);
            if (volume.Note != null) result.Info.Add(volume.Note);
            // a drafting view has its own flat space: the link's placement in the model does not apply to it
            Transform transform = !volume.ModelElements || linkTransform.IsIdentity ? null : linkTransform;
            View linkView = ArcModel.FindLinkView(linkDoc, view);
            if (linkView == null) result.Info.Add("the link has no view of this name, so what it showed before is taken from the model alone");

            var hostTypes = new Dictionary<long, string>();
            var linkTypes = new Dictionary<long, string>();
            var hostSeen = new HashSet<long>();
            var claimed = new HashSet<long>();
            var changes = new List<ArcChange>();
            var added = new List<ArcItem>();
            var deep = new List<Pair>();
            var refused = new List<string>();
            int hostCount = 0, byUid = 0, byEid = 0, sameStamp = 0, otherStamp = 0, noStamp = 0;

            foreach (ArcCat cat in drawn)
            {
                List<Element> found = ArcModel.Collect(doc, cat.Bic, volume, view.Id);
                if (found == null)
                {
                    refused.Add(cat.Name);
                    ArcLog.Write("  " + cat.Name + ": REFUSED by Revit");
                    continue;
                }
                int kept = 0;
                foreach (Element e in found)
                {
                    if ((++ticks & 63) == 0) tick();
                    if (!hostVisible.Visible(e)) continue;
                    kept++;
                    hostSeen.Add(e.Id.Value);
                    bool viaId;
                    Element other = Counterpart(linkDoc, e, doc, hostTypes, linkTypes, out viaId);
                    if (other != null && !claimed.Add(other.Id.Value)) other = null;
                    if (other == null)
                    {
                        ArcItem fresh = ArcModel.Item(doc, e, null, o.ParamNames, hostTypes);
                        if (fresh != null) added.Add(fresh);
                        continue;
                    }
                    if (viaId) byEid++;
                    else byUid++;

                    string mine = ArcModel.VersionOf(e), theirs = ArcModel.VersionOf(other);
                    bool known = mine.Length > 0 && theirs.Length > 0;
                    if (!known) noStamp++;
                    else if (mine == theirs)
                    {
                        sameStamp++;
                        if (trustStamps) continue;      // Revit itself says this element has not been touched
                    }
                    else otherStamp++;

                    ArcItem now = ArcModel.Item(doc, e, null, o.ParamNames, hostTypes);
                    ArcItem old = ArcModel.Item(linkDoc, other, transform, o.ParamNames, linkTypes);
                    if (now == null || old == null) continue;
                    ArcChange change = ArcCompare.ComparePair(now, old, o.MoveTol, o.MoveTol, o.AngleTol);
                    if (change != null) changes.Add(change);
                    else if (trustStamps && known && mine != theirs) deep.Add(new Pair { Host = e, Link = other, Item = now });
                }
                hostCount += kept;
                ArcLog.Write("  " + cat.Name + ": " + found.Count + " in scope, " + kept + " drawn");
            }
            if (refused.Count > 0) result.Notes.Add("Revit would not filter on: " + string.Join(", ", refused.Take(8)));

            // ---- the link's side: what was here before and is not matched to anything drawn here now
            progress("Reading the link", 0.40);
            var removed = new List<ArcItem>();
            int linkCount = 0, onlyHidden = 0, leftView = 0;
            List<string> linkMissing;
            List<ArcCat> linkCats = ArcModel.ResolveCategories(linkDoc, drawn.Select(c => c.Name), out linkMissing);
            var linkVolume = new ArcVolume { ModelElements = volume.ModelElements, Outline = ArcModel.OutlineInto(volume.Outline, transform) };
            ArcVisibility linkVisible = linkView == null ? null : new ArcVisibility(linkDoc, linkView);
            ElementId linkOwner = linkView == null ? ElementId.InvalidElementId : linkView.Id;
            foreach (ArcCat cat in linkCats)
            {
                List<Element> found = ArcModel.Collect(linkDoc, cat.Bic, linkVolume, linkOwner);
                if (found == null)
                {
                    result.Notes.Add("the link would not filter on " + cat.Name);
                    continue;
                }
                foreach (Element e in found)
                {
                    if ((++ticks & 63) == 0) tick();
                    if (linkVisible != null && !linkVisible.Visible(e)) continue;
                    linkCount++;
                    if (claimed.Contains(e.Id.Value)) continue;
                    ArcItem old = ArcModel.Item(linkDoc, e, transform, o.ParamNames, linkTypes);
                    if (old == null) continue;
                    bool viaId;
                    Element still = Counterpart(doc, e, linkDoc, linkTypes, hostTypes, out viaId);
                    if (still == null || hostSeen.Contains(still.Id.Value))
                    {
                        removed.Add(old);
                        continue;
                    }
                    // Still in the model, though not drawn in this view now. Moved or resized: it has left the view, and
                    // the drawing changed where it used to be. Otherwise it is only hidden here, which is not a change.
                    ArcItem now = ArcModel.Item(doc, still, null, o.ParamNames, hostTypes);
                    ArcChange change = now == null ? null : ArcCompare.ComparePair(now, old, o.MoveTol, o.MoveTol, o.AngleTol);
                    if (change != null && (change.Kind == ArcCompare.Moved || change.Kind == ArcCompare.Resized))
                    {
                        changes.Add(ArcCompare.Make(ArcCompare.Moved, old, change.MovedBy, null));
                        leftView++;
                    }
                    else onlyHidden++;
                }
            }

            result.Info.Add(hostCount + " element(s) drawn in the view, " + linkCount + " in the link's version of it");
            result.Info.Add("matched " + byUid + " by UniqueId, " + byEid + " by ElementId; " + added.Count + " with no counterpart in the link, " +
                            removed.Count + " in the link with none here");
            result.Info.Add("version stamps: " + sameStamp + " identical" + (trustStamps ? " (skipped)" : "") + ", " + otherStamp + " differ, " + noStamp + " unreadable");

            if (hostCount > 0 && byUid + byEid == 0 && linkCount == 0)
            {
                result.Notes.Add("nothing of these categories was found in the link where this view looks - check the link is the previous " +
                                 "version of this model and sits in the same position");
                return none;
            }
            if (hostCount > 20 && byUid + byEid == 0)
                result.Info.Add("not one element id matches between the two models, so they were compared by position alone");

            // ---- deleted and redrawn in the same place is not a change on a drawing
            double placeTol = Math.Max(o.MoveTol, 1.0 / ArcCore.MmPerFt);
            int redrawn = ArcCompare.DropRedrawn(added, removed, placeTol, placeTol);
            if (redrawn > 0) result.Info.Add(redrawn + " element(s) were redrawn in the same place as before - not clouded");
            if (onlyHidden > 0) result.Info.Add(onlyHidden + " element(s) of the link are still in the model, only not drawn in this view - not clouded");
            if (leftView > 0) result.Info.Add(leftView + " element(s) have moved out of this view - clouded where they were");

            foreach (ArcItem item in added) changes.Add(ArcCompare.Make(ArcCompare.Added, item, 0.0, null));
            if (o.CloudRemoved)
                foreach (ArcItem item in removed) changes.Add(ArcCompare.Make(ArcCompare.Removed, item, 0.0, null));
            else if (removed.Count > 0) result.Info.Add(removed.Count + " removed element(s) not clouded (option off)");

            // ---- the stamp says edited and nothing above saw why: look at the shape itself
            if (deep.Count > 0 && o.DeepLimit > 0)
            {
                progress("Checking shapes", 0.65);
                int reshaped = 0, looked = 0;
                foreach (Pair pair in deep)
                {
                    if (looked >= o.DeepLimit) break;
                    looked++;
                    if ((looked & 7) == 0) tick();
                    if (!ArcModel.ShapeDiffers(doc, pair.Host, linkDoc, pair.Link)) continue;
                    changes.Add(ArcCompare.Make(ArcCompare.Modified, pair.Item, 0.0, null));
                    reshaped++;
                }
                result.Info.Add(looked + " edited element(s) had the same place, size, type and parameters; " + reshaped + " of them changed shape" +
                                (deep.Count > looked ? " (" + (deep.Count - looked) + " more not checked)" : ""));
            }

            double[] origin, right, up;
            ArcModel.ViewFrame(view, out origin, out right, out up);
            int scale = 1;
            try
            {
                scale = Math.Max(1, view.Scale);
            }
            catch (Exception)
            {
            }
            double paper = scale / ArcCore.MmPerFt;     // one paper millimetre, in model feet

            if (o.OnlyVisible && changes.Count > 0)
            {
                int before = changes.Count;
                double tol = o.VisibleTolMm * paper;
                changes = changes.Where(c => ArcCompare.VisibleInView(c, origin, right, up, tol)).ToList();
                if (changes.Count < before) result.Info.Add((before - changes.Count) + " change(s) would not show in this view - not clouded");
            }

            result.Changes = changes.Count;
            if (changes.Count == 0) return none;
            result.Info.Add("changes: " + string.Join(", ", changes.GroupBy(c => c.Kind).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Count() + " " + g.Key)));
            if (changes.Count > TooManyChanges)
            {
                result.Notes.Add(changes.Count + " changes were found, which is not a revision - the link is probably not the previous version of this " +
                                 "model, or does not sit in the same position. Nothing was clouded in this view.");
                return none;
            }

            progress("Grouping", 0.80);
            changes = changes.OrderBy(c => c.Category, StringComparer.Ordinal).ThenBy(c => c.Kind, StringComparer.Ordinal)
                             .ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
            double[] crop = ArcModel.CropRect(view, origin, right, up);
            List<double[]> boxes = changes.Select(c => ArcCompare.ItemBox(c, origin, right, up, crop)).ToList();
            List<ArcGroup> groups = ArcCompare.Cluster(changes, boxes, o.MergeMm * paper);
            if (groups.Count != changes.Count) result.Info.Add(changes.Count + " change(s) grouped into " + groups.Count + " cloud(s)");

            if (groups.Count > o.MaxClouds)
            {
                // new elements first, then the largest groups: a single new pipe is the thing least worth losing
                groups = groups.OrderBy(g => g.Members.Any(m => m.Kind == ArcCompare.Added) ? 0 : 1).ThenByDescending(g => g.Members.Count).ToList();
                result.Notes.Add(groups.Count + " groups found, only " + o.MaxClouds + " clouded - new elements first, then the largest groups");
                groups = groups.Take(o.MaxClouds).ToList();
            }

            // clearance round each group, then kept inside the crop: a cloud that crosses the crop edge is not drawn at all
            if (crop != null) crop = ArcCompare.GrowBox(crop, -3.0 * paper);
            var final = new List<ArcGroup>();
            int outside = 0;
            foreach (ArcGroup group in groups)
            {
                double[] box = ArcCompare.GrowBox(group.Box, o.OffsetMm * paper);
                if (crop != null && crop[2] > crop[0] && crop[3] > crop[1])
                {
                    box = ArcCompare.ClampBox(box, crop);
                    if (box == null || box[2] - box[0] < 2.0 * paper || box[3] - box[1] < 2.0 * paper)
                    {
                        outside++;
                        continue;
                    }
                }
                group.Box = box;
                final.Add(group);
            }
            if (outside > 0) result.Info.Add(outside + " change(s) sit outside the crop region - not clouded");
            return final;
        }

        // ------------------------------------------------------------------
        //  the clouds
        // ------------------------------------------------------------------

        // Which side of the outline a cloud's arcs bulge is decided by the direction the loop is drawn in and by
        // nothing else: a clockwise loop, as the view sees it, puts the arcs outside. Settled by running the pyRevit tool.
        private static readonly bool CcwIsOutward = false;

        private static XYZ ToModel(double u, double v, double[] origin, double[] right, double[] up)
        {
            return new XYZ(origin[0] + right[0] * u + up[0] * v, origin[1] + right[1] * u + up[1] * v, origin[2] + right[2] * u + up[2] * v);
        }

        /// <summary>One cloud per group, in the view, with a comment saying what changed. One transaction per view.</summary>
        private static List<long> DrawClouds(Document doc, View view, ElementId revisionId, List<ArcGroup> groups, ArcOptions o, ArcViewResult result)
        {
            double[] origin, right, up;
            ArcModel.ViewFrame(view, out origin, out right, out up);
            bool wantCcw = CcwIsOutward ? o.ArcsOutward : !o.ArcsOutward;
            var made = new List<ElementId>();
            var refusals = new List<string>();
            using (var transaction = new Transaction(doc, "Auto RevCloud clouds"))
            {
                Quiet(transaction);
                transaction.Start();
                try
                {
                    foreach (ArcGroup group in groups)
                    {
                        double[] b = group.Box;
                        var loop = new List<double[]> { new[] { b[0], b[1] }, new[] { b[2], b[1] }, new[] { b[2], b[3] }, new[] { b[0], b[3] } };
                        if (ArcCompare.ShouldReverse(loop, wantCcw)) loop.Reverse();
                        var curves = new List<Curve>();
                        for (int i = 0; i < loop.Count; i++)
                        {
                            double[] p = loop[i], q = loop[(i + 1) % loop.Count];
                            curves.Add(Line.CreateBound(ToModel(p[0], p[1], origin, right, up), ToModel(q[0], q[1], origin, right, up)));
                        }
                        RevisionCloud cloud = null;
                        using (var sub = new SubTransaction(doc))
                        {
                            sub.Start();
                            try
                            {
                                cloud = RevisionCloud.Create(doc, view, revisionId, curves);
                                sub.Commit();
                            }
                            catch (Exception err)
                            {
                                if (sub.HasStarted() && !sub.HasEnded()) sub.RollBack();
                                refusals.Add("a cloud was refused: " + ArcCore.DescribeException(err));
                                continue;
                            }
                        }
                        made.Add(cloud.Id);
                        if (!o.WriteComments) continue;
                        string text = ArcCompare.Describe(group.Members, o.CommentItems);
                        if (!SetComment(cloud, text)) refusals.Add("a cloud's Comments would not take its description");
                    }
                    if (transaction.Commit() != TransactionStatus.Committed)
                    {
                        made.Clear();
                        refusals.Add("Revit would not commit the clouds for this view");
                    }
                }
                catch (Exception)
                {
                    if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                    throw;
                }
            }
            result.Notes.AddRange(ArcCore.Collapse(refusals));
            result.Clouds = made.Count;
            return made.Select(id => id.Value).ToList();
        }

        /// <summary>Writes the description onto the cloud's Comments, and reads it back: a write that does not raise has not always taken.</summary>
        private static bool SetComment(Element cloud, string text)
        {
            if (string.IsNullOrEmpty(text)) return true;
            try
            {
                Parameter p = cloud.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                if (p == null || p.IsReadOnly)
                {
                    p = null;
                    foreach (Parameter candidate in cloud.GetParameters("Comments"))
                    {
                        if (candidate.IsReadOnly || candidate.StorageType != StorageType.String) continue;
                        p = candidate;
                        break;
                    }
                }
                if (p == null) return false;
                p.Set(text);
                return (p.AsString() ?? "") == text;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Takes off the clouds a run drew. Returns how many were deleted.</summary>
        public static int DeleteClouds(Document doc, IEnumerable<long> ids)
        {
            var live = new List<ElementId>();
            foreach (long value in ids)
            {
                ElementId id = RevitCompat.Id(value);
                if (doc.GetElement(id) is RevisionCloud) live.Add(id);
            }
            if (live.Count == 0) return 0;
            using (var transaction = new Transaction(doc, "Auto RevCloud - remove clouds"))
            {
                Quiet(transaction);
                transaction.Start();
                try
                {
                    doc.Delete(live);
                    transaction.CommitOrThrow();
                }
                catch (Exception)
                {
                    if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                    throw;
                }
            }
            ArcLog.Write("removed " + live.Count + " cloud(s) of the last run");
            return live.Count;
        }

        // ------------------------------------------------------------------
        //  revisions and views
        // ------------------------------------------------------------------

        /// <summary>Makes a revision. Returns its id; notes says which fields would not take.</summary>
        public static long CreateRevision(Document doc, string description, string date, string issuedBy, string issuedTo, List<string> notes)
        {
            long id;
            using (var transaction = new Transaction(doc, "Auto RevCloud - new revision"))
            {
                Quiet(transaction);
                transaction.Start();
                try
                {
                    Revision revision = Revision.Create(doc);
                    Put(() => revision.Description = description ?? "", "Description", notes);
                    Put(() => revision.RevisionDate = date ?? "", "Date", notes);
                    Put(() => revision.IssuedBy = issuedBy ?? "", "Issued by", notes);
                    Put(() => revision.IssuedTo = issuedTo ?? "", "Issued to", notes);
                    id = revision.Id.Value;
                    transaction.CommitOrThrow();
                }
                catch (Exception)
                {
                    if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                    throw;
                }
            }
            if (doc.GetElement(RevitCompat.Id(id)) == null) throw new InvalidOperationException("the revision did not survive the commit");
            ArcLog.Write("new revision " + id + " '" + description + "'" + (notes.Count > 0 ? "; " + string.Join("; ", notes) : ""));
            return id;
        }

        private static void Put(Action write, string name, List<string> notes)
        {
            try
            {
                write();
            }
            catch (Exception err)
            {
                notes.Add(name + " would not take: " + err.Message);
            }
        }

        /// <summary>Shows a view. A modeless window cannot change the active view itself.</summary>
        public static void OpenView(UIDocument uidoc, long viewId)
        {
            View view = uidoc.Document.GetElement(RevitCompat.Id(viewId)) as View;
            if (view != null) uidoc.RequestViewChange(view);
        }
    }
}
