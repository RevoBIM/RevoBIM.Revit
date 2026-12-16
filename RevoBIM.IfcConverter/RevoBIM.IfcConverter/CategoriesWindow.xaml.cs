using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>
    /// IFC to Revit categories: the class list with the user's own choices, and the word rules. Saved to the one file that both this app
    /// and the IFC to Revit button in Revit use.
    /// </summary>
    public partial class CategoriesWindow : Window
    {
        private sealed class ClassRow
        {
            internal string Class, Standard;
            internal Grid Line;
            internal TextBlock Name;
            internal ComboBox Category;
            internal Button Undo;
            internal int Count;
            internal string Chosen { get { return ((Category.SelectedItem as ComboBoxItem)?.Tag as string) ?? ""; } }
        }

        private sealed class WordRow
        {
            internal Grid Line;
            internal ComboBox Field, Category;
            internal TextBox Words;
            internal string Target { get { return ((Category.SelectedItem as ComboBoxItem)?.Tag as string) ?? ""; } }
        }

        private static readonly KeyValuePair<string, string>[] Fields =
        {
            new KeyValuePair<string, string>("Name", "name"), new KeyValuePair<string, string>("Group", "group"), new KeyValuePair<string, string>("System", "system"), new KeyValuePair<string, string>("Layer", "layer"),
            new KeyValuePair<string, string>("Material", "material"), new KeyValuePair<string, string>("Anything", "any"),
        };

        private readonly string path;
        private readonly List<ClassRow> classes = new List<ClassRow>();
        private readonly List<KeyValuePair<TextBlock, List<ClassRow>>> groups = new List<KeyValuePair<TextBlock, List<ClassRow>>>();
        private readonly List<WordRow> words = new List<WordRow>();
        /// <summary>From the Inspect and match window. Kept as they are.</summary>
        private readonly List<I2rRuleLine> matched;
        private string before;

        internal CategoriesWindow(string path, Dictionary<string, int> counts)
        {
            this.path = path;
            InitializeComponent();
            Shell.Dress(this, "Categories", false);

            string trouble = "";
            List<I2rRuleLine> rules;
            try { rules = I2rMap.Load(path, null); }
            catch (Exception error)
            {
                // Saving over a file that could not be read would lose what is in it.
                rules = new List<I2rRuleLine>();
                SaveButton.IsEnabled = false;
                trouble = "Your rules could not be read: " + error.Message;
            }
            matched = rules.Where(rule => rule.Field == I2rMap.Exact || rule.Field == I2rMap.Rest).ToList();
            var chosen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (I2rRuleLine rule in rules.Where(rule => rule.Field == "class"))
                foreach (string name in rule.Words.Split(',').Select(word => word.Trim()).Where(word => word.Length > 0))
                    if (!chosen.ContainsKey(name)) chosen[name] = rule.Target;

            var listed = I2rMap.Classes.GroupBy(c => c.Group).Select(g => new KeyValuePair<string, List<I2rMap.ClassDefault>>(g.Key, g.ToList())).ToList();
            List<string> others = chosen.Keys.Where(name => I2rMap.Classes.All(c => !Same(c.Class, name))).ToList();
            if (others.Count > 0) listed.Insert(0, new KeyValuePair<string, List<I2rMap.ClassDefault>>("Your own", others.Select(name => new I2rMap.ClassDefault { Class = name }).ToList()));
            foreach (var group in listed)
            {
                var heading = new TextBlock { Text = group.Key, FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 10, 0, 4) };
                heading.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
                ClassPanel.Children.Add(heading);
                var mine = new List<ClassRow>();
                foreach (I2rMap.ClassDefault one in group.Value)
                {
                    counts.TryGetValue(one.Class, out int count);
                    mine.Add(AddClass(one, count, chosen.TryGetValue(one.Class, out string target) ? target : ""));
                }
                groups.Add(new KeyValuePair<TextBlock, List<ClassRow>>(heading, mine));
            }
            foreach (I2rRuleLine rule in rules.Where(rule => rule.Field != "class" && !matched.Contains(rule))) AddWords(rule, words.Count);

            InFilesBox.IsEnabled = counts.Count > 0;
            InFilesBox.Click += (s, e) => Filter();
            ChangedBox.Click += (s, e) => Filter();
            SearchBox.TextChanged += (s, e) => Filter();
            Tabs.SelectionChanged += (s, e) => Buttons();
            AddRuleButton.Click += (s, e) =>
            {
                WordRow row = AddWords(new I2rRuleLine(), 0);
                WordScroll.ScrollToTop();
                row.Words.Focus();
                Count();
            };
            ResetButton.Click += (s, e) => { foreach (ClassRow row in classes) row.Category.SelectedIndex = 0; };
            SaveButton.Click += (s, e) => Save();
            CancelButton.Click += (s, e) => Close();
            before = Now();
            Closing += (s, e) =>
            {
                if (before != Now() && !Prompt.Ask(this, "Leave without saving?", "Your changes to the categories have not been saved.", "Leave", "Go back")) e.Cancel = true;
            };
            Buttons();
            Filter();
            Count();
            if (trouble.Length > 0) StatusText.Text = trouble;
        }

        private static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        private static void Place(Grid line, params UIElement[] cells)
        {
            for (int index = 0; index < cells.Length; index++)
            {
                Grid.SetColumn(cells[index], index);
                line.Children.Add(cells[index]);
            }
        }

        private static Grid Line(params GridLength[] widths)
        {
            var line = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            foreach (GridLength width in widths) line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            return line;
        }

        private static List<KeyValuePair<string, string>> offered;

        /// <summary>The categories, with the one now chosen picked: by its name or its built-in name. One that is not listed is kept, as it is.</summary>
        private static void Fill(ComboBox combo, string target)
        {
            if (offered == null) offered = I2rMap.Offered();
            foreach (var category in offered)
            {
                var item = new ComboBoxItem { Content = category.Key, Tag = category.Value };
                combo.Items.Add(item);
                if (Same(category.Key, I2rMap.Label(target))) combo.SelectedItem = item;
            }
            if (target.Length == 0 || combo.SelectedItem != null) return;
            var own = new ComboBoxItem { Content = target, Tag = target };
            combo.Items.Add(own);
            combo.SelectedItem = own;
        }

        // The wheel moves the list, never the category under the pointer.
        private static void LetWheelThrough(ComboBox combo)
        {
            combo.PreviewMouseWheel += (s, e) =>
            {
                if (combo.IsDropDownOpen) return;
                e.Handled = true;
                ((UIElement)combo.Parent).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = combo });
            };
        }

        private static Button Tool(string drawing, string tip, Action act)
        {
            var shape = new System.Windows.Shapes.Path { Data = System.Windows.Media.Geometry.Parse(drawing), StrokeThickness = 1.6, Width = 10, Height = 10, Stretch = System.Windows.Media.Stretch.Uniform };
            shape.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "MutedBrush");
            var button = new Button { Content = shape, ToolTip = tip, Width = 30 };
            button.SetResourceReference(StyleProperty, "WindowButton");
            button.Click += (s, e) => act();
            return button;
        }

        private ClassRow AddClass(I2rMap.ClassDefault one, int count, string target)
        {
            string standard = one.Category.Length > 0 ? I2rMap.Label(one.Category) : "by type and name";
            var row = new ClassRow
            {
                Class = one.Class, Count = count, Standard = standard,
                Line = Line(new GridLength(1, GridUnitType.Star), new GridLength(90), new GridLength(330), new GridLength(36)),
                Name = new TextBlock { Text = one.Class, VerticalAlignment = VerticalAlignment.Center },
                Category = new ComboBox(),
            };
            row.Category.Items.Add(new ComboBoxItem { Content = "Standard: " + standard, Tag = "" });
            Fill(row.Category, target);
            if (row.Category.SelectedItem == null) row.Category.SelectedIndex = 0;
            row.Undo = Tool("M 2,5 A 4,4 0 1 1 3,9 M 2,1 L 2,5 L 6,5", "Back to Standard", () => row.Category.SelectedIndex = 0);
            var number = new TextBlock { Text = count > 0 ? count.ToString("N0") : "-", VerticalAlignment = VerticalAlignment.Center };
            number.SetResourceReference(TextBlock.ForegroundProperty, count > 0 ? "TextBrush" : "MutedBrush");
            LetWheelThrough(row.Category);
            Place(row.Line, row.Name, number, row.Category, row.Undo);
            row.Category.SelectionChanged += (s, e) => { Mark(row); Count(); };
            Mark(row);
            classes.Add(row);
            ClassPanel.Children.Add(row.Line);
            return row;
        }

        private static void Mark(ClassRow row)
        {
            bool changed = row.Chosen.Length > 0;
            row.Name.FontWeight = changed ? FontWeights.SemiBold : FontWeights.Normal;
            row.Name.SetResourceReference(TextBlock.ForegroundProperty, changed ? "BlueBrush" : "TextBrush");
            row.Undo.Visibility = changed ? Visibility.Visible : Visibility.Hidden;
        }

        private WordRow AddWords(I2rRuleLine rule, int at)
        {
            var row = new WordRow
            {
                Line = Line(new GridLength(130), new GridLength(1, GridUnitType.Star), new GridLength(250), new GridLength(108)),
                Field = new ComboBox { Margin = new Thickness(0, 0, 8, 0) }, Words = new TextBox { Text = rule.Words, Tag = "fire damper, smoke damper", Margin = new Thickness(0, 0, 8, 0) },
                Category = new ComboBox { Margin = new Thickness(0, 0, 8, 0) },
            };
            foreach (var field in Fields)
            {
                var item = new ComboBoxItem { Content = field.Key, Tag = field.Value };
                row.Field.Items.Add(item);
                if (field.Value == rule.Field) row.Field.SelectedItem = item;
            }
            Fill(row.Category, rule.Target);
            LetWheelThrough(row.Field);
            LetWheelThrough(row.Category);
            var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            tools.Children.Add(Tool("M 1,7 L 5,3 L 9,7", "Try this rule earlier", () => Move(row, -1)));
            tools.Children.Add(Tool("M 1,3 L 5,7 L 9,3", "Try this rule later", () => Move(row, 1)));
            tools.Children.Add(Tool("M 1,1 L 9,9 M 9,1 L 1,9", "Remove this rule", () => { words.Remove(row); WordPanel.Children.Remove(row.Line); Count(); }));
            Place(row.Line, row.Field, row.Words, row.Category, tools);
            words.Insert(at, row);
            WordPanel.Children.Insert(at, row.Line);
            return row;
        }

        private void Move(WordRow row, int step)
        {
            int from = words.IndexOf(row), to = from + step;
            if (to < 0 || to >= words.Count) return;
            words.RemoveAt(from);
            words.Insert(to, row);
            WordPanel.Children.RemoveAt(from);
            WordPanel.Children.Insert(to, row.Line);
        }

        private void Buttons()
        {
            bool wordsShown = Tabs.SelectedIndex == 1;
            AddRuleButton.Visibility = wordsShown ? Visibility.Visible : Visibility.Collapsed;
            ResetButton.Visibility = wordsShown ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Filter()
        {
            string search = SearchBox.Text.Trim();
            foreach (var group in groups)
            {
                foreach (ClassRow row in group.Value)
                {
                    string category = row.Chosen.Length > 0 ? I2rMap.Label(row.Chosen) : row.Standard;
                    bool shown = (search.Length == 0 || (row.Class + " " + category).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0) &&
                                 (InFilesBox.IsChecked != true || row.Count > 0) && (ChangedBox.IsChecked != true || row.Chosen.Length > 0);
                    row.Line.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                }
                group.Key.Visibility = group.Value.Any(row => row.Line.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void Count()
        {
            int changed = classes.Count(row => row.Chosen.Length > 0);
            StatusText.Text = (changed == 0 ? "Every class on Standard" : changed + (changed == 1 ? " class changed" : " classes changed")) + ", " +
                              words.Count + (words.Count == 1 ? " word rule" : " word rules") + (matched.Count > 0 ? ", " + matched.Count + " from Inspect and match" : "");
            NoWords.Visibility = words.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>What was matched, word rules in their order, then one line for each category that classes were given.</summary>
        internal List<I2rRuleLine> Rules()
        {
            var rules = matched.Concat(words.Select(row => new I2rRuleLine
            {
                Field = (string)((ComboBoxItem)row.Field.SelectedItem).Tag, Words = row.Words.Text.Replace("|", " ").Replace("\r", " ").Replace("\n", " ").Trim(), Target = row.Target,
            })).ToList();
            rules.AddRange(classes.Where(row => row.Chosen.Length > 0).GroupBy(row => row.Chosen)
                .Select(group => new I2rRuleLine { Field = "class", Words = string.Join(", ", group.Select(row => row.Class)), Target = group.Key }));
            return rules;
        }

        private string Now() { return string.Join("\n", Rules()); }

        private void Save()
        {
            WordRow half = words.FirstOrDefault(row => (row.Words.Text.Trim(' ', ',').Length > 0) != (row.Target.Length > 0));
            if (half != null)
            {
                Tabs.SelectedIndex = 1;
                half.Line.BringIntoView();
                StatusText.Text = half.Target.Length == 0 ? "This rule needs a category." : "This rule needs at least one word.";
                if (half.Target.Length == 0) half.Category.Focus(); else half.Words.Focus();
                return;
            }
            try { I2rMap.Save(path, Rules()); }
            catch (Exception error)
            {
                Prompt.Ask(this, "The categories could not be saved.", error.Message, "Close");
                return;
            }
            before = Now();
            Close();
        }

        /// <summary>For the selftest: choose a category for a class, as the list does.</summary>
        internal void Choose(string ifcClass, string category)
        {
            ComboBox combo = classes.First(row => Same(row.Class, ifcClass)).Category;
            combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().First(item => Same((string)item.Tag, category));
        }
    }
}
