using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using RevoBIM.Helpers;
using RevoBIM.Tools.SchematicBuilder;

namespace RevoBIM.UI.SchematicBuilder
{
    // ====================================================================== the family / detail item picker

    /// <summary>One family (all types) or one family type in the picker.</summary>
    public sealed class SbPickRow : SbRowBase
    {
        internal SbFamilyRow Source;
        internal Action Changed;
        private bool ticked;

        public bool Ticked
        {
            get { return ticked; }
            set
            {
                if (ticked == value) return;
                ticked = value;
                Notify("Ticked");
                if (Changed != null) Changed();
            }
        }

        public string Category { get { return Source.Category; } }
        public string Family { get { return Source.Family; } }
        public string TypeText { get { return Source.Type == "*" ? "(all types)" : Source.Type; } }
        public int Count { get { return Source.Count; } }
        internal string SearchText { get { return Source.Category + " " + Source.Family + " " + Source.Type; } }
    }

    /// <summary>
    /// Picks model families (several, by family or split by type) or one detail item type. The lists come from the
    /// model snapshot, so nothing here touches the API.
    /// </summary>
    internal sealed class SbPickerWindow : SbDialog
    {
        private const string AllCategories = "(all categories)";
        private const string NotPlaced = "(nothing placed)";

        public List<KeyValuePair<string, string>> Picked = new List<KeyValuePair<string, string>>();
        public SbFamilyRow PickedRow;
        public bool Cleared;

        private readonly bool multi;
        private readonly ObservableCollection<SbPickRow> rows = new ObservableCollection<SbPickRow>();
        private readonly ICollectionView view;
        private readonly DataGrid grid;
        private readonly ComboBox categoryCb;
        private readonly TextBox searchTb;
        private readonly CheckBox splitCb;

        public SbPickerWindow(ThemedWindow owner, string title, List<SbFamilyRow> source, bool multi,
            List<KeyValuePair<string, string>> current, string currentFamily = "", string currentType = "")
            : base(owner, title, "PickerBody.xaml", 940, 640)
        {
            this.multi = multi;
            grid = Part<DataGrid>("pick_grid");
            categoryCb = Part<ComboBox>("category_cb");
            searchTb = Part<TextBox>("search_tb");
            splitCb = Part<CheckBox>("split_cb");
            Button allBtn = Part<Button>("all_btn"), noneBtn = Part<Button>("none_btn");

            var wanted = new HashSet<string>((current ?? new List<KeyValuePair<string, string>>()).Select(p => p.Key + "\n" + p.Value));
            foreach (SbFamilyRow item in source)
            {
                var row = new SbPickRow { Source = item };
                if (wanted.Remove(item.Family + "\n" + item.Type)) row.Ticked = true;
                rows.Add(row);
            }
            // a pairing whose family has nothing placed any more stays in the list, so it is not lost by opening the picker
            foreach (string key in wanted)
            {
                string[] parts = key.Split('\n');
                rows.Add(new SbPickRow { Source = new SbFamilyRow { Category = NotPlaced, Family = parts[0], Type = parts[1] }, Ticked = true });
            }
            foreach (SbPickRow row in rows) row.Changed = ShowCount;

            var categories = new List<string> { AllCategories };
            categories.AddRange(rows.Select(r => r.Category).Distinct().OrderBy(c => c, StringComparer.OrdinalIgnoreCase));
            categoryCb.ItemsSource = categories;
            categoryCb.SelectedIndex = 0;

            view = CollectionViewSource.GetDefaultView(rows);
            view.Filter = o =>
            {
                var row = o as SbPickRow;
                if (row == null) return false;
                string category = categoryCb.SelectedItem as string;
                if (category != null && category != AllCategories && row.Category != category) return false;
                if (multi && row.Category != NotPlaced && (row.Source.Type == "*") == (splitCb.IsChecked == true)) return false;
                return SbLogic.KeywordMatch(row.SearchText, searchTb.Text);
            };
            grid.ItemsSource = view;

            if (multi)
            {
                splitCb.IsChecked = rows.Any(r => r.Ticked && r.Source.Type != "*");
                splitCb.Click += (s, a) => view.Refresh();
                allBtn.Click += (s, a) => TickShown(true);
                noneBtn.Click += (s, a) => TickShown(false);
                grid.MouseDoubleClick += (s, a) =>
                {
                    var row = grid.SelectedItem as SbPickRow;
                    if (row != null) row.Ticked = !row.Ticked;
                };
                AddButton("Cancel", null, () => Win.Close());
                AddButton("OK", "GreenBtn", () =>
                {
                    Picked = rows.Where(r => r.Ticked).Select(r => new KeyValuePair<string, string>(r.Source.Family, r.Source.Type)).ToList();
                    Accept();
                }, true);
            }
            else
            {
                grid.Columns[0].Visibility = Visibility.Collapsed;
                splitCb.Visibility = allBtn.Visibility = noneBtn.Visibility = Visibility.Collapsed;
                SbPickRow now = rows.FirstOrDefault(r => r.Source.Family == currentFamily && r.Source.Type == currentType);
                if (now != null)
                {
                    grid.SelectedItem = now;
                    RevoChrome.Later(Win, () => grid.ScrollIntoView(now));
                }
                grid.MouseDoubleClick += (s, a) => TakeSelected();
                AddButton("Clear", null, () =>
                {
                    Cleared = true;
                    Accept();
                });
                AddButton("Cancel", null, () => Win.Close());
                AddButton("OK", "GreenBtn", TakeSelected, true);
            }

            var later = new TypingDelay(() => view.Refresh());
            searchTb.TextChanged += (s, a) => later.Poke();
            categoryCb.SelectionChanged += (s, a) => view.Refresh();
            view.Refresh();
            ShowCount();
            RevoChrome.Later(Win, () => searchTb.Focus());
        }

        private void TakeSelected()
        {
            var row = grid.SelectedItem as SbPickRow;
            if (row == null)
            {
                Note("Select a detail item first.");
                return;
            }
            PickedRow = row.Source;
            Accept();
        }

        private void TickShown(bool value)
        {
            foreach (object o in view)
            {
                var row = o as SbPickRow;
                if (row != null) row.Ticked = value;
            }
        }

        private void ShowCount()
        {
            if (!multi)
            {
                Note(rows.Count + " detail item type(s) loaded. Double click one, or select it and press OK.");
                return;
            }
            int ticked = rows.Count(r => r.Ticked), placed = rows.Where(r => r.Ticked).Sum(r => r.Count);
            Note(ticked + " ticked  |  " + placed + " placed in the model");
        }
    }

    // ====================================================================== parameter templates

    public sealed class SbTemplateName : SbRowBase
    {
        internal SbLogic.Template Template;
        public string Name { get { return Template.Name; } }
        public string CountText { get { return Template.Pairs.Count.ToString(); } }
    }

    /// <summary>One "read this, write it there" row of a template.</summary>
    public sealed class SbPairRow : SbRowBase
    {
        private string from = "", to = "";
        private IList<string> fromChoices, toChoices;

        public string From
        {
            get { return from; }
            set
            {
                from = value ?? "";
                Notify("From");
            }
        }

        public string To
        {
            get { return to; }
            set
            {
                to = value ?? "";
                Notify("To");
            }
        }

        public IList<string> FromChoices
        {
            get { return fromChoices; }
            set
            {
                // WPF clears an editable box's text when its list is swapped: put the text back afterwards
                string keep = from;
                fromChoices = value;
                Notify("FromChoices");
                From = keep;
            }
        }

        public IList<string> ToChoices
        {
            get { return toChoices; }
            set
            {
                string keep = to;
                toChoices = value;
                Notify("ToChoices");
                To = keep;
            }
        }
    }

    /// <summary>
    /// The parameter templates: named lists of "model parameter (or token) -> detail item parameter". Changes are kept
    /// when Save or Save as new is pressed; the caller stores the list when the window closes.
    /// </summary>
    internal sealed class SbTemplatesWindow : SbDialog
    {
        private const string AllCategories = "(every category)";

        public List<SbLogic.Template> Templates;

        private readonly Dictionary<string, List<string>> categoryParams;
        private readonly List<string> allFrom, toNames;
        private readonly ObservableCollection<SbTemplateName> names = new ObservableCollection<SbTemplateName>();
        private readonly ObservableCollection<SbPairRow> pairs = new ObservableCollection<SbPairRow>();
        private readonly DataGrid namesGrid, pairsGrid;
        private readonly TextBox nameTb;
        private readonly ComboBox categoryCb;
        private bool loading;

        public SbTemplatesWindow(ThemedWindow owner, List<SbLogic.Template> templates, Dictionary<string, List<string>> categoryParams,
            IEnumerable<string> extraFrom, IEnumerable<string> toNames, string select = null)
            : base(owner, "Parameter templates", "TemplatesBody.xaml", 980, 620)
        {
            Templates = templates.Select(t => new SbLogic.Template { Name = t.Name, Pairs = t.Pairs.ToList() }).ToList();
            this.categoryParams = categoryParams ?? new Dictionary<string, List<string>>();
            var union = new HashSet<string>(extraFrom ?? new string[0]);
            foreach (List<string> list in this.categoryParams.Values) union.UnionWith(list);
            allFrom = union.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            this.toNames = (toNames ?? new string[0]).Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

            namesGrid = Part<DataGrid>("names_grid");
            pairsGrid = Part<DataGrid>("pairs_grid");
            nameTb = Part<TextBox>("name_tb");
            categoryCb = Part<ComboBox>("category_cb");
            Part<TextBlock>("tokens_text").Text =
                "Tokens that can be typed in a 'from' box, alone or with other text:  " + string.Join("  ", SbLogic.Tokens) +
                "\nA template is used by an equipment row (Equipment...) or run on married detail items (Married Element List).";

            var categories = new List<string> { AllCategories };
            categories.AddRange(this.categoryParams.Keys.OrderBy(c => c, StringComparer.OrdinalIgnoreCase));
            categoryCb.ItemsSource = categories;
            categoryCb.SelectedIndex = 0;
            categoryCb.SelectionChanged += (s, a) =>
            {
                IList<string> from = FromChoices();
                foreach (SbPairRow row in pairs) row.FromChoices = from;
            };

            namesGrid.ItemsSource = names;
            pairsGrid.ItemsSource = pairs;
            namesGrid.SelectionChanged += (s, a) =>
            {
                if (!loading) LoadSelected();
            };
            pairsGrid.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, a) =>
            {
                var btn = a.OriginalSource as Button;
                if (btn == null || (btn.Tag as string) != "remove") return;
                var row = btn.DataContext as SbPairRow;
                if (row != null) pairs.Remove(row);
            }));
            Part<Button>("add_pair_btn").Click += (s, a) => AddPair("", "");
            Part<Button>("new_btn").Click += (s, a) =>
            {
                loading = true;
                namesGrid.SelectedItem = null;
                loading = false;
                nameTb.Text = "";
                pairs.Clear();
                AddPair("", "");
                nameTb.Focus();
                Note("A new template: name it, fill its rows and press Save.");
            };
            Part<Button>("save_btn").Click += (s, a) => SavePressed(false);
            Part<Button>("save_new_btn").Click += (s, a) => SavePressed(true);
            Part<Button>("delete_btn").Click += (s, a) => DeletePressed();
            AddButton("Close", "GreenBtn", Accept, false);

            FillNames(select ?? (Templates.Count > 0 ? Templates[0].Name : null));
            if (Templates.Count == 0) AddPair("", "");
        }

        private IList<string> FromChoices()
        {
            string category = categoryCb.SelectedItem as string;
            List<string> list;
            IEnumerable<string> source = category != null && categoryParams.TryGetValue(category, out list) ? list : allFrom;
            return SbLogic.Tokens.Concat(source).ToList();
        }

        private void AddPair(string from, string to)
        {
            pairs.Add(new SbPairRow { FromChoices = FromChoices(), ToChoices = toNames, From = from, To = to });
        }

        private void FillNames(string select)
        {
            loading = true;
            names.Clear();
            foreach (SbLogic.Template template in Templates) names.Add(new SbTemplateName { Template = template });
            SbTemplateName pick = names.FirstOrDefault(n => n.Name == select);
            namesGrid.SelectedItem = pick;
            loading = false;
            LoadSelected();
            Note(Templates.Count + " template(s)");
        }

        private void LoadSelected()
        {
            var row = namesGrid.SelectedItem as SbTemplateName;
            if (row == null) return;
            nameTb.Text = row.Name;
            pairs.Clear();
            foreach (KeyValuePair<string, string> pair in row.Template.Pairs) AddPair(pair.Key, pair.Value);
        }

        private List<KeyValuePair<string, string>> PairsNow()
        {
            return pairs.Where(p => p.From.Trim().Length > 0 && p.To.Trim().Length > 0)
                .Select(p => new KeyValuePair<string, string>(SbLogic.CleanName(p.From), SbLogic.CleanName(p.To))).ToList();
        }

        private void SavePressed(bool asNew)
        {
            string name = SbLogic.CleanName(nameTb.Text);
            if (name.Length == 0)
            {
                Note("Type a name for the template first.");
                nameTb.Focus();
                return;
            }
            List<KeyValuePair<string, string>> now = PairsNow();
            if (now.Count == 0)
            {
                Note("A template needs at least one row with both a 'from' and a 'to'.");
                return;
            }
            var selected = namesGrid.SelectedItem as SbTemplateName;
            bool clash = Templates.Any(t => t.Name == name) && (asNew || selected == null || selected.Name != name);
            if (clash && !SbDialogs.Confirm(this, "Replace '" + name + "'?", "A template with this name exists already. Its rows will be replaced by the ones on screen.", "Replace", "Cancel"))
                return;
            if (!asNew && selected != null && selected.Name != name)
                Templates = Templates.Where(t => t.Name != selected.Name).ToList();      // renamed
            Templates = SbLogic.UpsertTemplate(Templates, name, now);
            FillNames(name);
            Note("Saved '" + name + "' (" + now.Count + " row(s)).");
        }

        private void DeletePressed()
        {
            var selected = namesGrid.SelectedItem as SbTemplateName;
            if (selected == null)
            {
                Note("Select the template to delete.");
                return;
            }
            if (!SbDialogs.Confirm(this, "Delete '" + selected.Name + "'?",
                    "Equipment rows and married items that use it keep its name and are shown as missing until another is chosen.", "Delete", "Cancel"))
                return;
            Templates = Templates.Where(t => t.Name != selected.Name).ToList();
            nameTb.Text = "";
            pairs.Clear();
            FillNames(Templates.Count > 0 ? Templates[0].Name : null);
        }
    }

    // ====================================================================== the equipment table

    /// <summary>One equipment row being edited.</summary>
    public sealed class SbEquipEdit : SbRowBase
    {
        internal const string NoStretch = "(none)";
        internal const string Shared = "(the shared list from Settings)";
        internal const string Nothing = "(write nothing)";
        internal const string TypeMark = "   (type)";
        internal const string MissingMark = "   (missing)";

        internal List<KeyValuePair<string, string>> Pairs = new List<KeyValuePair<string, string>>();
        internal string DetailFamily = "", DetailType = "", Custom = "";
        internal SbSnapshot Model;

        private string name = "", stretch = NoStretch, templateChoice = Shared;
        private List<string> stretchChoices = new List<string> { NoStretch }, templateChoices = new List<string>();

        public string Name
        {
            get { return name; }
            set
            {
                name = value ?? "";
                Notify("Name");
            }
        }

        public string Families
        {
            get { return Pairs.Count == 0 ? "pick the model families..." : SbLogic.PairsText(Pairs); }
        }

        public string FamiliesTip
        {
            get
            {
                if (Pairs.Count == 0) return "Click to pick the model families this equipment type stands for";
                return string.Join("\n", Pairs.Select(p => SbLogic.PairText(p.Key, p.Value))) + (Qty == 0 ? "\n\nNone of these is placed in the model." : "");
            }
        }

        public bool FamiliesMissing { get { return Pairs.Count == 0 || Qty == 0; } }

        public int Qty
        {
            get { return SbEquip.Placed(Model, Pairs); }
        }

        public string Detail
        {
            get { return DetailFamily.Length == 0 ? "pick the detail item..." : SbLogic.PairText(DetailFamily, DetailType); }
        }

        public bool DetailMissing { get { return DetailFamily.Length == 0 || !SbEquip.DetailLoaded(Model, DetailFamily, DetailType); } }

        public string DetailTip
        {
            get
            {
                if (DetailFamily.Length == 0) return "Click to pick the detail item drawn for this equipment";
                return SbLogic.PairText(DetailFamily, DetailType) + (DetailMissing ? "\n\nThis detail item is not loaded in the model." : "");
            }
        }

        public List<string> StretchChoices { get { return stretchChoices; } }

        public string Stretch
        {
            get { return stretch; }
            set
            {
                if (value == null) return;          // WPF passes null while a list is swapped
                stretch = value;
                Notify("Stretch");
            }
        }

        public List<string> TemplateChoices { get { return templateChoices; } }

        public string TemplateChoice
        {
            get { return templateChoice; }
            set
            {
                if (value == null) return;
                templateChoice = value;
                Notify("TemplateChoice");
            }
        }

        internal void SetPairs(List<KeyValuePair<string, string>> pairs)
        {
            Pairs = pairs;
            Notify("Families", "FamiliesTip", "FamiliesMissing", "Qty");
        }

        internal void SetDetail(string family, string type)
        {
            DetailFamily = family ?? "";
            DetailType = type ?? "";
            FillStretch(StretchName());
            Notify("Detail", "DetailTip", "DetailMissing");
        }

        /// <summary>The parameter name chosen to stretch by, without the "(type)" flag.</summary>
        internal string StretchName()
        {
            if (stretch == NoStretch) return "";
            return stretch.EndsWith(TypeMark, StringComparison.Ordinal) ? stretch.Substring(0, stretch.Length - TypeMark.Length) : stretch;
        }

        internal void FillStretch(string current)
        {
            var list = new List<string> { NoStretch };
            List<string>[] lengths;
            string pick = NoStretch;
            if (Model.DetailLengths.TryGetValue(DetailFamily + "\n" + DetailType, out lengths))
            {
                list.AddRange(lengths[0]);
                foreach (string typeName in lengths[1]) if (!lengths[0].Contains(typeName)) list.Add(typeName + TypeMark);
            }
            if (!string.IsNullOrEmpty(current))
            {
                pick = list.FirstOrDefault(n => n == current) ?? list.FirstOrDefault(n => n == current + TypeMark);
                if (pick == null)
                {
                    pick = current;             // kept as saved even when this model's detail item has no such parameter
                    list.Add(current);
                }
            }
            stretchChoices = list;
            Notify("StretchChoices");
            stretch = pick;
            Notify("Stretch");
        }

        /// <summary>Field 5 of the row: empty = shared, *none*, @template, or the row's own pair list (kept as it was).</summary>
        internal string TransferField()
        {
            if (templateChoice == Shared) return "";
            if (templateChoice == Nothing) return SbLogic.TransferNone;
            if (Custom.Length > 0 && templateChoice == CustomLabel()) return Custom;
            string chosen = templateChoice.EndsWith(MissingMark, StringComparison.Ordinal)
                ? templateChoice.Substring(0, templateChoice.Length - MissingMark.Length) : templateChoice;
            return SbLogic.EncodeRowTemplate(chosen);
        }

        internal string CustomLabel()
        {
            return "(its own list: " + SbLogic.DecodePairs(Custom).Count + " pair(s))";
        }

        internal void FillTemplates(List<SbLogic.Template> templates, string field)
        {
            var list = new List<string> { Shared, Nothing };
            string pick = Shared;
            if (Custom.Length > 0) list.Add(CustomLabel());
            list.AddRange(templates.Select(t => t.Name));
            string[] probe = { "", "", "", "", "", field ?? "", "" };
            switch (SbLogic.RowTransferMode(probe))
            {
                case "none":
                    pick = Nothing;
                    break;
                case "custom":
                    pick = CustomLabel();
                    break;
                case "template":
                    string wanted = SbLogic.RowTemplateName(probe);
                    if (templates.Any(t => t.Name == wanted)) pick = wanted;
                    else
                    {
                        pick = wanted + MissingMark;
                        list.Add(pick);
                    }
                    break;
            }
            templateChoices = list;
            Notify("TemplateChoices");
            templateChoice = pick;
            Notify("TemplateChoice");
        }
    }

    /// <summary>Counts shared by the main window's list and the equipment table.</summary>
    internal static class SbEquip
    {
        public static int Placed(SbSnapshot model, List<KeyValuePair<string, string>> pairs)
        {
            if (model == null) return 0;
            int count = 0;
            var whole = new HashSet<string>(pairs.Where(p => p.Value == "*").Select(p => p.Key));
            foreach (KeyValuePair<string, string> pair in pairs)
            {
                if (pair.Value != "*" && whole.Contains(pair.Key)) continue;     // the family is counted once, as a whole
                foreach (SbFamilyRow row in model.Families)
                    if (row.Family == pair.Key && row.Type == pair.Value) count += row.Count;
            }
            return count;
        }

        public static bool DetailLoaded(SbSnapshot model, string family, string type)
        {
            return model != null && model.Details.Any(d => d.Family == family && d.Type == type);
        }
    }

    /// <summary>
    /// The equipment table of one schematic type: equipment name, the model families that are it, the detail item drawn
    /// for each one placed, the parameter to stretch it by (LV) and what is written onto it.
    /// </summary>
    internal sealed class SbEquipmentWindow : SbDialog
    {
        public List<string[]> Rows = new List<string[]>();
        public List<SbLogic.Template> Templates;

        private readonly SbSnapshot model;
        private readonly bool lv;
        private readonly ObservableCollection<SbEquipEdit> edits = new ObservableCollection<SbEquipEdit>();
        private readonly DataGrid grid;

        public SbEquipmentWindow(ThemedWindow owner, SbTab tab, SbSnapshot model, List<string[]> rows, List<SbLogic.Template> templates)
            : base(owner, "Equipment  -  " + tab.Label, "EquipmentBody.xaml", 1180, 600)
        {
            this.model = model;
            lv = tab.Kind == "lv";
            Templates = templates;
            grid = Part<DataGrid>("rows_grid");
            if (!lv) grid.Columns[3].Visibility = Visibility.Collapsed;
            Part<TextBlock>("intro_text").Text =
                "Each row is one kind of equipment: the model families that are it, and the detail item drawn for every one placed in the model." +
                (lv ? "  Stretch by: a length instance parameter of the detail item, set so a board spans the lines leaving it."
                    : "  The detail item's insertion point is where its room places it; connection lines arrive on its bottom edge.");

            foreach (string[] row in rows)
            {
                var edit = new SbEquipEdit { Model = model, Name = row[0], Pairs = SbLogic.RowFamilies(row), DetailFamily = row[3], DetailType = row[4] };
                if (SbLogic.RowTransferMode(row) == "custom") edit.Custom = row[5];
                edit.FillStretch(SbLogic.RowStretchParam(row));
                edit.FillTemplates(Templates, row[5]);
                edits.Add(edit);
            }
            grid.ItemsSource = edits;

            grid.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnCellButton));
            Part<Button>("add_btn").Click += (s, a) =>
            {
                var edit = new SbEquipEdit { Model = model };
                edit.FillStretch("");
                edit.FillTemplates(Templates, "");
                edits.Add(edit);
                grid.SelectedItem = edit;
                grid.ScrollIntoView(edit);
                ShowCount();
            };
            Part<Button>("remove_btn").Click += (s, a) =>
            {
                var edit = grid.SelectedItem as SbEquipEdit;
                if (edit == null)
                {
                    Note("Select the row to remove.");
                    return;
                }
                edits.Remove(edit);
                ShowCount();
            };
            Part<Button>("up_btn").Click += (s, a) => Move(-1);
            Part<Button>("down_btn").Click += (s, a) => Move(1);
            Part<Button>("templates_btn").Click += (s, a) => EditTemplates();

            AddButton("Cancel", null, () => Win.Close());
            AddButton("OK", "GreenBtn", () =>
            {
                Rows = edits.Where(e => e.Name.Trim().Length > 0 || e.Pairs.Count > 0 || e.DetailFamily.Length > 0).Select(ToRow).ToList();
                Accept();
            });
            ShowCount();
        }

        private string[] ToRow(SbEquipEdit edit)
        {
            string name = SbLogic.CleanName(edit.Name);
            if (name.Length == 0) name = edit.Pairs.Count > 0 ? edit.Pairs[0].Key : edit.DetailFamily;
            return new[] { name, SbLogic.EncodePairs(edit.Pairs), "", edit.DetailFamily, edit.DetailType, edit.TransferField(), lv ? edit.StretchName() : "" };
        }

        private void ShowCount()
        {
            Note(edits.Count + " equipment type(s)  |  " + edits.Sum(e => e.Qty) + " model element(s) will be drawn");
        }

        private void Move(int step)
        {
            var edit = grid.SelectedItem as SbEquipEdit;
            if (edit == null) return;
            int at = edits.IndexOf(edit), to = at + step;
            if (to < 0 || to >= edits.Count) return;
            edits.Move(at, to);
            grid.SelectedItem = edit;
        }

        private void OnCellButton(object sender, RoutedEventArgs args)
        {
            var btn = args.OriginalSource as Button;
            var edit = btn == null ? null : btn.DataContext as SbEquipEdit;
            if (edit == null) return;
            grid.SelectedItem = edit;
            switch (btn.Tag as string)
            {
                case "families":
                {
                    var picker = new SbPickerWindow(this, "Model families", model.Families, true, edit.Pairs);
                    if (!picker.ShowModal()) return;
                    edit.SetPairs(picker.Picked);
                    if (edit.Name.Trim().Length == 0 && picker.Picked.Count > 0) edit.Name = picker.Picked[0].Key;
                    ShowCount();
                    break;
                }
                case "detail":
                {
                    var picker = new SbPickerWindow(this, "Detail item", model.Details, false, null, edit.DetailFamily, edit.DetailType);
                    if (!picker.ShowModal()) return;
                    if (picker.Cleared) edit.SetDetail("", "");
                    else if (picker.PickedRow != null) edit.SetDetail(picker.PickedRow.Family, picker.PickedRow.Type);
                    break;
                }
            }
        }

        private void EditTemplates()
        {
            var selected = grid.SelectedItem as SbEquipEdit;
            string open = null;
            if (selected != null && Templates.Any(t => t.Name == selected.TemplateChoice)) open = selected.TemplateChoice;
            // the 'from' lists start from the parameters of the families paired in this table
            var window = new SbTemplatesWindow(this, Templates, model.CategoryParams, null, model.DetailParams, open);
            window.ShowModal();
            Templates = window.Templates;
            foreach (SbEquipEdit edit in edits) edit.FillTemplates(Templates, edit.TransferField());
        }
    }
}
