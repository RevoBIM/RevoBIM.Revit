using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.FamilyRecipes.Core;

namespace RevoBIM.FamilyRecipes.UI
{
    public enum Tool { Modify, Line, Rectangle, Circle, Arc, Region, Text, Label, MoveUnderlay, ScaleUnderlay, TraceBox, RefPlane }

    /// <summary>
    /// The drawing surface. Works in the sketch's millimetres with y up, as the family editor does.
    /// Down, Move, Up and Key take model points, so the bench drives the same code as the mouse.
    /// </summary>
    public sealed class SketchCanvas : FrameworkElement
    {
        public SymbolSketch Sketch { get; private set; }
        public List<SketchItem> Selection { get; private set; }
        public string LineStyleName = LineStyle.Default, TextTypeName;
        public UnderlayContent Under { get; private set; }

        public event Action Changed, SelectionChanged, ToolChanged;
        /// <summary>After undo or redo, when settings outside the drawing may have changed too.</summary>
        public event Action Restored;
        public event Action<string> Hint;
        /// <summary>Two picked points for the underlay scale, and the box to trace.</summary>
        public event Action<Point, Point> ScalePicked;
        public event Action<Rect> TracePicked;
        public event Action<SketchItem> TextPlaced;

        SketchDraw.View _view = new SketchDraw.View { Zoom = 20 }; bool _fitted;
        Tool _tool; readonly List<Point> _pts = new List<Point>(); Point _cursor, _downAt; string _snap = ""; string _typed = "";
        bool _down, _moving, _boxing, _shift; Point _last; Point? _pan; int _grip = -1; string _before; Point _underFrom;
        readonly Stack<string> _undo = new Stack<string>(), _redo = new Stack<string>(); string _editKey;
        ImageSource _inverted; List<SketchItem> _underLines; SymbolSketch _underSketch; string _underKey;

        public SketchCanvas(SymbolSketch sketch)
        {
            Sketch = sketch; Selection = new List<SketchItem>(); TextTypeName = sketch.TextTypes[0].Name;
            Focusable = true; ClipToBounds = true; Cursor = Cursors.Cross; FocusVisualStyle = null;
            SizeChanged += (s, e) => { if (!_fitted && ActualWidth > 50) { _fitted = true; Fit(); } };
        }

        // ---- view ----

        public double Zoom { get { return _view.Zoom; } }
        public Point ToScreen(Point p) { return _view.Map(p); }

        public void Fit()
        {
            var b = SketchDraw.Bounds(Sketch); if (Sketch.Underlay != null && Sketch.Underlay.Visible && Under != null) b.Union(UnderBox());
            var g = Sketch.GridMm * 4; b.Union(new Rect(-g, -g, 2 * g, 2 * g));
            var z = Math.Min(ActualWidth / (b.Width * 1.15), ActualHeight / (b.Height * 1.15));
            if (!(z > 0) || double.IsInfinity(z)) return;
            _view.Zoom = Math.Min(400, z); _view.Origin = new Point(ActualWidth / 2 - (b.Left + b.Right) / 2 * _view.Zoom, ActualHeight / 2 + (b.Top + b.Bottom) / 2 * _view.Zoom);
            InvalidateVisual();
        }

        void ZoomAt(Point screen, double by)
        {
            var p = _view.Back(screen); _view.Zoom = Math.Max(0.3 / Sketch.Factor, Math.Min(2000, _view.Zoom * by));
            _view.Origin = new Point(screen.X - p.X * _view.Zoom, screen.Y + p.Y * _view.Zoom); InvalidateVisual();
        }

        // ---- undo ----

        /// <summary>Call before a change. Repeats with the same key (typing in one box) are one step.</summary>
        public void Before(string key = null)
        {
            if (key != null && key == _editKey) return;
            _editKey = key; _undo.Push(Sketch.ToJson()); _redo.Clear();
        }
        public void After() { InvalidateVisual(); if (Changed != null) Changed(); }
        public bool CanUndo { get { return _undo.Count > 0; } }
        public bool CanRedo { get { return _redo.Count > 0; } }
        public void Undo() { Swap(_undo, _redo); }
        public void Redo() { Swap(_redo, _undo); }
        void Swap(Stack<string> from, Stack<string> to)
        {
            if (from.Count == 0) return;
            to.Push(Sketch.ToJson()); var s = SymbolSketch.Parse(from.Pop()); _editKey = null; _pts.Clear();
            var factor = Sketch.Factor; Sketch.Restore(s); if (Sketch.StyleNamed(LineStyleName) == null) LineStyleName = LineStyle.Default;
            Select(new SketchItem[0]); After(); if (Restored != null) Restored(); if (Math.Abs(factor - Sketch.Factor) > 1e-9) Fit();
        }

        // ---- tools and selection ----

        public Tool Tool
        {
            get { return _tool; }
            set
            {
                _tool = value; _pts.Clear(); _typed = ""; Cursor = value == Tool.Modify ? Cursors.Arrow : value == Tool.MoveUnderlay ? Cursors.SizeAll : Cursors.Cross;
                if (value != Tool.Modify) Select(new SketchItem[0]);
                if (ToolChanged != null) ToolChanged(); Say(); InvalidateVisual();
            }
        }

        void Say()
        {
            string t;
            switch (_tool)
            {
                case Tool.Line: t = _pts.Count == 0 ? "Click the start of the line." : "Click the next point, or type a length and press Enter. Hold Shift for straight lines, Esc to finish."; break;
                case Tool.Rectangle: t = _pts.Count == 0 ? "Click the first corner." : "Click the opposite corner."; break;
                case Tool.Circle: t = _pts.Count == 0 ? "Click the centre." : "Click a point on the circle, or type the radius and press Enter."; break;
                case Tool.Arc: t = _pts.Count == 0 ? "Click the start of the arc." : _pts.Count == 1 ? "Click the end of the arc." : "Click a point the arc passes through."; break;
                case Tool.Region: t = _pts.Count < 3 ? "Click the corners of the region." : "Click more corners. Click the first one, or press Enter, to close it."; break;
                case Tool.Text: t = "Click where the text goes, then type it in the panel on the right."; break;
                case Tool.Label: t = "Click where the label goes, then set its parameter and description on the right."; break;
                case Tool.RefPlane: t = _pts.Count == 0 ? "Click on the edge that should move when the size changes." : "Click again above or beside it to set the plane's direction."; break;
                case Tool.MoveUnderlay: t = "Drag the underlay into place. Press Esc when it is right."; break;
                case Tool.ScaleUnderlay: t = _pts.Count == 0 ? "Click one end of something you know the size of on the underlay." : "Click the other end."; break;
                case Tool.TraceBox: t = _down ? "Let go to trace what is inside." : "Drag a box round the part to trace."; break;
                default: t = Selection.Count == 0 ? "Click or drag a box to select." : Selection.Count + " selected. Drag to move, Space to turn, Delete to remove."; break;
            }
            if (Hint != null) Hint(t);
        }

        public void Select(IEnumerable<SketchItem> items) { Selection = items.ToList(); if (SelectionChanged != null) SelectionChanged(); Say(); InvalidateVisual(); }

        double Reach { get { return 7 / _view.Zoom; } }

        SketchItem Hit(Point p)
        {
            SketchItem best = null; var near = Reach;
            foreach (var i in Sketch.Items.Where(i => i.Kind != ItemKind.Plane))
            {
                var o = SketchDraw.Outline(i, Sketch); var d = double.MaxValue;
                for (var k = 1; k < o.Count; k++) d = Math.Min(d, Geo.ToSegment(p, o[k - 1], o[k]));
                if (d > Reach && (i.IsText || i.Kind == ItemKind.Filled) && Within(p, o)) d = Reach * 0.99;
                if (d < near) { near = d; best = i; }
            }
            // A plane runs the whole height of the drawing, so linework on it is picked first.
            if (best == null && Sketch.RealSize) foreach (var i in Sketch.Items.Where(i => i.Kind == ItemKind.Plane)) { var at = i.Upright ? p.X : p.Y; var d = Math.Min(Math.Abs(at - Flex.At(i)), i.BothSides ? Math.Abs(at + Flex.At(i)) : double.MaxValue); if (d < near) { near = d; best = i; } }
            return best;
        }

        static bool Within(Point p, IList<Point> loop)
        {
            var inside = false;
            for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++) if ((loop[i].Y > p.Y) != (loop[j].Y > p.Y) && p.X < (loop[j].X - loop[i].X) * (p.Y - loop[i].Y) / (loop[j].Y - loop[i].Y) + loop[i].X) inside = !inside;
            return inside;
        }

        /// <summary>Points that can be dragged on the one thing selected.</summary>
        List<Point> Grips()
        {
            if (Selection.Count != 1) return new List<Point>(); var i = Selection[0];
            if (i.Kind == ItemKind.Circle) return new List<Point> { new Point(i.Points[0].X + i.Radius, i.Points[0].Y) };
            return i.IsText || i.Kind == ItemKind.Plane ? new List<Point>() : i.Points.ToList();
        }

        /// <summary>Ends, middles and centres first, then the reference lines, then the grid.</summary>
        Point Snap(Point p, ICollection<SketchItem> skip)
        {
            _snap = ""; var best = Reach * 1.3; var found = p;
            Action<Point, string> to = (q, what) => { var d = Geo.Dist(p, q); if (d < best - 1e-9) { best = d; found = q; _snap = what; } };
            to(new Point(0, 0), "Insertion point");
            foreach (var q in _pts) to(q, "Endpoint");
            foreach (var i in Sketch.Items)
            {
                if (skip != null && skip.Contains(i)) continue;
                if (i.Kind == ItemKind.Line || i.Kind == ItemKind.Arc) { to(i.Points[0], "Endpoint"); to(i.Points[i.Points.Count - 1], "Endpoint"); to(i.Kind == ItemKind.Line ? Geo.Mid(i.Points[0], i.Points[1]) : i.Points[1], "Midpoint"); }
                if (i.Kind == ItemKind.Filled) foreach (var q in i.Points) to(q, "Endpoint");
                if (i.Kind == ItemKind.Circle) { to(i.Points[0], "Centre"); foreach (var a in new[] { 0, 1, 2, 3 }) to(Geo.On(i.Points[0], i.Radius, a * Math.PI / 2), "Quadrant"); }
                if (i.Kind == ItemKind.Arc) { Point c; double r; if (Geo.Circle(i.Points[0], i.Points[1], i.Points[2], out c, out r)) to(c, "Centre"); }
            }
            if (_snap.Length > 0) return found;
            double? px = null, py = null;
            if (Sketch.RealSize) foreach (var i in Sketch.Items.Where(i => i.Kind == ItemKind.Plane && (skip == null || !skip.Contains(i)))) foreach (var a in i.BothSides ? new[] { Flex.At(i), -Flex.At(i) } : new[] { Flex.At(i) }) if (Math.Abs((i.Upright ? p.X : p.Y) - a) < Reach) { if (i.Upright) px = a; else py = a; }
            if (px.HasValue || py.HasValue) { var g = Sketch.GridMm; _snap = "Reference plane"; return new Point(px ?? (Sketch.SnapToGrid ? Math.Round(p.X / g) * g : p.X), py ?? (Sketch.SnapToGrid ? Math.Round(p.Y / g) * g : p.Y)); }
            if (Sketch.SnapToGrid) { var g = Sketch.GridMm; _snap = "Grid"; return new Point(Math.Round(p.X / g) * g, Math.Round(p.Y / g) * g); }
            if (Math.Abs(p.X) < Reach) { p.X = 0; _snap = "Reference line"; }
            if (Math.Abs(p.Y) < Reach) { p.Y = 0; _snap = "Reference line"; }
            return p;
        }

        Point Straight(Point p)
        {
            if (!_shift || _pts.Count == 0) return p; var o = _pts[_pts.Count - 1];
            return Math.Abs(p.X - o.X) >= Math.Abs(p.Y - o.Y) ? new Point(p.X, o.Y) : new Point(o.X, p.Y);
        }

        // ---- the mouse, in model points ----

        public void Down(Point p, bool add, bool shift)
        {
            _shift = shift; _down = true; _downAt = _last = p; _editKey = null;
            if (_tool == Tool.Modify)
            {
                var grips = Grips(); _grip = grips.FindIndex(g => Geo.Dist(g, p) < Reach * 1.2);
                if (_grip >= 0) { _before = Sketch.ToJson(); return; }
                var hit = Hit(p);
                if (hit == null) { if (!add) Select(new SketchItem[0]); _boxing = true; return; }
                if (add) Select(Selection.Contains(hit) ? Selection.Where(i => i != hit) : Selection.Concat(new[] { hit }));
                else if (!Selection.Contains(hit)) Select(new[] { hit });
                _moving = Selection.Count > 0; _before = Sketch.ToJson(); return;
            }
            if (_tool == Tool.MoveUnderlay) { if (Sketch.Underlay != null) { Before(); _underFrom = new Point(Sketch.Underlay.X, Sketch.Underlay.Y); } return; }
            if (_tool == Tool.TraceBox) { _boxing = true; return; }
            if (_tool == Tool.ScaleUnderlay)
            {
                _pts.Add(p); if (_pts.Count == 2) { var a = _pts[0]; var b = _pts[1]; Tool = Tool.Modify; if (ScalePicked != null) ScalePicked(a, b); } else Say();
                InvalidateVisual(); return;
            }
            Place(Straight(Snap(p, null)));
        }

        void Place(Point p)
        {
            _typed = "";
            switch (_tool)
            {
                case Tool.Line:
                    if (_pts.Count > 0 && Geo.Dist(_pts[_pts.Count - 1], p) > 1e-6)
                    {
                        Insert(SketchItem.Line(_pts[_pts.Count - 1], p, LineStyleName));
                        if (_pts.Count > 2 && Geo.Dist(_pts[0], p) < 1e-6) { _pts.Clear(); break; }
                    }
                    if (_pts.Count == 0 || Geo.Dist(_pts[_pts.Count - 1], p) > 1e-6) _pts.Add(p); break;
                case Tool.Rectangle:
                    _pts.Add(p); if (_pts.Count < 2) break; var a = _pts[0]; _pts.Clear(); if (Math.Abs(a.X - p.X) < 1e-6 || Math.Abs(a.Y - p.Y) < 1e-6) break;
                    var c = new[] { a, new Point(p.X, a.Y), p, new Point(a.X, p.Y) }; Insert(Enumerable.Range(0, 4).Select(i => SketchItem.Line(c[i], c[(i + 1) % 4], LineStyleName)).ToArray()); break;
                case Tool.Circle:
                    _pts.Add(p); if (_pts.Count < 2) break; var r = Geo.Dist(_pts[0], p); var o = _pts[0]; _pts.Clear(); if (r > 1e-6) Insert(SketchItem.Circle(o, r, LineStyleName)); break;
                case Tool.Arc:
                    _pts.Add(p); if (_pts.Count < 3) break; Point cc; double rr; var arc = SketchItem.Arc(_pts[0], p, _pts[1], LineStyleName); _pts.Clear();
                    if (Geo.Circle(arc.Points[0], arc.Points[1], arc.Points[2], out cc, out rr)) { arc.Points[1] = Geo.ArcPoints(arc.Points, 2)[1]; Insert(arc); } break;
                case Tool.Region:
                    if (_pts.Count > 2 && Geo.Dist(_pts[0], p) < 1e-6) { CloseRegion(); break; }
                    if (_pts.Count == 0 || Geo.Dist(_pts[_pts.Count - 1], p) > 1e-6) _pts.Add(p); break;
                case Tool.RefPlane:
                    _pts.Add(p); if (_pts.Count < 2) break; var way = _pts[1] - _pts[0]; var at = _pts[0]; if (way.Length < 1e-6) { _pts.RemoveAt(1); break; } _pts.Clear();
                    var plane = new SketchItem { Kind = ItemKind.Plane, Points = { at }, Upright = Math.Abs(way.Y) >= Math.Abs(way.X), BothSides = true }; Insert(plane); Tool = Tool.Modify; Select(new[] { plane }); if (TextPlaced != null) TextPlaced(plane); break;
                case Tool.Text: case Tool.Label:
                    var t = new SketchItem { Kind = _tool == Tool.Text ? ItemKind.Text : ItemKind.Label, Points = { p }, TextType = TextTypeName, Text = _tool == Tool.Text ? "Text" : "" };
                    Insert(t); Tool = Tool.Modify; Select(new[] { t }); if (TextPlaced != null) TextPlaced(t); break;
            }
            Say(); InvalidateVisual();
        }

        void CloseRegion() { var i = new SketchItem { Kind = ItemKind.Filled, Points = _pts.ToList(), Style = LineStyleName }; _pts.Clear(); Insert(i); }
        public void Insert(params SketchItem[] items) { Before(); Sketch.Items.AddRange(items); After(); }

        public void Move(Point p, bool shift)
        {
            _shift = shift;
            if (_tool == Tool.Modify && _down && _grip >= 0)
            {
                var i = Selection[0]; var q = Snap(p, Selection); _cursor = q;
                if (i.Kind == ItemKind.Circle) i.Radius = Math.Max(0.05, Geo.Dist(i.Points[0], q)); else i.Points[_grip] = q;
                After(); return;
            }
            if (_tool == Tool.Modify && _down && _moving)
            {
                if (Selection.Count == 1 && Selection[0].Kind == ItemKind.Plane) { Selection[0].Points[0] = Snap(p, Selection); After(); return; } // onto the edge it should drive
                var by = p - _downAt; if (_shift) { if (Math.Abs(by.X) >= Math.Abs(by.Y)) by.Y = 0; else by.X = 0; }
                if (Sketch.SnapToGrid) by = new Vector(Math.Round(by.X / Sketch.GridMm) * Sketch.GridMm, Math.Round(by.Y / Sketch.GridMm) * Sketch.GridMm);
                var step = _downAt + by - _last; _last = _downAt + by; if (step.Length > 1e-9) Shift(step); return;
            }
            if (_tool == Tool.MoveUnderlay && _down && Sketch.Underlay != null) { Sketch.Underlay.X = _underFrom.X + p.X - _downAt.X; Sketch.Underlay.Y = _underFrom.Y + p.Y - _downAt.Y; After(); return; }
            _cursor = _tool == Tool.Modify || _tool == Tool.TraceBox || _tool == Tool.MoveUnderlay || _tool == Tool.ScaleUnderlay ? p : Straight(Snap(p, null));
            InvalidateVisual();
        }

        void Shift(Vector by) { var m = Matrix.Identity; m.Translate(by.X, by.Y); foreach (var i in Selection) i.Transform(m); After(); }

        public void Up(Point p, bool add)
        {
            if (!_down) return; _down = false;
            if (_boxing)
            {
                _boxing = false; var box = new Rect(_downAt, p);
                if (_tool == Tool.TraceBox) { if (box.Width > Reach && box.Height > Reach) { Tool = Tool.Modify; if (TracePicked != null) TracePicked(box); } InvalidateVisual(); return; }
                if (box.Width > Reach / 2 || box.Height > Reach / 2)
                {   // left to right takes what is wholly inside; right to left takes anything it touches
                    var whole = p.X >= _downAt.X;
                    var got = Sketch.Items.Where(i => i.Kind != ItemKind.Plane).Where(i => { var o = SketchDraw.Outline(i, Sketch); return whole ? o.All(box.Contains) : Touches(o, box); });
                    Select(add ? Selection.Union(got) : got);
                }
                InvalidateVisual();
            }
            else if ((_moving || _grip >= 0) && _before != null && _before != Sketch.ToJson()) { _undo.Push(_before); _redo.Clear(); if (Changed != null) Changed(); if (SelectionChanged != null) SelectionChanged(); }
            _moving = false; _grip = -1; _before = null;
        }

        static bool Touches(List<Point> o, Rect box)
        {
            if (o.Any(box.Contains)) return true;
            for (var i = 1; i < o.Count; i++) for (var k = 1; k < 40; k++) if (box.Contains(o[i - 1] + (o[i] - o[i - 1]) * (k / 40.0))) return true;
            return false;
        }

        // ---- commands ----

        public void Delete() { if (Selection.Count == 0) return; Before(); var gone = Selection; Sketch.Items.RemoveAll(gone.Contains); Select(new SketchItem[0]); After(); }

        Point Middle() { var b = Geo.Bounds(Selection.SelectMany(i => SketchDraw.Outline(i, Sketch))); return Geo.Mid(b.TopLeft, b.BottomRight); }
        void Turn(Matrix m) { if (Selection.Count == 0) return; Before(); foreach (var i in Selection) i.Transform(m); After(); if (SelectionChanged != null) SelectionChanged(); }
        public void Rotate(double degrees) { if (Selection.Count == 0) return; var c = Middle(); var m = Matrix.Identity; m.RotateAt(degrees, c.X, c.Y); Turn(m); }
        /// <summary>Copies the selection to the other side of a reference line, which is how most symbols are drawn.</summary>
        public void Mirror(bool acrossUpright, bool copy)
        {
            if (Selection.Count == 0) return; var m = acrossUpright ? new Matrix(-1, 0, 0, 1, 0, 0) : new Matrix(1, 0, 0, -1, 0, 0);
            if (!copy) { Turn(m); return; }
            Before(); var made = Selection.Select(i => i.Copy()).ToList(); foreach (var i in made) i.Transform(m); Sketch.Items.AddRange(made); Select(made); After();
        }
        public void Duplicate() { if (Selection.Count == 0) return; Before(); var made = Selection.Select(i => i.Copy()).ToList(); var m = Matrix.Identity; m.Translate(Sketch.GridMm, -Sketch.GridMm); foreach (var i in made) i.Transform(m); Sketch.Items.AddRange(made); Select(made); After(); }

        /// <summary>Returns true when the key was used.</summary>
        public bool Press(Key key, ModifierKeys mods)
        {
            if (mods == ModifierKeys.Control)
            {
                if (key == Key.Z) { Undo(); return true; } if (key == Key.Y) { Redo(); return true; } if (key == Key.D) { Duplicate(); return true; }
                if (key == Key.A) { Tool = Tool.Modify; Select(Sketch.Items.ToList()); return true; } return false;
            }
            if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return false;
            if (key == Key.Escape) { if (_pts.Count > 0 || _typed.Length > 0) { _pts.Clear(); _typed = ""; Say(); InvalidateVisual(); return true; } if (_tool != Tool.Modify) { Tool = Tool.Modify; return true; } if (Selection.Count > 0) { Select(new SketchItem[0]); return true; } return false; }
            if (key == Key.Delete) { Delete(); return true; }
            if (_pts.Count > 0 && (_tool == Tool.Line || _tool == Tool.Circle))
            {
                var d = key >= Key.D0 && key <= Key.D9 ? ((char)('0' + key - Key.D0)).ToString() : key >= Key.NumPad0 && key <= Key.NumPad9 ? ((char)('0' + key - Key.NumPad0)).ToString() : key == Key.OemPeriod || key == Key.Decimal ? "." : null;
                if (d != null) { if (_typed.Length < 9) _typed += d; InvalidateVisual(); return true; }
                if (key == Key.Back && _typed.Length > 0) { _typed = _typed.Substring(0, _typed.Length - 1); InvalidateVisual(); return true; }
                double size;
                if (key == Key.Enter && double.TryParse(_typed, NumberStyles.Float, CultureInfo.InvariantCulture, out size) && size > 0)
                {
                    var o = _pts[_pts.Count - 1]; var way = _cursor - o; if (way.Length < 1e-6) way = new Vector(1, 0); way.Normalize(); Place(o + way * size); return true;
                }
            }
            if (key == Key.Enter && _tool == Tool.Region && _pts.Count > 2) { CloseRegion(); Say(); return true; }
            if (key == Key.Space && Selection.Count > 0) { Rotate(-90); return true; }
            if (Selection.Count > 0 && (key == Key.Left || key == Key.Right || key == Key.Up || key == Key.Down))
            {
                var s = mods == ModifierKeys.Shift ? Sketch.GridMm : Math.Min(0.5 * Sketch.Factor, Sketch.GridMm); Before("nudge");
                Shift(new Vector(key == Key.Left ? -s : key == Key.Right ? s : 0, key == Key.Down ? -s : key == Key.Up ? s : 0)); return true;
            }
            return false;
        }

        // ---- underlay ----

        public void SetUnder(UnderlayContent content)
        {
            Under = content; _inverted = null; _underKey = null; if (content != null && content.Picture != null) _inverted = Invert(content.Picture); InvalidateVisual();
        }

        static ImageSource Invert(System.Windows.Media.Imaging.BitmapSource b)
        {
            var c = new System.Windows.Media.Imaging.FormatConvertedBitmap(b, PixelFormats.Bgr32, null, 0); var stride = c.PixelWidth * 4; var px = new byte[stride * c.PixelHeight]; c.CopyPixels(px, stride, 0);
            for (var i = 0; i < px.Length; i++) px[i] = (byte)(255 - px[i] * 227 / 255); // white becomes the canvas grey, black becomes white
            var r = System.Windows.Media.Imaging.BitmapSource.Create(c.PixelWidth, c.PixelHeight, 96, 96, PixelFormats.Bgr32, null, px, stride); r.Freeze(); return r;
        }

        public Rect UnderBox()
        {
            if (Under == null || Sketch.Underlay == null) return Rect.Empty; var m = Sketch.Underlay.ToSketch(); double w = Under.Width / 2, h = Under.Height / 2;
            return Geo.Bounds(new[] { new Point(-w, -h), new Point(w, -h), new Point(w, h), new Point(-w, h) }.Select(m.Transform));
        }

        void DrawUnder(DrawingContext dc, Brush ink, Brush paper)
        {
            var u = Sketch.Underlay; if (u == null || !u.Visible || Under == null) return;
            dc.PushOpacity(Math.Max(0.05, Math.Min(1, u.Opacity)));
            if (Under.Picture != null)
            {
                var c = _view.Map(new Point(u.X, u.Y)); double w = Under.Width * u.Scale * _view.Zoom, h = Under.Height * u.Scale * _view.Zoom;
                dc.PushTransform(new RotateTransform(-u.Rotation, c.X, c.Y)); dc.DrawImage(Theme.Dark ? _inverted : Under.Picture, new Rect(c.X - w / 2, c.Y - h / 2, w, h)); dc.Pop();
            }
            else
            {
                var key = Sketch.Factor + "|" + u.X + "|" + u.Y + "|" + u.Scale + "|" + u.Rotation;
                if (key != _underKey)
                {
                    _underKey = key; var m = u.ToSketch(); _underSketch = new SymbolSketch { View = Sketch.View, ViewScale = Sketch.ViewScale }; _underLines = Under.Lines.Select(i => i.Copy()).ToList(); foreach (var i in _underLines) i.Transform(m);
                    SketchImport.GiveTypes(_underLines, _underSketch);
                }
                var mark = (Brush)FindResource("OrangeFill"); foreach (var i in SketchDraw.Ordered(_underLines)) SketchDraw.Item(dc, i, _underSketch, _view, ink, paper, mark, false);
            }
            dc.Pop();
        }

        // ---- drawing ----

        Brush Res(string key) { return (Brush)FindResource(key); }

        protected override void OnRender(DrawingContext dc)
        {
            Brush paper = Res("SheetFill"), ink = Res("InkFill"), blue = Res("BlueFill"), muted = Res("MutedFill"), green = Res("GreenFill");
            dc.DrawRectangle(paper, null, new Rect(RenderSize));
            DrawUnder(dc, ink, paper);
            Rect seen = new Rect(_view.Back(new Point(0, 0)), _view.Back(new Point(ActualWidth, ActualHeight)));
            if (Sketch.ShowGrid)
            {
                double g = Sketch.GridMm; while (g * _view.Zoom < 7) g *= 2; // keep it readable when zoomed out
                var thin = new Pen(Res("GridFill"), 1); var strong = new Pen(Res("GridStrongFill"), 1);
                for (var i = (long)Math.Ceiling(seen.Left / g); i * g <= seen.Right; i++) { var x = Math.Round(_view.Map(new Point(i * g, 0)).X) + 0.5; dc.DrawLine(i % 4 == 0 ? strong : thin, new Point(x, 0), new Point(x, ActualHeight)); }
                for (var i = (long)Math.Ceiling(seen.Top / g); i * g <= seen.Bottom; i++) { var y = Math.Round(_view.Map(new Point(0, i * g)).Y) + 0.5; dc.DrawLine(i % 4 == 0 ? strong : thin, new Point(0, y), new Point(ActualWidth, y)); }
            }
            if (Sketch.ShowReferences)
            {
                var pen = new Pen(green, 1.2) { DashStyle = new DashStyle(new double[] { 10, 4, 2, 4 }, 0) }; var o = _view.Map(new Point(0, 0));
                dc.DrawLine(pen, new Point(o.X, 0), new Point(o.X, ActualHeight)); dc.DrawLine(pen, new Point(0, o.Y), new Point(ActualWidth, o.Y));
            }
            if (Sketch.RealSize) foreach (var i in Sketch.Items.Where(i => i.Kind == ItemKind.Plane)) DrawPlane(dc, i, Selection.Contains(i) ? blue : Res("OrangeFill"));
            foreach (var i in SketchDraw.Ordered(Sketch.Items)) SketchDraw.Item(dc, i, Sketch, _view, ink, paper, Selection.Contains(i) ? blue : null, true);
            foreach (var i in Selection.Where(i => i.IsText)) { var at = _view.Map(i.Points[0]); dc.DrawLine(new Pen(blue, 1.5), at - new Vector(5, 0), at + new Vector(5, 0)); dc.DrawLine(new Pen(blue, 1.5), at - new Vector(0, 5), at + new Vector(0, 5)); }
            foreach (var g in Grips()) dc.DrawRectangle(paper, new Pen(blue, 1.5), new Rect(_view.Map(g) - new Vector(4, 4), new Size(8, 8)));
            Preview(dc, blue, paper);
        }

        void DrawPlane(DrawingContext dc, SketchItem i, Brush brush)
        {
            var pen = new Pen(brush, 1.2) { DashStyle = new DashStyle(new double[] { 7, 4 }, 0) }; var a = Flex.At(i);
            foreach (var at in i.BothSides ? new[] { a, -a } : new[] { a })
            {
                var s = _view.Map(new Point(at, at)); if (i.Upright) dc.DrawLine(pen, new Point(s.X, 0), new Point(s.X, ActualHeight)); else dc.DrawLine(pen, new Point(0, s.Y), new Point(ActualWidth, s.Y));
            }
            // a dimension along the edge of the canvas, named after its parameter
            var from = _view.Map(new Point(i.BothSides ? -a : 0, i.BothSides ? -a : 0)); var to = _view.Map(new Point(a, a)); var solid = new Pen(brush, 1.2); var row = 20.0 + 24 * Sketch.Items.Where(k => k.Kind == ItemKind.Plane && k.Upright == i.Upright).ToList().IndexOf(i);
            Point p = i.Upright ? new Point(from.X, row) : new Point(row, from.Y), q = i.Upright ? new Point(to.X, row) : new Point(row, to.Y); dc.DrawLine(solid, p, q);
            foreach (var e in new[] { p, q }) dc.DrawLine(solid, e + new Vector(-4, 4), e + new Vector(4, -4));
            var name = (string.IsNullOrWhiteSpace(i.Parameter) ? "Size" : i.Parameter) + " = " + F(Flex.Size(i));
            var t = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, brush, 1.0); var mid = Geo.Mid(p, q);
            if (!i.Upright) dc.PushTransform(new RotateTransform(-90, mid.X, mid.Y));
            var box = new Rect(mid.X - t.Width / 2 - 5, mid.Y - t.Height / 2, t.Width + 10, t.Height); dc.DrawRectangle(Res("SheetFill"), null, box); dc.DrawText(t, new Point(box.X + 5, box.Y));
            if (!i.Upright) dc.Pop();
        }

        void Preview(DrawingContext dc, Brush blue, Brush paper)
        {
            var pen = new Pen(blue, 1.4); var c = _view.Map(_cursor);
            if (_boxing) { if (!(_tool == Tool.Modify && _cursor.X >= _downAt.X)) pen.DashStyle = new DashStyle(new double[] { 5, 3 }, 0); dc.DrawRectangle(null, pen, new Rect(_view.Map(_downAt), c)); return; }
            if (_tool == Tool.Modify && _grip < 0 || _tool == Tool.MoveUnderlay || _tool == Tool.TraceBox) return;
            if (_snap.Length > 0 && _snap != "Grid") { dc.DrawRectangle(null, new Pen(Res("OrangeFill"), 2), new Rect(c - new Vector(5, 5), new Size(10, 10))); }
            else { dc.DrawLine(pen, c - new Vector(6, 0), c + new Vector(6, 0)); dc.DrawLine(pen, c - new Vector(0, 6), c + new Vector(0, 6)); }
            var note = _snap == "Grid" ? "" : _snap;
            if (_pts.Count > 0)
            {
                var first = _view.Map(_pts[0]); var last = _view.Map(_pts[_pts.Count - 1]); var d = Geo.Dist(_pts[_pts.Count - 1], _cursor);
                if (_tool == Tool.Rectangle) { dc.DrawRectangle(null, pen, new Rect(first, c)); note = F(Math.Abs(_cursor.X - _pts[0].X)) + " x " + F(Math.Abs(_cursor.Y - _pts[0].Y)); }
                else if (_tool == Tool.Circle) { dc.DrawEllipse(null, pen, first, d * _view.Zoom, d * _view.Zoom); note = "R " + (_typed.Length > 0 ? _typed : F(d)); }
                else if (_tool == Tool.Arc && _pts.Count == 2) { var a = Geo.ArcPoints(new[] { _pts[0], _cursor, _pts[1] }, 48); for (var i = 1; i < a.Count; i++) dc.DrawLine(pen, _view.Map(a[i - 1]), _view.Map(a[i])); }
                else { if (_tool == Tool.Region) for (var i = 1; i < _pts.Count; i++) dc.DrawLine(pen, _view.Map(_pts[i - 1]), _view.Map(_pts[i])); dc.DrawLine(pen, last, c); note = _typed.Length > 0 ? _typed : F(d); }
            }
            if (note.Length == 0) return;
            var t = new FormattedText(note + (_typed.Length > 0 ? " mm, Enter" : _pts.Count > 0 && _tool != Tool.Arc ? " mm" : ""), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Res("TextFill"), 1.0);
            var box = new Rect(c.X + 14, c.Y + 12, t.Width + 12, t.Height + 6); dc.DrawRoundedRectangle(Res("CardFill"), new Pen(Res("EdgeFill"), 1), box, 3, 3); dc.DrawText(t, new Point(box.X + 6, box.Y + 3));
        }
        static string F(double d) { return d.ToString("0.##", CultureInfo.InvariantCulture); }
        public string Where { get { return F(_cursor.X) + ", " + F(_cursor.Y) + " mm"; } }

        // ---- WPF events ----

        static bool Ctrl { get { return (Keyboard.Modifiers & ModifierKeys.Control) != 0; } }
        static bool ShiftKey { get { return (Keyboard.Modifiers & ModifierKeys.Shift) != 0; } }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            Focus(); var s = e.GetPosition(this);
            if (e.ChangedButton == MouseButton.Middle) { if (e.ClickCount == 2) Fit(); else { _pan = s; CaptureMouse(); } }
            else if (e.ChangedButton == MouseButton.Left) { CaptureMouse(); Down(_view.Back(s), Ctrl, ShiftKey); }
            else if (e.ChangedButton == MouseButton.Right) Press(Key.Escape, ModifierKeys.None);
            e.Handled = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var s = e.GetPosition(this);
            if (_pan.HasValue) { _view.Origin += s - _pan.Value; _pan = s; InvalidateVisual(); return; }
            Move(_view.Back(s), ShiftKey); if (Moved != null) Moved();
        }
        public event Action Moved;
        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle) _pan = null; else if (e.ChangedButton == MouseButton.Left) Up(_view.Back(e.GetPosition(this)), Ctrl);
            if (e.LeftButton == MouseButtonState.Released && !_pan.HasValue) ReleaseMouseCapture();
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e) { ZoomAt(e.GetPosition(this), e.Delta > 0 ? 1.2 : 1 / 1.2); e.Handled = true; }
    }
}
