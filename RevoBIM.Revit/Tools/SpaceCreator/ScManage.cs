using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevoBIM.Tools.SpaceCreator
{
    /// <summary>One space on the Manage tab (core.space_row). Offsets and height in millimetres, elevations in feet.</summary>
    public sealed class SpaceRow
    {
        public ElementId Id;
        public long IdValue;
        public string Number = "";
        public string Name = "";
        public string Level = "";
        public double LevelElev;
        public string UpperLevel = "";
        public ElementId UpperLevelId;
        public double? UpperLevelElev;
        public int BaseOffset;
        public int LimitOffset;
        public int Height;
        public double Area;
        public XYZ Point;
        public BoundingBoxXYZ Box;
        public int? PendingBase;
        public int? PendingLimit;
        public ElementId PendingUpperId;
        public string PendingUpper = "";
        public string Status = "";
        public string Flag = "";

        public bool IsPending
        {
            get { return PendingBase != null || PendingLimit != null || PendingUpperId != null; }
        }

        public int ShownBase
        {
            get { return PendingBase ?? BaseOffset; }
        }

        public int ShownLimit
        {
            get { return PendingLimit ?? LimitOffset; }
        }
    }

    /// <summary>
    /// The Manage tab's model side (port of the space half of space_creator_core.py): read every space, work out how far
    /// up a space can go, write a row's pending values and read them back.
    /// </summary>
    public static class ScManage
    {
        public const double MinPushGain = 0.05;      // ft; below this a push is a no-op
        public const double SpaceAboveGap = 0.0;     // ft; how far below a space above to stop

        private static Parameter Param(Element space, BuiltInParameter bip, string fallback)
        {
            Parameter p = null;
            try
            {
                p = space.get_Parameter(bip);
            }
            catch (Exception)
            {
            }
            if (p == null)
            {
                try
                {
                    p = space.LookupParameter(fallback);
                }
                catch (Exception)
                {
                }
            }
            return p;
        }

        public static SpaceRow Row(Document doc, SpatialElement space)
        {
            var row = new SpaceRow
            {
                Id = space.Id,
                IdValue = ScCore.IdValue(space.Id),
                Number = ScCore.RoomNumber(space),
                Name = ScCore.ElementName(space),
            };
            Level level = ScCore.RoomLevel(space);
            if (level != null)
            {
                row.Level = ScCore.ElementName(level);
                row.LevelElev = ScCore.LevelElevation(level) ?? 0.0;
            }
            Parameter p = Param(space, BuiltInParameter.ROOM_UPPER_LEVEL, "Upper Limit");
            if (p != null)
            {
                try
                {
                    ElementId upperId = p.AsElementId();
                    var upper = doc.GetElement(upperId) as Level;
                    if (upper != null)
                    {
                        row.UpperLevel = ScCore.ElementName(upper);
                        row.UpperLevelId = upperId;
                        row.UpperLevelElev = ScCore.LevelElevation(upper);
                    }
                }
                catch (Exception)
                {
                }
            }
            p = Param(space, BuiltInParameter.ROOM_LOWER_OFFSET, "Base Offset");
            if (p != null) row.BaseOffset = SafeMm(p);
            p = Param(space, BuiltInParameter.ROOM_UPPER_OFFSET, "Limit Offset");
            if (p != null) row.LimitOffset = SafeMm(p);
            p = Param(space, BuiltInParameter.ROOM_HEIGHT, "Unbounded Height");
            if (p != null) row.Height = SafeMm(p);
            row.Area = Math.Round(ScCore.SafeArea(space) * 0.09290304, 1);
            row.Point = ScCore.LocationPoint(space);
            try
            {
                row.Box = space.get_BoundingBox(null);
            }
            catch (Exception)
            {
            }
            return row;
        }

        private static int SafeMm(Parameter p)
        {
            try
            {
                return ScCore.Mm(p.AsDouble());
            }
            catch (Exception)
            {
                return 0;
            }
        }

        public static int CompareDefault(SpaceRow a, SpaceRow b)
        {
            int c = a.LevelElev.CompareTo(b.LevelElev);
            if (c != 0) return c;
            c = ScCore.NaturalCompare(a.Number, b.Number);
            if (c != 0) return c;
            return string.CompareOrdinal(ScCore.Lower(a.Name), ScCore.Lower(b.Name));
        }

        public static List<SpaceRow> AllRows(Document doc)
        {
            var rows = new List<SpaceRow>();
            try
            {
                foreach (Element el in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_MEPSpaces).WhereElementIsNotElementType())
                {
                    var space = el as SpatialElement;
                    if (space == null) continue;
                    try
                    {
                        rows.Add(Row(doc, space));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            rows.Sort(CompareDefault);
            return rows;
        }

        public static double BaseElevation(SpaceRow row)
        {
            return row.LevelElev + ScCore.Feet(row.BaseOffset);
        }

        public static double TopElevation(SpaceRow row)
        {
            return (row.UpperLevelElev ?? row.LevelElev) + ScCore.Feet(row.LimitOffset);
        }

        /// <summary>Every floor's bounding box, once.</summary>
        public static List<BoundingBoxXYZ> FloorBoxes(Document doc)
        {
            var boxes = new List<BoundingBoxXYZ>();
            try
            {
                foreach (Element floor in new FilteredElementCollector(doc).OfClass(typeof(Floor)))
                {
                    try
                    {
                        BoundingBoxXYZ box = floor.get_BoundingBox(null);
                        if (box != null) boxes.Add(box);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return boxes;
        }

        private static bool XYInside(BoundingBoxXYZ box, XYZ p)
        {
            return box.Min.X <= p.X && p.X <= box.Max.X && box.Min.Y <= p.Y && p.Y <= box.Max.Y;
        }

        /// <summary>
        /// How far up a space can go: the lower of the underside of the nearest floor above its point and the base of
        /// the nearest space stacked above it. Returns the new limit offset (mm, from the space's own level) or null with
        /// the reason it could not.
        /// </summary>
        public static int? ComputePushTarget(SpaceRow row, List<BoundingBoxXYZ> floors, List<SpaceRow> all, out double target, out string reason)
        {
            target = 0;
            reason = null;
            XYZ point = row.Point;
            if (point == null)
            {
                reason = "no location point";
                return null;
            }
            double baseElev = BaseElevation(row);
            double currentTop = TopElevation(row);

            double? floorUnderside = null;
            foreach (BoundingBoxXYZ box in floors)
            {
                if (!XYInside(box, point)) continue;
                double underside = box.Min.Z;
                if (underside <= baseElev + 0.5) continue;    // the floor it stands on, or below
                if (floorUnderside == null || underside < floorUnderside.Value) floorUnderside = underside;
            }
            if (floorUnderside == null)
            {
                reason = "no floor found above";
                return null;
            }

            double? spaceAbove = null;
            foreach (SpaceRow other in all)
            {
                if (other.IdValue == row.IdValue) continue;
                double otherBase = BaseElevation(other);
                if (otherBase <= baseElev + 0.5) continue;
                if (other.Box == null || !XYInside(other.Box, point)) continue;
                if (spaceAbove == null || otherBase < spaceAbove.Value) spaceAbove = otherBase;
            }

            double t = floorUnderside.Value;
            if (spaceAbove != null && spaceAbove.Value < t) t = spaceAbove.Value - SpaceAboveGap;
            if (t <= baseElev + 0.5)
            {
                reason = "nothing above to extend to";
                return null;
            }
            if (Math.Abs(t - currentTop) < MinPushGain)
            {
                reason = "already at that height";
                return null;
            }
            target = t;
            return ScCore.Mm(t - row.LevelElev);
        }

        /// <summary>Writes a row's pending values onto its space. Inside a transaction. message lists the changes or the refusal.</summary>
        public static bool ApplyEdit(Document doc, SpaceRow row, out string message)
        {
            Element space = doc.GetElement(row.Id);
            if (space == null)
            {
                message = "space no longer exists";
                return false;
            }
            var changes = new List<string>();
            if (row.PendingUpperId != null)
            {
                Parameter p = Param(space, BuiltInParameter.ROOM_UPPER_LEVEL, "Upper Limit");
                if (p == null || p.IsReadOnly)
                {
                    message = "Upper Limit is not writable";
                    return false;
                }
                try
                {
                    p.Set(row.PendingUpperId);
                    changes.Add("upper limit -> " + row.PendingUpper);
                }
                catch (Exception ex)
                {
                    message = "Upper Limit refused: " + ex.Message;
                    return false;
                }
            }
            if (row.PendingBase != null)
            {
                Parameter p = Param(space, BuiltInParameter.ROOM_LOWER_OFFSET, "Base Offset");
                if (p == null || p.IsReadOnly)
                {
                    message = "Base Offset is not writable";
                    return false;
                }
                try
                {
                    p.Set(ScCore.Feet(row.PendingBase.Value));
                    changes.Add("base " + row.BaseOffset + " -> " + row.PendingBase.Value + "mm");
                }
                catch (Exception ex)
                {
                    message = "Base Offset refused: " + ex.Message;
                    return false;
                }
            }
            if (row.PendingLimit != null)
            {
                Parameter p = Param(space, BuiltInParameter.ROOM_UPPER_OFFSET, "Limit Offset");
                if (p == null || p.IsReadOnly)
                {
                    message = "Limit Offset is not writable";
                    return false;
                }
                try
                {
                    p.Set(ScCore.Feet(row.PendingLimit.Value));
                    changes.Add("limit " + row.LimitOffset + " -> " + row.PendingLimit.Value + "mm");
                }
                catch (Exception ex)
                {
                    message = "Limit Offset refused: " + ex.Message;
                    return false;
                }
            }
            message = changes.Count > 0 ? string.Join("; ", changes) : "no change";
            return true;
        }

        /// <summary>Reads the space back after the commit: a void Set() is not evidence.</summary>
        public static bool VerifyEdit(Document doc, SpaceRow row, out string message)
        {
            var space = doc.GetElement(row.Id) as SpatialElement;
            if (space == null)
            {
                message = "space gone after write";
                return false;
            }
            SpaceRow fresh = Row(doc, space);
            var problems = new List<string>();
            if (row.PendingBase != null && Math.Abs(fresh.BaseOffset - row.PendingBase.Value) > 1) problems.Add("base read back " + fresh.BaseOffset);
            if (row.PendingLimit != null && Math.Abs(fresh.LimitOffset - row.PendingLimit.Value) > 1) problems.Add("limit read back " + fresh.LimitOffset);
            if (row.PendingUpperId != null && ScCore.IdValue(fresh.UpperLevelId) != ScCore.IdValue(row.PendingUpperId))
                problems.Add("upper limit read back " + fresh.UpperLevel);
            if (problems.Count > 0)
            {
                message = string.Join("; ", problems);
                return false;
            }
            message = "verified";
            return true;
        }

        /// <summary>
        /// Writes every pending row in chunks (one transaction each, inside one group), reads each back, folds good ones
        /// into the row and flags the rest. Returns the report rows (level, number, name, result, change); null on a throw.
        /// </summary>
        public static List<string[]> Apply(Document doc, List<SpaceRow> pending, IScProgress progress, out int applied, out int failed, out string thrown)
        {
            applied = 0;
            failed = 0;
            thrown = null;
            var report = new List<string[]>();
            ScLog.Write("APPLY (manage): " + pending.Count + " space(s)");
            if (progress != null) progress.Start(pending.Count, "Applying space changes");
            using (var tg = new TransactionGroup(doc, "RevoBIM Space Creator - apply space changes"))
            {
                tg.Start();
                try
                {
                    for (int start = 0; start < pending.Count; start += ScSettings.ChunkSize)
                    {
                        List<SpaceRow> chunk = pending.Skip(start).Take(ScSettings.ChunkSize).ToList();
                        var outcomes = new List<Tuple<SpaceRow, bool, string>>();
                        using (var t = new Transaction(doc, "RevoBIM - space offsets"))
                        {
                            t.Start();
                            ScCore.SuppressWarnings(t);
                            foreach (SpaceRow row in chunk)
                            {
                                string msg;
                                bool ok = ApplyEdit(doc, row, out msg);
                                outcomes.Add(Tuple.Create(row, ok, msg));
                            }
                            t.Commit();
                        }
                        // a commit regenerates; only now is a read-back meaningful
                        foreach (var o in outcomes)
                        {
                            SpaceRow row = o.Item1;
                            if (!o.Item2)
                            {
                                failed++;
                                row.Flag = o.Item3;
                                row.Status = "";
                                report.Add(new[] { row.Level, row.Number, row.Name, "FAILED", o.Item3 });
                                ScLog.Write("  " + row.Number + ": FAILED - " + o.Item3);
                                continue;
                            }
                            string why;
                            if (!VerifyEdit(doc, row, out why))
                            {
                                failed++;
                                row.Flag = "did not stick: " + why;
                                row.Status = "";
                                report.Add(new[] { row.Level, row.Number, row.Name, "NOT VERIFIED", why });
                                ScLog.Write("  " + row.Number + ": NOT VERIFIED - " + why);
                                continue;
                            }
                            applied++;
                            report.Add(new[] { row.Level, row.Number, row.Name, "changed", o.Item3 });
                            ScLog.Write("  " + row.Number + ": " + o.Item3);
                            if (row.PendingBase != null) row.BaseOffset = row.PendingBase.Value;
                            if (row.PendingLimit != null) row.LimitOffset = row.PendingLimit.Value;
                            if (row.PendingUpperId != null)
                            {
                                row.UpperLevelId = row.PendingUpperId;
                                row.UpperLevel = row.PendingUpper;
                            }
                            row.PendingBase = null;
                            row.PendingLimit = null;
                            row.PendingUpperId = null;
                            row.PendingUpper = "";
                            row.Status = "applied";
                            row.Flag = "";
                        }
                        if (progress != null) progress.Advance(chunk.Count);
                    }
                    tg.Assimilate();
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (tg.HasStarted() && !tg.HasEnded()) tg.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    if (progress != null) progress.Finish();
                    ScLog.Write("APPLY (manage) THREW, rolled back: " + ex);
                    thrown = ex.Message;
                    return null;
                }
            }
            if (progress != null) progress.Finish();
            ScLog.Write("APPLY (manage) done: applied=" + applied + " failed=" + failed);
            return report;
        }
    }
}
