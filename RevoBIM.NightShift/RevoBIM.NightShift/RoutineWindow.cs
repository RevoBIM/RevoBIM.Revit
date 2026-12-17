using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.IfcToRevit;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>One routine: which tool, with which template or setup, on which sheets or views, and where to.</summary>
    internal sealed class RoutineWindow : Window
    {
        private sealed class RuleRow
        {
            internal Suggest Field, Values;
            internal ComboBox Way;
        }

        /// <summary>One line of the list of routines. Plain data with a template, as a combo box draws its chosen line a second time.</summary>
        private sealed class KindItem
        {
            public string Key { get; set; }
            public string Text { get; set; }
            public System.Windows.Media.ImageSource Picture { get; set; }
        }

        private readonly Action<NsRoutine> taken;
        private int added;
        private readonly Button cancel;
        private readonly List<NsCard> cards;
        private readonly ComboBox kind = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left }, template, setup, every;
        private readonly CheckBox published;
        private readonly WrapPanel sets = new WrapPanel();
        private readonly Dictionary<string, CheckBox> setTicks = new Dictionary<string, CheckBox>();
        private readonly Button pickRules;
        private readonly TextBox folder = new TextBox { MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center }, file = new TextBox { MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly StackPanel rulesPanel = new StackPanel();
        private readonly List<RuleRow> rules = new List<RuleRow>();
        private readonly FrameworkElement templateRow, setupRow, folderRow, fileRow;
        private readonly TextBlock about = Ui.Muted(""), rulesTitle = Ui.Text("", 14, true), rulesNote = Ui.Muted(""), folderNote = Ui.Muted(""), problem = Ui.Text("", 12.5, false, "OrangeBrush");
        private readonly Border rulesCard, setsCard;

        private static string Data { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM"); } }

        internal RoutineWindow(NsRoutine routine, List<NsCard> cards, Action<NsRoutine> taken)
        {
            this.taken = taken;
            this.cards = cards;
            bool fresh = routine == null;
            routine = routine ?? new NsRoutine();
            Title = fresh ? "Add a routine" : "Edit routine";
            Width = 720;
            Height = 780;
            MinWidth = 560;
            MinHeight = 400;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            kind.ItemTemplate = KindLine();
            foreach (var one in NsRoutine.Kinds) kind.Items.Add(new KindItem { Key = one.Key, Text = one.Value, Picture = Ui.Picture(one.Key) });
            kind.SelectedItem = kind.Items.Cast<KindItem>().First(one => one.Key == routine.Kind);
            template = Ui.Combo(Templates(routine), routine.Template.Length == 0 ? "" : routine.TemplateFile + "|" + routine.Template);
            setup = Ui.Combo(Setups(routine), routine.Setup);
            folder.Text = routine.Folder;
            file.Text = routine.FileName;
            var browse = new DockPanel();
            Button pick = Ui.Spaced(Ui.Button("Browse", Browse), 6, 0, 0, 0);
            DockPanel.SetDock(pick, Dock.Right);
            browse.Children.Add(pick);
            browse.Children.Add(folder);
            templateRow = Ui.Field("Template", template);
            setupRow = Ui.Field("IFC setup", setup);
            folderRow = Ui.Field("Save to", browse);
            fileRow = Ui.Field("File name", file);
            // Publish Settings are read on the night, so that one can be ticked for a model nothing is known of.
            List<string> ticked = cards.SelectMany(card => card.Published).Distinct().ToList();
            published = Ui.Tick("The sets ticked in the model's Publish Settings" + (ticked.Count > 0 ? "  (now: " + string.Join(", ", ticked).Replace("_", "__") + ")" : ""), routine.Published, "Collaborate tab, Publish Settings. Looked up in the model at each run, so a change there counts.");
            foreach (string name in cards.SelectMany(card => card.Sets).Concat(routine.Sets).Distinct()) sets.Children.Add(setTicks[name] = Ui.Tick(name.Replace("_", "__"), routine.Sets.Contains(name)));
            if (setTicks.Count == 0) sets.Children.Add(Ui.Spaced(Ui.Muted("To choose sets by name, open the model in Revit and press Night Shift there once (RevoBIM tab, Management, BIM Tools)."), 0, 6, 0, 0));
            setsCard = Ui.Card(Ui.Text("Sheet sets", 14, true), Ui.Muted("Tick one or more to export only the sheets in them. With none ticked, every sheet counts. The rules below then narrow it down."), published, sets);
            every = Ui.Combo(new[] { Ui.Choice("", "All the rules have to be true"), Ui.Choice("any", "One of the rules is enough") }, routine.AnyRule ? "any" : "", 260);
            pickRules = Ui.Button("Choose rules", PickRules, "BaseButton", "Tick several parameters and values at once");
            rulesCard = Ui.Card(rulesTitle, rulesNote, Ui.Spaced(every, 0, 8, 0, 0), rulesPanel, Ui.Spaced(Ui.Row(pickRules, Ui.Button("Add a rule", () => AddRule(new NsRule()))), 0, 8, 0, 0));
            StackPanel body = Ui.Column(Ui.Card(Ui.Field("Run", kind), Ui.Spaced(about, 130, 4, 0, 0), templateRow, setupRow, folderRow, Ui.Spaced(folderNote, 130, 4, 0, 0), fileRow), setsCard, rulesCard);
            body.Margin = new Thickness(0, 0, 8, 0);

            cancel = Ui.Button("Cancel", Close);
            StackPanel buttons = Ui.Row(cancel, Ui.Shown(Ui.Button("Add, then another", () => Save(true), "BaseButton", "Adds this one and stays open for the next. They run in the order you add them."), fresh), Ui.Button(fresh ? "Add" : "Save", () => Save(false), "GreenButton"));
            var foot = new DockPanel { Margin = new Thickness(0, 10, -8, 0) };
            DockPanel.SetDock(buttons, Dock.Right);
            foot.Children.Add(buttons);
            foot.Children.Add(problem);
            Content = Ui.Page(Ui.Scroll(body), foot);

            foreach (NsRule rule in routine.Rules) AddRule(rule);
            if (fresh) AddRule(new NsRule { Field = Series() });
            kind.SelectionChanged += (s, e) =>
            {
                // A sheet series means nothing to a 3D view.
                bool views = Views;
                if (rules.All(row => row.Values.Value.Length == 0))
                {
                    rules.Clear();
                    rulesPanel.Children.Clear();
                    AddRule(new NsRule { Field = views ? "View Name" : Series() });
                }
                Suit();
            };
            Suit();
            Shell.Dress(this, Title, false);
        }

        private string Kind { get { return (kind.SelectedItem as KindItem)?.Key ?? NsRoutine.ProSheets; } }
        private bool Views { get { return Kind == NsRoutine.Ifc || Kind == NsRoutine.Nwc; } }

        private static DataTemplate KindLine()
        {
            var line = new FrameworkElementFactory(typeof(StackPanel));
            line.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var picture = new FrameworkElementFactory(typeof(Image));
            picture.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Picture"));
            picture.SetValue(WidthProperty, 20.0);
            picture.SetValue(HeightProperty, 20.0);
            picture.SetValue(MarginProperty, new Thickness(0, 0, 9, 0));
            picture.SetValue(System.Windows.Media.RenderOptions.BitmapScalingModeProperty, System.Windows.Media.BitmapScalingMode.HighQuality);
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text"));
            text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            line.AppendChild(picture);
            line.AppendChild(text);
            return new DataTemplate { VisualTree = line };
        }

        private List<NsRule> Rules() { return rules.Select(row => new NsRule { Field = row.Field.Value, Way = Ui.Chosen(row.Way), Values = row.Values.Value }).ToList(); }

        private void PickRules()
        {
            var window = new RulesWindow(cards, Series(), Rules()) { Owner = this };
            if (window.ShowDialog() != true) return;
            rules.Clear();
            rulesPanel.Children.Clear();
            foreach (NsRule rule in window.Result) AddRule(rule);
        }

        /// <summary>The parameter Pro Sheets takes the sheet series from.</summary>
        internal static string Series()
        {
            Dictionary<string, string> settings = I2rJob.ReadStore(Path.Combine(Data, "pro_sheets_exporter.txt"));
            string own = settings == null ? "" : Ns.Text(settings, "param_series");
            return own.Length > 0 ? own : "BGL_Sheet Series";
        }

        /// <summary>The templates on this computer, then those kept in the shift's models, each as "file|name".</summary>
        private List<KeyValuePair<string, string>> Templates(NsRoutine routine)
        {
            var found = new List<KeyValuePair<string, string>>();
            string root = Path.Combine(Data, "pro_sheets_profiles");
            if (Directory.Exists(root))
                foreach (string project in Directory.GetDirectories(root))
                    foreach (string one in Directory.GetFiles(project, "*.txt"))
                        found.Add(Ui.Choice(one + "|" + Path.GetFileNameWithoutExtension(one), Path.GetFileNameWithoutExtension(one) + "   (" + Path.GetFileName(project) + ")"));
            // Those of the shift's own models first: a project's folder is named after its file.
            found = found.OrderBy(one => cards.Any(card => one.Value.IndexOf("(" + card.Model.Name, StringComparison.OrdinalIgnoreCase) >= 0) ? 0 : 1).ThenBy(one => one.Value, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (string name in cards.SelectMany(card => card.Templates).Distinct()) found.Add(Ui.Choice("|" + name, name + "   (kept in the model)"));
            string mine = routine.TemplateFile + "|" + routine.Template;
            if (routine.Template.Length > 0 && found.All(one => one.Key != mine)) found.Insert(0, Ui.Choice(mine, routine.Template + "   (not on this computer now)"));
            return found;
        }

        private List<KeyValuePair<string, string>> Setups(NsRoutine routine)
        {
            var names = new List<string>();
            string root = Path.Combine(Data, "ifc_setups");
            if (Directory.Exists(root)) names.AddRange(Directory.GetFiles(root, "*.rbifc").Select(Path.GetFileNameWithoutExtension));
            names.InsertRange(0, cards.SelectMany(card => card.Setups));
            if (routine.Setup.Length > 0) names.Add(routine.Setup);
            return new[] { Ui.Choice("", "RevoBIM MEP (recommended)") }.Concat(names.Where(name => name != "RevoBIM MEP (recommended)").Distinct().Select(name => Ui.Choice(name, name))).ToList();
        }

        private void Suit()
        {
            bool sheets = Kind == NsRoutine.ProSheets, health = Kind == NsRoutine.Health;
            Ui.Shown(templateRow, sheets);
            Ui.Shown(setupRow, Kind == NsRoutine.Ifc);
            Ui.Shown(folderRow, !health);
            Ui.Shown(folderNote, !health);
            Ui.Shown(fileRow, Views);
            Ui.Shown(rulesCard, !health);
            Ui.Shown(setsCard, sheets);
            Ui.Shown(pickRules, sheets);
            about.Text = health ? "Counts warnings, file size, views, links, in-place families and unplaced rooms, and shows what changed since the last run. Nothing in the model is changed."
                : sheets ? "Formats, file names, PDF and DWG settings all come from the template you saved in Pro Sheets. It is read again at each run, so changes to it count. Save changes there first."
                : Kind == NsRoutine.Ifc ? "Exports 3D views as IFC Export does." : "Exports 3D views with the settings of the NWC Export tool's defaults. Needs the Navisworks exporter for that Revit.";
            folderNote.Text = sheets ? "Leave empty for the template's own folder. Sub-folders and file names still come from the template." : "Folders can use names in braces, such as N:\\Exports\\{Date}. Files already there are replaced.";
            rulesTitle.Text = sheets ? "Rules" : "Which 3D views";
            rulesNote.Text = sheets ? "Choose rules lists the model's sheet parameters and their values, to tick as many as you like. No rules means every sheet." : "Give several names with semicolons.";
        }

        private void AddRule(NsRule rule)
        {
            var row = new RuleRow { Way = Ui.Combo(NsRule.Ways, rule.Way) };
            row.Field = new Suggest(rule.Field, Fields);
            row.Values = new Suggest(rule.Values, () => Values(row.Field.Value), true);
            var line = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            foreach (double width in new[] { 3.0, 1.6, 4.0 }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Way.Margin = new Thickness(6, 0, 6, 0);
            Button remove = Ui.Spaced(Ui.Button("Remove", () => { rules.Remove(row); rulesPanel.Children.Remove(line); }), 6, 0, 0, 0);
            UIElement[] parts = { row.Field, row.Way, row.Values, remove };
            for (int at = 0; at < parts.Length; at++)
            {
                Grid.SetColumn(parts[at], at);
                line.Children.Add(parts[at]);
            }
            rules.Add(row);
            rulesPanel.Children.Add(line);
        }

        private IEnumerable<string> Fields() { return Views ? new[] { "View Name", "Title on Sheet" } : cards.SelectMany(card => card.Fields.Keys).Distinct().OrderBy(name => name == NsRule.SheetSet || name == Series() ? 0 : 1).ToArray(); }

        private IEnumerable<string> Values(string field)
        {
            if (Views) return field == "View Name" ? cards.SelectMany(card => card.Views).Distinct() : new string[0];
            return cards.SelectMany(card => card.Fields.TryGetValue(field, out List<string> values) ? values : new List<string>()).Distinct();
        }

        private void Browse()
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Save to", SelectedPath = Directory.Exists(folder.Text) ? folder.Text : "" })
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) folder.Text = dialog.SelectedPath;
        }

        private void Save(bool another)
        {
            string[] chosen = Ui.Chosen(template).Split('|');
            var made = new NsRoutine { Kind = Kind, Folder = folder.Text.Trim().Trim('"'), FileName = file.Text.Trim() };
            if (made.Kind == NsRoutine.ProSheets && chosen.Length == 2) { made.TemplateFile = chosen[0]; made.Template = chosen[1]; }
            if (made.Kind == NsRoutine.Ifc) made.Setup = Ui.Chosen(setup);
            if (made.Kind == NsRoutine.Health) made.Folder = "";
            else made.Rules = Rules().Where(rule => rule.Field.Length > 0 || rule.Values.Length > 0).ToList();
            made.AnyRule = made.Rules.Count > 1 && Ui.Chosen(every) == "any";
            if (made.Kind == NsRoutine.ProSheets)
            {
                made.Published = published.IsChecked == true;
                made.Sets = setTicks.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToList();
                // The rule offered at the start is not needed once sets say which sheets.
                if (made.Published || made.Sets.Count > 0) made.Rules.RemoveAll(rule => rule.Values.Length == 0);
            }
            // Without sets, left empty, it means every sheet: say so rather than guess.
            string wrong = made.Problem();
            if (wrong.Length == 0 && made.Folder.Length > 0 && !Path.IsPathRooted(made.Folder.Split('{')[0])) wrong = "The folder has to be a full path, such as N:\\Exports.";
            if (wrong.Length > 0 && made.Kind == NsRoutine.ProSheets && made.Rules.Any(rule => rule.Values.Length == 0)) wrong += " Remove the rule for every sheet.";
            problem.SetResourceReference(TextBlock.ForegroundProperty, wrong.Length > 0 ? "OrangeBrush" : "GreenHoverBrush");
            problem.Text = wrong;
            if (wrong.Length > 0) return;
            taken(made);
            if (!another) { Close(); return; }
            added++;
            cancel.Content = "Done";
            problem.Text = Ns.Plural(added, "routine") + " added, the last one " + made + ". Now set up the next.";
            // The next is often the same template on other sheets, so only which sheets is cleared.
            published.IsChecked = false;
            foreach (CheckBox tick in setTicks.Values) tick.IsChecked = false;
            rules.Clear();
            rulesPanel.Children.Clear();
            AddRule(new NsRule { Field = Views ? "View Name" : Series() });
        }
    }
}
