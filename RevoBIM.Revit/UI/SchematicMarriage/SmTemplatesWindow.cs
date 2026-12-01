using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using RevoBIM.Helpers;
using RevoBIM.Tools.SchematicMarriage;

using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.SchematicMarriage
{
    /// <summary>
    /// Parameter Push Templates window (port of sm_tpl_ui.py). Modeless child of the main window (a modal dialog would
    /// stop the ExternalEvent from running until it closed). The editor works on a COPY of a template; nothing reaches the
    /// model until Save Template. Opens contracted - just the list; picking or creating a template slides the editor out.
    /// </summary>
    public sealed class SmTemplatesWindow : SmWindowBase
    {
        private const double ChromeW = 30.0;          // body margins (2 x 14) + window border (2 x 1)
        private const double SplitW = 9.0;
        private const double MinWClosed = 440.0;
        private const double MinWOpen = 380.0 + SplitW + 480.0 + ChromeW;

        private static readonly object[][] TplColumns =
        {
            new object[] { "name", "Template", 2.0, 150.0, null },
            new object[] { "src_cat", "Source", 1.2, 90.0, "BlueBrush" },
            new object[] { "tgt_cat", "Target", 1.2, 90.0, "OrangeBrush" },
            new object[] { "params", "Pushes", 0.55, 62.0, null },
            new object[] { "used", "Used", 0.5, 52.0, null },
        };

        private static readonly object[][] PushColumns =
        {
            new object[] { "src", "Source parameter", 1.4, 140.0, "BlueBrush" },
            new object[] { "arrow", "", 0.22, 28.0, null },
            new object[] { "tgt", "Target parameter", 1.4, 140.0, "OrangeBrush" },
            new object[] { "kind", "Converts", 1.0, 130.0, null },
        };

        /// <summary>The green '+ New template' row that always sits under the last template.</summary>
        private sealed class NewRow
        {
        }

        private static readonly NewRow NewRowItem = new NewRow();

        private List<SmRevit.CategoryEntry> cats = new List<SmRevit.CategoryEntry>();
        private readonly Dictionary<string, List<SmRevit.ParamDef>> paramsByCat = new Dictionary<string, List<SmRevit.ParamDef>>();
        public Template Edit;
        private bool isNew;
        public bool Dirty;
        private bool editing;
        private string justSaved = "";
        private readonly UndoStack<string> tplUndo = new UndoStack<string>((a, b) => a == b);
        private string savedText;
        private bool expanded;
        private Tween tween;
        private bool manualOpen;
        private bool openedOnce;          // opens closed, pinned or not
        private bool pinned;
        private bool suspend;
        private Marriage pendingPrefill;
        private string tsort;
        private bool tdesc;
        private bool leaving;
        private readonly DataGrid grid;
        private readonly DataGrid pgrid;
        private readonly FuncConverter textConv, brushConv;
        private readonly Debounce searchLater;
        private readonly Dictionary<string, SearchPick> catPick = new Dictionary<string, SearchPick>();

        public SmTemplatesWindow(SmState state) : base(state, "SMTemplates.xaml")
        {
            pinned = state.Setting("tpl_pinned") == "1";
            grid = N<DataGrid>("GridTemplates");
            pgrid = N<DataGrid>("GridPushes");
            textConv = new FuncConverter(CellText);
            brushConv = new FuncConverter(CellBrush);
            foreach (object[] c in TplColumns)
            {
                TextBox box;
                StackPanel header = SmUi.HeaderWithFilter((string)c[1], (string)c[4], null, false, out box);
                grid.Columns.Add(SmUi.TextColumn(header, (string)c[0], textConv, (double)c[2], (double)c[3], brushConv, (string)c[0] == "name"));
            }
            foreach (object[] c in PushColumns)
            {
                TextBox box;
                StackPanel header = SmUi.HeaderWithFilter((string)c[1], (string)c[4], null, false, out box);
                DataGridTemplateColumn col = SmUi.TextColumn(header, "p_" + (string)c[0], textConv, (double)c[2], (double)c[3], brushConv);
                col.CanUserSort = false;
                pgrid.Columns.Add(col);
            }
            searchLater = new Debounce(220, RefreshList, Error);
            Wire();
            try
            {
                Win.Width = ListW() + ChromeW;      // opens contracted - just the list
                Win.Height = SmSettings.Number(state.Settings, "tpl_h", 800);
            }
            catch (Exception)
            {
            }
            ShowPin();
            LoadEditor(null, false);
        }

        // ---- wiring

        private void Wire()
        {
            grid.SelectionChanged += (s, a) => OnTplSelect();
            grid.Sorting += OnSorting;
            N<TextBox>("TxtTplSearch").TextChanged += (s, a) => searchLater.Poke();
            N<Button>("BtnNew").Click += (s, a) => NewTemplate(MainSelection());
            N<Button>("BtnEdit").Click += (s, a) => StartEdit();
            N<Button>("BtnPin").Click += (s, a) => TogglePin();
            N<Button>("BtnSlide").Click += (s, a) => ToggleSlide();
            N<Button>("BtnTplUndo").Click += (s, a) => DoUndo();
            N<Button>("BtnTplRedo").Click += (s, a) => DoRedo();
            N<TextBox>("TxtName").IsUndoEnabled = false;       // its typing is on the template's own undo
            Win.PreviewKeyDown += OnPreviewKey;
            N<Button>("BtnBack").Click += (s, a) => BackToMarriages();
            grid.MouseDoubleClick += (s, a) => StartEdit();
            grid.PreviewMouseLeftButtonDown += OnGridMouseDown;
            N<Button>("BtnDuplicate").Click += (s, a) => Duplicate();
            N<Button>("BtnMerge").Click += (s, a) => Merge();
            N<Button>("BtnDelete").Click += (s, a) => Delete();
            N<Button>("BtnImport").Click += (s, a) => ImportLibrary();
            N<Button>("BtnExport").Click += (s, a) => ExportLibrary();
            N<TextBox>("TxtName").TextChanged += (s, a) => OnName();
            catPick["src"] = new SearchPick(N<TextBox>("TxtSrcCat"), N<Popup>("PopSrcCat"), N<ListBox>("LstSrcCat"), e => OnCatPicked("src", e));
            catPick["tgt"] = new SearchPick(N<TextBox>("TxtTgtCat"), N<Popup>("PopTgtCat"), N<ListBox>("LstTgtCat"), e => OnCatPicked("tgt", e));
            N<TextBox>("TxtSrcParSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => FillParams("src"));
            N<TextBox>("TxtTgtParSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => FillParams("tgt"));
            N<ListBox>("LstSrcPar").SelectionChanged += (s, a) => UpdateAdd();
            N<ListBox>("LstTgtPar").SelectionChanged += (s, a) => UpdateAdd();
            N<ListBox>("LstTgtPar").MouseDoubleClick += (s, a) => AddPush();
            N<Button>("BtnAddPush").Click += (s, a) => AddPush();
            pgrid.SelectionChanged += (s, a) => UpdateRemovePush();
            N<Button>("BtnRemovePush").Click += (s, a) => RemovePushes();
            N<CheckBox>("ChkClearEmpty").Click += (s, a) => OnClearEmpty();
            N<Button>("BtnSave").Click += (s, a) => Save();
            N<Button>("BtnRevert").Click += (s, a) => Revert();
            Win.Closing += OnClosing;
            Win.Closed += OnClosed;
        }

        private void Error(string text)
        {
            State.Debug(text);
            SetStatus("Something went wrong - tick Debug in the main window and send the report.", "bad");
        }

        public void Progress(int done, int total, string label = "")
        {
            // Band above the footer: label, % and what is left. total 0 hides it. Only ever called between reads.
            var band = N<System.Windows.Controls.Grid>("ProgressBand");
            if (total <= 0)
            {
                band.Visibility = Visibility.Collapsed;
                return;
            }
            band.Visibility = Visibility.Visible;
            double frac = Math.Max(0.0, Math.Min(1.0, (double)done / total));
            N<ColumnDefinition>("ColFill").Width = new GridLength(frac, GridUnitType.Star);
            N<ColumnDefinition>("ColRest").Width = new GridLength(1.0 - frac, GridUnitType.Star);
            N<TextBlock>("TxtProgress").Text = label + "  -  " + (int)Math.Round(frac * 100, MidpointRounding.AwayFromZero) + "%  -  " + (total - done) + " of " + total + " left";
            SmUi.DoEvents();
        }

        protected override void AfterTheme()
        {
            foreach (DataGrid g in new[] { grid, pgrid })
            {
                try
                {
                    g.Items.Refresh();
                }
                catch (Exception)
                {
                }
            }
        }

        // ---- cells

        private object CellText(object row, string key)
        {
            if (row is NewRow) return key == "name" ? "+   New template" : "";
            var m = row as Mapping;
            if (m != null) return key.StartsWith("p_", StringComparison.Ordinal) ? m.Value(key.Substring(2)) : "";
            var t = row as Template;
            return t != null ? t.Value(key) : "";
        }

        private object CellBrush(object row, string key)
        {
            if (row is NewRow) return Res("GreenBrush");
            var t = row as Template;
            if (key == "name" && t != null && justSaved.Length > 0 && t.Id == justSaved) return Res("GreenBrush");
            if (key == "used") return t != null && t.Used > 0 ? Res("OrangeBrush") : Res("MutedBrush");
            if (key == "params") return Res("MutedBrush");
            if (key == "p_arrow") return Res("MutedBrush");
            if (key == "p_kind")
            {
                var m = row as Mapping;
                return m != null && m.TgtScope == "type" ? Res("OrangeBrush") : Res("MutedBrush");
            }
            return Res("TextBrush");     // never Unset: that falls to WPF's default, not the theme
        }

        // ---- template list

        public void RefreshList()
        {
            string text = N<TextBox>("TxtTplSearch").Text ?? "";
            List<Template> rows = State.Templates.Where(t => SmStore.MatchesKeywords(t.Name + " " + t.SrcCatName + " " + t.TgtCatName, text)).ToList();
            if (!string.IsNullOrEmpty(tsort))
            {
                string key = tsort;
                if (key == "params" || key == "used")
                {
                    Func<Template, int> by = t => key == "params" ? t.Mappings.Count : t.Used;
                    rows = tdesc ? rows.OrderByDescending(by).ToList() : rows.OrderBy(by).ToList();
                }
                else rows = tdesc ? rows.OrderByDescending(t => t.Value(key), SmStore.Natural).ToList() : rows.OrderBy(t => t.Value(key), SmStore.Natural).ToList();
            }
            var keep = new HashSet<string>(SelectedTemplates().Select(t => t.Id));
            if (keep.Count == 0 && Edit != null) keep.Add(Edit.Id);
            suspend = true;
            try
            {
                var items = new List<object>(rows);
                items.Add(NewRowItem);
                grid.ItemsSource = items;
                foreach (Template t in rows)
                {
                    if (!keep.Contains(t.Id)) continue;
                    grid.SelectedItems.Add(t);
                    if (t.Id == justSaved) grid.ScrollIntoView(t);
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                suspend = false;
            }
            int n = State.Templates.Count;
            N<TextBlock>("TxtTplCount").Text = rows.Count == n ? n + " in this model" : rows.Count + " of " + n;
            UpdateListButtons();
        }

        private void OnSorting(object sender, DataGridSortingEventArgs args)
        {
            args.Handled = true;
            string key = args.Column.SortMemberPath ?? "";
            if (tsort == key) tdesc = !tdesc;
            else
            {
                tsort = key;
                tdesc = false;
            }
            foreach (DataGridColumn c in grid.Columns) c.SortDirection = null;
            args.Column.SortDirection = SmUi.SortDirection(tdesc);
            RefreshList();
        }

        private List<Template> SelectedTemplates()
        {
            try
            {
                return grid.SelectedItems.OfType<Template>().ToList();
            }
            catch (Exception)
            {
                return new List<Template>();
            }
        }

        private void ClearSelection()
        {
            suspend = true;
            try
            {
                grid.SelectedItems.Clear();
            }
            finally
            {
                suspend = false;
            }
        }

        private void UpdateListButtons()
        {
            List<Template> sel = SelectedTemplates();
            N<Button>("BtnEdit").IsEnabled = sel.Count == 1;
            N<Button>("BtnDuplicate").IsEnabled = sel.Count == 1;
            N<Button>("BtnMerge").IsEnabled = sel.Count >= 2;
            N<TextBlock>("TxtMerge").Text = sel.Count >= 2 ? "Merge (" + sel.Count + ")" : "Merge";
            N<Button>("BtnDelete").IsEnabled = sel.Count >= 1;
            N<TextBlock>("TxtDelete").Text = sel.Count > 1 ? "Delete (" + sel.Count + ")" : "Delete";
            N<TextBlock>("TxtExport").Text = sel.Count > 0 ? "Export " + sel.Count + " selected..." : "Export all...";
        }

        private void OnTplSelect()
        {
            if (suspend) return;
            if (grid.SelectedItems.OfType<NewRow>().Any())
            {
                ClearSelection();
                NewTemplate(MainSelection());
                return;
            }
            UpdateListButtons();
            List<Template> sel = SelectedTemplates();
            if (sel.Count != 1) return;
            Template t = sel[0];
            if (Edit != null && t.Id == Edit.Id) return;
            if (!ConfirmDiscard())
            {
                ClearSelection();
                return;
            }
            // one click: the editor slides out already in edit mode
            LoadEditor(t.Copy(true), false, true);
            SetStatus("Editing \"" + t.Name + "\" - Save Template when done. Click the empty space under the list to put it away unchanged.", "");
        }

        private void StartEdit()
        {
            List<Template> sel = SelectedTemplates();
            if (sel.Count != 1) return;
            Template t = sel[0];
            if (Edit == null || Edit.Id != t.Id)
            {
                if (!ConfirmDiscard()) return;
                LoadEditor(t.Copy(true), false, true);
            }
            else SetEditing(true);
            SetStatus("Editing \"" + t.Name + "\" - Save Template when done, Cancel to leave it as it was.", "");
        }

        private void SetEditing(bool on)
        {
            editing = on && Edit != null;
            var card = N<Border>("EditorCard");
            card.IsEnabled = editing;
            card.Opacity = editing ? 1.0 : 0.5;
            SetDirty(Dirty);
        }

        // ---- sliding editor

        private double ListW()
        {
            try
            {
                double w = N<ColumnDefinition>("ColList").ActualWidth;
                if (w > 300) return w;
            }
            catch (Exception)
            {
            }
            return Math.Max(380.0, SmSettings.Number(State.Settings, "tpl_list_w", 600));
        }

        private double EditW()
        {
            return Math.Max(480.0, SmSettings.Number(State.Settings, "tpl_edit_w", 720));
        }

        private void RememberEditW()
        {
            try
            {
                double w = N<ColumnDefinition>("ColEdit").ActualWidth;
                if (w >= 480) State.Settings["tpl_edit_w"] = ((int)w).ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
            }
        }

        private void SyncExpand(bool animate = true)
        {
            bool want = (pinned && openedOnce) || Edit != null || manualOpen;
            if (want) openedOnce = true;
            SetExpanded(want, animate);
        }

        private void TogglePin()
        {
            pinned = !pinned;
            if (pinned) openedOnce = true;
            State.Settings["tpl_pinned"] = pinned ? "1" : "0";
            State.SaveSettings();
            ShowPin();
            if (!pinned && !editing && Edit != null) LoadEditor(null, false);      // previewing only: retract
            else SyncExpand();
            SetStatus(pinned ? "Editor pinned open - it stays out and greys when not editing."
                             : "Editor unpinned - it slides out when you pick or create a template.", "");
        }

        private void ShowPin()
        {
            var b = N<Button>("BtnPin");
            b.SetResourceReference(Control.BackgroundProperty, pinned ? "BlueSoftBrush" : "CardBrush");
            b.SetResourceReference(Control.BorderBrushProperty, pinned ? "BlueBrush" : "EdgeBrush");
            N<TextBlock>("TxtPin").Text = pinned ? "Pinned" : "Pin";
        }

        private void ToggleSlide()
        {
            if (expanded)
            {
                if (pinned)
                {
                    SetStatus("The editor is pinned - unpin it to slide it away.", "warn");
                    return;
                }
                if (!ConfirmDiscard()) return;
                manualOpen = false;
                LoadEditor(null, false);
            }
            else
            {
                manualOpen = true;
                SyncExpand();
            }
        }

        private void SetExpanded(bool on, bool animate = true)
        {
            if (on == expanded && tween == null)
            {
                Layout(on);
                return;
            }
            if (tween != null)
            {
                tween.Stop();
                tween = null;
            }
            expanded = on;
            if (!on) manualOpen = false;
            N<TextBlock>("TxtSlide").Text = on ? "Editor  ‹" : "Editor  ›";
            Window w = Win;
            double listW = ListW();
            if (!on && LayoutIsOpen()) RememberEditW();
            double target = listW + ChromeW + (on ? SplitW + EditW() : 0);
            if (Full != null || !animate || !w.IsLoaded || Drawer.Parked)
            {
                Layout(on);
                if (Full == null && !Drawer.Parked) w.Width = target;
                return;
            }
            // slide: list held at its pixel width, editor column takes whatever the window gives it while the window grows or shrinks
            var colList = N<ColumnDefinition>("ColList");
            var colEdit = N<ColumnDefinition>("ColEdit");
            colList.Width = new GridLength(listW);
            colEdit.MinWidth = 0;
            colEdit.Width = new GridLength(1, GridUnitType.Star);
            N<ColumnDefinition>("ColSplit").Width = GridLength.Auto;
            N<Border>("EditorCard").Visibility = Visibility.Visible;
            N<GridSplitter>("Splitter").Visibility = Visibility.Visible;
            w.MinWidth = MinWClosed;
            double startW = w.Width, startLeft = w.Left;
            double endLeft = startLeft;
            if (on)
            {
                double left, top, right, bottom;
                ScreenArea(out left, out top, out right, out bottom);
                if (startLeft + target > right) endLeft = Math.Max(left, right - target);
            }
            tween = new Tween(260, e =>
            {
                w.Width = startW + (target - startW) * e;
                if (endLeft != startLeft) w.Left = startLeft + (endLeft - startLeft) * e;
            }, () =>
            {
                tween = null;
                Layout(on);
                w.Width = target;
            });
            tween.Start();
        }

        private bool LayoutIsOpen()
        {
            return N<Border>("EditorCard").Visibility == Visibility.Visible;
        }

        /// <summary>Settled layout: both columns star-sized when open (splitter rule).</summary>
        private void Layout(bool on)
        {
            var colList = N<ColumnDefinition>("ColList");
            var colSplit = N<ColumnDefinition>("ColSplit");
            var colEdit = N<ColumnDefinition>("ColEdit");
            var card = N<Border>("EditorCard");
            var splitter = N<GridSplitter>("Splitter");
            if (on)
            {
                double listW = ListW();
                double editW = colEdit.ActualWidth >= 480 ? colEdit.ActualWidth : EditW();
                colList.Width = new GridLength(listW, GridUnitType.Star);
                colSplit.Width = GridLength.Auto;
                colEdit.Width = new GridLength(editW, GridUnitType.Star);
                colEdit.MinWidth = 480;
                card.Visibility = Visibility.Visible;
                splitter.Visibility = Visibility.Visible;
                Win.MinWidth = MinWOpen;
            }
            else
            {
                colList.Width = new GridLength(1, GridUnitType.Star);
                colSplit.Width = new GridLength(0);
                colEdit.MinWidth = 0;
                colEdit.Width = new GridLength(0);
                card.Visibility = Visibility.Collapsed;
                splitter.Visibility = Visibility.Collapsed;
                Win.MinWidth = MinWClosed;
            }
        }

        /// <summary>A click in the empty space under the templates (no row, heading or scroll bar) puts an untouched editor away.</summary>
        private void OnGridMouseDown(object sender, MouseButtonEventArgs args)
        {
            if (SmUi.Ancestor<DataGridRow>(args.OriginalSource) != null || SmUi.Ancestor<DataGridColumnHeader>(args.OriginalSource) != null ||
                SmUi.Ancestor<ScrollBar>(args.OriginalSource) != null) return;
            if (pinned || !expanded || Dirty) return;
            ClearSelection();
            UpdateListButtons();
            LoadEditor(null, false);
            SetStatus("Editor put away - nothing was changed.", "");
        }

        /// <summary>Where the window comes from and goes back to: the middle of the main window's footer. False when the main window is not on screen.</summary>
        private bool DockPoint(out double x, out double y)
        {
            x = y = 0;
            try
            {
                Window mw = State.Main.Win;
                if (!mw.IsVisible || mw.ActualWidth <= 0 || State.Main.Drawer.Parked) return false;
                x = mw.Left + mw.ActualWidth / 2.0;
                y = mw.Top + mw.ActualHeight - 26.0;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The header X closes the same way as Close back to Marriages.</summary>
        protected override void OnCloseClick()
        {
            BackToMarriages();
        }

        /// <summary>Shrink into the bottom of the main window, the way a Mac window minimises to the dock, then close.</summary>
        private void BackToMarriages()
        {
            if (leaving) return;              // a second click while it is already going
            if (!ConfirmDiscard()) return;
            leaving = true;
            Dirty = false;                    // already asked - no second prompt on Closing
            SmMainWindow main = State.Main;
            double tx, ty;
            if (!DockPoint(out tx, out ty) || Full != null || Drawer.Parked)
            {
                Close();
                return;
            }
            SmUi.Genie(Win, tx, ty, () =>
            {
                Close();
                try
                {
                    if (main != null) main.Win.Activate();
                }
                catch (Exception)
                {
                }
            }, main != null ? main.Win : null);
        }

        private Marriage MainSelection()
        {
            try
            {
                List<Marriage> sel = State.Main.SelectedRows();
                return sel.Count > 0 ? sel[0] : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ---- editor

        private void LoadEditor(Template template, bool newOne, bool? editingNow = null)
        {
            Edit = template;
            isNew = newOne;
            Dirty = false;
            tplUndo.Clear();
            // baseline for "changed?": a new template counts as untouched until edited, so putting an empty new one away never asks to discard it
            savedText = template == null ? null : template.ToText();
            bool editOn = editingNow ?? newOne;
            bool on = template != null;
            foreach (string name in new[] { "TxtName", "TxtSrcCat", "TxtTgtCat", "TxtSrcParSearch", "TxtTgtParSearch", "ChkClearEmpty" })
                N<UIElement>(name).IsEnabled = on;
            suspend = true;
            try
            {
                N<TextBox>("TxtName").Text = on ? template.Name : "";
                N<CheckBox>("ChkClearEmpty").IsChecked = on && template.ClearEmpty;
                N<TextBox>("TxtSrcParSearch").Text = "";
                N<TextBox>("TxtTgtParSearch").Text = "";
            }
            finally
            {
                suspend = false;
            }
            FillCatCombo("src");
            FillCatCombo("tgt");
            RefreshPushes();
            if (on)
            {
                LoadParams("src");
                LoadParams("tgt");
            }
            else
            {
                N<ListBox>("LstSrcPar").Items.Clear();
                N<ListBox>("LstTgtPar").Items.Clear();
            }
            Dirty = false;
            SetEditing(editOn);
            SyncExpand();
        }

        private void SetDirty(bool on)
        {
            Dirty = on && Edit != null;
            UpdateTplUndo();
            N<Button>("BtnSave").IsEnabled = Dirty && editing;
            N<Button>("BtnRevert").IsEnabled = editing;
            N<TextBlock>("TxtRevert").Text = isNew ? "Discard" : "Cancel";
            var stateText = N<TextBlock>("TxtEditState");
            if (Edit == null)
            {
                stateText.Text = "Press New (or the green + row) to create one, or Edit a template on the left";
                stateText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            }
            else if (isNew)
            {
                stateText.Text = "New template - not saved yet";
                stateText.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
            }
            else if (Dirty)
            {
                stateText.Text = "\"" + Edit.Name + "\"" + SmUi.Dot + "unsaved changes";
                stateText.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
            }
            else
            {
                int used = 0;
                foreach (Template t in State.Templates)
                    if (t.Id == Edit.Id) used = t.Used;
                stateText.Text = "\"" + Edit.Name + "\"" + SmUi.Dot + "used by " + used + " marriage(s)" + (editing ? "" : SmUi.Dot + "press Edit to change it");
                stateText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            }
        }

        public bool ConfirmDiscard()
        {
            if (!Dirty || !editing || Edit == null) return true;
            PromptResult r = SmPrompt.Show(this, "Unsaved template",
                "Discard the unsaved changes to \"" + (string.IsNullOrEmpty(Edit.Name) ? "new template" : Edit.Name) + "\"?",
                ok: "Discard", cancel: "Keep editing", danger: true);
            return r.Ok;
        }

        public void NewTemplate(Marriage prefill)
        {
            if (!ConfirmDiscard()) return;
            var t = new Template();
            string baseName;
            if (prefill != null)
            {
                t.SrcCatId = prefill.SrcCatId;
                t.SrcCatName = prefill.SrcCatName;
                t.TgtCatId = prefill.TgtCatId;
                t.TgtCatName = prefill.TgtCatName;
                baseName = prefill.SrcCatName + " to " + prefill.TgtCatName;
            }
            else baseName = "New template";
            t.Name = SmStore.UniqueName(baseName, State.Templates.Select(x => x.Name));
            ClearSelection();
            LoadEditor(t, true);
            SetStatus("Choose the categories, then add parameter pushes and Save Template.", "");
            try
            {
                N<TextBox>("TxtName").Focus();
                N<TextBox>("TxtName").SelectAll();
            }
            catch (Exception)
            {
            }
        }

        private void OnName()
        {
            if (suspend || Edit == null) return;
            string before = Edit.ToText();
            Edit.Name = N<TextBox>("TxtName").Text ?? "";
            Record("rename", before, true);
        }

        private void OnClearEmpty()
        {
            if (Edit == null) return;
            string before = Edit.ToText();
            Edit.ClearEmpty = N<CheckBox>("ChkClearEmpty").IsChecked == true;
            Record("clear-empty option", before);
        }

        /// <summary>Cancel / Discard: leave edit mode with the template as it was saved.</summary>
        private void Revert()
        {
            if (Edit == null) return;
            if (Dirty && !ConfirmDiscard()) return;
            if (isNew)
            {
                LoadEditor(null, false);
                SetStatus("New template discarded.", "");
                return;
            }
            foreach (Template t in State.Templates)
            {
                if (t.Id != Edit.Id) continue;
                if (pinned) LoadEditor(t.Copy(true), false, false);
                else LoadEditor(null, false);
                SetStatus("Edit cancelled - \"" + t.Name + "\" is as it was.", "");
                return;
            }
        }

        // ---- categories

        public void LoadCategories(Marriage prefill)
        {
            pendingPrefill = prefill;
            if (State.CatCache != null)          // read once per session
            {
                CategoriesReady(State.CatCache);
                return;
            }
            SetStatus("Reading the categories in the model...", "");
            Progress(0, 1, "Reading categories");
            State.Runner.Submit("categories", uiapp => SmRevit.ListCategories(State.Doc, (d, t) => Progress(d, t, "Reading categories")), (result, error) =>
            {
                Progress(0, 0);
                if (error != null)
                {
                    Error(error);
                    return;
                }
                State.CatCache = result as List<SmRevit.CategoryEntry> ?? new List<SmRevit.CategoryEntry>();
                CategoriesReady(State.CatCache);
            }, true);
        }

        private void CategoriesReady(List<SmRevit.CategoryEntry> list)
        {
            cats = list.ToList();
            FillCatCombo("src");
            FillCatCombo("tgt");
            SetStatus(cats.Count + " MEP / schematic categories with elements in the model.", "");
            if (pendingPrefill != null)
            {
                Marriage p = pendingPrefill;
                pendingPrefill = null;
                NewTemplate(p);
            }
        }

        /// <summary>Hand the one-box category picker its list and the current choice.</summary>
        private void FillCatCombo(string side)
        {
            SearchPick pick = catPick[side];
            string curId, curName;
            SideCat(side, out curId, out curName);
            var entries = cats.ToList();
            if (curId.Length > 0 && !entries.Any(c => c.Id == curId))
                entries.Insert(0, new SmRevit.CategoryEntry { Id = curId, Name = curName, Count = 0, Group = "" });
            pick.SetEntries(entries);
            pick.SetCurrent(curId, curName);
        }

        /// <summary>False makes the picker put the old category back.</summary>
        private bool OnCatPicked(string side, SmRevit.CategoryEntry entry)
        {
            if (Edit == null) return false;
            string old, oldName;
            SideCat(side, out old, out oldName);
            if (entry.Id == old) return true;
            string before = Edit.ToText();
            if (Edit.Mappings.Count > 0)
            {
                PromptResult r = SmPrompt.Show(this, "Change category",
                    "Changing the " + (side == "src" ? "source" : "target") + " category clears the " + Edit.Mappings.Count +
                    " parameter push(es) already in this template, because they belong to the old category.", ok: "Change it", danger: true);
                if (!r.Ok) return false;
                Edit.Mappings = new List<Mapping>();
            }
            if (side == "src")
            {
                Edit.SrcCatId = entry.Id;
                Edit.SrcCatName = entry.Name;
            }
            else
            {
                Edit.TgtCatId = entry.Id;
                Edit.TgtCatName = entry.Name;
            }
            RefreshPushes();
            LoadParams(side);
            Record((side == "src" ? "source" : "target") + " category " + entry.Name, before);
            return true;
        }

        // ---- parameters

        private void SideCat(string side, out string id, out string name)
        {
            id = "";
            name = "";
            if (Edit == null) return;
            if (side == "src")
            {
                id = Edit.SrcCatId ?? "";
                name = Edit.SrcCatName ?? "";
            }
            else
            {
                id = Edit.TgtCatId ?? "";
                name = Edit.TgtCatName ?? "";
            }
        }

        private void LoadParams(string side)
        {
            string cid, cname;
            SideCat(side, out cid, out cname);
            if (cid.Length == 0 || paramsByCat.ContainsKey(cid))
            {
                FillParams(side);
                return;
            }
            var lst = N<ListBox>(side == "src" ? "LstSrcPar" : "LstTgtPar");
            lst.Items.Clear();
            lst.Items.Add(SmUi.ListItem("Reading parameters...", "", null, true));
            string label = "Reading " + cname + " parameters";
            Progress(0, 1, label);
            State.Runner.Submit("parameters", uiapp => SmRevit.DiscoverParams(State.Doc, cid, progress: (d, t) => Progress(d, t, label)), (result, error) =>
            {
                Progress(0, 0);
                if (error != null)
                {
                    Error(error);
                    return;
                }
                paramsByCat[cid] = result as List<SmRevit.ParamDef> ?? new List<SmRevit.ParamDef>();
                FillParams("src");
                FillParams("tgt");
            }, true);
        }

        private void FillParams(string side)
        {
            if (suspend) return;
            var lst = N<ListBox>(side == "src" ? "LstSrcPar" : "LstTgtPar");
            var head = N<TextBlock>(side == "src" ? "TxtSrcParHead" : "TxtTgtParHead");
            var box = N<TextBox>(side == "src" ? "TxtSrcParSearch" : "TxtTgtParSearch");
            string cid, cname;
            SideCat(side, out cid, out cname);
            lst.Items.Clear();
            string baseText = side == "src" ? "Source parameters" : "Target parameters (writable)";
            if (cid.Length == 0)
            {
                head.Text = baseText;
                lst.Items.Add(SmUi.ListItem("Choose a category first.", "", null, true));
                UpdateAdd();
                return;
            }
            List<SmRevit.ParamDef> infos;
            if (!paramsByCat.TryGetValue(cid, out infos))
            {
                head.Text = baseText;
                return;
            }
            string text = box.Text ?? "";
            if (side == "tgt") infos = infos.Where(i => i.Writable).ToList();
            var used = new HashSet<string>();
            if (side == "tgt" && Edit != null)
                foreach (Mapping m in Edit.Mappings) used.Add(m.Key());
            int shown = 0;
            foreach (SmRevit.ParamDef info in infos)
            {
                if (!SmStore.MatchesKeywords(info.Name, text)) continue;
                string note = SmStore.StorageLabel(info.Storage) + SmUi.Dot + info.Scope;
                if (info.Shared) note += SmUi.Dot + "shared";
                bool taken = used.Contains(info.Name + "\u0001" + info.Scope);
                if (taken) note += SmUi.Dot + "already pushed";
                lst.Items.Add(SmUi.ListItem(info.Name, note, info, taken));
                shown++;
            }
            head.Text = baseText + "  -  " + cname + ", " + shown;
            if (infos.Count == 0)
                lst.Items.Add(SmUi.ListItem("No " + (side == "tgt" ? "writable " : "") + "parameters found on " + cname + ".", "", null, true));
            UpdateAdd();
        }

        private SmRevit.ParamDef Picked(string side)
        {
            var item = N<ListBox>(side == "src" ? "LstSrcPar" : "LstTgtPar").SelectedItem as ListBoxItem;
            return item != null ? item.Tag as SmRevit.ParamDef : null;
        }

        private void UpdateAdd()
        {
            N<Button>("BtnAddPush").IsEnabled = Edit != null && Picked("src") != null && Picked("tgt") != null;
        }

        private void AddPush()
        {
            if (Edit == null) return;
            SmRevit.ParamDef s = Picked("src");
            SmRevit.ParamDef t = Picked("tgt");
            if (s == null || t == null)
            {
                SetStatus("Pick a source parameter and a target parameter.", "warn");
                return;
            }
            var mapping = new Mapping(s.Name, t.Name, t.Scope, s.Storage, t.Storage);
            string before = Edit.ToText();
            string note;
            if (!SmStore.AddMapping(Edit, mapping, out note))
            {
                SetStatus(note, "bad");
                return;
            }
            RefreshPushes();
            FillParams("tgt");
            Record("add push " + s.Name + " > " + t.Name, before);
            string msg = "\"" + s.Name + "\" will push into \"" + t.Name + "\".";
            if (t.Scope == "type") msg += " It is a TYPE parameter - every element of the target type gets the value.";
            if (!string.IsNullOrEmpty(note)) msg += " " + note;
            SetStatus(msg, !string.IsNullOrEmpty(note) || t.Scope == "type" ? "warn" : "ok");
        }

        private void RefreshPushes()
        {
            List<Mapping> rows = Edit != null ? Edit.Mappings.ToList() : new List<Mapping>();
            pgrid.ItemsSource = new List<object>(rows);
            N<TextBlock>("TxtPushCount").Text = rows.Count > 0 ? rows.Count.ToString(CultureInfo.InvariantCulture) : "none yet";
            UpdateRemovePush();
        }

        private void UpdateRemovePush()
        {
            try
            {
                N<Button>("BtnRemovePush").IsEnabled = pgrid.SelectedItems.Count > 0;
            }
            catch (Exception)
            {
            }
        }

        private void RemovePushes()
        {
            if (Edit == null) return;
            var gone = new HashSet<Mapping>(pgrid.SelectedItems.OfType<Mapping>());
            if (gone.Count == 0) return;
            string before = Edit.ToText();
            Edit.Mappings = Edit.Mappings.Where(m => !gone.Contains(m)).ToList();
            RefreshPushes();
            FillParams("tgt");
            Record("remove " + gone.Count + " push(es)", before);
        }

        // ---- undo / redo (editing a template)

        private void Record(string label, string before, bool merge = false)
        {
            if (Edit == null) return;
            tplUndo.Push(label, before, Edit.ToText(), merge);
            SyncDirty();
        }

        private void SyncDirty()
        {
            if (Edit == null)
            {
                SetDirty(false);
                return;
            }
            SetDirty(Edit.ToText() != savedText);
        }

        /// <summary>Put the editor back to a snapshot, keeping the template's identity.</summary>
        private void Restore(string text)
        {
            Template t = Template.FromText(text);
            t.StorageId = Edit.StorageId;
            Edit = t;
            suspend = true;
            try
            {
                N<TextBox>("TxtName").Text = t.Name;
                N<CheckBox>("ChkClearEmpty").IsChecked = t.ClearEmpty;
            }
            finally
            {
                suspend = false;
            }
            FillCatCombo("src");
            FillCatCombo("tgt");
            RefreshPushes();
            LoadParams("src");
            LoadParams("tgt");
            SyncDirty();
        }

        private void DoUndo()
        {
            if (!editing || Edit == null) return;
            string label, state;
            if (!tplUndo.Undo(out label, out state))
            {
                SetStatus("Nothing to undo in this template.", "");
                return;
            }
            Restore(state);
            SetStatus("Undone: " + label, "warn");
        }

        private void DoRedo()
        {
            if (!editing || Edit == null) return;
            string label, state;
            if (!tplUndo.Redo(out label, out state))
            {
                SetStatus("Nothing to redo in this template.", "");
                return;
            }
            Restore(state);
            SetStatus("Redone: " + label, "warn");
        }

        private void UpdateTplUndo()
        {
            var bu = N<Button>("BtnTplUndo");
            var br = N<Button>("BtnTplRedo");
            bu.IsEnabled = editing && tplUndo.CanUndo;
            br.IsEnabled = editing && tplUndo.CanRedo;
            bu.ToolTip = tplUndo.CanUndo ? "Undo (Ctrl+Z): " + tplUndo.NextUndoLabel : "Nothing to undo";
            br.ToolTip = tplUndo.CanRedo ? "Redo (Ctrl+Y): " + tplUndo.NextRedoLabel : "Nothing to redo";
        }

        /// <summary>
        /// Ctrl+Z / Ctrl+Y undo template edits. In a search box they stay the box's own. Escape slides a previewed (not
        /// edited) template away.
        /// </summary>
        private void OnPreviewKey(object sender, KeyEventArgs args)
        {
            if (Drawer.Parked) return;                // parked: the drawer owns the keys
            if (args.Key == Key.Escape && expanded && !pinned && !editing && !(Keyboard.FocusedElement is TextBox))
            {
                ToggleSlide();
                args.Handled = true;
                return;
            }
            if (!RevoChrome.CtrlDown()) return;
            object focused = Keyboard.FocusedElement;
            if (focused is TextBox && !ReferenceEquals(focused, N<TextBox>("TxtName"))) return;
            bool shift = RevoChrome.ShiftDown();
            if (args.Key == Key.Z && !shift)
            {
                DoUndo();
                args.Handled = true;
            }
            else if (args.Key == Key.Y || (args.Key == Key.Z && shift))
            {
                DoRedo();
                args.Handled = true;
            }
            else if (args.Key == Key.S && editing && Dirty)
            {
                Save();
                args.Handled = true;
            }
        }

        // ---- save

        private void Save()
        {
            Template t = Edit;
            if (t == null) return;
            t.Name = (t.Name ?? "").Trim();
            if (t.Name.Length == 0)
            {
                SetStatus("Give the template a name.", "bad");
                return;
            }
            if (State.Templates.Any(x => x.Id != t.Id && x.Name.ToLowerInvariant() == t.Name.ToLowerInvariant()))
            {
                SetStatus("There is already a template called \"" + t.Name + "\".", "bad");
                return;
            }
            if (string.IsNullOrEmpty(t.SrcCatId) || string.IsNullOrEmpty(t.TgtCatId))
            {
                SetStatus("Choose both a source and a target category.", "bad");
                return;
            }
            if (t.Mappings.Count == 0)
            {
                SetStatus("Add at least one parameter push.", "bad");
                return;
            }
            t.Modified = SmStore.NowText();
            bool newOne = t.StorageId == null;
            Func<UIApplication, object> work = uiapp => newOne
                ? SmRevit.SaveRecords(State.Doc, "save template", creates: new List<ISmRecord> { t })
                : SmRevit.SaveRecords(State.Doc, "save template", updates: new List<ISmRecord> { t });
            State.Runner.Submit("save template", work, (result, error) =>
            {
                var rep = result as SmRevit.SaveReport;
                if (error != null || rep == null || !rep.IsDone(t))
                {
                    string why = rep != null && rep.Failed.Count > 0 ? rep.FirstReason : "see debug";
                    SetStatus("Not saved: " + why, "bad");
                    return;
                }
                Template saved = t.Copy(true);
                State.Templates = State.Templates.Where(x => x.Id != t.Id).Concat(new[] { saved }).OrderBy(x => x.Name, SmStore.Natural).ToList();
                // saved: grey the editor out again, show the saved one, highlight it in the list
                justSaved = t.Id;
                Edit = null;
                State.DataChanged();
                ClearSelection();
                if (pinned) LoadEditor(saved.Copy(true), false, false);
                else LoadEditor(null, false);         // slide the editor away
                RefreshList();
                SetStatus("Saved \"" + t.Name + "\" with " + t.Mappings.Count + " push(es) - highlighted green in the list.", "ok");
            });
        }

        // ---- duplicate / merge / delete

        private void Duplicate()
        {
            List<Template> sel = SelectedTemplates();
            if (sel.Count != 1 || !ConfirmDiscard()) return;
            Template dup = SmStore.DuplicateTemplate(sel[0], State.Templates.Select(x => x.Name));
            State.Runner.Submit("duplicate template", uiapp => SmRevit.SaveRecords(State.Doc, "duplicate template", creates: new List<ISmRecord> { dup }),
                (result, error) =>
                {
                    var rep = result as SmRevit.SaveReport;
                    if (error != null || rep == null || !rep.IsDone(dup))
                    {
                        SetStatus("Duplicate failed.", "bad");
                        return;
                    }
                    State.Templates.Add(dup);
                    Edit = null;
                    Dirty = false;
                    justSaved = dup.Id;
                    State.DataChanged();
                    ClearSelection();
                    LoadEditor(dup.Copy(true), false, false);
                    RefreshList();
                    SetStatus("Duplicated as \"" + dup.Name + "\".", "ok");
                });
        }

        private sealed class TwoReports
        {
            public SmRevit.SaveReport First, Second;
        }

        private void Merge()
        {
            List<Template> sel = SelectedTemplates();
            if (sel.Count < 2) return;
            if (sel.Select(t => t.SrcCatId + "\u0001" + t.TgtCatId).Distinct().Count() > 1)
            {
                SetStatus("Only templates for the same source and target categories can be merged.", "bad");
                return;
            }
            if (!ConfirmDiscard()) return;
            int bestIndex = Enumerable.Range(0, sel.Count).OrderByDescending(i => sel[i].Used).First();
            List<string> choices = sel.Select(t => t.Name + "   (used " + t.Used + ", " + t.Mappings.Count + " pushes)").ToList();
            PromptResult r = SmPrompt.Show(this, "Merge templates",
                "Which template should the others merge into?\nIt keeps its name; the pushes of the others are added to it.",
                ok: "Next", choices: choices, selected: bestIndex);
            if (!r.Ok || r.Index == null) return;
            Template master = sel[r.Index.Value];
            List<Template> others = sel.Where(t => t.Id != master.Id).ToList();
            Template merged;
            List<SmStore.MergeConflict> conflicts;
            try
            {
                merged = SmStore.MergeTemplates(master, others, out conflicts);
            }
            catch (ArgumentException ex)
            {
                SetStatus(ex.Message, "bad");
                return;
            }
            var otherIds = new HashSet<string>(others.Select(t => t.Id));
            List<Marriage> moving = State.Marriages.Where(m => otherIds.Contains(m.TemplateId)).ToList();
            string msg = "Merge " + others.Count + " template(s) into \"" + master.Name + "\"?\n\n\"" + master.Name + "\" will have " + merged.Mappings.Count +
                         " pushes. " + moving.Count + " marriage(s) move to it, then " + string.Join(", ", others.Select(t => "\"" + t.Name + "\"")) + " are deleted.";
            List<string> lines = null;
            if (conflicts.Count > 0)
            {
                msg += "\n\nThese target parameters are pushed by both - \"" + master.Name + "\" wins:";
                lines = conflicts.Select(c => c.Target + ": keeps \"" + c.Kept + "\", drops \"" + c.Dropped + "\"").ToList();
            }
            PromptResult r2 = SmPrompt.Show(this, "Merge templates", msg + "\n\nAre you sure you know what you are doing?", ok: "Merge", danger: true,
                                            choices: lines, selected: null);
            if (!r2.Ok) return;
            var old = moving.ToDictionary(m => m.Id, m => m.TemplateId);

            Func<UIApplication, object> work = uiapp =>
            {
                foreach (Marriage m in moving) m.TemplateId = master.Id;
                var updates = new List<ISmRecord> { merged };
                updates.AddRange(moving);
                SmRevit.SaveReport rep1 = SmRevit.SaveRecords(State.Doc, "merge templates", updates: updates);
                var failed = new HashSet<ISmRecord>(rep1.Failed.Select(f => f.Key));
                var blocked = new HashSet<string>();
                foreach (Marriage m in moving)
                {
                    if (!failed.Contains(m)) continue;
                    blocked.Add(old[m.Id]);
                    m.TemplateId = old[m.Id];
                }
                var rep2 = new SmRevit.SaveReport();
                if (rep1.IsDone(merged))
                    rep2 = SmRevit.SaveRecords(State.Doc, "merge templates - delete", deletes: others.Where(t => !blocked.Contains(t.Id)).Cast<ISmRecord>().ToList());
                return new TwoReports { First = rep1, Second = rep2 };
            };
            State.Runner.Submit("merge templates", work, (result, error) =>
            {
                if (error != null)
                {
                    Error(error);
                    if (State.Main != null) State.Main.ReloadFromModel();
                    return;
                }
                var reps = (TwoReports)result;
                if (reps.First.IsDone(merged))
                {
                    var gone = new HashSet<string>(reps.Second.Done.OfType<Template>().Select(t => t.Id));
                    State.Templates = State.Templates.Where(t => !gone.Contains(t.Id)).Select(t => t.Id == master.Id ? merged.Copy(true) : t).ToList();
                }
                var problems = reps.First.Failed.Concat(reps.Second.Failed).ToList();
                Edit = null;
                Dirty = false;
                State.DataChanged();
                LoadEditor(null, false);
                if (problems.Count > 0) SetStatus("Merged with " + problems.Count + " problem(s): " + problems[0].Value, "bad");
                else SetStatus("Merged into \"" + master.Name + "\".", "ok");
            });
        }

        private void Delete()
        {
            List<Template> sel = SelectedTemplates();
            if (sel.Count == 0) return;
            var ids = new HashSet<string>(sel.Select(t => t.Id));
            List<Marriage> usingList = State.Marriages.Where(m => ids.Contains(m.TemplateId)).ToList();
            string names = string.Join(", ", sel.Select(t => "\"" + t.Name + "\""));
            string msg, title;
            if (usingList.Count > 0)
            {
                List<Template> inUse = sel.Where(t => t.Used > 0).ToList();
                msg = inUse.Count + " of these template(s) " + (inUse.Count == 1 ? "is" : "are") + " in use by " + usingList.Count + " marriage(s):\n" +
                      string.Join(", ", inUse.Select(t => "\"" + t.Name + "\" (" + t.Used + ")")) +
                      "\n\nDeleting leaves those marriages without a template. Values already pushed stay where they are. Delete anyway?";
                title = "Template in use";
            }
            else
            {
                msg = "Delete " + names + "?";
                title = "Delete templates";
            }
            PromptResult r = SmPrompt.Show(this, title, msg, ok: "Delete", danger: true);
            if (!r.Ok) return;
            var old = usingList.ToDictionary(m => m.Id, m => m.TemplateId);

            Func<UIApplication, object> work = uiapp =>
            {
                var rep1 = new SmRevit.SaveReport();
                if (usingList.Count > 0)
                {
                    foreach (Marriage m in usingList) m.TemplateId = "";
                    rep1 = SmRevit.SaveRecords(State.Doc, "unassign templates", updates: usingList.Cast<ISmRecord>().ToList());
                }
                var failed = new HashSet<ISmRecord>(rep1.Failed.Select(f => f.Key));
                var blocked = new HashSet<string>();
                foreach (Marriage m in usingList)
                {
                    if (!failed.Contains(m)) continue;
                    blocked.Add(old[m.Id]);
                    m.TemplateId = old[m.Id];
                }
                SmRevit.SaveReport rep2 = SmRevit.SaveRecords(State.Doc, "delete templates", deletes: sel.Where(t => !blocked.Contains(t.Id)).Cast<ISmRecord>().ToList());
                return new TwoReports { First = rep1, Second = rep2 };
            };
            State.Runner.Submit("delete templates", work, (result, error) =>
            {
                if (error != null)
                {
                    Error(error);
                    return;
                }
                var reps = (TwoReports)result;
                var gone = new HashSet<string>(reps.Second.Done.OfType<Template>().Select(t => t.Id));
                State.Templates = State.Templates.Where(t => !gone.Contains(t.Id)).ToList();
                if (Edit != null && gone.Contains(Edit.Id))
                {
                    Edit = null;
                    Dirty = false;
                    LoadEditor(null, false);
                }
                State.DataChanged();
                var problems = reps.First.Failed.Concat(reps.Second.Failed).ToList();
                if (problems.Count > 0) SetStatus("Deleted " + gone.Count + "; " + problems.Count + " problem(s): " + problems[0].Value, "bad");
                else SetStatus("Deleted " + gone.Count + " template(s).", "ok");
            });
        }

        // ---- library file

        private string Folder()
        {
            string folder = State.Setting("library_folder");
            return folder.Length > 0 && Directory.Exists(folder) ? folder : "";
        }

        private void ExportLibrary()
        {
            List<Template> sel = SelectedTemplates();
            if (sel.Count == 0) sel = State.Templates.ToList();
            if (sel.Count == 0)
            {
                SetStatus("No templates to export yet.", "warn");
                return;
            }
            var dlg = new SaveFileDialog
            {
                Title = "Export Parameter Push Templates",
                Filter = "RevoBIM template library (*.txt)|*.txt|All files (*.*)|*.*",
                FileName = "RevoBIM Parameter Push Templates.txt",
            };
            if (Folder().Length > 0) dlg.InitialDirectory = Folder();
            if (dlg.ShowDialog(Win) != true) return;
            try
            {
                File.WriteAllText(dlg.FileName, SmStore.ExportTemplates(sel), new UTF8Encoding(true));
                State.Settings["library_folder"] = Path.GetDirectoryName(dlg.FileName) ?? "";
                State.SaveSettings();
                SetStatus("Exported " + sel.Count + " template(s) to " + dlg.FileName, "ok");
            }
            catch (Exception ex)
            {
                SetStatus("Export failed: " + ex.Message, "bad");
            }
        }

        private void ImportLibrary()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import Parameter Push Templates",
                Filter = "RevoBIM template library (*.txt)|*.txt|All files (*.*)|*.*",
            };
            if (Folder().Length > 0) dlg.InitialDirectory = Folder();
            if (dlg.ShowDialog(Win) != true) return;
            string text;
            try
            {
                text = File.ReadAllText(dlg.FileName, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                SetStatus("Could not read the file: " + ex.Message, "bad");
                return;
            }
            State.Settings["library_folder"] = Path.GetDirectoryName(dlg.FileName) ?? "";
            State.SaveSettings();
            List<Template> incoming = SmStore.ImportTemplates(text);
            if (incoming.Count == 0)
            {
                SetStatus("No templates found in that file.", "warn");
                return;
            }
            List<KeyValuePair<Template, string>> plan = SmStore.PlanImport(incoming, State.Templates);
            var known = new HashSet<string>(cats.Select(c => c.Id));
            var lines = new List<string>();
            foreach (KeyValuePair<Template, string> p in plan)
            {
                Template t = p.Key;
                string line = p.Value + ": " + t.Name + "   (" + t.CategoriesLabel() + ")";
                if (known.Count > 0 && (!known.Contains(t.SrcCatId) || !known.Contains(t.TgtCatId))) line += "   - category not used in this model yet";
                lines.Add(line);
            }
            PromptResult r = SmPrompt.Show(this, "Import templates",
                plan.Count + " template(s) in the file. \"update\" replaces the copy already in this model; \"rename\" is a different template with the same name.",
                ok: "Import", choices: lines, selected: null);
            if (!r.Ok) return;
            Dictionary<string, Template> byId = State.TemplatesById();
            var creates = new List<ISmRecord>();
            var updates = new List<ISmRecord>();
            foreach (KeyValuePair<Template, string> p in plan)
            {
                if (p.Value == SmStore.ImportUpdate)
                {
                    p.Key.StorageId = byId[p.Key.Id].StorageId;
                    updates.Add(p.Key);
                }
                else creates.Add(p.Key);
            }
            State.Runner.Submit("import templates", uiapp => SmRevit.SaveRecords(State.Doc, "import templates", creates: creates, updates: updates), (result, error) =>
            {
                if (error != null)
                {
                    Error(error);
                    return;
                }
                var rep = (SmRevit.SaveReport)result;
                List<Template> doneList = rep.Done.OfType<Template>().ToList();
                var doneIds = new HashSet<string>(doneList.Select(t => t.Id));
                State.Templates = State.Templates.Where(t => !doneIds.Contains(t.Id)).Concat(doneList).OrderBy(x => x.Name, SmStore.Natural).ToList();
                State.DataChanged();
                if (rep.Failed.Count > 0) SetStatus("Imported " + rep.Done.Count + "; " + rep.Failed.Count + " failed (" + rep.FirstReason + ").", "bad");
                else SetStatus("Imported " + rep.Done.Count + " template(s).", "ok");
            });
        }

        // ---- closing

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs args)
        {
            try
            {
                if (!ConfirmDiscard()) args.Cancel = true;
            }
            catch (Exception)
            {
            }
        }

        private void OnClosed(object sender, EventArgs args)
        {
            Closing = true;
            try
            {
                if (tween != null) tween.Stop();
            }
            catch (Exception)
            {
            }
            try
            {
                if (Full == null && !Drawer.Parked)
                {
                    State.Settings["tpl_list_w"] = ((int)ListW()).ToString(CultureInfo.InvariantCulture);
                    if (expanded) RememberEditW();
                    State.Settings["tpl_h"] = ((int)Win.Height).ToString(CultureInfo.InvariantCulture);
                }
                State.SaveSettings();
            }
            catch (Exception)
            {
            }
            searchLater.Stop();
            try
            {
                grid.ItemsSource = null;
                pgrid.ItemsSource = null;
            }
            catch (Exception)
            {
            }
            State.TplWin = null;
        }

        public static SmTemplatesWindow Open(SmState state, Marriage prefill)
        {
            var w = new SmTemplatesWindow(state);
            state.TplWin = w;
            try
            {
                w.Win.Owner = state.Main.Win;      // its drawer parks on its own: only prompts take their owner down with them
            }
            catch (Exception)
            {
            }
            w.RefreshList();
            try
            {
                // the main window is parked as a bar - centring on it would open half off screen
                if (state.Main != null && state.Main.Drawer.Parked) w.Win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            catch (Exception)
            {
            }
            double tx, ty;
            if (!w.DockPoint(out tx, out ty))
            {
                w.Win.Show();
                w.LoadCategories(prefill);
                return w;
            }
            // pour out of the main window's footer - the reverse of Close back to Marriages
            w.Win.Opacity = 0.0;
            w.Win.Show();
            try
            {
                w.Win.UpdateLayout();
            }
            catch (Exception)
            {
            }
            SmUi.Genie(w.Win, tx, ty, () =>
            {
                w.Win.Opacity = 1.0;
                try
                {
                    w.Win.Activate();
                }
                catch (Exception)
                {
                }
                w.LoadCategories(prefill);
            }, state.Main.Win, reverse: true);
            return w;
        }
    }
}
