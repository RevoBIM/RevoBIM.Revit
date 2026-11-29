using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using RevoBIM.Helpers;
using RevoBIM.Tools.ViewTemplateManager;

namespace RevoBIM.UI.ViewTemplateManager
{
    /// <summary>
    /// Dark and light palettes (port of vtm_theme.py). Theme.xaml holds every brush with its dark value; Apply writes the
    /// chosen palette onto the window's own resources, which WPF looks in before a merged dictionary, so every
    /// DynamicResource re-resolves live. The cell converters read Brush(key) at conversion time instead.
    /// Dark is Revit's own dark slate (list body #3C4454, title bar #202830), as in the pyRevit tool.
    /// </summary>
    public static class VtmTheme
    {
        public const string Dark = "dark";
        public const string Light = "light";
        public const string Follow = "follow";

        public static readonly Dictionary<string, string> DarkPalette = new Dictionary<string, string>
        {
            { "BrushWindow", "#3C4454" }, { "BrushCard", "#353D4B" }, { "BrushField", "#2D3441" }, { "BrushGrid", "#3C4454" },
            { "BrushBar", "#202830" }, { "BrushBorder", "#2C333F" }, { "BrushEdge", "#535D6E" }, { "BrushText", "#E0E6ED" },
            { "BrushMuted", "#939CAA" }, { "BrushBlue", "#4FA3E3" }, { "BrushOrange", "#E8912D" }, { "BrushGreen", "#3FA75A" },
            { "BrushGreenHov", "#4EC06D" }, { "BrushRed", "#EF7B76" }, { "BrushSelection", "#3A6288" }, { "BrushRowAlt", "#39414F" },
            { "BrushHover", "#475165" }, { "BrushDisabled", "#6B7382" }, { "BrushRowHover", "#424B5B" }, { "BrushRowHighlight", "#323C48" },
            { "BrushThumb", "#5A6373" }, { "BrushScrollTrack", "#323A47" }, { "BrushTipBg", "#1B1F24" }, { "BrushOnAccent", "#FFFFFF" },
            { "BrushDirty", "#58452A" }, { "BrushCopy", "#55502C" }, { "BrushHeaderFiltered", "#4E3B22" }, { "BrushPick", "#3F3478" },
            { "BrushPickEdge", "#B9A4FF" }, { "BrushIncluded", "#2F5240" }, { "BrushExcluded", "#5A3339" }, { "BrushTransparent", "#00000000" },
        };

        public static readonly Dictionary<string, string> LightPalette = new Dictionary<string, string>
        {
            { "BrushWindow", "#F3F3F5" }, { "BrushCard", "#FFFFFF" }, { "BrushField", "#FFFFFF" }, { "BrushGrid", "#FFFFFF" },
            { "BrushBar", "#E8E8EC" }, { "BrushBorder", "#D0D0D6" }, { "BrushEdge", "#B8B8C0" }, { "BrushText", "#1E1E22" },
            { "BrushMuted", "#6A6A72" }, { "BrushBlue", "#1B72BE" }, { "BrushOrange", "#B96A12" }, { "BrushGreen", "#2E8546" },
            { "BrushGreenHov", "#379A52" }, { "BrushRed", "#C0392B" }, { "BrushSelection", "#BBD6F0" }, { "BrushRowAlt", "#F7F7FA" },
            { "BrushHover", "#E2E2E8" }, { "BrushDisabled", "#A8A8AE" }, { "BrushRowHover", "#EEF3F8" }, { "BrushRowHighlight", "#DDEAF7" },
            { "BrushThumb", "#B8B8C0" }, { "BrushScrollTrack", "#ECECF0" }, { "BrushTipBg", "#FFFFFF" }, { "BrushOnAccent", "#FFFFFF" },
            { "BrushDirty", "#FCE3C2" }, { "BrushCopy", "#FFF1B8" }, { "BrushHeaderFiltered", "#F7D9B0" }, { "BrushPick", "#E4DBFD" },
            { "BrushPickEdge", "#6A4FC8" }, { "BrushIncluded", "#D9EFDF" }, { "BrushExcluded", "#F6D9DB" }, { "BrushTransparent", "#00000000" },
        };

        /// <summary>The palette in force now.</summary>
        public static string Current = Dark;
        private static readonly Dictionary<string, SolidColorBrush> Cache = new Dictionary<string, SolidColorBrush>();

        public static string Normalise(string name)
        {
            return (name ?? "").Trim().ToLowerInvariant() == Light ? Light : Dark;
        }

        public static string NormaliseMode(string mode)
        {
            string text = (mode ?? "").Trim().ToLowerInvariant();
            return text == Dark || text == Light || text == Follow ? text : Follow;
        }

        private static SolidColorBrush Make(string hex)
        {
            SolidColorBrush got;
            if (Cache.TryGetValue(hex, out got)) return got;
            try
            {
                got = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            }
            catch (Exception)
            {
                got = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
            }
            got.Freeze();
            Cache[hex] = got;
            return got;
        }

        public static Brush Brush(string key)
        {
            Dictionary<string, string> palette = Current == Light ? LightPalette : DarkPalette;
            string hex;
            if (!palette.TryGetValue(key, out hex) && !DarkPalette.TryGetValue(key, out hex)) hex = "#808080";
            return Make(hex);
        }

        /// <summary>Write a palette onto an element's resources. Returns the theme now in force.</summary>
        public static string Apply(FrameworkElement element, string name)
        {
            name = Normalise(name);
            Current = name;
            foreach (KeyValuePair<string, string> entry in name == Light ? LightPalette : DarkPalette)
            {
                try
                {
                    element.Resources[entry.Key] = Make(entry.Value);
                }
                catch (Exception)
                {
                }
            }
            return name;
        }

        /// <summary>The palette a mode stands for right now: Auto follows Revit's canvas.</summary>
        public static string Resolve(string mode)
        {
            return RevoChrome.ResolveTheme(NormaliseMode(mode), ChromeConfig.CanvasIsDark());
        }

        public static string NextMode(string mode)
        {
            return RevoChrome.NextTheme(NormaliseMode(mode));
        }

        public static string ModeLabel(string mode)
        {
            return RevoChrome.ThemeChipText(NormaliseMode(mode));
        }
    }

    /// <summary>What every View Template Manager window shares (port of vtm_ui.py): loading, icons, the tree, the drawer.</summary>
    public static class VtmUi
    {
        public const string LayoutPrefix = "RevoBIM.UI.ViewTemplateManager.Layouts.";
        public const string IconResource = "RevoBIM.Resources.ViewTemplateManager.icon.png";

        /// <summary>Only the parked-bar bookkeeping of the shared drawer is used.</summary>
        public static readonly ChromeConfig Chrome = new ChromeConfig { LayoutPrefix = LayoutPrefix, Version = VtmCore.Version };

        /// <summary>Parse a layout, merge Theme.xaml into it, then lay the palette over it.</summary>
        public static Window LoadWindow(string name, string palette = null)
        {
            var window = (Window)XamlReader.Parse(ThemedWindow.ReadResource(LayoutPrefix + name));
            try
            {
                window.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(ThemedWindow.ReadResource(LayoutPrefix + "Theme.xaml")));
            }
            catch (Exception)
            {
            }
            VtmTheme.Apply(window, palette ?? VtmTheme.Current);
            return window;
        }

        /// <summary>
        /// The shared shrink-to-taskbar drawer on a layout whose header is HeaderBar: every other child of the header's
        /// panel is hidden while parked, and the body is held at full height for the slide.
        /// </summary>
        public static WindowDrawer MakeDrawer(Window window, Border header, Button shrink, UIElement grips)
        {
            var panel = header.Parent as Panel;
            var siblings = new List<UIElement>();
            if (panel != null)
                foreach (UIElement child in panel.Children)
                    if (!ReferenceEquals(child, header)) siblings.Add(child);
            return new WindowDrawer(Chrome, window, header, panel, shrink, null, null, grips, siblings);
        }

        public static T FindDescendant<T>(DependencyObject start) where T : DependencyObject
        {
            if (start == null) return null;
            int count;
            try
            {
                count = VisualTreeHelper.GetChildrenCount(start);
            }
            catch (Exception)
            {
                return null;
            }
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(start, i);
                var hit = child as T;
                if (hit != null) return hit;
                T found = FindDescendant<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>The first descendant of a type carrying a given Tag.</summary>
        public static T FindTagged<T>(DependencyObject start, string tag) where T : FrameworkElement
        {
            if (start == null) return null;
            int count;
            try
            {
                count = VisualTreeHelper.GetChildrenCount(start);
            }
            catch (Exception)
            {
                return null;
            }
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(start, i);
                var hit = child as T;
                if (hit != null && Equals(hit.Tag, tag)) return hit;
                T found = FindTagged<T>(child, tag);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>The nearest ancestor of a type; steps through logical parents for things that are not Visuals (a Run).</summary>
        public static T FindAncestor<T>(object start) where T : DependencyObject
        {
            var node = start as DependencyObject;
            while (node != null)
            {
                var hit = node as T;
                if (hit != null) return hit;
                DependencyObject next = null;
                if (node is Visual || node is System.Windows.Media.Media3D.Visual3D)
                {
                    try
                    {
                        next = VisualTreeHelper.GetParent(node);
                    }
                    catch (Exception)
                    {
                        next = null;
                    }
                }
                if (next == null) next = LogicalTreeHelper.GetParent(node);
                node = next;
            }
            return null;
        }
    }

    /// <summary>Eight resize grips and full screen by bounds, for a borderless window WPF cannot resize itself.</summary>
    public sealed class VtmChrome
    {
        private const double Grip = 5.0;
        private const double Corner = 10.0;

        private readonly Window window;
        private readonly Border shell;
        public double[] Restore;

        public VtmChrome(Window window, Grid layer, Border shell)
        {
            this.window = window;
            this.shell = shell;
            if (layer == null) return;
            Style gripStyle = null;
            try
            {
                gripStyle = window.FindResource("ResizeGrip") as Style;
            }
            catch (Exception)
            {
            }
            var edges = new[]
            {
                new object[] { "left", HorizontalAlignment.Left, VerticalAlignment.Stretch, Cursors.SizeWE },
                new object[] { "right", HorizontalAlignment.Right, VerticalAlignment.Stretch, Cursors.SizeWE },
                new object[] { "top", HorizontalAlignment.Stretch, VerticalAlignment.Top, Cursors.SizeNS },
                new object[] { "bottom", HorizontalAlignment.Stretch, VerticalAlignment.Bottom, Cursors.SizeNS },
                new object[] { "topleft", HorizontalAlignment.Left, VerticalAlignment.Top, Cursors.SizeNWSE },
                new object[] { "bottomright", HorizontalAlignment.Right, VerticalAlignment.Bottom, Cursors.SizeNWSE },
                new object[] { "topright", HorizontalAlignment.Right, VerticalAlignment.Top, Cursors.SizeNESW },
                new object[] { "bottomleft", HorizontalAlignment.Left, VerticalAlignment.Bottom, Cursors.SizeNESW },
            };
            foreach (object[] edge in edges)
            {
                string name = (string)edge[0];
                var h = (HorizontalAlignment)edge[1];
                var v = (VerticalAlignment)edge[2];
                var grip = new Thumb();
                if (gripStyle != null) grip.Style = gripStyle;
                grip.HorizontalAlignment = h;
                grip.VerticalAlignment = v;
                bool corner = name.Length > 6;
                if (h != HorizontalAlignment.Stretch) grip.Width = corner ? Corner : Grip;
                if (v != VerticalAlignment.Stretch) grip.Height = corner ? Corner : Grip;
                grip.Cursor = (Cursor)edge[3];
                grip.Tag = name;
                grip.DragDelta += OnDrag;
                layer.Children.Add(grip);
            }
        }

        private void OnDrag(object sender, DragDeltaEventArgs args)
        {
            try
            {
                Restore = null;
                Square(false);
                string name = (string)((Thumb)sender).Tag;
                double dx = args.HorizontalChange, dy = args.VerticalChange;
                if (name.Contains("left"))
                {
                    double width = window.ActualWidth - dx;
                    if (width >= window.MinWidth)
                    {
                        window.Left += dx;
                        window.Width = width;
                    }
                }
                if (name.Contains("right")) window.Width = Math.Max(window.MinWidth, window.ActualWidth + dx);
                if (name.Contains("top"))
                {
                    double height = window.ActualHeight - dy;
                    if (height >= window.MinHeight)
                    {
                        window.Top += dy;
                        window.Height = height;
                    }
                }
                if (name.Contains("bottom")) window.Height = Math.Max(window.MinHeight, window.ActualHeight + dy);
            }
            catch (Exception)
            {
            }
        }

        public bool Full
        {
            get { return Restore != null; }
        }

        public void Toggle()
        {
            if (Full) Leave();
            else Enter();
        }

        public void Enter()
        {
            Restore = new[] { window.Left, window.Top, window.Width, window.Height };
            double l, t, r, b;
            RevoChrome.WorkArea(window, out l, out t, out r, out b);
            window.Left = l;
            window.Top = t;
            window.Width = r - l;
            window.Height = b - t;
            Square(true);
        }

        public void Leave()
        {
            if (Restore == null) return;
            double[] rect = Restore;
            Restore = null;
            window.Left = rect[0];
            window.Top = rect[1];
            window.Width = rect[2];
            window.Height = rect[3];
            Square(false);
        }

        /// <summary>Dragged by its header: no longer full screen, and no jump back.</summary>
        public void Forget()
        {
            if (Restore != null)
            {
                Restore = null;
                Square(false);
            }
        }

        private void Square(bool square)
        {
            try
            {
                if (shell != null) shell.CornerRadius = new CornerRadius(square ? 0 : 6);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>The report / confirm dialog (ViewTemplateReport.xaml), with its own shrink button.</summary>
    public sealed class VtmReportWindow
    {
        private readonly Window window;
        private readonly WindowDrawer drawer;
        private bool result;

        public VtmReportWindow(Window owner, WindowDrawer ownerDrawer, string title, string message, string detail, string okText = "OK", string cancelText = null)
        {
            window = VtmUi.LoadWindow("ViewTemplateReport.xaml");
            ((TextBlock)window.FindName("TitleText")).Text = title;
            ((TextBlock)window.FindName("MessageText")).Text = message;
            ((TextBlock)window.FindName("DetailText")).Text = detail ?? "";
            ((TextBlock)window.FindName("VersionText")).Text = "v" + VtmCore.Version;
            var ok = (Button)window.FindName("OkButton");
            var cancel = (Button)window.FindName("CancelButton");
            ok.Content = okText;
            if (cancelText == null) cancel.Visibility = Visibility.Collapsed;
            else cancel.Content = cancelText;
            ok.Click += (s, a) =>
            {
                result = true;
                window.Close();
            };
            cancel.Click += (s, a) => Cancel();
            ((Button)window.FindName("CloseButton")).Click += (s, a) => Cancel();
            var header = (Border)window.FindName("HeaderBar");
            header.MouseLeftButtonDown += OnHeaderDown;
            window.PreviewKeyDown += OnKey;
            try
            {
                if (owner != null) window.Owner = owner;
            }
            catch (Exception)
            {
            }
            // after Owner, so shrinking this dialog takes the main window down too
            drawer = VtmUi.MakeDrawer(window, header, (Button)window.FindName("ShrinkButton"), null);
            if (ownerDrawer != null) drawer.SetOwner(ownerDrawer);
        }

        private void Cancel()
        {
            result = false;
            window.Close();
        }

        private void OnHeaderDown(object sender, MouseButtonEventArgs args)
        {
            try
            {
                if (args.ClickCount == 2 && drawer.OnHeaderDoubleClick())
                {
                    args.Handled = true;
                    return;
                }
                if (drawer.CanDrag()) window.DragMove();
            }
            catch (Exception)
            {
            }
        }

        private void OnKey(object sender, KeyEventArgs args)
        {
            try
            {
                Key key = args.Key == Key.System ? args.SystemKey : args.Key;
                if (drawer.OnKey(key, RevoChrome.CtrlDown(), RevoChrome.ShiftDown())) args.Handled = true;
            }
            catch (Exception)
            {
            }
        }

        public bool Show()
        {
            window.ShowDialog();
            return result;
        }
    }
}
