using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FamilyViewer;

using Grid = System.Windows.Controls.Grid;

namespace RevoBIM.UI.FamilyViewer
{
    /// <summary>XAML loading, the two palettes, the prompt, folders and the tree walk (fv_ui.py and theme.py).</summary>
    public static class FvUi
    {
        public const string Prefix = "RevoBIM.UI.FamilyViewer.Layouts.";
        public const string IconResource = "RevoBIM.Resources.FamilyViewer.icon.png";
        public static readonly ChromeConfig Chrome = new ChromeConfig { Log = FvCore.Log, Version = FvCore.Version, IconResource = IconResource };
        private static readonly Dictionary<Window, WindowDrawer> Drawers = new Dictionary<Window, WindowDrawer>();
        /// <summary>Revit's main window, for owning windows that have no WPF owner (the pane's dialogs).</summary>
        public static IntPtr RevitHandle = IntPtr.Zero;

        // ---------------- theme (theme.py)

        private static readonly string[] Keys =
        {
            "WindowBg", "CardBg", "FieldBg", "BarBg", "PopupBg", "EdgeBrush", "ChromeEdge", "GridLine", "FgBody", "FgMuted", "FgOnAccent", "AccentBlue",
            "AccentBlueDim", "AccentOrange", "AccentOrangeHover", "AccentGreen", "AccentGreenHover", "WarnRed", "SelBg", "HoverBg", "RowAlt", "ScrollThumb",
            "ScrollThumbHover", "DisabledFg", "DisabledBg", "TickBlue", "TickOrange", "FamilyRowBg", "AccentTeal", "ImportRowBg",
        };

        private static readonly string[] DarkValues =
        {
            "#3C4454", "#323C48", "#2D3441", "#222933", "#323C48", "#48525F", "#515C6B", "#46505E", "#EEF0F4", "#A4AAB1", "#14181E", "#5AAEEB", "#3A7392",
            "#F0A045", "#F7B565", "#5CC97A", "#72D68D", "#FA928E", "#3A7392", "#444E5E", "#404859", "#5A6576", "#6E7A8C", "#7F8896", "#353D4A", "#5AAEEB",
            "#F0A045", "#323A48", "#52CCC4", "#27434B",
        };

        private static readonly string[] LightValues =
        {
            "#F1F1F4", "#FFFFFF", "#FFFFFF", "#E4E4EA", "#FFFFFF", "#C7C7CF", "#B4B4BE", "#DEDEE4", "#1E1E22", "#63636C", "#FFFFFF", "#1B72BE", "#7FAFD6",
            "#B96A12", "#D07E1F", "#2E8546", "#37A05A", "#B23B37", "#CFE3F5", "#EAEAF0", "#F7F7FA", "#B4B4BE", "#93939E", "#A0A0AA", "#EDEDF1", "#1B72BE",
            "#B96A12", "#E8ECF1", "#0E7670", "#D3EEEA",
        };

        public const string Follow = "follow";

        /// <summary>"dark" or "light" from Revit's canvas, or null where it cannot be read (Revit 2023 has no canvas theme).</summary>
        public static string RevitCanvas()
        {
            bool? dark = ChromeConfig.CanvasIsDark();
            if (dark == null) return null;
            return dark.Value ? "dark" : "light";
        }

        /// <summary>The palette to show: the saved setting, or Revit's canvas when following (dark where the canvas is unknown).</summary>
        public static string Resolve(string setting, string canvas)
        {
            string chosen = (setting ?? Follow).Trim().ToLowerInvariant();
            if (chosen == "dark" || chosen == "light") return chosen;
            if (canvas == "dark" || canvas == "light") return canvas;
            return "dark";
        }

        public static string Other(string name)
        {
            return (name ?? "").Trim().ToLowerInvariant() == "dark" ? "light" : "dark";
        }

        /// <summary>Write the palette's brushes straight onto the element's resources.</summary>
        public static void SetTheme(FrameworkElement element, string name)
        {
            string[] values = (name ?? "").Trim().ToLowerInvariant() == "light" ? LightValues : DarkValues;
            var converter = new BrushConverter();
            for (int i = 0; i < Keys.Length; i++)
            {
                try
                {
                    var brush = (Brush)converter.ConvertFromString(values[i]);
                    brush.Freeze();
                    element.Resources[Keys[i]] = brush;
                }
                catch (Exception)
                {
                }
            }
            // the Family Catalogue's palette (its "b..." keys) beside ours: the discipline and category symbols are drawn in it
            try
            {
                RevoBIM.UI.FamilyCatalogue.FcTheme.Apply(element.Resources, (name ?? "").Trim().ToLowerInvariant() == "light" ? "light" : "dark");
            }
            catch (Exception)
            {
            }
        }

        // ---------------- XAML

        private static ResourceDictionary Dictionary()
        {
            var dictionary = XamlReader.Parse(XamlLoader.ReadResource(Prefix + "Theme.xaml")) as ResourceDictionary;
            if (dictionary == null) throw new InvalidOperationException("Theme.xaml did not parse as a ResourceDictionary.");
            return dictionary;
        }

        /// <summary>Parse the layout, merge Theme.xaml into it, then write the palette onto its resources.</summary>
        public static Window LoadWindow(string name, string palette)
        {
            var window = (Window)XamlReader.Parse(XamlLoader.ReadResource(Prefix + name));
            window.Resources.MergedDictionaries.Add(Dictionary());
            SetTheme(window, palette);
            return window;
        }

        /// <summary>
        /// A layout whose root is a plain element. A palette where the element tops its own tree (the dockable pane); null where it goes
        /// inside a window that has already merged Theme.xaml.
        /// </summary>
        public static FrameworkElement LoadElement(string name, string palette)
        {
            var element = (FrameworkElement)XamlReader.Parse(XamlLoader.ReadResource(Prefix + name));
            if (!string.IsNullOrEmpty(palette))
            {
                element.Resources.MergedDictionaries.Add(Dictionary());
                SetTheme(element, palette);
            }
            return element;
        }

        private static ImageSource icon;

        public static ImageSource Icon()
        {
            if (icon != null) return icon;
            try
            {
                using (Stream stream = typeof(FvUi).Assembly.GetManifestResourceStream(IconResource))
                {
                    if (stream == null) return null;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    icon = bitmap;
                }
            }
            catch (Exception)
            {
            }
            return icon;
        }

        // ---------------- small helpers

        /// <summary>Walk up the visual tree to the first node of a type, or carrying a Tag (exactly, or starting with a prefix).</summary>
        public static DependencyObject Ancestor(DependencyObject element, Type wanted, string tag, string tagPrefix = null, int depth = 24)
        {
            DependencyObject node = element;
            int steps = 0;
            while (node != null && steps < depth)
            {
                if (wanted != null && wanted.IsInstanceOfType(node)) return node;
                if (tag != null || tagPrefix != null)
                {
                    var framework = node as FrameworkElement;
                    string text = framework != null && framework.Tag != null ? framework.Tag.ToString() : "";
                    if (tag != null && text == tag) return node;
                    if (tagPrefix != null && text.StartsWith(tagPrefix, StringComparison.Ordinal)) return node;
                }
                try
                {
                    node = node is Visual || node is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
                }
                catch (Exception)
                {
                    return null;
                }
                steps++;
            }
            return null;
        }

        /// <summary>Open Explorer on a file, selecting it, or on its folder.</summary>
        public static bool OpenFolder(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
                return true;
            }
            catch (Exception)
            {
            }
            try
            {
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path) ?? path) { UseShellExecute = true });
                return true;
            }
            catch (Exception error)
            {
                FvCore.Log("could not open the folder:\n" + error);
                return false;
            }
        }

        // ---------------- shrink to taskbar

        public static WindowDrawer DrawerFor(Window window)
        {
            WindowDrawer drawer;
            return window != null && Drawers.TryGetValue(window, out drawer) ? drawer : null;
        }

        /// <summary>The shared drawer on one of the tool's windows; its owner's drawer is opened again when a dialog turns up over it.</summary>
        public static WindowDrawer Drawer(Window window, FrameworkElement header, FrameworkElement root, Button button, UIElement grips, bool wireHeader = false)
        {
            if (window == null || header == null || button == null) return null;
            var siblings = new List<UIElement>();
            var panel = header.Parent as Panel;
            if (panel != null)
                foreach (UIElement child in panel.Children)
                    if (!ReferenceEquals(child, header) && !ReferenceEquals(child, grips)) siblings.Add(child);
            var drawer = new WindowDrawer(Chrome, window, header, root, button, null, null, grips, siblings);
            WindowDrawer owner = DrawerFor(window.Owner);
            if (owner != null) drawer.SetOwner(owner);
            Drawers[window] = drawer;
            window.Closed += (s, a) => Drawers.Remove(window);
            window.PreviewKeyDown += (s, a) =>
            {
                try
                {
                    if (drawer.OnKey(a.Key, RevoChrome.CtrlDown(), RevoChrome.ShiftDown())) a.Handled = true;
                }
                catch (Exception)
                {
                }
            };
            if (wireHeader)
            {
                header.MouseLeftButtonDown += (s, a) =>
                {
                    try
                    {
                        if (a.ClickCount == 2 && drawer.Parked)
                        {
                            drawer.Expand();
                            return;
                        }
                        if (a.ButtonState == MouseButtonState.Pressed && drawer.CanDrag()) window.DragMove();
                    }
                    catch (Exception)
                    {
                    }
                };
            }
            return drawer;
        }

        /// <summary>Give a dialog its owner; centred on the screen while the owner is parked, owned to Revit where there is no owner window.</summary>
        public static void OwnDialog(Window dialog, Window owner)
        {
            if (owner == null)
            {
                try
                {
                    if (RevitHandle != IntPtr.Zero) new WindowInteropHelper(dialog).Owner = RevitHandle;
                    dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                }
                catch (Exception)
                {
                }
                return;
            }
            try
            {
                dialog.Owner = owner;
            }
            catch (Exception)
            {
                return;
            }
            WindowDrawer drawer = DrawerFor(owner);
            if (drawer != null && drawer.Parked)
            {
                try
                {
                    dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                }
                catch (Exception)
                {
                }
            }
        }

        // ---------------- prompt

        /// <summary>A themed message or confirm, with Revit's own TaskDialog where the themed one cannot be built.</summary>
        public static bool Prompt(Window owner, string palette, string title, string message, string okText = "OK", string cancelText = null, string accent = "blue")
        {
            try
            {
                Window window = LoadWindow("FamilyViewerPrompt.xaml", palette);
                ((TextBlock)window.FindName("PromptTitle")).Text = title;
                ((TextBlock)window.FindName("PromptBody")).Text = message;
                var ok = (Button)window.FindName("PromptOk");
                ok.Content = okText;
                ok.SetResourceReference(FrameworkElement.StyleProperty, accent == "orange" ? "BtnOrange" : "BtnGreen");
                var cancel = (Button)window.FindName("PromptCancel");
                if (!string.IsNullOrEmpty(cancelText))
                {
                    cancel.Content = cancelText;
                    cancel.Visibility = Visibility.Visible;
                }
                else cancel.Visibility = Visibility.Collapsed;
                bool answer = string.IsNullOrEmpty(cancelText);
                ok.Click += (s, a) =>
                {
                    answer = true;
                    window.DialogResult = true;
                };
                RoutedEventHandler no = (s, a) =>
                {
                    answer = false;
                    window.DialogResult = false;
                };
                cancel.Click += no;
                ((Button)window.FindName("PromptClose")).Click += no;
                try
                {
                    ((TextBlock)window.FindName("PromptVersion")).Text = "v" + FvCore.Version;
                }
                catch (Exception)
                {
                }
                OwnDialog(window, owner);
                Drawer(window, (FrameworkElement)window.FindName("PromptHeader"), (FrameworkElement)window.FindName("PromptRoot"),
                       window.FindName("PromptShrink") as Button, null, true);
                window.ShowDialog();
                return answer;
            }
            catch (Exception error)
            {
                FvCore.Log("themed prompt failed, falling back:\n" + error);
                return RevitPrompt(title, message, !string.IsNullOrEmpty(cancelText));
            }
        }

        private static bool RevitPrompt(string title, string message, bool ask)
        {
            try
            {
                var dialog = new TaskDialog(title) { MainInstruction = title, MainContent = message };
                if (ask)
                {
                    dialog.CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No;
                    return dialog.Show() == TaskDialogResult.Yes;
                }
                dialog.CommonButtons = TaskDialogCommonButtons.Close;
                dialog.Show();
                return true;
            }
            catch (Exception)
            {
                return !ask;
            }
        }

        // ---------------- screens

        public static void DpiScale(Visual visual, out double sx, out double sy)
        {
            sx = 1.0;
            sy = 1.0;
            try
            {
                PresentationSource source = PresentationSource.FromVisual(visual);
                if (source != null && source.CompositionTarget != null)
                {
                    Matrix matrix = source.CompositionTarget.TransformToDevice;
                    if (matrix.M11 != 0) sx = matrix.M11;
                    if (matrix.M22 != 0) sy = matrix.M22;
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The working area (taskbar excluded) of the screen a window handle is on, in physical pixels.</summary>
        public static Rect WorkingArea(IntPtr handle)
        {
            try
            {
                System.Windows.Forms.Screen screen = handle != IntPtr.Zero ? System.Windows.Forms.Screen.FromHandle(handle) : System.Windows.Forms.Screen.PrimaryScreen;
                System.Drawing.Rectangle area = screen.WorkingArea;
                return new Rect(area.X, area.Y, area.Width, area.Height);
            }
            catch (Exception)
            {
                return new Rect(0, 0, 1600, 900);
            }
        }

        /// <summary>Revit's own window rectangle in physical pixels, through UI Automation; null where it will not give it.</summary>
        public static Rect? RevitBounds(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return null;
            try
            {
                System.Windows.Automation.AutomationElement element = System.Windows.Automation.AutomationElement.FromHandle(handle);
                if (element == null) return null;
                Rect rect = element.Current.BoundingRectangle;
                if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) return null;
                return rect;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Where a docked window sits, in device independent units: Revit's rectangle clamped into the working area.</summary>
        public static Rect DockRect(Window window, IntPtr handle, string side, double widthPx, double topInset)
        {
            double sx, sy;
            DpiScale(window, out sx, out sy);
            Rect area = WorkingArea(handle);
            Rect bounds = RevitBounds(handle) ?? area;
            double left = Math.Max(bounds.Left, area.Left), top = Math.Max(bounds.Top, area.Top);
            double right = Math.Min(bounds.Right, area.Right), bottom = Math.Min(bounds.Bottom, area.Bottom);
            if (right <= left || bottom <= top)
            {
                left = area.Left;
                top = area.Top;
                right = area.Right;
                bottom = area.Bottom;
            }
            top += topInset * sy;
            if (bottom - top < 200 * sy) top = bottom - 200 * sy;
            double panel = Math.Min(widthPx * sx, (right - left) * 0.9);
            double x = side == "right" ? right - panel : left;
            return new Rect(x / sx, top / sy, panel / sx, (bottom - top) / sy);
        }
    }

    /// <summary>
    /// Drag, resize grips, full screen and docking to Revit's edges for one borderless window (Chrome in fv_ui.py). The window carries
    /// eight Thumb strips because a borderless AllowsTransparency window has nothing hit testable in its frame.
    /// </summary>
    public sealed class FvChrome
    {
        private const double Grip = 6.0;
        private const double SnapEdge = 16.0;

        private static readonly object[][] Sides =
        {
            new object[] { "left", HorizontalAlignment.Left, VerticalAlignment.Stretch, Cursors.SizeWE },
            new object[] { "right", HorizontalAlignment.Right, VerticalAlignment.Stretch, Cursors.SizeWE },
            new object[] { "top", HorizontalAlignment.Stretch, VerticalAlignment.Top, Cursors.SizeNS },
            new object[] { "bottom", HorizontalAlignment.Stretch, VerticalAlignment.Bottom, Cursors.SizeNS },
            new object[] { "tl", HorizontalAlignment.Left, VerticalAlignment.Top, Cursors.SizeNWSE },
            new object[] { "br", HorizontalAlignment.Right, VerticalAlignment.Bottom, Cursors.SizeNWSE },
            new object[] { "tr", HorizontalAlignment.Right, VerticalAlignment.Top, Cursors.SizeNESW },
            new object[] { "bl", HorizontalAlignment.Left, VerticalAlignment.Bottom, Cursors.SizeNESW },
        };

        private readonly Window window;
        private readonly IntPtr handle;
        private readonly Dictionary<string, string> settings;
        public bool Full;
        private Rect? saved;
        public string DockSide = "float";
        private Rect? floating;
        private DispatcherTimer follow;
        public Action<string, bool> OnState;

        public FvChrome(Window window, IntPtr revitHandle, Dictionary<string, string> settings)
        {
            this.window = window;
            handle = revitHandle;
            this.settings = settings ?? new Dictionary<string, string>();
        }

        // ---------------- owning

        /// <summary>Owned by Revit, and owned again on Activated because Revit re-parents its main window on some operations.</summary>
        public void OwnToRevit()
        {
            if (handle == IntPtr.Zero) return;
            Own();
            window.Activated += (s, a) => Own();
        }

        private void Own()
        {
            try
            {
                var helper = new WindowInteropHelper(window);
                if (helper.Owner != handle) helper.Owner = handle;
            }
            catch (Exception)
            {
            }
        }

        public void BringToFront()
        {
            try
            {
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            }
            catch (Exception)
            {
            }
            try
            {
                WindowDrawer drawer = FvUi.DrawerFor(window);
                if (drawer != null && drawer.Parked) drawer.Expand();
            }
            catch (Exception)
            {
            }
            try
            {
                window.Show();
                window.Activate();
                window.Focus();
            }
            catch (Exception)
            {
            }
        }

        // ---------------- dragging

        public void WireHeader(FrameworkElement header)
        {
            if (header == null) return;
            header.MouseLeftButtonDown += HeaderDown;
            header.MouseLeftButtonUp += HeaderUp;
        }

        private void HeaderDown(object sender, MouseButtonEventArgs args)
        {
            WindowDrawer drawer = FvUi.DrawerFor(window);
            if (drawer != null && drawer.Parked)
            {
                try
                {
                    if (args.ClickCount == 2) drawer.Expand();
                    else if (drawer.CanDrag()) window.DragMove();
                }
                catch (Exception)
                {
                }
                return;
            }
            if (args.ClickCount == 2)
            {
                ToggleFull();
                return;
            }
            if (Full) ToggleFull();
            else if (DockSide != "float") Undock(true);
            try
            {
                if (args.ButtonState == MouseButtonState.Pressed) window.DragMove();
            }
            catch (Exception)
            {
            }
        }

        private void HeaderUp(object sender, MouseButtonEventArgs args)
        {
            if (!FvCore.AsBool(settings, "snap_on_drag")) return;
            if (Full || DockSide != "float") return;
            WindowDrawer drawer = FvUi.DrawerFor(window);
            if (drawer != null && drawer.Parked) return;
            System.Drawing.Point point;
            try
            {
                point = System.Windows.Forms.Control.MousePosition;
            }
            catch (Exception)
            {
                return;
            }
            Rect area = FvUi.WorkingArea(handle);
            if (point.X <= area.Left + SnapEdge) Dock("left");
            else if (point.X >= area.Right - SnapEdge) Dock("right");
            else if (point.Y <= area.Top + SnapEdge) ToggleFull(true);
        }

        // ---------------- resize grips

        /// <summary>The layer is a Grid with no Background, so everything under it stays clickable.</summary>
        public void AddGrips(Panel layer)
        {
            if (layer == null) return;
            foreach (object[] side in Sides)
            {
                var thumb = new Thumb
                {
                    Tag = side[0], HorizontalAlignment = (HorizontalAlignment)side[1], VerticalAlignment = (VerticalAlignment)side[2], Cursor = (Cursor)side[3],
                    Opacity = 0.0,
                };
                if (thumb.HorizontalAlignment != HorizontalAlignment.Stretch) thumb.Width = Grip;
                if (thumb.VerticalAlignment != VerticalAlignment.Stretch) thumb.Height = Grip;
                thumb.SetResourceReference(FrameworkElement.StyleProperty, "GripThumb");
                thumb.DragDelta += GripDrag;
                layer.Children.Add(thumb);
            }
        }

        private void GripDrag(object sender, DragDeltaEventArgs args)
        {
            if (Full) return;
            if (DockSide != "float") Undock();
            string name = Convert.ToString(((Thumb)sender).Tag);
            double dx = args.HorizontalChange, dy = args.VerticalChange;
            try
            {
                double width = double.IsNaN(window.Width) ? window.ActualWidth : window.Width;
                double height = double.IsNaN(window.Height) ? window.ActualHeight : window.Height;
                if (name == "left" || name == "tl" || name == "bl")
                {
                    double wanted = width - dx;
                    if (wanted >= window.MinWidth)
                    {
                        window.Left += dx;
                        window.Width = wanted;
                    }
                }
                if (name == "right" || name == "tr" || name == "br")
                {
                    double wanted = width + dx;
                    if (wanted >= window.MinWidth) window.Width = wanted;
                }
                if (name == "top" || name == "tl" || name == "tr")
                {
                    double wanted = height - dy;
                    if (wanted >= window.MinHeight)
                    {
                        window.Top += dy;
                        window.Height = wanted;
                    }
                }
                if (name == "bottom" || name == "bl" || name == "br")
                {
                    double wanted = height + dy;
                    if (wanted >= window.MinHeight) window.Height = wanted;
                }
            }
            catch (Exception)
            {
            }
        }

        // ---------------- full screen, by bounds rather than WindowState.Maximized

        public void ToggleFull(bool? want = null)
        {
            WindowDrawer drawer = FvUi.DrawerFor(window);
            if (drawer != null && drawer.Parked)
            {
                drawer.Expand();
                return;
            }
            bool target = want ?? !Full;
            if (target == Full) return;
            if (target)
            {
                if (DockSide != "float") Undock();
                saved = new Rect(window.Left, window.Top, window.Width, window.Height);
                double sx, sy;
                FvUi.DpiScale(window, out sx, out sy);
                IntPtr own = IntPtr.Zero;
                try
                {
                    own = new WindowInteropHelper(window).Handle;
                }
                catch (Exception)
                {
                }
                Rect area = FvUi.WorkingArea(own != IntPtr.Zero ? own : handle);
                window.Left = area.Left / sx;
                window.Top = area.Top / sy;
                window.Width = area.Width / sx;
                window.Height = area.Height / sy;
                Full = true;
            }
            else
            {
                if (saved != null)
                {
                    window.Left = saved.Value.Left;
                    window.Top = saved.Value.Top;
                    window.Width = saved.Value.Width;
                    window.Height = saved.Value.Height;
                }
                Full = false;
            }
            Announce();
        }

        // ---------------- docking to Revit's edges

        public void Dock(string side)
        {
            if (side != "left" && side != "right")
            {
                Undock();
                return;
            }
            if (Full) ToggleFull(false);
            if (DockSide == "float") floating = new Rect(window.Left, window.Top, window.Width, window.Height);
            DockSide = side;
            PlaceDock();
            if (FvCore.AsBool(settings, "follow_revit")) StartFollow();
            Announce();
        }

        private void PlaceDock()
        {
            int width = FvCore.AsInt(settings, "dock_width", 240, 1600);
            int inset;
            if (!int.TryParse(FvCore.Get(settings, "dock_top_inset"), out inset)) inset = 0;
            Rect rect = FvUi.DockRect(window, handle, DockSide, width, inset);
            try
            {
                window.Left = rect.Left;
                window.Top = rect.Top;
                window.Width = rect.Width;
                window.Height = rect.Height;
            }
            catch (Exception)
            {
            }
        }

        public void Undock(bool keepUnderCursor = false)
        {
            if (DockSide == "float") return;
            try
            {
                double sx, sy;
                FvUi.DpiScale(window, out sx, out sy);
                settings["dock_width"] = ((int)(window.Width * sx)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
            }
            DockSide = "float";
            StopFollow();
            double width, height;
            if (floating != null)
            {
                width = floating.Value.Width;
                height = floating.Value.Height;
            }
            else
            {
                width = Math.Max(window.MinWidth, 1100.0);
                height = Math.Max(window.MinHeight, 700.0);
            }
            if (keepUnderCursor)
            {
                try
                {
                    double sx, sy;
                    FvUi.DpiScale(window, out sx, out sy);
                    System.Drawing.Point point = System.Windows.Forms.Control.MousePosition;
                    window.Left = point.X / sx - width * 0.5;
                    window.Top = point.Y / sy - 16.0;
                }
                catch (Exception)
                {
                }
            }
            else if (floating != null)
            {
                window.Left = floating.Value.Left;
                window.Top = floating.Value.Top;
            }
            window.Width = width;
            window.Height = height;
            Announce();
        }

        /// <summary>Revit moving or resizing takes the docked window with it: a poll, since there is no event for another window moving.</summary>
        private void StartFollow()
        {
            if (follow != null) return;
            follow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            follow.Tick += (s, a) =>
            {
                if (DockSide == "float")
                {
                    StopFollow();
                    return;
                }
                try
                {
                    WindowDrawer drawer = FvUi.DrawerFor(window);
                    if (drawer == null || (!drawer.Parked && !drawer.Sliding)) PlaceDock();
                }
                catch (Exception)
                {
                }
            };
            follow.Start();
        }

        private void StopFollow()
        {
            if (follow == null) return;
            try
            {
                follow.Stop();
            }
            catch (Exception)
            {
            }
            follow = null;
        }

        public void Close()
        {
            StopFollow();
        }

        private void Announce()
        {
            if (OnState == null) return;
            try
            {
                OnState(DockSide, Full);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// Revit's own dockable pane (fv_dock.py). Revit only creates a pane registered during start up, so the registration is called from
    /// App.OnStartup with an empty host Grid that the ribbon button fills the first time it is pressed.
    /// </summary>
    public static class FvDock
    {
        public static readonly Grid Host = new Grid();
        private static FvProvider provider;
        public static bool Registered;

        public static DockablePaneId PaneId()
        {
            return new DockablePaneId(new Guid(FvCore.DockGuid));
        }

        /// <summary>Called from App.OnStartup. A pane that cannot be registered leaves the tool in its floating window.</summary>
        public static void Register(UIControlledApplication app)
        {
            try
            {
                // somebody else already holds this id: its host is not ours to fill, so the tool opens as a floating window instead
                if (DockablePane.PaneIsRegistered(PaneId()))
                {
                    Registered = false;
                    FvCore.Log("dockable pane: id already registered by something else, the tool will open floating");
                    return;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                provider = new FvProvider();
                app.RegisterDockablePane(PaneId(), "RevoBIM Family Viewer", provider);
                Registered = true;
                FvCore.Log("dockable pane registered by the add-in (" + FvCore.DockGuid + ")");
                StartByItself(app);
            }
            catch (Exception error)
            {
                Registered = false;
                FvCore.Log("dockable pane: RegisterDockablePane refused\n" + error);
            }
        }

        private static ExternalEvent starter;

        /// <summary>
        /// Revit brings the pane back by itself when it was left open (docked, on start up), and nobody has pressed the
        /// ribbon button: the host was empty and the pane was drawn black. So the pane says what it is waiting for, and the
        /// tool is started in it as soon as the pane is on screen and a project is open.
        /// </summary>
        private static void StartByItself(UIControlledApplication app)
        {
            try
            {
                var note = new TextBlock
                {
                    Text = "RevoBIM Family Viewer\n\nOpen a project and its families are listed here.",
                    Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xC2, 0xD0)), FontSize = 13, TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(18),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                Host.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x32, 0x3F)), Child = note });
            }
            catch (Exception)
            {
            }
            try
            {
                starter = ExternalEvent.Create(new Starter());
            }
            catch (Exception error)
            {
                starter = null;
                FvCore.Log("dockable pane: the start event could not be made at start up\n" + error);
            }
            try
            {
                // the pane comes on screen (restored by Revit, its tab picked, or ticked under View > User Interface)
                Host.IsVisibleChanged += (s, a) =>
                {
                    if ((bool)a.NewValue) AskStart();
                };
                Host.Loaded += (s, a) => AskStart();
                // a project is opened or switched to while the pane sits there waiting
                app.ViewActivated += (s, a) =>
                {
                    try
                    {
                        if (!Host.IsVisible || !NeedsStart()) return;
                        var uiapp = s as UIApplication;
                        if (uiapp != null) RevoBIM.Commands.FamilyViewerCommand.StartInPane(uiapp);
                        else AskStart();
                    }
                    catch (Exception error)
                    {
                        FvCore.Log("dockable pane: start on view activated failed\n" + error);
                    }
                };
            }
            catch (Exception error)
            {
                FvCore.Log("dockable pane: could not watch for the pane coming on screen\n" + error);
            }
        }

        private static bool NeedsStart()
        {
            FvWindow live = FvWindow.Current;
            return live == null || live.Closed;
        }

        private static void AskStart()
        {
            try
            {
                if (starter != null && Host.IsVisible && NeedsStart()) starter.Raise();
            }
            catch (Exception)
            {
            }
        }

        private sealed class Starter : IExternalEventHandler
        {
            public void Execute(UIApplication uiapp)
            {
                if (Host.IsVisible && NeedsStart()) RevoBIM.Commands.FamilyViewerCommand.StartInPane(uiapp);
            }

            public string GetName()
            {
                return "RevoBIM Family Viewer start";
            }
        }

        /// <summary>The registered pane, or null where it was never registered.</summary>
        public static DockablePane Pane(UIApplication uiapp)
        {
            if (!Registered) return null;
            try
            {
                if (!DockablePane.PaneIsRegistered(PaneId())) return null;
                return uiapp.GetDockablePane(PaneId());
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Hands Revit the host Grid and asks to be tabbed in behind the Project Browser.</summary>
        private sealed class FvProvider : IDockablePaneProvider
        {
            public void SetupDockablePane(DockablePaneProviderData data)
            {
                data.FrameworkElement = Host;
                try
                {
                    data.InitialState = new DockablePaneState
                    {
                        DockPosition = DockPosition.Tabbed, TabBehind = DockablePanes.BuiltInDockablePanes.ProjectBrowser,
                    };
                }
                catch (Exception)
                {
                    try
                    {
                        data.InitialState = new DockablePaneState { DockPosition = DockPosition.Left };
                    }
                    catch (Exception)
                    {
                    }
                }
                try
                {
                    data.VisibleByDefault = false;
                }
                catch (Exception)
                {
                }
            }
        }
    }
}
