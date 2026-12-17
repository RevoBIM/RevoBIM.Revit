using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Tools.FamilyViewer;

using Path = System.Windows.Shapes.Path;
using Grid = System.Windows.Controls.Grid;

namespace RevoBIM.UI.FamilyViewer
{
    /// <summary>What the list's converter and headers ask of the window.</summary>
    public interface IFvGridOwner
    {
        double PreviewEdge(FvRow row);
        ImageSource PreviewFor(FvRow row);
        Brush GroupTint(FvRow row, string key);
        bool CanPlace(FvRow row);
        string Staged(FvRow row, string key);
        Brush StagedBrush(FvRow row, string key);
        Brush BrushOf(string key);
        double FamilyFontSize();
        /// <summary>A heading's symbol and its colour: the Family Catalogue's, for a discipline or a category.</summary>
        Geometry HeadIcon(FvRow row);
        Brush HeadBrush(FvRow row);
        string TooltipFor(FvRow row);
        bool CanRemove(FvColumn column);
        void RemoveColumn(FvColumn column);
        void OnSort(FvColumn column);
        void OnFilterChanged();
        void FillTickList(FvColumn column);
        void SetAllTicks(FvColumn column, bool state);
        List<string> ParamOffer(FvColumn column);
        void PickParam(FvColumn column, string name);
    }

    /// <summary>One converter for every cell: the column key arrives as the ConverterParameter and the row as the value (CellConverter).</summary>
    public sealed class FvCellConverter : IValueConverter
    {
        public const string ChevronShut = "M 0 0 L 5 4 L 0 8 Z";
        public const string ChevronOpen = "M 0 0 L 8 0 L 4 5 Z";
        public const double Indent = 18.0;
        private readonly IFvGridOwner owner;

        public FvCellConverter(IFvGridOwner owner)
        {
            this.owner = owner;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return null;
        }

        /// <summary>Each row is drawn as far in as the list put it: under its discipline, its category, its family, its type.</summary>
        private static double IndentOf(FvRow row)
        {
            return Indent * Math.Max(0, row.Depth);
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                return Make(value as FvRow, Convert0(parameter));
            }
            catch (Exception)
            {
                return DependencyProperty.UnsetValue;
            }
        }

        private static string Convert0(object parameter)
        {
            return parameter == null ? "" : parameter.ToString();
        }

        private object Make(FvRow row, string key)
        {
            if (row == null) return "";
            bool family = row.Kind == FvModel.FamilyRow;
            bool heading = row.IsHeading;
            switch (key)
            {
                case "chev.data": return Geometry.Parse(row.Open ? ChevronOpen : ChevronShut);
                case "head.vis": return heading ? Visibility.Visible : Visibility.Collapsed;
                case "head.icon": return heading ? owner.HeadIcon(row) : null;
                case "head.fill": return heading ? owner.HeadBrush(row) : null;
                case "chev.vis":
                    if (family || heading || row.Kind == FvModel.GroupRow) return Visibility.Visible;
                    if (row.Kind == FvModel.TypeRow && row.Loaded && row.Instances.Count > 0) return Visibility.Visible;
                    return Visibility.Hidden;
                case "indent": return new Thickness(IndentOf(row), 0, 0, 0);
                case "img.size": return owner.PreviewEdge(row);
                case "img.src": return owner.PreviewFor(row);
                case "img.vis": return owner.PreviewEdge(row) <= 0 ? Visibility.Collapsed : Visibility.Visible;
                case "img.clip":
                {
                    double edge = owner.PreviewEdge(row);
                    if (edge <= 0) return null;
                    double radius = Math.Min(4.0, edge / 6.0);
                    return new RectangleGeometry(new Rect(0, 0, edge, edge), radius, radius);
                }
                case "place.vis": return owner.CanPlace(row) ? Visibility.Visible : Visibility.Collapsed;
                case "name.text":
                    if (heading) return row.Label + "   (" + row.Children.Count + ")";
                    return owner.Staged(row, FvModel.KeyName) ?? row.Label;
                case "name.fg":
                {
                    if (heading) return row.Kind == FvModel.DisciplineRow ? owner.HeadBrush(row) : owner.BrushOf("FgBody");
                    if (row.Kind == FvModel.GroupRow) return owner.BrushOf("AccentOrange");
                    if (row.Kind == FvModel.InstanceRow) return owner.BrushOf("FgMuted");
                    Brush staged = owner.StagedBrush(row, FvModel.KeyName);
                    return staged ?? owner.BrushOf(family ? "AccentBlue" : "FgBody");
                }
                case "name.size":
                    if (heading) return row.Kind == FvModel.DisciplineRow ? 14.5 : 13.5;
                    if (family) return owner.FamilyFontSize();
                    return row.Kind == FvModel.InstanceRow ? 11.5 : 12.5;
                case "name.weight":
                    if (heading) return row.Kind == FvModel.DisciplineRow ? FontWeights.Bold : FontWeights.SemiBold;
                    if (owner.Staged(row, FvModel.KeyName) != null) return FontWeights.SemiBold;
                    return family ? FontWeights.SemiBold : FontWeights.Normal;
                case "sub.text":
                    if (!family) return "";
                    return row.Children.Count + (row.Children.Count == 1 ? " type" : " types") + (row.IsSystem ? " - system family" : "");
                case "sub.vis": return family ? Visibility.Visible : Visibility.Collapsed;
                case FvModel.KeyCount: return row.Count.ToString(CultureInfo.InvariantCulture);
                case "count.fg":
                    if (heading) return owner.BrushOf("FgMuted");
                    if (row.Count == 0) return owner.BrushOf("WarnRed");
                    return owner.BrushOf(family ? "AccentOrange" : "FgBody");
                case "count.weight": return family || heading ? FontWeights.Bold : FontWeights.Normal;
                case FvModel.KeyCategory: return family ? row.Category : "";
                case "tip": return owner.TooltipFor(row);
            }
            if (key.StartsWith("tint:", StringComparison.Ordinal)) return owner.GroupTint(row, key.Substring(5));
            if (key.StartsWith("p:", StringComparison.Ordinal))
            {
                string name = key.Substring(2);
                return owner.Staged(row, name) ?? row.Cell(name) ?? "";
            }
            if (key.StartsWith("pfg:", StringComparison.Ordinal))
            {
                string name = key.Substring(4);
                Brush staged = owner.StagedBrush(row, name);
                if (staged != null) return staged;
                return owner.BrushOf(row.Cell(name) == FvCore.Varies ? "FgMuted" : "FgBody");
            }
            if (key.StartsWith("pweight:", StringComparison.Ordinal))
                return owner.Staged(row, key.Substring(8)) != null ? FontWeights.SemiBold : FontWeights.Normal;
            return row.Cell(key);
        }
    }

    /// <summary>A column in the list, and what the header offers for it (Column in fv_grid).</summary>
    public sealed class FvColumn
    {
        public string Key, Title, Kind;
        public double Width, Minimum, Pixels;
        public string Search = "";
        public HashSet<string> Allowed;
        public DataGridColumn Column;
        public TextBox SearchBox;
        public ToggleButton Caret;
        public Popup Popup;
        public ListBox ListBox;
        public int Sort;
        public FrameworkElement Picker;
        public TextBlock TitleBlock;
        public Path Arrow;
        public Border Outline;
        public TextBox TickSearch;
        public FrameworkElement Header;
        public ToggleButton PickerChip;
        public TextBox ParamSearch;
        public ListBox ParamList;
        public TextBlock ParamNote;
        public Popup ParamPopup;

        public FvColumn(string key, string title, string kind = "fixed", double width = 1.0, double minimum = 110.0, double pixels = 150.0)
        {
            Key = key;
            Title = title;
            Kind = kind;
            Width = width;
            Minimum = minimum;
            Pixels = pixels;
        }
    }

    /// <summary>Columns, templates, headers and the filters of the list (port of fv_grid.py).</summary>
    public static class FvGrid
    {
        public const string PlaceGlyph = "M 6.1 0 C 5.2 0 4.5 0.7 4.5 1.6 L 4.5 8.0 L 3.6 6.9 C 3.1 6.3 2.2 6.2 1.6 6.7 C 1.0 7.2 0.9 8.1 1.4 8.7 " +
                                         "L 4.2 12.2 C 4.9 13.1 6.0 13.6 7.1 13.6 L 10.4 13.6 C 12.2 13.6 13.7 12.1 13.7 10.3 L 13.7 6.6 " +
                                         "C 13.7 5.9 13.1 5.3 12.4 5.3 C 12.0 5.3 11.7 5.4 11.5 5.7 C 11.3 5.1 10.8 4.7 10.2 4.7 C 9.8 4.7 9.4 4.9 9.2 5.1 " +
                                         "C 8.9 4.6 8.4 4.3 7.9 4.3 C 7.7 4.3 7.5 4.3 7.3 4.4 L 7.3 1.6 C 7.3 0.7 6.9 0 6.1 0 Z";
        public static readonly string[] GroupTints = { "#4D6A8E", "#4C7457", "#84654A", "#6A5383", "#3E6E77", "#82566B" };
        public static readonly string[] GroupTintsLight = { "#D9E5F3", "#DCEBDD", "#F3E6D4", "#E6DCF0", "#D6EBEC", "#F0DCE2" };
        public const string ArrowUp = "M 4 0 L 8 6 L 0 6 Z";
        public const string ArrowDown = "M 0 0 L 8 0 L 4 6 Z";
        public const string Plus = "M 6.4 0 L 9.6 0 L 9.6 6.4 L 16 6.4 L 16 9.6 L 9.6 9.6 L 9.6 16 L 6.4 16 L 6.4 9.6 L 0 9.6 L 0 6.4 L 6.4 6.4 Z";
        public const string ParamNone = "(none)";
        public const string ParamRemove = "(remove this column)";

        public static Binding Bind(IValueConverter converter, string key)
        {
            return new Binding(".") { Converter = converter, ConverterParameter = key };
        }

        public static T Styled<T>(T control, string key) where T : FrameworkElement
        {
            try
            {
                control.SetResourceReference(FrameworkElement.StyleProperty, key);
            }
            catch (Exception)
            {
            }
            return control;
        }

        public static FrameworkElementFactory TextFactory(IValueConverter converter, string key, string fgKey = null, string weightKey = null,
                                                          HorizontalAlignment? align = null)
        {
            var factory = new FrameworkElementFactory(typeof(TextBlock));
            factory.SetBinding(TextBlock.TextProperty, Bind(converter, key));
            factory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            factory.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 2, 6, 2));
            factory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            if (fgKey != null) factory.SetBinding(TextBlock.ForegroundProperty, Bind(converter, fgKey));
            if (weightKey != null) factory.SetBinding(TextBlock.FontWeightProperty, Bind(converter, weightKey));
            if (align != null) factory.SetValue(FrameworkElement.HorizontalAlignmentProperty, align.Value);
            return factory;
        }

        /// <summary>A cell whose background can be tinted, for the grouped column.</summary>
        public static FrameworkElementFactory TintedFactory(IValueConverter converter, string key, string fgKey, string weightKey, HorizontalAlignment? align,
                                                            string tintKey)
        {
            if (tintKey == null) return TextFactory(converter, key, fgKey, weightKey, align);
            var shell = new FrameworkElementFactory(typeof(Border));
            shell.SetValue(Border.CornerRadiusProperty, new CornerRadius(2.0));
            shell.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 1, 2, 1));
            shell.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            shell.SetBinding(Border.BackgroundProperty, Bind(converter, tintKey));
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, Bind(converter, key));
            text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 1, 4, 1));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            if (fgKey != null) text.SetBinding(TextBlock.ForegroundProperty, Bind(converter, fgKey));
            if (weightKey != null) text.SetBinding(TextBlock.FontWeightProperty, Bind(converter, weightKey));
            if (align != null) text.SetValue(FrameworkElement.HorizontalAlignmentProperty, align.Value);
            shell.AppendChild(text);
            return shell;
        }

        public static DataTemplate Template(FrameworkElementFactory factory)
        {
            return new DataTemplate { VisualTree = factory };
        }

        /// <summary>Chevron, preview image, place button, family or type name, and a small note under a family name.</summary>
        public static DataTemplate NameTemplate(IValueConverter converter)
        {
            var root = new FrameworkElementFactory(typeof(StackPanel));
            root.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            root.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            root.SetBinding(FrameworkElement.MarginProperty, Bind(converter, "indent"));

            var chevronHost = new FrameworkElementFactory(typeof(Grid));
            chevronHost.SetValue(FrameworkElement.WidthProperty, 18.0);
            chevronHost.SetValue(FrameworkElement.TagProperty, "chevron");
            chevronHost.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            var chevron = new FrameworkElementFactory(typeof(Path));
            chevron.SetBinding(Path.DataProperty, Bind(converter, "chev.data"));
            chevron.SetBinding(UIElement.VisibilityProperty, Bind(converter, "chev.vis"));
            chevron.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            chevron.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            chevron.SetValue(FrameworkElement.TagProperty, "chevron");
            chevron.SetResourceReference(Shape_Fill, "FgMuted");
            chevronHost.AppendChild(chevron);
            root.AppendChild(chevronHost);

            // a heading's symbol: the Family Catalogue's, for the discipline or the category
            var headIcon = new FrameworkElementFactory(typeof(Path));
            headIcon.SetBinding(Path.DataProperty, Bind(converter, "head.icon"));
            headIcon.SetBinding(Shape_Fill, Bind(converter, "head.fill"));
            headIcon.SetBinding(UIElement.VisibilityProperty, Bind(converter, "head.vis"));
            headIcon.SetValue(Shape_Stretch, Stretch.Uniform);
            headIcon.SetValue(FrameworkElement.WidthProperty, 17.0);
            headIcon.SetValue(FrameworkElement.HeightProperty, 17.0);
            headIcon.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 4, 9, 4));
            headIcon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            root.AppendChild(headIcon);

            var image = new FrameworkElementFactory(typeof(Image));
            image.SetBinding(Image.SourceProperty, Bind(converter, "img.src"));
            image.SetBinding(FrameworkElement.WidthProperty, Bind(converter, "img.size"));
            image.SetBinding(FrameworkElement.HeightProperty, Bind(converter, "img.size"));
            image.SetBinding(UIElement.VisibilityProperty, Bind(converter, "img.vis"));
            image.SetBinding(UIElement.ClipProperty, Bind(converter, "img.clip"));
            image.SetValue(Image.StretchProperty, Stretch.Uniform);
            image.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 2, 6, 2));
            image.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            // a click on the picture opens the family's details
            image.SetValue(FrameworkElement.TagProperty, "image");
            image.SetValue(FrameworkElement.CursorProperty, Cursors.Hand);
            image.SetValue(FrameworkElement.ToolTipProperty, "Click for the family's details and a larger picture");
            root.AppendChild(image);

            var place = new FrameworkElementFactory(typeof(Button));
            place.SetValue(FrameworkElement.TagProperty, "place");
            place.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 7, 0));
            place.SetValue(FrameworkElement.ToolTipProperty, "Place an instance of this type in the active view");
            place.SetBinding(UIElement.VisibilityProperty, Bind(converter, "place.vis"));
            place.SetResourceReference(FrameworkElement.StyleProperty, "RowIconBtn");
            var glyph = new FrameworkElementFactory(typeof(Path));
            glyph.SetValue(Path.DataProperty, Geometry.Parse(PlaceGlyph));
            glyph.SetValue(FrameworkElement.WidthProperty, 12.0);
            glyph.SetValue(FrameworkElement.HeightProperty, 12.0);
            glyph.SetValue(Shape_Stretch, Stretch.Uniform);
            glyph.SetValue(FrameworkElement.TagProperty, "place");
            glyph.SetResourceReference(Shape_Fill, "FgMuted");
            place.AppendChild(glyph);
            root.AppendChild(place);

            var stack = new FrameworkElementFactory(typeof(StackPanel));
            stack.SetValue(StackPanel.OrientationProperty, Orientation.Vertical);
            stack.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            var label = new FrameworkElementFactory(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty, Bind(converter, "name.text"));
            label.SetBinding(TextBlock.ForegroundProperty, Bind(converter, "name.fg"));
            label.SetBinding(TextBlock.FontWeightProperty, Bind(converter, "name.weight"));
            label.SetBinding(TextBlock.FontSizeProperty, Bind(converter, "name.size"));
            label.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 6, 0));
            stack.AppendChild(label);
            var note = new FrameworkElementFactory(typeof(TextBlock));
            note.SetBinding(TextBlock.TextProperty, Bind(converter, "sub.text"));
            note.SetBinding(UIElement.VisibilityProperty, Bind(converter, "sub.vis"));
            note.SetValue(TextBlock.FontSizeProperty, 10.5);
            note.SetResourceReference(TextBlock.ForegroundProperty, "FgMuted");
            stack.AppendChild(note);
            root.AppendChild(stack);
            return Template(root);
        }

        private static readonly DependencyProperty Shape_Fill = System.Windows.Shapes.Shape.FillProperty;
        private static readonly DependencyProperty Shape_Stretch = System.Windows.Shapes.Shape.StretchProperty;

        /// <summary>
        /// Draws one row again from its FvRow, without touching the rest of the grid or the selection. Every cell is a
        /// template whose bindings read the row through the converter and nothing tells them the row's picture has since
        /// arrived, so each cell's template is taken off and put back, which builds it afresh. (Setting the row's
        /// DataContext to null and back does not do it: tried, and nothing was redrawn.)
        /// </summary>
        public static void Redraw(DataGridRow row)
        {
            if (row == null) return;
            var pending = new Stack<DependencyObject>();
            pending.Push(row);
            while (pending.Count > 0)
            {
                DependencyObject node = pending.Pop();
                var cell = node as DataGridCell;
                if (cell != null)
                {
                    var presenter = cell.Content as ContentPresenter;
                    if (presenter != null && presenter.ContentTemplate != null)
                    {
                        DataTemplate template = presenter.ContentTemplate;
                        presenter.ContentTemplate = null;
                        presenter.ContentTemplate = template;
                    }
                    continue;
                }
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++) pending.Push(VisualTreeHelper.GetChild(node, i));
            }
        }

        /// <summary>
        /// Reads every family picture under <paramref name="root"/> again from the owner's cache, and returns how many it
        /// found. A picture is bound to its row, and the row does not change when its picture arrives; worse, a row container
        /// that scrolled away and is handed the same row again keeps what it last drew (a blank). So the pictures are
        /// re-read after every batch and every time a row container is put to use.
        /// </summary>
        public static int RefreshPictures(DependencyObject root)
        {
            int found = 0;
            if (root == null) return found;
            var pending = new Stack<DependencyObject>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                DependencyObject node = pending.Pop();
                var image = node as Image;
                if (image != null)
                {
                    if (image.Tag as string == "image")
                    {
                        BindingExpression source = image.GetBindingExpression(Image.SourceProperty);
                        if (source != null) source.UpdateTarget();
                        found++;
                    }
                    continue;
                }
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++) pending.Push(VisualTreeHelper.GetChild(node, i));
            }
            return found;
        }

        public static List<FvColumn> BaseColumns()
        {
            return new List<FvColumn>
            {
                new FvColumn(FvModel.KeyName, "Family and type", "fixed", 3.0, 180.0, 300.0),
                // the count is drawn last, at the right of the table, whatever columns are added (FvWindow.RebuildColumns)
                new FvColumn(FvModel.KeyCount, "#", "fixed", 0.4, 40.0, 48.0),
                // no Category column to begin with: the families sit under their category's heading. The green plus adds it.
            };
        }

        // ---------------- filtering

        /// <summary>What a tick filter offers, from the type rows and the elements under them; "(varies)" is never offered.</summary>
        public static List<KeyValuePair<string, int>> DistinctValues(IEnumerable<FvRow> families, string key, IEnumerable<FvRow> extraRows = null)
        {
            var seen = new Dictionary<string, int>();
            var rows = families.SelectMany(p => p.Children).Concat(extraRows ?? Array.Empty<FvRow>());
            foreach (FvRow row in rows)
            {
                string text = (key == FvModel.KeyCategory ? row.Category : row.Cell(key)) ?? "";
                if (text == FvCore.Varies) continue;
                int n;
                seen.TryGetValue(text, out n);
                seen[text] = n + 1;
            }
            return seen.Keys.OrderBy(v => v, FvCore.Natural).Select(v => new KeyValuePair<string, int>(v, seen[v])).ToList();
        }

        public static bool RowPasses(FvRow row, IEnumerable<FvColumn> columns, string globalSearch)
        {
            if (!string.IsNullOrEmpty(globalSearch) && !FvCore.MatchesSearch(row.SearchText(), globalSearch)) return false;
            foreach (FvColumn column in columns)
            {
                string text;
                if (column.Key == FvModel.KeyName) text = row.FamilyName + " " + row.TypeName;
                else if (column.Key == FvModel.KeyCategory) text = row.Category;
                else if (column.Key == FvModel.KeyCount) text = row.Count.ToString(CultureInfo.InvariantCulture);
                else text = row.Cell(column.Key);
                text = text ?? "";
                if (!string.IsNullOrEmpty(column.Search) && !FvCore.MatchesSearch(text, column.Search)) return false;
                if (column.Allowed != null && !column.Allowed.Contains(text)) return false;
            }
            return true;
        }

        /// <summary>Filtering runs on the type rows; a family appears where one of its types survives, its count the sum of those.</summary>
        public static List<FvRow> ApplyFilters(IEnumerable<FvRow> families, IList<FvColumn> columns, string globalSearch, bool? familiesOpen = null)
        {
            var kept = new List<FvRow>();
            foreach (FvRow parent in families)
            {
                List<FvRow> children = parent.Children.Where(c => RowPasses(c, columns, globalSearch)).ToList();
                if (children.Count == 0) continue;
                var shown = new FvRow(FvModel.FamilyRow)
                {
                    FamilyName = parent.FamilyName, FamilyId = parent.FamilyId, Category = parent.Category, CategoryId = parent.CategoryId, IsSystem = parent.IsSystem,
                    Discipline = parent.Discipline, PreviewId = children[0].TypeId, Count = children.Sum(c => c.Count), Values = new Dictionary<string, string>(parent.Values), Children = children,
                    Open = familiesOpen ?? parent.Open, Note = parent.Note,
                };
                foreach (FvRow child in children) child.Parent = shown;
                kept.Add(shown);
            }
            return kept;
        }

        private sealed class CountOrNatural : IComparer<object>
        {
            public int Compare(object x, object y)
            {
                if (x is int && y is int) return ((int)x).CompareTo((int)y);
                return FvCore.NaturalCompare(x as string, y as string);
            }
        }

        public static List<FvRow> SortFamilies(List<FvRow> families, string key, int direction)
        {
            if (string.IsNullOrEmpty(key) || direction == 0) return families;
            Func<FvRow, object> familyKey = p =>
            {
                if (key == FvModel.KeyName) return p.FamilyName;
                if (key == FvModel.KeyCategory) return p.Category;
                if (key == FvModel.KeyCount) return p.Count;
                return p.Cell(key);
            };
            Func<FvRow, object> typeKey = c =>
            {
                if (key == FvModel.KeyName) return c.TypeName;
                if (key == FvModel.KeyCategory) return c.Category;
                if (key == FvModel.KeyCount) return c.Count;
                return c.Cell(key);
            };
            var comparer = new CountOrNatural();
            List<FvRow> ordered = direction < 0 ? families.OrderByDescending(familyKey, comparer).ToList() : families.OrderBy(familyKey, comparer).ToList();
            foreach (FvRow parent in ordered)
                parent.Children = direction < 0 ? parent.Children.OrderByDescending(typeKey, comparer).ToList() : parent.Children.OrderBy(typeKey, comparer).ToList();
            return ordered;
        }

        // ---------------- headers

        public static Button PlusButton(RoutedEventHandler onClick)
        {
            var button = Styled(new Button(), "IconGreen");
            button.ToolTip = "Add a column";
            var glyph = new Path { Data = Geometry.Parse(Plus), Width = 11.0, Height = 11.0, Stretch = Stretch.Uniform };
            glyph.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "FgOnAccent");
            button.Content = glyph;
            button.Click += onClick;
            return button;
        }

        public static ContextMenu HeaderMenu(FvColumn column, IFvGridOwner owner)
        {
            var menu = Styled(new ContextMenu(), "ThemedContextMenu");
            var remove = Styled(new MenuItem(), "ThemedMenuItem");
            remove.Header = "Remove this column";
            remove.IsEnabled = owner.CanRemove(column);
            if (!remove.IsEnabled) remove.Header = "Family and type cannot be removed";
            remove.Click += (s, a) => owner.RemoveColumn(column);
            menu.Items.Add(remove);
            return menu;
        }

        /// <summary>The header for one column: title or parameter picker, sort arrow, filter caret and keyword search box, in an outline that lights while sorted.</summary>
        public static FrameworkElement BuildHeader(FvColumn column, IFvGridOwner owner)
        {
            var outline = new Border
            {
                BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(3.0), Padding = new Thickness(2, 1, 2, 1), Margin = new Thickness(0, 0, 2, 0),
                BorderBrush = null,
            };
            column.Outline = outline;
            var shell = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            shell.RowDefinitions.Add(new RowDefinition());
            shell.RowDefinitions.Add(new RowDefinition());
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetRow(top, 0);
            if (column.Kind == "param")
            {
                FrameworkElement picker = BuildParamPicker(column, owner);
                Grid.SetColumn(picker, 0);
                top.Children.Add(picker);
                column.Picker = picker;
            }
            else
            {
                var title = new TextBlock
                {
                    Text = column.Title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 0, 4, 0),
                };
                Grid.SetColumn(title, 0);
                top.Children.Add(title);
                column.TitleBlock = title;
                title.MouseLeftButtonUp += (s, a) => owner.OnSort(column);
            }
            var sortHit = new Border
            {
                Background = Brushes.Transparent, Cursor = Cursors.Hand, Padding = new Thickness(3, 2, 5, 2), VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Sort by this column",
            };
            var arrow = new Path { Data = Geometry.Parse(ArrowDown), VerticalAlignment = VerticalAlignment.Center };
            arrow.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "FgMuted");
            sortHit.Child = arrow;
            Grid.SetColumn(sortHit, 1);
            top.Children.Add(sortHit);
            column.Arrow = arrow;
            sortHit.MouseLeftButtonUp += (s, a) => owner.OnSort(column);
            // the count is kept as narrow as it can be: its "#" sorts it, the caret lists the counts in use, and it has no search box
            bool slim = column.Key == FvModel.KeyCount;
            if (slim)
            {
                sortHit.Visibility = Visibility.Collapsed;
                outline.Margin = new Thickness(0);
                outline.Padding = new Thickness(0, 1, 0, 1);
                outline.ToolTip = "Count: click # to sort, the arrow to tick which counts to show";
            }
            var caret = Styled(new ToggleButton(), "CaretToggle");
            caret.ToolTip = "Filter this column";
            Grid.SetColumn(caret, 2);
            top.Children.Add(caret);
            column.Caret = caret;
            var search = Styled(new TextBox(), "MiniSearchBox");
            search.Tag = "search";
            search.Text = column.Search ?? "";
            search.Margin = new Thickness(0, 2, 0, 0);
            if (slim) search.Visibility = Visibility.Collapsed;
            Grid.SetRow(search, 1);
            column.SearchBox = search;
            shell.Children.Add(top);
            shell.Children.Add(search);
            Popup popup = BuildPopup(column, owner);
            column.Popup = popup;
            shell.Children.Add(popup);
            // the right click menu of a heading is the window's own (Add Parameter, remove this column)
            search.TextChanged += (s, a) =>
            {
                column.Search = search.Text ?? "";
                owner.OnFilterChanged();
            };
            caret.Click += (s, a) =>
            {
                if (caret.IsChecked == true)
                {
                    owner.FillTickList(column);
                    popup.PlacementTarget = caret;
                    popup.IsOpen = true;
                }
                else popup.IsOpen = false;
            };
            popup.Closed += (s, a) => caret.IsChecked = false;
            outline.Child = shell;
            return outline;
        }

        private static FrameworkElement BuildParamPicker(FvColumn column, IFvGridOwner owner)
        {
            var chip = Styled(new ToggleButton(), "ChipToggle");
            chip.HorizontalContentAlignment = HorizontalAlignment.Left;
            chip.Content = string.IsNullOrEmpty(column.Title) ? ParamNone : column.Title;
            chip.ToolTip = "Pick the parameter this column shows";
            var popup = new Popup { AllowsTransparency = true, StaysOpen = false, Placement = PlacementMode.Bottom, PlacementTarget = chip };
            var shell = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), MinWidth = 260 };
            shell.SetResourceReference(Border.BackgroundProperty, "PopupBg");
            shell.SetResourceReference(Border.BorderBrushProperty, "ChromeEdge");
            var body = new StackPanel { Orientation = Orientation.Vertical };
            var search = Styled(new TextBox(), "SearchBox");
            search.Tag = "search parameters";
            body.Children.Add(search);
            var note = new TextBlock { Margin = new Thickness(2, 6, 2, 4), FontSize = 11.0 };
            note.SetResourceReference(TextBlock.ForegroundProperty, "FgMuted");
            body.Children.Add(note);
            var names = Styled(new ListBox(), "ThemedList");
            names.MaxHeight = 320.0;
            body.Children.Add(names);
            shell.Child = body;
            popup.Child = shell;
            column.ParamSearch = search;
            column.ParamList = names;
            column.ParamNote = note;
            column.ParamPopup = popup;
            Action fill = () =>
            {
                string needle = search.Text ?? "";
                List<string> offer = owner.ParamOffer(column);
                List<string> shown = offer.Where(n => needle.Length == 0 || FvCore.MatchesSearch(n, needle)).ToList();
                names.Items.Clear();
                foreach (string name in new[] { ParamRemove, ParamNone }.Concat(shown)) names.Items.Add(new ListBoxItem { Content = name, Tag = name });
                if (needle.Length > 0 && shown.Count == 0)
                {
                    note.Text = "Nothing matches \"" + needle + "\" - showing all " + offer.Count + ".";
                    foreach (string name in offer) names.Items.Add(new ListBoxItem { Content = name, Tag = name });
                }
                else if (needle.Length > 0) note.Text = shown.Count + " of " + offer.Count + " parameters";
                else note.Text = offer.Count + " parameters on the categories shown";
            };
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => fill());
            names.SelectionChanged += (s, a) =>
            {
                var item = names.SelectedItem as ListBoxItem;
                if (item == null) return;
                string chosen = Convert.ToString(item.Tag);
                names.SelectedItem = null;
                popup.IsOpen = false;
                chip.IsChecked = false;
                owner.PickParam(column, chosen);
            };
            chip.Click += (s, a) =>
            {
                if (chip.IsChecked == true)
                {
                    fill();
                    popup.IsOpen = true;
                    search.Focus();
                }
                else popup.IsOpen = false;
            };
            popup.Closed += (s, a) => chip.IsChecked = false;
            var holder = new Grid();
            holder.Children.Add(popup);
            var topShell = new Grid();
            topShell.Children.Add(chip);
            topShell.Children.Add(holder);
            column.PickerChip = chip;
            return topShell;
        }

        private static Popup BuildPopup(FvColumn column, IFvGridOwner owner)
        {
            var popup = new Popup { AllowsTransparency = true, StaysOpen = false, Placement = PlacementMode.Bottom };
            var shell = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), MinWidth = 220 };
            shell.SetResourceReference(Border.BackgroundProperty, "PopupBg");
            shell.SetResourceReference(Border.BorderBrushProperty, "ChromeEdge");
            var body = new StackPanel { Orientation = Orientation.Vertical };
            var search = Styled(new TextBox(), "MiniSearchBox");
            search.Tag = "search these values";
            body.Children.Add(search);
            column.TickSearch = search;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
            var all = Styled(new Button { Content = "All" }, "BtnSmall");
            var none = Styled(new Button { Content = "None", Margin = new Thickness(6, 0, 0, 0) }, "BtnSmall");
            buttons.Children.Add(all);
            buttons.Children.Add(none);
            body.Children.Add(buttons);
            var ticks = Styled(new ListBox(), "ThemedList");
            ticks.MaxHeight = 260.0;
            body.Children.Add(ticks);
            column.ListBox = ticks;
            shell.Child = body;
            popup.Child = shell;
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => owner.FillTickList(column));
            all.Click += (s, a) => owner.SetAllTicks(column, true);
            none.Click += (s, a) => owner.SetAllTicks(column, false);
            return popup;
        }

        public static CheckBox TickItem(string text, int count, bool isChecked, RoutedEventHandler onToggle)
        {
            var box = Styled(new CheckBox(), "ThemedCheck");
            box.Content = (string.IsNullOrEmpty(text) ? "(blank)" : text) + "   " + count;
            box.Tag = text;
            box.IsChecked = isChecked;
            box.Margin = new Thickness(2);
            box.Checked += onToggle;
            box.Unchecked += onToggle;
            return box;
        }
    }
}
