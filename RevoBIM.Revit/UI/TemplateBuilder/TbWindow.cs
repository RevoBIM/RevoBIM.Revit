using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FilterManager;
using RevoBIM.Tools.TemplateBuilder;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Clipboard = System.Windows.Clipboard;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.TemplateBuilder
{
    internal static class TbUi
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "BgBrush", "#3B4453" }, { "CardBrush", "#333B49" }, { "FieldBrush", "#2C3440" }, { "BarBrush", "#222933" },
            { "EdgeBrush", "#515C6B" }, { "WindowEdgeBrush", "#5C6878" }, { "TextBrush", "#F5F5F5" }, { "MutedBrush", "#9DA5B0" },
            { "BlueBrush", "#4FA3E3" }, { "OrangeBrush", "#E8912D" }, { "GreenBrush", "#3FA75A" }, { "GreenHoverBrush", "#4EC06D" },
            { "RedBrush", "#D9534F" }, { "SelectBrush", "#2D5B80" }, { "HoverBrush", "#414B5A" }, { "OrangeWashBrush", "#665341" },
            { "GreenWashBrush", "#365942" }, { "RedWashBrush", "#61424B" }, { "BlueWashBrush", "#3A556F" }, { "OnAccentBrush", "#FFFFFF" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "BgBrush", "#F3F3F5" }, { "CardBrush", "#FFFFFF" }, { "FieldBrush", "#FAFAFB" }, { "BarBrush", "#E6E6EA" },
            { "EdgeBrush", "#C9C9CF" }, { "WindowEdgeBrush", "#B5B5BC" }, { "TextBrush", "#1E1E22" }, { "MutedBrush", "#6A6A72" },
            { "BlueBrush", "#1B72BE" }, { "OrangeBrush", "#B96A12" }, { "GreenBrush", "#2E8546" }, { "GreenHoverBrush", "#379B53" },
            { "RedBrush", "#C0392B" }, { "SelectBrush", "#CFE3F5" }, { "HoverBrush", "#ECECF0" }, { "OrangeWashBrush", "#FBEBD6" },
            { "GreenWashBrush", "#DDF1E2" }, { "RedWashBrush", "#F8DCDA" }, { "BlueWashBrush", "#DCEAF8" }, { "OnAccentBrush", "#FFFFFF" },
        };

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.",
            ThemeFile = "RayCast.Layouts.Theme.xaml",
            IconResource = "RevoBIM.Resources.TemplateBuilder.icon.png",
            Version = TbCore.Version,
            ThemeSetting = () => TbUserSettings.Get("theme", "follow"),
            SetThemeSetting = s => TbUserSettings.Set("theme", s),
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = TbLog.Add,
        };
    }

    /// <summary>
    /// The modeless Project Template Builder window. Everything it asks of Revit goes through one ExternalEvent (Helpers\ApiRunner)
    /// to TbMain; the build itself is TbRun, off Revit's thread, which a timer looks in on. Pages and prompts are all in this one
    /// window, so all of them shrink with it.
    /// </summary>
    internal sealed class TbWindow : ThemedWindow
    {
        public static TbWindow Current;
        public bool Closed { get; private set; }

        private const string Fields = "Project Information";

        private sealed class CategoryRow
        {
            public TbCategory Category;
            public string Group { get; set; }
            public string Name { get; set; }
            public string Detail { get; set; }
            public string NewText { get; set; }
        }

        private sealed class FieldRow : INotifyPropertyChanged
        {
            private static readonly string[] Texts = { "Keep", "Clear", "Set to" };
            private static readonly string[] Keys = { TbField.Keep, TbField.Clear, TbField.Set };
            public event PropertyChangedEventHandler PropertyChanged;
            public Action Changed;
            public TbField Field;
            public string Name { get { return Field.Name; } }
            public string Now { get; set; }
            public string[] Actions { get { return Texts; } }
            public string Action
            {
                get { return Texts[Math.Max(0, Array.IndexOf(Keys, Field.Action))]; }
                set
                {
                    Field.Action = Keys[Math.Max(0, Array.IndexOf(Texts, value))];
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("CanType"));
                    Changed();
                }
            }
            public bool CanType { get { return Field.Action == TbField.Set; } }
            public string Value { get { return Field.Value; } set { Field.Value = value ?? ""; Changed(); } }
            public string this[string key] { get { return ""; } }
        }

        private sealed class PreviewRow
        {
            public string Category { get; set; }
            public string Name { get; set; }
            public string Folder { get; set; }
            public string Outcome { get; set; }
            public bool Remove;
            public string this[string key] { get { return key == "state" ? (Remove ? "red" : "") : key == "tip" ? Name : ""; } }
        }

        /// <summary>What the checks before a build found in the masters folder.</summary>
        private sealed class Folder
        {
            public string Problem = "", Ask = "";
            public TbManifest Manifest;
            public List<string> Unlisted = new List<string>(), Edited = new List<string>();
        }

        private readonly UIApplication uiapp;
        private readonly TbMain main;
        private readonly ApiRunner runner;
        private readonly DispatcherTimer timer;
        private readonly List<TbYear> years;
        private readonly Dictionary<int, CheckBox> yearBoxes = new Dictionary<int, CheckBox>();

        private TbProject project;
        private TbStoreData store;
        private string storeProblem;
        private TbSettings settings;
        private string source;
        private bool dirty, filling, busy;
        private TbRun run;
        private bool ended, versionWritten;

        public TbWindow(UIApplication uiapp, TbMain main, TbMain.Reading first, List<TbYear> years) : base(TbUi.Config, "TemplateBuilder.Layouts.TemplateBuilder.xaml")
        {
            this.uiapp = uiapp;
            this.main = main;
            this.years = years;
            runner = new ApiRunner("RevoBIM Project Template Builder")
            {
                Dispatcher = Win.Dispatcher, Log = TbLog.Add, DropOnWatchdog = true, OnBusy = SetBusy,
                OnWatchdog = dropped => SetStatus("Revit did not run the request. Finish what it is doing and press again", "Orange"),
            };
            if (uiapp != null) runner.CreateEvent();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            timer.Tick += (s, a) => Guard("timer", ShowRun);

            Find<CheckBox>("DebugCheck").IsChecked = TbLog.ToFile;
            // A column is not in the window's tree, so its cell style cannot be looked up from the layout.
            Style("ItemTable", null, "CellText", "CellStrong", "CellMuted", "CellState");
            Style("FieldTable", "CellText", "CellMuted", null, null);
            Style("PreviewTable", "CellMuted", "CellText", "CellMuted", "CellState");
            foreach (string text in new[] { "Going", "Staying", "Everything" }) Find<ComboBox>("ShowCombo").Items.Add(text);
            Find<ComboBox>("ShowCombo").SelectedIndex = 0;
            foreach (TbYear year in years)
            {
                var box = new CheckBox { IsEnabled = year.Problem.Length == 0, Margin = new Thickness(0, 3, 0, 3), Content = year.Year + (year.Problem.Length > 0 ? "   " + year.Problem : "") };
                yearBoxes.Add(year.Year, box);
                Find<StackPanel>("YearList").Children.Add(box);
            }
            Wire();
            Take(first);
            Use(store.Opening());
            Page("Build");
        }

        // ---------------------------------------------------------- helpers

        private void Guard(string name, Action action)
        {
            try { action(); }
            catch (Exception error)
            {
                TbLog.Add(name + " failed: " + error);
                SetStatus(error is TbStop ? error.Message : "Something went wrong: " + error.Message, "Red");
            }
        }

        private void SetStatus(string text, string colour = "Muted")
        {
            var status = Find<TextBlock>("StatusText");
            status.Text = text;
            status.ToolTip = text.Length > 0 ? text : null;
            status.SetResourceReference(TextBlock.ForegroundProperty, colour + "Brush");
        }

        private void On(string button, Action action) { Find<Button>(button).Click += (s, a) => Guard(button, action); }

        private void Show(string name, bool shown) { Find(name).Visibility = shown ? Visibility.Visible : Visibility.Collapsed; }

        private void Style(string table, params string[] styles)
        {
            for (int i = 0; i < styles.Length; i++)
                if (styles[i] != null) ((DataGridTextColumn)Find<DataGrid>(table).Columns[i]).ElementStyle = (Style)Win.FindResource(styles[i]);
        }

        private static string Count(int count, string what) { return count.ToString("N0") + " " + what + (count == 1 ? "" : "s"); }

        private void Page(string name)
        {
            foreach (string page in new[] { "Build", "Settings", "Preview", "Confirm", "Report" }) Show(page + "Page", page == name);
            bool working = name == "Confirm" || name == "Report";
            Show("Tabs", !working);
            Show("BuildButton", !working);
            Show("TestButton", !working);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            foreach (string name in new[] { "BuildButton", "TestButton", "SaveButton", "SaveAsButton", "RenameButton", "DeleteButton", "DefaultButton", "ImportButton", "GoButton", "RetryButton", "AgainButton" }) Find<Button>(name).IsEnabled = !value;
            Win.Cursor = value ? Cursors.Wait : null;
        }

        /// <summary>One thing asked of Revit. done is only called when it worked; what went wrong is shown.</summary>
        private void Ask(string name, string text, Func<UIApplication, object> work, Action<object> done, Action<string> failed = null)
        {
            if (busy)
            {
                SetStatus("Still working on the last request", "Orange");
                return;
            }
            SetStatus(text, "Blue");
            string plain = "";
            bool taken = runner.Submit(name, app =>
            {
                try { return work(app); }
                catch (Exception error)
                {
                    plain = error.Message;
                    throw;
                }
            }, (result, error) => Guard(name, () =>
            {
                if (error == null) { SetStatus(""); done(result); }
                else if (failed != null) failed(plain);
                else SetStatus(plain, "Red");
            }));
            if (taken) return;
            string refused = "Revit refused the request. Close any dialog in Revit and try again";
            if (failed != null) failed(refused);
            else SetStatus(refused, "Red");
        }

        // ---------------------------------------------------------- the prompt

        private Func<string> askValue = () => "";
        private Action askEnter, askEscape;

        /// <summary>The prompt. Buttons are "style:label" with what each does; the first is what Enter presses, the last Escape. box is a line to type in, list something to pick.</summary>
        private void Prompt(string title, string text, string box, IList<TbParameter> list, params KeyValuePair<string, Action<string>>[] buttons)
        {
            SetText("AskTitle", title);
            SetText("AskText", text);
            Show("AskText", text.Length > 0);
            Show("AskBox", box != null);
            Show("AskList", list != null);
            var line = Find<TextBox>("AskBox");
            var pick = Find<ListBox>("AskList");
            line.Text = box ?? "";
            pick.ItemsSource = null;
            pick.Items.Clear();
            askValue = () => list == null ? line.Text.Trim() : ((pick.SelectedItem as ListBoxItem)?.Tag as string);
            if (list != null) FillPick = () =>
            {
                pick.Items.Clear();
                foreach (TbParameter one in list.Where(p => RevoChrome.MatchesText(p.Name + " " + p.Value, line.Text)))
                {
                    var words = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
                    words.Inlines.Add(new System.Windows.Documents.Run(one.Name.Length > 0 ? one.Name : "Nothing"));
                    var now = new System.Windows.Documents.Run((one.Value.Length > 0 ? "    " + one.Value : "") + (one.ReadOnly ? "    read-only" : ""));
                    now.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "MutedBrush");
                    words.Inlines.Add(now);
                    pick.Items.Add(new ListBoxItem { Content = words, Tag = one.Name, IsEnabled = !one.ReadOnly });
                }
            };
            else FillPick = null;
            FillPick?.Invoke();

            var row = Find<StackPanel>("AskButtons");
            row.Children.Clear();
            askEnter = askEscape = null;
            foreach (KeyValuePair<string, Action<string>> one in buttons)
            {
                string[] parts = one.Key.Split(':');
                Action<string> act = one.Value;
                Action press = () => Guard("prompt", () =>
                {
                    string value = askValue();
                    if (act != null && value == null) return; // nothing picked yet
                    Show("AskPanel", false);
                    act?.Invoke(value);
                });
                var button = new Button { Content = parts[1], Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(16, 5, 16, 5) };
                button.SetResourceReference(FrameworkElement.StyleProperty, "Btn" + parts[0]);
                button.Click += (s, a) => press();
                row.Children.Add(button);
                askEnter = askEnter ?? press;
                askEscape = press;
            }
            Show("AskPanel", true);
            if (box != null)
            {
                line.Focus();
                line.SelectAll();
            }
        }

        private Action FillPick;

        private static KeyValuePair<string, Action<string>> Press(string label, Action<string> action) { return new KeyValuePair<string, Action<string>>(label, action); }

        // ---------------------------------------------------------- the main file and its settings

        private void Take(TbMain.Reading reading)
        {
            project = reading.Project;
            source = reading.Source;
            if (reading.StoreProblem != storeProblem) TbLog.Add("settings: " + (reading.StoreProblem.Length > 0 ? reading.StoreProblem : "read"));
            storeProblem = reading.StoreProblem;
            store = reading.Store ?? new TbStoreData();
            SetText("ModelText", project.Title);
            SetText("MainName", project.Title);
            SetText("MainFacts", "Revit " + project.Year + ", " + project.Route + (project.Modified ? ", with changes not yet saved" : ""));
            SetText("MainLast", store.LastVersion.Length > 0 ? "Last published: " + store.LastVersion + " on " + store.LastDate + " by " + store.LastUser : "Not published from here yet");
            Show("WorksetNote", project.Workshared);
        }

        /// <summary>Starts from a saved set, or from the starting settings when there is none.</summary>
        private void Use(TbSettings from)
        {
            settings = from == null ? new TbSettings { Years = years.Where(y => y.Problem.Length == 0).Select(y => y.Year).ToList() } : from.Copy();
            dirty = false;
            TbPlan.Apply(project, settings);
            Fill();
        }

        private void Fill()
        {
            filling = true;
            try
            {
                var combo = Find<ComboBox>("SetCombo");
                combo.Items.Clear();
                foreach (TbSettings set in store.Sets) combo.Items.Add(new ComboBoxItem { Content = set.Name + (set.Name == store.Default ? "   (default)" : ""), Tag = set.Name });
                if (store.Named(settings.Name) == null) combo.Items.Insert(0, new ComboBoxItem { Content = settings.Name + "   (not saved)", Tag = null });
                combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == (store.Named(settings.Name) == null ? null : settings.Name));
                foreach (KeyValuePair<int, CheckBox> year in yearBoxes) year.Value.IsChecked = year.Value.IsEnabled && settings.Years.Contains(year.Key);
                Find<TextBox>("FolderBox").Text = settings.FolderHere();
                Find<TextBox>("PatternBox").Text = settings.Pattern;
                Find<TextBox>("KeepBox").Text = settings.KeepPrevious.ToString();
                Find<RadioButton>("V_next").IsChecked = true;
                foreach (TbCategory category in project.Categories)
                    foreach (TbItem item in category.Items) item.Toggled = Toggled;
                ShowCategories(null);
            }
            finally { filling = false; }
            Refresh();
        }

        private void Changed()
        {
            if (filling) return;
            dirty = true;
            Refresh();
        }

        private bool ticking;

        private void Toggled()
        {
            if (filling || ticking) return;
            Decided();
        }

        /// <summary>After a mode or a tick: works the plan out again and shows it, without moving the list.</summary>
        private void Decided()
        {
            dirty = true;
            TbPlan.Decide(project);
            var row = Find<ListBox>("CategoryList").SelectedItem as CategoryRow;
            ShowCategories(row == null ? null : row.Category);
            // Not a refresh of the whole view: that would throw away the check box under the mouse.
            if (row != null && row.Category != null) foreach (TbItem item in row.Category.Items) item.Changed();
            Refresh();
        }

        private TbParameter VersionParameter { get { return project.Parameters.FirstOrDefault(p => p.Name == settings.VersionParameter); } }

        private string VersionNow { get { return VersionParameter == null ? "" : VersionParameter.Value; } }

        private string NextVersion()
        {
            TbParameter parameter = VersionParameter;
            if (parameter == null) return "";
            if (Find<RadioButton>("V_type").IsChecked == true) return Find<TextBox>("TypedBox").Text.Trim();
            if (Find<RadioButton>("V_same").IsChecked == true) return parameter.Value;
            if (Find<RadioButton>("V_main").IsChecked == true) return TbVersion.NextMain(parameter.Value) ?? "";
            return (parameter.Whole ? TbVersion.NextWhole(parameter.Value) : TbVersion.Next(parameter.Value)) ?? "";
        }

        private List<TbYear> Ticked() { return years.Where(y => yearBoxes[y.Year].IsChecked == true).ToList(); }

        /// <summary>Everything on the Build page that follows from something else on it.</summary>
        private void Refresh()
        {
            if (filling) return;
            TbParameter parameter = VersionParameter;
            SetText("ParameterText", settings.VersionParameter.Length == 0 ? "Choose the parameter that holds it" : settings.VersionParameter + (parameter == null ? "   (not in this project)" : parameter.ReadOnly ? "   (read-only)" : ""));
            SetText("NowText", parameter == null ? "-" : parameter.Value.Length > 0 ? parameter.Value : "(empty)");
            string next = parameter == null ? null : parameter.Whole ? TbVersion.NextWhole(parameter.Value) : TbVersion.Next(parameter.Value);
            string big = parameter == null || parameter.Whole ? null : TbVersion.NextMain(parameter.Value);
            SetText("V_nextText", "Next" + (next == null ? "" : "   " + next));
            SetText("V_mainText", "Next main version" + (big == null ? "" : "   " + big));
            SetText("V_sameText", "Same" + (parameter == null || parameter.Value.Length == 0 ? "" : "   " + parameter.Value));
            RadioButton nextBox = Find<RadioButton>("V_next"), bigBox = Find<RadioButton>("V_main"), sameBox = Find<RadioButton>("V_same"), typeBox = Find<RadioButton>("V_type");
            nextBox.IsEnabled = next != null;
            bigBox.IsEnabled = big != null;
            sameBox.IsEnabled = parameter != null && parameter.Value.Length > 0;
            if (parameter != null && ((nextBox.IsChecked == true && next == null) || (bigBox.IsChecked == true && big == null) || (sameBox.IsChecked == true && parameter.Value.Length == 0)))
            {
                filling = true;
                if (Find<TextBox>("TypedBox").Text.Length == 0) Find<TextBox>("TypedBox").Text = parameter.Whole ? "1" : parameter.Value.Length == 0 ? "1.0" : "";
                typeBox.IsChecked = true;
                filling = false;
            }
            Find("TypedBox").IsEnabled = typeBox.IsChecked == true;
            Find<Button>("DateButton").Content = "Date: " + (settings.DateParameter.Length > 0 ? settings.DateParameter : "off");
            Find<Button>("PublisherButton").Content = "Publisher: " + (settings.PublisherParameter.Length > 0 ? settings.PublisherParameter : "off");

            List<TbYear> ticked = Ticked();
            string wrong = TbNames.Problem(settings.Pattern, ticked.Select(y => y.Year), NextVersion(), project.Title, DateTime.Now);
            var names = Find<TextBlock>("NamesText");
            names.Text = wrong.Length > 0 ? wrong : ticked.Count == 0 ? "Tick a year" : string.Join("\n", ticked.Select(y => NameOf(y.Year)));
            names.SetResourceReference(TextBlock.ForegroundProperty, wrong.Length > 0 ? "RedBrush" : "MutedBrush");

            List<TbCategory> going = project.Categories.Where(c => c.Going > 0).ToList();
            int fresh = project.Categories.Sum(c => c.NewCount);
            SetText("GoingText", (going.Count == 0 ? "Nothing: the masters will hold everything in the main file." : string.Join("\n", going.Select(c => c.Name + ": " + c.Going.ToString("N0") + " of " + c.Items.Count.ToString("N0")))) +
                                 (fresh > 0 ? "\n\n" + Count(fresh, "item") + " new since these settings were saved" : ""));
            SetText("SetNote", storeProblem.Length > 0 ? storeProblem + "." : dirty ? "Changed since they were saved. A build uses what is on the screen." : store.Sets.Count == 0 ? "Nothing is saved in this file yet." : "");
        }

        private string NameOf(int year) { return TbNames.Make(settings.Pattern, year, NextVersion(), project.Title, DateTime.Now); }

        // ---------------------------------------------------------- saving the settings

        private TbSettings Captured(string name, bool seen)
        {
            TbSettings captured = settings.Copy();
            captured.Name = name;
            TbPlan.Capture(project, captured, seen);
            return captured;
        }

        /// <summary>Changes a copy of what is in the main file, writes it, and only then shows it.</summary>
        private void Store(string what, Action<TbStoreData> change, string opened)
        {
            if (storeProblem.Length > 0)
            {
                SetStatus(storeProblem + ". Nothing was written over them", "Red");
                return;
            }
            TbStoreData next = TbJson.Read<TbStoreData>(TbJson.Write(store));
            change(next);
            Ask("save settings", "Saving the settings", app => { main.Save(next); return null; }, result =>
            {
                store = next;
                TbSettings open = opened == null ? null : store.Named(opened);
                if (open != null) Use(open);
                else Use(store.Opening());
                SetStatus(what + ". Save or sync the main file to keep these settings", "Green");
            });
        }

        private void SaveAs(string title, string start, Action<string> save)
        {
            Prompt(title, "", start, null, Press("Blue:Save", name =>
            {
                if (name.Length == 0) SetStatus("Give the settings a name", "Orange");
                else save(name);
            }), Press("Ghost:Cancel", null));
        }

        private void Export()
        {
            var dialog = new SaveFileDialog { Title = "Export settings", Filter = "Template Builder settings (*.json)|*.json", FileName = settings.Name + ".json" };
            if (dialog.ShowDialog(Win) != true) return;
            TbJson.Save(dialog.FileName, Captured(settings.Name, true));
            SetStatus("Exported to " + dialog.FileName, "Green");
        }

        private void Import()
        {
            var dialog = new OpenFileDialog { Title = "Import settings", Filter = "Template Builder settings (*.json)|*.json" };
            if (dialog.ShowDialog(Win) != true) return;
            TbSettings found;
            try { found = TbJson.Read<TbSettings>(File.ReadAllText(dialog.FileName, Encoding.UTF8)); }
            catch (Exception error) { throw new TbStop("That file could not be read: " + error.Message); }
            if (found == null || (found.Categories.Count == 0 && found.VersionParameter.Length == 0)) throw new TbStop("There are no Template Builder settings in that file");
            string name = found.Name;
            for (int i = 2; store.Named(name) != null; i++) name = found.Name + " " + i;
            found.Name = name;
            Store("Imported \"" + name + "\"", data => data.Put(found), name);
        }

        // ---------------------------------------------------------- the Settings page

        private void ShowCategories(TbCategory selected)
        {
            var list = Find<ListBox>("CategoryList");
            var old = list.SelectedItem as CategoryRow;
            string key = selected != null ? selected.Key : old != null && old.Category == null ? Fields : old != null ? old.Category.Key : null;
            List<CategoryRow> rows = project.Categories.Select(c => new CategoryRow
            {
                Category = c, Group = c.Group, Name = c.Name, NewText = c.NewCount > 0 ? c.NewCount + " new" : "",
                Detail = TbMode.Text(c.Mode) + "   " + (c.Going == 0 ? c.Items.Count.ToString("N0") + " stay" : c.Going.ToString("N0") + " of " + c.Items.Count.ToString("N0") + " go"),
            }).ToList();
            int set = settings.Fields.Count(f => f.Action != TbField.Keep);
            rows.Add(new CategoryRow { Group = Fields, Name = "Fields", NewText = "", Detail = set == 0 ? "All kept" : Count(set, "field") + " cleared or set" });
            var view = new ListCollectionView(rows);
            view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
            bool before = filling;
            filling = true;
            list.ItemsSource = view;
            list.SelectedItem = rows.FirstOrDefault(r => (r.Category == null ? Fields : r.Category.Key) == key) ?? rows[0];
            filling = before;
            if (selected == null) ShowItems();
        }

        private void ShowItems()
        {
            var row = Find<ListBox>("CategoryList").SelectedItem as CategoryRow;
            if (row == null) return;
            bool fields = row.Category == null;
            Show("ItemTable", !fields);
            Show("FieldTable", fields);
            Show("ItemTools", !fields);
            Show("ModeCombo", !fields);
            SetText("CategoryName", fields ? Fields : row.Name);
            SetText("CategoryNote", fields ? "The version, and the date and publisher if they are on, are written after these." : "");
            if (fields)
            {
                Find<DataGrid>("FieldTable").ItemsSource = project.Parameters.Where(p => !p.ReadOnly && p.Name != settings.VersionParameter).Select(p =>
                {
                    TbField field = settings.Fields.FirstOrDefault(f => f.Name == p.Name);
                    if (field == null) settings.Fields.Add(field = new TbField { Name = p.Name });
                    return new FieldRow { Field = field, Now = p.Value, Changed = Changed };
                }).ToList();
                return;
            }
            bool before = filling;
            filling = true;
            var modes = Find<ComboBox>("ModeCombo");
            modes.Items.Clear();
            foreach (string mode in row.Category.Modes) modes.Items.Add(new ComboBoxItem { Content = TbMode.Text(mode), Tag = mode });
            modes.SelectedItem = modes.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == row.Category.Mode);
            filling = before;
            var view = new ListCollectionView(row.Category.Items);
            if (row.Category.Items.Any(i => i.Folder.Length > 0) && row.Category.Key != "drawn") view.GroupDescriptions.Add(new PropertyGroupDescription("Folder"));
            view.Filter = o => RevoChrome.MatchesText(((TbItem)o).Name + " " + ((TbItem)o).Folder, Find<TextBox>("ItemSearch").Text);
            Find<DataGrid>("ItemTable").ItemsSource = view;
            ShowTicks(row.Category);
        }

        /// <summary>Ticks only mean something in three of the modes, so they are only shown in those.</summary>
        private void ShowTicks(TbCategory category)
        {
            bool used = category.Mode != TbMode.KeepAll && category.Mode != TbMode.RemoveAll;
            Find<DataGrid>("ItemTable").Columns[0].Visibility = used ? Visibility.Visible : Visibility.Collapsed;
            Find("TickAllButton").IsEnabled = Find("TickNoneButton").IsEnabled = used;
            SetText("CategoryNote", category.Mode == TbMode.KeepTicked ? "Anything not ticked goes, new items too" : category.Mode == TbMode.RemoveTicked ? "Only what is ticked goes" :
                category.Mode == TbMode.RemoveUnused ? "What Revit reports as unused goes, but for ticked items" : category.Mode == TbMode.RemoveAll ? "To keep a few as samples, choose Keep ticked" : "");
        }

        private void Tick(IEnumerable<object> items, bool on)
        {
            ticking = true;
            try { foreach (TbItem item in items.OfType<TbItem>().ToList()) item.Ticked = on; }
            finally { ticking = false; }
            Decided();
        }

        private IEnumerable<object> Shown() { return ((ICollectionView)Find<DataGrid>("ItemTable").ItemsSource).Cast<object>(); }

        private static IEnumerable<object> InGroup(CollectionViewGroup group)
        {
            return group.Items.SelectMany(i => i is CollectionViewGroup inner ? InGroup(inner) : new[] { i });
        }

        // ---------------------------------------------------------- the Preview page

        private IEnumerable<PreviewRow> PreviewRows()
        {
            return project.Categories.SelectMany(c => c.Items.Select(i => new PreviewRow { Category = c.Name, Name = i.Name, Folder = i.Folder, Outcome = i.Outcome, Remove = i.Remove }))
                .Concat(project.AlwaysKept.Select(name => new PreviewRow { Category = "Always kept", Name = name, Folder = "", Outcome = "Keep" }));
        }

        private void ShowPreview()
        {
            int which = Find<ComboBox>("ShowCombo").SelectedIndex;
            string term = Find<TextBox>("PreviewSearch").Text;
            Find<DataGrid>("PreviewTable").ItemsSource = PreviewRows().Where(r => (which == 2 || r.Remove == (which == 0)) && RevoChrome.MatchesText(r.Category + " " + r.Name + " " + r.Folder, term)).ToList();
            int going = project.Items.Count(i => i.Remove), staying = project.Items.Count(i => !i.Remove);
            SetText("PreviewText", going.ToString("N0") + " go, " + staying.ToString("N0") + " stay." + (project.Categories.Any(c => c.Mode == TbMode.RemoveUnused) ? " Removing these can leave more unused in the categories set to Remove unused; those go too, and are in the report." : ""));
        }

        private void Excel()
        {
            var dialog = new SaveFileDialog { Title = "Export the preview", Filter = "Excel workbook (*.xlsx)|*.xlsx", FileName = project.Title + " - template preview.xlsx" };
            if (dialog.ShowDialog(Win) != true) return;
            Func<bool, List<List<string>>> rows = remove => new[] { new List<string> { "Category", "Item", "Folder", "What happens" } }
                .Concat(PreviewRows().Where(r => r.Remove == remove).Select(r => new List<string> { r.Category, r.Name, r.Folder, r.Outcome })).ToList();
            var summary = new[] { new List<string> { "Group", "Category", "Mode", "Go", "Stay" } }
                .Concat(project.Categories.Select(c => new List<string> { c.Group, c.Name, TbMode.Text(c.Mode), c.Going.ToString(), (c.Items.Count - c.Going).ToString() })).ToList();
            FmXlsx.WriteWorkbook(dialog.FileName, new List<FmSheet>
            {
                new FmSheet { Name = "Summary", Rows = summary, Widths = new double[] { 24, 40, 18, 10, 10 } },
                new FmSheet { Name = "Going", Rows = rows(true), Widths = new double[] { 34, 60, 40, 30 } },
                new FmSheet { Name = "Staying", Rows = rows(false), Widths = new double[] { 34, 60, 40, 30 } },
            });
            SetStatus("Exported to " + dialog.FileName, "Green");
        }

        // ---------------------------------------------------------- checks before a build

        private void Start(bool trial)
        {
            List<TbYear> ticked = Ticked();
            TbParameter parameter = VersionParameter;
            string next = NextVersion();
            int whole;
            string wrong = ticked.Count == 0 ? "Tick at least one year"
                : ticked.All(y => y.Year.ToString() != project.Year) ? "Tick " + project.Year + ": the later years are made from its template"
                : parameter == null ? "Choose the parameter that holds the version" : parameter.ReadOnly ? settings.VersionParameter + " is read-only, so it cannot hold the version"
                : next.Length == 0 ? "Type the next version" : parameter.Whole && !int.TryParse(next, out whole) ? settings.VersionParameter + " only takes a whole number"
                : TbNames.Problem(settings.Pattern, ticked.Select(y => y.Year), next, project.Title, DateTime.Now);
            foreach (string name in new[] { settings.DateParameter, settings.PublisherParameter })
            {
                if (name.Length == 0 || wrong.Length > 0) continue;
                TbParameter other = project.Parameters.FirstOrDefault(p => p.Name == name);
                if (other == null || other.ReadOnly || other.Whole) wrong = "\"" + name + "\" cannot be written with a date or a name. Choose another or switch it off";
            }
            if (wrong.Length > 0)
            {
                Find<RadioButton>("BuildTab").IsChecked = true;
                SetStatus(wrong, "Orange");
                return;
            }

            settings = Captured(settings.Name, false);
            Ask("check", "Reading the main file", app => main.Read(true), result =>
            {
                var reading = (TbMain.Reading)result;
                string before = VersionNow;
                Take(reading);
                TbPlan.Apply(project, settings);
                Fill2();
                if (VersionNow != before) throw new TbStop("The version in the main file is now \"" + VersionNow + "\". Check the next one and press again");
                if (project.Modified || project.Path.Length == 0 && !project.Cloud)
                {
                    if (project.Path.Length == 0 && !project.Cloud) throw new TbStop("The main file has never been saved. Save it first");
                    Prompt("The main file has changes that are not saved", "The masters are made from the saved file, so it has to be up to date first." + (project.Workshared ? " Sync now synchronises with central and gives back what you have borrowed." : ""),
                        null, null, Press(project.Workshared ? "Blue:Sync now" : "Blue:Save now", x => Ask("sync", project.Workshared ? "Synchronising the main file" : "Saving the main file", app => main.Sync(app), done => Start(trial))), Press("Ghost:Cancel", null));
                    return;
                }
                if (reading.Borrowed.Length > 0) throw new TbStop(reading.Borrowed);
                if (source.Length == 0) throw new TbStop("Revit's saved copy of the main file was not found on this computer. " + (project.Cloud ? "Sync it, or close and open it again, then retry" : "Save it first"));
                Look(trial, ticked, next);
            });
        }

        /// <summary>Fill, keeping the version choice: used when the project was read again in the middle of a build.</summary>
        private void Fill2()
        {
            string chosen = new[] { "V_next", "V_main", "V_same", "V_type" }.First(n => Find<RadioButton>(n).IsChecked == true || n == "V_type");
            bool unsaved = dirty;
            Fill();
            Find<RadioButton>(chosen).IsChecked = true;
            dirty = unsaved;
            Refresh();
        }

        /// <summary>The masters folder can be a slow network one, so it is looked at off this thread.</summary>
        private void Look(bool trial, List<TbYear> ticked, string next)
        {
            SetStatus("Checking the masters folder", "Blue");
            SetBusy(true);
            string path = settings.FolderHere(), file = project.Path, from = source;
            Task.Run(() =>
            {
                var found = new Folder { Problem = TbRun.SpaceProblem(from, ticked.Count) };
                if (trial || found.Problem.Length > 0) return found;
                found.Problem = TbPublish.FolderProblem(path, file, out found.Ask);
                if (found.Problem.Length > 0) return found;
                found.Manifest = TbManifest.Load(path);
                found.Unlisted = TbPublish.Unlisted(path, found.Manifest);
                found.Edited = TbPublish.Edited(path, found.Manifest);
                string open = TbPublish.InUse(path, found.Manifest == null ? new List<string>() : found.Manifest.Files.Select(f => f.Name));
                if (open.Length > 0) found.Problem = open + " is open somewhere. Close it first";
                return found;
            }).ContinueWith(task => Win.Dispatcher.BeginInvoke(new Action(() => Guard("folder", () =>
            {
                SetBusy(false);
                if (task.Exception != null) throw task.Exception.GetBaseException();
                if (task.Result.Problem.Length > 0) throw new TbStop(task.Result.Problem);
                SetStatus("");
                Confirm(trial, ticked, next, task.Result);
            }))));
        }

        // ---------------------------------------------------------- the Confirm page

        private Action go;

        private TextBlock Line(System.Windows.Controls.Panel list, string text, string colour = "Text", double left = 0)
        {
            var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(left, 2, 0, 2) };
            line.SetResourceReference(TextBlock.ForegroundProperty, colour + "Brush");
            list.Children.Add(line);
            return line;
        }

        private void Section(System.Windows.Controls.Panel list, string text)
        {
            TextBlock head = Line(list, text, "Blue");
            head.FontWeight = FontWeights.SemiBold;
            head.Margin = new Thickness(0, 12, 0, 3);
        }

        private CheckBox Box(System.Windows.Controls.Panel list, string text, bool on)
        {
            var box = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = on, Margin = new Thickness(0, 3, 0, 3) };
            list.Children.Add(box);
            return box;
        }

        private void Confirm(bool trial, List<TbYear> ticked, string next, Folder found)
        {
            var list = Find<StackPanel>("ConfirmList");
            list.Children.Clear();
            SetText("ConfirmHead", trial ? "Test build: nothing will be published" : "Build and publish?");
            var must = new List<CheckBox>();

            Section(list, "Version");
            Line(list, (VersionNow.Length > 0 ? VersionNow : "(empty)") + "  to  " + next + (trial ? ", in the test files only" : ", in every master and then in the main file"));
            string last = store.LastVersion.Length > 0 ? store.LastVersion : found.Manifest == null ? "" : found.Manifest.Version;
            if (!trial && last.Length > 0 && TbVersion.Compare(next, last) < 0) must.Add(Box(list, "This is lower than " + last + ", the last version published. Publish it anyway", false));

            Section(list, "Files");
            foreach (TbYear year in ticked) Line(list, NameOf(year.Year));
            Line(list, project.Workshared ? "Revit opens in the background for each year, one at a time. The masters contain no worksets." : "Revit opens in the background for each year, one at a time.", "Muted");

            List<TbItem> fresh = TbPlan.NewAndGoing(project);
            var keep = new Dictionary<TbItem, CheckBox>();
            if (fresh.Count > 0)
            {
                Section(list, Count(fresh.Count, "new item") + " would be removed. Tick what to keep");
                foreach (TbItem item in fresh) keep.Add(item, Box(list, project.Categories.First(c => c.Items.Contains(item)).Name + ": " + item.Name, false));
            }

            Section(list, "Removed from the copy");
            List<TbCategory> going = project.Categories.Where(c => c.Going > 0).ToList();
            if (going.Count == 0) Line(list, "Nothing");
            foreach (TbCategory category in going) Line(list, category.Name + ": " + category.Going.ToString("N0") + " of " + category.Items.Count.ToString("N0"));
            Line(list, "The main file itself is not touched" + (trial ? "." : ", but for its version once the masters are published."), "Muted");

            var leave = new Dictionary<string, CheckBox>();
            var replace = new Dictionary<string, CheckBox>();
            if (!trial)
            {
                var names = new HashSet<string>(ticked.Select(y => NameOf(y.Year)), StringComparer.OrdinalIgnoreCase);
                List<TbMaster> old = found.Manifest == null ? new List<TbMaster>() : found.Manifest.Files;
                List<TbMaster> behind = old.Where(f => ticked.All(y => y.Year != f.Year)).ToList(), replaced = old.Except(behind).ToList();
                Section(list, "In " + settings.FolderHere());
                if (found.Ask.Length > 0) must.Add(Box(list, found.Ask + ". Publish here anyway", false));
                Line(list, replaced.Count == 0 ? "Nothing published from here is replaced" : "Replaced: " + string.Join(", ", replaced.Select(f => f.Name)));
                if (found.Edited.Count > 0) must.Add(Box(list, "Edited since published: " + string.Join(", ", found.Edited) + ". Replace all the same", false));
                foreach (TbMaster one in behind) leave.Add(one.Name, Box(list, "Leave " + one.Name + ", which stays behind at " + one.Version + ". Untick to remove it", true));
                if (found.Unlisted.Count > 0)
                {
                    Line(list, "Templates already there that this tool did not publish. Tick any the new set replaces:", "Muted");
                    foreach (string name in found.Unlisted) replace.Add(name, Box(list, name + (names.Contains(name) ? "   (the new set has a file of this name)" : ""), false));
                }
            }

            Find<Button>("GoButton").Content = trial ? "Start test build" : "Build and publish";
            Func<bool> ready = () => must.All(b => b.IsChecked == true) && replace.All(r => r.Value.IsChecked == true || ticked.All(y => !NameOf(y.Year).Equals(r.Key, StringComparison.OrdinalIgnoreCase)));
            Action check = () => Find("GoButton").IsEnabled = ready();
            foreach (CheckBox box in must.Concat(replace.Values)) box.Click += (s, a) => check();
            check();
            go = () =>
            {
                foreach (KeyValuePair<TbItem, CheckBox> one in keep.Where(k => k.Value.IsChecked == true)) one.Key.Ticked = true;
                TbPlan.Decide(project);
                var job = new TbRun
                {
                    Source = source, Stamp = project.Stamp, Facts = TbFacts.Of(project, VersionNow),
                    Years = ticked.OrderBy(y => y.Year).Select(y => new TbYearRun { Year = y.Year, Exe = y.Exe, Name = NameOf(y.Year) }).ToList(),
                    Job = new TbJob
                    {
                        Workshared = project.Workshared, Settings = Captured(settings.Name, false), OldVersion = VersionNow, NewVersion = next, User = project.User,
                        Remove = project.Items.Where(i => i.Remove).Select(i => i.Uid).ToList(),
                    },
                };
                if (!trial)
                    job.Publish = new TbPublishJob
                    {
                        Folder = settings.FolderHere(), KeepPrevious = settings.KeepPrevious, User = project.User, MainFile = project.Title, Settings = settings.Name, Version = next, EditedOk = found.Edited,
                        Leave = leave.Where(l => l.Value.IsChecked == true).Select(l => l.Key).ToList(), AlsoReplace = replace.Where(r => r.Value.IsChecked == true).Select(r => r.Key).ToList(),
                    };
                Launch(job);
            };
            Page("Confirm");
        }

        // ---------------------------------------------------------- the run

        /// <summary>Asked of Revit once more at the last moment: what is copied has to be what was shown.</summary>
        private void Launch(TbRun job)
        {
            Ask("start", "Starting", app => main.Changed(job.Stamp), result =>
            {
                string changed = (string)result;
                if (changed.Length > 0)
                {
                    run = null;
                    Page("Build");
                    SetStatus(changed + ". Press Build again", "Orange");
                    return;
                }
                run = job;
                ended = false;
                versionWritten = false;
                TbRun.ClearOld();
                TbLog.Add("run: " + string.Join(", ", job.Years.Select(y => y.Year + " " + y.State)) + ", version " + job.Job.OldVersion + " -> " + job.Job.NewVersion + ", " + job.Job.Remove.Count + " items go, " + (job.Publish == null ? "test build" : "publish to " + job.Publish.Folder));
                job.Start();
                Page("Report");
                timer.Start();
                ShowRun();
            });
        }

        private void ShowRun()
        {
            if (run == null) return;
            bool running = run.Running;
            Show("ProgressHost", running);
            Find<Button>("CancelButton").Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            if (running)
            {
                foreach (string name in new[] { "RetryButton", "OpenButton", "AgainButton", "DoneButton" }) Show(name, false);
                double part = Math.Max(0, Math.Min(1, run.Part));
                ((ColumnDefinition)Win.FindName("ProgressDone")).Width = new GridLength(part, GridUnitType.Star);
                ((ColumnDefinition)Win.FindName("ProgressLeft")).Width = new GridLength(1 - part, GridUnitType.Star);
                SetText("ProgressText", run.Stage + "   " + part.ToString("P0"));
                SetText("ReportHead", run.Cancelled ? "Cancelling" : run.Publish == null ? "Test build" : "Building version " + run.Job.NewVersion);
            }
            ShowReport();
            if (running || ended) return;
            ended = true;
            timer.Stop();
            Finished();
        }

        private string shownReport = "";

        private void ShowReport()
        {
            // Only drawn again when something in it has changed, so an opened list of details stays open.
            string state = run.Running + "|" + versionWritten + "|" + string.Join("|", run.Years.Select(y => y.State + y.Checks.Count + y.Error));
            if (state == shownReport) return;
            shownReport = state;
            var list = Find<StackPanel>("ReportList");
            list.Children.Clear();
            foreach (TbYearRun year in run.Years)
            {
                string mark = year.State == TbYearRun.Passed ? "\u2713" : year.State == TbYearRun.Failed ? "\u2715" : year.State == TbYearRun.Working ? "\u2022" : " ";
                TextBlock head = Line(list, mark + "  " + year.Year + "   " + year.Name, year.State == TbYearRun.Passed ? "Green" : year.State == TbYearRun.Failed ? "Red" : year.State == TbYearRun.Working ? "Blue" : "Muted");
                head.FontWeight = FontWeights.SemiBold;
                head.Margin = new Thickness(0, 10, 0, 2);
                if (year.Error.Length > 0) Line(list, year.Error, "Red", 20);
                foreach (TbCheck check in year.Checks)
                {
                    string colour = check.Level == TbCheck.Red ? "Red" : check.Level == TbCheck.Amber ? "Orange" : "Text";
                    if (check.Details.Count == 0)
                    {
                        Line(list, check.Text, colour, 20);
                        continue;
                    }
                    var more = new Expander { Header = check.Text, Margin = new Thickness(18, 2, 0, 2) };
                    more.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, colour + "Brush");
                    var details = new StackPanel();
                    foreach (string one in check.Details.Take(200)) Line(details, one, "Muted", 24);
                    if (check.Details.Count > 200) Line(details, "and " + (check.Details.Count - 200).ToString("N0") + " more, in the debug log", "Muted", 24);
                    more.Content = details;
                    list.Children.Add(more);
                }
            }
        }

        private void Finished()
        {
            bool trial = run.Publish == null, good = run.Error.Length == 0;
            Show("RetryButton", !good);
            Find<Button>("RetryButton").Content = run.Built ? "Retry publishing" : "Retry failed years";
            Show("OpenButton", good);
            Show("AgainButton", false);
            Show("DoneButton", true);
            if (!good) SetText("ReportHead", run.Error);
            else if (trial) SetText("ReportHead", "Test build passed. Nothing was published and the main file is unchanged");
            else
            {
                SetText("ReportHead", "Version " + run.Job.NewVersion + " is published. Writing it to the main file");
                TbRun done = run;
                Task.Run(() => done.Clear());
                Write();
            }
        }

        private void Write()
        {
            TbRun done = run;
            Show("AgainButton", false);
            Ask("write version", "Writing the version to the main file", app =>
            {
                main.WriteVersion(done.Job.Settings, done.Job.NewVersion, done.Job.User);
                return main.Read(false);
            }, result =>
            {
                versionWritten = true;
                Take((TbMain.Reading)result);
                TbPlan.Apply(project, settings);
                bool unsaved = dirty;
                Fill();
                dirty = unsaved;
                SetText("ReportHead", "Version " + done.Job.NewVersion + " is published, and the main file carries it. " + (project.Workshared ? "Sync" : "Save") + " the main file to keep it");
            }, why =>
            {
                SetText("ReportHead", "The masters are published and good, but the main file still says " + done.Job.OldVersion + ": " + why);
                SetStatus("The version was not written to the main file", "Red");
                Show("AgainButton", true);
            });
        }

        private void Retry()
        {
            TbRun failed = run;
            Launch(failed);
        }

        // ---------------------------------------------------------- wiring

        private void Pick(string title, Func<string> get, Action<string> set, bool canBeOff)
        {
            var list = new List<TbParameter>();
            if (canBeOff) list.Add(new TbParameter());
            list.AddRange(project.Parameters.Where(p => !canBeOff || !p.Whole));
            Prompt(title, "Type to search the Project Information parameters.", "", list, Press("Blue:Use it", name =>
            {
                set(name);
                settings.Fields.RemoveAll(f => f.Name == name);
                Changed();
            }), Press("Ghost:Cancel", null));
        }

        private void Wire()
        {
            foreach (string page in new[] { "Build", "Settings", "Preview" })
            {
                string name = page;
                Find<RadioButton>(page + "Tab").Checked += (s, a) => Guard("page", () =>
                {
                    Page(name);
                    if (name == "Settings") ShowCategories(null);
                    if (name == "Preview") ShowPreview();
                });
            }
            foreach (CheckBox box in yearBoxes.Values)
                box.Click += (s, a) => Guard("years", () =>
                {
                    // Years this PC cannot make stay in the settings for a PC that can.
                    settings.Years = yearBoxes.Where(y => y.Value.IsEnabled ? y.Value.IsChecked == true : settings.Years.Contains(y.Key)).Select(y => y.Key).ToList();
                    Changed();
                });
            foreach (string name in new[] { "V_next", "V_main", "V_same", "V_type" }) Find<RadioButton>(name).Checked += (s, a) => Guard("version", Refresh);
            Find<TextBox>("TypedBox").TextChanged += (s, a) => Guard("version", Refresh);
            Text("FolderBox", text => settings.Folder = TbSettings.Portable(text));
            Text("PatternBox", text => settings.Pattern = text);
            Text("KeepBox", text =>
            {
                int keep;
                if (int.TryParse(text, out keep) && keep >= 0 && keep <= 20) settings.KeepPrevious = keep;
                else SetStatus("Keep takes a number from 0 to 20", "Orange");
            });
            Find<ComboBox>("SetCombo").SelectionChanged += (s, a) => Guard("settings", () =>
            {
                var item = Find<ComboBox>("SetCombo").SelectedItem as ComboBoxItem;
                if (filling || item == null || !(item.Tag is string name)) return;
                if (!dirty) { Use(store.Named(name)); return; }
                Prompt("Leave the changes you have made?", "They have not been saved.", null, null, Press("Orange:Leave them", x => Use(store.Named(name))), Press("Ghost:Stay here", x => { bool was = dirty; Fill(); dirty = was; Refresh(); }));
            });

            On("SaveButton", () =>
            {
                if (store.Named(settings.Name) == null) SaveAs("Name these settings", settings.Name, name => Put(name));
                else Put(settings.Name);
            });
            On("SaveAsButton", () => SaveAs("Save as", settings.Name, name => Put(name)));
            On("RenameButton", () =>
            {
                string old = settings.Name;
                SaveAs("Rename \"" + old + "\"", old, name =>
                {
                    if (store.Named(name) != null && !name.Equals(old, StringComparison.OrdinalIgnoreCase)) throw new TbStop("There are already settings called \"" + name + "\"");
                    TbSettings captured = Captured(name, true);
                    Store("Renamed", data =>
                    {
                        bool wasDefault = data.Default.Equals(old, StringComparison.OrdinalIgnoreCase);
                        data.Sets.RemoveAll(set => set.Name.Equals(old, StringComparison.OrdinalIgnoreCase));
                        data.Put(captured);
                        if (wasDefault) data.Default = name;
                    }, name);
                });
            });
            On("DeleteButton", () =>
            {
                string name = settings.Name;
                if (store.Named(name) == null) { SetStatus("These settings are not saved", "Orange"); return; }
                Prompt("Delete \"" + name + "\"?", "They are taken out of the main file.", null, null, Press("Orange:Delete", x => Store("Deleted", data =>
                {
                    data.Sets.RemoveAll(set => set.Name == name);
                    if (data.Named(data.Default) == null) data.Default = data.Sets.Count > 0 ? data.Sets[0].Name : "";
                }, null)), Press("Ghost:Cancel", null));
            });
            On("DefaultButton", () =>
            {
                if (store.Named(settings.Name) == null) { SetStatus("Save these settings first", "Orange"); return; }
                TbSettings captured = Captured(settings.Name, true);
                Store("\"" + settings.Name + "\" is the default", data => { data.Put(captured); data.Default = captured.Name; }, settings.Name);
            });
            On("ExportButton", Export);
            On("ImportButton", Import);
            On("ParameterButton", () => Pick("Which parameter holds the version?", () => settings.VersionParameter, name => settings.VersionParameter = name, false));
            On("DateButton", () => Pick("Write the date to", () => settings.DateParameter, name => settings.DateParameter = name, true));
            On("PublisherButton", () => Pick("Write the publisher to", () => settings.PublisherParameter, name => settings.PublisherParameter = name, true));
            On("BrowseButton", () =>
            {
                using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "The masters folder", SelectedPath = Find<TextBox>("FolderBox").Text })
                    if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) Find<TextBox>("FolderBox").Text = dialog.SelectedPath;
            });

            Find<ListBox>("CategoryList").SelectionChanged += (s, a) => Guard("category", () => { if (!filling) ShowItems(); });
            Find<ComboBox>("ModeCombo").SelectionChanged += (s, a) => Guard("mode", () =>
            {
                var item = Find<ComboBox>("ModeCombo").SelectedItem as ComboBoxItem;
                var row = Find<ListBox>("CategoryList").SelectedItem as CategoryRow;
                if (filling || item == null || row == null || row.Category == null) return;
                ticking = true;
                try { TbPlan.SetMode(row.Category, (string)item.Tag); }
                finally { ticking = false; }
                ShowTicks(row.Category);
                Decided();
            });
            Find<TextBox>("ItemSearch").TextChanged += (s, a) => Guard("search", () => (Find<DataGrid>("ItemTable").ItemsSource as ICollectionView)?.Refresh());
            On("TickAllButton", () => Tick(Shown(), true));
            On("TickNoneButton", () => Tick(Shown(), false));
            Find<DataGrid>("ItemTable").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, a) => Guard("folder", () =>
            {
                var button = a.OriginalSource as Button;
                var group = button == null ? null : button.DataContext as CollectionViewGroup;
                if (group != null && Find("TickAllButton").IsEnabled) Tick(InGroup(group), (string)button.Tag == "tick");
            })));

            Find<TextBox>("PreviewSearch").TextChanged += (s, a) => Guard("search", ShowPreview);
            Find<ComboBox>("ShowCombo").SelectionChanged += (s, a) => Guard("show", () => { if (project != null) ShowPreview(); });
            On("ExcelButton", Excel);
            Find<TextBox>("AskBox").TextChanged += (s, a) => FillPick?.Invoke();
            Find<ListBox>("AskList").MouseDoubleClick += (s, a) => { if (askValue() != null) askEnter?.Invoke(); };

            On("BuildButton", () => Start(false));
            On("TestButton", () => Start(true));
            On("GoButton", () => go());
            On("BackButton", ToBuild);
            On("DoneButton", ToBuild);
            On("RetryButton", Retry);
            On("AgainButton", Write);
            On("CancelButton", () =>
            {
                TbRun going = run;
                Task.Run(() => { if (!going.Cancel()) Win.Dispatcher.BeginInvoke(new Action(() => SetStatus("The masters are being replaced, which cannot be stopped half way", "Orange"))); });
            });
            On("OpenButton", () => Process.Start(new ProcessStartInfo(run.Publish == null ? Path.GetDirectoryName(run.FileOf(run.Years[0])) : run.Publish.Folder) { UseShellExecute = true }));
            Find<CheckBox>("DebugCheck").Click += (s, a) =>
            {
                TbLog.ToFile = Find<CheckBox>("DebugCheck").IsChecked == true;
                TbUserSettings.Set("debug", TbLog.ToFile ? "1" : "0");
            };
            On("CopyDebugButton", () =>
            {
                Clipboard.SetText(TbLog.Text());
                SetStatus("Debug log copied", "Green");
            });
            Win.Closing += (s, a) =>
            {
                if (run == null || !run.Running) return;
                a.Cancel = true;
                TbRun going = run;
                Prompt("Stop the build and close?", "The masters folder is unchanged until every year has passed.", null, null, Press("Orange:Stop and close", x =>
                {
                    if (!going.Cancel()) { SetStatus("The masters are being replaced. Wait for it to finish", "Orange"); return; }
                    run = null;
                    timer.Stop();
                    Win.Close();
                }), Press("Ghost:Carry on", null));
            };
            foreach (string name in new[] { "RetryButton", "OpenButton", "AgainButton", "DoneButton" }) Show(name, false);
        }

        private void Put(string name)
        {
            TbSettings captured = Captured(name, true);
            Store("Saved \"" + name + "\"", data => data.Put(captured), name);
        }

        private void Text(string box, Action<string> set)
        {
            Find<TextBox>(box).TextChanged += (s, a) => Guard(box, () =>
            {
                if (filling) return;
                SetStatus("");
                set(Find<TextBox>(box).Text);
                Changed();
            });
        }

        private void ToBuild()
        {
            shownReport = "";
            Find<RadioButton>("BuildTab").IsChecked = true;
            Page("Build");
            Refresh();
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (Find("AskPanel").Visibility != Visibility.Visible) return;
            if (key == Key.Enter) { args.Handled = true; askEnter?.Invoke(); }
            if (key == Key.Escape) { args.Handled = true; askEscape?.Invoke(); }
        }

        protected override void OnClosed()
        {
            Closed = true;
            timer.Stop();
            runner.Alive = false;
            runner.OnBusy = null;
            runner.OnWatchdog = null;
            if (ReferenceEquals(Current, this)) Current = null;
            TbLog.Add("window closed");
        }

        public void Show()
        {
            RevoChrome.OwnToRevit(Win, uiapp);
            RevoChrome.ReturnToRevitOnClose(Win, uiapp);
            Win.Show();
        }

        public void BringBack()
        {
            if (Drawer.Parked) Drawer.Expand();
            Win.Activate();
        }
    }
}
