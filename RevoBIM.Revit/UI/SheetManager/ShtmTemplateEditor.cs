using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using RevoBIM.Tools.SheetManager;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using Panel = System.Windows.Controls.Panel;
using Control = System.Windows.Controls.Control;
using TextBox = System.Windows.Controls.TextBox;
using View = Autodesk.Revit.DB.View;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.SheetManager
{
    /// <summary>
    /// Revit's View Templates dialog for one template, with the parts Revit hides behind "Edit..." given tabs of their own: Properties,
    /// V/G Model, V/G Annotation, V/G Filters and View Range. Nothing is written until Apply, then only what changed, in one
    /// transaction (shtm_vt.TemplateEditor).
    /// </summary>
    public sealed class ShtmTemplateEditor
    {
        private const double WInclude = 70.0;
        private const double WValue = 240.0;
        private static readonly string[][] TabButtons =
        {
            new[] { "props", "TabProps" }, new[] { "model", "TabModel" }, new[] { "annotation", "TabAnnotation" }, new[] { "filters", "TabFilters" },
            new[] { "range", "TabRange" },
        };

        private readonly Document doc;
        public readonly long TemplateId;
        private readonly Func<ShtmTplJob, bool> runJob;
        private string mode;
        private readonly Window owner;
        private readonly Action<long, ShtmTplReport> saved;
        public readonly Window Window;
        private List<ShtmTplRow> rows = new List<ShtmTplRow>();
        private Dictionary<string, string> edits = new Dictionary<string, string>(StringComparer.Ordinal);
        private Dictionary<string, bool> includes = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Dictionary<string, Tuple<Border, TextBlock, CheckBox>> lines = new Dictionary<string, Tuple<Border, TextBlock, CheckBox>>(StringComparer.Ordinal);
        private Dictionary<string, string> refused = new Dictionary<string, string>(StringComparer.Ordinal);
        private bool busy;
        private string tab = "props";
        private List<Tuple<Border, string>> listLines = new List<Tuple<Border, string>>();
        private DispatcherTimer watchdog;
        private string name = "";
        private Dictionary<string, List<ShtmCatRow>> categories = new Dictionary<string, List<ShtmCatRow>>();
        private Dictionary<string, Dictionary<long, Dictionary<string, bool>>> catEdits = new Dictionary<string, Dictionary<long, Dictionary<string, bool>>>();
        private List<ShtmFilterRow> filters = new List<ShtmFilterRow>();
        private Dictionary<long, Dictionary<string, bool>> filterEdits = new Dictionary<long, Dictionary<string, bool>>();
        private List<long> filterAdd = new List<long>();
        private HashSet<long> filterRemove = new HashSet<long>();
        private List<ShtmRangeRow> ranges;
        private Dictionary<string, Dictionary<string, string>> rangeEdits = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        private bool rangeWarned;

        public ShtmTemplateEditor(Document doc, long templateId, Func<ShtmTplJob, bool> runJob, string mode, Window owner, Action<long, ShtmTplReport> saved)
        {
            this.doc = doc;
            TemplateId = templateId;
            this.runJob = runJob;
            this.mode = mode;
            this.owner = owner;
            this.saved = saved;
            Window = ShtmUi.LoadWindow("ShtmTemplate.xaml", mode);
            new ShtmUi.Chrome(Window, null, null, true, () => busy);
            ShtmUi.Dress(Window, () => this.mode);
            F<Button>("ThemeChip").Content = ShtmUi.Label(mode);
            Wire();
            Read();
        }

        private T F<T>(string key) where T : class
        {
            return Window.FindName(key) as T;
        }

        private void Wire()
        {
            F<Button>("ApplyBtn").Click += ShtmUi.Click(Apply);
            F<Button>("CloseBtnFooter").Click += ShtmUi.Click(() => Window.Close());
            F<Button>("ThemeChip").Click += ShtmUi.Click(() =>
            {
                mode = ShtmUi.NextMode(mode);
                ShtmUi.Apply(Window, mode);
                F<Button>("ThemeChip").Content = ShtmUi.Label(mode);
            });
            F<Button>("IncludeAllBtn").Click += ShtmUi.Click(() => IncludeAll(true));
            F<Button>("IncludeNoneBtn").Click += ShtmUi.Click(() => IncludeAll(false));
            foreach (string[] pair in TabButtons)
            {
                string key = pair[0];
                F<Button>(pair[1]).Click += ShtmUi.Click(() => ShowTab(key));
            }
            F<TextBox>("ParamSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, e) => ShtmUi.Safe(Filter));
            F<TextBox>("TemplateName").TextChanged += (s, e) => ShtmUi.Safe(PaintApply);
        }

        // ---- reading ----

        public void Read()
        {
            var template = doc.GetElement(ShtmModel.NewId(TemplateId)) as View;
            if (template == null)
            {
                F<TextBlock>("StatusText").Text = "this view template is no longer in the model";
                F<Button>("ApplyBtn").IsEnabled = false;
                return;
            }
            name = ShtmModel.ElementName(template);
            F<TextBox>("TemplateName").Text = name;
            F<TextBlock>("SubTitle").Text = "Edit view template";
            F<TextBlock>("UsingText").Text = "Number of views with this template assigned:  " + ShtmVt.ViewsUsing(doc, TemplateId);
            rows = ShtmVt.TemplateRows(doc, template);
            edits = rows.ToDictionary(r => r.Id, r => r.Value, StringComparer.Ordinal);
            includes = rows.Where(r => r.Include != null).ToDictionary(r => r.Id, r => r.Include.Value, StringComparer.Ordinal);
            categories = new Dictionary<string, List<ShtmCatRow>>
            {
                { "model", ShtmVt.CategoryRows(doc, template, "Model") }, { "annotation", ShtmVt.CategoryRows(doc, template, "Annotation") },
            };
            catEdits = new Dictionary<string, Dictionary<long, Dictionary<string, bool>>>
            {
                { "model", new Dictionary<long, Dictionary<string, bool>>() }, { "annotation", new Dictionary<long, Dictionary<string, bool>>() },
            };
            filters = ShtmVt.FilterRows(doc, template);
            filterEdits = new Dictionary<long, Dictionary<string, bool>>();
            filterAdd = new List<long>();
            filterRemove = new HashSet<long>();
            ranges = ShtmVt.RangeRows(doc, template);
            rangeEdits = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            Build();
            ShowTab(tab);
        }

        private static Border RowShell(int index)
        {
            var shell = new Border { Padding = new Thickness(8, 3, 8, 3), BorderThickness = new Thickness(0, 0, 0, 1) };
            shell.SetResourceReference(Border.BorderBrushProperty, "GridLineBrush");
            if (index % 2 == 1) shell.SetResourceReference(Border.BackgroundProperty, "RowAltBg");
            return shell;
        }

        private static CheckBox Tick(bool on)
        {
            CheckBox tick = ShtmUi.CheckBoxOf(null, on);
            tick.HorizontalAlignment = HorizontalAlignment.Center;
            tick.VerticalAlignment = VerticalAlignment.Center;
            return tick;
        }

        private void Build()
        {
            var host = F<Panel>("RowsHost");
            host.Children.Clear();
            lines.Clear();
            for (int index = 0; index < rows.Count; index++)
            {
                ShtmTplRow row = rows[index];
                var line = new Grid();
                line.ColumnDefinitions.Add(ShtmUi.Column(null));
                line.ColumnDefinitions.Add(ShtmUi.Column(WValue));
                line.ColumnDefinitions.Add(ShtmUi.Column(WInclude));
                Border shell = RowShell(index);
                TextBlock caption = ShtmUi.TextBlockOf(row.Name, "Lbl.Body");
                caption.TextTrimming = TextTrimming.CharacterEllipsis;
                caption.ToolTip = row.Name;
                line.Children.Add(caption);
                FrameworkElement control = ValueControl(row);
                Grid.SetColumn(control, 1);
                line.Children.Add(control);
                CheckBox tick = null;
                if (row.Include != null)
                {
                    tick = Tick(row.Include.Value);
                    string id = row.Id;
                    tick.Checked += (s, e) => ShtmUi.Safe(() =>
                    {
                        includes[id] = true;
                        PaintApply();
                    });
                    tick.Unchecked += (s, e) => ShtmUi.Safe(() =>
                    {
                        includes[id] = false;
                        PaintApply();
                    });
                    Grid.SetColumn(tick, 2);
                    line.Children.Add(tick);
                }
                shell.Child = line;
                host.Children.Add(shell);
                lines[row.Id] = Tuple.Create(shell, caption, tick);
            }
        }

        private FrameworkElement ValueControl(ShtmTplRow row)
        {
            string id = row.Id;
            if (row.Kind == "tab")
            {
                Button button = ShtmUi.ButtonOf("Edit...", "Btn.Flat");
                button.Margin = new Thickness(0, 0, 8, 0);
                button.Height = 26;
                string target = row.Tab;
                button.Click += ShtmUi.Click(() => ShowTab(target));
                return button;
            }
            if (row.Editable && row.Choices != null && row.Choices.Count > 0)
            {
                var labels = row.Choices.Select(c => c.Value).ToList();
                ComboBox box = ShtmUi.Combo(labels, row.Value, 26);
                box.Margin = new Thickness(0, 0, 8, 0);
                box.SelectionChanged += (s, e) => ShtmUi.Safe(() =>
                {
                    int index = box.SelectedIndex;
                    if (index >= 0 && index < labels.Count) edits[id] = labels[index];
                    PaintApply();
                });
                return box;
            }
            if (row.Editable)
            {
                TextBox box = ShtmUi.TextBoxOf("", null, "Txt.Field");
                box.Text = row.Value;
                box.Height = 26;
                box.MinHeight = 0;
                box.Margin = new Thickness(0, 0, 8, 0);
                box.TextChanged += (s, e) => ShtmUi.Safe(() =>
                {
                    edits[id] = box.Text ?? "";
                    PaintApply();
                });
                return box;
            }
            TextBlock shown = ShtmUi.TextBlockOf(string.IsNullOrEmpty(row.Value) ? ShtmVt.RevitOnly : row.Value, "Lbl.Muted");
            shown.TextTrimming = TextTrimming.CharacterEllipsis;
            shown.ToolTip = "Revit edits this only in its own View Templates dialog - the Include tick still works here";
            return shown;
        }

        // ---- tabs ----

        private void ShowTab(string key)
        {
            tab = key;
            bool props = key == "props";
            F<UIElement>("PropsPane").Visibility = props ? Visibility.Visible : Visibility.Collapsed;
            F<UIElement>("ListPane").Visibility = props ? Visibility.Collapsed : Visibility.Visible;
            foreach (string button in new[] { "IncludeAllBtn", "IncludeNoneBtn" })
                F<UIElement>(button).Visibility = props ? Visibility.Visible : Visibility.Collapsed;
            foreach (string[] pair in TabButtons)
                F<Control>(pair[1]).SetResourceReference(Control.ForegroundProperty, pair[0] == key ? "OrangeBrush" : "MutedBrush");
            F<TextBox>("ParamSearch").Text = "";
            if (key == "model" || key == "annotation") BuildCategories(key);
            else if (key == "filters") BuildFilters();
            else if (key == "range") BuildRange();
            PaintApply();
        }

        private void ListHeader(IList<Tuple<string, double?>> columns)
        {
            var header = F<Grid>("ListHeader");
            header.ColumnDefinitions.Clear();
            header.Children.Clear();
            for (int index = 0; index < columns.Count; index++)
            {
                header.ColumnDefinitions.Add(ShtmUi.Column(columns[index].Item2));
                TextBlock caption = ShtmUi.TextBlockOf(columns[index].Item1, "Lbl.Section");
                if (index > 0) caption.HorizontalAlignment = HorizontalAlignment.Center;
                Grid.SetColumn(caption, index);
                header.Children.Add(caption);
            }
        }

        private Tuple<Border, Grid> ListLine(int index, IEnumerable<double?> widths)
        {
            var line = new Grid();
            foreach (double? width in widths) line.ColumnDefinitions.Add(ShtmUi.Column(width));
            Border shell = RowShell(index);
            shell.Child = line;
            return Tuple.Create(shell, line);
        }

        private RoutedEventHandler Flag(Dictionary<long, Dictionary<string, bool>> target, long key, string field, bool on)
        {
            return (s, e) => ShtmUi.Safe(() =>
            {
                Dictionary<string, bool> entry;
                if (!target.TryGetValue(key, out entry)) target[key] = entry = new Dictionary<string, bool>(StringComparer.Ordinal);
                entry[field] = on;
                PaintApply();
            });
        }

        private static bool Edited(Dictionary<long, Dictionary<string, bool>> target, long key, string field, bool fallback)
        {
            Dictionary<string, bool> entry;
            bool value;
            if (target.TryGetValue(key, out entry) && entry.TryGetValue(field, out value)) return value;
            return fallback;
        }

        private void BuildCategories(string key)
        {
            var tools = F<Panel>("ListTools");
            tools.Children.Clear();
            tools.Children.Add(ShtmUi.TextBlockOf("Each " + (key == "model" ? "model" : "annotation") +
                                                  " category the template can show or hide. Untick Visible to hide it; Halftone greys it out.", "Lbl.Muted"));
            var widths = new double?[] { null, 90.0, 90.0 };
            ListHeader(new[] { Tuple.Create("Category", (double?)null), Tuple.Create("Visible", (double?)90.0), Tuple.Create("Halftone", (double?)90.0) });
            var host = F<Panel>("ListHost");
            host.Children.Clear();
            listLines = new List<Tuple<Border, string>>();
            Dictionary<long, Dictionary<string, bool>> target = catEdits[key];
            for (int index = 0; index < categories[key].Count; index++)
            {
                ShtmCatRow row = categories[key][index];
                var parts = ListLine(index, widths);
                TextBlock caption = ShtmUi.TextBlockOf(row.Name, "Lbl.Body");
                caption.TextTrimming = TextTrimming.CharacterEllipsis;
                parts.Item2.Children.Add(caption);
                int column = 1;
                foreach (string field in new[] { "visible", "halftone" })
                {
                    CheckBox tick = Tick(Edited(target, row.Id, field, field == "visible" ? row.Visible : row.Halftone));
                    tick.Checked += Flag(target, row.Id, field, true);
                    tick.Unchecked += Flag(target, row.Id, field, false);
                    Grid.SetColumn(tick, column++);
                    parts.Item2.Children.Add(tick);
                }
                host.Children.Add(parts.Item1);
                listLines.Add(Tuple.Create(parts.Item1, row.Name));
            }
            if (categories[key].Count == 0) host.Children.Add(ShtmUi.TextBlockOf("   Revit lists none for this template.", "Lbl.Muted"));
        }

        private void BuildFilters()
        {
            var tools = F<Panel>("ListTools");
            tools.Children.Clear();
            var applied = new HashSet<long>(filters.Select(r => r.Id));
            foreach (long key in filterAdd) applied.Add(key);
            List<KeyValuePair<long, string>> available = ShtmVt.FiltersAvailable(doc, applied);
            var bar = new Grid();
            bar.ColumnDefinitions.Add(ShtmUi.Column(null));
            bar.ColumnDefinitions.Add(ShtmUi.Column("auto"));
            var picker = new ShtmValuePicker(available.Select(p => p.Value), "", null, "pick a filter to add", true);
            bar.Children.Add(picker.Root);
            Button add = ShtmUi.ButtonOf("Add filter", "Btn.Flat", new Thickness(8, 0, 0, 0));
            add.Click += ShtmUi.Click(() =>
            {
                var wanted = available.Where(p => p.Value == picker.Text).Select(p => p.Key).ToList();
                if (wanted.Count == 0) return;
                filterAdd.Add(wanted[0]);
                BuildFilters();
                PaintApply();
            });
            Grid.SetColumn(add, 1);
            bar.Children.Add(add);
            tools.Children.Add(bar);

            var widths = new double?[] { null, 80.0, 80.0, 80.0, 44.0 };
            ListHeader(new[]
            {
                Tuple.Create("Filter", (double?)null), Tuple.Create("Enabled", (double?)80.0), Tuple.Create("Visible", (double?)80.0),
                Tuple.Create("Halftone", (double?)80.0), Tuple.Create("", (double?)44.0),
            });
            var host = F<Panel>("ListHost");
            host.Children.Clear();
            listLines = new List<Tuple<Border, string>>();
            var names = available.ToDictionary(p => p.Key, p => p.Value);
            var shown = new List<ShtmFilterRow>(filters);
            foreach (long key in filterAdd)
            {
                string label;
                if (!names.TryGetValue(key, out label)) label = FilterName(key);
                shown.Add(new ShtmFilterRow { Id = key, Name = label, Adding = true });
            }
            for (int index = 0; index < shown.Count; index++)
            {
                ShtmFilterRow row = shown[index];
                var parts = ListLine(index, widths);
                bool removing = filterRemove.Contains(row.Id);
                TextBlock caption = ShtmUi.TextBlockOf(row.Name + (row.Adding ? "   (adding)" : "") + (removing ? "   (taking off)" : ""), "Lbl.Body");
                caption.TextTrimming = TextTrimming.CharacterEllipsis;
                if (row.Adding) caption.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
                else if (removing) caption.SetResourceReference(TextBlock.ForegroundProperty, "RedBrush");
                parts.Item2.Children.Add(caption);
                if (!row.Adding)
                {
                    int column = 1;
                    foreach (string field in new[] { "enabled", "visible", "halftone" })
                    {
                        bool fallback = field == "enabled" ? row.Enabled : field == "visible" ? row.Visible : row.Halftone;
                        CheckBox tick = Tick(Edited(filterEdits, row.Id, field, fallback));
                        tick.IsEnabled = !removing;
                        tick.Checked += Flag(filterEdits, row.Id, field, true);
                        tick.Unchecked += Flag(filterEdits, row.Id, field, false);
                        Grid.SetColumn(tick, column++);
                        parts.Item2.Children.Add(tick);
                    }
                }
                Button drop = ShtmUi.ButtonOf(removing || row.Adding ? "\u21BA" : "\u2715", "Btn.Flat");
                drop.ToolTip = removing ? "Keep it" : row.Adding ? "Don't add it" : "Take this filter off the template";
                long id = row.Id;
                bool adding = row.Adding;
                drop.Click += ShtmUi.Click(() =>
                {
                    if (adding) filterAdd.Remove(id);
                    else if (filterRemove.Contains(id)) filterRemove.Remove(id);
                    else filterRemove.Add(id);
                    BuildFilters();
                    PaintApply();
                });
                Grid.SetColumn(drop, 4);
                parts.Item2.Children.Add(drop);
                host.Children.Add(parts.Item1);
                listLines.Add(Tuple.Create(parts.Item1, row.Name));
            }
            if (shown.Count == 0) host.Children.Add(ShtmUi.TextBlockOf("   No filters on this template - add one above.", "Lbl.Muted"));
        }

        private string FilterName(long key)
        {
            Element element = doc.GetElement(ShtmModel.NewId(key));
            return element != null ? ShtmModel.ElementName(element) : ShtmModel.Text(key);
        }

        private void BuildRange()
        {
            var tools = F<Panel>("ListTools");
            tools.Children.Clear();
            var host = F<Panel>("ListHost");
            host.Children.Clear();
            listLines = new List<Tuple<Border, string>>();
            if (ranges == null || ranges.Count == 0)
            {
                ListHeader(new[] { Tuple.Create("View Range", (double?)null) });
                tools.Children.Add(ShtmUi.TextBlockOf("Only plan view templates have a view range.", "Lbl.Muted"));
                return;
            }
            tools.Children.Add(ShtmUi.TextBlockOf("Offsets in millimetres from the chosen level. Unlimited ignores its offset.", "Lbl.Muted"));
            var widths = new double?[] { 150.0, null, 150.0 };
            ListHeader(new[] { Tuple.Create("Plane", (double?)150.0), Tuple.Create("Level", (double?)null), Tuple.Create("Offset (mm)", (double?)150.0) });
            var labels = ShtmVt.RangeLevels.Select(p => p[1]).ToList();
            for (int index = 0; index < ranges.Count; index++)
            {
                ShtmRangeRow row = ranges[index];
                var parts = ListLine(index, widths);
                parts.Item2.Children.Add(ShtmUi.TextBlockOf(row.Label, "Lbl.Body"));
                Dictionary<string, string> edit;
                if (!rangeEdits.TryGetValue(row.Plane, out edit)) edit = new Dictionary<string, string>(StringComparer.Ordinal);
                var choices = new List<string>(labels);
                if (!choices.Contains(row.LevelLabel)) choices.Add(row.LevelLabel);
                string level;
                string current = edit.TryGetValue("level", out level) ? ShtmVt.RangeLabel(level) ?? row.LevelLabel : row.LevelLabel;
                ComboBox box = ShtmUi.Combo(choices, current, 26);
                box.Margin = new Thickness(0, 0, 8, 0);
                ShtmRangeRow held = row;
                box.SelectionChanged += (s, e) => ShtmUi.Safe(() =>
                {
                    int picked = box.SelectedIndex;
                    if (picked >= 0 && picked < choices.Count)
                    {
                        string label = choices[picked];
                        string key = ShtmVt.RangeLevels.Where(p => p[1] == label).Select(p => p[0]).FirstOrDefault() ?? held.Level;
                        RangeEdit(held.Plane)["level"] = key;
                    }
                    PaintApply();
                });
                Grid.SetColumn(box, 1);
                parts.Item2.Children.Add(box);
                TextBox offset = ShtmUi.TextBoxOf("0", null, "Txt.Field");
                string typed;
                offset.Text = edit.TryGetValue("offset", out typed) ? typed : row.OffsetText;
                offset.Height = 26;
                offset.MinHeight = 0;
                offset.TextChanged += (s, e) => ShtmUi.Safe(() =>
                {
                    RangeEdit(held.Plane)["offset"] = offset.Text ?? "";
                    PaintApply();
                });
                Grid.SetColumn(offset, 2);
                parts.Item2.Children.Add(offset);
                host.Children.Add(parts.Item1);
                listLines.Add(Tuple.Create(parts.Item1, row.Label));
            }
        }

        private Dictionary<string, string> RangeEdit(string plane)
        {
            Dictionary<string, string> edit;
            if (!rangeEdits.TryGetValue(plane, out edit)) rangeEdits[plane] = edit = new Dictionary<string, string>(StringComparer.Ordinal);
            return edit;
        }

        private void IncludeAll(bool on)
        {
            foreach (var pair in lines)
                if (pair.Value.Item3 != null) pair.Value.Item3.IsChecked = on;
        }

        private void Filter()
        {
            string[] words = (F<TextBox>("ParamSearch").Text ?? "").Trim().ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            Func<string, Visibility> shown = text => words.All(w => text.ToLowerInvariant().Contains(w)) ? Visibility.Visible : Visibility.Collapsed;
            if (tab == "props")
            {
                foreach (ShtmTplRow row in rows) lines[row.Id].Item1.Visibility = shown(row.Name + " " + row.Value);
            }
            else
            {
                foreach (var line in listLines) line.Item1.Visibility = shown(line.Item2);
            }
        }

        private static Dictionary<long, Dictionary<string, bool>> FlagChanges<T>(IEnumerable<T> rows, Func<T, long> id, Func<T, string, bool> read,
                                                                                Dictionary<long, Dictionary<string, bool>> target, string[] fields)
        {
            var output = new Dictionary<long, Dictionary<string, bool>>();
            var byId = new Dictionary<long, T>();
            foreach (T row in rows) byId[id(row)] = row;
            foreach (var pair in target)
            {
                T row;
                if (!byId.TryGetValue(pair.Key, out row)) continue;
                var changed = new Dictionary<string, bool>(StringComparer.Ordinal);
                foreach (string field in fields)
                {
                    bool value;
                    if (pair.Value.TryGetValue(field, out value) && value != read(row, field)) changed[field] = value;
                }
                if (changed.Count > 0) output[pair.Key] = changed;
            }
            return output;
        }

        public ShtmTplChanges Changes()
        {
            var changes = new ShtmTplChanges();
            ShtmVt.TemplateChanges(changes, rows, edits, includes, name, F<TextBox>("TemplateName").Text);
            foreach (string key in new[] { "model", "annotation" })
                foreach (var pair in FlagChanges(categories[key], r => r.Id, (r, f) => f == "visible" ? r.Visible : r.Halftone, catEdits[key],
                                                 new[] { "visible", "halftone" }))
                    changes.Categories[pair.Key] = pair.Value;
            var settable = filterEdits.Where(p => !filterRemove.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            changes.FilterSet = FlagChanges(filters, r => r.Id, (r, f) => f == "enabled" ? r.Enabled : f == "visible" ? r.Visible : r.Halftone, settable,
                                            new[] { "enabled", "visible", "halftone" });
            changes.FilterAdd = new List<long>(filterAdd);
            changes.FilterRemove = filterRemove.OrderBy(k => k).ToList();
            // shtm_core.range_changes
            foreach (var pair in rangeEdits)
            {
                ShtmRangeRow row = (ranges ?? new List<ShtmRangeRow>()).FirstOrDefault(r => r.Plane == pair.Key);
                if (row == null) continue;
                string level = null;
                double? offset = null;
                string held;
                if (pair.Value.TryGetValue("level", out held) && !string.IsNullOrEmpty(held) && held != row.Level) level = held;
                if (pair.Value.TryGetValue("offset", out held) && (held ?? "").Trim() != row.OffsetText)
                {
                    double? feet = ShtmCore.ParseMm(held);
                    if (feet == null) changes.RangeBad.Add(pair.Key);
                    else offset = feet;
                }
                if (level != null || offset != null) changes.Range[pair.Key] = new KeyValuePair<string, double?>(level, offset);
            }
            return changes;
        }

        private void PaintApply()
        {
            ShtmTplChanges changes = Changes();
            int count = changes.Count();
            bool bad = changes.RangeBad.Count > 0;
            var button = F<Button>("ApplyBtn");
            button.IsEnabled = count > 0 && !busy && !bad;
            ShtmUi.Styled(button, count > 0 && !bad ? "Btn.Green" : "Btn.Flat");
            button.Content = count > 0 ? "Apply " + ShtmCore.Plural(count, "change") : "Apply";
            var status = F<TextBlock>("StatusText");
            if (bad)
            {
                status.Text = "View Range: an offset is not a number of millimetres";
                rangeWarned = true;
            }
            else if (rangeWarned)
            {
                status.Text = "Changed rows show orange; nothing is written until Apply.";
                rangeWarned = false;
            }
            foreach (var pair in lines)
            {
                TextBlock caption = pair.Value.Item2;
                string reason;
                if (refused.TryGetValue(pair.Key, out reason))
                {
                    caption.SetResourceReference(TextBlock.ForegroundProperty, "RedBrush");
                    caption.ToolTip = reason;
                }
                else if (changes.Values.ContainsKey(pair.Key) || changes.Include.ContainsKey(pair.Key))
                {
                    caption.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
                }
                else
                {
                    caption.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
                }
            }
        }

        private void Apply()
        {
            ShtmTplChanges changes = Changes();
            if (changes.Count() == 0 || changes.RangeBad.Count > 0) return;
            busy = true;
            F<Button>("ApplyBtn").IsEnabled = false;
            F<TextBlock>("StatusText").Text = "writing to the template...";
            var job = new ShtmTplJob { Action = "edit", Id = TemplateId, Changes = changes, Rows = rows, Doc = doc, Done = Done };
            if (!runJob(job))
            {
                busy = false;
                F<TextBlock>("StatusText").Text = "Revit would not take the request - nothing was written";
                PaintApply();
                return;
            }
            // Revit runs the job when it next goes idle; after 30 s the window stops waiting so it is never stuck busy
            watchdog = ShtmUi.Debounce(30000, () =>
            {
                if (!busy) return;
                busy = false;
                F<TextBlock>("StatusText").Text = "Revit has not run the change yet - it will when it is idle; reopen the editor to see it";
                PaintApply();
            });
            watchdog.Start();
        }

        private void Done(ShtmTplReport report)
        {
            busy = false;
            try
            {
                if (watchdog != null) watchdog.Stop();
            }
            catch (Exception)
            {
            }
            refused = report.Refused ?? new Dictionary<string, string>(StringComparer.Ordinal);
            var problems = new List<string>(report.Problems);
            if (report.Ok) Read();
            if (refused.Count > 0)
                problems.Add(ShtmCore.Plural(refused.Count, "change") + " would not take: " + string.Join("; ", refused.Values.Take(3)));
            var status = F<TextBlock>("StatusText");
            status.Text = problems.Count > 0 ? string.Join("; ", problems) : "written to the template";
            status.SetResourceReference(TextBlock.ForegroundProperty, problems.Count > 0 ? "OrangeBrush" : "GreenBrush");
            PaintApply();
            if (saved != null)
            {
                try
                {
                    saved(TemplateId, report);
                }
                catch (Exception error)
                {
                    ShtmCore.Log("template editor: the saved callback failed: " + error);
                }
            }
        }

        public void Show()
        {
            ShtmUi.OwnTo(Window, owner);
            Window.Show();
        }
    }
}
