using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.Helpers;
using RevoBIM.Tools.SchematicBuilder;

namespace RevoBIM.UI.SchematicBuilder
{
    /// <summary>
    /// The standards every schematic shares, on tabbed pages. Built in code from a list of fields: each field reads
    /// one settings key and writes it back when OK is pressed. Works on a copy; the caller keeps it on OK.
    /// </summary>
    internal sealed class SbSettingsWindow : SbDialog
    {
        private const string DefaultStyle = "(default)";

        public readonly SbSettings Edited;

        private readonly SbSnapshot model;
        private readonly List<Action> savers = new List<Action>();
        private readonly List<KeyValuePair<RadioButton, FrameworkElement>> pages = new List<KeyValuePair<RadioButton, FrameworkElement>>();
        private readonly StackPanel strip;
        private readonly Grid pageHost;

        public SbSettingsWindow(ThemedWindow owner, SbSettings settings, SbSnapshot model, string openPage = null)
            : base(owner, "Settings", null, 900, 640)
        {
            Edited = settings.Clone();
            this.model = model;

            Host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            strip = new StackPanel { Orientation = Orientation.Horizontal };
            var stripEdge = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 0, 0, 12), Child = strip };
            stripEdge.SetResourceReference(Border.BorderBrushProperty, "Edge");
            Host.Children.Add(stripEdge);
            pageHost = new Grid();
            Grid.SetRow(pageHost, 1);
            Host.Children.Add(pageHost);

            BuildGeneral();
            BuildViewNames();
            BuildRooms();
            BuildStyles();
            BuildLevels();
            BuildSpacing();
            BuildParameters();
            BuildLv();
            BuildSystems();

            KeyValuePair<RadioButton, FrameworkElement> first = pages.FirstOrDefault(p => (string)p.Key.Tag == openPage);
            (first.Key ?? pages[0].Key).IsChecked = true;

            Note("Saved to " + SbLogic.SettingsFile());
            AddButton("Cancel", null, () => Win.Close());
            AddButton("OK", "GreenBtn", () =>
            {
                foreach (Action save in savers) save();
                Accept();
            });
        }

        // ------------------------------------------------------------------ pages

        private StackPanel Page(string name)
        {
            var panel = new StackPanel { Margin = new Thickness(2, 0, 14, 0) };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel, Visibility = Visibility.Collapsed };
            var tab = new RadioButton { Content = new TextBlock { Text = name }, GroupName = "sb_settings_pages", Tag = name };
            tab.SetResourceReference(FrameworkElement.StyleProperty, "TabBtn");
            tab.Checked += (s, a) =>
            {
                foreach (KeyValuePair<RadioButton, FrameworkElement> page in pages)
                    page.Value.Visibility = ReferenceEquals(page.Key, tab) ? Visibility.Visible : Visibility.Collapsed;
            };
            strip.Children.Add(tab);
            pageHost.Children.Add(scroll);
            pages.Add(new KeyValuePair<RadioButton, FrameworkElement>(tab, scroll));
            return panel;
        }

        private static void Heading(Panel page, string text)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, page.Children.Count == 0 ? 0 : 14, 0, 8) };
            var tick = new Border();
            tick.SetResourceReference(FrameworkElement.StyleProperty, "TickBlue");
            var title = new TextBlock { Text = text };
            title.SetResourceReference(FrameworkElement.StyleProperty, "CardTitle");
            row.Children.Add(tick);
            row.Children.Add(title);
            page.Children.Add(row);
        }

        private static void Hint(Panel page, string text)
        {
            var block = new TextBlock { Text = text, Margin = new Thickness(1, 0, 0, 8) };
            block.SetResourceReference(FrameworkElement.StyleProperty, "Info");
            page.Children.Add(block);
        }

        private static void Row(Panel page, string label, FrameworkElement control, string tip, string unit = null)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var text = new TextBlock { Text = label };
            text.SetResourceReference(FrameworkElement.StyleProperty, "RowLabel");
            grid.Children.Add(text);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
            if (unit != null)
            {
                var unitText = new TextBlock { Text = unit, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                unitText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                Grid.SetColumn(unitText, 2);
                grid.Children.Add(unitText);
            }
            if (tip != null) grid.ToolTip = tip;
            page.Children.Add(grid);
        }

        private void Text(Panel page, string label, string key, string tip, double width = 380)
        {
            var box = new TextBox { Text = Edited.Get(key), Width = width };
            savers.Add(() => Edited.Set(key, box.Text.Trim()));
            Row(page, label, box, tip);
        }

        /// <summary>A number in paper millimetres (or a plain count): text that is not a number leaves the setting as it was.</summary>
        private void Number(Panel page, string label, string key, string tip, string unit = "mm on paper")
        {
            var box = new TextBox { Text = Edited.Get(key), Width = 90 };
            savers.Add(() =>
            {
                double value = SbLogic.ToDouble(box.Text.Replace(',', '.'), double.NaN);
                if (!double.IsNaN(value) && value >= 0) Edited.Set(key, SbLogic.Num(value));
            });
            Row(page, label, box, tip, unit);
        }

        private void Check(Panel page, string label, string key, string tip)
        {
            var box = new CheckBox { Content = label, IsChecked = Edited.On(key), Margin = new Thickness(0, 2, 0, 8), ToolTip = tip };
            savers.Add(() => Edited.Set(key, box.IsChecked == true ? "1" : "0"));
            page.Children.Add(box);
        }

        /// <summary>A fixed list: each option is (stored value, what is shown).</summary>
        private void Choice(Panel page, string label, string key, IList<KeyValuePair<string, string>> options, string tip, double width = 260)
        {
            var combo = new ComboBox { Width = width, ItemsSource = options.Select(o => o.Value).ToList() };
            string saved = Edited.Get(key);
            int at = options.ToList().FindIndex(o => o.Key == saved);
            combo.SelectedIndex = at < 0 ? 0 : at;
            savers.Add(() =>
            {
                if (combo.SelectedIndex >= 0) Edited.Set(key, options[combo.SelectedIndex].Key);
            });
            Row(page, label, combo, tip);
        }

        /// <summary>A name from the model (a line style, a text type), with "(default)" for none; a saved name this model lacks is kept.</summary>
        private void ModelName(Panel page, string label, string key, List<string> names, string tip)
        {
            var options = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("", DefaultStyle) };
            options.AddRange(names.Select(n => new KeyValuePair<string, string>(n, n)));
            string saved = Edited.Get(key);
            if (saved.Length > 0 && !names.Contains(saved)) options.Add(new KeyValuePair<string, string>(saved, saved + "   (not in this model)"));
            Choice(page, label, key, options, tip, 380);
        }

        private void Typed(Panel page, string label, string key, IEnumerable<string> offers, string tip)
        {
            var combo = new ComboBox { Width = 380, IsEditable = true, ItemsSource = offers.ToList(), Text = Edited.Get(key) };
            savers.Add(() => Edited.Set(key, (combo.Text ?? "").Trim()));
            Row(page, label, combo, tip);
        }

        private static List<KeyValuePair<string, string>> Options(params string[] valueThenLabel)
        {
            var list = new List<KeyValuePair<string, string>>();
            for (int i = 0; i + 1 < valueThenLabel.Length; i += 2) list.Add(new KeyValuePair<string, string>(valueThenLabel[i], valueThenLabel[i + 1]));
            return list;
        }

        // ------------------------------------------------------------------ the pages' fields

        private void BuildGeneral()
        {
            StackPanel page = Page("General");
            Heading(page, "The drawing");
            Number(page, "View scale  1 :", "scale", "The scale of the drafting view. Every distance in these settings is in millimetres on paper.", "");
            Choice(page, "Sheet size", "sheet_size", SbLogic.Sheets.Keys.Select(k => new KeyValuePair<string, string>(k, k)).ToList(),
                "The drawing is laid out to fit this sheet, landscape. Rows of rooms wrap at its width.", 90);
            Number(page, "Margin inside the sheet", "margin_mm", "Clear space kept inside the sheet edge");
            Heading(page, "After Create");
            Check(page, "Open the new view", "open_view", "Make the new drafting view the active view when it has been built");
            Choice(page, "Show the result", "show_results",
                Options("issues", "when there is something to check", "always", "always", "never", "only when the build fails"),
                "The result lists what was drawn and what needs checking: families with no room, boards with no circuit, items with nothing connected.");
        }

        private void BuildViewNames()
        {
            StackPanel page = Page("View names");
            Heading(page, "Name prefix of each schematic type");
            Hint(page, "A new view takes the prefix and the next free number: SCH_E_LV Schematic 1, SCH_E_LV Schematic 2, ...");
            foreach (SbTab tab in SbLogic.Tabs) Text(page, tab.Label, "name_" + tab.Key, null);
        }

        private void BuildRooms()
        {
            StackPanel page = Page("Rooms");
            Heading(page, "Which room an element belongs to");
            Choice(page, "Read the room from", "room_source",
                Options("room", "the room the element is in (host model, then links)", "element", "a parameter of the element itself"),
                "Elements whose room reads the same share one room box on their level.", 380);
            Typed(page, "Room parameter", "room_name_param", model.RoomParams, "The room parameter written in the room box: Name, Number, or any room parameter");
            Text(page, "Element parameter", "room_element_param", "Used when the room is read from the element: the instance or type parameter holding the room");
            Heading(page, "The room box");
            Number(page, "Offset around the items", "room_offset_mm", "Clear space between the items of a room and its box");
            Number(page, "Room text, from the left", "room_text_dx_mm", "Where the room's name starts, from the box's top left corner");
            Number(page, "Room text, from the top", "room_text_dy_mm", null);
        }

        private void BuildStyles()
        {
            StackPanel page = Page("Styles");
            Heading(page, "Line styles");
            ModelName(page, "Level lines", "level_line_style", model.LineStyles, null);
            ModelName(page, "Room boxes", "room_line_style", model.LineStyles, null);
            Heading(page, "Text types");
            ModelName(page, "Level names", "level_text_type", model.TextTypes, null);
            ModelName(page, "Room names", "room_text_type", model.TextTypes, null);
            ModelName(page, "Feeder and riser labels", "line_text_type", model.TextTypes, "(default): the room text type");
            Hint(page, "The line styles of the LV feeders and of each system's risers are on the LV and Systems pages.");
        }

        private void BuildLevels()
        {
            StackPanel page = Page("Levels");
            Heading(page, "Level lines");
            Choice(page, "Level label", "level_label", SbLogic.LevelLabelFormats.Select(f => new KeyValuePair<string, string>(f, f)).ToList(),
                "{name} is the level's name, {abbr} its abbreviation from the table below");
            Hint(page, "Untick a level to leave its line off the drawing. Equipment on an unticked level is not drawn and is listed in the result. " +
                       "The abbreviation is also what the {level_abbr} token writes.");

            List<SbLogic.LevelRow> rows = SbLogic.LevelRows(Edited, model.Levels.Select(l => l.Name));
            var inputs = new List<KeyValuePair<CheckBox, TextBox>>();
            foreach (SbLogic.LevelRow row in rows)
            {
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var tick = new CheckBox { Content = row.Name, IsChecked = row.Include, VerticalAlignment = VerticalAlignment.Center };
                var abbr = new TextBox { Text = row.Abbr, Width = 110 };
                Grid.SetColumn(abbr, 1);
                grid.Children.Add(tick);
                grid.Children.Add(abbr);
                page.Children.Add(grid);
                inputs.Add(new KeyValuePair<CheckBox, TextBox>(tick, abbr));
            }
            if (rows.Count == 0) Hint(page, "This model has no levels.");
            savers.Add(() =>
            {
                // the table is shared by every project: rows for levels this model does not have are kept
                var here = new HashSet<string>(rows.Select(r => r.Name));
                List<string[]> all = SbLogic.DecodeRows(Edited.Get("levels"), 3).Where(r => !here.Contains(r[0])).ToList();
                for (int i = 0; i < rows.Count; i++)
                    all.Add(new[] { rows[i].Name, SbLogic.CleanName(inputs[i].Value.Text), inputs[i].Key.IsChecked == true ? "1" : "0" });
                Edited.Set("levels", SbLogic.EncodeRows(all));
            });
        }

        private void BuildSpacing()
        {
            StackPanel page = Page("Spacing");
            Heading(page, "Between things on the drawing");
            Number(page, "Between items in a room", "item_gap_mm", null);
            Number(page, "Between rooms", "room_gap_mm", null);
            Number(page, "Above a level line", "level_clear_mm", "Clear space between a level line and the rooms standing on it");
            Number(page, "Around text", "text_gap_mm", null);
            Hint(page, "LV and system drawings add their own clearances for the lines: see the LV and Systems pages.");
        }

        private void BuildParameters()
        {
            StackPanel page = Page("Parameters");
            Heading(page, "The shared list: written from each model element onto its detail item");
            var box = new TextBox
            {
                AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 170, VerticalContentAlignment = VerticalAlignment.Top,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Text = string.Join("\n", SbLogic.ParseTransfer(Edited.Get("transfer")).Select(p => p.Key + " => " + p.Value)),
            };
            page.Children.Add(box);
            savers.Add(() => Edited.Set("transfer",
                string.Join(SbLogic.Rec, SbLogic.ParseTransfer(box.Text).Select(p => SbLogic.CleanName(p.Key) + SbLogic.Fld + SbLogic.CleanName(p.Value)))));
            Hint(page, "\nOne pair per line:  model parameter => detail item parameter.  The left side can also be a token, or text with tokens in it:\n" +
                       string.Join("  ", SbLogic.Tokens) +
                       "\n{supply_from} {circuit} {rating} {wire} {load} are the circuit feeding a board (LV); {systems} the systems an item is drawn on. " +
                       "An equipment row can use a template instead of this list, or write nothing.");
            Heading(page, "Marrying");
            Text(page, "Link parameter on detail items", "link_param",
                "Each detail item drawn gets the id of its model element here. The Married Element List reads it back.");
        }

        private void BuildLv()
        {
            StackPanel page = Page("LV");
            Heading(page, "Feeders");
            Text(page, "Feeder label", "lv_feeder_label",
                "Written beside each feeder, from the circuit it stands for. Parts are separated by commas; a part with nothing to show is left out.\n" +
                "Tokens: {number} {name} {rating} {poles} {wire} {wire_type} {load} {current} {length} {vd} {from} {to}, or {a circuit parameter's name}.\n" +
                "Empty: no labels.");
            ModelName(page, "Feeder line style", "lv_circuit_line_style", model.LineStyles, "(default): the level line style");
            Number(page, "Between lines leaving a board", "lv_line_gap_mm", "Feeders leave the top of a board this far apart; the board's slot is widened to fit them");
            Number(page, "First jog above a level line", "lv_jog_mm", "Where a feeder turns towards the board it feeds");
            Number(page, "Between jogs", "lv_jog_step_mm", null);
            Number(page, "Clear of a passing feeder", "lv_lane_clear_mm", "A board is moved aside by this much rather than have a feeder pass through it");
            Number(page, "Above a level line", "lv_level_clear_mm", "Room for the jogs under the boards of a level");
            Number(page, "Between rows on a level", "lv_row_gap_mm", "A board fed from its own level sits a row above the board feeding it");
            Heading(page, "Stretching boards");
            Check(page, "Stretch the Main LV board across its outgoing ways", "lv_stretch_main",
                "Needs a line based detail item for the main board. Other boards are stretched through the 'Stretch by' parameter of their equipment row.");
            Number(page, "Overhang past the outer lines", "lv_stretch_over_mm", null);
        }

        private void BuildSystems()
        {
            StackPanel page = Page("Systems");
            Heading(page, "Risers and branches (Ventilation, Drainage, Rainwater, Water Services)");
            Text(page, "Riser label", "net_label",
                "Written up the foot of each riser. Parts are separated by commas; a part with nothing to show is left out.\n" +
                "Tokens: {system} {type} {class} {abbr} {count}, or {a system parameter's name}. Empty: no labels.");
            Number(page, "Between risers", "net_riser_gap_mm", "The risers stand side by side at the left of the drawing, one per network");
            Number(page, "Between two lines into one item", "net_stub_gap_mm", "An item on two networks (supply and extract) gets a slot wide enough for both");
            Number(page, "Branch under a row of rooms", "net_jog_mm", "How far under the rooms the first branch runs");
            Number(page, "Between branches", "net_jog_step_mm", null);
            Heading(page, "Line style of each schematic type");
            foreach (SbTab tab in SbLogic.Tabs)
                if (tab.Kind != "lv") ModelName(page, tab.Label, "net_line_style_" + tab.Key, model.LineStyles, "(default): the level line style");
        }
    }
}
