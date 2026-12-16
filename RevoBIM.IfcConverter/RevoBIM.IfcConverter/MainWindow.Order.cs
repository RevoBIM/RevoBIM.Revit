using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace RevoBIM.IfcConverter
{
    /// <summary>The order of the list, which is the order files convert in: buttons, keys, dragging and removing, before and during a run.</summary>
    public partial class MainWindow
    {
        private RowView pressed;
        private Point pressedAt;
        private bool dragging;
        private int cameFrom;

        private void ArmOrder()
        {
            UpButton.Click += (s, e) => MoveSelected(-1);
            DownButton.Click += (s, e) => MoveSelected(1);
            RemoveButton.Click += (s, e) => Remove(List.SelectedItems.Cast<RowView>().ToList());
            List.PreviewKeyDown += (s, e) =>
            {
                Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
                if (key == Key.Delete) Remove(List.SelectedItems.Cast<RowView>().ToList());
                else if (alt && key == Key.Up) MoveSelected(-1);
                else if (alt && key == Key.Down) MoveSelected(1);
                else return;
                e.Handled = true;
            };
            PreviewKeyDown += (s, e) => { if (dragging && e.Key == Key.Escape) { EndDrag(false); e.Handled = true; } };

            ListHost.PreviewMouseLeftButtonDown += (s, e) =>
            {
                pressed = OnButtonOrBar(e.OriginalSource) ? null : (e.OriginalSource as FrameworkElement)?.DataContext as RowView;
                if (pressed != null && !CanMove(pressed)) pressed = null;
                pressedAt = e.GetPosition(ListHost);
            };
            ListHost.PreviewMouseMove += (s, e) =>
            {
                if (pressed == null || e.LeftButton != MouseButtonState.Pressed) return;
                if (!dragging)
                {
                    if (Math.Abs(e.GetPosition(ListHost).Y - pressedAt.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
                    cameFrom = rows.IndexOf(pressed);
                    if (cameFrom < 0) return;
                    dragging = true;
                    // Off the list, which would select every row the pointer passes.
                    ListHost.CaptureMouse();
                    ListHost.Cursor = Cursors.SizeNS;
                    List.SelectedItem = pressed;
                }
                Drag(e);
                e.Handled = true;
            };
            ListHost.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (dragging) { EndDrag(true); e.Handled = true; }
                pressed = null;
            };
            ListHost.LostMouseCapture += (s, e) => { if (dragging && !ListHost.IsMouseCaptured) EndDrag(true); };
        }

        private static bool OnButtonOrBar(object source)
        {
            for (var at = source as DependencyObject; at != null; at = at is Visual ? VisualTreeHelper.GetParent(at) : null)
                if (at is ButtonBase || at is ScrollBar) return true;
            return false;
        }

        /// <summary>While files convert, only those still waiting have an order left to change.</summary>
        private bool CanMove(RowView row) { return !Busy || row.Row.State == RowState.Waiting; }

        // The row goes along with the pointer, so the list always shows the order it will have.
        private void Drag(MouseEventArgs e)
        {
            int at = rows.IndexOf(pressed);
            if (at < 0) { EndDrag(false); return; }
            while (at > 0 && Middle(at - 1) is double above && e.GetPosition(ListHost).Y < above) { rows.Move(at, at - 1); at--; List.UpdateLayout(); }
            while (at < rows.Count - 1 && Middle(at + 1) is double below && e.GetPosition(ListHost).Y > below) { rows.Move(at, at + 1); at++; List.UpdateLayout(); }
            Number();
            List.ScrollIntoView(pressed);
        }

        private double? Middle(int index)
        {
            return List.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement row ? row.TranslatePoint(new Point(0, row.ActualHeight / 2), ListHost).Y : (double?)null;
        }

        private void EndDrag(bool keep)
        {
            if (!dragging) return;
            dragging = false;
            RowView row = pressed;
            pressed = null;
            ListHost.ReleaseMouseCapture();
            ListHost.ClearValue(CursorProperty);
            int at = rows.IndexOf(row);
            if (!keep && at >= 0) rows.Move(at, Math.Min(cameFrom, rows.Count - 1));
            List.SelectedItem = row;
            if (keep) Requeue();
            Update();
        }

        internal void MoveSelected(int step)
        {
            // From the end they move towards, so a block stays a block and stops together at the edge.
            List<RowView> moving = rows.Where(row => List.SelectedItems.Contains(row) && CanMove(row)).ToList();
            if (step > 0) moving.Reverse();
            int edge = step < 0 ? 0 : rows.Count - 1;
            foreach (RowView row in moving)
            {
                int at = rows.IndexOf(row);
                if (at == edge) { edge -= step; continue; }
                rows.Move(at, at + step);
            }
            foreach (RowView row in moving) if (!List.SelectedItems.Contains(row)) List.SelectedItems.Add(row);
            if (moving.Count > 0) List.ScrollIntoView(moving[0]);
            Requeue();
            Update();
        }

        private void RemoveRow(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is RowView row) Remove(new List<RowView> { row });
        }

        internal void Remove(List<RowView> which)
        {
            foreach (RowView row in which.Where(row => !Busy || row.Row.State != RowState.Running)) rows.Remove(row);
            Requeue();
            Update();
        }

        /// <summary>Tells a running batch what is still to be done, and in which order.</summary>
        private void Requeue()
        {
            if (!Busy) return;
            try
            {
                BatchRow begun = batch.Rearrange(rows.Where(view => view.Row.State == RowState.Waiting && view.Row.Target.Length > 0).Select(view => view.Row).ToList(), out bool _);
                // Taken out just as Revit began it: it is being converted, so it goes back on the list.
                if (begun != null && begun.State != RowState.Done && begun.State != RowState.Failed && rows.All(view => view.Row != begun)) rows.Insert(0, new RowView(begun) { Classes = new Dictionary<string, int>() });
            }
            catch (Exception error) { Prompt.Ask(this, "The order could not be changed.", error.Message, "Close"); }
        }

        /// <summary>Each file's place in the queue: what Convert would do, or what is still to come.</summary>
        private void Number()
        {
            bool busy = Busy, any = rows.Any(row => row.Row.State != RowState.Done);
            int place = 0;
            foreach (RowView row in rows)
            {
                bool counts = busy ? row.Row.State == RowState.Waiting : !any || row.Row.State != RowState.Done;
                row.Place = counts ? (++place).ToString() : "";
                row.Removable = !busy || row.Row.State != RowState.Running;
                row.Refresh();
            }
        }
    }
}
