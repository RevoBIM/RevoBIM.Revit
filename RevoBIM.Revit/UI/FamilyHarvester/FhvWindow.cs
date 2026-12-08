using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FamilyHarvester;
using RevoBIM.Tools.FamilyThumbnail;
using RevoBIM.UI.FamilyThumbnail;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace RevoBIM.UI.FamilyHarvester
{
    /// <summary>
    /// The Family Harvester window. Page 1: every family of the model in a tick tree grouped like Transfer Single's (nothing
    /// ticked to start with; system families are never ticked by All). Compare then builds page 2: a preview of what the
    /// mirror will add, update and delete in the repository, then the run.
    /// Built on Family Thumbnail's chrome (theme, shrink drawer, logo). Modal inside the command, so every Revit call made
    /// from the timer ticks is in API context. One item per tick, with a tick in between so "Working..." paints first.
    /// </summary>
    internal sealed class FhvWindow : FtChromeWindow
    {
        private const string Layout = "RevoBIM.UI.FamilyHarvester.Layouts.HarvesterWindow.xaml";
        private const int TickMs = 40;
        private static readonly double[] Widths = { 26, 88, 180, -1, 120, 72, 190, 110 };

        private sealed class Row
        {
            public PlanItem Item;
            public Border Border;
            public TextBlock Glyph;
            public TextBlock[] Texts; // action, category, family, version, size, reason, status
        }

        private readonly FhvSession session;
        private readonly FhvTree tree;
        private bool onPlanPage;
        private readonly List<Row> rows = new List<Row>();
        private readonly DispatcherTimer timer;
        private List<Row> queue = new List<Row>();
        private int index;
        private int phase;
        private int done;
        private int failed;
        private bool running;
        private bool finished;
        private bool cancel;
        private bool closeWhenStopped;

        private FhvWindow(UIApplication uiapp, FhvSession session, string themeMode)
            : base(uiapp, Layout, themeMode, true, FhvCore.Version)
        {
            this.session = session;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TickMs) };
            timer.Tick += OnTick;

            Get<TextBlock>("tbSource").Text = session.Doc.Title;
            Get<Button>("btnSettings").Click += (a, b) => OnSettings();
            Get<Button>("btnOpenRepo").Click += (a, b) => OnOpenRepo();
            Get<Button>("btnSetup").Click += (a, b) => OnSetup();
            Get<Button>("btnCompare").Click += (a, b) => OnCompare();
            Get<Button>("btnBack").Click += (a, b) => OnBack();
            Get<Button>("btnTheme").Click += (a, b) => ApplyExtraBrushes(); // after the chrome's own handler
            Win.Activated += (a, b) => ApplyExtraBrushes();
            ApplyExtraBrushes();

            tree = new FhvTree(Get<System.Windows.Controls.TreeView>("FamilyTree"), Get<TextBlock>("tbTreeEmpty"), OnTicksChanged);
            var search = Get<System.Windows.Controls.TextBox>("tbSearch");
            search.TextChanged += (a, b) =>
            {
                Get<TextBlock>("tbSearchHint").Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                tree.Rebuild(search.Text);
            };
            Get<Button>("btnAll").Click += (a, b) => tree.SetVisible(true);
            Get<Button>("btnNone").Click += (a, b) => tree.SetVisible(false);
            Get<Button>("btnExpand").Click += (a, b) => tree.ExpandAll(true);
            Get<Button>("btnCollapse").Click += (a, b) => tree.ExpandAll(false);
            Get<Button>("btnTicked").Click += (a, b) =>
            {
                tree.SetOnlyTicked(!tree.OnlyTicked, search.Text);
                Get<Button>("btnTicked").Content = tree.OnlyTicked ? "Show all" : "Ticked";
            };
            Get<CheckBox>("cbShowUnchanged").Click += (a, b) => ApplyFilter();
            Get<CheckBox>("cbForceAll").Click += (a, b) => OnForceAll();
            Get<Button>("btnSync").Click += (a, b) => OnSync();
            Get<Button>("btnClose").Click += (a, b) => RequestClose();
            Get<Button>("btnDebug").Click += (a, b) => OnDebug();
            Win.Closing += (a, e) =>
            {
                if (!running) return;
                e.Cancel = true; // never close mid-family: stop, write the manifest, then close
                cancel = true;
                closeWhenStopped = true;
                SetStatus("Stopping after the current family, then closing...", "bOrange");
            };
            tree.SetFamilies(session.Sources, "");
            ShowRepo();
            ShowPage(false);
        }

        // ---- the family list (page 1) ------------------------------------------------------------------

        /// <summary>The two discipline colours Family Thumbnail's palette lacks (Transfer Single's purple and teal).</summary>
        private void ApplyExtraBrushes()
        {
            bool dark = IsDark();
            Win.Resources["bPurple"] = FtUi.BrushFromHex(dark ? "#B48EF0" : "#7A4FC4");
            Win.Resources["bTeal"] = FtUi.BrushFromHex(dark ? "#3FC1C9" : "#17858C");
        }

        private void ShowRepo()
        {
            var repo = Get<TextBlock>("tbRepo");
            repo.Text = session.Settings.RepositoryPath;
            repo.ToolTip = session.Settings.RepositoryPath;
        }

        private void ShowPage(bool plan)
        {
            onPlanPage = plan;
            Visibility planVis = plan ? Visibility.Visible : Visibility.Collapsed;
            Get<FrameworkElement>("FamiliesPage").Visibility = plan ? Visibility.Collapsed : Visibility.Visible;
            foreach (string name in new[] { "PlanTop", "PlanCard", "PlanProgress", "btnBack", "btnSync" })
                Get<FrameworkElement>(name).Visibility = planVis;
            Get<Button>("btnCompare").Visibility = plan ? Visibility.Collapsed : Visibility.Visible;
            if (!plan) OnTicksChanged();
        }

        private void OnTicksChanged()
        {
            int ticked = tree.Ticked;
            int system = session.Sources.Count(s => s.IsSystem);
            Get<TextBlock>("tbTicked").Text = ticked + " of " + tree.Total + " families ticked"
                + (system > 0 ? "   |   " + system + " in System Families folders, left out by All" : "");
            Get<Button>("btnCompare").IsEnabled = ticked > 0;
            if (onPlanPage) return;
            SetStatus(tree.Total == 0 ? "This model has no editable loadable families."
                : ticked == 0 ? "Tick the families to harvest, then Compare."
                : ticked + (ticked == 1 ? " family" : " families") + " ticked. Compare shows what would change; nothing is written yet.", "bMuted");
        }

        private void OnCompare()
        {
            if (running || finished || tree.Ticked == 0) return;
            if (Rebuild()) ShowPage(true);
        }

        private void OnBack()
        {
            if (running || finished) return;
            ShowPage(false);
        }

        // ---- the plan ----------------------------------------------------------------------------------

        /// <summary>Deletes are listed first so they get looked at.</summary>
        private static int Rank(PlanAction action)
        {
            switch (action)
            {
                case PlanAction.Delete: return 0;
                case PlanAction.Add: return 1;
                case PlanAction.Update: return 2;
                default: return 3;
            }
        }

        private void LoadPlan()
        {
            HarvestPlan plan = session.Plan;
            var list = Get<StackPanel>("PlanList");
            list.Children.Clear();
            rows.Clear();
            foreach (PlanItem item in plan.Items.OrderBy(i => Rank(i.Action)).ThenBy(i => i.RelativePath, StringComparer.OrdinalIgnoreCase))
                AddRow(list, item);

            ShowRepo();
            Get<TextBlock>("tbAdd").Text = plan.Count(PlanAction.Add).ToString();
            Get<TextBlock>("tbUpdate").Text = plan.Count(PlanAction.Update).ToString();
            Get<TextBlock>("tbDelete").Text = plan.Count(PlanAction.Delete).ToString();
            Get<TextBlock>("tbSame").Text = plan.Count(PlanAction.Unchanged).ToString();

            var panel = Get<Border>("WarningPanel");
            if (plan.Warnings.Count > 0)
            {
                Get<TextBlock>("tbWarnings").Text = string.Join(Environment.NewLine, plan.Warnings.Select(w => "⚠  " + w));
                panel.Visibility = Visibility.Visible;
            }
            else panel.Visibility = Visibility.Collapsed;

            int work = Work().Count;
            Get<Button>("btnSync").IsEnabled = work > 0;
            SetStatus(work == 0
                ? "The repository already holds the ticked families as they are in the model. Nothing to do."
                : work + " change(s) ready. Review them, then Synchronise.", "bMuted");
            ApplyFilter();
            SetProgress();
        }

        private List<Row> Work() { return rows.Where(r => r.Item.Action != PlanAction.Unchanged).ToList(); }

        private void AddRow(StackPanel list, PlanItem item)
        {
            var border = new Border { CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(10, 6, 10, 6) };
            var grid = new Grid();
            foreach (double width in Widths)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });

            var glyph = new TextBlock
            {
                Text = GlyphOf(item.Action),
                FontWeight = FontWeights.Bold,
                FontFamily = new FontFamily("Segoe UI Symbol"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);

            var blocks = new TextBlock[7];
            for (int i = 0; i < blocks.Length; i++)
            {
                var block = new TextBlock
                {
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(block, i + 1);
                grid.Children.Add(block);
                blocks[i] = block;
            }
            border.Child = grid;
            list.Children.Add(border);
            var row = new Row { Item = item, Border = border, Glyph = glyph, Texts = blocks };
            rows.Add(row);
            Refresh(row);
        }

        private static string GlyphOf(PlanAction action)
        {
            switch (action)
            {
                case PlanAction.Add: return "+";
                case PlanAction.Update: return "↻";
                case PlanAction.Delete: return "✕";
                default: return "=";
            }
        }

        private static string GlyphBrush(PlanAction action)
        {
            switch (action)
            {
                case PlanAction.Add: return "bGreen";
                case PlanAction.Update: return "bBlue";
                case PlanAction.Delete: return "bRed";
                default: return "bMuted";
            }
        }

        private static string VersionText(PlanItem item)
        {
            string old = item.Previous?.Version;
            if (item.Action == PlanAction.Delete || item.Action == PlanAction.Unchanged) return old ?? "";
            return string.IsNullOrEmpty(old) || old == item.NewVersion ? item.NewVersion : old + "  →  " + item.NewVersion;
        }

        private static string SizeText(long bytes)
        {
            if (bytes < 0) return "";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0") + " KB";
            return (bytes / (1024.0 * 1024.0)).ToString("0.0") + " MB";
        }

        /// <summary>Writes one row from its item: texts, tooltips and the state colours.</summary>
        private void Refresh(Row row)
        {
            PlanItem item = row.Item;
            string status;
            switch (item.Status)
            {
                case ItemStatus.Working: status = "Working..."; break;
                case ItemStatus.Done: status = item.Notes.Count > 0 ? "Done (notes)" : "Done"; break;
                case ItemStatus.Failed: status = "Failed"; break;
                default: status = ""; break;
            }
            string statusTip = item.Error ?? (item.Notes.Count > 0 ? string.Join("\n", item.Notes) : status);
            string family = item.Source != null ? item.Source.Name : Path.GetFileNameWithoutExtension(item.RelativePath);
            string[] texts =
            {
                item.Action.ToString(), item.Source != null ? item.Source.Category : Path.GetDirectoryName(item.RelativePath) ?? "", family,
                VersionText(item), SizeText(item.ExistingSizeBytes), item.Reason ?? "", status,
            };
            string[] tips = { null, Path.GetDirectoryName(item.RelativePath), item.RelativePath, null, null, null, statusTip };
            for (int i = 0; i < texts.Length; i++)
            {
                row.Texts[i].Text = texts[i];
                row.Texts[i].ToolTip = string.IsNullOrEmpty(tips[i] ?? texts[i]) ? null : tips[i] ?? texts[i];
            }

            string key = item.Status == ItemStatus.Working ? "bSelect" : item.Status == ItemStatus.Done ? "bGreen"
                : item.Status == ItemStatus.Failed ? "bRed" : "bField";
            row.Border.SetResourceReference(Border.BackgroundProperty, key);
            bool coloured = item.Status == ItemStatus.Done || item.Status == ItemStatus.Failed;
            foreach (TextBlock block in row.Texts)
            {
                if (coloured) block.Foreground = Brushes.White;
                else block.ClearValue(TextBlock.ForegroundProperty);
                block.FontWeight = item.Status == ItemStatus.Working || item.Status == ItemStatus.Done ? FontWeights.SemiBold : FontWeights.Normal;
            }
            if (coloured) row.Glyph.Foreground = Brushes.White;
            else row.Glyph.SetResourceReference(TextBlock.ForegroundProperty, GlyphBrush(item.Action));
            if (item.Status == ItemStatus.Working)
            {
                try { row.Border.BringIntoView(); }
                catch (Exception err) { FtCore.Swallowed("harvester.bring_into_view", err); }
            }
        }

        private void ApplyFilter()
        {
            bool all = Get<CheckBox>("cbShowUnchanged").IsChecked == true;
            foreach (Row row in rows)
                row.Border.Visibility = all || row.Item.Action != PlanAction.Unchanged ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool Rebuild()
        {
            try
            {
                session.BuildPlan();
                LoadPlan();
                return true;
            }
            catch (Exception err)
            {
                FhvCore.Log("rebuild failed: " + err);
                MessageBox.Show(Win, err.Message, "Family Harvester", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        // ---- options -----------------------------------------------------------------------------------

        private void OnSettings()
        {
            if (running) return;
            FtFlow.OpenSettings(Uiapp, Win); // modal: returns when Family Thumbnail's Settings window closes
            session.ReloadThumbnailSettings();
            FhvCore.Log("thumbnail settings reloaded from the harvester window");
            if (!finished) SetStatus("Thumbnail settings reloaded", "bMuted");
        }

        private void OnOpenRepo()
        {
            try
            {
                string path = session.Settings.RepositoryPath;
                if (Directory.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.open_repo", err);
            }
        }

        /// <summary>The setup window again. The stamp parameters are part of what is compared, so the model is read again; ticks are kept.</summary>
        private void OnSetup()
        {
            if (running || finished) return;
            if (!FhvSetupWindow.Open(Uiapp, session.Settings, false, Win)) return;
            try
            {
                var ticked = new HashSet<string>(session.Sources.Where(s => s.Checked).Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
                session.ReloadThumbnailSettings();
                session.Scan();
                foreach (SourceFamily s in session.Sources) s.Checked = ticked.Contains(s.Name);
                tree.SetFamilies(session.Sources, Get<System.Windows.Controls.TextBox>("tbSearch").Text);
                ShowRepo();
                if (onPlanPage)
                {
                    if (tree.Ticked == 0 || !Rebuild()) ShowPage(false);
                }
                else OnTicksChanged();
            }
            catch (Exception err)
            {
                FhvCore.Log("setup reload failed: " + err);
                MessageBox.Show(Win, err.Message, "Family Harvester", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnForceAll()
        {
            if (running || finished) return;
            session.Settings.ForceRepublishAll = Get<CheckBox>("cbForceAll").IsChecked == true;
            Rebuild();
        }

        /// <summary>The repository folder picker; null when cancelled.</summary>
        public static string PickFolder(string start)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
                   {
                       Description = "Choose the family repository folder (inside your Desktop Connector project).",
                       ShowNewFolderButton = true,
                   })
            {
                if (!string.IsNullOrEmpty(start) && Directory.Exists(start)) dialog.SelectedPath = start;
                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.SelectedPath : null;
            }
        }

        // ---- progress / status -------------------------------------------------------------------------

        private void SetProgress()
        {
            int total = running || finished ? queue.Count : Work().Count;
            ColumnDefinitionCollection columns = Get<Grid>("barGrid").ColumnDefinitions;
            columns[0].Width = new GridLength(done + failed, GridUnitType.Star);
            columns[1].Width = new GridLength(Math.Max(total - done - failed, running || finished ? 0 : 1), GridUnitType.Star);
            string text = done + " of " + total + " completed";
            if (failed > 0) text += "  (" + failed + " failed)";
            Get<TextBlock>("tbProgress").Text = text;
        }

        private void SetStatus(string text, string brushKey)
        {
            var status = Get<TextBlock>("tbStatus");
            status.Text = text;
            status.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        }

        // ---- the run -----------------------------------------------------------------------------------

        private void OnSync()
        {
            if (running || finished) return;
            // Adds and updates first, deletes last: a failed publish never leaves a gap.
            queue = Work().OrderBy(r => r.Item.Action == PlanAction.Delete ? 1 : 0).ToList();
            if (queue.Count == 0) return;

            int deletes = queue.Count(r => r.Item.Action == PlanAction.Delete);
            if (deletes > 0 &&
                MessageBox.Show(Win,
                    deletes + " file(s) will be permanently deleted from the repository, and from ACC once Desktop Connector syncs.\n\nContinue?",
                    "Family Harvester", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            try
            {
                session.BeginRun();
            }
            catch (Exception err)
            {
                FhvCore.Log("begin run failed: " + err);
                MessageBox.Show(Win, "Could not start: " + err.Message, "Family Harvester", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            running = true;
            foreach (string name in new[] { "btnSync", "btnSetup", "btnSettings", "btnBack" }) Get<Button>(name).IsEnabled = false;
            Get<CheckBox>("cbForceAll").IsEnabled = false;
            Get<Button>("btnClose").Content = "Stop";
            SetProgress();
            SetStatus("Synchronising...", "bOrange");
            timer.Start();
        }

        private void OnTick(object sender, EventArgs args)
        {
            timer.Stop();
            if (cancel || index >= queue.Count)
            {
                Finish();
                return;
            }
            Row row = queue[index];
            if (phase == 0)
            {
                row.Item.Status = ItemStatus.Working;
                Refresh(row);
                SetStatus((row.Item.Action == PlanAction.Delete ? "Deleting " : "Publishing ") + row.Texts[2].Text + "...", "bOrange");
                phase = 1; // let the window paint "Working..." before the family is opened
                timer.Start();
                return;
            }
            session.Execute(row.Item); // catches its own errors onto the item
            if (row.Item.Status == ItemStatus.Failed) failed++;
            else done++;
            Refresh(row);
            index++;
            phase = 0;
            SetProgress();
            timer.Start();
        }

        private void Finish()
        {
            bool stopped = cancel && index < queue.Count;
            string summary;
            bool manifestOk = true;
            try
            {
                summary = session.EndRun(stopped);
            }
            catch (Exception err)
            {
                manifestOk = false;
                FhvCore.Log("end run failed: " + err);
                summary = "The run finished, but the manifest could not be written: " + err.Message;
            }
            running = false;
            finished = true;
            var close = Get<Button>("btnClose");
            close.Content = "Close";
            close.IsEnabled = true;
            Get<Button>("btnSync").Content = "Finished";
            Get<Button>("btnSettings").IsEnabled = true;
            SetStatus(summary, !manifestOk ? "bRed" : stopped || failed > 0 ? "bOrange" : "bGreen");
            FhvCore.FlushLog();
            if (closeWhenStopped) Win.Close();
            else if (!stopped && manifestOk) OpenRepoParent();
        }

        /// <summary>After a completed run: Explorer on the folder the repository sits in, the repository selected.</summary>
        private void OpenRepoParent()
        {
            try
            {
                string repo = (session.Settings.RepositoryPath ?? "").TrimEnd('\\', '/');
                if (!Directory.Exists(repo)) return;
                string parent = Path.GetDirectoryName(repo);
                Process.Start("explorer.exe", string.IsNullOrEmpty(parent) ? "\"" + repo + "\"" : "/select,\"" + repo + "\"");
                FhvCore.Log("opened " + (string.IsNullOrEmpty(parent) ? repo : parent));
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.open_parent", err);
            }
        }

        // ---- debug -------------------------------------------------------------------------------------

        private void OnDebug()
        {
            string path = FhvCore.FlushLog();
            SetStatus(path != null ? "Debug log saved: " + path : "The debug log could not be saved", path != null ? "bGreen" : "bRed");
        }

        // ---- closing -----------------------------------------------------------------------------------

        public override void RequestClose()
        {
            if (running)
            {
                cancel = true;
                Get<Button>("btnClose").IsEnabled = false;
                SetStatus("Stopping after the current family...", "bOrange");
                return;
            }
            Win.Close();
        }

        // ---- the command's flow ------------------------------------------------------------------------

        /// <summary>Run in the family container model: setup on the first run, scan, then the window.</summary>
        public static void Run(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            string title = "none";
            try
            {
                if (uidoc != null) title = uidoc.Document.Title + (uidoc.Document.IsFamilyDocument ? " (family)" : " (project)");
            }
            catch (Exception)
            {
            }
            FhvCore.BeginLog(uiapp.Application.VersionNumber, title);
            try
            {
                if (uidoc == null || uidoc.Document.IsFamilyDocument)
                {
                    FtPromptWindow.ShowMessage(uiapp, "Family Harvester",
                        "Open the family container model (a project, not a family) and run Family Harvester again.", null, null, false, null);
                    return;
                }

                FhvSettings settings = FhvSettings.Load();
                if (string.IsNullOrWhiteSpace(settings.RepositoryPath) || !Directory.Exists(settings.RepositoryPath))
                {
                    // first run, or the repository has gone: the setup window, saved before anything else happens
                    FhvCore.Log("no repository ('" + settings.RepositoryPath + "'): setup first");
                    if (!FhvSetupWindow.Open(uiapp, settings, true, null)) return;
                }

                var session = new FhvSession(uiapp, uidoc.Document, settings);
                session.Scan(); // nothing is ticked yet; the plan is built by Compare
                new FhvWindow(uiapp, session, session.Thumbnail.ThemeMode).Show(null);
            }
            finally
            {
                FhvCore.FlushLog();
            }
        }

        /// <summary>Shows a failure and stores the same text, so a blank window is never the only symptom.</summary>
        public static void Report(Exception err)
        {
            string text = "Family Harvester stopped:\n\n" + err + "\n\nLog:\n" + string.Join("\n", FtCore.LogSnapshot());
            FhvCore.Log("FAILED: " + err);
            FhvCore.FlushLog();
            try
            {
                Directory.CreateDirectory(FtCore.DataDir());
                File.WriteAllText(FhvCore.ErrorPath(), text + "\n\n" + FtCore.BuildInfo(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                new TaskDialog("RevoBIM Family Harvester")
                {
                    MainInstruction = "Family Harvester could not run",
                    MainContent = err.Message + "\n\nDetails: " + FhvCore.ErrorPath(),
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
