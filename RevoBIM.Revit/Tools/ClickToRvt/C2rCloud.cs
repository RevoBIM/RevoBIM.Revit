using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.PointClouds;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace RevoBIM.Tools.ClickToRvt
{
    /// <summary>
    /// Click to RVT Element - boxing a group of scan points and reading them. The selection is a rectangle dragged on the
    /// screen (Selection.PickBox); it becomes the region behind that rectangle, as deep as the view shows and no deeper than
    /// the clouds. GetPoints takes its filter in model coordinates and answers in the cloud's own; how a cloud answers is
    /// worked out from its first answer (C2rCore.Calibrate). Port of c2r_cloud.py.
    /// </summary>
    public static class C2rCloud
    {
        private const double MM = C2rCore.MmPerFt;
        public const string Prompt = "Click to RVT Element: drag a box round the scan points (Esc to stop)";

        private static string F(string fmt, params object[] args) => string.Format(CultureInfo.InvariantCulture, fmt, args);

        private static Vec Ft(XYZ v) => new Vec(v.X, v.Y, v.Z);
        private static Vec Mm(XYZ v) => new Vec(v.X * MM, v.Y * MM, v.Z * MM);

        public static List<PointCloudInstance> CloudsIn(Document doc)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(PointCloudInstance)).Cast<PointCloudInstance>().ToList();
        }

        public static List<PointCloudInstance> VisibleClouds(Document doc, View view)
        {
            var output = new List<PointCloudInstance>();
            foreach (PointCloudInstance inst in CloudsIn(doc))
            {
                try
                {
                    if (inst.IsHidden(view)) continue;
                }
                catch (Exception)
                {
                }
                output.Add(inst);
            }
            return output;
        }

        public static string CloudName(PointCloudInstance inst)
        {
            try
            {
                return inst.Name;
            }
            catch (Exception)
            {
                return "point cloud";
            }
        }

        // =====================================================================
        // the view
        // =====================================================================

        public static string ViewKind(View view)
        {
            var v3 = view as View3D;
            if (v3 != null) return v3.IsPerspective ? "perspective" : "3d";
            if (view is ViewPlan) return "plan";
            if (view is ViewSection) return "section";
            throw new CloudError("Open a plan, section, elevation or 3D view that shows the cloud");
        }

        /// <summary>Right, up and into-the-screen as unit vectors.</summary>
        public static ViewInfo ViewFrame(View view)
        {
            return new ViewInfo { Right = Ft(view.RightDirection).Unit(), Up = Ft(view.UpDirection).Unit(), Dir = Ft(view.ViewDirection).Unit() * -1.0 };
        }

        /// <summary>A perspective view's camera: the eye and its right, up and forward directions.</summary>
        public static ViewInfo CameraFrame(View3D view)
        {
            ViewOrientation3D o = view.GetOrientation();
            Vec fwd = Ft(o.ForwardDirection).Unit();
            Vec up = Ft(o.UpDirection).Unit();
            Vec right = fwd.Cross(up).Unit();
            return new ViewInfo { Right = right, Up = right.Cross(fwd), Dir = fwd, Eye = Mm(o.EyePosition), Perspective = true };
        }

        private static IEnumerable<Vec> BoxCornersMm(BoundingBoxXYZ bb)
        {
            foreach (double x in new[] { bb.Min.X, bb.Max.X })
            foreach (double y in new[] { bb.Min.Y, bb.Max.Y })
            foreach (double z in new[] { bb.Min.Z, bb.Max.Z })
                yield return new Vec(x * MM, y * MM, z * MM);
        }

        /// <summary>How near and how far the clouds are from the eye along its line of sight, mm.</summary>
        public static double[] EyeDepths(IList<PointCloudInstance> clouds, ViewInfo frame)
        {
            Vec eye = frame.Eye.Value, d = frame.Dir;
            double? lo = null, hi = null;
            foreach (PointCloudInstance inst in clouds)
            {
                BoundingBoxXYZ bb = null;
                try
                {
                    bb = inst.get_BoundingBox(null);
                }
                catch (Exception)
                {
                }
                if (bb == null) continue;
                foreach (Vec c in BoxCornersMm(bb))
                {
                    double v = (c - eye).Dot(d);
                    if (lo == null || v < lo) lo = v;
                    if (hi == null || v > hi) hi = v;
                }
            }
            if (lo == null) return new[] { 10.0, 2.0e5 };
            if (hi <= 10.0) throw new CloudError("The point cloud is behind the camera in this view");
            return new[] { Math.Max(10.0, lo.Value - 100.0), hi.Value + 100.0 };
        }

        /// <summary>What Revit says the window shows - for reading a box that missed.</summary>
        private static void LogScreen(UIDocument uidoc, View view, Action<string> log)
        {
            try
            {
                foreach (UIView uv in uidoc.GetOpenUIViews())
                {
                    if (uv.ViewId != view.Id) continue;
                    IList<XYZ> zc = uv.GetZoomCorners();
                    Vec a = Mm(zc[0]), b = Mm(zc[1]);
                    log(F("selection: window corners ({0:0}, {1:0}, {2:0}) and ({3:0}, {4:0}, {5:0})", a.X, a.Y, a.Z, b.X, b.Y, b.Z));
                }
            }
            catch (Exception ex)
            {
                log("selection: window corners not read (" + ex.Message + ")");
            }
        }

        /// <summary>Inward planes of a BoundingBoxXYZ along the given axes, model mm.</summary>
        private static List<NPlane> BoxPlanes(BoundingBoxXYZ bb, int[] axes)
        {
            Transform tr = bb.Transform;
            Vec[] basis = { Ft(tr.BasisX), Ft(tr.BasisY), Ft(tr.BasisZ) };
            Vec pmin = Mm(tr.OfPoint(bb.Min)), pmax = Mm(tr.OfPoint(bb.Max));
            var output = new List<NPlane>();
            foreach (int k in axes)
            {
                Vec n = basis[k].Unit();
                output.Add(new NPlane(n, pmin));
                output.Add(new NPlane(n * -1.0, pmax));
            }
            return output;
        }

        /// <summary>(zlo, zhi) mm a plan shows, null for an open end. cut: from the cut plane to the view depth; top: the whole view range.</summary>
        public static double?[] PlanRange(Document doc, ViewPlan view, string mode)
        {
            PlanViewRange vr = view.GetViewRange();
            Func<PlanViewPlane, double?> elev = plane =>
            {
                var level = doc.GetElement(vr.GetLevelId(plane)) as Level;
                if (level == null) return null;   // Unlimited, or a level above / below that is not there
                return (level.ProjectElevation + vr.GetOffset(plane)) * MM;
            };
            double? top = elev(PlanViewPlane.TopClipPlane), cut = elev(PlanViewPlane.CutPlane);
            double? bottom = elev(PlanViewPlane.BottomClipPlane), depth = elev(PlanViewPlane.ViewDepthPlane);
            double? zlo, zhi;
            if (view.ViewType.ToString().Contains("Ceiling"))
            {
                zlo = mode == "cut" ? cut : bottom;
                zhi = (top == null || depth == null) ? (double?)null : Math.Max(top.Value, depth.Value);
            }
            else
            {
                zhi = mode == "cut" ? cut : top;
                zlo = (bottom == null || depth == null) ? (double?)null : Math.Min(bottom.Value, depth.Value);
            }
            return new[] { zlo, zhi };
        }

        /// <summary>Planes that cut the selection down to what the view shows.</summary>
        public static List<NPlane> ViewLimits(Document doc, View view, string kind, C2rSettings st, Action<string> log)
        {
            var extra = new List<NPlane>();
            try
            {
                if (kind == "3d")
                {
                    var v3 = (View3D)view;
                    if (v3.IsSectionBoxActive)
                    {
                        extra.AddRange(BoxPlanes(v3.GetSectionBox(), new[] { 0, 1, 2 }));
                        log("selection: kept inside the 3D section box");
                    }
                }
                else if (kind == "section")
                {
                    List<NPlane> fn = BoxPlanes(view.CropBox, new[] { 2 });
                    NPlane far = fn[0], near = fn[1];
                    extra.Add(near);
                    bool clip = true;
                    try
                    {
                        Parameter p = view.get_Parameter(BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING);
                        clip = p == null || p.AsInteger() != 0;
                    }
                    catch (Exception)
                    {
                    }
                    if (clip) extra.Add(far);
                    log("selection: from the section line " + (clip ? "to the far clip" : "onward (no far clip)"));
                }
                else if (kind == "plan" && st["plan_depth"] != "all")
                {
                    double?[] r = PlanRange(doc, (ViewPlan)view, st["plan_depth"]);
                    if (r[0] != null) extra.Add(new NPlane(new Vec(0, 0, 1), new Vec(0, 0, r[0].Value)));
                    if (r[1] != null) extra.Add(new NPlane(new Vec(0, 0, -1), new Vec(0, 0, r[1].Value)));
                    log("selection: plan view range z " + (r[0] != null ? F("{0:0}", r[0].Value) : "open") + " to " + (r[1] != null ? F("{0:0}", r[1].Value) : "open") + " mm");
                }
                if ((kind == "plan" || kind == "section") && view.CropBoxActive) extra.AddRange(BoxPlanes(view.CropBox, new[] { 0, 1 }));
            }
            catch (Exception ex)
            {
                log("selection: the view limits could not be read (" + ex.Message + ") - the whole depth of the cloud is used");
            }
            try
            {
                // points hidden by Cloud Manager or Cloud Cleaner are not part of what was boxed
                List<RevoBIM.Tools.CloudView.CutPlane> cuts = RevoBIM.Tools.CloudView.CvCut.Active(doc);
                foreach (RevoBIM.Tools.CloudView.CutPlane c in cuts)
                    extra.Add(new NPlane(new Vec(c.Normal.X, c.Normal.Y, c.Normal.Z), new Vec(c.Origin.X * MM, c.Origin.Y * MM, c.Origin.Z * MM)));
                if (cuts.Count > 0) log("selection: kept to the zone showing, " + cuts.Count + " cut planes");
            }
            catch (Exception ex)
            {
                log("selection: the cloud cuts could not be read (" + ex.Message + ")");
            }
            return extra;
        }

        /// <summary>How far the clouds reach along the line of sight, mm.</summary>
        public static double[] DepthRange(IList<PointCloudInstance> clouds, ViewInfo frame)
        {
            Vec d = frame.Dir;
            double? lo = null, hi = null;
            foreach (PointCloudInstance inst in clouds)
            {
                BoundingBoxXYZ bb = null;
                try
                {
                    bb = inst.get_BoundingBox(null);
                }
                catch (Exception)
                {
                }
                if (bb == null) continue;
                foreach (Vec c in BoxCornersMm(bb))
                {
                    double v = c.Dot(d);
                    if (lo == null || v < lo) lo = v;
                    if (hi == null || v > hi) hi = v;
                }
            }
            if (lo == null) return new[] { -1.0e5, 1.0e5 };
            return new[] { lo.Value - 100.0, hi.Value + 100.0 };
        }

        /// <summary>Ask for a box on the screen; returns the region and the view frame. kind is ViewKind(view).</summary>
        public static Tuple<Region, ViewInfo> PickFence(UIDocument uidoc, Document doc, View view, string kind, IList<PointCloudInstance> clouds, C2rSettings st, Action<string> log)
        {
            bool perspective = kind == "perspective";
            ViewInfo frame = perspective ? CameraFrame((View3D)view) : ViewFrame(view);
            PickedBox picked = uidoc.Selection.PickBox(PickBoxStyle.Enclosing, Prompt);
            Vec a = Mm(picked.Min), b = Mm(picked.Max);
            if (perspective)
            {
                Vec eye = frame.Eye.Value;
                log(F("selection: perspective view - eye ({0:0}, {1:0}, {2:0}), looking along ({3:0.000}, {4:0.000}, {5:0.000}), up ({6:0.000}, {7:0.000}, {8:0.000}), box corners ({9:0}, {10:0}, {11:0}) and ({12:0}, {13:0}, {14:0})",
                    eye.X, eye.Y, eye.Z, frame.Dir.X, frame.Dir.Y, frame.Dir.Z, frame.Up.X, frame.Up.Y, frame.Up.Z, a.X, a.Y, a.Z, b.X, b.Y, b.Z));
                LogScreen(uidoc, view, log);
                double[] nf = EyeDepths(clouds, frame);
                List<NPlane> limits = ViewLimits(doc, view, "3d", st, log);
                Region region = C2rCore.FrustumRegion(eye, a, b, frame.Right, frame.Up, frame.Dir, nf[0], nf[1], limits);
                double x0 = region.Tan[0], x1 = region.Tan[1], y0 = region.Tan[2], y1 = region.Tan[3];
                if ((x1 - x0) < 0.003 || (y1 - y0) < 0.003) throw new CloudError("That was a click - press and drag a box round the dots");
                ViewInfo f2 = frame.Copy();
                f2.Dir = C2rCore.SightLine(region, frame);
                log(F("selection: box {0:0.0} x {1:0.0} degrees wide from the eye, {2:0} to {3:0} mm away, {4} view limits",
                    (Math.Atan(x1) - Math.Atan(x0)) * 180.0 / Math.PI, (Math.Atan(y1) - Math.Atan(y0)) * 180.0 / Math.PI, nf[0], nf[1], limits.Count));
                return Tuple.Create(region, f2);
            }
            double w = Math.Abs((b - a).Dot(frame.Right)), h = Math.Abs((b - a).Dot(frame.Up));
            if (w < 20.0 || h < 20.0) throw new CloudError("That was a click - press and drag a box round the dots");
            double[] d01 = DepthRange(clouds, frame);
            List<NPlane> extra = ViewLimits(doc, view, kind, st, log);
            Region reg = C2rCore.FenceRegion(a, b, frame.Right, frame.Up, frame.Dir, d01[0], d01[1], extra);
            log(F("selection: {0:0} x {1:0} mm box in a {2} view, corners ({3:0}, {4:0}, {5:0}) and ({6:0}, {7:0}, {8:0}), looking along ({9:0.00}, {10:0.00}, {11:0.00}), {12} view limits",
                w, h, kind, a.X, a.Y, a.Z, b.X, b.Y, b.Z, frame.Dir.X, frame.Dir.Y, frame.Dir.Z, extra.Count));
            return Tuple.Create(reg, frame);
        }

        // =====================================================================
        // reading points
        // =====================================================================

        /// <summary>harvest(region, spacing) over one point cloud instance. The decisions are in CloudReader; this only talks to Revit.</summary>
        public sealed class Harvester : CloudReader
        {
            private readonly PointCloudInstance inst;

            public Harvester(Document doc, PointCloudInstance inst, int maxPoints, Action<string> log)
            {
                this.inst = inst;
                Transform tr = inst.GetTotalTransform();
                Vec[] t = { Ft(tr.Origin), Ft(tr.BasisX), Ft(tr.BasisY), Ft(tr.BasisZ) };
                double scale = double.NaN;
                try
                {
                    var type = doc.GetElement(inst.GetTypeId()) as PointCloudType;
                    if (type != null) scale = type.Scale;
                }
                catch (Exception)
                {
                }
                Vec? lo = null, hi = null;
                try
                {
                    BoundingBoxXYZ bb = inst.get_BoundingBox(null);
                    if (bb != null)
                    {
                        lo = Mm(bb.Min);
                        hi = Mm(bb.Max);
                    }
                }
                catch (Exception)
                {
                }
                string key;
                try
                {
                    key = inst.UniqueId;
                }
                catch (Exception)
                {
                    key = "cloud";
                }
                Setup(key, CloudName(inst), t, scale, lo, hi, maxPoints, log);
            }

            protected override List<Vec> Query(Region region, double spacingMm, string variant)
            {
                var lst = new List<Plane>();
                foreach (NPlane p in C2rCore.PosePlanes(C2rCore.BoxPlanes(region), variant, T))
                    lst.Add(Plane.CreateByNormalAndOrigin(new XYZ(p.N.X, p.N.Y, p.N.Z), new XYZ(p.O.X / MM, p.O.Y / MM, p.O.Z / MM)));
                PointCollection got = inst.GetPoints(PointCloudFilterFactory.CreateMultiPlaneFilter(lst), Math.Max(1.0, spacingMm) / MM, MaxPoints);
                var raw = new List<Vec>();
                if (got != null)
                    foreach (CloudPoint cp in got)
                        raw.Add(new Vec(cp.X, cp.Y, cp.Z));
                return raw;
            }
        }

        /// <summary>Every visible cloud as one.</summary>
        public sealed class MultiHarvester
        {
            private readonly Action<string> log;
            public readonly List<CloudReader> Each;

            public MultiHarvester(Document doc, IList<PointCloudInstance> clouds, int maxPoints, Action<string> log)
            {
                this.log = log;
                Each = clouds.Select(inst => (CloudReader)new Harvester(doc, inst, maxPoints, log)).ToList();
            }

            public List<Vec> Harvest(Region region, double spacingMm)
            {
                var output = new List<Vec>();
                foreach (CloudReader h in Each) output.AddRange(h.Harvest(region, spacingMm));
                return output;
            }

            public int Calls => Each.Sum(h => h.Calls);

            public Tuple<List<Vec>, double> Fence(Region region, double spacingMm)
            {
                return C2rCore.ReadFence(Each, region, spacingMm, log);
            }
        }
    }
}
