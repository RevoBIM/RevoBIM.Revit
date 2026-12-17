using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using RevoBIM.Helpers;
using RevoBIM.Tools.StyleManager;

using static RevoBIM.Tools.StyleManager.SmCore;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Grid = System.Windows.Controls.Grid;

namespace RevoBIM.UI.StyleManager
{
    public abstract partial class SmPanel
    {
        // ---------------------------------------------------------------- merge
        public virtual string MergeSummary(SmRow row)
        {
            return string.Join(", ", Columns.Skip(1).Take(3).Select(c => c.Header + " " + row.Value(c.Name)));
        }

        protected virtual void OnMerge()
        {
            if (App.PendingCount() > 0)
            {
                Log("Apply or discard staged changes before merging - a merge deletes styles and would strand those edits.");
                return;
            }
            var rows = SelectedRows().Where(r => !r.Builtin).ToList();
            if (rows.Count < 2)
            {
                Log("Select at least two " + Thing + "s in the table before merging.");
                return;
            }
            var dialog = new SmMergeDialog(App.Window, rows, Thing, Key == "filters", MergeSummary, MergeTargets(), AllowDuplicates);
            SmMergeChoice result = dialog.Show();
            if (result == null)
            {
                Log("Merge cancelled.");
                return;
            }
            StartMerge(result);
        }

        protected void StartMerge(SmMergeChoice result)
        {
            App.SetBusy(true);
            Log("Merging " + result.Drop.Count + " " + Thing + "(s)...");
            QueueMerge(result);
        }

        protected void QueueMerge(SmMergeChoice result)
        {
            var rowsCopy = Rows.ToList();
            App.Queue(uiapp => RunMerge(uiapp, rowsCopy, result), "_run_merge");
        }

        void RunMerge(UIApplication uiapp, List<SmRow> rows, SmMergeChoice result)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            ModelGuard.RequireSame(ReadDoc, doc);
            var lines = MergeImpl(doc, rows, result);
            WriteRunLog(lines, "merge_" + Key);
            PostMany(lines);
            App.Window.Dispatcher.Invoke(new Action(AfterMerge));
        }

        void AfterMerge()
        {
            Safe("after_merge", () =>
            {
                _sortByGroup = true;
                try { Find<CheckBox>("ChkDupOnly").IsChecked = true; } catch (Exception) { }
                App.RequestReload(this, true);
            });
        }

        public abstract List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result);

        /// <summary>Run a caller-owns-the-transaction merge inside one quiet transaction.</summary>
        protected static List<string> InTransaction(Document doc, string name, Func<SmResult> fn)
        {
            return RunInTransaction(doc, name, fn);
        }

        // ---------------------------------------------------------------- delete
        public virtual List<string> ImpactLines(List<SmRow> rows)
        {
            var outList = new List<string>();
            foreach (SmRow row in rows)
            {
                outList.Add(row.Name + "   (" + Uses(row.Usage) + ")");
                foreach (string name in row.UsageNames.Take(25)) outList.Add("      " + name);
                if (row.UsageNames.Count > 25) outList.Add("      ... and " + (row.UsageNames.Count - 25) + " more");
            }
            return outList;
        }

        protected virtual void OnDelete()
        {
            if (App.PendingCount() > 0)
            {
                Log("Apply or discard staged changes before deleting.");
                return;
            }
            var rows = SelectedRows();
            if (rows.Count == 0)
            {
                Log("Select the " + Thing + "s you want to delete first.");
                return;
            }
            foreach (SmRow r in rows.Where(r => !r.Deletable)) Log("\"" + r.Name + "\" cannot be deleted - it is built in to Revit.");
            rows = rows.Where(r => r.Deletable).ToList();
            if (rows.Count == 0) return;
            var used = rows.Where(r => (r.Usage ?? 0) != 0).ToList();
            int totalUses = rows.Sum(r => r.Usage ?? 0);
            string warning = "Delete " + rows.Count + " " + Thing + "(s)?";
            if (used.Count > 0)
                warning = "Delete " + rows.Count + " " + Thing + "(s)? " + used.Count + " of them are still in use (" + totalUses + " place" +
                          (totalUses == 1 ? "" : "s") + ").";
            var impact = ImpactLines(rows);
            if (impact.Count == 0) impact.Add("(nothing is using these)");
            var dialog = new SmConfirmDeleteDialog(App.Window, "Confirm delete", warning, DeleteWarning, impact);
            if (!dialog.Show())
            {
                Log("Delete cancelled.");
                return;
            }
            var ids = rows.Select(r => r.Id).ToList();
            var names = rows.Select(r => r.Name).ToList();
            App.SetBusy(true);
            Log("Deleting " + ids.Count + " " + Thing + "(s)...");
            App.Queue(uiapp => RunDelete(uiapp, ids, names), "_run_delete");
        }

        void RunDelete(UIApplication uiapp, List<long> ids, List<string> names)
        {
            var nameMap = new Dictionary<long, string>();
            for (int i = 0; i < ids.Count; i++) nameMap[ids[i]] = names[i];
            Document doc = uiapp.ActiveUIDocument.Document;
            ModelGuard.RequireSame(ReadDoc, doc);
            List<string> lines;
            using (var trans = new Transaction(doc, "RevoBIM - Delete " + TabTitle))
            {
                trans.Start();
                Quiet(trans);
                try
                {
                    lines = DeleteElements(doc, ids, TabTitle, nameMap).Lines;
                    trans.CommitOrThrow();
                }
                catch (Exception ex)
                {
                    try { trans.RollBack(); } catch (Exception) { }
                    lines = new List<string> { "Delete aborted, nothing was removed: " + ex.Message };
                }
            }
            lines.Insert(0, "Delete requested for: " + string.Join(", ", names));
            WriteRunLog(lines, "delete_" + Key);
            PostMany(lines);
            App.Window.Dispatcher.Invoke(new Action(() => App.RequestReload(this, true)));
        }

        // ---------------------------------------------------------------- Excel
        List<SmCol> ExcelColumns()
        {
            var cols = Columns.Where(c => c.Name == "ElemId").ToList();
            cols.AddRange(Columns.Where(c => c.Name != "ElemId"));
            return cols;
        }

        void OnExport()
        {
            if (Rows.Count == 0)
            {
                Log("Nothing to export - refresh first.");
                return;
            }
            var dialog = new SaveFileDialog
            {
                Title = "Export " + TabTitle + " to Excel",
                Filter = "Excel Workbook (*.xlsx)|*.xlsx",
                DefaultExt = ".xlsx",
            };
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmm", Inv);
            string baseName = Regex.Replace(string.IsNullOrEmpty(App.ProjectName) ? "Project" : App.ProjectName, @"[^A-Za-z0-9_\- ]", "").Trim();
            dialog.FileName = (baseName.Length > 0 ? baseName : "Project") + "_" + SheetName.Replace(" ", "") + "_" + stamp + ".xlsx";
            string lastDir = SettingText(App.Settings, "last_export_dir");
            if (lastDir.Length > 0 && Directory.Exists(lastDir)) dialog.InitialDirectory = lastDir;
            if (dialog.ShowDialog() != true)
            {
                Log("Export cancelled.");
                return;
            }
            string path = dialog.FileName;
            App.SetBusy(true);
            Log("Writing " + Rows.Count + " row(s) to " + path + " ...");
            try
            {
                var values = Rows.Select(row => Columns.ToDictionary(c => c.Name, c => DisplayValue(row, c), StringComparer.Ordinal)).ToList();
                SmExcel.Export(ExcelColumns(), values, path, App.ProjectName, SheetName, ExcelNotes);
                App.Settings["last_export_dir"] = Path.GetDirectoryName(path);
                App.Settings["last_export_file"] = path;
                SaveSettings(App.Settings);
                Log("Export complete. Orange cells are editable, grey cells are read only.");
                new SmPromptDialog(App.Window, "Export complete",
                    Rows.Count + " " + Thing + "(s) were written to Excel. Edit the orange cells, save, then use Import from Excel - the edits " +
                    "are staged in this window and nothing reaches the model until you press APPLY CHANGES.",
                    path, "Open folder location", "Close", path).Show();
            }
            catch (Exception ex)
            {
                Log("Export failed: " + ex.Message);
                Log(ex.ToString());
            }
            finally
            {
                App.SetBusy(false);
            }
        }

        /// <summary>Generic diff: stage any changed editable cell.</summary>
        public virtual List<string> DiffRecords(List<Dictionary<string, string>> records, Dictionary<long, SmChange> pending,
                                                List<SmNewFilter> created)
        {
            var lines = new List<string>();
            int matched = 0, ignored = 0;
            string idHeader = ColumnByName("ElemId").Header.Trim().ToLowerInvariant();
            foreach (var rec in records)
            {
                string excelRow;
                if (!rec.TryGetValue("_excel_row", out excelRow)) excelRow = "?";
                string raw;
                rec.TryGetValue(idHeader, out raw);
                raw = S(raw).Trim();
                double d;
                if (!TryNum(raw, out d))
                {
                    lines.Add("Row " + excelRow + ": ignored - unreadable id \"" + raw + "\"");
                    continue;
                }
                long rid = (long)d;
                SmRow row = RowById(rid);
                if (row == null)
                {
                    lines.Add("Row " + excelRow + ": ignored - id " + rid + " is not in this model");
                    continue;
                }
                var change = new SmChange();
                foreach (SmCol col in Columns)
                {
                    if (!col.Edit) continue;
                    string value;
                    if (!rec.TryGetValue(col.Header.Trim().ToLowerInvariant(), out value) || S(value).Trim().Length == 0) continue;
                    if (S(value).Trim() == row.Value(col.Name).Trim()) continue;
                    if (!CanEdit(row, col))
                    {
                        ignored++;
                        lines.Add("Row " + excelRow + ": " + col.Header + " edit ignored for \"" + row.Name + "\" - not writable");
                        continue;
                    }
                    change[col.Name] = S(value).Trim();
                }
                if (change.Count > 0) pending[rid] = change;
                else matched++;
            }
            lines.Insert(0, pending.Count + " " + Thing + "(s) with pending edits, " + matched + " row(s) already matched the model, " +
                            ignored + " edit(s) ignored as not writable.");
            return lines;
        }

        void ShowImportSummary(string path, Dictionary<long, SmChange> pending, List<SmNewFilter> created, List<string> lines)
        {
            int changed = pending.Count + created.Count;
            int cells = pending.Values.Sum(c => c.Count);
            int ignored = lines.Count(l => l.ToLowerInvariant().Contains("ignored"));
            if (changed == 0)
            {
                new SmPromptDialog(App.Window, "Import checked",
                    "The workbook matches the model - no " + Thing + "s were changed, so there is nothing to apply.",
                    Path.GetFileName(path), "OK", null).Show();
                return;
            }
            var fields = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (SmChange change in pending.Values)
            {
                foreach (string name in change.Keys)
                {
                    SmCol col = ColumnByName(name);
                    string label = col != null ? col.Header : name;
                    fields[label] = (fields.ContainsKey(label) ? fields[label] : 0) + 1;
                }
            }
            var breakdown = fields.Select(kv => kv.Key + ": " + kv.Value).ToList();
            if (created.Count > 0) breakdown.Add("New " + Thing + "s to create: " + created.Count);
            if (ignored > 0) breakdown.Add("Edits ignored as not writable: " + ignored + " (listed in the status box)");
            string body = changed + " " + Thing + "(s) changed in the workbook - " + cells + " setting(s) in all" +
                          (created.Count > 0 ? ", plus " + created.Count + " new" : "") + ".\n\n" +
                          "They are highlighted in orange and shown on their own. Nothing has been written to the model: press APPLY " +
                          "CHANGES to write them, or Discard Changes to drop them.";
            Log("Import staged " + changed + " " + Thing + "(s), " + cells + " setting(s). Waiting for APPLY CHANGES.");
            new SmPromptDialog(App.Window, "Import ready to review", body, string.Join("\n", breakdown), "Review changes", null).Show();
        }

        void OnImport()
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import edited " + TabTitle + " from Excel",
                Filter = "Excel Workbook (*.xlsx;*.xlsm)|*.xlsx;*.xlsm",
                Multiselect = false,
            };
            string lastFile = SettingText(App.Settings, "last_export_file");
            string lastDir = SettingText(App.Settings, "last_export_dir");
            if (lastFile.Length > 0 && File.Exists(lastFile))
            {
                dialog.InitialDirectory = Path.GetDirectoryName(lastFile);
                dialog.FileName = Path.GetFileName(lastFile);
            }
            else if (lastDir.Length > 0 && Directory.Exists(lastDir))
            {
                dialog.InitialDirectory = lastDir;
            }
            if (dialog.ShowDialog() != true)
            {
                Log("Import cancelled.");
                return;
            }
            string path = dialog.FileName;
            App.SetBusy(true);
            Log("Reading " + path + " ...");
            List<Dictionary<string, string>> records;
            string sheet;
            try
            {
                records = SmExcel.Import(path, SheetName, out sheet);
            }
            catch (Exception ex)
            {
                Log("Could not read the workbook: " + ex.Message);
                App.SetBusy(false);
                return;
            }
            if (records.Count == 0)
            {
                Log("No data rows found on sheet \"" + sheet + "\".");
                App.SetBusy(false);
                return;
            }
            App.Settings["last_export_dir"] = Path.GetDirectoryName(path);
            App.Settings["last_export_file"] = path;
            SaveSettings(App.Settings);

            var pending = new Dictionary<long, SmChange>();
            var created = new List<SmNewFilter>();
            var lines = DiffRecords(records, pending, created);
            foreach (var kv in pending)
            {
                SmChange existing;
                if (Pending.TryGetValue(kv.Key, out existing) && existing.Count > 0)
                {
                    foreach (var c in kv.Value) existing[c.Key] = c.Value;
                }
                else
                {
                    Pending[kv.Key] = kv.Value;
                }
            }
            PendingNew.AddRange(created);
            LogMany(lines);
            try { Grid.UnselectAll(); } catch (Exception) { }
            if (pending.Count > 0 || created.Count > 0) Find<CheckBox>("ChkChangedOnly").IsChecked = true;
            RefreshTable();
            try { Grid.UnselectAll(); } catch (Exception) { }
            App.SetBusy(false);
            ShowImportSummary(path, pending, created, lines);
        }

        // ---------------------------------------------------------------- Revit hand-off
        void OnEditInRevit()
        {
            if (RevitDialogs == null) return;
            var rows = SelectedRows();
            if (rows.Count != 1)
            {
                Log("Select a single " + Thing + " first.");
                return;
            }
            if (App.PendingCount() > 0)
            {
                Log("Apply or discard staged changes before editing in Revit.");
                return;
            }
            SmRow row = rows[0];
            try { Clipboard.SetText(row.Name); } catch (Exception) { }
            var dialogs = RevitDialogs;
            Log("Opening Revit and selecting \"" + row.Name + "\"...");
            App.Queue(uiapp => OpenRevit(uiapp, row, dialogs.Item1, dialogs.Item2), "_open_revit");
        }

        void OpenRevit(UIApplication uiapp, SmRow row, string[] commands, string[] captions)
        {
            SmRevitDialog.SelectInDialog(captions, row.Name);
            foreach (string command in commands)
            {
                try
                {
                    PostableCommand cmd;
                    if (!Enum.TryParse(command, out cmd)) continue;
                    RevitCommandId id = RevitCommandId.LookupPostableCommandId(cmd);
                    if (id != null && uiapp.CanPostCommand(id))
                    {
                        uiapp.PostCommand(id);
                        Post("Revit dialog opened (" + command + ") and \"" + row.Name + "\" selected where Revit allows it. " +
                             "The name is also on the clipboard.");
                        return;
                    }
                }
                catch (Exception)
                {
                }
            }
            Post("Revit would not accept the command - close any open dialog and try again.");
        }

        // ---------------------------------------------------------------- model
        public abstract List<SmRow> Read(Document doc, bool reuseUsage);

        public abstract SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created);

        List<DupGroupView> AssignGroups(List<SmRow> rows)
        {
            if (!AllowDuplicates && GroupColumn == null)
            {
                foreach (SmRow r in rows)
                {
                    r.Group = "";
                    r.Chip = "";
                }
                return new List<DupGroupView>();
            }
            if (AllowDuplicates)
            {
                var keys = ActiveDupKeys();
                foreach (SmRow r in rows)
                    r.Signature = r.DupEligible && keys.Count > 0 ? BuildSignature(r, keys, DupScope(r)) : null;
                return ComputeDuplicates(rows, Registry).Select(g => new DupGroupView
                {
                    Label = g.Label,
                    Colour = g.Colour,
                    Signature = g.Signature,
                    Count = g.Count,
                    Members = g.Members,
                    Names = g.Names,
                }).ToList();
            }
            return GroupByColumn(rows);
        }

        // ---------------------------------------------------------------- duplicate rules
        /// <summary>A part of the signature the user cannot switch off.</summary>
        protected virtual string DupScope(SmRow row)
        {
            return "";
        }

        List<string> DefaultDupKeys()
        {
            return DupRules.Where(r => r.Ticked).Select(r => r.Key).ToList();
        }

        List<string> ActiveDupKeys()
        {
            var valid = DupRules.Select(r => r.Key).ToList();
            List<string> saved = null;
            try
            {
                object rules;
                if (App.Settings.TryGetValue("dup_rules", out rules) && rules is Dictionary<string, object>)
                {
                    object mine;
                    if (((Dictionary<string, object>)rules).TryGetValue(Key, out mine) && mine is System.Collections.IEnumerable && !(mine is string))
                        saved = ((System.Collections.IEnumerable)mine).Cast<object>().Select(S).ToList();
                }
            }
            catch (Exception)
            {
                saved = null;
            }
            if (saved != null && saved.Count > 0)
            {
                var keys = valid.Where(saved.Contains).ToList();
                if (keys.Count > 0) return keys;
            }
            return DefaultDupKeys();
        }

        void SaveDupKeys(List<string> keys)
        {
            var rules = new Dictionary<string, object>(StringComparer.Ordinal);
            object existing;
            if (App.Settings.TryGetValue("dup_rules", out existing) && existing is Dictionary<string, object>)
                foreach (var kv in (Dictionary<string, object>)existing) rules[kv.Key] = kv.Value;
            if (keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(DefaultDupKeys().OrderBy(k => k, StringComparer.Ordinal)))
                rules.Remove(Key);
            else
                rules[Key] = keys.Cast<object>().ToList();
            App.Settings["dup_rules"] = rules;
            SaveSettings(App.Settings);
        }

        List<string> RuleLabels(IEnumerable<string> keys)
        {
            var labels = DupRules.ToDictionary(r => r.Key, r => r.Label);
            return keys.Select(k => labels.ContainsKey(k) ? labels[k] : k).ToList();
        }

        /// <summary>Drop the rules menu under the button; rebuilt each time so it shows what is saved.</summary>
        void OnDupRules(object sender)
        {
            var menu = new ContextMenu();
            _ruleItems = new List<MenuItem>();
            var active = new HashSet<string>(ActiveDupKeys());
            menu.Items.Add(new MenuItem { Header = "Count as duplicates when these match:", IsEnabled = false });
            foreach (SmDupRule rule in DupRules)
            {
                var item = new MenuItem
                {
                    Header = rule.Label,
                    Tag = rule.Key,
                    IsCheckable = true,
                    IsChecked = active.Contains(rule.Key),
                    StaysOpenOnClick = true,
                };
                item.Click += (s, e) => Safe("on_rule_clicked", () => OnRuleClicked((MenuItem)s));
                menu.Items.Add(item);
                _ruleItems.Add(item);
            }
            menu.Items.Add(new Separator());
            var all = new MenuItem { Header = "Tick all" };
            all.Click += (s, e) => Safe("on_rules_all", () =>
            {
                foreach (MenuItem i in _ruleItems) i.IsChecked = true;
                ApplyDupRules(TickedRuleKeys());
            });
            menu.Items.Add(all);
            var reset = new MenuItem { Header = "Reset to defaults" };
            reset.Click += (s, e) => Safe("on_rules_default", () =>
            {
                var defaults = new HashSet<string>(DefaultDupKeys());
                foreach (MenuItem i in _ruleItems) i.IsChecked = defaults.Contains(S(i.Tag));
                ApplyDupRules(DefaultDupKeys());
            });
            menu.Items.Add(reset);
            string note = DupRulesNote();
            if (note.Length > 0) menu.Items.Add(new MenuItem { Header = note, IsEnabled = false });
            menu.PlacementTarget = sender as UIElement;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        protected virtual string DupRulesNote()
        {
            return "";
        }

        List<string> TickedRuleKeys()
        {
            return _ruleItems.Where(i => i.IsChecked).Select(i => S(i.Tag)).ToList();
        }

        void OnRuleClicked(MenuItem sender)
        {
            var keys = TickedRuleKeys();
            if (keys.Count == 0)
            {
                sender.IsChecked = true;
                Log("At least one setting has to match, or every " + Thing + " would be a duplicate of every other.");
                return;
            }
            ApplyDupRules(keys);
        }

        /// <summary>Save the rules and regroup from what is already in memory - no model read.</summary>
        void ApplyDupRules(List<string> keys)
        {
            SaveDupKeys(keys);
            Groups = AssignGroups(Rows);
            RefreshTable();
            int dup = Groups.Sum(g => g.Count);
            Log("Duplicates now match on: " + string.Join(", ", RuleLabels(ActiveDupKeys())) + ". " + dup + " duplicate(s) in " + Groups.Count + " group(s).");
            try { App.Find<TextBlock>("FooterLeft").Text = SummaryText(); } catch (Exception) { }
        }

        /// <summary>One colour per value of GroupColumn, and a second colour per family so both readings show at once.</summary>
        List<DupGroupView> GroupByColumn(List<SmRow> rows)
        {
            var buckets = new Dictionary<string, List<SmRow>>(StringComparer.Ordinal);
            foreach (SmRow row in rows)
            {
                string k = row.Value(GroupColumn);
                if (k.Length == 0) k = "(none)";
                row.GroupKey = k;
                if (!buckets.ContainsKey(k)) buckets[k] = new List<SmRow>();
                buckets[k].Add(row);
            }
            Registry.Resolve(buckets.Keys.Select(k => "CAT||" + k).OrderBy(x => x, StringComparer.Ordinal).ToList());
            var families = new HashSet<string>(rows.Select(r => r.Value("FamilyName"))).OrderBy(x => x, StringComparer.Ordinal);
            FamilyRegistry.Resolve(families.Where(f => f.Length > 0).Select(f => "FAM||" + f).ToList());

            var groups = new List<DupGroupView>();
            foreach (string k in buckets.Keys.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal))
            {
                var members = buckets[k];
                var lc = Registry.Get("CAT||" + k);
                foreach (SmRow m in members)
                {
                    m.Group = lc.Item1;
                    string fcolour = FamilyRegistry.Get("FAM||" + m.Value("FamilyName")).Item2;
                    m.Chip = fcolour.Length > 0 ? fcolour : lc.Item2;
                    m.RowColour = lc.Item2;
                }
                groups.Add(new DupGroupView
                {
                    Label = lc.Item1,
                    Colour = lc.Item2,
                    Signature = k,
                    Key = k,
                    Count = members.Count,
                    Members = members.Select(m => m.Id).ToList(),
                    Names = members.Select(m => m.Name).ToList(),
                });
            }
            return groups;
        }

        public void Populate(List<SmRow> rows)
        {
            var previous = Rows.Where(r => r.Usage != null).GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
            foreach (SmRow row in rows)
            {
                SmRow old;
                if (previous.TryGetValue(row.Id, out old) && row.Usage == null)
                {
                    row.Usage = old.Usage;
                    row.UsageNames = old.UsageNames;
                    row.Analysed = true;
                    row.Values["Uses"] = UsesText(old.Usage.Value);
                    row.Values["Status"] = AnalysedStatus(old.Usage.Value);
                    row.Status = (string)row.Values["Status"];
                }
            }
            Rows = rows;
            _rowIndex = new Dictionary<long, SmRow>();
            foreach (SmRow row in rows) _rowIndex[row.Id] = row;
            foreach (SmRow row in rows) row.DupEligible = row.Signature != null;
            var before = new HashSet<string>(Registry.Assigned.Keys);
            Groups = AssignGroups(rows);
            int resolved = before.Count(k => !Registry.Assigned.ContainsKey(k));
            if (resolved > 0 && AllowDuplicates)
                Log(resolved + " duplicate group(s) resolved - their colour has been released and the remaining groups keep theirs.");
            var live = new HashSet<long>(rows.Select(r => r.Id));
            foreach (long rid in Pending.Keys.ToList())
                if (!live.Contains(rid)) Pending.Remove(rid);
            RefreshTable();
        }

        /// <summary>How a carried-over analysis count reads in the Uses column.</summary>
        protected virtual string UsesText(int count)
        {
            return count.ToString(Inv);
        }

        protected virtual string AnalysedStatus(int count)
        {
            return count == 0 ? "Unused" : "OK";
        }

        public string SummaryText()
        {
            int dup = Groups.Sum(g => g.Count);
            var analysed = Rows.Where(r => r.Usage != null).ToList();
            int unused = analysed.Count(r => r.Usage == 0);
            string text = Rows.Count + " " + Thing + "s  |  " + dup + " duplicate(s) in " + Groups.Count + " group(s)";
            if (NeedsAnalysis && analysed.Count < Rows.Count) text += "  |  " + analysed.Count + " analysed, " + unused + " unused";
            else text += "  |  " + unused + " unused";
            return text;
        }

        protected static SmCol C(string header, string name, double width, bool edit = false, double xl = 0, bool wrap = false,
                                 bool isInt = false, bool choices = false)
        {
            return new SmCol(header, name, width) { Edit = edit, XlWidth = xl, Wrap = wrap, Type = isInt ? "int" : null, Choices = choices };
        }

        protected static Tuple<string, string> N(string label, string text)
        {
            return Tuple.Create(label, text);
        }

        protected static SmDupRule R(string key, string label, bool ticked = true)
        {
            return new SmDupRule(key, label, ticked);
        }
    }
}
