using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevoBIM.Tools.SheetManager
{
    /// <summary>What a duplicate run did, read back from the model.</summary>
    public sealed class ShtmDupReport
    {
        public sealed class Made
        {
            public long Id;
            public string Number = "", Name = "";
        }

        public List<Made> Sheets = new List<Made>();
        public int Views, Reused, Placed, Confirmed, CloudsRemoved;
        public List<string> Problems = new List<string>();
        public List<string> Notes = new List<string>();
        public List<string> Debug = new List<string>();
        /// <summary>What the cleaning ticks took off (or added): what -> count.</summary>
        public SortedDictionary<string, int> Cleaned = new SortedDictionary<string, int>(StringComparer.Ordinal);

        public static ShtmDupReport Failed(string problem)
        {
            var report = new ShtmDupReport();
            report.Problems.Add(problem);
            return report;
        }
    }

    /// <summary>
    /// Warnings are deleted; errors are recorded and left to fail the transaction honestly - but not silently. Each message is taken
    /// on its own, because DeleteWarning throws on an error.
    /// </summary>
    public sealed class ShtmWarningSwallower : IFailuresPreprocessor
    {
        private readonly List<string> sink;

        public ShtmWarningSwallower(List<string> sink)
        {
            this.sink = sink ?? new List<string>();
        }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            List<FailureMessageAccessor> messages;
            try
            {
                messages = accessor.GetFailureMessages().ToList();
            }
            catch (Exception)
            {
                return FailureProcessingResult.Continue;
            }
            foreach (FailureMessageAccessor failure in messages)
            {
                string severity = "failure", text = "", ids = "";
                try
                {
                    severity = failure.GetSeverity().ToString();
                }
                catch (Exception)
                {
                }
                try
                {
                    text = failure.GetDescriptionText();
                }
                catch (Exception)
                {
                }
                try
                {
                    ids = string.Join(", ", failure.GetFailingElementIds().Select(i => ShtmModel.Text(ShtmModel.Eid(i))));
                }
                catch (Exception)
                {
                }
                sink.Add(severity + ": " + text + (ids.Length > 0 ? " [" + ids + "]" : ""));
                try
                {
                    if (failure.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(failure);
                }
                catch (Exception)
                {
                }
            }
            return FailureProcessingResult.Continue;
        }
    }

    /// <summary>Every write the duplicate and the cell edits make (port of shtm_dup.py and shtm_edits.apply_edits).</summary>
    public static class ShtmWrite
    {
        public static readonly HashSet<string> SkipParams = new HashSet<string>(StringComparer.Ordinal)
        {
            "Sheet Number", "Sheet Name", "Current Revision", "Current Revision Date", "Current Revision Description",
            "Current Revision Issued By", "Current Revision Issued To", "Current Revision Issued", "Dependency", "File Path", "Guide Grid",
        };

        public static Transaction Start(Document doc, string name, List<string> sink)
        {
            var transaction = new Transaction(doc, name);
            transaction.Start();
            try
            {
                FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(new ShtmWarningSwallower(sink));
                options.SetClearAfterRollback(true);
                transaction.SetFailureHandlingOptions(options);
            }
            catch (Exception)
            {
            }
            return transaction;
        }

        /// <summary>Set the name and read it back - a void call is not evidence.</summary>
        public static bool SetElementName(Element element, string name)
        {
            try
            {
                element.Name = name ?? "";
            }
            catch (Exception)
            {
            }
            return ShtmModel.ElementName(element) == (name ?? "");
        }

        /// <summary>Set a text parameter and prove it landed. Returns null, or why not.</summary>
        public static string WriteText(Element element, string parameterName, string value)
        {
            Parameter param = ShtmModel.FindParameter(element, parameterName);
            if (param == null) return "no parameter called " + parameterName;
            if (param.IsReadOnly) return parameterName + " is read only";
            try
            {
                if (param.StorageType == StorageType.String) param.Set(value ?? "");
                else if (param.StorageType == StorageType.Integer) param.Set(string.IsNullOrEmpty(value) ? 0 : int.Parse(value, CultureInfo.InvariantCulture));
                else param.SetValueString(value ?? "");
            }
            catch (Exception error)
            {
                return parameterName + ": " + error.Message;
            }
            string back = ShtmModel.ParamText(ShtmModel.FindParameter(element, parameterName));
            if (back.Trim() != (value ?? "").Trim()) return parameterName + " read back as '" + back + "'";
            return null;
        }

        /// <summary>Revit's own exceptions say more in their type name than in their text.</summary>
        public static string Plainly(Exception error)
        {
            string name = error.GetType().Name;
            string text = error.Message ?? "";
            return text.Length == 0 ? name : name + ": " + text;
        }

        /// <summary>A rolled-back commit says what Revit objected to.</summary>
        public static string Because(List<string> failures)
        {
            if (failures == null || failures.Count == 0) return " (Revit gave no reason)";
            return " - Revit said: " + string.Join("; ", failures.Take(4));
        }

        public static string RevitVersion(Document doc)
        {
            try
            {
                return doc.Application.VersionNumber + " build " + doc.Application.VersionBuild;
            }
            catch (Exception)
            {
                return "unknown";
            }
        }

        // ====================== the cell edits ======================

        public sealed class EditReport
        {
            public int Written;
            public List<string> Problems = new List<string>();
            public List<string> Debug = new List<string>();
            public List<string[]> Refused = new List<string[]>();   // key, column, reason
        }

        /// <summary>The pending edits in one transaction - borrowed first, every value read back after.</summary>
        public static EditReport ApplyEdits(Document doc, List<ShtmEditStore.Job> edits, bool debug)
        {
            var report = new EditReport();
            Action<string> trace = text =>
            {
                if (debug) report.Debug.Add(text);
            };
            var ids = edits.Select(e => e.Id).Distinct().OrderBy(i => i).ToList();
            trace(edits.Count + " edit(s) on " + ids.Count + " sheet(s)");
            if (ShtmModel.IsWorkshared(doc))
            {
                ShtmModel.Borrow(doc, ids);
                var held = new HashSet<long>();
                foreach (long id in ids)
                {
                    var sheet = doc.GetElement(ShtmModel.NewId(id)) as ViewSheet;
                    if (sheet == null) continue;
                    string reason = ShtmModel.LockedBy(doc, sheet);
                    if (reason.Length == 0) continue;
                    held.Add(id);
                    report.Problems.Add(ShtmModel.SheetNumber(sheet) + ": " + reason + " - its edits were skipped");
                }
                edits = edits.Where(e => !held.Contains(e.Id)).ToList();
            }

            var failures = new List<string>();
            TransactionStatus status;
            using (Transaction transaction = Start(doc, "RevoBIM - edit sheets", failures))
            {
                try
                {
                    // A number another edited sheet still holds is refused, so those sheets step aside first (101 -> 102 -> 103, or a swap).
                    var parked = new Dictionary<long, string>();
                    var numbered = edits.Where(e => e.Column == ShtmEdits.Number).ToList();
                    var targets = new HashSet<string>(numbered.Select(e => (e.Value ?? "").Trim()), StringComparer.OrdinalIgnoreCase);
                    foreach (ShtmEditStore.Job edit in numbered)
                    {
                        var held = doc.GetElement(ShtmModel.NewId(edit.Id)) as ViewSheet;
                        if (held == null || !targets.Contains((held.SheetNumber ?? "").Trim())) continue;
                        string was = held.SheetNumber;
                        held.SheetNumber = "RevoBIM-tmp-" + edit.Id;
                        parked[edit.Id] = was;
                    }
                    foreach (ShtmEditStore.Job edit in edits)
                    {
                        var sheet = doc.GetElement(ShtmModel.NewId(edit.Id)) as ViewSheet;
                        if (sheet == null)
                        {
                            report.Problems.Add("sheet " + edit.Id + " could not be read");
                            continue;
                        }
                        string label;
                        if (!parked.TryGetValue(edit.Id, out label)) label = ShtmModel.SheetNumber(sheet);
                        trace("  " + label + " / " + edit.Column + ": '" + edit.Was + "' -> '" + edit.Value + "'");
                        try
                        {
                            if (edit.Column == ShtmEdits.Number)
                            {
                                sheet.SheetNumber = edit.Value;
                            }
                            else if (edit.Column == ShtmEdits.NameColumn)
                            {
                                if (!SetElementName(sheet, edit.Value)) report.Problems.Add(label + ": the name would not take");
                            }
                            else
                            {
                                string problem = WriteText(sheet, edit.Column, edit.Value);
                                if (problem != null) report.Problems.Add(label + ": " + problem);
                            }
                        }
                        catch (Exception error)
                        {
                            report.Problems.Add(label + " / " + edit.Column + ": " + Plainly(error));
                            if (edit.Column == ShtmEdits.Number && parked.ContainsKey(edit.Id)) throw;   // never leave the stand-in number behind
                        }
                    }
                    status = transaction.Commit();
                }
                catch (Exception error)
                {
                    try
                    {
                        if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    report.Problems.Add("the edits were rolled back: " + Plainly(error));
                    foreach (string line in failures) trace("  Revit said: " + line);
                    return report;
                }
            }
            foreach (string line in failures) trace("  Revit said: " + line);
            if (status != TransactionStatus.Committed)
            {
                report.Problems.Add("Revit reported " + status + Because(failures));
                return report;
            }

            try
            {
                doc.Regenerate();
            }
            catch (Exception)
            {
            }
            int wrong = 0;
            foreach (ShtmEditStore.Job edit in edits)
            {
                var sheet = doc.GetElement(ShtmModel.NewId(edit.Id)) as ViewSheet;
                if (sheet == null) continue;
                string got = ReadCell(sheet, edit.Column);
                if (got == edit.Value)
                {
                    report.Written++;
                    continue;
                }
                wrong++;
                string reason = "wrote '" + edit.Value + "' but read back '" + got + "'";
                report.Problems.Add(ShtmModel.SheetNumber(sheet) + " / " + edit.Column + ": " + reason);
                report.Refused.Add(new[] { edit.Key, edit.Column, reason });
            }
            trace(report.Written + " written, " + wrong + " did not take");
            return report;
        }

        private static string ReadCell(ViewSheet sheet, string column)
        {
            try
            {
                if (column == ShtmEdits.Number) return sheet.SheetNumber ?? "";
                if (column == ShtmEdits.NameColumn) return ShtmModel.ElementName(sheet);
                return ShtmModel.ParamText(ShtmModel.FindParameter(sheet, column));
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>Runs a plan. Called from an ExternalEvent handler, never from the window (shtm_dup.Duplicator).</summary>
    public sealed class ShtmDuplicator
    {
        private const int Chunk = 8;
        private readonly Document doc;
        public readonly ShtmDupReport Report = new ShtmDupReport();
        private Dictionary<long, long> newViews = new Dictionary<long, long>();
        private Dictionary<long, List<long>> stretched = new Dictionary<long, List<long>>();
        public bool Debug;
        /// <summary>(sheet row, new id or null, reason) as each sheet lands, so a window can paint its row.</summary>
        public Action<ShtmCore.SheetPreview, long?, string> OnSheet;
        /// <summary>(percent, done, total, label).</summary>
        public Action<int, int, int, string> Progress;
        private readonly List<KeyValuePair<ShtmCore.SheetPreview, ShtmDupReport.Made>> created = new List<KeyValuePair<ShtmCore.SheetPreview, ShtmDupReport.Made>>();

        public ShtmDuplicator(Document doc)
        {
            this.doc = doc;
        }

        private void Trace(string text)
        {
            if (Debug) Report.Debug.Add(text);
        }

        private void Clean(string what, int count)
        {
            int held;
            Report.Cleaned.TryGetValue(what, out held);
            Report.Cleaned[what] = held + count;
        }

        // ============ views ============

        private int StripRoomTags(ElementId viewId)
        {
            var wanted = new List<ElementId>();
            foreach (BuiltInCategory category in new[] { BuiltInCategory.OST_RoomTags, BuiltInCategory.OST_MEPSpaceTags })
            {
                try
                {
                    wanted.AddRange(new FilteredElementCollector(doc, viewId).OfCategory(category).WhereElementIsNotElementType().ToElementIds());
                }
                catch (Exception)
                {
                }
            }
            foreach (ElementId id in wanted)
            {
                try
                {
                    doc.Delete(id);
                }
                catch (Exception)
                {
                }
            }
            return wanted.Count;
        }

        /// <summary>A new dependent inherits the parent's crop, so the old dependent's own crop is put back on it.</summary>
        private static void CopyCrop(View oldView, View newView)
        {
            try
            {
                Parameter param = oldView.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);
                Parameter target = newView.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);
                if (param != null && target != null && !target.IsReadOnly) target.Set(param.AsElementId());
            }
            catch (Exception)
            {
            }
            try
            {
                newView.CropBoxActive = oldView.CropBoxActive;
                newView.CropBoxVisible = oldView.CropBoxVisible;
            }
            catch (Exception)
            {
            }
            try
            {
                newView.CropBox = oldView.CropBox;
            }
            catch (Exception)
            {
            }
            try
            {
                IList<CurveLoop> loops = oldView.GetCropRegionShapeManager().GetCropShape();
                if (loops != null && loops.Count > 0) newView.GetCropRegionShapeManager().SetCropShape(loops[0]);
            }
            catch (Exception)
            {
            }
            try
            {
                ViewCropRegionShapeManager oldShape = oldView.GetCropRegionShapeManager();
                ViewCropRegionShapeManager newShape = newView.GetCropRegionShapeManager();
                newShape.LeftAnnotationCropOffset = oldShape.LeftAnnotationCropOffset;
                newShape.RightAnnotationCropOffset = oldShape.RightAnnotationCropOffset;
                newShape.TopAnnotationCropOffset = oldShape.TopAnnotationCropOffset;
                newShape.BottomAnnotationCropOffset = oldShape.BottomAnnotationCropOffset;
            }
            catch (Exception)
            {
            }
        }

        private static double[][] LineOf(DatumPlane datum, View view)
        {
            IList<Curve> curves;
            try
            {
                curves = datum.GetCurvesInView(DatumExtentType.ViewSpecific, view);
            }
            catch (Exception)
            {
                return null;
            }
            if (curves == null || curves.Count == 0) return null;
            try
            {
                XYZ a = curves[0].GetEndPoint(0), b = curves[0].GetEndPoint(1);
                return new[] { new[] { a.X, a.Y, a.Z }, new[] { b.X, b.Y, b.Z } };
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Match the grid and level stretch, view to view: the extent type end by end, and the curve only where the source is really
        /// view specific. An override is copied; one is never invented.
        /// </summary>
        private int CopyDatumExtents(View oldView, View newView)
        {
            DatumEnds[] ends = { DatumEnds.End0, DatumEnds.End1 };
            int done = 0, leftAlone = 0;
            var refused = new List<string>();
            foreach (Type kind in new[] { typeof(Grid), typeof(Level) })
            {
                List<DatumPlane> datums;
                try
                {
                    datums = new FilteredElementCollector(doc, oldView.Id).OfClass(kind).WhereElementIsNotElementType().Cast<DatumPlane>().ToList();
                }
                catch (Exception)
                {
                    continue;
                }
                foreach (DatumPlane datum in datums)
                {
                    try
                    {
                        var kinds = new DatumExtentType?[2];
                        for (int i = 0; i < 2; i++)
                        {
                            try
                            {
                                kinds[i] = datum.GetDatumExtentTypeInView(ends[i], oldView);
                            }
                            catch (Exception)
                            {
                                kinds[i] = null;
                            }
                        }
                        bool wantsCurve = kinds.Any(k => k == DatumExtentType.ViewSpecific);
                        for (int i = 0; i < 2; i++)
                        {
                            if (kinds[i] == null) continue;
                            try
                            {
                                datum.SetDatumExtentType(ends[i], newView, kinds[i].Value);
                            }
                            catch (Exception)
                            {
                            }
                        }
                        if (wantsCurve)
                        {
                            foreach (DatumEnds end in ends)
                            {
                                try
                                {
                                    datum.SetDatumExtentType(end, newView, DatumExtentType.ViewSpecific);
                                }
                                catch (Exception)
                                {
                                }
                            }
                            double[][] fitted = ShtmCore.FitLine(LineOf(datum, newView), LineOf(datum, oldView));
                            if (fitted == null)
                            {
                                string reason = "no line to fit (" + ShtmModel.ElementName(datum) + ")";
                                if (!refused.Contains(reason)) refused.Add(reason);
                            }
                            else
                            {
                                datum.SetCurveInView(DatumExtentType.ViewSpecific, newView,
                                                     Line.CreateBound(new XYZ(fitted[0][0], fitted[0][1], fitted[0][2]),
                                                                      new XYZ(fitted[1][0], fitted[1][1], fitted[1][2])));
                                done++;
                                long key = ShtmModel.Eid(oldView.Id);
                                List<long> list;
                                if (!stretched.TryGetValue(key, out list)) stretched[key] = list = new List<long>();
                                list.Add(ShtmModel.Eid(datum.Id));
                            }
                        }
                        else
                        {
                            leftAlone++;
                        }
                        foreach (DatumEnds end in ends)
                        {
                            try
                            {
                                if (datum.IsBubbleVisibleInView(end, oldView)) datum.ShowBubbleInView(end, newView);
                                else datum.HideBubbleInView(end, newView);
                            }
                            catch (Exception)
                            {
                            }
                        }
                    }
                    catch (Exception error)
                    {
                        string reason = ShtmWrite.Plainly(error);
                        if (!refused.Contains(reason)) refused.Add(reason);
                    }
                }
            }
            Trace("  " + done + " datum(s) stretched to match, " + leftAlone + " left on their 3D extent");
            foreach (string reason in refused) Trace("  a datum was refused: " + reason);
            return done;
        }

        /// <summary>Dependents take their template from the parent, so they are left alone.</summary>
        private void ApplyTemplate(ShtmJob job, View newView, ShtmDupOptions options)
        {
            if (job.Action == ShtmPlan.Dependent) return;
            long wanted;
            if (!options.Templates.TryGetValue(job.Type ?? "", out wanted) || wanted == 0) return;
            try
            {
                newView.ViewTemplateId = wanted < 0 ? ElementId.InvalidElementId : ShtmModel.NewId(wanted);
            }
            catch (Exception error)
            {
                Report.Problems.Add(job.Name + ": view template would not apply (" + error.Message + ")");
            }
        }

        private void OneView(ShtmJob job, ShtmDupOptions options, Dictionary<long, long> made)
        {
            if (job.Action == ShtmPlan.Reuse)
            {
                made[job.OldId] = job.OldId;
                Report.Reused++;
                NoteReusedClouds(job.OldId, job.Name);
                return;
            }
            var oldView = doc.GetElement(ShtmModel.NewId(job.OldId)) as View;
            if (oldView == null)
            {
                Report.Problems.Add(job.Name + ": the source view could not be read");
                return;
            }
            ElementId newId;
            long parentNew = 0;
            if (job.Action == ShtmPlan.Dependent)
            {
                if (!made.TryGetValue(job.ParentOld, out parentNew) || parentNew == 0) newViews.TryGetValue(job.ParentOld, out parentNew);
                if (parentNew == 0)
                {
                    Report.Problems.Add(job.Name + ": the new parent view was not made, so the dependent was skipped");
                    return;
                }
                var parent = (View)doc.GetElement(ShtmModel.NewId(parentNew));
                newId = parent.Duplicate(ViewDuplicateOption.AsDependent);
            }
            else
            {
                ViewDuplicateOption option = options.WithDetailing ? ViewDuplicateOption.WithDetailing : ViewDuplicateOption.Duplicate;
                try
                {
                    if (!oldView.CanViewBeDuplicated(option)) option = ViewDuplicateOption.Duplicate;
                }
                catch (Exception)
                {
                }
                newId = oldView.Duplicate(option);
            }
            if (newId == null || ShtmModel.Eid(newId) <= 0)
            {
                Report.Problems.Add(job.Name + ": Revit would not duplicate this view");
                return;
            }
            var newView = (View)doc.GetElement(newId);
            if (job.Action == ShtmPlan.Dependent)
            {
                CopyCrop(oldView, newView);
                try
                {
                    long primary = ShtmModel.Eid(newView.GetPrimaryViewId());
                    if (primary != parentNew) Report.Problems.Add(job.Name + ": Revit made it, but not as a dependent of the new parent");
                    Trace("  dependent " + job.Name + " -> parent " + primary);
                }
                catch (Exception)
                {
                }
            }
            if (!ShtmWrite.SetElementName(newView, string.IsNullOrEmpty(job.NewName) ? job.Name : job.NewName))
                Report.Problems.Add(job.Name + ": the new view kept the name '" + ShtmModel.ElementName(newView) + "'");
            ApplyTemplate(job, newView, options);
            Isolated(newView, "its revision clouds were not taken off", () => StripClouds(newView));
            if (job.Action != ShtmPlan.Dependent) Isolated(newView, "it was not cleaned", () => CleanView(newView, options));
            if (!options.RetainRoomNames) Isolated(newView, "its room tags were not taken off", () => StripRoomTags(newId));
            if (options.TagRooms && job.Action != ShtmPlan.Dependent) Isolated(newView, "its rooms were not tagged", () => TagRooms(newView));
            made[ShtmModel.Eid(oldView.Id)] = ShtmModel.Eid(newId);
            Report.Views++;
        }

        // ---- cleaning the new views and sheets ----

        /// <summary>The elements of a class this view owns - not ones another view owns that show in it. Group members are left.</summary>
        private List<ElementId> Owned(View view, Type kind, Func<Element, bool> keep = null)
        {
            var found = new List<ElementId>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc, view.Id).OfClass(kind))
                {
                    try
                    {
                        if (ShtmModel.Eid(element.OwnerViewId) != ShtmModel.Eid(view.Id)) continue;
                        if (ShtmModel.Eid(element.GroupId) > 0)
                        {
                            Clean("left in groups", 1);
                            continue;
                        }
                        if (keep != null && !keep(element)) continue;
                        found.Add(element.Id);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return found;
        }

        private int Delete(List<ElementId> ids, string what, View view)
        {
            if (ids == null || ids.Count == 0) return 0;
            int gone = 0;
            try
            {
                doc.Delete(ids);
                gone = ids.Count;
            }
            catch (Exception)
            {
                foreach (ElementId id in ids)
                {
                    try
                    {
                        doc.Delete(id);
                        gone++;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            if (gone > 0)
            {
                Clean(what, gone);
                Trace("  " + gone + " " + what + " removed from " + ShtmModel.ElementName(view));
            }
            return gone;
        }

        private void CleanView(View view, ShtmDupOptions options)
        {
            if (options.StripAnnotation)
            {
                Delete(Owned(view, typeof(TextNote)), "text note(s)", view);
                Delete(Owned(view, typeof(IndependentTag)), "tag(s)", view);
            }
            if (options.StripLines)
            {
                Delete(Owned(view, typeof(CurveElement), c => ((CurveElement)c).CurveElementType == CurveElementType.DetailCurve), "line(s)", view);
                Delete(Owned(view, typeof(FilledRegion)), "filled region(s)", view);
            }
        }

        /// <summary>Every room on the plan's level gets a tag (the project's and loaded links'); any '?' room tag is taken off.</summary>
        private void TagRooms(View view)
        {
            Level level = null;
            try
            {
                level = view.GenLevel;
            }
            catch (Exception)
            {
            }
            if (level == null) return;
            var tagged = new HashSet<string>(StringComparer.Ordinal);
            var orphans = new List<ElementId>();
            foreach (RoomTag tag in RoomTags(view))
            {
                try
                {
                    if (tag.IsOrphaned)
                    {
                        orphans.Add(tag.Id);
                        continue;
                    }
                    LinkElementId key = tag.TaggedRoomId;
                    long link = ShtmModel.Eid(key.LinkInstanceId);
                    tagged.Add(link + ":" + (link > 0 ? ShtmModel.Eid(key.LinkedElementId) : ShtmModel.Eid(key.HostElementId)));
                }
                catch (Exception)
                {
                }
            }
            Delete(orphans, "'?' room tag(s)", view);
            int made = 0;
            foreach (var entry in RoomsOn(view, level))
            {
                long linkId = entry.Item1;
                Room room = entry.Item2;
                XYZ point = entry.Item3;
                string key = linkId + ":" + ShtmModel.Eid(room.Id);
                if (tagged.Contains(key)) continue;
                try
                {
                    LinkElementId target = linkId > 0 ? new LinkElementId(ShtmModel.NewId(linkId), room.Id) : new LinkElementId(room.Id);
                    if (doc.Create.NewRoomTag(target, new UV(point.X, point.Y), view.Id) != null)
                    {
                        made++;
                        tagged.Add(key);
                    }
                }
                catch (Exception error)
                {
                    Trace("  room " + ShtmModel.ElementName(room) + " not tagged: " + ShtmWrite.Plainly(error));
                }
            }
            if (made > 0)
            {
                Clean("room tag(s) added", made);
                Trace("  " + made + " room tag(s) added to " + ShtmModel.ElementName(view));
            }
        }

        private List<RoomTag> RoomTags(View view)
        {
            try
            {
                return new FilteredElementCollector(doc, view.Id).OfCategory(BuiltInCategory.OST_RoomTags).WhereElementIsNotElementType()
                                                                 .OfType<RoomTag>().ToList();
            }
            catch (Exception)
            {
                return new List<RoomTag>();
            }
        }

        /// <summary>(link instance id or -1, room, point in this model) for every placed room on the view's level and inside its crop.</summary>
        private List<Tuple<long, Room, XYZ>> RoomsOn(View view, Level level)
        {
            var rooms = new List<Tuple<long, Room, XYZ>>();
            BoundingBoxXYZ crop = null;
            try
            {
                if (view.CropBoxActive) crop = view.CropBox;
            }
            catch (Exception)
            {
            }
            Func<XYZ, bool> inside = point =>
            {
                if (crop == null) return true;
                try
                {
                    XYZ local = crop.Transform.Inverse.OfPoint(point);
                    return crop.Min.X <= local.X && local.X <= crop.Max.X && crop.Min.Y <= local.Y && local.Y <= crop.Max.Y;
                }
                catch (Exception)
                {
                    return true;
                }
            };
            Func<Room, bool> placed = room =>
            {
                try
                {
                    return room.Area > 0 && room.Location is LocationPoint;
                }
                catch (Exception)
                {
                    return false;
                }
            };
            try
            {
                foreach (Room room in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>())
                {
                    if (!placed(room) || ShtmModel.Eid(room.LevelId) != ShtmModel.Eid(level.Id)) continue;
                    XYZ point = ((LocationPoint)room.Location).Point;
                    if (inside(point)) rooms.Add(Tuple.Create(-1L, room, point));
                }
            }
            catch (Exception)
            {
            }
            List<RevitLinkInstance> links;
            try
            {
                links = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().ToList();
            }
            catch (Exception)
            {
                links = new List<RevitLinkInstance>();
            }
            foreach (RevitLinkInstance link in links)
            {
                try
                {
                    Document linkDoc = link.GetLinkDocument();
                    if (linkDoc == null) continue;
                    Transform transform = link.GetTotalTransform();
                    foreach (Room room in new FilteredElementCollector(linkDoc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType()
                                                                               .OfType<Room>())
                    {
                        if (!placed(room)) continue;
                        XYZ point = transform.OfPoint(((LocationPoint)room.Location).Point);
                        // ProjectElevation: from the internal origin, the frame the transformed point is in
                        if (!ShtmCore.NearLevel(point.Z, level.ProjectElevation)) continue;
                        if (inside(point)) rooms.Add(Tuple.Create(ShtmModel.Eid(link.Id), room, point));
                    }
                }
                catch (Exception error)
                {
                    Trace("  a linked model's rooms could not be read: " + ShtmWrite.Plainly(error));
                }
            }
            return rooms;
        }

        /// <summary>A view placed again as it is carries its revision clouds onto the new sheet: said, not left to be found.</summary>
        private void NoteReusedClouds(long viewId, string name)
        {
            try
            {
                var view = doc.GetElement(ShtmModel.NewId(viewId)) as View;
                if (view == null) return;
                int count = new FilteredElementCollector(doc, view.Id).OfClass(typeof(RevisionCloud))
                                                                       .Count(c => ShtmModel.Eid(c.OwnerViewId) == viewId);
                if (count > 0)
                    Report.Notes.Add(name + " is placed again as it is and carries " + count + " revision cloud(s) - they show on the new sheets. " +
                                     "Set it to be duplicated in Options to start it clean.");
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Every revision cloud the new view owns, deleted. A cloud on an issued revision is locked, so that revision is un-issued for
        /// the delete and issued again straight after.
        /// </summary>
        private void StripClouds(View view)
        {
            List<RevisionCloud> clouds;
            try
            {
                clouds = new FilteredElementCollector(doc, view.Id).OfClass(typeof(RevisionCloud)).Cast<RevisionCloud>()
                                                                   .Where(c => ShtmModel.Eid(c.OwnerViewId) == ShtmModel.Eid(view.Id)).ToList();
            }
            catch (Exception)
            {
                clouds = new List<RevisionCloud>();
            }
            if (clouds.Count == 0) return;
            var reissue = new List<Revision>();
            foreach (RevisionCloud cloud in clouds)
            {
                try
                {
                    var revision = doc.GetElement(cloud.RevisionId) as Revision;
                    if (revision != null && revision.Issued && !reissue.Any(r => r.Id == revision.Id))
                    {
                        revision.Issued = false;
                        reissue.Add(revision);
                    }
                }
                catch (Exception)
                {
                }
            }
            try
            {
                Report.CloudsRemoved += Delete(clouds.Select(c => c.Id).ToList(), "revision cloud(s)", view);
            }
            finally
            {
                foreach (Revision revision in reissue)
                {
                    try
                    {
                        revision.Issued = true;
                    }
                    catch (Exception error)
                    {
                        Report.Problems.Add("revision " + ShtmModel.ElementName(revision) + " could not be issued again after its clouds were taken off a " +
                                            "new view (" + ShtmWrite.Plainly(error) + ")");
                    }
                }
            }
        }

        /// <summary>One clean-up step in a sub-transaction of its own, so a refusal is rolled back alone.</summary>
        private void Isolated(View view, string label, Action action)
        {
            using (var sub = new SubTransaction(doc))
            {
                try
                {
                    sub.Start();
                    action();
                    sub.Commit();
                }
                catch (Exception error)
                {
                    try
                    {
                        if (sub.HasStarted() && !sub.HasEnded()) sub.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    Report.Problems.Add(ShtmModel.ElementName(view) + ": " + label + " - left as it was (" + ShtmWrite.Plainly(error) + ")");
                }
            }
        }

        private void Record(List<string> failures)
        {
            foreach (string line in failures ?? new List<string>()) Trace("    Revit said: " + line);
        }

        private bool ViewChunk(List<ShtmJob> chunk, ShtmDupOptions options, out string problem)
        {
            problem = null;
            var made = new Dictionary<long, long>();
            var failures = new List<string>();
            TransactionStatus status;
            using (Transaction transaction = ShtmWrite.Start(doc, "RevoBIM - duplicate views", failures))
            {
                try
                {
                    foreach (ShtmJob job in chunk) OneView(job, options, made);
                    status = transaction.Commit();
                }
                catch (Exception error)
                {
                    try
                    {
                        if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    Record(failures);
                    problem = ShtmWrite.Plainly(error);
                    return false;
                }
            }
            Record(failures);
            if (status != TransactionStatus.Committed)
            {
                problem = "Revit reported " + status + ShtmWrite.Because(failures);
                return false;
            }
            foreach (var pair in made) newViews[pair.Key] = pair.Value;
            return true;
        }

        public void MakeViews(ShtmDupPlan plan, ShtmDupOptions options, Action<int, int, int, string> progress)
        {
            List<ShtmJob> jobs = plan.Jobs;
            int total = Math.Max(1, jobs.Count), done = 0;
            for (int index = 0; index < jobs.Count; index += Chunk)
            {
                var chunk = jobs.Skip(index).Take(Chunk).ToList();
                string problem;
                bool ok = ViewChunk(chunk, options, out problem);
                if (!ok && chunk.Count > 1)
                {
                    // one at a time, so the one at fault is named and only that one is lost
                    foreach (ShtmJob job in chunk)
                    {
                        string one;
                        if (!ViewChunk(new List<ShtmJob> { job }, options, out one)) Report.Problems.Add(job.Name + ": " + one);
                    }
                }
                else if (!ok)
                {
                    Report.Problems.Add(chunk[0].Name + ": " + problem);
                }
                done += chunk.Count;
                if (progress != null) progress(done * 100 / total, done, total, "views");
            }
        }

        // ============ grid and level stretch ============

        /// <summary>
        /// In two waves with a commit between them: the parents and plain duplicates first, then each dependent - Revit propagates a
        /// primary's extents to its dependents when the document regenerates.
        /// </summary>
        public void MatchDatums(ShtmDupPlan plan, ShtmDupOptions options)
        {
            if (!options.GridExtents) return;
            var jobs = plan.Jobs.Where(j => j.Action != ShtmPlan.Reuse && newViews.ContainsKey(j.OldId) && newViews[j.OldId] != 0).ToList();
            var waves = new[]
            {
                Tuple.Create(jobs.Where(j => j.Action != ShtmPlan.Dependent).ToList(), "the views"),
                Tuple.Create(jobs.Where(j => j.Action == ShtmPlan.Dependent).ToList(), "the dependent views"),
            };
            foreach (var wave in waves)
            {
                if (wave.Item1.Count == 0) continue;
                var failures = new List<string>();
                TransactionStatus status;
                using (Transaction transaction = ShtmWrite.Start(doc, "RevoBIM - match the grid stretch", failures))
                {
                    try
                    {
                        foreach (ShtmJob job in wave.Item1) MatchOne(job);
                        doc.Regenerate();
                        status = transaction.Commit();
                    }
                    catch (Exception error)
                    {
                        try
                        {
                            if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                        }
                        catch (Exception)
                        {
                        }
                        Report.Problems.Add("the grid stretch on " + wave.Item2 + " was not matched - " + ShtmWrite.Plainly(error));
                        Record(failures);
                        continue;
                    }
                }
                Record(failures);
                if (status != TransactionStatus.Committed)
                    Report.Problems.Add("the grid stretch on " + wave.Item2 + " reported " + status + ShtmWrite.Because(failures));
            }
            VerifyDatums(jobs);
        }

        private void MatchOne(ShtmJob job)
        {
            var oldView = doc.GetElement(ShtmModel.NewId(job.OldId)) as View;
            long made;
            newViews.TryGetValue(job.OldId, out made);
            var newView = doc.GetElement(ShtmModel.NewId(made)) as View;
            if (oldView == null || newView == null) return;
            Trace("matching datums: " + job.Name + " -> " + job.NewName);
            CopyDatumExtents(oldView, newView);
        }

        /// <summary>Every line that was supposed to be copied is read back out of the new view.</summary>
        private void VerifyDatums(List<ShtmJob> jobs)
        {
            int wrong = 0, looked = 0;
            foreach (ShtmJob job in jobs)
            {
                var oldView = doc.GetElement(ShtmModel.NewId(job.OldId)) as View;
                long made;
                newViews.TryGetValue(job.OldId, out made);
                var newView = doc.GetElement(ShtmModel.NewId(made)) as View;
                if (oldView == null || newView == null) continue;
                List<long> ids;
                if (!stretched.TryGetValue(job.OldId, out ids)) continue;
                foreach (long id in ids)
                {
                    var datum = doc.GetElement(ShtmModel.NewId(id)) as DatumPlane;
                    if (datum == null) continue;
                    looked++;
                    double[][] wanted = LineOf(datum, oldView), got = LineOf(datum, newView);
                    if (ShtmCore.SameLine(ShtmCore.FitLine(got, wanted), got)) continue;
                    wrong++;
                    Trace("  " + job.NewName + ": '" + ShtmModel.ElementName(datum) + "' did not take the stretch");
                }
            }
            if (wrong > 0) Report.Problems.Add(wrong + " of " + looked + " grid/level line(s) did not take the stretch from the view they were copied from");
            else Trace("all " + looked + " stretched datum line(s) read back correctly");
        }

        // ============ sheets ============

        private static void CopyValue(Parameter from, Parameter to)
        {
            if (from.StorageType == StorageType.String) to.Set(from.AsString() ?? "");
            else if (from.StorageType == StorageType.Integer) to.Set(from.AsInteger());
            else if (from.StorageType == StorageType.Double) to.Set(from.AsDouble());
            else if (from.StorageType == StorageType.ElementId) to.Set(from.AsElementId());
        }

        private static void CopySheetParameters(ViewSheet source, ViewSheet target)
        {
            foreach (Parameter param in source.Parameters)
            {
                string name;
                try
                {
                    if (param.IsReadOnly) continue;
                    name = param.Definition.Name;
                }
                catch (Exception)
                {
                    continue;
                }
                if (ShtmWrite.SkipParams.Contains(name)) continue;
                try
                {
                    Parameter to = ShtmModel.FindParameter(target, name);
                    if (to == null || to.IsReadOnly || param.StorageType != to.StorageType) continue;
                    CopyValue(param, to);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>The title block's own parameters - and only its own: anything the sheet carries was copied onto the sheet.</summary>
        private int CopyTitleblockParameters(long sourceSheetId, ViewSheet newSheet)
        {
            long sourceInstance = ShtmModel.TitleblockOf(doc, sourceSheetId)[1];
            if (sourceInstance == 0) return 0;
            Element old = doc.GetElement(ShtmModel.NewId(sourceInstance));
            long newInstance = ShtmModel.TitleblockOf(doc, ShtmModel.Eid(newSheet.Id))[1];
            if (newInstance == 0 || old == null) return 0;
            Element target = doc.GetElement(ShtmModel.NewId(newInstance));
            if (target == null) return 0;
            var sheetNames = new List<string>();
            try
            {
                foreach (Parameter param in newSheet.Parameters)
                {
                    try
                    {
                        sheetNames.Add(param.Definition.Name);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            var titleblockNames = new List<string>();
            foreach (Parameter param in old.Parameters)
            {
                try
                {
                    if (!param.IsReadOnly) titleblockNames.Add(param.Definition.Name);
                }
                catch (Exception)
                {
                }
            }
            var wanted = new HashSet<string>(ShtmCore.TitleblockCopyNames(titleblockNames, sheetNames, ShtmWrite.SkipParams), StringComparer.Ordinal);
            int copied = 0;
            foreach (Parameter param in old.Parameters)
            {
                string name;
                try
                {
                    if (param.IsReadOnly) continue;
                    name = param.Definition.Name;
                }
                catch (Exception)
                {
                    continue;
                }
                if (!wanted.Contains(name)) continue;
                try
                {
                    Parameter to = ShtmModel.FindParameter(target, name);
                    if (to == null || to.IsReadOnly || param.StorageType != to.StorageType) continue;
                    CopyValue(param, to);
                    copied++;
                }
                catch (Exception)
                {
                }
            }
            return copied;
        }

        private void PushNameParameters(ViewSheet sheet, string name, IList<string> nameParams, List<string> reserved, string delimiter)
        {
            if (nameParams == null || nameParams.Count == 0) return;
            var skipped = new List<string>();
            foreach (var write in ShtmCore.NamePushPlan(name, nameParams, reserved, delimiter, skipped))
            {
                string problem = ShtmWrite.WriteText(sheet, write.Key, write.Value);
                if (problem != null && !string.IsNullOrEmpty(write.Value)) Report.Problems.Add(ShtmModel.SheetNumber(sheet) + ": " + problem);
            }
            foreach (string parameter in skipped)
            {
                string note = parameter + " is set by the browser grouping, so the sheet name was not pushed into it";
                if (!Report.Notes.Contains(note)) Report.Notes.Add(note);
            }
        }

        private void ApplyGrouping(ViewSheet sheet, Dictionary<string, string> grouping)
        {
            foreach (var pair in grouping)
            {
                if (pair.Value == null) continue;
                string problem = ShtmWrite.WriteText(sheet, pair.Key, pair.Value);
                if (problem != null) Report.Problems.Add(ShtmModel.SheetNumber(sheet) + ": " + problem);
            }
        }

        private int Place(ShtmCore.SheetPreview row, ViewSheet newSheet, ShtmDupPlan plan)
        {
            int placed = 0;
            foreach (ShtmPlacement placement in plan.Placements)
            {
                if (placement.Sheet != row.Id) continue;
                long newViewId;
                if (!newViews.TryGetValue(placement.View, out newViewId) || newViewId == 0) continue;
                Element source = doc.GetElement(ShtmModel.NewId(placement.Src));
                try
                {
                    if (placement.Kind == "schedule")
                    {
                        var instance = source as ScheduleSheetInstance;
                        XYZ point = instance != null ? instance.Point : XYZ.Zero;
                        if (ScheduleSheetInstance.Create(doc, newSheet.Id, ShtmModel.NewId(newViewId), point) != null) placed++;
                        continue;
                    }
                    var sourcePort = source as Viewport;
                    XYZ centre = sourcePort != null ? sourcePort.GetBoxCenter() : null;
                    if (centre == null)
                    {
                        Report.Problems.Add(row.NewNumber + ": the source viewport could not be read");
                        continue;
                    }
                    if (!Viewport.CanAddViewToSheet(doc, newSheet.Id, ShtmModel.NewId(newViewId)))
                    {
                        Report.Problems.Add(row.NewNumber + ": Revit will not put that view on a sheet - it is already placed on another one");
                        continue;
                    }
                    Viewport viewport = Viewport.Create(doc, newSheet.Id, ShtmModel.NewId(newViewId), centre);
                    if (viewport == null) continue;
                    placed++;
                    try
                    {
                        viewport.ChangeTypeId(sourcePort.GetTypeId());
                    }
                    catch (Exception)
                    {
                    }
                    try
                    {
                        viewport.LabelOffset = sourcePort.LabelOffset;
                    }
                    catch (Exception)
                    {
                    }
                }
                catch (Exception error)
                {
                    Report.Problems.Add(row.NewNumber + ": " + error.Message);
                }
            }
            Report.Placed += placed;
            return placed;
        }

        /// <summary>
        /// The sheet and its number in a transaction of its own - the part that has to happen - then each optional step in its own, so a
        /// step Revit refuses costs that step and not the sheet.
        /// </summary>
        private ElementId OneSheet(ShtmCore.SheetPreview row, ShtmDupPlan plan, ShtmDupOptions options, Dictionary<string, string> grouping,
                                   IList<string> nameParams)
        {
            var source = doc.GetElement(ShtmModel.NewId(row.Id)) as ViewSheet;
            if (source == null)
            {
                Report.Problems.Add(row.OldNumber + ": the source sheet could not be read");
                Trace("sheet " + row.OldNumber + ": source element " + row.Id + " came back None");
                return null;
            }
            bool placeholder = false;
            try
            {
                placeholder = source.IsPlaceholder;
            }
            catch (Exception)
            {
            }
            long typeId = 0;
            if (!placeholder)
            {
                try
                {
                    typeId = ShtmModel.TitleblockOf(doc, row.Id)[0];
                }
                catch (Exception error)
                {
                    Trace("sheet " + row.OldNumber + ": no title block read (" + error.Message + ")");
                }
            }
            Trace("sheet " + row.OldNumber + " -> " + row.NewNumber + ": placeholder=" + (placeholder ? "True" : "False") + " titleblock type=" + typeId);

            ViewSheet newSheet;
            var failures = new List<string>();
            TransactionStatus status;
            using (Transaction transaction = ShtmWrite.Start(doc, "RevoBIM - new sheet", failures))
            {
                try
                {
                    if (placeholder) newSheet = ViewSheet.CreatePlaceholder(doc);
                    else if (typeId != 0) newSheet = ViewSheet.Create(doc, ShtmModel.NewId(typeId));
                    else newSheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
                    if (newSheet == null) throw new InvalidOperationException("ViewSheet.Create returned nothing");
                    Trace("  created id=" + ShtmModel.Eid(newSheet.Id));
                    newSheet.SheetNumber = row.NewNumber;
                    Trace("  numbered " + row.NewNumber);
                    status = transaction.Commit();
                }
                catch (Exception error)
                {
                    try
                    {
                        if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    Report.Problems.Add(row.NewNumber + ": the sheet was not made - " + ShtmWrite.Plainly(error));
                    Trace("  FAILED making the sheet: " + ShtmWrite.Plainly(error));
                    Record(failures);
                    return null;
                }
            }
            Record(failures);
            if (status != TransactionStatus.Committed)
            {
                Report.Problems.Add(row.NewNumber + ": the sheet was not made - Revit reported " + status + ShtmWrite.Because(failures));
                Trace("  commit reported " + status);
                return null;
            }
            ElementId newId = newSheet.Id;

            var steps = new List<Tuple<string, Action<ViewSheet>>>
            {
                Tuple.Create<string, Action<ViewSheet>>("the name and the sheet's parameters", sheet =>
                {
                    if (!ShtmWrite.SetElementName(sheet, row.NewName)) Report.Problems.Add(row.NewNumber + ": the name would not take");
                    if (options.CopySheetParams)
                    {
                        CopySheetParameters(source, sheet);
                        try
                        {
                            if (sheet.SheetNumber != row.NewNumber) sheet.SheetNumber = row.NewNumber;
                        }
                        catch (Exception)
                        {
                        }
                    }
                }),
                Tuple.Create<string, Action<ViewSheet>>("clearing the revisions", sheet =>
                {
                    try
                    {
                        sheet.SetAdditionalRevisionIds(new List<ElementId>());
                    }
                    catch (Exception error)
                    {
                        Trace("  revisions not cleared: " + ShtmWrite.Plainly(error));
                    }
                    Isolated(sheet, "its revision clouds were not taken off", () => StripClouds(sheet));
                    Isolated(sheet, "it was not cleaned", () => CleanView(sheet, options));
                }),
                Tuple.Create<string, Action<ViewSheet>>("placing the views", sheet =>
                {
                    bool held = false;
                    try
                    {
                        held = sheet.IsPlaceholder;
                    }
                    catch (Exception)
                    {
                    }
                    if (held) return;
                    Trace("  " + Place(row, sheet, plan) + " view(s) placed");
                    if (options.CopyTitleblockParams) Trace("  " + CopyTitleblockParameters(row.Id, sheet) + " title block parameter(s) copied");
                }),
                Tuple.Create<string, Action<ViewSheet>>("the grouping and the name parameters", sheet =>
                {
                    // the name push first, never into a parameter the grouping writes; the typed value wins
                    var reserved = grouping.Where(p => p.Value != null).Select(p => p.Key).ToList();
                    if (options.WriteNameParams) PushNameParameters(sheet, row.NewName, nameParams, reserved, options.NameDelimiter);
                    ApplyGrouping(sheet, grouping);
                }),
            };
            foreach (var step in steps)
            {
                failures = new List<string>();
                using (Transaction transaction = ShtmWrite.Start(doc, "RevoBIM - " + step.Item1, failures))
                {
                    try
                    {
                        var sheet = doc.GetElement(newId) as ViewSheet;
                        if (sheet == null) throw new InvalidOperationException("the new sheet could not be read back");
                        step.Item2(sheet);
                        status = transaction.Commit();
                    }
                    catch (Exception error)
                    {
                        try
                        {
                            if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                        }
                        catch (Exception)
                        {
                        }
                        Report.Problems.Add(row.NewNumber + ": " + step.Item1 + " failed - " + ShtmWrite.Plainly(error));
                        Trace("  FAILED " + step.Item1 + ": " + ShtmWrite.Plainly(error));
                        Record(failures);
                        continue;
                    }
                }
                if (status != TransactionStatus.Committed)
                {
                    Report.Problems.Add(row.NewNumber + ": " + step.Item1 + " reported " + status + ShtmWrite.Because(failures));
                    Trace("  " + step.Item1 + " reported " + status);
                }
                Record(failures);
            }
            return newId;
        }

        private void Landed(ShtmCore.SheetPreview row, long? newId, string reason)
        {
            if (OnSheet == null) return;
            try
            {
                OnSheet(row, newId, reason ?? "");
            }
            catch (Exception error)
            {
                Trace("  the sheet callback failed: " + ShtmWrite.Plainly(error));
            }
        }

        /// <summary>
        /// Several sets, one after another, as one undo step. Each set is a full copy of the sources, so the view map is cleared between
        /// sets; each keeps its own group (and rollback) inside the outer one.
        /// </summary>
        public ShtmDupReport RunBatches(IList<ShtmBatch> batches, IList<string> nameParams)
        {
            int total = batches.Count;
            using (var outer = new TransactionGroup(doc, "RevoBIM Sheet Manager - Duplicate sets"))
            {
                try
                {
                    outer.Start();
                    for (int position = 0; position < batches.Count; position++)
                    {
                        ShtmBatch batch = batches[position];
                        newViews = new Dictionary<long, long>();
                        stretched = new Dictionary<long, List<long>>();
                        Trace("===== set " + (position + 1) + " of " + total + ": " + batch.Template + " =====");
                        int p = position;
                        Action<int, int, int, string> outerProgress = Progress;
                        Action<int, int, int, string> scoped = (percent, done, count, label) =>
                        {
                            if (outerProgress != null) outerProgress(percent, done, count, "set " + (p + 1) + " of " + total + " - " + label);
                        };
                        Run(batch.Plan, batch.SheetRows, batch.Options, batch.Grouping, nameParams, scoped, false);
                    }
                    outer.Assimilate();
                }
                catch (Exception error)
                {
                    try
                    {
                        if (outer.HasStarted() && !outer.HasEnded()) outer.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    Report.Problems.Add("the sets were rolled back: " + ShtmWrite.Plainly(error));
                    TakeBack(0, "rolled back with every set");
                }
            }
            Verify();
            SayCleaned();
            return Report;
        }

        private void SayCleaned()
        {
            var parts = new List<string>();
            if (Report.CloudsRemoved > 0) parts.Add(Report.CloudsRemoved + " revision cloud(s)");
            foreach (var pair in Report.Cleaned) parts.Add(pair.Value + " " + pair.Key);
            if (parts.Count == 0) return;
            Report.Debug.Add("cleaned: " + string.Join(", ", parts));
            Trace("cleaned: " + string.Join(", ", parts));
        }

        /// <summary>Everything reported created since start was undone by a rollback: said to the window, taken out of the report.</summary>
        private void TakeBack(int start, string reason)
        {
            var undone = created.Skip(start).ToList();
            if (start < created.Count) created.RemoveRange(start, created.Count - start);
            foreach (var pair in undone)
            {
                Report.Sheets.Remove(pair.Value);
                Landed(pair.Key, null, reason);
            }
        }

        /// <summary>One TransactionGroup so Revit's undo sees one step, and a transaction per sheet so one refusal cannot roll back the rest.</summary>
        public ShtmDupReport Run(ShtmDupPlan plan, List<ShtmCore.SheetPreview> sheetRows, ShtmDupOptions options, Dictionary<string, string> grouping,
                                 IList<string> nameParams, Action<int, int, int, string> progress, bool verifyAfter = true)
        {
            Trace("Revit " + ShtmWrite.RevitVersion(doc));
            Trace("options: " + options.Settled());
            Trace("grouping: " + (grouping.Count == 0 ? "(none)" : string.Join("; ", grouping.OrderBy(p => p.Key, StringComparer.Ordinal)
                                                                                           .Select(p => p.Key + "=" + p.Value))));
            Trace("name parameters: " + string.Join(", ", nameParams ?? new List<string>()));
            Trace(plan.Jobs.Count + " view job(s), " + plan.Placements.Count + " placement(s), " + sheetRows.Count + " sheet row(s)");
            foreach (ShtmJob job in plan.Jobs) Trace("  job " + job.OldId + " " + job.Action + " '" + job.Name + "' -> '" + job.NewName + "'");
            foreach (ShtmCore.SheetPreview entry in sheetRows)
                Trace("  sheet " + entry.OldNumber + " -> " + entry.NewNumber + " [" + entry.Status + "] " + (entry.Note ?? ""));
            int madeBefore = created.Count;
            using (var group = new TransactionGroup(doc, "RevoBIM Sheet Manager - Duplicate"))
            {
                try
                {
                    group.Start();
                    ShtmModel.Borrow(doc, plan.Jobs.Where(j => j.Action == ShtmPlan.Dependent && j.ParentOld != 0).Select(j => j.ParentOld));
                    MakeViews(plan, options, progress);
                    MatchDatums(plan, options);
                    var live = sheetRows.Where(r => r.Status != "bad").ToList();
                    int total = Math.Max(1, live.Count);
                    for (int index = 0; index < live.Count; index++)
                    {
                        ShtmCore.SheetPreview row = live[index];
                        int before = Report.Problems.Count;
                        ElementId newId = OneSheet(row, plan, options, grouping, nameParams);
                        var said = Report.Problems.Skip(before).ToList();
                        if (newId != null)
                        {
                            var entry = new ShtmDupReport.Made { Id = ShtmModel.Eid(newId), Number = row.NewNumber, Name = row.NewName };
                            Report.Sheets.Add(entry);
                            created.Add(new KeyValuePair<ShtmCore.SheetPreview, ShtmDupReport.Made>(row, entry));
                        }
                        Landed(row, newId == null ? (long?)null : ShtmModel.Eid(newId), said.Count > 0 ? said[0] : "");
                        if (progress != null) progress((index + 1) * 100 / total, index + 1, total, "sheets");
                    }
                    foreach (ShtmCore.SheetPreview row in sheetRows.Where(r => r.Status == "bad"))
                    {
                        string note = string.IsNullOrEmpty(row.Note) ? "blocked" : row.Note;
                        Report.Problems.Add(row.OldNumber + ": not duplicated - " + note);
                        Landed(row, null, note);
                    }
                    Trace("assimilating");
                    group.Assimilate();
                }
                catch (Exception error)
                {
                    try
                    {
                        if (group.HasStarted() && !group.HasEnded()) group.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    Report.Problems.Add("the run was rolled back: " + ShtmWrite.Plainly(error));
                    Trace("ROLLED BACK: " + ShtmWrite.Plainly(error));
                    TakeBack(madeBefore, "rolled back with the rest of its set");
                }
            }
            if (verifyAfter) Verify();
            return Report;
        }

        /// <summary>How many sheets are actually on the new numbers is the answer, not how many calls Revit accepted.</summary>
        public void Verify()
        {
            var existing = new Dictionary<string, ViewSheet>(StringComparer.Ordinal);
            try
            {
                foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
                    existing[ShtmModel.SheetNumber(sheet).Trim().ToLowerInvariant()] = sheet;
            }
            catch (Exception)
            {
            }
            int confirmed = 0;
            foreach (ShtmDupReport.Made record in Report.Sheets)
            {
                ViewSheet sheet;
                if (!existing.TryGetValue((record.Number ?? "").Trim().ToLowerInvariant(), out sheet))
                {
                    Report.Problems.Add(record.Number + ": reported created but is not in the model");
                    continue;
                }
                confirmed++;
                if (ShtmModel.ElementName(sheet) != record.Name)
                    Report.Problems.Add(record.Number + ": the name read back as '" + ShtmModel.ElementName(sheet) + "'");
            }
            Report.Confirmed = confirmed;
        }
    }
}
