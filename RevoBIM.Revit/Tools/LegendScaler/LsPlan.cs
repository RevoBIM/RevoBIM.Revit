using System;
using System.Collections.Generic;
using System.Linq;

namespace RevoBIM.Tools.LegendScaler
{
    // Legend Scaler's rules, with no Revit in them (port of lgs_core.py 1.1.3; checked by RevoBIM.Revit.Tests).
    //
    // Revit sizes text, symbols and tags on PAPER and everything else in the MODEL. Change a legend from 1:100 to 1:50 and
    // the text halves in the model while the spacing between the rows stays as it was, so the layout falls apart. Multiply
    // every position by new / old about one fixed point and each element lands on the same place on paper as before:
    //
    //     k = new scale / old scale
    //     new position = fixed point + k * (old position - fixed point)
    //
    // All lengths are feet, in the view's own right / up axes.

    /// <summary>What an element is, as far as scaling is concerned.</summary>
    internal enum LsKind
    {
        /// <summary>Text notes: sized on paper.</summary>
        Text,
        /// <summary>Generic annotations: sized on paper.</summary>
        Symbol,
        /// <summary>Tags and keynotes: sized on paper.</summary>
        Tag,
        /// <summary>Legend components and detail items: real size.</summary>
        Component,
        /// <summary>Anything else that can be moved: real size.</summary>
        Other,
        /// <summary>Detail lines: can be resized.</summary>
        Line,
        /// <summary>Filled and masking regions: can be resized.</summary>
        Region,
        /// <summary>Line based detail items: can be resized.</summary>
        Span,
        /// <summary>Pictures: can be resized.</summary>
        Image,
        /// <summary>CAD imports: can be resized.</summary>
        Import,
        /// <summary>Dimensions: follow what they measure.</summary>
        Dim,
    }

    internal readonly struct LsPoint
    {
        public readonly double X, Y;

        public LsPoint(double x, double y)
        {
            X = x;
            Y = y;
        }

        public static LsPoint operator +(LsPoint a, LsPoint b) { return new LsPoint(a.X + b.X, a.Y + b.Y); }
        public static LsPoint operator -(LsPoint a, LsPoint b) { return new LsPoint(a.X - b.X, a.Y - b.Y); }
    }

    internal sealed class LsBox
    {
        public readonly double X0, Y0, X1, Y1;

        public LsBox(double x0, double y0, double x1, double y1)
        {
            X0 = x0;
            Y0 = y0;
            X1 = x1;
            Y1 = y1;
        }

        public double Width { get { return X1 - X0; } }
        public double Height { get { return Y1 - Y0; } }
        public double Area { get { return Math.Max(0.0, Width) * Math.Max(0.0, Height); } }
        public LsPoint Centre { get { return new LsPoint((X0 + X1) / 2.0, (Y0 + Y1) / 2.0); } }

        public bool Contains(LsPoint p, double tolerance = 0.0)
        {
            return X0 - tolerance <= p.X && p.X <= X1 + tolerance && Y0 - tolerance <= p.Y && p.Y <= Y1 + tolerance;
        }

        /// <summary>True when the boxes share more than the gap. A negative gap lets boxes that only come close count.</summary>
        public bool Overlaps(LsBox other, double gap)
        {
            return Math.Min(X1, other.X1) - Math.Max(X0, other.X0) > gap && Math.Min(Y1, other.Y1) - Math.Max(Y0, other.Y0) > gap;
        }

        /// <summary>To half a millimetre, wherever they are.</summary>
        public bool SameSize(LsBox other)
        {
            return Math.Abs(Width - other.Width) < 0.5 / LsPlan.Mm && Math.Abs(Height - other.Height) < 0.5 / LsPlan.Mm;
        }

        /// <summary>The box as it prints at a scale.</summary>
        public LsBox OnPaper(double scale)
        {
            return new LsBox(X0 / scale, Y0 / scale, X1 / scale, Y1 / scale);
        }

        /// <summary>Null when there are no points.</summary>
        public static LsBox Of(IEnumerable<LsPoint> points)
        {
            return Union(points.Select(p => new LsBox(p.X, p.Y, p.X, p.Y)));
        }

        /// <summary>The box round all of them; nulls are left out, and null comes back when nothing is left.</summary>
        public static LsBox Union(IEnumerable<LsBox> boxes)
        {
            LsBox all = null;
            foreach (LsBox b in boxes)
            {
                if (b == null) continue;
                all = all == null ? b : new LsBox(Math.Min(all.X0, b.X0), Math.Min(all.Y0, b.Y0), Math.Max(all.X1, b.X1), Math.Max(all.Y1, b.Y1));
            }
            return all;
        }

        /// <summary>Index pairs (lower first) of overlapping boxes, by a sweep along x, not everything against everything.</summary>
        public static List<KeyValuePair<int, int>> ClosePairs(IList<LsBox> boxes, double gap)
        {
            var live = new List<int>();
            var pairs = new List<KeyValuePair<int, int>>();
            foreach (int i in Enumerable.Range(0, boxes.Count).OrderBy(n => boxes[n].X0))
            {
                double left = boxes[i].X0;
                live.RemoveAll(j => !(boxes[j].X1 - left > gap));
                foreach (int j in live)
                    if (boxes[i].Overlaps(boxes[j], gap)) pairs.Add(new KeyValuePair<int, int>(Math.Min(i, j), Math.Max(i, j)));
                live.Add(i);
            }
            return pairs;
        }
    }

    /// <summary>A leader's end or elbow.</summary>
    internal readonly struct LsLeader
    {
        public readonly bool Elbow;
        public readonly LsPoint At;

        public LsLeader(bool elbow, LsPoint at)
        {
            Elbow = elbow;
            At = at;
        }
    }

    /// <summary>One element, as the plan sees it.</summary>
    internal sealed class LsItem
    {
        /// <summary>The element id.</summary>
        public readonly long Key;
        public readonly LsKind Kind;
        /// <summary>What it covers in the view.</summary>
        public readonly LsBox Box;
        /// <summary>The point the tool places: a text note's position, a symbol's insertion point, a family's symbol.</summary>
        public LsPoint Anchor;
        public List<LsLeader> Leaders = new List<LsLeader>();
        /// <summary>Polylines for the preview.</summary>
        public List<List<LsPoint>> Strokes = new List<List<LsPoint>>();
        /// <summary>The elements a dimension measures.</summary>
        public List<long> Refs = new List<long>();
        /// <summary>A dimension with a straight line, which can be brought across square to itself.</summary>
        public bool Straight;
        /// <summary>Never joined to its neighbours (legend components).</summary>
        public bool Loose;
        /// <summary>A wall or pipe legend component's Host Length, else null.</summary>
        public double? Host;
        /// <summary>A family that is only lines, so it can be redrawn.</summary>
        public bool Flat;

        public LsItem(long key, LsKind kind, LsBox box, LsPoint? anchor = null)
        {
            Key = key;
            Kind = kind;
            Box = box;
            Anchor = anchor ?? box.Centre;
        }

        public bool OnPaper { get { return Kind == LsKind.Text || Kind == LsKind.Symbol || Kind == LsKind.Tag; } }

        public bool Drawn
        {
            get { return Kind == LsKind.Line || Kind == LsKind.Region || Kind == LsKind.Span || Kind == LsKind.Image || Kind == LsKind.Import; }
        }

        public bool RealSize { get { return Kind == LsKind.Component || Kind == LsKind.Other; } }
    }

    /// <summary>Drawn elements that touch, moved as one so a drawing stays whole.</summary>
    internal sealed class LsPiece
    {
        public readonly List<long> Keys;
        public readonly LsBox Box;
        public LsPoint Delta;

        public LsPiece(List<long> keys, LsBox box)
        {
            Keys = keys;
            Box = box;
        }
    }

    /// <summary>
    /// Where everything goes when a view changes from one scale to another.
    /// Resize on: lines, regions, images and CAD are resized with the layout, so they print exactly as they did.
    /// Resize off: they keep the size they were drawn at; whatever touches moves as one piece, and the notes are laid out
    /// round it.
    /// </summary>
    internal sealed class LsPlan
    {
        public const double Mm = 304.8;
        /// <summary>Drawn things this close belong together.</summary>
        private const double Touch = 3.0 / Mm;
        /// <summary>A leader this close to a component points at it.</summary>
        private const double LeaderTouch = 5.0 / Mm;
        /// <summary>A piece with this much of the area is "the drawing".</summary>
        private const double MainShare = 0.5;
        /// <summary>Overlapping by less than this on paper is not touching.</summary>
        private const double OverlapGap = 0.3 / Mm;

        public readonly double Old, New, K;
        public readonly bool Resize;
        /// <summary>Flat families are redrawn as detail lines too.</summary>
        public readonly bool Redraw;
        public readonly List<LsItem> Items;
        /// <summary>The top left corner stays put: that is where a legend is read from.</summary>
        public readonly LsPoint Fixed;
        public readonly List<LsPiece> Pieces = new List<LsPiece>();
        public readonly Dictionary<long, LsPiece> PieceOf = new Dictionary<long, LsPiece>();
        public LsPiece Main { get; private set; }

        public LsPlan(List<LsItem> items, int oldScale, int newScale, bool resize, bool redraw = false)
        {
            Old = oldScale;
            New = newScale;
            K = New / Old;
            Resize = resize;
            Redraw = redraw;
            Items = items;
            LsBox whole = LsBox.Union(items.Select(i => i.Box));
            Fixed = whole == null ? new LsPoint(0.0, 0.0) : new LsPoint(whole.X0, whole.Y1);
            if (!resize) MakePieces();
        }

        // ---------------------------------------------------------- pieces

        /// <summary>Joins up lines, regions and detail items that touch each other.</summary>
        private static List<LsPiece> BuildPieces(IEnumerable<LsItem> items)
        {
            List<LsItem> drawn = items.Where(i => i.Box != null && (i.Drawn || (i.RealSize && !i.Loose))).ToList();
            int[] parent = Enumerable.Range(0, drawn.Count).ToArray();
            Func<int, int> find = n =>
            {
                while (parent[n] != n)
                {
                    parent[n] = parent[parent[n]];
                    n = parent[n];
                }
                return n;
            };
            foreach (KeyValuePair<int, int> pair in LsBox.ClosePairs(drawn.Select(i => i.Box).ToList(), -Touch))
            {
                int a = find(pair.Key), b = find(pair.Value);
                if (a != b) parent[b] = a;
            }
            return Enumerable.Range(0, drawn.Count).GroupBy(find).OrderBy(g => g.Key)
                .Select(g => new LsPiece(g.Select(n => drawn[n].Key).ToList(), LsBox.Union(g.Select(n => drawn[n].Box)))).ToList();
        }

        private void MakePieces()
        {
            Pieces.AddRange(BuildPieces(Items));
            if (Pieces.Count == 0) return;
            foreach (LsPiece piece in Pieces)
                foreach (long key in piece.Keys) PieceOf[key] = piece;
            LsPiece biggest = Pieces.OrderByDescending(p => p.Box.Area).First();
            double everything = Pieces.Sum(p => p.Box.Area);
            if (everything > 0 && biggest.Box.Area >= MainShare * everything)
            {
                Main = biggest;
                biggest.Delta = Scaled(biggest.Box.Centre) - biggest.Box.Centre;
            }
            foreach (LsPiece piece in Pieces)
                if (piece != Main) piece.Delta = Place(piece.Box.Centre) - piece.Box.Centre;
        }

        /// <summary>The piece an element travels with, if any.</summary>
        private LsPiece PieceFor(LsItem item)
        {
            LsPiece piece;
            if (PieceOf.TryGetValue(item.Key, out piece)) return piece;
            if (item.Kind == LsKind.Dim)
                foreach (long key in item.Refs)
                    if (PieceOf.TryGetValue(key, out piece)) return piece;
            if (item.OnPaper && item.Box != null)
                return Pieces.Where(p => p.Box.Contains(item.Box.Centre)).OrderBy(p => p.Box.Area).FirstOrDefault();
            return null;
        }

        // ---------------------------------------------------------- positions

        /// <summary>The same place on paper.</summary>
        public LsPoint Scaled(LsPoint p)
        {
            return new LsPoint(Fixed.X + K * (p.X - Fixed.X), Fixed.Y + K * (p.Y - Fixed.Y));
        }

        /// <summary>
        /// The same place on paper, allowing for a drawing that kept its real size: what sits inside it stays where it is on
        /// it, what sits beside it keeps its gap to the edge.
        /// </summary>
        private LsPoint Place(LsPoint p)
        {
            LsPoint q = Scaled(p);
            if (Main == null) return q;
            LsBox box = Main.Box;
            if (box.Contains(p)) return p + Main.Delta;
            double push = (1.0 - K) / 2.0;
            if (p.X < box.X0) return new LsPoint(q.X - push * box.Width, q.Y);
            if (p.X > box.X1) return new LsPoint(q.X + push * box.Width, q.Y);
            if (p.Y < box.Y0) return new LsPoint(q.X, q.Y - push * box.Height);
            return new LsPoint(q.X, q.Y + push * box.Height);
        }

        /// <summary>Where the element's anchor has to end up.</summary>
        public LsPoint Target(LsItem item)
        {
            if (Resize) return Scaled(item.Anchor);
            LsPiece piece = PieceFor(item);
            return piece != null ? item.Anchor + piece.Delta : Place(item.Anchor);
        }

        public bool Resizes(LsItem item)
        {
            return Resize && (item.Drawn || (Redraw && item.Flat));
        }

        /// <summary>
        /// Where a leader's end or elbow goes. An elbow belongs to its text, so the landing stays level with it; an end
        /// belongs to whatever it points at.
        /// </summary>
        public LsPoint LeaderPoint(LsItem item, LsLeader leader)
        {
            return leader.Elbow ? After(item, leader.At) : LeaderEnd(leader.At);
        }

        /// <summary>An end that points at something kept at its real size has to stay on it, not on the bare paper position.</summary>
        private LsPoint LeaderEnd(LsPoint p)
        {
            LsItem holder = null;
            foreach (LsItem item in Items)
            {
                if (item.Box == null || item.OnPaper || item.Kind == LsKind.Dim || Resizes(item)) continue;
                if (item.Box.Contains(p, LeaderTouch) && (holder == null || item.Box.Area < holder.Box.Area)) holder = item;
            }
            if (holder != null) return p + (Target(holder) - holder.Anchor);
            return Resize ? Scaled(p) : Place(p);
        }

        // ---------------------------------------------------------- sizes afterwards

        /// <summary>How the element's size in the model changes, across and up.</summary>
        private LsPoint SizeFactor(LsItem item)
        {
            if (item.OnPaper || Resizes(item)) return new LsPoint(K, K);
            if (Resize && item.Host > 0)
            {
                // a wall or pipe sample: only its length can be changed
                double host = item.Host.Value;
                if (Math.Abs(item.Box.Width - host) < 0.02 * host) return new LsPoint(K, 1.0);
                if (Math.Abs(item.Box.Height - host) < 0.02 * host) return new LsPoint(1.0, K);
            }
            return new LsPoint(1.0, 1.0);
        }

        /// <summary>Where a point of the element ends up.</summary>
        public LsPoint After(LsItem item, LsPoint p)
        {
            LsPoint factor = SizeFactor(item), to = Target(item);
            return new LsPoint(to.X + factor.X * (p.X - item.Anchor.X), to.Y + factor.Y * (p.Y - item.Anchor.Y));
        }

        public LsBox AfterBox(LsItem item)
        {
            return LsBox.Of(new[] { After(item, new LsPoint(item.Box.X0, item.Box.Y0)), After(item, new LsPoint(item.Box.X1, item.Box.Y1)) });
        }

        /// <summary>
        /// Families that will run into something they were clear of. They print at a different size at the new scale (that is
        /// what the scale is for), so a big enough jump can close the gap to the text. <paramref name="measured"/>: boxes
        /// read after a run, used in place of the worked-out ones.
        /// </summary>
        public List<long> NewOverlaps(IDictionary<long, LsBox> measured = null)
        {
            List<LsItem> look = Items.Where(i => i.Box != null && (i.OnPaper || i.RealSize)).ToList();
            var was = new HashSet<KeyValuePair<int, int>>(LsBox.ClosePairs(look.Select(i => i.Box.OnPaper(Old)).ToList(), OverlapGap));
            List<LsBox> now = look.Select(i =>
            {
                LsBox box = null;
                if (measured != null) measured.TryGetValue(i.Key, out box);
                return (box ?? AfterBox(i)).OnPaper(New);
            }).ToList();
            var keys = new List<long>();
            foreach (KeyValuePair<int, int> pair in LsBox.ClosePairs(now, OverlapGap))
            {
                if (was.Contains(pair)) continue;
                foreach (LsItem item in new[] { look[pair.Key], look[pair.Value] })
                    if (item.RealSize && !keys.Contains(item.Key)) keys.Add(item.Key);
            }
            return keys;
        }
    }

    internal enum LsTurn { None, Clockwise, Anticlockwise }

    /// <summary>
    /// Where a point of the view shows on a sheet, and back. View.Outline is the view's extents divided by its scale, and its
    /// middle is the viewport's.
    /// </summary>
    internal static class LsSheet
    {
        private static LsPoint FromMiddle(LsPoint outlineCentre, double scale, LsPoint p, LsTurn turn)
        {
            double x = p.X / scale - outlineCentre.X, y = p.Y / scale - outlineCentre.Y;
            if (turn == LsTurn.Clockwise) return new LsPoint(y, -x);
            if (turn == LsTurn.Anticlockwise) return new LsPoint(-y, x);
            return new LsPoint(x, y);
        }

        public static LsPoint OnSheet(LsPoint boxCentre, LsPoint outlineCentre, double scale, LsPoint p, LsTurn turn)
        {
            return boxCentre + FromMiddle(outlineCentre, scale, p, turn);
        }

        /// <summary>The viewport middle that puts point p of the view at a place on the sheet.</summary>
        public static LsPoint ViewportCentre(LsPoint onSheet, LsPoint outlineCentre, double scale, LsPoint p, LsTurn turn)
        {
            return onSheet - FromMiddle(outlineCentre, scale, p, turn);
        }
    }

    internal enum LsInk { Text, Line, Family }

    internal sealed class LsShape
    {
        public LsInk Ink;
        public List<LsPoint> Points;
    }

    /// <summary>
    /// The before and after pictures: polylines in paper feet, both measured from the point that stays put, and the box that
    /// holds both so they can be drawn at one size.
    /// </summary>
    internal sealed class LsPreview
    {
        private const int Limit = 1500;

        public readonly List<LsShape> Before = new List<LsShape>();
        public readonly List<LsShape> After = new List<LsShape>();
        public readonly LsBox Whole;

        public LsPreview(LsPlan plan)
        {
            Func<LsPoint, double, LsPoint> paper = (p, scale) => new LsPoint((p.X - plan.Fixed.X) / scale, (p.Y - plan.Fixed.Y) / scale);
            foreach (LsItem item in plan.Items.Take(Limit))
            {
                if (item.Box == null) continue;
                LsInk ink = item.OnPaper ? LsInk.Text : item.Drawn || item.Kind == LsKind.Dim ? LsInk.Line : LsInk.Family;
                if (item.Strokes.Count > 0)
                {
                    foreach (List<LsPoint> stroke in item.Strokes)
                    {
                        Before.Add(new LsShape { Ink = ink, Points = stroke.Select(p => paper(p, plan.Old)).ToList() });
                        After.Add(new LsShape { Ink = ink, Points = stroke.Select(p => paper(plan.After(item, p), plan.New)).ToList() });
                    }
                }
                else if (item.Kind != LsKind.Dim)
                {
                    Before.Add(new LsShape { Ink = ink, Points = Corners(item.Box).Select(p => paper(p, plan.Old)).ToList() });
                    After.Add(new LsShape { Ink = ink, Points = Corners(plan.AfterBox(item)).Select(p => paper(p, plan.New)).ToList() });
                }
            }
            Whole = BoxOf(Before.Concat(After));
        }

        private static LsPoint[] Corners(LsBox b)
        {
            return new[] { new LsPoint(b.X0, b.Y0), new LsPoint(b.X1, b.Y0), new LsPoint(b.X1, b.Y1), new LsPoint(b.X0, b.Y1), new LsPoint(b.X0, b.Y0) };
        }

        public static LsBox BoxOf(IEnumerable<LsShape> shapes)
        {
            return LsBox.Union(shapes.Select(s => LsBox.Of(s.Points)));
        }

        /// <summary>Draws <paramref name="whole"/> centred in a canvas whose y points down: x = dx + s * x, y = dy - s * y.</summary>
        public static void Fit(LsBox whole, double wide, double high, out double s, out double dx, out double dy, double margin = 10.0)
        {
            s = 1.0;
            dx = dy = 0.0;
            if (whole == null) return;
            double w = Math.Max(whole.Width, 1e-9), h = Math.Max(whole.Height, 1e-9);
            s = Math.Min(Math.Max(1.0, wide - 2 * margin) / w, Math.Max(1.0, high - 2 * margin) / h);
            dx = (wide - s * w) / 2.0 - s * whole.X0;
            dy = (high - s * h) / 2.0 + s * whole.Y1;
        }
    }
}
