using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>The groups and properties matched so far, in the order of the rules file. The other rules are carried along untouched.</summary>
    internal sealed class Matches
    {
        private readonly List<I2rRuleLine> lines = new List<I2rRuleLine>();
        internal readonly List<I2rRuleLine> Others;

        internal Matches(IEnumerable<I2rRuleLine> rules)
        {
            List<I2rRuleLine> all = rules.ToList();
            lines.AddRange(all.Where(Whole));
            Others = all.Where(rule => !Whole(rule)).ToList();
        }

        private static bool Whole(I2rRuleLine rule) { return (rule.Field == I2rMap.Exact || rule.Field == I2rMap.Rest) && I2rMap.ExactParts(rule, out _, out _); }
        internal int Count { get { return lines.Count; } }

        private I2rRuleLine Find(string property, string value, bool rest)
        {
            return lines.FirstOrDefault(line => line.Field == I2rMap.Rest == rest && I2rMap.ExactParts(line, out string key, out string text) &&
                                                string.Equals(key, property, StringComparison.OrdinalIgnoreCase) && string.Equals(text, value, StringComparison.OrdinalIgnoreCase));
        }

        /// <param name="rest">The match that is only for the elements nothing else places.</param>
        internal string Get(string property, string value, bool rest = false) { return Find(property, value, rest)?.Target ?? ""; }

        /// <summary>A property new to the list goes to its end, so it fills the gaps the earlier ones left. "" takes a match away.</summary>
        internal void Set(string property, string value, string target, bool rest = false)
        {
            I2rRuleLine line = Find(property, value, rest);
            if (target.Length == 0) { if (line != null) lines.Remove(line); }
            else if (line != null) line.Target = target;
            else lines.Add(I2rMap.ExactLine(property, value, target, rest));
        }

        internal List<I2rRuleLine> Rules() { return lines.Concat(Others).ToList(); }
        internal IEnumerable<I2rRuleLine> Mine { get { return lines; } }
    }

    public partial class InspectWindow : Window
    {
        /// <summary>A category as the lists offer it.</summary>
        public sealed class Pick
        {
            public string Name = "", Value = "";
            public override string ToString() { return Name; }
        }

        private sealed class Thing
        {
            internal I2rElement Element;
            /// <summary>Where it goes without any match, and where it goes now. "" is Generic Models.</summary>
            internal string Otherwise = "", Now = "";
            internal bool Matched;
            /// <summary>No rule places it, so a match for the rest may.</summary>
            internal bool Open;
            /// <summary>Nothing gives it a category. One the user put in Generic Models is not lost.</summary>
            internal bool Lost { get { return Open && !Matched; } }
        }

        private sealed class WayItem
        {
            internal I2rModel.Way Way;
            internal string Text = "";
            public override string ToString() { return Text; }
        }

        public sealed class GroupRow : INotifyPropertyChanged
        {
            internal InspectWindow Window;
            internal string Property = "", Value = "", Suggestion = "";
            internal List<object> Members = new List<object>();
            /// <summary>All of the group, where the search shows only some.</summary>
            internal int Whole;
            private Pick choice;

            public event PropertyChangedEventHandler PropertyChanged;
            public string Title { get { return Value.Length > 0 ? Value : "(nothing given)"; } }
            public string Number { get { return Members.Count < Whole ? Members.Count.ToString("N0") + " of " + Whole.ToString("N0") : Members.Count.ToString("N0"); } }
            public string Classes { get; internal set; } = "";
            public string ClassesTip { get; internal set; } = "";
            public string Now { get; internal set; } = "";
            public string NowTip { get; internal set; } = "";
            /// <summary>The categories, with what it means here to choose none of them first.</summary>
            public List<Pick> Picks
            {
                get
                {
                    int lost = LostCount;
                    if (lost == 0 && Rest == null) return Window.picks;
                    if (own != null) return own;
                    own = new List<Pick> { lost == 0 ? Window.picks[0] : new Pick { Name = lost < Members.Count ? lost.ToString("N0") + " not matched" : "Not matched" } };
                    if (Rest != null) own.Add(Rest);
                    own.AddRange(Window.picks.Skip(1));
                    return own;
                }
            }
            private List<Pick> own;
            /// <summary>The choice that stands for a match of only the elements nothing else places.</summary>
            internal Pick Rest;
            internal int LostCount { get { return Members.Cast<Thing>().Count(thing => thing.Lost); } }
            public Visibility Lost { get { return LostCount > 0 ? Visibility.Visible : Visibility.Collapsed; } }
            /// <summary>Its place among all the groups, whatever is filtered: the 3D viewer's colours go by it.</summary>
            internal int Order;
            public Visibility CanMatch { get { return Value.Length > 0 ? Visibility.Visible : Visibility.Hidden; } }
            public Visibility HintShown { get { return Open ? Visibility.Visible : Visibility.Hidden; } }
            public string Hint { get { return I2rMap.Label(Suggestion); } }
            internal bool Open { get { return Value.Length > 0 && Suggestion.Length > 0 && (choice == null || choice.Value.Length == 0); } }
            public Pick Choice
            {
                get { return choice; }
                set
                {
                    // A list scrolled out of sight can hand back nothing.
                    if (value == null || value == choice) return;
                    choice = value;
                    Window.Chosen(this);
                }
            }
            internal void Start(Pick first) { choice = first; }
            internal void Refresh()
            {
                own = null;
                Window.Begin(this);
                // The list before what is chosen from it.
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picks)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
            }
        }

        private readonly string path;
        private readonly List<string> files;
        private readonly Matches matches;
        private readonly I2rRules other = new I2rRules();
        private readonly List<Pick> picks = new List<Pick> { new Pick { Name = "Automatic" } };
        /// <summary>Only the elements without a category are shown, and a choice is for those alone.</summary>
        private bool lostOnly, restOnly;
        private Viewer3D viewer;
        private I2rModel model;
        private List<Thing> things = new List<Thing>();
        private List<GroupRow> groups = new List<GroupRow>();
        private string before;
        private int reading;
        private bool together, filling, readable = true;
        private readonly HashSet<int> visited = new HashSet<int>();
        // The way the user chose to group by, kept from one model to the next.
        private I2rModel.Way wanted;
        private string sort = "number";
        private bool down = true;
        private readonly System.Windows.Threading.DispatcherTimer typing = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        // The model after this one, read while this one is looked at.
        private int aheadOf = -1;
        private Task<Tuple<I2rModel, List<Thing>, List<I2rModel.Way>>> ahead;
        private const string Everything = "All", Nothing = "(none)";

        internal InspectWindow(string path, IEnumerable<string> files, string first)
        {
            this.path = path;
            this.files = files.ToList();
            InitializeComponent();
            Shell.Dress(this, "Inspect and match", false);

            string trouble = "";
            List<I2rRuleLine> rules;
            try { rules = I2rMap.Load(path, null); }
            catch (Exception error)
            {
                // Saving over a file that could not be read would lose what is in it.
                rules = new List<I2rRuleLine>();
                trouble = "Your rules could not be read, so nothing can be saved: " + error.Message;
            }
            matches = new Matches(rules);
            other.Read(matches.Others.Select(rule => rule.ToString()));
            picks.AddRange(I2rMap.Offered().Select(category => new Pick { Name = category.Key, Value = category.Value }));
            before = Now();

            foreach (string file in this.files) FileBox.Items.Add(Path.GetFileName(file));
            FileBox.SelectionChanged += (s, e) => { if (!filling) Load(); };
            WayBox.SelectionChanged += (s, e) =>
            {
                if (filling) return;
                wanted = Way;
                Group();
            };
            LostButton.Click += (s, e) => { lostOnly = !lostOnly; Group(); };
            ViewerButton.Click += (s, e) => OpenViewer();
            typing.Tick += (s, e) => { typing.Stop(); Group(); };
            SearchBox.TextChanged += (s, e) => { typing.Stop(); if (!filling) typing.Start(); };
            GroupFilter.TextChanged += (s, e) => { if (!filling) Show(); };
            foreach (ComboBox filter in Filters) filter.SelectionChanged += (s, e) => { if (!filling) Show(); };
            ClearButton.Click += (s, e) => ClearFilters();
            Sorts(SortGroup, "group", false);
            Sorts(SortNumber, "number", true);
            Sorts(SortClasses, "classes", false);
            Sorts(SortNow, "now", false);
            Sorts(SortChoice, "choice", false);
            Sorts(SortHint, "hint", false);
            NextButton.Click += (s, e) => FileBox.SelectedIndex = (FileBox.SelectedIndex + 1) % this.files.Count;
            Closed += (s, e) => { viewer?.Close(); ahead = null; reading++; };
            GroupList.SelectionChanged += (s, e) => Samples();
            SampleList.SelectionChanged += (s, e) => Facts();
            FactList.SelectionChanged += (s, e) => GroupByButton.IsEnabled = WayFor() != null;
            FactList.MouseDoubleClick += (s, e) => GroupBy();
            GroupByButton.Click += (s, e) => GroupBy();
            HintsButton.Click += (s, e) => TakeAll();
            readable = trouble.Length == 0;
            SaveButton.Click += (s, e) => Save();
            CancelButton.Click += (s, e) => Close();
            Closing += (s, e) =>
            {
                if (before != Now() && readable && !Prompt.Ask(this, "Leave without saving?", "Your matches have not been saved.", "Leave", "Go back")) e.Cancel = true;
            };
            Cover();
            Visits();
            if (trouble.Length > 0) CoverText.Text = trouble;
            if (this.files.Count == 0) MessageText.Text = "Add an IFC file to the list first.";
            else if (first != null) FileBox.SelectedIndex = Math.Max(0, this.files.FindIndex(file => file.Equals(first, StringComparison.OrdinalIgnoreCase)));
        }

        private string Now() { return string.Join("\n", matches.Rules()); }

        // ============================================================ the file

        private async void Load()
        {
            int mine = ++reading, index = FileBox.SelectedIndex;
            string file = files[index];
            Take(null, null, null);
            MessageText.Text = "Reading " + Path.GetFileName(file) + "...";
            NextButton.IsEnabled = false;
            try
            {
                var task = aheadOf == index && ahead != null ? ahead : Task.Run(() => Prepare(file));
                ahead = null;
                var read = await task;
                if (mine != reading) return; // another file was chosen meanwhile
                Take(read.Item1, read.Item2, read.Item3);
                MessageText.Text = model == null ? "Only .ifc files can be looked into. Unzip this one, or export it as .ifc." : things.Count == 0 ? "Nothing with a shape was found in this file." : "";
            }
            catch (Exception error) { if (mine == reading) MessageText.Text = "This file could not be read: " + error.Message; }
            if (mine != reading) return;
            visited.Add(index);
            Visits();
            ReadAhead((index + 1) % files.Count);
        }

        private void ReadAhead(int next)
        {
            try
            {
                // Two big models at once would fill the memory.
                if (visited.Contains(next) || new FileInfo(files[next]).Length > 150L << 20) return;
                string file = files[next];
                aheadOf = next;
                ahead = Task.Run(() => Prepare(file));
                ahead.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted); // it is told when its turn comes
            }
            catch (IOException) { }
        }

        /// <summary>Saving waits until every model has been looked at.</summary>
        private void Visits()
        {
            int left = files.Count - visited.Count;
            SaveButton.IsEnabled = readable && files.Count > 0 && left == 0;
            SaveButton.ToolTip = !readable ? "Your rules file could not be read" : left > 0 ? "Look at every model first: " + left + " to go" : "Save the matches for all the models";
            NextButton.Visibility = files.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            NextButton.IsEnabled = files.Count > 1;
            VisitText.Visibility = files.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            VisitText.Text = "Model " + (FileBox.SelectedIndex + 1) + " of " + files.Count + (left > 0 ? ", " + left + " still to look at" : ", all looked at");
            string waiting = string.Join("\n", files.Where((file, index) => !visited.Contains(index)).Take(30).Select(Path.GetFileName));
            VisitText.ToolTip = waiting.Length > 0 ? "Still to look at:\n" + waiting : null;
        }

        private Tuple<I2rModel, List<Thing>, List<I2rModel.Way>> Prepare(string file)
        {
            I2rModel read = I2rModel.Read(file);
            if (read == null) return Tuple.Create((I2rModel)null, new List<Thing>(), new List<I2rModel.Way>());
            var all = read.Elements.Select(element =>
            {
                I2rDecision decision = other.Decide(new I2rFacts
                {
                    Class = element.Class, TypeClass = element.TypeClass, Name = element.Name, TypeName = element.TypeName, ObjectType = element.ObjectType,
                    Description = element.Description, System = element.System, Material = element.Material, Element = element,
                }, true);
                return new Thing { Element = element, Otherwise = Tidy(decision.Target), Open = decision.Open };
            }).ToList();
            return Tuple.Create(read, all, read.Ways());
        }

        /// <summary>For the selftest and the snapshot: the same, at once.</summary>
        internal void LoadNow(string file)
        {
            filling = true;
            FileBox.SelectedIndex = files.IndexOf(file);
            filling = false;
            visited.Add(FileBox.SelectedIndex);
            var read = Prepare(file);
            Take(read.Item1, read.Item2, read.Item3);
            MessageText.Text = "";
            Visits();
        }

        private void Take(I2rModel read, List<Thing> all, List<I2rModel.Way> ways)
        {
            model = read;
            things = all ?? new List<Thing>();
            filling = true;
            WayBox.Items.Clear();
            groups = new List<GroupRow>();
            GroupList.ItemsSource = null;
            foreach (I2rModel.Way way in ways ?? new List<I2rModel.Way>())
            {
                string share = things.Count == 0 ? "" : way.Covered == things.Count ? "all elements" : Math.Max(1, Math.Round(way.Covered * 100.0 / things.Count)).ToString("0") + "% of elements";
                WayBox.Items.Add(new WayItem { Way = way, Text = way.Title + "   (" + way.Values + " groups, " + share + ")" });
            }
            Settle();
            I2rModel.Way best = ways == null ? null : (wanted == null ? null : ways.FirstOrDefault(way => way.Key == wanted.Key && way.Level == wanted.Level)) ?? I2rModel.Best(ways);
            if (best != null) WayBox.SelectedItem = WayBox.Items.Cast<WayItem>().First(item => item.Way == best);
            WayBox.IsEnabled = WayBox.Items.Count > 0;
            filling = false;
            Group();
        }

        private static string Tidy(string target)
        {
            if (target.Length == 0) return "";
            string name = I2rMap.Label(target);
            return name == "Generic Models" ? "" : name;
        }

        /// <summary>Where every element goes, as the rules now stand.</summary>
        private void Settle()
        {
            var rules = new I2rRules();
            rules.Read(matches.Mine.Select(rule => rule.ToString()));
            foreach (Thing thing in things)
            {
                I2rDecision decision = rules.Match(thing.Element) ?? (thing.Open ? rules.Rest(thing.Element) : null);
                thing.Matched = decision != null;
                thing.Now = decision == null ? thing.Otherwise : Tidy(decision.Target);
            }
            Cover();
        }

        private void Cover()
        {
            ViewerButton.IsEnabled = things.Count > 0;
            if (things.Count == 0)
            {
                LostButton.Content = "Not matched";
                LostButton.IsEnabled = lostOnly;
                CoverText.Text = matches.Count == 0 ? "" : matches.Count + (matches.Count == 1 ? " match" : " matches") + " saved so far";
                SplitText.Text = "";
                return;
            }
            int lost = things.Count(thing => thing.Lost);
            LostButton.Content = lostOnly ? "Show everything" : lost > 0 ? "Not matched (" + lost.ToString("N0") + ")" : "All matched";
            LostButton.IsEnabled = lostOnly || lost > 0;
            int matched = things.Count(thing => thing.Matched), generic = things.Count(thing => thing.Now.Length == 0);
            CoverText.Text = things.Count.ToString("N0") + " elements: " + matched.ToString("N0") + " by your matches, " + things.Count(thing => !thing.Matched && thing.Now.Length > 0).ToString("N0") +
                             " placed for you, " + generic.ToString("N0") + " in Generic Models" + (lost > 0 && lost < generic ? ", " + lost.ToString("N0") + " of them not matched" : "");
            SplitText.Text = Split(things.Select(thing => thing.Now), 20);
            SplitText.ToolTip = SplitText.Text;
        }

        private static string Split(IEnumerable<string> names, int most)
        {
            return string.Join(", ", names.GroupBy(name => name).OrderByDescending(group => group.Count()).Take(most)
                .Select(group => (group.Key.Length > 0 ? group.Key : "Generic Models") + " " + group.Count().ToString("N0")));
        }

        // ============================================================ the groups

        private I2rModel.Way Way { get { return (WayBox.SelectedItem as WayItem)?.Way; } }

        private void Group()
        {
            typing.Stop();
            if (Way == null)
            {
                HintsButton.IsEnabled = false;
                return;
            }
            var finder = new Finder(SearchBox.Text);
            var whole = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var found = new Dictionary<string, GroupRow>(StringComparer.OrdinalIgnoreCase);
            foreach (Thing thing in things)
            {
                string value = Way.Of(thing.Element);
                whole.TryGetValue(value, out int count);
                whole[value] = count + 1;
                if (lostOnly && !thing.Lost) continue;
                if (!finder.Empty && !finder.Finds(thing.Element, thing.Now.Length > 0 ? thing.Now : "Generic Models")) continue;
                if (!found.TryGetValue(value, out GroupRow row))
                {
                    found[value] = row = new GroupRow { Window = this, Property = Way.Key, Value = value, Suggestion = I2rSuggest.For(value) };
                    row.Order = -1;
                }
                row.Members.Add(thing);
            }
            groups = found.Values.OrderBy(row => row.Value.Length == 0).ThenByDescending(row => row.Members.Count).ThenBy(row => row.Value, StringComparer.OrdinalIgnoreCase).ToList();
            // The most elements first, over the whole model, so a colour stays with its group.
            int order = 0;
            foreach (var pair in whole.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (found.TryGetValue(pair.Key, out GroupRow row)) row.Order = order;
                order++;
            }
            foreach (GroupRow row in groups)
            {
                Begin(row);
                row.Whole = whole[row.Value];
                var classes = row.Members.Cast<Thing>().GroupBy(thing => thing.Element.Class).OrderByDescending(group => group.Count()).ToList();
                row.Classes = string.Join(", ", classes.Select(group => group.Key));
                row.ClassesTip = string.Join("\n", classes.Select(group => group.Key + "  " + group.Count().ToString("N0")));
                Say(row);
            }
            FillFilters();
            Show();
        }

        // ============================================================ filters and order

        private ComboBox[] Filters { get { return new[] { ClassFilter, NowFilter, ChoiceFilter, HintFilter }; } }

        private static IEnumerable<string> Classed(GroupRow row) { return row.Members.Cast<Thing>().Select(thing => thing.Element.Class).Distinct(); }
        private static IEnumerable<string> Ends(GroupRow row) { return row.Members.Cast<Thing>().Select(thing => thing.Now.Length > 0 ? thing.Now : "Generic Models").Distinct(); }

        /// <summary>What each column holds just now. A filter already on stays on, also when nothing here has it.</summary>
        private void FillFilters()
        {
            filling = true;
            Fill(ClassFilter, groups.SelectMany(Classed), false);
            Fill(NowFilter, groups.SelectMany(Ends), false);
            Fill(ChoiceFilter, groups.Where(row => row.Choice.Value.Length > 0).Select(row => row.Choice.Name), true);
            Fill(HintFilter, groups.Where(row => row.Suggestion.Length > 0).Select(row => row.Hint), true);
            filling = false;
        }

        private static void Fill(ComboBox combo, IEnumerable<string> values, bool none)
        {
            string chosen = combo.SelectedItem as string ?? Everything;
            var all = new List<string> { Everything };
            if (none) all.Add(Nothing);
            all.AddRange(values.Distinct().OrderBy(value => value, StringComparer.OrdinalIgnoreCase));
            if (!all.Contains(chosen)) all.Add(chosen);
            combo.ItemsSource = all;
            combo.SelectedItem = chosen;
        }

        private static bool Passes(ComboBox combo, Func<IEnumerable<string>> values)
        {
            string chosen = combo.SelectedItem as string ?? Everything;
            return chosen == Everything || (chosen == Nothing ? !values().Any() : values().Contains(chosen));
        }

        private static IEnumerable<string> One(string text) { return text.Length > 0 ? new[] { text } : new string[0]; }

        private bool Passes(GroupRow row)
        {
            string name = GroupFilter.Text.Trim();
            return (name.Length == 0 || row.Title.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) && Passes(ClassFilter, () => Classed(row)) && Passes(NowFilter, () => Ends(row)) &&
                   Passes(ChoiceFilter, () => One(row.Choice.Value.Length > 0 ? row.Choice.Name : "")) && Passes(HintFilter, () => One(row.Suggestion.Length > 0 ? row.Hint : ""));
        }

        private bool Filtered { get { return GroupFilter.Text.Trim().Length > 0 || SearchBox.Text.Trim().Length > 0 || Filters.Any(filter => (filter.SelectedItem as string ?? Everything) != Everything); } }

        private void ClearFilters()
        {
            filling = true;
            SearchBox.Text = GroupFilter.Text = "";
            foreach (ComboBox filter in Filters) filter.SelectedItem = Everything;
            filling = false;
            Group();
        }

        private void Sorts(Button head, string by, bool downFirst)
        {
            string name = (string)head.Content;
            head.Click += (s, e) =>
            {
                down = sort == by ? !down : downFirst;
                sort = by;
                foreach (Button one in new[] { SortGroup, SortNumber, SortClasses, SortNow, SortChoice, SortHint }) one.Content = ((string)one.Content).TrimEnd(' ', '\u25B2', '\u25BC');
                head.Content = name + (down ? " \u25BC" : " \u25B2");
                Show();
            };
        }

        private List<GroupRow> Sorted(IEnumerable<GroupRow> rows)
        {
            // Blanks stay at the end whichever way round it is.
            Func<GroupRow, string> text = row => sort == "classes" ? row.Classes : sort == "now" ? row.Now : sort == "choice" ? (row.Choice.Value.Length > 0 ? row.Choice.Name : "") :
                                                 sort == "hint" ? (row.Suggestion.Length > 0 ? row.Hint : "") : row.Value;
            if (sort == "number") return (down ? rows.OrderByDescending(row => row.Members.Count) : rows.OrderBy(row => row.Members.Count)).ToList();
            IOrderedEnumerable<GroupRow> order = rows.OrderBy(row => text(row).Length == 0);
            return (down ? order.ThenByDescending(text, StringComparer.OrdinalIgnoreCase) : order.ThenBy(text, StringComparer.OrdinalIgnoreCase)).ToList();
        }

        private Pick PickFor(string target)
        {
            if (target.Length == 0) return picks[0];
            // By name: a category can be listed under what people call it too.
            string name = I2rMap.Label(target);
            Pick pick = picks.Skip(1).FirstOrDefault(one => one.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (pick == null) 
picks.Add(pick = new Pick { Name = name, Value = target }); // one typed into the file
            return pick;
        }

        private const string RestMark = "rest:";

        /// <summary>The choice a group has in the matches as they stand.</summary>
        private void Begin(GroupRow row)
        {
            string all = row.Value.Length == 0 ? "" : matches.Get(row.Property, row.Value), some = row.Value.Length == 0 ? "" : matches.Get(row.Property, row.Value, true);
            // Among only the not matched, a match for the rest is simply their category.
            row.Rest = some.Length > 0 && !lostOnly && all.Length == 0 ? new Pick { Name = I2rMap.Label(some) + ", only the rest", Value = RestMark + some } : null;
            string target = all.Length > 0 ? all : lostOnly ? some : "";
            row.Start(target.Length > 0 ? PickFor(target) : row.Rest ?? row.Picks[0]);
        }

        private static void Say(GroupRow row)
        {
            List<string> ends = row.Members.Cast<Thing>().Select(thing => thing.Now).ToList();
            var first = ends.GroupBy(name => name).OrderByDescending(group => group.Count()).ToList();
            string name = first[0].Key.Length > 0 ? first[0].Key : "Generic Models";
            row.Now = first.Count == 1 ? name : name + " +" + (first.Count - 1);
            row.NowTip = Split(ends, 30).Replace(", ", "\n");
        }

        private void Show()
        {
            List<GroupRow> shown = Sorted(groups.Where(Passes));
            ClearButton.IsEnabled = Filtered;
            GroupList.ItemsSource = shown;
            HintsButton.IsEnabled = shown.Any(row => row.Open);
            if (things.Count > 0) MessageText.Text = shown.Count > 0 ? "" : Filtered ? "Nothing fits the search and filters. Use Clear to take them off." : lostOnly ? "Every element has a category." : "";
            viewer?.Groups();
            if (shown.Count > 0) GroupList.SelectedIndex = 0; else Samples();
        }

        private void Chosen(GroupRow row)
        {
            string target = row.Choice.Value;
            if (target.StartsWith(RestMark, StringComparison.Ordinal)) return;
            if (lostOnly || restOnly) matches.Set(row.Property, row.Value, target, true);
            else
            {
                matches.Set(row.Property, row.Value, target);
                matches.Set(row.Property, row.Value, "", true);
            }
            if (!together) After();
        }

        private void After()
        {
            Settle();
            foreach (GroupRow row in groups) { Say(row); row.Refresh(); }
            viewer?.Update();
            FillFilters(); // the rows stay where they are until a filter is next used
            HintsButton.IsEnabled = ((List<GroupRow>)GroupList.ItemsSource ?? new List<GroupRow>()).Any(row => row.Open);
        }

        private void TakeHint(object sender, RoutedEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is GroupRow row) row.Choice = PickFor(row.Suggestion);
        }

        internal void TakeAll()
        {
            together = true;
            foreach (GroupRow row in (List<GroupRow>)GroupList.ItemsSource) if (row.Open) row.Choice = PickFor(row.Suggestion);
            together = false;
            After();
        }

        // The wheel moves the list, never the category under the pointer.
        private void ComboWheel(object sender, MouseWheelEventArgs e)
        {
            var combo = (ComboBox)sender;
            if (combo.IsDropDownOpen) return;
            e.Handled = true;
            ((UIElement)VisualTreeHelper.GetParent(combo)).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = combo });
        }

        // ============================================================ the 3D viewer

        private void OpenViewer()
        {
            if (viewer != null) { viewer.Activate(); return; }
            viewer = new Viewer3D(this) { Owner = this };
            viewer.Closed += (s, e) => viewer = null;
            viewer.Show();
        }

        internal string ShownFile { get { return FileBox.SelectedIndex < 0 || things.Count == 0 ? "" : files[FileBox.SelectedIndex]; } }
        internal List<string> WayTitles { get { return WayBox.Items.Cast<WayItem>().Select(item => item.Way.Title + " (" + item.Way.Values + ")").ToList(); } }
        internal int WayIndex { get { return WayBox.SelectedIndex; } set { if (value >= 0 && value < WayBox.Items.Count) WayBox.SelectedIndex = value; } }
        internal IEnumerable<Pick> Choices { get { return picks.Skip(1); } }
        internal List<GroupRow> Shown { get { return (List<GroupRow>)GroupList.ItemsSource ?? new List<GroupRow>(); } }
        internal IEnumerable<int> Numbers(GroupRow row) { return row.Members.Cast<Thing>().Select(thing => thing.Element.Id); }

        internal IEnumerable<int> LostNumbers(GroupRow row) { return row.Members.Cast<Thing>().Where(thing => thing.Lost).Select(thing => thing.Element.Id); }

        /// <summary>"" takes the choice away again.</summary>
        /// <param name="rest">Only for the elements of the groups that nothing else places.</param>
        internal void Choose(ICollection<string> values, string target, bool rest = false)
        {
            together = true;
            restOnly = rest;
            foreach (GroupRow row in groups.Where(row => row.Value.Length > 0 && values.Contains(row.Value)).ToList())
                if (row.Choice.Value != target) row.Choice = target.Length == 0 ? row.Picks[0] : PickFor(target);
            together = restOnly = false;
            After();
        }

        /// <summary>The group of an element clicked in 3D, in this window's list too.</summary>
        internal void Point(int id)
        {
            GroupRow row = Shown.FirstOrDefault(one => Numbers(one).Contains(id));
            if (row == null) return;
            GroupList.SelectedItem = row;
            GroupList.ScrollIntoView(row);
        }

        internal string Pointed { get { return (GroupList.SelectedItem as GroupRow)?.Title ?? ""; } }

        internal List<string[]> FactsOf(int id, out string name)
        {
            Thing thing = things.FirstOrDefault(one => one.Element.Id == id);
            name = thing == null ? "#" + id : thing.Element.Name.Length > 0 ? thing.Element.Name : "(no name)";
            if (thing == null) return new List<string[]> { new[] { "", "Not among the elements that are matched" } };
            var facts = new List<string[]> { new[] { "Ends up in", thing.Now.Length > 0 ? thing.Now : thing.Lost ? "Generic Models, not matched" : "Generic Models" } };
            facts.AddRange(FactsOf(thing.Element).Select(fact => new[] { fact.Key, fact.Value }));
            return facts;
        }

        // ============================================================ one group, one element

        private const int MostSamples = 300;

        private void Samples()
        {
            var row = GroupList.SelectedItem as GroupRow;
            SampleHead.Text = row == null ? "Elements in the group" : row.Title + (row.Members.Count < row.Whole ? " (" + row.Number + (lostOnly ? ", a category goes to the not matched only)" : ", but a category goes to all)") : row.Members.Count > MostSamples ? " (first " + MostSamples + ")" : "");
            SampleHead.ToolTip = SampleHead.Text;
            SampleList.ItemsSource = row == null ? null : row.Members.Cast<Thing>().Take(MostSamples).Select(thing => new SampleRow { Element = thing.Element }).ToList();
            if (row != null) SampleList.SelectedIndex = 0; else Facts();
        }

        private sealed class SampleRow
        {
            internal I2rElement Element;
            public string Name { get { return Element.Name.Length > 0 ? Element.Name : "(no name)"; } }
        }

        private sealed class Fact
        {
            internal string Property = "";
            internal int Level = -1;
            public string Key { get; internal set; }
            public string Value { get; internal set; }
        }

        private void Facts()
        {
            FactList.ItemsSource = FactsOf((SampleList.SelectedItem as SampleRow)?.Element);
            GroupByButton.IsEnabled = false;
        }

        private static List<Fact> FactsOf(I2rElement element)
        {
            var facts = new List<Fact>();
            if (element != null)
            {
                List<string> down = element.Tree().Reverse().ToList();
                for (int level = 0; level < down.Count; level++) facts.Add(new Fact { Key = "Tree level " + (level + 1), Value = down[level], Property = I2rModel.TreeKey, Level = level });
                facts.Add(new Fact { Key = "IFC class", Value = element.Class, Property = I2rModel.ClassKey });
                foreach (var pair in new[] { new[] { "Type name", I2rModel.TypeKey }, new[] { "Object type", I2rModel.ObjectTypeKey }, new[] { "Material", I2rModel.MaterialKey }, new[] { "System", I2rModel.SystemKey } })
                    if (element.Value(pair[1]).Length > 0) facts.Add(new Fact { Key = pair[0], Value = element.Value(pair[1]), Property = pair[1] });
                facts.AddRange(element.Properties().OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => new Fact { Key = pair.Key, Value = pair.Value, Property = pair.Key }));
            }
            return facts;
        }

        private WayItem WayFor()
        {
            var fact = FactList.SelectedItem as Fact;
            return fact == null || fact.Property.Length == 0 ? null : WayBox.Items.Cast<WayItem>().FirstOrDefault(item =>
                string.Equals(item.Way.Key, fact.Property, StringComparison.OrdinalIgnoreCase) && (fact.Level < 0 || item.Way.Level == fact.Level));
        }

        private void GroupBy()
        {
            WayItem way = WayFor();
            if (way != null) WayBox.SelectedItem = way;
        }

        // ============================================================ saving

        private void Save()
        {
            try { I2rMap.Save(path, matches.Rules()); }
            catch (Exception error)
            {
                Prompt.Ask(this, "The matches could not be saved.", error.Message, "Close");
                return;
            }
            before = Now();
            Close();
        }

        // ============================================================ for the selftest

        internal void Watch(Viewer3D shown) { viewer = shown; }
        internal void OnlyLost(bool only) { lostOnly = only; Group(); }
        internal bool CanSave { get { return SaveButton.IsEnabled; } }
        internal string Filter(string words, string ifcClass = null, string ends = null, string name = null)
        {
            ClearFilters();
            filling = true;
            SearchBox.Text = words;
            GroupFilter.Text = name ?? "";
            filling = false;
            Group();
            if (ifcClass != null) ClassFilter.SelectedItem = ifcClass;
            if (ends != null) NowFilter.SelectedItem = ends;
            return string.Join(", ", ((List<GroupRow>)GroupList.ItemsSource).Select(row => row.Title + " " + row.Number));
        }
        internal void ClickSort(string by) { down = by != sort ? by == "number" : !down; sort = by; Show(); }
        internal string Summary { get { return CoverText.Text; } }
        internal List<I2rRuleLine> Rules() { return matches.Rules(); }
        internal void Pretend(string property, string value, string category)
        {
            WayBox.SelectedItem = WayBox.Items.Cast<WayItem>().First(item => item.Way.Title == property);
            Choose(new[] { value }, picks.Skip(1).FirstOrDefault(pick => pick.Name == category)?.Value ?? "");
        }
        internal string Grouped { get { return Way.Title + ": " + string.Join(", ", groups.Select(row => row.Title + " " + row.Members.Count + " " + row.Now)); } }
        internal string WaysText { get { return string.Join("\n", WayBox.Items.Cast<WayItem>().Select(item => item.Text + "  suggested " + item.Way.Suggested.ToString("0.00"))); } }
    }
}
