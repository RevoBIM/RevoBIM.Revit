using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.CircuitManager;

using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Clipboard = System.Windows.Clipboard;
using Control = System.Windows.Controls.Control;
using MenuItem = System.Windows.Controls.MenuItem;
using Panel = System.Windows.Controls.Panel;
using Visibility = System.Windows.Visibility;
using ContextMenu = System.Windows.Controls.ContextMenu;
using DataGrid = System.Windows.Controls.DataGrid;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;
using Popup = System.Windows.Controls.Primitives.Popup;
using TextBox = System.Windows.Controls.TextBox;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;

namespace RevoBIM.UI.CircuitManager
{
    /// <summary>
    /// Circuit Manager main window (cm_main.py). Every electrical circuit in the project in one Excel-style table:
    /// a keyword box and an Excel tick list on every column heading, parameter columns added from anything circuits
    /// carry, Path Mode from a dropdown on a whole selection, Path Offset typed or Ctrl+C / Ctrl+V, nothing written
    /// until Apply. Modeless: Revit stays usable, writes go through an ExternalEvent. Filter and sort decisions are
    /// held in hidden columns so nothing moves under the cursor; F5 catches the view up.
    /// </summary>
    internal sealed partial class CmWindow : ThemedWindow
    {
        private sealed class StateStyle
        {
            public string Value, Bg, Fg;
            public bool Bold;
        }

        private sealed class HeadInfo
        {
            public Border Border;
            public TextBlock Label;
            public Path Caret;
            public TextBox Box;
            public string Head;
        }

        private sealed class TickPopup
        {
            public Popup Popup;
            public TextBox Search;
            public ListBox List;
            public TextBlock Count;
            public string Key;
            public List<KeyValuePair<string, CheckBox>> Items = new List<KeyValuePair<string, CheckBox>>();
        }

        private static readonly StateStyle[] StateStyles =
        {
            new StateStyle { Value = "staged", Bg = "StagedBg", Fg = "StagedText", Bold = false },
            new StateStyle { Value = "bad", Bg = "BadBg", Fg = "BadText", Bold = true },
            new StateStyle { Value = "copy", Bg = "CopyBg", Fg = null, Bold = false },
            new StateStyle { Value = "ro", Bg = "ReadOnlyBg", Fg = null, Bold = false },
            new StateStyle { Value = "over", Bg = "BadBg", Fg = "BadText", Bold = true },   // Elements over the limit
        };

        private const string Caret = "M 0,0 L 8,0 L 4,5 Z";
        /// <summary>An Elements count above this is shown red and bold.</summary>
        private const int ElementLimit = 20;
        private const string NoTint = "Transparent";

        /// <summary>A panel's heading in Group by panel: collapsed until clicked, the house colours.</summary>
        private const string GroupItemXaml =
            "<Style xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" TargetType=\"GroupItem\">" +
            "<Setter Property=\"Template\"><Setter.Value><ControlTemplate TargetType=\"GroupItem\"><StackPanel>" +
            "<ToggleButton x:Name=\"tog\" IsChecked=\"False\" Focusable=\"False\" Cursor=\"Hand\" ToolTip=\"Click to open or close this panel\">" +
            "<ToggleButton.Template><ControlTemplate TargetType=\"ToggleButton\">" +
            "<Border x:Name=\"bd\" Background=\"{DynamicResource HeadingBg}\" BorderBrush=\"{DynamicResource Edge}\" BorderThickness=\"0,0,0,1\" Padding=\"8,5\">" +
            "<StackPanel Orientation=\"Horizontal\">" +
            "<Path x:Name=\"arrow\" Data=\"M 0,0 L 5,4 L 0,8 Z\" Fill=\"{DynamicResource Orange}\" VerticalAlignment=\"Center\" Margin=\"0,0,9,0\" Width=\"9\" Height=\"9\"/>" +
            "<ContentPresenter VerticalAlignment=\"Center\"/></StackPanel></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property=\"IsChecked\" Value=\"True\"><Setter TargetName=\"arrow\" Property=\"Data\" Value=\"M 0,1 L 8,1 L 4,6 Z\"/></Trigger>" +
            "<Trigger Property=\"IsMouseOver\" Value=\"True\"><Setter TargetName=\"bd\" Property=\"Background\" Value=\"{DynamicResource HoverBg}\"/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate></ToggleButton.Template>" +
            "<StackPanel Orientation=\"Horizontal\">" +
            "<TextBlock Text=\"{Binding Name}\" FontWeight=\"SemiBold\" Foreground=\"{DynamicResource Text}\"/>" +
            "<TextBlock Text=\"{Binding ItemCount, StringFormat='      {0} shown'}\" Foreground=\"{DynamicResource Muted}\"/>" +
            "</StackPanel></ToggleButton>" +
            "<ItemsPresenter x:Name=\"items\" Visibility=\"Collapsed\"/>" +
            "</StackPanel><ControlTemplate.Triggers>" +
            "<Trigger SourceName=\"tog\" Property=\"IsChecked\" Value=\"True\"><Setter TargetName=\"items\" Property=\"Visibility\" Value=\"Visible\"/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>";

        /// <summary>Puts the panel groups in panel level, then panel name order, whatever order their rows arrive in.</summary>
        private sealed class GroupOrder : System.Collections.IComparer
        {
            private readonly Dictionary<string, int> rank;

            public GroupOrder(Dictionary<string, int> rank)
            {
                this.rank = rank;
            }

            private int Rank(object o)
            {
                var g = o as CollectionViewGroup;
                string name = g != null ? g.Name as string : o as string;
                int r;
                return name != null && rank.TryGetValue(name, out r) ? r : int.MaxValue;
            }

            public int Compare(object a, object b)
            {
                return Rank(a).CompareTo(Rank(b));
            }
        }

        private readonly UIApplication uiapp;
        private readonly Document doc;
        private readonly CmRunner runner;
        private readonly CmStage stage = new CmStage();
        private List<CircuitRow> rows = new List<CircuitRow>();
        private Dictionary<long, int> byEid = new Dictionary<long, int>();
        private List<DataRow> dtRows = new List<DataRow>();
        private List<string> cols = new List<string>();
        private readonly Dictionary<string, string> colName = new Dictionary<string, string>();
        private readonly Dictionary<string, string> keyOfName = new Dictionary<string, string>();
        private readonly Dictionary<string, HeadInfo> heads = new Dictionary<string, HeadInfo>();
        private readonly Dictionary<string, string> textFilters = new Dictionary<string, string>();
        private readonly Dictionary<string, HashSet<string>> tickFilters = new Dictionary<string, HashSet<string>>();
        private readonly Dictionary<Tuple<long, string>, string> bad = new Dictionary<Tuple<long, string>, string>();
        private HashSet<Tuple<long, string>> copyMarks = new HashSet<Tuple<long, string>>();
        private HashSet<int> selected = new HashSet<int>();
        private HashSet<int> hlRows = new HashSet<int>();
        private string sortKey;
        private bool sortDesc;
        private bool editing;
        private bool selPending;
        private DataView view;
        private readonly List<ContextMenu> dressed = new List<ContextMenu>();
        private List<string> paramKeys;
        private readonly DataGrid dg;
        private readonly TextBlock status;
        private readonly DispatcherTimer filterTimer;
        private readonly DispatcherTimer watchdog;
        private readonly TickPopup tick;
        private bool grouped;
        private Dictionary<string, int> groupRank = new Dictionary<string, int>();
        private List<int> rowRank = new List<int>();
        /// <summary>{view id: {element id: its overrides before Colourise}} - what Clear colours puts back.</summary>
        private readonly Dictionary<long, Dictionary<long, OverrideGraphicSettings>> colourMemory =
            new Dictionary<long, Dictionary<long, OverrideGraphicSettings>>();
        private Dictionary<long, string> tints = new Dictionary<long, string>();
        /// <summary>The views Isolate in view isolated circuits in - what Reset all takes the temporary isolate off.</summary>
        private readonly HashSet<long> isolatedViews = new HashSet<long>();

        public CmWindow(UIApplication uiapp) : base(CmUi.Config, "CircuitManager.xaml")
        {
            this.uiapp = uiapp;
            doc = uiapp.ActiveUIDocument.Document;
            runner = new CmRunner(CmSettings.Log);
            sortKey = CmSettings.Get("sort_key");
            if (string.IsNullOrEmpty(sortKey)) sortKey = "panel";
            sortDesc = CmSettings.Get("sort_desc") == "1";
            paramKeys = CmLogic.SplitColumns(CmSettings.Get("columns")).Select(n => CmRevit.ParamPrefix + n).ToList();

            dg = Find<DataGrid>("dg");
            status = Find<TextBlock>("status_text");
            filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            filterTimer.Tick += (s, a) =>
            {
                filterTimer.Stop();
                ApplyView();
            };
            watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            watchdog.Tick += OnWatchdog;
            tick = BuildTickPopup();

            Find<Button>("add_col_btn").Click += OnAddColumns;
            Find<Button>("reset_btn").Click += (s, a) => ResetFilters();
            Find<Button>("refresh_btn").Click += (s, a) => Reload();
            Find<Button>("apply_btn").Click += (s, a) => Apply();
            Find<Button>("undo_btn").Click += (s, a) => Undo();
            Find<Button>("clear_btn").Click += (s, a) => ClearStaged();
            Find<Button>("group_btn").Click += Wrap(ToggleGroup);
            Find<Button>("isolate_btn").Click += Wrap(IsolateInView);
            Find<Button>("schedule_btn").Click += Wrap(OpenPanelSchedules);
            Find<Button>("colour_btn").Click += Wrap(Colourise);
            Find<Button>("clear_colour_btn").Click += Wrap(ClearColours);
            Find<Button>("reset_all_btn").Click += Wrap(ResetAll);
            Find<Button>("excel_export_btn").Click += Wrap(ExportToExcel);
            Find<Button>("excel_import_btn").Click += Wrap(ImportFromExcel);
            grouped = CmSettings.Get("group_panel") == "1";
            try
            {
                dg.GroupStyle.Add(new GroupStyle { ContainerStyle = (Style)XamlReader.Parse(GroupItemXaml) });
            }
            catch (Exception ex)
            {
                CmSettings.Log("group style: " + ex);
            }
            var dbg = Find<CheckBox>("debug_chk");
            dbg.IsChecked = CmSettings.Get("debug") == "1";
            dbg.Checked += (s, a) => CmSettings.Set("debug", "1");
            dbg.Unchecked += (s, a) => CmSettings.Set("debug", "0");

            dg.Sorting += OnSorting;
            dg.SelectedCellsChanged += OnSelectionChanged;
            dg.PreviewMouseLeftButtonDown += OnGridMouseDown;
            dg.PreviewKeyDown += OnGridKey;
            dg.BeginningEdit += OnBeginningEdit;
            dg.CellEditEnding += OnCellEditEnding;
            Win.Closing += OnClosing;

            ReadModel();
            BuildTable(null);
        }

        // ================================================================== reading
        private void ReadModel()
        {
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                rows = CmRevit.ReadRows(doc, paramKeys);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            byEid = new Dictionary<long, int>();
            for (int i = 0; i < rows.Count; i++) byEid[rows[i].Eid] = i;
            var gone = stage.Edits.Keys.Where(k => !byEid.ContainsKey(k.Item1)).ToList();
            stage.Clear(gone);
            foreach (var k in bad.Keys.ToList())
                if (!byEid.ContainsKey(k.Item1)) bad.Remove(k);
            CmSettings.Log("read " + rows.Count + " circuits, " + paramKeys.Count + " parameter columns");
        }

        private void Reload()
        {
            var keep = new HashSet<long>(selected.Where(i => i < rows.Count).Select(i => rows[i].Eid));
            ReadModel();
            BuildTable(keep);
            SetStatus("Read " + rows.Count + " circuits from the model. Staged changes kept.");
        }

        // ================================================================== columns and table
        private List<KeyValuePair<string, string>> ColumnDefs()
        {
            var output = new List<KeyValuePair<string, string>>();
            foreach (FixedColumn f in CmRevit.Fixed) output.Add(new KeyValuePair<string, string>(f.Key, f.Heading));
            foreach (string key in paramKeys)
                output.Add(new KeyValuePair<string, string>(key, key.Substring(CmRevit.ParamPrefix.Length)));
            return output;
        }

        private string Display(int i, string key)
        {
            CircuitRow row = rows[i];
            string staged = stage.Get(row.Eid, key);
            return staged ?? row.V(key);
        }

        private string CellState(int i, string key)
        {
            CircuitRow row = rows[i];
            var k = Tuple.Create(row.Eid, key);
            if (stage.Has(row.Eid, key)) return "staged";
            if (bad.ContainsKey(k)) return "bad";
            if (copyMarks.Contains(k)) return "copy";
            if (ColEditable(key) && !row.CanEdit(key)) return "ro";
            int count;
            if (key == "nelem" && int.TryParse(row.V(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out count) && count > ElementLimit)
                return "over";
            return "";
        }

        /// <summary>The heading a circuit falls under in Group by panel: its panel and the level the panel is on.</summary>
        private static string GroupText(CircuitRow row)
        {
            string panel = row.V("panel");
            return (panel.Length > 0 ? panel : "(no panel)") + "   |   " + (row.PanelLevel.Length > 0 ? row.PanelLevel : "no level");
        }

        /// <summary>Ranks the panel groups: the panel's level (lowest first, no level last), then the panel name.</summary>
        private void RankGroups()
        {
            var first = new Dictionary<string, CircuitRow>();
            foreach (CircuitRow row in rows)
            {
                string text = GroupText(row);
                if (!first.ContainsKey(text)) first[text] = row;
            }
            List<string> ordered = first.Keys.ToList();
            ordered.Sort((a, b) =>
            {
                int c = first[a].PanelElev.CompareTo(first[b].PanelElev);
                if (c != 0) return c;
                c = CmLogic.NaturalCompare(first[a].V("panel"), first[b].V("panel"));
                return c != 0 ? c : string.CompareOrdinal(a, b);
            });
            groupRank = new Dictionary<string, int>();
            for (int i = 0; i < ordered.Count; i++) groupRank[ordered[i]] = i;
            rowRank = rows.Select(r => groupRank[GroupText(r)]).ToList();
        }

        private string Tint(int i)
        {
            string hex;
            return tints.TryGetValue(rows[i].Eid, out hex) ? hex : NoTint;
        }

        private bool ColEditable(string key)
        {
            return rows.Any(r => r.CanEdit(key));
        }

        private void BuildTable(HashSet<long> reselect)
        {
            List<KeyValuePair<string, string>> defs = ColumnDefs();
            cols = defs.Select(d => d.Key).ToList();
            colName.Clear();
            keyOfName.Clear();
            var dt = new DataTable("circuits");
            foreach (string c in new[] { "ridx", "vis", "gkey", "hl", "grp", "tint" }) dt.Columns.Add(c, typeof(string));
            RankGroups();
            for (int i = 0; i < defs.Count; i++)
            {
                string name = "f" + i;
                colName[defs[i].Key] = name;
                keyOfName[name] = defs[i].Key;
                dt.Columns.Add(name, typeof(string));
                dt.Columns.Add(name + "_s", typeof(string));
            }
            dt.BeginLoadData();
            dtRows = new List<DataRow>();
            for (int i = 0; i < rows.Count; i++)
            {
                var values = new List<object> { i.ToString(CultureInfo.InvariantCulture), "1", "", "0", GroupText(rows[i]), Tint(i) };
                foreach (string key in cols)
                {
                    values.Add(Display(i, key));
                    values.Add(CellState(i, key));
                }
                dtRows.Add(dt.Rows.Add(values.ToArray()));
            }
            dt.EndLoadData();
            dg.ItemsSource = null;
            dg.Columns.Clear();
            heads.Clear();
            dressed.Clear();
            foreach (var d in defs) dg.Columns.Add(MakeColumn(d.Key, d.Value));
            view = dt.DefaultView;
            ApplyView();
            view.RowFilter = "[vis] = '1'";
            view.Sort = "[gkey] ASC";
            dg.ItemsSource = view;
            ApplyGrouping();
            selected = new HashSet<int>();
            hlRows = new HashSet<int>();
            if (reselect != null && reselect.Count > 0) Reselect(reselect);
            RefreshCounts();
        }

        private void Reselect(HashSet<long> eids)
        {
            try
            {
                foreach (DataRowView item in view)
                {
                    int i = int.Parse((string)item.Row["ridx"], CultureInfo.InvariantCulture);
                    if (!eids.Contains(rows[i].Eid)) continue;
                    foreach (DataGridColumn col in dg.Columns) dg.SelectedCells.Add(new DataGridCellInfo(item, col));
                }
            }
            catch (Exception)
            {
                CmSettings.Log("reselect failed");
            }
        }

        private DataGridColumn MakeColumn(string key, string head)
        {
            string name = colName[key];
            bool editable = ColEditable(key);
            DataGridColumn col;
            if (key == "pm")
            {
                var tcol = new DataGridTemplateColumn();
                tcol.CellTemplate = (DataTemplate)XamlReader.Parse(
                    "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><DockPanel Background=\"Transparent\">" +
                    "<Path DockPanel.Dock=\"Right\" Data=\"" + Caret + "\" Margin=\"6,0,2,0\" VerticalAlignment=\"Center\" Fill=\"{DynamicResource Muted}\"/>" +
                    "<TextBlock Text=\"{Binding " + name + "}\" VerticalAlignment=\"Center\" TextTrimming=\"CharacterEllipsis\"/></DockPanel></DataTemplate>");
                tcol.SortMemberPath = name;
                tcol.IsReadOnly = true;
                col = tcol;
            }
            else if (key == "num")
            {
                // the circuit number carries the swatch of the colour Colourise gave the circuit
                var tcol = new DataGridTemplateColumn();
                tcol.CellTemplate = (DataTemplate)XamlReader.Parse(NumberCellXaml(name));
                tcol.SortMemberPath = name;
                tcol.IsReadOnly = true;
                col = tcol;
            }
            else
            {
                var tcol = new DataGridTextColumn();
                // NOT OneWay: DataGridBoundColumn coerces IsReadOnly to true for a OneWay binding, silently. TwoWay + Explicit
                // is editable but never pushes the typed text into the table: CellEditEnding stages it, validated.
                tcol.Binding = new Binding(name) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit };
                tcol.SortMemberPath = name;
                tcol.IsReadOnly = !editable;
                if (editable) tcol.EditingElementStyle = (Style)Win.FindResource("CmEditBox");
                col = tcol;
            }
            col.CanUserSort = true;
            col.MinWidth = key == "pm" || key == "po" || key == "load" ? 120 : 90;
            col.Width = new DataGridLength(key == "load" || key == "pm" ? 1.4 : 1.0, DataGridLengthUnitType.Star);
            col.CellStyle = CellStyle(name, editable);
            col.Header = MakeHeader(key, head, editable);
            return col;
        }

        /// <summary>The Circuit Number cell: a colour swatch (hidden until Colourise gives the circuit one) and the number.</summary>
        private static string NumberCellXaml(string name)
        {
            return "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><DockPanel Background=\"Transparent\">" +
                   "<Border DockPanel.Dock=\"Left\" Width=\"11\" Height=\"11\" CornerRadius=\"2\" Margin=\"0,0,6,0\" VerticalAlignment=\"Center\" " +
                   "Background=\"{Binding tint}\" ToolTip=\"The colour this circuit has in the view\"><Border.Style><Style TargetType=\"Border\"><Style.Triggers>" +
                   "<DataTrigger Binding=\"{Binding tint}\" Value=\"" + NoTint + "\"><Setter Property=\"Visibility\" Value=\"Collapsed\"/></DataTrigger>" +
                   "</Style.Triggers></Style></Border.Style></Border>" +
                   "<TextBlock Text=\"{Binding " + name + "}\" VerticalAlignment=\"Center\" TextTrimming=\"CharacterEllipsis\"/></DockPanel></DataTemplate>";
        }

        private Style CellStyle(string name, bool editable)
        {
            var style = new Style(typeof(DataGridCell), (Style)Win.FindResource("CmCell"));
            if (!editable) style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Muted")));
            foreach (StateStyle ss in StateStyles)
            {
                var trig = new DataTrigger { Binding = new Binding(name + "_s"), Value = ss.Value };
                trig.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(ss.Bg)));
                if (ss.Fg != null) trig.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(ss.Fg)));
                if (ss.Bold) trig.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Bold));
                style.Triggers.Add(trig);
            }
            return style;
        }

        private object MakeHeader(string key, string head, bool editable)
        {
            var outer = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(2),
                Background = Brushes.Transparent,
            };
            var stack = new StackPanel();
            var top = new DockPanel();
            var caret = new Button { Width = 20, Height = 18, ToolTip = "Pick values to show" };
            caret.SetResourceReference(FrameworkElement.StyleProperty, "ChromeBtn");
            var glyph = new Path { Data = Geometry.Parse(Caret) };
            glyph.SetResourceReference(Shape.FillProperty, "Muted");
            caret.Content = glyph;
            DockPanel.SetDock(caret, Dock.Right);
            caret.Click += (s, a) =>
            {
                try
                {
                    OpenTickList(key, (FrameworkElement)s);
                }
                catch (Exception ex)
                {
                    CmSettings.Log(ex.ToString());
                }
            };
            top.Children.Add(caret);
            var label = new TextBlock
            {
                Text = head,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = head + (editable ? " - editable" : " - read only"),
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, editable ? "Blue" : "Text");
            top.Children.Add(label);
            stack.Children.Add(top);
            string existing;
            textFilters.TryGetValue(key, out existing);
            var box = new TextBox { Tag = "filter...", Height = 22, FontSize = 11, Margin = new Thickness(0, 3, 0, 0), Text = existing ?? "" };
            box.TextChanged += (s, a) =>
            {
                textFilters[key] = ((TextBox)s).Text;
                filterTimer.Stop();
                filterTimer.Start();
            };
            stack.Children.Add(box);
            outer.Child = stack;
            var menu = new ContextMenu();
            AddMenu(menu, "Sort A to Z", () => SortBy(key, false));
            AddMenu(menu, "Sort Z to A", () => SortBy(key, true));
            AddMenu(menu, "Clear this filter", () => ClearFilter(key));
            if (key.StartsWith(CmRevit.ParamPrefix, StringComparison.Ordinal))
            {
                menu.Items.Add(new Separator());
                AddMenu(menu, "Remove this column", () => RemoveColumn(key));
            }
            Dress(menu);
            dressed.Add(menu);
            outer.ContextMenu = menu;
            heads[key] = new HeadInfo { Border = outer, Label = label, Caret = glyph, Box = box, Head = head };
            PaintHead(key);
            return outer;
        }

        private void AddMenu(ContextMenu menu, string text, Action fn)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += Wrap(fn);
            menu.Items.Add(mi);
        }

        private RoutedEventHandler Wrap(Action fn)
        {
            return (s, a) =>
            {
                try
                {
                    fn();
                }
                catch (Exception ex)
                {
                    CmSettings.Log(ex.ToString());
                    SetStatus("That did not work - see the debug log.");
                }
            };
        }

        private void PaintHead(string key)
        {
            HeadInfo h;
            if (!heads.TryGetValue(key, out h)) return;
            bool sortedHere = key == sortKey;
            h.Border.SetResourceReference(Border.BorderBrushProperty, sortedHere ? "Orange" : "HeadingBg");
            string arrow = sortedHere ? (sortDesc ? "  ▼" : "  ▲") : "";
            h.Label.Text = h.Head + arrow;
            h.Caret.SetResourceReference(Shape.FillProperty, CmLogic.IsFiltered(key, textFilters, tickFilters) ? "Orange" : "Muted");
        }

        protected override void OnRepainted()
        {
            foreach (string key in heads.Keys.ToList()) PaintHead(key);
            foreach (ContextMenu menu in dressed.ToList())
            {
                try
                {
                    ApplyPalette(menu, Resolved);
                }
                catch (Exception)
                {
                }
            }
        }

        // ================================================================== filter, sort, F5
        private Dictionary<string, string> RowValues(int i)
        {
            var d = new Dictionary<string, string>();
            foreach (string k in cols) d[k] = Display(i, k);
            return d;
        }

        /// <summary>Takes the filter and sort decisions again (F5).</summary>
        private void ApplyView()
        {
            var values = Enumerable.Range(0, rows.Count).Select(RowValues).ToList();
            for (int i = 0; i < values.Count; i++)
                SetCell(dtRows[i], "vis", CmLogic.RowVisible(values[i], textFilters, tickFilters) ? "1" : "0");
            string key = cols.Contains(sortKey) ? sortKey : "panel";
            List<int> order = CmLogic.SortOrder(values, "num", false);
            if (key != "num")
            {
                // stable: circuit number stays the second level, so a panel reads 1, 2, 3 under its heading
                order = CmLogic.StableSort(order, (x, y) =>
                {
                    int c = CmLogic.NaturalCompare(values[x].ContainsKey(key) ? values[x][key] : "", values[y].ContainsKey(key) ? values[y][key] : "");
                    return sortDesc ? -c : c;
                });
            }
            else if (sortDesc) order.Reverse();
            // grouped: the panels lead (their level, then their name) and the chosen sort orders the circuits inside each
            if (grouped && rowRank.Count == rows.Count)
                order = CmLogic.StableSort(order, (x, y) => rowRank[x].CompareTo(rowRank[y]));
            for (int place = 0; place < order.Count; place++)
                SetCell(dtRows[order[place]], "gkey", place.ToString("D8", CultureInfo.InvariantCulture));
            foreach (string k in heads.Keys.ToList()) PaintHead(k);
            RefreshCounts();
        }

        private static bool SetCell(DataRow dr, string col, string value)
        {
            if ((dr[col] as string ?? "") == value) return false;
            dr[col] = value;
            return true;
        }

        private void ClearFilter(string key)
        {
            textFilters.Remove(key);
            tickFilters.Remove(key);
            HeadInfo h;
            if (heads.TryGetValue(key, out h)) h.Box.Text = "";
            ApplyView();
        }

        private void ResetFilters()
        {
            tickFilters.Clear();
            foreach (HeadInfo h in heads.Values.ToList()) h.Box.Text = "";
            textFilters.Clear();
            ApplyView();
            SetStatus("Filters cleared.");
        }

        private void SortBy(string key, bool desc)
        {
            sortKey = key;
            sortDesc = desc;
            CmSettings.Set("sort_key", key, false);
            CmSettings.Set("sort_desc", desc ? "1" : "0");
            ApplyView();
        }

        private void OnSorting(object sender, DataGridSortingEventArgs args)
        {
            args.Handled = true;
            string key;
            if (!keyOfName.TryGetValue(args.Column.SortMemberPath, out key)) return;
            bool desc = key == sortKey ? !sortDesc : false;
            SortBy(key, desc);
        }

        // ------------------------------------------------------------------ Excel tick list
        private TickPopup BuildTickPopup()
        {
            var pop = new Popup { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom };
            var border = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(8), Width = 280 };
            border.SetResourceReference(Border.BackgroundProperty, "FieldBg");
            border.SetResourceReference(Border.BorderBrushProperty, "Edge");
            var stackPanel = new StackPanel();
            var search = new TextBox { Tag = "Search values...", Height = 26 };
            stackPanel.Children.Add(search);
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            var bAll = new Button { Content = "Select all" };
            var bNone = new Button { Content = "Untick all", Margin = new Thickness(6, 0, 0, 0) };
            var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            count.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(bAll, Dock.Left);
            DockPanel.SetDock(bNone, Dock.Left);
            row.Children.Add(bAll);
            row.Children.Add(bNone);
            row.Children.Add(count);
            stackPanel.Children.Add(row);
            var lst = new ListBox { MaxHeight = 300, MinHeight = 80 };
            stackPanel.Children.Add(lst);
            var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var cancel = new Button { Content = "Cancel" };
            var ok = new Button { Content = "OK", Margin = new Thickness(6, 0, 0, 0) };
            ok.SetResourceReference(FrameworkElement.StyleProperty, "GreenBtn");
            foot.Children.Add(cancel);
            foot.Children.Add(ok);
            stackPanel.Children.Add(foot);
            border.Child = stackPanel;
            pop.Child = border;
            // in the window's tree so it inherits the theme and palette
            Find<Panel>("root_grid").Children.Add(pop);
            var t = new TickPopup { Popup = pop, Search = search, List = lst, Count = count };
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => TickSearch(t));
            bAll.Click += (s, a) => TickSet(t, true);
            bNone.Click += (s, a) => TickSet(t, false);
            cancel.Click += (s, a) => TickClose(t, false);
            ok.Click += (s, a) => TickClose(t, true);
            return t;
        }

        private void OpenTickList(string key, FrameworkElement anchor)
        {
            TickPopup t = tick;
            t.Key = key;
            List<string> values = CmLogic.ListValues(Enumerable.Range(0, rows.Count).Select(RowValues), key, textFilters, tickFilters);
            HashSet<string> allowed;
            tickFilters.TryGetValue(key, out allowed);
            t.List.Items.Clear();
            t.Items = new List<KeyValuePair<string, CheckBox>>();
            foreach (string v in values)
            {
                var cb = new CheckBox { Content = v.Length > 0 ? v : "(blank)", IsChecked = allowed == null || allowed.Contains(v) };
                cb.Checked += (s, a) => TickCount(t);
                cb.Unchecked += (s, a) => TickCount(t);
                t.List.Items.Add(cb);
                t.Items.Add(new KeyValuePair<string, CheckBox>(v, cb));
            }
            t.Search.Text = "";
            t.Popup.PlacementTarget = anchor;
            t.Popup.IsOpen = true;
            TickCount(t);
        }

        private static void TickSearch(TickPopup t)
        {
            string term = t.Search.Text;
            foreach (var i in t.Items) i.Value.Visibility = CmLogic.MatchesText(i.Key, term) ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void TickSet(TickPopup t, bool value)
        {
            foreach (var i in t.Items)
                if (i.Value.Visibility == Visibility.Visible) i.Value.IsChecked = value;
        }

        private static void TickCount(TickPopup t)
        {
            int n = t.Items.Count(i => i.Value.IsChecked == true);
            t.Count.Text = n + " / " + t.Items.Count;
        }

        private void TickClose(TickPopup t, bool accept)
        {
            t.Popup.IsOpen = false;
            if (!accept || t.Key == null) return;
            var ticked = new HashSet<string>(t.Items.Where(i => i.Value.IsChecked == true).Select(i => i.Key));
            if (ticked.Count == t.Items.Count) tickFilters.Remove(t.Key);
            else tickFilters[t.Key] = ticked;
            ApplyView();
        }

        // ================================================================== selection
        private void OnSelectionChanged(object sender, SelectedCellsChangedEventArgs args)
        {
            if (selPending) return;
            selPending = true;
            RevoChrome.Later(Win, AfterSelection);
        }

        private void AfterSelection()
        {
            selPending = false;
            var sel = new HashSet<int>();
            try
            {
                foreach (DataGridCellInfo info in dg.SelectedCells)
                {
                    try
                    {
                        sel.Add(int.Parse((string)((DataRowView)info.Item)["ridx"], CultureInfo.InvariantCulture));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            selected = sel;
            foreach (int i in hlRows.Where(x => !sel.Contains(x))) SetCell(dtRows[i], "hl", "0");
            foreach (int i in sel.Where(x => !hlRows.Contains(x))) SetCell(dtRows[i], "hl", "1");
            hlRows = sel;
            RefreshCounts();
        }

        private static DataGridCell CellUnder(DependencyObject source)
        {
            DependencyObject el = source;
            while (el != null && !(el is DataGridCell))
            {
                try
                {
                    el = el is Visual || el is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(el) : LogicalTreeHelper.GetParent(el);
                }
                catch (Exception)
                {
                    el = LogicalTreeHelper.GetParent(el);
                }
            }
            return el as DataGridCell;
        }

        /// <summary>Click a Path Mode on a selected circuit: the dropdown, for all of the selection. Handled, so the click does not drop the selection.</summary>
        private void OnGridMouseDown(object sender, MouseButtonEventArgs args)
        {
            try
            {
                if (RevoChrome.CtrlDown() || RevoChrome.ShiftDown() || args.ClickCount > 1) return;
                DataGridCell cell = CellUnder(args.OriginalSource as DependencyObject);
                if (cell == null || cell.Column == null) return;
                string key;
                if (!keyOfName.TryGetValue(cell.Column.SortMemberPath, out key) || key != "pm") return;
                int i = int.Parse((string)((DataRowView)cell.DataContext)["ridx"], CultureInfo.InvariantCulture);
                if (selected.Contains(i) && selected.Count > 1)
                {
                    args.Handled = true;
                    OpenModeMenu(selected.OrderBy(x => x).ToList(), cell);
                }
                else
                {
                    RevoChrome.Later(Win, () => OpenModeMenu(new List<int> { i }, cell));
                }
            }
            catch (Exception ex)
            {
                CmSettings.Log(ex.ToString());
            }
        }

        private void OpenModeMenu(List<int> targets, FrameworkElement anchor)
        {
            targets = targets.Where(i => rows[i].CanEdit("pm")).ToList();
            if (targets.Count == 0)
            {
                SetStatus("Path mode cannot be changed on that circuit.");
                return;
            }
            var menu = new ContextMenu();
            Dress(menu);   // transient: built per click
            var current = new HashSet<string>(targets.Select(i => CmLogic.ParsePathMode(Display(i, "pm")) ?? ""));
            int nCustom = targets.Count(i => rows[i].CustomOk);
            menu.Items.Add(new MenuItem
            {
                Header = "Set path mode on " + targets.Count + " circuit" + (targets.Count == 1 ? "" : "s"),
                IsEnabled = false,
            });
            menu.Items.Add(new Separator());
            foreach (PathModeInfo pm in CmLogic.PathModes)
            {
                string text = pm.Label;
                var mi = new MenuItem();
                if (pm.Name == "Custom")
                {
                    text = pm.Label + "  (" + nCustom + " of " + targets.Count + " have a custom path)";
                    mi.IsEnabled = nCustom > 0;
                }
                mi.Header = text;
                mi.IsChecked = current.Count == 1 && current.Contains(pm.Name);
                string modeName = pm.Name;
                List<int> t = targets.ToList();
                mi.Click += Wrap(() => StageMode(t, modeName));
                menu.Items.Add(mi);
            }
            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void StageMode(List<int> targets, string mode)
        {
            var custom = new Dictionary<int, bool>();
            foreach (int i in targets) custom[i] = rows[i].CustomOk;
            List<int> ok;
            List<KeyValuePair<int, string>> refused;
            CmLogic.ModeTargets(targets, mode, custom, out ok, out refused);
            string label = CmLogic.PathModeLabel(mode);
            int n = StageChanges(ok.Select(i => Tuple.Create(i, "pm", label)).ToList());
            string msg = "Path mode set to " + label + " on " + n + " circuit" + (n == 1 ? "" : "s") + ".";
            if (refused.Count > 0) msg += " " + refused.Count + " skipped: no custom path stored.";
            SetStatus(msg);
        }

        // ================================================================== staging
        /// <summary>changes: (row index, key, text already validated).</summary>
        private int StageChanges(List<Tuple<int, string, string>> changes)
        {
            if (changes.Count == 0) return 0;
            var batch = new List<Tuple<long, string, string>>();
            var originals = new Dictionary<Tuple<long, string>, string>();
            var kinds = new Dictionary<string, string>();
            foreach (var ch in changes)
            {
                CircuitRow row = rows[ch.Item1];
                batch.Add(Tuple.Create(row.Eid, ch.Item2, ch.Item3));
                originals[Tuple.Create(row.Eid, ch.Item2)] = row.V(ch.Item2);
                kinds[ch.Item2] = row.Kind(ch.Item2);
                bad.Remove(Tuple.Create(row.Eid, ch.Item2));
            }
            List<Tuple<long, string>> touched = stage.ApplyBatch(batch, originals, kinds);
            RepaintCells(touched);
            RefreshCounts();
            CmSettings.Log("staged " + touched.Count + " cell(s)");
            return changes.Count;
        }

        private string Validate(int i, string key, string text, out string error)
        {
            error = null;
            CircuitRow row = rows[i];
            if (!row.CanEdit(key))
            {
                error = row.Reason(key, "read only");
                return null;
            }
            string value = CmLogic.NormaliseInput(row.Kind(key), text, out error);
            if (error != null) return null;
            if (key == "pm" && CmLogic.ParsePathMode(value) == "Custom" && !row.CustomOk)
            {
                error = "no custom path stored";
                return null;
            }
            return value;
        }

        private void RepaintCells(IEnumerable<Tuple<long, string>> keys)
        {
            foreach (var k in keys)
            {
                int i;
                string name;
                if (!byEid.TryGetValue(k.Item1, out i) || !colName.TryGetValue(k.Item2, out name)) continue;
                DataRow dr = dtRows[i];
                SetCell(dr, name, Display(i, k.Item2));
                SetCell(dr, name + "_s", CellState(i, k.Item2));
            }
        }

        private void Undo()
        {
            List<Tuple<long, string>> touched = stage.UndoLast();
            if (touched.Count == 0)
            {
                SetStatus("Nothing to undo.");
                return;
            }
            RepaintCells(touched);
            RefreshCounts();
            SetStatus("Undid " + touched.Count + " staged cell" + (touched.Count == 1 ? "" : "s") + ".");
        }

        private void ClearStaged()
        {
            RepaintCells(stage.Clear());
            RefreshCounts();
            SetStatus("Staged changes cleared.");
        }

        // ------------------------------------------------------------------
        private void OnBeginningEdit(object sender, DataGridBeginningEditEventArgs args)
        {
            try
            {
                string key;
                keyOfName.TryGetValue(args.Column.SortMemberPath, out key);
                int i = int.Parse((string)((DataRowView)args.Row.Item)["ridx"], CultureInfo.InvariantCulture);
                if (key == null || !rows[i].CanEdit(key))
                {
                    args.Cancel = true;
                    SetStatus("That cell cannot be edited: " + rows[i].Reason(key ?? "", "read only") + ".");
                    return;
                }
                editing = true;
            }
            catch (Exception)
            {
                editing = false;
                args.Cancel = true;
            }
        }

        private void OnCellEditEnding(object sender, DataGridCellEditEndingEventArgs args)
        {
            editing = false;
            string key, text;
            int i;
            try
            {
                if (args.EditAction != DataGridEditAction.Commit) return;
                keyOfName.TryGetValue(args.Column.SortMemberPath, out key);
                i = int.Parse((string)((DataRowView)args.Row.Item)["ridx"], CultureInfo.InvariantCulture);
                text = ((TextBox)args.EditingElement).Text;
            }
            catch (Exception)
            {
                return;
            }
            RevoChrome.Later(Win, () =>
            {
                string err;
                string value = Validate(i, key, text, out err);
                if (err != null)
                {
                    RepaintCells(new[] { Tuple.Create(rows[i].Eid, key) });
                    SetStatus("Not staged - " + err + ": \"" + text + "\".");
                    return;
                }
                StageChanges(new List<Tuple<int, string, string>> { Tuple.Create(i, key, value) });
            });
        }

        // ================================================================== clipboard
        /// <summary>Visible rows in display order, and the visible columns by display index.</summary>
        private void Positions(out List<int> visibleRows, out Dictionary<int, string> colByDisplay)
        {
            visibleRows = new List<int>();
            foreach (DataRowView item in view) visibleRows.Add(int.Parse((string)item.Row["ridx"], CultureInfo.InvariantCulture));
            colByDisplay = new Dictionary<int, string>();
            foreach (DataGridColumn col in dg.Columns)
            {
                string key;
                if (keyOfName.TryGetValue(col.SortMemberPath, out key) && col.Visibility == Visibility.Visible) colByDisplay[col.DisplayIndex] = key;
            }
        }

        private List<Tuple<int, int>> SelectedCells(out List<int> visibleRows, out Dictionary<int, string> colByDisplay)
        {
            Positions(out visibleRows, out colByDisplay);
            var posOf = new Dictionary<int, int>();
            for (int p = 0; p < visibleRows.Count; p++) posOf[visibleRows[p]] = p;
            var output = new List<Tuple<int, int>>();
            foreach (DataGridCellInfo info in dg.SelectedCells)
            {
                int i, c;
                try
                {
                    i = int.Parse((string)((DataRowView)info.Item)["ridx"], CultureInfo.InvariantCulture);
                    c = info.Column.DisplayIndex;
                }
                catch (Exception)
                {
                    continue;
                }
                int p;
                if (posOf.TryGetValue(i, out p) && colByDisplay.ContainsKey(c)) output.Add(Tuple.Create(p, c));
            }
            return output;
        }

        private void Copy()
        {
            List<int> visibleRows;
            Dictionary<int, string> colByDisplay;
            List<Tuple<int, int>> cells = SelectedCells(out visibleRows, out colByDisplay);
            if (cells.Count == 0)
            {
                SetStatus("Select cells to copy.");
                return;
            }
            var old = copyMarks.ToList();
            copyMarks = new HashSet<Tuple<long, string>>();
            var blockCells = new List<Tuple<int, int, string>>();
            foreach (var pc in cells)
            {
                int i = visibleRows[pc.Item1];
                string key = colByDisplay[pc.Item2];
                blockCells.Add(Tuple.Create(pc.Item1, pc.Item2, Display(i, key)));
                copyMarks.Add(Tuple.Create(rows[i].Eid, key));
            }
            string text = CmLogic.ToClipboard(CmLogic.CopyBlock(blockCells));
            try
            {
                Clipboard.SetText(text);
            }
            catch (Exception)
            {
                SetStatus("The clipboard is busy - try again.");
                return;
            }
            RepaintCells(old.Concat(copyMarks));
            SetStatus("Copied " + cells.Count + " cell" + (cells.Count == 1 ? "" : "s") + ". Select the cells to change and press Ctrl+V.");
        }

        private void Paste()
        {
            string text;
            try
            {
                text = Clipboard.GetText();
            }
            catch (Exception)
            {
                text = "";
            }
            if (string.IsNullOrEmpty(text))
            {
                SetStatus("Nothing on the clipboard.");
                return;
            }
            List<int> visibleRows;
            Dictionary<int, string> colByDisplay;
            List<Tuple<int, int>> cells = SelectedCells(out visibleRows, out colByDisplay);
            if (cells.Count == 0)
            {
                SetStatus("Select the cells to paste into.");
                return;
            }
            List<string[]> clip = CmLogic.ParseClipboard(text);
            List<int> colPositions = colByDisplay.Keys.OrderBy(x => x).ToList();
            List<Tuple<int, int, string>> plan = CmLogic.PastePlan(clip, cells, Enumerable.Range(0, visibleRows.Count).ToList(), colPositions);
            var changes = new List<Tuple<int, string, string>>();
            var skipped = new List<string>();
            foreach (var item in plan)
            {
                int i = visibleRows[item.Item1];
                string key = colByDisplay[item.Item2];
                string err;
                string value = Validate(i, key, item.Item3, out err);
                if (err != null) skipped.Add(err);
                else changes.Add(Tuple.Create(i, key, value));
            }
            RepaintCells(copyMarks.ToList());
            copyMarks = new HashSet<Tuple<long, string>>();
            int n = StageChanges(changes);
            string msg = "Pasted into " + n + " cell" + (n == 1 ? "" : "s") + ".";
            if (skipped.Count > 0)
            {
                List<string> reasons = skipped.Distinct().OrderBy(x => x, StringComparer.Ordinal).Take(3).ToList();
                msg += " " + skipped.Count + " skipped (" + string.Join(", ", reasons) + ").";
            }
            SetStatus(msg);
        }

        private void ClearCopyMarks()
        {
            var old = copyMarks.ToList();
            copyMarks = new HashSet<Tuple<long, string>>();
            RepaintCells(old);
        }

        // ================================================================== keys
        private bool Typing()
        {
            return editing || Keyboard.FocusedElement is TextBox;
        }

        private void OnGridKey(object sender, KeyEventArgs args)
        {
            if (Typing()) return;   // the text box's own Ctrl+C / Ctrl+V
            bool ctrl = RevoChrome.CtrlDown();
            bool handled = true;
            if (ctrl && args.Key == Key.C) Copy();
            else if (ctrl && args.Key == Key.V) Paste();
            else if (ctrl && args.Key == Key.Z) Undo();
            else if (args.Key == Key.Escape && copyMarks.Count > 0) ClearCopyMarks();
            else handled = false;
            if (handled) args.Handled = true;
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key == Key.F5)
            {
                ApplyView();
                args.Handled = true;
            }
            else if (ctrl && key == Key.S)
            {
                Apply();
                args.Handled = true;
            }
        }

        // ================================================================== columns
        private void OnAddColumns(object sender, RoutedEventArgs args)
        {
            List<ParamInfo> parameters;
            try
            {
                parameters = CmRevit.AvailableParameters(CmRevit.CollectCircuits(doc));
            }
            catch (Exception ex)
            {
                CmSettings.Log(ex.ToString());
                SetStatus("Could not list the circuit parameters.");
                return;
            }
            List<string> shown = paramKeys.Select(k => k.Substring(CmRevit.ParamPrefix.Length)).ToList();
            List<string> picked = new CmParamPicker(this, parameters, shown).ShowPicker();
            if (picked == null) return;
            List<string> keep = shown.Where(n => picked.Contains(n)).ToList();
            List<string> added = parameters.Where(p => picked.Contains(p.Name) && !keep.Contains(p.Name)).Select(p => p.Name).ToList();
            List<string> all = keep.Concat(added).ToList();
            paramKeys = all.Select(n => CmRevit.ParamPrefix + n).ToList();
            CmSettings.Set("columns", CmLogic.JoinColumns(all));
            Reload();
        }

        private void RemoveColumn(string key)
        {
            if (!paramKeys.Contains(key)) return;
            paramKeys.Remove(key);
            textFilters.Remove(key);
            tickFilters.Remove(key);
            CmSettings.Set("columns", CmLogic.JoinColumns(paramKeys.Select(k => k.Substring(CmRevit.ParamPrefix.Length))));
            Reload();
        }

        // ================================================================== apply
        private void Apply()
        {
            if (runner.Busy)
            {
                SetStatus("Still writing the last change...");
                CmSettings.Log("apply ignored while busy");
                return;
            }
            Dictionary<long, List<KeyValuePair<string, string>>> changes = stage.ByElement();
            if (changes.Count == 0)
            {
                SetStatus("Nothing staged to apply.");
                return;
            }
            int n = stage.Count;
            var summary = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var entry in changes)
            {
                foreach (var kv in entry.Value)
                {
                    string k = ColLabel(kv.Key) + "  ->  " + kv.Value;
                    int c;
                    summary.TryGetValue(k, out c);
                    summary[k] = c + 1;
                }
            }
            List<string> lines = summary.Select(e => e.Key + "   (" + e.Value + " circuit" + (e.Value == 1 ? "" : "s") + ")").ToList();
            string body = string.Join("\n", lines.Take(40));
            if (lines.Count > 40) body += "\n... and " + (lines.Count - 40) + " more";
            string choice = CmDialogs.Ask(this,
                "Apply " + n + " change" + (n == 1 ? "" : "s") + " to " + changes.Count + " circuit" + (changes.Count == 1 ? "" : "s") + "?",
                body, new[] { "Cancel" }, new[] { "Apply", "GreenBtn" });
            if (choice != "Apply") return;
            SetBusy(true);
            SetStatus("Writing " + n + " change" + (n == 1 ? "" : "s") + "...");
            List<string> keys = paramKeys.ToList();
            Document targetDoc = doc;

            Func<UIApplication, object> job = app =>
            {
                // the document the window was opened on, not whichever is active
                if (!targetDoc.IsValidObject) throw new InvalidOperationException("The project this window was opened on has been closed.");
                Dictionary<Tuple<long, string>, string> results = CmRevit.ApplyChanges(targetDoc, changes, CmSettings.Log);
                var fresh = new Dictionary<long, CircuitRow>();
                var reader = new CmRevit.LevelReader(targetDoc);
                foreach (ElectricalSystem es in CmRevit.CollectCircuits(targetDoc))
                    if (changes.ContainsKey(es.Id.Value)) fresh[es.Id.Value] = CmRevit.ReadRow(es, keys, reader);
                return Tuple.Create(results, fresh);
            };
            Action<object, string> done = (result, error) => RevoChrome.Later(Win, () => AfterApply(result, error));
            if (!runner.Submit(job, done)) SetBusy(false);
        }

        private string ColLabel(string key)
        {
            HeadInfo h;
            return heads.TryGetValue(key, out h) ? h.Head : key;
        }

        private void AfterApply(object result, string error)
        {
            SetBusy(false);
            if (error != null)
            {
                CmSettings.Log(error);
                CmDialogs.Tell(this, "Nothing was written", error);
                return;
            }
            var pair = (Tuple<Dictionary<Tuple<long, string>, string>, Dictionary<long, CircuitRow>>)result;
            foreach (var entry in pair.Item2)
            {
                int i;
                if (byEid.TryGetValue(entry.Key, out i)) rows[i] = entry.Value;
            }
            var ok = new List<Tuple<long, string>>();
            var refused = new List<Tuple<long, string, string>>();
            foreach (var entry in pair.Item1)
            {
                if (entry.Value == null) ok.Add(entry.Key);
                else
                {
                    refused.Add(Tuple.Create(entry.Key.Item1, entry.Key.Item2, entry.Value));
                    bad[entry.Key] = entry.Value;
                }
            }
            stage.Clear(ok.Concat(refused.Select(r => Tuple.Create(r.Item1, r.Item2))));
            RepaintCells(pair.Item1.Keys.ToList());
            RefreshCounts();
            int changed = ok.Select(o => o.Item1).Distinct().Count();
            string msg = "Applied " + ok.Count + " change" + (ok.Count == 1 ? "" : "s") + " on " + changed + " circuit" + (changed == 1 ? "" : "s") + ".";
            if (refused.Count > 0) msg += " " + refused.Count + " refused - shown red.";
            SetStatus(msg);
            CmSettings.Log(msg);
            if (refused.Count > 0)
            {
                var lines = new List<string>();
                foreach (var r in refused.OrderBy(x => x.Item1).ThenBy(x => x.Item2, StringComparer.Ordinal))
                {
                    string name = r.Item1.ToString(CultureInfo.InvariantCulture);
                    int i;
                    if (byEid.TryGetValue(r.Item1, out i)) name = rows[i].V("panel") + " / " + rows[i].V("num");
                    lines.Add(name + "  " + ColLabel(r.Item2) + ": " + r.Item3);
                }
                CmDialogs.Tell(this, "Revit refused " + refused.Count + " change" + (refused.Count == 1 ? "" : "s"), string.Join("\n", lines.Take(60)));
            }
        }

        /// <summary>Body and buttons go deaf; the shrink button stays live.</summary>
        private void SetBusy(bool busy)
        {
            foreach (string name in new[] { "body", "toolbar", "footer" })
            {
                FrameworkElement el = Find(name);
                if (el != null) el.IsHitTestVisible = !busy;
            }
            Drawer.Busy = busy;
            if (busy) watchdog.Start();
            else watchdog.Stop();
        }

        private void OnWatchdog(object sender, EventArgs args)
        {
            watchdog.Stop();
            if (!runner.Busy) return;
            CmSettings.Log("watchdog freed a busy window");
            runner.Free();
            SetBusy(false);
            SetStatus("Revit did not answer - the window is free again. Press Refresh to see what landed.");
        }

        // ================================================================== group by panel
        private void ToggleGroup()
        {
            grouped = !grouped;
            CmSettings.Set("group_panel", grouped ? "1" : "0");
            ApplyView();       // the panels lead the order before the groups are made
            ApplyGrouping();
            CmSettings.Log("group: " + (grouped ? "on, " + groupRank.Count + " panel(s)" : "off"));
            SetStatus(grouped
                ? "Grouped by panel: " + groupRank.Count + " panel" + (groupRank.Count == 1 ? "" : "s") + ", by panel level then name. Click a panel to open it; press the button again to ungroup."
                : "Grouping off.");
        }

        /// <summary>Makes (or drops) the panel groups on the table as it now stands, and lights the button while they are on.</summary>
        private void ApplyGrouping()
        {
            try
            {
                var groups = dg.Items.GroupDescriptions;
                groups.Clear();
                if (grouped)
                {
                    var description = new PropertyGroupDescription("grp");
                    description.CustomSort = new GroupOrder(groupRank);
                    groups.Add(description);
                }
            }
            catch (Exception ex)
            {
                CmSettings.Log("group: " + ex);
            }
            try
            {
                var btn = Find<Button>("group_btn");
                if (grouped) btn.SetResourceReference(FrameworkElement.StyleProperty, "OrangeBtn");
                else btn.ClearValue(FrameworkElement.StyleProperty);
            }
            catch (Exception)
            {
            }
        }

        // ================================================================== isolate and colourise
        /// <summary>The selected circuits, in the order the table shows them.</summary>
        private List<int> SelectedInOrder()
        {
            return selected.Where(i => i >= 0 && i < rows.Count)
                           .OrderBy(i => dtRows[i]["gkey"] as string ?? "", StringComparer.Ordinal).ToList();
        }

        /// <summary>The message of an exception text, without its type name and stack.</summary>
        internal static string Brief(string error)
        {
            string line = (error ?? "").Replace("\r", "").Split('\n')[0];
            int cut = line.IndexOf("Exception: ", StringComparison.Ordinal);
            if (cut >= 0) line = line.Substring(cut + "Exception: ".Length);
            int inner = line.IndexOf(" ---> ", StringComparison.Ordinal);
            if (inner > 0) line = line.Substring(0, inner);
            return line.Trim();
        }

        /// <summary>Opens Find in View on the selected circuits; the view picked there has them isolated with their wires and tags.</summary>
        private void IsolateInView()
        {
            if (runner.Busy)
            {
                SetStatus("Still busy with the last request...");
                return;
            }
            List<int> sel = SelectedInOrder();
            if (sel.Count == 0)
            {
                SetStatus("Select one or more circuits first.");
                return;
            }
            List<ElementId> ids = sel.Select(i => rows[i].ElementId).ToList();
            Document targetDoc = doc;
            CmSettings.Log("isolate: " + ids.Count + " circuit(s) [" + string.Join(", ", sel.Take(20).Select(i => rows[i].V("panel") + "/" + rows[i].V("num"))) + "]");
            SetStatus("Isolating " + ids.Count + " circuit" + (ids.Count == 1 ? "" : "s") + " (Find in View opens if the active view does not show " +
                      (ids.Count == 1 ? "it" : "them all") + ")...");

            Func<UIApplication, object> job = app =>
            {
                if (!targetDoc.IsValidObject) throw new InvalidOperationException("The project this window was opened on has been closed.");
                // the active view already shows every selected circuit: isolate there, no view to pick
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc != null && uidoc.Document != null && uidoc.Document.Equals(targetDoc))
                {
                    var circuits = new List<ElectricalSystem>();
                    foreach (ElementId id in ids)
                    {
                        var circuit = targetDoc.GetElement(id) as ElectricalSystem;
                        if (circuit != null) circuits.Add(circuit);
                    }
                    View active = null;
                    try { active = uidoc.ActiveView; } catch (Exception) { }
                    // read once: the check, the isolate and the zoom all work from the same reading of the view
                    RevoBIM.Tools.FindInView.CircuitParts parts = null;
                    bool here = circuits.Count == ids.Count && RevoBIM.Tools.FindInView.FivCircuits.AllInView(targetDoc, active, circuits, out parts);
                    CmSettings.Log("isolate: active view '" + (active == null ? "" : active.Name) + "' shows them all: " + here);
                    if (here)
                    {
                        string summary;
                        if (RevoBIM.Tools.FindInView.FivCircuits.Isolate(targetDoc, active, circuits, out summary, parts))
                        {
                            bool zoomed = RevoBIM.Tools.FindInView.FivCircuits.Zoom(uidoc, active, circuits, parts);
                            CmSettings.Log("isolate: in the active view, zoomed " + zoomed);
                            try { uidoc.RefreshActiveView(); } catch (Exception) { }
                            return new RevoBIM.UI.FindInView.FivFlow.Outcome { Summary = summary, IsolatedViewId = active.Id.Value };
                        }
                        CmSettings.Log("isolate: active view refused (" + summary + "), opening Find in View");
                    }
                }
                return RevoBIM.UI.FindInView.FivFlow.RunCircuits(app, targetDoc, ids);
            };
            Action<object, string> done = (result, error) => RevoChrome.Later(Win, () =>
            {
                if (error != null)
                {
                    CmSettings.Log("isolate: " + error);
                    SetStatus("Isolate in view did not run.");
                    CmDialogs.Tell(this, "Isolate in view did not run", Brief(error));
                    return;
                }
                var outcome = (RevoBIM.UI.FindInView.FivFlow.Outcome)result;
                if (outcome.IsolatedViewId != 0) isolatedViews.Add(outcome.IsolatedViewId);
                string text = outcome.Cancelled ? "Isolate in view closed without picking a view."
                    : outcome.Summary.Length > 0 ? outcome.Summary : "The view was opened.";
                CmSettings.Log("isolate: " + text);
                SetStatus(text);
            });
            // no busy state: Find in View is a modal window, and the watchdog would free a job that is only waiting on the user
            runner.Submit(job, done);
        }

        // ================================================================== find in circuit manager
        /// <summary>Is this window showing that project?</summary>
        public bool IsFor(Document other)
        {
            try
            {
                return other != null && doc.IsValidObject && doc.Equals(other);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Takes the table to these circuits (Find in Circuit Manager): reads the model again if one is not in
        /// the table yet, lifts the filters if they hide one, selects their rows, opens their panel groups and
        /// scrolls the first into view.
        /// </summary>
        public void GoTo(ICollection<long> eids)
        {
            var wanted = new HashSet<long>(eids);
            if (wanted.Any(e => !byEid.ContainsKey(e)))
            {
                // drawn since the window read the model
                ReadModel();
                BuildTable(null);
            }
            List<int> found = wanted.Where(e => byEid.ContainsKey(e)).Select(e => byEid[e]).ToList();
            if (found.Count == 0)
            {
                SetStatus("That circuit is not in this project's circuit list.");
                CmSettings.Log("goto: " + wanted.Count + " asked, none in the table");
                return;
            }
            bool lifted = false;
            if (found.Any(i => (dtRows[i]["vis"] as string) != "1"))
            {
                ResetFilters();
                lifted = true;
            }
            try
            {
                dg.UnselectAllCells();
                dg.UnselectAll();
            }
            catch (Exception)
            {
            }
            Reselect(wanted);
            CmSettings.Log("goto: " + wanted.Count + " asked, " + found.Count + " found, filters lifted " + lifted + ", grouped " + grouped +
                           " [" + string.Join(", ", found.Take(20).Select(i => rows[i].V("panel") + "/" + rows[i].V("num"))) + "]");
            string names = string.Join(", ", found.OrderBy(i => dtRows[i]["gkey"] as string ?? "", StringComparer.Ordinal).Take(4)
                                                  .Select(i => rows[i].V("panel") + " / " + rows[i].V("num")));
            if (found.Count > 4) names += " + " + (found.Count - 4) + " more";
            SetStatus("Found " + found.Count + " circuit" + (found.Count == 1 ? "" : "s") + " from the Revit selection: " + names + "." +
                      (lifted ? " The filters were cleared to show " + (found.Count == 1 ? "it" : "them") + "." : ""));
            // the rows exist only once the table has been laid out (a window just opened has not been yet)
            Win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => Reveal(wanted)));
        }

        /// <summary>Opens the panel groups holding these circuits and scrolls the first of them into view.</summary>
        private void Reveal(HashSet<long> eids)
        {
            try
            {
                var items = new List<DataRowView>();
                foreach (DataRowView item in view)
                {
                    int i = int.Parse((string)item.Row["ridx"], CultureInfo.InvariantCulture);
                    if (eids.Contains(rows[i].Eid)) items.Add(item);
                }
                if (items.Count == 0) return;
                if (grouped && dg.Items.Groups != null)
                {
                    foreach (object g in dg.Items.Groups)
                    {
                        var group = g as CollectionViewGroup;
                        if (group == null || !items.Any(item => group.Items.Contains(item))) continue;
                        var container = dg.ItemContainerGenerator.ContainerFromItem(group) as GroupItem;
                        if (container == null) continue;
                        container.ApplyTemplate();
                        var toggle = container.Template == null ? null : container.Template.FindName("tog", container) as ToggleButton;
                        if (toggle != null) toggle.IsChecked = true;
                    }
                    dg.UpdateLayout();
                }
                DataGridColumn first = dg.Columns.OrderBy(c => c.DisplayIndex).FirstOrDefault(c => c.Visibility == Visibility.Visible);
                dg.ScrollIntoView(items[0], first);
                if (first != null) dg.CurrentCell = new DataGridCellInfo(items[0], first);
                dg.Focus();
            }
            catch (Exception ex)
            {
                CmSettings.Log("goto: reveal: " + ex);
            }
        }

        // ================================================================== panel schedules
        /// <summary>Opens the Revit panel schedule of every panel the selected circuits are on.</summary>
        private void OpenPanelSchedules()
        {
            if (runner.Busy)
            {
                SetStatus("Still busy with the last request...");
                return;
            }
            List<int> sel = SelectedInOrder();
            if (sel.Count == 0)
            {
                SetStatus("Select one or more circuits first.");
                return;
            }
            int panels = sel.Select(i => GroupText(rows[i])).Distinct().Count();
            if (panels > 6)
            {
                string choice = CmDialogs.Ask(this, "Open " + panels + " panel schedules?",
                                              "The selected circuits are on " + panels + " panels. Each panel's schedule opens as its own Revit view.",
                                              new[] { "Cancel" }, new[] { "Open them", "GreenBtn" });
                if (choice != "Open them") return;
            }
            List<ElementId> ids = sel.Select(i => rows[i].ElementId).ToList();
            Document targetDoc = doc;
            SetBusy(true);
            SetStatus("Opening the panel schedule" + (panels == 1 ? "" : "s") + "...");

            Func<UIApplication, object> job = app =>
            {
                if (!targetDoc.IsValidObject) throw new InvalidOperationException("The project this window was opened on has been closed.");
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null || !uidoc.Document.Equals(targetDoc))
                    throw new InvalidOperationException("Switch Revit back to the project these circuits are in, then try again.");
                var circuits = new List<ElectricalSystem>();
                foreach (ElementId id in ids)
                {
                    var circuit = targetDoc.GetElement(id) as ElectricalSystem;
                    if (circuit != null) circuits.Add(circuit);
                }
                return CmRevit.OpenPanelSchedules(uidoc, circuits, CmSettings.Log);
            };
            Action<object, string> done = (result, error) => RevoChrome.Later(Win, () =>
            {
                SetBusy(false);
                if (error != null)
                {
                    CmSettings.Log("schedule: " + error);
                    SetStatus("No panel schedule was opened.");
                    CmDialogs.Tell(this, "No panel schedule was opened", Brief(error));
                    return;
                }
                var opened = (ScheduleResult)result;
                string text = opened.Opened.Count == 0 ? "No panel schedule was opened."
                    : "Opened " + opened.Opened.Count + " panel schedule" + (opened.Opened.Count == 1 ? "" : "s") + ": " + string.Join(", ", opened.Opened.Take(6)) +
                      (opened.Opened.Count > 6 ? "..." : "") + ".";
                SetStatus(text + (opened.Problems.Count > 0 ? " " + opened.Problems.Count + " not opened." : ""));
                // a schedule that could not be opened needs saying; one that did is in front of the user
                if (opened.Problems.Count > 0)
                    CmDialogs.Tell(this, opened.Opened.Count == 0 ? "No panel schedule was opened" : "Some panel schedules were not opened",
                                   string.Join("\n", opened.Problems.Take(40)));
            });
            if (!runner.Submit(job, done)) SetBusy(false);
        }

        /// <summary>Gives each selected circuit its own colour in the active view: its elements, wires and tags.</summary>
        private void Colourise()
        {
            if (runner.Busy)
            {
                SetStatus("Still busy with the last request...");
                return;
            }
            List<int> sel = SelectedInOrder();
            if (sel.Count == 0)
            {
                SetStatus("Select one or more circuits first.");
                return;
            }
            List<ElementId> ids = sel.Select(i => rows[i].ElementId).ToList();
            Document targetDoc = doc;
            SetBusy(true);
            SetStatus("Colouring " + ids.Count + " circuit" + (ids.Count == 1 ? "" : "s") + " in the active view...");

            Func<UIApplication, object> job = app =>
            {
                if (!targetDoc.IsValidObject) throw new InvalidOperationException("The project this window was opened on has been closed.");
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null || !uidoc.Document.Equals(targetDoc))
                    throw new InvalidOperationException("Switch Revit back to the project these circuits are in, then try again.");
                View active = uidoc.ActiveView;
                if (active == null) throw new InvalidOperationException("There is no active view to colour.");
                var circuits = new List<ElectricalSystem>();
                foreach (ElementId id in ids)
                {
                    var circuit = targetDoc.GetElement(id) as ElectricalSystem;
                    if (circuit != null) circuits.Add(circuit);
                }
                ColourResult colour = CmColour.Apply(targetDoc, active, circuits, colourMemory, CmSettings.Log);
                try
                {
                    uidoc.RefreshActiveView();
                }
                catch (Exception)
                {
                }
                return colour;
            };
            Action<object, string> done = (result, error) => RevoChrome.Later(Win, () =>
            {
                SetBusy(false);
                if (error != null)
                {
                    CmSettings.Log("colour: " + error);
                    SetStatus("Nothing was coloured.");
                    CmDialogs.Tell(this, "Nothing was coloured", Brief(error));
                    RefreshCounts();
                    return;
                }
                var colour = (ColourResult)result;
                if (colour.Problem != null)
                {
                    SetStatus("Nothing was coloured.");
                    CmDialogs.Tell(this, "Nothing was coloured", colour.Problem);
                    RefreshCounts();
                    return;
                }
                SetTints(colour.Hex);
                string drawn = colour.Drawn >= 0 && colour.Drawn < colour.Elements
                    ? colour.Drawn + " of " + colour.Elements + " elements drawn there" : colour.Elements + " element" + (colour.Elements == 1 ? "" : "s");
                SetStatus("Coloured " + colour.Hex.Count + " circuit" + (colour.Hex.Count == 1 ? "" : "s") + " in \"" + colour.ViewName + "\": " + drawn +
                          ", " + colour.Wires + " wire" + (colour.Wires == 1 ? "" : "s") + ", " + colour.Tags + " tag" + (colour.Tags == 1 ? "" : "s") +
                          ". The swatch by each circuit number is its colour. Clear colours puts the view back.");
                RefreshCounts();
            });
            if (!runner.Submit(job, done)) SetBusy(false);
        }

        /// <summary>Shows which colour each circuit has, in the Circuit Number cells.</summary>
        private void SetTints(Dictionary<long, string> hex)
        {
            tints = new Dictionary<long, string>(hex);
            for (int i = 0; i < rows.Count && i < dtRows.Count; i++) SetCell(dtRows[i], "tint", Tint(i));
        }

        private void ClearColours()
        {
            if (runner.Busy)
            {
                SetStatus("Still busy with the last request...");
                return;
            }
            if (colourMemory.Count == 0)
            {
                SetStatus("No circuit colours to clear.");
                return;
            }
            Document targetDoc = doc;
            SetBusy(true);
            SetStatus("Clearing the circuit colours...");
            Func<UIApplication, object> job = app =>
            {
                if (!targetDoc.IsValidObject) throw new InvalidOperationException("The project this window was opened on has been closed.");
                int views, elements;
                string problem = CmColour.Clear(targetDoc, colourMemory, CmSettings.Log, out views, out elements);
                try
                {
                    if (app.ActiveUIDocument != null) app.ActiveUIDocument.RefreshActiveView();
                }
                catch (Exception)
                {
                }
                return Tuple.Create(problem, views, elements);
            };
            Action<object, string> done = (result, error) => RevoChrome.Later(Win, () =>
            {
                SetBusy(false);
                string problem = error != null ? Brief(error) : ((Tuple<string, int, int>)result).Item1;
                if (!string.IsNullOrEmpty(problem))
                {
                    CmSettings.Log("colour: clear: " + (error ?? problem));
                    SetStatus("The colours were not cleared.");
                    CmDialogs.Tell(this, "The colours were not cleared", problem);
                    RefreshCounts();
                    return;
                }
                var counts = (Tuple<string, int, int>)result;
                SetTints(new Dictionary<long, string>());
                SetStatus("Circuit colours cleared: " + counts.Item3 + " element" + (counts.Item3 == 1 ? "" : "s") + " in " + counts.Item2 +
                          " view" + (counts.Item2 == 1 ? "" : "s") + " put back as they were.");
                RefreshCounts();
            });
            if (!runner.Submit(job, done)) SetBusy(false);
        }

        // ================================================================== reset all
        /// <summary>
        /// Puts the window and the views back to a clean start: no filters, sorted by panel, ungrouped, nothing
        /// selected, no circuit colours, and no temporary isolate on the views this window isolated or on the
        /// active view. Staged edits are not touched (Clear staged drops those).
        /// </summary>
        private void ResetAll()
        {
            if (runner.Busy)
            {
                SetStatus("Still busy with the last request...");
                return;
            }
            tickFilters.Clear();
            foreach (HeadInfo h in heads.Values.ToList()) h.Box.Text = "";
            textFilters.Clear();
            filterTimer.Stop();
            sortKey = "panel";
            sortDesc = false;
            CmSettings.Set("sort_key", sortKey, false);
            CmSettings.Set("sort_desc", "0", false);
            grouped = false;
            CmSettings.Set("group_panel", "0");
            ApplyView();
            ApplyGrouping();
            try
            {
                dg.UnselectAllCells();
                dg.UnselectAll();
            }
            catch (Exception)
            {
            }
            RefreshCounts();

            Document targetDoc = doc;
            var viewIds = new List<long>(isolatedViews);
            int colouredViews = colourMemory.Count;
            CmSettings.Log("reset all: filters, sort, grouping and selection reset; " + colouredViews + " coloured view(s), " +
                           viewIds.Count + " isolated view(s) remembered");
            SetBusy(true);
            SetStatus("Resetting...");
            Func<UIApplication, object> job = app =>
            {
                if (!targetDoc.IsValidObject) throw new InvalidOperationException("The project this window was opened on has been closed.");
                int views, elements;
                string problem = CmColour.Clear(targetDoc, colourMemory, CmSettings.Log, out views, out elements);
                UIDocument uidoc = app.ActiveUIDocument;
                bool here = uidoc != null && uidoc.Document != null && uidoc.Document.Equals(targetDoc);
                try
                {
                    if (here && uidoc.ActiveView != null) viewIds.Add(uidoc.ActiveView.Id.Value);
                }
                catch (Exception)
                {
                }
                string isolateProblem;
                int unisolated = RevoBIM.Tools.FindInView.FivCircuits.Unisolate(targetDoc, viewIds.Distinct().ToList(), out isolateProblem);
                try
                {
                    if (here) uidoc.RefreshActiveView();
                }
                catch (Exception)
                {
                }
                string both = string.Join("\n", new[] { problem, isolateProblem }.Where(p => !string.IsNullOrEmpty(p)));
                return Tuple.Create(both, views, unisolated);
            };
            Action<object, string> done = (result, error) => RevoChrome.Later(Win, () =>
            {
                SetBusy(false);
                var counts = result as Tuple<string, int, int>;
                string problem = error != null ? Brief(error) : counts.Item1;
                if (colourMemory.Count == 0) SetTints(new Dictionary<long, string>());
                if (string.IsNullOrEmpty(problem)) isolatedViews.Clear();
                RefreshCounts();
                if (!string.IsNullOrEmpty(problem))
                {
                    CmSettings.Log("reset all: " + (error ?? problem));
                    SetStatus("Filters, sort, grouping and selection reset - the views were not fully reset.");
                    CmDialogs.Tell(this, "The views were not fully reset", problem);
                    return;
                }
                CmSettings.Log("reset all: colours cleared in " + counts.Item2 + " view(s), isolate reset in " + counts.Item3 + " view(s)");
                string text = "Reset: filters, sort, grouping and selection";
                if (counts.Item2 > 0) text += ", circuit colours in " + counts.Item2 + " view" + (counts.Item2 == 1 ? "" : "s");
                if (counts.Item3 > 0) text += ", temporary isolate in " + counts.Item3 + " view" + (counts.Item3 == 1 ? "" : "s");
                SetStatus(text + "." + (stage.Count > 0 ? " Staged edits are kept." : ""));
            });
            if (!runner.Submit(job, done)) SetBusy(false);
        }

        // ================================================================== status
        private void SetStatus(string text)
        {
            try
            {
                status.Text = text;
                status.ToolTip = text;
            }
            catch (Exception)
            {
            }
        }

        private void RefreshCounts()
        {
            try
            {
                int shown = dtRows.Count(dr => (dr["vis"] as string) == "1");
                SetText("apply_text", "Apply (" + stage.Count + ")");
                Find("apply_btn").IsEnabled = stage.Count > 0;
                Find("undo_btn").IsEnabled = stage.CanUndo;
                // lit only while there is a circuit to act on
                Find("isolate_btn").IsEnabled = selected.Count > 0;
                Find("schedule_btn").IsEnabled = selected.Count > 0;
                Find("colour_btn").IsEnabled = selected.Count > 0;
                Find("clear_colour_btn").IsEnabled = colourMemory.Count > 0;
                SetText("sel_text", rows.Count + " circuits  |  " + shown + " shown  |  " + selected.Count + " selected  |  " + stage.Count + " staged");
                bool filtered = cols.Any(k => CmLogic.IsFiltered(k, textFilters, tickFilters));
                SetText("reset_text", "Reset filters" + (filtered ? " *" : ""));
                if (string.IsNullOrEmpty(status.Text) || status.Text.StartsWith("Reading", StringComparison.Ordinal))
                    SetStatus(rows.Count + " circuits read.");
            }
            catch (Exception)
            {
            }
        }

        // ================================================================== life cycle
        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs args)
        {
            if (stage.Count > 0)
            {
                int n = stage.Count;
                string choice = CmDialogs.Ask(this, n + " staged change" + (n == 1 ? "" : "s") + " not applied",
                                              "Closing now throws them away.",
                                              new[] { "Close without applying" }, new[] { "Keep open", "GreenBtn" });
                if (choice != "Close without applying")
                {
                    args.Cancel = true;
                    return;
                }
            }
            if (colourMemory.Count > 0) AskAboutColours();
        }

        /// <summary>The colours are meant to be temporary, so closing with them still on offers to take them off.</summary>
        private void AskAboutColours()
        {
            int n = colourMemory.Count;
            string choice = CmDialogs.Ask(this, "Circuit colours are still on " + n + " view" + (n == 1 ? "" : "s"),
                                          "Clear them now, or leave them on. Left on, they stay in the view until you undo in Revit or reset the " +
                                          "element overrides by hand: this window is what remembers how the view looked before.",
                                          new[] { "Leave them on" }, new[] { "Clear colours", "GreenBtn" });
            if (choice != "Clear colours")
            {
                CmSettings.Log("colour: left on at close, " + n + " view(s)");
                return;
            }
            Document targetDoc = doc;
            Func<UIApplication, object> job = app =>
            {
                if (!targetDoc.IsValidObject) return null;
                int views, elements;
                CmColour.Clear(targetDoc, colourMemory, CmSettings.Log, out views, out elements);
                try
                {
                    if (app.ActiveUIDocument != null) app.ActiveUIDocument.RefreshActiveView();
                }
                catch (Exception)
                {
                }
                return null;
            };
            // the window is on its way out: nothing to report back to
            runner.Submit(job, (result, error) =>
            {
                if (error != null) CmSettings.Log("colour: clear at close: " + error);
            });
        }

        protected override void OnClosed()
        {
            CmWindow.Current = null;
            CmSettings.Save();
            CmSettings.Log("closed");
        }

        public static CmWindow Current;

        public void Show()
        {
            RevoChrome.OwnToRevit(Win, uiapp);
            Win.Show();
        }
    }
}
