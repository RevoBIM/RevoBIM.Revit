using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too): no Revit references.
namespace RevoBIM.UI.FamilyCatalogue
{
    /// <summary>The palette (the house colours of the other RevoBIM tools, dark and light) and the layout loader.</summary>
    public static class FcTheme
    {
        private static readonly string[][] Dark =
        {
            new[] { "bWindow", "#3C4454" }, new[] { "bCard", "#374051" }, new[] { "bField", "#2D3441" }, new[] { "bBar", "#222933" },
            new[] { "bChip", "#323C48" }, new[] { "bHover", "#444E5E" }, new[] { "bSelect", "#3A7392" }, new[] { "bEdge", "#515C6B" },
            new[] { "bText", "#EEF0F4" }, new[] { "bMuted", "#A4AAB1" }, new[] { "bBlue", "#5AAEEB" }, new[] { "bOrange", "#E8912D" },
            new[] { "bGreen", "#3FA75A" }, new[] { "bGreenHover", "#4EC06D" }, new[] { "bRed", "#D9534F" }, new[] { "bThumb", "#F3F5F8" },
            new[] { "bPurple", "#A78BFA" }, new[] { "bTeal", "#2CC5B5" }, new[] { "bYellow", "#E3B341" }, new[] { "bTile", "#414B5D" },
        };

        private static readonly string[][] Light =
        {
            new[] { "bWindow", "#EEF1F5" }, new[] { "bCard", "#FFFFFF" }, new[] { "bField", "#FFFFFF" }, new[] { "bBar", "#DDE2EA" },
            new[] { "bChip", "#E9EDF2" }, new[] { "bHover", "#E0E6EE" }, new[] { "bSelect", "#CFE4F6" }, new[] { "bEdge", "#C3CAD4" },
            new[] { "bText", "#1E2530" }, new[] { "bMuted", "#66707D" }, new[] { "bBlue", "#1F7FC9" }, new[] { "bOrange", "#C9740F" },
            new[] { "bGreen", "#2F8F4A" }, new[] { "bGreenHover", "#37A556" }, new[] { "bRed", "#C9403C" }, new[] { "bThumb", "#F3F5F8" },
            new[] { "bPurple", "#7C5CD6" }, new[] { "bTeal", "#0F9C8E" }, new[] { "bYellow", "#B8860B" }, new[] { "bTile", "#FFFFFF" },
        };

        /// <summary>Puts the brushes of "dark" or "light" into a resource dictionary; everything drawn with DynamicResource follows.</summary>
        public static void Apply(ResourceDictionary resources, string theme)
        {
            foreach (string[] pair in theme == "light" ? Light : Dark)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair[1]));
                brush.Freeze();
                resources[pair[0]] = brush;
            }
        }

        private static ResourceDictionary shared;

        /// <summary>
        /// The styles of Catalogue.xaml (buttons, text boxes, scroll bars, menus) on their own, for a view that is not that
        /// window: the docked catalogue merges them in and puts its own palette beside them.
        /// </summary>
        public static ResourceDictionary SharedStyles()
        {
            if (shared == null)
            {
                Window window = Load<Window>("Catalogue.xaml");
                shared = window.Resources;
                window.Resources = new ResourceDictionary();
                if (Application.Current != null && ReferenceEquals(Application.Current.MainWindow, window)) Application.Current.MainWindow = null;
            }
            return shared;
        }

        public static Brush Brush(FrameworkElement owner, string key)
        {
            return owner.TryFindResource(key) as Brush ?? Brushes.Gray;
        }

        /// <summary>An embedded layout of this tool, parsed: RevoBIM.UI.FamilyCatalogue.Layouts.&lt;file&gt; in whichever assembly this is built into.</summary>
        public static T Load<T>(string file) where T : class
        {
            string name = "RevoBIM.UI.FamilyCatalogue.Layouts." + file;
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) throw new FileNotFoundException("Layout not found in the assembly: " + name);
                using (var reader = new StreamReader(stream))
                    return (T)XamlReader.Parse(reader.ReadToEnd());
            }
        }
    }

    /// <summary>The two small dialogs: a line of text, and a yes / no question. Drawn in the owner's palette.</summary>
    public static class FcDialogs
    {
        private static Window Shell(Window owner, string title, out StackPanel body)
        {
            var win = new Window
            {
                Title = title,
                Width = 420,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13,
                UseLayoutRounding = true,
            };
            if (owner != null)
            {
                win.Owner = owner;
                win.Resources.MergedDictionaries.Add(owner.Resources);
            }
            win.SetResourceReference(Control.BackgroundProperty, "bWindow");
            win.SetResourceReference(Control.ForegroundProperty, "bText");
            body = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            win.Content = body;
            return win;
        }

        private static Button MakeButton(Window win, string text, bool primary)
        {
            var b = new Button { Content = text, MinWidth = 92, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(11, 6, 11, 6) };
            b.Style = win.TryFindResource(primary ? "BtnPrimary" : "Btn") as Style;
            return b;
        }

        /// <summary>The text typed, trimmed; null when cancelled or left blank.</summary>
        public static string Prompt(Window owner, string title, string label, string initial)
        {
            StackPanel body;
            Window win = Shell(owner, title, out body);
            string result = null;

            body.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            var box = new TextBox { Text = initial ?? "" };
            body.Children.Add(box);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            Button cancel = MakeButton(win, "Cancel", false);
            Button ok = MakeButton(win, "OK", true);
            row.Children.Add(cancel);
            row.Children.Add(ok);
            body.Children.Add(row);

            Action accept = () =>
            {
                string text = box.Text.Trim();
                if (text.Length == 0) return;
                result = text;
                win.Close();
            };
            ok.Click += (a, b) => accept();
            cancel.Click += (a, b) => win.Close();
            win.PreviewKeyDown += (a, e) =>
            {
                if (e.Key == Key.Enter) { accept(); e.Handled = true; }
                else if (e.Key == Key.Escape) { win.Close(); e.Handled = true; }
            };
            win.Loaded += (a, b) => { box.Focus(); box.SelectAll(); };
            win.ShowDialog();
            return result;
        }

        public static bool Confirm(Window owner, string title, string text, string yes)
        {
            StackPanel body;
            Window win = Shell(owner, title, out body);
            bool result = false;

            body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            Button cancel = MakeButton(win, "Cancel", false);
            Button ok = MakeButton(win, yes, true);
            row.Children.Add(cancel);
            row.Children.Add(ok);
            body.Children.Add(row);

            ok.Click += (a, b) => { result = true; win.Close(); };
            cancel.Click += (a, b) => win.Close();
            win.PreviewKeyDown += (a, e) =>
            {
                if (e.Key == Key.Escape) { win.Close(); e.Handled = true; }
            };
            win.ShowDialog();
            return result;
        }
    }
}
