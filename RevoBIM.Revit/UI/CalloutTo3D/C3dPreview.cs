using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RevoBIM.Tools.CalloutTo3D;

namespace RevoBIM.UI.CalloutTo3D
{
    /// <summary>The section array preview: the callout in plan with every cut line the run would make. Port of c3d_preview.py.</summary>
    internal static class C3dPreview
    {
        public const double Pad = 26.0;

        public static Brush BrushOf(FrameworkElement canvas, string key, string fallback = "#ACB2B9")
        {
            try
            {
                var found = canvas.TryFindResource(key) as Brush;
                if (found != null) return found;
            }
            catch (Exception)
            {
            }
            try
            {
                return C3dTheme.BrushOf(fallback);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static Line AddLine(Canvas canvas, double x1, double y1, double x2, double y2, Brush brush, double thickness = 1.0, bool dashed = false)
        {
            var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = brush, StrokeThickness = thickness };
            if (dashed) line.StrokeDashArray = new DoubleCollection { 4.0, 3.0 };
            canvas.Children.Add(line);
            return line;
        }

        public static TextBlock AddText(Canvas canvas, string value, double x, double y, Brush brush, double size = 10.0, bool bold = false)
        {
            var block = new TextBlock { Text = value ?? "", Foreground = brush, FontSize = size };
            if (bold) block.FontWeight = FontWeights.Bold;
            Canvas.SetLeft(block, x);
            Canvas.SetTop(block, y);
            canvas.Children.Add(block);
            return block;
        }

        /// <summary>A solid triangle pointing the way the section looks.</summary>
        private static void Arrow(Canvas canvas, double tipX, double tipY, double dx, double dy, Brush brush, double size = 7.0)
        {
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length == 0) length = 1.0;
            double ux = dx / length, uy = dy / length;
            double px = -uy, py = ux;
            var polygon = new Polygon
            {
                Points = new PointCollection
                {
                    new Point(tipX, tipY),
                    new Point(tipX - ux * size + px * size * 0.55, tipY - uy * size + py * size * 0.55),
                    new Point(tipX - ux * size - px * size * 0.55, tipY - uy * size - py * size * 0.55),
                },
                Fill = brush,
            };
            canvas.Children.Add(polygon);
        }

        /// <summary>
        /// The callout in plan with every cut line. Canvas Y runs down, model Y up, so every Y is flipped once here. A cut
        /// line can be clicked (turn round), dragged (move) and right clicked (back to even spacing).
        /// </summary>
        public static void Draw(Canvas canvas, double[] extents, int xCount, int yCount, bool flipX, bool flipY, string title,
                                IDictionary<string, bool> per, Action<string> onClick, IDictionary<string, double> cuts, Action<string, double?> onMove)
        {
            try
            {
                canvas.Children.Clear();
            }
            catch (Exception)
            {
                return;
            }
            double width = canvas.ActualWidth, height = canvas.ActualHeight;
            if (width < 40 || height < 40) return;

            Brush ink = BrushOf(canvas, "PreviewInkBrush", "#ACB2B9");
            Brush blue = BrushOf(canvas, "BlueBrush", "#5AAEEB");
            Brush orange = BrushOf(canvas, "OrangeBrush", "#E8912D");
            Brush muted = BrushOf(canvas, "MutedBrush", "#ACB2B9");

            if (extents == null)
            {
                AddText(canvas, "This callout has no crop box to read", 14, height / 2 - 8, muted, 12);
                return;
            }

            double x0 = extents[0], y0 = extents[1], x1 = extents[2], y1 = extents[3];
            double spanX = Math.Max(1.0, x1 - x0), spanY = Math.Max(1.0, y1 - y0);
            double scale = Math.Min((width - 2 * Pad) / spanX, (height - 2 * Pad) / spanY);
            double drawW = spanX * scale, drawH = spanY * scale;
            double left = (width - drawW) / 2.0, top = (height - drawH) / 2.0;
            Func<double, double> toX = value => left + (value - x0) * scale;
            Func<double, double> toY = value => top + drawH - (value - y0) * scale;

            var box = new Rectangle { Width = drawW, Height = drawH, Stroke = blue, StrokeThickness = 1.4, StrokeDashArray = new DoubleCollection { 6.0, 4.0 } };
            Canvas.SetLeft(box, left);
            Canvas.SetTop(box, top);
            canvas.Children.Add(box);

            AddText(canvas, C3dCore.F0(spanX) + " x " + C3dCore.F0(spanY) + " mm", left, Math.Max(2.0, top - 16), muted, 10);
            if (!string.IsNullOrEmpty(title)) AddText(canvas, title, left, Math.Min(height - 14, top + drawH + 4), muted, 10);

            const double over = 10.0;
            per = per ?? new Dictionary<string, bool>();
            cuts = cuts ?? new Dictionary<string, double>();
            IDictionary<string, bool> perFinal = per;
            IDictionary<string, double> cutsFinal = cuts;
            Func<string, bool, bool> flippedFor = (label, axisFlip) =>
            {
                bool one;
                if (!perFinal.TryGetValue(label, out one)) return axisFlip;
                return axisFlip != one;
            };

            Action<double, double, double, double, string, Brush> hit = (hx1, hy1, hx2, hy2, label, colour) =>
            {
                if (onClick == null && onMove == null) return;
                bool across = label.StartsWith("X", StringComparison.Ordinal);
                var strip = new Line { X1 = hx1, Y1 = hy1, X2 = hx2, Y2 = hy2, Stroke = BrushOf(canvas, "TransparentHitBrush", "#01000000"), StrokeThickness = 16.0 };
                try
                {
                    strip.Cursor = across ? Cursors.SizeNS : Cursors.SizeWE;
                    strip.ToolTip = label + " - drag to move it, click to turn it round, right click to put it back";
                }
                catch (Exception)
                {
                }
                Point? start = null;
                bool moved = false;
                Line ghost = null;
                double? fraction = null;

                strip.MouseLeftButtonDown += (s, args) =>
                {
                    Point point = args.GetPosition(canvas);
                    start = point;
                    moved = false;
                    ghost = null;
                    fraction = null;
                    try
                    {
                        strip.CaptureMouse();
                    }
                    catch (Exception)
                    {
                    }
                    args.Handled = true;
                };
                strip.MouseMove += (s, args) =>
                {
                    if (start == null) return;
                    Point point = args.GetPosition(canvas);
                    double shift = across ? point.Y - start.Value.Y : point.X - start.Value.X;
                    if (Math.Abs(shift) < 3.0 && !moved) return;
                    moved = true;
                    if (ghost == null) ghost = AddLine(canvas, hx1, hy1, hx2, hy2, colour, 2.0, true);
                    if (across)
                    {
                        double y = Math.Min(Math.Max(point.Y, top), top + drawH);
                        ghost.Y1 = y;
                        ghost.Y2 = y;
                        fraction = C3dGeom.CutFraction(top + drawH - y, 0.0, drawH);
                    }
                    else
                    {
                        double x = Math.Min(Math.Max(point.X, left), left + drawW);
                        ghost.X1 = x;
                        ghost.X2 = x;
                        fraction = C3dGeom.CutFraction(x - left, 0.0, drawW);
                    }
                };
                strip.MouseLeftButtonUp += (s, args) =>
                {
                    try
                    {
                        strip.ReleaseMouseCapture();
                    }
                    catch (Exception)
                    {
                    }
                    if (start == null) return;
                    bool wasMoved = moved;
                    double? where = fraction;
                    start = null;
                    moved = false;
                    fraction = null;
                    args.Handled = true;
                    try
                    {
                        if (wasMoved && where != null && onMove != null) onMove(label, where);
                        else if (!wasMoved && onClick != null) onClick(label);
                    }
                    catch (Exception)
                    {
                    }
                };
                strip.MouseRightButtonUp += (s, args) =>
                {
                    args.Handled = true;
                    if (onMove != null && cutsFinal.ContainsKey(label))
                    {
                        try
                        {
                            onMove(label, null);
                        }
                        catch (Exception)
                        {
                        }
                    }
                };
                canvas.Children.Add(strip);
            };

            List<double> xs = C3dGeom.StationsFor(xCount, y0, y1, "X", cuts);
            for (int index = 0; index < xs.Count; index++)
            {
                string label = "X" + (index + 1);
                double y = toY(xs[index]);
                bool movedCut = cuts.ContainsKey(label);
                AddLine(canvas, left - over, y, left + drawW + over, y, orange, 1.4, movedCut);
                double direction = flippedFor(label, flipX) ? 1.0 : -1.0;
                foreach (double x in new[] { left + drawW * 0.32, left + drawW * 0.68 }) Arrow(canvas, x, y + direction * 11.0, 0.0, direction, orange);
                AddText(canvas, label + (movedCut ? " *" : ""), left + drawW + over + 3, y - 8, orange, 10, true);
                hit(left - over, y, left + drawW + over, y, label, orange);
            }

            List<double> ys = C3dGeom.StationsFor(yCount, x0, x1, "Y", cuts);
            for (int index = 0; index < ys.Count; index++)
            {
                string label = "Y" + (index + 1);
                double x = toX(ys[index]);
                bool movedCut = cuts.ContainsKey(label);
                AddLine(canvas, x, top - over, x, top + drawH + over, blue, 1.4, movedCut);
                double direction = flippedFor(label, flipY) ? 1.0 : -1.0;
                foreach (double y in new[] { top + drawH * 0.32, top + drawH * 0.68 }) Arrow(canvas, x + direction * 11.0, y, direction, 0.0, blue);
                AddText(canvas, label + (movedCut ? " *" : ""), x - 6, Math.Max(1.0, top - over - 14), blue, 10, true);
                hit(x, top - over, x, top + drawH + over, label, blue);
            }

            if (onClick != null && (xCount > 0 || yCount > 0))
                AddText(canvas, "drag a cut line to move it, click it to turn it round, right click to put it back", left, Math.Min(height - 2, top + drawH + 17), muted, 9);

            var marker = new Ellipse { Width = 5, Height = 5, Fill = ink };
            Canvas.SetLeft(marker, left - 2.5);
            Canvas.SetTop(marker, top + drawH - 2.5);
            canvas.Children.Add(marker);
            AddText(canvas, "origin", left + 4, top + drawH - 15, muted, 9);
        }
    }

    /// <summary>The sheet preview and the layout cards. Port of c3d_sheet.py.</summary>
    internal sealed class C3dSheetPreview
    {
        public static string RoleBrushKey(string role)
        {
            if (role == "callout") return "PreviewInkBrush";
            if (role == "3d") return "GreenBrush";
            string first = string.IsNullOrEmpty(role) ? "X" : role.Substring(0, 1).ToUpperInvariant();
            return first == "Y" ? "BlueBrush" : "OrangeBrush";
        }

        public static string RoleText(string role)
        {
            if (role == "callout") return "Plan";
            if (role == "3d") return "3D";
            return role;
        }

        private static Brush Faint(Brush brush, double opacity)
        {
            try
            {
                Brush faint = brush.Clone();
                faint.Opacity = opacity;
                return faint;
            }
            catch (Exception)
            {
                return brush;
            }
        }

        private static Rectangle Rect(Canvas canvas, double left, double top, double width, double height, Brush stroke, Brush fill = null,
                                      double thickness = 1.0, bool dashed = false)
        {
            var shape = new Rectangle { Width = Math.Max(1.0, width), Height = Math.Max(1.0, height), Stroke = stroke, StrokeThickness = thickness };
            if (fill != null) shape.Fill = fill;
            if (dashed) shape.StrokeDashArray = new DoubleCollection { 4.0, 3.0 };
            Canvas.SetLeft(shape, left);
            Canvas.SetTop(shape, top);
            canvas.Children.Add(shape);
            return shape;
        }

        private readonly Canvas _canvas;
        private readonly Action<string, double[]> _onMoved;
        private readonly Action<string> _onReset;
        private double[] _fit;
        private double[] _sheet = { 841.0, 594.0 };
        private bool _dragging;

        /// <summary>onMoved(role, centre) when a box is let go somewhere new; onReset(role) on a right click. Neither redraws.</summary>
        public C3dSheetPreview(Canvas canvas, Action<string, double[]> onMoved, Action<string> onReset)
        {
            _canvas = canvas;
            _onMoved = onMoved;
            _onReset = onReset;
        }

        /// <summary>sheetMm (width, height); margins (left, right, top, bottom).</summary>
        public void Draw(double[] sheetMm, double[] margins, SheetLayout layout, ICollection<string> movedRoles = null, string caption = "")
        {
            Canvas canvas = _canvas;
            canvas.Children.Clear();
            _dragging = false;
            double width = sheetMm[0], height = sheetMm[1];
            _sheet = new[] { width, height };
            var moved = new HashSet<string>(movedRoles ?? Array.Empty<string>());
            double canvasW, canvasH;
            try
            {
                canvasW = canvas.ActualWidth;
                canvasH = canvas.ActualHeight;
            }
            catch (Exception)
            {
                canvasW = canvasH = 0.0;
            }
            if (canvasW < 40 || canvasH < 40) return;

            Brush ink = C3dPreview.BrushOf(canvas, "PreviewInkBrush");
            Brush muted = C3dPreview.BrushOf(canvas, "MutedBrush");
            Brush paper = C3dPreview.BrushOf(canvas, "CardBrush");
            Brush edge = C3dPreview.BrushOf(canvas, "FrameBrush");
            Brush red = C3dPreview.BrushOf(canvas, "RedBrush", "#D9534F");

            if (layout == null)
            {
                C3dPreview.AddText(canvas, "Pick a callout to see its sheet", 14, 14, muted, 11.0);
                return;
            }

            List<KeyValuePair<string, double[]>> roles = C3dGeom.LayoutRoles(layout);
            double lowest = Math.Min(0.0, roles.Count > 0 ? roles.Min(r => r.Value[1]) : 0.0);
            _fit = C3dGeom.SheetFit(width, height - lowest, canvasW, canvasH, 4.0);
            double k = _fit[0];
            Func<double, double, double[]> at = (x, y) => C3dGeom.ToCanvas(_fit, height, x, y);

            double[] topLeft = at(0.0, height);
            Rect(canvas, topLeft[0], topLeft[1], width * k, height * k, edge, paper, 1.2);
            double left = margins[0], right = margins[1], top = margins[2], bottom = margins[3];
            double[] inner = at(left, height - top);
            Rect(canvas, inner[0], inner[1], (width - left - right) * k, (height - top - bottom) * k, Faint(muted, 0.6), null, 1.0, true);
            if (right > 1.0)
            {
                double[] strip = at(width - right, height);
                Rect(canvas, strip[0], strip[1], right * k, height * k, edge, Faint(muted, 0.12), 1.0);
                C3dPreview.AddText(canvas, "title block", strip[0] + 6, strip[1] + 6, muted, 9.5).IsHitTestVisible = false;
            }
            if (lowest < 0.0)
            {
                double[] sill = at(0.0, 0.0);
                C3dPreview.AddLine(canvas, sill[0], sill[1], sill[0] + width * k, sill[1], red, 1.4, true);
                C3dPreview.AddText(canvas, "off the sheet - needs a look", sill[0] + 4, sill[1] + 2, red, 9.5).IsHitTestVisible = false;
            }

            var clashing = new HashSet<string>();
            foreach (string[] pair in C3dGeom.Overlaps(layout))
            {
                clashing.Add(pair[0]);
                clashing.Add(pair[1]);
            }
            foreach (var role in roles) Box(role.Key, role.Value, at, k, clashing.Contains(role.Key), moved.Contains(role.Key), red);

            if (!string.IsNullOrEmpty(caption)) C3dPreview.AddText(canvas, caption, topLeft[0] + 6, topLeft[1] + 4, ink, 10.0).IsHitTestVisible = false;
        }

        private void Box(string role, double[] cell, Func<double, double, double[]> at, double k, bool clashing, bool moved, Brush red)
        {
            Canvas canvas = _canvas;
            Brush colour = C3dPreview.BrushOf(canvas, RoleBrushKey(role));
            double[] corner = at(cell[0], cell[1] + cell[3]);
            Rectangle shape = Rect(canvas, corner[0], corner[1], cell[2] * k, cell[3] * k, clashing ? red : colour, Faint(colour, 0.24), clashing ? 2.0 : 1.4, moved);
            shape.Cursor = Cursors.SizeAll;
            shape.ToolTip = RoleText(role) + " - drag to move it, right click to put it back";
            var label = new TextBlock
            {
                Text = RoleText(role) + (moved ? " *" : ""),
                Foreground = C3dPreview.BrushOf(canvas, "TextBrush"),
                FontSize = cell[3] * k > 16 ? 10.5 : 8.5,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(label, corner[0] + 4);
            Canvas.SetTop(label, corner[1] + 2);
            canvas.Children.Add(label);

            Point start = new Point();
            bool hasMoved = false;
            double[] centre = null;
            shape.MouseLeftButtonDown += (s, args) =>
            {
                start = args.GetPosition(canvas);
                hasMoved = false;
                centre = null;
                _dragging = true;
                shape.CaptureMouse();
                args.Handled = true;
            };
            shape.MouseMove += (s, args) =>
            {
                if (!_dragging || !shape.IsMouseCaptured) return;
                Point point = args.GetPosition(canvas);
                double dx = point.X - start.X, dy = point.Y - start.Y;
                if (Math.Abs(dx) + Math.Abs(dy) < 2.0 && !hasMoved) return;
                hasMoved = true;
                centre = CentreAfter(cell, dx, dy);
                double[] newCorner = C3dGeom.ToCanvas(_fit, _sheet[1], centre[0] - cell[2] / 2.0, centre[1] + cell[3] / 2.0);
                Canvas.SetLeft(shape, newCorner[0]);
                Canvas.SetTop(shape, newCorner[1]);
                Canvas.SetLeft(label, newCorner[0] + 4);
                Canvas.SetTop(label, newCorner[1] + 2);
            };
            shape.MouseLeftButtonUp += (s, args) =>
            {
                bool was = _dragging;
                _dragging = false;
                try
                {
                    shape.ReleaseMouseCapture();
                }
                catch (Exception)
                {
                }
                if (!was || !hasMoved || centre == null) return;
                args.Handled = true;
                _onMoved(role, centre);
            };
            shape.MouseRightButtonUp += (s, args) =>
            {
                args.Handled = true;
                _onReset(role);
            };
        }

        private double[] CentreAfter(double[] cell, double dxPx, double dyPx)
        {
            double k = _fit[0] != 0 ? _fit[0] : 1.0;
            double[] centre = C3dGeom.CellCentre(cell);
            return C3dGeom.ClampCentre(cell, new[] { centre[0] + dxPx / k, centre[1] - dyPx / k }, _sheet[0], _sheet[1]);
        }

        // ------------------------------------------------------------------ the layout cards

        /// <summary>One preset drawn small, with stand-in sizes but the real counts.</summary>
        public static void DrawCard(Canvas canvas, string preset, int xCount, int yCount, bool selected, Dictionary<string, double[]> moves = null, bool dashed = false)
        {
            canvas.Children.Clear();
            double width = canvas.Width, height = canvas.Height;
            double sheetW = 841.0, sheetH = 594.0;
            SheetLayout layout = C3dGeom.ThumbnailLayout(preset, Math.Max(0, Math.Min(xCount, 4)), Math.Max(0, Math.Min(yCount, 4)), sheetW, sheetH);
            if (moves != null && moves.Count > 0) layout = C3dGeom.ApplyMoves(layout, moves);
            List<KeyValuePair<string, double[]>> roles = C3dGeom.LayoutRoles(layout);
            double lowest = Math.Min(0.0, roles.Count > 0 ? roles.Min(r => r.Value[1]) : 0.0);
            double[] fit = C3dGeom.SheetFit(sheetW, sheetH - lowest, width, height, 3.0);
            double k = fit[0];
            double[] corner = C3dGeom.ToCanvas(fit, sheetH, 0.0, sheetH);
            Brush edge = C3dPreview.BrushOf(canvas, selected ? "BlueBrush" : "FrameBrush");
            Rect(canvas, corner[0], corner[1], sheetW * k, sheetH * k, edge, C3dPreview.BrushOf(canvas, "FieldBrush"), selected ? 1.6 : 1.0, dashed);
            foreach (var role in roles)
            {
                Brush colour = C3dPreview.BrushOf(canvas, RoleBrushKey(role.Key));
                double[] topLeft = C3dGeom.ToCanvas(fit, sheetH, role.Value[0], role.Value[1] + role.Value[3]);
                Rect(canvas, topLeft[0], topLeft[1], role.Value[2] * k, role.Value[3] * k, colour, Faint(colour, 0.45), 0.8);
            }
        }

        /// <summary>The frame round a card says which one is in use.</summary>
        public static void Card(Border border, bool selected)
        {
            try
            {
                border.BorderBrush = C3dPreview.BrushOf(border, selected ? "BlueBrush" : "EdgeBrush");
                border.BorderThickness = new Thickness(selected ? 2.0 : 1.0);
                border.Background = C3dPreview.BrushOf(border, selected ? "HoverBrush" : "CardBrush");
            }
            catch (Exception)
            {
            }
        }

        /// <summary>A card: a bordered canvas of a fixed size.</summary>
        public static Border NewCard(out Canvas surface, double width = 112.0, double height = 80.0)
        {
            var holder = new Border { CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(4), Cursor = Cursors.Hand };
            surface = new Canvas { Width = width, Height = height };
            holder.Child = surface;
            return holder;
        }
    }
}
