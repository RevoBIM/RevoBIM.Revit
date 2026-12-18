using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>Setting up a shift: when, in which Revit, which models, what to do and how to leave them.</summary>
    internal sealed class ShiftWindow : Window
    {
        internal readonly NsShift Shift;
        private readonly List<NsCard> cards = NsCard.All();

        private readonly TextBox name = Box(""), time = Box("", 70), comment = Box(""), limit = Box("", 60), countdown = Box("", 60);
        private readonly ComboBox repeat, date, monthDay, revit, worksets, finish, after, retries;
        private readonly CheckBox[] days;
        private readonly CheckBox wake, catchUp, onlyChanged, compact, show;
        private readonly Suggest worksetNames, worksetFilter;
        private readonly ComboBox worksetWay;
        private readonly TextBlock worksetPreview = Ui.Muted("");
        private readonly StackPanel worksetList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        private readonly FrameworkElement filterRow;
        private readonly StackPanel models = new StackPanel(), routines = new StackPanel();
        private readonly TextBlock problem = Ui.Text("", 12.5, false, "OrangeBrush");
        private readonly FrameworkElement dateRow, daysRow, monthRow, worksetRow, commentRow, countdownRow, timing, afterRow, care;
        // A wake-up's own: its button, and whether it also wakes up by itself.
        private readonly ComboBox accent;
        private readonly CheckBox scheduled;
        private readonly ContentControl badge = new ContentControl();
        private readonly TextBlock routinesSaid = Ui.Muted("");
        private string picture;

        internal ShiftWindow(NsShift shift, bool fresh)
        {
            Shift = shift;
            Title = (fresh ? "New " : "Edit ") + (shift.Tile ? "wake-up" : "shift");
            Width = 760;
            Height = 800;
            MinWidth = 620;
            MinHeight = 420;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            // When
            name.Text = shift.Name;
            time.Text = shift.TimeText;
            repeat = Ui.Combo(new[] { Ui.Choice(NsShift.Once, "Once"), Ui.Choice(NsShift.Daily, "Every day"), Ui.Choice(NsShift.Weekly, "On days of the week"), Ui.Choice(NsShift.Monthly, "Once a month") }, shift.Repeat, 200);
            DateTime first = shift.Date < DateTime.Today ? DateTime.Today : shift.Date;
            date = Ui.Combo(Enumerable.Range(0, 92).Select(ahead => DateTime.Today.AddDays(ahead)).Union(new[] { first }).OrderBy(day => day).Select(day => Ui.Choice(Iso(day), day.ToString("ddd d MMM yyyy"))), Iso(first), 200);
            days = new CheckBox[7];
            var week = new WrapPanel();
            foreach (int day in new[] { 1, 2, 3, 4, 5, 6, 0 }) week.Children.Add(days[day] = Ui.Spaced(Ui.Tick(((DayOfWeek)day).ToString().Substring(0, 3), (shift.Days & 1 << day) != 0), 0, 0, 14, 0));
            monthDay = Ui.Combo(Enumerable.Range(1, 28).Select(day => Ui.Choice(day.ToString(), "Day " + day)).Concat(new[] { Ui.Choice("31", "Last day") }), shift.DayOfMonth.ToString(), 200);
            wake = Ui.Tick("Wake the computer if it is asleep", shift.Wake);
            catchUp = Ui.Tick("If missed, run as soon as possible", shift.CatchUp, "When the computer was off at the time, the shift starts once it is on and you have signed in. You are asked first if you are working.");
            dateRow = Ui.Field("Date", date);
            daysRow = Ui.Field("Days", week);
            monthRow = Ui.Field("Day of the month", monthDay);
            scheduled = Ui.Tick("Wake up by itself at a set time too", shift.On, "Off: only when you press its button. On: Windows Task Scheduler also starts it at this time.");
            timing = Ui.Column(Ui.Field("Repeat", repeat), dateRow, daysRow, monthRow, Ui.Field("Start at", Ui.Row(time, Ui.Spaced(Ui.Muted("24 hour, such as 07:30"), 8, 0, 0, 0))), Wrap(wake, catchUp));
            Border when = shift.Tile ? Section("When", Ui.Muted("It always wakes up when you press its button on the main page."), scheduled, timing)
                                     : Section("When", Ui.Field("Name", name), timing);

            // A wake-up's button
            picture = shift.Picture;
            accent = Ui.Combo(NsShift.Accents.Select(one => Ui.Choice(one.Key, one.Value)), shift.Accent, 200);
            accent.SelectionChanged += (s, e) => ShowBadge();
            name.TextChanged += (s, e) => ShowBadge();
            var look = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            badge.Margin = new Thickness(0, 0, 16, 0);
            DockPanel.SetDock(badge, Dock.Left);
            look.Children.Add(badge);
            look.Children.Add(Ui.Column(
                Ui.Field("Picture", Ui.Row(Ui.Button("Choose a picture", ChoosePicture, "BaseButton", "A PNG, JPG, BMP or ICO. A square one looks best."), Ui.Button("Use the letters", () => { picture = ""; ShowBadge(); }))),
                Ui.Field("Colour", accent)));
            // The name box is in this section for a wake-up, in When for a shift: one box can only be in one place.
            Border button = shift.Tile ? Section("Button", Ui.Field("Name", name), look) : null;

            // Revit and models
            List<RevitInstall> installs = RevitInstall.Find();
            if (shift.Year.Length == 0) shift.Year = installs.LastOrDefault(one => one.Problem.Length == 0)?.Year ?? "";
            IEnumerable<KeyValuePair<string, string>> years = installs.Select(one => Ui.Choice(one.Year, one.ToString()));
            if (shift.Year.Length > 0 && installs.All(one => one.Year != shift.Year)) years = years.Concat(new[] { Ui.Choice(shift.Year, "Revit " + shift.Year + "  (not on this computer)") });
            revit = Ui.Combo(years, shift.Year, 320);
            worksets = Ui.Combo(new[] { Ui.Choice(NsShift.AllOpen, "All worksets open"), Ui.Choice(NsShift.Only, "Only these worksets"), Ui.Choice(NsShift.Filter, "Worksets by name"), Ui.Choice(NsShift.LastViewed, "Worksets as last viewed"), Ui.Choice(NsShift.AllClosed, "All worksets closed") }, shift.Worksets, 320);
            worksetNames = new Suggest(shift.WorksetNames, () => Cards().SelectMany(card => card.Worksets).Distinct().OrderBy(one => one, StringComparer.CurrentCultureIgnoreCase), true);
            worksetRow = Ui.Field("Worksets", worksetNames);
            // By name: those whose name contains, or does not contain, any of the words. "does not contain LINK" leaves the links closed.
            worksetWay = Ui.Combo(new[] { Ui.Choice(NsShift.Lacks, "Open those whose name does not contain"), Ui.Choice(NsShift.Contains, "Open those whose name contains") }, shift.WorksetWay, 290);
            worksetFilter = new Suggest(shift.WorksetFilter, () => Cards().SelectMany(card => card.Worksets).Distinct().OrderBy(one => one, StringComparer.CurrentCultureIgnoreCase), true);
            worksetFilter.Box.ToolTip = "One or more words, separated by semicolons, such as LINK; Shared. Capitals do not matter.";
            var filterLine = new DockPanel();
            worksetWay.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(worksetWay, Dock.Left);
            filterLine.Children.Add(worksetWay);
            filterLine.Children.Add(worksetFilter);
            worksetPreview.Margin = new Thickness(0, 6, 0, 0);
            filterRow = Ui.Field("Worksets", Ui.Column(filterLine, worksetPreview, new ScrollViewer { Content = worksetList, MaxHeight = 230, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }));
            worksetWay.SelectionChanged += (s, e) => PreviewWorksets();
            worksetFilter.Box.TextChanged += (s, e) => PreviewWorksets();
            Border which = Section("Revit and models", Ui.Field("Open with", revit), Ui.Spaced(models, 0, 10, 0, 0),
                Ui.Spaced(Ui.Row(Ui.Button("Add from Autodesk Docs", AddFromDocs, "BaseButton", "Models on ACC, Forma or BIM 360 that Revit has opened on this computer."), Ui.Button("Add files", AddFiles), Ui.Button("Add from Revit", AddFromRevit, "BaseButton", "Models the Night Shift button in Revit was pressed in.")), 0, 8, 0, 0),
                Ui.Field("Open", worksets), worksetRow, filterRow,
                Ui.Spaced(Ui.Muted(shift.Tile ? "A model on Autodesk Docs opens as it does from Revit's Home. A central model on the network opens through your own local file in Documents (model_username.rvt), made if it is not there, with the latest from central brought in." : "A central model is opened as a new local file, which is deleted afterwards. Your own local files are not touched."), 0, 8, 0, 0));

            // Routines
            Border what = Section("Routines", routinesSaid, Ui.Spaced(routines, 0, 4, 0, 0), Ui.Spaced(Ui.Row(Ui.Button("Add a routine", () => EditRoutine(-1))), 0, 8, 0, 0));

            // Finish
            var finishes = new List<KeyValuePair<string, string>> { Ui.Choice(NsShift.Sync, "Synchronise with central and relinquish everything"), Ui.Choice(NsShift.Discard, "Close without saving") };
            if (shift.Tile) finishes.Insert(0, Ui.Choice(NsShift.Open, "Leave them open in Revit for me"));
            finish = Ui.Combo(finishes, shift.Finish, 380);
            comment.Text = shift.Comment;
            compact = Ui.Tick("Compact the model", shift.Compact, "Makes the file smaller, and the synchronise slower.");
            commentRow = Ui.Field("Sync comment", comment);
            onlyChanged = Ui.Tick("Leave a model out if it has not changed since the last good run", shift.OnlyChanged, "Goes by the time of the model's file. A model on Autodesk Docs always runs. Run now always runs.");
            show = Ui.Tick("Show Revit's window while it works", shift.ShowRevit);
            limit.Text = (shift.LimitMinutes / 60.0).ToString("0.##", CultureInfo.InvariantCulture);
            retries = Ui.Combo(new[] { Ui.Choice("0", "Do not try again"), Ui.Choice("1", "Try once more"), Ui.Choice("2", "Try twice more"), Ui.Choice("3", "Try three times more") }, shift.Retries.ToString(), 200);
            after = Ui.Combo(new[] { Ui.Choice(NsShift.Offer, "Shut down, unless somebody says no"), Ui.Choice(NsShift.Ask, "Ask, and stay on without an answer"), Ui.Choice(NsShift.Sleep, "Go to sleep, unless somebody says no"), Ui.Choice(NsShift.Nothing, "Leave the computer on") }, shift.After, 320);
            countdown.Text = shift.Countdown.ToString();
            countdownRow = Ui.Field("Time to say no", Ui.Row(countdown, Ui.Spaced(Ui.Muted("minutes"), 8, 0, 0, 0)));
            afterRow = Ui.Column(Ui.Field("The computer", after), countdownRow,
                Ui.Spaced(Ui.Muted("It does not shut down while another Revit is open, while a program has unsaved work, or when another shift is due within two hours."), 0, 6, 0, 0));
            Border end = Section(shift.Tile ? "When the models are open" : "When the routines are done", Ui.Field("The model", finish), commentRow, afterRow);
            care = Section("If something goes wrong", Ui.Field("Longest time", Ui.Row(limit, Ui.Spaced(Ui.Muted("hours for each model, then it is stopped and closed without saving"), 8, 0, 0, 0))), Ui.Field("If Revit fails", retries), Wrap(onlyChanged, compact, show));

            StackPanel buttons = Ui.Row(Ui.Button("Cancel", Close), Ui.Button(shift.Tile ? "Save wake-up" : "Save shift", Save, "GreenButton"));
            var foot = new DockPanel { Margin = new Thickness(0, 10, -8, 0) };
            DockPanel.SetDock(buttons, Dock.Right);
            foot.Children.Add(buttons);
            foot.Children.Add(problem);
            StackPanel all = shift.Tile ? Ui.Column(button, which, when, what, end, care) : Ui.Column(when, which, what, end, care);
            all.Margin = new Thickness(0, 0, 8, 0);
            Content = Ui.Page(Ui.Scroll(all), foot);
            foreach (ComboBox combo in new[] { repeat, worksets, finish, after }) combo.SelectionChanged += (s, e) => Suit();
            scheduled.Click += (s, e) => Suit();
            Suit();
            ShowBadge();
            ShowModels();
            ShowRoutines();
            Shell.Dress(this, Title, false, true);
        }

        private static string Iso(DateTime day) { return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        private static TextBox Box(string text, double width = double.NaN) { return new TextBox { Text = text, Width = width, MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left }; }
        private static Border Section(string title, params UIElement[] parts) { return Ui.Card(new UIElement[] { Ui.Text(title, 14, true) }.Concat(parts).ToArray()); }

        private static WrapPanel Wrap(params UIElement[] parts)
        {
            var panel = new WrapPanel();
            foreach (UIElement part in parts) panel.Children.Add(part);
            return panel;
        }

        private void Suit()
        {
            string how = Ui.Chosen(repeat);
            Ui.Shown(dateRow, how == NsShift.Once);
            Ui.Shown(daysRow, how == NsShift.Weekly);
            Ui.Shown(monthRow, how == NsShift.Monthly);
            Ui.Shown(worksetRow, Ui.Chosen(worksets) == NsShift.Only);
            Ui.Shown(filterRow, Ui.Chosen(worksets) == NsShift.Filter);
            PreviewWorksets();
            bool sync = Ui.Chosen(finish) == NsShift.Sync, open = Ui.Chosen(finish) == NsShift.Open;
            Ui.Shown(commentRow, sync);
            Ui.Shown(compact, sync);
            Ui.Shown(countdownRow, Ui.Chosen(after) != NsShift.Nothing);
            // Left open, Revit is the user's: nothing to shut down, stop or try again.
            Ui.Shown(afterRow, !open);
            Ui.Shown(care, !open);
            Ui.Shown(timing, !Shift.Tile || scheduled.IsChecked == true);
            routinesSaid.Text = open ? "None are needed. Any here run once the models are open, one after another, and the models are then left open for you."
                                     : "Each model is opened once. All of these run in it one after another, from top to bottom, and only then is it synchronised and closed. If one fails, the rest still run.";
        }

        /// <summary>What the filter opens and closes in the models whose worksets are known.</summary>
        private void PreviewWorksets()
        {
            if (worksetFilter == null || worksetWay == null) return;
            var test = new NsShift { WorksetFilter = worksetFilter.Value, WorksetWay = Ui.Chosen(worksetWay) };
            List<NsCard> known = Cards().Where(card => card.Worksets.Count > 0).ToList();
            worksetList.Children.Clear();
            Ui.Shown(worksetPreview, true);
            if (test.FilterWords().Count == 0) { worksetPreview.Text = "Type a word, such as LINK. Several: LINK; Shared."; return; }
            if (known.Count == 0) { worksetPreview.Text = "Which worksets that is shows here once the model's worksets are known: open it in Revit and press Night Shift there."; return; }
            Ui.Shown(worksetPreview, false);
            foreach (NsCard card in known)
            {
                List<string> open = card.Worksets.Where(test.Opens).ToList(), shut = card.Worksets.Where(one => !test.Opens(one)).ToList();
                if (known.Count > 1)
                {
                    TextBlock name = Ui.Text(card.Model.Name, 12, true);
                    name.Margin = new Thickness(0, worksetList.Children.Count == 0 ? 0 : 10, 0, 4);
                    worksetList.Children.Add(name);
                }
                var columns = new Grid();
                columns.ColumnDefinitions.Add(new ColumnDefinition());
                columns.ColumnDefinitions.Add(new ColumnDefinition());
                columns.Children.Add(WorksetColumn("Included, opened (" + open.Count + ")", "\u2713  ", open, "GreenHoverBrush", 0));
                columns.Children.Add(WorksetColumn("Excluded, closed (" + shut.Count + ")", "\u2715  ", shut, "RedBrush", 1));
                worksetList.Children.Add(columns);
            }
        }

        private static StackPanel WorksetColumn(string heading, string mark, List<string> names, string brush, int column)
        {
            var list = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            Grid.SetColumn(list, column);
            TextBlock title = Ui.Text(heading, 11.5, true, brush);
            title.Margin = new Thickness(0, 0, 0, 3);
            list.Children.Add(title);
            if (names.Count == 0) list.Children.Add(Ui.Muted("none"));
            foreach (string name in names)
            {
                TextBlock line = Ui.Text(mark + name, 11.5, false, brush);
                line.TextTrimming = TextTrimming.CharacterEllipsis;
                line.ToolTip = name;
                list.Children.Add(line);
            }
            return list;
        }

        private void ShowBadge()
        {
            badge.Content = Tiles.Badge(new NsShift { Name = name.Text, Picture = picture, Accent = Ui.Chosen(accent) }, 64);
        }

        private void ChoosePicture()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "A picture for the wake-up's button", Filter = "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.ico)|*.png;*.jpg;*.jpeg;*.bmp;*.ico" };
            if (dialog.ShowDialog(this) != true) return;
            if (Tiles.Picture(dialog.FileName) == null) { problem.Text = "That picture could not be read."; return; }
            picture = dialog.FileName;
            ShowBadge();
        }

        /// <summary>The app keeps its own copy, so the button keeps its picture when the original is moved.</summary>
        private string KeepPicture()
        {
            if (string.IsNullOrEmpty(picture) || picture.StartsWith(Path.Combine(Ns.Home, "pictures"), StringComparison.OrdinalIgnoreCase)) return picture ?? "";
            try
            {
                string kept = Path.Combine(Ns.Home, "pictures", Shift.Id + "-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + Path.GetExtension(picture).ToLowerInvariant());
                Directory.CreateDirectory(Path.GetDirectoryName(kept));
                File.Copy(picture, kept, true);
                return kept;
            }
            catch (Exception) { return picture; }
        }

        private void AddFromDocs()
        {
            var window = new CloudPicker { Owner = this };
            if (window.ShowDialog() == true && window.Chosen != null) Add(window.Chosen, window.ChosenYear);
        }

        /// <summary>What is known of the models in the shift.</summary>
        private List<NsCard> Cards() { return cards.Where(card => Shift.Models.Any(model => string.Equals(model.Key, card.Model.Key, StringComparison.OrdinalIgnoreCase))).ToList(); }

        private static DockPanel Line(UIElement text, params UIElement[] buttons)
        {
            var line = new DockPanel { Margin = new Thickness(0, 4, -8, 0) };
            StackPanel right = Ui.Row(buttons);
            right.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(right, Dock.Right);
            line.Children.Add(right);
            line.Children.Add(text);
            return line;
        }

        private void ShowModels()
        {
            models.Children.Clear();
            if (Shift.Models.Count == 0) models.Children.Add(Ui.Muted("No models yet."));
            foreach (NsModel model in Shift.Models.ToList())
            {
                NsCard card = cards.FirstOrDefault(one => string.Equals(one.Model.Key, model.Key, StringComparison.OrdinalIgnoreCase));
                models.Children.Add(Line(Ui.Column(Ui.Text(model.Name, 12.5, true), Ui.Muted(model.Where + (card == null ? "" : ", Revit " + card.Year))), Ui.Button("Remove", () => { Shift.Models.Remove(model); ShowModels(); })));
            }
        }

        private void Add(NsModel model, string year)
        {
            if (Shift.Models.Any(one => string.Equals(one.Key, model.Key, StringComparison.OrdinalIgnoreCase))) return;
            // The first model says which Revit; a later one of another year is said, not changed.
            if (year.Length > 0 && Shift.Models.Count == 0 && revit.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == year) is ComboBoxItem mine) revit.SelectedItem = mine;
            else if (year.Length > 0 && year != Ui.Chosen(revit)) Prompt.Ask(this, model.Name + " is saved in Revit " + year + ".", "This shift opens Revit " + Ui.Chosen(revit) + ". A model of another year is not opened, so that it is never upgraded by accident. Make a shift of its own for it, or change the Revit.", "OK");
            Shift.Models.Add(model);
            if (name.Text.Trim().Length == 0) name.Text = model.Name;
            ShowModels();
        }

        private void AddFiles()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Models to open: choose the central model", Filter = "Revit models (*.rvt)|*.rvt", Multiselect = true };
            if (dialog.ShowDialog(this) != true) return;
            foreach (string file in dialog.FileNames)
            {
                int year = RevitInstall.SavedIn(file);
                Add(new NsModel { Name = Path.GetFileNameWithoutExtension(file), Path = file }, year > 0 ? year.ToString(CultureInfo.InvariantCulture) : "");
            }
        }

        private void AddFromRevit()
        {
            Window window = Ui.Window("Add from Revit", 620, 480);
            var list = new StackPanel();
            if (cards.Count == 0) list.Children.Add(Ui.Text("No models yet. Open one in Revit and press Night Shift there (RevoBIM tab, Management, BIM Tools)."));
            foreach (NsCard card in cards)
                list.Children.Add(Line(Ui.Column(Ui.Text(card.Model.Name, 12.5, true), Ui.Muted("Revit " + card.Year + ", " + card.Model.Where)), Ui.Button("Add", () => { window.Close(); Add(card.Model, card.Year); }, "GreenButton")));
            window.Content = Ui.Page(Ui.Scroll(list), Ui.Spaced(Ui.Row(Ui.Button("Close", window.Close)), 0, 10, 0, 0));
            window.Owner = this;
            Shell.Dress(window, "Add from Revit", false);
            window.ShowDialog();
        }

        private void ShowRoutines()
        {
            routines.Children.Clear();
            if (Shift.Routines.Count == 0) routines.Children.Add(Ui.Spaced(Ui.Muted("No routines yet."), 0, 6, 0, 0));
            for (int index = 0; index < Shift.Routines.Count; index++)
            {
                int at = index;
                NsRoutine routine = Shift.Routines[at];
                var text = Ui.Column(Ui.Text((at + 1) + ".  " + routine, 12.5, true), Ui.Muted(routine.Detail()));
                if (routine.Problem().Length > 0) text.Children.Add(Ui.Text(routine.Problem(), 11.5, false, "OrangeBrush"));
                Button up = Ui.Button("↑", () => Move(at, -1), "BaseButton", "Earlier"), down = Ui.Button("↓", () => Move(at, 1), "BaseButton", "Later");
                up.IsEnabled = at > 0;
                down.IsEnabled = at < Shift.Routines.Count - 1;
                DockPanel icon = new DockPanel();
                Image picture = Ui.Icon(routine.Kind, 26);
                picture.Margin = new Thickness(0, 0, 10, 0);
                icon.Children.Add(picture);
                icon.Children.Add(text);
                routines.Children.Add(Line(icon, up, down, Ui.Button("Edit", () => EditRoutine(at)), Ui.Button("Remove", () => { Shift.Routines.RemoveAt(at); ShowRoutines(); })));
            }
        }

        private void Move(int at, int by)
        {
            NsRoutine routine = Shift.Routines[at];
            Shift.Routines.RemoveAt(at);
            Shift.Routines.Insert(at + by, routine);
            ShowRoutines();
        }

        private void EditRoutine(int at)
        {
            // A new one can be followed by another without closing the window, so each is taken as it comes.
            var window = new RoutineWindow(at < 0 ? null : Shift.Routines[at], Cards(), made =>
            {
                if (at < 0) Shift.Routines.Add(made);
                else Shift.Routines[at] = made;
                ShowRoutines();
            }) { Owner = this };
            window.ShowDialog();
        }

        private void Save()
        {
            string wrong = Take();
            if (wrong.Length == 0) wrong = Shift.Problem();
            if (wrong.Length == 0 && Shift.On && Shift.Next(DateTime.Now) == null) wrong = "That time has already passed.";
            problem.Text = wrong;
            if (wrong.Length == 0) DialogResult = true;
        }

        /// <summary>Off the window into the shift. Returns what cannot be read, or "".</summary>
        private string Take()
        {
            if (!TryTime(time.Text, out int minutes)) return "The start time has to be like 22:00.";
            if (!double.TryParse(limit.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double hours) || hours < 0.1 || hours > 48) return "The longest time is in hours, from 0.1 to 48.";
            if (!int.TryParse(countdown.Text.Trim(), out int wait) || wait < 1 || wait > 60) return "The time to say no is from 1 to 60 minutes.";
            Shift.Name = name.Text.Trim();
            string was = Shift.Repeat + Iso(Shift.Date) + Shift.Time;
            Shift.Time = minutes;
            Shift.Repeat = Ui.Chosen(repeat);
            Shift.Date = DateTime.ParseExact(Ui.Chosen(date), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            Shift.Days = Enumerable.Range(0, 7).Where(day => days[day].IsChecked == true).Sum(day => 1 << day);
            Shift.DayOfMonth = int.Parse(Ui.Chosen(monthDay));
            // One that ran once and switched itself off is on again when it is given a new time.
            if (!Shift.On && Shift.Repeat == NsShift.Once && was != Shift.Repeat + Iso(Shift.Date) + Shift.Time) Shift.On = true;
            if (Shift.Tile)
            {
                Shift.On = scheduled.IsChecked == true;
                Shift.Accent = Ui.Chosen(accent);
                Shift.Picture = KeepPicture();
                picture = Shift.Picture;
            }
            Shift.Wake = wake.IsChecked == true;
            Shift.CatchUp = catchUp.IsChecked == true;
            Shift.Year = Ui.Chosen(revit);
            Shift.Worksets = Ui.Chosen(worksets);
            Shift.WorksetNames = worksetNames.Value;
            Shift.WorksetFilter = worksetFilter.Value;
            Shift.WorksetWay = Ui.Chosen(worksetWay);
            Shift.Finish = Ui.Chosen(finish);
            Shift.Comment = comment.Text.Trim();
            Shift.Compact = compact.IsChecked == true;
            Shift.OnlyChanged = onlyChanged.IsChecked == true;
            Shift.ShowRevit = show.IsChecked == true;
            Shift.LimitMinutes = (int)Math.Round(hours * 60);
            Shift.Retries = int.Parse(Ui.Chosen(retries));
            Shift.After = Ui.Chosen(after);
            Shift.Countdown = wait;
            return "";
        }

        /// <summary>22:00, 22.00, 2200, 9:30 or 9.</summary>
        internal static bool TryTime(string text, out int minutes)
        {
            minutes = 0;
            string[] parts = text.Trim().Split(':', '.');
            if (parts.Length == 1 && parts[0].Length >= 3) parts = new[] { parts[0].Substring(0, parts[0].Length - 2), parts[0].Substring(parts[0].Length - 2) };
            int hour = 0, minute = 0;
            if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hour) || parts.Length == 2 && !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minute) || hour > 23 || minute > 59) return false;
            minutes = hour * 60 + minute;
            return true;
        }
    }
}
