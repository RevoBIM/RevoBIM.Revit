using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.PointClouds;

namespace RevoBIM.Tools.CoordScape
{
    /// <summary>
    /// What the 3D view shows that is not an element's shape (CoordScape 1.12): the linework of the DWGs in it, and its point clouds.
    /// Revit's CustomExporter gives neither (a photo render context only has faces), so they are read from the elements themselves:
    ///  - a DWG (ImportInstance, linked or imported): its curves and polylines, those of its blocks too, each in the colour of its layer
    ///    (the view's override of the layer or of the DWG where it has one); layers hidden in the view are left out. The colour an object was
    ///    given over its layer's in AutoCAD is not in Revit's API: such an object comes in its layer's colour.
    ///  - a point cloud (PointCloudInstance): PointCloudInstance.GetPoints, which gives at most 1,000,000 points a call, so the cloud is read
    ///    cell by cell over its footprint, each cell as densely as its share of the points allows.
    /// Each is a file of its own beside the live file (CsExtraWriter), written again only when the DWG, the cloud, the section box or the
    /// layers' visibility and colours changed. Those of the host model only, not those inside Revit links.
    /// </summary>
    internal sealed class CsExtras
    {
        private const int MostLineEnds = 6000000;
        private const double Inch = 1.0 / 12;

        private sealed class Kept
        {
            internal string Print = "";
            internal CsExtra Extra;
        }

        private readonly Document doc;
        private readonly string session;
        private readonly Action<string> log;
        private readonly Dictionary<string, Kept> kept = new Dictionary<string, Kept>();
        /// <summary>How many points all the clouds of the view may have together.</summary>
        internal int Budget = 4000000;

        internal CsExtras(Document doc, string session, Action<string> log)
        {
            this.doc = doc;
            this.session = session;
            this.log = log;
        }

        /// <summary>The files of the last update, which the viewer may still be reading.</summary>
        internal IEnumerable<string> Files { get { return kept.Values.Select(one => one.Extra.File); } }

        /// <summary>The DWGs and point clouds the view shows now. Only those that changed are read again.</summary>
        internal List<CsExtra> Update(View3D view, int update, ICollection<long> changed)
        {
            var now = new Dictionary<string, Kept>();
            double[] box = BoxOf(view);
            string boxPrint = box == null ? "" : string.Join(",", box.Select(value => Math.Round(value, 3).ToString(CultureInfo.InvariantCulture)));
            try
            {
                foreach (ImportInstance dwg in new FilteredElementCollector(doc, view.Id).OfClass(typeof(ImportInstance)).Cast<ImportInstance>())
                {
                    string key = "d" + dwg.Id.Value.ToString(CultureInfo.InvariantCulture);
                    try
                    {
                        var layers = new Layers(doc, view, dwg);
                        string print = Place(dwg.GetTotalTransform()) + "|" + dwg.GetTypeId().Value + "|" + boxPrint + "|" + layers.Print;
                        bool touched = changed.Contains(dwg.Id.Value) || changed.Contains(dwg.GetTypeId().Value);
                        if (!touched && kept.TryGetValue(key, out Kept was) && was.Print == print) { now[key] = was; continue; }
                        Stopwatch clock = Stopwatch.StartNew();
                        CsExtra extra = Lines(view, dwg, layers, box, key, update);
                        log("dwg " + dwg.Id.Value + " " + extra.Name + ": " + (extra.Count / 2).ToString("N0") + " lines, " + layers.Hidden + " of " + layers.Count + " layers hidden, " + clock.ElapsedMilliseconds + " ms" + (extra.Count >= MostLineEnds ? " (cut short: too many)" : ""));
                        now[key] = new Kept { Print = print, Extra = extra };
                    }
                    catch (Exception error) { log("dwg " + dwg.Id.Value + " not read: " + error.Message); }
                }
            }
            catch (Exception error) { log("DWGs not read: " + error.Message); }
            try
            {
                List<PointCloudInstance> clouds = new FilteredElementCollector(doc, view.Id).OfClass(typeof(PointCloudInstance)).Cast<PointCloudInstance>().ToList();
                foreach (PointCloudInstance cloud in clouds)
                {
                    string key = "c" + cloud.Id.Value.ToString(CultureInfo.InvariantCulture);
                    try
                    {
                        int share = Math.Max(100000, Budget / clouds.Count);
                        string print = Place(cloud.GetTotalTransform()) + "|" + cloud.GetTypeId().Value + "|" + boxPrint + "|" + share;
                        bool touched = changed.Contains(cloud.Id.Value) || changed.Contains(cloud.GetTypeId().Value);
                        if (!touched && kept.TryGetValue(key, out Kept was) && was.Print == print) { now[key] = was; continue; }
                        now[key] = new Kept { Print = print, Extra = Cloud(cloud, box, key, update, share) };
                    }
                    catch (Exception error) { log("point cloud " + cloud.Id.Value + " not read: " + error.Message); }
                }
            }
            catch (Exception error) { log("point clouds not read: " + error.Message); }
            kept.Clear();
            foreach (var pair in now) kept[pair.Key] = pair.Value;
            return kept.Values.Select(one => one.Extra).Where(one => one.Count > 0).ToList();
        }

        /// <summary>What the view shows of them, for the line the viewer says after an update. "" when there are none.</summary>
        internal string Said()
        {
            int dwgs = kept.Values.Count(one => one.Extra.Kind == "lines" && one.Extra.Count > 0), clouds = kept.Values.Count(one => one.Extra.Kind == "cloud" && one.Extra.Count > 0);
            long lines = kept.Values.Where(one => one.Extra.Kind == "lines").Sum(one => (long)one.Extra.Count / 2), points = kept.Values.Where(one => one.Extra.Kind == "cloud").Sum(one => (long)one.Extra.Count);
            var parts = new List<string>();
            if (dwgs > 0) parts.Add(dwgs + (dwgs == 1 ? " DWG (" : " DWGs (") + lines.ToString("N0") + " lines)");
            if (clouds > 0) parts.Add(clouds + (clouds == 1 ? " point cloud (" : " point clouds (") + points.ToString("N0") + " points)");
            return string.Join(", ", parts);
        }

        private static string Place(Transform t)
        {
            return string.Join(",", new[] { t.Origin, t.BasisX, t.BasisY, t.BasisZ }.SelectMany(p => new[] { p.X, p.Y, p.Z }).Select(value => Math.Round(value, 4).ToString(CultureInfo.InvariantCulture)));
        }

        /// <summary>The section box as CsLive.Box has it (origin, X, Y, Z, Min, Max), or null.</summary>
        private static double[] BoxOf(View3D view)
        {
            try
            {
                if (!view.IsSectionBoxActive) return null;
                BoundingBoxXYZ box = view.GetSectionBox();
                Transform t = box.Transform;
                return new[] { t.Origin, t.BasisX, t.BasisY, t.BasisZ, box.Min, box.Max }.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray();
            }
            catch (Exception) { return null; }
        }

        // ============================================================ DWG linework

        /// <summary>A DWG's layers in a view: which are hidden, and the colour each is drawn in.</summary>
        private sealed class Layers
        {
            private readonly Document doc;
            private readonly Dictionary<long, int> colours = new Dictionary<long, int>(); // by the layer's category; -1: hidden
            private readonly Dictionary<long, int> byStyle = new Dictionary<long, int>();
            private readonly int own;
            internal readonly string Print;
            internal int Count, Hidden;

            internal Layers(Document doc, View view, ImportInstance dwg)
            {
                this.doc = doc;
                var print = new StringBuilder();
                // The DWG's own override in the view goes over every layer's.
                int over = Colour(Safe(() => view.GetElementOverrides(dwg.Id).ProjectionLineColor));
                Category top = dwg.Category;
                own = over >= 0 ? over : Math.Max(0, Colour(top?.LineColor));
                print.Append(own);
                if (top == null) { Print = print.ToString(); return; }
                foreach (Category layer in top.SubCategories)
                {
                    Count++;
                    int colour;
                    if (Safe(() => view.GetCategoryHidden(layer.Id))) { colour = -1; Hidden++; }
                    else
                    {
                        int given = Colour(Safe(() => view.GetCategoryOverrides(layer.Id).ProjectionLineColor));
                        colour = over >= 0 ? over : given >= 0 ? given : Colour(layer.LineColor);
                        if (colour < 0) colour = own;
                    }
                    colours[layer.Id.Value] = colour;
                    print.Append(';').Append(layer.Id.Value).Append('=').Append(colour);
                }
                Print = print.ToString();
            }

            private static T Safe<T>(Func<T> read)
            {
                try { return read(); }
                catch (Exception) { return default(T); }
            }

            private static int Colour(Color c) { return c != null && c.IsValid ? c.Red | c.Green << 8 | c.Blue << 16 : -1; }

            /// <summary>The colour of what is drawn in a graphics style (red, then green, then blue from the low byte), or -1 when its layer is hidden.</summary>
            internal int Of(ElementId style)
            {
                if (style == null || style == ElementId.InvalidElementId) return own;
                if (byStyle.TryGetValue(style.Value, out int colour)) return colour;
                Category layer = (doc.GetElement(style) as GraphicsStyle)?.GraphicsStyleCategory;
                if (layer == null || !colours.TryGetValue(layer.Id.Value, out colour)) colour = layer != null && Colour(layer.LineColor) >= 0 ? Colour(layer.LineColor) : own;
                return byStyle[style.Value] = colour;
            }
        }

        private CsExtra Lines(View3D view, ImportInstance dwg, Layers layers, double[] box, string key, int update)
        {
            string file = CsExtraWriter.NameOf(session, key, update, false);
            string name = dwg.Category?.Name ?? "DWG";
            using (var writer = new CsExtraWriter(Path.Combine(CsLive.Folder, file)))
            {
                GeometryElement geometry = dwg.get_Geometry(new Options { View = view, IncludeNonVisibleObjects = false });
                if (geometry != null) Walk(geometry, Transform.Identity, layers, box, writer, 0);
                writer.Finish();
                return new CsExtra { Kind = "lines", Key = key, File = file, Name = name, Count = writer.Count };
            }
        }

        /// <summary>
        /// Symbol geometry is in the symbol's own coordinates, and its instance's transform puts it in those of what holds it: gone down
        /// through the blocks with the transforms multiplied. A block on a hidden layer is left out with all that is in it.
        /// </summary>
        private void Walk(GeometryElement geometry, Transform place, Layers layers, double[] box, CsExtraWriter writer, int depth)
        {
            foreach (GeometryObject one in geometry)
            {
                if (writer.Count >= MostLineEnds) return;
                if (one is GeometryInstance block)
                {
                    if (depth > 12) continue;
                    GeometryElement inner = block.GetSymbolGeometry();
                    if (inner == null) continue;
                    // The DWG itself is the first instance: it has no layer. A block has the layer it was put on.
                    if (depth > 0 && layers.Of(block.GraphicsStyleId) == -1) continue;
                    Walk(inner, place.Multiply(block.Transform), layers, box, writer, depth + 1);
                    continue;
                }
                IList<XYZ> points = null;
                try
                {
                    if (one is PolyLine poly) points = poly.GetCoordinates();
                    else if (one is Line line && line.IsBound) points = new[] { line.GetEndPoint(0), line.GetEndPoint(1) };
                    else if (one is Curve curve)
                    {
                        if (!curve.IsBound && curve.IsCyclic) { curve = curve.Clone(); curve.MakeBound(0, curve.Period); }
                        if (curve.IsBound) points = curve.Tessellate();
                    }
                }
                catch (Exception) { points = null; }
                if (points == null || points.Count < 2) continue;
                int c = layers.Of(one.GraphicsStyleId);
                if (c == -1) continue;
                byte r = (byte)(c & 255), g = (byte)(c >> 8 & 255), b = (byte)(c >> 16 & 255);
                XYZ from = place.OfPoint(points[0]);
                for (int n = 1; n < points.Count; n++)
                {
                    XYZ to = place.OfPoint(points[n]);
                    double[] cut = box == null ? new[] { from.X, from.Y, from.Z, to.X, to.Y, to.Z } : Clip(from, to, box);
                    if (cut != null)
                    {
                        writer.Add(cut[0], cut[1], cut[2], r, g, b);
                        writer.Add(cut[3], cut[4], cut[5], r, g, b);
                    }
                    from = to;
                }
            }
        }

        /// <summary>The part of a line inside the section box, or null when none of it is.</summary>
        private static double[] Clip(XYZ a, XYZ b, double[] box)
        {
            double t0 = 0, t1 = 1;
            for (int axis = 0; axis < 3; axis++)
            {
                double ax = box[3 + axis * 3], ay = box[4 + axis * 3], az = box[5 + axis * 3];
                double pa = (a.X - box[0]) * ax + (a.Y - box[1]) * ay + (a.Z - box[2]) * az, pb = (b.X - box[0]) * ax + (b.Y - box[1]) * ay + (b.Z - box[2]) * az;
                double low = box[12 + axis], high = box[15 + axis], d = pb - pa;
                if (Math.Abs(d) < 1e-12) { if (pa < low || pa > high) return null; continue; }
                double u = (low - pa) / d, v = (high - pa) / d;
                if (u > v) { double swap = u; u = v; v = swap; }
                t0 = Math.Max(t0, u); t1 = Math.Min(t1, v);
                if (t0 > t1) return null;
            }
            return new[] { a.X + (b.X - a.X) * t0, a.Y + (b.Y - a.Y) * t0, a.Z + (b.Z - a.Z) * t0, a.X + (b.X - a.X) * t1, a.Y + (b.Y - a.Y) * t1, a.Z + (b.Z - a.Z) * t1 };
        }

        // ============================================================ point clouds

        private CsExtra Cloud(PointCloudInstance cloud, double[] box, string key, int update, int share)
        {
            Stopwatch clock = Stopwatch.StartNew();
            string file = CsExtraWriter.NameOf(session, key, update, true);
            string name = (doc.GetElement(cloud.GetTypeId()) as ElementType)?.Name ?? cloud.Name ?? "Point cloud";
            var extra = new CsExtra { Kind = "cloud", Key = key, File = file, Name = name };
            BoundingBoxXYZ around = cloud.get_BoundingBox(null);
            if (around == null) { log("point cloud " + cloud.Id.Value + " " + name + ": no bounding box, not read"); return extra; }
            double[] low = { around.Min.X, around.Min.Y, around.Min.Z }, high = { around.Max.X, around.Max.Y, around.Max.Z };
            var boxPlanes = new List<Plane>();
            if (box != null)
            {
                // Only what is in the section box: its six faces as planes, and the cells only over where it is.
                var o = new XYZ(box[0], box[1], box[2]);
                XYZ[] axes = { new XYZ(box[3], box[4], box[5]), new XYZ(box[6], box[7], box[8]), new XYZ(box[9], box[10], box[11]) };
                double[] l = { double.MaxValue, double.MaxValue, double.MaxValue }, h = { double.MinValue, double.MinValue, double.MinValue };
                for (int corner = 0; corner < 8; corner++)
                {
                    XYZ p = o;
                    for (int axis = 0; axis < 3; axis++) p += axes[axis] * ((corner >> axis & 1) == 1 ? box[15 + axis] : box[12 + axis]);
                    double[] at = { p.X, p.Y, p.Z };
                    for (int axis = 0; axis < 3; axis++) { l[axis] = Math.Min(l[axis], at[axis]); h[axis] = Math.Max(h[axis], at[axis]); }
                }
                for (int axis = 0; axis < 3; axis++)
                {
                    low[axis] = Math.Max(low[axis], l[axis]); high[axis] = Math.Min(high[axis], h[axis]);
                    boxPlanes.Add(Plane.CreateByNormalAndOrigin(axes[axis], o + axes[axis] * box[12 + axis]));
                    boxPlanes.Add(Plane.CreateByNormalAndOrigin(-axes[axis], o + axes[axis] * box[15 + axis]));
                }
            }
            if (high[0] - low[0] < 1e-6 || high[1] - low[1] < 1e-6 || high[2] - low[2] < 1e-6) { log("point cloud " + cloud.Id.Value + " " + name + ": nothing of it in the section box"); return extra; }

            // The points come in the cloud's own coordinates; the filter is in the model's.
            Transform t = cloud.GetTotalTransform();
            double[] m = { t.BasisX.X, t.BasisY.X, t.BasisZ.X, t.Origin.X, t.BasisX.Y, t.BasisY.Y, t.BasisZ.Y, t.Origin.Y, t.BasisX.Z, t.BasisY.Z, t.BasisZ.Z, t.Origin.Z };

            // Cells over the footprint, about 64, squarer the more even its sides.
            double wide = high[0] - low[0], deep = high[1] - low[1];
            int nx = Math.Max(1, Math.Min(32, (int)Math.Round(Math.Sqrt(64 * wide / deep)))), ny = Math.Max(1, Math.Min(32, (int)Math.Round(64.0 / nx)));
            int most = Math.Max(20000, Math.Min(1000000, (int)(2L * share / (nx * ny))));
            int calls = 0, full = 0, empty = 0;
            using (var writer = new CsExtraWriter(Path.Combine(CsLive.Folder, file)))
            {
                for (int ix = 0; ix < nx && writer.Count < share * 2; ix++)
                for (int iy = 0; iy < ny && writer.Count < share * 2; iy++)
                {
                    double x0 = low[0] + wide * ix / nx, x1 = low[0] + wide * (ix + 1) / nx, y0 = low[1] + deep * iy / ny, y1 = low[1] + deep * (iy + 1) / ny;
                    var planes = new List<Plane>(boxPlanes)
                    {
                        Plane.CreateByNormalAndOrigin(XYZ.BasisX, new XYZ(x0, y0, low[2])), Plane.CreateByNormalAndOrigin(-XYZ.BasisX, new XYZ(x1, y1, high[2])),
                        Plane.CreateByNormalAndOrigin(XYZ.BasisY, new XYZ(x0, y0, low[2])), Plane.CreateByNormalAndOrigin(-XYZ.BasisY, new XYZ(x1, y1, high[2])),
                        Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(x0, y0, low[2])), Plane.CreateByNormalAndOrigin(-XYZ.BasisZ, new XYZ(x1, y1, high[2])),
                    };
                    using (PointCloudFilter filter = PointCloudFilterFactory.CreateMultiPlaneFilter(planes))
                    {
                        // A spacing that should give about as many points as the cell may have: floor, ceiling and walls, say three times its
                        // footprint. Where the cell comes back full, it is a part of it chosen by Revit, not an even thinning: asked again
                        // wider apart. Where it comes back nearly empty of what it may have, once more closer together.
                        double gap = Math.Max(Inch / 8, Math.Sqrt(3 * (x1 - x0) * (y1 - y0) / most));
                        PointCollection points = null;
                        try
                        {
                            for (int attempt = 0; attempt < 5; attempt++)
                            {
                                points?.Dispose();
                                points = cloud.GetPoints(filter, gap, most);
                                calls++;
                                int got = points.Count;
                                if (got >= most * 0.98 && attempt < 4) { gap *= 1.6; continue; }
                                if (attempt == 0 && got > 0 && got < most / 4 && gap > Inch / 8 * 1.01) { gap = Math.Max(Inch / 8, gap * Math.Sqrt(got / (most * 0.6))); attempt = 3; continue; }
                                break;
                            }
                            if (points.Count == 0) empty++;
                            if (points.Count >= most * 0.98) full++;
                            foreach (CloudPoint p in points)
                            {
                                double x = p.X, y = p.Y, z = p.Z;
                                int c = p.Color; // a Windows colour: red in the low byte
                                writer.Add(m[0] * x + m[1] * y + m[2] * z + m[3], m[4] * x + m[5] * y + m[6] * z + m[7], m[8] * x + m[9] * y + m[10] * z + m[11], (byte)(c & 255), (byte)(c >> 8 & 255), (byte)(c >> 16 & 255));
                            }
                        }
                        finally { points?.Dispose(); }
                    }
                }
                writer.Finish();
                extra.Count = writer.Count;
            }
            log("point cloud " + cloud.Id.Value + " " + name + ": " + extra.Count.ToString("N0") + " points of at most " + share.ToString("N0") + " asked for, " + nx + " x " + ny + " cells (" + empty + " empty, " + full + " still full), at most " +
                most.ToString("N0") + " a cell, " + calls + " reads, " + (box != null ? "in the section box, " : "") + clock.ElapsedMilliseconds + " ms; scans " + Scans(cloud));
            return extra;
        }

        private static string Scans(PointCloudInstance cloud)
        {
            try { return cloud.GetScans().Count.ToString(CultureInfo.InvariantCulture); }
            catch (Exception) { return "?"; }
        }
    }
}
