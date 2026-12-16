using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Helpers;
using RevoBIM.Tools.CloudView;

using Cloud = Autodesk.Revit.DB.PointCloudInstance;

namespace RevoBIM.Tools.CloudManager
{
    /// <summary>
    /// Zones, presets and looks live in the model, one DataStorage element each, so they reach the team on sync and two
    /// people adding zones do not borrow the same element (as Table Gen's links). Writes need an open transaction.
    /// </summary>
    public static class CmgStore
    {
        private static readonly Guid SchemaGuid = new Guid("5e0b7a52-8c1d-4f63-a7e4-2d96c3b1f08a");
        private const string FieldData = "Data";

        private static Schema GetSchema(bool create)
        {
            Schema schema = Schema.Lookup(SchemaGuid);
            if (schema != null || !create) return schema;
            var b = new SchemaBuilder(SchemaGuid);
            b.SetSchemaName("RevoBIMCloudManager");
            b.SetReadAccessLevel(AccessLevel.Public);
            b.SetWriteAccessLevel(AccessLevel.Public);
            b.SetDocumentation("RevoBIM Cloud Manager: a point cloud zone, preset or look.");
            b.AddSimpleField(FieldData, typeof(string));
            return b.Finish();
        }

        public static List<CmgRecord> ReadAll(Document doc)
        {
            var output = new List<CmgRecord>();
            Schema schema = GetSchema(false);
            if (schema == null) return output;
            foreach (DataStorage ds in new FilteredElementCollector(doc).OfClass(typeof(DataStorage))
                         .WherePasses(new ExtensibleStorageFilter(schema.GUID)).Cast<DataStorage>())
            {
                try
                {
                    Entity ent = ds.GetEntity(schema);
                    if (ent == null || !ent.IsValid()) continue;
                    CmgRecord r = CmgRecord.FromText(ent.Get<string>(schema.GetField(FieldData)));
                    if (r == null) continue;
                    r.StorageId = ds.Id.Value;
                    output.Add(r);
                }
                catch (Exception err)
                {
                    CvCore.Log(CmgCore.Tool, "store: a record could not be read: " + err.Message);
                }
            }
            return output;
        }

        public static void Write(Document doc, CmgRecord r)
        {
            Schema schema = GetSchema(true);
            DataStorage ds = r.StorageId >= 0 ? doc.GetElement(RevitCompat.Id(r.StorageId)) as DataStorage : null;
            if (ds == null)
            {
                ds = DataStorage.Create(doc);
                r.StorageId = ds.Id.Value;
            }
            var ent = new Entity(schema);
            ent.Set<string>(schema.GetField(FieldData), r.ToText());
            ds.SetEntity(ent);
        }

        public static void Delete(Document doc, CmgRecord r)
        {
            ElementId id = RevitCompat.Id(r.StorageId);
            if (r.StorageId >= 0 && doc.GetElement(id) != null) doc.Delete(id);
        }
    }

    /// <summary>
    /// Cloud Manager's Revit side. Every method runs inside an API context (the pane's ExternalEvent, a view change or the
    /// idle after opening). A CvUserError carries words for the status line.
    /// </summary>
    public static class CmgRevit
    {
        private const string Tool = CmgCore.Tool;
        private const string Tx = "Cloud Manager";

        /// <summary>What is on in one open model, and the steps either side of it.</summary>
        private sealed class Session
        {
            public CmgState State = new CmgState();
            public readonly List<CmgState> Undo = new List<CmgState>(), Redo = new List<CmgState>();
        }

        private static readonly DocMap<Session> Sessions = new DocMap<Session>();

        private static void Log(string s) => CvCore.Log(Tool, s);

        // ------------------------------------------------------------------ remembered state

        private static string StatePath => Path.Combine(CvCore.DataDir(), "cloud_manager_state.txt");

        /// <summary>Empty for a model that was never saved: there is nothing to know it by next time.</summary>
        private static string ModelKey(Document doc)
        {
            try
            {
                if (doc.IsWorkshared)
                {
                    ModelPath central = doc.GetWorksharingCentralModelPath();
                    string p = central == null ? "" : ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
                    if (!string.IsNullOrEmpty(p)) return p;
                }
            }
            catch (Exception)
            {
            }
            return doc.PathName ?? "";
        }

        private static string StateText()
        {
            try
            {
                return File.Exists(StatePath) ? File.ReadAllText(StatePath, Encoding.UTF8) : "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static void Remember(Document doc, CmgState state)
        {
            string key = ModelKey(doc);
            if (key.Length == 0) return;
            try
            {
                Directory.CreateDirectory(CvCore.DataDir());
                File.WriteAllText(StatePath, CmgCore.Remember(StateText(), key, state), new UTF8Encoding(false));
            }
            catch (Exception err)
            {
                Log("state not remembered: " + err.Message);
            }
        }

        // ------------------------------------------------------------------ reading

        private static List<CmgLevel> Levels(Document doc)
        {
            List<Level> all = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            List<Level> storeys = all.Where(l =>
            {
                Parameter p = l.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY);
                return p != null && p.AsInteger() == 1;
            }).ToList();
            return (storeys.Count > 0 ? storeys : all).Select(l => new CmgLevel { Uid = l.UniqueId, Name = CvRevit.SafeName(l), Z = CvRevit.LevelZ(l) }).ToList();
        }

        private static bool Hidden(Element e, View v)
        {
            try
            {
                return e.IsHidden(v);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool CanHide(Element e, View v)
        {
            try
            {
                return e.CanBeHidden(v);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ModeOf(View view, List<Cloud> clouds)
        {
            foreach (Cloud c in clouds)
            {
                string scan = CvRevit.ScansOf(c).FirstOrDefault();
                if (scan != null && CvRevit.ReadMode(view, c, scan) == "FixedColor") return CmgCore.Scans;
            }
            return clouds.Count == 0 ? "NoOverride" : CvRevit.ReadMode(view, clouds[0]) ?? "NoOverride";
        }

        public static CmgSnap Read(UIDocument uidoc)
        {
            var s = new CmgSnap();
            Document doc = uidoc?.Document;
            if (doc == null || doc.IsFamilyDocument) return s;
            s.HasProject = true;
            s.Project = doc.Title;
            View view = doc.ActiveView;
            s.CanShow = CvRevit.CanShow(view);
            s.View = CvRevit.SafeName(view);
            List<Cloud> clouds = CvRevit.Clouds(doc);
            foreach (Cloud c in clouds.OrderBy(CvRevit.SafeName, StringComparer.OrdinalIgnoreCase))
                s.Clouds.Add(new CmgCloud
                {
                    Id = CvRevit.IdValue(c.Id), Uid = c.UniqueId, Name = CvRevit.SafeName(c),
                    Hidden = s.CanShow && Hidden(c, view), CanHide = s.CanShow && CanHide(c, view),
                });
            Box all = CvRevit.AllCloudsBox(doc);
            s.Bands = CmgCore.Bands(Levels(doc), all?.Min.Z, all?.Max.Z);
            s.Records = CmgStore.ReadAll(doc);

            Session ses = Sessions.For(doc);
            if (!ses.State.Empty && !CvCut.Standing(doc))
            {
                Log("the filter is no longer on the clouds: cleared here too");
                CvCut.Forget(doc);
                ses.State = new CmgState();
            }
            s.State = ses.State.Copy();
            s.CanUndo = ses.Undo.Count > 0;
            s.CanRedo = ses.Redo.Count > 0;
            s.CleanerSteps = CvCut.CleanerSteps(doc);
            if (s.State.Empty)
            {
                CmgState last = CmgCore.Recall(StateText(), ModelKey(doc));
                // a zone that has since been deleted is not offered
                if (last != null && (last.ZoneId.Length == 0 || s.Records.Any(r => r.Type == CmgRecord.Zone && r.Id == last.ZoneId))) s.Last = last;
            }
            s.ScopeBoxes = ScopeBoxes(doc).Select(CvRevit.SafeName).Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            if (!s.CanShow) return s;

            s.Mode = ModeOf(view, clouds);
            if (clouds.Count > 0)
            {
                OverrideGraphicSettings o = view.GetElementOverrides(clouds[0].Id);
                s.Halftone = o.Halftone;
                s.Weight = Math.Max(0, o.ProjectionLineWeight);
            }
            try
            {
                if (view.ArePointCloudsHidden) s.Warning = "Point clouds are switched off in this view's Visibility/Graphics.";
            }
            catch (Exception)
            {
            }
            var plan = view as ViewPlan;
            if (s.Warning.Length == 0 && plan != null && !s.State.Empty)
            {
                try
                {
                    if (plan.GetUnderlayBaseLevel() != ElementId.InvalidElementId)
                        s.Warning = "This plan has an underlay. If the cloud shows uncut, set the underlay to None.";
                }
                catch (Exception)
                {
                }
            }
            return s;
        }

        // ------------------------------------------------------------------ zone and storeys

        private static double? LevelHeight(Document doc, string uid)
        {
            if (uid.Length == 0) return null;
            var level = doc.GetElement(uid) as Level;
            if (level == null) throw new CvUserError("a level this range used has been deleted: pick the storeys again");
            return CvRevit.LevelZ(level);
        }

        private static List<CutPlane> PlanesFor(Document doc, CmgState state, List<CmgRecord> records)
        {
            var planes = new List<CutPlane>();
            if (state.ZoneId.Length > 0)
            {
                CmgRecord zone = records.FirstOrDefault(r => r.Type == CmgRecord.Zone && r.Id == state.ZoneId);
                if (zone == null) throw new CvUserError("that zone is no longer in the model");
                planes.AddRange(zone.Planes);
            }
            planes.AddRange(CmgCore.HeightPlanes(LevelHeight(doc, state.Bottom), LevelHeight(doc, state.Top)));
            return planes;
        }

        private static void Push(Document doc, List<CutPlane> planes)
        {
            string why;
            if (!CvCut.SetZone(doc, planes, Tool, out why)) throw new CvUserError(why);
        }

        /// <summary>Show this part of the clouds in every view. record: as a step Undo can take back.</summary>
        public static void Apply(UIDocument uidoc, CmgState state, bool record = true)
        {
            Document doc = uidoc.Document;
            Session ses = Sessions.For(doc);
            List<CutPlane> planes = PlanesFor(doc, state, CmgStore.ReadAll(doc));
            Box all = CvRevit.AllCloudsBox(doc);
            if (planes.Count > 0 && all != null && CmgCore.Extent(planes, all) == null)
                throw new CvUserError("no point cloud reaches that zone and those storeys together - nothing changed");
            Log("apply " + state);
            Push(doc, planes);
            if (record && !ses.State.Same(state))
            {
                ses.Undo.Add(ses.State.Copy());
                if (ses.Undo.Count > 50) ses.Undo.RemoveAt(0);
                ses.Redo.Clear();
            }
            ses.State = state.Copy();
            Remember(doc, state);
            CvCut.Refresh(uidoc);
        }

        public static void Step(UIDocument uidoc, bool back)
        {
            Session ses = Sessions.For(uidoc.Document);
            List<CmgState> from = back ? ses.Undo : ses.Redo, to = back ? ses.Redo : ses.Undo;
            if (from.Count == 0) return;
            CmgState now = ses.State.Copy(), target = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);   // a step that can no longer be shown (its zone was deleted) is dropped, not stuck on
            Apply(uidoc, target, false);
            to.Add(now);
        }

        /// <summary>The whole cloud again: zone and storeys off. Cloud Cleaner's cuts and how clouds are drawn stay.</summary>
        public static void Reset(UIDocument uidoc) => Apply(uidoc, new CmgState());

        private static void Save(Document doc, string name, Action work)
        {
            string why;
            if (!CvRevit.Transact(doc, Tx + ": " + name, work, out why))
                throw new CvUserError("not saved: " + why);
        }

        private static CmgRecord Find(Document doc, string id)
        {
            return CmgStore.ReadAll(doc).FirstOrDefault(r => r.Id == id) ?? throw new CvUserError("that is no longer in the model");
        }

        private static IEnumerable<string> Names(Document doc, string type) => CmgStore.ReadAll(doc).Where(r => r.Type == type).Select(r => r.Name);

        private static CmgRecord AddZone(Document doc, string name, string from, List<CutPlane> planes)
        {
            CmgRecord z = CmgRecord.New(CmgRecord.Zone, CmgCore.FreeName(name, Names(doc, CmgRecord.Zone)));
            z.From = from;
            z.Planes = planes;
            Save(doc, "new zone", () => CmgStore.Write(doc, z));
            Log("zone '" + z.Name + "' (" + from + "): " + planes.Count + " planes");
            return z;
        }

        /// <summary>Drag a rectangle in the view. With redraw, that zone takes the new shape.</summary>
        public static string DrawZone(UIDocument uidoc, string redraw)
        {
            Document doc = uidoc.Document;
            View view = doc.ActiveView;
            var v3 = view as View3D;
            if (!(view is ViewPlan) && !(view is ViewSection) && v3 == null) throw new CvUserError("open a plan, section, elevation or 3D view to draw a zone");
            if (v3 != null && v3.IsPerspective) throw new CvUserError("a zone cannot be drawn in a perspective view: switch to an orthographic one");
            List<CutPlane> planes = null;
            WithoutZone(uidoc, () =>
            {
                PickedBox box = uidoc.Selection.PickBox(PickBoxStyle.Enclosing, "Cloud Manager: drag a box round the points to keep (Esc to cancel)");
                planes = CvCore.BoxPlanesOnScreen(CvRevit.Tup(box.Min), CvRevit.Tup(box.Max), CvRevit.Tup(view.RightDirection), CvRevit.Tup(view.UpDirection));
            });
            return planes == null ? "Cancelled" : Keep(uidoc, redraw, "Drawn in " + CvRevit.SafeName(view), planes);
        }

        /// <summary>Click round an area in a plan. Revit can only cut a cloud to a shape with no inward corners.</summary>
        public static string ClickZone(UIDocument uidoc)
        {
            if (!(uidoc.Document.ActiveView is ViewPlan)) throw new CvUserError("open a plan view to click round an area");
            var pts = new List<V3>();
            WithoutZone(uidoc, () =>
            {
                while (true)
                {
                    try
                    {
                        pts.Add(CvRevit.Tup(uidoc.Selection.PickPoint(ObjectSnapTypes.Endpoints | ObjectSnapTypes.Intersections | ObjectSnapTypes.Nearest,
                            "Cloud Manager: click corner " + (pts.Count + 1) + (pts.Count < 3 ? "" : " (Esc when done)"))));
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        break;
                    }
                }
            });
            if (pts.Count < 3) return "Cancelled: a zone needs at least three corners";
            string done = Keep(uidoc, null, "Clicked in " + CvRevit.SafeName(uidoc.Document.ActiveView), CmgCore.OutlinePlanes(pts, 0, null, null));
            return CmgCore.Hull(pts).Count < pts.Count ? done + ". Inward corners were straightened: Revit can only cut a cloud to an outward shape" : done;
        }

        /// <summary>The zone comes off while a new one is picked, so the points round it can be seen; put back whatever happens.</summary>
        private static void WithoutZone(UIDocument uidoc, Action pick)
        {
            Document doc = uidoc.Document;
            CmgState now = Sessions.For(doc).State.Copy();
            bool lifted = now.ZoneId.Length > 0;
            if (lifted)
            {
                CmgState open = now.Copy();
                open.ZoneId = "";
                Push(doc, PlanesFor(doc, open, new List<CmgRecord>()));
                CvCut.Refresh(uidoc);
            }
            try
            {
                pick();
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
            }
            finally
            {
                if (lifted)
                {
                    Push(doc, PlanesFor(doc, now, CmgStore.ReadAll(doc)));
                    CvCut.Refresh(uidoc);
                }
            }
        }

        private static string Keep(UIDocument uidoc, string redraw, string from, List<CutPlane> planes)
        {
            Document doc = uidoc.Document;
            CmgRecord z;
            if (redraw != null)
            {
                z = Find(doc, redraw);
                z.From = from;
                z.Planes = planes;
                Save(doc, "redraw zone", () => CmgStore.Write(doc, z));
            }
            else z = AddZone(doc, "Zone 1".Replace("1", (Names(doc, CmgRecord.Zone).Count() + 1).ToString()), from, planes);
            CmgState s = Sessions.For(doc).State.Copy();
            s.ZoneId = z.Id;
            try
            {
                Apply(uidoc, s);
            }
            catch (CvUserError err)
            {
                throw new CvUserError("'" + z.Name + "' is saved, but " + err.Message);
            }
            return "Showing " + z.Name;
        }

        // ------------------------------------------------------------------ zones in a batch

        private static List<Element> ScopeBoxes(Document doc)
        {
            return new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_VolumeOfInterest).WhereElementIsNotElementType().ToList();
        }

        /// <summary>The corners of a scope box, turned as it is turned: Revit gives its twelve edges as lines.</summary>
        private static List<V3> BoxCorners(Element box)
        {
            var pts = new List<V3>();
            try
            {
                foreach (GeometryObject g in box.get_Geometry(new Options()))
                {
                    var line = g as Line;
                    if (line == null) continue;
                    pts.Add(CvRevit.Tup(line.GetEndPoint(0)));
                    pts.Add(CvRevit.Tup(line.GetEndPoint(1)));
                }
            }
            catch (Exception err)
            {
                Log("scope box lines: " + err.Message);
            }
            if (pts.Count >= 8) return pts;
            BoundingBoxXYZ bb = box.get_BoundingBox(null);
            return bb == null ? new List<V3>() : Corners(bb);
        }

        private static List<V3> Corners(BoundingBoxXYZ bb)
        {
            return CvCore.Corners(CvRevit.Tup(bb.Min), CvRevit.Tup(bb.Max)).Select(p => CvRevit.Tup(bb.Transform.OfPoint(CvRevit.Xyz(p)))).ToList();
        }

        public static string ZonesFromScopeBoxes(UIDocument uidoc, List<string> names, bool heights)
        {
            Document doc = uidoc.Document;
            var made = new List<CmgRecord>();
            var taken = Names(doc, CmgRecord.Zone).ToList();
            int skipped = 0;
            foreach (Element box in ScopeBoxes(doc).Where(b => names.Contains(CvRevit.SafeName(b))))
            {
                try
                {
                    List<V3> c = BoxCorners(box);
                    if (c.Count == 0) throw new CvUserError("no corners");
                    CmgRecord z = CmgRecord.New(CmgRecord.Zone, CmgCore.FreeName(CvRevit.SafeName(box), taken));
                    z.From = "Scope box";
                    z.Planes = CmgCore.OutlinePlanes(c, 0, heights ? c.Min(p => p.Z) : (double?)null, heights ? c.Max(p => p.Z) : (double?)null);
                    taken.Add(z.Name);
                    made.Add(z);
                }
                catch (CvUserError err)
                {
                    skipped++;
                    Log("scope box '" + CvRevit.SafeName(box) + "' skipped: " + err.Message);
                }
            }
            if (made.Count == 0) throw new CvUserError("no zone could be made from those scope boxes");
            Save(doc, "zones from scope boxes", () => made.ForEach(z => CmgStore.Write(doc, z)));
            return made.Count + (made.Count == 1 ? " zone" : " zones") + " made from scope boxes" + (skipped > 0 ? ", " + skipped + " skipped" : "");
        }

        /// <summary>A zone for each room or space selected; otherwise one round everything selected. With nothing selected, asks.</summary>
        public static string ZonesFromSelection(UIDocument uidoc)
        {
            Document doc = uidoc.Document;
            List<Element> picked = uidoc.Selection.GetElementIds().Select(doc.GetElement).Where(e => e != null && !(e is Cloud)).ToList();
            if (picked.Count == 0)
            {
                try
                {
                    picked = uidoc.Selection.PickObjects(ObjectType.Element, new CvRevit.NotCloud(), "Cloud Manager: pick rooms, spaces or elements, then Finish")
                        .Select(r => doc.GetElement(r)).Where(e => e != null).ToList();
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    return "Cancelled";
                }
            }
            if (picked.Count == 0) return "Nothing picked";
            double pad = CvCore.MmToFt(300);
            List<SpatialElement> rooms = picked.OfType<SpatialElement>().Where(r => r.Area > 0).ToList();
            if (rooms.Count == 0)
            {
                List<V3> pts = picked.Select(e => e.get_BoundingBox(null)).Where(b => b != null).SelectMany(Corners).ToList();
                if (pts.Count == 0) throw new CvUserError("what is selected has no size in the model");
                return Keep(uidoc, null, "Round " + picked.Count + (picked.Count == 1 ? " element" : " elements"),
                    CmgCore.OutlinePlanes(pts, pad, pts.Min(p => p.Z) - pad, pts.Max(p => p.Z) + pad));
            }
            var made = new List<CmgRecord>();
            var taken = Names(doc, CmgRecord.Zone).ToList();
            foreach (SpatialElement room in rooms)
            {
                var pts = new List<V3>();
                foreach (IList<BoundarySegment> loop in room.GetBoundarySegments(new SpatialElementBoundaryOptions()) ?? new List<IList<BoundarySegment>>())
                foreach (BoundarySegment seg in loop)
                    pts.AddRange(seg.GetCurve().Tessellate().Select(CvRevit.Tup));
                BoundingBoxXYZ bb = room.get_BoundingBox(null);
                if (pts.Count < 3 || bb == null) continue;
                CmgRecord z = CmgRecord.New(CmgRecord.Zone, CmgCore.FreeName(CvRevit.SafeName(room), taken));
                z.From = "Room or space";
                z.Planes = CmgCore.OutlinePlanes(pts, pad, bb.Min.Z - pad, bb.Max.Z + pad);
                taken.Add(z.Name);
                made.Add(z);
            }
            if (made.Count == 0) throw new CvUserError("those rooms have no boundary to cut to");
            Save(doc, "zones from rooms", () => made.ForEach(z => CmgStore.Write(doc, z)));
            if (made.Count > 1) return made.Count + " zones made from rooms and spaces";
            CmgState s = Sessions.For(doc).State.Copy();
            s.ZoneId = made[0].Id;
            Apply(uidoc, s);
            return "Showing " + made[0].Name;
        }

        // ------------------------------------------------------------------ saved things

        public static string SavePreset(UIDocument uidoc, string overwrite)
        {
            Document doc = uidoc.Document;
            CmgState now = Sessions.For(doc).State;
            if (now.Empty) throw new CvUserError("show a zone or pick some storeys first");
            CmgRecord r;
            if (overwrite != null) r = Find(doc, overwrite);
            else
            {
                string zone = CmgStore.ReadAll(doc).Where(x => x.Id == now.ZoneId).Select(x => x.Name).FirstOrDefault();
                List<CmgBand> bands = CmgCore.Bands(Levels(doc), null, null);
                int[] p = CmgCore.Picked(bands, now);
                string storeys = p == null ? null : p[0] == p[1] ? bands[p[0]].Name : bands[p[0]].Name + " to " + bands[p[1]].Name;
                r = CmgRecord.New(CmgRecord.Preset, CmgCore.FreeName(string.Join(" - ", new[] { zone, storeys }.Where(x => x != null)), Names(doc, CmgRecord.Preset)));
            }
            r.State = now.Copy();
            Save(doc, "preset", () => CmgStore.Write(doc, r));
            return r.Name + " saved";
        }

        public static string SaveLook(UIDocument uidoc, string overwrite)
        {
            Document doc = uidoc.Document;
            CmgSnap s = Read(uidoc);
            if (!s.CanShow) throw new CvUserError("this view cannot show point clouds");
            CmgRecord r = overwrite != null ? Find(doc, overwrite)
                : CmgRecord.New(CmgRecord.Look, CmgCore.FreeName(CmgCore.ModeLabel(s.Mode) + (s.Halftone ? ", halftone" : ""), Names(doc, CmgRecord.Look)));
            r.Mode = s.Mode;
            r.Halftone = s.Halftone;
            r.Weight = s.Weight;
            r.Hidden = s.Clouds.Where(c => c.Hidden).Select(c => c.Uid).ToList();
            Save(doc, "look", () => CmgStore.Write(doc, r));
            return r.Name + " saved";
        }

        public static string Rename(UIDocument uidoc, string id, string name)
        {
            Document doc = uidoc.Document;
            CmgRecord r = Find(doc, id);
            if (string.IsNullOrWhiteSpace(name) || name.Trim() == r.Name) return "";
            r.Name = CmgCore.FreeName(name, CmgStore.ReadAll(doc).Where(x => x.Type == r.Type && x.Id != id).Select(x => x.Name));
            Save(doc, "rename", () => CmgStore.Write(doc, r));
            return "Renamed to " + r.Name;
        }

        public static string Duplicate(UIDocument uidoc, string id)
        {
            CmgRecord r = Find(uidoc.Document, id);
            return AddZone(uidoc.Document, r.Name, r.From, r.Planes).Name + " added";
        }

        public static string Delete(UIDocument uidoc, string id)
        {
            Document doc = uidoc.Document;
            CmgRecord r = Find(doc, id);
            int used = r.Type == CmgRecord.Zone ? CmgStore.ReadAll(doc).Count(x => x.Type == CmgRecord.Preset && x.State.ZoneId == id) : 0;
            if (used > 0) throw new CvUserError("'" + r.Name + "' is used by " + used + (used == 1 ? " preset" : " presets") + ": delete " + (used == 1 ? "it" : "them") + " first");
            CmgState s = Sessions.For(doc).State.Copy();
            if (s.ZoneId == id)
            {
                s.ZoneId = "";
                Apply(uidoc, s, false);
            }
            Save(doc, "delete", () => CmgStore.Delete(doc, r));
            return r.Name + " deleted (Ctrl+Z in Revit brings it back)";
        }

        // ------------------------------------------------------------------ this view

        private static View ViewFor(UIDocument uidoc)
        {
            View view = uidoc.Document.ActiveView;
            if (!CvRevit.CanShow(view)) throw new CvUserError("this view cannot show point clouds");
            return view;
        }

        private static void Draw(UIDocument uidoc, string name, Action<View, List<Cloud>> work)
        {
            View view = ViewFor(uidoc);
            string why;
            if (!CvRevit.Transact(uidoc.Document, Tx + ": " + name, () => work(view, CvRevit.Clouds(uidoc.Document)), out why)) throw new CvUserError(why);
            CvCut.Refresh(uidoc);
        }

        private static void Visible(View view, IEnumerable<Cloud> clouds, Func<Cloud, bool> show)
        {
            List<Cloud> list = clouds.ToList();
            List<ElementId> on = list.Where(c => show(c) && Hidden(c, view)).Select(c => c.Id).ToList();
            List<ElementId> off = list.Where(c => !show(c) && !Hidden(c, view) && CanHide(c, view)).Select(c => c.Id).ToList();
            if (on.Count > 0) view.UnhideElements(on);
            if (off.Count > 0) view.HideElements(off);
        }

        public static void ShowCloud(UIDocument uidoc, long id, bool show)
        {
            Draw(uidoc, show ? "show cloud" : "hide cloud", (v, cs) => Visible(v, cs.Where(c => CvRevit.IdValue(c.Id) == id), c => show));
        }

        public static void ShowAll(UIDocument uidoc, bool show) => Draw(uidoc, show ? "show clouds" : "hide clouds", (v, cs) => Visible(v, cs, c => show));

        public static void Only(UIDocument uidoc, long id) => Draw(uidoc, "one cloud", (v, cs) => Visible(v, cs, c => CvRevit.IdValue(c.Id) == id));

        private static void WriteMode(View view, List<Cloud> clouds, string mode)
        {
            Dictionary<string, string> colours = CvCore.LoadSettings("colour");
            int at = 0;
            foreach (Cloud c in clouds)
            {
                foreach (string scan in CvRevit.ScansOf(c))
                {
                    int[] col = CvCore.ScanColour(at++);
                    if (mode == CmgCore.Scans) CvRevit.SetMode(view, c, "FixedColor", new[] { col, col }, scan);
                    else if (CvRevit.ReadMode(view, c, scan) != "NoOverride") CvRevit.SetMode(view, c, "NoOverride", null, scan);
                }
                CvRevit.SetMode(view, c, mode == CmgCore.Scans ? "NoOverride" : mode, mode == CmgCore.Scans ? null : CvCore.ModeColours(mode, colours));
            }
        }

        private static void WriteGraphics(View view, List<Cloud> clouds, bool halftone, int weight)
        {
            foreach (Cloud c in clouds)
            {
                OverrideGraphicSettings o = view.GetElementOverrides(c.Id);
                o.SetHalftone(halftone);
                o.SetProjectionLineWeight(weight <= 0 ? OverrideGraphicSettings.InvalidPenNumber : Math.Min(CmgCore.MaxWeight, weight));
                view.SetElementOverrides(c.Id, o);
            }
        }

        /// <summary>The colours, checked by reading them back: a view template can hold them without Revit saying so.</summary>
        private static void CheckMode(UIDocument uidoc, string mode)
        {
            View view = uidoc.Document.ActiveView;
            string now = ModeOf(view, CvRevit.Clouds(uidoc.Document));
            Log("colour " + mode + ": reads back " + now);
            if (now == mode) return;
            string template = CvRevit.TemplateName(uidoc.Document, view);
            throw new CvUserError(string.IsNullOrEmpty(template) ? "Revit did not take the colour" : "the view template '" + template + "' holds the cloud colours in this view");
        }

        public static void SetMode(UIDocument uidoc, string mode)
        {
            Draw(uidoc, "colour", (v, cs) => WriteMode(v, cs, mode));
            CheckMode(uidoc, mode);
        }

        public static void SetGraphics(UIDocument uidoc, bool halftone, int weight)
        {
            Draw(uidoc, "point display", (v, cs) => WriteGraphics(v, cs, halftone, weight));
            List<Cloud> clouds = CvRevit.Clouds(uidoc.Document);
            if (clouds.Count == 0) return;
            OverrideGraphicSettings o = uidoc.Document.ActiveView.GetElementOverrides(clouds[0].Id);
            Log("point display asked halftone " + halftone + ", weight " + weight + ": reads back " + o.Halftone + ", " + o.ProjectionLineWeight);
        }

        public static void ApplyLook(UIDocument uidoc, string id)
        {
            CmgRecord r = Find(uidoc.Document, id);
            Draw(uidoc, r.Name, (v, cs) =>
            {
                Visible(v, cs, c => !r.Hidden.Contains(c.UniqueId));
                WriteMode(v, cs, r.Mode);
                WriteGraphics(v, cs, r.Halftone, r.Weight);
            });
            CheckMode(uidoc, r.Mode);
        }

        public static void ZoomTo(UIDocument uidoc, long id)
        {
            ElementId eid = CvRevit.MakeId(id);
            uidoc.Selection.SetElementIds(new List<ElementId> { eid });
            uidoc.ShowElements(eid);
        }

        // ------------------------------------------------------------------ on to the other tools

        private static readonly BuiltInCategory[] Checked =
        {
            BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_CableTray, BuiltInCategory.OST_Conduit,
            BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_StructuralColumns,
            BuiltInCategory.OST_StructuralFraming,
        };

        /// <summary>Select the modelled elements in the part of the cloud showing, for Cloud Deviation. How many.</summary>
        public static int SelectInZone(UIDocument uidoc)
        {
            Document doc = uidoc.Document;
            List<CutPlane> cuts = CvCut.Active(doc);
            Box all = CvRevit.AllCloudsBox(doc);
            if (all == null) throw new CvUserError("this model has no point clouds");
            Box ext = cuts.Count == 0 ? all : CmgCore.Extent(cuts, all);
            if (ext == null) throw new CvUserError("nothing of the cloud is showing");
            List<ElementId> ids = new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(Checked.ToList())).WhereElementIsNotElementType()
                .WherePasses(new BoundingBoxIntersectsFilter(new Outline(CvRevit.Xyz(ext.Min), CvRevit.Xyz(ext.Max))))
                .Where(e =>
                {
                    // the filter goes by upright boxes: in a turned zone, the middle of the element decides
                    BoundingBoxXYZ bb = e.get_BoundingBox(null);
                    return bb != null && CmgCore.Keeps(cuts, CvRevit.Tup((bb.Min + bb.Max) * 0.5));
                }).Select(e => e.Id).ToList();
            uidoc.Selection.SetElementIds(ids);
            Log("check: " + ids.Count + " elements in " + ext);
            return ids.Count;
        }

        // ------------------------------------------------------------------ put back on opening

        private static readonly List<Document> Opened = new List<Document>();
        private static UIControlledApplication host;

        /// <summary>
        /// Revit does not save a cloud's filter, so the zone last showing is put back on the first idle moment after a project
        /// opens (the Put back on opening tick in the pane).
        /// </summary>
        public static void WatchOpening(UIControlledApplication app)
        {
            host = app;
            app.ControlledApplication.DocumentOpened += (sender, args) =>
            {
                try
                {
                    Document doc = args.Document;
                    if (doc == null || doc.IsFamilyDocument || doc.IsLinked || doc.IsReadOnly) return;
                    if (CvCore.Get(CvCore.LoadSettings(Tool), "reapply", "on") != "on") return;
                    if (CmgCore.Recall(StateText(), ModelKey(doc)) == null) return;
                    if (Opened.Count == 0) host.Idling += OnIdling;
                    Opened.Add(doc);
                }
                catch (Exception err)
                {
                    Log("open hook failed: " + err.Message);
                }
            };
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
            List<Document> docs = Opened.ToList();
            Opened.Clear();
            foreach (Document doc in docs)
            {
                try
                {
                    if (!doc.IsValidObject || doc.IsReadOnly || doc.IsModifiable || CvRevit.Clouds(doc).Count == 0) continue;
                    CmgState last = CmgCore.Recall(StateText(), ModelKey(doc));
                    if (last == null) continue;
                    var uidoc = new UIDocument(doc);
                    if (uidoc.GetOpenUIViews().Count == 0) continue;   // opened behind the scenes by another tool, not by the user
                    Log("put back on opening '" + doc.Title + "'");
                    Apply(uidoc, last, false);
                }
                catch (Exception err)
                {
                    Log("not put back on opening: " + err.Message);
                }
            }
        }
    }
}
