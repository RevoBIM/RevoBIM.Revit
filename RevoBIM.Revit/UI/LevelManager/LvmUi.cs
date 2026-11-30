using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using RevoBIM.Helpers;
using RevoBIM.Tools.LevelManager;

using Path = System.Windows.Shapes.Path;

namespace RevoBIM.UI.LevelManager
{
    /// <summary>
    /// XAML loading, theming, icons and the prompt, shared by the main window and every dialog (port of lvm_ui.py). The
    /// layouts are the pyRevit XAML verbatim; one palette is written onto each window's Resources, in front of the merged
    /// Theme.xaml, so the theme can be swapped on an open window.
    /// </summary>
    public static class LvmUi
    {
        public const string LayoutPrefix = "RevoBIM.UI.LevelManager.Layouts.";
        public const string IconResource = "RevoBIM.Resources.LevelManager.icon.png";

        /// <summary>The parked-bar bookkeeping of the shared drawer (so two parked bars stack).</summary>
        public static readonly ChromeConfig Config = new ChromeConfig { LayoutPrefix = LayoutPrefix, Version = LvmCore.Version };

        private static readonly Dictionary<string, string> TextCache = new Dictionary<string, string>();

        public static string ReadText(string name)
        {
            string text;
            if (!TextCache.TryGetValue(name, out text)) TextCache[name] = text = ThemedWindow.ReadResource(LayoutPrefix + name);
            return text;
        }

        public static object LoadXaml(string name)
        {
            return XamlReader.Parse(ReadText(name));
        }

        public static SolidColorBrush Brush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        /// <summary>Palette brushes written straight onto the element's Resources, so swapping them re-themes it live.</summary>
        public static void ApplyPalette(FrameworkElement element, Dictionary<string, string> palette)
        {
            foreach (KeyValuePair<string, string> kv in palette)
            {
                try
                {
                    element.Resources[kv.Key] = Brush(kv.Value);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>Merge Theme.xaml and the palette into an element (a window, or a popup's content).</summary>
        public static T Themed<T>(T element, Dictionary<string, string> palette) where T : FrameworkElement
        {
            element.Resources.MergedDictionaries.Add((ResourceDictionary)LoadXaml("Theme.xaml"));
            ApplyPalette(element, palette);
            return element;
        }

        public static void SetLogo(Image image)
        {
            ThemedWindow.LoadIcon(image, IconResource);
        }

        /// <summary>
        /// A 16-unit line icon and a label. The label TextBlock is kept on the button's Tag: change it with SetLabel, never
        /// through Content, which would throw the icon away.
        /// </summary>
        public static TextBlock LineIcon(Button button, string iconKey, string label)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            try
            {
                var canvas = new Canvas { Width = 16, Height = 16 };
                var path = new Path { Data = Geometry.Parse(LvmCore.Icons[iconKey]), StrokeThickness = 1.5 };
                var bind = new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) };
                path.SetBinding(Shape.StrokeProperty, bind);
                canvas.Children.Add(path);
                var box = new Viewbox
                {
                    Width = 14, Height = 14, Stretch = Stretch.Uniform, Child = canvas,
                    Margin = new Thickness(0, 0, string.IsNullOrEmpty(label) ? 0 : 6, 0), VerticalAlignment = VerticalAlignment.Center,
                };
                panel.Children.Add(box);
            }
            catch (Exception)
            {
            }
            var text = new TextBlock { Text = label ?? "", VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(text);
            button.Content = panel;
            button.Tag = text;
            return text;
        }

        public static void SetLabel(Button button, string label)
        {
            var tb = button.Tag as TextBlock;
            if (tb != null) tb.Text = label ?? "";
        }

        public static TextBlock TextBlock(string text, bool muted = false, bool bold = false)
        {
            var tb = new TextBlock { Text = text ?? "", VerticalAlignment = VerticalAlignment.Center };
            if (bold) tb.FontWeight = FontWeights.SemiBold;
            if (muted) tb.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Muted");
            return tb;
        }

        /// <summary>A dialog about to open over a parked window opens it first, so it does not centre itself on the bar.</summary>
        public static void OpenParent(LvmChrome owner)
        {
            if (owner == null || owner.Drawer == null) return;
            try
            {
                if (owner.Drawer.Parked) owner.Drawer.Expand(true);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Theme a child dialog, give it the shared header chrome and own it to the main window.</summary>
        public static LvmChrome DialogChrome(Window window, Dictionary<string, string> palette, LvmChrome owner)
        {
            Themed(window, palette);
            SetLogo(window.FindName("Logo") as Image);
            var version = window.FindName("VersionTxt") as TextBlock;
            if (version != null) version.Text = "v" + LvmCore.Version;
            if (owner != null)
            {
                OpenParent(owner);
                try
                {
                    window.Owner = owner.Window;
                }
                catch (Exception)
                {
                }
            }
            return new LvmChrome(window, null, null, null, owner);
        }

        /// <summary>The are-you-sure prompt. True on Yes.</summary>
        public static bool Ask(LvmChrome owner, Dictionary<string, string> palette, string body, string yesText = "Continue", string noText = "Cancel",
                               string title = "Level Manager")
        {
            var win = (Window)LoadXaml("Prompt.xaml");
            DialogChrome(win, palette, owner);
            var titleTb = win.FindName("TitleTxt") as TextBlock;
            if (titleTb != null) titleTb.Text = title;
            ((TextBlock)win.FindName("BodyTxt")).Text = body ?? "";
            var yes = (Button)win.FindName("YesBtn");
            var no = (Button)win.FindName("NoBtn");
            yes.Content = yesText;
            no.Content = noText;
            bool answer = false;
            yes.Click += (s, a) =>
            {
                answer = true;
                win.Close();
            };
            no.Click += (s, a) => win.Close();
            win.ShowDialog();
            return answer;
        }
    }

    /// <summary>
    /// Drag by the header, double-click or F11 for full screen, the shrink-to-taskbar drawer (the shared WindowDrawer), the
    /// close button, and eight resize grips - a borderless AllowsTransparency window gets none of these from WPF. Port of
    /// lvm_ui.Chrome.
    /// </summary>
    public sealed class LvmChrome
    {
        private const string GripTemplate =
            "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"Thumb\"><Border Background=\"Transparent\"/></ControlTemplate>";

        public readonly Window Window;
        public readonly WindowDrawer Drawer;
        private readonly FrameworkElement fullGlyph;
        private readonly bool hasFull;
        public bool Full;
        private double[] saved;
        /// <summary>True while a Revit job (a pick) is running: DragMove is a modal loop and must not start then.</summary>
        public Func<bool> BlockDrag;

        public LvmChrome(Window window, Button fullBtn, Grid grips, FrameworkElement fullGlyph, LvmChrome owner)
        {
            Window = window;
            this.fullGlyph = fullGlyph;
            hasFull = fullBtn != null;
            var header = (Border)window.FindName("Header");
            var shrink = window.FindName("ShrinkBtn") as Button;
            if (shrink != null && header != null)
            {
                var panel = header.Parent as Panel;
                var siblings = new List<UIElement>();
                if (panel != null)
                    foreach (UIElement child in panel.Children)
                        if (!ReferenceEquals(child, header)) siblings.Add(child);
                Drawer = new WindowDrawer(LvmUi.Config, window, header, panel, shrink, window.FindName("ShrinkGlyph") as UIElement,
                                          window.FindName("ExpandGlyph") as UIElement, grips, siblings);
                if (owner != null && owner.Drawer != null) Drawer.SetOwner(owner.Drawer);
            }
            if (header != null) header.MouseLeftButtonDown += OnHeaderDown;
            var close = window.FindName("CloseBtn") as Button;
            if (close != null) close.Click += (s, a) => Window.Close();
            if (fullBtn != null) fullBtn.Click += (s, a) => ToggleFull();
            window.PreviewKeyDown += OnKey;
            if (grips != null) AddGrips(grips);
        }

        public bool Parked
        {
            get { return Drawer != null && (Drawer.Parked || Drawer.Sliding); }
        }

        /// <summary>Show or hide part of the window; while parked the change waits for the window to open.</summary>
        public void SetVisibility(UIElement element, Visibility value)
        {
            if (Drawer != null) Drawer.SetVisibility(element, value);
            else element.Visibility = value;
        }

        /// <summary>The window's size as the user knows it - never the parked bar or the full-screen rectangle.</summary>
        public double[] TrueBounds()
        {
            if (Full && saved != null) return saved;
            double[] parkedSaved = Drawer != null ? Drawer.SavedBounds() : null;
            if (parkedSaved != null) return parkedSaved;
            Window w = Window;
            return new[] { w.Left, w.Top, w.Width, w.Height };
        }

        private void OnKey(object sender, KeyEventArgs args)
        {
            try
            {
                Key key = args.Key == Key.System ? args.SystemKey : args.Key;
                if (Drawer != null && Drawer.OnKey(key, RevoChrome.CtrlDown(), RevoChrome.ShiftDown()))
                {
                    args.Handled = true;
                    return;
                }
                if (key == Key.F11 && hasFull)
                {
                    ToggleFull();
                    args.Handled = true;
                }
            }
            catch (Exception)
            {
            }
        }

        private void OnHeaderDown(object sender, MouseButtonEventArgs args)
        {
            try
            {
                if (args.ClickCount == 2 && Drawer != null && Drawer.OnHeaderDoubleClick())
                {
                    args.Handled = true;
                    return;
                }
                // DragMove is a modal loop - never start one while Revit runs a job (a pick)
                if (BlockDrag != null && BlockDrag()) return;
                if (Drawer != null && !Drawer.CanDrag()) return;
                if (Drawer != null && Drawer.Parked)
                {
                    Window.DragMove();
                    return;
                }
                if (args.ClickCount == 2 && hasFull)
                {
                    ToggleFull();
                    args.Handled = true;
                    return;
                }
                if (Full) LeaveFull();
                Window.DragMove();
            }
            catch (Exception)
            {
            }
        }

        public void ToggleFull()
        {
            if (Drawer != null && Drawer.Parked)
            {
                Drawer.Expand();
                return;
            }
            if (Full) LeaveFull();
            else EnterFull();
        }

        private void EnterFull()
        {
            Window w = Window;
            saved = new[] { w.Left, w.Top, w.Width, w.Height };
            try
            {
                double l, t, r, b;
                RevoChrome.WorkArea(w, out l, out t, out r, out b);
                w.Left = l;
                w.Top = t;
                w.Width = r - l;
                w.Height = b - t;
                Full = true;
                Glyph();
            }
            catch (Exception)
            {
                saved = null;
            }
        }

        private void LeaveFull()
        {
            if (saved != null)
            {
                Window w = Window;
                w.Width = saved[2];
                w.Height = saved[3];
                w.Left = saved[0];
                w.Top = saved[1];
            }
            Full = false;
            Glyph();
        }

        private void Glyph()
        {
            if (fullGlyph == null) return;
            try
            {
                fullGlyph.Width = Full ? 9 : 11;
                fullGlyph.Height = Full ? 9 : 11;
            }
            catch (Exception)
            {
            }
        }

        private void AddGrips(Grid grid)
        {
            var template = (ControlTemplate)XamlReader.Parse(GripTemplate);
            var specs = new[]
            {
                new object[] { "L", HorizontalAlignment.Left, VerticalAlignment.Stretch, 5.0, double.NaN, Cursors.SizeWE },
                new object[] { "R", HorizontalAlignment.Right, VerticalAlignment.Stretch, 5.0, double.NaN, Cursors.SizeWE },
                new object[] { "T", HorizontalAlignment.Stretch, VerticalAlignment.Top, double.NaN, 5.0, Cursors.SizeNS },
                new object[] { "B", HorizontalAlignment.Stretch, VerticalAlignment.Bottom, double.NaN, 5.0, Cursors.SizeNS },
                new object[] { "TL", HorizontalAlignment.Left, VerticalAlignment.Top, 9.0, 9.0, Cursors.SizeNWSE },
                new object[] { "TR", HorizontalAlignment.Right, VerticalAlignment.Top, 9.0, 9.0, Cursors.SizeNESW },
                new object[] { "BL", HorizontalAlignment.Left, VerticalAlignment.Bottom, 9.0, 9.0, Cursors.SizeNESW },
                new object[] { "BR", HorizontalAlignment.Right, VerticalAlignment.Bottom, 9.0, 9.0, Cursors.SizeNWSE },
            };
            foreach (object[] spec in specs)
            {
                string edge = (string)spec[0];
                var th = new Thumb
                {
                    Template = template, HorizontalAlignment = (HorizontalAlignment)spec[1], VerticalAlignment = (VerticalAlignment)spec[2],
                    Cursor = (Cursor)spec[5],
                };
                if (!double.IsNaN((double)spec[3])) th.Width = (double)spec[3];
                if (!double.IsNaN((double)spec[4])) th.Height = (double)spec[4];
                th.DragDelta += (s, a) => Drag(edge, a.HorizontalChange, a.VerticalChange);
                grid.Children.Add(th);
            }
        }

        private void Drag(string edge, double dx, double dy)
        {
            Window w = Window;
            if (Parked) return;
            if (Full)
            {
                Full = false;
                Glyph();
            }
            if (edge.Contains("R")) w.Width = Math.Max(w.MinWidth, w.Width + dx);
            if (edge.Contains("B")) w.Height = Math.Max(w.MinHeight, w.Height + dy);
            if (edge.Contains("L"))
            {
                double nw = Math.Max(w.MinWidth, w.Width - dx);
                w.Left = w.Left + (w.Width - nw);
                w.Width = nw;
            }
            if (edge.Contains("T"))
            {
                double nh = Math.Max(w.MinHeight, w.Height - dy);
                w.Top = w.Top + (w.Height - nh);
                w.Height = nh;
            }
        }
    }
}
