using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.DuctAccessoryResize;

using Binding = System.Windows.Data.Binding;
using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Clipboard = System.Windows.Clipboard;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.DuctAccessoryResize
{
    /// <summary>
    /// The modeless window (port of dar_window.ResizeWindow). Revit stays usable while it is open: every read and write of
    /// the model goes out through one ExternalEvent (the shared Helpers\ApiRunner) and comes back on the window's
    /// dispatcher; nothing here waits for the event. The chrome is the house ThemedWindow.
    /// </summary>
    internal sealed class DarWindow : ThemedWindow
    {
        public static DarWindow Current;

        private sealed class Column
        {
            public string Key, Heading, Style;
            public double Star, Floor;
            public bool Editable;
        }

        private static readonly Column[] Columns =
        {
            new Column { Key = "id", Heading = "Element", Star = 0.8, Floor = 64, Style = "CellMuted" },
            new Column { Key = "cat", Heading = "Category", Star = 1.0, Floor = 84, Style = "CellText" },
            new Column { Key = "ft", Heading = "Family : Type", Star = 2.4, Floor = 130, Style = "CellText" },
            new Column { Key = "src", Heading = "Size from", Star = 1.0, Floor = 74, Style = "CellSource" },
            new Column { Key = "cur", Heading = "Current", Star = 0.9, Floor = 74, Style = "CellStrong" },
            new Column { Key = "new", Heading = "New", Star = 0.9, Floor = 74, Style = "CellStateStrong", Editable = true },
            new Column { Key = "note", Heading = "Status", Star = 2.2, Floor = 120, Style = "CellState" },
        };
        private const string NewColumn = "new";

        /// <summary>
        /// Every DataTable column: the visible ones, then what the row and cell styles bind to - the row's state, a hand-set
        /// size, the source kind, the tooltip, and the model row it stands for.
        /// </summary>
        private static readonly string[] TableFields = Columns.Select(c => c.Key).Concat(new[] { "state", "manual", "srckind", "tip", "rid" }).ToArray();

        // one picker per family kind and dimension, since an air terminal rarely names its sizes the way a damper does
        private static readonly Dictionary<string, Dictionary<string, string>> Host = new Dictionary<string, Dictionary<string, string>>
        {
            { DarCore.KindAcc, new Dictionary<string, string> { { "w", "AccWidthHost" }, { "h", "AccHeightHost" }, { "d", "AccDiameterHost" } } },
            { DarCore.KindTerm, new Dictionary<string, string> { { "w", "TermWidthHost" }, { "h", "TermHeightHost" }, { "d", "TermDiameterHost" } } },
        };
        // kind: (header, chevron, body, summary)
        private static readonly Dictionary<string, string[]> SectionNames = new Dictionary<string, string[]>
        {
            { DarCore.KindAcc, new[] { "AccHeader", "AccChevron", "AccBody", "AccSummary" } },
            { DarCore.KindTerm, new[] { "TermHeader", "TermChevron", "TermBody", "TermSummary" } },
        };
        private static readonly Dictionary<string, Dictionary<string, string>> ParamBlock = new Dictionary<string, Dictionary<string, string>>
        {
            { DarCore.KindAcc, new Dictionary<string, string> { { "w", "AccWidthBlock" }, { "h", "AccHeightBlock" }, { "d", "AccDiameterBlock" } } },
            { DarCore.KindTerm, new Dictionary<string, string> { { "w", "TermWidthBlock" }, { "h", "TermHeightBlock" }, { "d", "TermDiameterBlock" } } },
        };
        private static readonly Dictionary<string, string> ParamHint = new Dictionary<string, string>
        {
            { DarCore.KindAcc, "AccParamHint" }, { DarCore.KindTerm, "TermParamHint" },
        };
        private static readonly Dictionary<string, string> ParamWarning = new Dictionary<string, string>
        {
            { DarCore.KindAcc, "AccParamWarning" }, { DarCore.KindTerm, "TermParamWarning" },
        };
        private static readonly Dictionary<string, string> NewBox = new Dictionary<string, string>
        {
            { "w", "NewWidth" }, { "h", "NewHeight" }, { "d", "NewDiameter" },
        };
        private static readonly Dictionary<string, string> NewBlock = new Dictionary<string, string>
        {
            { "w", "NewWidthBlock" }, { "h", "NewHeightBlock" }, { "d", "NewDiameterBlock" },
        };
        private static readonly string[] ActionButtons = { "SelectButton", "UseSelectionButton", "ClearButton", "RefreshParamsButton" };

        /// <summary>What a parameter scan of the model found, per family kind.</summary>
        private sealed class ParamScan
        {
            public string Kind;
            public List<string> Names;
            public Dictionary<string, DarParamInfo> Info;
            public int TypeCount;
        }

        private readonly UIApplication uiapp;
        private readonly DarLog log;
        private readonly ApiRunner runner;
        private readonly Dictionary<string, Dictionary<string, DarPicker>> pickers = new Dictionary<string, Dictionary<string, DarPicker>>();
        private readonly Dictionary<string, DarSection> sections = new Dictionary<string, DarSection>();
        private readonly Dictionary<long, Dictionary<string, double>> overrides = new Dictionary<long, Dictionary<string, double>>();
        private List<DarRow> rows = new List<DarRow>();
        private Document rowsDoc;   // the model they were read from
        private DataTable table;
        private List<DataRow> tableRows = new List<DataRow>();
        private DataGrid grid;
        private bool editArmed;
        private Dictionary<string, double> typed = new Dictionary<string, double>();
        private Dictionary<string, string> inputErrors = new Dictionary<string, string>();
        private string clash = "";
        private bool busy;
        private bool filling;

        public bool Closed { get; private set; }

        /// <summary>Loads the settings, starts the log and builds the window. Runs in the command, so it has an API context.</summary>
        public static DarWindow Create(UIApplication uiapp)
        {
            DarSettings.Load();
            var log = new DarLog(DarSettings.Flag(DarSettings.Values, "debug"));
            DarUi.Log = log;
            return new DarWindow(uiapp, log);
        }

        private DarWindow(UIApplication uiapp, DarLog log) : base(DarUi.Config, "DuctAccessoryResize.xaml")
        {
            this.uiapp = uiapp;
            this.log = log;
            log.Section(DarCore.ToolName + " v" + DarCore.Version);
            log.Add(RevoBuild.Info());
            foreach (string line in DarRevit.Environment(uiapp)) log.Add(line);
            log.Add("canvas dark: " + (ChromeConfig.CanvasIsDark()?.ToString() ?? "unreadable") + " | theme setting: " + DarSettings.Get("theme")
                    + " -> " + Resolved);
            log.Add("settings: " + string.Join(", ", DarSettings.Values.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)));

            runner = new ApiRunner("RevoBIM Duct Accessory Resize")
            {
                Dispatcher = Win.Dispatcher,
                Log = log.Add,
                DropOnWatchdog = true,
                OnBusy = SetBusy,
                OnWatchdog = dropped => SetStatus("Revit did not run the request - finish what it is doing and press again", "Orange"),
            };
            runner.CreateEvent();

            grid = Find<DataGrid>("Table");
            BuildTable();
            BuildPickers();
            BuildSections();
            RestoreControls();
            Wire();

            // the command itself has an API context, so the first read of the model can happen here rather than through the event
            Document doc = uiapp.ActiveUIDocument.Document;
            ApplyParams(ScanParams(doc));
            int dropped;
            List<ElementId> ids = DarRevit.SelectedIds(uiapp, out dropped);
            if (ids.Count > 0)
            {
                log.Section("selection on open");
                int skipped;
                rows = DarRevit.ReadRows(doc, ids, DarSettings.Snapshot(), log, out skipped);
                rowsDoc = doc;
                SetStatus("Picked up " + rows.Count + " elements already selected in Revit");
            }
            Recompute();
        }

        // ---------------------------------------------------------- helpers

        private T Ctl<T>(string name) where T : class
        {
            return Find<T>(name);
        }

        private FrameworkElement Ctl(string name)
        {
            return Find(name);
        }

        /// <summary>Every handler reports rather than failing silently - a silent handler is indistinguishable from a dead button.</summary>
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
            var status = Ctl<TextBlock>("StatusText");
            if (status == null) return;
            status.Text = text;
            status.SetResourceReference(TextBlock.ForegroundProperty, colour + "Brush");
        }

        private string Shape()
        {
            string value = DarSettings.Get("shape");
            return value == DarCore.ShapeRound ? DarCore.ShapeRound : DarCore.ShapeRect;
        }

        private static void Save()
        {
            DarSettings.Save();
        }

        private bool IsChecked(string name)
        {
            var toggle = Ctl<System.Windows.Controls.Primitives.ToggleButton>(name);
            return toggle != null && toggle.IsChecked == true;
        }

        private IEnumerable<DarPicker> AllPickers()
        {
            return pickers.Values.SelectMany(byDim => byDim.Values);
        }

        // ---------------------------------------------------------- building

        /// <summary>
        /// A DataGrid over a DataTable. Its columns are made here rather than in the layout because a DataGridColumn is not
        /// a FrameworkElement and cannot hold a DynamicResource; the styles are fetched once Theme.xaml is merged, and
        /// themselves follow the palette. Star widths with a floor: stretch the window and the columns share it, drag a
        /// heading's edge to stretch one.
        /// </summary>
        private void BuildTable()
        {
            table = new DataTable();
            foreach (string field in TableFields) table.Columns.Add(field);
            foreach (Column c in Columns)
            {
                var column = new DataGridTextColumn
                {
                    Header = c.Heading,
                    Binding = new Binding("[" + c.Key + "]"),
                    SortMemberPath = c.Key,
                    Width = new DataGridLength(c.Star, DataGridLengthUnitType.Star),
                    MinWidth = c.Floor,
                    IsReadOnly = !c.Editable,
                    CanUserResize = true,
                };
                try
                {
                    column.ElementStyle = (Style)Win.FindResource(c.Style);
                    if (c.Editable) column.EditingElementStyle = (Style)Win.FindResource("CellEditor");
                }
                catch (Exception)
                {
                    log.Add("table style " + c.Style + " not found");
                }
                grid.Columns.Add(column);
            }
            grid.ItemsSource = table.DefaultView;
        }

        private void BuildPickers()
        {
            foreach (string kind in DarCore.FamilyKinds)
            {
                pickers[kind] = new Dictionary<string, DarPicker>();
                foreach (string dim in DarCore.AllDims)
                {
                    string k = kind, d = dim;
                    pickers[kind][dim] = new DarPicker(Ctl<Border>(Host[kind][dim]), dim, name => Guard("pick", () => OnPick(k, d, name)), log);
                }
            }
        }

        private void BuildSections()
        {
            foreach (KeyValuePair<string, string[]> entry in SectionNames)
            {
                string[] n = entry.Value;
                sections[entry.Key] = new DarSection(Ctl(n[2]), Ctl(n[1]), Ctl(n[3]), Ctl(n[0]), DarCore.SectionsStartOpen);
            }
        }

        private void RestoreControls()
        {
            filling = true;
            try
            {
                string shape = Shape();
                Ctl<RadioButton>("ShapeRect").IsChecked = shape == DarCore.ShapeRect;
                Ctl<RadioButton>("ShapeRound").IsChecked = shape == DarCore.ShapeRound;
                Ctl<CheckBox>("IncludeDucts").IsChecked = DarSettings.Flag(DarSettings.Values, "include_ducts");
                Ctl<CheckBox>("IncludeAccessories").IsChecked = DarSettings.Flag(DarSettings.Values, "include_accessories");
                Ctl<CheckBox>("IncludeTerminals").IsChecked = DarSettings.Flag(DarSettings.Values, "include_terminals");
                Ctl<CheckBox>("FlipOrientation").IsChecked = DarSettings.Flag(DarSettings.Values, "flip_orientation");
                bool edit = DarSettings.Get("type_mode") == "edit";
                Ctl<RadioButton>("TypeEdit").IsChecked = edit;
                Ctl<RadioButton>("TypeSwitch").IsChecked = !edit;
                Ctl<CheckBox>("DebugCheck").IsChecked = DarSettings.Flag(DarSettings.Values, "debug");
                foreach (KeyValuePair<string, string> box in NewBox.OrderBy(p => p.Key, StringComparer.Ordinal))
                    Ctl<TextBox>(box.Value).Text = DarSettings.Get("new_" + box.Key);
            }
            finally
            {
                filling = false;
            }
            ShowShapeBlocks();
            ShowDebugButton();
        }

        private void Click(string name, Action fn)
        {
            var button = Ctl<Button>(name);
            if (button != null) button.Click += (s, a) => Guard(name, fn);
        }

        private void Toggled(string name, Action fn)
        {
            var toggle = Ctl<System.Windows.Controls.Primitives.ToggleButton>(name);
            if (toggle == null) return;
            toggle.Checked += (s, a) => Guard(name, fn);
            toggle.Unchecked += (s, a) => Guard(name, fn);
        }

        private void Wire()
        {
            // the parameter lists stay down while searched in; these close them
            Win.PreviewMouseLeftButtonDown += (s, a) => Guard("window press", () =>
            {
                foreach (DarPicker p in AllPickers()) p.CloseIfOutside();
            });
            Win.Deactivated += (s, a) => CloseLists();
            Win.LocationChanged += (s, a) => CloseLists();
            var left = Ctl<ScrollViewer>("LeftScroll");
            if (left != null) left.ScrollChanged += (s, a) => CloseLists();

            foreach (string name in new[] { "ShapeRect", "ShapeRound" })
                Ctl<RadioButton>(name).Checked += (s, a) => Guard("shape", OnShape);
            foreach (string kind in DarCore.FamilyKinds)
            {
                string k = kind;
                Ctl(SectionNames[kind][0]).MouseLeftButtonUp += (s, a) => Guard("section", () =>
                {
                    PaintSummaries();
                    sections[k].Toggle();
                    a.Handled = true;
                });
            }
            Toggled("FlipOrientation", OnFlip);
            grid.MouseDoubleClick += (s, a) => Guard("table double click", () => OnTableDouble(a));
            grid.PreviewKeyDown += (s, a) => Guard("table key", () => OnTableKey(a));
            grid.BeginningEdit += (s, a) => Guard("beginning edit", () => OnBeginningEdit(a));
            grid.CellEditEnding += (s, a) => Guard("cell edit ending", () => OnCellEditEnding(a));
            foreach (string box in NewBox.Values)
                Ctl<TextBox>(box).TextChanged += (s, a) => Guard("new size", OnNewSize);
            Click("RefreshParamsButton", OnRefreshParams);
            foreach (string name in new[] { "IncludeDucts", "IncludeAccessories", "IncludeTerminals" }) Toggled(name, OnInclude);
            foreach (string name in new[] { "TypeSwitch", "TypeEdit" })
                Ctl<RadioButton>(name).Checked += (s, a) => Guard("type mode", OnTypeMode);
            Click("SelectButton", OnSelect);
            Click("UseSelectionButton", OnUseSelection);
            Click("ClearButton", OnClear);
            Toggled("DebugCheck", OnDebug);
            Click("CopyDebugButton", OnCopyDebug);
            Click("ResizeButton", OnResize);
        }

        private void CloseLists()
        {
            foreach (DarPicker p in AllPickers())
            {
                try
                {
                    p.Close();
                }
                catch (Exception)
                {
                }
            }
        }

        // ---------------------------------------------------------- chrome

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            // Escape leaves full screen - unless a parameter list is down or a box is being typed in, which want it themselves
            if (key != Key.Escape || !FullScreen) return;
            if (AllPickers().Any(p => p.IsOpen)) return;
            if (Keyboard.FocusedElement is TextBox) return;
            ToggleFullScreen();
            args.Handled = true;
        }

        protected override void OnClosed()
        {
            Closed = true;
            runner.Alive = false;
            runner.OnBusy = null;
            runner.OnWatchdog = null;
            if (ReferenceEquals(Current, this)) Current = null;
            Save();
            log.Add("window closed");
            log.Write();
        }

        public void Show()
        {
            RevoChrome.OwnToRevit(Win, uiapp);
            Win.Show();
            log.Write();
        }

        /// <summary>A second press of the button brings the open window back.</summary>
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

        // ---------------------------------------------------------- the event

        private bool Submit(string name, Func<UIApplication, object> work, Action<object, string> callback, string busyText)
        {
            if (busy)
            {
                log.Add("click ignored while busy: " + name);
                SetStatus("Still working on the last request...", "Orange");
                return false;
            }
            bool ok = runner.Submit(name, work, (value, error) =>
            {
                if (Closed)
                {
                    log.Add("job '" + name + "' came back after the window closed" + (error != null ? ": " + error : ""));
                    log.Write();
                    return;
                }
                try
                {
                    callback(value, error);
                }
                catch (Exception err)
                {
                    log.Add("callback failed: " + err);
                    log.Write();
                    SetBusy(false);
                    SetStatus("Something went wrong - tick Debug and press Copy debug", "Red");
                }
            });
            if (!ok)
            {
                SetStatus("Revit would not take the request - try again", "Red");
                return false;
            }
            SetStatus(busyText, "Blue");
            return true;
        }

        private void SetBusy(bool value)
        {
            busy = value;
            Drawer.Busy = value;
            foreach (string name in ActionButtons)
            {
                var button = Ctl<Button>(name);
                if (button != null) button.IsEnabled = !value;
            }
            UpdateResizeButton();
        }

        // ---------------------------------------------------------- parameters

        private static List<ParamScan> ScanParams(Document doc)
        {
            var scans = new List<ParamScan>();
            foreach (string kind in DarCore.FamilyKinds)
            {
                var scan = new ParamScan { Kind = kind };
                scan.Names = DarRevit.CollectParams(doc, kind, out scan.Info, out scan.TypeCount);
                scans.Add(scan);
            }
            return scans;
        }

        private void ApplyParams(List<ParamScan> scans)
        {
            foreach (ParamScan scan in scans)
            {
                log.Add(scan.Names.Count + " length parameters on " + scan.TypeCount + " " + DarCore.KindWord[scan.Kind] + " types");
                foreach (KeyValuePair<string, string> entry in DarCore.KindSetting[scan.Kind])
                {
                    if (string.IsNullOrEmpty(DarSettings.Get(entry.Value)))
                    {
                        string chosen = DarCore.PickDefault(scan.Names, entry.Key, scan.Kind);
                        DarSettings.Set(entry.Value, chosen);
                        log.Add("default " + entry.Value + " -> '" + chosen + "'");
                    }
                    DarPicker chooser = pickers[scan.Kind][entry.Key];
                    chooser.Load(scan.Names, scan.Info, scan.TypeCount);
                    chooser.SetValue(DarSettings.Get(entry.Value));
                }
                Ctl<TextBlock>(ParamHint[scan.Kind]).Text = scan.Names.Count + " length parameters on " + scan.TypeCount + " "
                                                            + DarCore.KindWord[scan.Kind] + " types. Click a box and type to search.";
            }
            Save();
            PaintSummaries();
        }

        /// <summary>
        /// What is chosen, readable while a section is shut. The sections start shut, so a same-parameter clash - whose
        /// warning sits inside the folded body - turns the summary line red instead.
        /// </summary>
        private void PaintSummaries()
        {
            string shape = Shape();
            Dictionary<string, string> clashes = DarCore.AllClashes(DarSettings.Values, shape);
            foreach (string kind in DarCore.FamilyKinds)
            {
                Dictionary<string, string> names = DarCore.SettingsNames(DarSettings.Values, kind);
                IEnumerable<string> parts = DarCore.Dims(shape).Select(d =>
                    DarCore.DimNames[d].Substring(0, 1) + ": " + (string.IsNullOrEmpty(names[d]) ? "-" : names[d]));
                var summary = Ctl<TextBlock>(SectionNames[kind][3]);
                string kindClash = clashes.ContainsKey(kind) ? DarCore.ParamClash(names, shape) : "";
                summary.Text = kindClash.Length > 0 ? kindClash : string.Join("   ", parts);
                summary.SetResourceReference(TextBlock.ForegroundProperty, kindClash.Length > 0 ? "RedBrush" : "MutedBrush");
            }
        }

        private void OnPick(string kind, string dim, string name)
        {
            string key = DarCore.KindSetting[kind][dim];
            if (string.IsNullOrEmpty(name) || name == DarSettings.Get(key)) return;
            DarSettings.Set(key, name);
            log.Add("pick: " + key + " -> '" + name + "'");
            Save();
            PaintSummaries();
            Recompute();
            Reread("Reading " + name + " from the selection...");
        }

        private void OnRefreshParams()
        {
            log.Section("re-read parameters");
            Submit("refresh params", app =>
            {
                // a family reloaded since may have new formulas
                DarRevit.ForgetFormulas();
                return ScanParams(app.ActiveUIDocument.Document);
            }, (value, error) =>
            {
                if (error != null)
                {
                    Fail("Could not read the parameters", error);
                    return;
                }
                ApplyParams((List<ParamScan>)value);
                SetStatus("Parameters re-read");
                Reread("Reading the selection again...");
            }, "Reading parameters...");
        }

        // ---------------------------------------------------------- options

        private void ShowShapeBlocks()
        {
            string shape = Shape();
            string[] used = DarCore.Dims(shape);
            foreach (string dim in DarCore.AllDims)
            {
                bool on = used.Contains(dim);
                var blocks = new List<string> { NewBlock[dim] };
                blocks.AddRange(DarCore.FamilyKinds.Select(k => ParamBlock[k][dim]));
                foreach (string block in blocks)
                {
                    FrameworkElement element = Ctl(block);
                    if (element == null) continue;
                    element.IsEnabled = on;
                    element.Opacity = on ? 1.0 : 0.35;
                }
            }
        }

        private void OnShape()
        {
            if (filling) return;
            string shape = IsChecked("ShapeRound") ? DarCore.ShapeRound : DarCore.ShapeRect;
            if (shape == Shape()) return;
            DarSettings.Set("shape", shape);
            log.Add("shape -> " + shape);
            Save();
            ClearResults();
            // a size set by hand belongs to the shape it was typed for
            overrides.Clear();
            ShowShapeBlocks();
            PaintSummaries();
            Recompute();
        }

        private void OnInclude()
        {
            if (filling) return;
            DarSettings.Set("include_ducts", IsChecked("IncludeDucts") ? "1" : "0");
            DarSettings.Set("include_accessories", IsChecked("IncludeAccessories") ? "1" : "0");
            DarSettings.Set("include_terminals", IsChecked("IncludeTerminals") ? "1" : "0");
            Save();
            Recompute();
        }

        private void OnFlip()
        {
            if (filling) return;
            DarSettings.Set("flip_orientation", IsChecked("FlipOrientation") ? "1" : "0");
            Save();
            Recompute();
        }

        private void OnTypeMode()
        {
            if (filling) return;
            DarSettings.Set("type_mode", IsChecked("TypeEdit") ? "edit" : "switch");
            Save();
        }

        private void OnNewSize()
        {
            if (filling) return;
            foreach (KeyValuePair<string, string> box in NewBox) DarSettings.Set("new_" + box.Key, Ctl<TextBox>(box.Value).Text);
            Save();
            ClearResults();
            Recompute();
        }

        // ---------------------------------------------------------- debug

        private void ShowDebugButton()
        {
            Ctl("CopyDebugButton").Visibility = IsChecked("DebugCheck") ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnDebug()
        {
            if (filling) return;
            bool on = IsChecked("DebugCheck");
            DarSettings.Set("debug", on ? "1" : "0");
            log.Enabled = on;
            Save();
            ShowDebugButton();
        }

        private void OnCopyDebug()
        {
            var lines = new List<string>
            {
                "RevoBIM " + DarCore.ToolName + " v" + DarCore.Version + " - debug",
                RevoBuild.Info(),
                "settings: " + string.Join(", ", DarSettings.Values.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)),
                "rows on screen: " + rows.Count,
            };
            string text = string.Join("\n", lines) + "\n" + log.Text();
            Clipboard.SetText(text);
            string path = log.Write();
            SetStatus("Debug copied to the clipboard - paste it into the chat" + (path != null ? " (also " + path + ")" : ""), "Green");
        }

        private void Fail(string headline, string error)
        {
            log.Add(headline + ": " + error);
            string path = log.Write();
            string[] last = (error ?? "").Trim().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string first = last.Length > 0 ? last[0] : "";
            SetStatus(headline + " - " + first + (path != null ? " | Copy debug to send it" : ""), "Red");
        }

        // ---------------------------------------------------------- selection

        private void Reread(string busyText)
        {
            if (rows.Count == 0) return;
            List<long> ids = rows.Select(r => r.Id).ToList();
            Dictionary<string, string> settings = DarSettings.Snapshot();
            Submit("reread", app =>
            {
                int skipped;
                ModelGuard.RequireSame(rowsDoc, app.ActiveUIDocument.Document);
                return DarRevit.ReadRows(app.ActiveUIDocument.Document, ids.Select(id => RevitCompat.Id(id)), settings, log, out skipped);
            }, (value, error) =>
            {
                if (error != null)
                {
                    Fail("Could not read the selection", error);
                    return;
                }
                rows = (List<DarRow>)value;
                Recompute();
                int red = rows.Count(r => r.State == "red");
                SetStatus("Read " + rows.Count + " elements" + (red > 0 ? " - " + red + " cannot be resized, see the red rows" : ""),
                          red > 0 ? "Orange" : "Muted");
            }, string.IsNullOrEmpty(busyText) ? "Reading..." : busyText);
        }

        private void OnSelect()
        {
            Dictionary<string, string> settings = DarSettings.Snapshot();
            log.Section("select");
            Submit("select", app =>
            {
                List<ElementId> ids = DarRevit.PickElements(app);
                if (ids == null) return null;
                int skipped;
                List<DarRow> read = DarRevit.ReadRows(app.ActiveUIDocument.Document, ids, settings, log, out skipped);
                rowsDoc = app.ActiveUIDocument.Document;
                return Tuple.Create(read, skipped);
            }, (value, error) =>
            {
                if (error != null)
                {
                    Fail("Selection failed", error);
                    return;
                }
                if (value == null)
                {
                    SetStatus("Selection cancelled - nothing changed");
                    return;
                }
                var answer = (Tuple<List<DarRow>, int>)value;
                rows = answer.Item1;
                overrides.Clear();
                ClearResults();
                Recompute();
                SetStatus(rows.Count + " selected" + (answer.Item2 > 0 ? ", " + answer.Item2 + " skipped" : ""));
                Win.Activate();
            }, "Select ducts, duct accessories and air terminals in Revit, then Finish (Escape cancels)");
        }

        private void OnUseSelection()
        {
            Dictionary<string, string> settings = DarSettings.Snapshot();
            log.Section("use selection");
            Submit("use selection", app =>
            {
                int dropped, skipped;
                List<ElementId> ids = DarRevit.SelectedIds(app, out dropped);
                List<DarRow> read = DarRevit.ReadRows(app.ActiveUIDocument.Document, ids, settings, log, out skipped);
                rowsDoc = app.ActiveUIDocument.Document;
                return Tuple.Create(read, dropped + skipped);
            }, (value, error) =>
            {
                if (error != null)
                {
                    Fail("Could not read the selection", error);
                    return;
                }
                var answer = (Tuple<List<DarRow>, int>)value;
                rows = answer.Item1;
                overrides.Clear();
                ClearResults();
                Recompute();
                if (rows.Count == 0) SetStatus("Nothing in the Revit selection is a duct, duct accessory or air terminal", "Orange");
                else SetStatus(rows.Count + " taken from the Revit selection" + (answer.Item2 > 0 ? ", " + answer.Item2 + " other elements ignored" : ""));
            }, "Reading the selection...");
        }

        private void OnClear()
        {
            rows = new List<DarRow>();
            overrides.Clear();
            Recompute();
            SetStatus("Selection cleared");
        }

        // ---------------------------------------------------------- the table

        private void ClearResults()
        {
            foreach (DarRow row in rows) row.Result = null;
        }

        private void Recompute()
        {
            string shape = Shape();
            var texts = new Dictionary<string, string>();
            foreach (string dim in DarCore.Dims(shape)) texts[dim] = Ctl<TextBox>(NewBox[dim]).Text;
            typed = DarCore.ParseNewSizes(shape, texts, out inputErrors);
            var errorBox = Ctl<TextBlock>("InputError");
            if (inputErrors.Count > 0)
            {
                errorBox.Text = string.Join("   ", inputErrors.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => DarCore.DimNames[p.Key] + ": " + p.Value));
                errorBox.Visibility = Visibility.Visible;
            }
            else errorBox.Visibility = Visibility.Collapsed;

            DarFlags flags = DarFlags.From(DarSettings.Values);
            Dictionary<string, string> clashes = DarCore.AllClashes(DarSettings.Values, shape);
            clash = DarCore.JoinClashes(clashes);
            foreach (string kind in DarCore.FamilyKinds)
            {
                var warning = Ctl<TextBlock>(ParamWarning[kind]);
                warning.Text = DarCore.ParamClash(DarCore.SettingsNames(DarSettings.Values, kind), shape);
                warning.Visibility = clashes.ContainsKey(kind) ? Visibility.Visible : Visibility.Collapsed;
            }
            PaintSummaries();
            foreach (DarRow row in rows)
            {
                Dictionary<string, double> manual;
                row.Override = overrides.TryGetValue(row.Id, out manual) ? manual : null;
                string note;
                Dictionary<string, double> target;
                row.State = DarCore.RowPlan(row, shape, typed, flags, out note, out target);
                row.Note = note;
                row.Target = target;
            }

            var tally = new List<string>();
            foreach (Tuple<string, string> entry in new[]
                     {
                         Tuple.Create("ducts", DarCore.KindDuct), Tuple.Create("accessories", DarCore.KindAcc), Tuple.Create("terminals", DarCore.KindTerm),
                     })
            {
                int n = rows.Count(r => r.Kind == entry.Item2);
                if (n > 0) tally.Add(n + " " + entry.Item1);
            }
            Ctl<TextBlock>("CountText").Text = string.Join(", ", tally);
            string summary = DarCore.Summarise(shape, rows.Where(r => DarCore.CountsInSummary(r.State, r.Note)));
            if (rows.Count == 0) summary = "Nothing selected yet";
            else if (summary.Length == 0) summary = "Nothing selected can be resized as " + DarCore.ShapeWord(shape).ToLowerInvariant();
            Ctl<TextBlock>("CurrentText").Text = summary;
            RenderRows();
            UpdateResizeButton();
        }

        private int ChangeCount()
        {
            return rows.Count(r => DarCore.ChangeStates.Contains(r.State));
        }

        private void UpdateResizeButton()
        {
            int n = ChangeCount();
            Ctl<TextBlock>("ResizeLabel").Text = n > 0 ? "Resize (" + n + ")" : "Resize";
            Ctl<Button>("ResizeButton").IsEnabled = n > 0 && !busy && inputErrors.Count == 0 && string.IsNullOrEmpty(clash);
        }

        /// <summary>The Size from cell's text and the kind its colour keys on.</summary>
        private static Tuple<string, string> SourceOf(DarRow row, string shape)
        {
            if (!DarCore.IsFamilyKind(row.Kind)) return Tuple.Create("duct", "duct");
            var places = new HashSet<string>();
            var via = new List<string>();
            foreach (string dim in DarCore.Dims(shape))
            {
                DarSource source;
                if (row.Sources.TryGetValue(dim, out source)) places.Add(source.Where);
                DarDriver driver;
                if (row.Drivers.TryGetValue(dim, out driver) && !via.Contains(driver.Name)) via.Add(driver.Name);
            }
            if (places.Count == 0) return Tuple.Create("-", "");
            string kind = places.Count > 1 ? "mixed" : places.First();
            string text = via.Count > 0 ? kind + " via " + string.Join(", ", via) : kind;
            return Tuple.Create(text, kind);
        }

        private string[] RowValues(int rid, DarRow row, string shape)
        {
            string newText = row.Target != null ? DarCore.FmtSize(shape, row.Target) : "-";
            string familyType = (string.IsNullOrEmpty(row.Family) ? "-" : row.Family) + " : " + (string.IsNullOrEmpty(row.Type) ? "-" : row.Type);
            Tuple<string, string> source = SourceOf(row, shape);
            string tip = "Element " + row.Id + "\n" + familyType + "\n" + DarCore.FmtSize(shape, row.Current) + " -> " + newText + "\n" + row.Note
                         + "\n\nDouble-click New to set a size by hand, anywhere else to show it in Revit.";
            var values = new Dictionary<string, string>
            {
                { "id", row.Id.ToString() }, { "cat", row.Category ?? "" }, { "ft", familyType }, { "src", source.Item1 },
                { "cur", DarCore.FmtSize(shape, row.Current) }, { "new", newText }, { "note", row.Note ?? "" }, { "state", row.State ?? "idle" },
                { "manual", row.Override != null ? "1" : "" }, { "srckind", source.Item2 }, { "tip", tip }, { "rid", rid.ToString() },
            };
            return TableFields.Select(f => values[f]).ToArray();
        }

        /// <summary>
        /// Rebuild the table for a new set of rows, or update it in place when only what is shown has changed - a write per
        /// changed cell, so nothing under the cursor jumps and the column widths stay put.
        /// </summary>
        private void RenderRows()
        {
            Ctl("EmptyHint").Visibility = rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            string shape = Shape();
            if (tableRows.Count != rows.Count)
            {
                table.Rows.Clear();
                table.BeginLoadData();
                try
                {
                    for (int rid = 0; rid < rows.Count; rid++) table.Rows.Add(RowValues(rid, rows[rid], shape).Cast<object>().ToArray());
                }
                finally
                {
                    table.EndLoadData();
                }
                tableRows = table.Rows.Cast<DataRow>().ToList();
                return;
            }
            for (int rid = 0; rid < rows.Count; rid++)
            {
                DataRow dataRow = tableRows[rid];
                string[] values = RowValues(rid, rows[rid], shape);
                for (int i = 0; i < TableFields.Length; i++)
                    if (Convert.ToString(dataRow[TableFields[i]]) != values[i]) dataRow[TableFields[i]] = values[i];
            }
        }

        /// <summary>The DataGridCell a click landed in, walking up the tree.</summary>
        private static DataGridCell CellUnder(object source)
        {
            DependencyObject node = source as DependencyObject;
            for (int i = 0; i < 40 && node != null; i++)
            {
                var cell = node as DataGridCell;
                if (cell != null) return cell;
                try
                {
                    if (node is Visual || node is Visual3D) node = VisualTreeHelper.GetParent(node);
                    else if (node is FrameworkContentElement) node = ((FrameworkContentElement)node).Parent;
                    else node = null;
                }
                catch (Exception)
                {
                    return null;
                }
            }
            return null;
        }

        private int RowIndexOf(object item)
        {
            try
            {
                var view = item as DataRowView;
                if (view == null) return -1;
                int rid = int.Parse(Convert.ToString(view["rid"]));
                return rid >= 0 && rid < rows.Count ? rid : -1;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private bool CanSetByHand(DarRow row)
        {
            return DarCore.CanOverride(row, Shape(), DarFlags.From(DarSettings.Values));
        }

        private void OnTableDouble(MouseButtonEventArgs args)
        {
            DataGridCell cell = CellUnder(args.OriginalSource);
            if (cell == null) return;
            int rid = RowIndexOf(cell.DataContext);
            if (rid < 0) return;
            DarRow row = rows[rid];
            if (cell.Column != null && cell.Column.SortMemberPath == NewColumn)
            {
                if (!CanSetByHand(row))
                {
                    SetStatus("That row cannot be resized: " + row.Note, "Orange");
                    return;
                }
                grid.CurrentCell = new DataGridCellInfo(cell.DataContext, cell.Column);
                editArmed = true;
                grid.BeginEdit();
                args.Handled = true;
                return;
            }
            long id = row.Id;
            Submit("show", app =>
            {
                DarRevit.ShowElement(app, id);
                return null;
            }, (value, error) =>
            {
                if (error != null) Fail("Could not show the element", error);
            }, "Showing it in Revit...");
        }

        private void OnTableKey(KeyEventArgs args)
        {
            if (args.Key != Key.F2) return;
            DataGridColumn column = grid.CurrentCell.Column;
            if (column == null || column.SortMemberPath != NewColumn) return;
            editArmed = true;
        }

        /// <summary>Only a double-click or F2 on the New cell edits - a stray key in a selected row must not start typing a size.</summary>
        private void OnBeginningEdit(DataGridBeginningEditEventArgs args)
        {
            bool armed = editArmed;
            editArmed = false;
            if (!armed || args.Column == null || args.Column.SortMemberPath != NewColumn)
            {
                args.Cancel = true;
                return;
            }
            int rid = RowIndexOf(args.Row.Item);
            if (rid < 0 || !CanSetByHand(rows[rid])) args.Cancel = true;
        }

        /// <summary>
        /// Read what was typed and hand it on - but touch nothing in the table here. The grid is mid-edit, and changing its
        /// rows now throws; the change is queued until the edit has finished.
        /// </summary>
        private void OnCellEditEnding(DataGridCellEditEndingEventArgs args)
        {
            editArmed = false;
            if (args.EditAction != DataGridEditAction.Commit) return;
            int rid = RowIndexOf(args.Row.Item);
            var editor = args.EditingElement as TextBox;
            if (rid < 0 || editor == null) return;
            string text = editor.Text;
            Win.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Guard("set by hand", () =>
            {
                try
                {
                    grid.CommitEdit(DataGridEditingUnit.Row, true);
                }
                catch (Exception)
                {
                }
                SetByHand(rid, text);
            })));
        }

        private void SetByHand(int rid, string text)
        {
            if (rid < 0 || rid >= rows.Count) return;
            DarRow row = rows[rid];
            string shape = Shape();
            string error;
            Dictionary<string, double> sizes = DarCore.ParseOverride(shape, text, out error);
            string typedText = (text ?? "").Trim();
            if (error != null) SetStatus("'" + typedText + "' is not a size - " + error, "Red");
            else if (sizes == null)
            {
                overrides.Remove(row.Id);
                SetStatus("Element " + row.Id + " back on the typed size");
            }
            else
            {
                overrides[row.Id] = sizes;
                SetStatus("Element " + row.Id + " set by hand to " + DarCore.FmtSize(shape, sizes));
            }
            log.Add("by hand: " + row.Id + " '" + typedText + "' -> " + (error ?? DarCore.SizesText(sizes)));
            row.Result = null;
            Recompute();
        }

        // ---------------------------------------------------------- resize

        private void OnResize()
        {
            if (inputErrors.Count > 0 || clash.Length > 0 || ChangeCount() == 0) return;
            List<DarRow> snapshot = rows.ToList();
            string shape = Shape();
            var sizes = new Dictionary<string, double>(typed);
            Dictionary<string, string> settings = DarSettings.Snapshot();
            int count = ChangeCount();
            Submit("resize", app =>
            {
                DarResizeResult result;
                ModelGuard.RequireSame(rowsDoc, app.ActiveUIDocument.Document);
                using (new DialogGuard(app, log.Add))
                {
                    result = DarRevit.ApplyResize(app, snapshot, shape, sizes, settings, log);
                }
                int skipped;
                List<DarRow> fresh = DarRevit.ReadRows(app.ActiveUIDocument.Document, snapshot.Select(r => RevitCompat.Id(r.Id)), settings, log, out skipped);
                return Tuple.Create(result, fresh);
            }, (value, error) =>
            {
                if (error != null)
                {
                    Fail("Resize failed", error);
                    return;
                }
                var answer = (Tuple<DarResizeResult, List<DarRow>>)value;
                DarResizeResult result = answer.Item1;
                if (!string.IsNullOrEmpty(result.Stopped))
                {
                    SetStatus(result.Stopped, "Red");
                    return;
                }
                var changed = new HashSet<long>(result.Changed);
                foreach (DarRow row in answer.Item2)
                {
                    string reason;
                    if (changed.Contains(row.Id))
                    {
                        row.Result = Tuple.Create("green", "resized");
                        // a hand-set size has done its job once it is there
                        overrides.Remove(row.Id);
                    }
                    else if (result.Refused.TryGetValue(row.Id, out reason)) row.Result = Tuple.Create("red", reason);
                }
                rows = answer.Item2;
                Recompute();
                log.Write();
                if (result.Refused.Count > 0)
                    SetStatus("Resized " + changed.Count + " of " + result.Asked + " - " + result.Refused.Count + " refused, see the red rows", "Orange");
                else SetStatus("Resized " + changed.Count + " of " + result.Asked, "Green");
            }, "Resizing " + count + " elements...");
        }
    }
}
