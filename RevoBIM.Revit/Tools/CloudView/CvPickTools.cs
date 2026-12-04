using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace RevoBIM.Tools.CloudView
{
    /// <summary>
    /// Review View: a temporary 3D view for looking at the cloud. Click in any view: opens your own review 3D view (no view
    /// template, clouds on), boxed to the area you were looking at. Click again in the review view: back to the view you came
    /// from. Shift+click clears its colour overrides. Port of pcv_review.py.
    /// </summary>
    public static class CvReview
    {
        public const string Tool = "review";
        private const string Tx = "Cloud Review View";

        /// <summary>Orientation (or null) and box (or null) of the area being looked at.</summary>
        public static Box SourceBox(Document doc, View view, Dictionary<string, string> settings, out ViewOrientation3D orient)
        {
            double pad = CvCore.MmToFt(CvCore.Number(settings, "pad_mm", 300));
            double above = CvCore.MmToFt(CvCore.Number(settings, "above_mm", 4000));
            orient = null;
            var v3 = view as View3D;
            if (v3 != null)
            {
                try
                {
                    if (!v3.IsPerspective) orient = v3.GetOrientation();
                }
                catch (Exception)
                {
                    orient = null;
                }
                try
                {
                    if (v3.IsSectionBoxActive) return CvRevit.GlobalBox(v3.GetSectionBox());
                }
                catch (Exception)
                {
                }
                return null;
            }
            Box crop = null;
            try
            {
                if (view.CropBoxActive) crop = CvRevit.GlobalBox(view.CropBox);
            }
            catch (Exception)
            {
                crop = null;
            }
            var plan = view as ViewPlan;
            if (plan != null)
            {
                try
                {
                    double z = CvRevit.LevelZ(plan.GenLevel);
                    Box xy = crop ?? CvRevit.AllCloudsBox(doc);
                    if (xy != null) return CvCore.LevelBox(xy.Min, xy.Max, z - pad, CvRevit.NextLevelZ(doc, z), above);
                }
                catch (Exception)
                {
                }
            }
            if (crop != null) return CvCore.UnionBox(new[] { crop }, pad);
            return null;
        }

        public static string Run(UIDocument uidoc, bool shift)
        {
            Document doc = uidoc.Document;
            View active = doc.ActiveView;
            Dictionary<string, string> settings = CvCore.LoadSettings(Tool);
            string name = CvCore.ReviewViewName(CvRevit.UserName(doc));
            View3D existing = CvRevit.View3DNamed(doc, name);

            if (existing != null && CvRevit.IdValue(existing.Id) == CvRevit.IdValue(active.Id))
            {
                View back = null;
                try
                {
                    long prev;
                    if (long.TryParse(CvCore.Get(settings, "previous", "-1"), NumberStyles.Integer, CultureInfo.InvariantCulture, out prev))
                        back = doc.GetElement(CvRevit.MakeId(prev)) as View;
                }
                catch (Exception)
                {
                    back = null;
                }
                if (back != null && !back.IsTemplate)
                {
                    CvCore.Log(Tool, "back to '" + CvRevit.SafeName(back) + "'");
                    CvRevit.OpenView(uidoc, back);
                    return "back";
                }
                CvRevit.Info(Tool, "This is your review view; the view you came from is no longer there.");
                return "no previous";
            }

            ViewOrientation3D orient;
            Box box = SourceBox(doc, active, settings, out orient);
            View3D made = null;
            string why;
            bool ok = CvRevit.Transact(doc, Tx, () =>
            {
                View3D view = CvRevit.EnsureReview(doc);
                CvRevit.StripTemplate(view);
                CvRevit.ShowCloudsIn(doc, view);
                if (orient != null)
                {
                    try
                    {
                        view.SetOrientation(orient);
                    }
                    catch (Exception)
                    {
                    }
                }
                CvRevit.SetSectionBox(view, box);
                if (shift)
                {
                    // Shift+click: clear the review view's colour overrides
                    foreach (var c in CvRevit.Clouds(doc))
                    {
                        try
                        {
                            CvRevit.SetMode(view, c, "NoOverride", null);
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                made = view;
            }, out why);
            CvCore.Log(Tool, "from '" + CvRevit.SafeName(active) + "' (" + active.ViewType + "): box=" + (box == null ? "none" : box.ToString()) +
                             ", shift=" + shift + " ok=" + ok + " " + why);
            if (!ok)
            {
                CvRevit.Info(Tool, "Could not prepare the review view.\n\n" + why);
                return "failed";
            }
            settings["previous"] = CvRevit.IdValue(active.Id).ToString(CultureInfo.InvariantCulture);
            CvCore.SaveSettings(Tool, settings);
            CvRevit.OpenView(uidoc, made);
            return "done";
        }

        /// <summary>Review View's second click goes back to this view (Clip Cloud and 3D Selection set it too).</summary>
        public static void RememberPrevious(View active)
        {
            Dictionary<string, string> rs = CvCore.LoadSettings(Tool);
            rs["previous"] = CvRevit.IdValue(active.Id).ToString(CultureInfo.InvariantCulture);
            CvCore.SaveSettings(Tool, rs);
        }
    }

    /// <summary>
    /// Colour Cycle: step the active view's point clouds through RGB -&gt; Elevation -&gt; Intensity -&gt; Normals -&gt; Single colour.
    /// Shift+click puts them back to RGB. A view whose template controls point cloud display is named, never changed.
    /// Port of pcv_colour.py.
    /// </summary>
    public static class CvColour
    {
        public const string Tool = "colour";
        private const string Tx = "Cloud Colour Mode";

        public static string Run(UIDocument uidoc, bool shift)
        {
            Document doc = uidoc.Document;
            View view = doc.ActiveView;
            string vname = CvRevit.SafeName(view);
            if (!CvRevit.CanShow(view))
            {
                CvRevit.Info(Tool, "'" + vname + "' cannot show point clouds. Open a plan, section, elevation or 3D view.");
                return "skipped";
            }
            var clouds = CvRevit.Clouds(doc);
            if (clouds.Count == 0)
            {
                CvRevit.Info(Tool, "This model has no point clouds.");
                return "nothing";
            }
            Dictionary<string, string> settings = CvCore.LoadSettings(Tool);
            List<string> modes = CvCore.EnabledModes(CvCore.Get(settings, "modes"));
            string current = CvRevit.ReadMode(view, clouds[0]);
            string target = shift ? "NoOverride" : CvCore.NextMode(current, modes);
            int[][] colours = CvCore.ModeColours(target, settings);

            string why;
            bool ok = CvRevit.Transact(doc, Tx, () =>
            {
                foreach (var c in clouds) CvRevit.SetMode(view, c, target, colours);
            }, out why);
            int done = clouds.Count(c => CvRevit.ReadMode(view, c) == target);
            CvCore.Log(Tool, "'" + vname + "': " + (current ?? "?") + " -> " + target + ", shift=" + shift + ", ok=" + ok + ", " + done + "/" + clouds.Count +
                             " read back " + why);
            if (ok && done == clouds.Count)
            {
                try
                {
                    uidoc.RefreshActiveView();
                }
                catch (Exception)
                {
                }
                return "done " + target;
            }
            CvRevit.Info(Tool, "Could not set " + CvCore.ModeLabel(target) + " in '" + vname + "'.\n\n" +
                               (!ok ? why : CvRevit.TemplateBlocksMessage(doc, view)));
            return "failed " + target;
        }
    }

    /// <summary>
    /// Clip Cloud: show the cloud only round what you are working on. Elements selected: a section box round them. Nothing
    /// selected: pick a room, space or element. Escape at that pick in a plan: the plan's level up to the level above. The box
    /// goes on the active 3D view, or on your Review View (which opens) when the active view is not 3D. Shift+click removes the
    /// box. Port of pcv_clip.py.
    /// </summary>
    public static class CvClip
    {
        public const string Tool = "clip";
        private const string Tx = "Clip Cloud";

        private static Element PickElement(UIDocument uidoc)
        {
            try
            {
                Reference r = uidoc.Selection.PickObject(ObjectType.Element, new CvRevit.NotCloud(),
                    "Clip Cloud: pick a room, space or element (Esc: this plan's level range)");
                return uidoc.Document.GetElement(r.ElementId);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return null;
            }
        }

        /// <summary>What was used (null when nothing) and the box (null when none).</summary>
        public static Box TargetBox(UIDocument uidoc, Dictionary<string, string> settings, out string what)
        {
            Document doc = uidoc.Document;
            View view = doc.ActiveView;
            double pad = CvCore.MmToFt(CvCore.Number(settings, "pad_mm", 300));
            double above = CvCore.MmToFt(CvCore.Number(settings, "above_mm", 4000));
            List<ElementId> ids = uidoc.Selection.GetElementIds().ToList();
            if (ids.Count > 0)
            {
                what = "selection of " + ids.Count;
                return CvCore.UnionBox(ids.Select(i => CvRevit.ElementBox(doc.GetElement(i))), pad);
            }
            Element picked = PickElement(uidoc);
            if (picked != null)
            {
                what = "'" + CvRevit.SafeName(picked) + "'";
                return CvCore.UnionBox(new[] { CvRevit.ElementBox(picked) }, pad);
            }
            var plan = view as ViewPlan;
            if (plan != null && plan.GenLevel != null)
            {
                double z = CvRevit.LevelZ(plan.GenLevel);
                Box xy = null;
                try
                {
                    if (plan.CropBoxActive) xy = CvRevit.GlobalBox(plan.CropBox);
                }
                catch (Exception)
                {
                    xy = null;
                }
                xy = xy ?? CvRevit.AllCloudsBox(doc);
                if (xy != null)
                {
                    what = "level '" + CvRevit.SafeName(plan.GenLevel) + "'";
                    return CvCore.LevelBox(xy.Min, xy.Max, z, CvRevit.NextLevelZ(doc, z), above);
                }
            }
            what = null;
            return null;
        }

        public static string Run(UIDocument uidoc, bool shift)
        {
            Document doc = uidoc.Document;
            View active = doc.ActiveView;
            Dictionary<string, string> settings = CvCore.LoadSettings(Tool);
            string why;
            if (shift)
            {
                // Shift+click: take the box off again
                var a3 = active as View3D;
                if (a3 != null)
                {
                    bool off = CvRevit.Transact(doc, Tx, () => CvRevit.SetSectionBox(a3, null), out why);
                    CvCore.Log(Tool, "box off in '" + CvRevit.SafeName(active) + "': " + off + " " + why);
                    return off ? "cleared" : "failed";
                }
                CvCore.Log(Tool, "shift+click in '" + CvRevit.SafeName(active) + "' (not 3D): nothing to clear");
                return "skipped";
            }

            string what;
            Box box = TargetBox(uidoc, settings, out what);
            if (box == null)
            {
                if (what == null)
                {
                    CvCore.Log(Tool, "nothing picked in '" + CvRevit.SafeName(active) + "'");
                    return "cancelled";
                }
                CvRevit.Info(Tool, what + " has no size Revit can read.");
                return "no box";
            }

            var active3 = active as View3D;
            bool useActive = active3 != null && !active3.IsPerspective;
            View3D made = null;
            bool ok = CvRevit.Transact(doc, Tx, () =>
            {
                View3D view = useActive ? active3 : CvRevit.EnsureReview(doc);
                if (!useActive)
                {
                    CvRevit.StripTemplate(view);
                    CvRevit.ShowCloudsIn(doc, view);
                }
                CvRevit.SetSectionBox(view, box);
                made = view;
            }, out why);
            CvCore.Log(Tool, what + " -> " + (useActive ? "active 3D" : "review view") + ", box " + box + ", ok=" + ok + " " + why);
            if (!ok)
            {
                CvRevit.Info(Tool, "Could not set the section box.\n\n" + why);
                return "failed";
            }
            if (!useActive)
            {
                CvReview.RememberPrevious(active);
                CvRevit.OpenView(uidoc, made);
            }
            else
            {
                try
                {
                    uidoc.RefreshActiveView();
                }
                catch (Exception)
                {
                }
            }
            return "done " + what;
        }
    }

    /// <summary>
    /// Cloud Slice: two clicks on the cloud make a thin slice view. Click: a vertical section along the line, squared to the
    /// plan, in the section view type chosen in Cloud View Settings, from below the level the clicks stand on to above the level
    /// over it. Shift+click: a horizontal slab (3D view, looking down) between two diagonal clicks, at a plan's cut plane.
    /// The new view gets the slice colour mode and opens. Port of pcv_slice.py.
    /// </summary>
    public static class CvSlice
    {
        public const string Tool = "slice";
        private const string Tx = "Cloud Slice";

        public static string Run(UIDocument uidoc, bool shift)
        {
            Document doc = uidoc.Document;
            Dictionary<string, string> settings = CvCore.LoadSettings(Tool);
            double thick = CvCore.MmToFt(CvCore.Number(settings, "thickness_mm", 300));
            double below = CvCore.MmToFt(CvCore.Number(settings, "below_mm", 300));
            double above = CvCore.MmToFt(CvCore.Number(settings, "above_mm", 300));
            double noAbove = CvCore.MmToFt(CvCore.Number(settings, "no_level_above_mm", 4000));
            string mode = CvCore.Get(settings, "mode", "Intensity");
            if (!CvCore.ColourModes.Contains(mode)) mode = "Intensity";

            string first = shift ? "first corner of the slab" : "start of the slice line";
            V3? c1 = CvRevit.PickCloudPoint(uidoc, "Cloud Slice: click the " + first + " on the point cloud (Esc to stop)");
            if (c1 == null) return "cancelled";
            string second = shift ? "opposite corner" : "end of the slice line";
            V3? c2 = CvRevit.PickCloudPoint(uidoc, "Cloud Slice: click the " + second + " (Esc to stop)");
            if (c2 == null) return "cancelled";
            V3 p1 = c1.Value, p2 = c2.Value;

            View active = doc.ActiveView;
            if (!shift && CvCore.Get(settings, "orthogonal", "on") == "on")
            {
                V3 right;
                try
                {
                    right = CvRevit.Tup(active.RightDirection);
                }
                catch (Exception)
                {
                    right = new V3(1, 0, 0);
                }
                p2 = CvCore.SnapOrtho(p1, p2, right);
            }
            List<KeyValuePair<string, ElementId>> types = CvRevit.ViewTypes(doc, ViewFamily.Section);
            string wanted = CvCore.Get(settings, "section_type");
            int pick = CvCore.PickType(types.Select(t => t.Key).ToList(), wanted);
            if (!shift && pick < 0)
            {
                CvRevit.Info(Tool, "This model has no section view types.");
                return "no type";
            }
            KeyValuePair<string, ElementId>? sectionType = pick >= 0 ? types[pick] : (KeyValuePair<string, ElementId>?)null;
            bool keepTemplate = CvCore.Get(settings, "keep_type_template", "on") == "on";
            double baseZ = CvRevit.BaseLevelZ(doc, active, Math.Min(p1.Z, p2.Z));
            double[] z = CvCore.SliceHeights(baseZ, CvRevit.NextLevelZ(doc, baseZ), below, above, noAbove);

            Box slab = null;
            V3 origin = default(V3), bx = default(V3), by = default(V3), bz = default(V3), lo = default(V3), hi = default(V3);
            try
            {
                if (shift) slab = CvCore.SlabBox(p1, p2, thick, CvRevit.CutPlaneZ(doc, active));
                else CvCore.SliceFrame(p1, p2, thick, z[0], z[1], out origin, out bx, out by, out bz, out lo, out hi);
            }
            catch (CvUserError ex)
            {
                CvRevit.Info(Tool, ex.Message);
                return "too close";
            }

            View made = null;
            List<string> existing = CvRevit.ViewsNamed(doc).Keys.ToList();
            string why;
            bool ok = CvRevit.Transact(doc, Tx, () =>
            {
                View view;
                if (shift)
                {
                    View3D v3 = View3D.CreateIsometric(doc, CvRevit.ViewFamilyTypeId(doc, ViewFamily.ThreeDimensional));
                    v3.Name = CvCore.NextName("Cloud Slab", existing);
                    var centre = new V3((slab.Min.X + slab.Max.X) / 2.0, (slab.Min.Y + slab.Max.Y) / 2.0, slab.Max.Z + CvCore.MmToFt(10000));
                    v3.SetOrientation(new ViewOrientation3D(CvRevit.Xyz(centre), XYZ.BasisY, XYZ.BasisZ.Negate()));
                    CvRevit.SetSectionBox(v3, slab);
                    view = v3;
                }
                else
                {
                    Transform tf = Transform.Identity;
                    tf.Origin = CvRevit.Xyz(origin);
                    tf.BasisX = CvRevit.Xyz(bx);
                    tf.BasisY = CvRevit.Xyz(by);
                    tf.BasisZ = CvRevit.Xyz(bz);
                    var bb = new BoundingBoxXYZ { Transform = tf, Min = CvRevit.Xyz(lo), Max = CvRevit.Xyz(hi) };
                    view = ViewSection.CreateSection(doc, sectionType.Value.Value, bb);
                    view.Name = CvCore.NextName("Cloud Slice", existing);
                }
                if (shift || !keepTemplate) CvRevit.StripTemplate(view);
                try
                {
                    CvRevit.ShowCloudsIn(doc, view);
                }
                catch (Exception ex)
                {
                    // the type's template may control it
                    CvCore.Log(Tool, "clouds not switched on in the new view: " + ex.Message);
                }
                doc.Regenerate();
                int[][] colours = CvCore.ModeColours(mode, CvCore.LoadSettings("colour"));
                foreach (var c in CvRevit.Clouds(doc))
                {
                    try
                    {
                        CvRevit.SetMode(view, c, mode, colours);
                    }
                    catch (Exception)
                    {
                    }
                }
                made = view;
            }, out why);
            CvCore.Log(Tool, (shift ? "slab" : "section") + " from " + p1.Mm() + " to " + p2.Mm() + ", type '" +
                             (sectionType == null ? "-" : sectionType.Value.Key) + "' (asked '" + wanted + "'), keep template " + keepTemplate +
                             ", base level " + CvCore.FtToMm(baseZ).ToString("0", CultureInfo.InvariantCulture) + " mm, heights " +
                             CvCore.FtToMm(z[0]).ToString("0", CultureInfo.InvariantCulture) + " to " +
                             CvCore.FtToMm(z[1]).ToString("0", CultureInfo.InvariantCulture) + " mm, mode " + mode + ": ok=" + ok + " " + why);
            if (!ok)
            {
                CvRevit.Info(Tool, "Could not make the slice view.\n\n" + why);
                return "failed";
            }
            CvRevit.OpenView(uidoc, made);
            return "done " + CvRevit.SafeName(made);
        }
    }

    /// <summary>
    /// Point Cloud 3D Selection: pick dots on the cloud, Finish, and see them in 3D in your own reused view
    /// 'RevoBIM Cloud Selection - &lt;user&gt;' (no template, clouds on) boxed round them. From a plan the box runs level to level;
    /// from a section or elevation it is stretched along the view direction. Port of pcv_select3d.py.
    /// </summary>
    public static class CvSelect3D
    {
        public const string Tool = "select3d";
        private const string Tx = "Point Cloud 3D Selection";

        /// <summary>Cloud points picked until Finish; null on Cancel / Escape.</summary>
        private static List<V3> PickPoints(UIDocument uidoc)
        {
            try
            {
                IList<Reference> refs = uidoc.Selection.PickObjects(ObjectType.PointOnElement, new CvRevit.CloudOnly(),
                    "Point Cloud 3D Selection: click points on the cloud, then Finish");
                return refs.Select(r => CvRevit.Tup(r.GlobalPoint)).ToList();
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return null;
            }
        }

        private static Box BoxFor(Document doc, View view, List<V3> points, Dictionary<string, string> settings, out string kind)
        {
            double pad = CvCore.MmToFt(CvCore.Number(settings, "pad_mm", 300));
            if (view is View3D)
            {
                kind = "3D";
                return CvCore.SelectionBox(points, pad);
            }
            if (view is ViewPlan)
            {
                double baseZ = CvRevit.BaseLevelZ(doc, view, points.Min(p => p.Z));
                double[] z = CvCore.SliceHeights(baseZ, CvRevit.NextLevelZ(doc, baseZ),
                    CvCore.MmToFt(CvCore.Number(settings, "below_mm", 300)),
                    CvCore.MmToFt(CvCore.Number(settings, "above_mm", 300)),
                    CvCore.MmToFt(CvCore.Number(settings, "no_level_above_mm", 4000)));
                kind = "plan";
                return CvCore.SelectionBox(points, pad, null, 0.0, z);
            }
            double depth = CvCore.MmToFt(CvCore.Number(settings, "depth_mm", 1500));
            kind = "section";
            return CvCore.SelectionBox(points, pad, CvRevit.Tup(view.ViewDirection), depth);
        }

        public static string Run(UIDocument uidoc, bool shift)
        {
            Document doc = uidoc.Document;
            View active = doc.ActiveView;
            if (!CvRevit.CanShow(active))
            {
                CvRevit.Info(Tool, "Open a view that shows the point cloud (plan, section, elevation or 3D) first.");
                return "skipped";
            }
            List<V3> points = PickPoints(uidoc);
            if (points == null || points.Count == 0) return "cancelled";
            Dictionary<string, string> settings = CvCore.LoadSettings(Tool);
            string kind;
            Box box = BoxFor(doc, active, points, settings, out kind);
            ViewOrientation3D orient = null;
            try
            {
                var a3 = active as View3D;
                if (a3 != null && !a3.IsPerspective) orient = a3.GetOrientation();
            }
            catch (Exception)
            {
                orient = null;
            }
            string name = CvCore.SelectViewName(CvRevit.UserName(doc));
            View3D made = null;
            string why;
            bool ok = CvRevit.Transact(doc, Tx, () =>
            {
                View3D view = CvRevit.View3DNamed(doc, name);
                if (view == null)
                {
                    view = View3D.CreateIsometric(doc, CvRevit.ViewFamilyTypeId(doc, ViewFamily.ThreeDimensional));
                    view.Name = name;
                }
                CvRevit.StripTemplate(view);
                CvRevit.ShowCloudsIn(doc, view);
                if (orient != null)
                {
                    try
                    {
                        view.SetOrientation(orient);
                    }
                    catch (Exception)
                    {
                    }
                }
                CvRevit.SetSectionBox(view, box);
                made = view;
            }, out why);
            CvCore.Log(Tool, points.Count + " point(s) picked in '" + CvRevit.SafeName(active) + "' (" + kind + "): box " + box + ", ok=" + ok + " " + why);
            if (!ok)
            {
                CvRevit.Info(Tool, "Could not prepare the 3D view.\n\n" + why);
                return "failed";
            }
            CvReview.RememberPrevious(active);   // Review View's "back" works from here too
            CvRevit.OpenView(uidoc, made);
            return "done " + kind + ", " + points.Count + " points";
        }
    }
}
