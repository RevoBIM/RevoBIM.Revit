using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.MepSystemManager;

using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;
using CheckBox = System.Windows.Controls.CheckBox;

namespace RevoBIM.UI.MepSystemManager
{
    public sealed partial class MsmWindow
    {
        private string Theme
        {
            get { return Settings.Get("theme"); }
        }

        private static string LastLine(string text)
        {
            var lines = (text ?? "").Trim().Replace("\r\n", "\n").Split('\n');
            return lines.Length > 0 ? lines[0] : "";
        }

        private static List<string> Section(MsmJob d, string key, string title, int limit = 30)
        {
            var output = new List<string>();
            List<string> items = d.Has(key) ? d.L(key) : new List<string>();
            if (items.Count == 0) return output;
            output.Add(title + " (" + items.Count + "):");
            output.AddRange(items.Take(limit).Select(i => "   " + i));
            output.Add("");
            return output;
        }

        // ---------------- the Workset Assigner

        private void StageWorkset()
        {
            List<MsmRow> rows = SelectedRows();
            int index = F<ComboBox>("CmbWorkset").SelectedIndex;
            if (rows.Count == 0 || index < 0)
            {
                SetStatus("Select systems and a workset first.", true);
                return;
            }
            List<KeyValuePair<string, int>> choices = wsChoices.Count > 0 ? wsChoices : Snapshot.Worksets;
            if (index >= choices.Count)
            {
                SetStatus("Pick the workset again.", true);
                return;
            }
            string name = choices[index].Key;
            int number = choices[index].Value;
            TabState ws = tabs["ws"];
            List<string> keys = rows.Select(r => r.Key).ToList();
            ws.Pending = MsmCore.StageWorksets(ws.Pending, keys, number);
            BuildSections();
            foreach (MsmSection section in Sections) section.ClearSelection();
            OnSelectionChanged();
            int total = ws.Pending.Count;
            SetStatus(rows.Count + " system" + (rows.Count == 1 ? "" : "s") + " staged for " + name + " - shown orange. Nothing is written until you press Apply (" +
                      total + ") at the bottom right.");
            Dbg("worksets", "staged", "", rows.Count + " systems -> " + name + " (" + number + "); " + total + " staged in all: " + string.Join(", ", keys.Take(30)));
        }

        private void UnstageWorkset()
        {
            TabState ws = tabs["ws"];
            var pending = new Dictionary<string, int>(ws.Pending);
            foreach (MsmRow row in SelectedRows()) pending.Remove(row.Key);
            ws.Pending = pending;
            BuildSections();
        }

        private void ClearStaged()
        {
            tabs["ws"].Pending = new Dictionary<string, int>();
            BuildSections();
            SetStatus("Nothing staged.");
        }

        private void ApplyWorksets()
        {
            Dictionary<string, int> pending = tabs["ws"].Pending;
            Dbg("worksets", "apply pressed", "", pending.Count + " staged");
            if (pending.Count == 0)
            {
                SetStatus("Nothing staged to apply - select systems, pick a workset and Assign to selected first.", true);
                Dbg("worksets", "apply stopped", "", "nothing staged");
                return;
            }
            if (!SameDocument())
            {
                Dbg("worksets", "apply stopped", "", "a different model is active");
                return;
            }
            Dictionary<int, string> names = WorksetNames();
            List<MsmRow> rows = MsmCore.StagedRows(Snapshot.Systems, pending, names);
            int total;
            string text = MsmCore.WorksetPlanText(rows, pending, names, out total);
            string body = "Move " + total + " element" + (total == 1 ? "" : "s") + " to new worksets:\n\n" + text + "\n\nOnly pipework is moved - pipes, ducts, trays, " +
                          "conduits, their fittings and accessories. Revit's undo takes it all back in one step.";
            if (!MsmUi.Message(Win, "Apply worksets", body, "Apply", "Cancel", Theme))
            {
                SetStatus("Nothing written - the staged worksets are still there.");
                Dbg("worksets", "apply stopped", "", "cancelled at the confirm");
                return;
            }
            var assignments = rows.Select(r => Tuple.Create(r.Group + " - " + r.System, r.Ids, pending[r.Key])).ToList();
            var present = new HashSet<string>(rows.Select(r => r.Key));
            var missing = pending.Keys.Where(k => !present.Contains(k)).ToList();
            Dbg("worksets", "apply sent", "", assignments.Count + " systems, " + total + " elements" +
                                             (missing.Count > 0 ? "; staged but no longer in the model: " + string.Join(", ", missing) : ""));
            SetBusy(true, "Moving " + total + " elements...");
            string sent = Run(MsmOps.WorksetJob(assignments), WorksetsDone);
            Dbg("worksets", "request", "", "Revit said " + sent);
        }

        private void WorksetsDone(MsmJob result)
        {
            SetBusy(false);
            DbgResult("worksets", result);
            if (!string.IsNullOrEmpty(result.Error))
            {
                MsmUi.Log("worksets failed:\n" + result.Error);
                SetStatus("Apply failed - nothing was written. Details in the log.", true);
                ShowResults("Apply worksets", result.Error, true);
                return;
            }
            tabs["ws"].Pending = new Dictionary<string, int>();
            int systems = result.N("systems"), changed = result.N("changed");
            string summary = result.N("systems_done") + " of " + systems + " system" + (systems == 1 ? "" : "s") + " done - " + changed + " element" +
                             (changed == 1 ? "" : "s") + " moved, " + result.N("already") + " already on the right workset.";
            bool needsLook = result.Truthy("failed") || result.Truthy("locked") || result.Truthy("not_taken");
            Reload();
            SetStatus(summary + (needsLook ? " Some need a look." : ""), needsLook);
            var lines = new List<string> { summary, "" };
            lines.AddRange(Section(result, "locked", "Held by somebody else - skipped"));
            lines.AddRange(Section(result, "failed", "Revit would not move"));
            lines.AddRange(Section(result, "not_taken", "Not every element moved"));
            ShowResults("Apply worksets", string.Join("\n", lines), needsLook);
        }

        // ---------------- containment: change service type

        private void ChangeService()
        {
            if (domain != "cont") return;
            List<MsmRow> rows = SelectedRows();
            List<long> ids = MsmCore.SelectedIds(rows);
            if (ids.Count == 0)
            {
                SetStatus("Select one or more rows first.", true);
                return;
            }
            if (!SameDocument()) return;
            List<MsmRecord> records = Snapshot.Records;
            var kinds = records.ToDictionary(r => r.Id, r => r.Kind);
            string groupBy = Settings.Get("group_by"), systemFrom = Settings.Get("system_from");
            var counts = new Dictionary<string, int[]>();
            foreach (string[] scope in MsmCore.ServiceScopes)
            {
                List<long> reachIds = MsmCore.ServiceScopeIds(records, ids, scope[0], groupBy, systemFrom);
                counts[scope[0]] = new[] { reachIds.Count(i => Kind(kinds, i) == "tray"), reachIds.Count(i => Kind(kinds, i) == "conduit") };
            }
            var servicesNow = rows.Select(r => r.Group).Distinct().OrderBy(n => new NatKey(n)).ToList();
            var every = Sections.Select(s => s.Name).Where(n => n != MsmCore.Unassigned).Distinct().OrderBy(n => new NatKey(n)).ToList();
            string parameter = groupBy == "param" ? Settings.Get("group_param") : "Service Type";
            MsmServiceDialog.Answer answer = new MsmServiceDialog(Win, Settings, servicesNow, every, counts, parameter).Show();
            if (answer == null)
            {
                SetStatus("Nothing changed.");
                return;
            }
            List<long> reach = MsmCore.ServiceScopeIds(records, ids, answer.Scope, groupBy, systemFrom);
            int trays = counts[answer.Scope][0], conduits = counts[answer.Scope][1];
            string body = "Change the service type of " + trays + " tray" + (trays == 1 ? "" : "s") + " and " + conduits + " conduit" + (conduits == 1 ? "" : "s") +
                          " to:  " + answer.Value + "\n\nFrom: " + string.Join(", ", servicesNow) + "\nFittings on those runs: " + (answer.Fittings ? "yes" : "no") +
                          "\nWrites: " + parameter;
            if (!MsmUi.Message(Win, "Change service type", body, "Change", "Cancel", Theme))
            {
                SetStatus("Nothing changed.");
                return;
            }
            Dbg("service", "asked", "", string.Join(", ", servicesNow) + " -> " + answer.Value + ", scope " + answer.Scope + ", " + reach.Count + " elements, fittings " +
                                        answer.Fittings);
            SetBusy(true, "Changing the service type of " + reach.Count + " " + NounFor(reach.Count) + "...");
            string value = answer.Value;
            Run(MsmOps.ServiceJob(reach, value, answer.Fittings, Settings.Resolved()), r => ServiceDone(r, value));
        }

        private static string Kind(Dictionary<long, string> kinds, long id)
        {
            string kind;
            return kinds.TryGetValue(id, out kind) ? kind : "";
        }

        private void ServiceDone(MsmJob result, string value)
        {
            SetBusy(false);
            DbgResult("service", result);
            if (!string.IsNullOrEmpty(result.Error))
            {
                SetStatus(LastLine(result.Error), true);
                ShowResults("Change service type", result.Error, true);
                return;
            }
            int changed = result.N("changed"), fittings = result.N("fittings");
            string summary = changed + " element" + (changed == 1 ? "" : "s") + " now on " + value + (fittings > 0 ? " (including " + fittings + " fittings)" : "") + ".";
            bool needsLook = result.Truthy("failed") || result.Truthy("locked") || result.Truthy("not_taken");
            Reload();
            SetStatus(summary + (needsLook ? " Some need a look." : ""), needsLook);
            if (!needsLook) return;
            var lines = new List<string> { summary, "" };
            lines.AddRange(Section(result, "locked", "Held by somebody else - skipped"));
            lines.AddRange(Section(result, "failed", "Could not be set"));
            lines.AddRange(Section(result, "not_taken", "Did not take"));
            ShowResults("Change service type", string.Join("\n", lines), true);
        }

        // ---------------- Re-apply Type

        private void ReapplyType()
        {
            if (domain != "pipe" && domain != "duct") return;
            List<MsmRow> rows = SelectedRows();
            List<long> ids = MsmCore.SelectedIds(rows);
            if (ids.Count == 0)
            {
                SetStatus("Select one or more systems first.", true);
                return;
            }
            if (!SameDocument()) return;
            var systems = rows.Select(r => r.System ?? "").Distinct().OrderBy(n => new NatKey(n)).ToList();
            var types = rows.Select(r => r.Ptype ?? "").Distinct().OrderBy(n => new NatKey(n)).ToList();
            List<string> retain = MsmCore.SplitList(Settings.Get("retain", ""));
            string body = "Re-apply the " + Info.TypeWord.ToLowerInvariant() + " of " + ids.Count + " " + NounFor(ids.Count) + " on " + systems.Count + " system" +
                          (systems.Count == 1 ? "" : "s") + ":\n   " + string.Join(", ", systems.Take(12)) + (systems.Count > 12 ? " ..." : "") + "\n\nTypes: " +
                          string.Join(", ", types.Take(6)) + (types.Count > 6 ? " ..." : "") + "\n\nEvery fitting on them is put back to what its type's routing " +
                          "preferences call for, as Revit's Reapply Type does. A fitting between a selected " + Info.Single + " and one left alone, or between two " +
                          "types, is not touched. Parameters kept: " + (retain.Count > 0 ? string.Join(", ", retain) : "none ticked") + ".";
            if (!MsmUi.Message(Win, "Re-apply Type", body, "Re-apply", "Cancel", Theme))
            {
                SetStatus("Nothing changed.");
                return;
            }
            Dbg("reapply", "asked", "", ids.Count + " " + NounFor(ids.Count) + " on " + systems.Count + " systems");
            SetBusy(true, "Re-applying the type to " + ids.Count + " " + NounFor(ids.Count) + "...");
            string status = Run(MsmOps.ReapplyJob(ids, Settings.Resolved()), ReapplyDone);
            Dbg("reapply", "request", "", "Revit said " + status);
        }

        private void ReapplyDone(MsmJob result)
        {
            SetBusy(false);
            DbgResult("reapply", result);
            if (!string.IsNullOrEmpty(result.Error))
            {
                SetStatus(LastLine(result.Error), true);
                ShowResults("Re-apply Type", result.Error, true);
                return;
            }
            int swapped = result.N("fittings_swapped"), restored = result.N("values_restored");
            string summary = swapped + " fitting" + (swapped == 1 ? "" : "s") + " put back to the routing preferences, " + result.N("fittings_already") + " already right.";
            if (restored > 0) summary += " " + restored + " retained value" + (restored == 1 ? "" : "s") + " written back.";
            bool needsLook = result.Truthy("fitting_failed") || result.Truthy("locked") || result.Truthy("not_restored");
            Reload();
            SetStatus(summary + (needsLook ? " Some need a look." : ""), needsLook);
            var lines = new List<string> { summary, "" };
            int left = result.N("not_selected") + result.N("mixed_types");
            if (left > 0)
            {
                lines.Add(left + " fitting" + (left == 1 ? "" : "s") + " left alone - joining a selected " + Info.Single + " to one not selected, or joining two types.");
                lines.Add("");
            }
            lines.AddRange(Section(result, "locked", "Held by somebody else - skipped"));
            lines.AddRange(Section(result, "fitting_failed", "Could not be re-applied"));
            lines.AddRange(Section(result, "not_restored", "Retained values that did not go back"));
            ShowResults("Re-apply Type", string.Join("\n", lines), needsLook);
        }

        // ---------------- Pick System

        private void PickSystem()
        {
            Dbg("pick", "pressed", "", "tab " + domain);
            SetBusy(true, "Pick a pipe, duct, cable tray or conduit in Revit - Esc to cancel.", false);
            bool lookup = MsmCore.ToBool(Settings.Get("lookup_linked"));
            string status = Run(MsmOps.PickJob(lookup), PickDone);
            Dbg("pick", "request", "", "Revit said " + status);
        }

        private void PickDone(MsmJob result)
        {
            SetBusy(false);
            DbgResult("pick", result);
            if (result.B("cancelled"))
            {
                SetStatus("Pick cancelled.");
                return;
            }
            if (result.B("linked_refused"))
            {
                SetStatus("That is in a linked model - Pick System only takes this model's elements. (Settings: Look up linked elements.)", true);
                return;
            }
            var linked = result["linked"] as Dictionary<string, string>;
            if (linked != null)
            {
                Func<string, string> g = k =>
                {
                    string v;
                    return linked.TryGetValue(k, out v) ? v : "";
                };
                SetStatus("Linked model " + g("link") + ": " + g("category") + " " + g("id") + " - " + (g("system").Length > 0 ? g("system") : "no system") +
                          (g("type").Length > 0 ? ", " + g("type") : "") + (g("size").Length > 0 ? ", " + g("size") : "") +
                          ". Linked elements are read-only and not in the lists.");
                return;
            }
            if (!string.IsNullOrEmpty(result.Error))
            {
                SetStatus("Pick failed - " + LastLine(result.Error), true);
                return;
            }
            long picked = result["id"] is long ? (long)result["id"] : 0;
            List<long> near = result["near"] as List<long> ?? new List<long> { picked };
            string pickedDomain = result.S("domain");
            string category = result.S("category");
            string what = (category.Length > 0 ? category : "Element") + " " + picked;
            if (pickedDomain.Length == 0)
            {
                SetStatus(what + " is not on a pipe, duct or containment system.", true);
                return;
            }
            if (domain != "ws" && pickedDomain != domain) SwitchTab(pickedDomain);
            else if (Tab.ReadFrom != DocKey()) Reload();
            HashSet<long> ids = domain == "ws"
                ? new HashSet<long>(near)
                : new HashSet<long>(MsmCore.PickedSystemIds(Snapshot.Records, near, Settings.Get("group_by")));
            if (ids.Count == 0)
            {
                string scope = Settings.Get("scope") == "view" ? " The tab is set to the active view only - set Scope to Project." : "";
                SetStatus(what + " is not in this tab's list." + scope, true);
                return;
            }
            bool found = SelectSystem(ids);
            bool pageCleared = false;
            if (!found && ClearPageFilters())
            {
                pageCleared = true;
                found = SelectSystem(ids);
            }
            if (!found)
            {
                SetStatus(what + " is not in this tab's list.", true);
                return;
            }
            List<MsmRow> rows = Sections.SelectMany(s => s.SelectedRows()).ToList();
            MsmRow head = rows[0];
            string text = "Picked " + what + " - " + head.Group + " › " + head.System;
            if (rows.Count > 1) text += " (" + rows.Count + " rows)";
            var extra = new List<string>();
            if (pageCleared) extra.Add("the page filter that hid it is off");
            if (keptNote.Contains("Filters widened")) extra.Add("column filters widened");
            if (keptNote.Contains("Search cleared")) extra.Add("search cleared");
            if (keptNote.Contains("Issues only switched off")) extra.Add("Issues only is off");
            if (extra.Count > 0) text += " - " + string.Join(", ", extra);
            SetStatus(text + ".");
        }

        private bool SelectSystem(HashSet<long> ids)
        {
            foreach (MsmSection section in Sections) section.ClearSelection();
            var state = new ViewState { Doc = Tab.ReadFrom, Layout = MsmCore.LayoutSignature(Settings), Ids = new HashSet<long>(ids) };
            foreach (MsmSection section in Sections) state.Sections[section.Name] = section.GetState();
            RestoreViewState(state);
            OnSelectionChanged();
            var chosen = Sections.Where(s => s.SelectedRows().Count > 0).ToList();
            if (chosen.Count > 0)
            {
                MsmSection first = chosen[0];
                MsmUi.Later(Win, () => ScrollToSelection(first));
            }
            return chosen.Count > 0;
        }

        private static void ScrollToSelection(MsmSection section)
        {
            try
            {
                var items = section.Grid.SelectedItems.Cast<object>().ToList();
                FrameworkElement container = null;
                if (items.Count > 0)
                {
                    section.Grid.ScrollIntoView(items[0]);
                    container = section.Grid.ItemContainerGenerator.ContainerFromItem(items[0]) as FrameworkElement;
                }
                (container ?? (FrameworkElement)section.Expander).BringIntoView();
            }
            catch (Exception)
            {
            }
        }

        private bool ClearPageFilters()
        {
            bool changed = false;
            if (domain == "cont" && MsmCore.ToBool(Settings.Get("multi_type_only")))
            {
                Settings["multi_type_only"] = "0";
                changed = true;
            }
            if (domain == "ws" && MsmCore.ToBool(Settings.Get("ws_mixed_only")))
            {
                Settings["ws_mixed_only"] = "0";
                changed = true;
            }
            if (!changed) return false;
            Save();
            SyncToolbar();
            BuildSections();
            return true;
        }

        // ---------------- settings, checks, export

        private void OpenSettings()
        {
            if (Snapshot == null) return;
            var dialog = new MsmSettingsDialog(Win, Settings, Snapshot.ParamNames, Snapshot.AllParamNames);
            if (dialog.Show())
            {
                MsmSettings before = Settings.Resolved();
                baseSettings = MsmCore.LoadSettings();
                MsmUi.Apply(Win, Theme);
                PaintThemeLabel();
                SyncToolbar();
                bool reread = new[] { "group_by", "group_param", "system_from", "scope" }.Any(k => before.Get(k) != Settings.Get(k));
                if (reread) Reload();
                else BuildSections();
                SetStatus("Settings saved.");
            }
            else
            {
                MsmUi.Apply(Win, Theme);
            }
        }

        private void OpenChecks()
        {
            if (Snapshot == null) return;
            var dialog = new MsmStandardsDialog(Win, Settings, Sections.Select(s => s.Name).ToList(), Snapshot.Types.Select(t => t.Key).ToList());
            if (!dialog.Show()) return;
            baseSettings = MsmCore.LoadSettings();
            BuildSections();
            if (!ChecksOnNow()) SetStatus("Checks saved. They are switched off in the toolbar, so nothing is flagged until they go back on.");
            else SetStatus("Checks saved - " + NeedsALook(FlaggedRows()) + ".");
        }

        private void Export()
        {
            var groups = Sections.Where(s => s.VisibleRows.Count > 0).Select(s => new KeyValuePair<string, List<MsmRow>>(s.Name, s.VisibleRows.ToList())).ToList();
            if (groups.Count == 0)
            {
                SetStatus("Nothing shown to export.", true);
                return;
            }
            bool filtered = Sections.Any(s => s.VisibleRows.Count != s.Rows.Count);
            string project = "";
            try
            {
                project = uiapp.ActiveUIDocument.Document.Title;
            }
            catch (Exception)
            {
            }
            string path = MsmUi.AskSavePath(Win, MsmCore.ExportFilename(project, Info.Export), Settings.Get("export_dir"));
            if (string.IsNullOrEmpty(path)) return;
            var parts = MsmXlsx.BuildParts(MsmXlsx.SystemSheets(groups, ChecksOnNow(), domain));
            try
            {
                MsmXlsx.Write(path, parts);
            }
            catch (Exception error)
            {
                MsmUi.Log("export failed:\n" + error);
                MsmUi.Message(Win, MsmCore.ToolName, "The workbook could not be written.\n\n" + error.Message + "\n\nIf it is open in Excel, close it there and export again.",
                              null, null, Theme);
                return;
            }
            Settings["export_dir"] = Path.GetDirectoryName(path);
            Save();
            int rows = groups.Sum(g => g.Value.Count);
            SetStatus("Exported " + rows + " row" + (rows == 1 ? "" : "s") + " from " + groups.Count + " service" + (groups.Count == 1 ? "" : "s") +
                      (filtered ? " - as filtered" : "") + ".");
            Dbg("export", "written", "", path + " | " + rows + " rows, " + groups.Count + " services, checks " + ChecksOnNow());
            if (MsmUi.Message(Win, MsmCore.ToolName, "Exported to\n" + path, "Open folder", "Close", Theme)) MsmUi.ShowInFolder(path);
        }

        // ---------------- isolate

        public void Isolate()
        {
            if (domain == "ws") return;
            List<long> ids = MsmCore.SelectedIds(SelectedRows());
            Dbg("isolate", "pressed", "", ids.Count + " elements selected, busy " + busy);
            if (busy)
            {
                SetStatus("Still waiting for Revit - " + busyWhat, true);
                return;
            }
            if (ids.Count == 0)
            {
                SetStatus("Select one or more rows first.", true);
                return;
            }
            if (!SameDocument())
            {
                Dbg("isolate", "stopped", "", "a different model is active");
                return;
            }
            SetBusy(true, "Isolating " + ids.Count + " " + NounFor(ids.Count) + "...");
            string status = Run(MsmOps.IsolateJob(ids, ChosenViewId(), Settings.Resolved()), IsolateDone);
            Dbg("isolate", "request", "", "Revit said " + status);
        }

        private void IsolateDone(MsmJob result)
        {
            SetBusy(false);
            DbgResult("isolate", result);
            ForgetHighlight(result);
            RememberIsolatedView(result["view_id"]);
            if (!string.IsNullOrEmpty(result.Error))
            {
                MsmUi.Log("isolate failed:\n" + result.Error);
                SetStatus("Isolate failed - " + LastLine(result.Error), true);
                ShowResults("Isolate", result.Error, true);
                return;
            }
            string text = "Isolated " + result.N("count") + " elements in " + result.S("view_name") + ".";
            var reset = result["reset_views"] as List<string> ?? new List<string>();
            if (reset.Count > 1) text += " Reset " + string.Join(" and ", reset) + " first.";
            else if (result.B("was_isolated")) text += " The earlier isolate was reset first.";
            var left = result["leftovers"] as List<long> ?? new List<long>();
            if (left.Count > 0)
                text += " " + left.Count + " element" + (left.Count == 1 ? "" : "s") + " from an earlier isolate still show - use Reset Temporary Hide/Isolate in the view.";
            else if (result.N("retried") > 0) text += " Something from an earlier isolate still showed, so it was reset and isolated again.";
            if (result.B("made_view"))
            {
                text += " The view did not exist, so it was made.";
                ReloadViewsOnly();
            }
            if (result.B("switch_failed")) text += " Open the view to see it - Revit would not switch to it.";
            if (result.B("section_box")) text += " Section box fitted round them.";
            if (result.B("section_box_failed")) text += " The section box could not be set.";
            if (result.B("box_hidden")) text += " The section box element could not be found, so the isolate hides it.";
            if (result.S("dropped_text").Length > 0) Log("isolate left out (not on the picked systems): " + result.S("dropped_text"));
            SetStatus(text, result.B("switch_failed") || left.Count > 0);
            Log(text);
        }

        private void ReloadViewsOnly()
        {
            try
            {
                Snapshot.Views3d = MsmModel.ReadViews(uiapp.ActiveUIDocument.Document);
                FillViews();
            }
            catch (Exception)
            {
            }
        }

        private void ResetIsolate()
        {
            if (!SameDocument()) return;
            SetBusy(true, "Resetting the isolate...");
            long previous;
            long.TryParse(Settings.Get("isolated_view", "0"), out previous);
            Run(MsmOps.ResetJob(ChosenViewId(), Settings.Get("highlighted", ""), previous), ResetDone);
        }

        private void ResetDone(MsmJob result)
        {
            SetBusy(false);
            DbgResult("reset", result);
            ForgetHighlight(result);
            if (result.B("ok")) RememberIsolatedView(null);
            if (!string.IsNullOrEmpty(result.Error))
            {
                SetStatus(LastLine(result.Error), true);
                return;
            }
            SetStatus("Temporary isolate taken off " + result.S("view_name") + ".");
        }

        private void RememberIsolatedView(object viewId)
        {
            string value = viewId is long && (long)viewId != 0 ? ((long)viewId).ToString(CultureInfo.InvariantCulture) : "";
            if (Settings.Get("isolated_view") == value) return;
            Settings["isolated_view"] = value;
            Save();
        }

        private void ForgetHighlight(MsmJob result)
        {
            if (!result.Has("highlight_cleared")) return;
            Settings["highlighted"] = "";
            Save();
        }

        // ---------------- change type

        private void ChangeType()
        {
            List<MsmRow> rows = SelectedRows();
            List<long> ids = MsmCore.SelectedIds(rows);
            int index = F<ComboBox>("CmbPipeType").SelectedIndex;
            if (ids.Count == 0 || index < 0)
            {
                SetStatus("Select rows and a " + Info.TypeWord.ToLowerInvariant() + " first.", true);
                return;
            }
            if (!SameDocument()) return;
            List<KeyValuePair<string, long>> choices = typeChoices.Count > 0 ? typeChoices : Snapshot.Types;
            if (index >= choices.Count)
            {
                SetStatus("Pick the type again.", true);
                return;
            }
            string typeName = choices[index].Key;
            long typeId = choices[index].Value;
            string title = "Change " + Info.TypeWord;
            if (domain == "pipe")
            {
                ChangePipeType(rows, ids, typeName, typeId, title);
                return;
            }
            var systems = rows.Select(r => r.System).Distinct().OrderBy(n => new NatKey(n)).ToList();
            var fromTypes = rows.Select(r => r.Ptype).Distinct().OrderBy(n => new NatKey(n)).ToList();
            bool swap = MsmCore.ToBool(Settings.Get("swap_fittings"));
            int fittings = 0;
            if (swap)
            {
                try
                {
                    fittings = MsmOps.FittingCountEstimate(uiapp.ActiveUIDocument.Document, ids);
                }
                catch (Exception)
                {
                    fittings = 0;
                }
            }
            string body = MsmCore.ChangeSummary(ids.Count, systems, fromTypes, typeName, MsmCore.SplitList(Settings.Get("retain")),
                                                MsmCore.ToBool(Settings.Get("keep_size")), swap, fittings, domain);
            body += "\n\nWhat is retained is set in Settings. Revit's undo takes it all back in one step.";
            if (domain == "cont")
                body += "\n\nA cable tray type only goes onto cable trays and a conduit type onto conduits - anything else selected is skipped and listed.";
            if (!MsmUi.Message(Win, title, body, "Change", "Cancel", Theme))
            {
                SetStatus("Nothing changed.");
                return;
            }
            SetBusy(true, "Changing " + ids.Count + " " + NounFor(ids.Count) + " to " + typeName + "...");
            Log("change type: " + ids.Count + " " + NounFor(ids.Count) + " -> " + typeName);
            Dbg("change type", "asked", "", ids.Count + " " + NounFor(ids.Count) + " -> " + typeName + " (" + typeId + "), fittings mode " + Settings.Get("fitting_mode") +
                                            ", retain " + Settings.Get("retain"));
            Run(MsmOps.ChangeTypeJob(ids, typeId, Settings.Resolved(), null), r => ChangeDone(r, typeName, title));
        }

        private void ChangePipeType(List<MsmRow> rows, List<long> ids, string typeName, long typeId, string title)
        {
            var wanted = new HashSet<long>(ids);
            List<MsmCore.SizeRow> sizeRows = MsmCore.SizeRows(Snapshot.Records.Where(r => wanted.Contains(r.Id)));
            List<double> available;
            try
            {
                available = MsmModel.TypeSizes(uiapp.ActiveUIDocument.Document, typeId);
            }
            catch (Exception)
            {
                available = new List<double>();
            }
            var systems = rows.Select(r => r.System ?? "").Distinct().OrderBy(n => new NatKey(n)).ToList();
            Dictionary<string, double?> answer = new MsmTypeChangeDialog(Win, Settings, sizeRows, typeName, available, systems).Show();
            if (answer == null)
            {
                SetStatus("Nothing changed.");
                return;
            }
            Dictionary<long, double> sizeMap = MsmCore.SizeMapFrom(sizeRows, answer);
            foreach (string line in MsmCore.MappingSummary(sizeRows, answer, typeName)) Dbg("change type", "mapping", "", line);
            SetBusy(true, "Changing " + ids.Count + " pipes to " + typeName + "...");
            string status = Run(MsmOps.ChangeTypeJob(ids, typeId, Settings.Resolved(), sizeMap), r => ChangeDone(r, typeName, title));
            Dbg("change type", "request", "", "Revit said " + status);
        }

        private string WriteChangeLog(string title, MsmJob d)
        {
            string path = Path.Combine(MsmCore.SettingsDir(), "mep_system_manager_change_log.txt");
            List<string> ok = d.L("log_ok"), err = d.L("log_err");
            var lines = new List<string> { title + " - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), "", "Changed (" + ok.Count + "):" };
            lines.AddRange(ok.Select(l => "   " + l));
            lines.Add("");
            lines.Add("Errors (" + err.Count + "):");
            lines.AddRange(err.Select(l => "   " + l));
            try
            {
                File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void ShowChangeLog(string title, MsmJob d)
        {
            List<string> ok = d.L("log_ok"), err = d.L("log_err");
            string path = WriteChangeLog(title, d);
            var lines = new List<string> { ok.Count + " changed, " + err.Count + " error" + (err.Count == 1 ? "" : "s") + "." };
            if (d.Truthy("groups_reclosed")) lines.Add("Groups opened, changed and closed again: " + string.Join(", ", d.L("groups_reclosed")));
            lines.Add("");
            lines.Add("Errors (" + err.Count + "):");
            lines.AddRange(err.Count > 0 ? err.Take(40).Select(l => "   " + l) : new[] { "   none" });
            if (err.Count > 40) lines.Add("   ...and " + (err.Count - 40) + " more");
            lines.Add("");
            lines.Add("Changed (" + ok.Count + "):");
            lines.AddRange(ok.Count > 0 ? ok.Take(40).Select(l => "   " + l) : new[] { "   none" });
            if (ok.Count > 40) lines.Add("   ...and " + (ok.Count - 40) + " more");
            if (path != null)
            {
                lines.Add("");
                lines.Add("The full log is saved to " + path);
            }
            MsmUi.Message(Win, title + " - log", string.Join("\n", lines), "OK", null, Theme);
            var errorIds = d["_error_ids"] as List<long>;
            if (err.Count == 0 || errorIds == null || errorIds.Count == 0) return;
            if (!MsmUi.Message(Win, title, err.Count + " error" + (err.Count == 1 ? "" : "s") + ". Show them in a 3D view? The converted systems are isolated, what " +
                                           "changed is made 60% transparent and the errors are drawn in solid magenta. Reset Isolate takes it off.",
                               "Show errors in 3D", "Close", Theme))
                return;
            SetBusy(true, "Showing the errors in 3D...");
            Run(MsmOps.IsolateErrorsJob(d["_system_ids"] as List<long> ?? new List<long>(), d["_success_ids"] as List<long> ?? new List<long>(), errorIds,
                                        ChosenViewId(), Settings.Resolved()), ErrorsShown);
        }

        private void ErrorsShown(MsmJob result)
        {
            SetBusy(false);
            DbgResult("errors in 3D", result);
            if (!string.IsNullOrEmpty(result.Error))
            {
                SetStatus(LastLine(result.Error), true);
                return;
            }
            if (result.S("highlighted").Length > 0)
            {
                Settings["highlighted"] = result.S("highlighted");
                Save();
            }
            RememberIsolatedView(result["view_id"]);
            SetStatus("Isolated " + result.N("count") + " elements in " + result.S("view_name") + ": " + result.N("faded") + " changed shown 60% transparent, " +
                      result.N("marked") + " errors in magenta. Reset Isolate takes it off.");
        }

        private void ChangeDone(MsmJob result, string typeName, string title)
        {
            SetBusy(false);
            DbgResult("change type", result);
            if (!string.IsNullOrEmpty(result.Error))
            {
                MsmUi.Log("change type failed:\n" + result.Error);
                SetStatus("Change failed - nothing was written. Details in the log.", true);
                ShowResults(title, result.Error, true);
                return;
            }
            MsmJob d = result;
            string summary = d.N("on_type") + " of " + d.N("asked") + " " + NounFor(2) + " are now " + typeName + ".";
            if (d.N("fittings_swapped") > 0) summary += " " + d.N("fittings_swapped") + " fittings swapped.";
            if (d.N("to_resize") > 0) summary += " " + d.N("resized") + " of " + d.N("to_resize") + " resized in the second pass.";
            if (d.N("reapplied") > 0) summary += " Revit's Reapply Type was handed " + d.N("reapplied") + " elements; it runs as this finishes.";
            if (d.N("accessories_resized") > 0) summary += " " + d.N("accessories_resized") + " accessor" + (d.N("accessories_resized") == 1 ? "y" : "ies") + " resized.";
            if (d.N("values_restored") > 0) summary += " " + d.N("values_restored") + " retained values written back.";
            bool needsLook = MsmCore.ResultsNeedALook(d);
            SetStatus(summary + (needsLook ? " Some need a look." : ""), needsLook);
            Log(summary);
            var lines = new List<string> { summary, "" };
            var sections = new[]
            {
                Tuple.Create("wrong_kind", "Not the kind that type is for - skipped"), Tuple.Create("locked", "Held by somebody else - skipped"),
                Tuple.Create("failed", "Revit refused"), Tuple.Create("size_changed", "Size not available on the new type"),
                Tuple.Create("not_restored", "Parameter value that would not go back"), Tuple.Create("fitting_failed", "Fittings left as they were"),
                Tuple.Create("accessories_left", "Accessories left at their old size"), Tuple.Create("disconnected", "Disconnected by Revit - reconnect these"),
            };
            foreach (var section in sections)
            {
                List<string> items = d.L(section.Item1);
                if (items.Count == 0) continue;
                lines.Add(section.Item2 + " (" + items.Count + "):");
                lines.AddRange(items.Take(40).Select(i => "   " + i));
                if (items.Count > 40) lines.Add("   ...and " + (items.Count - 40) + " more (all in the log)");
                lines.Add("");
                Log(section.Item2 + ": " + string.Join("; ", items));
            }
            if (d.N("replaced_fittings") > 0)
                lines.Add(d.N("replaced_fittings") + " fittings were replaced by Revit during the change; their retained values were carried onto the new ones.");
            if (d.N("already") > 0) lines.Add(d.N("already") + " " + NounFor(d.N("already")) + " already on " + typeName + ".");
            if (d.N("fittings_left") > 0)
                lines.Add(d.N("fittings_left") + " fittings join a changed " + Info.Single + " to one that is not changing, so they were left alone.");
            if (d.Truthy("dialogs")) lines.Add("Revit dialogs dismissed during the run: " + string.Join(", ", d.L("dialogs")));
            if (d.Truthy("group_skipped"))
            {
                lines.Add("In a group that could not be opened - left as they were:");
                lines.AddRange(d.L("group_skipped").Take(30).Select(l => "   " + l));
            }
            Reload();
            if (d.Has("log_ok") && (d.Truthy("log_ok") || d.Truthy("log_err"))) ShowChangeLog(title, d);
            else ShowResults(title, string.Join("\n", lines), needsLook);
        }

        private void ShowResults(string title, string body, bool needsLook)
        {
            string mode = Settings.Get("show_results", "issues");
            if (mode == "never" || (mode == "issues" && !needsLook)) return;
            MsmUi.Message(Win, title, body, "OK", null, Theme);
        }

        // ---------------- debug table

        private void ToggleDebug()
        {
            debug = F<CheckBox>("ChkDebug").IsChecked == true;
            Settings["debug"] = MsmCore.FromBool(debug);
            Save();
            F<UIElement>("BtnCopyDebug").Visibility = debug ? Visibility.Visible : Visibility.Collapsed;
            if (debug)
            {
                Dbg("debug", "on", "", "recording from here | " + RevoBuild.Info());
                SetStatus("Debug on - what each action does is recorded. Copy table puts it on the clipboard to send.");
            }
            else
            {
                SetStatus("Debug off.");
            }
        }

        private void Dbg(string action, string step, string element = "", string detail = "")
        {
            if (!debug) return;
            MsmCore.AddDebugRow(debugRows, new Dictionary<string, string>
            {
                { "time", DateTime.Now.ToString("HH:mm:ss") }, { "tab", domain ?? "" }, { "action", action }, { "step", step }, { "element", element ?? "" },
                { "detail", detail ?? "" },
            });
        }

        private static string Describe(object value)
        {
            if (value == null) return "None";
            if (value is bool) return (bool)value ? "True" : "False";
            if (value is double) return ((double)value).ToString("R", CultureInfo.InvariantCulture);
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private void DbgResult(string action, MsmJob result)
        {
            if (!debug) return;
            if (!string.IsNullOrEmpty(result.Error))
            {
                var error = result["exception"] as Exception;
                if (error != null)
                    foreach (var row in MsmCore.ErrorRows(error)) Dbg(action, "error " + row.Key, "", row.Value);
                else Dbg(action, "error message", "", result.Error);
            }
            if (result.S("_stopped_at").Length > 0) Dbg(action, "stopped at", "", result.S("_stopped_at"));
            foreach (string key in result.Data.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (key.StartsWith("_", StringComparison.Ordinal) || key == "exception") continue;
                object value = result.Data[key];
                var strings = value as List<string>;
                var numbers = value as List<long>;
                var runs = value as List<MsmOps.FailedRun>;
                var dict = value as System.Collections.IDictionary;
                if (strings != null)
                {
                    foreach (string item in strings)
                    {
                        string[] head = item.Split(new[] { " - " }, 2, StringSplitOptions.None);
                        bool id = head.Length == 2 && head[0].Length > 0 && head[0].All(char.IsDigit);
                        Dbg(action, key, id ? head[0] : "", id ? head[1] : item);
                    }
                }
                else if (numbers != null)
                {
                    if (numbers.Count > 0) Dbg(action, key, "", string.Join(", ", numbers.Take(200)));
                }
                else if (runs != null)
                {
                    foreach (MsmOps.FailedRun run in runs)
                        Dbg(action, key, run.Run.ToString(), "all=" + run.All.Count + "; broken=" + string.Join(",", run.Broken) + "; left=" + string.Join(",", run.Left) +
                                                             "; messages=" + string.Join(" | ", run.Messages) + "; mode=" + run.Mode + "; resized=" + run.Resized);
                }
                else if (dict != null)
                {
                    var parts = new List<string>();
                    foreach (System.Collections.DictionaryEntry entry in dict) parts.Add(entry.Key + ": " + Describe(entry.Value));
                    parts.Sort(StringComparer.Ordinal);
                    Dbg(action, key, "", string.Join("; ", parts));
                }
                else
                {
                    Dbg(action, key, "", Describe(value));
                }
            }
        }

        private List<KeyValuePair<string, string>> Environment()
        {
            var output = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Tool", MsmCore.ToolName + " v" + MsmCore.Version) };
            output.Add(new KeyValuePair<string, string>("Build", RevoBuild.Info()));
            try
            {
                output.Add(new KeyValuePair<string, string>("Revit", uiapp.Application.VersionName + " (" + uiapp.Application.VersionBuild + ")"));
            }
            catch (Exception)
            {
            }
            output.Add(new KeyValuePair<string, string>("Runtime", System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription));
            try
            {
                Document doc = uiapp.ActiveUIDocument.Document;
                output.Add(new KeyValuePair<string, string>("Model", doc.Title + (doc.IsWorkshared ? " (workshared)" : "")));
            }
            catch (Exception)
            {
            }
            output.Add(new KeyValuePair<string, string>("Window", modal ? "modal" : "modeless"));
            output.Add(new KeyValuePair<string, string>("Tab", Info.Tab));
            foreach (string d in MsmCore.Domains)
            {
                MsmSnapshot snap = tabs[d].Snapshot;
                if (snap != null)
                    output.Add(new KeyValuePair<string, string>("Read " + d, snap.Records.Count + " rows of model, " + snap.Types.Count + " types"));
            }
            MsmSettings resolved = Settings.Resolved();
            output.Add(new KeyValuePair<string, string>("Settings (this tab)",
                                                        string.Join("; ", resolved.Base.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value))));
            return output;
        }

        private void CopyDebug()
        {
            string text = MsmCore.DebugTable(Environment(), debugRows);
            string path = Path.Combine(MsmCore.SettingsDir(), "mep_system_manager_debug_table.md");
            bool saved = false, copied = false;
            try
            {
                Directory.CreateDirectory(MsmCore.SettingsDir());
                File.WriteAllText(path, text, new UTF8Encoding(false));
                saved = true;
            }
            catch (Exception)
            {
            }
            try
            {
                Clipboard.SetText(text);
                copied = true;
            }
            catch (Exception)
            {
            }
            int rows = debugRows.Count;
            if (copied) SetStatus("Debug table copied - " + rows + " row" + (rows == 1 ? "" : "s") + ". Paste it into the chat." + (saved ? " Also saved to " + path : ""));
            else if (saved) SetStatus("The clipboard was busy - the table is saved to " + path, true);
            else SetStatus("The debug table could not be copied or saved.", true);
        }

        // ---------------- containment: resize runs

        private void ResizeRuns()
        {
            if (domain != "cont") return;
            List<MsmRow> rows = SelectedRows();
            List<long> ids = MsmCore.SelectedIds(rows);
            if (ids.Count == 0)
            {
                SetStatus("Select one or more rows first.", true);
                return;
            }
            if (!SameDocument()) return;
            var kinds = Snapshot.Records.ToDictionary(r => r.Id, r => r.Kind);
            int trays = ids.Count(i => Kind(kinds, i) == "tray"), conduits = ids.Count(i => Kind(kinds, i) == "conduit");
            List<long> members = MsmCore.RunMembers(Snapshot.Records, ids, Settings.Get("group_by"), Settings.Get("system_from"));
            var idSet = new HashSet<long>(ids);
            int runs = Snapshot.Records.Where(r => idSet.Contains(r.Id)).Select(r => r.System).Distinct().Count();
            int[] whole = members != null ? new[] { members.Count(i => Kind(kinds, i) == "tray"), members.Count(i => Kind(kinds, i) == "conduit") } : null;
            var sizes = new List<string>();
            foreach (MsmRow row in rows)
                if (!string.IsNullOrEmpty(row.Size) && !sizes.Contains(row.Size)) sizes.Add(row.Size);
            MsmResizeDialog.Answer answer = new MsmResizeDialog(Win, Settings, trays, conduits, rows.Count, sizes, whole).Show();
            baseSettings = MsmCore.LoadSettings();
            if (answer == null)
            {
                SetStatus("Nothing resized.");
                return;
            }
            int countTrays = answer.WholeRun && whole != null ? whole[0] : trays;
            int countConduits = answer.WholeRun && whole != null ? whole[1] : conduits;
            string body = MsmCore.ResizeSummary(runs, countTrays, countConduits, answer.Width, answer.Height, answer.Diameter, answer.WholeRun);
            string modeText = MsmCore.ResizeModes.Where(m => m[0] == answer.Mode).Select(m => m[1]).FirstOrDefault() ?? "";
            body += "\n\nIf Revit objects: " + modeText.ToLowerInvariant() + ".";
            if (!MsmUi.Message(Win, "Resize runs", body, "Resize", "Cancel", Theme))
            {
                SetStatus("Nothing resized.");
                return;
            }
            Dbg("resize", "asked", "", rows.Count + " rows, " + runs + " runs, " + trays + " trays and " + conduits + " conduits selected, whole runs would be " +
                                       (whole == null ? "None" : "(" + whole[0] + ", " + whole[1] + ")") + "; width=" + Describe(answer.Width) + ", height=" +
                                       Describe(answer.Height) + ", diameter=" + Describe(answer.Diameter) + ", whole run=" + answer.WholeRun);
            SetBusy(true, "Resizing " + rows.Count + " run" + (rows.Count == 1 ? "" : "s") + "...");
            Run(MsmOps.ResizeJob(ids, answer.Width, answer.Height, answer.Diameter, answer.WholeRun, Settings.Resolved(), answer.Mode ?? "partial", answer.Fittings),
                ResizeDone);
        }

        private void ResizeDone(MsmJob result)
        {
            SetBusy(false);
            DbgResult("resize", result);
            if (!string.IsNullOrEmpty(result.Error))
            {
                MsmUi.Log("resize failed:\n" + result.Error);
                SetStatus("Resize failed - nothing was changed. Details in the log.", true);
                ShowResults("Resize runs", result.Error, true);
                return;
            }
            MsmJob d = result;
            var failed = d["failed_runs"] as List<MsmOps.FailedRun> ?? new List<MsmOps.FailedRun>();
            int runs = d.N("runs"), resized = d.N("resized");
            string summary = d.N("runs_done") + " of " + runs + " run" + (runs == 1 ? "" : "s") + " fully resized - " + resized + " tray" + (resized == 1 ? "" : "s") +
                             " and conduit" + (resized == 1 ? "" : "s") + " changed.";
            if (d.N("unchanged") > 0) summary += " " + d.N("unchanged") + " already that size.";
            if (d.B("with_fittings"))
            {
                int fittings = d.N("fittings_resized");
                summary += " " + fittings + " fitting" + (fittings == 1 ? "" : "s") + " at the new size";
                int left = d.L("fittings_left").Count;
                summary += left > 0 ? ", " + left + " left at the old size." : ".";
            }
            if (d.Has("before_close") && d.Has("after_close") && d.N("before_close") != d.N("after_close"))
                summary += " Revit changed " + (d.N("before_close") - d.N("after_close")) + " back when the resize was closed as one undo step - send the debug table.";
            Reload();
            SetStatus(summary + (failed.Count > 0 ? " " + failed.Count + " run" + (failed.Count == 1 ? "" : "s") + " would not resize." : ""), failed.Count > 0);
            Log(summary);
            var lines = new List<string> { summary, "" };
            lines.AddRange(Section(d, "locked", "Held by somebody else - skipped"));
            lines.AddRange(Section(d, "not_taken", "Revit did not take the new size"));
            lines.AddRange(Section(d, "fittings_left", "Fittings still at the old size"));
            lines.AddRange(Section(d, "warnings", "Warnings Revit raised (dismissed)"));
            if (failed.Count == 0)
            {
                List<long> done = d.Ids("_done_all");
                lines.AddRange(d.L("run_sizes").Take(12).Select(r => "   " + r));
                lines.Add("");
                lines.Add("Show what was resized in the 3D view - the resized runs with their fittings, isolated?");
                if (done.Count > 0 && MsmUi.Message(Win, "Resize runs", string.Join("\n", lines), "Show in 3D", "Close", Theme))
                {
                    SetBusy(true, "Isolating the resized runs...");
                    Run(MsmOps.HighlightJob(done, new long[0], ChosenViewId(), Settings.Resolved()), HighlightDone);
                }
                return;
            }
            var broken = failed.SelectMany(r => r.Broken).Distinct().OrderBy(n => n).ToList();
            var runIds = failed.SelectMany(r => r.All).Distinct().OrderBy(n => n).ToList();
            lines.Add("Revit objected on " + failed.Count + " run" + (failed.Count == 1 ? "" : "s") + "; what it objected to was put back as it was:");
            var hints = new List<string>();
            foreach (MsmOps.FailedRun run in failed.Take(12))
            {
                int left = run.Left.Count;
                string state = run.Resized > 0 ? run.Resized + " resized, " + left + " left as " + (left == 1 ? "it was" : "they were") : "nothing resized - the whole run is as it was";
                lines.Add("   Run " + run.Run + ": " + state);
                foreach (string text in run.Messages.Take(3))
                {
                    lines.Add("      Revit: " + (text.Length > 220 ? text.Substring(0, 220) : text));
                    string hint = MsmCore.ExplainFailure(text);
                    if (hint.Length > 0 && !hints.Contains(hint)) hints.Add(hint);
                }
            }
            lines.Add("");
            foreach (string hint in hints)
            {
                lines.Add("What this usually means: " + hint);
                lines.Add("");
            }
            lines.Add("Isolate these runs in the 3D view, with the elements Revit named and the ones left at the old size shown in red and selected? Reset takes the red off again.");
            if (MsmUi.Message(Win, "Resize runs", string.Join("\n", lines), "Isolate and highlight", "Close", Theme))
            {
                SetBusy(true, "Isolating " + failed.Count + " run" + (failed.Count == 1 ? "" : "s") + "...");
                Run(MsmOps.HighlightJob(runIds, broken, ChosenViewId(), Settings.Resolved()), HighlightDone);
            }
        }

        private void HighlightDone(MsmJob result)
        {
            SetBusy(false);
            DbgResult("highlight", result);
            RememberIsolatedView(result["view_id"]);
            if (!string.IsNullOrEmpty(result.Error))
            {
                SetStatus(LastLine(result.Error), true);
                return;
            }
            if (result.S("highlighted").Length > 0)
            {
                Settings["highlighted"] = result.S("highlighted");
                Save();
            }
            if (result.N("painted") > 0)
                SetStatus("Isolated " + result.N("count") + " elements in " + result.S("view_name") + "; " + result.N("painted") +
                          " shown red and selected. Reset takes the red off.");
            else
                SetStatus("Isolated " + result.N("count") + " elements in " + result.S("view_name") + ".");
        }

        // ---------------- closing

        private void OnClosing(object sender, CancelEventArgs args)
        {
            try
            {
                Dictionary<string, int> pending = tabs["ws"].Pending;
                if (pending.Count == 0 || busy) return;
                int count = pending.Count;
                if (!MsmUi.Message(Win, "Close the window?", count + " system" + (count == 1 ? "" : "s") + " staged on the Workset Assigner " +
                                                             (count == 1 ? "has" : "have") + " not been applied. Close anyway and lose " +
                                                             (count == 1 ? "it" : "them") + "?", "Close", "Keep open", Theme))
                    args.Cancel = true;
            }
            catch (Exception)
            {
            }
        }
    }
}
