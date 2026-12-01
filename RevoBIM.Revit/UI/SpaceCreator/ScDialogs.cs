using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.Tools.SpaceCreator;

namespace RevoBIM.UI.SpaceCreator
{
    /// <summary>
    /// Space Creator's dialogs on Dialog.xaml with the shared chrome (port of sc_dialogs.py): the Diagnose report and the
    /// From List picker (modal), the spaces an automatic run created and what Apply changed (modeless).
    /// </summary>
    public static class ScDialogs
    {
        /// <summary>The main window's chrome, owner of every dialog.</summary>
        public static ScChrome Main;

        private static ScChrome Dialog(string title, double width, double height)
        {
            var chrome = new ScChrome("Dialog.xaml", title, Main, IntPtr.Zero);
            Window window = chrome.Win;
            window.SizeToContent = SizeToContent.Manual;
            window.Width = width;
            window.Height = height;
            ((Button)chrome.Find("DialogOk")).Click += (s, a) => window.Close();
            ((Button)chrome.Find("DialogCancel")).Click += (s, a) => window.Close();
            return chrome;
        }

        private static void ShowParts(ScChrome chrome, params string[] names)
        {
            foreach (string name in names) chrome.Find(name).Visibility = Visibility.Visible;
        }

        private static void SetText(ScChrome chrome, string name, string text)
        {
            var tb = chrome.Find(name) as TextBlock;
            if (tb != null) tb.Text = text;
        }

        /// <summary>Diagnose: selectable text so it can be copied out and sent.</summary>
        public static void ShowReport(List<string> lines)
        {
            ScChrome chrome = Dialog("What the tool can see", 900, 720);
            ShowParts(chrome, "DialogText");
            ((TextBox)chrome.Find("DialogText")).Text = string.Join("\n", lines);
            SetText(chrome, "DialogStatus", "Click in the text, Ctrl+A then Ctrl+C to copy.");
            chrome.ShowModal();
        }

        private static ListBoxItem PlainRow(IList<ScColumn> columns, Dictionary<string, string> row, Dictionary<string, string> keys = null, string wash = null)
        {
            Grid grid = ScTable.RowGrid(columns);
            for (int i = 0; i < columns.Count; i++)
            {
                string colour;
                if (keys == null || !keys.TryGetValue(columns[i].Key, out colour)) colour = "Text";
                string value;
                row.TryGetValue(columns[i].Key, out value);
                ScTable.TextCell(grid, i, value, colour, columns[i].Key == "name");
            }
            return ScTable.RowItem(grid, wash);
        }

        /// <summary>A sortable table in a dialog: header buttons over a ListBox, rows rebuilt on every sort or search.</summary>
        private sealed class SortedTable
        {
            public readonly ListBox List;
            private readonly List<Dictionary<string, string>> rows;
            private readonly Func<Dictionary<string, string>, ListBoxItem> render;
            private readonly Func<Dictionary<string, string>, string> searchText;
            private readonly ScSortHeader header;
            private readonly Dictionary<Dictionary<string, string>, double> levelOrder;
            public List<Dictionary<string, string>> Visible = new List<Dictionary<string, string>>();
            private string needle = "";

            public SortedTable(ScChrome chrome, IList<ScColumn> columns, List<Dictionary<string, string>> rows,
                               Func<Dictionary<string, string>, ListBoxItem> render, string sortKey,
                               Func<Dictionary<string, string>, string> searchText = null,
                               Dictionary<Dictionary<string, string>, double> levelOrder = null)
            {
                List = (ListBox)chrome.Find("DialogList");
                this.rows = rows;
                this.render = render;
                this.searchText = searchText;
                this.levelOrder = levelOrder;
                header = new ScSortHeader((Grid)chrome.Find("DialogHeader"), columns, Refresh, sortKey);
                ShowParts(chrome, "DialogHeader", "DialogList");
            }

            private static string Get(Dictionary<string, string> row, string key)
            {
                string v;
                return row.TryGetValue(key, out v) ? v ?? "" : "";
            }

            private int Compare(Dictionary<string, string> a, Dictionary<string, string> b)
            {
                string key = header.Key;
                if (key == "level")
                {
                    // building order where an elevation is known, then the level's name, then the room number
                    double ea = 0.0, eb = 0.0;
                    if (levelOrder != null)
                    {
                        levelOrder.TryGetValue(a, out ea);
                        levelOrder.TryGetValue(b, out eb);
                    }
                    int c = ea.CompareTo(eb);
                    if (c != 0) return c;
                    c = ScCore.NaturalCompare(Get(a, "level"), Get(b, "level"));
                    if (c != 0) return c;
                    return ScCore.NaturalCompare(Get(a, "number"), Get(b, "number"));
                }
                if (key == "number") return ScCore.NaturalCompare(Get(a, "number"), Get(b, "number"));
                return string.CompareOrdinal(ScCore.Lower(Get(a, key)), ScCore.Lower(Get(b, key)));
            }

            public void Refresh()
            {
                IEnumerable<Dictionary<string, string>> shown = rows;
                if (needle.Length > 0 && searchText != null) shown = shown.Where(r => searchText(r).Contains(needle));
                // a stable sort, like Python's
                Visible = StableSort(shown.ToList(), Compare, header.Descending);
                List.Items.Clear();
                foreach (Dictionary<string, string> row in Visible) List.Items.Add(render(row));
            }

            public void Search(string text)
            {
                needle = (text ?? "").Trim().ToLowerInvariant();
                Refresh();
            }

            public List<Dictionary<string, string>> SelectedRows()
            {
                var chosen = new List<Dictionary<string, string>>();
                foreach (object item in List.SelectedItems)
                {
                    int index = List.Items.IndexOf(item);
                    if (index >= 0 && index < Visible.Count) chosen.Add(Visible[index]);
                }
                return chosen;
            }
        }

        /// <summary>A stable sort (List.Sort is not); descending keeps equal rows in their original order, as Python's reverse=True does.</summary>
        public static List<T> StableSort<T>(List<T> items, Comparison<T> compare, bool descending)
        {
            var indexed = items.Select((item, i) => new KeyValuePair<int, T>(i, item)).ToList();
            indexed.Sort((x, y) =>
            {
                int c = compare(x.Value, y.Value);
                if (descending) c = -c;
                return c != 0 ? c : x.Key.CompareTo(y.Key);
            });
            return indexed.Select(p => p.Value).ToList();
        }

        private static readonly ScColumn[] RoomColumns =
        {
            new ScColumn("source", "Source", 1.6, 150), new ScColumn("level", "Level", 1.2, 110),
            new ScColumn("number", "Number", 0.8, 80), new ScColumn("name", "Name", 2.0, 160),
        };

        /// <summary>From List: every room in the chosen source in a searchable, sortable table. Returns the rooms chosen.</summary>
        public static List<RoomEntry> ShowRoomList(List<RoomEntry> entries)
        {
            ScChrome chrome = Dialog("Add rooms from list", 980, 760);
            var rows = new List<Dictionary<string, string>>();
            var byRow = new Dictionary<Dictionary<string, string>, RoomEntry>();
            var order = new Dictionary<Dictionary<string, string>, double>();
            foreach (RoomEntry e in entries)
            {
                var row = new Dictionary<string, string>
                {
                    { "source", e.LinkTitle ?? "" }, { "level", e.Level ?? "" }, { "number", e.Number ?? "" },
                    { "name", string.IsNullOrEmpty(e.Name) ? "(unnamed)" : e.Name },
                };
                rows.Add(row);
                byRow[row] = e;
                order[row] = e.Elevation;
            }
            var muted = new Dictionary<string, string> { { "source", "Muted" } };
            var table = new SortedTable(chrome, RoomColumns, rows, r => PlainRow(RoomColumns, r, muted), "level",
                                        r => (r["source"] + " " + r["level"] + " " + r["number"] + " " + r["name"]).ToLowerInvariant(), order);
            table.List.SelectionMode = SelectionMode.Extended;

            var search = (TextBox)chrome.Find("DialogSearch");
            search.Tag = "Search source, level, number or name...";
            ShowParts(chrome, "DialogSearch", "DialogIntro", "DialogCancel");
            SetText(chrome, "DialogIntro", "Every room in the chosen source. Ctrl-click or Shift-click for several, then Add Selected.");
            Action update = () => SetText(chrome, "DialogStatus", table.Visible.Count + " of " + rows.Count + " rooms shown, " +
                                                                   table.List.SelectedItems.Count + " selected");
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) =>
            {
                table.Search(search.Text);
                update();
            });
            table.List.SelectionChanged += (s, a) => update();

            var ok = (Button)chrome.Find("DialogOk");
            ok.Content = "Add Selected";
            ScTable.Paint(ok, FrameworkElement.StyleProperty, "GoButton");
            var chosen = new List<RoomEntry>();
            // added before the generic close handler would matter: the rows stay readable after the window closes
            ok.Click += (s, a) =>
            {
                chosen.Clear();
                foreach (Dictionary<string, string> r in table.SelectedRows()) chosen.Add(byRow[r]);
            };
            table.Refresh();
            update();
            chrome.ShowModal();
            return chosen;
        }

        private static readonly ScColumn[] ResultColumns =
        {
            new ScColumn("level", "Level", 1.2, 120), new ScColumn("number", "Number", 0.8, 90), new ScColumn("name", "Name", 2.2, 180),
        };

        /// <summary>The spaces an automatic run created, sortable. Modeless, so it can stay open beside the model.</summary>
        public static void ShowResults(List<string[]> created, int skipped)
        {
            if (created == null || created.Count == 0) return;
            ScChrome chrome = Dialog("Spaces created", 820, 640);
            var rows = created.Select(c => new Dictionary<string, string> { { "level", c[0] }, { "number", c[1] }, { "name", c[2] } }).ToList();
            var table = new SortedTable(chrome, ResultColumns, rows, r => PlainRow(ResultColumns, r), "level");
            ShowParts(chrome, "DialogIntro");
            string intro = rows.Count + " space(s) created.";
            if (skipped > 0) intro += " " + skipped + " room(s) already had a space and were left alone.";
            SetText(chrome, "DialogIntro", intro);
            SetText(chrome, "DialogStatus", "Click a column heading to sort.");
            table.Refresh();
            chrome.Show();
        }

        private static readonly ScColumn[] ChangeColumns =
        {
            new ScColumn("level", "Level", 1.1, 110), new ScColumn("number", "Number", 0.7, 80), new ScColumn("name", "Name", 1.5, 140),
            new ScColumn("result", "Result", 0.9, 100), new ScColumn("change", "Change", 2.6, 200),
        };

        /// <summary>Every space Apply touched and what changed, from -> to; refusals and writes that did not read back in red.</summary>
        public static void ShowChangeReport(List<string[]> report)
        {
            if (report == null || report.Count == 0) return;
            ScChrome chrome = Dialog("Changes made", 1040, 660);
            var rows = report.Select(r => new Dictionary<string, string>
            {
                { "level", r[0] }, { "number", r[1] }, { "name", r[2] }, { "result", r[3] }, { "change", r[4] },
            }).ToList();
            Func<Dictionary<string, string>, ListBoxItem> render = r =>
            {
                bool good = r["result"] == "changed";
                return PlainRow(ChangeColumns, r, new Dictionary<string, string> { { "result", good ? "Green" : "Red" } }, good ? null : "WashRed");
            };
            var table = new SortedTable(chrome, ChangeColumns, rows, render, "level");
            int goodCount = rows.Count(r => r["result"] == "changed");
            SetText(chrome, "DialogStatus", goodCount + " changed, " + (rows.Count - goodCount) + " not");
            table.Refresh();
            chrome.Show();
        }
    }
}
