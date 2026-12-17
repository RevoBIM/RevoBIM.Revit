using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>Several rules at once: the sheets' parameters on the left, the values in use on the right, to tick.</summary>
    internal sealed class RulesWindow : Window
    {
        private readonly List<NsRule> before;
        private readonly Dictionary<string, List<string>> offered = new Dictionary<string, List<string>>(), ticked = new Dictionary<string, List<string>>();
        private readonly TextBox search = new TextBox { MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly ListBox fields = new ListBox();
        private readonly StackPanel values = new StackPanel { Margin = new Thickness(2, 0, 8, 0) };
        private readonly TextBlock count = Ui.Muted("");
        private bool filling;

        internal List<NsRule> Result { get; private set; }

        internal RulesWindow(List<NsCard> cards, string first, List<NsRule> before)
        {
            this.before = before;
            Title = "Choose rules";
            Width = 720;
            Height = 560;
            MinWidth = 520;
            MinHeight = 360;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            foreach (var field in cards.SelectMany(card => card.Fields).Where(field => field.Value.Count > 0))
                offered[field.Key] = (offered.TryGetValue(field.Key, out List<string> had) ? had : new List<string>()).Union(field.Value).ToList();
            foreach (NsRule rule in before.Where(rule => rule.Way == NsRule.Is && rule.Wanted().Count > 0))
            {
                ticked[rule.Field] = (ticked.TryGetValue(rule.Field, out List<string> had) ? had : new List<string>()).Union(rule.Wanted()).ToList();
                // One that is no longer in use can still be unticked.
                offered[rule.Field] = (offered.TryGetValue(rule.Field, out had) ? had : new List<string>()).Union(ticked[rule.Field]).ToList();
            }

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6, GridUnitType.Star) });
            var left = new DockPanel();
            StackPanel above = Ui.Column(Ui.Text("Parameter", 13, true), Ui.Spaced(search, 0, 6, 0, 6));
            search.ToolTip = "Search the parameters and their values";
            DockPanel.SetDock(above, Dock.Top);
            left.Children.Add(above);
            left.Children.Add(fields);
            body.Children.Add(left);
            var right = new DockPanel();
            TextBlock heading = Ui.Spaced(Ui.Text("Values to export", 13, true), 0, 0, 0, 6);
            DockPanel.SetDock(heading, Dock.Top);
            right.Children.Add(heading);
            right.Children.Add(Ui.Scroll(values));
            Grid.SetColumn(right, 2);
            body.Children.Add(right);

            StackPanel buttons = Ui.Row(Ui.Button("Cancel", Close), Ui.Button("Use these", () => { Result = Merge(before, ticked); DialogResult = true; }, "GreenButton"));
            var foot = new DockPanel { Margin = new Thickness(0, 10, -8, 0) };
            DockPanel.SetDock(buttons, Dock.Right);
            foot.Children.Add(buttons);
            foot.Children.Add(count);
            Content = Ui.Page(body, foot);
            search.TextChanged += (s, e) => ShowFields(Field);
            fields.SelectionChanged += (s, e) => { if (!filling) ShowValues(); };
            ShowFields(ticked.Keys.FirstOrDefault() ?? first);
            Shell.Dress(this, Title, false);
        }

        private string Field { get { return (fields.SelectedItem as ListBoxItem)?.Tag as string ?? ""; } }

        private void ShowFields(string chosen)
        {
            string words = search.Text.Trim();
            bool Has(string text) { return text.IndexOf(words, StringComparison.OrdinalIgnoreCase) >= 0; }
            filling = true;
            fields.Items.Clear();
            foreach (var field in offered.Where(field => words.Length == 0 || Has(field.Key) || field.Value.Any(Has))
                         .OrderBy(field => ticked.ContainsKey(field.Key) ? 0 : field.Key == NsRule.SheetSet || field.Key == RoutineWindow.Series() ? 1 : 2).ThenBy(field => field.Key, StringComparer.CurrentCultureIgnoreCase))
                fields.Items.Add(new ListBoxItem { Content = field.Key + (ticked.TryGetValue(field.Key, out List<string> on) ? "  (" + on.Count + ")" : ""), Tag = field.Key });
            fields.SelectedItem = fields.Items.Cast<ListBoxItem>().FirstOrDefault(item => (string)item.Tag == chosen) ?? fields.Items.Cast<ListBoxItem>().FirstOrDefault();
            filling = false;
            ShowValues();
        }

        private void ShowValues()
        {
            values.Children.Clear();
            string field = Field;
            count.Text = ticked.Count == 0 ? "Nothing ticked yet" : Ns.Plural(ticked.Count, "rule") + ": " + string.Join(", ", ticked.Keys);
            if (field.Length == 0)
            {
                values.Children.Add(Ui.Muted(offered.Count == 0 ? "Nothing is known of this model yet. Open it in Revit and press Night Shift there once (RevoBIM tab, Management, BIM Tools)." : "No parameter has that in it."));
                return;
            }
            foreach (string value in offered[field])
            {
                // Semicolons part the values of a rule, so one with a semicolon in it cannot be asked for.
                CheckBox tick = Ui.Spaced(Ui.Tick(value.Replace("_", "__"), ticked.TryGetValue(field, out List<string> on) && on.Contains(value, StringComparer.OrdinalIgnoreCase)), 0, 0, 0, 8);
                tick.IsEnabled = value.IndexOf(';') < 0;
                string mine = value;
                tick.Click += (s, e) => Turn(field, mine, tick.IsChecked == true);
                values.Children.Add(tick);
            }
        }

        private void Turn(string field, string value, bool on)
        {
            if (!ticked.TryGetValue(field, out List<string> now)) ticked[field] = now = new List<string>();
            now.RemoveAll(one => string.Equals(one, value, StringComparison.OrdinalIgnoreCase));
            if (on) now.Add(value);
            if (now.Count == 0) ticked.Remove(field);
            // Only the figure beside the name: the order stays as it is under the mouse.
            if (fields.SelectedItem is ListBoxItem item) item.Content = field + (now.Count > 0 ? "  (" + now.Count + ")" : "");
            count.Text = ticked.Count == 0 ? "Nothing ticked yet" : Ns.Plural(ticked.Count, "rule") + ": " + string.Join(", ", ticked.Keys);
        }

        /// <summary>The "is" rules become what is ticked; the others stay as they were, and empty ones go.</summary>
        internal static List<NsRule> Merge(List<NsRule> before, Dictionary<string, List<string>> ticked)
        {
            var rules = new List<NsRule>();
            var left = ticked.ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (NsRule rule in before.Where(rule => rule.Wanted().Count > 0))
            {
                if (rule.Way != NsRule.Is) { rules.Add(rule); continue; }
                if (!left.TryGetValue(rule.Field, out List<string> values)) continue;
                rules.Add(new NsRule { Field = rule.Field, Values = string.Join("; ", values) });
                left.Remove(rule.Field);
            }
            rules.AddRange(left.Select(pair => new NsRule { Field = pair.Key, Values = string.Join("; ", pair.Value) }));
            return rules;
        }
    }
}
