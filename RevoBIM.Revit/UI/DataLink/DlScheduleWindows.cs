using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using RevoBIM.Helpers;
using RevoBIM.Tools.DataLink;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.DataLink
{
    /// <summary>The parameters a schedule can still take: search, tick any number, Add. Nothing is written here; the
    /// caller stages what was picked.</summary>
    internal sealed class DlAddFieldsWindow : ThemedWindow
    {
        private readonly List<DlItem> items = new List<DlItem>();
        private readonly ListBox list;
        private readonly TextBox search;
        private readonly CheckBox tickedOnly;

        /// <summary>The parameters ticked, in the list's order; null when cancelled.</summary>
        public List<DlFieldChoice> Picked;

        public DlAddFieldsWindow(ThemedWindow owner, string schedule, string where, List<DlFieldChoice> choices)
            : base(DlUi.Config, "AddFields.xaml", owner)
        {
            SetText("sub_text", schedule + "  ·  " + where);
            list = Find<ListBox>("field_list");
            search = Find<TextBox>("search_box");
            tickedOnly = Find<CheckBox>("ticked_chk");
            foreach (DlFieldChoice c in choices)
            {
                var item = new DlItem { Name = c.Name, Side = c.Kind, Tag = c };
                item.Changed = Count;
                items.Add(item);
            }
            list.ItemsSource = items;
            search.TextChanged += (s, a) => Refilter();
            tickedOnly.Checked += (s, a) => Refilter();
            tickedOnly.Unchecked += (s, a) => Refilter();
            // a double click ticks the row, as a click on its box does
            list.MouseDoubleClick += (s, a) =>
            {
                var item = list.SelectedItem as DlItem;
                if (item != null) item.Checked = !item.Checked;
            };
            Find<Button>("cancel_btn").Click += (s, a) => Win.Close();
            Find<Button>("add_btn").Click += (s, a) =>
            {
                List<DlFieldChoice> picked = items.Where(i => i.Checked).Select(i => (DlFieldChoice)i.Tag).ToList();
                if (picked.Count == 0) return;
                Picked = picked;
                Win.Close();
            };
            Count();
            Win.Loaded += (s, a) => search.Focus();
        }

        private void Refilter()
        {
            ICollectionView v = CollectionViewSource.GetDefaultView(list.ItemsSource);
            string term = search.Text ?? "";
            bool ticked = tickedOnly.IsChecked == true;
            v.Filter = o =>
            {
                var i = (DlItem)o;
                return (!ticked || i.Checked) && RevoChrome.MatchesText(i.Name + " " + i.Side, term);
            };
            v.Refresh();
            Count();
        }

        private void Count()
        {
            int n = items.Count(i => i.Checked);
            SetText("add_text", n == 0 ? "Add" : "Add " + n + " parameter" + (n == 1 ? "" : "s"));
            Find<Button>("add_btn").IsEnabled = n > 0;
            SetText("count_text", items.Count + " parameter" + (items.Count == 1 ? "" : "s") + " available, " + n + " ticked. They are added when you press Apply to schedule.");
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key == Key.Escape)
            {
                Win.Close();
                args.Handled = true;
            }
        }
    }

    /// <summary>A schedule's filters, sorting levels, itemize and grand totals, as rows to change. OK hands the new set back;
    /// the caller stages it.</summary>
    internal sealed class DlFilterSortWindow : ThemedWindow
    {
        private const int MaxFilters = 8, MaxSorts = 4;

        private sealed class FilterUi
        {
            public DlFilterRow Data;
            public ComboBox Field, Op;
            public TextBox Value;
            public FrameworkElement Row;
        }

        private sealed class SortUi
        {
            public ComboBox Field, Order;
            public CheckBox Header, Footer, Blank;
            public FrameworkElement Row;
        }

        private readonly List<DlFieldRef> fields;
        private readonly List<KeyValuePair<string, string>> ops;
        private readonly List<FilterUi> filterRows = new List<FilterUi>();
        private readonly List<SortUi> sortRows = new List<SortUi>();
        private readonly StackPanel filtersPanel, sortsPanel;

        /// <summary>What OK kept; null when cancelled.</summary>
        public DlFilterSort Result;

        public DlFilterSortWindow(ThemedWindow owner, string schedule, List<DlFieldRef> fields, DlFilterSort current)
            : base(DlUi.Config, "FilterSort.xaml", owner)
        {
            this.fields = fields;
            ops = DlSchedule.KnownOperators();
            SetText("sub_text", schedule);
            filtersPanel = Find<StackPanel>("filters_panel");
            sortsPanel = Find<StackPanel>("sorts_panel");
            foreach (DlFilterRow f in current.Filters) AddFilter(f);
            foreach (DlSortRow s in current.Sorts) AddSort(s);
            Find<CheckBox>("itemize_chk").IsChecked = current.Itemized;
            Find<CheckBox>("grand_chk").IsChecked = current.GrandTotal;
            Find<Button>("add_filter_btn").Click += (s, a) =>
            {
                if (fields.Count > 0) AddFilter(new DlFilterRow { Field = fields[0].Id });
            };
            Find<Button>("add_sort_btn").Click += (s, a) =>
            {
                if (fields.Count > 0) AddSort(new DlSortRow { Field = fields[0].Id });
            };
            Find<Button>("cancel_btn").Click += (s, a) => Win.Close();
            Find<Button>("ok_btn").Click += (s, a) =>
            {
                Result = Collect();
                Win.Close();
            };
            Limits();
        }

        private ComboBox FieldCombo(Autodesk.Revit.DB.ScheduleFieldId selected)
        {
            var combo = new ComboBox { Margin = new Thickness(0, 0, 8, 0), MaxDropDownHeight = 320 };
            foreach (DlFieldRef f in fields) combo.Items.Add(f.Name + (f.Hidden ? "  (hidden)" : ""));
            int at = selected == null ? -1 : fields.FindIndex(f => DlSchedule.Fid(f.Id) == DlSchedule.Fid(selected));
            combo.SelectedIndex = at >= 0 ? at : (fields.Count > 0 ? 0 : -1);
            return combo;
        }

        private Button RemoveButton(Action remove)
        {
            var b = new Button { Content = new TextBlock { Text = "✕" }, Padding = new Thickness(8, 3, 8, 3), ToolTip = "Remove this row" };
            b.Click += (s, a) =>
            {
                remove();
                Limits();
            };
            return b;
        }

        private static Grid RowGrid(params GridLength[] widths)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            foreach (GridLength w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            return g;
        }

        private static void Put(Grid g, UIElement e, int col)
        {
            Grid.SetColumn(e, col);
            g.Children.Add(e);
        }

        private void AddFilter(DlFilterRow data)
        {
            var ui = new FilterUi { Data = data, Field = FieldCombo(data.Field) };
            ui.Op = new ComboBox { Margin = new Thickness(0, 0, 8, 0) };
            var names = ops.Select(o => o.Key).ToList();
            foreach (var o in ops) ui.Op.Items.Add(o.Value);
            if (!names.Contains(data.Op))
            {
                // a rule this window does not offer (a global parameter one): kept as it is, under its own name
                names.Add(data.Op);
                ui.Op.Items.Add(data.Op);
            }
            ui.Op.Tag = names;
            ui.Op.SelectedIndex = names.IndexOf(data.Op);
            ui.Value = new TextBox { Text = data.Value ?? "", Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
            ui.Op.SelectionChanged += (s, a) => ui.Value.IsEnabled = DlSchedule.NeedsValue(OpOf(ui));
            ui.Value.IsEnabled = DlSchedule.NeedsValue(data.Op);
            Grid g = RowGrid(new GridLength(1, GridUnitType.Star), new GridLength(210), new GridLength(1, GridUnitType.Star), GridLength.Auto);
            Put(g, ui.Field, 0);
            Put(g, ui.Op, 1);
            Put(g, ui.Value, 2);
            Put(g, RemoveButton(() =>
            {
                filterRows.Remove(ui);
                filtersPanel.Children.Remove(g);
            }), 3);
            ui.Row = g;
            filterRows.Add(ui);
            filtersPanel.Children.Add(g);
            Limits();
        }

        private static string OpOf(FilterUi ui)
        {
            var names = (List<string>)ui.Op.Tag;
            return ui.Op.SelectedIndex >= 0 ? names[ui.Op.SelectedIndex] : "Equal";
        }

        private static CheckBox Box(string label, bool on, string tip)
        {
            return new CheckBox { Content = new TextBlock { Text = label }, IsChecked = on, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
        }

        private void AddSort(DlSortRow data)
        {
            var ui = new SortUi { Field = FieldCombo(data.Field) };
            ui.Order = new ComboBox { Margin = new Thickness(0, 0, 14, 0) };
            ui.Order.Items.Add("Ascending");
            ui.Order.Items.Add("Descending");
            ui.Order.SelectedIndex = data.Descending ? 1 : 0;
            ui.Header = Box("Header", data.Header, "A heading row above each group of this level");
            ui.Footer = Box("Footer", data.Footer, "A footer row (totals) under each group of this level");
            ui.Blank = Box("Blank line", data.BlankLine, "An empty row between the groups of this level");
            Grid g = RowGrid(new GridLength(1, GridUnitType.Star), new GridLength(140), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto);
            Put(g, ui.Field, 0);
            Put(g, ui.Order, 1);
            Put(g, ui.Header, 2);
            Put(g, ui.Footer, 3);
            Put(g, ui.Blank, 4);
            Put(g, RemoveButton(() =>
            {
                sortRows.Remove(ui);
                sortsPanel.Children.Remove(g);
            }), 5);
            ui.Row = g;
            sortRows.Add(ui);
            sortsPanel.Children.Add(g);
            Limits();
        }

        private void Limits()
        {
            Find<Button>("add_filter_btn").IsEnabled = filterRows.Count < MaxFilters && fields.Count > 0;
            Find<Button>("add_sort_btn").IsEnabled = sortRows.Count < MaxSorts && fields.Count > 0;
            Find("no_filters_text").Visibility = filterRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Find("no_sorts_text").Visibility = sortRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private DlFilterSort Collect()
        {
            var fs = new DlFilterSort
            {
                Itemized = Find<CheckBox>("itemize_chk").IsChecked == true,
                GrandTotal = Find<CheckBox>("grand_chk").IsChecked == true,
            };
            foreach (FilterUi ui in filterRows)
            {
                if (ui.Field.SelectedIndex < 0) continue;
                fs.Filters.Add(new DlFilterRow
                {
                    Original = ui.Data.Original, OriginalKey = ui.Data.OriginalKey,
                    Field = fields[ui.Field.SelectedIndex].Id, Op = OpOf(ui), Value = ui.Value.Text ?? "",
                });
            }
            foreach (SortUi ui in sortRows)
            {
                if (ui.Field.SelectedIndex < 0) continue;
                fs.Sorts.Add(new DlSortRow
                {
                    Field = fields[ui.Field.SelectedIndex].Id, Descending = ui.Order.SelectedIndex == 1,
                    Header = ui.Header.IsChecked == true, Footer = ui.Footer.IsChecked == true, BlankLine = ui.Blank.IsChecked == true,
                });
            }
            return fs;
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key == Key.Escape)
            {
                Win.Close();
                args.Handled = true;
            }
        }
    }
}
