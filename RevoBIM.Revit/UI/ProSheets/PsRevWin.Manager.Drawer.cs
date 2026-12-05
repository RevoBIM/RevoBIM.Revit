using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace RevoBIM.UI.ProSheets
{
    public static partial class PsRevWin
    {
        public partial class RevisionManager
        {
            // ==================================================================
            // the More properties drawer, the table's zoom, the scroll bar (1.59.0)
            // ==================================================================

            /// <summary>The columns of your own (every x_ column, and the + at the end) showing.
            /// Closed each time the manager opens.</summary>
            public bool MoreOpen;
            internal DataGridColumn PlusCol;
            internal DispatcherTimer MoreTimer;
            internal PsUi.GridZoom GridZoom;
            internal bool ScrollBarFixed;

            /// <summary>Whether a grid column sits in the drawer.</summary>
            internal bool InDrawer(DataGridColumn column)
            {
                if (column == null)
                    return false;
                if (ReferenceEquals(column, PlusCol))
                    return true;
                return (column.SortMemberPath ?? "").StartsWith("x_", StringComparison.Ordinal);
            }

            /// <summary>Show or hide the drawer's columns to match MoreOpen, and paint the arrow.
            /// Called at the end of every BuildColumns.</summary>
            internal void ApplyMore()
            {
                if (GridControl != null)
                {
                    foreach (var column in GridControl.Columns)
                    {
                        if (!InDrawer(column))
                            continue;
                        try
                        {
                            column.Visibility = MoreOpen ? Visibility.Visible : Visibility.Collapsed;
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                PaintMoreButton();
            }

            internal void PaintMoreButton()
            {
                int count = Staging != null && Staging.Columns != null ? Staging.Columns.Count : 0;
                PsUi.SetText(PsUi.Find(Window, "RevMoreText") as TextBlock,
                             MoreOpen ? "Fewer properties" : "More properties");
                if (PsUi.Find(Window, "RevMoreArrow") is UIElement arrow)
                {
                    try
                    {
                        // Right while closed (open the drawer), left while open (close it).
                        arrow.RenderTransform = MoreOpen ? new RotateTransform(180) : Transform.Identity;
                    }
                    catch (Exception)
                    {
                    }
                }
                if (PsUi.Find(Window, "RevMoreButton") is Button button)
                {
                    try
                    {
                        button.ToolTip = MoreOpen
                            ? "Hide the columns of your own again, and slide the window back"
                            : count == 0
                                ? "Open the drawer for columns of your own - none yet: its + adds one"
                                : string.Format(Inv,
                                    "Show the {0} column{1} of your own - Custom, Issue Status, Issued To and Issued Method",
                                    count, count == 1 ? "" : "s");
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            /// <summary>The arrow: slide the drawer open or closed.</summary>
            internal void ToggleMore(object sender = null, RoutedEventArgs args = null)
            {
                SetMore(!MoreOpen, true);
            }

            /// <summary>
            /// Open or close the drawer. Animated, the window widens (or narrows) like a drawer, with
            /// Description held at its width so the columns slide in from the right edge rather
            /// than squeezing it; once it settles Description takes up the slack again. Full screen,
            /// shrunk or not yet shown, the columns just appear or go.
            /// </summary>
            internal void SetMore(bool open, bool animate)
            {
                if (open == MoreOpen)
                    return;
                if (MoreTimer != null)
                    return;
                Commit();
                bool canSlide = animate && Window != null && Window.IsLoaded && Chrome != null &&
                                !Chrome.FullScreen && !Chrome.Shrunk;
                if (!canSlide)
                {
                    MoreOpen = open;
                    ApplyMore();
                    SayMore();
                    return;
                }
                var star = GridControl?.Columns.FirstOrDefault(column => column.Width.IsStar);
                double scale = GridZoom != null ? GridZoom.Scale : 1.0;
                double startWidth = Window.ActualWidth;
                double startLeft = Window.Left;
                double targetWidth, targetLeft = startLeft;
                Pin(star);
                if (open)
                {
                    MoreOpen = true;
                    ApplyMore();
                    try
                    {
                        Window.UpdateLayout();
                    }
                    catch (Exception)
                    {
                    }
                    double extra = DrawerWidth() * scale;
                    targetWidth = startWidth + extra;
                    var area = PsUi.WorkingArea(Window);
                    if (area != null)
                    {
                        var a = area.Value;
                        const double margin = 12;
                        targetWidth = Math.Min(targetWidth, a.Width - 2 * margin);
                        // Room to the right first; past the screen's edge the window moves left too.
                        double right = a.Left + a.Width - margin;
                        if (targetLeft + targetWidth > right)
                            targetLeft = Math.Max(a.Left + margin, right - targetWidth);
                    }
                    targetWidth = Math.Max(targetWidth, startWidth);
                }
                else
                {
                    double extra = DrawerWidth() * scale;
                    targetWidth = Math.Max(Window.MinWidth, startWidth - extra);
                }
                SayMoreBusy(open);
                Slide(startLeft, startWidth, targetLeft, targetWidth, () =>
                {
                    if (!open)
                    {
                        MoreOpen = false;
                        ApplyMore();
                    }
                    Unpin(star);
                    SayMore();
                });
            }

            /// <summary>The drawer's columns' width, as laid out now.</summary>
            internal double DrawerWidth()
            {
                if (GridControl == null)
                    return 0.0;
                try
                {
                    return GridControl.Columns
                        .Where(column => InDrawer(column) && column.Visibility == Visibility.Visible)
                        .Sum(column => double.IsNaN(column.ActualWidth) ? 0.0 : column.ActualWidth);
                }
                catch (Exception)
                {
                    return 0.0;
                }
            }

            /// <summary>Hold the star column at the pixels it has now, for the slide.</summary>
            internal static void Pin(DataGridColumn column)
            {
                if (column == null)
                    return;
                try
                {
                    double width = column.ActualWidth;
                    if (!double.IsNaN(width) && width > 0)
                        column.Width = new DataGridLength(width);
                }
                catch (Exception)
                {
                }
            }

            internal static void Unpin(DataGridColumn column)
            {
                if (column == null)
                    return;
                try
                {
                    column.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
                }
                catch (Exception)
                {
                }
            }

            /// <summary>Move the window's left edge and width to their targets, quick at first and
            /// settling at the end - the same drawer timing as Shrink.</summary>
            internal void Slide(double fromLeft, double fromWidth, double toLeft, double toWidth, Action done)
            {
                var started = DateTime.UtcNow;
                var timer = new DispatcherTimer(DispatcherPriority.Render, Window.Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(PsUi.Chrome.DrawerTickMs),
                };
                MoreTimer = timer;

                void Finish()
                {
                    try
                    {
                        timer.Stop();
                    }
                    catch (Exception)
                    {
                    }
                    MoreTimer = null;
                    try
                    {
                        Window.Left = toLeft;
                        Window.Width = toWidth;
                    }
                    catch (Exception)
                    {
                    }
                    try
                    {
                        done?.Invoke();
                    }
                    catch (Exception)
                    {
                    }
                    RefreshScroll();
                }

                timer.Tick += (sender, args) =>
                {
                    double progress = (DateTime.UtcNow - started).TotalSeconds / PsUi.Chrome.DrawerSeconds;
                    if (progress >= 1.0)
                    {
                        Finish();
                        return;
                    }
                    double eased = PsUi.EaseOut(progress);
                    try
                    {
                        Window.Left = fromLeft + (toLeft - fromLeft) * eased;
                        Window.Width = fromWidth + (toWidth - fromWidth) * eased;
                    }
                    catch (Exception)
                    {
                        Finish();
                    }
                };
                timer.Start();
            }

            internal void SayMoreBusy(bool open)
            {
                SayCore(open ? "Opening the columns of your own..." : "Putting the columns of your own away...");
            }

            internal void SayMore()
            {
                int count = Staging != null && Staging.Columns != null ? Staging.Columns.Count : 0;
                SayCore(MoreOpen
                    ? (count == 0
                        ? "No columns of your own yet - the + at the end of the table adds one."
                        : string.Format(Inv, "{0} column{1} of your own showing. The arrow top right puts them away.",
                                        count, count == 1 ? "" : "s"))
                    : "Columns of your own put away - More properties, top right, brings them back.");
            }

            /// <summary>The window's - and + and Ctrl + wheel over the table: the table and its
            /// bands bigger or smaller. Kept per machine as rev_grid_scale.</summary>
            internal void WireZoom()
            {
                try
                {
                    GridZoom = new PsUi.GridZoom(
                        PsUi.Find(Window, "RevisionZoomHost") as FrameworkElement, Settings, "rev_grid_scale",
                        PsUi.Find(Window, "RevZoomOutButton") as ButtonBase,
                        PsUi.Find(Window, "RevZoomResetButton") as ContentControl,
                        PsUi.Find(Window, "RevZoomInButton") as ButtonBase);
                }
                catch (Exception)
                {
                    GridZoom = null;
                }
                if (PsUi.Find(Window, "RevMoreButton") is ButtonBase more)
                {
                    try
                    {
                        more.Click += ToggleMore;
                    }
                    catch (Exception)
                    {
                    }
                }
                if (GridControl != null)
                {
                    try
                    {
                        GridControl.Loaded += (sender, args) => FixScrollBar();
                        GridControl.SizeChanged += (sender, args) => RefreshScroll();
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            /// <summary>
            /// The horizontal scroll bar across the whole width of the table. WPF's DataGrid starts
            /// it after the frozen columns (Sequence stays put while the rest scroll), which left a
            /// dead block at its left and a bar that looked cut off as the window was resized.
            /// </summary>
            internal void FixScrollBar()
            {
                if (ScrollBarFixed)
                    return;
                var viewer = Scroller();
                if (viewer == null)
                    return;
                try
                {
                    viewer.ApplyTemplate();
                    if (!(viewer.Template?.FindName("PART_HorizontalScrollBar", viewer) is ScrollBar bar))
                        return;
                    if (VisualTreeHelper.GetParent(bar) is Grid holder)
                    {
                        Grid.SetColumn(bar, 0);
                        Grid.SetColumnSpan(bar, Math.Max(1, holder.ColumnDefinitions.Count));
                        // The holder sits under the headings only; from the left edge it has the
                        // row headers' column too (zero wide here, kept in case they come back).
                        if (VisualTreeHelper.GetParent(holder) is Grid && Grid.GetColumn(holder) == 1)
                        {
                            Grid.SetColumn(holder, 0);
                            Grid.SetColumnSpan(holder, 2);
                        }
                    }
                    ScrollBarFixed = true;
                }
                catch (Exception)
                {
                }
                RefreshScroll();
            }

            /// <summary>After a resize, a zoom or the drawer: once layout has settled, have the
            /// scroll viewer measure its extent again, so the bar shows, hides and sizes its thumb
            /// to the width the columns take now - WPF's grid can keep the old extent with a star
            /// column in it.</summary>
            internal void RefreshScroll()
            {
                void Again()
                {
                    var viewer = BandScroller ?? Scroller();
                    if (viewer == null)
                        return;
                    try
                    {
                        if (viewer.Content is UIElement content)
                            content.InvalidateMeasure();
                        viewer.InvalidateMeasure();
                        viewer.InvalidateScrollInfo();
                    }
                    catch (Exception)
                    {
                    }
                    BandSig = null;
                }

                try
                {
                    Window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Again));
                }
                catch (Exception)
                {
                    Again();
                }
            }
        }
    }
}
