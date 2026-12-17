using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.RayCast;

using Binding = System.Windows.Data.Binding;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.RayCast
{
    /// <summary>The tool's chrome configuration and palettes (the house dark slate and light, as Duct Accessory Resize).</summary>
    internal static class RcUi
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "BgBrush", "#3B4453" }, { "CardBrush", "#333B49" }, { "FieldBrush", "#2C3440" },
            { "BarBrush", "#222933" }, { "EdgeBrush", "#515C6B" }, { "WindowEdgeBrush", "#5C6878" },
            { "TextBrush", "#F5F5F5" }, { "MutedBrush", "#9DA5B0" }, { "BlueBrush", "#4FA3E3" },
            { "OrangeBrush", "#E8912D" }, { "GreenBrush", "#3FA75A" },
            { "GreenHoverBrush", "#4EC06D" }, { "RedBrush", "#D9534F" }, { "SelectBrush", "#2D5B80" },
            { "HoverBrush", "#414B5A" }, { "OrangeWashBrush", "#665341" },
            { "GreenWashBrush", "#365942" }, { "RedWashBrush", "#61424B" },
            { "BlueWashBrush", "#3A556F" }, { "OnAccentBrush", "#FFFFFF" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "BgBrush", "#F3F3F5" }, { "CardBrush", "#FFFFFF" }, { "FieldBrush", "#FAFAFB" },
            { "BarBrush", "#E6E6EA" }, { "EdgeBrush", "#C9C9CF" }, { "WindowEdgeBrush", "#B5B5BC" },
            { "TextBrush", "#1E1E22" }, { "MutedBrush", "#6A6A72" }, { "BlueBrush", "#1B72BE" },
            { "OrangeBrush", "#B96A12" }, { "GreenBrush", "#2E8546" },
            { "GreenHoverBrush", "#379B53" }, { "RedBrush", "#C0392B" }, { "SelectBrush", "#CFE3F5" },
            { "HoverBrush", "#ECECF0" }, { "OrangeWashBrush", "#FBEBD6" },
            { "GreenWashBrush", "#DDF1E2" }, { "RedWashBrush", "#F8DCDA" },
            { "BlueWashBrush", "#DCEAF8" }, { "OnAccentBrush", "#FFFFFF" },
        };

        public static RcLog Log;

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.RayCast.Layouts.",
            IconResource = "RevoBIM.Resources.RayCast.icon.png",
            Version = RcCore.Version,
            ThemeSetting = () => RcSettings.Get("theme"),
            SetThemeSetting = s =>
            {
                RcSettings.Set("theme", s);
                RcSettings.Save();
            },
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = s =>
            {
                if (Log != null) Log.Add(s);
            },
        };
    }

    /// <summary>
    /// The modeless Ray Cast window. Left: the direction, what to land on, the models to look in and the options. Middle:
    /// the categories (and their families) to move, from the Revit selection, the active view or the whole project. Right:
    /// the preview table, one row per element with a tick box. Every read and write goes through one ExternalEvent
    /// (Helpers\ApiRunner); Move casts again for the ticked rows, so it never acts on a stale preview.
    /// </summary>
    internal sealed class RcWindow : ThemedWindow
    {
        public static RcWindow Current;

        private sealed class Column
        {
            public string Key, Heading, Style;
            public double Star, Floor;
        }

        private static readonly Column[] Columns =
        {
            new Column { Key = "id", Heading = "Element", Star = 0.7, Floor = 70, Style = "CellMuted" },
            new Column { Key = "cat", Heading = "Category", Star = 1.0, Floor = 90, Style = "CellText" },
            new Column { Key = "ft", Heading = "Family : Type", Star = 2.0, Floor = 130, Style = "CellText" },
            new Column { Key = "level", Heading = "Level", Star = 0.8, Floor = 70, Style = "CellMuted" },
            new Column { Key = "move", Heading = "Move (mm)", Star = 0.8, Floor = 80, Style = "CellStrong" },
            new Column { Key = "status", Heading = "Status", Star = 2.6, Floor = 160, Style = "CellState" },
        };

        private readonly UIApplication uiapp;
        private readonly RcLog log;
        private readonly ApiRunner runner;
        private readonly DataGrid grid;
        private DataTable table;
        private RcScan scan = new RcScan();
        /// <summary>The elements taken from the Revit selection (on opening, and with + Selection), by category.</summary>
        private RcScan selScan = new RcScan();
        private bool selOn = true;
        private readonly HashSet<long> selCatOff = new HashSet<long>();
        private readonly HashSet<long> catOn = new HashSet<long>();
        private readonly HashSet<string> famOff = new HashSet<string>();
        private readonly HashSet<long> expanded = new HashSet<long>();
        private readonly Dictionary<string, CheckBox> targetBoxes = new Dictionary<string, CheckBox>();
        private readonly Dictionary<long, CheckBox> linkBoxes = new Dictionary<long, CheckBox>();
        private bool busy;
        private bool filling;
        private bool previewed;
        /// <summary>What the last Preview in 3D coloured, and in which view, so the next one and closing can take it off.</summary>
        private List<long> last3D = new List<long>();
        private long last3DView;

        public bool Closed { get; private set; }

        public static RcWindow Create(UIApplication uiapp)
        {
            RcSettings.Load();
            var log = new RcLog(RcSettings.Flag("debug"));
            RcUi.Log = log;
            return new RcWindow(uiapp, log);
        }

        private RcWindow(UIApplication uiapp, RcLog log) : base(RcUi.Config, "RayCast.xaml")
        {
            this.uiapp = uiapp;
            this.log = log;
            log.Section(RcCore.ToolName + " v" + RcCore.Version);
            log.Add(RevoBuild.Info());
            foreach (string line in RcRevit.Environment(uiapp)) log.Add(line);
            log.Add("theme setting: " + RcSettings.Get("theme") + " -> " + Resolved);
            log.Add("settings: " + string.Join(", ", RcSettings.Values.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)));

            runner = new ApiRunner("RevoBIM Ray Cast")
            {
                Dispatcher = Win.Dispatcher,
                Log = log.Add,
                DropOnWatchdog = true,
                OnBusy = SetBusy,
                OnWatchdog = dropped => SetStatus("Revit did not run the request - finish what it is doing and press again", "Orange"),
            };
            runner.CreateEvent();

            // The Revit selection is its own group at the top of the list, so the category list below is always the view or
            // the project, for adding more. A scope of "selection" saved by 1.0.0 becomes the active view.
            if (Scope() != RcCore.ScopeProject) RcSettings.Set("scope", RcCore.ScopeView);

            grid = Find<DataGrid>("Table");
            BuildTable();
            RestoreControls();
            Wire();

            // the command has an API context, so the first reads happen here rather than through the event
            UIDocument uidoc = uiapp.ActiveUIDocument;
            ApplyScan(RcRevit.Scan(uidoc, Scope(), log));
            List<long> selected = RcRevit.SelectedIds(uidoc);
            log.Add("open: " + selected.Count + " selected in Revit");
            if (selected.Count > 0) ApplySelection(RcRevit.ScanIds(uidoc.Document, selected, log), "opened");
        }

        // ---------------------------------------------------------- helpers

        private void Guard(string name, Action fn)
        {
            try
            {
                fn();
            }
            catch (Exception err)
            {
                log.Add("handler " + name + " failed: " + err);
                log.Write();
                SetStatus("Something went wrong - tick Debug and press Copy debug", "Red");
            }
        }

        private void SetStatus(string text, string colour = "Muted")
        {
            var status = Find<TextBlock>("StatusText");
            if (status == null) return;
            status.Text = text;
            status.SetResourceReference(TextBlock.ForegroundProperty, colour + "Brush");
        }

        private string Scope()
        {
            return RcSettings.Get("scope");
        }

        private string Direction()
        {
            return RcSettings.Get("direction");
        }

        private void Stale()
        {
            if (!previewed || filling) return;
            var summary = Find<TextBlock>("SummaryText");
            if (summary != null)
            {
                summary.Text = "Settings changed - press Preview to see the new result (Move uses the new settings)";
                summary.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
            }
        }

        // ---------------------------------------------------------- building

        private void BuildTable()
        {
            table = new DataTable();
            table.Columns.Add("use", typeof(bool));
            table.Columns.Add("canuse", typeof(bool));
            foreach (Column c in Columns) table.Columns.Add(c.Key);
            table.Columns.Add("state");
            table.Columns.Add("tip");
            table.Columns.Add("rid", typeof(long));
            table.Columns.Add("mm", typeof(double));
            table.Columns.Add("hitid", typeof(long));
            table.Columns.Add("hitlink", typeof(long));
            table.Columns.Add("hx", typeof(double));
            table.Columns.Add("hy", typeof(double));
            table.Columns.Add("hz", typeof(double));

            var box = new FrameworkElementFactory(typeof(CheckBox));
            box.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            box.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                           new Binding("[use]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            box.SetBinding(UIElement.IsEnabledProperty, new Binding("[canuse]"));
            grid.Columns.Add(new DataGridTemplateColumn
            {
                Header = "Move",
                CellTemplate = new DataTemplate { VisualTree = box },
                Width = new DataGridLength(56),
                MinWidth = 56,
                CanUserResize = false,
                SortMemberPath = "use",
            });

            foreach (Column c in Columns)
            {
                var column = new DataGridTextColumn
                {
                    Header = c.Heading,
                    Binding = new Binding("[" + c.Key + "]"),
                    SortMemberPath = c.Key == "move" ? "mm" : c.Key == "id" ? "rid" : c.Key,
                    Width = new DataGridLength(c.Star, DataGridLengthUnitType.Star),
                    MinWidth = c.Floor,
                    IsReadOnly = true,
                    CanUserResize = true,
                };
                try
                {
                    column.ElementStyle = (Style)Win.FindResource(c.Style);
                }
                catch (Exception)
                {
                    log.Add("table style " + c.Style + " not found");
                }
                grid.Columns.Add(column);
            }
            grid.ItemsSource = table.DefaultView;
        }

        private void RestoreControls()
        {
            filling = true;
            try
            {
                foreach (string dir in RcCore.Directions)
                {
                    var rb = Find<RadioButton>("Dir_" + dir);
                    if (rb != null) rb.IsChecked = dir == Direction();
                }
                var anchor = Find<ComboBox>("AnchorCombo");
                foreach (string a in RcCore.Anchors)
                {
                    var item = new ComboBoxItem { Content = RcCore.AnchorLabel(a), Tag = a };
                    anchor.Items.Add(item);
                    if (a == RcSettings.Get("anchor")) anchor.SelectedItem = item;
                }
                var scope = Find<ComboBox>("ScopeCombo");
                foreach (string s in RcCore.Scopes)
                {
                    if (s == RcCore.ScopeSelection) continue;   // the selection has its own group in the list
                    var item = new ComboBoxItem { Content = RcCore.ScopeLabel(s), Tag = s };
                    scope.Items.Add(item);
                    if (s == Scope()) scope.SelectedItem = item;
                }
                Find<TextBox>("GapBox").Text = RcSettings.Get("gap_mm");
                Find<TextBox>("MaxBox").Text = RcSettings.Get("max_mm");
                Find<CheckBox>("TurnCheck").IsChecked = RcSettings.Flag("turn");
                Find<CheckBox>("HostCheck").IsChecked = RcSettings.Flag("host_on");
                Find<CheckBox>("DebugCheck").IsChecked = log.Enabled;
                ShowTurn();
            }
            finally
            {
                filling = false;
            }
        }

        private void Wire()
        {
            foreach (string dir in RcCore.Directions)
            {
                string d = dir;
                var rb = Find<RadioButton>("Dir_" + dir);
                if (rb != null) rb.Checked += (s, a) => Guard("direction", () => OnDirection(d));
            }
            Find<ComboBox>("AnchorCombo").SelectionChanged += (s, a) => Guard("anchor", () =>
            {
                if (filling) return;
                var item = Find<ComboBox>("AnchorCombo").SelectedItem as ComboBoxItem;
                if (item != null) RcSettings.Set("anchor", (string)item.Tag);
                RcSettings.Save();
                Stale();
            });
            Find<ComboBox>("ScopeCombo").SelectionChanged += (s, a) => Guard("scope", () =>
            {
                if (filling) return;
                var item = Find<ComboBox>("ScopeCombo").SelectedItem as ComboBoxItem;
                if (item == null) return;
                RcSettings.Set("scope", (string)item.Tag);
                RcSettings.Save();
                Rescan();
            });
            Find<TextBox>("GapBox").TextChanged += (s, a) => Guard("gap", () =>
            {
                if (filling) return;
                RcSettings.Set("gap_mm", Find<TextBox>("GapBox").Text.Trim());
                Stale();
            });
            Find<TextBox>("MaxBox").TextChanged += (s, a) => Guard("max", () =>
            {
                if (filling) return;
                RcSettings.Set("max_mm", Find<TextBox>("MaxBox").Text.Trim());
                Stale();
            });
            Find<CheckBox>("TurnCheck").Click += (s, a) => Guard("turn", () =>
            {
                RcSettings.SetFlag("turn", Find<CheckBox>("TurnCheck").IsChecked == true);
                RcSettings.Save();
                Stale();
            });
            Find<CheckBox>("HostCheck").Click += (s, a) => Guard("host", () =>
            {
                RcSettings.SetFlag("host_on", Find<CheckBox>("HostCheck").IsChecked == true);
                RcSettings.Save();
                Stale();
            });
            Find<CheckBox>("DebugCheck").Click += (s, a) => Guard("debug", () =>
            {
                log.Enabled = Find<CheckBox>("DebugCheck").IsChecked == true;
                RcSettings.SetFlag("debug", log.Enabled);
                RcSettings.Save();
                log.Write();
            });
            Find<Button>("CopyDebugButton").Click += (s, a) => Guard("copy debug", () =>
            {
                Clipboard.SetText(log.Text());
                SetStatus("Debug log copied to the clipboard", "Green");
            });
            Find<Button>("RefreshButton").Click += (s, a) => Guard("refresh", Rescan);
            Find<TextBox>("SearchBox").TextChanged += (s, a) => Guard("search", RenderCategories);
            Find<Button>("AllCatsButton").Click += (s, a) => Guard("all", () =>
            {
                foreach (RcCategory c in VisibleCategories()) catOn.Add(c.Id);
                CategoriesChanged();
            });
            Find<Button>("NoCatsButton").Click += (s, a) => Guard("none", () =>
            {
                foreach (RcCategory c in VisibleCategories()) catOn.Remove(c.Id);
                CategoriesChanged();
            });
            Find<Button>("AddSelButton").Click += (s, a) => Guard("add selection", AddSelection);
            Find<Button>("PreviewButton").Click += (s, a) => Guard("preview", () => Cast(false));
            Find<Button>("MoveButton").Click += (s, a) => Guard("move", () => Cast(true));
            Find<Button>("SelectButton").Click += (s, a) => Guard("select", SelectInRevit);
            Find<Button>("Preview3DButton").Click += (s, a) => Guard("preview 3d", Preview3D);
            Find<Button>("TickButton").Click += (s, a) => Guard("tick", () => TickRows(table.Rows.Cast<DataRow>(), true));
            Find<Button>("UntickButton").Click += (s, a) => Guard("untick", () => TickRows(table.Rows.Cast<DataRow>(), false));
            Find<Button>("UntickRowsButton").Click += (s, a) => Guard("untick rows", () =>
                TickRows(grid.SelectedItems.OfType<DataRowView>().Select(v => v.Row).ToList(), false));
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key == Key.Space && grid.IsKeyboardFocusWithin && grid.SelectedItems.Count > 0)
            {
                // Space flips the tick of the highlighted rows
                List<DataRow> rows = grid.SelectedItems.OfType<DataRowView>().Select(v => v.Row).ToList();
                bool on = rows.Any(r => !(r["use"] is bool) || !(bool)r["use"]);
                TickRows(rows, on);
                args.Handled = true;
            }
        }

        // ---------------------------------------------------------- the cast settings

        private void OnDirection(string dir)
        {
            if (filling) return;
            RcSettings.Set("direction", dir);
            RcSettings.Save();
            log.Add("direction -> " + dir);
            ApplyTargets();
            ShowTurn();
            Stale();
        }

        private void ShowTurn()
        {
            var turn = Find<CheckBox>("TurnCheck");
            if (turn != null) turn.IsEnabled = RcCore.CanTurn(Direction()) && Direction() != RcCore.DirUp && Direction() != RcCore.DirDown;
        }

        private List<string> Targets()
        {
            return RcCore.SplitList(RcSettings.Get("targets_" + Direction()));
        }

        private void BuildTargets()
        {
            var panel = Find<WrapPanel>("TargetsPanel");
            panel.Children.Clear();
            targetBoxes.Clear();
            foreach (KeyValuePair<string, string> t in scan.Targets)
            {
                string ost = t.Key;
                var box = new CheckBox { Content = t.Value, Tag = ost, Margin = new Thickness(0, 0, 12, 6) };
                box.Click += (s, a) => Guard("target", () =>
                {
                    List<string> list = Targets();
                    list.Remove(ost);
                    if (box.IsChecked == true) list.Add(ost);
                    RcSettings.Set("targets_" + Direction(), RcCore.JoinList(list));
                    RcSettings.Save();
                    ShowTargetsHint();
                    Stale();
                });
                targetBoxes[ost] = box;
                panel.Children.Add(box);
            }
            ApplyTargets();
        }

        private void ApplyTargets()
        {
            List<string> on = Targets();
            foreach (KeyValuePair<string, CheckBox> entry in targetBoxes) entry.Value.IsChecked = on.Contains(entry.Key);
            ShowTargetsHint();
        }

        private void ShowTargetsHint()
        {
            var hint = Find<TextBlock>("TargetsHint");
            if (hint == null) return;
            int n = targetBoxes.Count(b => b.Value.IsChecked == true);
            hint.Text = n == 0 ? "tick at least one" : "remembered per direction";
            hint.SetResourceReference(TextBlock.ForegroundProperty, n == 0 ? "RedBrush" : "MutedBrush");
        }

        private void BuildLinks()
        {
            var panel = Find<StackPanel>("LinksPanel");
            panel.Children.Clear();
            linkBoxes.Clear();
            List<string> off = RcCore.SplitList(RcSettings.Get("links_off"));
            if (scan.Links.Count == 0)
            {
                var none = new TextBlock { Text = "No Revit links in this model", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) };
                none.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                panel.Children.Add(none);
                return;
            }
            foreach (RcLink link in scan.Links)
            {
                RcLink l = link;
                var text = new TextBlock { Text = l.Name + (l.Loaded ? "" : "  (not loaded)"), TextTrimming = TextTrimming.CharacterEllipsis };
                var box = new CheckBox
                {
                    Content = text,
                    IsChecked = l.Loaded && !off.Contains(LinkKey(l)),
                    IsEnabled = l.Loaded,
                    Margin = new Thickness(0, 0, 0, 5),
                    ToolTip = l.Name,
                };
                box.Click += (s, a) => Guard("link", () =>
                {
                    List<string> list = RcCore.SplitList(RcSettings.Get("links_off"));
                    list.Remove(LinkKey(l));
                    if (box.IsChecked != true) list.Add(LinkKey(l));
                    RcSettings.Set("links_off", RcCore.JoinList(list));
                    RcSettings.Save();
                    Stale();
                });
                linkBoxes[l.Id] = box;
                panel.Children.Add(box);
            }
        }

        /// <summary>A link is remembered by its name without the instance number, so one setting covers every copy of it.</summary>
        private static string LinkKey(RcLink link)
        {
            string name = link.Name ?? "";
            int colon = name.IndexOf(" : ", StringComparison.Ordinal);
            return (colon > 0 ? name.Substring(0, colon) : name).Replace(",", " ");
        }

        // ---------------------------------------------------------- the categories to move

        private void Rescan()
        {
            Submit("scan", app => RcRevit.Scan(app.ActiveUIDocument, Scope(), log), (result, error) =>
            {
                if (error != null)
                {
                    SetStatus("Could not read the model - tick Debug and press Copy debug", "Red");
                    return;
                }
                ApplyScan((RcScan)result);
            }, "Reading the model...");
        }

        private void ApplyScan(RcScan next)
        {
            scan = next ?? new RcScan();
            Find<TextBlock>("ModelText").Text = scan.DocTitle + (scan.Scope == RcCore.ScopeView ? "  |  " + scan.ViewName : "");
            List<string> saved = RcCore.SplitList(RcSettings.Get("categories"));
            var keep = new HashSet<long>(catOn);
            catOn.Clear();
            foreach (RcCategory c in scan.Categories)
                if (keep.Contains(c.Id) || saved.Contains(c.Name.Replace(",", " "))) catOn.Add(c.Id);
            log.Add("categories ticked: " + catOn.Count + " of " + scan.Categories.Count + " (" + PickedIdsCount() + " elements with the selection)");
            BuildTargets();
            BuildLinks();
            RenderCategories();
            ClearRows();
            if (scan.Note.Length > 0) SetStatus(scan.Note, "Orange");
            else SetStatus(scan.Categories.Sum(c => c.Count) + " elements in " + scan.Categories.Count + " categories - "
                           + RcCore.ScopeLabel(scan.Scope).ToLowerInvariant() + ". Tick the categories to move, then press Preview");
        }

        private IEnumerable<RcCategory> VisibleCategories()
        {
            string term = Find<TextBox>("SearchBox").Text;
            return scan.Categories.Where(c => RevoChrome.MatchesText(c.Name, term) || c.Families.Any(f => RevoChrome.MatchesText(f.Name, term)));
        }

        private void CategoriesChanged()
        {
            RcSettings.Set("categories", RcCore.JoinList(scan.Categories.Where(c => catOn.Contains(c.Id)).Select(c => c.Name.Replace(",", " "))));
            RcSettings.Save();
            log.Add("categories ticked: " + RcSettings.Get("categories") + " (" + PickedIdsCount() + " elements)");
            RenderCategories();
            Stale();
        }

        private void RenderCategories()
        {
            var panel = Find<StackPanel>("CatPanel");
            panel.Children.Clear();
            string term = Find<TextBox>("SearchBox").Text;
            bool searching = !string.IsNullOrWhiteSpace(term);
            List<RcCategory> shown = VisibleCategories().ToList();
            if (RenderSelection(panel))
            {
                var heading = new TextBlock
                {
                    Text = "Add more - " + RcCore.ScopeLabel(scan.Scope).ToLowerInvariant(),
                    FontSize = 11.5,
                    Margin = new Thickness(2, 10, 0, 4),
                };
                heading.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                panel.Children.Add(heading);
            }
            foreach (RcCategory cat in shown)
            {
                RcCategory c = cat;
                bool catMatch = RevoChrome.MatchesText(c.Name, term);
                bool open = expanded.Contains(c.Id) || (searching && !catMatch);
                var head = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = true };
                var chevron = new TextBlock
                {
                    Text = open ? "▾" : "▸",
                    Width = 16,
                    FontSize = 13,
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Show the families",
                };
                chevron.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                chevron.MouseLeftButtonUp += (s, a) => Guard("expand", () =>
                {
                    if (!expanded.Remove(c.Id)) expanded.Add(c.Id);
                    RenderCategories();
                });
                DockPanel.SetDock(chevron, Dock.Left);
                var count = new TextBlock { Text = c.Count.ToString(), Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
                count.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                DockPanel.SetDock(count, Dock.Right);
                var box = new CheckBox
                {
                    Content = new TextBlock { Text = c.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    IsChecked = catOn.Contains(c.Id),
                };
                box.Click += (s, a) => Guard("category", () =>
                {
                    if (box.IsChecked == true) catOn.Add(c.Id);
                    else catOn.Remove(c.Id);
                    CategoriesChanged();
                });
                head.Children.Add(chevron);
                head.Children.Add(count);
                head.Children.Add(box);
                panel.Children.Add(head);
                if (!open) continue;
                foreach (RcFamily fam in c.Families)
                {
                    if (searching && !catMatch && !RevoChrome.MatchesText(fam.Name, term)) continue;
                    string key = c.Id + "|" + fam.Name;
                    var row = new DockPanel { Margin = new Thickness(38, 1, 0, 1), LastChildFill = true };
                    var n = new TextBlock { Text = fam.Ids.Count.ToString(), Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
                    n.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                    DockPanel.SetDock(n, Dock.Right);
                    var fb = new CheckBox
                    {
                        Content = new TextBlock { Text = fam.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                        IsChecked = !famOff.Contains(key),
                        IsEnabled = catOn.Contains(c.Id),
                    };
                    fb.Click += (s, a) => Guard("family", () =>
                    {
                        if (fb.IsChecked == true) famOff.Remove(key);
                        else famOff.Add(key);
                        ShowPicked();
                        Stale();
                    });
                    row.Children.Add(n);
                    row.Children.Add(fb);
                    panel.Children.Add(row);
                }
            }
            var hint = Find<TextBlock>("CatHint");
            bool hasSel = selScan.Categories.Count > 0;
            if (scan.Categories.Count == 0 && !hasSel)
            {
                hint.Text = "Nothing movable here.\nSelect elements in Revit and press + Selection, or choose Whole project.";
                hint.Visibility = Visibility.Visible;
            }
            else if (shown.Count == 0 && !hasSel)
            {
                hint.Text = "Nothing matches the search.";
                hint.Visibility = Visibility.Visible;
            }
            else hint.Visibility = Visibility.Collapsed;
            ShowPicked();
        }

        /// <summary>
        /// The "Selected in Revit" group at the top of the list: one tick for the whole group, one per category in it, and
        /// Clear. False when nothing has been taken from the selection.
        /// </summary>
        private bool RenderSelection(StackPanel panel)
        {
            if (selScan.Categories.Count == 0) return false;
            var card = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 4, 6, 6), Margin = new Thickness(0, 2, 0, 0) };
            card.SetResourceReference(Border.BackgroundProperty, "BlueWashBrush");
            var stack = new StackPanel();
            var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 2) };
            var clear = new TextBlock
            {
                Text = "Clear",
                Cursor = Cursors.Hand,
                Margin = new Thickness(10, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextDecorations = TextDecorations.Underline,
                ToolTip = "Take the selected elements back off the list",
            };
            clear.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            clear.MouseLeftButtonUp += (s, a) => Guard("clear selection", () =>
            {
                selScan = new RcScan();
                selCatOff.Clear();
                log.Add("selection group cleared");
                RenderCategories();
                Stale();
            });
            DockPanel.SetDock(clear, Dock.Right);
            var count = new TextBlock { Text = selScan.Categories.Sum(c => c.Count).ToString(), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            count.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            DockPanel.SetDock(count, Dock.Right);
            var all = new CheckBox
            {
                Content = new TextBlock { Text = "Selected in Revit", FontWeight = FontWeights.SemiBold },
                IsChecked = selOn,
                ToolTip = "The elements selected in Revit when the tool opened, and any added with + Selection",
            };
            all.Click += (s, a) => Guard("selection group", () =>
            {
                selOn = all.IsChecked == true;
                RenderCategories();
                Stale();
            });
            head.Children.Add(clear);
            head.Children.Add(count);
            head.Children.Add(all);
            stack.Children.Add(head);
            foreach (RcCategory cat in selScan.Categories)
            {
                RcCategory c = cat;
                var row = new DockPanel { Margin = new Thickness(22, 1, 0, 1), LastChildFill = true };
                var n = new TextBlock { Text = c.Count.ToString(), Margin = new Thickness(8, 0, 48, 0), VerticalAlignment = VerticalAlignment.Center };
                n.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                DockPanel.SetDock(n, Dock.Right);
                var box = new CheckBox
                {
                    Content = new TextBlock { Text = c.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                    IsChecked = !selCatOff.Contains(c.Id),
                    IsEnabled = selOn,
                };
                box.Click += (s, a) => Guard("selection category", () =>
                {
                    if (box.IsChecked == true) selCatOff.Remove(c.Id);
                    else selCatOff.Add(c.Id);
                    ShowPicked();
                    Stale();
                });
                row.Children.Add(n);
                row.Children.Add(box);
                stack.Children.Add(row);
            }
            card.Child = stack;
            panel.Children.Add(card);
            return true;
        }

        /// <summary>The selection group's ticked elements, then the ticked categories of the view or project, each element once.</summary>
        private List<long> PickedIds()
        {
            var seen = new HashSet<long>();
            var ids = new List<long>();
            if (selOn)
            {
                foreach (RcCategory c in selScan.Categories)
                {
                    if (selCatOff.Contains(c.Id)) continue;
                    foreach (RcFamily f in c.Families)
                    foreach (long id in f.Ids)
                        if (seen.Add(id)) ids.Add(id);
                }
            }
            foreach (RcCategory c in scan.Categories)
            {
                if (!catOn.Contains(c.Id)) continue;
                foreach (RcFamily f in c.Families)
                {
                    if (famOff.Contains(c.Id + "|" + f.Name)) continue;
                    foreach (long id in f.Ids)
                        if (seen.Add(id)) ids.Add(id);
                }
            }
            return ids;
        }

        /// <summary>Elements read from the Revit selection join the group (added to what it holds, each once).</summary>
        private void ApplySelection(RcScan next, string how)
        {
            if (next == null) return;
            selScan = next;
            selOn = true;
            selCatOff.Clear();
            int n = selScan.Categories.Sum(c => c.Count);
            log.Add("selection group (" + how + "): " + n + " elements in " + selScan.Categories.Count + " categories, " + selScan.Skipped + " not movable");
            RenderCategories();
            Stale();
            if (n == 0)
                SetStatus("Nothing selected in Revit can be moved (" + selScan.Skipped + " skipped: annotations, rooms, nested or hostless items)", "Orange");
            else
                SetStatus(n + " selected element" + (n == 1 ? "" : "s") + " ready - tick more categories below to add to them, then press Preview"
                          + (selScan.Skipped > 0 ? " (" + selScan.Skipped + " selected items cannot move)" : ""), "Green");
        }

        /// <summary>+ Selection: adds what is selected in Revit now to the group.</summary>
        private void AddSelection()
        {
            List<long> had = selScan.Categories.SelectMany(c => c.Families).SelectMany(f => f.Ids).ToList();
            Submit("add selection", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                List<long> now = RcRevit.SelectedIds(uidoc);
                if (now.Count == 0) return null;
                return RcRevit.ScanIds(uidoc.Document, had.Concat(now).Distinct().ToList(), log);
            }, (result, error) =>
            {
                if (error != null)
                {
                    SetStatus("Could not read the selection - tick Debug and press Copy debug", "Red");
                    return;
                }
                if (result == null)
                {
                    SetStatus("Nothing is selected in Revit - select elements there, then press + Selection", "Orange");
                    return;
                }
                ApplySelection((RcScan)result, "added");
            }, "Reading the Revit selection...");
        }

        private int PickedIdsCount()
        {
            return PickedIds().Count;
        }

        private void ShowPicked()
        {
            int n = PickedIds().Count;
            var t = Find<TextBlock>("PickedText");
            t.Text = n == 0 ? "none ticked" : n + " element" + (n == 1 ? "" : "s");
        }

        // ---------------------------------------------------------- preview and move

        private RcRequest Request(List<long> ids, bool move)
        {
            var req = new RcRequest
            {
                Ids = ids,
                Direction = Direction(),
                Anchor = RcSettings.Get("anchor"),
                GapMm = RcCore.ParseMm(RcSettings.Get("gap_mm"), 0),
                MaxMm = Math.Max(1.0, RcCore.ParseMm(RcSettings.Get("max_mm"), 5000)),
                Turn = RcSettings.Flag("turn") && RcCore.CanTurn(Direction()) && Direction() != RcCore.DirUp && Direction() != RcCore.DirDown,
                Targets = targetBoxes.Where(b => b.Value.IsChecked == true).Select(b => b.Key).ToList(),
                HostOn = Find<CheckBox>("HostCheck").IsChecked == true,
                Move = move,
                DocKey = scan.DocKey,
            };
            foreach (KeyValuePair<long, CheckBox> entry in linkBoxes)
                if (entry.Value.IsChecked == true) req.LinksOn.Add(entry.Key);
            return req;
        }

/// <summary>A press that cannot go ahead says why - in the status bar, large in the Preview card, and in the log.</summary>
        private void Refuse(string press, string why)
        {
            log.Add(press + " not sent: " + why);
            log.Write();
            SetStatus(why, "Orange");
            var summary = Find<TextBlock>("SummaryText");
            if (summary != null)
            {
                summary.Text = why;
                summary.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
            }
        }

        private void Cast(bool move)
        {
            string press = move ? "move" : "preview";
            List<long> ids;
            if (move)
            {
                ids = table.Rows.Cast<DataRow>().Where(r => r["use"] is bool && (bool)r["use"] && r["canuse"] is bool && (bool)r["canuse"])
                    .Select(r => (long)r["rid"]).ToList();
                if (ids.Count == 0)
                {
                    Refuse(press, previewed ? "No ticked rows to move" : "Press Preview first, then Move the ticked rows");
                    return;
                }
            }
            else
            {
                ids = PickedIds();
                if (ids.Count == 0)
                {
                    Refuse(press, "Nothing to move yet - select elements in Revit and press + Selection, or tick categories in column 4 (Elements to move)");
                    return;
                }
            }
            RcRequest req = Request(ids, move);
            log.Add(press + " pressed: " + req.Describe());
            if (req.Targets.Count == 0)
            {
                Refuse(press, "Tick at least one category to land on (2  Land on)");
                return;
            }
            if (!req.HostOn && req.LinksOn.Count == 0)
            {
                Refuse(press, "Tick This model or a link to look for surfaces in");
                return;
            }
            RcSettings.Save();
            Submit(move ? "move" : "preview", app => RcRevit.Run(app, req, log), (result, error) =>
            {
                log.Write();
                if (error != null)
                {
                    SetStatus("The cast failed - tick Debug and press Copy debug", "Red");
                    return;
                }
                var r = (RcResult)result;
                if (r.DocChanged)
                {
                    SetStatus(r.Note, "Orange");
                    Rescan();
                    return;
                }
                if (move) MergeRows(r.Rows);
                else FillRows(r.Rows);
                previewed = true;
                ShowSummary();
                if (move)
                {
                    string text = "Moved " + r.Moved + " element" + (r.Moved == 1 ? "" : "s")
                                  + (r.Short > 0 ? ", " + r.Short + " held back by their host (orange rows)" : "")
                                  + (r.Failed > 0 ? ", " + r.Failed + " refused" : "")
                                  + " in " + r.Ms + " ms - one undo step (Ctrl+Z in Revit)";
                    SetStatus(text, r.Failed > 0 || r.Short > 0 ? "Orange" : "Green");
                }
                else SetStatus("Preview of " + r.Rows.Count + " elements in " + r.Ms + " ms - nothing has moved yet", "Muted");
            }, move ? "Moving..." : "Casting...");
        }

        private void ClearRows()
        {
            table.Rows.Clear();
            previewed = false;
            Find<TextBlock>("EmptyHint").Visibility = Visibility.Visible;
            var summary = Find<TextBlock>("SummaryText");
            summary.Text = "Nothing previewed yet";
            summary.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
        }

        private void FillRows(List<RcRow> rows)
        {
            table.BeginLoadData();
            table.Rows.Clear();
            foreach (RcRow row in rows) AddRow(row);
            table.EndLoadData();
            Find<TextBlock>("EmptyHint").Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void MergeRows(List<RcRow> rows)
        {
            var byId = new Dictionary<long, DataRow>();
            foreach (DataRow r in table.Rows) byId[(long)r["rid"]] = r;
            foreach (RcRow row in rows)
            {
                DataRow existing;
                if (byId.TryGetValue(row.Id, out existing)) Put(existing, row);
                else AddRow(row);
            }
        }

        private void AddRow(RcRow row)
        {
            DataRow r = table.NewRow();
            Put(r, row);
            table.Rows.Add(r);
        }

        private static void Put(DataRow r, RcRow row)
        {
            r["use"] = row.Movable;
            r["canuse"] = row.Movable;
            r["id"] = row.Id.ToString();
            r["rid"] = row.Id;
            r["cat"] = row.Category;
            r["ft"] = row.FamilyType;
            r["level"] = row.Level;
            r["move"] = row.MoveText;
            r["mm"] = row.MoveMm;
            r["status"] = row.Status;
            r["state"] = row.State;
            r["hitid"] = row.HitId;
            r["hitlink"] = row.HitLink;
            r["hx"] = row.HitX;
            r["hy"] = row.HitY;
            r["hz"] = row.HitZ;
            r["tip"] = string.IsNullOrEmpty(row.Tip) ? (row.Hit.Length > 0 ? "Nearest: " + row.Hit : row.Status) : row.Tip;
        }

        private void TickRows(IEnumerable<DataRow> rows, bool on)
        {
            foreach (DataRow r in rows)
                if (r["canuse"] is bool && (bool)r["canuse"]) r["use"] = on;
            ShowSummary();
        }

        private void ShowSummary()
        {
            var rows = table.Rows.Cast<DataRow>().ToList();
            int ticked = rows.Count(r => r["use"] is bool && (bool)r["use"]);
            int moved = rows.Count(r => (string)r["state"] == "flipok");
            int there = rows.Count(r => (string)r["state"] == "" );
            int skipped = rows.Count(r => (string)r["state"] == "orange");
            int failed = rows.Count(r => (string)r["state"] == "red");
            var parts = new List<string>();
            if (moved > 0) parts.Add(moved + " moved");
            parts.Add(ticked + " ticked to move");
            if (there > 0) parts.Add(there + " already there");
            if (skipped > 0) parts.Add(skipped + " skipped or held back");
            if (failed > 0) parts.Add(failed + " refused");
            var summary = Find<TextBlock>("SummaryText");
            summary.Text = string.Join("   |   ", parts) + "   -   " + RcCore.DirectionLabel(Direction());
            summary.SetResourceReference(TextBlock.ForegroundProperty, ticked > 0 ? "GreenBrush" : moved > 0 ? "BlueBrush" : "OrangeBrush");
            var label = Find<TextBlock>("MoveLabel");
            if (label != null) label.Text = ticked > 0 ? "Move " + ticked : "Move";
        }

        /// <summary>
        /// Preview in 3D: the rows (all of them, or the highlighted ones) drawn in the tool's own 3D view - green to move,
        /// orange not, red refused, the elements they land on in blue - inside a section box round them.
        /// </summary>
        private void Preview3D()
        {
            List<DataRow> rows = grid.SelectedItems.OfType<DataRowView>().Select(v => v.Row).ToList();
            if (rows.Count < 2) rows = table.Rows.Cast<DataRow>().ToList();
            if (rows.Count == 0)
            {
                Refuse("preview 3d", "Press Preview first - Preview in 3D shows its result");
                return;
            }
            var items = rows.Select(r => new Rc3DItem
            {
                Id = (long)r["rid"],
                State = r["state"] as string ?? "",
                HitId = r["hitid"] is long ? (long)r["hitid"] : 0,
                HitLink = r["hitlink"] is long ? (long)r["hitlink"] : 0,
                HitX = r["hx"] is double ? (double)r["hx"] : double.NaN,
                HitY = r["hy"] is double ? (double)r["hy"] : double.NaN,
                HitZ = r["hz"] is double ? (double)r["hz"] : double.NaN,
            }).ToList();
            List<long> previous = new List<long>(last3D);
            string direction = Direction();
            log.Add("preview 3d pressed: " + items.Count + " rows, clearing " + previous.Count);
            string docKey = scan.DocKey;
            Submit("preview 3d", app =>
            {
                if (app.ActiveUIDocument == null || RcRevit.DocKey(app.ActiveUIDocument.Document) != docKey)
                    throw new InvalidOperationException("the active model is not the one listed");
                return RcRevit.Preview3D(app, items, previous, direction, log);
            }, (result, error) =>
            {
                log.Write();
                if (error != null)
                {
                    SetStatus("Preview in 3D failed - tick Debug and press Copy debug", "Red");
                    return;
                }
                var r = (Rc3DResult)result;
                last3D = r.Overridden;
                last3DView = r.ViewId;
                string text = "'" + r.ViewName + "': " + r.Green + " green, " + r.Orange + " orange"
                              + (r.Red > 0 ? ", " + r.Red + " red" : "") + ", " + r.Targets + " landing element" + (r.Targets == 1 ? "" : "s") + " blue";
                if (r.LinkedTargets > 0) text += " (+" + r.LinkedTargets + " link" + (r.LinkedTargets == 1 ? "" : "s") + " landed on, which Revit cannot colour)";
                if (r.Note.Length > 0) text += " - " + r.Note;
                SetStatus(text + ". Colours come off when Ray Cast closes", r.Note.Length > 0 ? "Orange" : "Green");
            }, "Drawing the 3D preview...");
        }

        private void SelectInRevit()
        {
            List<long> ids = grid.SelectedItems.OfType<DataRowView>().Select(v => (long)v.Row["rid"]).ToList();
            if (ids.Count == 0) ids = table.Rows.Cast<DataRow>().Select(r => (long)r["rid"]).ToList();
            if (ids.Count == 0)
            {
                SetStatus("Nothing to select - press Preview first", "Orange");
                return;
            }
            Submit("select", app =>
            {
                RcRevit.Select(app.ActiveUIDocument, ids);
                return ids.Count;
            }, (result, error) =>
            {
                if (error == null) SetStatus("Selected " + ids.Count + " element" + (ids.Count == 1 ? "" : "s") + " in Revit", "Green");
            }, "Selecting...");
        }

        // ---------------------------------------------------------- the event

        private void Submit(string name, Func<UIApplication, object> work, Action<object, string> done, string busyText)
        {
            if (busy)
            {
                SetStatus("Still working on the last request...", "Orange");
                return;
            }
            SetStatus(busyText, "Blue");
            if (!runner.Submit(name, work, done))
            {
                SetStatus("Revit refused the request - close any dialog in Revit and try again", "Red");
                log.Write();
            }
        }

        private void SetBusy(bool value)
        {
            busy = value;
            foreach (string name in new[] { "PreviewButton", "MoveButton", "RefreshButton", "SelectButton", "AddSelButton", "Preview3DButton" })
            {
                var b = Find<Button>(name);
                if (b != null) b.IsEnabled = !value;
            }
            try
            {
                Win.Cursor = value ? Cursors.Wait : null;
            }
            catch (Exception)
            {
            }
        }

        protected override void OnClosed()
        {
            Closed = true;
            // the 3D preview's colours are temporary: they come off as the window goes (housekeeping job, runs after close)
            if (last3D.Count > 0)
            {
                List<long> ids = new List<long>(last3D);
                long viewId = last3DView;
                try
                {
                    runner.Alive = false;
                    runner.Submit("clear 3d", app => RcRevit.Clear3D(app, viewId, ids, log), (result, error) => log.Write(), always: true);
                }
                catch (Exception err)
                {
                    log.Add("clear 3d on close failed: " + err.Message);
                }
                last3D.Clear();
            }
            runner.Alive = false;
            runner.OnBusy = null;
            runner.OnWatchdog = null;
            if (ReferenceEquals(Current, this)) Current = null;
            RcSettings.Save();
            log.Add("window closed");
            log.Write();
        }

        public void Show()
        {
            RevoChrome.OwnToRevit(Win, uiapp);
            RevoChrome.ReturnToRevitOnClose(Win, uiapp);
            Win.Show();
            log.Write();
        }

        public void BringBack()
        {
            try
            {
                if (Drawer.Parked) Drawer.Expand();
                if (Win.WindowState == WindowState.Minimized) Win.WindowState = WindowState.Normal;
                Win.Activate();
            }
            catch (Exception)
            {
            }
        }
    }
}
