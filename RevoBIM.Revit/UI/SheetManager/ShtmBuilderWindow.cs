using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using RevoBIM.Tools.SheetManager;

using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;
using Grid = System.Windows.Controls.Grid;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using TextElement = System.Windows.Documents.TextElement;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.SheetManager
{
    /// <summary>
    /// Create sheets from templates: the Duplicate window (shtm_duplicate.BuilderWindow). Sheets and views - pick the sources, say what
    /// text to find, push view templates into the table of sets; Preview and create - every sheet that will be made, created with each
    /// row going green as its sheet lands. Modeless, because Revit runs an external event only while idle; it never writes - Create
    /// hands the job to the main window, which raises the ExternalEvent.
    /// </summary>
    public sealed partial class ShtmBuilderWindow
    {
        private const double WStripe = 10.0, WTemplate = 196.0, WNumber = 118.0, WName = 140.0, WView = 140.0, WParam = 150.0, WActions = 96.0;
        private const double CellHeight = 30.0;
        private const string GlyphCopy = "\uE8C8", GlyphStar = "\uE734", GlyphStarFull = "\uE735", GlyphRemove = "\uE711", PresetMark = "\u2605";
        public const string NoParameter = "(none)";
        private static readonly string[] NameParts = { "Part 1", "Part 2", "Part 3" };

        private static readonly Dictionary<string, string[]> FindColours = new Dictionary<string, string[]>
        {
            { "number", new[] { "BlueBrush", "TintBlueBg" } }, { "name", new[] { "OrangeBrush", "TintOrangeBg" } }, { "view", new[] { "GreenBrush", "TintGreenBg" } },
        };

        private readonly Document doc;
        private readonly Func<ShtmTplJob, bool> templateJob;
        private ShtmTemplateEditor templateEditor;
        private readonly Dictionary<string, string> initialSettings;
        private readonly Func<Dictionary<string, string>> getSettings;
        private readonly List<ShtmSheet> sheets;
        private string mode;
        private readonly Window owner;
        private readonly Func<ShtmDupJob, bool> launch;
        private readonly Action<string> themeChanged;
        public readonly Window Window;

        private HashSet<long> ticked;
        private HashSet<long> pickedIds;
        private readonly Dictionary<string, bool> sections = new Dictionary<string, bool> { { "sources", true }, { "templates", false }, { "sets", false } };
        private string paintedFinds;
        private List<ShtmSetRow> rows = new List<ShtmSetRow>();
        private List<ShtmBatch> batches = new List<ShtmBatch>();
        private List<ShtmSheet> records = new List<ShtmSheet>();
        private List<string> reasons = new List<string> { "starting" };
        private string currentTab = "build";
        private bool running, finished, bulk;
        private int landed, total;
        private Dictionary<string, ShtmSheet> byKey = new Dictionary<string, ShtmSheet>(StringComparer.Ordinal);
        private List<ShtmRow> previewRows = new List<ShtmRow>();
        private ShtmGridState previewState;
        private readonly ShtmPreviewStore store = new ShtmPreviewStore();
        private readonly Dictionary<long, Tuple<ListBoxItem, CheckBox, ShtmSheet>> sourceItems = new Dictionary<long, Tuple<ListBoxItem, CheckBox, ShtmSheet>>();
        private Dictionary<long, Tuple<ListBoxItem, ShtmTemplate>> templateItems = new Dictionary<long, Tuple<ListBoxItem, ShtmTemplate>>();
        private Dictionary<long, CheckBox> templateBoxes = new Dictionary<long, CheckBox>();
        private Dictionary<long, TextBlock> templateApplies = new Dictionary<long, TextBlock>();
        private Dictionary<long, TextBlock> templateMarks = new Dictionary<long, TextBlock>();
        private List<(int Uid, string Key)> picked = new List<(int, string)>();
        private (int Uid, string Key)? anchor;
        private readonly List<List<Tuple<int, string, string>>> fillUndo = new List<List<Tuple<int, string, string>>>();
        private ShtmValuePicker fillPicker;
        private readonly Dictionary<string, TextBlock> headerHints = new Dictionary<string, TextBlock>(StringComparer.Ordinal);
        private readonly Dictionary<string, Border> headerCells = new Dictionary<string, Border>(StringComparer.Ordinal);
        private readonly Dictionary<(int, string), Border> cellShells = new Dictionary<(int, string), Border>();
        private readonly Dictionary<(int, string), TextBox> cellBoxes = new Dictionary<(int, string), TextBox>();
        private readonly Dictionary<int, Tuple<Border, TextBlock, Button, TextBlock>> rowParts = new Dictionary<int, Tuple<Border, TextBlock, Button, TextBlock>>();
        private List<KeyValuePair<string, string>> rowStateList = new List<KeyValuePair<string, string>>();
        private List<string> viewExampleList = new List<string>();
        private List<double> colWidths;
        private string measuredFinds;
        private DispatcherTimer timer;
        private bool syncingNames, fillingPresets;
        private List<ShtmValuePicker> namePickers = new List<ShtmValuePicker>();

        // the model, read once
        private Dictionary<long, ShtmView> views;
        private List<ShtmPlacement> placements;
        private Dictionary<long, List<ShtmPlacement>> placedBySheet;
        private List<ShtmTemplate> templates;
        private List<string> viewNames;
        private List<string> allNumbers;
        private List<string> parameters;
        private HashSet<string> sheetParamNames;
        private List<string> keys;
        private Dictionary<string, List<string>> projectValues;
        private double[] templateWidths;

        public ShtmBuilderWindow(Document doc, Dictionary<string, string> settings, IEnumerable<ShtmSheet> sheets, IEnumerable<long> pickedIds, string mode,
                                 Window owner, Func<ShtmDupJob, bool> launch, Action<string> themeChanged, Func<Dictionary<string, string>> getSettings,
                                 Func<ShtmTplJob, bool> templateJob)
        {
            this.doc = doc;
            this.templateJob = templateJob;
            initialSettings = settings;
            this.getSettings = getSettings;
            this.sheets = sheets.ToList();
            this.mode = mode;
            this.owner = owner;
            this.launch = launch;
            this.themeChanged = themeChanged;
            ticked = new HashSet<long>(pickedIds ?? Enumerable.Empty<long>());
            this.pickedIds = new HashSet<long>(ticked);

            Window = ShtmUi.LoadWindow("ShtmDuplicate.xaml", mode);
            new ShtmUi.Chrome(Window, null, null, true, () => running);
            ShtmUi.Dress(Window, () => this.mode, true);
            F<Button>("ThemeChip").Content = ShtmUi.Label(mode);

            ReadModel();
            FillOptions();
            BuildSources();
            BuildTemplateFilters();
            BuildTemplates();
            BuildFillBar();
            BuildConfirmHeader();
            BuildConfirmRows();
            Wire();
            BuildNamePush();
            FillFindPresets(null);
            PaintTemplateButtons();
            PaintSections();
            Tab("build");
            Refresh();
        }

        private T F<T>(string name) where T : class
        {
            return Window.FindName(name) as T;
        }

        private TextBlock Status
        {
            get { return F<TextBlock>("StatusText"); }
        }

        // ============ reading ============

        private void ReadModel()
        {
            views = ShtmModel.ReadViews(doc);
            placements = ShtmModel.PlacedOnSheets(doc, sheets.Select(s => s.Id));
            placedBySheet = new Dictionary<long, List<ShtmPlacement>>();
            foreach (ShtmPlacement placed in placements)
            {
                List<ShtmPlacement> list;
                if (!placedBySheet.TryGetValue(placed.Sheet, out list)) placedBySheet[placed.Sheet] = list = new List<ShtmPlacement>();
                list.Add(placed);
            }
            templates = ShtmBatchRules.TemplateRecords(ShtmModel.ViewTemplates(doc));
            viewNames = views.Values.Select(v => v.Name).ToList();
            allNumbers = new List<string>();
            try
            {
                foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
                    allNumbers.Add(ShtmModel.SheetNumber(sheet));
            }
            catch (Exception)
            {
                allNumbers = sheets.Select(s => s.Number).ToList();
            }
            parameters = ShtmModel.GroupingParameters(doc, Settings());
            try
            {
                sheetParamNames = new HashSet<string>(ShtmModel.SheetParameterNames(doc), StringComparer.Ordinal);
            }
            catch (Exception)
            {
                sheetParamNames = new HashSet<string>(StringComparer.Ordinal);
            }
            keys = ShtmBatchRules.CellKeys(parameters);
            projectValues = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string name in parameters)
            {
                try
                {
                    projectValues[name] = ShtmModel.ProjectValues(doc, name);
                }
                catch (Exception)
                {
                    projectValues[name] = new List<string>();
                }
            }
        }

        /// <summary>The settings as they are now - the main window replaces its settings when Settings is applied.</summary>
        private Dictionary<string, string> Settings()
        {
            if (getSettings != null)
            {
                try
                {
                    Dictionary<string, string> current = getSettings();
                    if (current != null) return current;
                }
                catch (Exception)
                {
                }
            }
            return initialSettings;
        }

        private List<string> NameSlots()
        {
            return ShtmCore.SplitSlots(ShtmCore.Get(Settings(), "name_parameters"));
        }

        /// <summary>The name push parameters when the tick is on and any are set, else null.</summary>
        private List<string> PushedParams()
        {
            if (F<CheckBox>("PushNamesBox").IsChecked != true) return null;
            List<string> slots = NameSlots();
            return slots.Any(s => s.Length > 0) ? slots : null;
        }

        private string Delimiter()
        {
            return ShtmCore.DelimiterOf(ShtmCore.Get(Settings(), "name_delimiter"));
        }

        // ---- the sheet names into sheet parameters, on the first page ----

        private void BuildNamePush()
        {
            var host = F<Panel>("NamePushHost");
            host.Children.Clear();
            namePickers = new List<ShtmValuePicker>();
            var names = new List<string> { NoParameter };
            names.AddRange((sheetParamNames ?? new HashSet<string>()).OrderBy(n => n, ShtmCore.Natural));
            List<string> slots = NameSlots();
            for (int index = 0; index < NameParts.Length; index++)
            {
                var line = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                line.ColumnDefinitions.Add(ShtmUi.Column(110.0));
                line.ColumnDefinitions.Add(ShtmUi.Column(null));
                TextBlock caption = ShtmUi.TextBlockOf(NameParts[index], "Lbl.Body");
                caption.VerticalAlignment = VerticalAlignment.Center;
                line.Children.Add(caption);
                string current = index < slots.Count && slots[index].Length > 0 ? slots[index] : NoParameter;
                var offered = new List<string>(names);
                if (!offered.Contains(current)) offered.Add(current);
                var picker = new ShtmValuePicker(offered, current, null, "pick a sheet parameter", true, text => ShtmUi.Safe(NamePushChanged));
                Grid.SetColumn(picker.Root, 1);
                line.Children.Add(picker.Root);
                host.Children.Add(line);
                namePickers.Add(picker);
            }
            syncingNames = true;
            try
            {
                F<TextBox>("NameDelimiterBox").Text = Delimiter();
                F<CheckBox>("WriteNamesBox").IsChecked = F<CheckBox>("PushNamesBox").IsChecked == true;
            }
            finally
            {
                syncingNames = false;
            }
            PaintNamePush();
        }

        /// <summary>A parameter picked or the delimiter typed: saved straight away, so Preview, the run and Settings agree.</summary>
        private void NamePushChanged()
        {
            if (syncingNames) return;
            var chosen = new List<string>();
            foreach (ShtmValuePicker picker in namePickers)
            {
                string text = picker.Text.Trim();
                if (text == NoParameter || chosen.Contains(text)) text = "";
                chosen.Add(text);
            }
            Dictionary<string, string> settings = Settings();
            settings["name_parameters"] = ShtmCore.JoinSlots(chosen);
            settings["name_delimiter"] = ShtmCore.DelimiterStored(F<TextBox>("NameDelimiterBox").Text);
            ShtmCore.TrySave(settings);
            PaintNamePush();
            Later();
        }

        /// <summary>The tick here and the one on the Preview page are one setting.</summary>
        private void WriteNamesToggled(CheckBox sender)
        {
            if (syncingNames) return;
            syncingNames = true;
            try
            {
                bool on = sender.IsChecked == true;
                foreach (string name in new[] { "WriteNamesBox", "PushNamesBox" })
                {
                    var box = F<CheckBox>(name);
                    if (!ReferenceEquals(box, sender)) box.IsChecked = on;
                }
            }
            finally
            {
                syncingNames = false;
            }
            PaintNamePush();
            PushNamesChanged();
        }

        private void PaintNamePush()
        {
            var line = F<TextBlock>("NamePushExample");
            bool on = F<CheckBox>("WriteNamesBox").IsChecked == true;
            F<UIElement>("NamePushBody").Opacity = on ? 1.0 : 0.55;
            List<string> slots = NameSlots();
            var mapped = slots.Where(p => p.Length > 0).ToList();
            if (mapped.Count == 0)
            {
                line.Text = "Pick at least one sheet parameter to write to.";
                return;
            }
            string sample = records.Count > 0 ? records[0].Value(ShtmBatchRules.ColName) : "";
            if (sample.Length == 0)
            {
                List<ShtmSheet> sources = Sources();
                sample = sources.Count > 0 ? sources[0].Name : "";
            }
            if (sample.Length == 0)
            {
                line.Text = "Split on " + Delimiter() + ", in order.";
                return;
            }
            Dictionary<string, string> parts = ShtmBatchRules.NamePushValues(sample, slots, new string[0], Delimiter());
            line.Text = "e.g.  " + sample + "\n" + string.Join("\n", mapped.Select(p =>
            {
                string value;
                return "   " + p + "  \u2192  " + (parts.TryGetValue(p, out value) && value.Length > 0 ? value : "-");
            }));
        }

        private List<string> PreviewColumns()
        {
            return ShtmBatchRules.PreviewColumns(parameters, PushedParams());
        }

        private void PaintPushNames()
        {
            var box = F<CheckBox>("PushNamesBox");
            var note = F<TextBlock>("PushNamesNote");
            var mapped = NameSlots().Where(p => p.Length > 0).ToList();
            if (mapped.Count == 0)
            {
                box.IsEnabled = false;
                note.Text = "No sheet name parameters are set - choose them under Text to find on the first page, or in Settings.";
                note.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
                return;
            }
            box.IsEnabled = !running && !finished;
            var missing = mapped.Where(p => sheetParamNames.Count > 0 && !sheetParamNames.Contains(p)).ToList();
            string warning = "";
            if (missing.Count > 0)
                warning = "   " + string.Join(", ", missing) + " " + (missing.Count == 1 ? "is" : "are") + " not a sheet parameter in this project - nothing will be " +
                          "written to " + (missing.Count == 1 ? "it" : "them") + ".";
            if (box.IsChecked != true)
            {
                note.Text = "Off - nothing is written to " + string.Join(", ", mapped) + "." + warning;
                note.SetResourceReference(TextBlock.ForegroundProperty, missing.Count > 0 ? "OrangeBrush" : "MutedBrush");
                return;
            }
            ShtmSheet first = records.Count > 0 ? records[0] : null;
            string sample = first != null ? first.Value(ShtmBatchRules.ColName) : "";
            if (sample.Length > 0)
            {
                ShtmBatch batch = batches.FirstOrDefault(b => b.Index == first.Batch);
                Dictionary<string, string> parts = ShtmBatchRules.NamePushValues(sample, NameSlots(), batch != null ? batch.Grouping.Keys.ToList() : new List<string>(),
                                                                                 Delimiter());
                string shown = string.Join("   \u00B7   ", mapped.Select(p =>
                {
                    string value;
                    return p + ": " + (parts.TryGetValue(p, out value) && value.Length > 0 ? value : "-");
                }));
                note.Text = "Split on " + Delimiter() + " :   " + sample + "   \u2192   " + shown + warning;
            }
            else
            {
                note.Text = "Split on " + Delimiter() + " into " + string.Join(", ", mapped) + ", in order." + warning;
            }
            note.SetResourceReference(TextBlock.ForegroundProperty, missing.Count > 0 ? "OrangeBrush" : "TextBrush");
        }

        /// <summary>The tick adds or takes away the name-part columns in the preview.</summary>
        private void PushNamesChanged()
        {
            Refresh();
            if (previewState == null) return;
            previewState.Columns = PreviewColumns();
            previewState.DropMissingSorts();
            GroupPreview();
            FillPreview(true);
        }

        private Dictionary<string, ShtmPreset> Presets()
        {
            return ShtmBatchRules.PresetsFromText(ShtmCore.Get(Settings(), "template_presets"));
        }

        /// <summary>The ticked sheets, in drawing-number order.</summary>
        public List<ShtmSheet> Sources()
        {
            return sheets.Where(s => ticked.Contains(s.Id)).OrderBy(s => s.Number, ShtmCore.Natural).ToList();
        }

        // ============ options ============

        private void FillOptions()
        {
            Dictionary<string, string> settings = Settings();
            F<TextBox>("NumFind").Text = ShtmCore.Get(settings, "dup_number_find");
            F<TextBox>("NameFind").Text = ShtmCore.Get(settings, "dup_name_find");
            F<TextBox>("ViewFind").Text = ShtmCore.Get(settings, "dup_view_find");
            var ticks = new[]
            {
                new[] { "MatchCase", "dup_sheet_match_case" }, new[] { "PushNamesBox", "dup_write_name_params" },
                new[] { "CopySheetParams", "dup_copy_sheet_params" }, new[] { "CopyTitleblockParams", "dup_copy_titleblock_params" },
                new[] { "RetainRoomNames", "dup_retain_room_names" }, new[] { "CopyGridExtents", "dup_grid_extents" },
                new[] { "IncludeLegends", "dup_include_legends" }, new[] { "StripAnnotation", "dup_strip_annotation" },
                new[] { "StripLines", "dup_strip_lines" }, new[] { "TagRooms", "dup_tag_rooms" }, new[] { "DupAllDependents", "dup_all_dependents" },
                new[] { "PlaceNewParent", "dup_place_new_parent" },
            };
            foreach (string[] pair in ticks) F<CheckBox>(pair[0]).IsChecked = ShtmCore.AsBool(ShtmCore.Get(settings, pair[1]));
            bool detailing = ShtmCore.AsBool(ShtmCore.Get(settings, "dup_with_detailing"));
            F<RadioButton>("DupWithDetailing").IsChecked = detailing;
            F<RadioButton>("DupPlain").IsChecked = !detailing;
            foreach (string[] pair in new[] { new[] { "LegendMode", "dup_legends" }, new[] { "ScheduleMode", "dup_schedules" }, new[] { "DraftingMode", "dup_drafting" } })
            {
                var box = F<ComboBox>(pair[0]);
                string[] choices = ShtmCore.ModeChoices[pair[1]];
                box.Items.Clear();
                foreach (string choice in choices) box.Items.Add(ShtmUi.ComboItem(ShtmCore.ModeLabels[choice]));
                box.SelectedIndex = Math.Max(0, Array.IndexOf(choices, ShtmCore.Get(settings, pair[1], choices[0])));
            }
            PaintLegendMode();
        }

        private void PaintLegendMode()
        {
            F<ComboBox>("LegendMode").IsEnabled = F<CheckBox>("IncludeLegends").IsChecked == true;
        }

        private string Mode(string control, string key)
        {
            string[] choices = ShtmCore.ModeChoices[key];
            int index = F<ComboBox>(control).SelectedIndex;
            return index >= 0 && index < choices.Length ? choices[index] : choices[0];
        }

        private bool On(string name)
        {
            var box = F<System.Windows.Controls.Primitives.ToggleButton>(name);
            return box != null && box.IsChecked == true;
        }

        public ShtmDupOptions Options()
        {
            return new ShtmDupOptions
            {
                MatchCase = On("MatchCase"), ViewMatchCase = On("MatchCase"), WithDetailing = On("DupWithDetailing"), RetainRoomNames = On("RetainRoomNames"),
                GridExtents = On("CopyGridExtents"), Parents = true, NameDelimiter = ShtmCore.DelimiterOf(ShtmCore.Get(Settings(), "name_delimiter")),
                IncludeLegends = On("IncludeLegends"), StripAnnotation = On("StripAnnotation"), StripLines = On("StripLines"), TagRooms = On("TagRooms"),
                AllDependents = On("DupAllDependents"), PlaceNewParent = On("PlaceNewParent"), WriteNameParams = On("PushNamesBox"),
                CopySheetParams = On("CopySheetParams"), CopyTitleblockParams = On("CopyTitleblockParams"), CopyRevisions = false,
                Legends = Mode("LegendMode", "dup_legends"), Schedules = Mode("ScheduleMode", "dup_schedules"), Drafting = Mode("DraftingMode", "dup_drafting"),
            };
        }

        public ShtmFinds Finds()
        {
            return new ShtmFinds
            {
                Number = F<TextBox>("NumFind").Text ?? "", Name = F<TextBox>("NameFind").Text ?? "", View = F<TextBox>("ViewFind").Text ?? "",
                MatchCase = On("MatchCase"),
            };
        }

        private void Remember()
        {
            Dictionary<string, string> settings = Settings();
            ShtmFinds finds = Finds();
            ShtmDupOptions options = Options();
            settings["dup_number_find"] = finds.Number;
            settings["dup_name_find"] = finds.Name;
            settings["dup_view_find"] = finds.View;
            settings["dup_sheet_match_case"] = ShtmCore.BoolText(finds.MatchCase);
            settings["dup_with_detailing"] = ShtmCore.BoolText(options.WithDetailing);
            settings["dup_retain_room_names"] = ShtmCore.BoolText(options.RetainRoomNames);
            settings["dup_grid_extents"] = ShtmCore.BoolText(options.GridExtents);
            settings["dup_include_legends"] = ShtmCore.BoolText(options.IncludeLegends);
            settings["dup_strip_annotation"] = ShtmCore.BoolText(options.StripAnnotation);
            settings["dup_strip_lines"] = ShtmCore.BoolText(options.StripLines);
            settings["dup_tag_rooms"] = ShtmCore.BoolText(options.TagRooms);
            settings["dup_all_dependents"] = ShtmCore.BoolText(options.AllDependents);
            settings["dup_place_new_parent"] = ShtmCore.BoolText(options.PlaceNewParent);
            settings["dup_write_name_params"] = ShtmCore.BoolText(options.WriteNameParams);
            settings["dup_copy_sheet_params"] = ShtmCore.BoolText(options.CopySheetParams);
            settings["dup_copy_titleblock_params"] = ShtmCore.BoolText(options.CopyTitleblockParams);
            settings["dup_legends"] = options.Legends;
            settings["dup_schedules"] = options.Schedules;
            settings["dup_drafting"] = options.Drafting;
            ShtmCore.TrySave(settings);
        }

        // ============ column one: sources ============

        /// <summary>One item per sheet, built once; the search hides items rather than rebuilding them, so a tick is never lost.</summary>
        private void BuildSources()
        {
            var listing = F<ListBox>("SourceList");
            listing.Items.Clear();
            sourceItems.Clear();
            foreach (ShtmSheet sheet in sheets.OrderBy(s => s.Number, ShtmCore.Natural))
            {
                var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
                CheckBox box = ShtmUi.CheckBoxOf(label, ticked.Contains(sheet.Id));
                box.ToolTip = sheet.Number + "\n" + sheet.Name;
                long id = sheet.Id;
                box.Checked += (s, e) => ShtmUi.Safe(() => SourceTicked(id, true));
                box.Unchecked += (s, e) => ShtmUi.Safe(() => SourceTicked(id, false));
                var item = new ListBoxItem { Content = box };
                ShtmUi.Styled(item, "Lst.Item");
                listing.Items.Add(item);
                sourceItems[id] = Tuple.Create(item, box, sheet);
            }
            PaintFinds(Finds(), true);
            if (pickedIds.Count > 0)
            {
                F<UIElement>("PickedOnlyBar").Visibility = Visibility.Visible;
                F<CheckBox>("PickedOnlyBox").Content = "Only the " + ShtmCore.Plural(pickedIds.Count, "sheet") + " selected";
                F<CheckBox>("PickedOnlyBox").IsChecked = true;
            }
            else
            {
                F<UIElement>("PickedOnlyBar").Visibility = Visibility.Collapsed;
            }
            FilterSources();
            CountSources();
        }

        private void SourceTicked(long id, bool on)
        {
            if (on) ticked.Add(id);
            else ticked.Remove(id);
            if (bulk) return;
            CountSources();
            Later();
        }

        private void CountSources()
        {
            string text = ticked.Count + " of " + ShtmCore.Plural(sheets.Count, "sheet") + " ticked";
            F<TextBlock>("SourceCount").Text = text;
            if (PickedOnly()) text += "   \u00B7   showing the " + pickedIds.Count + " selected";
            F<TextBlock>("SourcesSummary").Text = text;
        }

        /// <summary>Duplicate pressed again with other rows picked in the main table: those become the ticked sources.</summary>
        public void UsePicked(IEnumerable<long> picked)
        {
            var list = picked.ToList();
            if (running || finished || list.Count == 0) return;
            pickedIds = new HashSet<long>(list);
            bulk = true;
            try
            {
                foreach (var pair in sourceItems) pair.Value.Item2.IsChecked = pickedIds.Contains(pair.Key);
            }
            finally
            {
                bulk = false;
            }
            ticked = new HashSet<long>(pickedIds);
            F<UIElement>("PickedOnlyBar").Visibility = Visibility.Visible;
            F<CheckBox>("PickedOnlyBox").Content = "Only the " + ShtmCore.Plural(pickedIds.Count, "sheet") + " selected";
            F<CheckBox>("PickedOnlyBox").IsChecked = true;
            OpenSection("sources", true);
            FilterSources();
            CountSources();
            Refresh();
        }

        private bool PickedOnly()
        {
            return pickedIds.Count > 0 && F<CheckBox>("PickedOnlyBox").IsChecked == true;
        }

        /// <summary>The search and the selected-only tick decide what shows; hiding never unticks.</summary>
        private void FilterSources()
        {
            string[] words = (F<TextBox>("SourceSearch").Text ?? "").Trim().ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            bool only = PickedOnly();
            foreach (var pair in sourceItems)
            {
                ShtmSheet sheet = pair.Value.Item3;
                string text = (sheet.Number + " " + sheet.Name).ToLowerInvariant();
                bool shown = words.All(w => text.Contains(w));
                if (only && !pickedIds.Contains(pair.Key)) shown = false;
                pair.Value.Item1.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        // ---- the found text, highlighted ----

        private static Run SmallRun(string text, string brush)
        {
            var run = new Run(text) { FontSize = 11 };
            run.SetResourceReference(TextElement.ForegroundProperty, brush);
            return run;
        }

        private static void AddSpans(InlineCollection inlines, IEnumerable<KeyValuePair<string, bool>> spans, string foundBrush, double size = 0,
                                     string plainBrush = null)
        {
            foreach (var span in spans)
            {
                var run = new Run(span.Key);
                if (size > 0) run.FontSize = size;
                if (span.Value)
                {
                    run.FontWeight = FontWeights.Bold;
                    run.SetResourceReference(TextElement.ForegroundProperty, foundBrush);
                }
                else if (plainBrush != null)
                {
                    run.SetResourceReference(TextElement.ForegroundProperty, plainBrush);
                }
                inlines.Add(run);
            }
        }

        /// <summary>
        /// Every source label painted with what the finds catch - number bold blue, name bold orange, each view's find bold green - and
        /// the views on it underneath with what the run does to each.
        /// </summary>
        private void PaintFinds(ShtmFinds finds, bool force)
        {
            ShtmDupOptions options = Options();
            string key = string.Join("\u001F", finds.Number, finds.Name, finds.View, finds.MatchCase, options.Legends, options.Schedules, options.Drafting,
                                     options.IncludeLegends);
            if (key == paintedFinds && !force) return;
            paintedFinds = key;
            bool matchCase = finds.MatchCase;
            foreach (var pair in sourceItems)
            {
                ShtmSheet sheet = pair.Value.Item3;
                var label = (TextBlock)pair.Value.Item2.Content;
                InlineCollection inlines = label.Inlines;
                inlines.Clear();
                AddSpans(inlines, ShtmCore.HighlightSpans(sheet.Number, finds.Number, matchCase), "BlueBrush");
                inlines.Add(new Run("   "));
                AddSpans(inlines, ShtmCore.HighlightSpans(sheet.Name, finds.Name, matchCase), "OrangeBrush");
                List<ShtmPlacement> placed;
                if (!placedBySheet.TryGetValue(pair.Key, out placed)) placed = new List<ShtmPlacement>();
                int more;
                List<ShtmSourceLine> lines = ShtmBatchRules.SourceViewLines(pair.Key, placed, views, options, finds.View, matchCase, out more);
                foreach (ShtmSourceLine line in lines)
                {
                    inlines.Add(new LineBreak());
                    inlines.Add(SmallRun("      \u25B8  ", "MutedBrush"));
                    bool kept = line.Action == ShtmPlan.Reuse || line.Action == ShtmPlan.Skip;
                    AddSpans(inlines, line.Spans, "FoundGreen", 11, kept ? "MutedBrush" : null);
                    if (line.Note.Length > 0) inlines.Add(SmallRun("   \u00B7  " + line.Note, "MutedBrush"));
                }
                if (more > 0)
                {
                    inlines.Add(new LineBreak());
                    inlines.Add(SmallRun("      +" + more + " more view" + (more == 1 ? "" : "s"), "MutedBrush"));
                }
                if (lines.Count == 0)
                {
                    inlines.Add(new LineBreak());
                    inlines.Add(SmallRun("      no views on this sheet", "MutedBrush"));
                }
            }
        }

        // ---- the three groups ----

        public void OpenSection(string key, bool opened)
        {
            sections[key] = opened;
            PaintSections();
        }

        /// <summary>An open group shares the height with any other open one; a shut group is just its heading.</summary>
        private void PaintSections()
        {
            var weights = new Dictionary<string, double> { { "sources", 1.0 }, { "templates", 1.0 }, { "sets", 1.4 } };
            foreach (string[] pair in new[] { new[] { "sources", "Sources" }, new[] { "templates", "Templates" }, new[] { "sets", "Sets" } })
            {
                bool opened = sections[pair[0]];
                F<UIElement>(pair[1] + "Body").Visibility = opened ? Visibility.Visible : Visibility.Collapsed;
                F<RowDefinition>(pair[1] + "Row").Height = opened ? new GridLength(weights[pair[0]], GridUnitType.Star) : GridLength.Auto;
                F<UIElement>(pair[1] + "Chevron").RenderTransform = new RotateTransform(opened ? 90 : 0);
            }
        }

        private void TickShown(bool on)
        {
            bulk = true;
            try
            {
                foreach (var pair in sourceItems)
                {
                    if (on && pair.Value.Item1.Visibility != Visibility.Visible) continue;
                    pair.Value.Item2.IsChecked = on;
                }
            }
            finally
            {
                bulk = false;
            }
            CountSources();
            Refresh();
        }

        // ============ column two: view templates ============

        private void BuildTemplateFilters()
        {
            var family = F<ComboBox>("FamilyFilter");
            string held = ShtmUi.ComboText(family);
            family.Items.Clear();
            List<string> names = ShtmBatchRules.Families(templates);
            foreach (string name in names) family.Items.Add(ShtmUi.ComboItem(name));
            string wanted = names.Contains(held) ? held : ShtmBatchRules.DefaultFamilyOf(templates);
            family.SelectedIndex = Math.Max(0, names.IndexOf(wanted));
            FillTypeFilter();
        }

        private void FillTypeFilter()
        {
            var box = F<ComboBox>("TypeFilter");
            string held = ShtmUi.ComboText(box);
            box.Items.Clear();
            List<string> names = ShtmBatchRules.TypesIn(templates, ShtmUi.ComboText(F<ComboBox>("FamilyFilter")));
            foreach (string name in names) box.Items.Add(ShtmUi.ComboItem(name));
            box.SelectedIndex = Math.Max(0, names.IndexOf(held));
        }

        private static TextBlock Trimmed(string text)
        {
            return new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        }

        private void BuildTemplates()
        {
            var header = F<Grid>("TemplateHeader");
            header.ColumnDefinitions.Clear();
            header.Children.Clear();
            header.Margin = new Thickness(4, 0, 4 + SystemParameters.VerticalScrollBarWidth, 4);
            double familyWidth = Math.Min(120.0, Math.Max(82.0, Widest(templates.Select(t => Tuple.Create(t.Family, 12.5, false))
                                                                                .Concat(new[] { Tuple.Create("Family", 11.0, false) })) + 12));
            double typeWidth = Math.Min(150.0, Math.Max(104.0, Widest(templates.Select(t => Tuple.Create(t.Type, 12.5, false))
                                                                              .Concat(new[] { Tuple.Create("Type", 11.0, false) })) + 12));
            templateWidths = new[] { double.NaN, familyWidth, typeWidth, 30, 18 };
            string[] captions = { "Template", "Family", "Type", "On", "" };
            for (int index = 0; index < captions.Length; index++)
            {
                header.ColumnDefinitions.Add(index == 0 ? ShtmUi.Column(null) : ShtmUi.Column(templateWidths[index]));
                TextBlock caption = ShtmUi.TextBlockOf(captions[index], "Lbl.Muted");
                caption.FontSize = 11;
                if (index == 0) caption.Margin = new Thickness(24, 0, 0, 0);
                Grid.SetColumn(caption, index);
                header.Children.Add(caption);
            }
            var listing = F<ListBox>("TemplateList");
            listing.Items.Clear();
            templateItems = new Dictionary<long, Tuple<ListBoxItem, ShtmTemplate>>();
            templateBoxes = new Dictionary<long, CheckBox>();
            templateApplies = new Dictionary<long, TextBlock>();
            templateMarks = new Dictionary<long, TextBlock>();
            foreach (ShtmTemplate template in templates)
            {
                var line = new Grid();
                for (int index = 0; index < templateWidths.Length; index++)
                    line.ColumnDefinitions.Add(index == 0 ? ShtmUi.Column(null) : ShtmUi.Column(templateWidths[index]));
                CheckBox box = ShtmUi.CheckBoxOf(Trimmed(template.Name));
                box.ToolTip = template.Name;
                long id = template.Id;
                box.Checked += (s, e) => ShtmUi.Safe(() =>
                {
                    Tuple<ListBoxItem, ShtmTemplate> entry;
                    if (templateItems.TryGetValue(id, out entry)) F<ListBox>("TemplateList").SelectedItem = entry.Item1;
                    CountTemplates();
                });
                box.Unchecked += (s, e) => ShtmUi.Safe(() => CountTemplates());
                Grid.SetColumn(box, 0);
                line.Children.Add(box);
                int column = 1;
                foreach (string text in new[] { template.Family, template.Type })
                {
                    TextBlock cell = ShtmUi.TextBlockOf(text, "Lbl.Muted");
                    cell.TextTrimming = TextTrimming.CharacterEllipsis;
                    cell.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(cell, column++);
                    line.Children.Add(cell);
                }
                TextBlock applies = ShtmUi.TextBlockOf("", "Lbl.Muted");
                applies.VerticalAlignment = VerticalAlignment.Center;
                applies.ToolTip = "How many of the views on the ticked source sheets this template would go on";
                Grid.SetColumn(applies, 3);
                line.Children.Add(applies);
                TextBlock mark = ShtmUi.TextBlockOf("", "Lbl.Body");
                mark.VerticalAlignment = VerticalAlignment.Center;
                mark.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
                Grid.SetColumn(mark, 4);
                line.Children.Add(mark);
                var item = new ListBoxItem { Content = line, ToolTip = "Double-click to add it as a set straight away", Tag = template.Id };
                ShtmUi.Styled(item, "Lst.Item");
                ShtmTemplate held = template;
                item.MouseDoubleClick += (s, e) => ShtmUi.Safe(() =>
                {
                    if (running) return;
                    AddSets(new List<ShtmTemplate> { held });
                    e.Handled = true;
                });
                listing.Items.Add(item);
                templateItems[template.Id] = Tuple.Create(item, template);
                templateBoxes[template.Id] = box;
                templateApplies[template.Id] = applies;
                templateMarks[template.Id] = mark;
            }
            FilterTemplates();
            UpdateApplies(null);
            PaintTemplatePresets();
        }

        // ---- duplicate, rename, edit a view template ----

        /// <summary>The template the buttons act on: the one clicked in the list, or failing that the only one ticked.</summary>
        private ShtmTemplate PickedTemplate()
        {
            var item = F<ListBox>("TemplateList").SelectedItem as ListBoxItem;
            Tuple<ListBoxItem, ShtmTemplate> entry;
            if (item != null && item.Tag is long && templateItems.TryGetValue((long)item.Tag, out entry)) return entry.Item2;
            var tickedTemplates = templateBoxes.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToList();
            if (tickedTemplates.Count == 1) return templateItems[tickedTemplates[0]].Item2;
            return null;
        }

        private void PaintTemplateButtons()
        {
            bool on = PickedTemplate() != null && !running && templateJob != null;
            foreach (string name in new[] { "TplDuplicateBtn", "TplRenameBtn", "TplEditBtn" }) F<Button>(name).IsEnabled = on;
        }

        private void SendTemplateJob(ShtmTplJob job, string said)
        {
            if (templateJob == null || !templateJob(job))
            {
                Status.Text = "Revit would not take the request - nothing was changed";
                return;
            }
            Status.Text = said;
        }

        private void DuplicateTemplate()
        {
            ShtmTemplate template = PickedTemplate();
            if (template == null) return;
            HashSet<string> taken = ShtmVt.TakenNames(doc);
            string name = ShtmUi.AskText(mode, Window, "Duplicate view template",
                                         "A copy of '" + template.Name + "', with every setting and Include tick it has. What should the copy be called?",
                                         ShtmCore.CopyName(template.Name, new HashSet<string>(taken, StringComparer.Ordinal)), "Duplicate");
            if (name == null) return;
            if (taken.Contains(name.Trim().ToLowerInvariant()))
            {
                ShtmUi.Message(mode, Window, "That name is taken", "A view or template is already called '" + name + "'.");
                return;
            }
            SendTemplateJob(new ShtmTplJob { Action = "duplicate", Id = template.Id, Name = name, Done = TemplateDone(template, "duplicated") },
                            "duplicating " + template.Name + "...");
        }

        private void RenameTemplate()
        {
            ShtmTemplate template = PickedTemplate();
            if (template == null) return;
            string name = ShtmUi.AskText(mode, Window, "Rename view template", "A new name for '" + template.Name + "'.", template.Name, "Rename");
            if (name == null || name == template.Name) return;
            HashSet<string> taken = ShtmVt.TakenNames(doc);
            taken.Remove(template.Name.Trim().ToLowerInvariant());
            if (taken.Contains(name.Trim().ToLowerInvariant()))
            {
                ShtmUi.Message(mode, Window, "That name is taken", "A view or template is already called '" + name + "'.");
                return;
            }
            SendTemplateJob(new ShtmTplJob { Action = "rename", Id = template.Id, Name = name, Done = TemplateDone(template, "renamed") },
                            "renaming " + template.Name + "...");
        }

        private void EditTemplate()
        {
            ShtmTemplate template = PickedTemplate();
            if (template == null || templateJob == null) return;
            if (templateEditor != null)
            {
                try
                {
                    if (templateEditor.Window.IsVisible) templateEditor.Window.Close();
                }
                catch (Exception)
                {
                }
            }
            try
            {
                var editor = new ShtmTemplateEditor(doc, template.Id, templateJob, mode, Window,
                                                    (id, report) => TemplateDone(template, "edited")(report));
                templateEditor = editor;
                editor.Show();
            }
            catch (Exception error)
            {
                string text = error.ToString();
                ShtmCore.Log("the view template editor would not open:\n" + text);
                ShtmUi.Message(mode, Window, "The editor would not open",
                               "Editing " + template.Name + " failed before the window could open. Diagnostics in the main window collects this for " +
                               "sending back:\n\n" + (text.Length > 1500 ? text.Substring(text.Length - 1500) : text));
            }
        }

        /// <summary>After Revit has run a template job: re-read the templates, carry a rename through, and say what happened.</summary>
        private Action<ShtmTplReport> TemplateDone(ShtmTemplate template, string verb)
        {
            return report => ShtmUi.Safe(() =>
            {
                if (!report.Ok)
                {
                    Status.Text = template.Name + " was not " + verb + ": " + string.Join("; ", report.Problems);
                    return;
                }
                string newName = report.Name;
                string oldName = template.Name;
                string said = oldName + " " + verb;
                if (verb == "duplicated") said = oldName + " duplicated as " + newName;
                else if (!string.IsNullOrEmpty(newName) && newName != oldName) said = oldName + " " + verb + " - now " + newName;
                if (verb == "renamed" || (verb == "edited" && !string.IsNullOrEmpty(newName)))
                {
                    CarryRename(template.Id, oldName, newName);
                    if (!string.IsNullOrEmpty(newName)) template.Name = newName;
                }
                ReloadTemplates(report.Id);
                if (report.Refused.Count > 0) said += " - " + ShtmCore.Plural(report.Refused.Count, "value") + " would not take";
                Status.Text = said;
            });
        }

        private void CarryRename(long templateId, string old, string fresh)
        {
            if (string.IsNullOrEmpty(fresh) || fresh == old) return;
            foreach (ShtmSetRow row in rows)
                if (row.TemplateId == templateId) row.TemplateName = fresh;
            Dictionary<string, string> settings = Settings();
            Dictionary<string, ShtmPreset> presets = ShtmBatchRules.PresetsFromText(ShtmCore.Get(settings, "template_presets"));
            if (presets.ContainsKey(old) && !presets.ContainsKey(fresh))
            {
                presets[fresh] = presets[old];
                presets.Remove(old);
                settings["template_presets"] = ShtmBatchRules.PresetsToText(presets);
                ShtmCore.TrySave(settings);
            }
            BuildConfirmRows();
        }

        /// <summary>The template list read again, ticks kept, the new or renamed one picked and in view.</summary>
        private void ReloadTemplates(long select)
        {
            var tickedTemplates = new HashSet<long>(templateBoxes.Where(p => p.Value.IsChecked == true).Select(p => p.Key));
            ShtmTemplate was = PickedTemplate();
            templates = ShtmBatchRules.TemplateRecords(ShtmModel.ViewTemplates(doc));
            BuildTemplateFilters();
            BuildTemplates();
            foreach (long id in tickedTemplates)
            {
                CheckBox box;
                if (templateBoxes.TryGetValue(id, out box)) box.IsChecked = true;
            }
            long wanted = select != 0 ? select : was != null ? was.Id : 0;
            Tuple<ListBoxItem, ShtmTemplate> entry;
            if (templateItems.TryGetValue(wanted, out entry))
            {
                if (entry.Item1.Visibility != Visibility.Visible)
                {
                    F<TextBox>("TemplateSearch").Text = "";
                    F<ComboBox>("FamilyFilter").SelectedIndex = 0;
                    F<ComboBox>("TypeFilter").SelectedIndex = 0;
                    FilterTemplates();
                }
                F<ListBox>("TemplateList").SelectedItem = entry.Item1;
                try
                {
                    F<ListBox>("TemplateList").ScrollIntoView(entry.Item1);
                }
                catch (Exception)
                {
                }
            }
            PaintTemplateButtons();
            Refresh();
        }

        // ---- saved text to find ----

        private Dictionary<string, ShtmFinds> FindPresets()
        {
            return ShtmBatchRules.FindPresetsFromText(ShtmCore.Get(Settings(), "find_presets"));
        }

        private void FillFindPresets(string select)
        {
            var box = F<ComboBox>("FindPresetBox");
            fillingPresets = true;
            try
            {
                box.Items.Clear();
                box.Items.Add(ShtmUi.ComboItem("saved text to find..."));
                List<string> names = ShtmCore.NaturalSorted(FindPresets().Keys);
                foreach (string name in names) box.Items.Add(ShtmUi.ComboItem(name));
                box.SelectedIndex = select != null && names.Contains(select) ? names.IndexOf(select) + 1 : 0;
            }
            finally
            {
                fillingPresets = false;
            }
            F<Button>("FindDeleteBtn").IsEnabled = box.SelectedIndex > 0;
        }

        private void FindPresetPicked()
        {
            if (fillingPresets) return;
            var box = F<ComboBox>("FindPresetBox");
            F<Button>("FindDeleteBtn").IsEnabled = box.SelectedIndex > 0;
            string name = ShtmUi.ComboText(box);
            ShtmFinds preset;
            if (box.SelectedIndex <= 0 || !FindPresets().TryGetValue(name, out preset)) return;
            F<TextBox>("NumFind").Text = preset.Number;
            F<TextBox>("NameFind").Text = preset.Name;
            F<TextBox>("ViewFind").Text = preset.View;
            F<CheckBox>("MatchCase").IsChecked = preset.MatchCase;
            Status.Text = "text to find from '" + name + "'";
            Later();
        }

        private void SaveFindPreset()
        {
            ShtmFinds finds = Finds();
            if (finds.Number.Length == 0 && finds.Name.Length == 0 && finds.View.Length == 0)
            {
                ShtmUi.Message(mode, Window, "Nothing to save", "Type some text to find first.");
                return;
            }
            var box = F<ComboBox>("FindPresetBox");
            string current = box.SelectedIndex > 0 ? ShtmUi.ComboText(box) : "";
            string name = ShtmUi.AskText(mode, Window, "Save text to find",
                                         "Keep these under a name, to fill the boxes in one pick next time:\n\nsheet numbers:  " + Dash(finds.Number) +
                                         "\nsheet names:  " + Dash(finds.Name) + "\nview names:  " + Dash(finds.View) + "\nmatch case:  " +
                                         (finds.MatchCase ? "yes" : "no"),
                                         current.Length > 0 ? current : finds.Name.Length > 0 ? finds.Name : finds.Number, "Save");
            if (name == null) return;
            Dictionary<string, ShtmFinds> presets = FindPresets();
            presets[name] = finds;
            Dictionary<string, string> settings = Settings();
            settings["find_presets"] = ShtmBatchRules.FindPresetsToText(presets);
            ShtmCore.TrySave(settings);
            FillFindPresets(name);
            Status.Text = "text to find saved as '" + name + "'";
        }

        private static string Dash(string text)
        {
            return string.IsNullOrEmpty(text) ? "-" : text;
        }

        private void DeleteFindPreset()
        {
            var box = F<ComboBox>("FindPresetBox");
            if (box.SelectedIndex <= 0) return;
            string name = ShtmUi.ComboText(box);
            if (!ShtmUi.Confirm(mode, Window, "Delete saved text to find", "Delete '" + name + "'? The boxes keep what is in them.", "Delete")) return;
            Dictionary<string, ShtmFinds> presets = FindPresets();
            presets.Remove(name);
            Dictionary<string, string> settings = Settings();
            settings["find_presets"] = ShtmBatchRules.FindPresetsToText(presets);
            ShtmCore.TrySave(settings);
            FillFindPresets(null);
        }

        /// <summary>Settings has been applied: repaint everything that shows a preset, and the sheet name parameters.</summary>
        public void PresetsChanged()
        {
            try
            {
                BuildNamePush();
            }
            catch (Exception)
            {
                ShtmCore.Log("could not rebuild the sheet name parameters");
            }
            PaintTemplatePresets();
            PaintRowStates();
        }

        /// <summary>A star beside every template that has a preset, which says what it will fill in.</summary>
        private void PaintTemplatePresets()
        {
            Dictionary<string, ShtmPreset> presets = Presets();
            foreach (var pair in templateMarks)
            {
                ShtmTemplate template = templateItems[pair.Key].Item2;
                ShtmPreset preset;
                if (presets.TryGetValue(template.Name, out preset))
                {
                    pair.Value.Text = PresetMark;
                    pair.Value.ToolTip = "Preset: " + ShtmBatchRules.PresetSummary(preset, parameters);
                }
                else
                {
                    pair.Value.Text = "";
                    pair.Value.ToolTip = null;
                }
            }
        }

        private void UpdateApplies(List<ShtmSheet> sources)
        {
            sources = sources ?? Sources();
            Dictionary<long, int> counts = ShtmBatchRules.AppliesCounts(templates, sources, placements, views);
            foreach (var pair in templateApplies)
            {
                int count;
                counts.TryGetValue(pair.Key, out count);
                pair.Value.Text = sources.Count > 0 ? count.ToString() : "";
                pair.Value.SetResourceReference(TextBlock.ForegroundProperty, count > 0 ? "GreenBrush" : "MutedBrush");
            }
        }

        private void FilterTemplates()
        {
            string family = ShtmUi.ComboText(F<ComboBox>("FamilyFilter"));
            string type = ShtmUi.ComboText(F<ComboBox>("TypeFilter"));
            var shown = new HashSet<long>(ShtmBatchRules.FilterTemplates(templates, family.Length > 0 ? family : ShtmBatchRules.All,
                                                                         type.Length > 0 ? type : ShtmBatchRules.All, F<TextBox>("TemplateSearch").Text ?? "")
                                                        .Select(t => t.Id));
            foreach (var pair in templateItems) pair.Value.Item1.Visibility = shown.Contains(pair.Key) ? Visibility.Visible : Visibility.Collapsed;
            CountTemplates(shown.Count);
        }

        private void CountTemplates(int? shown = null)
        {
            int tickedCount = templateBoxes.Count(p => p.Value.IsChecked == true);
            int visible = shown ?? templateItems.Count(p => p.Value.Item1.Visibility == Visibility.Visible);
            var count = F<TextBlock>("TemplateCount");
            count.Text = templates.Count == 0 ? "this project has no view templates" : visible + " shown of " + templates.Count + ", " + tickedCount + " ticked";
            F<TextBlock>("TemplatesSummary").Text = count.Text;
            F<Button>("PushBtn").IsEnabled = tickedCount > 0 && !running;
            PaintTemplateButtons();
        }

        /// <summary>The ticked templates become sets, in list order; the ticks are cleared.</summary>
        private void Push()
        {
            var chosen = new List<ShtmTemplate>();
            foreach (ShtmTemplate template in templates)
            {
                CheckBox box;
                if (!templateBoxes.TryGetValue(template.Id, out box) || box.IsChecked != true) continue;
                chosen.Add(template);
                box.IsChecked = false;
            }
            AddSets(chosen);
            if (chosen.Count > 0) OpenSection("templates", false);
        }

        private void AddSets(List<ShtmTemplate> chosen)
        {
            if (chosen.Count == 0) return;
            List<ShtmSheet> sources = Sources();
            Dictionary<string, ShtmPreset> presets = Presets();
            int fromPreset = 0;
            foreach (ShtmTemplate template in chosen)
            {
                ShtmPreset preset;
                presets.TryGetValue(template.Name, out preset);
                rows.Add(ShtmBatchRules.NewRow(template, sources, parameters, preset));
                if (preset != null) fromPreset++;
            }
            fillUndo.Clear();
            BuildConfirmRows();
            OpenSection("sets", true);
            Refresh();
            string said = ShtmCore.Plural(chosen.Count, "set") + " added";
            if (fromPreset > 0) said += " - " + fromPreset + " filled in from " + (fromPreset == 1 ? "its preset" : "their presets");
            Status.Text = said;
            try
            {
                F<ScrollViewer>("ConfirmScroll").ScrollToEnd();
            }
            catch (Exception)
            {
            }
        }

        // ============ measuring text ============

        private static double Widest(IEnumerable<Tuple<string, double, bool>> texts)
        {
            double widest = 0;
            foreach (var text in texts) widest = Math.Max(widest, TextWidth(text.Item1, text.Item2, text.Item3));
            return widest;
        }

        private static double TextWidth(string text, double size, bool bold)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var block = new TextBlock { Text = text, FontSize = size, FontFamily = new FontFamily("Segoe UI") };
                if (bold) block.FontWeight = FontWeights.Bold;
                block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return block.DesiredSize.Width;
            }
            catch (Exception)
            {
                return text.Length * size * (bold ? 0.62 : 0.55);
            }
        }
    }
}
