using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RevoBIM.UI.FamilyCatalogue;

namespace RevoBIM.UI.FamilyViewer
{
    /// <summary>
    /// The window behind a family's picture in the Family Viewer, drawn the way the Family Catalogue draws its own (the
    /// same shell, palette and buttons): the picture large, what the family is, its types each as a button with its
    /// count, and the two Select buttons. A type's button opens that type's parameters, read from the project.
    /// </summary>
    public sealed class FvDetails
    {
        public sealed class TypeLine
        {
            public string Name;
            public int Count;
            public long Id;
            public bool CanPlace;
        }

        public string Title = "", Subtitle = "";
        public List<KeyValuePair<string, string>> Facts = new List<KeyValuePair<string, string>>();
        public List<TypeLine> Types = new List<TypeLine>();
        public ImageSource Image;
        public Action<TypeLine> OnType, OnPlace;
        /// <summary>"project" or "view".</summary>
        public Action<string> OnSelect;

        private Image picture;
        private TextBlock noPicture;

        /// <summary>The large picture arrived from Revit.</summary>
        public void SetImage(ImageSource image)
        {
            if (picture == null || image == null) return;
            picture.Source = image;
            picture.Visibility = Visibility.Visible;
            if (noPicture != null) noPicture.Visibility = Visibility.Collapsed;
        }

        public Window Build(FcOwner owner)
        {
            Border body;
            Window win = FcChrome.Shell(owner, Title, Types.Count > 0 ? 700 : 400, 0, out body);
            FcChrome.Stretchy(win, 400, 360);
            FcChrome.FitThenFree(win, body, 760);

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = Types.Count > 0 ? new GridLength(330) : new GridLength(1, GridUnitType.Star), MinWidth = 240 });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.Child = root;

            // ---- the family ----
            var panel = new StackPanel { Margin = new Thickness(18, 16, 14, 16) };
            root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            var frame = new Grid { Height = 230 };
            var plate = new Border { CornerRadius = new CornerRadius(7) };
            plate.SetResourceReference(Border.BackgroundProperty, "bThumb");
            frame.Children.Add(plate);
            picture = new Image { Source = Image, Stretch = Stretch.Uniform, Margin = new Thickness(10), Visibility = Image == null ? Visibility.Collapsed : Visibility.Visible };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            frame.Children.Add(picture);
            noPicture = new TextBlock
            {
                Text = "No picture", Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0xA0)), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Visibility = Image == null ? Visibility.Visible : Visibility.Collapsed,
            };
            frame.Children.Add(noPicture);
            panel.Children.Add(frame);

            TextBlock name = FcChrome.Text(Title, null, 17, true);
            name.FontWeight = FontWeights.Bold;
            name.Margin = new Thickness(0, 12, 0, 2);
            panel.Children.Add(name);
            panel.Children.Add(FcChrome.Text(Subtitle, "bMuted"));

            panel.Children.Add(FcChrome.Caption("DETAILS"));
            var facts = new Grid();
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (KeyValuePair<string, string> line in Facts)
            {
                facts.RowDefinitions.Add(new RowDefinition());
                TextBlock k = FcChrome.Text(line.Key, "bMuted");
                k.Margin = new Thickness(0, 3, 14, 3);
                Grid.SetRow(k, facts.RowDefinitions.Count - 1);
                facts.Children.Add(k);
                TextBlock v = FcChrome.Text(line.Value, null);
                v.Margin = new Thickness(0, 3, 0, 3);
                Grid.SetRow(v, facts.RowDefinitions.Count - 1);
                Grid.SetColumn(v, 1);
                facts.Children.Add(v);
            }
            panel.Children.Add(facts);

            // ---- its types, each a button: the count on the right, the parameters behind it ----
            if (Types.Count > 0)
            {
                var side = new Grid { Margin = new Thickness(6, 16, 14, 10) };
                side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                TextBlock caption = FcChrome.Caption("TYPES (" + Types.Count + ")   -   click one for its parameters");
                caption.Margin = new Thickness(0, 0, 0, 7);
                side.Children.Add(caption);
                var list = new StackPanel();
                foreach (TypeLine each in Types)
                {
                    TypeLine line = each;
                    var face = new Grid();
                    face.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    face.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    face.Children.Add(new TextBlock { Text = line.Name, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                    var count = new TextBlock { Text = line.Count.ToString(), FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    count.SetResourceReference(TextBlock.ForegroundProperty, line.Count == 0 ? "bMuted" : "bOrange");
                    Grid.SetColumn(count, 1);
                    face.Children.Add(count);
                    var button = new Button
                    {
                        Content = face, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(11, 8, 11, 8), Margin = new Thickness(0, 0, 0, 5),
                        ToolTip = line.Name + "\n" + line.Count + (line.Count == 1 ? " element placed" : " elements placed") + "\nClick for this type's parameters and their values"
                                  + (line.CanPlace ? "\nRight click to place one in the active view" : ""),
                    };
                    button.Style = win.TryFindResource("Btn") as Style;
                    button.Click += (a, b) => OnType?.Invoke(line);
                    if (line.CanPlace)
                        button.MouseRightButtonUp += (a, e) =>
                        {
                            e.Handled = true;
                            win.Close();
                            OnPlace?.Invoke(line);
                        };
                    list.Children.Add(button);
                }
                var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                Grid.SetRow(scroll, 1);
                side.Children.Add(scroll);
                Grid.SetColumn(side, 1);
                root.Children.Add(side);
            }

            // ---- the foot: find it in the model ----
            var foot = new Border { Padding = new Thickness(18, 12, 18, 14), BorderThickness = new Thickness(0, 1, 0, 0) };
            foot.SetResourceReference(Border.BackgroundProperty, "bCard");
            foot.SetResourceReference(Border.BorderBrushProperty, "bEdge");
            Grid.SetRow(foot, 1);
            Grid.SetColumnSpan(foot, 2);
            root.Children.Add(foot);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            foot.Child = actions;
            TextBlock label = FcChrome.Text("Select every placed element of this family:", "bMuted");
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 12, 0);
            actions.Children.Add(label);
            Button project = FcChrome.MakeButton(win, "Entire project", "BtnPrimary");
            project.Click += (a, b) => OnSelect?.Invoke("project");
            actions.Children.Add(project);
            Button view = FcChrome.Orange(win, "Active view");
            view.Margin = new Thickness(8, 0, 0, 0);
            view.Click += (a, b) => OnSelect?.Invoke("view");
            actions.Children.Add(view);
            return win;
        }

        /// <summary>One type's parameters and their values, as the project holds them, with a box to find one.</summary>
        public static void ShowParameters(FcOwner owner, string family, string type, List<string[]> parameters)
        {
            Border body;
            Window win = FcChrome.Shell(owner, "Type parameters", 600, 680, out body);
            FcChrome.Stretchy(win, 380, 320);
            var root = new Grid { Margin = new Thickness(18, 14, 18, 14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            body.Child = root;

            var heading = new StackPanel();
            TextBlock name = FcChrome.Text(type, null, 16, true);
            name.FontWeight = FontWeights.Bold;
            heading.Children.Add(name);
            heading.Children.Add(FcChrome.Text(family + "   -   " + parameters.Count + " parameters, read from the project", "bMuted"));
            root.Children.Add(heading);

            var filter = new TextBox { Margin = new Thickness(0, 10, 0, 8), Padding = new Thickness(7, 5, 7, 5), ToolTip = "Type to find a parameter by its name or its value" };
            Grid.SetRow(filter, 1);
            root.Children.Add(filter);

            var list = new StackPanel();
            var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Grid.SetRow(scroll, 2);
            root.Children.Add(scroll);

            Action fill = () =>
            {
                string needle = (filter.Text ?? "").Trim();
                list.Children.Clear();
                bool alternate = false;
                foreach (IGrouping<string, string[]> group in parameters
                             .Where(p => needle.Length == 0 || p[1].IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 || p[2].IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                             .GroupBy(p => p[0]))
                {
                    TextBlock caption = FcChrome.Caption(group.Key.ToUpperInvariant() + " (" + group.Count() + ")");
                    caption.Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 12, 0, 4);
                    list.Children.Add(caption);
                    foreach (string[] p in group)
                    {
                        var row = new Grid();
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
                        TextBlock key = FcChrome.Text(p[1], "bMuted");
                        key.Margin = new Thickness(9, 5, 10, 5);
                        row.Children.Add(key);
                        TextBlock value = FcChrome.Text(p[2].Length == 0 ? "-" : p[2], null, 13, p[2].Length > 0);
                        value.Margin = new Thickness(0, 5, 9, 5);
                        Grid.SetColumn(value, 1);
                        row.Children.Add(value);
                        var shell = new Border { CornerRadius = new CornerRadius(3), Child = row };
                        if (alternate) shell.SetResourceReference(Border.BackgroundProperty, "bCard");
                        alternate = !alternate;
                        list.Children.Add(shell);
                    }
                }
                if (list.Children.Count == 0)
                    list.Children.Add(FcChrome.Text(parameters.Count == 0 ? "Revit gave no parameters for this type." : "Nothing matches \"" + needle + "\".", "bMuted"));
            };
            filter.TextChanged += (a, b) => fill();
            fill();
            win.Show();
        }
    }
}
