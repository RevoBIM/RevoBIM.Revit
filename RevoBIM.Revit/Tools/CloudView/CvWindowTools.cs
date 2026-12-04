using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.CloudView
{
    /// <summary>One row of the Scan Navigator table.</summary>
    public sealed class ScanRow
    {
        public string Key { get; set; }
        public string Cloud { get; set; }
        public string Scan { get; set; }
        public string X { get; set; }
        public string Y { get; set; }
        public string Z { get; set; }
        public string Shown { get; set; }
    }

    /// <summary>Scan Navigator's Revit side: read the scans, write visibility / colours per scan, go to a scan. Port of pcv_scans.py.</summary>
    public static class CvScans
    {
        public const string Tool = "scans";
        private const string Tx = "Scan Navigator";

        public static View TargetView(Document doc)
        {
            View view = doc.ActiveView;
            return CvRevit.CanShow(view) ? view : null;
        }

        /// <summary>View name and the table rows, read inside the ExternalEvent.</summary>
        public static List<ScanRow> ReadRows(Document doc, out string viewName)
        {
            View view = TargetView(doc);
            var rows = new List<ScanRow>();
            foreach (var c in CvRevit.Clouds(doc))
            {
                string cname = CvRevit.SafeName(c);
                foreach (string scan in CvRevit.ScansOf(c))
                {
                    V3? o = CvRevit.ScanOrigin(c, scan);
                    bool? shown = view != null ? CvRevit.ReadVisible(view, c, scan) : null;
                    Func<double, string> m = v => (CvCore.FtToMm(v) / 1000.0).ToString("0.00", CultureInfo.InvariantCulture);
                    rows.Add(new ScanRow
                    {
                        Key = CvRevit.IdValue(c.Id).ToString(CultureInfo.InvariantCulture) + "|" + scan,
                        Cloud = cname,
                        Scan = scan,
                        X = o == null ? "" : m(o.Value.X),
                        Y = o == null ? "" : m(o.Value.Y),
                        Z = o == null ? "" : m(o.Value.Z),
                        Shown = shown == true ? "yes" : shown == false ? "no" : "?",
                    });
                }
            }
            viewName = view != null ? CvRevit.SafeName(view) : "(active view cannot show clouds)";
            return rows;
        }

        public static void Split(string key, out long cid, out string scan)
        {
            int i = key.IndexOf('|');
            cid = long.Parse(key.Substring(0, i), CultureInfo.InvariantCulture);
            scan = key.Substring(i + 1);
        }

        /// <summary>Write {key: flag} with setter in one transaction; read back with reader. (done, total, message).</summary>
        public static Tuple<int, int, string> ApplyPlan(UIDocument uidoc, Dictionary<string, bool> plan,
            Action<View, Autodesk.Revit.DB.PointCloudInstance, string, bool> setter,
            Func<View, Autodesk.Revit.DB.PointCloudInstance, string, bool?> reader)
        {
            Document doc = uidoc.Document;
            View view = TargetView(doc);
            if (view == null) return Tuple.Create(0, plan.Count, "The active view cannot show point clouds");
            var byId = CvRevit.Clouds(doc).ToDictionary(c => CvRevit.IdValue(c.Id));
            string why;
            bool ok = CvRevit.Transact(doc, Tx, () =>
            {
                foreach (var kv in plan)
                {
                    long cid;
                    string scan;
                    Split(kv.Key, out cid, out scan);
                    if (byId.ContainsKey(cid)) setter(view, byId[cid], scan, kv.Value);
                }
            }, out why);
            int done = 0;
            foreach (var kv in plan)
            {
                long cid;
                string scan;
                Split(kv.Key, out cid, out scan);
                if (byId.ContainsKey(cid) && reader(view, byId[cid], scan) == kv.Value) done++;
            }
            CvCore.Log(Tool, "plan of " + plan.Count + " on '" + CvRevit.SafeName(view) + "': ok=" + ok + ", " + done + " read back " + why);
            if (!ok) return Tuple.Create(done, plan.Count, why);
            if (done < plan.Count && done == 0)
                return Tuple.Create(done, plan.Count, CvRevit.TemplateBlocksMessage(doc, view).Split('\n')[0]);
            try
            {
                uidoc.RefreshActiveView();
            }
            catch (Exception)
            {
            }
            return Tuple.Create(done, plan.Count, "");
        }

        /// <summary>Opens the scan view at the scan. The view name and, when the camera was widened, (view id, "wide,tall"); null on failure.</summary>
        public static string GoToScan(UIDocument uidoc, string key, V3 facing, double radius, Dictionary<string, string> settings, out string[] widened)
        {
            widened = null;
            Document doc = uidoc.Document;
            long cid;
            string scan;
            Split(key, out cid, out scan);
            var cloud = CvRevit.Clouds(doc).FirstOrDefault(c => CvRevit.IdValue(c.Id) == cid);
            V3? found = cloud != null ? CvRevit.ScanOrigin(cloud, scan) : null;
            if (found == null)
            {
                CvCore.Log(Tool, "no origin for " + key);
                return null;
            }
            V3 origin = found.Value;
            settings = settings ?? CvCore.DefaultsFor(Tool);
            string name = CvCore.ScanViewName(CvRevit.UserName(doc));
            string[] grown = null;
            View3D made = null;
            string why;
            bool ok = CvRevit.Transact(doc, Tx, () =>
            {
                View3D view = CvRevit.View3DNamed(doc, name);
                if (view == null)
                {
                    view = View3D.CreatePerspective(doc, CvRevit.ViewFamilyTypeId(doc, ViewFamily.ThreeDimensional));
                    view.Name = name;
                }
                CvRevit.StripTemplate(view);
                CvRevit.ShowCloudsIn(doc, view);
                view.SetOrientation(new ViewOrientation3D(CvRevit.Xyz(origin), XYZ.BasisZ, CvRevit.Xyz(facing)));
                var r = new V3(radius, radius, radius);
                CvRevit.SetSectionBox(view, new Box(origin - r, origin + r));
                string vid = CvRevit.IdValue(view.Id).ToString(CultureInfo.InvariantCulture);
                double wide = CvCore.Number(settings, "fov_wide", 2.4);
                double tall = CvCore.Number(settings, "fov_tall", 2.2);
                double[] step = CvCore.FovStep(vid, CvCore.Get(settings, "fov_view", null), CvCore.Get(settings, "fov_applied", null), wide, tall);
                if (step != null)
                {
                    // a new view, or new factors; never compounds
                    doc.Regenerate();
                    if (WidenCamera(view, step[0], step[1])) grown = new[] { vid, CvCore.Num(wide) + "," + CvCore.Num(tall) };
                }
                made = view;
            }, out why);
            CvCore.Log(Tool, "go to " + scan + " at " + origin.Mm() + " facing " + facing + ": ok=" + ok + ", camera widened=" + (grown != null) + " " + why);
            if (!ok) return null;
            widened = grown;
            CvRevit.OpenView(uidoc, made);
            return CvRevit.SafeName(made);
        }

        /// <summary>Grow the perspective crop (the camera's frame) for a wider field of view.</summary>
        public static bool WidenCamera(View3D view, double wide, double tall)
        {
            try
            {
                view.CropBoxActive = true;
                BoundingBoxXYZ cb = view.CropBox;
                V3 bMin = CvRevit.Tup(cb.Min), bMax = CvRevit.Tup(cb.Max);
                Box grown = CvCore.ScaleCrop(bMin, bMax, wide, tall);
                cb.Min = CvRevit.Xyz(grown.Min);
                cb.Max = CvRevit.Xyz(grown.Max);
                view.CropBox = cb;
                BoundingBoxXYZ after = view.CropBox;
                bool ok = (after.Max.X - after.Min.X) > (grown.Max.X - grown.Min.X) * 0.9;
                CvCore.Log(Tool, "camera crop " + bMin + "-" + bMax + " -> " + grown.Min + "-" + grown.Max + " (x" + CvCore.Num(wide) + ", x" +
                                 CvCore.Num(tall) + "; read back " + ok + ")");
                return ok;
            }
            catch (Exception ex)
            {
                CvCore.Log(Tool, "camera could not be widened: " + ex.Message);
                return false;
            }
        }
    }

    /// <summary>One row of the Cloud Deviation table.</summary>
    public sealed class DeviationRow
    {
        public string ID { get; set; }
        public string Category { get; set; }
        public string Type { get; set; }
        public string Size { get; set; }
        public string Points { get; set; }
        public string Horiz { get; set; }
        public string Vert { get; set; }
        public string SizeDelta { get; set; }
        public string P95 { get; set; }
        public string Status { get; set; }
        public string StatusKey { get; set; }

        public string[] Report() => new[] { ID, Category, Type, Size, Points, Horiz, Vert, SizeDelta, P95, Status };
    }

    /// <summary>
    /// Cloud Deviation's Revit side: how far the model sits from the scan, element by element. Pipes, round ducts and conduit
    /// get a circle fitted across the run; ducts and cable tray the section's extents; anything else its bounding box.
    /// Port of pcv_deviation.py.
    /// </summary>
    public static class CvDeviation
    {
        public const string Tool = "deviation";
        public const string TxColour = "Cloud Deviation Colours";

        private static double? ParamFt(Element element, params BuiltInParameter[] names)
        {
            foreach (BuiltInParameter name in names)
            {
                try
                {
                    Parameter p = element.get_Parameter(name);
                    if (p != null && p.HasValue) return p.AsDouble();
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        private static bool Line(Element element, out V3 a, out V3 b)
        {
            a = b = default(V3);
            try
            {
                var lc = element.Location as LocationCurve;
                var line = lc?.Curve as Line;
                if (line == null) return false;
                a = CvRevit.Tup(line.GetEndPoint(0));
                b = CvRevit.Tup(line.GetEndPoint(1));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Mm(double ft) => ((int)Math.Round(CvCore.FtToMm(ft), MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);

        /// <summary>Measures one element against the clouds: kind, size text and the fit's result.</summary>
        public static DevResult MeasureOne(Element element, Dictionary<string, string> settings, List<Autodesk.Revit.DB.PointCloudInstance> clouds,
            out string kind, out string size)
        {
            double margin = CvCore.MmToFt(CvCore.Number(settings, "margin_mm", 150));
            double spacing = CvCore.MmToFt(CvCore.Number(settings, "spacing_mm", 5));
            int cap = (int)CvCore.Number(settings, "max_points", 40000);

            // describe: which fit to use
            kind = "box";
            size = "";
            V3 a, b;
            bool hasLine = Line(element, out a, out b);
            double od = 0, ins = 0, w = 0, h = 0;
            if (hasLine)
            {
                double? odv = ParamFt(element, BuiltInParameter.RBS_PIPE_OUTER_DIAMETER, BuiltInParameter.RBS_CONDUIT_OUTER_DIAM_PARAM,
                    BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
                if (odv != null && odv.Value != 0)
                {
                    kind = "round";
                    od = odv.Value;
                    ins = ParamFt(element, BuiltInParameter.RBS_REFERENCE_INSULATION_THICKNESS) ?? 0.0;
                    size = Mm(od);
                }
                else
                {
                    double? wv = ParamFt(element, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM);
                    double? hv = ParamFt(element, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM);
                    if (wv != null && wv.Value != 0 && hv != null && hv.Value != 0)
                    {
                        kind = "rect";
                        w = wv.Value;
                        h = hv.Value;
                        size = Mm(w) + "x" + Mm(h);
                    }
                }
            }

            Box box = CvRevit.ElementBox(element);
            if (box == null) return new DevResult { Kind = kind, Points = 0, Hint = "no data" };
            Box search = CvCore.UnionBox(new[] { box }, margin);
            var points = new List<V3>();
            foreach (var c in clouds)
            {
                Box cb = CvRevit.CloudBox(c);
                if (cb != null)
                {
                    bool overlap = true;
                    for (int i = 0; i < 3; i++)
                        if (!(search.Min[i] <= cb.Max[i] && search.Max[i] >= cb.Min[i])) overlap = false;
                    if (!overlap) continue;
                }
                points.AddRange(CvRevit.Harvest(Tool, c, search, spacing, cap));
            }
            if (kind == "round") return CvCore.RoundDeviation(points, a, b, od + 2 * ins, margin);
            if (kind == "rect") return CvCore.RectDeviation(points, a, b, w, h, margin);
            return CvCore.BoxDeviation(points, box.Min, box.Max);
        }

        public static DeviationRow RowFor(Element element, string size, DevResult res, double okFt, double warnFt)
        {
            string status = CvCore.Classify(res, okFt, warnFt);
            string cat = "", tname = "";
            try
            {
                cat = element.Category?.Name ?? "";
            }
            catch (Exception)
            {
            }
            try
            {
                tname = CvRevit.SafeName(element.Document.GetElement(element.GetTypeId()));
            }
            catch (Exception)
            {
            }
            return new DeviationRow
            {
                ID = CvRevit.IdValue(element.Id).ToString(CultureInfo.InvariantCulture),
                Category = cat,
                Type = tname,
                Size = size,
                Points = res.Points.ToString(CultureInfo.InvariantCulture),
                Horiz = CvCore.FmtMm(res.Horiz),
                Vert = CvCore.FmtMm(res.Vert, true),
                SizeDelta = CvCore.FmtMm(res.SizeDelta, true),
                P95 = CvCore.FmtMm(res.P95),
                Status = status,
                StatusKey = CvCore.StatusKey(status),
            };
        }

        public static ElementId SolidFill(Document doc)
        {
            foreach (FillPatternElement fp in new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>())
            {
                try
                {
                    if (fp.GetFillPattern().IsSolidFill) return fp.Id;
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        public static OverrideGraphicSettings ColourOverrides(int[] rgb, ElementId fillId)
        {
            var ogs = new OverrideGraphicSettings();
            var col = new Color((byte)rgb[0], (byte)rgb[1], (byte)rgb[2]);
            ogs.SetProjectionLineColor(col);
            if (fillId != null)
            {
                ogs.SetSurfaceForegroundPatternId(fillId);
                ogs.SetSurfaceForegroundPatternColor(col);
            }
            return ogs;
        }
    }

    /// <summary>One Cloud Cleaner step: what it was, the view it was made in, and the planes keeping what stays.</summary>
    public sealed class CleanStep
    {
        public string Kind;
        public string View;
        public List<CutPlane> Planes;
    }

    /// <summary>
    /// Cloud Cleaner's Revit side: put every cloud's selection filter to exactly a list of steps. The filter is temporary (Revit
    /// does not save it) and applies to the cloud in every view. Port of pcv_cleaner.py.
    /// </summary>
    public static class CvCleaner
    {
        public const string Tool = "cleaner";
        private const string Tx = "Cloud Cleaner";

        /// <summary>The side Revit's filters pass, probed once and remembered.</summary>
        public static int PlaneSignFor(List<Autodesk.Revit.DB.PointCloudInstance> clouds, List<CutPlane> planes)
        {
            Dictionary<string, string> settings = CvCore.LoadSettings(Tool);
            string stored = CvCore.Get(settings, "plane_sign");
            if (stored == "1") return 1;
            if (stored == "-1") return -1;
            foreach (var c in clouds)
            {
                int? sign = CvRevit.ProbeSign(Tool, c, planes[0], (int)CvCore.Number(settings, "probe_points", 400));
                if (sign != null)
                {
                    settings["plane_sign"] = sign.Value.ToString(CultureInfo.InvariantCulture);
                    CvCore.SaveSettings(Tool, settings);
                    return sign.Value;
                }
            }
            return 1;
        }

        /// <summary>Put every cloud's filter to exactly these steps (none: back to normal). Read back after the commit.</summary>
        public static bool ApplySteps(UIDocument uidoc, List<CleanStep> steps, out string why)
        {
            Document doc = uidoc.Document;
            var clouds = CvRevit.Clouds(doc);
            if (clouds.Count == 0)
            {
                why = "This model has no point clouds";
                return false;
            }
            List<CutPlane> planes = steps.SelectMany(s => s.Planes).ToList();
            int sign = planes.Count > 0 ? PlaneSignFor(clouds, planes) : 1;
            List<CutPlane> modelPlanes = CvCore.Signed(planes, sign);
            bool ok = CvRevit.Transact(doc, Tx, () =>
            {
                foreach (var c in clouds)
                {
                    if (modelPlanes.Count > 0) CvRevit.Isolate(c, modelPlanes);
                    else CvRevit.ClearFilter(c);
                }
            }, out why);
            List<string> states = clouds.Select(CvRevit.FilterState).ToList();
            string want = planes.Count > 0 ? "Isolate" : "None";
            int good = states.Count(s => s == want);
            CvCore.Log(Tool, steps.Count + " step(s), " + planes.Count + " plane(s), sign " + sign + " on " + clouds.Count + " cloud(s): ok=" + ok +
                             ", read back [" + string.Join(", ", states.Select(s => s ?? "?")) + "] " + why);
            if (!ok) return false;
            if (good != clouds.Count)
            {
                why = "Revit accepted it but " + (clouds.Count - good) + " of " + clouds.Count + " clouds did not change";
                return false;
            }
            try
            {
                uidoc.RefreshActiveView();
            }
            catch (Exception)
            {
            }
            why = "";
            return true;
        }
    }
}
