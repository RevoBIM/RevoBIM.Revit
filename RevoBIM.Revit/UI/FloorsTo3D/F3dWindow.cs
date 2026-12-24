using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Helpers;
using RevoBIM.Tools.FloorsTo3D;

using Clipboard = System.Windows.Clipboard;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.FloorsTo3D
{
    internal static class F3dUi
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "BgBrush", "#3B4453" }, { "CardBrush", "#333B49" }, { "FieldBrush", "#2C3440" }, { "BarBrush", "#222933" },
            { "EdgeBrush", "#515C6B" }, { "WindowEdgeBrush", "#5C6878" }, { "TextBrush", "#F5F5F5" }, { "MutedBrush", "#9DA5B0" },
            { "BlueBrush", "#4FA3E3" }, { "OrangeBrush", "#E8912D" }, { "GreenBrush", "#3FA75A" }, { "GreenHoverBrush", "#4EC06D" },
            { "RedBrush", "#D9534F" }, { "SelectBrush", "#2D5B80" }, { "HoverBrush", "#414B5A" }, { "OrangeWashBrush", "#665341" },
            { "GreenWashBrush", "#365942" }, { "RedWashBrush", "#61424B" }, { "BlueWashBrush", "#3A556F" }, { "OnAccentBrush", "#FFFFFF" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "BgBrush", "#F3F3F5" }, { "CardBrush", "#FFFFFF" }, { "FieldBrush", "#FAFAFB" }, { "BarBrush", "#E6E6EA" },
            { "EdgeBrush", "#C9C9CF" }, { "WindowEdgeBrush", "#B5B5BC" }, { "TextBrush", "#1E1E22" }, { "MutedBrush", "#6A6A72" },
            { "BlueBrush", "#1B72BE" }, { "OrangeBrush", "#B96A12" }, { "GreenBrush", "#2E8546" }, { "GreenHoverBrush", "#379B53" },
            { "RedBrush", "#C0392B" }, { "SelectBrush", "#CFE3F5" }, { "HoverBrush", "#ECECF0" }, { "OrangeWashBrush", "#FBEBD6" },
            { "GreenWashBrush", "#DDF1E2" }, { "RedWashBrush", "#F8DCDA" }, { "BlueWashBrush", "#DCEAF8" }, { "OnAccentBrush", "#FFFFFF" },
        };

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.",
            ThemeFile = "RayCast.Layouts.Theme.xaml",
            IconResource = "RevoBIM.Resources.FloorsTo3D.icon.png",
            Version = F3dCore.Version,
            ThemeSetting = () => F3dSettings.Get("theme"),
            SetThemeSetting = s => { F3dSettings.Set("theme", s); F3dSettings.Save(); },
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = F3dLog.Add,
        };
    }

    /// <summary>
    /// The Floors to 3D window, shown modal. Left: the plan views to tick. Right: the settings every row follows, and a row
    /// per 3D view where any of them can be changed. It knows nothing of Revit: <c>make</c> does the work.
    /// </summary>
    internal sealed class F3dWindow : ThemedWindow
    {
        private sealed class Choice
        {
            public string Key, Text;
            public override string ToString() { return Text; }
        }

        private readonly F3dProject project;
        private readonly Action<IList<F3dRow>, F3dOptions> make;
        private readonly ObservableCollection<F3dRow> rows = new ObservableCollection<F3dRow>();
        private readonly DataGrid grid;
        private readonly ListBox list;
        private F3dOptions options;
        /// <summary>Set while the window itself changes several things, so the table is worked out once at the end.</summary>
        private bool filling;

        /// <summary>The 3D view to open once the window has closed; 0 for none.</summary>
        public long OpenId { get; private set; }

        public F3dWindow(F3dProject project, Action<IList<F3dRow>, F3dOptions> make) : base(F3dUi.Config, "FloorsTo3D.Layouts.FloorsTo3D.xaml")
        {
            this.project = project;
            this.make = make;
            grid = Find<DataGrid>("Table");
            list = Find<ListBox>("ViewList");
            SetText("ModelText", project.Title);
            F3dLog.Add("settings: " + F3dSettings.Describe());

            filling = true;
            FillSettings();
            grid.ItemsSource = rows;
            foreach (F3dView view in project.Views) view.Toggled = ViewsChanged;
            Wire();
            filling = false;
            ShowList();
            ViewsChanged();
        }

        // ---------------------------------------------------------- settings

        private void FillSettings()
        {
            foreach (string key in new[] { "PrefixBox=prefix", "TopBox=top_mm", "BottomBox=bottom_mm", "MarginBox=margin_mm", "GapBox=level_gap_mm", "NoLevelBox=no_level_above_mm" })
            {
                string[] pair = key.Split('=');
                var box = Find<TextBox>(pair[0]);
                box.Text = F3dSettings.Get(pair[1]);
                box.TextChanged += (s, a) => Changed(pair[1], box.Text);
            }
            Fill("SeparatorCombo", "separator", " - ", "dash  -", "_", "_", " ", "space", "", "nothing");
            Fill("NameByCombo", "name_by", F3dOptions.ByLevel, "Level name", F3dOptions.ByLevelAndElevation, "Level name and elevation",
                 F3dOptions.ByLevelAndView, "Level name and view name", F3dOptions.ByView, "View name");
            Fill("ExistsCombo", "if_exists", F3dOptions.Number, "Make a new one, numbered", F3dOptions.Update, "Update the existing view", F3dOptions.Skip, "Skip it");
            Fill("TopFromCombo", "top_from", F3dOptions.Above, "From the level above", F3dOptions.Own, "From the floor's own level");
            Fill("BottomFromCombo", "bottom_from", F3dOptions.Own, "From the floor's own level", F3dOptions.Below, "From the level below");
            Fill("ExtentCombo", "extent", F3dOptions.Crop, "The view's crop region", F3dOptions.Model, "The whole model");

            var template = Find<ComboBox>("TemplateCombo");
            template.ItemsSource = project.Templates;
            template.SelectedItem = project.Templates.FirstOrDefault(t => t.Name == F3dSettings.Get("template")) ?? project.Templates.FirstOrDefault();
            template.SelectionChanged += (s, a) =>
            {
                var picked = template.SelectedItem as F3dTemplate;
                if (picked != null) Changed("template", picked.Id < 0 ? "" : picked.Name);
            };

            var kind = Find<ComboBox>("KindCombo");
            kind.Items.Add("All plan views");
            foreach (string name in project.Views.Select(v => v.Kind).Distinct().OrderBy(k => k)) kind.Items.Add(name);
            kind.SelectedIndex = 0;
        }

        private void Fill(string combo, string setting, params string[] keysAndTexts)
        {
            var box = Find<ComboBox>(combo);
            for (int i = 0; i < keysAndTexts.Length; i += 2) box.Items.Add(new Choice { Key = keysAndTexts[i], Text = keysAndTexts[i + 1] });
            box.SelectedItem = box.Items.Cast<Choice>().FirstOrDefault(c => c.Key == F3dSettings.Get(setting)) ?? box.Items[0];
            box.SelectionChanged += (s, a) =>
            {
                var picked = box.SelectedItem as Choice;
                if (picked != null) Changed(setting, picked.Key);
            };
        }

        private void Changed(string setting, string value)
        {
            F3dSettings.Set(setting, value);
            Refresh();
        }

        /// <summary>The settings as numbers. A box that does not hold one is named, and nothing can be made until it does.</summary>
        private string ReadOptions()
        {
            string bad = null;
            Func<string, string, double> number = (key, label) =>
            {
                double? value = F3dCore.Number(F3dSettings.Get(key));
                if (value == null) bad = bad ?? label;
                return value ?? F3dCore.Number(F3dSettings.Default(key)).Value;
            };
            options = new F3dOptions
            {
                Prefix = F3dSettings.Get("prefix"), Separator = F3dSettings.Get("separator"), NameBy = F3dSettings.Get("name_by"),
                IfExists = F3dSettings.Get("if_exists"), Extent = F3dSettings.Get("extent"),
                TopFrom = F3dSettings.Get("top_from"), BottomFrom = F3dSettings.Get("bottom_from"),
                TopMm = number("top_mm", "Top"), BottomMm = number("bottom_mm", "Bottom"), MarginMm = number("margin_mm", "Sides"),
                LevelGapMm = number("level_gap_mm", "Ignore levels closer than"), NoLevelAboveMm = number("no_level_above_mm", "Height if no level above"),
                Template = Find<ComboBox>("TemplateCombo").SelectedItem as F3dTemplate,
            };
            return bad;
        }

        // ---------------------------------------------------------- the views and the table

        private void ShowList()
        {
            string kind = Find<ComboBox>("KindCombo").SelectedIndex > 0 ? (string)Find<ComboBox>("KindCombo").SelectedItem : null;
            string term = Find<TextBox>("SearchBox").Text;
            List<F3dView> shown = project.Views.Where(v => (kind == null || v.Kind == kind) && RevoChrome.MatchesText(v.Name + " " + v.Detail, term)).ToList();
            list.ItemsSource = shown;
            Find("ListHint").Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Tick(Action<List<F3dView>> change)
        {
            filling = true;
            try { change(((IEnumerable<F3dView>)list.ItemsSource).ToList()); }
            finally { filling = false; }
            ViewsChanged();
        }

        /// <summary>A row for every ticked view, in level order; rows already there keep what was typed in them.</summary>
        private void ViewsChanged()
        {
            if (filling) return;
            foreach (F3dRow gone in rows.Where(r => !r.View.On).ToList()) rows.Remove(gone);
            List<F3dView> on = project.Views.Where(v => v.On).ToList();
            for (int i = 0; i < on.Count; i++)
                if (i >= rows.Count || rows[i].View != on[i]) rows.Insert(i, new F3dRow(on[i], project) { Changed = Refresh });
            SetText("PickedText", on.Count == 0 ? "" : on.Count + " ticked");
            Refresh();
        }

        private void Refresh()
        {
            if (filling) return;
            string bad = ReadOptions();
            F3dCore.Refresh(rows, project, options);
            int ready = rows.Count(r => !r.Done && r.Plan != F3dPlan.None);
            int wrong = rows.Count(r => !r.Done && r["state"] == "red");
            Find("CreateButton").IsEnabled = ready > 0 && bad == null;
            SetText("CreateLabel", ready == 0 ? "Create 3D views" : ready == 1 ? "Create 1 3D view" : "Create " + ready + " 3D views");
            Find("EmptyHint").Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowOpen();
            if (bad != null) SetStatus("\"" + bad + "\" is not a number", "Red");
            else if (wrong > 0) SetStatus(wrong + (wrong == 1 ? " row needs" : " rows need") + " putting right and will be left out", "Orange");
            else SetStatus(project.Views.Count == 0 ? "This project has no plan views to build from" : "", "Muted");
        }

        private void ShowOpen()
        {
            var row = grid.SelectedItem as F3dRow;
            Find("OpenButton").IsEnabled = row != null && row.Done;
        }

        private void SetStatus(string text, string colour)
        {
            var status = Find<TextBlock>("StatusText");
            status.Text = text;
            status.SetResourceReference(TextBlock.ForegroundProperty, colour + "Brush");
        }

        // ---------------------------------------------------------- buttons

        private void Wire()
        {
            Find<TextBox>("SearchBox").TextChanged += (s, a) => ShowList();
            Find<ComboBox>("KindCombo").SelectionChanged += (s, a) => ShowList();
            On("TickAllButton", () => Tick(shown => shown.ForEach(v => v.On = true)));
            On("TickNoneButton", () => Tick(shown => shown.ForEach(v => v.On = false)));
            On("OnePerFloorButton", () => Tick(shown =>
            {
                foreach (IGrouping<F3dLevel, F3dView> floor in shown.GroupBy(v => v.Level))
                    if (!project.Views.Any(v => v.On && v.Level == floor.Key)) F3dCore.BestOfFloor(floor).On = true;
            }));
            On("ResetButton", () =>
            {
                foreach (F3dRow row in rows) row.Reset();
                Refresh();
            });
            On("OpenButton", OpenSelected);
            On("CreateButton", Create);
            On("CopyDebugButton", () =>
            {
                Clipboard.SetText(F3dLog.Text());
                SetStatus("Debug log copied", "Muted");
            });
            grid.SelectionChanged += (s, a) => ShowOpen();
            grid.PreviewMouseWheel += OnTableWheel;
        }

        private void On(string button, Action action)
        {
            Find<Button>(button).Click += (s, a) =>
            {
                try
                {
                    action();
                }
                catch (Exception err)
                {
                    F3dLog.Add(button + " failed: " + err);
                    SetStatus("Something went wrong: " + err.Message, "Red");
                }
            };
        }

        private void Create()
        {
            Refresh();
            F3dSettings.Save();
            F3dLog.Add("create: " + F3dSettings.Describe());
            Mouse.OverrideCursor = Cursors.Wait;
            try { make(rows, options); }
            finally { Mouse.OverrideCursor = null; }

            int made = 0, failed = 0;
            foreach (F3dRow row in rows)
            {
                if (row.Plan == F3dPlan.None) continue;
                if (!row.Done) { failed++; continue; }
                made++;
                if (row.Plan == F3dPlan.Create) project.Names3D.Add(row.FinalName);
                row.Plan = F3dPlan.None;   // done: not counted again by the next Create
            }
            // no Refresh here: it would write over the reasons the failed rows now show
            Find("CreateButton").IsEnabled = failed > 0;
            SetText("CreateLabel", failed > 0 ? "Try again" : "Create 3D views");
            if (grid.SelectedItem == null) grid.SelectedItem = rows.FirstOrDefault(r => r.Done);
            ShowOpen();
            SetStatus(made + (made == 1 ? " 3D view" : " 3D views") + " made" + (failed > 0 ? ", " + failed + " refused - see Status" : ". Tick more floors, or close"),
                      failed > 0 ? "Orange" : "Green");
        }

        private void OpenSelected()
        {
            var row = grid.SelectedItem as F3dRow;
            if (row == null || !row.Done) return;
            OpenId = row.MadeId;
            Win.Close();
        }

        /// <summary>The wheel scrolls the table; over a closed list it would otherwise change that row's level or template unseen.</summary>
        private void OnTableWheel(object sender, MouseWheelEventArgs args)
        {
            for (DependencyObject at = args.OriginalSource as Visual; at != null && at != grid; at = VisualTreeHelper.GetParent(at))
            {
                var combo = at as ComboBox;
                if (combo == null) continue;
                if (combo.IsDropDownOpen) return;
                args.Handled = true;
                grid.RaiseEvent(new MouseWheelEventArgs(args.MouseDevice, args.Timestamp, args.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = grid });
                return;
            }
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key != Key.Escape) return;
            var item = Keyboard.FocusedElement as DependencyObject;
            if (item is ComboBoxItem || (item is ComboBox && ((ComboBox)item).IsDropDownOpen)) return;   // Escape shuts the list first
            args.Handled = true;
            Win.Close();
        }

        protected override void OnClosed()
        {
            F3dSettings.Save();
            F3dLog.Write();
        }
    }
}
