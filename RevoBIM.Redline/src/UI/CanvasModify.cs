using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Redline.Core;
using K = System.Windows.Input.Key;

namespace RevoBIM.Redline.UI
{
    /// <summary>The drafting commands: pick, base point, second point, as in AutoCAD. Ortho, polar and typed distances work for these and for the drawing tools.</summary>
    sealed partial class DrawingCanvas
    {
        bool _ortho, _polar; Modify? _modify; readonly List<Point> _spots = []; List<Markup> _ghosts = []; bool _choosing, _down; double? _distance; string _typed = ""; Point _cursor; (Point From, Point To)? _track; Point? _boxFrom; Point _boxTo;
        /// <summary>Only one of the two at a time.</summary>
        public bool Ortho { get => _ortho; set { _ortho = value; if (value) _polar = false; Hint(); } }
        public bool Polar { get => _polar; set { _polar = value; if (value) _ortho = false; Hint(); } }
        public double PolarStep = 45;
        public Modify? Doing => _modify;
        /// <summary>What to do next, and what is typed so far. Empty when nothing is going on.</summary>
        public string Prompt { get; private set; } = ""; public event Action? Hinted;

        List<Markup> Subjects => Tab is { } t ? t.Marks.Now.Where(m => m.Page == t.Page && t.Picked.Contains(m.Id) && !t.HiddenOurs.Contains(m.Id)).ToList() : [];
        List<Markup> Rest(string id) => Tab!.Marks.Now.Where(m => m.Page == Tab.Page && m.Id != id && !Tab.HiddenOurs.Contains(m.Id)).ToList();

        public void Start(Modify k)
        {
            if (Tab is not { } t) return; if (!t.CanMark) { Told?.Invoke(t.Why); return; } Tool = null; if (_zoomWindow) { ZoomWindow = false; ZoomWindowEnded?.Invoke(); } _modify = k; if (k is Modify.Trim or Modify.Extend) Pick(); _choosing = k is not (Modify.Trim or Modify.Extend or Modify.Offset) && Subjects.Count == 0; Point_(); ToolChanged?.Invoke(); Hint(); Refresh();
        }

        public void Stop() { var had = _modify != null; _modify = null; _spots.Clear(); _ghosts = []; _choosing = false; _distance = null; _typed = ""; _track = null; _boxFrom = null; Point_(); if (had) ToolChanged?.Invoke(); Hint(); Refresh(); }

        /// <summary>Holds a point to ortho or polar from the last one.</summary>
        Point Guide(Point from, Point to)
        {
            _track = null; if (!_ortho && !_polar) return to; var at = MarkModify.Steer(from, to, _ortho ? 90 : PolarStep, _ortho ? 360 : 4, out var held); if (held) _track = (from, at); return at;
        }

        // ---- the mouse ----

        bool ModPress(Point p, int clicks)
        {
            var t = Tab!; var at = ToPage(p); var k = _modify!.Value;
            if (_choosing) { if (Under_(p) is { } hit) { if (!t.Picked.Remove(hit)) t.Picked.Add(hit); Picked?.Invoke(); } else { _boxFrom = _boxTo = p; } Refresh(); return true; }
            if (k is Modify.Trim or Modify.Extend)
            {
                if (Under_(p) is not { } id) return false; var m = t.Marks.Now.First(x => x.Id == id); if (k == Modify.Trim)
                { if (MarkModify.Trim(m, Rest(id), at) is not { } parts) Told?.Invoke("Nothing to trim there. Trim cuts lines, boxes and ellipses where other markups cross them, not the drawing itself."); else { t.Marks.Do("Trim", t.Marks.Now.SelectMany(x => x.Id == id ? parts : [x])); Edited?.Invoke(); } }
                else if (MarkModify.Extend(m, Rest(id), at) is { } longer) { t.Marks.Swap("Extend", [longer]); Edited?.Invoke(); } else Told?.Invoke("There is no markup in its way to extend it to.");
                return true;
            }
            if (k == Modify.Offset)
            {
                if (One == null) { if (Under_(p) is not { } id) return false; Pick(id); Hint(); return true; }
                if (MarkModify.Offset(One, at, _distance) is { } made) { t.Marks.Do("Offset", t.Marks.Now.Append(made)); Pick(); _ghosts = []; Edited?.Invoke(); Hint(); } else Told?.Invoke("That can't be offset by so much on that side."); return true;
            }
            Spot(_spots.Count > 0 ? Guide(_spots[^1], at) : at); return true;
        }

        void ModDrag(Point p)
        {
            _cursor = ToPage(p); if (_boxFrom != null) { _boxTo = p; Refresh(); return; } if (_modify == Modify.Offset) { _ghosts = One is { } one && MarkModify.Offset(one, _cursor, _distance) is { } g ? [g] : []; }
            else if (_spots.Count > 0 && !_choosing) { _cursor = Guide(_modify == Modify.Scale || _modify == Modify.Rotate ? _spots[0] : _spots[^1], _cursor); _ghosts = Made(_cursor, null) ?? []; } Hint(); Refresh();
        }

        bool ModRelease(Point p) { if (_boxFrom is not { } from) return _modify != null; _boxFrom = null; Boxed(from, p); Hint(); return true; }

        /// <summary>Left to right takes what is wholly inside, right to left whatever it touches.</summary>
        void Boxed(Point from, Point to)
        {
            if (Tab is not { } t || (to - from).Length < 4) { Refresh(); return; } var box = new Rect(ToPage(from), ToPage(to)); var touch = to.X < from.X; foreach (var d in _drawn.Values) if (touch ? box.IntersectsWith(d.Shape.Bounds) && d.Shape.Touches(box) : box.Contains(Inner(d))) t.Picked.Add(d.Mark.Id); Picked?.Invoke(); Refresh();
            static Rect Inner(Drawn d) { var r = d.Shape.Bounds; var e = d.Mark.Width / 2 + 1; if (r.Width > 2 * e && r.Height > 2 * e) r.Inflate(-e, -e); return r; }
        }

        // ---- the commands ----

        void Spot(Point at)
        {
            if (_modify is not { } k) return; _spots.Add(at); _cursor = at; _typed = ""; if (_spots.Count < (k == Modify.Scale ? 3 : 2)) { Hint(); return; } var to = _spots[^1]; _spots.RemoveAt(_spots.Count - 1); Apply(Made(to, null));
        }

        /// <param name="number">A typed angle in degrees, or a typed scale. It takes the place of the point.</param>
        List<Markup>? Made(Point to, double? number)
        {
            if (_modify is not { } k || _spots.Count == 0) return null; var from = _spots[0]; var v = to - from; if (number == null && v.Length < 1e-6) return null;
            switch (k)
            {
                case Modify.Move: return Subjects.Select(m => MarkEdit.Move(m, v)).ToList();
                case Modify.Copy: return Subjects.Select(m => MarkEdit.Move(m, v) with { Id = Guid.NewGuid().ToString(), Made = DateTime.UtcNow }).ToList();
                case Modify.Rotate: var angle = number * Math.PI / 180 ?? Angle(v); return Subjects.Select(m => MarkModify.Rotate(m, from, angle)).ToList();
                case Modify.Scale: if (number == null && (_spots.Count < 2 || (_spots[1] - from).Length < 1e-6)) return null; var f = number ?? v.Length / (_spots[1] - from).Length; return f is < 0.01 or > 100 ? null : Subjects.Select(m => Shape.Fitted(MarkModify.Scale(m, from, f), Upright(Tab!))).ToList();
                case Modify.Mirror: return Subjects.Select(m => MarkModify.Mirror(m, from, to) with { Id = Guid.NewGuid().ToString(), Made = DateTime.UtcNow }).ToList();
                default: return null;
            }
        }

        void Apply(List<Markup>? made)
        {
            if (_modify is not { } k || Tab is not { } t) return; if (made is not { Count: > 0 }) { Told?.Invoke(k == Modify.Scale ? "Scale has to be from 0.01 to 100." : "Pick a point further away."); return; } var kept = made.Select(m => m.Id).ToArray();
            if (k is Modify.Move or Modify.Rotate or Modify.Scale) t.Marks.Swap(k.ToString(), made); else if (k == Modify.Mirror && Keyboard.Modifiers == ModifierKeys.Control) { var gone = Subjects.Select(m => m.Id).ToHashSet(); t.Marks.Do("Mirror", t.Marks.Now.Where(m => !gone.Contains(m.Id)).Concat(made)); } else t.Marks.Do(k.ToString(), t.Marks.Now.Concat(made));
            _ghosts = []; if (k != Modify.Copy) { Stop(); Pick(kept); } Edited?.Invoke(); Hint(); Refresh(); // Copy goes on until Escape
        }

        public void Join()
        {
            if (Tab is not { } t) return; var had = Subjects; if (MarkModify.Join(had, 4) is not { } one) { Told?.Invoke("Pick two or more lines whose ends touch, then Join."); return; } var ids = had.Select(m => m.Id).ToHashSet(); t.Marks.Do("Join", t.Marks.Now.Where(m => !ids.Contains(m.Id) || m.Id == one.Id).Select(m => m.Id == one.Id ? one : m)); Edited?.Invoke(); Pick(one.Id);
        }

        /// <summary>Enter: ends picking, or takes what is typed. False when there was nothing for it to do.</summary>
        public bool Enter()
        {
            if (_typed != "") { var s = _typed; _typed = ""; if (!Take(s)) Told?.Invoke($"\"{s}\" is not understood. Type 50, 50<30 or 30,20."); Hint(); Refresh(); return true; }
            if (_choosing) { if (Subjects.Count == 0) Told?.Invoke("Pick at least one markup first."); else _choosing = false; Hint(); return true; } if (_modify != null) { Stop(); return true; } if (Busy) { Finish(); Hint(); return true; } return false;
        }

        bool Take(string s)
        {
            if (MarkModify.Typed(s) is not { } n) return false; if (_modify == Modify.Offset) { if (n.How != ' ' || n.A <= 0) return false; _distance = n.A * MarkModify.Mm; return true; }
            if (_modify is Modify.Rotate or Modify.Scale && _spots.Count > 0) { if (n.How != ' ') return false; Apply(Made(default, n.A)); return true; }
            var from = _modify != null ? (_spots.Count > 0 ? _spots[^1] : (Point?)null) : _points.Count > 0 ? _points[^1] : null; if (from is not { } a) return false; var turn = Tab!.Doc.Transform(Tab.Page, Tab.Turn).Rotate; Vector v;
            if (n.How == ' ') { v = (_modify != null ? _cursor : _end) - a; if (v.Length < 1e-6) return false; v.Normalize(); v *= n.A; } else if (n.How == '<') { var r = n.B!.Value * Math.PI / 180; v = Shape.Seen(turn, Math.Cos(r) * n.A, Math.Sin(r) * n.A); } else v = Shape.Seen(turn, n.A, n.B!.Value);
            var to = a + v * MarkModify.Mm; if (_modify != null) { Spot(to); return true; } if (_tool is not { } k || k is MarkKind.Pen or MarkKind.Text) return false; _first = false; if (ManyPoints(k)) { _points.Add(to); Sketch(); } else { _end = to; Finish(); } return true;
        }

        /// <summary>A key that is part of a number. Only while a point is being waited for.</summary>
        public bool Type(K key, bool shift)
        {
            if (!Busy && _spots.Count == 0 && !(_modify == Modify.Offset && One != null)) return false; if (key == K.Back) { if (_typed == "") return false; _typed = _typed[..^1]; Hint(); return true; }
            char? c = shift ? key == K.OemComma ? '<' : null : key switch { >= K.D0 and <= K.D9 => (char)('0' + (key - K.D0)), >= K.NumPad0 and <= K.NumPad9 => (char)('0' + (key - K.NumPad0)), K.OemPeriod or K.Decimal => '.', K.OemComma => ',', K.OemMinus or K.Subtract => '-', _ => null };
            if (c == null || _typed.Length > 20) return false; _typed += c; Hint(); return true;
        }

        // ---- telling and showing ----

        /// <summary>Anticlockwise from the right, as seen.</summary>
        double Angle(Vector v) { var east = Shape.Seen(Tab!.Doc.Transform(Tab.Page, Tab.Turn).Rotate, 1, 0); return Math.Atan2(east.X * v.Y - east.Y * v.X, east * v); }

        string Length(Point a, Point b) { var v = b - a; if (v.Length < 1e-6) return ""; var d = Angle(v) * 180 / Math.PI; if (d < -0.05) d += 360; return $"   {v.Length / MarkModify.Mm:0.0} mm on paper, {Math.Abs(d):0.0}\u00b0"; }

        void Hint()
        {
            var say = ""; if (_modify is { } k)
            {
                var ask = _choosing ? "pick markups, or drag a box round them, then Enter" : k switch
                {
                    Modify.Trim => "click the part to take out. Escape ends", Modify.Extend => "click near the end to lengthen. Escape ends", Modify.Offset => One == null ? "click the markup. Escape ends" : _distance is { } d ? $"{d / MarkModify.Mm:0.##} mm on paper. Click the side it goes on" : "click where it goes, or type a distance in mm on paper",
                    Modify.Mirror => _spots.Count == 0 ? "first point of the mirror line" : "second point. Hold Ctrl to take the original away", Modify.Rotate => _spots.Count == 0 ? "point to turn about" : "click the angle, or type degrees", Modify.Scale => _spots.Count == 0 ? "point to scale from" : _spots.Count == 1 ? "type a scale such as 2, or click a reference point" : "click how far the reference point goes",
                    _ => _spots.Count == 0 ? "base point" : k == Modify.Copy ? "click where each copy goes, or type a distance. Escape ends" : "second point, or type a distance",
                }; say = $"{k}: {ask}"; if (_spots.Count > 0 && !_choosing) say += k == Modify.Rotate ? $"   {Angle(_cursor - _spots[0]) * 180 / Math.PI:0.0}\u00b0" : k == Modify.Scale ? "" : Length(_spots[^1], _cursor);
            }
            else if (Busy && _tool is { } tool && tool is not (MarkKind.Pen or MarkKind.Text)) say = tool + ": " + (ManyPoints(tool) ? "next point, Enter to finish" : "next point") + ", or type a distance" + Length(_points[^1], _end);
            if (_typed != "") say += "   > " + _typed; if (say == Prompt) return; Prompt = say; Hinted?.Invoke();
        }

        void ModAbove(DrawingContext d)
        {
            if (_track is { } k && (_modify != null || Busy || _moving)) { Point a = ToScreen(k.From), b = ToScreen(k.To); var v = b - a; if (v.Length > 1) { v.Normalize(); d.DrawLine(new Pen(Theme.Brush("GreenFill"), 1) { DashStyle = DashStyles.Dot }, a - v * 4000, b + v * 4000); } }
            foreach (var s in _spots) { var p = ToScreen(s); var pen = new Pen(Theme.Brush("OrangeFill"), 1.5); d.DrawLine(pen, p - new Vector(6, 0), p + new Vector(6, 0)); d.DrawLine(pen, p - new Vector(0, 6), p + new Vector(0, 6)); }
            if (_modify != null && _spots.Count > 0) d.DrawLine(new Pen(Theme.Brush("OrangeFill"), 1) { DashStyle = DashStyles.Dash }, ToScreen(_spots[0]), ToScreen(_cursor));
            if (_boxFrom is { } f) { var touch = _boxTo.X < f.X; d.DrawRectangle(Theme.Brush("HoverFill"), new Pen(Theme.Brush(touch ? "GreenFill" : "BlueFill"), 1.5) { DashStyle = touch ? DashStyles.Dash : DashStyles.Solid }, new Rect(f, _boxTo)); }
        }
    }
}
