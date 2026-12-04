using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevoBIM.Tools.CalloutTo3D
{
    /// <summary>The callout's crop, flattened into model space (millimetres). Port of the frame dict of c3d_geom.crop_frame.</summary>
    public sealed class CropFrame
    {
        public Transform Transform;
        public string Source = "crop box";
        public double[] Centre = { 0.0, 0.0 };
        public double Z;
        public double HalfX;
        public double HalfY;
        public double[] AxisX = { 1.0, 0.0 };
        public double[] AxisY = { 0.0, 1.0 };
        public bool Rotated;
    }

    /// <summary>One cell on a sheet: x, y, width, height in sheet mm from the bottom left.</summary>
    public sealed class SheetLayout
    {
        public double[] Callout;
        public double[] ThreeD;
        public List<double[]> X = new List<double[]>();
        public List<double[]> Y = new List<double[]>();
        public bool Overflow;
        public bool TooWide;

        public SheetLayout Copy()
        {
            return new SheetLayout { Callout = Callout, ThreeD = ThreeD, X = new List<double[]>(X), Y = new List<double[]>(Y), Overflow = Overflow, TooWide = TooWide };
        }
    }

    /// <summary>One section the run will cut, in the callout's own frame (port of the dicts of section_frames).</summary>
    public sealed class SectionSpec
    {
        public string Axis;
        public int Index;
        public string Label;
        public bool Flipped;
        public double[] Origin;
        public double[] Look;
        public double Width;
        public double Height;
        public double Station;

        public string LookText()
        {
            return "(" + C3dGeom.Py(Look[0]) + ", " + C3dGeom.Py(Look[1]) + ", " + C3dGeom.Py(Look[2]) + ")";
        }
    }

    /// <summary>
    /// Callout to 3D - the geometry. Port of c3d_geom.py: the maths in plain functions over arrays (millimetres unless
    /// the name says feet), the thin Revit wrappers at the bottom.
    /// </summary>
    public static class C3dGeom
    {
        internal static string Py(double v)
        {
            return v == Math.Floor(v) ? v.ToString("0.0", C3dCore.Inv) : v.ToString("R", C3dCore.Inv);
        }

        // ------------------------------------------------------------------ cut positions

        /// <summary>Evenly spaced cut positions across a span, none on an edge: (i + 1) / (count + 1).</summary>
        public static List<double> SectionStations(int count, double low, double high)
        {
            var output = new List<double>();
            if (count <= 0) return output;
            double span = high - low;
            for (int i = 0; i < count; i++) output.Add(low + span * ((i + 1) / (double)(count + 1)));
            return output;
        }

        public const double CutLimit = 0.02;

        public static double? ClampCut(double? fraction)
        {
            if (fraction == null || double.IsNaN(fraction.Value)) return null;
            return Math.Max(CutLimit, Math.Min(1.0 - CutLimit, fraction.Value));
        }

        /// <summary>The cut positions, with any dragged in the preview where they were left (kept as a fraction of the span).</summary>
        public static List<double> StationsFor(int count, double low, double high, string prefix, IDictionary<string, double> cuts)
        {
            List<double> even = SectionStations(count, low, high);
            double span = high - low;
            var output = new List<double>();
            for (int i = 0; i < even.Count; i++)
            {
                double raw;
                double? moved = cuts != null && cuts.TryGetValue(prefix + (i + 1), out raw) ? ClampCut(raw) : null;
                output.Add(moved != null ? low + span * moved.Value : even[i]);
            }
            return output;
        }

        public static double CutFraction(double value, double low, double high)
        {
            double span = high - low;
            if (Math.Abs(span) < 1e-9) return 0.5;
            return ClampCut((value - low) / span).Value;
        }

        /// <summary>A grid's line in a section, cut down to the crop's top and bottom; each end keeps its own side.</summary>
        public static double[][] GridEnds(double[] start, double[] end, double zLow, double zHigh)
        {
            if (start[2] >= end[2])
                return new[] { new[] { start[0], start[1], zHigh }, new[] { end[0], end[1], zLow } };
            return new[] { new[] { start[0], start[1], zLow }, new[] { end[0], end[1], zHigh } };
        }

        /// <summary>How far to move a viewport title so it sits `gap` under the view's box, level with its left edge.</summary>
        public static double[] LabelShift(double[][] box, double[][] label, double gap)
        {
            return new[] { box[0][0] - label[0][0], (box[0][1] - gap) - label[1][1] };
        }

        /// <summary>Where the top of the 3D box and the sections goes; the offset is not applied to the fixed height.</summary>
        public static double TopZMm(string rule, double baseMm, double? nextLevelMm, double fixedMm, double offsetMm = 0.0)
        {
            rule = (string.IsNullOrEmpty(rule) ? "next_level" : rule).Trim().ToLowerInvariant();
            double fixedTop = baseMm + fixedMm;
            if (rule == "fixed") return fixedTop;
            if (nextLevelMm != null && nextLevelMm.Value > baseMm + 1.0)
            {
                double top = nextLevelMm.Value + offsetMm;
                return top > baseMm + 1.0 ? top : fixedTop;
            }
            return fixedTop;
        }

        // ------------------------------------------------------------------ sheet layouts

        public static readonly string[][] LayoutPresets =
        {
            new[] { "columns", "Plan top left, 3D top right", "X sections down the left, Y sections down the right" },
            new[] { "mirror", "3D top left, plan top right", "Y sections down the left, X sections down the right" },
            new[] { "rows", "Plan top left, 3D top right", "every section in rows underneath, left to right" },
            new[] { "plan_left", "Plan and 3D down the left", "every section stacked down the right" },
        };

        public static List<string> PresetKeys()
        {
            return LayoutPresets.Select(p => p[0]).ToList();
        }

        public static string[] PresetLabel(string key)
        {
            foreach (string[] p in LayoutPresets)
                if (p[0] == key) return new[] { p[1], p[2] };
            return new[] { LayoutPresets[0][1], LayoutPresets[0][2] };
        }

        public static string NextPreset(string key, int step = 1)
        {
            List<string> keys = PresetKeys();
            int index = keys.IndexOf(key);
            if (index < 0) index = 0;
            int n = keys.Count;
            return keys[((index + step) % n + n) % n];
        }

        private static double[] Cell(double x, double y, double w, double h) { return new[] { x, y, w, h }; }

        private static SheetLayout RowsLayout(double[] usable, double[] callout, double[] threeD, IList<double[]> xCells, IList<double[]> yCells,
                                              double gap, double sectionGap)
        {
            double left = usable[0], bottom = usable[1], width = usable[2], height = usable[3];
            double topY = bottom + height;
            double calloutW = callout != null ? callout[0] : 0.0, calloutH = callout != null ? callout[1] : 0.0;
            double threeW = threeD != null ? threeD[0] : 0.0, threeH = threeD != null ? threeD[1] : 0.0;
            double threeX = callout != null ? left + calloutW + gap : left;
            var output = new SheetLayout
            {
                Callout = callout != null ? Cell(left, topY - calloutH, calloutW, calloutH) : null,
                ThreeD = threeD != null ? Cell(threeX, topY - threeH, threeW, threeH) : null,
                TooWide = threeX + threeW > left + width + 0.001,
            };
            double rowHeight = Math.Max(calloutH, threeH);
            double y = rowHeight != 0 ? topY - rowHeight - gap : topY;
            double x = left;
            double tallest = 0.0;
            var every = xCells.Select(c => new KeyValuePair<string, double[]>("x", c))
                              .Concat(yCells.Select(c => new KeyValuePair<string, double[]>("y", c))).ToList();
            foreach (var item in every)
            {
                double cellW = item.Value[0], cellH = item.Value[1];
                if (x > left + 0.001 && x + cellW > left + width + 0.001)
                {
                    y -= tallest + sectionGap;
                    x = left;
                    tallest = 0.0;
                }
                (item.Key == "x" ? output.X : output.Y).Add(Cell(x, y - cellH, cellW, cellH));
                x += cellW + sectionGap;
                tallest = Math.Max(tallest, cellH);
            }
            var lowest = output.X.Concat(output.Y).Select(c => c[1]).ToList();
            output.Overflow = lowest.Count > 0 && lowest.Min() < bottom - 0.001;
            return output;
        }

        private static SheetLayout PlanLeftLayout(double[] usable, double[] callout, double[] threeD, IList<double[]> xCells, IList<double[]> yCells,
                                                  double gap, double sectionGap, double minGap)
        {
            double left = usable[0], bottom = usable[1], width = usable[2], height = usable[3];
            double topY = bottom + height;
            double calloutW = callout != null ? callout[0] : 0.0, calloutH = callout != null ? callout[1] : 0.0;
            double threeW = threeD != null ? threeD[0] : 0.0, threeH = threeD != null ? threeD[1] : 0.0;
            double threeTop = topY - calloutH - (callout != null ? gap : 0.0);
            double columnX = left + Math.Max(calloutW, threeW) + gap;
            var every = xCells.Concat(yCells).ToList();
            double gapUsed;
            bool over;
            List<double[]> places = ColumnStack(every, topY, bottom, sectionGap, minGap, out gapUsed, out over);
            List<double[]> cells = places.Select(p => Cell(columnX, p[1], p[2], p[3])).ToList();
            double widest = every.Count > 0 ? every.Max(c => c[0]) : 0.0;
            return new SheetLayout
            {
                Callout = callout != null ? Cell(left, topY - calloutH, calloutW, calloutH) : null,
                ThreeD = threeD != null ? Cell(left, threeTop - threeH, threeW, threeH) : null,
                X = cells.Take(xCells.Count).ToList(),
                Y = cells.Skip(xCells.Count).ToList(),
                Overflow = over || (threeD != null && threeTop - threeH < bottom - 0.001),
                TooWide = columnX + widest > left + width + 0.001,
            };
        }

        /// <summary>The cells for a preset. An unknown preset falls back to the columns.</summary>
        public static SheetLayout LayoutFor(string preset, double[] usable, double[] callout, double[] threeD, IList<double[]> xCells,
                                            IList<double[]> yCells, double gapMm, double sectionGapMm, double minGapMm = 2.0)
        {
            if (!PresetKeys().Contains(preset)) preset = "columns";
            if (preset == "rows") return RowsLayout(usable, callout, threeD, xCells, yCells, gapMm, sectionGapMm);
            if (preset == "plan_left") return PlanLeftLayout(usable, callout, threeD, xCells, yCells, gapMm, sectionGapMm, minGapMm);
            if (preset == "mirror")
            {
                SheetLayout output = TwoColumnLayout(usable, threeD, callout, yCells, xCells, gapMm, sectionGapMm, minGapMm);
                double[] c = output.Callout;
                output.Callout = output.ThreeD;
                output.ThreeD = c;
                List<double[]> x = output.X;
                output.X = output.Y;
                output.Y = x;
                return output;
            }
            return TwoColumnLayout(usable, callout, threeD, xCells, yCells, gapMm, sectionGapMm, minGapMm);
        }

        /// <summary>Every placed cell by role: callout, 3d, X1.., Y1..</summary>
        public static List<KeyValuePair<string, double[]>> LayoutRoles(SheetLayout layout)
        {
            var output = new List<KeyValuePair<string, double[]>>();
            if (layout.Callout != null) output.Add(new KeyValuePair<string, double[]>("callout", layout.Callout));
            if (layout.ThreeD != null) output.Add(new KeyValuePair<string, double[]>("3d", layout.ThreeD));
            for (int i = 0; i < layout.X.Count; i++)
                if (layout.X[i] != null) output.Add(new KeyValuePair<string, double[]>("X" + (i + 1), layout.X[i]));
            for (int i = 0; i < layout.Y.Count; i++)
                if (layout.Y[i] != null) output.Add(new KeyValuePair<string, double[]>("Y" + (i + 1), layout.Y[i]));
            return output;
        }

        /// <summary>Whether anything sits off the usable area once boxes have been moved.</summary>
        public static SheetLayout RecheckFit(SheetLayout layout, double[] usable)
        {
            double left = usable[0], bottom = usable[1], width = usable[2];
            SheetLayout output = layout.Copy();
            var cells = LayoutRoles(layout).Select(r => r.Value).ToList();
            output.Overflow = cells.Any(c => c[1] < bottom - 0.5);
            output.TooWide = cells.Any(c => c[0] + c[2] > left + width + 0.5);
            return output;
        }

        /// <summary>A custom setout is kept from the paper's own corner; moved onto the title block's real corner.</summary>
        public static Dictionary<string, double[]> ShiftMoves(Dictionary<string, double[]> moves, double ox, double oy)
        {
            var output = new Dictionary<string, double[]>();
            foreach (var entry in moves ?? new Dictionary<string, double[]>()) output[entry.Key] = new[] { entry.Value[0] + ox, entry.Value[1] + oy };
            return output;
        }

        /// <summary>Put any viewport dragged in the preview where it was left: the cell keeps its size, centred there.</summary>
        public static SheetLayout ApplyMoves(SheetLayout layout, Dictionary<string, double[]> moves)
        {
            if (moves == null || moves.Count == 0) return layout;
            SheetLayout output = layout.Copy();
            Func<string, double[], double[]> moved = (role, cell) =>
            {
                double[] centre;
                if (cell == null || !moves.TryGetValue(role, out centre)) return cell;
                return Cell(centre[0] - cell[2] / 2.0, centre[1] - cell[3] / 2.0, cell[2], cell[3]);
            };
            output.Callout = moved("callout", layout.Callout);
            output.ThreeD = moved("3d", layout.ThreeD);
            output.X = layout.X.Select((c, i) => moved("X" + (i + 1), c)).ToList();
            output.Y = layout.Y.Select((c, i) => moved("Y" + (i + 1), c)).ToList();
            return output;
        }

        /// <summary>Estimated printed sizes for the preview, in sheet mm: callout, 3d, and one size per X and Y section.</summary>
        public sealed class SizeGuess
        {
            public double[] Callout;
            public double[] ThreeD;
            public List<double[]> X = new List<double[]>();
            public List<double[]> Y = new List<double[]>();
        }

        public static SizeGuess EstimateSizes(double halfX, double halfY, double bandMm, double scale, double sideMarginMm, int xCount, int yCount,
                                              double titleMm = 14.0, double cropMarginMm = 150.0, double? sectionScale = null, double? threeDScale = null)
        {
            scale = Math.Max(1.0, scale > 0 ? scale : 50);
            double widthX = 2.0 * halfX, widthY = 2.0 * halfY;
            double band = Math.Max(1.0, bandMm);
            double margin = sideMarginMm;
            var plan = new[] { widthX / scale, widthY / scale + titleMm };
            double isoW = (widthX + widthY) * 0.8660 + 2.0 * cropMarginMm;
            double isoH = (widthX + widthY) * 0.5 + band + 2.0 * cropMarginMm;
            double iso = threeDScale != null && threeDScale.Value != 0 ? Math.Max(1.0, threeDScale.Value) : scale;
            var three = new[] { isoW / iso, isoH / iso + titleMm };
            double cut = sectionScale != null && sectionScale.Value != 0 ? Math.Max(1.0, sectionScale.Value) : scale;
            var xCell = new[] { (widthX + 2.0 * margin) / cut, band / cut + titleMm };
            var yCell = new[] { (widthY + 2.0 * margin) / cut, band / cut + titleMm };
            var guess = new SizeGuess { Callout = plan, ThreeD = three };
            for (int i = 0; i < Math.Max(0, xCount); i++) guess.X.Add(xCell);
            for (int i = 0; i < Math.Max(0, yCount); i++) guess.Y.Add(yCell);
            return guess;
        }

        /// <summary>How a sheet sits in a preview canvas: (pixels per mm, left, top), fitted whole and centred.</summary>
        public static double[] SheetFit(double sheetW, double sheetH, double canvasW, double canvasH, double pad = 14.0)
        {
            sheetW = Math.Max(1.0, sheetW);
            sheetH = Math.Max(1.0, sheetH);
            double roomW = Math.Max(1.0, canvasW - 2.0 * pad);
            double roomH = Math.Max(1.0, canvasH - 2.0 * pad);
            double k = Math.Min(roomW / sheetW, roomH / sheetH);
            return new[] { k, (canvasW - sheetW * k) / 2.0, (canvasH - sheetH * k) / 2.0 };
        }

        public static double[] ToCanvas(double[] fit, double sheetH, double xMm, double yMm)
        {
            return new[] { fit[1] + xMm * fit[0], fit[2] + (sheetH - yMm) * fit[0] };
        }

        public static double[] FromCanvas(double[] fit, double sheetH, double xPx, double yPx)
        {
            double k = fit[0] != 0 ? fit[0] : 1.0;
            return new[] { (xPx - fit[1]) / k, sheetH - (yPx - fit[2]) / k };
        }

        /// <summary>Where a dragged box may end up: wholly on the paper, its centre on a whole millimetre.</summary>
        public static double[] ClampCentre(double[] cell, double[] centre, double sheetW, double sheetH, double snapMm = 1.0)
        {
            double halfW = Math.Min(cell[2], sheetW) / 2.0;
            double halfH = Math.Min(cell[3], sheetH) / 2.0;
            double x = Math.Min(Math.Max(centre[0], halfW), sheetW - halfW);
            double y = Math.Min(Math.Max(centre[1], halfH), sheetH - halfH);
            if (snapMm > 0)
            {
                x = Math.Round(x / snapMm, MidpointRounding.AwayFromZero) * snapMm;
                y = Math.Round(y / snapMm, MidpointRounding.AwayFromZero) * snapMm;
                x = Math.Min(Math.Max(x, halfW), sheetW - halfW);
                y = Math.Min(Math.Max(y, halfH), sheetH - halfH);
            }
            return new[] { x, y };
        }

        /// <summary>Every pair of placed cells that overlap, by role.</summary>
        public static List<string[]> Overlaps(SheetLayout layout)
        {
            var roles = LayoutRoles(layout);
            var output = new List<string[]>();
            for (int i = 0; i < roles.Count; i++)
            {
                double[] a = roles[i].Value;
                for (int j = i + 1; j < roles.Count; j++)
                {
                    double[] b = roles[j].Value;
                    if (a[0] < b[0] + b[2] - 0.001 && b[0] < a[0] + a[2] - 0.001 && a[1] < b[1] + b[3] - 0.001 && b[1] < a[1] + a[3] - 0.001)
                        output.Add(new[] { roles[i].Key, roles[j].Key });
                }
            }
            return output;
        }

        /// <summary>A preset drawn with stand-in sizes, for its card in the cycler.</summary>
        public static SheetLayout ThumbnailLayout(string preset, int xCount = 2, int yCount = 2, double sheetW = 841.0, double sheetH = 594.0)
        {
            var usable = new[] { 20.0, 20.0, sheetW - 40.0, sheetH - 40.0 };
            var section = new[] { 240.0, 60.0 };
            return LayoutFor(preset, usable, new[] { 240.0, 170.0 }, new[] { 230.0, 170.0 },
                             Enumerable.Repeat(section, xCount).ToList(), Enumerable.Repeat(section, yCount).ToList(), 12.0, 6.0, 2.0);
        }

        /// <summary>Where a room tag goes in a section, in the crop box's own frame; null when the section does not cut the room.</summary>
        public static double[] RoomTagSpot(IList<double[]> corners, double[] cropMin, double[] cropMax, double lift, double inset = 0.0)
        {
            double lowX = Math.Max(corners.Min(c => c[0]), cropMin[0]), highX = Math.Min(corners.Max(c => c[0]), cropMax[0]);
            double lowY = Math.Max(corners.Min(c => c[1]), cropMin[1]), highY = Math.Min(corners.Max(c => c[1]), cropMax[1]);
            double lowZ = Math.Max(corners.Min(c => c[2]), cropMin[2]), highZ = Math.Min(corners.Max(c => c[2]), cropMax[2]);
            if (highX <= lowX || highY <= lowY || highZ < lowZ) return null;
            double x = (lowX + highX) / 2.0;
            double y = lowY + Math.Min(lift, (highY - lowY) / 2.0);
            y = Math.Min(Math.Max(y, cropMin[1] + inset), cropMax[1] - inset);
            return new[] { x, y };
        }

        public static List<double[]> BoxCorners(double[] low, double[] high)
        {
            var output = new List<double[]>();
            foreach (double x in new[] { low[0], high[0] })
                foreach (double y in new[] { low[1], high[1] })
                    foreach (double z in new[] { low[2], high[2] })
                        output.Add(new[] { x, y, z });
            return output;
        }

        /// <summary>A viewport's footprint, title included: width, height, and the offset of its middle from the box centre.</summary>
        public sealed class Footprint
        {
            public double Width, Height, OffsetX, OffsetY;
        }

        public static Footprint FootprintMm(double[][] box, double[][] label, double[] centre, double padMm = 0.0)
        {
            double lowX = box[0][0], lowY = box[0][1], highX = box[1][0], highY = box[1][1];
            if (label != null)
            {
                lowX = Math.Min(lowX, label[0][0]);
                lowY = Math.Min(lowY, label[0][1]);
                highX = Math.Max(highX, label[1][0]);
                highY = Math.Max(highY, label[1][1]);
            }
            lowX -= padMm;
            lowY -= padMm;
            highX += padMm;
            highY += padMm;
            return new Footprint
            {
                Width = highX - lowX,
                Height = highY - lowY,
                OffsetX = (lowX + highX) / 2.0 - centre[0],
                OffsetY = (lowY + highY) / 2.0 - centre[1],
            };
        }

        public static double[] CellCentre(double[] cell)
        {
            return new[] { cell[0] + cell[2] / 2.0, cell[1] + cell[3] / 2.0 };
        }

        /// <summary>Every section the run will cut, in the callout's own frame. `per` turns one section round on top of its axis.</summary>
        public static List<SectionSpec> SectionFrames(double[] extentsMm, int xCount, int yCount, double baseMm, double topMm,
                                                      double sideMarginMm = 250.0, bool flipX = false, bool flipY = false,
                                                      IDictionary<string, bool> per = null, IDictionary<string, double> cuts = null)
        {
            double x0 = extentsMm[0], y0 = extentsMm[1], x1 = extentsMm[2], y1 = extentsMm[3];
            double height = topMm - baseMm;
            double midZ = (topMm + baseMm) / 2.0;
            var frames = new List<SectionSpec>();
            Func<string, bool, bool> flippedFor = (label, axisFlip) =>
            {
                bool one;
                if (per == null || !per.TryGetValue(label, out one)) return axisFlip;
                return axisFlip != one;
            };

            List<double> xs = StationsFor(xCount, y0, y1, "X", cuts);
            for (int i = 0; i < xs.Count; i++)
            {
                string label = "X" + (i + 1);
                bool flipped = flippedFor(label, flipX);
                frames.Add(new SectionSpec
                {
                    Axis = "X", Index = i + 1, Label = label, Flipped = flipped,
                    Origin = new[] { (x0 + x1) / 2.0, xs[i], midZ },
                    Look = flipped ? new[] { 0.0, -1.0, 0.0 } : new[] { 0.0, 1.0, 0.0 },
                    Width = (x1 - x0) + 2.0 * sideMarginMm, Height = height, Station = xs[i],
                });
            }
            List<double> ys = StationsFor(yCount, x0, x1, "Y", cuts);
            for (int i = 0; i < ys.Count; i++)
            {
                string label = "Y" + (i + 1);
                bool flipped = flippedFor(label, flipY);
                frames.Add(new SectionSpec
                {
                    Axis = "Y", Index = i + 1, Label = label, Flipped = flipped,
                    Origin = new[] { ys[i], (y0 + y1) / 2.0, midZ },
                    Look = flipped ? new[] { 1.0, 0.0, 0.0 } : new[] { -1.0, 0.0, 0.0 },
                    Width = (y1 - y0) + 2.0 * sideMarginMm, Height = height, Station = ys[i],
                });
            }
            return frames;
        }

        /// <summary>Stack (width, height) boxes down a column from topY, the gap squeezed to no less than minGap. Places have x = NaN.</summary>
        public static List<double[]> ColumnStack(IList<double[]> cells, double topY, double bottom, double gapMm, double minGapMm,
                                                 out double gapUsed, out bool overflow)
        {
            var places = new List<double[]>();
            gapUsed = gapMm;
            overflow = false;
            if (cells.Count == 0) return places;
            double gap = gapMm;
            double available = topY - bottom;
            double total = cells.Sum(c => c[1]);
            int joints = cells.Count - 1;
            if (joints > 0 && total + joints * gap > available) gap = Math.Max(minGapMm, (available - total) / joints);
            double y = topY;
            foreach (double[] c in cells)
            {
                places.Add(new[] { double.NaN, y - c[1], c[0], c[1] });
                y -= c[1] + gap;
            }
            gapUsed = gap;
            overflow = places.Min(p => p[1]) < bottom - 0.001;
            return places;
        }

        /// <summary>Plan and 3D across the top, X sections down the left, Y sections down the right.</summary>
        public static SheetLayout TwoColumnLayout(double[] usable, double[] callout, double[] threeD, IList<double[]> xCells, IList<double[]> yCells,
                                                  double gapMm, double sectionGapMm, double minGapMm = 2.0)
        {
            double left = usable[0], bottom = usable[1], width = usable[2], height = usable[3];
            double gap = gapMm;
            double topY = bottom + height;
            double calloutW = callout != null ? callout[0] : 0.0, calloutH = callout != null ? callout[1] : 0.0;
            double threeW = threeD != null ? threeD[0] : 0.0, threeH = threeD != null ? threeD[1] : 0.0;
            double widestX = xCells.Count > 0 ? xCells.Max(c => c[0]) : 0.0;
            double widestY = yCells.Count > 0 ? yCells.Max(c => c[0]) : 0.0;
            double leftColumn = Math.Max(calloutW, widestX);
            double rightX = (threeD != null || yCells.Count > 0) ? left + leftColumn + gap : left;
            var output = new SheetLayout
            {
                Callout = callout != null ? Cell(left, topY - calloutH, calloutW, calloutH) : null,
                ThreeD = threeD != null ? Cell(rightX, topY - threeH, threeW, threeH) : null,
                TooWide = (rightX + Math.Max(threeW, widestY)) > left + width + 0.001,
            };
            double rowHeight = Math.Max(calloutH, threeH);
            double columnTop = rowHeight != 0 ? topY - rowHeight - gap : topY;
            foreach (var column in new[] { new { Key = "x", Cells = xCells, X = left }, new { Key = "y", Cells = yCells, X = rightX } })
            {
                double used;
                bool over;
                List<double[]> places = ColumnStack(column.Cells, columnTop, bottom, sectionGapMm, minGapMm, out used, out over);
                List<double[]> placed = places.Select(p => Cell(column.X, p[1], p[2], p[3])).ToList();
                if (column.Key == "x") output.X = placed;
                else output.Y = placed;
                output.Overflow = output.Overflow || over;
            }
            return output;
        }

        // ------------------------------------------------------------------ Revit wrappers

        /// <summary>The level's elevation in internal (model) coordinates, in feet. Which property is the internal one is passed in.</summary>
        public static double? LevelModelZ(Level level, string source = "Elevation")
        {
            if (level == null) return null;
            string[] order = source == "ProjectElevation" ? new[] { "ProjectElevation", "Elevation" } : new[] { "Elevation", "ProjectElevation" };
            foreach (string attribute in order)
            {
                try
                {
                    return attribute == "Elevation" ? level.Elevation : level.ProjectElevation;
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        private static readonly HashSet<long> DisagreementSaid = new HashSet<long>();

        /// <summary>The callout's crop rectangle in model space: the crop region's curves first, CropBox as the fallback.</summary>
        public static CropFrame GetCropFrame(View view, Dictionary<long, CropFrame> cache = null)
        {
            long? key = null;
            try
            {
                key = view.Id.Value;
            }
            catch (Exception)
            {
            }
            CropFrame cached;
            if (cache != null && key != null && cache.TryGetValue(key.Value, out cached)) return cached;

            CropFrame fromCurves = FrameFromCropShape(view);
            CropFrame fromBox = FrameFromCropBox(view);
            if (fromCurves != null && fromBox != null && key != null && !DisagreementSaid.Contains(key.Value))
            {
                double gap = Math.Max(Math.Abs(fromCurves.Centre[0] - fromBox.Centre[0]), Math.Abs(fromCurves.Centre[1] - fromBox.Centre[1]));
                if (gap > 1.0)
                {
                    DisagreementSaid.Add(key.Value);
                    C3dCore.Log("crop region and crop box disagree by " + C3dCore.F0(gap) + "mm: curves say " + C3dCore.F0(fromCurves.Centre[0]) + ", " +
                                C3dCore.F0(fromCurves.Centre[1]) + " and the box says " + C3dCore.F0(fromBox.Centre[0]) + ", " +
                                C3dCore.F0(fromBox.Centre[1]) + " - the curves are used");
                }
            }
            CropFrame frame = fromCurves ?? fromBox;
            if (cache != null && key != null) cache[key.Value] = frame;
            return frame;
        }

        /// <summary>The crop region as model-space curves: no transform question attached.</summary>
        public static CropFrame FrameFromCropShape(View view)
        {
            IList<CurveLoop> loops;
            try
            {
                loops = view.GetCropRegionShapeManager().GetCropShape();
            }
            catch (Exception)
            {
                return null;
            }
            var points = new List<XYZ>();
            try
            {
                foreach (CurveLoop loop in loops ?? new List<CurveLoop>())
                    foreach (Curve curve in loop)
                    {
                        try
                        {
                            points.Add(curve.GetEndPoint(0));
                            points.Add(curve.GetEndPoint(1));
                        }
                        catch (Exception)
                        {
                        }
                    }
            }
            catch (Exception)
            {
                return null;
            }
            if (points.Count < 3) return null;

            double[] axisX = { 1.0, 0.0 };
            double longest = 0.0;
            try
            {
                foreach (CurveLoop loop in loops)
                    foreach (Curve curve in loop)
                    {
                        XYZ start, end;
                        try
                        {
                            start = curve.GetEndPoint(0);
                            end = curve.GetEndPoint(1);
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        double length = Math.Sqrt(Math.Pow(end.X - start.X, 2) + Math.Pow(end.Y - start.Y, 2));
                        if (length > longest)
                        {
                            longest = length;
                            axisX = FlatUnit(end.X - start.X, end.Y - start.Y);
                        }
                    }
            }
            catch (Exception)
            {
            }
            double[] axisY = { -axisX[1], axisX[0] };

            var us = new List<double>();
            var vs = new List<double>();
            var zs = new List<double>();
            foreach (XYZ point in points)
            {
                double x = C3dCore.FtToMm(point.X), y = C3dCore.FtToMm(point.Y);
                zs.Add(C3dCore.FtToMm(point.Z));
                us.Add(x * axisX[0] + y * axisX[1]);
                vs.Add(x * axisY[0] + y * axisY[1]);
            }
            if (us.Count == 0) return null;
            double midU = (us.Min() + us.Max()) / 2.0, midV = (vs.Min() + vs.Max()) / 2.0;
            return new CropFrame
            {
                Transform = null,
                Source = "crop region",
                Centre = new[] { midU * axisX[0] + midV * axisY[0], midU * axisX[1] + midV * axisY[1] },
                Z = zs.Count > 0 ? zs.Average() : 0.0,
                HalfX = (us.Max() - us.Min()) / 2.0,
                HalfY = (vs.Max() - vs.Min()) / 2.0,
                AxisX = axisX,
                AxisY = axisY,
                Rotated = Math.Abs(axisX[1]) > 1.0e-6,
            };
        }

        public static CropFrame FrameFromCropBox(View view)
        {
            BoundingBoxXYZ box;
            try
            {
                box = view.CropBox;
            }
            catch (Exception)
            {
                return null;
            }
            if (box == null) return null;
            try
            {
                Transform transform = box.Transform;
                XYZ low = box.Min, high = box.Max;
                XYZ centreLocal = new XYZ((low.X + high.X) / 2.0, (low.Y + high.Y) / 2.0, 0.0);
                XYZ centre;
                try
                {
                    centre = transform.OfPoint(centreLocal);
                }
                catch (Exception)
                {
                    centre = centreLocal;
                }
                XYZ basisX;
                try
                {
                    basisX = transform.OfVector(new XYZ(1.0, 0.0, 0.0));
                }
                catch (Exception)
                {
                    basisX = new XYZ(1.0, 0.0, 0.0);
                }
                double[] axisX = FlatUnit(basisX.X, basisX.Y);
                double elevation;
                try
                {
                    elevation = C3dCore.FtToMm(transform.Origin.Z);
                }
                catch (Exception)
                {
                    elevation = 0.0;
                }
                return new CropFrame
                {
                    Transform = transform,
                    Source = "crop box",
                    Centre = new[] { C3dCore.FtToMm(centre.X), C3dCore.FtToMm(centre.Y) },
                    Z = elevation,
                    HalfX = Math.Abs(C3dCore.FtToMm(high.X - low.X)) / 2.0,
                    HalfY = Math.Abs(C3dCore.FtToMm(high.Y - low.Y)) / 2.0,
                    AxisX = axisX,
                    AxisY = new[] { -axisX[1], axisX[0] },
                    Rotated = Math.Abs(axisX[1]) > 1.0e-6,
                };
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>0, 90, 180 or 270 when the callout is square to the project to within a whisker; null when it is at an angle.</summary>
        public static int? QuarterTurn(double[] axisX, double tolerance = 1.0e-4)
        {
            if (axisX == null) return 0;
            double x = axisX[0], y = axisX[1];
            var turns = new[] { new { D = 0, X = 1.0, Y = 0.0 }, new { D = 90, X = 0.0, Y = 1.0 }, new { D = 180, X = -1.0, Y = 0.0 }, new { D = 270, X = 0.0, Y = -1.0 } };
            foreach (var t in turns)
                if (Math.Abs(x - t.X) <= tolerance && Math.Abs(y - t.Y) <= tolerance) return t.D;
            return null;
        }

        public static double[] FlatUnit(double x, double y)
        {
            double length = Math.Sqrt(x * x + y * y);
            if (length < 1.0e-9) return new[] { 1.0, 0.0 };
            return new[] { x / length, y / length };
        }

        /// <summary>The callout rectangle as offsets from its own centre, in millimetres.</summary>
        public static double[] ExtentsMm(CropFrame frame, double marginMm = 0.0)
        {
            if (frame == null) return null;
            double halfX = frame.HalfX + marginMm, halfY = frame.HalfY + marginMm;
            return new[] { -halfX, -halfY, halfX, halfY };
        }

        /// <summary>A BoundingBoxXYZ for View3D.SetSectionBox: identity transform for a callout square to the project (quarter turns taken out), else rotated.</summary>
        public static BoundingBoxXYZ SectionBox(CropFrame frame, double[] extents, double baseMm, double topMm)
        {
            double x0 = extents[0], y0 = extents[1], x1 = extents[2], y1 = extents[3];
            double[] centre = frame.Centre ?? new[] { 0.0, 0.0 };
            double[] axisX = frame.AxisX ?? new[] { 1.0, 0.0 };
            var box = new BoundingBoxXYZ();
            int? turn = QuarterTurn(axisX);
            if (turn != null)
            {
                if (turn == 90 || turn == 270)
                {
                    double a = x0, b = x1;
                    x0 = y0;
                    y0 = a;
                    x1 = y1;
                    y1 = b;
                }
                box.Transform = Transform.Identity;
                box.Min = new XYZ(C3dCore.MmToFt(centre[0] + Math.Min(x0, x1)), C3dCore.MmToFt(centre[1] + Math.Min(y0, y1)), C3dCore.MmToFt(baseMm));
                box.Max = new XYZ(C3dCore.MmToFt(centre[0] + Math.Max(x0, x1)), C3dCore.MmToFt(centre[1] + Math.Max(y0, y1)), C3dCore.MmToFt(topMm));
                return box;
            }
            double[] axisY = frame.AxisY ?? new[] { 0.0, 1.0 };
            Transform transform = Transform.Identity;
            transform.Origin = new XYZ(C3dCore.MmToFt(centre[0]), C3dCore.MmToFt(centre[1]), 0.0);
            transform.BasisX = new XYZ(axisX[0], axisX[1], 0.0);
            transform.BasisY = new XYZ(axisY[0], axisY[1], 0.0);
            transform.BasisZ = new XYZ(0.0, 0.0, 1.0);
            box.Transform = transform;
            box.Min = new XYZ(C3dCore.MmToFt(x0), C3dCore.MmToFt(y0), C3dCore.MmToFt(baseMm));
            box.Max = new XYZ(C3dCore.MmToFt(x1), C3dCore.MmToFt(y1), C3dCore.MmToFt(topMm));
            return box;
        }

        /// <summary>A point measured from the callout's centre (mm) out to a model point in feet; Z is an absolute elevation.</summary>
        public static XYZ ToModel(CropFrame frame, double[] pointMm)
        {
            double u = pointMm[0], v = pointMm[1], z = pointMm[2];
            double[] centre = frame.Centre, ax = frame.AxisX, ay = frame.AxisY;
            double x = centre[0] + u * ax[0] + v * ay[0];
            double y = centre[1] + u * ax[1] + v * ay[1];
            return new XYZ(C3dCore.MmToFt(x), C3dCore.MmToFt(y), C3dCore.MmToFt(z));
        }

        private static XYZ Direction(CropFrame frame, double[] vector)
        {
            double[] ax = frame.AxisX, ay = frame.AxisY;
            double x = vector[0] * ax[0] + vector[1] * ay[0];
            double y = vector[0] * ax[1] + vector[1] * ay[1];
            double[] unit = FlatUnit(x, y);
            return new XYZ(unit[0], unit[1], 0.0);
        }

        /// <summary>The BoundingBoxXYZ handed to ViewSection.CreateSection. BasisZ points at the viewer, so the look goes in negated (sign).</summary>
        public static BoundingBoxXYZ SectionCreationBox(CropFrame frame, SectionSpec spec, double depthMm, double sign, out XYZ look)
        {
            look = Direction(frame, spec.Look);
            XYZ up = new XYZ(0, 0, 1);
            XYZ basisZ = new XYZ(look.X * sign, look.Y * sign, look.Z * sign).Normalize();
            XYZ basisX = up.CrossProduct(basisZ).Normalize();
            Transform transform = Transform.Identity;
            transform.Origin = ToModel(frame, spec.Origin);
            transform.BasisX = basisX;
            transform.BasisY = up;
            transform.BasisZ = basisZ;
            double halfW = C3dCore.MmToFt(spec.Width) / 2.0;
            double halfH = C3dCore.MmToFt(spec.Height) / 2.0;
            double depth = C3dCore.MmToFt(depthMm);
            return new BoundingBoxXYZ
            {
                Transform = transform,
                Min = new XYZ(-halfW, -halfH, -depth),
                Max = new XYZ(halfW, halfH, 0.0),
            };
        }

        /// <summary>Set the far clip explicitly and read it back.</summary>
        public static bool SetFarClip(View view, double depthMm)
        {
            bool ok = true;
            try
            {
                Parameter active = view.get_Parameter(BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING);
                if (active != null && !active.IsReadOnly) active.Set(1);
            }
            catch (Exception)
            {
                ok = false;
            }
            try
            {
                Parameter offset = view.get_Parameter(BuiltInParameter.VIEWER_BOUND_OFFSET_FAR);
                if (offset != null && !offset.IsReadOnly)
                {
                    offset.Set(C3dCore.MmToFt(depthMm));
                    double read = C3dCore.FtToMm(offset.AsDouble());
                    if (Math.Abs(read - depthMm) > 1.0) ok = false;
                }
            }
            catch (Exception)
            {
                ok = false;
            }
            return ok;
        }

        /// <summary>ViewDirection points towards the viewer, so it should be the negative of where the section is meant to look.</summary>
        public static bool ViewLooksTheWrongWay(View view, XYZ intendedLook)
        {
            try
            {
                XYZ actual = view.ViewDirection;
                double dot = actual.X * intendedLook.X + actual.Y * intendedLook.Y + actual.Z * intendedLook.Z;
                return dot > 0.2;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Where the camera stands, as a direction out from the middle of the box; Z positive, so it looks down.</summary>
        public static readonly Dictionary<string, double[]> Orientations = new Dictionary<string, double[]>
        {
            { "se_iso", new[] { 1.0, -1.0, 1.0 } },
            { "sw_iso", new[] { -1.0, -1.0, 1.0 } },
            { "ne_iso", new[] { 1.0, 1.0, 1.0 } },
            { "nw_iso", new[] { -1.0, 1.0, 1.0 } },
        };

        public const double IsometricPitch = 35.264;

        public static double[] OrientationVector(string key, double pitchDegrees = IsometricPitch)
        {
            double[] b;
            if (!Orientations.TryGetValue((string.IsNullOrEmpty(key) ? "se_iso" : key).Trim().ToLowerInvariant(), out b)) return null;
            double pitch = double.IsNaN(pitchDegrees) ? IsometricPitch : pitchDegrees;
            pitch = Math.Max(5.0, Math.Min(85.0, pitch));
            double flat = Math.Sqrt(b[0] * b[0] + b[1] * b[1]);
            if (flat == 0) flat = 1.0;
            return new[] { b[0], b[1], flat * Math.Tan(pitch * Math.PI / 180.0) };
        }

        public static double[] EyePointMm(double[] centreMm, double[] forward, double backMm = 30000.0)
        {
            return new[] { centreMm[0] + forward[0] * backMm, centreMm[1] + forward[1] * backMm, centreMm[2] + forward[2] * backMm };
        }

        /// <summary>Point a new 3D view at the callout from one of the four isometric corners, aimed at `target` (model feet).</summary>
        public static bool Orient3D(View3D view3d, string key, XYZ target, double backMm = 30000.0, double pitchDegrees = IsometricPitch)
        {
            key = (string.IsNullOrEmpty(key) ? "se_iso" : key).Trim().ToLowerInvariant();
            if (key == "keep" || !Orientations.ContainsKey(key)) return false;
            try
            {
                double[] forward = OrientationVector(key, pitchDegrees);
                if (forward == null) return false;
                XYZ centre = target ?? new XYZ(0, 0, 0);
                double[] stand = EyePointMm(new[] { C3dCore.FtToMm(centre.X), C3dCore.FtToMm(centre.Y), C3dCore.FtToMm(centre.Z) }, forward, backMm);
                XYZ eye = new XYZ(C3dCore.MmToFt(stand[0]), C3dCore.MmToFt(stand[1]), C3dCore.MmToFt(stand[2]));
                XYZ direction = new XYZ(forward[0], forward[1], forward[2]).Normalize();
                XYZ right = direction.CrossProduct(new XYZ(0, 0, 1));
                if (right.GetLength() < 1e-6) return false;
                XYZ up = right.CrossProduct(direction).Normalize();
                view3d.SetOrientation(new ViewOrientation3D(eye, up, new XYZ(-direction.X, -direction.Y, -direction.Z)));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The middle of a BoundingBoxXYZ, in model feet, transform included.</summary>
        public static XYZ BoxCentre(BoundingBoxXYZ box)
        {
            try
            {
                XYZ middle = new XYZ((box.Min.X + box.Max.X) / 2.0, (box.Min.Y + box.Max.Y) / 2.0, (box.Min.Z + box.Max.Z) / 2.0);
                Transform transform = box.Transform;
                return transform == null ? middle : transform.OfPoint(middle);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The view range's cut plane offset above its level, in millimetres; null where there is none.</summary>
        public static double? CutPlaneOffsetMm(View view)
        {
            try
            {
                var plan = view as ViewPlan;
                if (plan == null) return null;
                return C3dCore.FtToMm(plan.GetViewRange().GetOffset(PlanViewPlane.CutPlane));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The callout's own view range, bottom and top, in model millimetres; null when unlimited, unreadable or inside out.</summary>
        public static double[] ViewRangeMm(Document doc, View view, string source = "Elevation")
        {
            var plan = view as ViewPlan;
            if (plan == null) return null;
            PlanViewRange viewRange;
            try
            {
                viewRange = plan.GetViewRange();
            }
            catch (Exception)
            {
                return null;
            }
            Func<PlanViewPlane, double?> plane = which =>
            {
                try
                {
                    ElementId levelId = viewRange.GetLevelId(which);
                    if (levelId == null || levelId.Value <= 0) return null;
                    var level = doc.GetElement(levelId) as Level;
                    if (level == null) return null;
                    double? b = LevelModelZ(level, source);
                    if (b == null) return null;
                    return C3dCore.FtToMm(b.Value + viewRange.GetOffset(which));
                }
                catch (Exception)
                {
                    return null;
                }
            };
            double? top = plane(PlanViewPlane.TopClipPlane);
            double? bottom = plane(PlanViewPlane.ViewDepthPlane) ?? plane(PlanViewPlane.BottomClipPlane);
            if (top == null || bottom == null) return null;
            if (top.Value <= bottom.Value + 1.0) return null;
            return new[] { bottom.Value, top.Value };
        }

        /// <summary>Pull a 3D view's crop in round its section box; the printed width and height in model mm, or null.</summary>
        public static double[] Tighten3DCrop(View3D view3d, BoundingBoxXYZ box, double marginMm = 0.0)
        {
            BoundingBoxXYZ crop;
            Transform inverse;
            try
            {
                crop = view3d.CropBox;
                inverse = crop.Transform.Inverse;
            }
            catch (Exception)
            {
                return null;
            }
            XYZ low, high;
            Transform boxFrame;
            try
            {
                low = box.Min;
                high = box.Max;
                boxFrame = box.Transform;
            }
            catch (Exception)
            {
                return null;
            }
            var corners = new List<XYZ>();
            foreach (double x in new[] { low.X, high.X })
                foreach (double y in new[] { low.Y, high.Y })
                    foreach (double z in new[] { low.Z, high.Z })
                    {
                        XYZ point = new XYZ(x, y, z);
                        try
                        {
                            if (boxFrame != null) point = boxFrame.OfPoint(point);
                        }
                        catch (Exception)
                        {
                        }
                        try
                        {
                            corners.Add(inverse.OfPoint(point));
                        }
                        catch (Exception)
                        {
                        }
                    }
            if (corners.Count < 8) return null;
            double margin = C3dCore.MmToFt(marginMm);
            double minX = corners.Min(p => p.X), maxX = corners.Max(p => p.X), minY = corners.Min(p => p.Y), maxY = corners.Max(p => p.Y);
            try
            {
                crop.Min = new XYZ(minX - margin, minY - margin, crop.Min.Z);
                crop.Max = new XYZ(maxX + margin, maxY + margin, crop.Max.Z);
                view3d.CropBox = crop;
            }
            catch (Exception)
            {
                return null;
            }
            return new[] { C3dCore.FtToMm(maxX - minX) + 2.0 * marginMm, C3dCore.FtToMm(maxY - minY) + 2.0 * marginMm };
        }
    }
}
