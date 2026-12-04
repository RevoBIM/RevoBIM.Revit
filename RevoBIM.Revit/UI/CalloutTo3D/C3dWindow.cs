using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.CalloutTo3D;

using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.CalloutTo3D
{
    /// <summary>
    /// Callout to 3D - the main window. Port of c3d_window.py.
    /// Modeless and owned by Revit's main window, so Revit stays navigable while it is open. Because it is
    /// modeless every write leaves through an ExternalEvent, created in the command context and handed in.
    /// </summary>
    internal sealed class C3dWindow
    {
        public const string RoomTagBlank = "(the default room tag)";

        // the viewport types in the sheet group, and the setting each one writes
        private static readonly string[][] VpCombos =
        {
            new[] { "VpCalloutCombo", "vp_type_callout" }, new[] { "Vp3dCombo", "vp_type_3d" }, new[] { "VpSectionCombo", "vp_type_section" },
        };

        // the 3D section box offsets in the section array: box, setting, default
        private static readonly Tuple<string, string, double>[] BoxFields =
        {
            Tuple.Create("BoxSideBox", "3d_xy_margin_mm", 0.0), Tuple.Create("BoxTopBox", "3d_top_offset_mm", -200.0),
            Tuple.Create("BoxBottomBox", "3d_bottom_offset_mm", 50.0),
        };

        // the three scale boxes in the section array, and the setting each one writes
        private static readonly string[][] ScaleCombos =
        {
            new[] { "CalloutScaleCombo", "callout_scale" }, new[] { "ThreeDScaleCombo", "3d_scale" }, new[] { "SecScaleCombo", "sec_scale" },
        };

        // header controls that stand down for a run - ShrinkButton is deliberately not one of them
        private static readonly string[] BusyDeaf = { "CreateButton", "SettingsChip", "ThemeChip", "FullScreenButton", "CloseButton" };

        // key, prefix, title, accent
        private static readonly string[][] GroupTitles =
        {
            new[] { "selection", "Selection", "Callout selection", "BlueBrush" },
            new[] { "array", "Array", "Section array", "OrangeBrush" },
            new[] { "sheet", "Sheet", "Sheet settings and naming", "GreenBrush" },
        };

        /// <summary>The open window, so a second press of the button brings it forward instead of opening another.</summary>
        public static C3dWindow Current;

        private readonly UIDocument _uidoc;
        private readonly Document _doc;
        private readonly ExternalEvent _runEvent;
        private readonly C3dRunHandler _runHandler;
        private readonly ExternalEvent _openEvent;
        private readonly C3dOpenViewHandler _openHandler;
        private Dictionary<string, string> _settings;
        private string _palette;
        private List<C3dRow> _rows = new List<C3dRow>();
        private ScanRoutes _routes = new ScanRoutes();
        private bool _busy;
        private List<PlanGroup> _plan = new List<PlanGroup>();
        private bool _flipX;
        private bool _flipY;
        private double[] _previewSize;
        private double[] _sheetSize;
        private bool _syncing;
        private string _preset;
        private readonly List<Tuple<string, Border, Canvas>> _cards = new List<Tuple<string, Border, Canvas>>();
        private Dictionary<string, Tuple<double[], string, bool>> _paperCache;
        private readonly Dictionary<string, C3dFold> _folds = new Dictionary<string, C3dFold>();
        private readonly Dictionary<string, Tuple<Border, TextBlock>> _ghosts = new Dictionary<string, Tuple<Border, TextBlock>>();
        private SelectionTargets _picked;
        private List<C3dRow> _pickedRows = new List<C3dRow>();
        private bool _pickedDone;
        private string _pickedNote = "";

        public readonly Window Window;
        private readonly C3dChrome _chrome;
        private readonly C3dGrid _table;
        private readonly C3dSheetPreview _sheetPreview;

        public C3dWindow(UIDocument uidoc, ExternalEvent runEvent, C3dRunHandler runHandler, ExternalEvent openEvent, C3dOpenViewHandler openHandler)
        {
            _uidoc = uidoc;
            _doc = uidoc.Document;
            _runEvent = runEvent;
            _runHandler = runHandler;
            _openEvent = openEvent;
            _openHandler = openHandler;
            _settings = C3dCore.LoadSettings();
            _palette = C3dTheme.Resolve(_settings);
            _flipX = C3dCore.GetBool(_settings, "sec_flip_x");
            _flipY = C3dCore.GetBool(_settings, "sec_flip_y");
            _preset = C3dCore.Get(_settings, "layout_preset", "columns");
            if (!CardKeys().Contains(_preset)) _preset = "columns";
            if (_preset == C3dCore.Custom && C3dCore.CustomMoves(_settings).Count == 0)
                _preset = C3dCore.Get(_settings, "layout_custom_base", "columns");

            Window = C3dXaml.LoadWindow("CalloutTo3D.xaml", _palette);

            Find<TextBlock>("VersionText").Text = "v" + C3dCore.Version;
            C3dXaml.SetIcon(Find<object>("LogoImage"));
            // three slow clicks on the logo open the RevoBIM Arcade
            RevoBIM.Helpers.EggHook.Attach(Window, () => _palette, Find<UIElement>("LogoZone"));
            _chrome = new C3dChrome(Window, Find<Border>("HeaderBar"), Find<Grid>("GripGrid"), Find<Button>("ShrinkButton"));
            _chrome.Drawer.Busy = () => _busy;

            if (C3dCore.GetBool(_settings, "remember_size", true))
            {
                try
                {
                    Window.Width = C3dCore.GetFloat(_settings, "window_w", 1380.0);
                    Window.Height = C3dCore.GetFloat(_settings, "window_h", 840.0);
                }
                catch (Exception)
                {
                }
            }

            _table = new C3dGrid(Window, Find<DataGrid>("CalloutGrid"), OnTableChange, OnRowSelected);

            // what was selected in Revit as the tool opened - read now, in the command context
            try
            {
                _picked = C3dModel.GetSelectionTargets(uidoc);
            }
            catch (Exception err)
            {
                C3dCore.Log("the Revit selection could not be read: " + err.Message);
                _picked = new SelectionTargets();
            }
            _sheetPreview = new C3dSheetPreview(Find<Canvas>("SheetCanvas"), OnBoxMoved, OnBoxReset);
            Wire();
            WireGroups();
            UpdateThemeChip();
            Status("reading the model...");
        }

        private T Find<T>(string name) where T : class { return Window.FindName(name) as T; }

        private static string Inv(double value, string format) { return value.ToString(format, C3dCore.Inv); }

        // ------------------------------------------------------------------
        private void Wire()
        {
            Find<Button>("CloseButton").Click += (s, e) => OnClose();
            Find<Button>("FullScreenButton").Click += (s, e) => _chrome.ToggleFullScreen();
            Find<Button>("ThemeChip").Click += (s, e) => OnTheme();
            Find<Button>("SettingsChip").Click += (s, e) => OnSettings();
            Find<Button>("RefreshButton").Click += (s, e) => OnRefresh();
            Find<Button>("PlanButton").Click += (s, e) => OnPlan();
            Find<Button>("CreateButton").Click += (s, e) => OnCreate();
            Find<Button>("OpenViewButton").Click += (s, e) => OnOpenView();
            Find<Button>("AllButton").Click += (s, e) => OnAll();
            Find<Button>("NoneButton").Click += (s, e) => OnNone();
            Find<Button>("ApplyRowsButton").Click += (s, e) => OnApplyRows();
            Find<Button>("XUpButton").Click += MakeStep("XCountBox", 1, 0, 12);
            Find<Button>("XDownButton").Click += MakeStep("XCountBox", -1, 0, 12);
            Find<Button>("YUpButton").Click += MakeStep("YCountBox", 1, 0, 12);
            Find<Button>("YDownButton").Click += MakeStep("YCountBox", -1, 0, 12);
            Find<TextBox>("SearchBox").TextChanged += (s, e) => OnSearch();
            Find<ComboBox>("ViewFilterCombo").SelectionChanged += (s, e) => OnViewFilter();
            Find<CheckBox>("NotOnSheetCheck").Click += (s, e) => OnNotOnSheet();
            Find<CheckBox>("SelectedOnlyCheck").Click += (s, e) => OnNotOnSheet();
            Find<TextBox>("XCountBox").TextChanged += (s, e) => OnCounts();
            Find<TextBox>("YCountBox").TextChanged += (s, e) => OnCounts();
            Find<TextBox>("DepthBox").TextChanged += (s, e) => OnCounts();
            Find<ComboBox>("SizeCombo").SelectionChanged += (s, e) => OnCounts();
            Find<Button>("FlipXButton").Click += (s, e) => FlipAxis("X");
            Find<Button>("FlipYButton").Click += (s, e) => FlipAxis("Y");
            Find<Canvas>("PreviewCanvas").SizeChanged += (s, e) => OnCanvasSize();
            Find<Canvas>("SheetCanvas").SizeChanged += (s, e) => OnCanvasSize();
            Find<ComboBox>("SecTypeCombo").SelectionChanged += (s, e) => OnSectionType();
            Find<ComboBox>("SecTemplateCombo").SelectionChanged += (s, e) => OnSectionTemplate();
            Find<TextBox>("NumberRuleBox").TextChanged += (s, e) => OnRules();
            Find<TextBox>("NameRuleBox").TextChanged += (s, e) => OnRules();
            Find<TextBox>("NumberStartBox").TextChanged += (s, e) => OnRules();
            Find<TextBox>("BelowBox").TextChanged += (s, e) => OnOffsets();
            foreach (string name in new[] { "BoxSideBox", "BoxTopBox", "BoxBottomBox" })
                Find<TextBox>(name).TextChanged += (s, e) => OnOffsets();
            Find<CheckBox>("TagRoomsCheck").Click += (s, e) => OnRoomTags();
            Find<CheckBox>("CropGridsCheck").Click += (s, e) => OnCropGrids();
            foreach (string[] pair in VpCombos)
                Find<ComboBox>(pair[0]).SelectionChanged += (s, e) => OnViewportTypes();
            Find<TextBox>("TitleGapBox").TextChanged += (s, e) => OnTitleGap();
            Find<ComboBox>("SecScaleCombo").SelectionChanged += (s, e) => OnSectionScale();
            Find<ComboBox>("ThreeDScaleCombo").SelectionChanged += (s, e) => OnSectionScale();
            Find<ComboBox>("CalloutScaleCombo").SelectionChanged += (s, e) => OnSectionScale();
            Find<ComboBox>("RoomTagCombo").SelectionChanged += (s, e) => OnRoomTags();
            Find<TextBox>("AboveBox").TextChanged += (s, e) => OnOffsets();
            Find<Button>("PresetBackButton").Click += (s, e) => Cycle(-1);
            Find<Button>("PresetNextButton").Click += (s, e) => Cycle(1);
            Find<Button>("ResetMovesButton").Click += (s, e) => ClearCustom();
            Window.SizeChanged += (s, e) => OnCanvasSize();
            Window.Closing += OnClosing;

            Find<TextBox>("XCountBox").Text = C3dCore.GetInt(_settings, "sec_x_count", 1).ToString(C3dCore.Inv);
            Find<TextBox>("YCountBox").Text = C3dCore.GetInt(_settings, "sec_y_count", 1).ToString(C3dCore.Inv);
            Find<TextBox>("DepthBox").Text = C3dCore.F0(C3dCore.GetFloat(_settings, "sec_depth_mm", 500.0));
            _flipX = C3dCore.GetBool(_settings, "sec_flip_x");
            _flipY = C3dCore.GetBool(_settings, "sec_flip_y");
            MarkFlips();
            C3dUi.FillCombo(Find<ComboBox>("ViewFilterCombo"), C3dCore.ViewFilters.Select(f => f[1]),
                            C3dCore.ViewFilterLabel(C3dCore.ViewFilter(_settings)));
            try
            {
                Find<CheckBox>("NotOnSheetCheck").IsChecked = C3dCore.GetBool(_settings, "hide_on_sheet", true);
            }
            catch (Exception)
            {
            }
            try
            {
                Find<CheckBox>("DebugCheck").IsChecked = C3dCore.GetBool(_settings, "debug_report");
            }
            catch (Exception)
            {
            }
            SetSheetFilter();
            List<string> sizes = C3dCore.Get(_settings, "sheet_sizes", "A1").Split('|').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            if (sizes.Count == 0) sizes.Add("A1");
            C3dUi.FillCombo(Find<ComboBox>("SizeCombo"), sizes, C3dCore.Get(_settings, "sheet_size_default", "A1"));
            SyncInline();
        }

        // ------------------------------------------------------------------
        // the three groups
        private void WireGroups()
        {
            List<string> opened = C3dCore.OpenGroups(_settings);
            foreach (string[] item in new[]
                     {
                         new[] { "selection", "Selection", "CalloutGrid", "SelectionGrip" },
                         new[] { "array", "Array", "ArrayPanel", "ArrayGrip" },
                         new[] { "sheet", "Sheet", "SheetPanel", "SheetGrip" },
                     })
            {
                string key = item[0], prefix = item[1];
                _folds[key] = new C3dFold(key, Find<ButtonBase>(prefix + "Header"), Find<FrameworkElement>(prefix + "Body"),
                                          Find<UIElement>(prefix + "Chevron"), opened.Contains(key), OnFold);
                var target = Find<FrameworkElement>(item[2]);
                try
                {
                    target.Height = C3dCore.GroupHeight(_settings, key);
                }
                catch (Exception)
                {
                }
                string keepKey = key;
                new C3dHeightGrip(Find<FrameworkElement>(item[3]), target, 160.0, 1400.0, height =>
                {
                    Dictionary<string, string> heights = C3dCore.GetMap(_settings, "group_heights");
                    heights[keepKey] = C3dCore.F0(height);
                    C3dCore.SetMap(_settings, "group_heights", heights);
                });
            }
            BuildCards();
            WireDocks();
        }

        private void OnFold(string key, bool opened)
        {
            _settings["groups_open"] = C3dCore.GroupsText(_folds.Where(f => f.Value.Opened).Select(f => f.Key));
            if (opened)
            {
                // a group opened from shut has not been drawn at its real size
                _previewSize = null;
                _sheetSize = null;
                try
                {
                    Window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(DrawPreview));
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>Fill the controls along the top of each group from the settings - when the window opens and again after the Settings window.</summary>
        private void SyncInline()
        {
            _syncing = true;
            try
            {
                List<string> types;
                try
                {
                    types = C3dModel.ViewFamilyTypes(_doc, ViewFamily.Section).Select(i => i.Name).ToList();
                }
                catch (Exception)
                {
                    types = new List<string>();
                }
                C3dUi.FillCombo(Find<ComboBox>("SecTypeCombo"), types, Blank(C3dCore.Get(_settings, "sec_view_family_type"), C3dSettingsWindow.Blank),
                                C3dSettingsWindow.Blank);
                List<string> templates;
                try
                {
                    string kind = C3dCore.GetBool(_settings, "template_list_all") ? null : "section";
                    templates = C3dModel.ViewTemplates(_doc, kind).Select(i => i.Name).ToList();
                }
                catch (Exception)
                {
                    templates = new List<string>();
                }
                C3dUi.FillCombo(Find<ComboBox>("SecTemplateCombo"), templates, Blank(C3dCore.Get(_settings, "sec_template"), C3dSettingsWindow.Blank),
                                C3dSettingsWindow.Blank);
                string number = C3dCore.Get(_settings, "sheet_number_pattern");
                Find<TextBox>("NumberRuleBox").Text = number.Length > 0 ? number : C3dCore.Defaults["sheet_number_pattern"];
                string name = C3dCore.Get(_settings, "sheet_name_pattern");
                Find<TextBox>("NameRuleBox").Text = name.Length > 0 ? name : C3dCore.Defaults["sheet_name_pattern"];
                Find<TextBox>("NumberStartBox").Text = C3dCore.GetInt(_settings, "sheet_number_start", 1).ToString(C3dCore.Inv);
                List<string> tags;
                try
                {
                    tags = C3dModel.RoomTagTypes(_doc).Select(i => i.Name).ToList();
                }
                catch (Exception)
                {
                    tags = new List<string>();
                }
                C3dUi.FillCombo(Find<ComboBox>("RoomTagCombo"), tags, Blank(C3dCore.Get(_settings, "sec_room_tag_type"), RoomTagBlank), RoomTagBlank);
                foreach (string[] pair in ScaleCombos)
                {
                    int own = C3dCore.ParseScale(C3dCore.Get(_settings, pair[1]));
                    C3dUi.FillCombo(Find<ComboBox>(pair[0]), C3dCore.Scales.Select(s => C3dCore.ScaleText(s)),
                                    own > 0 ? C3dCore.ScaleText(own) : C3dSettingsWindow.Blank, C3dSettingsWindow.Blank);
                }
                Find<CheckBox>("TagRoomsCheck").IsChecked = C3dCore.GetBool(_settings, "sec_tag_rooms", true);
                Find<CheckBox>("CropGridsCheck").IsChecked = C3dCore.GetBool(_settings, "sec_crop_grids", true);
                List<string> kinds;
                try
                {
                    kinds = C3dModel.ViewportTypes(_doc).Select(i => i.Name).ToList();
                }
                catch (Exception)
                {
                    kinds = new List<string>();
                }
                foreach (string[] pair in VpCombos)
                    C3dUi.FillCombo(Find<ComboBox>(pair[0]), kinds, Blank(C3dCore.Get(_settings, pair[1]), C3dSettingsWindow.BlankVp),
                                    C3dSettingsWindow.BlankVp);
                Find<TextBox>("TitleGapBox").Text = _settings.ContainsKey("title_gap_mm") ? _settings["title_gap_mm"] : "2";
                Find<ComboBox>("RoomTagCombo").IsEnabled = C3dCore.GetBool(_settings, "sec_tag_rooms", true);
                foreach (var field in BoxFields)
                    Find<TextBox>(field.Item1).Text = C3dCore.F0(C3dCore.GetFloat(_settings, field.Item2, field.Item3));
                Find<TextBox>("BelowBox").Text = C3dCore.F0(C3dCore.GetFloat(_settings, "sec_below_mm", 0.0));
                Find<TextBox>("AboveBox").Text = C3dCore.F0(C3dCore.GetFloat(_settings, "sec_above_mm", 0.0));
                Find<TextBlock>("TokenText").Text = "Number: " + C3dCore.NamingTokens["number"] + "\nName: " + C3dCore.NamingTokens["name"];
            }
            finally
            {
                _syncing = false;
            }
            ShowRules();
        }

        private static string Blank(string value, string blank) { return string.IsNullOrEmpty(value) ? blank : value; }

        private void OnSectionType()
        {
            if (_syncing) return;
            string picked = C3dUi.ComboValue(Find<ComboBox>("SecTypeCombo"), C3dSettingsWindow.Blank);
            _settings["sec_view_family_type"] = picked;
            if (picked.Length > 0 && C3dCore.GetBool(_settings, "template_follows_type", true))
            {
                // the type's own template, as the Settings window offers it
                string name;
                try
                {
                    name = C3dModel.DefaultTemplateName(_doc, picked, "section") ?? "";
                }
                catch (Exception)
                {
                    name = "";
                }
                if (name.Length > 0)
                {
                    var combo = Find<ComboBox>("SecTemplateCombo");
                    List<string> items = combo.Items.Cast<object>().Select(i => Convert.ToString(i)).ToList();
                    if (!items.Contains(name))
                    {
                        combo.Items.Add(name);
                        items.Add(name);
                    }
                    combo.SelectedIndex = items.IndexOf(name);
                }
            }
            UpdateSummaries();
            BuildPlanText();
        }

        private void OnSectionTemplate()
        {
            if (_syncing) return;
            _settings["sec_template"] = C3dUi.ComboValue(Find<ComboBox>("SecTemplateCombo"), C3dSettingsWindow.Blank);
            UpdateSummaries();
        }

        private void OnRules()
        {
            if (_syncing) return;
            _settings["sheet_number_pattern"] = (Find<TextBox>("NumberRuleBox").Text ?? "").Trim();
            _settings["sheet_name_pattern"] = (Find<TextBox>("NameRuleBox").Text ?? "").Trim();
            double start;
            string startText = Find<TextBox>("NumberStartBox").Text;
            if (C3dCore.TryDouble(string.IsNullOrEmpty(startText) ? "1" : startText, out start))
                _settings["sheet_number_start"] = Math.Max(1, (int)start).ToString(C3dCore.Inv);
            ShowRules();
            BuildPlanText();
        }

        /// <summary>The three scale boxes - callout, 3D, sections - all land here.</summary>
        private void OnSectionScale()
        {
            if (_syncing) return;
            foreach (string[] pair in ScaleCombos)
            {
                int own = C3dCore.ParseScale(C3dUi.ComboValue(Find<ComboBox>(pair[0]), C3dSettingsWindow.Blank));
                _settings[pair[1]] = own > 0 ? own.ToString(C3dCore.Inv) : "";
            }
            DrawPreview();
            UpdateSummaries();
        }

        /// <summary>The viewport type - the title header - for the callout, the 3D and the sections.</summary>
        private void OnViewportTypes()
        {
            if (_syncing) return;
            foreach (string[] pair in VpCombos)
                _settings[pair[1]] = C3dUi.ComboValue(Find<ComboBox>(pair[0]), C3dSettingsWindow.BlankVp);
            UpdateSummaries();
        }

        private void OnCropGrids()
        {
            if (_syncing) return;
            _settings["sec_crop_grids"] = Find<CheckBox>("CropGridsCheck").IsChecked == true ? "1" : "0";
            UpdateSummaries();
        }

        /// <summary>Empty is allowed - it means leave the titles alone - but half typed rubbish keeps what was there.</summary>
        private void OnTitleGap()
        {
            if (_syncing) return;
            string text = (Find<TextBox>("TitleGapBox").Text ?? "").Trim();
            if (text.Length == 0)
            {
                _settings["title_gap_mm"] = "";
                return;
            }
            double value;
            if (C3dCore.TryDouble(text, out value)) _settings["title_gap_mm"] = Math.Max(0.0, value).ToString("G6", C3dCore.Inv);
        }

        private void OnRoomTags()
        {
            if (_syncing) return;
            bool on = Find<CheckBox>("TagRoomsCheck").IsChecked == true;
            _settings["sec_tag_rooms"] = on ? "1" : "0";
            _settings["sec_room_tag_type"] = C3dUi.ComboValue(Find<ComboBox>("RoomTagCombo"), RoomTagBlank);
            Find<ComboBox>("RoomTagCombo").IsEnabled = on;
            UpdateSummaries();
        }

        /// <summary>How far the sections reach below and above the band, and the 3D section box's own offsets.</summary>
        private void OnOffsets()
        {
            if (_syncing) return;
            var pairs = new List<string[]> { new[] { "BelowBox", "sec_below_mm" }, new[] { "AboveBox", "sec_above_mm" } };
            pairs.AddRange(BoxFields.Select(f => new[] { f.Item1, f.Item2 }));
            foreach (string[] pair in pairs)
            {
                string text = Find<TextBox>(pair[0]).Text;
                double value;
                if (C3dCore.TryDouble(string.IsNullOrEmpty(text) ? "0" : text, out value)) _settings[pair[1]] = C3dCore.F0(value);
                // half typed - keep what was there
            }
            DrawPreview();
        }

        /// <summary>The tokens the current callout would give, for the examples.</summary>
        private Dictionary<string, string> RuleTokens()
        {
            C3dRow row = CurrentRow();
            if (row == null)
                return new Dictionary<string, string> { { "level", "L01" }, { "abbrev", "Detail" }, { "callout", "Callout 1" } };
            string abbrev;
            try
            {
                string templateName = C3dOps.CalloutTemplateName(_doc, row);
                if (string.IsNullOrEmpty(templateName)) templateName = C3dCore.Get(_settings, "3d_template");
                abbrev = C3dCore.AbbreviateTemplate(templateName, _settings);
            }
            catch (Exception)
            {
                abbrev = "";
            }
            return new Dictionary<string, string>
            {
                { "level", C3dCore.LevelToken(row.LevelName ?? "", _settings) },
                { "abbrev", string.IsNullOrEmpty(abbrev) ? "Detail" : abbrev },
                { "callout", row.Name ?? "" },
            };
        }

        /// <summary>A live example under each rule, and a warning for any token that nothing will fill.</summary>
        private void ShowRules()
        {
            string numberRule = C3dCore.Get(_settings, "sheet_number_pattern");
            string nameRule = C3dCore.Get(_settings, "sheet_name_pattern");
            // what the run itself works out wins when there is a plan
            string number, name;
            if (_plan.Count > 0)
            {
                number = _plan[0].SheetNumber;
                name = _plan[0].SheetName;
            }
            else
            {
                string[] example = C3dCore.NamingExample(numberRule, nameRule, RuleTokens(), C3dCore.GetInt(_settings, "sheet_number_start", 1));
                number = example[0];
                name = example[1];
            }
            foreach (var item in new[]
                     {
                         Tuple.Create("NumberExample", number, numberRule, (IEnumerable<string>)C3dCore.SheetNumberTokens),
                         Tuple.Create("NameExample", name, nameRule, (IEnumerable<string>)C3dCore.SheetNameTokens),
                     })
            {
                List<string> odd = C3dCore.UnknownTokens(item.Item3, item.Item4);
                try
                {
                    var box = Find<TextBlock>(item.Item1);
                    if (odd.Count > 0)
                    {
                        box.Text = "nothing fills " + string.Join(", ", odd.Select(t => "{" + t + "}"));
                        box.Foreground = Window.TryFindResource("RedBrush") as Brush;
                    }
                    else
                    {
                        box.Text = "e.g.  " + item.Item2;
                        box.Foreground = Window.TryFindResource("MutedBrush") as Brush;
                    }
                }
                catch (Exception)
                {
                }
            }
            UpdateSummaries();
        }

        // ------------------------------------------------------------------
        // the layout cards, the custom setout and the sheet preview
        private static List<string> CardKeys()
        {
            List<string> keys = C3dGeom.PresetKeys();
            keys.Add(C3dCore.Custom);
            return keys;
        }

        /// <summary>A card's title and the line under it.</summary>
        private string[] Label(string key)
        {
            if (key == C3dCore.Custom)
            {
                string baseKey = C3dCore.Get(_settings, "layout_custom_base", "columns");
                if (C3dCore.CustomMoves(_settings).Count == 0)
                    return new[] { "Custom setout", "drag a box on the sheet to make one - every sheet the run makes uses it" };
                return new[] { "Custom setout", "dragged from “" + C3dGeom.PresetLabel(baseKey)[0] + "” - every sheet the run makes uses it" };
            }
            return C3dGeom.PresetLabel(key);
        }

        private void BuildCards()
        {
            var holder = Find<Panel>("PresetCards");
            holder.Children.Clear();
            _cards.Clear();
            foreach (string key in CardKeys())
            {
                Canvas surface;
                Border border = C3dSheetPreview.NewCard(out surface);
                string[] label = Label(key);
                border.ToolTip = label[0] + " - " + label[1];
                string pick = key;
                border.MouseLeftButtonUp += (s, e) => SetPreset(pick);
                border.Margin = new Thickness(0, 0, 8, 8);
                holder.Children.Add(border);
                _cards.Add(Tuple.Create(key, border, surface));
            }
            DrawCards();
        }

        private void DrawCards()
        {
            C3dRow row = CurrentRow();
            int xCount = row != null ? row.XCount : C3dCore.GetInt(_settings, "sec_x_count", 1);
            int yCount = row != null ? row.YCount : C3dCore.GetInt(_settings, "sec_y_count", 1);
            Dictionary<string, double[]> custom = C3dCore.CustomMoves(_settings);
            foreach (var card in _cards)
            {
                string key = card.Item1;
                bool chosen = key == _preset;
                C3dSheetPreview.Card(card.Item2, chosen);
                try
                {
                    if (key == C3dCore.Custom)
                        C3dSheetPreview.DrawCard(card.Item3, C3dCore.Get(_settings, "layout_custom_base", "columns"), xCount, yCount, chosen, custom,
                                                 custom.Count > 0);
                    else
                        C3dSheetPreview.DrawCard(card.Item3, key, xCount, yCount, chosen);
                    string[] label = Label(key);
                    card.Item2.ToolTip = label[0] + " - " + label[1];
                }
                catch (Exception err)
                {
                    C3dCore.Log("layout card " + key + " would not draw: " + err.Message);
                }
            }
            string[] current = Label(_preset);
            try
            {
                Find<TextBlock>("PresetTitle").Text = current[0];
                Find<TextBlock>("PresetDetail").Text = current[1];
            }
            catch (Exception)
            {
            }
        }

        private void Cycle(int step)
        {
            List<string> keys = CardKeys();
            if (C3dCore.CustomMoves(_settings).Count == 0) keys = C3dGeom.PresetKeys(); // no setout yet, nothing to land on
            int index = Math.Max(0, keys.IndexOf(_preset));
            int n = keys.Count;
            SetPreset(keys[((index + step) % n + n) % n]);
        }

        private void SetPreset(string key)
        {
            if (key == _preset) return;
            if (key == C3dCore.Custom && C3dCore.CustomMoves(_settings).Count == 0)
            {
                Status("there is no custom setout yet - drag a box on the sheet to make one");
                return;
            }
            _preset = key;
            _settings["layout_preset"] = key;
            DrawSheet();
            Status("layout: " + Label(key)[0]);
            UpdateSummaries();
        }

        /// <summary>The title block's own paper size when one of that type has been placed before - read once per size - else the ISO sheet.</summary>
        private Tuple<double[], string, bool> PaperFor(string size)
        {
            size = (string.IsNullOrEmpty(size) ? "A1" : size).Trim().ToUpperInvariant();
            if (_paperCache == null) _paperCache = new Dictionary<string, Tuple<double[], string, bool>>();
            Tuple<double[], string, bool> cached;
            if (_paperCache.TryGetValue(size, out cached)) return cached;
            double[] found = null;
            string name;
            try
            {
                NamedItem block = C3dModel.TitleBlockForSize(_doc, size, C3dCore.GetMap(_settings, "sheet_titleblocks"));
                found = C3dModel.TitleBlockSizeMm(_doc, block);
                name = block != null ? block.Name : "";
            }
            catch (Exception)
            {
                name = "";
            }
            double[] iso;
            if (!C3dModel.PaperSizes.TryGetValue(size, out iso)) iso = new[] { 841.0, 594.0 };
            cached = Tuple.Create(found ?? iso, name, found != null);
            _paperCache[size] = cached;
            return cached;
        }

        /// <summary>The sheet this callout will get, as the preview sees it: the title block, the margins and the cells, with the custom setout applied.</summary>
        private SheetLayout SheetLayoutFor(C3dRow row, out double[] paper, out double[] margins)
        {
            Dictionary<string, string> settings = _settings;
            string size = string.IsNullOrEmpty(row.Size) ? C3dCore.Get(settings, "sheet_size_default", "A1") : row.Size;
            paper = PaperFor(size).Item1;
            margins = new[]
            {
                C3dCore.GetFloat(settings, "sheet_margin_left_mm", 15.0), C3dCore.GetFloat(settings, "sheet_margin_right_mm", 120.0),
                C3dCore.GetFloat(settings, "sheet_margin_top_mm", 15.0), C3dCore.GetFloat(settings, "sheet_margin_bottom_mm", 15.0),
            };
            double[] extents = row.Frame != null ? C3dGeom.ExtentsMm(row.Frame) : null;
            if (extents == null) return null;
            double[] band = C3dOps.SectionBand(row, settings);
            C3dGeom.SizeGuess guess = C3dGeom.EstimateSizes(
                (extents[2] - extents[0]) / 2.0, (extents[3] - extents[1]) / 2.0, band[1] - band[0], C3dCore.CalloutScaleFor(row, settings),
                C3dCore.GetFloat(settings, "sec_side_margin_mm", 250.0), row.XCount, row.YCount,
                cropMarginMm: C3dCore.GetFloat(settings, "3d_crop_margin_mm", 150.0),
                sectionScale: C3dCore.SectionScaleFor(row, settings), threeDScale: C3dCore.ThreeDScaleFor(row, settings));
            double pad = 2.0 * C3dCore.GetFloat(settings, "layout_pad_mm", 4.0);
            Func<double[], double[]> padded = cell => new[] { cell[0] + pad, cell[1] + pad };

            double[] callout = padded(guess.Callout);
            if (row.Sheet != null && C3dCore.Get(settings, "callout_on_sheet", "report").ToLowerInvariant() != "duplicate")
                callout = null; // already on a sheet, so not placed again
            var withPreset = new Dictionary<string, string>(settings);
            withPreset["layout_preset"] = _preset;
            Dictionary<string, double[]> moves;
            string preset = C3dCore.ResolveLayout(withPreset, C3dGeom.PresetKeys(), out moves);
            SheetLayout layout = C3dGeom.LayoutFor(
                preset, new[] { margins[0], margins[3], paper[0] - margins[0] - margins[1], paper[1] - margins[2] - margins[3] },
                callout, padded(guess.ThreeD), guess.X.Select(padded).ToList(), guess.Y.Select(padded).ToList(),
                C3dCore.GetFloat(settings, "sheet_gap_mm", 12.0), C3dCore.GetFloat(settings, "section_gap_mm", 6.0),
                C3dCore.GetFloat(settings, "section_min_gap_mm", 2.0));
            return C3dGeom.ApplyMoves(layout, moves);
        }

        private static double[] SizeOf(FrameworkElement element)
        {
            try
            {
                return new[] { Math.Round(element.ActualWidth, 1), Math.Round(element.ActualHeight, 1) };
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool SameSize(double[] a, double[] b)
        {
            return a != null && b != null && a[0] == b[0] && a[1] == b[1];
        }

        private void DrawSheet()
        {
            C3dRow row = CurrentRow();
            var canvas = Find<Canvas>("SheetCanvas");
            try
            {
                string caption;
                if (row == null)
                {
                    _sheetPreview.Draw(new[] { 841.0, 594.0 }, new[] { 15.0, 120.0, 15.0, 15.0 }, null);
                    caption = "";
                }
                else
                {
                    double[] paper, margins;
                    SheetLayout layout = SheetLayoutFor(row, out paper, out margins);
                    ICollection<string> moved = _preset == C3dCore.Custom ? C3dCore.CustomMoves(_settings).Keys.ToList() : new List<string>();
                    _sheetPreview.Draw(paper, margins, layout, moved);
                    string size = string.IsNullOrEmpty(row.Size) ? C3dCore.Get(_settings, "sheet_size_default", "A1") : row.Size;
                    Tuple<double[], string, bool> found = PaperFor(size);
                    caption = (row.Name ?? "") + "\n" + (string.IsNullOrEmpty(found.Item2) ? size : found.Item2) + " " + C3dCore.F0(paper[0]) + " x " +
                              C3dCore.F0(paper[1]) + " mm" + (found.Item3 ? "" : "  (ISO size - none of these placed yet)");
                }
                Find<TextBlock>("SheetCaption").Text = caption;
                _sheetSize = SizeOf(canvas);
            }
            catch (Exception err)
            {
                C3dCore.Log("sheet preview failed: " + err);
                Status("the sheet preview could not be drawn - " + err.Message);
            }
            DrawCards();
        }

        /// <summary>A box let go somewhere new: the layout becomes the custom setout.</summary>
        private void OnBoxMoved(string role, double[] centre)
        {
            if (_preset != C3dCore.Custom)
            {
                _settings["layout_custom_base"] = _preset;
                C3dCore.SetCustomMoves(_settings, new Dictionary<string, double[]>());
                _preset = C3dCore.Custom;
                _settings["layout_preset"] = C3dCore.Custom;
            }
            Dictionary<string, double[]> moves = C3dCore.CustomMoves(_settings);
            moves[role] = new[] { centre[0], centre[1] };
            C3dCore.SetCustomMoves(_settings, moves);
            DrawSheet();
            UpdateSummaries();
            Status("custom setout: " + C3dSheetPreview.RoleText(role) + " at " + C3dCore.F0(centre[0]) + ", " + C3dCore.F0(centre[1]) +
                   " mm - every sheet the run makes uses it");
        }

        private void OnBoxReset(string role)
        {
            if (_preset != C3dCore.Custom) return;
            Dictionary<string, double[]> moves = C3dCore.CustomMoves(_settings);
            if (!moves.ContainsKey(role)) return;
            moves.Remove(role);
            C3dCore.SetCustomMoves(_settings, moves);
            if (moves.Count == 0)
            {
                ClearCustom();
                return;
            }
            DrawSheet();
            Status(C3dSheetPreview.RoleText(role) + " put back where the layout puts it");
        }

        private void ClearCustom()
        {
            string baseKey = C3dCore.Get(_settings, "layout_custom_base", "columns");
            C3dCore.SetCustomMoves(_settings, new Dictionary<string, double[]>());
            if (_preset == C3dCore.Custom)
            {
                _preset = C3dGeom.PresetKeys().Contains(baseKey) ? baseKey : "columns";
                _settings["layout_preset"] = _preset;
            }
            DrawSheet();
            UpdateSummaries();
            Status("the custom setout is cleared - back to " + C3dGeom.PresetLabel(_preset)[0]);
        }

        // ------------------------------------------------------------------
        // headers that stay in sight, and opening a group to fill the window
        private void WireDocks()
        {
            _ghosts.Clear();
            foreach (string dockName in new[] { "TopDock", "BottomDock" })
            {
                var dock = Find<Panel>(dockName);
                dock.Children.Clear();
                foreach (string[] group in GroupTitles)
                {
                    Tuple<Border, TextBlock> ghost = Ghost(group[0], group[2], group[3]);
                    ghost.Item1.Visibility = Visibility.Collapsed;
                    dock.Children.Add(ghost.Item1);
                    _ghosts[dockName + "|" + group[0]] = ghost;
                }
            }
            var scroll = Find<ScrollViewer>("GroupScroll");
            scroll.ScrollChanged += (s, e) => UpdateDocks();
            scroll.SizeChanged += (s, e) => UpdateDocks();
        }

        private Tuple<Border, TextBlock> Ghost(string key, string title, string accent)
        {
            var frame = new Border { CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Margin = new Thickness(0, 2, 0, 2) };
            frame.SetResourceReference(Border.BackgroundProperty, "BarBrush");
            frame.SetResourceReference(Border.BorderBrushProperty, "FrameBrush");
            var button = new Button { ToolTip = "Open this group to fill the window" };
            button.SetResourceReference(FrameworkElement.StyleProperty, "GroupHeader");
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var bar = new Border { Width = 4.0, Height = 16.0, CornerRadius = new CornerRadius(2) };
            bar.SetResourceReference(Border.BackgroundProperty, accent);
            line.Children.Add(bar);
            var name = new TextBlock { Text = title, Margin = new Thickness(8, 0, 0, 0) };
            name.SetResourceReference(FrameworkElement.StyleProperty, "SectionLabel");
            line.Children.Add(name);
            var summary = new TextBlock { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            summary.SetResourceReference(FrameworkElement.StyleProperty, "MutedText");
            line.Children.Add(summary);
            button.Content = line;
            button.Click += (s, e) => OpenFull(key);
            frame.Child = button;
            return Tuple.Create(frame, summary);
        }

        private void UpdateDocks()
        {
            var scroll = Find<ScrollViewer>("GroupScroll");
            double viewport;
            try
            {
                viewport = scroll.ViewportHeight > 0 ? scroll.ViewportHeight : scroll.ActualHeight;
            }
            catch (Exception)
            {
                return;
            }
            var tops = new List<double>();
            double height = 40.0;
            foreach (string[] group in GroupTitles)
            {
                var header = Find<FrameworkElement>(group[1] + "Header");
                try
                {
                    tops.Add(header.TranslatePoint(new Point(0, 0), scroll).Y);
                    if (header.ActualHeight > 0) height = header.ActualHeight;
                }
                catch (Exception)
                {
                    tops.Add(0.0);
                }
            }
            List<string> sides = C3dCore.DockSides(tops, height, viewport);
            for (int i = 0; i < GroupTitles.Length && i < sides.Count; i++)
            {
                string[] group = GroupTitles[i];
                foreach (string[] dock in new[] { new[] { "TopDock", "top" }, new[] { "BottomDock", "bottom" } })
                {
                    Tuple<Border, TextBlock> ghost;
                    if (!_ghosts.TryGetValue(dock[0] + "|" + group[0], out ghost)) continue;
                    ghost.Item1.Visibility = sides[i] == dock[1] ? Visibility.Visible : Visibility.Collapsed;
                    try
                    {
                        ghost.Item2.Text = Find<TextBlock>(group[1] + "Summary").Text;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        /// <summary>Open a group, make its main panel fill the scrolling area, and scroll it to the top.</summary>
        private void OpenFull(string key)
        {
            string prefix = GroupTitles.First(g => g[0] == key)[1];
            string panelName = key == "selection" ? "CalloutGrid" : key == "array" ? "ArrayPanel" : "SheetPanel";
            var panel = Find<FrameworkElement>(panelName);
            var group = Find<FrameworkElement>(prefix + "Group");
            var scroll = Find<ScrollViewer>("GroupScroll");
            _folds[key].Open(true);
            try
            {
                Window.UpdateLayout();
                panel.Height = C3dCore.FillHeight(scroll.ViewportHeight, group.ActualHeight, panel.ActualHeight);
                Window.UpdateLayout();
                double offset = scroll.VerticalOffset + group.TranslatePoint(new Point(0, 0), scroll).Y - 6.0;
                scroll.ScrollToVerticalOffset(Math.Max(0.0, offset));
            }
            catch (Exception err)
            {
                C3dCore.Log("group " + key + " could not fill the window: " + err.Message);
            }
            _previewSize = null;
            _sheetSize = null;
            DrawPreview();
        }

        /// <summary>What each group holds, written on its header - so a shut group still says what it is set to.</summary>
        private void UpdateSummaries()
        {
            try
            {
                int shown = _table.Visible.Count;
                int ticked = _table.Ticked().Count;
                int hidden = _rows.Count - shown;
                string text = shown + " on show, " + ticked + " ticked";
                if (hidden > 0) text += ", " + hidden + " hidden";
                Find<TextBlock>("SelectionSummary").Text = text;
            }
            catch (Exception)
            {
            }
            try
            {
                int xCount, yCount;
                double depth;
                string size;
                BandValues(out xCount, out yCount, out depth, out size);
                string kind = C3dCore.Get(_settings, "sec_view_family_type");
                if (kind.Length == 0) kind = "the project default type";
                string template = C3dCore.Get(_settings, "sec_template");
                if (template.Length == 0) template = "its default template";
                string reach = "";
                double below = C3dCore.GetFloat(_settings, "sec_below_mm", 0.0);
                double above = C3dCore.GetFloat(_settings, "sec_above_mm", 0.0);
                if (below != 0 || above != 0) reach = ", " + C3dCore.F0(below) + " below / " + C3dCore.F0(above) + " above";
                var scales = new List<string>();
                foreach (string[] pair in C3dCore.ScaleKeys)
                {
                    int own = C3dCore.ParseScale(C3dCore.Get(_settings, pair[0]));
                    if (own > 0) scales.Add(pair[1] + " " + C3dCore.ScaleText(own));
                }
                if (scales.Count > 0) reach += ", " + string.Join(" / ", scales);
                if (C3dCore.GetBool(_settings, "sec_crop_grids", true)) reach += ", grids cropped";
                if (C3dCore.GetBool(_settings, "sec_tag_rooms", true)) reach += ", rooms tagged";
                Find<TextBlock>("ArraySummary").Text = xCount + " X, " + yCount + " Y, " + C3dCore.F0(depth) + "mm deep" + reach + "  -  " + kind + ", " + template;
                string sheetText = size + "  -  " + Label(_preset)[0];
                if (_plan.Count > 0)
                {
                    sheetText += "  -  " + _plan[0].SheetNumber + "  " + _plan[0].SheetName;
                    if (_plan.Count > 1) sheetText += "  and " + (_plan.Count - 1) + " more";
                }
                Find<TextBlock>("SheetSummary").Text = sheetText;
            }
            catch (Exception)
            {
            }
        }

        private void OnNotOnSheet()
        {
            SetSheetFilter();
            _table.Refresh();
            SayRoute();
        }

        /// <summary>Callouts only, callouts and floor plans, or floor plans only. Plans are read the first time they are wanted.</summary>
        private void OnViewFilter()
        {
            string picked = C3dUi.ComboValue(Find<ComboBox>("ViewFilterCombo"));
            if (picked.Length == 0) return; // the combo being cleared while it is refilled
            string mode = C3dCore.ViewFilterKey(picked);
            string before = C3dCore.ViewFilter(_settings);
            _settings["view_filter"] = mode;
            if (_table == null || (_rows.Count == 0 && before == mode)) return;
            bool hasPlans = _rows.Any(r => !r.IsCallout);
            if (mode != "callouts" && !hasPlans && before == "callouts")
            {
                OnRefresh();
                return;
            }
            SetSheetFilter();
            _table.Refresh();
            SayRoute();
            DrawPreview();
        }

        /// <summary>Hide the callouts that are already on a sheet - a prefilter on the table, so the hidden ones still count.</summary>
        private void SetSheetFilter()
        {
            if (_table == null) return;
            bool hide;
            try
            {
                hide = Find<CheckBox>("NotOnSheetCheck").IsChecked == true;
            }
            catch (Exception)
            {
                hide = true;
            }
            bool onlyPicked;
            try
            {
                onlyPicked = Find<CheckBox>("SelectedOnlyCheck").IsChecked == true && _pickedRows.Count > 0;
            }
            catch (Exception)
            {
                onlyPicked = false;
            }
            if (onlyPicked)
            {
                // what was picked in Revit is shown whether it is on a sheet or not, and whatever the Views box says
                var keys = new HashSet<long>(_pickedRows.Select(r => r.Key));
                _table.Prefilter = row => keys.Contains(row.Key);
                return;
            }
            string mode = C3dCore.ViewFilter(_settings);
            if (hide) _table.Prefilter = row => row.Sheet == null && C3dCore.KeepsView(row, mode);
            else _table.Prefilter = row => C3dCore.KeepsView(row, mode);
        }

        /// <summary>The first read only: narrow the table to the callouts selected in Revit, and tick them.</summary>
        private void ApplyRevitSelection()
        {
            if (_pickedDone) return;
            _pickedDone = true;
            if (_picked.Keys.Count == 0 && _picked.Names.Count == 0) return;
            _pickedRows = C3dCore.MatchSelection(_rows, _picked.Keys, _picked.Names);
            var check = Find<CheckBox>("SelectedOnlyCheck");
            if (_pickedRows.Count == 0)
            {
                check.Visibility = Visibility.Collapsed;
                check.IsChecked = false;
                C3dCore.Log(_picked.Count + " element(s) were selected but none is a callout the tool found");
                _pickedNote = " - nothing selected in Revit is one of these callouts, so all are shown";
                return;
            }
            foreach (C3dRow row in _pickedRows) row.Checked = true;
            check.Visibility = Visibility.Visible;
            check.IsChecked = true;
            check.Content = "Selected in Revit (" + _pickedRows.Count + ")";
            _pickedNote = " - showing the " + _pickedRows.Count + " selected in Revit; untick Selected in Revit for the rest";
        }

        // ------------------------------------------------------------------
        /// <summary>The whole debug report in its own window, ready to be copied out. Shown after a run when the tick is on.</summary>
        private void ShowDebugReport()
        {
            List<C3dRow> rows = Targets();
            if (rows.Count == 0 && CurrentRow() != null) rows = new List<C3dRow> { CurrentRow() };
            string text;
            try
            {
                text = C3dDebug.Report(_doc, rows.Where(r => r != null).ToList(), _settings, _routes);
            }
            catch (Exception err)
            {
                text = "the debug report itself threw:\n\n" + err;
            }
            try
            {
                C3dUi.Prompt("Debug report", text.Replace("\r\n", "\n").Split('\n'), _palette, false, Window, 640, copyable: true);
            }
            catch (Exception err)
            {
                C3dCore.Log("the debug window would not open: " + err.Message);
                Status("the debug report is in " + C3dCore.LogPath());
            }
        }

        /// <summary>Turn a whole axis round, on every row it applies to; single sections turned by hand on that axis are cleared.</summary>
        private void FlipAxis(string axis)
        {
            if (axis == "X") _flipX = !_flipX;
            else _flipY = !_flipY;
            bool state = axis == "X" ? _flipX : _flipY;

            List<C3dRow> rows = Targets();
            if (rows.Count == 0) rows = new List<C3dRow> { CurrentRow() };
            int touched = 0;
            foreach (C3dRow row in rows)
            {
                if (row == null) continue;
                if (axis == "X") row.FlipX = state;
                else row.FlipY = state;
                if (row.Flips == null) row.Flips = new Dictionary<string, bool>();
                foreach (string label in row.Flips.Keys.Where(k => k.StartsWith(axis, StringComparison.Ordinal)).ToList()) row.Flips.Remove(label);
                touched += 1;
            }
            MarkFlips();
            _table.Refresh();
            DrawPreview();
            Status(axis + " sections " + (state ? "turned round" : "back the way they were") + " on " + touched + " row(s)");
        }

        /// <summary>One section turned round, on the row the preview is showing.</summary>
        private void OnSectionClick(string label)
        {
            C3dRow row = CurrentRow();
            if (row == null) return;
            if (row.Flips == null) row.Flips = new Dictionary<string, bool>();
            bool was;
            row.Flips.TryGetValue(label, out was);
            if (was) row.Flips.Remove(label); // back to whatever the axis says
            else row.Flips[label] = true;
            _table.Refresh();
            DrawPreview();
            Status(label + " turned round on " + row.Name);
        }

        /// <summary>A cut line dragged in the preview - or put back on the even spacing when the fraction is null.</summary>
        private void OnCutMoved(string label, double? fraction)
        {
            C3dRow row = CurrentRow();
            if (row == null) return;
            var cuts = new Dictionary<string, double>(row.Cuts ?? new Dictionary<string, double>());
            string message;
            if (fraction == null)
            {
                cuts.Remove(label);
                message = label + " back on the even spacing";
            }
            else
            {
                cuts[label] = fraction.Value;
                double[] extents = row.Frame != null ? C3dGeom.ExtentsMm(row.Frame) : null;
                message = label + " moved";
                if (extents != null)
                {
                    bool isX = label.StartsWith("X", StringComparison.Ordinal);
                    double low = isX ? extents[1] : extents[0], high = isX ? extents[3] : extents[2];
                    message = label + " moved to " + C3dCore.F0((high - low) * fraction.Value) + "mm from the " + (isX ? "bottom" : "left") + " edge";
                }
            }
            row.Cuts = cuts;
            _table.Refresh();
            DrawPreview();
            Status(message + " on " + row.Name);
        }

        /// <summary>The arrow on each button points the way that axis is looking, drawn from a shape so no font can turn it into a box.</summary>
        private void MarkFlips()
        {
            foreach (var item in new[] { Tuple.Create("FlipXButton", _flipX, "X"), Tuple.Create("FlipYButton", _flipY, "Y") })
            {
                var button = Find<Button>(item.Item1);
                if (button == null) continue;
                try
                {
                    var style = Window.TryFindResource(item.Item2 ? "AccentButton" : "GhostButton") as Style;
                    if (style != null) button.Style = style;
                }
                catch (Exception)
                {
                }
                try
                {
                    button.Content = FlipGlyph(item.Item3, item.Item2);
                    button.ToolTip = item.Item3 + " axis sections look " + LookWord(item.Item3, item.Item2) + " - click to turn them round";
                }
                catch (Exception)
                {
                }
            }
        }

        private static string LookWord(string axis, bool state)
        {
            if (axis == "X") return !state ? "up the page" : "down the page";
            return !state ? "left" : "right";
        }

        private UIElement FlipGlyph(string axis, bool state)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new TextBlock { Text = axis, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
            double[][] shape;
            if (axis == "X")
                // an up or down arrow, for a section that looks along Y
                shape = state ? new[] { new[] { 0.0, 0.0 }, new[] { 8.0, 0.0 }, new[] { 4.0, 7.0 } }
                              : new[] { new[] { 0.0, 7.0 }, new[] { 8.0, 7.0 }, new[] { 4.0, 0.0 } };
            else
                shape = state ? new[] { new[] { 0.0, 0.0 }, new[] { 0.0, 8.0 }, new[] { 7.0, 4.0 } }
                              : new[] { new[] { 7.0, 0.0 }, new[] { 7.0, 8.0 }, new[] { 0.0, 4.0 } };
            var points = new PointCollection();
            foreach (double[] p in shape) points.Add(new Point(p[0], p[1]));
            var arrow = new Polygon { Points = points, VerticalAlignment = VerticalAlignment.Center };
            try
            {
                arrow.Fill = Window.TryFindResource(axis == "X" ? "OrangeBrush" : "BlueBrush") as Brush;
            }
            catch (Exception)
            {
            }
            panel.Children.Add(arrow);
            return panel;
        }

        private RoutedEventHandler MakeStep(string boxName, int step, int low, int high)
        {
            return (s, e) =>
            {
                var box = Find<TextBox>(boxName);
                double parsed;
                int value = C3dCore.TryDouble(string.IsNullOrEmpty(box.Text) ? "0" : box.Text, out parsed) ? (int)parsed : 0;
                value = Math.Max(low, Math.Min(high, value + step));
                box.Text = value.ToString(C3dCore.Inv);
            };
        }

        // ------------------------------------------------------------------
        public void Refresh()
        {
            // floor plans that are not callouts are only read when they are asked for
            bool include = C3dCore.ViewFilter(_settings) != "callouts";
            // dragged cuts and single-section flips are made by hand - a refresh must not drop them
            var kept = new Dictionary<long, Tuple<Dictionary<string, double>, Dictionary<string, bool>>>();
            foreach (C3dRow row in _rows)
                if ((row.Cuts != null && row.Cuts.Count > 0) || (row.Flips != null && row.Flips.Count > 0))
                    kept[row.Key] = Tuple.Create(row.Cuts, row.Flips);
            try
            {
                ScanRoutes routes;
                _rows = C3dModel.CalloutRows(_doc, _settings, include, OnProgress, out routes);
                _routes = routes ?? new ScanRoutes();
                foreach (C3dRow row in _rows)
                {
                    Tuple<Dictionary<string, double>, Dictionary<string, bool>> pair;
                    if (!kept.TryGetValue(row.Key, out pair)) continue;
                    row.Cuts = new Dictionary<string, double>(pair.Item1 ?? new Dictionary<string, double>());
                    row.Flips = new Dictionary<string, bool>(pair.Item2 ?? new Dictionary<string, bool>());
                }
            }
            catch (Exception err)
            {
                C3dCore.Log(err.ToString());
                _rows = new List<C3dRow>();
                _routes = new ScanRoutes();
                Status("the callouts could not be read - " + err.Message);
            }
            foreach (C3dRow row in _rows)
            {
                if (row.Frame != null) continue;
                row.State = "problem";
                row.Status = "no crop box to read";
            }
            if (_pickedDone && _pickedRows.Count > 0)
                // a refresh builds new rows - keep the picked set pointing at them
                _pickedRows = C3dCore.MatchSelection(_rows, _picked.Keys, _picked.Names);
            ApplyRevitSelection();
            SetSheetFilter();
            _table.SetRows(_rows);
            SayRoute();
            DrawPreview();
        }

        private void SayRoute()
        {
            Dictionary<string, int> counts = _routes != null ? _routes.Counts : new Dictionary<string, int>();
            int found = _rows.Count;
            if (found == 0)
            {
                Status(NothingFound());
                return;
            }
            var parts = new List<string>();
            foreach (string[] pair in new[]
                     {
                         new[] { "viewer", "their markers" }, new[] { "reference", "referenced" }, new[] { "marker", "callout heads" },
                         new[] { "type", "the type name" }, new[] { "cropped", "plans" },
                     })
            {
                int count;
                if (counts.TryGetValue(pair[0], out count) && count != 0) parts.Add(count + " from " + pair[1]);
            }
            string text = found + " callout(s): " + string.Join(", ", parts);
            SortedDictionary<string, double> timings = _routes != null ? _routes.Ms : new SortedDictionary<string, double>();
            double spent = timings.Values.Where(v => v > 0).Sum();
            if (spent > 0) text += " - read in " + C3dCore.F1(spent / 1000.0) + "s";
            double reference;
            if (timings.TryGetValue("reference", out reference) && reference == -1.0) text += " (the slow route was not needed)";
            int hidden = found - _table.Visible.Count;
            bool picked = false;
            try
            {
                picked = Find<CheckBox>("SelectedOnlyCheck").IsChecked == true && _pickedRows.Count > 0;
            }
            catch (Exception)
            {
            }
            if (picked) text += _pickedNote;
            else if (hidden > 0) text += " - " + hidden + " already on a sheet, hidden";
            if (!picked && _pickedNote.StartsWith(" - nothing", StringComparison.Ordinal)) text += _pickedNote;
            Status(text);
        }

        public void Status(string text)
        {
            try
            {
                Find<TextBlock>("StatusText").Text = text;
            }
            catch (Exception)
            {
            }
        }

        // ------------------------------------------------------------------
        private C3dRow CurrentRow()
        {
            if (_table == null) return null;
            C3dRow row = _table.SelectedRow();
            if (row != null) return row;
            List<C3dRow> ticked = _table.Ticked();
            if (ticked.Count > 0) return ticked[0];
            return _table.Visible.Count > 0 ? _table.Visible[0] : null;
        }

        private void OnRowSelected(C3dRow row)
        {
            try
            {
                Find<Button>("OpenViewButton").IsEnabled = row != null;
            }
            catch (Exception)
            {
            }
            DrawPreview();
        }

        private void OnTableChange()
        {
            BuildPlanText();
            UpdateSummaries();
        }

        private void OnSearch()
        {
            _table.Keyword = Find<TextBox>("SearchBox").Text ?? "";
            _table.Refresh();
        }

        /// <summary>The band IS the control, so changing it changes the rows it applies to.</summary>
        private void OnCounts()
        {
            ApplyBandToRows();
            DrawPreview();
        }

        /// <summary>The ticked rows, or everything on show when nothing is ticked - the same rule as the Create button.</summary>
        private List<C3dRow> BandTargets()
        {
            List<C3dRow> targets = Targets();
            return targets.Count > 0 ? targets : new List<C3dRow>(_table.Visible);
        }

        private void ApplyBandToRows()
        {
            if (_table == null || _rows.Count == 0) return; // still being wired up
            int xCount, yCount;
            double depth;
            string size;
            try
            {
                BandValues(out xCount, out yCount, out depth, out size);
            }
            catch (Exception)
            {
                return;
            }
            int changed = C3dCore.ApplyCounts(BandTargets(), xCount, yCount, depth, size);
            if (changed > 0) _table.Refresh();
        }

        /// <summary>Redraw after the layout has settled, not during it: queued at Render priority, and skipped when the size has not moved.</summary>
        private void OnCanvasSize()
        {
            try
            {
                Window.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(RedrawIfResized));
            }
            catch (Exception)
            {
                DrawPreview();
            }
        }

        /// <summary>Both previews: whichever has changed size is drawn again.</summary>
        private void RedrawIfResized()
        {
            double[] section = SizeOf(Find<Canvas>("PreviewCanvas"));
            if (section != null && !SameSize(section, _previewSize))
            {
                _previewSize = section;
                DrawPreview();
                return; // that draws the sheet as well
            }
            double[] sheet = SizeOf(Find<Canvas>("SheetCanvas"));
            if (sheet != null && !SameSize(sheet, _sheetSize))
            {
                _sheetSize = sheet;
                DrawSheet();
            }
        }

        /// <summary>Say what is in the model rather than just that nothing matched: the view family type names.</summary>
        private string NothingFound()
        {
            string token = C3dCore.Get(_settings, "type_contains", "Callout");
            List<KeyValuePair<string, int>> tally;
            try
            {
                tally = C3dModel.ViewTypeTally(_doc);
            }
            catch (Exception)
            {
                tally = new List<KeyValuePair<string, int>>();
            }
            C3dCore.Log("nothing found; view family types present: " + string.Join(", ", tally.Select(t => t.Key + " (" + t.Value + ")")));
            if (tally.Count == 0) return "no callout views found, and no view family types could be read either";
            string shown = string.Join(", ", tally.Take(6).Select(t => t.Key + " (" + t.Value + ")"));
            if (tally.Count > 6) shown += " and " + (tally.Count - 6) + " more";
            return "no callout views found - nothing matches “" + token + "”. The view family types in this model are: " + shown +
                   ". Set the token in Settings > Finding callouts.";
        }

        private void BandValues(out int xCount, out int yCount, out double depth, out string size)
        {
            double value;
            string text = Find<TextBox>("XCountBox").Text;
            xCount = C3dCore.TryDouble(string.IsNullOrEmpty(text) ? "0" : text, out value) ? Math.Max(0, (int)value) : 0;
            text = Find<TextBox>("YCountBox").Text;
            yCount = C3dCore.TryDouble(string.IsNullOrEmpty(text) ? "0" : text, out value) ? Math.Max(0, (int)value) : 0;
            text = Find<TextBox>("DepthBox").Text;
            depth = C3dCore.TryDouble(string.IsNullOrEmpty(text) ? "500" : text, out value) ? value : 500.0;
            size = C3dUi.ComboValue(Find<ComboBox>("SizeCombo"));
            if (size.Length == 0) size = C3dCore.Get(_settings, "sheet_size_default", "A1");
        }

        private void DrawPreview()
        {
            if (_table == null) return;
            C3dRow row = CurrentRow();
            int xCount, yCount;
            double depth;
            string size;
            BandValues(out xCount, out yCount, out depth, out size);
            double[] extents = row != null && row.Frame != null ? C3dGeom.ExtentsMm(row.Frame) : null;
            string title = row != null ? row.Name : "";
            try
            {
                var canvas = Find<Canvas>("PreviewCanvas");
                bool flipX = row == null ? _flipX : row.FlipX;
                bool flipY = row == null ? _flipY : row.FlipY;
                C3dPreview.Draw(canvas, extents, xCount, yCount, flipX, flipY, title,
                                row != null && row.Flips != null ? row.Flips : new Dictionary<string, bool>(), OnSectionClick,
                                row != null && row.Cuts != null ? row.Cuts : new Dictionary<string, double>(), OnCutMoved);
                _previewSize = SizeOf(canvas);
            }
            catch (Exception err)
            {
                C3dCore.Log("preview failed: " + err.Message);
            }
            BuildPlanText();
            DrawSheet();
        }

        private List<C3dRow> Targets()
        {
            List<C3dRow> ticked = _table.Ticked();
            if (ticked.Count > 0) return ticked;
            return _table.SelectedRows();
        }

        private void BuildPlanText()
        {
            if (_table == null) return;
            List<C3dRow> rows = Targets();
            if (rows.Count == 0)
            {
                try
                {
                    Find<TextBlock>("PlanText").Text = "Tick the callouts to run, then press Create views and sheets.";
                }
                catch (Exception)
                {
                }
                _plan = new List<PlanGroup>();
                return;
            }
            try
            {
                _plan = C3dOps.BuildPlan(_doc, rows, _settings);
                Find<TextBlock>("PlanText").Text = string.Join("\n", C3dOps.PlanLines(_plan));
                ShowRules();
            }
            catch (Exception err)
            {
                C3dCore.Log(err.ToString());
                try
                {
                    Find<TextBlock>("PlanText").Text = "the plan could not be worked out - " + err.Message;
                }
                catch (Exception)
                {
                }
            }
        }

        // ------------------------------------------------------------------
        private void OnAll()
        {
            foreach (C3dRow row in _table.Visible) row.Checked = true;
            _table.Refresh();
        }

        private void OnNone()
        {
            foreach (C3dRow row in _rows) row.Checked = false;
            _table.Refresh();
        }

        private void OnApplyRows()
        {
            int xCount, yCount;
            double depth;
            string size;
            BandValues(out xCount, out yCount, out depth, out size);
            List<C3dRow> rows = Targets();
            if (rows.Count == 0) rows = new List<C3dRow>(_table.Visible);
            foreach (C3dRow row in rows)
            {
                row.XCount = xCount;
                row.YCount = yCount;
                row.DepthMm = depth;
                row.Size = size;
                row.FlipX = _flipX;
                row.FlipY = _flipY;
            }
            _table.Refresh();
            string flipped = string.Join(" ", new[] { _flipX ? "X" : null, _flipY ? "Y" : null }.Where(a => a != null));
            Status("set " + xCount + " X, " + yCount + " Y, " + C3dCore.F0(depth) + "mm, " + size + (flipped.Length > 0 ? ", flipped " + flipped : "") +
                   " on " + rows.Count + " row(s)");
            DrawPreview();
        }

        private void OnOpenView()
        {
            C3dRow row = _table.SelectedRow();
            if (row == null) return;
            try
            {
                _openHandler.ViewId = row.Id;
                _openEvent.Raise();
            }
            catch (Exception err)
            {
                Status("the view would not open - " + err.Message);
            }
        }

        private void OnRefresh()
        {
            SetBusy(true);
            try
            {
                RefreshNow();
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>Refresh also takes a new Revit selection: pick callouts with the window open, press Refresh, and the table narrows to them.</summary>
        private void RefreshNow()
        {
            SelectionTargets fresh;
            try
            {
                fresh = C3dModel.GetSelectionTargets(_uidoc);
            }
            catch (Exception)
            {
                fresh = null;
            }
            if (fresh != null && (fresh.Keys.Count > 0 || fresh.Names.Count > 0) &&
                !(fresh.Keys.SetEquals(_picked.Keys) && fresh.Names.SetEquals(_picked.Names)))
            {
                _picked = fresh;
                _pickedRows = new List<C3dRow>();
                _pickedDone = false;
            }
            Refresh();
        }

        private void OnPlan()
        {
            if (Targets().Count == 0)
            {
                Status("nothing ticked");
                return;
            }
            BuildPlanText();
            List<string> lines = C3dOps.PlanLines(_plan);
            C3dUi.Prompt("What Create would do now", lines.Count > 0 ? lines : new List<string> { "nothing" }, _palette, false, Window);
        }

        // ------------------------------------------------------------------
        private void OnCreate()
        {
            // the band writes through on every change, but a box still holding an uncommitted keystroke would not have fired yet
            ApplyBandToRows();
            if (_busy) return;
            List<C3dRow> rows = Targets();
            if (rows.Count == 0)
            {
                Status("tick the callouts to run first");
                return;
            }
            foreach (C3dRow row in rows)
            {
                if (row.Frame != null) continue;
                Status(row.Name + " has no crop box, so it cannot be run");
                return;
            }

            BuildPlanText();
            if (_plan.Count == 0)
            {
                Status("nothing to do");
                return;
            }

            var lines = new List<string> { "This will create:", "" };
            lines.AddRange(C3dOps.PlanLines(_plan));
            int askedX, askedY;
            double askedDepth;
            string askedSize;
            BandValues(out askedX, out askedY, out askedDepth, out askedSize);
            rows = Targets();
            List<C3dRow> odd = rows.Where(r => r.XCount != askedX || r.YCount != askedY).ToList();
            if (odd.Count > 0)
            {
                lines.Add("");
                lines.Add(odd.Count + " row(s) do not carry the " + askedX + " X and " + askedY + " Y in the band - their own counts are used:");
                foreach (C3dRow row in odd.Take(8)) lines.Add("    " + row.Name + "   " + row.XCount + " X, " + row.YCount + " Y");
            }
            List<C3dRow> hidden = _table.TickedOutOfSight();
            if (hidden.Count > 0)
            {
                lines.Add("");
                lines.Add(hidden.Count + " ticked callout(s) are filtered out of sight and will NOT be run:");
                foreach (C3dRow row in hidden.Take(12)) lines.Add("    " + row.Name);
                if (hidden.Count > 12) lines.Add("    and " + (hidden.Count - 12) + " more");
            }
            if (C3dCore.GetBool(_settings, "sec_tag_rooms", true))
            {
                string tag = C3dCore.Get(_settings, "sec_room_tag_type");
                lines.Add("");
                lines.Add("Untagged rooms the new sections cut will be tagged with " + (tag.Length > 0 ? tag : "the project's default room tag") + ".");
            }
            double below = C3dCore.GetFloat(_settings, "sec_below_mm", 0.0);
            double above = C3dCore.GetFloat(_settings, "sec_above_mm", 0.0);
            if (below != 0 || above != 0)
                lines.Add("Sections reach " + C3dCore.F0(below) + "mm below the bottom level and " + C3dCore.F0(above) + "mm above the top.");
            if (_preset == C3dCore.Custom)
            {
                lines.Add("");
                lines.Add("Every sheet is laid out to the custom setout (" + C3dCore.CustomMoves(_settings).Count + " view(s) placed by hand).");
            }
            foreach (string[] pair in C3dCore.ScaleKeys)
            {
                int own = C3dCore.ParseScale(C3dCore.Get(_settings, pair[0]));
                if (own > 0) lines.Add("The " + pair[1] + " at " + C3dCore.ScaleText(own) + " wherever its template leaves the scale unlocked.");
            }
            lines.Add("");
            lines.Add("Revit's undo will see the whole run as one step.");
            if (!C3dUi.Prompt("Create views and sheets", lines, _palette, true, Window)) return;

            _settings["layout_preset"] = _preset;
            SetBusy(true);
            OnProgress(0, _plan.Count, "starting");
            try
            {
                _runHandler.Groups = _plan;
                _runHandler.Settings = new Dictionary<string, string>(_settings);
                _runHandler.OnDone = OnDone;
                _runHandler.OnProgress = OnProgress;
                _runEvent.Raise();
            }
            catch (Exception err)
            {
                C3dCore.Log(err.ToString());
                SetBusy(false);
                Status("the run would not start - " + err.Message);
            }
        }

        private void SetBusy(bool state)
        {
            _busy = state;
            // The body and the other header controls go deaf; the shrink button does not - it touches
            // nothing but the window's own geometry, and is what somebody wants while a run holds Revit.
            bool live = !_busy;
            try
            {
                var header = Find<Border>("HeaderBar");
                var parent = header.Parent as Panel;
                if (parent != null)
                    foreach (UIElement child in parent.Children)
                        if (!ReferenceEquals(child, header)) child.IsHitTestVisible = live;
            }
            catch (Exception)
            {
            }
            foreach (string name in BusyDeaf)
            {
                try
                {
                    Find<UIElement>(name).IsEnabled = live;
                }
                catch (Exception)
                {
                }
            }
            Visibility shown = _busy ? Visibility.Visible : Visibility.Collapsed;
            foreach (string name in new[] { "ProgressTrack", "ProgressText" })
            {
                try
                {
                    Find<UIElement>(name).Visibility = shown;
                }
                catch (Exception)
                {
                }
            }
            if (!_busy)
            {
                try
                {
                    Find<FrameworkElement>("ProgressFill").Width = 0;
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>
        /// Move the bar and repaint. Only ever called between transactions. The pump is at Render priority, which does
        /// not dispatch Input: the bar repaints without mouse and key messages reaching a half finished run.
        /// </summary>
        private void OnProgress(int done, int total, string message)
        {
            double fraction;
            try
            {
                fraction = Math.Max(0.0, Math.Min(1.0, (double)done / Math.Max(1, total)));
            }
            catch (Exception)
            {
                fraction = 0.0;
            }
            try
            {
                var track = Find<FrameworkElement>("ProgressTrack");
                double width = track.ActualWidth;
                if (width <= 0)
                {
                    // the band was collapsed a moment ago, so it has not been through a layout pass yet
                    track.UpdateLayout();
                    width = track.ActualWidth;
                }
                Find<FrameworkElement>("ProgressFill").Width = Math.Max(0.0, width * fraction);
            }
            catch (Exception)
            {
            }
            try
            {
                Find<TextBlock>("ProgressText").Text = C3dCore.F0(fraction * 100.0) + "%  " + message;
            }
            catch (Exception)
            {
            }
            Status("working - " + message);
            try
            {
                Window.Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The run works on a copy of the settings, so a direction the first section taught it is carried back and saved here.</summary>
        private void KeepLearnedSign(C3dResults results)
        {
            if (results.LearnedSign == null) return;
            string value = results.LearnedSign.Value > 0 ? "1" : "-1";
            if (C3dCore.Get(_settings, "sec_sign") == value) return;
            _settings["sec_sign"] = value;
            try
            {
                C3dCore.SaveSettings(_settings);
                C3dCore.Log("section direction learned and kept: " + value);
            }
            catch (Exception err)
            {
                C3dCore.Log("section direction could not be saved: " + err.Message);
            }
        }

        /// <summary>Called from Revit's thread at the end of the external event.</summary>
        private void OnDone(C3dResults results)
        {
            Action finish = () =>
            {
                SetBusy(false);
                KeepLearnedSign(results);
                try
                {
                    Refresh();
                }
                catch (Exception)
                {
                }
                string summary = results.Views + " view(s) on " + results.Sheets.Count + " sheet(s)";
                if (results.Failures.Count > 0) summary += ", " + results.Failures.Count + " not done";
                if (results.Warnings.Count > 0) summary += ", " + results.Warnings.Count + " worth a look";
                Status(summary);
                string mode = C3dCore.Get(_settings, "results", "needed").ToLowerInvariant();
                if (mode == "always" || (mode == "needed" && results.NeedsALook))
                    C3dUi.Prompt("Callout to 3D", results.Lines(), _palette, false, Window);
                try
                {
                    if (Find<CheckBox>("DebugCheck").IsChecked == true) ShowDebugReport();
                }
                catch (Exception err)
                {
                    C3dCore.Log("the debug report was asked for but threw: " + err.Message);
                }
                OfferTheSheets(results);
            };
            try
            {
                Window.Dispatcher.BeginInvoke(DispatcherPriority.Background, finish);
            }
            catch (Exception)
            {
                try
                {
                    finish();
                }
                catch (Exception err)
                {
                    C3dCore.Log(err.ToString());
                }
            }
        }

        /// <summary>Ask, and if the answer is yes get out of the way first: the tool closes before the sheets open.</summary>
        private void OfferTheSheets(C3dResults results)
        {
            List<ElementId> ids = results.SheetIds != null ? new List<ElementId>(results.SheetIds) : new List<ElementId>();
            if (ids.Count == 0) return;
            string mode = C3dCore.Get(_settings, "after_run", "ask").Trim().ToLowerInvariant();
            if (mode == "never") return;
            var lines = new List<string> { ids.Count + " sheet(s) were created:", "" };
            foreach (var sheet in results.Sheets) lines.Add("    " + sheet.Item1 + "   " + sheet.Item2);
            lines.Add("");
            lines.Add("Open them now? The tool will close.");
            if (mode != "always" && !C3dUi.Prompt("Open the new sheets", lines, _palette, true, Window, yes: "Open them", no: "Stay here")) return;
            try
            {
                _openHandler.ViewIds = ids;
                _openHandler.ViewId = null;
                _openEvent.Raise();
            }
            catch (Exception err)
            {
                C3dCore.Log(err.ToString());
                Status("the sheets would not open - " + err.Message);
                return;
            }
            try
            {
                Window.Close();
            }
            catch (Exception)
            {
            }
        }

        // ------------------------------------------------------------------
        private void OnSettings()
        {
            try
            {
                var window = new C3dSettingsWindow(_doc, _settings, values =>
                {
                    _settings = values;
                    _palette = C3dTheme.Resolve(_settings);
                    C3dTheme.Apply(Window, _palette);
                    UpdateThemeChip();
                    _preset = C3dCore.Get(values, "layout_preset", _preset);
                    if (!CardKeys().Contains(_preset)) _preset = "columns";
                    _paperCache = null;
                    SyncInline();
                    Refresh();
                }, Window);
                window.Show(true);
            }
            catch (Exception err)
            {
                C3dCore.Log(err.ToString());
                Status("the settings window would not open - " + err.Message);
            }
        }

        private void OnTheme()
        {
            string[] order = { "auto", "dark", "light" };
            string current = C3dCore.Get(_settings, "theme", "auto").ToLowerInvariant();
            int index = Math.Max(0, Array.IndexOf(order, current));
            _settings["theme"] = order[(index + 1) % order.Length];
            _palette = C3dTheme.Resolve(_settings);
            C3dTheme.Apply(Window, _palette);
            UpdateThemeChip();
            C3dCore.SaveSettings(_settings);
            _table.Refresh();
            DrawPreview();
            DrawCards();
        }

        private void UpdateThemeChip()
        {
            string wanted = C3dCore.Get(_settings, "theme", "auto").ToLowerInvariant();
            string label = wanted == "auto" ? "Auto (" + _palette + ")" : wanted == "dark" ? "Dark" : wanted == "light" ? "Light" : "Auto";
            try
            {
                Find<Button>("ThemeChip").Content = label;
            }
            catch (Exception)
            {
            }
        }

        private void OnClose()
        {
            try
            {
                Window.Close();
            }
            catch (Exception)
            {
            }
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs args)
        {
            if (_busy)
            {
                args.Cancel = true;
                Status("wait for the run to finish before closing");
                return;
            }
            // the band is remembered whatever "remember the window size" says - they are different questions
            try
            {
                int xCount, yCount;
                double depth;
                string size;
                BandValues(out xCount, out yCount, out depth, out size);
                _settings["sec_x_count"] = xCount.ToString(C3dCore.Inv);
                _settings["sec_y_count"] = yCount.ToString(C3dCore.Inv);
                _settings["sec_depth_mm"] = C3dCore.F0(depth);
                _settings["sheet_size_default"] = size;
                _settings["sec_flip_x"] = _flipX ? "1" : "0";
                _settings["sec_flip_y"] = _flipY ? "1" : "0";
                _settings["hide_on_sheet"] = Find<CheckBox>("NotOnSheetCheck").IsChecked == true ? "1" : "0";
                _settings["debug_report"] = Find<CheckBox>("DebugCheck").IsChecked == true ? "1" : "0";
                _settings["layout_preset"] = _preset;
                _settings["groups_open"] = C3dCore.GroupsText(_folds.Where(f => f.Value.Opened).Select(f => f.Key));
            }
            catch (Exception err)
            {
                C3dCore.Log("could not read the band back: " + err.Message);
            }
            if (C3dCore.GetBool(_settings, "remember_size", true))
            {
                try
                {
                    // full screen leaves Width and Height as the working area, and a window shown at Auto leaves them NaN
                    double width = Window.Width, height = Window.Height;
                    if (!double.IsNaN(width) && !double.IsNaN(height) && width > 200 && height > 200)
                    {
                        _settings["window_w"] = C3dCore.F0(width);
                        _settings["window_h"] = C3dCore.F0(height);
                    }
                }
                catch (Exception)
                {
                }
            }
            try
            {
                C3dCore.SaveSettings(_settings);
            }
            catch (Exception err)
            {
                C3dCore.Log("settings could not be saved on close: " + err.Message);
            }
        }

        /// <summary>Put the window up first and read the model afterwards, at Background priority, so the window is painted before the scan.</summary>
        public void Show(UIApplication uiapp)
        {
            C3dUi.OwnToRevit(Window, uiapp);
            Window.Show();
            try
            {
                Window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FirstRead));
            }
            catch (Exception)
            {
                FirstRead();
            }
        }

        private void FirstRead()
        {
            var watch = Stopwatch.StartNew();
            SetBusy(true);
            OnProgress(0, 5, "reading the model");
            try
            {
                Refresh();
            }
            catch (Exception err)
            {
                C3dCore.Log(err.ToString());
                return;
            }
            finally
            {
                SetBusy(false);
            }
            C3dCore.Log("first read took " + C3dCore.F2(watch.Elapsed.TotalSeconds) + "s for " + _rows.Count + " callout(s)");
        }
    }
}
