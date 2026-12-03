using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace RevoBIM.Helpers
{
    /// <summary>
    /// Keeps every RevoBIM window on a screen it fits on.
    ///
    /// On show: a window (or its remembered size) bigger than the monitor it opens on is shrunk to that monitor's
    /// work area, its minimum size lowered to match if that is what stood in the way, and it is moved so the whole
    /// of it is on that monitor. So a tool laid out for a large screen opens whole on a 1920 x 1080 laptop at 125 %.
    ///
    /// While open: when monitors are unplugged, rearranged or rescaled (WM_DISPLAYCHANGE, a work-area change) and
    /// whenever the window is brought forward, a window whose title bar can no longer be reached is brought back
    /// onto the nearest monitor, centred, and shrunk if it is now too big. <see cref="BringAllIn"/> does the same for
    /// every RevoBIM window at once onto Revit's own monitor (the "Bring Windows In" button).
    ///
    /// Only shrinks, never grows; a window the user has maximised is left to Windows. Called from EggHook.Attach
    /// (every tool's main window) and RevoChrome.OwnToRevit (most dialogs); calling it twice is harmless.
    /// Nothing here may stop a tool opening, so every step is guarded.
    /// </summary>
    public static class ScreenFit
    {
        private const double Margin = 8;          // kept clear of the work-area edge
        private const double TitleStrip = 36;     // the band at the top that has to stay reachable to drag the window
        private const double MinReachable = 120;  // that much of the band's width on a screen counts as reachable

        private const int WmDisplayChange = 0x007E;
        private const int WmSettingChange = 0x001A;
        private const int SpiSetWorkArea = 0x002F;
        private const int WmDpiChanged = 0x02E0;

        private sealed class Marker { }
        private static readonly ConditionalWeakTable<Window, Marker> Tracked = new ConditionalWeakTable<Window, Marker>();
        private static readonly List<WeakReference<Window>> Live = new List<WeakReference<Window>>();

        /// <summary>Starts looking after the window. Safe before or after Show, and safe to call more than once.</summary>
        public static void Track(Window window)
        {
            if (window == null) return;
            try
            {
                Marker existing;
                if (Tracked.TryGetValue(window, out existing)) return;
                Tracked.Add(window, new Marker());
                lock (Live) Live.Add(new WeakReference<Window>(window));

                window.Activated += (s, e) => Later(window, () => Rescue(window, false));
                window.Closed += (s, e) => Forget(window);

                if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
                {
                    Hook(window);
                    Later(window, () => Fit(window, false));
                }
                else
                {
                    window.SourceInitialized += (s, e) => Hook(window);
                    // Loaded: the size is laid out and the start position (centre owner / screen) applied
                    window.Loaded += (s, e) => Later(window, () => Fit(window, false));
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Every open RevoBIM window onto the monitor Revit is on: un-minimised, shrunk to fit, centred. Returns how many.</summary>
        public static int BringAllIn(IntPtr revitWindow)
        {
            int moved = 0;
            Forms.Screen target = null;
            try
            {
                target = revitWindow != IntPtr.Zero ? Forms.Screen.FromHandle(revitWindow) : Forms.Screen.PrimaryScreen;
            }
            catch (Exception)
            {
            }
            foreach (Window window in Windows())
            {
                try
                {
                    if (!window.IsVisible) continue;
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    if (window.WindowState != WindowState.Normal) continue;   // maximised: already on a screen
                    PlaceOn(window, target, true);
                    window.Activate();
                    moved++;
                }
                catch (Exception)
                {
                }
            }
            return moved;
        }

        // ---------------------------------------------------------------------------------------------------- work

        /// <summary>Fit once the current message is done (a drawer that has just opened the window again, say).</summary>
        public static void Refit(Window window)
        {
            if (window != null) Later(window, () => Fit(window, false));
        }

        /// <summary>Shrinks to the window's monitor and moves it wholly onto it (on show), or centres it there (center).</summary>
        public static void Fit(Window window, bool center)
        {
            try
            {
                if (window == null || window.WindowState != WindowState.Normal) return;
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                PlaceOn(window, Forms.Screen.FromHandle(hwnd), center);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// The title bar cannot be reached (a monitor went away, or a saved position was on one that is gone):
        /// bring the window back. With force, also when it is merely bigger than its monitor now.
        /// </summary>
        public static void Rescue(Window window, bool force)
        {
            try
            {
                if (window == null || !window.IsVisible || window.WindowState != WindowState.Normal) return;
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                Matrix toDevice = ToDevice(window);
                double width = Extent(window.ActualWidth, window.Width), height = Extent(window.ActualHeight, window.Height);
                if (double.IsNaN(window.Left) || double.IsNaN(window.Top) || width <= 0) return;

                // the title band in device pixels, against every monitor's work area
                Point a = toDevice.Transform(new Point(window.Left, window.Top));
                Point b = toDevice.Transform(new Point(window.Left + width, window.Top + Math.Min(TitleStrip, height)));
                var band = new System.Drawing.Rectangle((int)a.X, (int)a.Y, Math.Max(1, (int)(b.X - a.X)), Math.Max(1, (int)(b.Y - a.Y)));
                double need = Math.Min(MinReachable * toDevice.M11, band.Width / 2.0);
                bool reachable = Forms.Screen.AllScreens.Any(s =>
                {
                    var hit = System.Drawing.Rectangle.Intersect(s.WorkingArea, band);
                    return hit.Width >= need && hit.Height >= Math.Min(12, band.Height);
                });

                Forms.Screen screen = Forms.Screen.FromHandle(hwnd);
                Rect area = AreaOf(screen, window);
                bool tooBig = width > area.Width - 2 * Margin + 0.5 || height > area.Height - 2 * Margin + 0.5;
                if (!reachable) PlaceOn(window, screen, true);
                else if (force && tooBig) PlaceOn(window, screen, false);
            }
            catch (Exception)
            {
            }
        }

        private static void PlaceOn(Window window, Forms.Screen screen, bool center)
        {
            if (screen == null) return;
            Rect area = AreaOf(screen, window);
            double maxW = Math.Max(320, area.Width - 2 * Margin), maxH = Math.Max(240, area.Height - 2 * Margin);

            if (window.MinWidth > maxW) window.MinWidth = maxW;
            if (window.MinHeight > maxH) window.MinHeight = maxH;

            double width = Extent(window.ActualWidth, window.Width), height = Extent(window.ActualHeight, window.Height);
            if (width > maxW || height > maxH)
            {
                // a SizeToContent window would grow straight back: it keeps the size it is given from here
                if (window.SizeToContent != SizeToContent.Manual) window.SizeToContent = SizeToContent.Manual;
                if (width > maxW) { window.Width = maxW; width = maxW; }
                if (height > maxH) { window.Height = maxH; height = maxH; }
            }
            if (width <= 0 || height <= 0) return;

            double left = window.Left, top = window.Top;
            if (center || double.IsNaN(left) || double.IsNaN(top))
            {
                left = area.Left + (area.Width - width) / 2;
                top = area.Top + (area.Height - height) / 2;
            }
            left = Clamp(left, area.Left + Margin, area.Right - Margin - width);
            top = Clamp(top, area.Top + Margin, area.Bottom - Margin - height);
            if (Math.Abs(left - window.Left) > 0.5 || double.IsNaN(window.Left)) window.Left = left;
            if (Math.Abs(top - window.Top) > 0.5 || double.IsNaN(window.Top)) window.Top = top;
        }

        // ---------------------------------------------------------------------------------------------------- plumbing

        /// <summary>Display changes reach every top-level window: re-check this one when they do.</summary>
        private static void Hook(Window window)
        {
            try
            {
                HwndSource source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
                if (source == null) return;
                source.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg == WmDisplayChange || msg == WmDpiChanged || (msg == WmSettingChange && wParam.ToInt64() == SpiSetWorkArea))
                        Later(window, () => Rescue(window, true));
                    return IntPtr.Zero;
                });
            }
            catch (Exception)
            {
            }
        }

        /// <summary>After the current message: Windows has finished moving things by then, and layout is done.</summary>
        private static void Later(Window window, Action action)
        {
            try
            {
                window.Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
            }
            catch (Exception)
            {
            }
        }

        private static IEnumerable<Window> Windows()
        {
            var list = new List<Window>();
            lock (Live)
            {
                Live.RemoveAll(r => { Window w; return !r.TryGetTarget(out w); });
                foreach (WeakReference<Window> r in Live)
                {
                    Window w;
                    if (r.TryGetTarget(out w)) list.Add(w);
                }
            }
            return list;
        }

        private static void Forget(Window window)
        {
            lock (Live) Live.RemoveAll(r => { Window w; return !r.TryGetTarget(out w) || ReferenceEquals(w, window); });
        }

        /// <summary>A monitor's work area in the window's own units (WPF device-independent pixels).</summary>
        private static Rect AreaOf(Forms.Screen screen, Window window)
        {
            System.Drawing.Rectangle wa = screen.WorkingArea;
            Matrix toDevice = ToDevice(window);
            Matrix fromDevice = toDevice;
            if (fromDevice.HasInverse) fromDevice.Invert(); else fromDevice = Matrix.Identity;
            return new Rect(fromDevice.Transform(new Point(wa.Left, wa.Top)), fromDevice.Transform(new Point(wa.Right, wa.Bottom)));
        }

        private static Matrix ToDevice(Window window)
        {
            try
            {
                PresentationSource source = PresentationSource.FromVisual(window);
                if (source != null && source.CompositionTarget != null) return source.CompositionTarget.TransformToDevice;
            }
            catch (Exception)
            {
            }
            return Matrix.Identity;
        }

        private static double Extent(double actual, double set)
        {
            if (actual > 0) return actual;
            return double.IsNaN(set) ? 0 : set;
        }

        private static double Clamp(double value, double low, double high)
        {
            if (high < low) return low;   // wider than the area even now: keep the left / top edge on screen
            return value < low ? low : value > high ? high : value;
        }
    }
}
