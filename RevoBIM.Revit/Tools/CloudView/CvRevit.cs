using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.PointClouds;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.CloudView
{
    /// <summary>
    /// Revit helpers shared by the Cloud View tools (Revit 2023-2027): point cloud display overrides, review / scan views,
    /// picks on the cloud, section boxes and the point harvest. Port of pcv_revit.py.
    /// </summary>
    public static class CvRevit
    {
        // ------------------------------------------------------------------ ids, names

        public static long IdValue(ElementId id)
        {
            try
            {
                return id.Value;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        public static ElementId MakeId(long value) => RevitCompat.Id(value);

        public static string SafeName(Element element)
        {
            try
            {
                return element.Name ?? "(unnamed)";
            }
            catch (Exception)
            {
                return "(unnamed)";
            }
        }

        public static string UserName(Document doc)
        {
            try
            {
                return doc.Application.Username;
            }
            catch (Exception)
            {
                return "user";
            }
        }

        public static XYZ Xyz(V3 v) => new XYZ(v.X, v.Y, v.Z);
        public static V3 Tup(XYZ p) => new V3(p.X, p.Y, p.Z);

        public static void Info(string tool, string message)
        {
            try
            {
                TaskDialog.Show(CvCore.Title(tool), message);
            }
            catch (Exception)
            {
                CvCore.Log(tool, "dialog failed: " + message);
            }
        }

        // ------------------------------------------------------------------ transactions

        /// <summary>Run work() in one transaction. True, or false with why (rolled back).</summary>
        public static bool Transact(Document doc, string name, Action work, out string why)
        {
            why = "";
            using (var t = new Transaction(doc, name))
            {
                try
                {
                    t.Start();
                }
                catch (Exception ex)
                {
                    why = ex.Message;
                    return false;
                }
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    Rollback(t);
                    why = ex.Message;
                    return false;
                }
                try
                {
                    if (t.Commit() == TransactionStatus.Committed) return true;
                    Rollback(t);
                    why = "Revit refused the change";
                    return false;
                }
                catch (Exception ex)
                {
                    Rollback(t);
                    why = ex.Message;
                    return false;
                }
            }
        }

        private static void Rollback(Transaction t)
        {
            try
            {
                if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
            }
            catch (Exception)
            {
            }
        }

        // ------------------------------------------------------------------ clouds

        public static List<PointCloudInstance> Clouds(Document doc)
        {
            try
            {
                return new FilteredElementCollector(doc).OfClass(typeof(PointCloudInstance)).Cast<PointCloudInstance>().ToList();
            }
            catch (Exception)
            {
                return new List<PointCloudInstance>();
            }
        }

        public static bool CanShow(View view)
        {
            try
            {
                return view != null && CvCore.CanShowView(view.ViewType.ToString(), view.IsTemplate);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string TemplateName(Document doc, View view)
        {
            try
            {
                ElementId tid = view.ViewTemplateId;
                if (tid == null || IdValue(tid) == -1) return null;
                return SafeName(doc.GetElement(tid));
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static List<string> ScansOf(PointCloudInstance cloud)
        {
            try
            {
                return cloud.GetScans().Select(s => s ?? "").ToList();
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        public static V3? ScanOrigin(PointCloudInstance cloud, string scan)
        {
            try
            {
                return Tup(cloud.GetScanOrigin(scan));
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static Box CloudBox(PointCloudInstance cloud)
        {
            try
            {
                BoundingBoxXYZ bb = cloud.get_BoundingBox(null);
                return bb == null ? null : new Box(Tup(bb.Min), Tup(bb.Max));
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ overrides

        public static PointCloudOverrideSettings ReadSettings(View view, PointCloudInstance cloud, string scan = null)
        {
            PointCloudOverrides ovs = view.GetPointCloudOverrides();
            PointCloudOverrideSettings cur = scan == null
                ? ovs.GetPointCloudScanOverrideSettings(cloud.Id)
                : ovs.GetPointCloudScanOverrideSettings(cloud.Id, scan, cloud.Document);
            return new PointCloudOverrideSettings(cur);
        }

        public static void WriteSettings(View view, PointCloudInstance cloud, PointCloudOverrideSettings settings, string scan = null)
        {
            PointCloudOverrides ovs = view.GetPointCloudOverrides();
            if (scan == null) ovs.SetPointCloudScanOverrideSettings(cloud.Id, settings);
            else ovs.SetPointCloudScanOverrideSettings(cloud.Id, settings, scan, cloud.Document);
        }

        public static string ReadMode(View view, PointCloudInstance cloud, string scan = null)
        {
            try
            {
                return ReadSettings(view, cloud, scan).ColorMode.ToString();
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static bool? ReadVisible(View view, PointCloudInstance cloud, string scan = null)
        {
            try
            {
                return ReadSettings(view, cloud, scan).Visible;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Color Colour(int[] t) => new Color((byte)t[0], (byte)t[1], (byte)t[2]);

        /// <summary>A copy of the current settings with the colour mode (and colours) applied.</summary>
        public static PointCloudOverrideSettings ModeSettings(View view, PointCloudInstance cloud, string mode, int[][] colours, string scan = null)
        {
            PointCloudOverrideSettings st = ReadSettings(view, cloud, scan);
            var e = (PointCloudColorMode)Enum.Parse(typeof(PointCloudColorMode), mode);
            if (colours != null)
            {
                // Color1 / Color2 are read-only: the colours go in through the constructor
                st.SetModeOverride(e, new PointCloudColorSettings(Colour(colours[0]), Colour(colours[1])));
            }
            st.ColorMode = e;
            return st;
        }

        public static void SetMode(View view, PointCloudInstance cloud, string mode, int[][] colours, string scan = null)
        {
            WriteSettings(view, cloud, ModeSettings(view, cloud, mode, colours, scan), scan);
        }

        public static void SetVisible(View view, PointCloudInstance cloud, bool visible, string scan = null)
        {
            PointCloudOverrideSettings st = ReadSettings(view, cloud, scan);
            st.Visible = visible;
            WriteSettings(view, cloud, st, scan);
        }

        public static string TemplateBlocksMessage(Document doc, View view)
        {
            string name = TemplateName(doc, view);
            if (!string.IsNullOrEmpty(name))
                return "View template '" + name + "' controls point cloud display in this view.\n\n" +
                       "This tool does not change view templates. Open the Review View (Cloud View > Review View), which has no " +
                       "template, and try there.";
            return "Revit accepted the change but the point cloud display did not move.";
        }

        // ------------------------------------------------------------------ views

        public static ElementId ViewFamilyTypeId(Document doc, ViewFamily family)
        {
            foreach (ViewFamilyType vft in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>())
            {
                try
                {
                    if (vft.ViewFamily == family) return vft.Id;
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        /// <summary>(name, id) of the view family types of one family, sorted by name.</summary>
        public static List<KeyValuePair<string, ElementId>> ViewTypes(Document doc, ViewFamily family)
        {
            var output = new List<KeyValuePair<string, ElementId>>();
            foreach (ViewFamilyType vft in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>())
            {
                try
                {
                    if (vft.ViewFamily == family) output.Add(new KeyValuePair<string, ElementId>(SafeName(vft), vft.Id));
                }
                catch (Exception)
                {
                }
            }
            return output.OrderBy(t => t.Key.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static Dictionary<string, View> ViewsNamed(Document doc, Type cls = null)
        {
            var output = new Dictionary<string, View>();
            foreach (Element e in new FilteredElementCollector(doc).OfClass(cls ?? typeof(View)))
            {
                var v = e as View;
                try
                {
                    if (v != null && !v.IsTemplate) output[SafeName(v)] = v;
                }
                catch (Exception)
                {
                }
            }
            return output;
        }

        public static View3D View3DNamed(Document doc, string name)
        {
            View v;
            return ViewsNamed(doc, typeof(View3D)).TryGetValue(name, out v) ? v as View3D : null;
        }

        /// <summary>Switch clouds on and unhide every cloud element. Inside a transaction.</summary>
        public static void ShowCloudsIn(Document doc, View view)
        {
            try
            {
                view.ArePointCloudsHidden = false;
            }
            catch (Exception)
            {
            }
            var hidden = new List<ElementId>();
            foreach (PointCloudInstance c in Clouds(doc))
            {
                try
                {
                    if (c.IsHidden(view)) hidden.Add(c.Id);
                }
                catch (Exception)
                {
                }
            }
            if (hidden.Count > 0) view.UnhideElements(hidden);
        }

        public static BoundingBoxXYZ BoxXyz(Box box)
        {
            return new BoundingBoxXYZ { Min = Xyz(box.Min), Max = Xyz(box.Max) };
        }

        /// <summary>An axis-aligned box of a BoundingBoxXYZ in model coordinates.</summary>
        public static Box GlobalBox(BoundingBoxXYZ bb)
        {
            if (bb == null) return null;
            Transform tf = bb.Transform;
            List<V3> pts = CvCore.Corners(Tup(bb.Min), Tup(bb.Max)).Select(c => Tup(tf.OfPoint(Xyz(c)))).ToList();
            return new Box(new V3(pts.Min(p => p.X), pts.Min(p => p.Y), pts.Min(p => p.Z)),
                           new V3(pts.Max(p => p.X), pts.Max(p => p.Y), pts.Max(p => p.Z)));
        }

        public static double LevelZ(Level level)
        {
            try
            {
                return level.ProjectElevation;
            }
            catch (Exception)
            {
                return level.Elevation;
            }
        }

        public static List<double> LevelHeights(Document doc)
        {
            var output = new List<double>();
            foreach (Level lv in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>())
            {
                try
                {
                    output.Add(LevelZ(lv));
                }
                catch (Exception)
                {
                }
            }
            output.Sort();
            return output;
        }

        /// <summary>The level a slice stands on: the plan's own level, else the highest level at or below z.</summary>
        public static double BaseLevelZ(Document doc, View view, double z)
        {
            try
            {
                var plan = view as ViewPlan;
                if (plan != null && plan.GenLevel != null) return LevelZ(plan.GenLevel);
            }
            catch (Exception)
            {
            }
            return CvCore.LevelAtOrBelow(LevelHeights(doc), z);
        }

        /// <summary>Height of a plan's cut plane, or null.</summary>
        public static double? CutPlaneZ(Document doc, View view)
        {
            try
            {
                var plan = view as ViewPlan;
                if (plan == null) return null;
                PlanViewRange vr = plan.GetViewRange();
                var lvl = doc.GetElement(vr.GetLevelId(PlanViewPlane.CutPlane)) as Level;
                if (lvl == null) return null;
                return LevelZ(lvl) + vr.GetOffset(PlanViewPlane.CutPlane);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static double? NextLevelZ(Document doc, double z)
        {
            List<double> above = LevelHeights(doc).Where(lz => lz > z + CvCore.MmToFt(100)).ToList();
            return above.Count > 0 ? above.Min() : (double?)null;
        }

        public static Box ElementBox(Element element)
        {
            try
            {
                BoundingBoxXYZ bb = element?.get_BoundingBox(null);
                return bb == null ? null : new Box(Tup(bb.Min), Tup(bb.Max));
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static Box AllCloudsBox(Document doc)
        {
            return CvCore.UnionBox(Clouds(doc).Select(CloudBox), 0.0);
        }

        /// <summary>The user's review 3D view, created if missing. Inside a transaction.</summary>
        public static View3D EnsureReview(Document doc)
        {
            string name = CvCore.ReviewViewName(UserName(doc));
            View3D found = View3DNamed(doc, name);
            if (found != null) return found;
            View3D view = View3D.CreateIsometric(doc, ViewFamilyTypeId(doc, ViewFamily.ThreeDimensional));
            view.Name = name;
            return view;
        }

        /// <summary>Only ever used on the tools' own views.</summary>
        public static void StripTemplate(View view)
        {
            try
            {
                view.ViewTemplateId = ElementId.InvalidElementId;
            }
            catch (Exception)
            {
            }
        }

        public static void SetSectionBox(View3D view, Box box)
        {
            if (box == null)
            {
                view.IsSectionBoxActive = false;
                return;
            }
            view.SetSectionBox(BoxXyz(box));
            view.IsSectionBoxActive = true;
        }

        public static bool OpenView(UIDocument uidoc, View view)
        {
            try
            {
                uidoc.ActiveView = view;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ------------------------------------------------------------------ picks

        public sealed class CloudOnly : ISelectionFilter
        {
            public bool AllowElement(Element elem) => elem is PointCloudInstance;
            public bool AllowReference(Reference reference, XYZ position) => true;
        }

        public sealed class NotCloud : ISelectionFilter
        {
            public bool AllowElement(Element elem) => !(elem is PointCloudInstance);
            public bool AllowReference(Reference reference, XYZ position) => true;
        }

        /// <summary>A real scanned point, or null on Escape.</summary>
        public static V3? PickCloudPoint(UIDocument uidoc, string prompt)
        {
            try
            {
                Reference r = uidoc.Selection.PickObject(ObjectType.PointOnElement, new CloudOnly(), prompt);
                return Tup(r.GlobalPoint);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ harvest

        private static PointCloudFilter MultiPlane(IEnumerable<Plane> planes)
        {
            return PointCloudFilterFactory.CreateMultiPlaneFilter(planes.ToList());
        }

        /// <summary>Points of one cloud inside a global box, in model coordinates.</summary>
        public static List<V3> Harvest(string tool, PointCloudInstance cloud, Box box, double spacingFt, int maxPoints)
        {
            Transform tf = cloud.GetTotalTransform();
            Transform inv = tf.Inverse;
            var raw = new List<V3>();
            bool flipped = false;
            foreach (bool flip in new[] { false, true })
            {
                var planes = new List<Plane>();
                foreach (CutPlane p in CvCore.BoxPlanes(box.Min, box.Max))
                {
                    V3 n = flip ? p.Normal * -1.0 : p.Normal;
                    planes.Add(Plane.CreateByNormalAndOrigin(inv.OfVector(Xyz(n)), inv.OfPoint(Xyz(p.Origin))));
                }
                PointCollection pts = cloud.GetPoints(MultiPlane(planes), spacingFt, maxPoints);
                raw = new List<V3>();
                foreach (CloudPoint cp in pts) raw.Add(new V3(cp.X, cp.Y, cp.Z));
                if (raw.Count > 0)
                {
                    flipped = flip;
                    break;
                }
            }
            List<V3> lifted = raw.Select(p => Tup(tf.OfPoint(Xyz(p)))).ToList();
            List<V3> points;
            string space = CvCore.PickSpace(raw, lifted, box.Min, box.Max, out points);
            points = points.Where(p => CvCore.Inside(p, box.Min, box.Max, 0.05)).ToList();
            CvCore.Log(tool, "harvest: " + raw.Count + " raw, " + points.Count + " kept, normals " + (flipped ? "flipped" : "as built") + ", space " + space);
            return points;
        }

        // ------------------------------------------------------------------ selection filters (Cloud Cleaner)
        // A cloud's selection filter is temporary: Revit does not save it with the model. It applies to the cloud in every
        // view. Coordinates are the model's.

        private static PointCloudFilter Filter(IEnumerable<CutPlane> planes)
        {
            return MultiPlane(planes.Select(p => Plane.CreateByNormalAndOrigin(Xyz(p.Normal), Xyz(p.Origin))));
        }

        /// <summary>Show only the cloud's points inside every plane. Inside a transaction.</summary>
        public static void Isolate(PointCloudInstance cloud, IList<CutPlane> planes)
        {
            cloud.SetSelectionFilter(Filter(planes));
            cloud.FilterAction = SelectionFilterAction.Isolate;
        }

        public static void ClearFilter(PointCloudInstance cloud)
        {
            cloud.SetSelectionFilter(null);
            cloud.FilterAction = SelectionFilterAction.None;
        }

        /// <summary>"Isolate" / "None" / ... as Revit reads it back, or null.</summary>
        public static string FilterState(PointCloudInstance cloud)
        {
            try
            {
                bool has = cloud.GetSelectionFilter() != null;
                return has ? cloud.FilterAction.ToString() : "None";
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Ask Revit which side of a plane its filters pass, with the harvest's instance-space conversion. +1 / -1 / null.</summary>
        public static int? ProbeSign(string tool, PointCloudInstance cloud, CutPlane plane, int count)
        {
            Transform tf = cloud.GetTotalTransform();
            Transform inv = tf.Inverse;
            List<V3> lifted;
            try
            {
                PointCollection pts = cloud.GetPoints(
                    MultiPlane(new[] { Plane.CreateByNormalAndOrigin(inv.OfVector(Xyz(plane.Normal)), inv.OfPoint(Xyz(plane.Origin))) }),
                    CvCore.MmToFt(50), count);
                lifted = new List<V3>();
                foreach (CloudPoint cp in pts) lifted.Add(Tup(tf.OfPoint(new XYZ(cp.X, cp.Y, cp.Z))));
            }
            catch (Exception ex)
            {
                CvCore.Log(tool, "sign probe failed: " + ex.Message);
                return null;
            }
            int? sign = CvCore.PlaneSign(lifted, plane);
            CvCore.Log(tool, "sign probe: " + lifted.Count + " points, filter passes the " +
                             (sign == 1 ? "normal" : sign == -1 ? "opposite" : "(unknown)") + " side");
            return sign;
        }
    }
}
