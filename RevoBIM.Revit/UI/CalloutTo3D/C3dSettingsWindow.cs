using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.Revit.DB;
using RevoBIM.Tools.CalloutTo3D;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using Panel = System.Windows.Controls.Panel;
using Path = System.Windows.Shapes.Path;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.CalloutTo3D
{
    /// <summary>One field of a settings group: kind, setting key, label, and the choices or list it draws from.</summary>
    internal sealed class C3dField
    {
        public string Kind;
        public string Key;
        public string Label;
        public string List;
        public string[][] Choices;

        public static C3dField Note(string text) { return new C3dField { Kind = "note", Key = "", Label = text }; }
        public static C3dField Check(string key, string label) { return new C3dField { Kind = "check", Key = key, Label = label }; }
        public static C3dField Text(string key, string label) { return new C3dField { Kind = "text", Key = key, Label = label }; }
        public static C3dField Int(string key, string label) { return new C3dField { Kind = "int", Key = key, Label = label }; }
        public static C3dField Float(string key, string label) { return new C3dField { Kind = "float", Key = key, Label = label }; }

        public static C3dField Choice(string key, string label, params string[][] choices)
        {
            return new C3dField { Kind = "choice", Key = key, Label = label, Choices = choices };
        }

        public static C3dField Combo(string kind, string key, string label, string list)
        {
            return new C3dField { Kind = kind, Key = key, Label = label, List = list };
        }
    }

    internal sealed class C3dGroup
    {
        public string Key, Name, Icon, Blurb;
        public C3dField[] Fields;
    }

    /// <summary>
    /// Callout to 3D - the settings window. Port of c3d_settings.py: groups down a rail on the left, the fields for the
    /// chosen group built in code on the right. A secondary window, so no easter egg on its logo.
    /// </summary>
    internal sealed class C3dSettingsWindow
    {
        public const string Blank = "(the project default)";
        public const string BlankVp = "(the default viewport type)";

        private static readonly Dictionary<string, string> Icons = new Dictionary<string, string>
        {
            { "views", "M 8,1 L 15,5 L 8,9 L 1,5 Z M 1,9 L 8,13 L 15,9" },
            { "3d", "M 8,1 L 14,4.5 L 14,11.5 L 8,15 L 2,11.5 L 2,4.5 Z M 8,1 L 8,8 M 2,4.5 L 8,8 L 14,4.5" },
            { "sections", "M 1,6 L 15,6 M 4,6 L 4,10 M 12,6 L 12,10 M 1,13 L 15,13" },
            { "naming", "M 2,2 L 9,2 L 14,8 L 9,14 L 2,14 Z M 5,7 L 6,7" },
            { "sheets", "M 3,1 L 13,1 L 13,15 L 3,15 Z M 5,4 L 11,4 M 5,7 L 11,7 M 5,10 L 9,10" },
            { "layout", "M 1,2 L 7,2 L 7,7 L 1,7 Z M 9,2 L 15,2 L 15,7 L 9,7 Z M 1,9 L 7,9 L 7,14 L 1,14 Z M 9,9 L 15,9 L 15,14 L 9,14 Z" },
            { "viewports", "M 1,3 L 15,3 L 15,13 L 1,13 Z M 1,6 L 15,6" },
            { "push", "M 1,8 L 9,8 M 6,5 L 9,8 L 6,11 M 11,2 L 15,2 L 15,14 L 11,14" },
            { "appearance", "M 8,1 A 7,7 0 1 1 8,15 A 7,7 0 1 1 8,1 Z M 8,1 L 8,15" },
            { "finding", "M 2,2 L 7,2 L 7,7 L 2,7 Z M 7,4.5 L 10,4.5 M 11,7 A 3,3 0 1 1 11,13 A 3,3 0 1 1 11,7 Z M 13.2,12.2 L 15,14" },
        };

        private static string[] P(string value, string label) { return new[] { value, label }; }

        public static readonly C3dGroup[] Groups =
        {
            new C3dGroup
            {
                Key = "finding", Name = "Finding callouts", Icon = "finding", Blurb = "how the table works out what is a callout",
                Fields = new[]
                {
                    C3dField.Choice("scan_scope", "Look at", P("plans", "plan views only - fastest"), P("plans_sections", "plans, sections, elevations and details"),
                                    P("every", "every view in the project - slowest")),
                    C3dField.Note("A callout of a plan is a plan view and a detail callout is a section view, so the first two cover every callout there is. Asking every " +
                                  "view in the project, one call at a time, is what makes the tool slow to open on a big model."),
                    C3dField.Check("route_viewer", "Read the view markers drawn in the parent views (fast) - a plan with a marker is a callout"),
                    C3dField.Check("route_marker", "Read the callout marker elements (fast)"),
                    C3dField.Check("route_type", "Match the view's own view family type name (fast)"),
                    C3dField.Check("route_reference", "Ask the views what callouts they carry (slow)"),
                    C3dField.Check("route_reference_always", "Run the slow one even when the others found something"),
                    C3dField.Note("The order is a speed decision. The marker route is a quick filter over one category and the type route is one cached read per view; " +
                                  "asking every view what callouts it carries is an API call per view, and on a real model that is the whole of the wait to open the " +
                                  "tool. So it runs last, and only when the other two came back empty. It is the only route that fills in the Cut in column, so tick " +
                                  "the box above if that column matters more than the wait."),
                    C3dField.Text("type_contains", "That name contains"),
                    C3dField.Note("Comma separated, and any one of them matching is enough. This is the route that answers a model where the first two come back " +
                                  "empty - set it to whatever the callout view family types are actually called. When nothing is found at all, the status line " +
                                  "reads out the type names that are in the model so the token can be set from what is there rather than guessed."),
                    C3dField.Note("The first two routes are callout-only by construction. The third is only as good as the naming, and 'Every cropped view' in the " +
                                  "main window is a last resort that makes no claim at all - a row from it says so."),
                },
            },
            new C3dGroup
            {
                Key = "views", Name = "Views and templates", Icon = "views", Blurb = "what the new views are built from",
                Fields = new[]
                {
                    C3dField.Combo("combo3d", "3d_view_family_type", "3D view family type", "vft3d"),
                    C3dField.Combo("combo3d", "3d_template", "3D view template", "tpl3d"),
                    C3dField.Combo("combosec", "sec_view_family_type", "Section view family type", "vftsec"),
                    C3dField.Combo("combosec", "sec_template", "Section view template", "tplsec"),
                    C3dField.Check("template_follows_type", "Picking a view family type offers its own template"),
                    C3dField.Check("template_list_all", "Offer every view template, not only the matching kind"),
                    C3dField.Note("A template filed under Detail or Elevation applies to a section perfectly well, so all three are offered as section templates. " +
                                  "The offered template is a starting point - pick any other and it stays."),
                    C3dField.Choice("view_scale_rule", "New views take", P("match_callout", "the callout's own scale"), P("fixed", "a fixed scale")),
                    C3dField.Int("view_scale_fixed", "That fixed scale, 1:"),
                    C3dField.Note("A blank template box means the view family type's own default template, which is what Revit itself would apply."),
                },
            },
            new C3dGroup
            {
                Key = "3d", Name = "The 3D view", Icon = "3d", Blurb = "the section box cut from the callout",
                Fields = new[]
                {
                    C3dField.Float("3d_bottom_offset_mm", "Cut the box bottom below the bottom by (mm)"),
                    C3dField.Choice("3d_top_rule", "The box is cut", P("view_range", "to the callout's own view range"), P("next_level", "from the level to the level above"),
                                    P("fixed", "from the level to a fixed height"), P("callout", "to the callout's own view depth")),
                    C3dField.Note("The view range is what the callout plan actually shows, so the 3D box and the sections show the same thing the callout does. A " +
                                  "plane set to unlimited says nothing useful, and the level rule is used instead."),
                    C3dField.Float("3d_top_fixed_mm", "That fixed height (mm)"),
                    C3dField.Float("3d_top_offset_mm", "Move the box top off the top by (mm)"),
                    C3dField.Note("The top offset is measured from the top of the view range or the level above. Negative stops the box short of it, which is what " +
                                  "keeps the slab over it out of the view; positive pushes it through. It is not applied to the fixed height, which already says " +
                                  "where the top goes."),
                    C3dField.Float("3d_xy_margin_mm", "Section box crop offset - grow it past the callout in X and Y by (mm)"),
                    C3dField.Choice("3d_orientation", "Point the view from the", P("se_iso", "south east"), P("sw_iso", "south west"), P("ne_iso", "north east"),
                                    P("nw_iso", "north west"), P("keep", "leave Revit's own default")),
                    C3dField.Float("3d_pitch_degrees", "Looking down at this angle (degrees)"),
                    C3dField.Note("The compass corner says which side the camera stands on and the angle says how far above the callout it stands - 35 is the true " +
                                  "isometric, where a cube's three faces come out equal. It always looks down."),
                    C3dField.Check("3d_crop_tight", "Crop the view tight round the section box"),
                    C3dField.Float("3d_crop_margin_mm", "With this much air round it (mm)"),
                    C3dField.Check("3d_crop_active", "Crop the view (ie \"do not crop view\" off)"),
                    C3dField.Check("3d_crop_visible", "Show the crop region"),
                    C3dField.Note("The crop is pulled in before the view is placed, so the viewport is exactly the size of the callout rather than whatever Revit " +
                                  "thinks is visible."),
                    C3dField.Check("3d_section_box_visible", "Show the section box in the view"),
                },
            },
            new C3dGroup
            {
                Key = "sections", Name = "Sections", Icon = "sections", Blurb = "defaults for the array; the main window overrides them per callout",
                Fields = new[]
                {
                    C3dField.Int("sec_x_count", "X axis sections to start with"),
                    C3dField.Int("sec_y_count", "Y axis sections to start with"),
                    C3dField.Float("sec_depth_mm", "Cut depth (mm)"),
                    C3dField.Note("The sections are cut over exactly the same band as the 3D section box - the bottom and the top come from the 3D group, so what " +
                                  "the 3D shows and what the sections cut cannot disagree."),
                    C3dField.Choice("sec_top_rule", "The top of a section is", P("match_3d", "the same as the 3D box"), P("fixed", "a fixed height above the level")),
                    C3dField.Float("sec_side_margin_mm", "Run the section past the callout by (mm)"),
                    C3dField.Float("sec_below_mm", "Sections reach below the bottom level by (mm)"),
                    C3dField.Float("sec_above_mm", "Sections reach above the top of the band by (mm)"),
                    C3dField.Text("sec_scale", "Section scale, e.g. 1:20 - blank for the same as the other views; a template that holds the scale wins"),
                    C3dField.Text("3d_scale", "3D scale, e.g. 1:50 - blank for the same as the other views"),
                    C3dField.Text("callout_scale", "Callout scale, e.g. 1:20 - blank to keep its own"),
                    C3dField.Check("sec_crop_grids", "Cut the grids in each section down to its crop"),
                    C3dField.Float("sec_grid_inset_mm", "Stop the grid ends this far inside the crop (mm)"),
                    C3dField.Check("sec_tag_rooms", "Tag the rooms each section cuts that are not tagged"),
                    C3dField.Text("sec_room_tag_type", "Room tag (Family : Type, blank for the default)"),
                    C3dField.Float("sec_room_tag_lift_mm", "Room tag height above the floor (mm)"),
                    C3dField.Check("sec_flip_x", "Turn the X axis sections round"),
                    C3dField.Check("sec_flip_y", "Turn the Y axis sections round"),
                    C3dField.Check("sec_title_on_sheet", "Write the axis label as the title on sheet"),
                    C3dField.Text("sec_title_pattern", "That label reads"),
                    C3dField.Note("Tokens: {label} is X1, X2, Y1 and so on, {axis} is just X or Y, {callout} is the callout name. The axis also goes into the view name."),
                    C3dField.Check("sec_far_clip_active", "Clip the far side at the cut depth"),
                },
            },
            new C3dGroup
            {
                Key = "naming", Name = "Naming", Icon = "naming", Blurb = "new view names and the callout rename",
                Fields = new[]
                {
                    C3dField.Text("view_name_pattern", "New view name"),
                    C3dField.Text("kind_token_3d", "The {kind} token for a 3D"),
                    C3dField.Text("kind_token_section", "The {kind} token for a section"),
                    C3dField.Check("rename_callouts", "Rename the callout as well"),
                    C3dField.Text("callout_rename_pattern", "Callout name"),
                    C3dField.Choice("abbrev_source", "The abbreviation comes from", P("callout", "the callout's own view template"), P("new_template", "the new view's template")),
                    C3dField.Text("abbrev_stopwords", "Words dropped from an abbreviation"),
                    C3dField.Int("abbrev_max_tokens", "Most words kept in an abbreviation"),
                    C3dField.Choice("abbrev_case", "Abbreviation case", P("camel", "camel case"), P("as_is", "as written"), P("upper", "upper case")),
                    C3dField.Check("abbrev_drop_numeric", "Drop numbers from an abbreviation"),
                    C3dField.Choice("level_token", "The {level} token is", P("name", "the level's full name"), P("short", "the shortest useful part of it")),
                    C3dField.Note("Tokens: {kind} {level} {abbrev} {callout} {n} {nn}. {n} counts up until the name is free."),
                },
            },
            new C3dGroup
            {
                Key = "sheets", Name = "Sheets", Icon = "sheets", Blurb = "numbering, naming and paper size",
                Fields = new[]
                {
                    C3dField.Text("sheet_number_pattern", "Sheet number"),
                    C3dField.Text("title_gap_mm", "Viewport titles this far under the view (mm, sheet) - blank leaves them where Revit puts them"),
                    C3dField.Int("sheet_number_start", "Start numbering at"),
                    C3dField.Text("sheet_name_pattern", "Sheet name"),
                    C3dField.Choice("after_run", "Once the run has finished", P("ask", "ask whether to open the new sheets"), P("always", "open them without asking"),
                                    P("never", "leave them closed")),
                    C3dField.Choice("sheet_group_rule", "One sheet per", P("per_callout", "callout"), P("per_level", "level")),
                    C3dField.Text("sheet_sizes", "Paper sizes offered"),
                    C3dField.Text("sheet_size_default", "Default paper size"),
                    new C3dField { Kind = "sizemap", Key = "sheet_titleblocks", Label = "Title block family and type, per size" },
                    C3dField.Note("One row per paper size offered above. Left is the family, right is the type within it. Leave a row blank and the first title " +
                                  "block whose name carries that size is used."),
                    C3dField.Choice("callout_on_sheet", "A callout already on a sheet", P("report", "is left where it is and reported"),
                                    P("duplicate", "is duplicated with detailing and placed")),
                    C3dField.Note("Tokens: {level} {abbrev} {callout} {n} {nn} {nnn} in the number, and {d} for the detail count in the name."),
                },
            },
            new C3dGroup
            {
                Key = "layout", Name = "Sheet layout", Icon = "layout", Blurb = "where the viewports land",
                Fields = new[]
                {
                    C3dField.Float("sheet_margin_left_mm", "Left margin (mm)"),
                    C3dField.Float("sheet_margin_right_mm", "Right margin, clear of the title strip (mm)"),
                    C3dField.Float("sheet_margin_top_mm", "Top margin (mm)"),
                    C3dField.Float("sheet_margin_bottom_mm", "Bottom margin (mm)"),
                    C3dField.Float("sheet_gap_mm", "Gap between the plan and the 3D (mm)"),
                    C3dField.Float("section_gap_mm", "Gap between the sections (mm)"),
                    C3dField.Float("section_min_gap_mm", "Squeeze that gap to no less than (mm)"),
                    C3dField.Float("layout_pad_mm", "Clear air round every viewport (mm)"),
                    C3dField.Note("The X sections go down the left of the sheet under the plan and the Y sections down the right under the 3D, each stacked " +
                                  "below the last. The gap is squeezed to fit as many in as will go; when they still run past the bottom they carry on below it " +
                                  "and the sheet is flagged for a manual review rather than a view being shrunk or dropped."),
                },
            },
            new C3dGroup
            {
                Key = "viewports", Name = "Viewport types", Icon = "viewports", Blurb = "the title bar each placed view gets",
                Fields = new[]
                {
                    C3dField.Combo("combovp", "vp_type_callout", "The callout", "vp"),
                    C3dField.Combo("combovp", "vp_type_3d", "The 3D", "vp"),
                    C3dField.Combo("combovp", "vp_type_section", "Each section", "vp"),
                    C3dField.Note("The list is every viewport type in the project. Blank means the type Revit would place by default."),
                },
            },
            new C3dGroup
            {
                Key = "push", Name = "Sheet name push", Icon = "push", Blurb = "the sheet name split into sheet parameters",
                Fields = new[]
                {
                    C3dField.Check("push_enabled", "Push the sheet name into parameters"),
                    C3dField.Text("push_separator", "Split the name on"),
                    new C3dField { Kind = "paramrows", Key = "push_params", Label = "Parameters, in order" },
                    C3dField.Check("push_overwrite", "Overwrite a value already there"),
                    C3dField.Check("push_prove", "Read every value back to prove it landed"),
                    C3dField.Note("The first piece of the name goes in the first parameter, the second in the second, and so on. Spare pieces are reported."),
                },
            },
            new C3dGroup
            {
                Key = "appearance", Name = "Appearance", Icon = "appearance", Blurb = "theme and reporting",
                Fields = new[]
                {
                    C3dField.Choice("theme", "Theme", P("auto", "follow Revit's canvas theme"), P("dark", "dark"), P("light", "light")),
                    C3dField.Choice("results", "Show the results window", P("needed", "only when something needs a look"), P("always", "always"), P("never", "never")),
                    C3dField.Check("remember_size", "Remember the window size"),
                },
            },
        };

        /// <summary>A shown control and how to read it back.</summary>
        private sealed class Record
        {
            public string Kind;
            public FrameworkElement Control;
            public string[][] Choices;
            public string Blank;
            public List<string> Chosen;
            public Action ReadBack;
            public Dictionary<string, ComboBox[]> SizeCombos;
        }

        private readonly Document _doc;
        public Dictionary<string, string> Values;
        private readonly Action<Dictionary<string, string>> _onApply;
        private Dictionary<string, Record> _controls = new Dictionary<string, Record>();
        private Dictionary<string, ComboBox> _combos = new Dictionary<string, ComboBox>();
        private readonly List<KeyValuePair<ComboBox, string>> _followPairs = new List<KeyValuePair<ComboBox, string>>();
        private readonly Dictionary<string, Button> _groupButtons = new Dictionary<string, Button>();
        private string _current = Groups[0].Key;
        private string _palette;
        private readonly Dictionary<string, List<string>> _lists;
        private List<NamedItem> _blocks = new List<NamedItem>();
        public readonly Window Window;
        private readonly C3dChrome _chrome;

        public C3dSettingsWindow(Document doc, Dictionary<string, string> settings, Action<Dictionary<string, string>> onApply, Window owner)
        {
            _doc = doc;
            Values = new Dictionary<string, string>(settings ?? C3dCore.LoadSettings());
            _onApply = onApply;
            _palette = C3dTheme.Resolve(Values);
            _lists = ReadLists();

            Window = C3dXaml.LoadWindow("CalloutTo3DSettings.xaml", _palette);
            ((TextBlock)Find("VersionText")).Text = "v" + C3dCore.Version;
            C3dXaml.SetIcon(Find("LogoImage"));
            _chrome = new C3dChrome(Window, Find("HeaderBar") as Border, Find("GripGrid") as Grid, Find("ShrinkButton") as Button);

            ((Button)Find("CloseButton")).Click += (s, e) => Cancel();
            ((Button)Find("CancelButton")).Click += (s, e) => Cancel();
            ((Button)Find("ApplyButton")).Click += (s, e) => Apply();
            ((Button)Find("ResetButton")).Click += (s, e) => Reset();
            ((Button)Find("ThemeChip")).Click += (s, e) => CycleTheme();
            ((Button)Find("FullScreenButton")).Click += (s, e) => _chrome.ToggleFullScreen();
            UpdateThemeChip();

            BuildRail();
            ShowGroup(_current);
            C3dUi.SetOwner(Window, owner);
        }

        private object Find(string name) { return Window.FindName(name); }

        private T Res<T>(string key) where T : class { return Window.TryFindResource(key) as T; }

        private Dictionary<string, List<string>> ReadLists()
        {
            var output = new Dictionary<string, List<string>>();
            foreach (string key in new[] { "vft3d", "tpl3d", "vftsec", "tplsec", "tplall", "vp", "tb", "tbfam", "params" }) output[key] = new List<string>();
            if (_doc == null) return output;
            try
            {
                output["vft3d"] = C3dModel.ViewFamilyTypes(_doc, ViewFamily.ThreeDimensional).Select(i => i.Name).ToList();
                output["vftsec"] = C3dModel.ViewFamilyTypes(_doc, ViewFamily.Section).Select(i => i.Name).ToList();
                var templateCache = new Dictionary<string, List<NamedItem>>();
                output["tpl3d"] = C3dModel.ViewTemplates(_doc, "3d", templateCache).Select(i => i.Name).ToList();
                output["tplall"] = C3dModel.ViewTemplates(_doc, null, templateCache).Select(i => i.Name).ToList();
                output["tplsec"] = C3dModel.ViewTemplates(_doc, "section", templateCache).Select(i => i.Name).ToList();
                output["vp"] = C3dModel.ViewportTypes(_doc).Select(i => i.Name).ToList();
                _blocks = C3dModel.TitleBlocks(_doc);
                output["tb"] = _blocks.Select(i => i.Name).ToList();
                output["tbfam"] = _blocks.Where(b => b.Family.Length > 0).Select(b => b.Family).Distinct()
                                         .OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
                output["params"] = C3dModel.SheetParameters(_doc);
            }
            catch (Exception err)
            {
                C3dCore.Log("settings list read failed: " + err.Message);
            }
            return output;
        }

        private List<string> ListOf(string key)
        {
            List<string> list;
            return _lists.TryGetValue(key ?? "", out list) ? list : new List<string>();
        }

        private UIElement Icon(string key)
        {
            var shape = new Path();
            try
            {
                string data;
                if (!Icons.TryGetValue(key, out data)) data = Icons["views"];
                shape.Data = Geometry.Parse(data);
            }
            catch (Exception)
            {
                return null;
            }
            shape.Width = 17;
            shape.Height = 17;
            shape.Stretch = Stretch.Uniform;
            shape.StrokeThickness = 1.2;
            shape.Stroke = Res<Brush>("BlueBrush");
            shape.VerticalAlignment = VerticalAlignment.Center;
            return shape;
        }

        private void BuildRail()
        {
            var rail = (Panel)Find("GroupRail");
            rail.Children.Clear();
            foreach (C3dGroup group in Groups)
            {
                var button = new Button { Tag = group.Key };
                var style = Res<Style>("RailButton");
                if (style != null) button.Style = style;
                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                UIElement icon = Icon(group.Icon);
                if (icon != null) panel.Children.Add(icon);
                panel.Children.Add(new TextBlock { Text = group.Name, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                button.Content = panel;
                button.Click += (s, e) =>
                {
                    Collect();
                    ShowGroup(Convert.ToString(((Button)s).Tag));
                };
                rail.Children.Add(button);
                _groupButtons[group.Key] = button;
            }
        }

        private void MarkRail()
        {
            foreach (var entry in _groupButtons)
            {
                try
                {
                    var brush = Res<Brush>(entry.Key == _current ? "BlueBrush" : "TextBrush");
                    foreach (TextBlock child in ((Panel)entry.Value.Content).Children.OfType<TextBlock>()) child.Foreground = brush;
                }
                catch (Exception)
                {
                }
            }
        }

        private Grid Row(string labelText)
        {
            var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock
            {
                Text = labelText,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
                Foreground = Res<Brush>("TextBrush"),
            };
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);
            return grid;
        }

        private TextBox TextBoxFor(string value, double width = 0)
        {
            var box = new TextBox { Text = value ?? "" };
            var style = Res<Style>("ThemedTextBox");
            if (style != null) box.Style = style;
            if (width > 0)
            {
                box.Width = width;
                box.HorizontalAlignment = HorizontalAlignment.Left;
            }
            return box;
        }

        private ComboBox Combo(IEnumerable<string> values, string selected, string blank = null)
        {
            var combo = new ComboBox();
            var style = Res<Style>("ThemedComboBox");
            if (style != null) combo.Style = style;
            C3dUi.FillCombo(combo, values, !string.IsNullOrEmpty(selected) ? selected : blank, blank);
            return combo;
        }

        private void ShowGroup(string key)
        {
            _current = key;
            C3dGroup group = Groups.FirstOrDefault(g => g.Key == key);
            if (group == null) return;
            ((TextBlock)Find("GroupTitle")).Text = group.Name;
            ((TextBlock)Find("GroupBlurb")).Text = group.Blurb;
            var host = (Panel)Find("GroupHost");
            host.Children.Clear();
            _controls = new Dictionary<string, Record>();
            _combos = new Dictionary<string, ComboBox>();
            _followPairs.Clear();

            foreach (C3dField field in group.Fields)
            {
                if (field.Kind == "note")
                {
                    host.Children.Add(new TextBlock
                    {
                        Text = field.Label,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 12, 0, 4),
                        FontSize = 11.5,
                        Foreground = Res<Brush>("MutedBrush"),
                    });
                    continue;
                }
                if (field.Kind == "check")
                {
                    var box = new CheckBox { Content = field.Label, Margin = new Thickness(0, 8, 0, 8), IsChecked = C3dCore.GetBool(Values, field.Key) };
                    if (field.Key == "template_list_all") box.Click += (s, e) => OnListAll();
                    var style = Res<Style>("ThemedCheckBox");
                    if (style != null) box.Style = style;
                    host.Children.Add(box);
                    _controls[field.Key] = new Record { Kind = "check", Control = box };
                    continue;
                }

                Grid row = Row(field.Label);
                FrameworkElement control = null;
                string value = C3dCore.Get(Values, field.Key, "");
                if (field.Kind == "text")
                {
                    control = TextBoxFor(value);
                    _controls[field.Key] = new Record { Kind = "text", Control = control };
                }
                else if (field.Kind == "int" || field.Kind == "float")
                {
                    control = TextBoxFor(value, 120);
                    _controls[field.Key] = new Record { Kind = field.Kind, Control = control };
                }
                else if (field.Kind == "choice")
                {
                    List<string> labels = field.Choices.Select(c => c[1]).ToList();
                    string shown = labels[0];
                    foreach (string[] choice in field.Choices)
                        if (choice[0] == value) shown = choice[1];
                    control = Combo(labels, shown);
                    _controls[field.Key] = new Record { Kind = "choice", Control = control, Choices = field.Choices };
                }
                else if (field.Kind == "combo3d" || field.Kind == "combosec" || field.Kind == "combovp")
                {
                    var source = new List<string>(ListOf(field.List));
                    if ((field.List == "tpl3d" || field.List == "tplsec") && C3dCore.GetBool(Values, "template_list_all", false))
                    {
                        foreach (string name in ListOf("tplall"))
                            if (!source.Contains(name)) source.Add(name);
                        source = source.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
                    }
                    string blank = field.Kind == "combovp" ? BlankVp : Blank;
                    var combo = Combo(source, value, blank);
                    control = combo;
                    _controls[field.Key] = new Record { Kind = "combo", Control = combo, Blank = blank };
                    _combos[field.Key] = combo;
                    if (field.Key == "3d_view_family_type" || field.Key == "sec_view_family_type")
                        _followPairs.Add(new KeyValuePair<ComboBox, string>(combo, field.Key.StartsWith("3d", StringComparison.Ordinal) ? "3d" : "section"));
                }
                else if (field.Kind == "paramrows")
                {
                    control = ParamRows(field.Key);
                }
                else if (field.Kind == "sizemap")
                {
                    control = SizeMap(field.Key);
                }

                if (control != null)
                {
                    Grid.SetColumn(control, 1);
                    row.Children.Add(control);
                }
                host.Children.Add(row);
            }
            WireTemplateFollowing();
            MarkRail();
        }

        private void OnListAll()
        {
            try
            {
                Collect();
                ShowGroup(_current);
            }
            catch (Exception err)
            {
                C3dCore.Log("template list could not be rebuilt: " + err.Message);
            }
        }

        /// <summary>Hook each view family type combo to the template combo of its kind, once the group is built.</summary>
        private void WireTemplateFollowing()
        {
            foreach (var pair in _followPairs)
            {
                ComboBox target;
                if (!_combos.TryGetValue(pair.Value == "3d" ? "3d_template" : "sec_template", out target)) continue;
                ComboBox source = pair.Key;
                string which = pair.Value;
                try
                {
                    source.SelectionChanged += (s, e) =>
                    {
                        if (!C3dCore.GetBool(Values, "template_follows_type", true)) return;
                        string picked = C3dUi.ComboValue(source, Blank) ?? "";
                        string name;
                        try
                        {
                            name = C3dModel.DefaultTemplateName(_doc, picked, which);
                        }
                        catch (Exception)
                        {
                            name = "";
                        }
                        if (string.IsNullOrEmpty(name)) return;
                        List<string> items = target.Items.Cast<object>().Select(i => Convert.ToString(i)).ToList();
                        if (!items.Contains(name))
                        {
                            target.Items.Add(name);
                            items.Add(name);
                        }
                        target.SelectedIndex = items.IndexOf(name);
                    };
                }
                catch (Exception err)
                {
                    C3dCore.Log("template follow could not be wired: " + err.Message);
                }
            }
            _followPairs.Clear();
        }

        /// <summary>One row per piece of the sheet name, each a dropdown of the sheet parameters in the project.</summary>
        private FrameworkElement ParamRows(string settingKey)
        {
            var outer = new StackPanel();
            var rows = new StackPanel();
            outer.Children.Add(rows);
            List<string> chosen = C3dCore.Get(Values, settingKey, "").Split('|').Where(n => n.Trim().Length > 0).ToList();
            List<string> available = ListOf("params");
            var combos = new List<ComboBox>();

            Action readBack = () =>
            {
                for (int index = 0; index < combos.Count; index++)
                {
                    if (index >= chosen.Count) continue;
                    string picked = C3dUi.ComboValue(combos[index]);
                    if (!string.IsNullOrEmpty(picked)) chosen[index] = picked;
                }
            };
            Action draw = null;
            draw = () =>
            {
                rows.Children.Clear();
                combos.Clear();
                for (int index = 0; index < chosen.Count; index++)
                {
                    string name = chosen[index];
                    var line = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
                    var label = new TextBlock { Text = (index + 1) + ".", VerticalAlignment = VerticalAlignment.Center, Foreground = Res<Brush>("MutedBrush") };
                    Grid.SetColumn(label, 0);
                    line.Children.Add(label);

                    var options = new List<string>(available);
                    if (name.Trim().Length > 0 && !options.Contains(name.Trim())) options.Insert(0, name.Trim());
                    ComboBox combo = Combo(options, name.Trim());
                    Grid.SetColumn(combo, 1);
                    line.Children.Add(combo);
                    combos.Add(combo);

                    var remove = new Button { Content = "×", Width = 26 };
                    var style = Res<Style>("GhostButton");
                    if (style != null) remove.Style = style;
                    int position = index;
                    remove.Click += (s, e) =>
                    {
                        readBack();
                        if (position >= 0 && position < chosen.Count) chosen.RemoveAt(position);
                        draw();
                    };
                    Grid.SetColumn(remove, 2);
                    line.Children.Add(remove);
                    rows.Children.Add(line);
                }
                if (chosen.Count == 0)
                {
                    rows.Children.Add(new TextBlock
                    {
                        Text = available.Count > 0 ? "nothing is being pushed - add a parameter below" : "no writable text parameters were found on the sheets in this project",
                        Margin = new Thickness(0, 4, 0, 4),
                        FontSize = 11.5,
                        Foreground = Res<Brush>("MutedBrush"),
                    });
                }
            };

            var add = new Button { Content = "Add a parameter", Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            var addStyle = Res<Style>("GhostButton");
            if (addStyle != null) add.Style = addStyle;
            add.Click += (s, e) =>
            {
                readBack();
                chosen.Add(available.Count > 0 ? available[0] : "");
                draw();
            };
            outer.Children.Add(add);
            draw();
            _controls[settingKey] = new Record { Kind = "paramrows", Control = outer, Chosen = chosen, ReadBack = readBack };
            return outer;
        }

        private const string AnyFamily = "(any family)";
        private const string MatchSize = "(match the size in the name)";

        private FrameworkElement SizeMap(string settingKey)
        {
            var panel = new StackPanel();
            Dictionary<string, string> mapping = C3dCore.GetMap(Values, settingKey);
            List<string> sizes = Values.ContainsKey("sheet_sizes") && !string.IsNullOrEmpty(Values["sheet_sizes"])
                ? Values["sheet_sizes"].Split('|').Select(s => s.Trim()).Where(s => s.Length > 0).ToList()
                : new List<string> { "A1" };
            var combos = new Dictionary<string, ComboBox[]>();
            foreach (string size in sizes)
            {
                var line = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var label = new TextBlock { Text = size, VerticalAlignment = VerticalAlignment.Center, Foreground = Res<Brush>("MutedBrush") };
                Grid.SetColumn(label, 0);
                line.Children.Add(label);
                string saved;
                if (!mapping.TryGetValue(size, out saved)) saved = "";
                string savedFamily = "", savedType = "";
                int colon = saved.IndexOf(':');
                if (colon >= 0)
                {
                    savedFamily = saved.Substring(0, colon).Trim();
                    savedType = saved.Substring(colon + 1).Trim();
                }
                else if (saved.Length > 0)
                {
                    savedType = saved.Trim();
                }

                ComboBox familyCombo = Combo(ListOf("tbfam"), savedFamily, AnyFamily);
                ComboBox typeCombo = Combo(TypesIn(savedFamily), savedType, MatchSize);
                Grid.SetColumn(familyCombo, 1);
                Grid.SetColumn(typeCombo, 2);
                line.Children.Add(familyCombo);
                line.Children.Add(typeCombo);
                panel.Children.Add(line);
                try
                {
                    familyCombo.SelectionChanged += (s, e) =>
                    {
                        string family = C3dUi.ComboValue(familyCombo) ?? "";
                        string keep = C3dUi.ComboValue(typeCombo) ?? "";
                        C3dUi.FillCombo(typeCombo, TypesIn(family), keep, MatchSize);
                    };
                }
                catch (Exception)
                {
                }
                combos[size] = new[] { familyCombo, typeCombo };
            }
            _controls[settingKey] = new Record { Kind = "sizemap", Control = panel, SizeCombos = combos };
            return panel;
        }

        /// <summary>The title block types in one family, or all of them when no family has been picked.</summary>
        private List<string> TypesIn(string family)
        {
            family = (family ?? "").Trim().ToLowerInvariant();
            var names = new List<string>();
            foreach (NamedItem block in _blocks)
            {
                if (family.Length > 0 && (block.Family ?? "").Trim().ToLowerInvariant() != family) continue;
                string name = block.TypeName ?? "";
                if (name.Length > 0 && !names.Contains(name)) names.Add(name);
            }
            return names.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        /// <summary>Read the shown group back into the values, so switching groups does not throw edits away.</summary>
        private void Collect()
        {
            foreach (var entry in _controls)
            {
                string key = entry.Key;
                Record record = entry.Value;
                try
                {
                    switch (record.Kind)
                    {
                        case "check":
                            Values[key] = ((CheckBox)record.Control).IsChecked == true ? "1" : "0";
                            break;
                        case "text":
                            Values[key] = ((TextBox)record.Control).Text ?? "";
                            break;
                        case "int":
                            Values[key] = C3dCore.GetInt(new Dictionary<string, string> { { key, ((TextBox)record.Control).Text } }, key,
                                                         C3dCore.GetInt(C3dCore.Defaults, key, 0)).ToString(C3dCore.Inv);
                            break;
                        case "float":
                            Values[key] = C3dGeom.Py(C3dCore.GetFloat(new Dictionary<string, string> { { key, ((TextBox)record.Control).Text } }, key,
                                                                      C3dCore.GetFloat(C3dCore.Defaults, key, 0.0)));
                            break;
                        case "choice":
                            string shown = C3dUi.ComboValue((ComboBox)record.Control);
                            foreach (string[] choice in record.Choices)
                            {
                                if (choice[1] != shown) continue;
                                Values[key] = choice[0];
                                break;
                            }
                            break;
                        case "combo":
                            Values[key] = C3dUi.ComboValue((ComboBox)record.Control, record.Blank);
                            break;
                        case "paramrows":
                            record.ReadBack();
                            Values[key] = string.Join("|", record.Chosen.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()));
                            break;
                        case "sizemap":
                            var mapping = new Dictionary<string, string>();
                            foreach (var pair in record.SizeCombos)
                            {
                                string family = C3dUi.ComboValue(pair.Value[0], AnyFamily) ?? "";
                                string typeName = C3dUi.ComboValue(pair.Value[1], MatchSize) ?? "";
                                if (family.Length > 0 && typeName.Length > 0) mapping[pair.Key] = family + ": " + typeName;
                                else if (typeName.Length > 0) mapping[pair.Key] = typeName;
                                else if (family.Length > 0) mapping[pair.Key] = family + ":";
                            }
                            C3dCore.SetMap(Values, key, mapping);
                            break;
                    }
                }
                catch (Exception err)
                {
                    C3dCore.Log("settings read of " + key + " failed: " + err.Message);
                }
            }
        }

        private void CycleTheme()
        {
            var order = new List<string> { "auto", "dark", "light" };
            string current = C3dCore.Get(Values, "theme", "auto").ToLowerInvariant();
            int index = order.IndexOf(current);
            if (index < 0) index = 0;
            Collect();
            Values["theme"] = order[(index + 1) % order.Count];
            _palette = C3dTheme.Resolve(Values);
            C3dTheme.Apply(Window, _palette);
            UpdateThemeChip();
            ShowGroup(_current);
        }

        private void UpdateThemeChip()
        {
            string wanted = C3dCore.Get(Values, "theme", "auto").ToLowerInvariant();
            string label = wanted == "dark" ? "Dark" : wanted == "light" ? "Light" : "Auto";
            if (wanted == "auto" || (wanted != "dark" && wanted != "light")) label = "Auto (" + _palette + ")";
            try
            {
                ((Button)Find("ThemeChip")).Content = label;
            }
            catch (Exception)
            {
            }
        }

        private void Reset()
        {
            if (!C3dUi.Prompt("Back to defaults", new[] { "Every setting for Callout to 3D goes back to how it shipped.", "", "Nothing in the model changes." },
                              _palette, true, Window))
                return;
            Values = new Dictionary<string, string>(C3dCore.Defaults);
            _palette = C3dTheme.Resolve(Values);
            C3dTheme.Apply(Window, _palette);
            UpdateThemeChip();
            ShowGroup(_current);
            ((TextBlock)Find("StatusText")).Text = "back to the defaults, not yet applied";
        }

        private void Cancel()
        {
            try
            {
                Window.Close();
            }
            catch (Exception)
            {
            }
        }

        private void Apply()
        {
            Collect();
            if (C3dCore.SaveSettings(Values))
            {
                ((TextBlock)Find("StatusText")).Text = "saved to " + C3dCore.SettingsPath();
                if (_onApply != null)
                {
                    try
                    {
                        _onApply(new Dictionary<string, string>(Values));
                    }
                    catch (Exception err)
                    {
                        C3dCore.Log("settings callback failed: " + err.Message);
                    }
                }
                try
                {
                    Window.Close();
                }
                catch (Exception)
                {
                }
            }
            else
            {
                ((TextBlock)Find("StatusText")).Text = "the settings file could not be written";
            }
        }

        public void Show(bool modal = true)
        {
            if (modal) Window.ShowDialog();
            else Window.Show();
        }
    }
}
