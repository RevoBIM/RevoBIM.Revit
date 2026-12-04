using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;

namespace RevoBIM.Tools.CalloutTo3D
{
    /// <summary>
    /// Callout to 3D - the debug report. Port of c3d_debug.py: everything the tool can read about a callout and
    /// everything it works out from it, as plain text. Reads only.
    /// </summary>
    public static class C3dDebug
    {
        private static double Mm(double value) { return C3dCore.FtToMm(value); }

        private static string P(double v, string format) { return v.ToString(format, C3dCore.Inv); }

        private static string Point(XYZ point, bool feet = true)
        {
            try
            {
                if (feet) return P(Mm(point.X), "F1") + ", " + P(Mm(point.Y), "F1") + ", " + P(Mm(point.Z), "F1") + " mm";
                return P(point.X, "F3") + ", " + P(point.Y, "F3") + ", " + P(point.Z, "F3");
            }
            catch (Exception)
            {
                return "unreadable";
            }
        }

        private static string Safe(Func<object> function, string fallback = "unreadable")
        {
            try
            {
                object value = function();
                return value == null ? fallback : Convert.ToString(value, C3dCore.Inv);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static string Pad(string text, int width) { return (text ?? "").PadRight(width); }

        // ------------------------------------------------------------------ the document itself

        public static List<string> DocumentBlock(Document doc)
        {
            var lines = new List<string> { "=== THE DOCUMENT ===" };
            lines.Add("title            " + Safe(() => doc.Title));
            lines.Add("workshared       " + Safe(() => doc.IsWorkshared));
            lines.Add("revit build      " + Safe(() => doc.Application.VersionBuild));
            lines.Add("revit version    " + Safe(() => doc.Application.VersionNumber));

            foreach (var pair in new[] { Tuple.Create("project base point", BuiltInCategory.OST_ProjectBasePoint), Tuple.Create("survey point", BuiltInCategory.OST_SharedBasePoint) })
            {
                try
                {
                    var found = new FilteredElementCollector(doc).OfCategory(pair.Item2).WhereElementIsNotElementType().ToList();
                    if (found.Count == 0)
                    {
                        lines.Add(Pad(pair.Item1, 16) + " none found");
                        continue;
                    }
                    var point = found[0] as BasePoint;
                    lines.Add(Pad(pair.Item1, 16) + " " + (point != null ? Point(point.Position) : "unreadable"));
                }
                catch (Exception err)
                {
                    lines.Add(Pad(pair.Item1, 16) + " could not be read - " + err.Message);
                }
            }

            try
            {
                ProjectLocation location = doc.ActiveProjectLocation;
                Transform transform = location.GetTotalTransform();
                lines.Add("project location " + Safe(() => location.Name));
                lines.Add("  its origin     " + Point(transform.Origin));
                lines.Add("  its basis X    " + Point(transform.BasisX, false));
            }
            catch (Exception err)
            {
                lines.Add("project location could not be read - " + err.Message);
            }
            return lines;
        }

        // ------------------------------------------------------------------ one callout

        public static List<string> CalloutBlock(Document doc, C3dRow row, Dictionary<string, string> settings)
        {
            View view = row.View;
            var lines = new List<string> { "", "=== CALLOUT: " + row.Name + " ===" };
            lines.Add("id               " + (row.Id != null ? row.Id.Value.ToString(C3dCore.Inv) : "?"));
            lines.Add("class            " + Safe(() => view.GetType().Name));
            lines.Add("view type        " + Safe(() => view.ViewType));
            lines.Add("view family type " + C3dModel.ViewTypeName(doc, view));
            lines.Add("found by route   " + (string.IsNullOrEmpty(row.Route) ? "?" : row.Route));
            lines.Add("scale            1:" + Safe(() => view.Scale));
            lines.Add("crop active      " + Safe(() => view.CropBoxActive));
            lines.Add("crop visible     " + Safe(() => view.CropBoxVisible));
            lines.Add("template on it   " + Safe(() => C3dModel.NameOf(doc.GetElement(view.ViewTemplateId)), "none"));

            lines.Add("");
            lines.Add("--- level ---");
            Level level = null;
            try
            {
                level = view.GenLevel;
            }
            catch (Exception)
            {
            }
            if (level == null)
            {
                lines.Add("GenLevel         NONE - the level was guessed from the crop");
            }
            else
            {
                lines.Add("GenLevel         " + C3dModel.NameOf(level));
                lines.Add("  Elevation      " + P(Mm(level.Elevation), "F1") + " mm");
                lines.Add("  ProjectElev.   " + P(Mm(level.ProjectElevation), "F1") + " mm");
            }
            double? offset = C3dGeom.CutPlaneOffsetMm(view);
            CropFrame frameNow = C3dGeom.GetCropFrame(view);
            if (level != null && offset != null && frameNow != null)
            {
                double wanted = frameNow.Z - offset.Value;
                lines.Add("crop plane Z     " + P(frameNow.Z, "F1") + " mm");
                lines.Add("cut plane offset " + P(offset.Value, "F1") + " mm");
                lines.Add("so the level is  " + P(wanted, "F1") + " mm internally");
                foreach (string name in new[] { "Elevation", "ProjectElevation" })
                {
                    try
                    {
                        double value = Mm(name == "Elevation" ? level.Elevation : level.ProjectElevation);
                        lines.Add("  " + Pad(name, 14) + " " + P(value, "F1") + " mm   " + P(Math.Abs(value - wanted), "F1") + " mm away" +
                                  (Math.Abs(value - wanted) < 1.0 ? "   <-- this one" : ""));
                    }
                    catch (Exception)
                    {
                        lines.Add("  " + Pad(name, 14) + " unreadable");
                    }
                }
            }
            lines.Add("row level name   " + (string.IsNullOrEmpty(row.LevelName) ? "NONE" : row.LevelName));
            lines.Add("row level mm     " + P(row.LevelMm, "F1"));
            lines.Add("next level mm    " + (row.NextLevelMm != null ? P(row.NextLevelMm.Value, "F1") : "none above"));

            lines.Add("");
            lines.Add("--- where the callout is, read both ways ---");
            CropFrame curves = C3dGeom.FrameFromCropShape(view);
            if (curves == null)
            {
                lines.Add("crop region      GetCropShape gave nothing back");
            }
            else
            {
                lines.Add("crop region      centre " + P(curves.Centre[0], "F1") + ", " + P(curves.Centre[1], "F1") + " mm   size " + P(curves.HalfX * 2.0, "F1") +
                          " x " + P(curves.HalfY * 2.0, "F1") + " mm");
                lines.Add("  its axis X     " + P(curves.AxisX[0], "F4") + ", " + P(curves.AxisX[1], "F4") + "   rotated " + (curves.Rotated ? "True" : "False"));
                lines.Add("  its elevation  " + P(curves.Z, "F1") + " mm");
            }
            CropFrame boxFrame = C3dGeom.FrameFromCropBox(view);
            if (boxFrame == null)
            {
                lines.Add("crop box         CropBox gave nothing back");
            }
            else
            {
                lines.Add("crop box         centre " + P(boxFrame.Centre[0], "F1") + ", " + P(boxFrame.Centre[1], "F1") + " mm   size " +
                          P(boxFrame.HalfX * 2.0, "F1") + " x " + P(boxFrame.HalfY * 2.0, "F1") + " mm");
            }
            try
            {
                BoundingBoxXYZ raw = view.CropBox;
                lines.Add("  raw Min        " + Point(raw.Min));
                lines.Add("  raw Max        " + Point(raw.Max));
                Transform transform = raw.Transform;
                lines.Add("  raw Transform  origin " + Point(transform.Origin));
                lines.Add("                 basisX " + Point(transform.BasisX, false));
                lines.Add("                 basisY " + Point(transform.BasisY, false));
                lines.Add("                 basisZ " + Point(transform.BasisZ, false));
                lines.Add("  Transform x Min " + Point(transform.OfPoint(raw.Min)));
                lines.Add("  Transform x Max " + Point(transform.OfPoint(raw.Max)));
            }
            catch (Exception err)
            {
                lines.Add("  raw CropBox    could not be read - " + err.Message);
            }
            if (curves != null && boxFrame != null)
            {
                double gap = Math.Max(Math.Abs(curves.Centre[0] - boxFrame.Centre[0]), Math.Abs(curves.Centre[1] - boxFrame.Centre[1]));
                lines.Add("  THE TWO DISAGREE BY " + P(gap, "F1") + " mm");
            }

            CropFrame frame = row.Frame;
            if (frame != null)
                lines.Add("USED             the " + (frame.Source ?? "?") + ": centre " + P(frame.Centre[0], "F1") + ", " + P(frame.Centre[1], "F1") + " mm, size " +
                          P(frame.HalfX * 2.0, "F1") + " x " + P(frame.HalfY * 2.0, "F1") + " mm");
            else
                lines.Add("USED             NO FRAME AT ALL - nothing can be built");

            lines.Add("");
            lines.Add("--- view range ---");
            try
            {
                var plan = view as ViewPlan;
                if (plan == null) throw new InvalidOperationException("not a plan view");
                PlanViewRange viewRange = plan.GetViewRange();
                foreach (var plane in new[] { PlanViewPlane.TopClipPlane, PlanViewPlane.CutPlane, PlanViewPlane.BottomClipPlane, PlanViewPlane.ViewDepthPlane })
                {
                    ElementId levelId = viewRange.GetLevelId(plane);
                    double planeOffset = viewRange.GetOffset(plane);
                    if (levelId == null || levelId.Value <= 0)
                    {
                        lines.Add(Pad(plane.ToString(), 16) + " unlimited (offset " + P(Mm(planeOffset), "F1") + " mm)");
                        continue;
                    }
                    var planeLevel = doc.GetElement(levelId) as Level;
                    double? b = C3dGeom.LevelModelZ(planeLevel);
                    lines.Add(Pad(plane.ToString(), 16) + " " + C3dModel.NameOf(planeLevel) + " + " + P(Mm(planeOffset), "F1") + " mm  =  " +
                              P(b != null ? Mm(b.Value) + Mm(planeOffset) : 0.0, "F1") + " mm");
                }
            }
            catch (Exception err)
            {
                lines.Add("could not be read - " + err.Message);
            }
            lines.Add("row range_mm     " + (row.RangeMm != null ? "(" + C3dGeom.Py(row.RangeMm[0]) + ", " + C3dGeom.Py(row.RangeMm[1]) + ")" : "None"));

            lines.Add("");
            lines.Add("--- what would be built ---");
            double[] band = C3dOps.BandFor(row, settings);
            double baseMm = band[0], top = band[1];
            lines.Add("band             " + P(baseMm, "F1") + " mm to " + P(top, "F1") + " mm   (height " + P(top - baseMm, "F1") + " mm)");
            lines.Add("band is sane     " + (C3dOps.SaneBand(band) ? "True" : "False"));
            if (frame != null)
            {
                bool inside = baseMm - 1.0 <= frame.Z && frame.Z <= top + 1.0;
                lines.Add("crop plane in it " + (inside ? "True" : "False") + (inside ? "" : "   <-- THE BAND AND THE MODEL ARE NOT ON THE SAME DATUM"));

                double[] extents = C3dGeom.ExtentsMm(frame, C3dCore.GetFloat(settings, "3d_xy_margin_mm", 0.0));
                lines.Add("3D box extents   " + P(extents[0], "F1") + ", " + P(extents[1], "F1") + " to " + P(extents[2], "F1") + ", " + P(extents[3], "F1") +
                          " mm (offsets from the centre)");
                try
                {
                    BoundingBoxXYZ box = C3dGeom.SectionBox(frame, extents, baseMm, top);
                    lines.Add("3D box Min       " + Point(box.Min));
                    lines.Add("3D box Max       " + Point(box.Max));
                    lines.Add("3D box transform origin " + Point(box.Transform.Origin));
                    int? turn = C3dGeom.QuarterTurn(frame.AxisX);
                    lines.Add("3D box quarter turn " + (turn != null ? turn.Value.ToString(C3dCore.Inv) : "None"));
                    lines.Add("3D box is axis aligned " + (turn != null ? "True" : "False"));
                    XYZ middle = C3dGeom.BoxCentre(box);
                    lines.Add("3D box centre    " + Point(middle));
                    double[] forward = C3dGeom.OrientationVector(C3dCore.Get(settings, "3d_orientation", "se_iso"),
                                                                 C3dCore.GetFloat(settings, "3d_pitch_degrees", C3dGeom.IsometricPitch));
                    double[] eye = C3dGeom.EyePointMm(new[] { Mm(middle.X), Mm(middle.Y), Mm(middle.Z) }, forward ?? new[] { 1.0, -1.0, 1.0 });
                    lines.Add("camera stands at " + P(eye[0], "F1") + ", " + P(eye[1], "F1") + ", " + P(eye[2], "F1") + " mm");
                }
                catch (Exception err)
                {
                    lines.Add("3D box           could not be built - " + err.Message);
                    lines.Add(err.ToString());
                }

                List<SectionSpec> specs = C3dGeom.SectionFrames(C3dGeom.ExtentsMm(frame, 0.0), row.XCount, row.YCount, baseMm, top,
                                                                C3dCore.GetFloat(settings, "sec_side_margin_mm", 250.0), row.FlipX, row.FlipY, row.Flips, row.Cuts);
                lines.Add("sections         " + specs.Count);
                foreach (SectionSpec spec in specs)
                {
                    try
                    {
                        XYZ point = C3dGeom.ToModel(frame, spec.Origin);
                        lines.Add("  " + Pad(spec.Label, 4) + " origin " + P(Mm(point.X), "F1") + ", " + P(Mm(point.Y), "F1") + ", " + P(Mm(point.Z), "F1") +
                                  " mm   looks " + spec.LookText() + "   " + P(spec.Width, "F0") + " wide x " + P(spec.Height, "F0") + " tall");
                    }
                    catch (Exception err)
                    {
                        lines.Add("  " + spec.Label + " could not be placed - " + err.Message);
                    }
                }
            }
            return lines;
        }

        // ------------------------------------------------------------------ why a view will or will not go on a sheet

        public static List<string> SheetBlock(Document doc, Dictionary<string, string> settings)
        {
            var lines = new List<string> { "", "=== SHEETS AND VIEWPORTS ===" };
            List<NamedItem> blocks = C3dModel.TitleBlocks(doc);
            lines.Add("title block types " + blocks.Count);
            foreach (NamedItem block in blocks.Take(8)) lines.Add("  " + block.Name);
            Dictionary<string, string> mapping = C3dCore.GetMap(settings, "sheet_titleblocks");
            lines.Add("mapped in settings " + (mapping.Count > 0 ? "{" + string.Join(", ", mapping.Select(p => "'" + p.Key + "': '" + p.Value + "'")) + "}" : "nothing"));
            string size = C3dCore.Get(settings, "sheet_size_default", "A1");
            NamedItem chosen = C3dModel.TitleBlockForSize(doc, size, mapping);
            lines.Add(size + " would use     " + (chosen != null ? chosen.Name : "NOTHING - a sheet cannot be made"));

            List<NamedItem> types = C3dModel.ViewportTypes(doc);
            lines.Add("viewport types    " + types.Count);
            foreach (NamedItem item in types.Take(8)) lines.Add("  " + item.Name);
            foreach (var pair in new[] { Tuple.Create("vp_type_callout", "callout"), Tuple.Create("vp_type_3d", "3D"), Tuple.Create("vp_type_section", "section") })
            {
                string set = C3dCore.Get(settings, pair.Item1);
                lines.Add("  set for the " + Pad(pair.Item2, 8) + " " + (string.IsNullOrEmpty(set) ? "(Revit's default)" : set));
            }

            lines.Add("");
            lines.Add("--- can a 3D view go on a sheet here ---");
            try
            {
                List<ViewSheet> sheets = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().ToList();
                List<View3D> threes = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().Where(v => !v.IsTemplate).ToList();
                lines.Add("sheets in project " + sheets.Count);
                lines.Add("3D views          " + threes.Count);
                if (sheets.Count > 0 && threes.Count > 0)
                {
                    ViewSheet sheet = sheets[0];
                    lines.Add("asking about      " + C3dModel.NameOf(threes[0]) + " onto " + sheet.SheetNumber);
                    var placedIds = new HashSet<long>();
                    try
                    {
                        foreach (Viewport vp in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>()) placedIds.Add(vp.ViewId.Value);
                    }
                    catch (Exception)
                    {
                    }
                    foreach (View3D view in threes.Take(5))
                    {
                        string answer;
                        try
                        {
                            answer = Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id) ? "True" : "False";
                        }
                        catch (Exception err)
                        {
                            answer = "threw - " + err.Message;
                        }
                        string name = C3dModel.NameOf(view);
                        if (name.Length > 40) name = name.Substring(0, 40);
                        lines.Add("  " + Pad(name, 40) + " " + answer + (placedIds.Contains(view.Id.Value) ? "  (already on a sheet)" : ""));
                    }
                }
            }
            catch (Exception err)
            {
                lines.Add("could not be asked - " + err.Message);
            }
            return lines;
        }

        // ------------------------------------------------------------------ the log

        public static List<string> LogBlock(int tail = 80)
        {
            var lines = new List<string> { "", "=== THE LAST " + tail + " LOG LINES ===" };
            try
            {
                string path = C3dCore.LogPath();
                if (!File.Exists(path))
                {
                    lines.Add("no log at " + path + " yet");
                    return lines;
                }
                string content;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, new UTF8Encoding(false)))
                    content = reader.ReadToEnd();
                string[] all = content.Replace("\r\n", "\n").Split('\n');
                int count = all.Length;
                if (count > 0 && all[count - 1].Length == 0) count -= 1;
                lines.AddRange(all.Take(count).Skip(Math.Max(0, count - tail)));
            }
            catch (Exception err)
            {
                lines.Add("the log could not be read - " + err.Message);
            }
            return lines;
        }

        /// <summary>The whole thing, as one block of text.</summary>
        public static string Report(Document doc, IList<C3dRow> rows, Dictionary<string, string> settings, ScanRoutes routes = null)
        {
            var lines = new List<string>
            {
                "RevoBIM Callout to 3D - debug report",
                "version " + C3dCore.Version,
                C3dCore.BuildInfo(),
                "all distances in model millimetres unless it says otherwise",
                "",
            };
            try
            {
                lines.AddRange(DocumentBlock(doc));
            }
            catch (Exception err)
            {
                lines.Add("the document block threw:");
                lines.Add(err.ToString());
            }

            if (routes != null)
            {
                lines.Add("");
                lines.Add("=== HOW THE CALLOUTS WERE FOUND ===");
                if (!string.IsNullOrEmpty(routes.ElevationSource))
                    lines.Add("level elevations read from " + routes.ElevationSource + "  {" +
                              string.Join(", ", routes.ElevationVotes.Select(p => "'" + p.Key + "': " + p.Value)) + "}");
                foreach (string key in new[] { "viewer", "reference", "marker", "type", "cropped" })
                    lines.Add(Pad(key, 12) + " " + routes.Counts[key]);
                if (routes.Lost > 0) lines.Add(Pad("lost", 12) + " " + routes.Lost);
                foreach (var pair in routes.Ms)
                    lines.Add(Pad(pair.Key, 12) + " " + P(pair.Value, "F0") + " ms" + (pair.Value < 0 ? "  (skipped)" : ""));
            }

            foreach (C3dRow row in rows.Take(5))
            {
                try
                {
                    lines.AddRange(CalloutBlock(doc, row, settings));
                }
                catch (Exception err)
                {
                    lines.Add("the block for " + row.Name + " threw:");
                    lines.Add(err.ToString());
                }
            }
            if (rows.Count > 5)
            {
                lines.Add("");
                lines.Add("(" + (rows.Count - 5) + " more callout(s) not listed - tick fewer to see them)");
            }

            try
            {
                lines.AddRange(SheetBlock(doc, settings));
            }
            catch (Exception err)
            {
                lines.Add("the sheet block threw:");
                lines.Add(err.ToString());
            }

            lines.Add("");
            lines.Add("=== THE EASTER EGG ===");
            lines.Add("three slow clicks on the RevoBIM logo open the RevoBIM Arcade (RevoBIM.Helpers.EggHook)");

            lines.AddRange(LogBlock());
            return string.Join("\n", lines);
        }
    }
}
