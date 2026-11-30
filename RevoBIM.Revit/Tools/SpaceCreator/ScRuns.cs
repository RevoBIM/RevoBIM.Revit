using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevoBIM.Tools.SpaceCreator
{
    /// <summary>The progress band under the header. Start / Advance / Finish are only ever called between transactions.</summary>
    public interface IScProgress
    {
        void Start(int total, string label);
        void Advance(int count);
        void Finish();
    }

    /// <summary>A room on the Manual tab's list (sc_create.PickedRoom). Nothing is drawn or created until Create Spaces.</summary>
    public sealed class PickedRoom
    {
        public ElementId LinkInstanceId;     // null = a room in this model
        public string LinkDocTitle;
        public ElementId RoomId;
        public string RoomName;
        public string RoomNumber;
        public string LevelName;

        public string Key()
        {
            return ScCore.IdValue(LinkInstanceId).ToString(CultureInfo.InvariantCulture) + "|" + ScCore.IdValue(RoomId).ToString(CultureInfo.InvariantCulture);
        }

        public string Display()
        {
            string label = string.IsNullOrEmpty(RoomName) ? "(unnamed)" : RoomName;
            if (!string.IsNullOrEmpty(RoomNumber)) label = RoomNumber + " - " + label;
            string text = label;
            if (!string.IsNullOrEmpty(LevelName)) text += "   (" + LevelName + ")";
            return text + "   -  " + LinkDocTitle;
        }
    }

    /// <summary>A snapshot of the window, taken on the UI thread before an external event is raised (sc_create.Options).</summary>
    public sealed class ScOptions
    {
        public string Scope = "current_view";
        public string RoomSource = "both";
        public bool MakeLines = true;
        public bool ClearExisting;
        public string BoundaryMode = "lines";
        public bool InheritName = true;
        public bool PushCeiling;
        public WorksetId WorksetId;
        public string WorksetName = "";

        public void Save()
        {
            Dictionary<string, string> s = ScSettings.Load();
            s["scope"] = Scope;
            s["room_source"] = RoomSource;
            s["create_separation_lines"] = MakeLines ? "1" : "0";
            s["clear_existing"] = ClearExisting ? "1" : "0";
            s["boundary_mode"] = BoundaryMode;
            s["inherit_room_name"] = InheritName ? "1" : "0";
            s["push_to_ceiling"] = PushCeiling ? "1" : "0";
            s["workset_name"] = WorksetName ?? "";
            ScSettings.Save(s);
        }
    }

    /// <summary>A listed room resolved back to what placing a space needs (_resolve_entry).</summary>
    public sealed class ResolvedRoom
    {
        public PickedRoom Entry;
        public Room Room;
        public RevitLinkInstance Link;
        public Transform Transform;
        public XYZ Point;
        public Level Level;
    }

    /// <summary>
    /// The Automatic and Manual tab runs and the line cleanup (port of the run half of sc_create.py). Each runs inside
    /// an ExternalEvent; work is committed in chunks inside one TransactionGroup, with the separation lines drawn and the
    /// document regenerated before any space is placed (Revit only treats a line as bounding once it regenerates).
    /// </summary>
    public static class ScRuns
    {
        /// <summary>Places a space in every room without one. Returns the created (level, number, name) rows; null when nothing ran.</summary>
        public static List<string[]> RunAutomatic(Document doc, ScOptions options, View activeView, Action<string> status, IScProgress progress,
                                                  out int alreadyCount)
        {
            alreadyCount = 0;
            var hostRooms = new List<Room>();
            var linkRecords = new List<LinkedRecord>();
            if (options.RoomSource == "host" || options.RoomSource == "both") hostRooms = ScCore.GetRooms(doc, options.Scope, activeView);
            if (options.RoomSource == "links" || options.RoomSource == "both") linkRecords = ScCore.LinkedRoomRecords(doc, options.Scope, activeView);

            ScLog.Write("CREATE (automatic): source=" + options.RoomSource + " scope=" + options.Scope + " host rooms=" + hostRooms.Count +
                        " linked rooms=" + linkRecords.Count + " lines=" + options.MakeLines + " clear=" + options.ClearExisting +
                        " inherit_name=" + options.InheritName + " push_ceiling=" + options.PushCeiling +
                        " workset=" + (string.IsNullOrEmpty(options.WorksetName) ? "(none)" : options.WorksetName) +
                        " view=" + (activeView == null ? "?" : activeView.Name));

            if (hostRooms.Count == 0 && linkRecords.Count == 0)
            {
                string where = options.RoomSource == "host" ? "this model" : options.RoomSource == "links" ? "the loaded links" : "this model or the loaded links";
                string scopeWord = options.Scope == "current_view" ? "the current view" : "the whole project";
                string message = "No placed rooms found in " + where + " for " + scopeWord + ".";
                if (options.RoomSource == "host") message += " If the rooms are in an architectural link, set Rooms From to include links.";
                status(message);
                return null;
            }

            List<SpatialElement> spaces = ScCore.AllSpaces(doc);
            List<Room> unplacedRooms, placedRooms;
            List<LinkedRecord> unplacedRecords, placedRecords;
            if (options.ClearExisting)
            {
                // everything in scope is about to be deleted, so nothing counts as already placed
                unplacedRooms = hostRooms;
                placedRooms = new List<Room>();
                unplacedRecords = linkRecords;
                placedRecords = new List<LinkedRecord>();
            }
            else
            {
                ScCore.RoomsWithoutSpaces(doc, hostRooms, spaces, out unplacedRooms, out placedRooms);
                ScCore.LinkedRecordsWithoutSpaces(doc, linkRecords, spaces, out unplacedRecords, out placedRecords);
            }

            int total = unplacedRooms.Count + unplacedRecords.Count;
            int already = placedRooms.Count + placedRecords.Count;
            alreadyCount = already;
            if (total == 0)
            {
                status("Every room found already has a space (" + already + " checked). Nothing to do.");
                return null;
            }

            List<Level> hostLevels = ScCore.HostLevels(doc);
            if (progress != null) progress.Start(total, "Placing spaces");

            var created = new List<string[]>();
            int linesDrawn = 0, pushOk = 0, pushFailed = 0, failed = 0, unenclosed = 0;
            var made = new List<SpatialElement>();
            var planeCache = new Dictionary<string, SketchPlane>();
            string firstError = null;

            using (var tg = new TransactionGroup(doc, "RevoBIM Space Creator - automatic"))
            {
                tg.Start();
                try
                {
                    if (options.ClearExisting)
                    {
                        using (var t0 = new Transaction(doc, "RevoBIM - clear existing spaces and lines"))
                        {
                            t0.Start();
                            ScCore.SuppressWarnings(t0);
                            List<ElementId> oldSpaces, oldLines;
                            ScCore.ExistingSpacesAndLines(doc, options.Scope, activeView, out oldSpaces, out oldLines);
                            foreach (ElementId id in oldLines.Concat(oldSpaces))
                            {
                                try
                                {
                                    doc.Delete(id);
                                }
                                catch (Exception)
                                {
                                }
                            }
                            t0.Commit();
                            ScLog.Write("  cleared " + oldSpaces.Count + " space(s) and " + oldLines.Count + " line(s)");
                        }
                    }

                    // rooms in this model
                    for (int start = 0; start < unplacedRooms.Count; start += ScSettings.ChunkSize)
                    {
                        List<Room> chunk = unplacedRooms.Skip(start).Take(ScSettings.ChunkSize).ToList();
                        using (var t = new Transaction(doc, "RevoBIM - place spaces"))
                        {
                            t.Start();
                            ScCore.SuppressWarnings(t);
                            if (options.MakeLines)
                            {
                                foreach (Room room in chunk)
                                {
                                    try
                                    {
                                        string err;
                                        linesDrawn += ScCore.SeparationLinesForRoom(doc, room, activeView, planeCache, out err);
                                        if (err != null && firstError == null) firstError = err;
                                    }
                                    catch (Exception)
                                    {
                                    }
                                }
                                doc.Regenerate();
                            }
                            foreach (Room room in chunk)
                            {
                                string err;
                                SpatialElement space = ScCore.CreateSpaceForRoom(doc, room, out err);
                                if (space == null)
                                {
                                    failed++;
                                    if (firstError == null) firstError = err;
                                    ScLog.Write("  " + ScCore.ElementName(room) + ": FAILED - " + err);
                                    continue;
                                }
                                if (options.InheritName) ScCore.InheritNameFromRoom(space, room);
                                if (options.WorksetId != null) ScCore.SetElementWorkset(space, options.WorksetId);
                                if (options.PushCeiling)
                                {
                                    string msg;
                                    if (ScCore.PushSpaceToCeiling(doc, space, room, out msg)) pushOk++;
                                    else pushFailed++;
                                }
                                created.Add(ScCore.DescribeSpace(space, room));
                                made.Add(space);
                            }
                            doc.Regenerate();
                            foreach (SpatialElement s in made)
                                if (!ScCore.SpaceIsEnclosed(s)) unenclosed++;
                            made.Clear();
                            t.Commit();
                        }
                        // between transactions, never inside one
                        if (progress != null) progress.Advance(chunk.Count);
                    }

                    // rooms in the links
                    for (int start = 0; start < unplacedRecords.Count; start += ScSettings.ChunkSize)
                    {
                        List<LinkedRecord> chunk = unplacedRecords.Skip(start).Take(ScSettings.ChunkSize).ToList();
                        using (var t = new Transaction(doc, "RevoBIM - place spaces from links"))
                        {
                            t.Start();
                            ScCore.SuppressWarnings(t);
                            if (options.MakeLines)
                            {
                                foreach (LinkedRecord record in chunk)
                                {
                                    try
                                    {
                                        List<List<Curve>> loops = ScCore.LinkedRoomCurveLoops(record.Room, record.Transform);
                                        if (loops.Count > 0)
                                        {
                                            Level recordLevel = ScCore.HostLevelForZ(hostLevels, record.HostPoint.Z);
                                            string err;
                                            linesDrawn += ScCore.SeparationLinesForLoops(doc, loops, record.HostPoint.Z, activeView, recordLevel, planeCache, out err);
                                            if (err != null && firstError == null) firstError = err;
                                        }
                                    }
                                    catch (Exception)
                                    {
                                    }
                                }
                                doc.Regenerate();
                            }
                            foreach (LinkedRecord record in chunk)
                            {
                                Level hostLevel = ScCore.HostLevelForZ(hostLevels, record.HostPoint.Z);
                                if (hostLevel == null)
                                {
                                    failed++;
                                    if (firstError == null) firstError = "no host level for a linked room";
                                    continue;
                                }
                                string err;
                                SpatialElement space = ScCore.CreateSpaceAt(doc, hostLevel, record.HostPoint, out err);
                                if (space == null)
                                {
                                    failed++;
                                    if (firstError == null) firstError = err;
                                    ScLog.Write("  " + ScCore.ElementName(record.Room) + " (link): FAILED - " + err);
                                    continue;
                                }
                                if (options.InheritName) ScCore.InheritNameFromRoom(space, record.Room);
                                if (options.WorksetId != null) ScCore.SetElementWorkset(space, options.WorksetId);
                                if (options.PushCeiling)
                                {
                                    string msg;
                                    if (ScCore.PushSpaceToCeilingAt(doc, space, hostLevel, record.HostPoint, out msg)) pushOk++;
                                    else pushFailed++;
                                }
                                created.Add(ScCore.DescribeSpace(space, record.Room));
                                made.Add(space);
                            }
                            doc.Regenerate();
                            foreach (SpatialElement s in made)
                                if (!ScCore.SpaceIsEnclosed(s)) unenclosed++;
                            made.Clear();
                            t.Commit();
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
                    ScLog.Write("CREATE (automatic) THREW, everything rolled back: " + ex);
                    status("Failed: " + ex.Message);
                    return null;
                }
            }
            if (progress != null) progress.Finish();

            string warning = "";
            try
            {
                warning = ScCore.SpaceVisibilityWarning(doc, activeView);
                if (warning.Length > 0) ScLog.Write("  WARNING: " + warning);
            }
            catch (Exception)
            {
            }
            string summary = created.Count + " space(s) placed";
            if (linkRecords.Count > 0) summary += " (" + unplacedRecords.Count + " from links)";
            if (already > 0) summary += ", " + already + " room(s) already had one";
            if (options.MakeLines) summary += ", " + linesDrawn + " perimeter(s) drawn";
            if (options.PushCeiling)
            {
                summary += ", " + pushOk + " pushed to ceiling underside";
                if (pushFailed > 0) summary += " (" + pushFailed + " could not be)";
            }
            if (unenclosed > 0) summary += ". " + unenclosed + " not enclosed";
            if (failed > 0)
            {
                summary += ". " + failed + " room(s) failed";
                if (!string.IsNullOrEmpty(firstError)) summary += " - first error: " + firstError;
            }
            if (warning.Length > 0) summary += "  NOTE: " + warning;
            ScLog.Write("CREATE (automatic) done: created=" + created.Count + " lines=" + linesDrawn + " unenclosed=" + unenclosed + " failed=" + failed);
            status(summary);
            return created;
        }

        /// <summary>Turns a listed room back into everything placing a space needs. Null with error when it cannot.</summary>
        public static ResolvedRoom Resolve(Document doc, PickedRoom entry, List<Level> hostLevels, out string error)
        {
            error = null;
            if (entry.LinkInstanceId == null)
            {
                var room = doc.GetElement(entry.RoomId) as Room;
                if (room == null)
                {
                    error = "room no longer found in this model";
                    return null;
                }
                XYZ point = ScCore.LocationPoint(room);
                if (point == null)
                {
                    error = "room has no location point";
                    return null;
                }
                Level level = ScCore.RoomLevel(room) ?? ScCore.HostLevelForZ(hostLevels, point.Z);
                return new ResolvedRoom { Entry = entry, Room = room, Point = point, Level = level };
            }
            var link = doc.GetElement(entry.LinkInstanceId) as RevitLinkInstance;
            if (link == null)
            {
                error = "linked model instance no longer found";
                return null;
            }
            Document linkDoc = link.GetLinkDocument();
            if (linkDoc == null)
            {
                error = "linked document not loaded";
                return null;
            }
            var linkedRoom = linkDoc.GetElement(entry.RoomId) as Room;
            if (linkedRoom == null)
            {
                error = "room no longer found in link";
                return null;
            }
            Transform transform;
            XYZ hostPoint;
            try
            {
                transform = link.GetTotalTransform();
                hostPoint = transform.OfPoint(ScCore.LocationPoint(linkedRoom));
            }
            catch (Exception ex)
            {
                error = "could not place the room in host coordinates: " + ex.Message;
                return null;
            }
            Level hostLevel = ScCore.HostLevelForZ(hostLevels, hostPoint.Z);
            if (hostLevel == null)
            {
                error = "no host level found";
                return null;
            }
            return new ResolvedRoom { Entry = entry, Room = linkedRoom, Link = link, Transform = transform, Point = hostPoint, Level = hostLevel };
        }

        private static string Mm(double feet)
        {
            return ((int)(feet * ScCore.MmPerFoot)).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Spaces for every listed room: every boundary first, one regenerate, then the spaces. True when the list should be cleared.</summary>
        public static bool RunManual(Document doc, ScOptions options, View activeView, List<PickedRoom> picked, Action<string> status, IScProgress progress)
        {
            if (picked.Count == 0)
            {
                status("Pick at least one room first.");
                return false;
            }
            List<Level> hostLevels = ScCore.HostLevels(doc);
            string warning = "";
            try
            {
                warning = ScCore.SpaceVisibilityWarning(doc, activeView);
                if (warning.Length > 0) ScLog.Write("  WARNING: " + warning);
            }
            catch (Exception)
            {
            }
            ScLog.Write("CREATE (manual): " + picked.Count + " room(s), boundary=" + options.BoundaryMode + ", inherit_name=" + options.InheritName +
                        ", push_ceiling=" + options.PushCeiling + ", workset=" + (string.IsNullOrEmpty(options.WorksetName) ? "(none)" : options.WorksetName) +
                        ", host levels=" + hostLevels.Count + ", view=" + (activeView == null ? "?" : activeView.Name));

            var records = new List<ResolvedRoom>();
            int failed = 0;
            string firstError = null;
            foreach (PickedRoom entry in picked)
            {
                string error;
                ResolvedRoom record = Resolve(doc, entry, hostLevels, out error);
                if (record == null)
                {
                    failed++;
                    if (firstError == null) firstError = error;
                    ScLog.Write("  " + entry.RoomName + ": FAILED - " + error);
                }
                else records.Add(record);
            }
            if (records.Count == 0)
            {
                status("Nothing could be resolved. " + (firstError ?? ""));
                return false;
            }

            if (progress != null) progress.Start(records.Count, "Creating spaces");
            int created = 0, unenclosed = 0, linesTotal = 0;
            using (var tg = new TransactionGroup(doc, "RevoBIM Space Creator - manual"))
            {
                tg.Start();
                using (var t = new Transaction(doc, "RevoBIM - space from room manual"))
                {
                    try
                    {
                        t.Start();
                        ScCore.SuppressWarnings(t);
                        // pass 1: every boundary first, then one regenerate
                        if (options.BoundaryMode != "native")
                        {
                            var planeCache = new Dictionary<string, SketchPlane>();
                            foreach (ResolvedRoom record in records)
                            {
                                string name = record.Entry.RoomName;
                                try
                                {
                                    string err;
                                    int drawn;
                                    if (record.Link == null) drawn = ScCore.SeparationLinesForRoom(doc, record.Room, activeView, planeCache, out err);
                                    else
                                        drawn = ScCore.SeparationLinesForLoops(doc, ScCore.LinkedRoomCurveLoops(record.Room, record.Transform), record.Point.Z,
                                                                              activeView, record.Level, planeCache, out err);
                                    linesTotal += drawn;
                                    ScLog.Write("  lines for " + name + ": " + drawn + "  room Z " + Mm(record.Point.Z) + "mm, level " +
                                                ScCore.ElementName(record.Level) + " at " + Mm(ScCore.LevelElevation(record.Level) ?? 0.0) + "mm" +
                                                (err != null ? " err=" + err : ""));
                                }
                                catch (Exception ex)
                                {
                                    ScLog.Write("  lines FAILED for " + name + ": " + ex.Message);
                                }
                            }
                            doc.Regenerate();
                            ScLog.Write("  regenerated after drawing " + linesTotal + " perimeter(s)");
                        }

                        // pass 2: the spaces
                        var made = new List<KeyValuePair<string, SpatialElement>>();
                        foreach (ResolvedRoom record in records)
                        {
                            string name = record.Entry.RoomName;
                            string err;
                            SpatialElement space = ScCore.CreateSpaceAt(doc, record.Level, record.Point, out err);
                            if (space == null)
                            {
                                failed++;
                                if (firstError == null) firstError = err;
                                ScLog.Write("  " + name + ": FAILED - NewSpace refused: " + err);
                                continue;
                            }
                            if (options.InheritName) ScCore.InheritNameFromRoom(space, record.Room);
                            if (options.WorksetId != null) ScCore.SetElementWorkset(space, options.WorksetId);
                            if (options.PushCeiling)
                            {
                                string msg;
                                ScCore.PushSpaceToCeilingAt(doc, space, record.Level, record.Point, out msg);
                            }
                            created++;
                            made.Add(new KeyValuePair<string, SpatialElement>(name, space));
                            ScLog.Write("  " + name + ": OK - space id " + ScCore.IdValue(space.Id));
                        }

                        // pass 3: did they actually bound?
                        doc.Regenerate();
                        foreach (var pair in made)
                        {
                            if (ScCore.SpaceIsEnclosed(pair.Value)) continue;
                            unenclosed++;
                            string detail = "";
                            try
                            {
                                Level sl = ScCore.RoomLevel(pair.Value);
                                detail = "  space level " + ScCore.ElementName(sl) + " at " + Mm(ScCore.LevelElevation(sl) ?? 0.0) + "mm";
                            }
                            catch (Exception)
                            {
                            }
                            ScLog.Write("  " + pair.Key + ": created but NOT enclosed." + detail);
                        }
                        t.Commit();
                        tg.Assimilate();
                    }
                    catch (Exception ex)
                    {
                        try
                        {
                            if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                        }
                        catch (Exception)
                        {
                        }
                        try
                        {
                            if (tg.HasStarted() && !tg.HasEnded()) tg.RollBack();
                        }
                        catch (Exception)
                        {
                        }
                        if (progress != null) progress.Finish();
                        ScLog.Write("CREATE (manual) THREW, everything rolled back: " + ex);
                        status("Failed: " + ex.Message);
                        return false;
                    }
                }
            }
            if (progress != null) progress.Finish();

            string summary = created + " space(s) created";
            if (linesTotal > 0) summary += ", " + linesTotal + " perimeter(s) drawn";
            if (unenclosed > 0)
                summary += ". " + unenclosed + " reported not enclosed - the space exists and is placed, but Revit is not treating the perimeter " +
                           "as bounding it; see the debug log for the line and space levels";
            if (failed > 0)
            {
                summary += ". " + failed + " failed";
                if (!string.IsNullOrEmpty(firstError)) summary += " - first error: " + firstError;
            }
            if (warning.Length > 0) summary += "  NOTE: " + warning;
            ScLog.Write("CREATE (manual) done: created=" + created + " unenclosed=" + unenclosed + " failed=" + failed);
            status(summary);
            return true;
        }

        /// <summary>Deletes the space separation lines lying inside every listed room.</summary>
        public static void RunDeleteLines(Document doc, List<PickedRoom> picked, Action<string> status, IScProgress progress)
        {
            if (picked.Count == 0)
            {
                status("The list is empty - nothing to clear.");
                return;
            }
            List<Level> hostLevels = ScCore.HostLevels(doc);
            var records = new List<ResolvedRoom>();
            foreach (PickedRoom entry in picked)
            {
                string error;
                ResolvedRoom record = Resolve(doc, entry, hostLevels, out error);
                if (record != null) records.Add(record);
                else ScLog.Write("  delete lines: " + entry.RoomName + " unresolved - " + error);
            }
            if (records.Count == 0)
            {
                status("None of the listed rooms could be resolved.");
                return;
            }
            ScLog.Write("DELETE LINES: " + records.Count + " room(s)");
            if (progress != null) progress.Start(records.Count, "Deleting separation lines");

            int deleted = 0;
            using (var tg = new TransactionGroup(doc, "RevoBIM Space Creator - delete separation lines"))
            {
                tg.Start();
                using (var t = new Transaction(doc, "RevoBIM - delete space separation lines"))
                {
                    try
                    {
                        t.Start();
                        ScCore.SuppressWarnings(t);
                        string error;
                        deleted = DeleteLinesForRecords(doc, records, out error);
                        if (error != null) ScLog.Write("  some lines refused deletion: " + error);
                        t.Commit();
                        tg.Assimilate();
                    }
                    catch (Exception ex)
                    {
                        try
                        {
                            if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                        }
                        catch (Exception)
                        {
                        }
                        try
                        {
                            if (tg.HasStarted() && !tg.HasEnded()) tg.RollBack();
                        }
                        catch (Exception)
                        {
                        }
                        if (progress != null) progress.Finish();
                        ScLog.Write("DELETE LINES threw: " + ex);
                        status("Failed: " + ex.Message);
                        return;
                    }
                }
            }
            if (progress != null) progress.Finish();
            ScLog.Write("DELETE LINES done: " + deleted + " line(s)");
            status(deleted + " separation line(s) deleted from " + records.Count + " room(s).");
        }

        /// <summary>The separation lines inside each record's room, deleted once each. Inside a transaction.</summary>
        private static int DeleteLinesForRecords(Document doc, List<ResolvedRoom> records, out string error)
        {
            error = null;
            var ids = new List<ElementId>();
            var seen = new HashSet<long>();
            foreach (ResolvedRoom record in records)
            {
                double? elevation = ScCore.LevelElevation(record.Level);
                var loops = new List<List<double[]>>();
                try
                {
                    if (record.Link == null) loops.AddRange(ScCore.RoomLoopsXY(record.Room, null));
                    else
                    {
                        foreach (List<Curve> curves in ScCore.LinkedRoomCurveLoops(record.Room, record.Transform))
                        {
                            var points = new List<double[]>();
                            foreach (Curve c in curves)
                            {
                                try
                                {
                                    foreach (XYZ p in c.Tessellate()) points.Add(new[] { p.X, p.Y });
                                }
                                catch (Exception)
                                {
                                }
                            }
                            if (points.Count >= 3) loops.Add(points);
                        }
                    }
                }
                catch (Exception)
                {
                    continue;
                }
                foreach (ElementId id in ScCore.SeparationLinesInLoops(doc, loops, elevation))
                    if (seen.Add(ScCore.IdValue(id))) ids.Add(id);
            }
            int deleted = 0;
            foreach (ElementId id in ids)
            {
                try
                {
                    doc.Delete(id);
                    deleted++;
                }
                catch (Exception ex)
                {
                    if (error == null) error = ex.Message;
                }
            }
            return deleted;
        }
    }
}
