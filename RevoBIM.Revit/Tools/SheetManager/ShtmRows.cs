using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace RevoBIM.Tools.SheetManager
{
    /// <summary>A cell: (sheet key, column).</summary>
    public struct CellRef : IEquatable<CellRef>
    {
        public readonly string Key;
        public readonly string Column;

        public CellRef(string key, string column)
        {
            Key = key ?? "";
            Column = column ?? "";
        }

        public bool Equals(CellRef other)
        {
            return string.Equals(Key, other.Key, StringComparison.Ordinal) && string.Equals(Column, other.Column, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is CellRef && Equals((CellRef)obj);
        }

        public override int GetHashCode()
        {
            return (Key ?? "").GetHashCode() * 397 ^ (Column ?? "").GetHashCode();
        }
    }

    /// <summary>One line in the table - a sheet or a group heading (shtm_rows.Row).</summary>
    public sealed class ShtmRow
    {
        public string Kind;          // "sheet" | "group"
        public Dictionary<string, string> Values;
        public ShtmSheet Sheet;
        public int Level;
        public string Label = "";
        public int Count;
        public string Key;           // the group path, joined
        public bool Expanded = true;
        /// <summary>Which top-level group this row sits in, counted from 0 in table order; null when the table is not grouped.</summary>
        public int? Band;

        public bool IsSheet
        {
            get { return Kind == "sheet"; }
        }
    }

    /// <summary>What the table shows and how (shtm_rows.GridState).</summary>
    public sealed class ShtmGridState
    {
        public const int MaxSorts = 6;
        public static readonly string[] FixedColumns = { "Sheet Number", "Sheet Name" };
        public const string BlankLabel = "(blank)";
        public const char PathSep = '\u001F';

        public List<string> Columns = new List<string>(FixedColumns);
        public string SearchAll = "";
        public Dictionary<string, string> Searches = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, HashSet<string>> Filters = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        /// <summary>(column, ascending), the primary first.</summary>
        public List<KeyValuePair<string, bool>> Sorts = new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>("Sheet Number", true) };
        public List<string> GroupBy = new List<string>();
        public bool GroupBySort = true;
        public HashSet<string> Collapsed = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>The values the view is bound to, taken at F5 and held until taken again.</summary>
        public Dictionary<CellRef, string> Overlay = new Dictionary<CellRef, string>();
        /// <summary>The sheets picked in Revit before the tool opened: when set, only these are shown.</summary>
        public HashSet<string> OnlyIds;

        public void ClearFilters()
        {
            Searches = new Dictionary<string, string>(StringComparer.Ordinal);
            Filters = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            SearchAll = "";
        }

        public List<string> SortKeys()
        {
            return Sorts.Select(s => s.Key).ToList();
        }

        public int SortIndex(string key)
        {
            return SortKeys().IndexOf(key);
        }

        public bool SortUp(string key)
        {
            foreach (var pair in Sorts)
                if (pair.Key == key) return pair.Value;
            return true;
        }

        /// <summary>A plain click sorts by that column alone (and flips it if it is already the only sort). Shift adds a level.</summary>
        public bool ToggleSort(string key, bool addLevel)
        {
            List<string> keys = SortKeys();
            if (addLevel)
            {
                int index = keys.IndexOf(key);
                if (index >= 0) Sorts[index] = new KeyValuePair<string, bool>(key, !Sorts[index].Value);
                else if (Sorts.Count < MaxSorts) Sorts.Add(new KeyValuePair<string, bool>(key, true));
                else return false;
                return true;
            }
            if (Sorts.Count == 1 && keys[0] == key) Sorts = new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(key, !Sorts[0].Value) };
            else Sorts = new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(key, true) };
            return true;
        }

        public void DropMissingSorts()
        {
            var kept = Sorts.Where(pair => Columns.Contains(pair.Key)).ToList();
            Sorts = kept.Count > 0 ? kept : new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(Columns[0], true) };
        }

        /// <summary>The sort columns when 'group by sort' is on, otherwise the three dropdowns.</summary>
        public List<string> Grouping()
        {
            return GroupBySort ? SortKeys() : new List<string>(GroupBy);
        }
    }

    /// <summary>The row pipeline: filtering, sorting, grouping (shtm_rows.py).</summary>
    public static class ShtmRows
    {
        public static string SnapshotValue(ShtmSheet sheet, string column, ShtmGridState state)
        {
            string held;
            if (state.Overlay.TryGetValue(new CellRef(sheet.Key, column), out held) && held != null) return held;
            return sheet.Value(column);
        }

        /// <summary>
        /// Whether a sheet passes the search and every filter. exclude leaves one column's own filter out (the way Excel builds a
        /// column's tick list); store tests against pending values instead.
        /// </summary>
        public static bool Matches(ShtmSheet sheet, ShtmGridState state, string exclude = null, ShtmEditStore store = null)
        {
            Func<string, string> valueOf = column => store != null ? store.ValueOf(sheet, column) ?? "" : SnapshotValue(sheet, column, state);
            if (state.OnlyIds != null && !state.OnlyIds.Contains(sheet.Key)) return false;
            string textAll = (state.SearchAll ?? "").Trim().ToLowerInvariant();
            if (textAll.Length > 0)
            {
                string joined = string.Join(" ", state.Columns.Select(valueOf)).ToLowerInvariant();
                foreach (string word in textAll.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                    if (joined.IndexOf(word, StringComparison.Ordinal) < 0) return false;
            }
            foreach (var pair in state.Searches)
            {
                if (pair.Key == exclude) continue;
                string needle = (pair.Value ?? "").Trim().ToLowerInvariant();
                if (needle.Length == 0) continue;
                if (valueOf(pair.Key).ToLowerInvariant().IndexOf(needle, StringComparison.Ordinal) < 0) return false;
            }
            foreach (var pair in state.Filters)
            {
                if (pair.Key == exclude || pair.Value == null) continue;
                if (!pair.Value.Contains(valueOf(pair.Key))) return false;
            }
            return true;
        }

        /// <summary>The values a column's tick list offers, with counts, its own filter left out.</summary>
        public static Dictionary<string, int> ValuesAllowed(IEnumerable<ShtmSheet> sheets, ShtmGridState state, string key)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ShtmSheet sheet in sheets)
            {
                if (!Matches(sheet, state, key)) continue;
                string value = SnapshotValue(sheet, key, state);
                int count;
                counts.TryGetValue(value, out count);
                counts[value] = count + 1;
            }
            return counts;
        }

        /// <summary>How many rows sit out of place because of a pending edit - F5 catches up.</summary>
        public static int StaleCount(IEnumerable<ShtmSheet> sheets, ShtmGridState state, ShtmEditStore store)
        {
            if (store == null || store.Count() == 0) return 0;
            var touched = new HashSet<string>(store.Pending.Keys.Select(k => k.Key), StringComparer.Ordinal);
            int moved = 0;
            foreach (ShtmSheet sheet in sheets)
            {
                if (!touched.Contains(sheet.Key)) continue;
                bool now = Matches(sheet, state);
                bool then = Matches(sheet, state, null, store);
                if (now != then)
                {
                    moved++;
                    continue;
                }
                if (now)
                {
                    foreach (var pair in state.Sorts)
                    {
                        if (ShtmCore.NaturalCompare(SnapshotValue(sheet, pair.Key, state), store.ValueOf(sheet, pair.Key)) != 0)
                        {
                            moved++;
                            break;
                        }
                    }
                }
            }
            return moved;
        }

        /// <summary>F5: the view re-takes its filter, sort and grouping against the values including the staged edits.</summary>
        public static void TakeSnapshot(ShtmGridState state, ShtmEditStore store)
        {
            var overlay = new Dictionary<CellRef, string>();
            if (store != null)
                foreach (var pair in store.Pending) overlay[pair.Key] = pair.Value;
            state.Overlay = overlay;
        }

        public static IEnumerable<ShtmSheet> Sorted(IEnumerable<ShtmSheet> kept, ShtmGridState state)
        {
            var sorts = state.Sorts != null && state.Sorts.Count > 0
                ? state.Sorts : new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>("Sheet Number", true) };
            IOrderedEnumerable<ShtmSheet> ordered = null;
            foreach (var pair in sorts)
            {
                string key = pair.Key;
                Func<ShtmSheet, string> by = s => SnapshotValue(s, key, state);
                if (ordered == null) ordered = pair.Value ? kept.OrderBy(by, ShtmCore.Natural) : kept.OrderByDescending(by, ShtmCore.Natural);
                else ordered = pair.Value ? ordered.ThenBy(by, ShtmCore.Natural) : ordered.ThenByDescending(by, ShtmCore.Natural);
            }
            return ordered ?? kept;
        }

        private static string PathKey(IList<string> path, int depth)
        {
            var builder = new StringBuilder();
            for (int i = 0; i < depth; i++)
            {
                if (i > 0) builder.Append(ShtmGridState.PathSep);
                builder.Append(path[i]);
            }
            return builder.ToString();
        }

        /// <summary>Filter, sort, then group into the flat list the grid draws. shown is how many sheets passed.</summary>
        public static List<ShtmRow> ComputeRows(IEnumerable<ShtmSheet> sheets, ShtmGridState state, out int shown)
        {
            var kept = Sorted(sheets.Where(s => Matches(s, state)).ToList(), state).ToList();
            shown = kept.Count;
            List<string> levels = state.Grouping();
            if (levels.Count == 0) return kept.Select(s => new ShtmRow { Kind = "sheet", Values = s.Values, Sheet = s }).ToList();

            // a stable grouping: the sheet order kept, a group starting where its first sheet appears
            var buckets = new List<KeyValuePair<string[], List<ShtmSheet>>>();
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ShtmSheet sheet in kept)
            {
                string[] path = levels.Select(level =>
                {
                    string value = SnapshotValue(sheet, level, state);
                    return value.Length > 0 ? value : ShtmGridState.BlankLabel;
                }).ToArray();
                string whole = PathKey(path, path.Length);
                int at;
                if (!index.TryGetValue(whole, out at))
                {
                    at = buckets.Count;
                    index[whole] = at;
                    buckets.Add(new KeyValuePair<string[], List<ShtmSheet>>(path, new List<ShtmSheet>()));
                }
                buckets[at].Value.Add(sheet);
            }

            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var bands = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var bucket in buckets)
            {
                for (int depth = 1; depth <= bucket.Key.Length; depth++)
                {
                    string partial = PathKey(bucket.Key, depth);
                    int count;
                    counts.TryGetValue(partial, out count);
                    counts[partial] = count + bucket.Value.Count;
                }
                string first = PathKey(bucket.Key, 1);
                if (!bands.ContainsKey(first)) bands[first] = bands.Count;
            }

            var rows = new List<ShtmRow>();
            string[] previous = Array.Empty<string>();
            foreach (var bucket in buckets)
            {
                string[] path = bucket.Key;
                int band = bands[PathKey(path, 1)];
                for (int depth = 0; depth < path.Length; depth++)
                {
                    string partial = PathKey(path, depth + 1);
                    if (depth < previous.Length && PathKey(previous, depth + 1) == partial) continue;
                    bool buried = false;
                    for (int shallower = 0; shallower < depth; shallower++)
                        if (state.Collapsed.Contains(PathKey(path, shallower + 1)))
                        {
                            buried = true;
                            break;
                        }
                    if (buried) continue;
                    int count;
                    counts.TryGetValue(partial, out count);
                    rows.Add(new ShtmRow
                    {
                        Kind = "group", Level = depth, Label = path[depth], Count = count, Key = partial,
                        Expanded = !state.Collapsed.Contains(partial), Band = band, Values = new Dictionary<string, string>(),
                    });
                }
                previous = path;
                bool hidden = false;
                for (int depth = 0; depth < path.Length; depth++)
                    if (state.Collapsed.Contains(PathKey(path, depth + 1)))
                    {
                        hidden = true;
                        break;
                    }
                if (hidden) continue;
                foreach (ShtmSheet sheet in bucket.Value)
                    rows.Add(new ShtmRow { Kind = "sheet", Values = sheet.Values, Sheet = sheet, Level = path.Length, Band = band });
            }
            return rows;
        }

        /// <summary>Every group key, open or shut, for Collapse all.</summary>
        public static HashSet<string> AllGroupKeys(IEnumerable<ShtmSheet> sheets, ShtmGridState state)
        {
            HashSet<string> held = state.Collapsed;
            state.Collapsed = new HashSet<string>(StringComparer.Ordinal);
            int shown;
            var keys = new HashSet<string>(ComputeRows(sheets, state, out shown).Where(r => r.Kind == "group").Select(r => r.Key), StringComparer.Ordinal);
            state.Collapsed = held;
            return keys;
        }
    }

    /// <summary>
    /// Pending edits keyed by (sheet, column), with undo and redo by batch (shtm_edit.EditStore). Nothing is written until Apply.
    /// </summary>
    public sealed class ShtmEditStore : IShtmCellStore
    {
        public const string Edited = "edited";
        public const string Imported = "imported";
        public const string Refused = "refused";

        private sealed class Held
        {
            public string Value, Original, Origin;

            public bool Same(Held other)
            {
                return other != null && Value == other.Value && Original == other.Original && Origin == other.Origin;
            }
        }

        public readonly Dictionary<CellRef, string> Pending = new Dictionary<CellRef, string>();
        public readonly Dictionary<CellRef, string> Originals = new Dictionary<CellRef, string>();
        private readonly Dictionary<CellRef, string> origin = new Dictionary<CellRef, string>();
        private readonly Dictionary<CellRef, string> refused = new Dictionary<CellRef, string>();
        private readonly List<KeyValuePair<Dictionary<CellRef, Held>, Dictionary<CellRef, Held>>> undo =
            new List<KeyValuePair<Dictionary<CellRef, Held>, Dictionary<CellRef, Held>>>();
        private readonly List<KeyValuePair<Dictionary<CellRef, Held>, Dictionary<CellRef, Held>>> redo =
            new List<KeyValuePair<Dictionary<CellRef, Held>, Dictionary<CellRef, Held>>>();
        private HashSet<CellRef> copied = new HashSet<CellRef>();

        /// <summary>Returns whether the pending state changed.</summary>
        public bool Set(string key, string column, string original, string value, string from = Edited)
        {
            var cell = new CellRef(key, column);
            original = original ?? "";
            value = value ?? "";
            refused.Remove(cell);
            string was;
            bool had = Pending.TryGetValue(cell, out was);
            if (value == original)
            {
                Pending.Remove(cell);
                Originals.Remove(cell);
                origin.Remove(cell);
                return had;
            }
            Pending[cell] = value;
            Originals[cell] = original;
            origin[cell] = from;
            return !had || was != value;
        }

        public string Get(string key, string column)
        {
            string value;
            return Pending.TryGetValue(new CellRef(key, column), out value) ? value : null;
        }

        public bool Has(string key, string column)
        {
            return Pending.ContainsKey(new CellRef(key, column));
        }

        /// <summary>The paint state: refused, edited, imported, copied or null. A refusal outranks everything.</summary>
        public string StateOf(string key, string column)
        {
            var cell = new CellRef(key, column);
            if (refused.ContainsKey(cell)) return Refused;
            string from;
            if (Pending.ContainsKey(cell)) return origin.TryGetValue(cell, out from) ? from : Edited;
            if (copied.Contains(cell)) return "copied";
            return null;
        }

        public void Drop(string key, string column)
        {
            var cell = new CellRef(key, column);
            Pending.Remove(cell);
            Originals.Remove(cell);
            origin.Remove(cell);
        }

        public void Clear()
        {
            Pending.Clear();
            Originals.Clear();
            origin.Clear();
            refused.Clear();
            undo.Clear();
            redo.Clear();
        }

        public int Count()
        {
            return Pending.Count;
        }

        public int SheetsTouched()
        {
            return Pending.Keys.Select(k => k.Key).Distinct().Count();
        }

        /// <summary>What the cell shows: the pending value if there is one, else the sheet's own.</summary>
        public string ValueOf(ShtmSheet sheet, string column)
        {
            string held;
            if (Pending.TryGetValue(new CellRef(sheet.Key, column), out held)) return held;
            return sheet.Value(column);
        }

        public sealed class Job
        {
            public long Id;
            public string Key, Column, Value, Was;
        }

        public List<Job> Jobs()
        {
            return Pending.Keys
                          .OrderBy(k => ParseId(k.Key)).ThenBy(k => k.Key, StringComparer.Ordinal).ThenBy(k => k.Column, StringComparer.Ordinal)
                          .Select(k =>
                          {
                              string was;
                              Originals.TryGetValue(k, out was);
                              return new Job { Id = ParseId(k.Key), Key = k.Key, Column = k.Column, Value = Pending[k], Was = was ?? "" };
                          }).ToList();
        }

        private static long ParseId(string key)
        {
            long id;
            return long.TryParse(key, out id) ? id : 0;
        }

        /// <summary>A list of (sheet, column, original, new) as one undo step. Returns how many changed something.</summary>
        public int Take(IEnumerable<ShtmEdit> edits, string from = Edited)
        {
            var list = edits.ToList();
            var keys = list.Select(e => new CellRef(e.Key, e.Column)).ToList();
            var before = Snapshot(keys);
            int changed = 0;
            foreach (ShtmEdit edit in list)
                if (Set(edit.Key, edit.Column, edit.Original, edit.Value, from)) changed++;
            var after = Snapshot(keys);
            if (!SameSnapshot(before, after))
            {
                undo.Add(new KeyValuePair<Dictionary<CellRef, Held>, Dictionary<CellRef, Held>>(before, after));
                redo.Clear();
            }
            return changed;
        }

        private Dictionary<CellRef, Held> Snapshot(IEnumerable<CellRef> keys)
        {
            var output = new Dictionary<CellRef, Held>();
            foreach (CellRef key in keys.Distinct())
            {
                string value;
                if (Pending.TryGetValue(key, out value))
                {
                    string original, from;
                    Originals.TryGetValue(key, out original);
                    if (!origin.TryGetValue(key, out from)) from = Edited;
                    output[key] = new Held { Value = value, Original = original ?? "", Origin = from };
                }
                else
                {
                    output[key] = null;
                }
            }
            return output;
        }

        private static bool SameSnapshot(Dictionary<CellRef, Held> one, Dictionary<CellRef, Held> other)
        {
            if (one.Count != other.Count) return false;
            foreach (var pair in one)
            {
                Held held;
                if (!other.TryGetValue(pair.Key, out held)) return false;
                if (pair.Value == null && held == null) continue;
                if (pair.Value == null || !pair.Value.Same(held)) return false;
            }
            return true;
        }

        private void Restore(Dictionary<CellRef, Held> snapshot)
        {
            foreach (var pair in snapshot)
            {
                if (pair.Value == null)
                {
                    Pending.Remove(pair.Key);
                    Originals.Remove(pair.Key);
                    origin.Remove(pair.Key);
                }
                else
                {
                    Pending[pair.Key] = pair.Value.Value;
                    Originals[pair.Key] = pair.Value.Original;
                    origin[pair.Key] = pair.Value.Origin;
                }
                refused.Remove(pair.Key);
            }
        }

        public bool Undo()
        {
            if (undo.Count == 0) return false;
            var step = undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);
            Restore(step.Key);
            redo.Add(step);
            return true;
        }

        public bool Redo()
        {
            if (redo.Count == 0) return false;
            var step = redo[redo.Count - 1];
            redo.RemoveAt(redo.Count - 1);
            Restore(step.Value);
            undo.Add(step);
            return true;
        }

        /// <summary>Revit refused this write: it stays pending and paints strong red.</summary>
        public void MarkRefused(string key, string column, string reason)
        {
            refused[new CellRef(key, column)] = string.IsNullOrEmpty(reason) ? "refused" : reason;
        }

        public void MarkCopied(IEnumerable<CellRef> keys)
        {
            copied = new HashSet<CellRef>(keys);
        }

        public void ClearCopied()
        {
            copied = new HashSet<CellRef>();
        }
    }

    /// <summary>What the grid asks of a store: the value a cell shows and how it is painted.</summary>
    public interface IShtmCellStore
    {
        string Get(string key, string column);
        string StateOf(string key, string column);
        string ValueOf(ShtmSheet sheet, string column);
    }

    /// <summary>The Duplicate preview's store: only the paint state - green when a sheet lands, red if Revit would not make it.</summary>
    public sealed class ShtmPreviewStore : IShtmCellStore
    {
        public Dictionary<string, string> States = new Dictionary<string, string>(StringComparer.Ordinal);

        public string Get(string key, string column)
        {
            return null;
        }

        public string StateOf(string key, string column)
        {
            string state;
            return States.TryGetValue(key ?? "", out state) ? state : null;
        }

        public string ValueOf(ShtmSheet sheet, string column)
        {
            return sheet.Value(column);
        }
    }

    /// <summary>One edit: (sheet, column, what it held, what it becomes).</summary>
    public sealed class ShtmEdit
    {
        public string Key, Column, Original, Value;

        public ShtmEdit(string key, string column, string original, string value)
        {
            Key = key;
            Column = column;
            Original = original ?? "";
            Value = value ?? "";
        }
    }

    /// <summary>Everything that decides what a cell should become (shtm_edit.py). No .NET UI, no Revit.</summary>
    public static class ShtmEdits
    {
        public const string Number = "Sheet Number";
        public const string NameColumn = "Sheet Name";

        public static bool Writable(ShtmSheet sheet, string column)
        {
            return !sheet.ReadOnly.Contains(column);
        }

        private static string Current(ShtmSheet sheet, string column, ShtmEditStore store)
        {
            if (store != null)
            {
                string held = store.Get(sheet.Key, column);
                if (held != null) return held;
            }
            return sheet.Value(column);
        }

        /// <summary>Against the value the cell shows, so two passes stack the way they would in Excel.</summary>
        public static List<ShtmEdit> FindReplace(IEnumerable<ShtmSheet> sheets, IList<string> columns, string find, string replace, bool matchCase,
                                                 ShtmEditStore store)
        {
            var edits = new List<ShtmEdit>();
            if (string.IsNullOrEmpty(find)) return edits;
            foreach (ShtmSheet sheet in sheets)
                foreach (string column in columns)
                {
                    if (!Writable(sheet, column)) continue;
                    string current = Current(sheet, column, store);
                    string value = ShtmCore.ApplyFindReplace(current, find, replace, matchCase);
                    if (value != current) edits.Add(new ShtmEdit(sheet.Key, column, current, value));
                }
            return edits;
        }

        public static List<ShtmEdit> Affix(IEnumerable<ShtmSheet> sheets, IList<string> columns, string prefix, string suffix, ShtmEditStore store)
        {
            var edits = new List<ShtmEdit>();
            if (string.IsNullOrEmpty(prefix) && string.IsNullOrEmpty(suffix)) return edits;
            foreach (ShtmSheet sheet in sheets)
                foreach (string column in columns)
                {
                    if (!Writable(sheet, column)) continue;
                    string current = Current(sheet, column, store);
                    string value = (prefix ?? "") + current + (suffix ?? "");
                    if (value != current) edits.Add(new ShtmEdit(sheet.Key, column, current, value));
                }
            return edits;
        }

        public static List<ShtmEdit> FillDown(IEnumerable<ShtmSheet> sheets, string column, string value, ShtmEditStore store)
        {
            var edits = new List<ShtmEdit>();
            foreach (ShtmSheet sheet in sheets)
            {
                if (!Writable(sheet, column)) continue;
                string current = Current(sheet, column, store);
                if (value != current) edits.Add(new ShtmEdit(sheet.Key, column, current, value));
            }
            return edits;
        }

        /// <summary>The table as rows, header first, showing pending values - what you see is what you export.</summary>
        public static List<List<string>> ExportRows(IEnumerable<ShtmSheet> sheets, IList<string> columns, ShtmEditStore store)
        {
            var rows = new List<List<string>> { new List<string>(columns) };
            foreach (ShtmSheet sheet in sheets) rows.Add(columns.Select(c => Current(sheet, c, store)).ToList());
            return rows;
        }

        /// <summary>
        /// An imported spreadsheet back into pending edits, matched on the sheet number. Returns the edits; unknown keys and ignored
        /// columns come back through the lists.
        /// </summary>
        public static List<ShtmEdit> ImportDiff(IEnumerable<ShtmSheet> sheets, IList<string> columns, IList<List<string>> rows,
                                                List<string> unknown, List<string> ignored, string keyColumn = Number)
        {
            var edits = new List<ShtmEdit>();
            if (rows == null || rows.Count == 0) return edits;
            var header = rows[0].Select(h => (h ?? "").Trim()).ToList();
            if (!header.Contains(keyColumn))
            {
                ignored.Add("no '" + keyColumn + "' column in the file");
                return edits;
            }
            int keyAt = header.IndexOf(keyColumn);
            var wanted = new Dictionary<int, string>();
            for (int i = 0; i < header.Count; i++)
            {
                string name = header[i];
                if (i == keyAt || name.Length == 0) continue;
                if (columns.Contains(name)) wanted[i] = name;
                else ignored.Add(name);
            }
            var byKey = new Dictionary<string, ShtmSheet>(StringComparer.Ordinal);
            foreach (ShtmSheet sheet in sheets) byKey[sheet.Value(keyColumn).Trim()] = sheet;
            foreach (List<string> row in rows.Skip(1))
            {
                if (keyAt >= row.Count) continue;
                string key = (row[keyAt] ?? "").Trim();
                if (key.Length == 0) continue;
                ShtmSheet sheet;
                if (!byKey.TryGetValue(key, out sheet))
                {
                    unknown.Add(key);
                    continue;
                }
                foreach (var pair in wanted.OrderBy(p => p.Key))
                {
                    if (pair.Key >= row.Count) continue;
                    if (!Writable(sheet, pair.Value)) continue;
                    string value = row[pair.Key] ?? "";
                    string current = sheet.Value(pair.Value);
                    if (value != current) edits.Add(new ShtmEdit(sheet.Key, pair.Value, current, value));
                }
            }
            return edits;
        }

        public static string ToCsv(IEnumerable<IList<string>> rows)
        {
            var lines = rows.Select(row => string.Join(",", row.Select(CsvCell)));
            return string.Join("\r\n", lines) + "\r\n";
        }

        private static string CsvCell(string value)
        {
            string text = value ?? "";
            if (text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0) return "\"" + text.Replace("\"", "\"\"") + "\"";
            return text;
        }

        /// <summary>A small RFC 4180 reader: quoted fields, doubled quotes, newlines inside quotes.</summary>
        public static List<List<string>> FromCsv(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool quoted = false;
            text = text ?? "";
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                        {
                            quoted = false;
                        }
                    }
                    else
                    {
                        field.Append(c);
                    }
                }
                else if (c == '"')
                {
                    quoted = true;
                }
                else if (c == ',')
                {
                    row.Add(field.ToString());
                    field.Clear();
                }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = new List<string>();
                }
                else
                {
                    field.Append(c);
                }
            }
            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row);
            }
            return rows.Where(r => r.Any(cell => cell.Trim().Length > 0)).ToList();
        }

        public static string ApplySummary(ShtmEditStore store)
        {
            var jobs = store.Jobs();
            if (jobs.Count == 0) return "nothing to apply";
            var lines = new List<string> { jobs.Count + " cell(s) on " + store.SheetsTouched() + " sheet(s):" };
            foreach (var group in jobs.GroupBy(j => j.Column).OrderBy(g => g.Key, StringComparer.Ordinal))
                lines.Add("  " + group.Key + ": " + group.Count());
            return string.Join("\n", lines);
        }

        /// <summary>A sheet number that would collide with another sheet or another pending number, or be blank.</summary>
        public static List<string> Blockers(ShtmEditStore store, IEnumerable<ShtmSheet> sheets)
        {
            var problems = new List<string>();
            var numbers = new Dictionary<string, string>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (ShtmSheet sheet in sheets)
            {
                if (!numbers.ContainsKey(sheet.Key)) order.Add(sheet.Key);
                numbers[sheet.Key] = sheet.Value(Number).Trim();
            }
            foreach (var job in store.Jobs())
                if (job.Column == Number)
                {
                    if (!numbers.ContainsKey(job.Key)) order.Add(job.Key);
                    numbers[job.Key] = job.Value.Trim();
                }
            var seen = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string key in order)
            {
                string value = numbers[key];
                if (value.Length == 0)
                {
                    if (store.Has(key, Number))
                    {
                        string original;
                        problems.Add("sheet " + (store.Originals.TryGetValue(new CellRef(key, Number), out original) ? original : key) +
                                     ": the number cannot be blank");
                    }
                    continue;
                }
                string lower = value.ToLowerInvariant();
                string other;
                if (seen.TryGetValue(lower, out other) && other != key) problems.Add("'" + value + "' would be used by two sheets");
                seen[lower] = key;
            }
            return problems;
        }
    }
}
