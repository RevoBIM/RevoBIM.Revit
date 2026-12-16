using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RevoBIM.Helpers;
using RevoBIM.Tools.IfcExport;
using RevoBIM.UI.TransferSingle;

using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.IfcExport
{
    /// <summary>
    /// The family rules editor of Pro Sheets and Model Cleanup: one line a rule, in the order they are tried, with how many of the
    /// model's family types each is used for. A secondary dialog in the theme of the window that opened it: no logo easter egg.
    /// </summary>
    internal sealed class IfcRulesWindow : ThemedWindow
    {
        private sealed class Row
        {
            public Grid Line;
            public TextBox Words;
            public ComboBox Class;
            public TextBlock Found;
        }

        private readonly StackPanel panel;
        private readonly List<Row> rows = new List<Row>();
        private readonly List<string> names;
        private readonly DispatcherTimer timer;
        private string result;

        /// <summary>The edited rules as they are stored, or null when the window was cancelled. names may be null when the model cannot be read.</summary>
        public static string Edit(Window owner, string stored, List<string> names, string theme, string tool, string icon, string version,
                                  Action<string> log)
        {
            var config = new ChromeConfig
            {
                LayoutPrefix = "RevoBIM.UI.",
                ThemeFile = "TransferSingle.Layouts.Theme.xaml",
                IconResource = icon,
                Version = version,
                ThemeSetting = () => theme == "light" ? "light" : "dark",
                Palette = TsUi.Config.Palette,
                Log = log,
            };
            var window = new IfcRulesWindow(config, stored, names, tool);
            try { window.Win.Owner = owner; }
            catch (Exception) { window.Win.WindowStartupLocation = WindowStartupLocation.CenterScreen; }
            window.Win.ShowDialog();
            if (window.result != null)
                log("IFC family rules: " + (window.result.Length == 0 ? "built-in list" : window.result));
            return window.result;
        }

        internal IfcRulesWindow(ChromeConfig config, string stored, List<string> names, string tool)
            : base(config, "IfcExport.Layouts.FamilyRules.xaml")
        {
            this.names = names;
            LoadIcon(Find<Image>("msg_icon"), config.IconResource);
            SetText("tool_text", tool);
            panel = Find<StackPanel>("rows_panel");
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (s, a) => { timer.Stop(); Recount(); };
            Find<Button>("add_btn").Click += (s, a) =>
            {
                Row row = Add(new IfcFamilyRules.FamilyRule("", ""), 0);
                Find<ScrollViewer>("rows_scroll").ScrollToTop();
                row.Words.Focus();
                Recount();
            };
            Find<Button>("reset_btn").Click += (s, a) => Show(IfcFamilyRules.BuiltIn);
            Find<Button>("cancel_btn").Click += (s, a) => Win.Close();
            Find<Button>("save_btn").Click += (s, a) =>
            {
                Row half = rows.FirstOrDefault(r => (r.Words.Text.Trim().Length > 0) != (ClassOf(r).Length > 0));
                if (half != null)
                {
                    Status(ClassOf(half).Length == 0 ? "This rule needs an IFC class." : "This rule needs at least one word.", true);
                    half.Line.BringIntoView();
                    if (ClassOf(half).Length == 0) half.Class.Focus(); else half.Words.Focus();
                    return;
                }
                result = IfcFamilyRules.Format(Rules().Select(r => r.Rule));
                Win.Close();
            };
            Show(IfcFamilyRules.Read(stored));
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key != Key.Escape || rows.Any(r => r.Class.IsDropDownOpen)) return;
            Win.Close();
            args.Handled = true;
        }

        private void Show(IEnumerable<IfcFamilyRules.FamilyRule> rules)
        {
            rows.Clear();
            panel.Children.Clear();
            foreach (var rule in rules) Add(rule, rows.Count);
            Recount();
        }

        private static string ClassOf(Row row) { return (row.Class.SelectedItem as ComboBoxItem)?.Tag as string ?? ""; }

        private IEnumerable<(Row Row, IfcFamilyRules.FamilyRule Rule)> Rules()
        {
            return rows.Select(r => (r, new IfcFamilyRules.FamilyRule(r.Words.Text, ClassOf(r)))).Where(p => p.Item2.Usable);
        }

        private Row Add(IfcFamilyRules.FamilyRule rule, int at)
        {
            var row = new Row
            {
                Line = new Grid { Margin = new Thickness(0, 2, 0, 2) },
                Words = new TextBox { Text = rule.Words, ToolTip = rule.Words.Length > 40 ? rule.Words : null, Margin = new Thickness(0, 0, 8, 0) },
                Class = new ComboBox(),
                Found = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            foreach (double width in new[] { 3.0, 2.6 })
                row.Line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            foreach (double width in new[] { 74.0, 96.0 })
                row.Line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });

            foreach (var choice in IfcFamilyRules.Choices) row.Class.Items.Add(Choice(choice.Label, choice.Class));
            Pick(row.Class, rule.Class);
            row.Words.TextChanged += (s, a) =>
            {
                row.Words.ToolTip = row.Words.Text.Length > 40 ? row.Words.Text : null;
                timer.Stop();
                timer.Start();
            };
            row.Class.SelectionChanged += (s, a) => { timer.Stop(); timer.Start(); };
            // the wheel scrolls the list of rules, not the class under the pointer
            row.Class.PreviewMouseWheel += (s, a) =>
            {
                if (row.Class.IsDropDownOpen) return;
                var scroll = Find<ScrollViewer>("rows_scroll");
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - a.Delta);
                a.Handled = true;
            };

            var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            tools.Children.Add(Tool("▲", "Try this rule earlier", () => Move(row, -1)));
            tools.Children.Add(Tool("▼", "Try this rule later", () => Move(row, 1)));
            tools.Children.Add(Tool("✕", "Remove this rule", () =>
            {
                rows.Remove(row);
                panel.Children.Remove(row.Line);
                Recount();
            }));
            var cells = new UIElement[] { row.Words, row.Class, row.Found, tools };
            for (int i = 0; i < cells.Length; i++)
            {
                Grid.SetColumn(cells[i], i);
                row.Line.Children.Add(cells[i]);
            }
            rows.Insert(at, row);
            panel.Children.Insert(at, row.Line);
            return row;
        }

        private static ComboBoxItem Choice(string label, string ifcClass)
        {
            return new ComboBoxItem { Content = label.Length > 0 ? label + "  (" + ifcClass + ")" : ifcClass, Tag = ifcClass, ToolTip = ifcClass };
        }

        private static void Pick(ComboBox combo, string ifcClass)
        {
            if (ifcClass.Length == 0) return;
            ComboBoxItem item = combo.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals((string)i.Tag, ifcClass, StringComparison.OrdinalIgnoreCase));
            if (item == null)
            {
                // from a setup written by hand or by a later version: kept as it is
                item = Choice("", ifcClass);
                combo.Items.Insert(0, item);
            }
            combo.SelectedItem = item;
        }

        private static Button Tool(string glyph, string tip, Action act)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = glyph, FontSize = 10 }, ToolTip = tip, Width = 26, Height = 24, MinWidth = 0,
                Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0),
            };
            button.Click += (s, a) => act();
            return button;
        }

        private void Move(Row row, int step)
        {
            int from = rows.IndexOf(row), to = from + step;
            if (to < 0 || to >= rows.Count) return;
            rows.RemoveAt(from);
            rows.Insert(to, row);
            panel.Children.RemoveAt(from);
            panel.Children.Insert(to, row.Line);
            row.Line.BringIntoView();
            Recount();
        }

        private void Status(string text, bool warn)
        {
            TextBlock status = Find<TextBlock>("status_text");
            status.Text = text;
            status.ToolTip = null;
            status.SetResourceReference(TextBlock.ForegroundProperty, warn ? "Orange" : "Muted");
        }

        private void Recount()
        {
            var rules = Rules().ToList();
            var found = rules.ToDictionary(p => p.Row, p => new List<string>());
            var left = new List<string>();
            foreach (string name in names ?? new List<string>())
            {
                string[] keys = IfcFamilyRules.Keys(name);
                int at = rules.FindIndex(p => p.Rule.Matches(keys));
                if (at >= 0) found[rules[at].Row].Add(name); else left.Add(name);
            }
            foreach (Row row in rows)
            {
                List<string> hits;
                int count = found.TryGetValue(row, out hits) ? hits.Count : 0;
                row.Found.Text = names == null ? "" : count == 0 ? "-" : count.ToString();
                row.Found.ToolTip = count == 0 ? null : Listed(hits);
                row.Found.SetResourceReference(TextBlock.ForegroundProperty, count == 0 ? "Hint" : "Green");
            }
            if (names == null)
                Status(rules.Count + " rules. The family names in the model could not be read, so matches are not shown.", false);
            else if (names.Count == 0)
                Status(rules.Count + " rules. No families in the model that they could act on.", false);
            else
            {
                Status(string.Format("{0} rules give a class to {1} of the {2} family types they can act on in this model.{3}", rules.Count,
                                     names.Count - left.Count, names.Count,
                                     left.Count == 0 ? "" : " The other " + left.Count + " keep their category's class. Point here to see them."), false);
                if (left.Count > 0) Find<TextBlock>("status_text").ToolTip = Listed(left);
            }
        }

        private static string Listed(List<string> list)
        {
            return string.Join("\n", list.Take(40)) + (list.Count > 40 ? "\nand " + (list.Count - 40) + " more" : "");
        }
    }
}
