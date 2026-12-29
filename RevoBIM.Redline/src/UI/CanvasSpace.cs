using System;
using System.Windows;
using System.Windows.Media;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    sealed partial class DocTab
    {
        /// <summary>A picture that was snipped or dropped in, or null for a drawing.</summary>
        public ISnip? Snip => Doc is ISnip { Picture: not null } s ? s : null;
        /// <summary>The paper this one was given, when it isn't the one in Settings.</summary>
        internal string? Paper;
    }

    /// <summary>A snip's page is made bigger by pulling its edges, to have clear space to write in.</summary>
    sealed partial class DrawingCanvas
    {
        (int X, int Y)? _grip; Rect? _pull;

        ISnip? Pullable => Tab is { CanMark: true } t && _tool == null && _modify == null ? t.Snip : null;

        (int X, int Y)? GripAt(Point p)
        {
            if (Pullable is not { } s || HandleAt(p) >= 0) return null; foreach (var g in Snips.Grips) if ((ToScreen(Snips.At(s.Space, g)) - p).Length <= Grab + 2) return g; return null;
        }

        internal bool PressGrip(Point p) { if (GripAt(p) is not { } g) return false; _grip = g; _pull = Pullable!.Space; return true; }

        internal void DragGrip(Point p) { if (_grip is not { } g || Tab?.Snip is not { } s) return; _pull = Snips.Pull(s.Picture!.Value, s.Space, g, ToPage(p)); Refresh(); }

        internal bool ReleaseGrip()
        {
            if (_grip == null) return false; _grip = null; var to = _pull; _pull = null; if (to is { } r && Tab?.Snip is { } s && r != s.Space) { Tab.Marks.Grow("Canvas size", r); Edited?.Invoke(); } Refresh(); return true;
        }

        void Edges(DrawingContext d, DocTab t)
        {
            if (_pull is { } r) d.DrawRectangle(Theme.Brush("HoverFill"), new Pen(Theme.Brush("OrangeFill"), 1.5) { DashStyle = DashStyles.Dash }, new Rect(ToScreen(r.TopLeft), ToScreen(r.BottomRight)));
            if (Pullable is not { } s) return; var pen = new Pen(Theme.Brush("OrangeFill"), 1.5); var inside = Theme.Brush("FieldFill"); foreach (var g in Snips.Grips) { var p = ToScreen(Snips.At(_pull ?? s.Space, g)); d.DrawRectangle(inside, pen, new Rect(p.X - 4.5, p.Y - 4.5, 9, 9)); }
        }

        /// <summary>At the size it was on the screen, when it fits. A small snip blown up to fill the window is no use.</summary>
        internal void Natural() { if (Tab == null) return; Now(); if (Tab.View.Zoom > 96 / 72.0) Change(v => v.ZoomAt(v.Width / 2, v.Height / 2, 96 / 72.0 / v.Zoom)); }

        /// <summary>The page has a new size. What was on screen stays where it was.</summary>
        internal void Grown(Point was)
        {
            if (Tab is not { } t || t.Snip is not { } s) return; _goal = null; var turned = t.Turn % 2 != 0; t.View.Pan(0, 0); t.View.SetPage(turned ? new Size(s.Space.Height, s.Space.Width) : s.Space.Size); var now = ToScreen(s.Picture!.Value.TopLeft); t.View.Pan(was.X - now.X, was.Y - now.Y); Repainted(); Settle(); Moved?.Invoke();
        }
    }
}