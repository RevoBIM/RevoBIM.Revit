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

        internal NsRoutine Result { get; private set; }
        private readonly List<NsCard> cards;
        private readonly ComboBox kind, template, setup;
        private readonly TextBox folder = new TextBox { MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center }, file = new TextBox { MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly StackPanel rulesPanel = new StackPanel();
        private readonly List<RuleRow> rules = new List<RuleRow>();
        private readonly FrameworkElement templateRow, setupRow, folderRow, fileRow;
        private readonly TextBlock about = Ui.Muted(""), rulesTitle = Ui.Text("", 14, true), rulesNote = Ui.Muted(""), folderNote = Ui.Muted(""), problem = Ui.Text("", 12.5, false, "OrangeBrush");
        private readonly Border rulesCard;

        private static string Data { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM"); } }

        internal RoutineWindow(NsRoutine routine, List<NsCard> cards)
        {
            this.cards = cards;
            bool fresh = routine == null;
            routine = routine ?? new NsRoutine();
            Title = fresh ? "Add a routine" : "Edit routine";
            Width = 720;
            Height = 620;
            MinWidth = 560;
            MinHeight = 400;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            kind = Ui.Combo(NsRoutine.Kinds, routine.Kind, 260);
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
            rulesCard = Ui.Card(rulesTitle, rulesNote, rulesPanel, Ui.Spaced(Ui.Row(Ui.Button("Add a rule", () => AddRule(new NsRule()))), 0, 8, 0, 0));
            StackPanel body = Ui.Column(Ui.Card(Ui.Field("Run", kind), Ui.Spaced(about, 130, 4, 0, 0), templateRow, setupRow, folderRow, Ui.Spaced(folderNote, 130, 4, 0, 0), fileRow), rulesCard);
            body.Margin = new Thickness(0, 0, 8, 0);

            StackPanel buttons = Ui.Row(Ui.Button("Cancel", Close), Ui.Button(fresh ? "Add" : "Save", Save, "GreenButton"));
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

        private string Kind { get { return Ui.Chosen(kind); } }
        private bool Views { get { return Kind == NsRoutine.Ifc || Kind == NsRoutine.Nwc; } }

        /// <summary>The parameter Pro Sheets takes the sheet series from.</summary>
        private static string Series()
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
            about.Text = health ? "Counts warnings, file size, views, links, in-place families and unplaced rooms, and shows what changed since the last run. Nothing in the model is changed."
                : sheets ? "Formats, file names, PDF and DWG settings all come from the template you saved in Pro Sheets. It is read again at each run, so changes to it count. Save changes there first."
                : Kind == NsRoutine.Ifc ? "Exports 3D views as IFC Export does." : "Exports 3D views with the settings of the NWC Export tool's defaults. Needs the Navisworks exporter for that Revit.";
            folderNote.Text = sheets ? "Leave empty for the template's own folder. Sub-folders and file names still come from the template." : "Folders can use names in braces, such as N:\\Exports\\{Date}. Files already there are replaced.";
            rulesTitle.Text = sheets ? "Which sheets" : "Which 3D views";
            rulesNote.Text = (sheets ? "All sheets when there are no rules. " : "") + "With more than one rule, all have to be true. Give several values with semicolons, such as Ventilation; Pipework.";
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

        private void Save()
        {
            string[] chosen = Ui.Chosen(template).Split('|');
            var made = new NsRoutine { Kind = Kind, Folder = folder.Text.Trim().Trim('"'), FileName = file.Text.Trim() };
            if (made.Kind == NsRoutine.ProSheets && chosen.Length == 2) { made.TemplateFile = chosen[0]; made.Template = chosen[1]; }
            if (made.Kind == NsRoutine.Ifc) made.Setup = Ui.Chosen(setup);
            if (made.Kind == NsRoutine.Health) made.Folder = "";
            else made.Rules = rules.Select(row => new NsRule { Field = row.Field.Value, Way = Ui.Chosen(row.Way), Values = row.Values.Value }).Where(rule => rule.Field.Length > 0 || rule.Values.Length > 0).ToList();
            // The rule offered at the start, left empty, means every sheet: say so rather than guess.
            string wrong = made.Problem();
            if (wrong.Length == 0 && made.Folder.Length > 0 && !Path.IsPathRooted(made.Folder.Split('{')[0])) wrong = "The folder has to be a full path, such as N:\\Exports.";
            if (wrong.Length > 0 && made.Kind == NsRoutine.ProSheets && made.Rules.Any(rule => rule.Values.Length == 0)) wrong += " Remove the rule for every sheet.";
            problem.Text = wrong;
            if (wrong.Length > 0) return;
            Result = made;
            DialogResult = true;
        }
    }
}
