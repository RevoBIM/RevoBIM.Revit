using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.StyleManager;

using static RevoBIM.Tools.StyleManager.SmCore;
using Control = System.Windows.Controls.Control;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.StyleManager
{
    /// <summary>The Style Manager window (StyleManagerWindow): ribbon of tabs, shared log, progress, APPLY / Discard.</summary>
    public sealed class SmWindow
    {
        /// <summary>The open window, so a second ribbon press brings it forward.</summary>
        public static SmWindow Current;

        public readonly Dictionary<string, object> Settings;
        public bool Busy;
        public string ProjectName = "";
        readonly SmRunner _handler;
        readonly ExternalEvent _event;
        readonly List<string> _startupErrors = new List<string>();
        readonly List<string> _logLines = new List<string>();
        int _errorCount;
        readonly SortedDictionary<string, string> _env = new SortedDictionary<string, string>(StringComparer.Ordinal);
        readonly SortedDictionary<string, string> _docInfo = new SortedDictionary<string, string>(StringComparer.Ordinal);
        public readonly Window Window;
        readonly SmDrawer _drawer;
        public readonly List<SmPanel> Panels = new List<SmPanel>();
        readonly Dictionary<string, RadioButton> _navButtons = new Dictionary<string, RadioButton>();
        SmPanel _active;
        List<SmPanel> _writtenPanels;

        /// <summary>The ribbon, grouped the way Ideate StyleManager groups it. One panel that fails is reported and skipped.</summary>
        static readonly Func<SmWindow, SmPanel>[][] NavGroups =
        {
            new Func<SmWindow, SmPanel>[] { a => new SmObjectStylePanel(a), a => new SmLinePanel(a), a => new SmLinePatternPanel(a) },
            new Func<SmWindow, SmPanel>[] { a => new SmFilledRegionPanel(a), a => new SmFillPatternPanel(a) },
            new Func<SmWindow, SmPanel>[] { a => new SmMaterialPanel(a), a => new SmAppearanceAssetPanel(a) },
            new Func<SmWindow, SmPanel>[] { a => new SmFilterPanel(a), a => new SmViewTemplatePanel(a), a => new SmViewportPanel(a), a => new SmScopeBoxPanel(a) },
            new Func<SmWindow, SmPanel>[] { a => new SmTagStylePanel(a) },
            new Func<SmWindow, SmPanel>[] { a => new SmTextPanel(a), a => new SmFontPanel(a) },
            new Func<SmWindow, SmPanel>[] { a => new SmDimensionPanel(a), a => new SmArrowheadPanel(a) },
            new Func<SmWindow, SmPanel>[] { a => new SmParameterPanel(a), a => new SmGlobalParameterPanel(a) },
        };

        public SmWindow()
        {
            Settings = LoadSettings();
            _handler = new SmRunner { Owner = this };
            _event = ExternalEvent.Create(_handler);

            SmUi.ThemeSettings = Settings;
            SmUi.ThemeMode = SettingText(Settings, "theme_mode", "follow");
            if (!SmUi.ThemeModes.Contains(SmUi.ThemeMode)) SmUi.ThemeMode = "follow";
            SmUi.ResolveTheme();
            Window = SmUi.Load<Window>("Main.xaml");
            SmUi.ApplyWindowChrome(Window);
            SmUi.RegisterThemeWindow(Window, OnThemeChanged);
            _drawer = new SmDrawer(Window) { Trace = Debug };
            Find<TextBlock>("VersionText").Text = "v" + ToolVersion;

            Find<FrameworkElement>("HeaderBar").MouseLeftButtonDown += (s, e) => Safe("on_drag", () =>
            {
                if (Busy && _drawer.Parked) return;
                try { Window.DragMove(); } catch (Exception) { }
            });
            Find<Button>("BtnLogCopy").Click += (s, e) => Safe("on_log_copy", OnLogCopy);
            Find<Button>("BtnLogSave").Click += (s, e) => Safe("on_log_save", () =>
            {
                string path = WriteLog(EnvironmentReport().Concat(_logLines), "debug");
                Log(path != null ? "Debug log saved to " + path : "Could not write the debug log to " + LogDir);
            });
            Find<Button>("BtnLogClear").Click += (s, e) => Safe("on_log_clear", () =>
            {
                _logLines.Clear();
                _errorCount = 0;
                Find<TextBox>("StatusBox").Clear();
                Find<TextBlock>("LastLogText").Text = "";
                UpdateLogBadge();
            });
            var debugBox = Find<CheckBox>("ChkDebug");
            debugBox.IsChecked = SettingBool(Settings, "show_debug", false);
            ShowLog(debugBox.IsChecked == true);
            debugBox.Checked += (s, e) => Safe("on_debug_toggled", () => OnDebugToggled(true));
            debugBox.Unchecked += (s, e) => Safe("on_debug_toggled", () => OnDebugToggled(false));
            Find<Button>("BtnClose").Click += (s, e) => Safe("on_close_click", () => Window.Close());
            Find<Button>("BtnMin").Click += (s, e) => Safe("on_minimise", () => Window.WindowState = WindowState.Minimized);
            Find<Button>("BtnMax").Click += (s, e) => Safe("on_maximise", () =>
            {
                if (_drawer.Parked)
                {
                    _drawer.Expand();
                    return;
                }
                Window.WindowState = Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            });
            Find<Button>("BtnApply").Click += (s, e) => Safe("on_apply", OnApply);
            Find<Button>("BtnDiscard").Click += (s, e) => Safe("on_discard", OnDiscard);
            Window.Closing += (s, e) => Safe("on_closing", () => OnClosing(e));
            Window.Closed += (s, e) => Safe("on_closed", OnClosed);

            // the logo easter egg: the RevoBIM wordmark in the header (first text of the title row)
            try
            {
                var header = Find<Border>("HeaderBar");
                var row = ((Grid)header.Child).Children.OfType<StackPanel>().First();
                var logo = row.Children.OfType<TextBlock>().Take(2).Cast<UIElement>().ToArray();
                EggHook.Attach(Window, () => SmUi.ThemeName, logo);
            }
            catch (Exception)
            {
            }

            var nav = Find<WrapPanel>("NavBar");
            for (int gi = 0; gi < NavGroups.Length; gi++)
            {
                var built = new List<SmPanel>();
                foreach (var make in NavGroups[gi])
                {
                    try
                    {
                        built.Add(make(this));
                    }
                    catch (Exception ex)
                    {
                        _startupErrors.Add("A tab could not be built: " + ex.Message);
                        _startupErrors.Add(ex.ToString());
                    }
                }
                if (built.Count == 0) continue;
                if (Panels.Count > 0)
                {
                    var divider = new Border { Width = 1, Margin = new Thickness(5, 5, 7, 5) };
                    divider.SetResourceReference(Border.BackgroundProperty, "Line");
                    nav.Children.Add(divider);
                }
                foreach (SmPanel panel in built)
                {
                    Panels.Add(panel);
                    nav.Children.Add(BuildNavButton(panel));
                }
            }
            if (Panels.Count == 0)
            {
                string detail = _startupErrors.Count > 0 ? string.Join("\n", _startupErrors.Take(8)) : "no reason was recorded";
                throw new Exception("No tabs could be built.\n\n" + detail);
            }
            SelectPanel(Panels[0]);

            Log(Brand + " - " + ToolName + " v" + ToolVersion + "  (build " + BuildDate + ")");
            Log(Panels.Count + " tabs across the top. Click a selected row again (or press F2) to edit it in place.");
            Log("Nothing is written to the model until you press APPLY CHANGES.");
            LogMany(_startupErrors);
        }

        // ---------------------------------------------------------------- plumbing
        public T Find<T>(string name) where T : class
        {
            return Window.FindName(name) as T;
        }

        public void StartupNote(string message)
        {
            try { _startupErrors.Add(S(message)); } catch (Exception) { }
        }

        void Safe(string name, Action body)
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                try
                {
                    Log("ERROR in " + name + ": " + ex.Message);
                    Log(ex.ToString());
                }
                catch (Exception)
                {
                }
            }
        }

        public void Show()
        {
            Window.Show();
            DebugMany(EnvironmentReport());
            SmPanel first = Panels[0];
            first.Loaded = true;
            RequestReload(first);
        }

        // ---------------------------------------------------------------- log
        void WriteLines(List<string> lines, bool debug = false)
        {
            if (lines == null || lines.Count == 0) return;
            string stamp = DateTime.Now.ToString("HH:mm:ss", Inv);
            string tag = debug ? "DBG " : "";
            var text = lines.Select(l => "[" + stamp + "] " + tag + S(l)).ToList();
            _logLines.AddRange(text);
            int dropped = SmUi.TrimLog(_logLines);
            var box = Find<TextBox>("StatusBox");
            if (box != null)
            {
                if (dropped > 0) box.Text = string.Join("\n", _logLines) + "\n";
                else box.AppendText(string.Join("\n", text) + "\n");
                if (Find<UIElement>("LogPanel").Visibility == Visibility.Visible) box.ScrollToEnd();
            }
            int errors = lines.Count(SmUi.IsErrorLine);
            if (!debug)
            {
                string last = S(lines[lines.Count - 1]).Split('\n')[0];
                var footer = Find<TextBlock>("LastLogText");
                if (footer != null && last.Trim().Length > 0)
                {
                    footer.Text = last;
                    footer.ToolTip = last;
                    footer.SetResourceReference(TextBlock.ForegroundProperty, errors > 0 ? "ErrorText" : "Soft");
                }
            }
            _errorCount += errors;
            UpdateLogBadge();
        }

        /// <summary>Repaint what code built with brushes of its own: table rows and group swatches.</summary>
        void OnThemeChanged()
        {
            foreach (SmPanel p in Panels)
            {
                if (!p.Loaded) continue;
                try
                {
                    p.RefreshTable();
                    p.UpdateMergeGroupsButton();
                }
                catch (Exception)
                {
                }
            }
            UpdatePendingUi();
            UpdateLogBadge();
            Debug("theme " + SmUi.ThemeName + " (" + SmUi.ThemeMode + ", " + SmUi.ThemeSource + ")");
        }

        void UpdateLogBadge()
        {
            try
            {
                Find<TextBlock>("LogCount").Text = _logLines.Count + " lines" + (_errorCount > 0 ? ", " + _errorCount + " error(s)" : "");
                var box = Find<CheckBox>("ChkDebug");
                if (_errorCount > 0)
                {
                    box.Content = "Debug (" + _errorCount + ")";
                    box.SetResourceReference(Control.ForegroundProperty, "ErrorText");
                }
                else
                {
                    box.Content = "Debug";
                    box.SetResourceReference(Control.ForegroundProperty, "Soft");
                }
            }
            catch (Exception)
            {
            }
        }

        public void Log(string message) { WriteLines(new List<string> { message }); }
        public void Debug(string message) { WriteLines(new List<string> { message }, true); }
        public void LogMany(IEnumerable<string> lines) { WriteLines((lines ?? Array.Empty<string>()).ToList()); }
        public void DebugMany(IEnumerable<string> lines) { WriteLines((lines ?? Array.Empty<string>()).ToList(), true); }

        public void Post(string message)
        {
            try { Window.Dispatcher.Invoke(new Action(() => Log(message))); } catch (Exception) { }
        }

        public void PostDebug(string message)
        {
            try { Window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Debug(message))); } catch (Exception) { }
        }

        /// <summary>LogMany from the Revit thread: one hop for the whole block.</summary>
        public void PostMany(IEnumerable<string> lines)
        {
            var list = (lines ?? Array.Empty<string>()).ToList();
            if (list.Count == 0) return;
            try { Window.Dispatcher.Invoke(new Action(() => LogMany(list))); } catch (Exception) { }
        }

        void ShowLog(bool visible)
        {
            Find<UIElement>("LogPanel").Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            Find<UIElement>("LastLogText").Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            if (visible)
            {
                try { Find<TextBox>("StatusBox").ScrollToEnd(); } catch (Exception) { }
            }
        }

        void OnDebugToggled(bool visible)
        {
            ShowLog(visible);
            Settings["show_debug"] = visible;
            SaveSettings(Settings);
            if (visible) DebugMany(EnvironmentReport());
        }

        /// <summary>The header Copy All puts above the log.</summary>
        List<string> EnvironmentReport()
        {
            var outList = new List<string> { "=== " + Brand + " " + ToolName + " v" + ToolVersion + " (" + BuildDate + ") ===" };
            outList.Add(SmUi.Pad("build", 18) + " " + BuildInfo());
            outList.Add(SmUi.Pad("theme", 18) + " " + SmUi.ThemeName + " (" + SmUi.ThemeMode + ", " + SmUi.ThemeSource + ")");
            foreach (var kv in _env) outList.Add(SmUi.Pad(kv.Key, 18) + " " + kv.Value);
            foreach (var kv in _docInfo) outList.Add(SmUi.Pad(kv.Key, 18) + " " + kv.Value);
            outList.Add("--- tabs ---");
            foreach (SmPanel p in Panels)
            {
                if (!p.Loaded) continue;
                var rules = new List<string>();
                try { rules = p.ActiveRuleKeys(); } catch (Exception) { }
                outList.Add(SmUi.Pad(p.TabTitle, 28) + " rows " + SmUi.Pad(p.Rows.Count.ToString(Inv), 5) + " pending " +
                            SmUi.Pad(p.PendingCount().ToString(Inv), 4) + " rules " + (rules.Count > 0 ? string.Join(",", rules) : "-"));
            }
            outList.Add("--- settings ---");
            foreach (var kv in Settings.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (kv.Key == "dup_rules") continue;
                outList.Add(SmUi.Pad(kv.Key, 18) + " " + S(kv.Value));
            }
            outList.Add("=== log ===");
            return outList;
        }

        void OnLogCopy()
        {
            string text = string.Join("\r\n", EnvironmentReport().Concat(_logLines));
            bool copied = false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Clipboard.SetDataObject(text, true);
                    copied = true;
                    break;
                }
                catch (Exception)
                {
                    System.Threading.Thread.Sleep(60);
                }
            }
            Log(copied ? "Copied " + _logLines.Count + " log lines and the environment to the clipboard."
                       : "Could not reach the clipboard - use Save instead.");
        }

        /// <summary>Revit and machine details for the Copy All header, read on the Revit thread at start-up.</summary>
        public void CaptureEnvironment(UIApplication uiapp)
        {
            try
            {
                var app = uiapp.Application;
                _env["revit"] = app.VersionName + " " + app.VersionNumber + " (" + app.VersionBuild + ")";
                _env["revit language"] = S(app.Language);
            }
            catch (Exception ex)
            {
                _env["revit"] = "unknown (" + ex.Message + ")";
            }
            try
            {
                _env[".net"] = S(Environment.Version);
                _env["os"] = S(Environment.OSVersion);
                _env["ui culture"] = CultureInfo.CurrentUICulture.Name;
            }
            catch (Exception)
            {
            }
            try
            {
                Rect area = SystemParameters.WorkArea;
                _env["work area"] = string.Format(Inv, "{0:0} x {1:0} at {2:0},{3:0}", area.Width, area.Height, area.Left, area.Top);
            }
            catch (Exception)
            {
            }
            CaptureDocument(uiapp);
        }

        void CaptureDocument(UIApplication uiapp)
        {
            Document doc;
            try { doc = uiapp.ActiveUIDocument.Document; } catch (Exception) { return; }
            try
            {
                _docInfo["document"] = S(doc.Title);
                _docInfo["workshared"] = S(doc.IsWorkshared);
                _docInfo["path"] = string.IsNullOrEmpty(doc.PathName) ? "(not saved)" : doc.PathName;
            }
            catch (Exception)
            {
            }
            try { _docInfo["cloud"] = S(doc.IsModelInCloud); } catch (Exception) { }
            try { _docInfo["length units"] = S(doc.GetUnits().GetFormatOptions(SpecTypeId.Length).GetUnitTypeId().TypeId); } catch (Exception) { }
        }

        // ---------------------------------------------------------------- progress / busy
        public void SetProgress(int done, int total, string text = "")
        {
            try
            {
                var panel = Find<UIElement>("ProgressPanel");
                if (total == 0)
                {
                    panel.Visibility = Visibility.Collapsed;
                    return;
                }
                int percent = (int)Math.Round(100.0 * Math.Max(0, Math.Min(done, total)) / total);
                panel.Visibility = Visibility.Visible;
                Find<System.Windows.Controls.ProgressBar>("ProgressBarCtl").Value = percent;
                Find<TextBlock>("ProgressPercent").Text = percent + "%";
                Find<TextBlock>("ProgressText").Text = S(text);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Progress from the Revit thread.</summary>
        public void PostProgress(int done, int total, string text = "")
        {
            try { Window.Dispatcher.Invoke(new Action(() => SetProgress(done, total, text))); } catch (Exception) { }
        }

        /// <summary>The standing warning before anything that opens or rewrites families.</summary>
        public bool ConfirmLongRun(string what)
        {
            return new SmPromptDialog(Window, "This could take some time",
                                      "This could take some time, suggest syncing before running this command.", what, "Continue", "Cancel").Show();
        }

        public void PostBusy(bool state)
        {
            try { Window.Dispatcher.Invoke(new Action(() => SetBusy(state))); } catch (Exception) { }
        }

        public void SetBusy(bool state)
        {
            Busy = state;
            if (!state) SetProgress(0, 0);
            try
            {
                Find<Button>("BtnApply").IsEnabled = !state && PendingCount() > 0;
                Find<Button>("BtnDiscard").IsEnabled = !state && PendingCount() > 0;
            }
            catch (Exception)
            {
            }
            foreach (SmPanel p in Panels)
            {
                try { p.UpdateMergeGroupsButton(); } catch (Exception) { }
                foreach (string name in new[] { "BtnRefresh", "BtnAnalyze", "BtnDupes", "BtnDupRules", "BtnMerge", "BtnDelete", "BtnExcel",
                                                "BtnUnused", "BtnRevit", "BtnRenameApply" })
                {
                    var c = p.Find<UIElement>(name);
                    if (c != null) c.IsEnabled = !state;
                }
            }
        }

        public void Queue(Action<UIApplication> fn, string label = "job")
        {
            SmPanel current = CurrentPanel();
            if (current != null) label = current.TabTitle + " / " + label;
            _handler.Enqueue(fn, label);
            ExternalEventRequest raised = _event.Raise();
            Debug("queued " + label + " (ExternalEvent.Raise -> " + raised + ")");
        }

        // ---------------------------------------------------------------- navigation
        static BitmapImage LoadIcon(string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            try
            {
                var stream = typeof(SmWindow).Assembly.GetManifestResourceStream("RevoBIM.UI.StyleManager.Icons." + file);
                if (stream == null) return null;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = stream;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>One ribbon button: icon on the left, label on the right.</summary>
        RadioButton BuildNavButton(SmPanel panel)
        {
            var button = new RadioButton { GroupName = "StyleManagerNav", Tag = panel.Key };
            try { button.Style = Window.FindResource("NavBtn") as Style; } catch (Exception) { }
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            BitmapImage icon = LoadIcon(panel.IconFile);
            if (icon != null)
            {
                content.Children.Add(new Image
                {
                    Source = icon,
                    Width = 26,
                    Height = 26,
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            content.Children.Add(new TextBlock
            {
                Text = panel.NavLabel ?? panel.TabTitle,
                FontSize = 12,
                LineHeight = 14,
                VerticalAlignment = VerticalAlignment.Center,
            });
            button.Content = content;
            button.ToolTip = panel.TabTitle;
            button.Checked += (s, e) => Safe("on_nav_checked", () =>
            {
                string key = S(((RadioButton)s).Tag);
                SmPanel p = Panels.FirstOrDefault(x => x.Key == key);
                if (p != null) ShowPanel(p);
            });
            _navButtons[panel.Key] = button;
            return button;
        }

        void SelectPanel(SmPanel panel)
        {
            RadioButton button;
            if (_navButtons.TryGetValue(panel.Key, out button) && button.IsChecked != true) button.IsChecked = true;
            else ShowPanel(panel);
        }

        void ShowPanel(SmPanel panel)
        {
            Safe("show_panel", () =>
            {
                _active = panel;
                Find<ContentControl>("TabHost").Content = panel.Root;
                Find<TextBlock>("FooterLeft").Text = panel.SummaryText();
                if (!panel.Loaded)
                {
                    panel.Loaded = true;
                    RequestReload(panel);
                }
            });
        }

        SmPanel CurrentPanel()
        {
            return _active ?? (Panels.Count > 0 ? Panels[0] : null);
        }

        public int PendingCount()
        {
            return Panels.Sum(p => p.PendingCount());
        }

        // ---------------------------------------------------------------- chrome
        void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (PendingCount() == 0) return;
            var dialog = new SmPromptDialog(Window, "Unapplied changes",
                PendingCount() + " staged change(s) have not been written to the model. Close anyway?", "", "Discard and close", "Keep editing");
            if (!dialog.Show()) e.Cancel = true;
        }

        void OnClosed()
        {
            SaveSettings(Settings);
            if (Current == this) Current = null;
            try { _event.Dispose(); } catch (Exception) { }
        }

        // ---------------------------------------------------------------- reload
        public void RequestReload(SmPanel panel = null, bool reuseUsage = false, List<SmPanel> panels = null)
        {
            SetBusy(true);
            List<SmPanel> targets;
            if (panels != null && panels.Count > 0) targets = panels.ToList();
            else if (panel != null) targets = new List<SmPanel> { panel };
            else targets = Panels.Where(p => p.Loaded).ToList();
            if (targets.Count == 0) targets = new List<SmPanel> { CurrentPanel() };
            Log("Reading " + string.Join(", ", targets.Select(p => p.TabTitle.ToLowerInvariant())) + " from the model...");
            Queue(uiapp => DoRead(uiapp, targets, reuseUsage), "_read");
        }

        void DoRead(UIApplication uiapp, List<SmPanel> targets, bool reuseUsage)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            var results = new List<Tuple<SmPanel, List<SmRow>>>();
            CaptureDocument(uiapp);
            for (int i = 0; i < targets.Count; i++)
            {
                SmPanel p = targets[i];
                PostProgress(i, targets.Count, "Reading " + p.TabTitle.ToLowerInvariant() + "...");
                DateTime started = DateTime.Now;
                try
                {
                    var rows = p.Read(doc, reuseUsage);
                    p.ReadDoc = doc;
                    results.Add(Tuple.Create(p, rows));
                    PostDebug("read " + p.TabTitle + ": " + rows.Count + " rows in " + (DateTime.Now - started).TotalSeconds.ToString("0.00", Inv) +
                              "s (reuse usage " + (reuseUsage ? "True" : "False") + ")");
                }
                catch (Exception ex)
                {
                    Post("Could not read " + p.TabTitle + ": " + ex.Message);
                    Post(ex.ToString());
                    results.Add(Tuple.Create(p, new List<SmRow>()));
                }
            }
            PostProgress(targets.Count, targets.Count, "Building the tables...");
            string projectName;
            try { projectName = doc.Title; } catch (Exception) { projectName = ""; }
            Window.Dispatcher.Invoke(new Action(() => Safe("_populate", () => Populate(results, projectName))));
        }

        void Populate(List<Tuple<SmPanel, List<SmRow>>> results, string projectName)
        {
            ProjectName = projectName;
            foreach (var r in results)
            {
                r.Item1.Populate(r.Item2);
                Log(r.Item1.TabTitle + ": " + r.Item1.SummaryText());
                DebugMany(r.Item1.DebugReport());
            }
            SmPanel current = CurrentPanel();
            if (current != null) Find<TextBlock>("FooterLeft").Text = current.SummaryText();
            Find<TextBlock>("FooterRight").Text = projectName + "  |  " + ToolName + " v" + ToolVersion;
            SetBusy(false);
        }

        // ---------------------------------------------------------------- pending
        public void UpdatePendingUi()
        {
            Safe("update_pending_ui", () =>
            {
                int count = PendingCount();
                var apply = Find<Button>("BtnApply");
                apply.IsEnabled = count > 0 && !Busy;
                Find<Button>("BtnDiscard").IsEnabled = count > 0 && !Busy;
                apply.Content = count == 0 ? "APPLY CHANGES" : "APPLY " + count + " CHANGE" + (count == 1 ? "" : "S");
                var text = Find<TextBlock>("PendingText");
                if (count > 0)
                {
                    var parts = Panels.Where(p => p.PendingCount() > 0).Select(p => p.PendingCount() + " " + p.TabTitle.ToLowerInvariant());
                    text.Text = "Staged: " + string.Join(", ", parts);
                    text.SetResourceReference(TextBlock.ForegroundProperty, "Orange");
                    Find<TextBlock>("PendingHint").Text = "Nothing has been written to the model yet. APPLY commits every tab in one transaction.";
                }
                else
                {
                    text.Text = "No pending changes";
                    text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                    Find<TextBlock>("PendingHint").Text = "Edits on every tab are held in the table until you apply them.";
                }
            });
        }

        void OnDiscard()
        {
            int count = PendingCount();
            if (count == 0) return;
            foreach (SmPanel p in Panels)
            {
                p.Discard();
                p.RefreshTable();
            }
            Log("Discarded " + count + " staged change(s). The model was never touched.");
        }

        void OnApply()
        {
            int count = PendingCount();
            if (count == 0)
            {
                Log("There is nothing staged to apply.");
                return;
            }
            if (count >= 150 && !ConfirmLongRun(count + " staged change(s) will be written in one transaction."))
            {
                Log("Apply cancelled - your changes are still staged.");
                return;
            }
            SetBusy(true);
            Log("Applying " + count + " staged change(s) in one transaction...");
            var snapshot = new List<Tuple<SmPanel, List<SmRow>, Dictionary<long, SmChange>, List<SmNewFilter>>>();
            foreach (SmPanel p in Panels)
            {
                if (p.PendingCount() == 0) continue;
                var pending = new Dictionary<long, SmChange>();
                foreach (var kv in p.Pending)
                {
                    var copy = new SmChange();
                    foreach (var c in kv.Value) copy[c.Key] = c.Value;
                    pending[kv.Key] = copy;
                }
                snapshot.Add(Tuple.Create(p, p.Rows.ToList(), pending, p.PendingNew.ToList()));
            }
            Queue(uiapp => DoApply(uiapp, snapshot), "_do_apply");
        }

        void DoApply(UIApplication uiapp, List<Tuple<SmPanel, List<SmRow>, Dictionary<long, SmChange>, List<SmNewFilter>>> snapshot)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            DateTime started = DateTime.Now;
            var allLines = new List<string>();
            var results = new List<Tuple<SmPanel, HashSet<long>>>();
            using (var trans = new Transaction(doc, "RevoBIM - Apply Style Changes"))
            {
                trans.Start();
                try
                {
                    FailureHandlingOptions opts = trans.GetFailureHandlingOptions();
                    opts.SetFailuresPreprocessor(new WarningSwallower());
                    opts.SetClearAfterRollback(true);
                    trans.SetFailureHandlingOptions(opts);
                }
                catch (Exception)
                {
                }
                PostDebug("transaction started: " + trans.GetStatus());
                try
                {
                    foreach (var s in snapshot) ModelGuard.RequireSame(s.Item1.ReadDoc, doc);
                    for (int i = 0; i < snapshot.Count; i++)
                    {
                        var s = snapshot[i];
                        PostProgress(i, snapshot.Count, "Writing " + s.Item1.TabTitle.ToLowerInvariant() + "...");
                        DateTime began = DateTime.Now;
                        SmResult r = s.Item1.Write(doc, s.Item2, s.Item3, s.Item4);
                        PostDebug("write " + s.Item1.TabTitle + ": " + s.Item3.Count + " staged row(s), " + s.Item4.Count + " new, " + r.Ids.Count +
                                  " changed in " + (DateTime.Now - began).TotalSeconds.ToString("0.00", Inv) + "s");
                        allLines.Add("--- " + s.Item1.TabTitle + " ---");
                        allLines.AddRange(r.Lines);
                        results.Add(Tuple.Create(s.Item1, new HashSet<long>(r.Ids)));
                    }
                    trans.CommitOrThrow();
                }
                catch (Exception ex)
                {
                    try { trans.RollBack(); } catch (Exception) { }
                    Post("Apply aborted, nothing was written: " + ex.Message);
                    Post(ex.ToString());
                    PostBusy(false);
                    return;
                }
            }
            double elapsed = (DateTime.Now - started).TotalSeconds;
            allLines.Insert(0, "Committed in " + elapsed.ToString("0.0", Inv) + " second(s).");
            if (SettingBool(Settings, "write_log_files", true))
            {
                string path = WriteLog(allLines, "apply");
                if (path != null) allLines.Add("Log written to " + path);
            }
            foreach (var r in results)
            {
                r.Item1.ChangedIds = r.Item2;
                r.Item1.Pending = new Dictionary<long, SmChange>();
                r.Item1.PendingNew = new List<SmNewFilter>();
            }
            _writtenPanels = results.Select(r => r.Item1).ToList();
            PostMany(allLines);
            // only the tabs that were written are read back, reusing the cached usage sweep
            Window.Dispatcher.Invoke(new Action(() => Safe("after_apply", () => RequestReload(null, true, _writtenPanels))));
        }
    }
}
