using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.ClashAnalysis
{
    /// <summary>Deletes warnings so Revit does not stop the run with a dialog, and keeps the text of anything worse for the report.</summary>
    internal sealed class CaSwallow : IFailuresPreprocessor
    {
        public readonly List<string> Errors = new List<string>();

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            try
            {
                foreach (FailureMessageAccessor msg in accessor.GetFailureMessages())
                {
                    try
                    {
                        if (msg.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(msg);
                        else Errors.Add(msg.GetDescriptionText());
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return FailureProcessingResult.Continue;
        }
    }

    public sealed class CaPlaceResult
    {
        public int Placed, CommentsOk, WorksetRefused, LevelRefused, Skipped;
        public List<Tuple<int, string>> Failed = new List<Tuple<int, string>>();
        public string GroupName = "", ViewLevel = "", WorksetCreated = "";
        public bool GroupOk;
        public List<Tuple<string, string, int>> Groups = new List<Tuple<string, string, int>>();
    }

    public sealed class CaScheduleResult
    {
        public ElementId Id;
        public bool Created, Opened;
        public string Family = "", Filter = "";
        public int Rows;
        public double WidthMm;
        public List<string> Notes = new List<string>();
    }

    /// <summary>
    /// Clash Analysis - every write to the model (port of ca_jobs.py). Each runs inside the ExternalEvent; everything a run creates is
    /// wrapped so a failure rolls it back, warnings are swallowed, every commit's status is checked and every write is read back.
    /// </summary>
    public static class CaJobs
    {
        private static Transaction Begin(Document doc, string name, out CaSwallow sw)
        {
            var t = new Transaction(doc, name);
            sw = new CaSwallow();
            t.Start();
            try
            {
                FailureHandlingOptions opts = t.GetFailureHandlingOptions();
                opts.SetFailuresPreprocessor(sw);
                t.SetFailureHandlingOptions(opts);
            }
            catch (Exception)
            {
            }
            return t;
        }

        private static void Commit(Transaction t, CaSwallow sw, string what)
        {
            TransactionStatus status = t.Commit();
            if (status != TransactionStatus.Committed)
            {
                string detail = sw.Errors.Count > 0 ? string.Join("; ", sw.Errors) : status.ToString();
                throw new InvalidOperationException(what + " was not committed: " + detail);
            }
        }

        private static void Abandon(Transaction t)
        {
            try { if (t.HasStarted() && !t.HasEnded()) t.RollBack(); } catch (Exception) { }
        }

        /// <summary>Check elements out before writing. Returns the ids the user could not borrow.</summary>
        private static List<ElementId> Borrow(Document doc, List<ElementId> ids)
        {
            try { if (!doc.IsWorkshared || ids.Count == 0) return new List<ElementId>(); } catch (Exception) { return new List<ElementId>(); }
            try
            {
                var held = new HashSet<long>(WorksharingUtils.CheckoutElements(doc, ids).Select(i => i.Value));
                return ids.Where(i => !held.Contains(i.Value)).ToList();
            }
            catch (Exception)
            {
                return new List<ElementId>(ids);
            }
        }

        private static bool SetName(Element element, string name)
        {
            try { element.Name = name; } catch (Exception) { }
            return CaRevit.ElemName(element) == name;
        }

        /// <summary>True when the element ends up on the workset.</summary>
        private static bool SetWorkset(Element element, WorksetId worksetId)
        {
            if (worksetId == null) return true;
            int target = worksetId.IntegerValue;
            try { if (element.WorksetId.IntegerValue == target) return true; } catch (Exception) { }
            try
            {
                Parameter p = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                if (p != null && !p.IsReadOnly) p.Set(target);
            }
            catch (Exception)
            {
            }
            try { return element.WorksetId.IntegerValue == target; } catch (Exception) { return false; }
        }

        private static bool SetComment(Element element, string text)
        {
            try
            {
                Parameter p = element.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                if (p == null || p.IsReadOnly) p = element.LookupParameter("Comments");
                if (p == null) return false;
                p.Set(text);
                return (p.AsString() ?? "") == text;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static List<string> GroupTypeNames(Document doc)
        {
            try { return new FilteredElementCollector(doc).OfClass(typeof(GroupType)).Select(CaRevit.ElemName).ToList(); } catch (Exception) { return new List<string>(); }
        }

        private static FamilyInstance PlaceOne(Document doc, XYZ point, FamilySymbol symbol, Level level, out string error)
        {
            error = null;
            Exception last = null;
            try
            {
                FamilyInstance inst = doc.Create.NewFamilyInstance(point, symbol, level, StructuralType.NonStructural);
                if (inst != null) return inst;
            }
            catch (Exception ex)
            {
                last = ex;
            }
            try
            {
                FamilyInstance inst = doc.Create.NewFamilyInstance(point, symbol, StructuralType.NonStructural);
                if (inst != null) return inst;
            }
            catch (Exception ex)
            {
                last = ex;
            }
            error = last != null ? last.Message : "Revit placed nothing";
            return null;
        }

        private static readonly BuiltInParameter[] LevelParams = { BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM };

        private static ElementId LevelOf(FamilyInstance inst)
        {
            try { if (inst.LevelId != null && inst.LevelId != ElementId.InvalidElementId) return inst.LevelId; } catch (Exception) { }
            foreach (BuiltInParameter bip in LevelParams)
            {
                try
                {
                    Parameter p = inst.get_Parameter(bip);
                    if (p != null && p.AsElementId() != ElementId.InvalidElementId) return p.AsElementId();
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        /// <summary>Put the instance on the level (Level, or Schedule Level for work plane based families). True when it reads back.</summary>
        private static bool SetLevel(FamilyInstance inst, Level level)
        {
            if (LevelOf(inst) == level.Id) return true;
            foreach (BuiltInParameter bip in LevelParams)
            {
                try
                {
                    Parameter p = inst.get_Parameter(bip);
                    if (p == null || p.IsReadOnly) continue;
                    p.Set(level.Id);
                    if (p.AsElementId() == level.Id) return true;
                }
                catch (Exception)
                {
                }
            }
            return false;
        }

        /// <summary>The model's workset of that name (any case), or a new user workset made with it. created says which.</summary>
        public static WorksetId EnsureWorkset(Document doc, string name, Action<string> log, out bool created)
        {
            created = false;
            foreach (Tuple<string, WorksetId> ws in CaRevit.UserWorksets(doc))
                if (ws.Item1.ToLowerInvariant() == name.ToLowerInvariant()) return ws.Item2;
            if (!doc.IsWorkshared) throw new InvalidOperationException("worksets need a workshared model");
            CaSwallow sw;
            Transaction t = Begin(doc, "Clash Analysis - create workset", out sw);
            try
            {
                Workset.Create(doc, name);
                Commit(t, sw, "Creating workset \"" + name + "\"");
            }
            catch (Exception)
            {
                Abandon(t);
                throw;
            }
            finally
            {
                t.Dispose();
            }
            foreach (Tuple<string, WorksetId> ws in CaRevit.UserWorksets(doc))
                if (ws.Item1 == name)
                {
                    log?.Invoke("created workset \"" + name + "\"");
                    created = true;
                    return ws.Item2;
                }
            throw new InvalidOperationException("workset \"" + name + "\" was not found after creating it");
        }

        /// <summary>
        /// Place the marker family at every clash, centred on it, comment it, put it on the workset and group them per floor as
        /// CLASH-&lt;stamp&gt;_&lt;level code&gt;-&lt;test name&gt;. A clash with this family already within DuplicateMm of it is skipped.
        /// </summary>
        public static CaPlaceResult PlaceMarkers(Document doc, List<CaClash> clashes, FamilySymbol symbol, WorksetId worksetId, string testName, string commentFmt,
                                                 int[] stamp, Action<string> log, ElementId levelId)
        {
            var result = new CaPlaceResult();
            var already = new CaCore.PointIndex(CaRevit.FamilyPoints(doc, CaRevit.FamilyOf(symbol)), CaCore.MmToFt(CaCore.DuplicateMm));
            List<Level> levelRows = CaRevit.Levels(doc);
            List<Tuple<int, double>> levelPairs = levelRows.Select((l, i) => Tuple.Create(i, CaRevit.LevelElevation(l))).ToList();
            int? fixedLevel = null;
            if (levelId != null)
            {
                for (int i = 0; i < levelRows.Count; i++)
                    if (levelRows[i].Id == levelId)
                    {
                        fixedLevel = i;
                        result.ViewLevel = CaRevit.ElemName(levelRows[i]);
                    }
                if (fixedLevel == null) log?.Invoke("view level " + levelId.Value + " is gone - using the level below each clash");
            }
            using (var tg = new TransactionGroup(doc, "Clash Analysis - place clash markers"))
            {
                tg.Start();
                try
                {
                    var made = new List<Tuple<FamilyInstance, CaClash, Level>>();
                    CaSwallow sw;
                    using (Transaction t = Begin(doc, "Place clash markers", out sw))
                    {
                        if (!symbol.IsActive)
                        {
                            symbol.Activate();
                            doc.Regenerate();
                        }
                        for (int n = 0; n < clashes.Count; n++)
                        {
                            CaClash clash = clashes[n];
                            if (already.Near(clash.Point))
                            {
                                result.Skipped++;
                                continue;
                            }
                            already.Add(clash.Point);
                            int? idx = CaCore.MarkerLevel(fixedLevel, levelPairs, clash.Point[2]);
                            Level level = idx != null ? levelRows[idx.Value] : null;
                            if (level == null)
                            {
                                result.Failed.Add(Tuple.Create(n, "no level in the model"));
                                continue;
                            }
                            string err;
                            FamilyInstance inst = PlaceOne(doc, new XYZ(clash.Point[0], clash.Point[1], clash.Point[2]), symbol, level, out err);
                            if (inst == null)
                            {
                                result.Failed.Add(Tuple.Create(n, err));
                                continue;
                            }
                            made.Add(Tuple.Create(inst, clash, level));
                        }
                        doc.Regenerate();
                        foreach (var m in made) if (!SetLevel(m.Item1, m.Item3)) result.LevelRefused++;
                        doc.Regenerate();
                        foreach (var m in made)
                        {
                            // the family's centroid onto the clash point, measured, not assumed
                            try
                            {
                                BoundingBoxXYZ bb = m.Item1.get_BoundingBox(null);
                                if (bb != null)
                                {
                                    double[] centre = CaCore.BoxCentre(new[] { bb.Min.X, bb.Min.Y, bb.Min.Z, bb.Max.X, bb.Max.Y, bb.Max.Z });
                                    double[] d = { m.Item2.Point[0] - centre[0], m.Item2.Point[1] - centre[1], m.Item2.Point[2] - centre[2] };
                                    if (Math.Abs(d[0]) + Math.Abs(d[1]) + Math.Abs(d[2]) > 1e-6) ElementTransformUtils.MoveElement(doc, m.Item1.Id, new XYZ(d[0], d[1], d[2]));
                                }
                            }
                            catch (Exception ex)
                            {
                                log?.Invoke("centre marker: " + ex.Message);
                            }
                            if (SetComment(m.Item1, CaCore.CommentText(m.Item2.A, m.Item2.B, commentFmt))) result.CommentsOk++;
                            if (!SetWorkset(m.Item1, worksetId)) result.WorksetRefused++;
                        }
                        Commit(t, sw, "Placing the clash markers");
                    }

                    // one group per floor
                    var floors = new Dictionary<long, Tuple<Level, List<ElementId>>>();
                    foreach (var m in made)
                    {
                        if (doc.GetElement(m.Item1.Id) == null) continue;
                        long key = m.Item3.Id.Value;
                        if (!floors.ContainsKey(key)) floors[key] = Tuple.Create(m.Item3, new List<ElementId>());
                        floors[key].Item2.Add(m.Item1.Id);
                    }
                    result.Placed = floors.Values.Sum(f => f.Item2.Count);
                    if (floors.Count > 0)
                    {
                        // codes from every level in the model, so a floor keeps its code
                        Dictionary<string, string> codes = CaCore.LevelCodes(levelRows.Select(CaRevit.ElemName).ToList());
                        CaSwallow sw2;
                        using (Transaction t2 = Begin(doc, "Group clash markers", out sw2))
                        {
                            bool allOk = true;
                            foreach (Tuple<Level, List<ElementId>> floor in floors.Values.OrderBy(f => CaRevit.LevelElevation(f.Item1)))
                            {
                                string lname = CaRevit.ElemName(floor.Item1);
                                Group grp = doc.Create.NewGroup(floor.Item2);
                                string name = CaCore.UniqueName(CaCore.ClashGroupName(stamp, testName, codes.TryGetValue(lname, out string code) ? code : ""), GroupTypeNames(doc));
                                bool ok = SetName(grp.GroupType, name);
                                allOk = allOk && ok;
                                SetWorkset(grp, worksetId);
                                result.Groups.Add(Tuple.Create(CaRevit.ElemName(grp.GroupType), lname, floor.Item2.Count));
                            }
                            result.GroupOk = allOk;
                            result.GroupName = result.Groups[0].Item1;
                            Commit(t2, sw2, "Grouping the clash markers");
                        }
                    }
                    tg.Assimilate();
                }
                catch (Exception)
                {
                    try { if (tg.HasStarted() && !tg.HasEnded()) tg.RollBack(); } catch (Exception) { }
                    throw;
                }
            }
            log?.Invoke("placed " + result.Placed + " markers, " + result.Failed.Count + " failed, " + result.Skipped + " skipped (already placed), groups: " +
                        string.Join(", ", result.Groups.Select(g => g.Item1 + " (" + g.Item2 + ", " + g.Item3 + ")")));
            return result;
        }

        /// <summary>Delete a CLASH- group: every instance, its markers and the type. (deleted, reason)</summary>
        public static Tuple<bool, string> DeleteGroup(Document doc, CaGroup record, Action<string> log)
        {
            List<ElementId> members = CaRevit.GroupMembers(doc, record);
            List<ElementId> everything = record.Instances.Concat(members).Concat(new[] { record.TypeId }).ToList();
            List<ElementId> refused = Borrow(doc, everything);
            if (refused.Count > 0) return Tuple.Create(false, refused.Count + " element(s) are owned by someone else");
            CaSwallow sw;
            using (Transaction t = Begin(doc, "Delete clash group", out sw))
            {
                try
                {
                    if (doc.GetElement(record.TypeId) != null) doc.Delete(record.TypeId);
                    List<ElementId> left = members.Where(m => doc.GetElement(m) != null).ToList();
                    if (left.Count > 0) doc.Delete(left);
                    Commit(t, sw, "Deleting the clash group");
                }
                catch (Exception)
                {
                    Abandon(t);
                    throw;
                }
            }
            int remaining = everything.Count(i => doc.GetElement(i) != null);
            log?.Invoke("delete " + record.Name + ": " + remaining + " element(s) remain");
            return Tuple.Create(remaining == 0, remaining > 0 ? remaining + " element(s) were not deleted" : "");
        }

        /// <summary>
        /// Put a CLASH- group and every marker in it on one workset. A grouped member Revit will not move is ungrouped, changed and
        /// regrouped under the same name. (ok, changed, reason), read back from the model.
        /// </summary>
        public static Tuple<bool, int, string> AssignWorkset(Document doc, CaGroup record, WorksetId worksetId, Action<string> log)
        {
            List<ElementId> members = CaRevit.GroupMembers(doc, record);
            List<ElementId> refused = Borrow(doc, record.Instances.Concat(members).Concat(new[] { record.TypeId }).ToList());
            if (refused.Count > 0) return Tuple.Create(false, 0, refused.Count + " element(s) are owned by someone else");
            string name = record.Name;
            CaSwallow sw;
            using (Transaction t = Begin(doc, "Assign clash group workset", out sw))
            {
                try
                {
                    var stubborn = new List<ElementId>();
                    foreach (ElementId gid in record.Instances)
                    {
                        var grp = doc.GetElement(gid) as Group;
                        if (grp == null) continue;
                        SetWorkset(grp, worksetId);
                        bool bad = false;
                        foreach (ElementId mid in grp.GetMemberIds()) if (!SetWorkset(doc.GetElement(mid), worksetId)) bad = true;
                        if (bad) stubborn.Add(gid);
                    }
                    if (stubborn.Count > 0)
                    {
                        ElementId oldType = record.TypeId;
                        GroupType firstType = null;
                        foreach (ElementId gid in stubborn)
                        {
                            var grp = (Group)doc.GetElement(gid);
                            List<ElementId> mids = grp.UngroupMembers().ToList();
                            foreach (ElementId mid in mids) SetWorkset(doc.GetElement(mid), worksetId);
                            Group newGrp = doc.Create.NewGroup(mids);
                            if (firstType == null) firstType = newGrp.GroupType;
                            else
                            {
                                ElementId extra = newGrp.GroupType.Id;
                                newGrp.GroupType = firstType;
                                if (doc.GetElement(extra) != null) doc.Delete(extra);
                            }
                            SetWorkset(newGrp, worksetId);
                        }
                        bool stillUsed = record.Instances.Any(gid => doc.GetElement(gid) is Group g && g.GetTypeId().Value == oldType.Value);
                        if (firstType != null)
                        {
                            if (!stillUsed && doc.GetElement(oldType) != null)
                            {
                                doc.Delete(oldType);
                                SetName(firstType, name);
                            }
                            else SetName(firstType, CaCore.UniqueName(name, GroupTypeNames(doc)));
                        }
                    }
                    Commit(t, sw, "Assigning the workset");
                }
                catch (Exception)
                {
                    Abandon(t);
                    throw;
                }
            }
            // prove it: read the worksets back from the model
            int changed = 0, wrong = 0;
            int target = worksetId.IntegerValue;
            foreach (CaGroup rec in CaRevit.ClashGroups(doc).Where(r => r.Name == name))
                foreach (ElementId mid in CaRevit.GroupMembers(doc, rec))
                {
                    Element el = doc.GetElement(mid);
                    if (el != null && el.WorksetId.IntegerValue == target) changed++;
                    else wrong++;
                }
            log?.Invoke("workset " + name + ": " + changed + " on target, " + wrong + " not");
            return Tuple.Create(wrong == 0, changed, wrong > 0 ? wrong + " marker(s) kept their old workset" : "");
        }

        /// <summary>Zoom the active view to a clash, optionally boxing a 3D view round it, and select the host elements in it.</summary>
        public static bool ShowClash(UIDocument uidoc, double[] point, double halfFt, List<ElementId> selectIds, bool sectionBox)
        {
            Document doc = uidoc.Document;
            View view = uidoc.ActiveView;
            var lo = new XYZ(point[0] - halfFt, point[1] - halfFt, point[2] - halfFt);
            var hi = new XYZ(point[0] + halfFt, point[1] + halfFt, point[2] + halfFt);
            bool boxed = false;
            var v3 = view as View3D;
            if (sectionBox && v3 != null)
            {
                CaSwallow sw;
                using (Transaction t = Begin(doc, "Clash section box", out sw))
                {
                    try
                    {
                        v3.SetSectionBox(new BoundingBoxXYZ { Min = lo, Max = hi });
                        try { v3.IsSectionBoxActive = true; } catch (Exception) { }
                        Commit(t, sw, "Setting the section box");
                        boxed = true;
                    }
                    catch (Exception)
                    {
                        Abandon(t);
                    }
                }
            }
            if (selectIds != null && selectIds.Count > 0)
            {
                try { uidoc.Selection.SetElementIds(selectIds); } catch (Exception) { }
            }
            try
            {
                foreach (UIView uiv in uidoc.GetOpenUIViews())
                    if (uiv.ViewId.Value == view.Id.Value)
                    {
                        uiv.ZoomAndCenterRectangle(lo, hi);
                        break;
                    }
            }
            catch (Exception)
            {
            }
            try { uidoc.RefreshActiveView(); } catch (Exception) { }
            return boxed;
        }

        public static void Select(UIDocument uidoc, List<ElementId> ids) { uidoc.Selection.SetElementIds(ids); }

        // ------------------------------------------------------------------ the clash schedule

        /// <summary>The schedulable field for the first built-in parameter offered, or the one called fallbackName.</summary>
        private static SchedulableField Field(Document doc, ScheduleDefinition defn, BuiltInParameter[] bips, string fallbackName)
        {
            List<SchedulableField> fields = defn.GetSchedulableFields().ToList();
            foreach (BuiltInParameter bip in bips)
            {
                var want = new ElementId(bip);
                foreach (SchedulableField sf in fields)
                {
                    try { if (sf.ParameterId == want) return sf; } catch (Exception) { }
                }
            }
            foreach (SchedulableField sf in fields)
            {
                try { if (sf.GetName(doc) == fallbackName) return sf; } catch (Exception) { }
            }
            return null;
        }

        private static bool SetWidth(ScheduleField field, double mm)
        {
            double ft = CaCore.MmToFt(mm);
            bool ok = false;
            try
            {
                field.GridColumnWidth = ft;
                ok = true;
            }
            catch (Exception)
            {
            }
            try
            {
                field.SheetColumnWidth = ft;
                ok = true;
            }
            catch (Exception)
            {
            }
            return ok;
        }

        /// <summary>
        /// Create (or bring back into line) BIM_Clash Analysis Schedule: Generic Models, only the clash family, Level and Comments,
        /// sorted and headed by Level, Comments wide enough for the longest comment.
        /// </summary>
        public static CaScheduleResult MakeClashSchedule(Document doc, FamilySymbol symbol, Action<string> log)
        {
            string family = CaRevit.FamilyOf(symbol);
            var result = new CaScheduleResult { Family = family };
            List<string> comments = CaRevit.FamilyComments(doc, family);
            result.Rows = comments.Count;
            CaSwallow sw;
            using (Transaction t = Begin(doc, "Clash Analysis - clash schedule", out sw))
            {
                try
                {
                    ViewSchedule sched = CaRevit.FindSchedule(doc, CaCore.ScheduleName);
                    if (sched == null)
                    {
                        Category cat = Category.GetCategory(doc, BuiltInCategory.OST_GenericModel);
                        sched = ViewSchedule.CreateSchedule(doc, cat.Id);
                        sched.Name = CaCore.ScheduleName;
                        result.Created = true;
                    }
                    ScheduleDefinition defn = sched.Definition;
                    defn.ClearSortGroupFields();
                    defn.ClearFilters();
                    foreach (ScheduleFieldId fid in defn.GetFieldOrder().ToList()) defn.RemoveField(fid);
                    defn.IsItemized = true;

                    BuiltInParameter[] levelBips = CaRevit.IsWorkPlaneBased(symbol)
                        ? new[] { BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM, BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM }
                        : new[] { BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM };
                    SchedulableField sfLevel = Field(doc, defn, levelBips, "Level");
                    SchedulableField sfComments = Field(doc, defn, new[] { BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS }, "Comments");
                    SchedulableField sfFamily = Field(doc, defn, new[] { BuiltInParameter.ELEM_FAMILY_PARAM }, "Family");
                    if (sfLevel == null || sfComments == null)
                        throw new InvalidOperationException("Generic Models schedules offer no " + (sfLevel == null ? "Level" : "Comments") + " field here");

                    ScheduleField fLevel = defn.AddField(sfLevel);
                    fLevel.ColumnHeading = "Level";
                    SetWidth(fLevel, CaCore.ScheduleLevelMm);
                    ScheduleField fComments = defn.AddField(sfComments);
                    fComments.ColumnHeading = "Comments";
                    result.WidthMm = CaCore.CommentColumnMm(comments);
                    if (!SetWidth(fComments, result.WidthMm)) result.Notes.Add("Revit would not take the Comments column width.");

                    bool filtered = false;
                    if (sfFamily != null)
                    {
                        ScheduleField fFamily = defn.AddField(sfFamily);
                        fFamily.IsHidden = true;
                        try
                        {
                            defn.AddFilter(new ScheduleFilter(fFamily.FieldId, ScheduleFilterType.Equal, family));
                            filtered = true;
                            result.Filter = "Family equals \"" + family + "\"";
                        }
                        catch (Exception ex)
                        {
                            log?.Invoke("family filter: " + ex.Message);
                        }
                    }
                    if (!filtered)
                    {
                        SchedulableField sfFt = Field(doc, defn, new[] { BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM }, "Family and Type");
                        if (sfFt == null) throw new InvalidOperationException("the schedule cannot be filtered by family");
                        ScheduleField fFt = defn.AddField(sfFt);
                        fFt.IsHidden = true;
                        defn.AddFilter(new ScheduleFilter(fFt.FieldId, ScheduleFilterType.BeginsWith, family + ":"));
                        result.Filter = "Family and Type begins with \"" + family + ":\"";
                    }
                    defn.AddSortGroupField(new ScheduleSortGroupField(fLevel.FieldId, ScheduleSortOrder.Ascending) { ShowHeader = true });
                    defn.AddSortGroupField(new ScheduleSortGroupField(fComments.FieldId, ScheduleSortOrder.Ascending));
                    result.Id = sched.Id;
                    Commit(t, sw, "Creating the clash schedule");
                }
                catch (Exception)
                {
                    Abandon(t);
                    throw;
                }
            }
            log?.Invoke("clash schedule " + (result.Created ? "created" : "updated") + ": " + result.Filter + ", " + result.Rows + " rows, comments " +
                        CaCore.G(Math.Round(result.WidthMm)) + " mm");
            return result;
        }

        public static bool OpenView(UIDocument uidoc, ElementId viewId)
        {
            try
            {
                var view = uidoc.Document.GetElement(viewId) as View;
                if (view != null)
                {
                    uidoc.RequestViewChange(view);
                    return true;
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        // ------------------------------------------------------------------ Isolate Clash Sphere / Reset view

        /// <summary>Make the view active now if Revit allows it here, else ask Revit to switch at its next idle. True when active now.</summary>
        public static bool ActivateView(UIDocument uidoc, View view)
        {
            try
            {
                if (uidoc.ActiveView.Id.Value == view.Id.Value) return true;
                uidoc.ActiveView = view;
                return uidoc.ActiveView.Id.Value == view.Id.Value;
            }
            catch (Exception)
            {
                try { uidoc.RequestViewChange(view); } catch (Exception) { }
                return false;
            }
        }

        public static bool ZoomFit(UIDocument uidoc, ElementId viewId)
        {
            try
            {
                foreach (UIView uiv in uidoc.GetOpenUIViews())
                    if (uiv.ViewId.Value == viewId.Value)
                    {
                        uiv.ZoomToFit();
                        return true;
                    }
            }
            catch (Exception)
            {
            }
            return false;
        }

        /// <summary>Temporary View Properties on, so every visibility change below is undone by Reset view.</summary>
        private static bool EnableTvp(View view)
        {
            try { if (view.IsTemporaryViewPropertiesModeEnabled()) return true; } catch (Exception) { }
            foreach (ElementId template in new[] { ElementId.InvalidElementId, view.Id })
            {
                try
                {
                    view.EnableTemporaryViewPropertiesMode(template);
                    if (view.IsTemporaryViewPropertiesModeEnabled()) return true;
                }
                catch (Exception)
                {
                }
            }
            return false;
        }

        public sealed class IsolateResult
        {
            public ElementId ViewId;
            public string View = "";
            public bool Tvp, Zoomed, Active;
            public int Shown, Isolated;
        }

        /// <summary>Temporary View Properties, the clash family's category (and sub-categories, and Detail Items) shown, the spheres isolated, zoomed.</summary>
        public static IsolateResult IsolateInView(UIDocument uidoc, View view, List<ElementId> memberIds, List<ElementId> catIds, Action<string> log)
        {
            Document doc = uidoc.Document;
            var result = new IsolateResult { ViewId = view.Id, View = view.Name };
            var show = new List<ElementId>(catIds);
            try
            {
                foreach (Category cat in doc.Settings.Categories)
                {
                    if (!catIds.Any(k => k.Value == cat.Id.Value)) continue;
                    foreach (Category sub in cat.SubCategories) show.Add(sub.Id);
                }
                Category detail = Category.GetCategory(doc, BuiltInCategory.OST_DetailComponents);
                if (detail != null) show.Add(detail.Id);
            }
            catch (Exception ex)
            {
                log?.Invoke("isolate categories: " + ex.Message);
            }
            CaSwallow sw;
            using (Transaction t = Begin(doc, "Clash Analysis - isolate clash spheres", out sw))
            {
                try
                {
                    result.Tvp = EnableTvp(view);
                    foreach (ElementId cid in show)
                    {
                        try
                        {
                            if (view.CanCategoryBeHidden(cid) && view.GetCategoryHidden(cid))
                            {
                                view.SetCategoryHidden(cid, false);
                                result.Shown++;
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }
                    List<ElementId> ids = memberIds.Where(m => doc.GetElement(m) != null).ToList();
                    if (ids.Count > 0) view.IsolateElementsTemporary(ids);
                    result.Isolated = ids.Count;
                    Commit(t, sw, "Isolating the clash spheres");
                }
                catch (Exception)
                {
                    Abandon(t);
                    throw;
                }
            }
            result.Zoomed = ZoomFit(uidoc, view.Id);
            log?.Invoke("isolate in \"" + result.View + "\": tvp " + result.Tvp + ", " + result.Shown + " categories shown, " + result.Isolated + " isolated, zoom " + result.Zoomed);
            return result;
        }

        /// <summary>End Temporary Hide/Isolate and Temporary View Properties on a view. True when anything was reset.</summary>
        public static bool ResetView(Document doc, View view, Action<string> log)
        {
            bool did = false;
            CaSwallow sw;
            using (Transaction t = Begin(doc, "Clash Analysis - reset view", out sw))
            {
                try
                {
                    try
                    {
                        if (view.IsTemporaryHideIsolateActive())
                        {
                            view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                            did = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        log?.Invoke("reset isolate: " + ex.Message);
                    }
                    try
                    {
                        if (view.IsTemporaryViewPropertiesModeEnabled())
                        {
                            view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryViewProperties);
                            did = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        log?.Invoke("reset view properties: " + ex.Message);
                    }
                    Commit(t, sw, "Resetting the view");
                }
                catch (Exception)
                {
                    Abandon(t);
                    throw;
                }
            }
            return did;
        }

        // ------------------------------------------------------------------ View in 3D

        /// <summary>A new isometric 3D view, for a model with none.</summary>
        private static View3D New3D(Document doc, string name, Action<string> log)
        {
            ViewFamilyType vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                                                                   .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft == null) throw new InvalidOperationException("the model has no 3D view type");
            View3D view;
            CaSwallow sw;
            using (Transaction t = Begin(doc, "Clash Analysis - new 3D view", out sw))
            {
                try
                {
                    view = View3D.CreateIsometric(doc, vft.Id);
                    SetName(view, CaCore.UniqueName(name, new FilteredElementCollector(doc).OfClass(typeof(View3D)).Select(CaRevit.ElemName)));
                    Commit(t, sw, "Creating the 3D view");
                }
                catch (Exception)
                {
                    Abandon(t);
                    throw;
                }
            }
            log?.Invoke("made 3D view \"" + CaRevit.ElemName(view) + "\"");
            return view;
        }

        public sealed class View3DResult
        {
            public ElementId ViewId;
            public string View = "";
            public bool Active, Zoomed;
            public int Count;
        }

        /// <summary>Open the 3D view (a new one when viewId is null), box its section round the clash spheres and zoom to fit.</summary>
        public static View3DResult ViewIn3D(UIDocument uidoc, ElementId viewId, List<ElementId> memberIds, Action<string> log)
        {
            Document doc = uidoc.Document;
            var view = (viewId != null ? doc.GetElement(viewId) : New3D(doc, CaCore.New3DName, log)) as View3D;
            if (view == null) throw new InvalidOperationException("that 3D view is no longer in the model");
            double[] box = CaCore.SectionBoxAround(CaRevit.BoxesOf(doc, memberIds), CaCore.MmToFt(CaCore.SectionPadMm));
            if (box == null) throw new InvalidOperationException("the clash spheres have no extent to box");
            CaSwallow sw;
            using (Transaction t = Begin(doc, "Clash Analysis - section box", out sw))
            {
                try
                {
                    view.SetSectionBox(new BoundingBoxXYZ { Min = new XYZ(box[0], box[1], box[2]), Max = new XYZ(box[3], box[4], box[5]) });
                    try { view.IsSectionBoxActive = true; } catch (Exception) { }
                    Commit(t, sw, "Setting the section box");
                }
                catch (Exception)
                {
                    Abandon(t);
                    throw;
                }
            }
            bool active = ActivateView(uidoc, view);
            bool zoomed = ZoomFit(uidoc, view.Id);
            return new View3DResult { ViewId = view.Id, View = CaRevit.ElemName(view), Active = active, Zoomed = zoomed, Count = memberIds.Count };
        }
    }
}
