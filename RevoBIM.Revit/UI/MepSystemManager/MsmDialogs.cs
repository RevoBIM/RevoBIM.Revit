using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.Tools.MepSystemManager;

using Grid = System.Windows.Controls.Grid;

namespace RevoBIM.UI.MepSystemManager
{
    /// <summary>The common frame of the modal dialogs: layout, chrome, header text.</summary>
    public abstract class MsmDialogBase
    {
        protected readonly Window W;
        protected readonly MsmSettings Settings;

        protected MsmDialogBase(Window owner, MsmSettings settings, string layout)
        {
            Settings = new MsmSettings(new Dictionary<string, string>(settings.Base), settings.Domain);
            W = MsmUi.LoadWindow(layout, Settings.Get("theme", "auto"));
            if (owner != null)
            {
                try
                {
                    W.Owner = owner;
                }
                catch (Exception)
                {
                }
            }
            E<TextBlock>("VersionText").Text = "v" + MsmCore.Version;
            MsmUi.LoadIcon(E<Image>("Logo"));
            new MsmUi.WindowChrome(W, E<FrameworkElement>("HeaderBar"), null, null, E<Button>("BtnClose"), false);
        }

        protected T E<T>(string name) where T : class
        {
            return W.FindName(name) as T;
        }

        /// <summary>A handler that reports its own failure instead of reading as a dead button.</summary>
        protected RoutedEventHandler Safe(Action action, string where, Action<string> onError = null)
        {
            return (s, a) =>
            {
                try
                {
                    action();
                }
                catch (Exception error)
                {
                    MsmUi.Log("handler " + where + " failed:\n" + error);
                    if (onError != null) onError(where + " failed - see " + MsmUi.LogPath());
                }
            };
        }
    }

    /// <summary>The settings window (msm_settings.SettingsDialog). Nothing is saved until Apply.</summary>
    public sealed class MsmSettingsDialog : MsmDialogBase
    {
        public static readonly string[][] Scopes = { new[] { "project", "Whole project" }, new[] { "view", "Active view only" } };
        public static readonly string[][] IsolateWhat =
        {
            new[] { "pipes", "The selected rows only" }, new[] { "fittings", "The rows + connected fittings and accessories" },
            new[] { "systems", "Whole systems (containment: whole runs)" },
        };
        public static readonly string[][] Themes = { new[] { "auto", "Auto - follow Revit's canvas" }, new[] { "dark", "Dark" }, new[] { "light", "Light" } };
        public static readonly string[][] Results = { new[] { "issues", "Only if something needs a look" }, new[] { "always", "Always" }, new[] { "never", "Never" } };
        private const string SystemName = "<the system's own name>";
        private const string RunName = "<the run it belongs to>";

        private readonly string[][] groupBy;
        private readonly string[][] groupParams;
        private readonly string[][] systemFrom;
        private readonly List<CheckBox> retainBoxes = new List<CheckBox>();
        private bool saved;

        public MsmSettingsDialog(Window owner, MsmSettings settings, IList<string> paramNames, IList<string> allParamNames)
            : base(owner, settings, "MsmSettings.xaml")
        {
            string domain = settings.Domain;
            MsmDomainInfo info = MsmCore.Info(domain);
            groupBy = info.GroupOptions;
            E<TextBlock>("SubTitle").Text = info.Tab + " Settings";
            bool cont = domain == "cont";
            E<TextBlock>("LblGroupBy").Text = cont ? "Service type from" : "Group services by";
            E<TextBlock>("LblSystemFrom").Text = cont ? "Run from" : "System number from";
            E<CheckBox>("ChkSType").Content = info.TypeWord;
            E<CheckBox>("ChkSSystem").Content = info.SystemWord;
            E<TextBlock>("ChangeTitle").Text = "Change " + info.TypeWord.ToLowerInvariant();
            E<CheckBox>("ChkFittings").Content = "Swap fittings to " + info.SwapSource;
            E<CheckBox>("ChkKeepSize").Content = "Keep each " + info.Single + "'s size";

            MsmSettings s = Settings;
            MsmUi.Fill(E<ComboBox>("CmbGroupBy"), groupBy, s.Get("group_by"));
            groupParams = allParamNames.Select(n => new[] { n, n }).ToArray();
            MsmUi.Fill(E<ComboBox>("CmbGroupParam"), groupParams.Length > 0 ? groupParams : new[] { new[] { "", "(no parameters found)" } }, s.Get("group_param"));
            systemFrom = new[] { new[] { "", cont ? RunName : SystemName } }.Concat(allParamNames.Select(n => new[] { n, n })).ToArray();
            MsmUi.Fill(E<ComboBox>("CmbSystemFrom"), systemFrom, s.Get("system_from"));
            MsmUi.Fill(E<ComboBox>("CmbSScope"), Scopes, s.Get("scope"));
            MsmUi.Fill(E<ComboBox>("CmbIsolateWhat"), IsolateWhat, s.Get("isolate_what"));
            MsmUi.Fill(E<ComboBox>("CmbTheme"), Themes, s.Get("theme"));
            MsmUi.Fill(E<ComboBox>("CmbResults"), Results, s.Get("show_results"));
            E<CheckBox>("ChkLinked").IsChecked = MsmCore.ToBool(s.Get("lookup_linked", "0"));
            MsmUi.Fill(E<ComboBox>("CmbFittingMode"), MsmCore.FittingModes, s.Get("fitting_mode"));
            E<TextBox>("TxtAccessoryParams").Text = s.Get("accessory_params", "");
            E<CheckBox>("ChkDisconnect").IsChecked = MsmCore.ToBool(s.Get("allow_disconnect"));
            E<CheckBox>("ChkSSystem").IsChecked = MsmCore.ToBool(s.Get("split_system"));
            E<CheckBox>("ChkSType").IsChecked = MsmCore.ToBool(s.Get("split_type"));
            E<CheckBox>("ChkSSize").IsChecked = MsmCore.ToBool(s.Get("split_size"));
            E<CheckBox>("ChkZoom").IsChecked = MsmCore.ToBool(s.Get("isolate_zoom"));
            E<CheckBox>("ChkSectionBox").IsChecked = MsmCore.ToBool(s.Get("isolate_section_box"));
            E<TextBox>("TxtMargin").Text = s.Get("section_margin_mm", "300");
            E<CheckBox>("ChkSelect").IsChecked = MsmCore.ToBool(s.Get("isolate_select"));
            E<CheckBox>("ChkFittings").IsChecked = MsmCore.ToBool(s.Get("swap_fittings"));
            E<CheckBox>("ChkKeepSize").IsChecked = MsmCore.ToBool(s.Get("keep_size"));

            E<ComboBox>("CmbGroupBy").SelectionChanged += (a, b) => SyncGroupParam();
            E<ComboBox>("CmbTheme").SelectionChanged += (a, b) => MsmUi.Apply(W, MsmUi.Picked(E<ComboBox>("CmbTheme"), Themes));
            SyncGroupParam();

            var retained = new HashSet<string>(MsmCore.SplitList(s.Get("retain")));
            var names = paramNames.Concat(retained).Distinct().OrderBy(n => new NatKey(n)).ToList();
            var host = E<Panel>("RetainHost");
            foreach (string name in names)
            {
                var box = new CheckBox { Content = name, Tag = name, Margin = new Thickness(0, 3, 0, 3), IsChecked = retained.Contains(name) };
                box.Checked += (a, b) => CountRetained();
                box.Unchecked += (a, b) => CountRetained();
                host.Children.Add(box);
                retainBoxes.Add(box);
            }
            E<TextBox>("TxtRetainSearch").TextChanged += (a, b) =>
            {
                string text = E<TextBox>("TxtRetainSearch").Text;
                foreach (CheckBox box in retainBoxes)
                    box.Visibility = MsmCore.KeywordMatch((string)box.Tag, text) ? Visibility.Visible : Visibility.Collapsed;
            };
            E<Button>("BtnRetainAll").Click += Safe(() => TickShown(true), "All");
            E<Button>("BtnRetainNone").Click += Safe(() => TickShown(false), "None");
            CountRetained();
            E<Button>("BtnCancel").Click += (a, b) => W.Close();
            E<Button>("BtnApply").Click += Safe(Apply, "Apply", SetStatus);
        }

        private void SetStatus(string text)
        {
            var status = E<TextBlock>("StatusText");
            if (status != null) status.Text = text;
        }

        private void SyncGroupParam()
        {
            E<ComboBox>("CmbGroupParam").IsEnabled = MsmUi.Picked(E<ComboBox>("CmbGroupBy"), groupBy) == "param";
        }

        private void TickShown(bool state)
        {
            foreach (CheckBox box in retainBoxes)
                if (box.Visibility == Visibility.Visible) box.IsChecked = state;
            CountRetained();
        }

        private void CountRetained()
        {
            E<TextBlock>("RetainCount").Text = retainBoxes.Count(b => b.IsChecked == true) + " of " + retainBoxes.Count + " ticked";
        }

        private void Apply()
        {
            MsmSettings s = Settings;
            s["group_by"] = MsmUi.Picked(E<ComboBox>("CmbGroupBy"), groupBy);
            if (groupParams.Length > 0) s["group_param"] = MsmUi.Picked(E<ComboBox>("CmbGroupParam"), groupParams);
            s["system_from"] = MsmUi.Picked(E<ComboBox>("CmbSystemFrom"), systemFrom);
            s["scope"] = MsmUi.Picked(E<ComboBox>("CmbSScope"), Scopes);
            s["isolate_what"] = MsmUi.Picked(E<ComboBox>("CmbIsolateWhat"), IsolateWhat);
            s["theme"] = MsmUi.Picked(E<ComboBox>("CmbTheme"), Themes);
            s["show_results"] = MsmUi.Picked(E<ComboBox>("CmbResults"), Results);
            s["lookup_linked"] = MsmCore.FromBool(E<CheckBox>("ChkLinked").IsChecked == true);
            s["fitting_mode"] = MsmUi.Picked(E<ComboBox>("CmbFittingMode"), MsmCore.FittingModes);
            s["accessory_params"] = string.Join(", ", MsmCore.SplitList(E<TextBox>("TxtAccessoryParams").Text));
            s["allow_disconnect"] = MsmCore.FromBool(E<CheckBox>("ChkDisconnect").IsChecked == true);
            s["split_system"] = MsmCore.FromBool(E<CheckBox>("ChkSSystem").IsChecked == true);
            s["split_type"] = MsmCore.FromBool(E<CheckBox>("ChkSType").IsChecked == true);
            s["split_size"] = MsmCore.FromBool(E<CheckBox>("ChkSSize").IsChecked == true);
            s["isolate_zoom"] = MsmCore.FromBool(E<CheckBox>("ChkZoom").IsChecked == true);
            s["isolate_section_box"] = MsmCore.FromBool(E<CheckBox>("ChkSectionBox").IsChecked == true);
            double margin = MsmCore.ToFloat(E<TextBox>("TxtMargin").Text, double.NaN);
            if (double.IsNaN(margin) || margin < 0)
            {
                SetStatus("The section box margin has to be a number of mm.");
                return;
            }
            s["section_margin_mm"] = MsmCore.FormatSize(margin);
            s["isolate_select"] = MsmCore.FromBool(E<CheckBox>("ChkSelect").IsChecked == true);
            s["swap_fittings"] = MsmCore.FromBool(E<CheckBox>("ChkFittings").IsChecked == true);
            s["keep_size"] = MsmCore.FromBool(E<CheckBox>("ChkKeepSize").IsChecked == true);
            s["retain"] = MsmCore.JoinList(retainBoxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag));
            if (!MsmCore.SaveSettings(s.Base))
            {
                SetStatus("Could not write the settings file - nothing saved.");
                return;
            }
            saved = true;
            W.Close();
        }

        public bool Show()
        {
            W.ShowDialog();
            return saved;
        }
    }

    /// <summary>The Checks and Standards window (msm_standards.StandardsDialog).</summary>
    public sealed class MsmStandardsDialog : MsmDialogBase
    {
        private static readonly string[][] CheckBoxes =
        {
            new[] { "standards", "ChkStandards" }, new[] { "sizes", "ChkSizes" }, new[] { "open_ends", "ChkOpenEnds" }, new[] { "mismatch", "ChkMismatch" },
            new[] { "no_system", "ChkNoSystem" },
        };

        private static readonly Dictionary<string, string> GroupNames = new Dictionary<string, string>
        {
            { "system_type", "System Type" }, { "classification", "System Classification" }, { "param", "the grouping parameter" },
        };

        private static readonly Dictionary<string, string> ContGroupNames = new Dictionary<string, string>
        {
            { "system_type", "the Service Type parameter" }, { "param", "the custom service parameter" },
        };

        private readonly Dictionary<string, List<string>> standards;
        private readonly List<string> services;
        private readonly List<string> modelTypes;
        private string current;
        private readonly List<CheckBox> typeBoxes = new List<CheckBox>();
        private bool saved;

        public MsmStandardsDialog(Window owner, MsmSettings settings, IList<string> serviceNames, IList<string> pipeTypes)
            : base(owner, settings, "MsmStandards.xaml")
        {
            string domain = settings.Domain;
            MsmDomainInfo info = MsmCore.Info(domain);
            standards = MsmCore.DecodeStandards(settings.Get("standards"));
            services = MsmCore.GroupOrder(serviceNames.Concat(standards.Keys).Distinct().OrderBy(n => n, StringComparer.Ordinal))
                              .Where(s => s != MsmCore.Unassigned).ToList();
            modelTypes = pipeTypes.ToList();
            E<TextBlock>("SubTitle").Text = info.Tab + " Checks and Standards";
            Dictionary<string, string> labels = MsmCore.CheckLabels(domain);
            var wording = new Dictionary<string, string>
            {
                { "standards", info.TypeWord + " not allowed for its service" }, { "sizes", "Size not offered - routing preferences or duct sizes" },
                { "open_ends", "Open ends - an end joined to nothing" }, { "mismatch", labels["mismatch"] }, { "no_system", labels["no_system"] },
            };
            string[] allowed = MsmCore.ChecksFor(domain);
            foreach (string[] pair in CheckBoxes)
            {
                var box = E<CheckBox>(pair[1]);
                box.IsChecked = MsmCore.ToBool(settings.Get("check_" + pair[0], "1"));
                box.Content = wording[pair[0]];
                box.Visibility = allowed.Contains(pair[0]) ? Visibility.Visible : Visibility.Collapsed;
            }
            E<TextBlock>("TypesTitle").Text = "Allowed " + info.TypeWord.ToLowerInvariant() + "s";
            Dictionary<string, string> names = domain == "cont" ? ContGroupNames : GroupNames;
            string grouping;
            if (!names.TryGetValue(settings.Get("group_by") ?? "", out grouping)) grouping = "System Type";
            E<TextBlock>("MatchNote").Text = "Standards are kept against the service names as they are grouped now, by " + grouping +
                                             ". Change the grouping in Settings and a service keeps its standard only where its name is the same.";
            var combo = E<ComboBox>("CmbService");
            foreach (string service in services) combo.Items.Add(ServiceLabel(service));
            combo.SelectionChanged += (a, b) => OnService();
            E<TextBox>("TxtTypeSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((a, b) => SearchTypes());
            E<Button>("BtnTypesAll").Click += Safe(() => TickShown(true), "All");
            E<Button>("BtnTypesNone").Click += Safe(() => TickShown(false), "None");
            E<Button>("BtnCancel").Click += (a, b) => W.Close();
            E<Button>("BtnApply").Click += Safe(Apply, "Apply", SetStatus);
            if (services.Count > 0) combo.SelectedIndex = 0;
            else
            {
                combo.IsEnabled = false;
                SetStatus("No services in the model yet - nothing to set a standard for.");
            }
        }

        private void SetStatus(string text)
        {
            var status = E<TextBlock>("StatusText");
            if (status != null) status.Text = text;
        }

        private string ServiceLabel(string service)
        {
            List<string> list;
            int count = standards.TryGetValue(service, out list) ? list.Count : 0;
            return count == 0 ? service + "   (no standard)" : service + "   (" + count + " allowed)";
        }

        private void Relabel(int index)
        {
            var combo = E<ComboBox>("CmbService");
            try
            {
                int keep = combo.SelectedIndex;
                combo.Items[index] = ServiceLabel(services[index]);
                combo.SelectedIndex = keep;
            }
            catch (Exception)
            {
            }
        }

        private void KeepCurrent()
        {
            if (current == null) return;
            var ticked = typeBoxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList();
            if (ticked.Count > 0) standards[current] = ticked;
            else standards.Remove(current);
            int index = services.IndexOf(current);
            if (index >= 0) Relabel(index);
        }

        private void OnService()
        {
            int index = E<ComboBox>("CmbService").SelectedIndex;
            if (index < 0 || index >= services.Count) return;
            string service = services[index];
            if (service == current) return;
            KeepCurrent();
            current = service;
            var allowedSet = new HashSet<string>(MsmCore.AllowedTypes(standards, service));
            var names = modelTypes.Concat(allowedSet).Distinct().OrderBy(n => new NatKey(n)).ToList();
            var host = E<Panel>("TypeHost");
            host.Children.Clear();
            typeBoxes.Clear();
            foreach (string name in names)
            {
                var box = new CheckBox
                {
                    Content = modelTypes.Contains(name) ? name : name + "   (not in this model)", Tag = name, Margin = new Thickness(0, 3, 0, 3),
                    IsChecked = allowedSet.Contains(name),
                };
                box.Checked += (a, b) => CountTypes();
                box.Unchecked += (a, b) => CountTypes();
                host.Children.Add(box);
                typeBoxes.Add(box);
            }
            SearchTypes();
            CountTypes();
        }

        private void SearchTypes()
        {
            string text = E<TextBox>("TxtTypeSearch").Text;
            foreach (CheckBox box in typeBoxes)
                box.Visibility = MsmCore.KeywordMatch((string)box.Tag, text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void TickShown(bool state)
        {
            foreach (CheckBox box in typeBoxes)
                if (box.Visibility == Visibility.Visible) box.IsChecked = state;
            CountTypes();
        }

        private void CountTypes()
        {
            int ticked = typeBoxes.Count(b => b.IsChecked == true);
            E<TextBlock>("TypeCount").Text = ticked == 0 ? "none ticked - no standard" : ticked + " of " + typeBoxes.Count + " allowed";
        }

        private void Apply()
        {
            KeepCurrent();
            foreach (string[] pair in CheckBoxes) Settings["check_" + pair[0]] = MsmCore.FromBool(E<CheckBox>(pair[1]).IsChecked == true);
            Settings["standards"] = MsmCore.EncodeStandards(standards);
            if (!MsmCore.SaveSettings(Settings.Base))
            {
                SetStatus("Could not write the settings file - nothing saved.");
                return;
            }
            saved = true;
            W.Close();
        }

        public bool Show()
        {
            W.ShowDialog();
            return saved;
        }
    }

    /// <summary>The Change Pipe Type window (msm_typechange.TypeChangeDialog): the size each current type and size goes to.</summary>
    public sealed class MsmTypeChangeDialog : MsmDialogBase
    {
        private static readonly Tuple<double, bool>[] Widths =
        {
            Tuple.Create(10.0, false), Tuple.Create(2.2, true), Tuple.Create(64.0, false), Tuple.Create(34.0, false), Tuple.Create(2.2, true),
            Tuple.Create(90.0, false), Tuple.Create(150.0, false),
        };

        private readonly List<MsmCore.SizeRow> rows;
        private readonly string targetName;
        private readonly List<double> available;
        private Dictionary<string, double?> choices = new Dictionary<string, double?>();
        private Dictionary<string, double?> answer;

        public MsmTypeChangeDialog(Window owner, MsmSettings settings, List<MsmCore.SizeRow> rows, string targetName, List<double> available, IList<string> systems)
            : base(owner, settings, "MsmTypeChange.xaml")
        {
            this.rows = rows;
            this.targetName = targetName;
            this.available = available ?? new List<double>();
            foreach (MsmCore.SizeRow row in rows) choices[row.Key] = MsmCore.DefaultTarget(row.Size, this.available);
            int count = rows.Sum(r => r.Count);
            E<TextBlock>("SelText").Text = count + " pipe" + (count == 1 ? "" : "s") + " on " + systems.Count + " system" + (systems.Count == 1 ? "" : "s") +
                                           " → " + targetName;
            E<TextBlock>("StatusText").Text = this.available.Count > 0
                ? "Sizes " + targetName + " offers: " + string.Join(", ", this.available.Select(s => MsmCore.FormatSize(s)))
                : "The sizes " + targetName + " offers could not be read from its routing preferences - each pipe keeps its size.";
            var sort = E<ComboBox>("CmbSort");
            foreach (string[] pair in MsmCore.SizeSorts) sort.Items.Add(pair[1]);
            sort.SelectedIndex = 0;
            sort.SelectionChanged += (a, b) => Fill();
            E<Button>("BtnCancel").Click += (a, b) => W.Close();
            E<Button>("BtnApply").Click += Safe(Apply, "Apply");
            Fill();
        }

        private string SortKey()
        {
            int index = E<ComboBox>("CmbSort").SelectedIndex;
            return index >= 0 && index < MsmCore.SizeSorts.Length ? MsmCore.SizeSorts[index][0] : "size";
        }

        private void Fill()
        {
            var host = E<Panel>("RowsHost");
            host.Children.Clear();
            Dictionary<double, int> colours = MsmCore.SizeColours(rows);
            var sorted = MsmCore.SortSizeRows(rows, SortKey());
            for (int i = 0; i < sorted.Count; i++)
            {
                int colour;
                if (!colours.TryGetValue(sorted[i].Size, out colour)) colour = 0;
                host.Children.Add(MakeRow(sorted[i], colour, i));
            }
        }

        private FrameworkElement MakeRow(MsmCore.SizeRow row, int colour, int index)
        {
            var grid = new Grid { MinHeight = 34 };
            if (index % 2 == 1) MsmSection.Res(grid, Panel.BackgroundProperty, "RowAlt");
            foreach (var width in Widths)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width.Item1, width.Item2 ? GridUnitType.Star : GridUnitType.Pixel) });
            string key = "Type" + colour;
            var bar = new Border { Width = 4, Margin = new Thickness(3, 5, 3, 5), CornerRadius = new CornerRadius(2) };
            MsmSection.Res(bar, Border.BackgroundProperty, key);
            grid.Children.Add(bar);
            var cells = new[]
            {
                Tuple.Create(1, row.Type, "Text", false), Tuple.Create(2, row.Count.ToString(), "Muted", false), Tuple.Create(3, "→", "Orange", true),
                Tuple.Create(4, targetName, "Text", false), Tuple.Create(5, MsmCore.FormatSize(row.Size), key, true),
            };
            foreach (var cell in cells)
            {
                var block = new TextBlock
                {
                    Text = cell.Item2, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 6, 0),
                };
                if (cell.Item4) block.FontWeight = FontWeights.SemiBold;
                MsmSection.Res(block, TextBlock.ForegroundProperty, cell.Item3);
                Grid.SetColumn(block, cell.Item1);
                grid.Children.Add(block);
            }
            var combo = new ComboBox { Margin = new Thickness(0, 3, 8, 3) };
            List<double> sizes = available.Count > 0 ? available : new List<double> { row.Size };
            foreach (double size in sizes) combo.Items.Add(MsmCore.FormatSize(size));
            double? chosen;
            if (!choices.TryGetValue(row.Key, out chosen) || chosen == null) chosen = row.Size;
            for (int i = 0; i < sizes.Count; i++)
                if (Math.Abs(sizes[i] - chosen.Value) <= 0.5) combo.SelectedIndex = i;
            string rowKey = row.Key;
            combo.SelectionChanged += (a, b) =>
            {
                int i = combo.SelectedIndex;
                if (i >= 0 && i < sizes.Count) choices[rowKey] = sizes[i];
            };
            Grid.SetColumn(combo, 6);
            grid.Children.Add(combo);
            return grid;
        }

        private void Apply()
        {
            if (available.Count == 0) choices = rows.ToDictionary(r => r.Key, r => (double?)null);
            answer = new Dictionary<string, double?>(choices);
            W.Close();
        }

        public Dictionary<string, double?> Show()
        {
            W.ShowDialog();
            return answer;
        }
    }

    /// <summary>The Resize runs dialog on the Containment tab (msm_resize.ResizeDialog).</summary>
    public sealed class MsmResizeDialog : MsmDialogBase
    {
        public sealed class Answer
        {
            public double? Width, Height, Diameter;
            public bool WholeRun, Fittings;
            public string Mode;
        }

        private Answer answer;

        public MsmResizeDialog(Window owner, MsmSettings settings, int trays, int conduits, int runs, IList<string> sizesNow, int[] whole)
            : base(owner, settings, "MsmResize.xaml")
        {
            var parts = new List<string>();
            if (trays > 0) parts.Add(trays + " cable tray" + (trays == 1 ? "" : "s"));
            if (conduits > 0) parts.Add(conduits + " conduit" + (conduits == 1 ? "" : "s"));
            string text = (parts.Count > 0 ? string.Join(" and ", parts) : "Nothing") + " in " + runs + " row" + (runs == 1 ? "" : "s") + ".";
            if (sizesNow.Count > 0) text += " Sizes now: " + string.Join(", ", sizesNow.Take(8)) + (sizesNow.Count > 8 ? " ..." : "") + ".";
            E<TextBlock>("SelText").Text = text;
            E<TextBox>("TxtWidth").IsEnabled = trays > 0;
            E<TextBox>("TxtHeight").IsEnabled = trays > 0;
            E<TextBox>("TxtDiameter").IsEnabled = conduits > 0;
            E<CheckBox>("ChkWholeRun").IsChecked = MsmCore.ToBool(settings.Get("resize_whole_run", "1"));
            E<CheckBox>("ChkFittings").IsChecked = MsmCore.ToBool(settings.Get("resize_fittings", "1"));
            int chosen = 0;
            for (int i = 0; i < MsmCore.ResizeModes.Length; i++)
            {
                E<ComboBox>("CmbMode").Items.Add(MsmCore.ResizeModes[i][1]);
                if (MsmCore.ResizeModes[i][0] == settings.Get("resize_mode", "partial")) chosen = i;
            }
            E<ComboBox>("CmbMode").SelectedIndex = chosen;
            E<CheckBox>("ChkWholeRun").Content = whole != null
                ? "Resize the whole run of each selected row - " + CountText(whole[0], whole[1]) + " instead of " + CountText(trays, conduits)
                : "Resize the whole run of each selected row (counted when it runs - System No is taken from a parameter, so runs are not in the table)";
            E<Button>("BtnCancel").Click += (a, b) => W.Close();
            E<Button>("BtnResize").Click += Safe(Resize, "Resize", ShowError);
        }

        public static string CountText(int trays, int conduits)
        {
            var parts = new List<string>();
            if (trays > 0) parts.Add(trays + " tray" + (trays == 1 ? "" : "s"));
            if (conduits > 0) parts.Add(conduits + " conduit" + (conduits == 1 ? "" : "s"));
            return parts.Count > 0 ? string.Join(" and ", parts) : "nothing";
        }

        private void ShowError(string text)
        {
            E<TextBlock>("ErrorText").Text = text;
        }

        private void Resize()
        {
            var values = new Dictionary<string, double?>();
            foreach (var pair in new[] { Tuple.Create("width", "TxtWidth"), Tuple.Create("height", "TxtHeight"), Tuple.Create("diameter", "TxtDiameter") })
            {
                var box = E<TextBox>(pair.Item2);
                string error;
                double? value = MsmCore.ParseMm(box.IsEnabled ? box.Text : "", out error);
                if (error.Length > 0)
                {
                    ShowError(char.ToUpperInvariant(pair.Item1[0]) + pair.Item1.Substring(1) + ": " + error + ".");
                    return;
                }
                values[pair.Item1] = value;
            }
            if (values["width"] == null && values["height"] == null && values["diameter"] == null)
            {
                ShowError("Enter at least one size.");
                return;
            }
            int index = E<ComboBox>("CmbMode").SelectedIndex;
            var result = new Answer
            {
                Width = values["width"], Height = values["height"], Diameter = values["diameter"], WholeRun = E<CheckBox>("ChkWholeRun").IsChecked == true,
                Mode = index >= 0 ? MsmCore.ResizeModes[index][0] : "partial", Fittings = E<CheckBox>("ChkFittings").IsChecked == true,
            };
            Settings["resize_whole_run"] = MsmCore.FromBool(result.WholeRun);
            Settings["resize_mode"] = result.Mode;
            Settings["resize_fittings"] = MsmCore.FromBool(result.Fittings);
            MsmCore.SaveSettings(Settings.Base);
            answer = result;
            W.Close();
        }

        public Answer Show()
        {
            W.ShowDialog();
            return answer;
        }
    }

    /// <summary>The Change service type dialog on the Containment tab (msm_service.ServiceDialog).</summary>
    public sealed class MsmServiceDialog : MsmDialogBase
    {
        public sealed class Answer
        {
            public string Value, Scope;
            public bool Fittings;
        }

        private readonly Dictionary<string, int[]> counts;
        private Answer answer;

        public MsmServiceDialog(Window owner, MsmSettings settings, IList<string> servicesNow, IList<string> allServices, Dictionary<string, int[]> counts,
                                string parameter)
            : base(owner, settings, "MsmService.xaml")
        {
            this.counts = counts;
            E<TextBlock>("SelText").Text = "Service types now: " +
                                           (servicesNow.Count > 0 ? string.Join(", ", servicesNow.Take(10)) + (servicesNow.Count > 10 ? " ..." : "") : "none") + ".";
            foreach (string name in allServices) E<ComboBox>("CmbExisting").Items.Add(name);
            foreach (string[] pair in MsmCore.ServiceScopes) E<ComboBox>("CmbScope").Items.Add(pair[1]);
            E<ComboBox>("CmbScope").SelectedIndex = 1;
            E<CheckBox>("ChkFittings").IsChecked = true;
            E<TextBlock>("WritesText").Text = "Writes the " + parameter + " parameter - the one this tab groups by. A fitting belonging to another service " +
                                              "marks the edge of a run and is left alone.";
            ShowCount();
            E<ComboBox>("CmbExisting").SelectionChanged += (a, b) =>
            {
                object item = E<ComboBox>("CmbExisting").SelectedItem;
                if (item != null) E<TextBox>("TxtService").Text = item.ToString();
            };
            E<ComboBox>("CmbScope").SelectionChanged += (a, b) => ShowCount();
            E<Button>("BtnCancel").Click += (a, b) => W.Close();
            E<Button>("BtnChange").Click += Safe(Change, "Change", t => E<TextBlock>("ErrorText").Text = t);
        }

        private string Scope()
        {
            int index = E<ComboBox>("CmbScope").SelectedIndex;
            return index >= 0 && index < MsmCore.ServiceScopes.Length ? MsmCore.ServiceScopes[index][0] : "runs";
        }

        private void ShowCount()
        {
            int[] count;
            if (!counts.TryGetValue(Scope(), out count)) count = new[] { 0, 0 };
            var parts = new List<string>();
            if (count[0] > 0) parts.Add(count[0] + " tray" + (count[0] == 1 ? "" : "s"));
            if (count[1] > 0) parts.Add(count[1] + " conduit" + (count[1] == 1 ? "" : "s"));
            E<TextBlock>("ScopeCount").Text = "Reaches " + (parts.Count > 0 ? string.Join(" and ", parts) : "nothing") + ".";
        }

        private void Change()
        {
            string value = (E<TextBox>("TxtService").Text ?? "").Trim();
            if (value.Length == 0)
            {
                E<TextBlock>("ErrorText").Text = "Type the new service type, or pick one in use.";
                return;
            }
            answer = new Answer { Value = value, Scope = Scope(), Fittings = E<CheckBox>("ChkFittings").IsChecked == true };
            W.Close();
        }

        public Answer Show()
        {
            W.ShowDialog();
            return answer;
        }
    }
}
