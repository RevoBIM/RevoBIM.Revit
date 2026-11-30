using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.SchematicMarriage;

using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.SchematicMarriage
{
    /// <summary>What both windows share (port of State in sm_ui.py): the model's records, settings, the runner, the highlights.</summary>
    public sealed class SmState
    {
        public readonly UIApplication UiApp;
        public readonly Document Doc;
        public readonly Dictionary<string, string> Settings;
        public List<Marriage> Marriages = new List<Marriage>();
        public List<Template> Templates = new List<Template>();
        public SmMainWindow Main;
        public SmTemplatesWindow TplWin;
        public readonly List<string> Log = new List<string>();
        /// <summary>Magenta highlight registry, see SmRevit.Highlight.</summary>
        public readonly Dictionary<string, SmRevit.HighlightRecord> Hl = new Dictionary<string, SmRevit.HighlightRecord>();
        /// <summary>Template editor categories, read once per session.</summary>
        public List<SmRevit.CategoryEntry> CatCache;
        public readonly SmRunner Runner;

        public SmState(UIApplication uiapp)
        {
            UiApp = uiapp;
            Doc = uiapp.ActiveUIDocument.Document;
            Settings = SmSettings.Load();
            Runner = new SmRunner
            {
                OnBusy = on =>
                {
                    foreach (SmWindowBase w in Windows())
                    {
                        try
                        {
                            w.SetBusy(on);      // body deaf, shrink-to-taskbar stays live
                        }
                        catch (Exception)
                        {
                        }
                    }
                },
                OnStatus = Status,
                OnDebug = Debug,
            };
        }

        public string Setting(string key)
        {
            string v;
            if (Settings.TryGetValue(key, out v)) return v ?? "";
            return SmSettings.Defaults.TryGetValue(key, out v) ? v : "";
        }

        public List<SmWindowBase> Windows()
        {
            var list = new List<SmWindowBase>();
            if (Main != null) list.Add(Main);
            if (TplWin != null) list.Add(TplWin);
            return list;
        }

        public Dictionary<string, Template> TemplatesById()
        {
            var d = new Dictionary<string, Template>();
            foreach (Template t in Templates) d[t.Id] = t;
            return d;
        }

        public string TemplateName(string tid)
        {
            foreach (Template t in Templates)
                if (t.Id == tid) return t.Name;
            return "";
        }

        public void Recount()
        {
            SmStore.ApplyUsage(Templates, Marriages);
        }

        public void Status(string text, string kind = "")
        {
            if (Main != null) Main.SetStatus(text, kind);
        }

        public bool DebugOn
        {
            get { return Setting("debug") == "1"; }
        }

        public void Debug(string text)
        {
            Log.Add("[" + SmStore.NowText() + "] " + text);
            if (DebugOn) FlushDebug();
        }

        public void FlushDebug()
        {
            if (Log.Count == 0) return;
            SmSettings.Append(Log);
            Log.Clear();
        }

        public void SaveSettings()
        {
            SmSettings.Save(Settings);
        }

        public void CycleTheme()
        {
            Settings["theme"] = SmStore.NextTheme(Setting("theme"));
            SaveSettings();
            ApplyThemeEverywhere();
        }

        public void ApplyThemeEverywhere()
        {
            foreach (SmWindowBase w in Windows())
            {
                try
                {
                    w.ApplyTheme();
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>Marriages or templates changed: recount and repaint both windows.</summary>
        public void DataChanged()
        {
            Recount();
            if (Main != null) Main.Refresh();
            if (TplWin != null) TplWin.RefreshList();
        }
    }

    /// <summary>
    /// The Schematic Marriage main window (port of MainWindow in sm_ui.py). Modeless: Revit stays usable while it is
    /// open. Pick a source and a target, add the marriage, assign Parameter Push Templates (staged until Apply Changes),
    /// then Update Data pushes the values.
    /// </summary>
    public sealed class SmMainWindow : SmWindowBase
    {
        private static readonly object[][] Columns =
        {
            // key, header, star, min, side brush
            new object[] { "no", "#", 0.35, 40.0, null },
            new object[] { "src_cat", "Source category", 1.0, 110.0, "BlueBrush" },
            new object[] { "src", "Source family : type", 1.7, 170.0, "BlueBrush" },
            new object[] { "src_id", "Source ID", 0.6, 80.0, "BlueBrush" },
            new object[] { "tgt_cat", "Target category", 1.0, 110.0, "OrangeBrush" },
            new object[] { "tgt", "Target family : type", 1.7, 170.0, "OrangeBrush" },
            new object[] { "tgt_id", "Target ID", 0.6, 80.0, "OrangeBrush" },
            new object[] { "template", "Parameter Push Template", 1.4, 180.0, null },
            new object[] { "status", "Last update", 1.1, 140.0, null },
        };

        /// <summary>The open window, so running the command again brings it back.</summary>
        public static SmMainWindow Current;
        private static bool hooked;

        private readonly DataGrid grid;
        private SmRevit.ElementDesc src, tgt;
        private List<Marriage> viewRows = new List<Marriage>();
        private string sortKey;
        private bool sortDesc;
        private readonly Dictionary<string, string> colFilters = new Dictionary<string, string>();
        private readonly Dictionary<string, TextBox> filterBoxes = new Dictionary<string, TextBox>();
        private readonly Dictionary<string, string> lastTplForPair = new Dictionary<string, string>();
        private List<string> newTplIds = new List<string> { "" };
        private bool suspend;
        private HashSet<long> watchIds = new HashSet<long>();
        private readonly UndoStack<Dictionary<string, string>> undo = new UndoStack<Dictionary<string, string>>(SmStore.SnapshotEquals);
        private readonly Debounce searchLater;
        private readonly Debounce reloadLater;
        private readonly FuncConverter textConv, brushConv, bgConv, tipConv, borderConv;
        private bool closeOk;
        public bool IsClosed;

        public SmMainWindow(SmState state) : base(state, "SchematicMarriage.xaml")
        {
            grid = N<DataGrid>("GridMarriages");
            textConv = new FuncConverter((row, key) => CellText(row as Marriage, key));
            brushConv = new FuncConverter((row, key) => CellBrush(row as Marriage, key));
            bgConv = new FuncConverter((row, key) => TemplateBg(row as Marriage));
            tipConv = new FuncConverter((row, key) => CellTip(row as Marriage, key));
            borderConv = new FuncConverter((row, key) => TemplateBorder(row as Marriage));
            BuildColumns();
            searchLater = new Debounce(220, Refilter, Error);
            reloadLater = new Debounce(1200, ReloadFromModel, Error);
            Wire();
            try
            {
                Win.Width = SmSettings.Number(state.Settings, "main_w", 1220);
                Win.Height = SmSettings.Number(state.Settings, "main_h", 780);
            }
            catch (Exception)
            {
            }
            N<CheckBox>("ChkDebug").IsChecked = state.DebugOn;
            // Three slow clicks on the logo open the RevoBIM Arcade.
            EggHook.Attach(Win, () => Mode, N<UIElement>("HeaderIcon"));
        }

        // ---- building

        private void BuildColumns()
        {
            foreach (object[] c in Columns)
            {
                string key = (string)c[0];
                TextBox box;
                StackPanel header = SmUi.HeaderWithFilter((string)c[1], (string)c[4], OnFilterChanged, key != "no", out box);
                if (box != null) filterBoxes[key] = box;
                DataGridTemplateColumn col;
                if (key == "template")
                    col = SmUi.ButtonColumn(header, key, textConv, OnTemplateCell, (double)c[2], (double)c[3], brushConv, bgConv, borderConv);
                else
                    col = SmUi.TextColumn(header, key, textConv, (double)c[2], (double)c[3], brushConv, key == "src" || key == "tgt", tipConv);
                grid.Columns.Add(col);
            }
        }

        private void Wire()
        {
            N<Button>("BtnPickSrc").Click += (s, a) => Pick("src");
            N<Button>("BtnPickTgt").Click += (s, a) => Pick("tgt");
            N<Button>("BtnClearSrc").Click += (s, a) => SetPick("src", null);
            N<Button>("BtnClearTgt").Click += (s, a) => SetPick("tgt", null);
            N<Button>("BtnAdd").Click += (s, a) => AddMarriage();
            N<Button>("BtnRemove").Click += (s, a) => RemoveSelected();
            N<Button>("BtnSetTpl").Click += (s, a) => SetTemplateForSelected();
            N<Button>("BtnUndo").Click += (s, a) => DoUndo();
            N<Button>("BtnRedo").Click += (s, a) => DoRedo();
            N<Button>("BtnApply").Click += (s, a) => ApplyChanges(null);
            Win.PreviewKeyDown += OnPreviewKey;
            N<Button>("BtnHighlight").Click += (s, a) => HighlightSelected();
            N<Button>("BtnClearHl").Click += (s, a) => ReleaseHighlight(null, true);
            N<Button>("BtnIsolate").Click += (s, a) => IsolateSelected();
            N<Button>("BtnUpdate").Click += (s, a) => UpdateData();
            N<Button>("BtnTemplates").Click += (s, a) => OpenTemplates(null);
            N<TextBox>("TxtSearch").TextChanged += (s, a) => searchLater.Poke();
            N<CheckBox>("ChkDebug").Click += (s, a) => OnDebug();
            N<ComboBox>("CmbNewTpl").SelectionChanged += (s, a) => OnNewTpl();
            grid.Sorting += OnSorting;
            grid.SelectionChanged += (s, a) => SelectionChanged();
            grid.MouseDoubleClick += OnDoubleClick;
            grid.MouseRightButtonUp += OnRightClick;
            Win.Closing += OnClosing;
            Win.Closed += OnClosed;
        }

        private void Error(string text)
        {
            State.Debug(text);
            SetStatus("Something went wrong - tick Debug and send the report.", "bad");
        }

        public void Show()
        {
            Win.Show();
        }

        public bool SameDocument(Document doc)
        {
            try
            {
                return State.Doc.Equals(doc);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void BringBack()
        {
            try
            {
                if (Drawer.Parked) Drawer.Expand();
                Win.Activate();
            }
            catch (Exception)
            {
            }
        }

        // ---- cells

        private string CellText(Marriage row, string key)
        {
            if (row == null) return "";
            if (key == "no") return row.No.ToString(CultureInfo.InvariantCulture);
            if (key == "template")
            {
                if (string.IsNullOrEmpty(row.TemplateId))
                    return "+ Assign template" + (row.Pending() ? "   • cleared, not applied" : "");
                string name = State.TemplateName(row.TemplateId);
                if (string.IsNullOrEmpty(name)) name = "(template deleted)";
                return row.Pending() ? name + "   • not applied" : name;
            }
            if (key == "src" && !string.IsNullOrEmpty(row.SrcView)) return row.SrcLabel + "   [" + row.SrcView + "]";
            if (key == "tgt" && !string.IsNullOrEmpty(row.TgtView)) return row.TgtLabel + "   [" + row.TgtView + "]";
            return row.Value(key);
        }

        /// <summary>The full description shown under a cell that is cut short.</summary>
        private object CellTip(Marriage row, string key)
        {
            if (row == null) return null;
            if (key.StartsWith("src", StringComparison.Ordinal) || key.StartsWith("tgt", StringComparison.Ordinal))
            {
                bool isSrc = key.StartsWith("src", StringComparison.Ordinal);
                var lines = new List<string>
                {
                    (isSrc ? "Source" : "Target") + ": " + (isSrc ? row.SrcLabel : row.TgtLabel),
                    "Category: " + (isSrc ? row.SrcCatName : row.TgtCatName),
                };
                string eid = isSrc ? row.SrcEid : row.TgtEid;
                string view = isSrc ? row.SrcView : row.TgtView;
                if (!string.IsNullOrEmpty(eid)) lines.Add("Element ID: " + eid);
                if (!string.IsNullOrEmpty(view)) lines.Add("Drawn in view: " + view);
                if (isSrc ? row.SrcMissing : row.TgtMissing) lines.Add("This element is no longer in the model.");
                return SmUi.TipBlock(string.Join("\n", lines));
            }
            if (key == "status" && !string.IsNullOrEmpty(row.Status)) return SmUi.TipBlock("Last update: " + row.Status);
            return SmUi.TipBlock(CellText(row, key));
        }

        /// <summary>An assigned template reads as a raised blue button; unassigned stays plain; a staged change is orange.</summary>
        private object TemplateBg(Marriage row)
        {
            if (row == null) return null;
            if (row.Pending()) return Res("OrangeSoftBrush");
            if (!string.IsNullOrEmpty(row.TemplateId) && !string.IsNullOrEmpty(State.TemplateName(row.TemplateId))) return Res("BlueSoftBrush");
            return Res("FieldBrush");
        }

        private object TemplateBorder(Marriage row)
        {
            if (row == null) return null;
            if (row.Pending()) return Res("OrangeBrush");
            if (!string.IsNullOrEmpty(row.TemplateId) && !string.IsNullOrEmpty(State.TemplateName(row.TemplateId))) return Res("BlueBrush");
            if (!string.IsNullOrEmpty(row.TemplateId)) return Res("RedBrush");
            return Res("EdgeBrush");
        }

        private object CellBrush(Marriage row, string key)
        {
            if (row == null) return Res("TextBrush");
            if (key.StartsWith("src", StringComparison.Ordinal) && row.SrcMissing) return Res("RedBrush");
            if (key.StartsWith("tgt", StringComparison.Ordinal) && row.TgtMissing) return Res("RedBrush");
            if (key == "template")
            {
                if (row.Pending()) return Res("OrangeBrush");
                if (string.IsNullOrEmpty(row.TemplateId)) return Res("MutedBrush");
                if (string.IsNullOrEmpty(State.TemplateName(row.TemplateId))) return Res("RedBrush");
                return Res("BlueBrush");
            }
            if (key == "status")
            {
                switch (row.StatusKind)
                {
                    case "bad": return Res("RedBrush");
                    case "warn": return Res("OrangeBrush");
                    case "ok": return Res("GreenBrush");
                    default: return Res("MutedBrush");
                }
            }
            if (key == "no") return Res("MutedBrush");
            return Res("TextBrush");     // never Unset: that falls to WPF's default, not the theme
        }

        // ---- status

        public void Progress(int done, int total)
        {
            var band = N<Grid>("ProgressBand");
            if (total <= 0)
            {
                band.Visibility = Visibility.Collapsed;
                return;
            }
            band.Visibility = Visibility.Visible;
            double frac = Math.Max(0.0, Math.Min(1.0, (double)done / total));
            N<ColumnDefinition>("ColFill").Width = new GridLength(frac, GridUnitType.Star);
            N<ColumnDefinition>("ColRest").Width = new GridLength(1.0 - frac, GridUnitType.Star);
            N<TextBlock>("TxtProgress").Text = (int)Math.Round(frac * 100, MidpointRounding.AwayFromZero) + "%  -  " + (total - done) + " of " + total + " left";
            SmUi.DoEvents();
        }

        // ---- refresh / filter / sort

        public void Refresh()
        {
            for (int i = 0; i < State.Marriages.Count; i++) State.Marriages[i].No = i + 1;
            RebuildWatch();
            Refilter();
            UpdateButtons();
            FillNewTemplateCombo();
        }

        private string RowValues(Marriage m)
        {
            var vals = new List<string>();
            foreach (string k in new[] { "src_cat", "src", "src_id", "tgt_cat", "tgt", "tgt_id", "status" }) vals.Add(m.Value(k));
            vals.Add(State.TemplateName(m.TemplateId));
            vals.Add(m.SrcView);
            vals.Add(m.TgtView);
            return string.Join(" ", vals);
        }

        private bool Passes(Marriage m, string search)
        {
            foreach (KeyValuePair<string, string> f in colFilters)
            {
                if (string.IsNullOrEmpty(f.Value)) continue;
                string value = f.Key == "template" ? State.TemplateName(m.TemplateId) : CellText(m, f.Key);
                if (!SmStore.MatchesKeywords(value, f.Value)) return false;
            }
            if (!string.IsNullOrEmpty(search) && !SmStore.MatchesKeywords(RowValues(m), search)) return false;
            return true;
        }

        public void Refilter()
        {
            string search = N<TextBox>("TxtSearch").Text ?? "";
            List<Marriage> rows = State.Marriages.Where(m => Passes(m, search)).ToList();
            if (!string.IsNullOrEmpty(sortKey))
            {
                string key = sortKey;
                Func<Marriage, string> by;
                if (key == "no") by = null;
                else if (key == "template") by = m => State.TemplateName(m.TemplateId);
                else by = m => m.Value(key);
                if (by == null) rows = sortDesc ? rows.OrderByDescending(m => m.No).ToList() : rows.OrderBy(m => m.No).ToList();
                else rows = sortDesc ? rows.OrderByDescending(by, SmStore.Natural).ToList() : rows.OrderBy(by, SmStore.Natural).ToList();
            }
            viewRows = rows;
            grid.ItemsSource = new List<object>(rows);
            int total = State.Marriages.Count;
            int assigned = State.Marriages.Count(m => !string.IsNullOrEmpty(m.TemplateId));
            string text = total + " in this model" + SmUi.Dot + assigned + " with a template";
            if (rows.Count != total) text += SmUi.Dot + "showing " + rows.Count;
            N<TextBlock>("TxtCount").Text = text;
            SelectionChanged();
        }

        private void OnFilterChanged(object sender, TextChangedEventArgs args)
        {
            foreach (KeyValuePair<string, TextBox> f in filterBoxes) colFilters[f.Key] = f.Value.Text ?? "";
            searchLater.Poke();
        }

        private void OnSorting(object sender, DataGridSortingEventArgs args)
        {
            args.Handled = true;
            string key = args.Column.SortMemberPath ?? "";
            if (sortKey == key) sortDesc = !sortDesc;
            else
            {
                sortKey = key;
                sortDesc = false;
            }
            foreach (DataGridColumn c in grid.Columns) c.SortDirection = null;
            args.Column.SortDirection = SmUi.SortDirection(sortDesc);
            Refilter();
        }

        public List<Marriage> SelectedRows()
        {
            return grid.SelectedItems.OfType<Marriage>().ToList();
        }

        private void SelectionChanged()
        {
            List<Marriage> rows = SelectedRows();
            bool any = rows.Count > 0;
            N<Button>("BtnRemove").IsEnabled = any;
            N<Button>("BtnHighlight").IsEnabled = any;
            N<Button>("BtnIsolate").IsEnabled = any;
            N<TextBlock>("TxtRemove").Text = any ? "Remove Selected (" + rows.Count + ")" : "Remove Selected";
            N<Button>("BtnSetTpl").IsEnabled = any;
            N<TextBlock>("TxtSetTpl").Text = any ? "Set Template (" + rows.Count + ")" : "Set Template";
            if (rows.Count > 1 && !State.Runner.Busy)
                SetStatus(rows.Count + " selected - choosing a template on any selected row sets all " + rows.Count + ".", "");
        }

        private void UpdateButtons()
        {
            int pending = SmStore.PendingMarriages(State.Marriages).Count;
            N<Button>("BtnApply").IsEnabled = pending > 0;
            N<TextBlock>("TxtApply").Text = pending > 0 ? "Apply Changes (" + pending + ")" : "Apply Changes";
            UpdateUndoButtons();
            int assigned = State.Marriages.Count(m => !string.IsNullOrEmpty(m.TemplateId));
            N<Button>("BtnUpdate").IsEnabled = assigned > 0;
            N<TextBlock>("TxtUpdate").Text = assigned > 0 ? "Update Data (" + assigned + ")" : "Update Data";
            N<Button>("BtnAdd").IsEnabled = src != null && tgt != null;
        }

        protected override void AfterTheme()
        {
            try
            {
                grid.Items.Refresh();
            }
            catch (Exception)
            {
            }
        }

        // ---- picking

        private bool DocOk(UIApplication uiapp)
        {
            try
            {
                return uiapp.ActiveUIDocument.Document.Equals(State.Doc);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private sealed class PickResult
        {
            public SmRevit.ElementDesc Desc;
            public string How, Problem, ViewName;
            public int Painted;
        }

        private void Pick(string which)
        {
            string label = which == "src" ? "SOURCE element" : "TARGET element (or detail item)";
            string prompt = "Schematic Marriage: click the " + label + ". Esc cancels.";
            string docTitle = State.Doc.Title;
            Func<UIApplication, object> work = uiapp =>
            {
                if (!DocOk(uiapp)) throw new InvalidOperationException("Switch back to " + docTitle + " to pick.");
                UIDocument uidoc = uiapp.ActiveUIDocument;
                string how;
                Element e = SmRevit.PickElement(uidoc, prompt, out how);
                Document doc = uidoc.Document;
                SmRevit.Release(doc, State.Hl, which);
                string problem;
                int painted = SmRevit.Highlight(doc, uidoc.ActiveView, new[] { e }, State.Hl, which, out problem);
                return new PickResult { Desc = SmRevit.Describe(doc, e), How = how, Painted = painted, Problem = problem, ViewName = SmRevit.ElemName(uidoc.ActiveView) };
            };
            Action<object, string> done = (result, error) =>
            {
                try
                {
                    Win.Activate();
                }
                catch (Exception)
                {
                }
                if (error == SmRunner.Cancelled)
                {
                    SetStatus("Pick cancelled.", "");
                    return;
                }
                if (error != null)
                {
                    SetStatus(SmRunner.Headline(error), "bad");
                    return;
                }
                var r = (PickResult)result;
                r.Desc.How = r.How;
                SetPick(which, r.Desc);
                UpdateHlButton();
                string text = (which == "src" ? "Source" : "Target") + " set" + (r.How == "selection" ? " from the selection in Revit" : "");
                if (r.Painted > 0)
                    SetStatus(text + " - shown magenta in \"" + r.ViewName + "\" until the pick is cleared or added.", "ok");
                else
                    SetStatus(text + " - could not highlight it in this view (" + (string.IsNullOrEmpty(r.Problem) ? "not drawn here" : r.Problem) + ").", "warn");
            };
            SetStatus("Pick the " + label.ToLowerInvariant() + " in Revit (Esc cancels)...", "warn");
            State.Runner.Submit("pick " + which, work, done);
        }

        public void SetPick(string which, SmRevit.ElementDesc d)
        {
            string prefix, clear;
            string[] empty;
            if (which == "src")
            {
                src = d;
                prefix = "TxtSrc";
                clear = "BtnClearSrc";
                empty = new[] { "Nothing picked", "Pick the element whose values you want to push", "model element - values are read from here" };
            }
            else
            {
                tgt = d;
                prefix = "TxtTgt";
                clear = "BtnClearTgt";
                empty = new[] { "Nothing picked", "Pick the element that should receive the values", "model element or detail item - values are written here" };
            }
            if (d == null)
            {
                ReleaseHighlight(which, true);
                N<TextBlock>(prefix + "Cat").Text = empty[0];
                N<TextBlock>(prefix + "Name").Text = empty[1];
                N<TextBlock>(prefix + "Meta").Text = empty[2];
                N<Button>(clear).IsEnabled = false;
            }
            else
            {
                N<TextBlock>(prefix + "Cat").Text = d.CatName;
                N<TextBlock>(prefix + "Name").Text = d.Label;
                string meta = "ID " + d.Eid;
                if (!string.IsNullOrEmpty(d.View)) meta += SmUi.Dot + "view: " + d.View;
                if (d.How == "selection") meta += SmUi.Dot + "taken from the selection";
                N<TextBlock>(prefix + "Meta").Text = meta;
                N<Button>(clear).IsEnabled = true;
            }
            UpdateButtons();
            FillNewTemplateCombo();
        }

        private string PairKey()
        {
            if (src == null || tgt == null) return null;
            return src.CatId + "\u0001" + tgt.CatId;
        }

        private void FillNewTemplateCombo()
        {
            var cmb = N<ComboBox>("CmbNewTpl");
            suspend = true;
            try
            {
                cmb.Items.Clear();
                string pair = PairKey();
                newTplIds = new List<string> { "" };
                cmb.Items.Add("(No template yet)");
                if (pair == null)
                {
                    cmb.SelectedIndex = 0;
                    cmb.IsEnabled = false;
                    return;
                }
                List<Template> compat = State.Templates.Where(t => SmStore.IsCompatible(t, src.CatId, tgt.CatId)).OrderBy(t => t.Name, SmStore.Natural).ToList();
                foreach (Template t in compat)
                {
                    cmb.Items.Add(t.Name);
                    newTplIds.Add(t.Id);
                }
                cmb.IsEnabled = true;
                string want;
                if (!lastTplForPair.TryGetValue(pair, out want) && compat.Count == 1) want = compat[0].Id;
                int at = want != null ? newTplIds.IndexOf(want) : -1;
                cmb.SelectedIndex = at >= 0 ? at : 0;
            }
            finally
            {
                suspend = false;
            }
        }

        private void OnNewTpl()
        {
            if (suspend) return;
            string pair = PairKey();
            int idx = N<ComboBox>("CmbNewTpl").SelectedIndex;
            if (pair != null && idx >= 0 && idx < newTplIds.Count) lastTplForPair[pair] = newTplIds[idx];
        }

        // ---- marriages

        private void AddMarriage()
        {
            if (src == null || tgt == null) return;
            if (src.Uid == tgt.Uid)
            {
                SetStatus("Source and target are the same element - pick two different ones.", "bad");
                return;
            }
            Marriage clash = SmStore.PairExists(State.Marriages, src.Uid, tgt.Uid);
            if (clash != null)
            {
                SetStatus("Already married (row " + clash.No + ").", "warn");
                return;
            }
            var m = new Marriage
            {
                SrcUid = src.Uid, TgtUid = tgt.Uid,
                SrcCatId = src.CatId, SrcCatName = src.CatName,
                TgtCatId = tgt.CatId, TgtCatName = tgt.CatName,
            };
            int idx = N<ComboBox>("CmbNewTpl").SelectedIndex;
            if (idx > 0 && idx < newTplIds.Count) m.TemplateId = newTplIds[idx];
            int others = State.Marriages.Count(x => x.TgtUid == m.TgtUid);

            Func<UIApplication, object> work = uiapp =>
            {
                SmRevit.SaveReport rep = SmRevit.SaveRecords(State.Doc, "add marriage", creates: new List<ISmRecord> { m });
                if (rep.IsDone(m)) SmRevit.Resolve(State.Doc, new[] { m });
                return rep;
            };
            Action<object, string> done = (result, error) =>
            {
                if (error != null)
                {
                    SetStatus("Could not add the marriage - see debug.", "bad");
                    return;
                }
                var rep = (SmRevit.SaveReport)result;
                if (!rep.IsDone(m))
                {
                    SetStatus("Not added: " + rep.FirstReason, "bad");
                    return;
                }
                State.Marriages.Add(m);
                SetPick("src", null);
                SetPick("tgt", null);
                State.DataChanged();
                try
                {
                    grid.SelectedItem = m;
                    grid.ScrollIntoView(m);
                }
                catch (Exception)
                {
                }
                string note = others > 0 ? "  Note: that target already receives values from " + others + " other source(s)." : "";
                SetStatus("Marriage " + m.No + " added." + note, others > 0 ? "warn" : "ok");
            };
            State.Runner.Submit("add marriage", work, done);
        }

        private void RemoveSelected()
        {
            List<Marriage> rows = SelectedRows();
            if (rows.Count == 0) return;
            PromptResult r = SmPrompt.Show(this, "Remove marriages",
                "Remove " + rows.Count + " marriage(s) from this model's database?\n\n" +
                "The elements themselves are not changed, and values already pushed stay where they are.", ok: "Remove", danger: true);
            if (!r.Ok) return;
            Func<UIApplication, object> work = uiapp => SmRevit.SaveRecords(State.Doc, "remove marriages", deletes: rows.Cast<ISmRecord>().ToList());
            Action<object, string> done = (result, error) =>
            {
                if (error != null)
                {
                    SetStatus("Remove failed - see debug.", "bad");
                    return;
                }
                var rep = (SmRevit.SaveReport)result;
                var gone = new HashSet<ISmRecord>(rep.Done);
                State.Marriages = State.Marriages.Where(x => !gone.Contains(x)).ToList();
                State.DataChanged();
                if (rep.Failed.Count > 0)
                    SetStatus("Removed " + rep.Done.Count + "; " + rep.Failed.Count + " not removed (" + rep.FirstReason + ").", "bad");
                else
                    SetStatus("Removed " + rep.Done.Count + " marriage(s).", "ok");
            };
            State.Runner.Submit("remove marriages", work, done);
        }

        // ---- template cell

        private void OnTemplateCell(object sender, RoutedEventArgs args)
        {
            try
            {
                var btn = sender as FrameworkElement;
                var row = btn != null ? btn.DataContext as Marriage : null;
                if (row == null) return;
                // the cell is a button, so it would swallow Ctrl / Shift clicks - treat them as selection
                if (RevoChrome.CtrlDown())
                {
                    if (SelectedRows().Contains(row)) grid.SelectedItems.Remove(row);
                    else grid.SelectedItems.Add(row);
                    return;
                }
                if (RevoChrome.ShiftDown())
                {
                    List<Marriage> sel0 = SelectedRows();
                    Marriage anchor = sel0.Count > 0 ? sel0[0] : row;
                    int a = viewRows.IndexOf(anchor);
                    if (a < 0) a = 0;
                    int b = viewRows.IndexOf(row);
                    for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++)
                        if (i >= 0 && i < viewRows.Count && !grid.SelectedItems.Contains(viewRows[i])) grid.SelectedItems.Add(viewRows[i]);
                    return;
                }
                List<Marriage> sel = SelectedRows();
                List<Marriage> rows = sel.Contains(row) && sel.Count > 1 ? sel : new List<Marriage> { row };
                if (!sel.Contains(row)) grid.SelectedItem = row;
                TemplateMenu(rows, btn);
            }
            catch (Exception ex)
            {
                Error(ex.ToString());
            }
        }

        private void SetTemplateForSelected()
        {
            List<Marriage> rows = SelectedRows();
            if (rows.Count > 0) TemplateMenu(rows, N<Button>("BtnSetTpl"));
        }

        private void TemplateMenu(List<Marriage> rows, UIElement target)
        {
            ContextMenu menu = Menu();
            int pairs = rows.Select(m => m.SrcCatId + "\u0001" + m.TgtCatId).Distinct().Count();
            Marriage first = rows[0];
            if (pairs > 1)
            {
                MenuAdd(menu, "The selected marriages are for different categories.", enabled: false, brushKey: "OrangeBrush");
                MenuAdd(menu, "Select rows with the same source and target categories.", enabled: false);
                MenuAdd(menu, "(No template)  - clear", () => Assign(rows, ""));
            }
            else
            {
                string head = first.SrcCatName + "  >  " + first.TgtCatName;
                string full = rows.Count > 1 ? head + "   (" + rows.Count + " marriages)" : head;
                MenuAdd(menu, full, enabled: false, brushKey: "MutedBrush", bold: true);
                List<Template> compat = SmStore.CompatibleTemplates(State.Templates, rows);
                if (compat.Count == 0) MenuAdd(menu, "No templates for these categories yet.", enabled: false, brushKey: "OrangeBrush");
                foreach (Template t in compat)
                {
                    string mark = rows.All(m => m.TemplateId == t.Id) ? "✓  " : "     ";
                    string tid = t.Id;
                    MenuAdd(menu, mark + t.Name + "   (" + t.Mappings.Count + " pushes, used " + t.Used + ")", () => Assign(rows, tid), brushKey: "BlueBrush");
                }
                MenuAdd(menu, "     (No template)", () => Assign(rows, ""));
                MenuAdd(menu, "+   New template for " + head + "...", () => OpenTemplates(first), brushKey: "GreenBrush");
            }
            menu.PlacementTarget = target;
            menu.IsOpen = true;
        }

        /// <summary>Stage the change - nothing reaches the model until Apply Changes.</summary>
        private void Assign(List<Marriage> rows, string tid)
        {
            List<Marriage> changed = rows.Where(m => m.TemplateId != tid).ToList();
            if (changed.Count == 0) return;
            Dictionary<string, string> before = SmStore.TemplateSnapshot(changed);
            foreach (Marriage m in changed) m.TemplateId = tid;
            string name = State.TemplateName(tid);
            if (string.IsNullOrEmpty(name)) name = "no template";
            undo.Push("set " + (changed.Count > 1 ? changed.Count + " marriages" : "marriage " + changed[0].No) + " to \"" + name + "\"",
                      before, SmStore.TemplateSnapshot(changed));
            State.DataChanged();
            SetStatus(changed.Count + " marriage(s) set to \"" + name + "\" - not applied yet (Apply Changes, Ctrl+Z to undo).", "warn");
        }

        // ---- undo / redo / apply

        private void DoUndo()
        {
            string label;
            Dictionary<string, string> snap;
            if (!undo.Undo(out label, out snap))
            {
                SetStatus("Nothing to undo.", "");
                return;
            }
            SmStore.RestoreTemplates(State.Marriages, snap);
            State.DataChanged();
            SetStatus("Undone: " + label, "warn");
        }

        private void DoRedo()
        {
            string label;
            Dictionary<string, string> snap;
            if (!undo.Redo(out label, out snap))
            {
                SetStatus("Nothing to redo.", "");
                return;
            }
            SmStore.RestoreTemplates(State.Marriages, snap);
            State.DataChanged();
            SetStatus("Redone: " + label, "warn");
        }

        private void UpdateUndoButtons()
        {
            var bu = N<Button>("BtnUndo");
            var br = N<Button>("BtnRedo");
            bu.IsEnabled = undo.CanUndo;
            br.IsEnabled = undo.CanRedo;
            bu.ToolTip = undo.CanUndo ? "Undo (Ctrl+Z): " + undo.NextUndoLabel : "Nothing to undo";
            br.ToolTip = undo.CanRedo ? "Redo (Ctrl+Y): " + undo.NextRedoLabel : "Nothing to redo";
        }

        /// <summary>Ctrl+Z / Ctrl+Y undo template assignments - unless a text box has focus, where they belong to the text box.</summary>
        private void OnPreviewKey(object sender, KeyEventArgs args)
        {
            if (!RevoChrome.CtrlDown()) return;
            if (Keyboard.FocusedElement is TextBox) return;
            if (args.Key == Key.Z && RevoChrome.ShiftDown())
            {
                DoRedo();
                args.Handled = true;
            }
            else if (args.Key == Key.Z)
            {
                DoUndo();
                args.Handled = true;
            }
            else if (args.Key == Key.Y)
            {
                DoRedo();
                args.Handled = true;
            }
            else if (args.Key == Key.S)
            {
                ApplyChanges(null);
                args.Handled = true;
            }
        }

        /// <summary>Write every staged template change. then(ok) runs afterwards.</summary>
        public void ApplyChanges(Action<bool> then)
        {
            List<Marriage> pending = SmStore.PendingMarriages(State.Marriages);
            if (pending.Count == 0)
            {
                if (then != null) then(true);
                return;
            }
            Func<UIApplication, object> work = uiapp => SmRevit.SaveRecords(State.Doc, "apply template changes", updates: pending.Cast<ISmRecord>().ToList());
            Action<object, string> done = (result, error) =>
            {
                var rep = result as SmRevit.SaveReport;
                int failed = error != null ? pending.Count : rep.Failed.Count;
                string reason = error != null ? "error" : rep.FirstReason;
                State.DataChanged();
                if (failed > 0)
                {
                    SetStatus((pending.Count - failed) + " applied, " + failed + " not (" + reason + ") - they stay staged.", "bad");
                    if (error != null) DebugReport("Apply Changes FAILED", new List<string> { error });
                }
                else SetStatus(pending.Count + " template change(s) applied to the model.", "ok");
                if (then != null) then(failed == 0);
            };
            SetStatus("Applying " + pending.Count + " change(s)...", "warn");
            State.Runner.Submit("apply changes", work, done);
        }

        /// <summary>apply, skip or cancel when there are staged changes, else none.</summary>
        public string AskToApply(string action)
        {
            List<Marriage> pending = SmStore.PendingMarriages(State.Marriages);
            if (pending.Count == 0) return "none";
            string msg = pending.Count + " template change(s) have not been applied to the model yet.\n\nWould you like to apply them before " + action + "?";
            SmTemplatesWindow tw = State.TplWin;
            if (tw != null && tw.Dirty && tw.Edit != null)
                msg += "\n\nThe template \"" + tw.Edit.Name + "\" also has unsaved edits - " + action + " uses its last saved version.";
            PromptResult r = SmPrompt.Show(this, "Apply changes?", msg, ok: "Apply and continue", cancel: "Cancel", alt: "Continue without");
            if (r.Ok) return "apply";
            if (r.Alt) return "skip";
            return "cancel";
        }

        // ---- show in Revit

        private string ColumnKeyAtCurrent()
        {
            try
            {
                DataGridColumn col = grid.CurrentColumn;
                return col != null ? col.SortMemberPath ?? "" : "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        private void OnDoubleClick(object sender, MouseButtonEventArgs args)
        {
            var row = grid.SelectedItem as Marriage;
            if (row == null) return;
            string key = ColumnKeyAtCurrent();
            if (key == "template") return;
            ShowInRevit(row, key.StartsWith("tgt", StringComparison.Ordinal) ? "tgt" : "src");
        }

        private void ShowInRevit(Marriage row, string which)
        {
            string uid = which == "src" ? row.SrcUid : row.TgtUid;
            Func<UIApplication, object> work = uiapp =>
            {
                if (!DocOk(uiapp)) throw new InvalidOperationException("Switch back to the model this window belongs to.");
                return SmRevit.ShowElement(uiapp.ActiveUIDocument, uid);
            };
            Action<object, string> done = (result, error) =>
            {
                if (error != null) SetStatus(SmRunner.Headline(error), "bad");
                else if ((string)result == "missing") SetStatus("That element is no longer in the model.", "bad");
                else if ((string)result == "view") SetStatus("Opening the view the element is drawn in.", "ok");
                else SetStatus("Selected in Revit.", "ok");
            };
            State.Runner.Submit("show", work, done);
        }

        private void OnRightClick(object sender, MouseButtonEventArgs args)
        {
            var rowEl = SmUi.Ancestor<DataGridRow>(args.OriginalSource);
            if (rowEl == null) return;
            var row = rowEl.Item as Marriage;
            if (row == null) return;
            List<Marriage> sel = SelectedRows();
            if (!sel.Contains(row))
            {
                grid.SelectedItem = row;
                sel = new List<Marriage> { row };
            }
            ContextMenu menu = Menu();
            MenuAdd(menu, "Show source in Revit", () => ShowInRevit(row, "src"), brushKey: "BlueBrush");
            MenuAdd(menu, "Show target in Revit", () => ShowInRevit(row, "tgt"), brushKey: "OrangeBrush");
            MenuAdd(menu, "Highlight " + (sel.Count > 1 ? "these" : "this") + " in current view", HighlightSelected);
            MenuAdd(menu, "Isolate in Default 3D", IsolateSelected);
            MenuAdd(menu, "Parameter push template...", () => TemplateMenu(sel, grid));
            MenuAdd(menu, "Remove " + sel.Count + " marriage(s)", RemoveSelected, brushKey: "RedBrush");
            menu.PlacementTarget = grid;
            menu.IsOpen = true;
            args.Handled = true;
        }

        // ---- debug report

        /// <summary>With Debug ticked: a report after the run with a Copy button to send to Claude.</summary>
        public bool DebugReport(string title, List<string> lines)
        {
            if (!State.DebugOn) return false;
            string version = "?";
            try
            {
                version = State.UiApp.Application.VersionNumber + " (" + State.UiApp.Application.VersionBuild + ")";
            }
            catch (Exception)
            {
            }
            var head = new List<string>
            {
                "RevoBIM Schematic Marriage v" + SmStore.Version + " - " + title,
                SmSettings.BuildInfo(),
                "Revit " + version + "  -  model: " + State.Doc.Title + "  -  workshared: " + State.Doc.IsWorkshared + "  -  " + SmStore.NowText(),
                "marriages: " + State.Marriages.Count + "  -  templates: " + State.Templates.Count + "  -  with a template: " +
                State.Marriages.Count(m => !string.IsNullOrEmpty(m.TemplateId)) + "  -  highlights held: " + State.Hl.Count,
                "",
            };
            string text = string.Join("\n", head.Concat(lines));
            State.Debug(text);
            State.FlushDebug();
            SmPrompt.Show(this, "Debug report", "Press Copy and paste this to Claude. It is also saved to " + SmSettings.DebugPath(),
                          ok: "Close", showCancel: false, copyText: text);
            return true;
        }

        // ---- highlight / isolate

        private void UpdateHlButton()
        {
            int n = State.Hl.Count;
            N<Button>("BtnClearHl").IsEnabled = n > 0;
            N<TextBlock>("TxtClearHl").Text = n > 0 ? "Clear Highlights (" + n + ")" : "Clear Highlights";
        }

        /// <summary>Put back the graphics held by tag (src, tgt, view, or null for all).</summary>
        public void ReleaseHighlight(string tag, bool quiet)
        {
            if (!State.Hl.Values.Any(r => tag == null || r.Tags.Contains(tag))) return;
            Func<UIApplication, object> work = uiapp => SmRevit.Release(State.Doc, State.Hl, tag);
            Action<object, string> done = (result, error) =>
            {
                if (State.Main == null) return;
                UpdateHlButton();
                if (tag == null && error == null) SetStatus("Highlights cleared (" + (result ?? 0) + " element(s) put back).", "ok");
            };
            State.Runner.Submit("release highlight", work, done, quiet);
        }

        private sealed class HlResult
        {
            public int N, Total;
            public string Problem, ViewName;
        }

        private void HighlightSelected()
        {
            List<Marriage> rows = SelectedRows();
            if (rows.Count == 0) return;
            Func<UIApplication, object> work = uiapp =>
            {
                if (!DocOk(uiapp)) throw new InvalidOperationException("Switch back to " + State.Doc.Title + " first.");
                UIDocument uidoc = uiapp.ActiveUIDocument;
                Document doc = uidoc.Document;
                View view = uidoc.ActiveView;
                SmRevit.Release(doc, State.Hl, "view");
                List<Element> wanted = SmRevit.MarriageElements(doc, rows);
                List<Element> here = SmRevit.VisibleInView(doc, view, wanted);
                string problem;
                int n = SmRevit.Highlight(doc, view, here, State.Hl, "view", out problem);
                return new HlResult { N = n, Total = wanted.Count, Problem = problem, ViewName = SmRevit.ElemName(view) };
            };
            Action<object, string> done = (result, error) =>
            {
                UpdateHlButton();
                if (error != null)
                {
                    SetStatus(SmRunner.Headline(error), "bad");
                    DebugReport("Highlight in View FAILED", new List<string> { error });
                    return;
                }
                var r = (HlResult)result;
                if (r.N == 0)
                    SetStatus("None of the " + r.Total + " element(s) are in \"" + r.ViewName + "\"" + (string.IsNullOrEmpty(r.Problem) ? "" : " (" + r.Problem + ")") + ".", "warn");
                else if (r.N < r.Total)
                    SetStatus(r.N + " of " + r.Total + " element(s) highlighted magenta in \"" + r.ViewName + "\" - the other " + (r.Total - r.N) + " are not in this view.", "warn");
                else
                    SetStatus("All " + r.N + " element(s) highlighted magenta in \"" + r.ViewName + "\".", "ok");
            };
            SetStatus("Highlighting in the current view...", "warn");
            State.Runner.Submit("highlight", work, done);
        }

        private void IsolateSelected()
        {
            List<Marriage> rows = SelectedRows();
            if (rows.Count == 0) return;
            Func<UIApplication, object> work = uiapp =>
            {
                if (!DocOk(uiapp)) throw new InvalidOperationException("Switch back to " + State.Doc.Title + " first.");
                UIDocument uidoc = uiapp.ActiveUIDocument;
                return SmRevit.IsolateIn3D(uidoc, SmRevit.MarriageElements(uidoc.Document, rows));
            };
            Action<object, string> done = (result, error) =>
            {
                if (error != null)
                {
                    SetStatus("Isolate failed: " + SmRunner.Headline(error), "bad");
                    DebugReport("Isolate in Default 3D FAILED", new List<string> { error });
                    return;
                }
                var r = (SmRevit.IsolateResult)result;
                if (r.Count == 0)
                {
                    SetStatus("Nothing to isolate - the selected marriages have no model elements in this model.", "warn");
                    return;
                }
                string note = r.Skipped > 0 ? " (" + r.Skipped + " detail item(s) left out - they only exist in their own view)." : ".";
                SetStatus(r.Count + " element(s) isolated in \"" + r.ViewName + "\"" + note, "ok");
            };
            SetStatus("Opening the default 3D view...", "warn");
            State.Runner.Submit("isolate in 3D", work, done);
        }

        // ---- update data

        private void UpdateData()
        {
            string choice = AskToApply("running Update Data");
            if (choice == "cancel") return;
            if (choice == "apply")
            {
                ApplyChanges(ok =>
                {
                    if (ok) RunUpdate("none");
                });
                return;
            }
            RunUpdate(choice);
        }

        /// <summary>choice skip: run on what the model holds, leaving staged changes staged.</summary>
        private void RunUpdate(string choice)
        {
            var swapped = new Dictionary<string, string>();
            if (choice == "skip")
            {
                foreach (Marriage m in SmStore.PendingMarriages(State.Marriages))
                {
                    swapped[m.Id] = m.TemplateId;
                    m.TemplateId = m.AppliedTid;
                }
            }
            List<Marriage> todo = State.Marriages.Where(m => !string.IsNullOrEmpty(m.TemplateId)).ToList();
            if (todo.Count == 0)
            {
                SmStore.RestoreTemplates(State.Marriages, swapped);
                SetStatus("Nothing applied has a template yet.", "warn");
                return;
            }
            Dictionary<string, Template> templates = State.TemplatesById();
            var log = new List<string>();
            Func<UIApplication, object> work = uiapp =>
            {
                if (!DocOk(uiapp)) throw new InvalidOperationException("Switch back to " + State.Doc.Title + " to update.");
                SmRevit.PushReport rep = SmRevit.Push(State.Doc, State.Marriages, templates, Progress, log);
                SmRevit.Resolve(State.Doc, State.Marriages);
                return rep;
            };
            Action<object, string> done = (result, error) =>
            {
                Progress(0, 0);
                SmStore.RestoreTemplates(State.Marriages, swapped);      // staged ones back as they were
                if (error != null)
                {
                    SetStatus(State.DebugOn ? "Update failed - see the debug report." : "Update failed - tick Debug, run again and send the report.", "bad");
                    Refresh();
                    var lines = new List<string> { "--- error ---", error, "--- log ---" };
                    lines.AddRange(log);
                    if (!DebugReport("Update Data FAILED", lines)) State.Debug(error);
                    return;
                }
                Refresh();
                var rep = (SmRevit.PushReport)result;
                List<SmRevit.Note> problems = rep.Failed.Concat(rep.Conflicts).Concat(rep.Refused).ToList();
                string text = SmStore.Plural(rep.Writes, "value") + " written across " + SmStore.Plural(rep.Marriages, "marriage") + SmUi.Dot +
                              rep.Unchanged + " already up to date";
                if (rep.Empty.Count > 0) text += SmUi.Dot + rep.Empty.Count + " left alone (source empty)";
                List<string> need = problems.Concat(rep.Skipped).Select(p => "Marriage " + p.No + ": " + p.Text).ToList();
                if (need.Count > 0)
                {
                    text += SmUi.Dot + need.Count + " need a look";
                    SetStatus(text, problems.Count > 0 ? "bad" : "warn");
                }
                else SetStatus(text + ".", "ok");
                List<string> empties = rep.Empty.Select(e => "Marriage " + e.No + ": \"" + e.Text + "\" is empty on the source - target left as it was " +
                                                             "(tick \"clear the target\" in the template to blank it instead)").ToList();
                var report = new List<string>
                {
                    text, "",
                    "written " + rep.Writes + "  already " + rep.Unchanged + "  source-empty " + rep.Empty.Count + "  skipped " + rep.Skipped.Count +
                    "  failed " + rep.Failed.Count + "  conflicts " + rep.Conflicts.Count + "  held-by-others " + rep.Refused.Count,
                    "timing: " + rep.Timing,
                    "", "--- needs a look ---",
                };
                report.AddRange(need.Count > 0 ? need : new List<string> { "(nothing)" });
                report.Add("");
                report.Add("--- left alone, by design ---");
                report.AddRange(empties.Count > 0 ? empties : new List<string> { "(nothing)" });
                report.Add("");
                report.Add("--- per marriage (source param > target param: was -> now) ---");
                report.AddRange(log);
                if (!DebugReport("Update Data", report) && need.Count > 0)
                    SmPrompt.Info(this, "Update Data", text + ".\n\nRows with a red or orange \"Last update\" are the ones to look at:", need.Take(400).ToList());
            };
            SetStatus("Updating " + todo.Count + " marriages...", "warn");
            Progress(0, Math.Max(1, todo.Count));
            State.Runner.Submit("update data", work, done);
        }

        // ---- model watching

        /// <summary>Hooked once per Revit session; routes to the open window.</summary>
        public static void HookDocumentChanged(UIApplication app)
        {
            if (hooked) return;
            try
            {
                app.Application.DocumentChanged += (s, a) =>
                {
                    SmMainWindow live = Current;
                    if (live == null || live.IsClosed) return;
                    try
                    {
                        live.OnDocChanged(a);
                    }
                    catch (Exception)
                    {
                    }
                };
                hooked = true;
            }
            catch (Exception)
            {
            }
        }

        private void OnDocChanged(DocumentChangedEventArgs args)
        {
            if (Closing || State.Runner.Busy) return;
            if (!args.GetDocument().Equals(State.Doc)) return;
            if (Relevant(args)) reloadLater.Poke();
        }

        /// <summary>Only our records or married elements matter - not every edit in the model.</summary>
        private bool Relevant(DocumentChangedEventArgs args)
        {
            foreach (ICollection<ElementId> ids in new[] { args.GetDeletedElementIds(), args.GetModifiedElementIds() })
            {
                if (ids.Count > 5000) return true;
                foreach (ElementId i in ids)
                    if (watchIds.Contains(SmRevit.IdValue(i))) return true;
            }
            ICollection<ElementId> added = args.GetAddedElementIds();
            if (added.Count > 5000) return true;
            foreach (ElementId i in added)
            {
                try
                {
                    if (State.Doc.GetElement(i) is DataStorage) return true;
                }
                catch (Exception)
                {
                }
            }
            return false;
        }

        private void RebuildWatch()
        {
            var watch = new HashSet<long>();
            foreach (ISmRecord rec in State.Marriages.Cast<ISmRecord>().Concat(State.Templates))
                if (rec.StorageId != null) watch.Add(SmRevit.IdValue(rec.StorageId));
            foreach (Marriage m in State.Marriages)
            {
                foreach (string text in new[] { m.SrcEid, m.TgtEid })
                {
                    long v;
                    if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) watch.Add(v);
                }
            }
            watchIds = watch;
        }

        private sealed class ReadResult
        {
            public List<Marriage> Marriages;
            public List<Template> Templates;
        }

        public void ReloadFromModel()
        {
            if (Closing || State.Runner.Busy) return;
            var oldStatus = new Dictionary<string, string[]>();
            foreach (Marriage m in State.Marriages) oldStatus[m.Id] = new[] { m.Status, m.StatusKind };
            Func<UIApplication, object> work = uiapp =>
            {
                if (!State.Doc.IsValidObject) return null;
                List<Marriage> ms;
                List<Template> ts;
                SmRevit.ReadAll(State.Doc, out ms, out ts);
                SmRevit.Resolve(State.Doc, ms);
                return new ReadResult { Marriages = ms, Templates = ts };
            };
            Action<object, string> done = (result, error) =>
            {
                var r = result as ReadResult;
                if (error != null || r == null) return;
                foreach (Marriage m in r.Marriages)
                {
                    string[] st;
                    if (oldStatus.TryGetValue(m.Id, out st))
                    {
                        m.Status = st[0];
                        m.StatusKind = st[1];
                    }
                }
                SmStore.KeepStaged(r.Marriages, State.Marriages);
                State.Marriages = r.Marriages;
                State.Templates = r.Templates;
                State.DataChanged();
            };
            State.Runner.Submit("reload", work, done, true);
        }

        // ---- templates window

        public void OpenTemplates(Marriage prefill)
        {
            try
            {
                // the toolbar button opens the list with nothing in the editor; only "New template for these categories..." passes a prefill
                if (State.TplWin != null)
                {
                    State.TplWin.Win.Activate();
                    if (prefill != null) State.TplWin.NewTemplate(prefill);
                    return;
                }
                SmTemplatesWindow.Open(State, prefill);
            }
            catch (Exception ex)
            {
                Error(ex.ToString());
            }
        }

        // ---- misc

        private void OnDebug()
        {
            State.Settings["debug"] = N<CheckBox>("ChkDebug").IsChecked == true ? "1" : "0";
            State.SaveSettings();
            if (State.DebugOn)
            {
                State.Debug("debug on - Schematic Marriage v" + SmStore.Version + ", model " + State.Doc.Title);
                SetStatus("Debug on: " + SmSettings.DebugPath(), "");
            }
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs args)
        {
            if (!closeOk)
            {
                string choice = AskToApply("closing");
                if (choice == "cancel")
                {
                    args.Cancel = true;
                    return;
                }
                if (choice == "apply")
                {
                    args.Cancel = true;
                    ApplyChanges(ok =>
                    {
                        if (ok)
                        {
                            closeOk = true;
                            Close();
                        }
                    });
                    return;
                }
            }
            SmTemplatesWindow tw = State.TplWin;
            if (tw != null && tw.Dirty)
            {
                if (!tw.ConfirmDiscard())
                {
                    args.Cancel = true;
                    return;
                }
                tw.Dirty = false;
            }
        }

        private void OnClosed(object sender, EventArgs args)
        {
            Closing = true;
            IsClosed = true;
            try
            {
                if (Full == null && !Drawer.Parked)
                {
                    State.Settings["main_w"] = ((int)Win.Width).ToString(CultureInfo.InvariantCulture);
                    State.Settings["main_h"] = ((int)Win.Height).ToString(CultureInfo.InvariantCulture);
                }
                State.SaveSettings();
            }
            catch (Exception)
            {
            }
            searchLater.Stop();
            reloadLater.Stop();
            if (State.TplWin != null) State.TplWin.Close();
            if (State.Hl.Count > 0)
            {
                SmState state = State;
                state.Runner.Submit("release highlights on close", uiapp => SmRevit.Release(state.Doc, state.Hl, null), null, true);
            }
            try
            {
                grid.ItemsSource = null;
            }
            catch (Exception)
            {
            }
            State.FlushDebug();
            State.Main = null;
            if (ReferenceEquals(Current, this)) Current = null;
        }

        // ---- launch

        /// <summary>Called from the command (API context): read the model, build the window, show it.</summary>
        public static SmMainWindow Launch(UIApplication uiapp)
        {
            SmMainWindow existing = Current;
            if (existing != null && !existing.IsClosed)
            {
                try
                {
                    if (existing.SameDocument(uiapp.ActiveUIDocument.Document))
                    {
                        existing.BringBack();
                        return existing;
                    }
                    existing.Close();
                }
                catch (Exception)
                {
                }
                // the other model's window stayed open (staged changes kept): leave it as it is
                if (Current != null && !Current.IsClosed)
                {
                    existing.BringBack();
                    return existing;
                }
            }

            HookDocumentChanged(uiapp);
            var state = new SmState(uiapp);
            List<Marriage> ms;
            List<Template> ts;
            SmRevit.ReadAll(state.Doc, out ms, out ts);
            state.Marriages = ms;
            state.Templates = ts;
            SmRevit.Resolve(state.Doc, state.Marriages);
            state.Recount();

            var main = new SmMainWindow(state);
            state.Main = main;
            RevoChrome.OwnToRevit(main.Win, uiapp);
            main.Refresh();
            if (state.Marriages.Count > 0)
                main.SetStatus(state.Marriages.Count + " marriages and " + state.Templates.Count + " templates read from " + state.Doc.Title + ".", "");
            else
                main.SetStatus("No marriages in " + state.Doc.Title + " yet - pick a source and a target to start.", "");
            Current = main;
            state.Debug("open: Revit " + uiapp.Application.VersionName + " " + uiapp.Application.VersionBuild + ", " + state.Doc.Title +
                        (state.Doc.IsWorkshared ? " (workshared)" : "") + ", " + ms.Count + " marriages, " + ts.Count + " templates");
            main.Show();
            return main;
        }
    }
}
