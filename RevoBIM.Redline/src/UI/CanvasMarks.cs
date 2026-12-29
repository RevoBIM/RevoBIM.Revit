using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    sealed partial class DocTab
    {
        public MarkList Marks { get; } = new(); public List<OtherMark> Others = []; public HashSet<string> Picked { get; } = [];
        /// <summary>False until the file's own markups have been read, and for good if they can't be: then Why says so.</summary>
        public bool CanMark; public string Why = "The markups in this drawing are still being read.";
        /// <summary>Another program's markup, pointed out from the list.</summary>
        public OtherMark? Shown; internal bool Saving; internal IReadOnlyList<Markup>? Kept;
    }

    /// <summary>Drawing, picking and changing markups.</summary>
    sealed partial class DrawingCanvas
    {
        sealed record Drawn(Markup Mark, Shape Shape, DrawingVisual Visual);
        static readonly Typeface Face = new("Arial"); const double Grab = 7;
        readonly ContainerVisual _marks = new(); readonly DrawingVisual _draftVisual = new(); readonly Dictionary<string, Drawn> _drawn = []; (DocTab, int, int, Paper, int)? _drawnFor;
        readonly List<Point> _points = []; Point _end; Point _pressed; bool _first, _penDown; Markup? _draft; MarkKind? _tool;
        int _handle = -1; bool _moving, _moved; Point _movedFrom; readonly Dictionary<string, Markup> _changing = [];

        /// <summary>Null is Select.</summary>
        public MarkKind? Tool { get => _tool; set { if (_modify != null) Stop(); if (value != null && Tab is { CanMark: false } t) { Told?.Invoke(t.Why); value = null; } Forget(); _tool = value; if (value != null) { if (_zoomWindow) { ZoomWindow = false; ZoomWindowEnded?.Invoke(); } if (Tab?.Picked.Count > 0) { Tab.Picked.Clear(); Picked?.Invoke(); } } Point_(); Refresh(); ToolChanged?.Invoke(); } }
        public bool KeepTool;
        /// <summary>A cloud goes round corners that are clicked. Otherwise it is a box.</summary>
        public bool CloudCorners;
        /// <summary>A new markup of a kind, in the colour and width in use.</summary>
        public Func<MarkKind, Markup> Template = k => new Markup { Kind = k };
        /// <summary>Asks for the words of a markup. It comes back through Write.</summary>
        public event Action<Markup>? Words; public event Action? ToolChanged, Picked, Edited; public event Action<string>? Told;
        /// <summary>Part way through drawing something.</summary>
        public bool Busy => _points.Count > 0;

        void Drawing() { _sheet.Children.Add(_marks); _marks.Children.Add(_draftVisual); }
        void Switched() { Forget(); Let(); if (_modify != null) Stop(); if (Tab is { } t && t.Marks.Now.Any(m => t.Picked.Contains(m.Id) && m.Page != t.Page)) { t.Picked.Clear(); Picked?.Invoke(); } }
        void Repainted() => _drawnFor = null;
        void Let() { _moving = _down = false; _boxFrom = null; _track = null; _handle = -1; _changing.Clear(); if (_penDown) Forget(); }
        /// <summary>Forgets what is half drawn.</summary>
        public void Forget() { _points.Clear(); _draft = null; _penDown = false; _typed = ""; _track = null; Hint(); Refresh(); }

        int Upright(DocTab t) => t.Doc.Transform(t.Page, 0).Rotate;
        Point ToPage(Point p) { var v = Tab!.View; var q = Tab.Doc.Transform(Tab.Page, Tab.Turn).ToPage((p.X - v.X) / v.Zoom, (p.Y - v.Y) / v.Zoom); return new Point(q.X, q.Y); }
        internal Point ToScreen(Point p) { var v = Tab!.View; var q = Tab.Doc.Transform(Tab.Page, Tab.Turn).ToView(p.X, p.Y); return new Point(v.X + q.X * v.Zoom, v.Y + q.Y * v.Zoom); }

        // ---- showing them ----

        void Marked(DocTab t)
        {
            var now = (t, t.Page, t.Turn, _paper, Level); if (_drawnFor != now)
            {
                _drawnFor = now; _drawn.Clear(); _marks.Children.Clear(); _marks.Children.Add(_draftVisual); var turn = t.Doc.Transform(t.Page, t.Turn); var o = turn.ToView(0, 0); var x = turn.ToView(1, 0); var y = turn.ToView(0, 1);
                var to = new MatrixTransform(x.X - o.X, x.Y - o.Y, y.X - o.X, y.Y - o.Y, o.X, o.Y); to.Freeze(); _marks.Transform = to;
            }
            var list = t.Marks.Now.Where(m => m.Page == t.Page && !t.HiddenOurs.Contains(m.Id)).Select(m => _changing.GetValueOrDefault(m.Id, m)).ToList(); var up = Upright(t); var changed = list.Count != _drawn.Count;
            foreach (var m in list) if (!_drawn.TryGetValue(m.Id, out var had) || !ReferenceEquals(had.Mark, m)) { var shape = Shape.Of(m, up); var v = had?.Visual ?? new DrawingVisual(); using (var d = v.RenderOpen()) Paint(d, m, shape); _drawn[m.Id] = new Drawn(m, shape, v); changed |= had == null; }
            if (!changed) changed = list.Where((m, i) => !ReferenceEquals(_marks.Children[i], _drawn[m.Id].Visual)).Any();
            if (changed) { var ids = list.Select(m => m.Id).ToHashSet(); foreach (var id in _drawn.Keys.Where(k => !ids.Contains(k)).ToList()) _drawn.Remove(id); _marks.Children.Clear(); foreach (var m in list) _marks.Children.Add(_drawn[m.Id].Visual); _marks.Children.Add(_draftVisual); }
            using (var d = _draftVisual.RenderOpen()) { if (_draft != null) Paint(d, _draft, Shape.Of(_draft, up)); foreach (var g in _ghosts) Paint(d, g, Shape.Of(g, up)); }
        }

        /// <summary>On dark paper the colours follow the paper, on screen only. The markup keeps the colour it was given.</summary>
        Brush Ink(Rgb c, double opacity)
        {
            int r = (int)Math.Round(c.R * 255), g = (int)Math.Round(c.G * 255), b = (int)Math.Round(c.B * 255);
            if (_paper != Paper.Original) { var to = PaperMap.For(Level / 255.0, _paper == Paper.Inverted).Of(r << 16 | g << 8 | b); r = to >> 16; g = to >> 8 & 255; b = to & 255; }
            var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), (byte)r, (byte)g, (byte)b)); brush.Freeze(); return brush;
        }

        /// <summary>A small picture for the comments list: a piece of the page, with one of our markups on it.</summary>
        internal ImageSource Small(BitmapSource piece, Markup m, PageTransform turn, double scale, Point corner)
        {
            var v = new DrawingVisual(); using (var d = v.RenderOpen())
            {
                d.DrawImage(piece, new Rect(0, 0, piece.PixelWidth, piece.PixelHeight)); var o = turn.ToView(0, 0); var x = turn.ToView(1, 0); var y = turn.ToView(0, 1);
                d.PushTransform(new MatrixTransform((x.X - o.X) * scale, (x.Y - o.Y) * scale, (y.X - o.X) * scale, (y.Y - o.Y) * scale, o.X * scale - corner.X, o.Y * scale - corner.Y)); Paint(d, m, Shape.Of(m, turn.Rotate)); d.Pop();
            }
            var b = new RenderTargetBitmap(piece.PixelWidth, piece.PixelHeight, 96, 96, PixelFormats.Pbgra32); b.Render(v); b.Freeze(); return b;
        }

        void Paint(DrawingContext d, Markup m, Shape shape)
        {
            foreach (var f in shape.Figures)
            {
                var g = new StreamGeometry { FillRule = FillRule.Nonzero };
                using (var to = g.Open()) for (var i = 0; i < f.Steps.Count; i++) { var s = f.Steps[i]; if (s.Op == 'M') to.BeginFigure(s.A, f.Inside != null, f.Steps[^1].Op == 'Z'); else if (s.Op == 'L') to.LineTo(s.A, true, true); else if (s.Op == 'C') to.BezierTo(s.A, s.B, s.C, true, true); }
                g.Freeze(); Pen? pen = null; if (f.Line is { } line && m.Width > 0) { pen = new Pen(Ink(line, m.Opacity), m.Width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; pen.Freeze(); }
                d.DrawGeometry(f.Inside is { } inside ? Ink(inside, m.Opacity) : null, pen, g);
            }
            foreach (var (at, text) in shape.Lines)
            {
                if (text == "") continue; var words = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, m.Size, Ink(m.Colour, m.Opacity), 1);
                d.PushTransform(new MatrixTransform(shape.Right.X, shape.Right.Y, shape.Down.X, shape.Down.Y, at.X, at.Y)); d.DrawText(words, new Point(0, -words.Baseline)); d.Pop();
            }
        }

        void Handles(DrawingContext d, DocTab t, double x0, double y0)
        {
            var edge = new Pen(Theme.Brush("BlueFill"), 1.5); var inside = Theme.Brush("FieldFill"); Rect Box(Rect r) { var b = new Rect(ToScreen(r.TopLeft), ToScreen(r.BottomRight)); b.Inflate(3, 3); return b; }
            foreach (var id in t.Picked)
            {
                if (!_drawn.TryGetValue(id, out var m)) continue; if (t.Picked.Count > 1 || m.Mark.Boxed || m.Mark.Kind == MarkKind.Pen) d.DrawRectangle(null, new Pen(edge.Brush, 1) { DashStyle = DashStyles.Dash }, Box(m.Shape.Bounds));
                if (t.Picked.Count == 1) foreach (var h in MarkEdit.Handles(m.Mark)) d.DrawEllipse(inside, edge, ToScreen(h), 4.5, 4.5);
            }
            ModAbove(d);
            if (t.Shown is { } o && o.Page == t.Page) d.DrawRectangle(null, new Pen(Theme.Brush("OrangeFill"), 2), Box(o.Box));
        }

        // ---- picking and drawing ----

        string? Under_(Point screen)
        {
            if (Tab is not { } t) return null; var p = ToPage(screen); var near = Grab / t.View.Zoom; return t.Marks.Now.Reverse().FirstOrDefault(m => m.Page == t.Page && _drawn.TryGetValue(m.Id, out var d) && d.Shape.Hit(p, near + m.Width / 2))?.Id;
        }

        Markup? One => Tab is { Picked.Count: 1 } t ? t.Marks.Now.FirstOrDefault(m => t.Picked.Contains(m.Id)) : null;
        int HandleAt(Point p) => One is { } m && m.Page == Tab!.Page ? Array.FindIndex(MarkEdit.Handles(m), h => (ToScreen(h) - p).Length <= Grab) : -1;

        bool ManyPoints(MarkKind k) => k is MarkKind.Polyline or MarkKind.Polygon || k == MarkKind.Cloud && CloudCorners;

        /// <summary>The left button went down. False leaves it to pan.</summary>
        internal bool Press(Point p, int clicks)
        {
            if (Tab is not { } t) return false; _pressed = p; _down = true; var at = ToPage(p); if (_modify != null) return ModPress(p, clicks);
            if (_tool is { } tool)
            {
                if (ManyPoints(tool) && clicks >= 2 && _points.Count > 1) { Finish(); return true; } // the first of the two clicks put its corner in
                if (ManyPoints(tool) && _points.Count >= 3 && tool != MarkKind.Polyline && (ToScreen(_points[0]) - p).Length <= Grab) { Finish(); return true; }
                _first = _points.Count == 0; if (_first || ManyPoints(tool)) _points.Add(_first ? at : Held(at)); _penDown = tool == MarkKind.Pen; _end = _first ? at : Held(at); Sketch(); return true;
            }
            _handle = HandleAt(p); if (_handle >= 0) { _moving = true; _moved = false; _movedFrom = at; return true; }
            if (t.Shown != null) { t.Shown = null; Refresh(); }
            if (Under_(p) is null && Keyboard.Modifiers == ModifierKeys.Shift) { _boxFrom = _boxTo = p; return true; }
            if (Under_(p) is not { } id) { if (t.Picked.Count > 0) { t.Picked.Clear(); Picked?.Invoke(); Refresh(); } return false; }
            if (Keyboard.Modifiers == ModifierKeys.Control) { if (!t.Picked.Remove(id)) t.Picked.Add(id); } else if (!t.Picked.Contains(id)) { t.Picked.Clear(); t.Picked.Add(id); }
            Picked?.Invoke(); Refresh(); if (clicks >= 2 && One is { Wordy: true } words) { Words?.Invoke(words); return true; } _moving = t.Picked.Contains(id); _moved = false; _movedFrom = at; return true;
        }

        /// <summary>With Shift, straight or square from the last point.</summary>
        Point Held(Point at)
        {
            _track = null; if (_points.Count == 0 || _tool is not { } k || k is MarkKind.Pen or MarkKind.Text or MarkKind.Callout) return at; var box = k is MarkKind.Rectangle or MarkKind.Ellipse or MarkKind.Highlight || k == MarkKind.Cloud && !CloudCorners;
            return Keyboard.Modifiers == ModifierKeys.Shift ? MarkEdit.Straight(_points[^1], at, box) : box ? at : Guide(_points[^1], at);
        }

        internal void Drag(Point p)
        {
            if (Tab is not { } t) return; if (_modify != null) { ModDrag(p); return; } if (_boxFrom != null) { _boxTo = p; Refresh(); return; }
            if (_points.Count > 0) { var at = ToPage(p); if (_penDown) { if ((ToScreen(_points[^1]) - p).Length >= 1) _points.Add(at); } else _end = Held(at); Sketch(); Hint(); return; }
            if (_moving)
            {
                if (!_moved && (p - _pressed).Length < 4) return; _moved = true; var to = ToPage(p); _changing.Clear();
                if (_handle >= 0) { if (One is { } m) { var h = MarkEdit.Handles(m); if (!m.Boxed && m.Kind != MarkKind.Pen) to = Guide(h[_handle > 0 ? _handle - 1 : 1], to); if (Keyboard.Modifiers == ModifierKeys.Shift && m.Boxed && !m.Wordy) to = MarkEdit.Straight(h[(_handle + 2) % 4], to, true); _changing[m.Id] = Shape.Fitted(MarkEdit.Drag(m, _handle, to), Upright(t)); } }
                else { to = Guide(_movedFrom, to); foreach (var m in t.Marks.Now) if (t.Picked.Contains(m.Id) && m.Page == t.Page) _changing[m.Id] = MarkEdit.Move(m, to - _movedFrom); }
                Refresh(); return;
            }
            if (_tool == null && !_zoomWindow) Cursor = GripAt(p) is { } g ? g.X == 0 ? Cursors.SizeNS : g.Y == 0 ? Cursors.SizeWE : g.X == g.Y ? Cursors.SizeNESW : Cursors.SizeNWSE : HandleAt(p) >= 0 ? Cursors.Hand : Under_(p) != null ? Cursors.SizeAll : null;
        }

        internal void Release(Point p)
        {
            if (Tab is not { } t) return; if (_modify != null) { ModRelease(p); _down = false; return; } if (_boxFrom is { } corner) { _boxFrom = null; Boxed(corner, p); return; }
            if (_moving) { var next = _changing.Values.ToList(); var name = _handle >= 0 ? "Change shape" : "Move"; Let(); if (next.Count > 0) { t.Marks.Swap(name, next); Edited?.Invoke(); } Refresh(); return; }
            if (_points.Count == 0 || _tool is not { } tool) return; var still = (p - _pressed).Length < 4;
            if (tool == MarkKind.Pen) { Finish(); return; }
            if (ManyPoints(tool)) { _down = false; return; }
            if (_first && still && tool != MarkKind.Text) { _down = false; return; } // click, then click again, works as well as dragging
            _end = still && !_first ? _end : Held(ToPage(p)); if (still && _first) _end = _points[0]; Finish();
        }

        Markup? Build(bool done)
        {
            if (Tab is not { } t || _tool is not { } k || _points.Count == 0) return null; var m = Template(k) with { Page = t.Page }; var a = _points[0]; Vector right = Shape.Seen(Upright(t), 1, 0), down = Shape.Seen(Upright(t), 0, -1);
            if (k == MarkKind.Pen) return _points.Count < 2 ? null : m with { Points = done ? MarkEdit.Thin(_points, 0.7 / t.View.Zoom) : _points.ToArray() };
            if (ManyPoints(k))
            {
                if (done) return _points.Count < (k == MarkKind.Polyline ? 2 : 3) ? null : m with { Points = _points.ToArray() };
                return m with { Kind = k == MarkKind.Cloud && _points.Count > 1 ? k : MarkKind.Polyline, Points = [.. _points, _end] };
            }
            if (k == MarkKind.Cloud) { var r = new Rect(a, _end); return r.Width < 1 || r.Height < 1 ? null : m with { Points = [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft] }; }
            if (k == MarkKind.Text) { var wide = Math.Abs((_end - a) * right); var tall = Math.Abs((_end - a) * down); var from = wide < m.Size * 2 ? a : (Point)(right * Math.Min((Vector)a * right, (Vector)_end * right) + down * Math.Min((Vector)a * down, (Vector)_end * down)); if (wide < m.Size * 2) wide = m.Size * 16; return m with { Points = [from, from + right * wide + down * Math.Max(tall, m.Size * 1.8)] }; }
            if (k == MarkKind.Callout) { var wide = m.Size * 14; var at = (a - _end) * right > 0 ? _end - right * wide : _end; return (a - _end).Length < 1 ? null : m with { Points = [a, at, at + right * wide + down * (m.Size * 1.8)] }; }
            if ((_end - a).Length * t.View.Zoom < 3 || m.Boxed && k != MarkKind.Highlight && (Math.Abs(_end.X - a.X) < 0.1 || Math.Abs(_end.Y - a.Y) < 0.1)) return null; return m with { Points = [a, _end] };
        }

        void Sketch() { _draft = Build(false); Refresh(); }

        /// <summary>Ends what is being drawn: double-click, Enter, or the button coming up.</summary>
        public void Finish()
        {
            if (Tab is not { } t || _points.Count == 0) return; _down = false; var m = Build(true); if (m == null) { if (_tool is { } k && ManyPoints(k)) { Sketch(); return; } Forget(); return; } // too few corners yet
            Forget(); if (!KeepTool) Tool = null; if (m.Wordy) Words?.Invoke(m); else { t.Marks.Add(m); if (!KeepTool) Pick(m.Id); Edited?.Invoke(); }
        }

        public void StepBack() { if (_points.Count > 1 && _tool is { } k && ManyPoints(k)) { _points.RemoveAt(_points.Count - 1); Sketch(); } else Forget(); }

        /// <summary>The words asked for. Nothing typed for a new markup makes nothing.</summary>
        public void Write(DocTab t, Markup m, string words)
        {
            words = words.Replace("\r", "").TrimEnd(); var had = t.Marks.Now.Any(x => x.Id == m.Id); if (words == "" || had && words == m.Words) return;
            m = Shape.Fitted(m with { Words = words }, t.Doc.Transform(m.Page, 0).Rotate); if (had) t.Marks.Swap("Change words", [m]); else t.Marks.Add(m); if (t == Tab && !KeepTool) Pick(m.Id); Edited?.Invoke(); Refresh();
        }

        public void Pick(params string[] ids) { if (Tab == null) return; Tab.Picked.Clear(); Tab.Picked.UnionWith(ids); Tab.Shown = null; Picked?.Invoke(); Refresh(); }

        /// <summary>Goes to a markup and shows it with some drawing round it.</summary>
        public void ShowBox(int page, Rect box)
        {
            if (Tab == null) return; if (page != Tab.Page) Go(page, Tab.Turn); var r = InPage(Tab.Doc.Transform(page, Tab.Turn), box);
            Glide(v => { var fit = Math.Min(v.Width / Math.Max(1, r.Width), v.Height / Math.Max(1, r.Height)) * 0.4; if (fit < v.Zoom || v.Zoom * Math.Max(r.Width, r.Height) < 60) v.ZoomAt(0, 0, Math.Min(fit, 4) / v.Zoom); v.Centre(r.X + r.Width / 2, r.Y + r.Height / 2); });
        }
    }
}
