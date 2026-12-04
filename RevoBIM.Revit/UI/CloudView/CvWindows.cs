using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Tools.CloudView;
using Control = System.Windows.Controls.Control;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.CloudView
{
    /// <summary>
    /// Scan Navigator: list the scan positions in each point cloud. Go to scan: your own perspective view at the scanner,
    /// facing N/E/S/W, boxed to a radius round it. Isolate / Hide / Show all and Colour by scan act on the active view.
    /// Port of pcv_scans.py's ScanWindow.
    /// </summary>
    public sealed class CvScanWindow : CvWindow
    {
        private readonly ObservableCollection<ScanRow> rows = new ObservableCollection<ScanRow>();
        private readonly DataGrid grid;
        private string lastKey;

        private sealed class WriteResult
        {
            public Tuple<int, int, string> Outcome;
            public List<ScanRow> Rows;
            public string ViewName;
        }

        public CvScanWindow(UIApplication uiapp)
            : base(uiapp, CvScans.Tool, CvXaml.ScansBody, CvXaml.Button("GoBtn", "Go to scan", true, "Open your scan view at the selected scan"),
                   new[] { "GoBtn", "IsolateBtn", "HideBtn", "ShowAllBtn", "RefreshBtn", "ColourBtn", "ClearBtn" })
        {
            grid = N<DataGrid>("Grid");
            grid.ItemsSource = rows;
            string face = CvCore.Get(Settings, "facing", "N");
            if (!CvCore.Facing.ContainsKey(face)) face = "N";
            N<RadioButton>("Face" + face).IsChecked = true;
            foreach (string d in CvCore.FacingOrder) N<RadioButton>("Face" + d).Checked += (s, a) => FaceChanged();
            N<Button>("GoBtn").Click += (s, a) => Go(null);
            N<Button>("IsolateBtn").Click += (s, a) => SetVisibility("isolate");
            N<Button>("HideBtn").Click += (s, a) => SetVisibility("hide");
            N<Button>("ShowAllBtn").Click += (s, a) => SetVisibility("showall");
            N<Button>("RefreshBtn").Click += (s, a) => Refresh();
            N<Button>("ColourBtn").Click += (s, a) => Colour(true);
            N<Button>("ClearBtn").Click += (s, a) => Colour(false);
            grid.MouseDoubleClick += (s, a) => Go(null);
            Refresh();
        }

        /// <summary>Cloud View Settings writes these straight to the file while this window may be open.</summary>
        protected override string[] FileOwnedKeys => new[] { "radius_mm", "fov_wide", "fov_tall", "fov_view", "fov_applied" };

        private void FaceChanged()
        {
            Settings = CvCore.LoadSettings(Tool);   // Cloud View Settings may have changed it
            foreach (string d in CvCore.FacingOrder)
                if (N<RadioButton>("Face" + d).IsChecked == true) Settings["facing"] = d;
            SaveSettings();
            // turning at the same scan: same view, new direction
            List<string> sel = SelectedKeys();
            if (lastKey != null && (sel.Count == 0 || (sel.Count == 1 && sel[0] == lastKey))) Go(lastKey);
        }

        private List<string> SelectedKeys()
        {
            return grid.SelectedItems.OfType<ScanRow>().Select(r => r.Key).ToList();
        }

        private void Refresh()
        {
            Submit("refresh", app =>
            {
                string vname;
                List<ScanRow> read = CvScans.ReadRows(app.ActiveUIDocument.Document, out vname);
                return new WriteResult { Rows = read, ViewName = vname };
            }, (result, error) =>
            {
                if (error != null)
                {
                    Status("Could not read the scans - see the debug log", "Red");
                    return;
                }
                var r = (WriteResult)result;
                Fill(r.ViewName, r.Rows);
                Status(r.Rows.Count + " scans in " + r.Rows.Select(x => x.Cloud).Distinct().Count() + " clouds");
            });
        }

        private void Fill(string viewName, List<ScanRow> read)
        {
            N<TextBlock>("ViewName").Text = viewName;
            var keep = new HashSet<string>(SelectedKeys());
            if (keep.Count == 0 && lastKey != null) keep.Add(lastKey);
            rows.Clear();
            foreach (ScanRow r in read) rows.Add(r);
            SelectKeys(keep);
        }

        /// <summary>Highlight these scans (and bring the first into view).</summary>
        private void SelectKeys(ICollection<string> keys)
        {
            ScanRow first = null;
            foreach (ScanRow item in rows)
            {
                if (!keys.Contains(item.Key)) continue;
                if (!grid.SelectedItems.Contains(item)) grid.SelectedItems.Add(item);
                if (first == null) first = item;
            }
            if (first != null)
            {
                try
                {
                    grid.ScrollIntoView(first);
                }
                catch (Exception)
                {
                }
            }
        }

        private void SetVisibility(string action)
        {
            List<string> keys = SelectedKeys();
            if (action != "showall" && keys.Count == 0)
            {
                Status("Select one or more scans first", "Orange");
                return;
            }
            Dictionary<string, bool> plan = CvCore.VisibilityPlan(rows.Select(r => r.Key).ToList(), keys, action);
            CvCore.Log(Tool, action + ": " + keys.Count + " selected, plan of " + plan.Count);
            Submit(action, app => Write(app, plan, (v, c, scan, vis) => CvRevit.SetVisible(v, c, vis, scan),
                (v, c, scan) => CvRevit.ReadVisible(v, c, scan)), AfterWrite);
        }

        private void Colour(bool on)
        {
            List<string> keys = rows.Select(r => r.Key).ToList();
            var index = new Dictionary<string, int>();
            for (int i = 0; i < keys.Count; i++) index[keys[i]] = i;
            Dictionary<string, bool> plan = keys.ToDictionary(k => k, k => on);
            Action<View, PointCloudInstance, string, bool> setter = (v, c, scan, flag) =>
            {
                string key = CvRevit.IdValue(c.Id).ToString(CultureInfo.InvariantCulture) + "|" + scan;
                if (flag)
                {
                    int at;
                    int[] col = CvCore.ScanColour(index.TryGetValue(key, out at) ? at : 0);
                    CvRevit.SetMode(v, c, "FixedColor", new[] { col, col }, scan);
                }
                else CvRevit.SetMode(v, c, "NoOverride", null, scan);
            };
            Func<View, PointCloudInstance, string, bool?> reader = (v, c, scan) =>
            {
                string m = CvRevit.ReadMode(v, c, scan);
                return m == null ? (bool?)null : m == "FixedColor";
            };
            CvCore.Log(Tool, "colour by scan " + (on ? "on" : "off") + ": " + keys.Count + " scans");
            Submit("colour", app => Write(app, plan, setter, reader), AfterWrite);
        }

        private static WriteResult Write(UIApplication app, Dictionary<string, bool> plan,
            Action<View, PointCloudInstance, string, bool> setter, Func<View, PointCloudInstance, string, bool?> reader)
        {
            Tuple<int, int, string> outcome = CvScans.ApplyPlan(app.ActiveUIDocument, plan, setter, reader);
            string vname;
            List<ScanRow> read = CvScans.ReadRows(app.ActiveUIDocument.Document, out vname);
            return new WriteResult { Outcome = outcome, Rows = read, ViewName = vname };
        }

        private void AfterWrite(object result, string error)
        {
            if (error != null)
            {
                Status("Failed - see the debug log", "Red");
                return;
            }
            var r = (WriteResult)result;
            Fill(r.ViewName, r.Rows);
            if (!string.IsNullOrEmpty(r.Outcome.Item3)) Status(r.Outcome.Item3, "Red");
            else Status(r.Outcome.Item1 + " of " + r.Outcome.Item2 + " scans changed", r.Outcome.Item1 == r.Outcome.Item2 ? "Green" : "Orange");
        }

        private void Go(string key)
        {
            if (key == null)
            {
                List<string> keys = SelectedKeys();
                if (keys.Count != 1)
                {
                    Status("Select one scan to go to", "Orange");
                    return;
                }
                key = keys[0];
            }
            Dictionary<string, string> fresh = CvCore.LoadSettings(Tool);
            foreach (string k in new[] { "fov_wide", "fov_tall", "fov_view", "fov_applied", "radius_mm" })
                Settings[k] = CvCore.Get(fresh, k, CvCore.Get(Settings, k));
            string face = CvCore.Get(Settings, "facing", "N");
            V3 facing;
            if (!CvCore.Facing.TryGetValue(face, out facing)) facing = CvCore.Facing["N"];
            double radius = CvCore.MmToFt(CvCore.Number(Settings, "radius_mm", 8000));
            var settings = new Dictionary<string, string>(Settings);
            string goKey = key;
            Submit("go", app =>
            {
                string[] widened;
                string name = CvScans.GoToScan(app.ActiveUIDocument, goKey, facing, radius, settings, out widened);
                return name == null ? null : new object[] { name, widened };
            }, (result, error) =>
            {
                if (error != null || result == null)
                {
                    Status("Could not open the scan view - see the debug log", "Red");
                    return;
                }
                var parts = (object[])result;
                var widened = (string[])parts[1];
                lastKey = goKey;
                if (widened != null)
                {
                    string keepFace = CvCore.Get(Settings, "facing", "N");
                    Settings = CvCore.LoadSettings(Tool);
                    Settings["facing"] = keepFace;
                    Settings["fov_view"] = widened[0];
                    Settings["fov_applied"] = widened[1];
                    CvCore.SaveSettings(Tool, Settings);
                }
                N<TextBlock>("ViewName").Text = (string)parts[0];
                SelectKeys(new[] { goKey });
                Status("At " + goKey.Substring(goKey.IndexOf('|') + 1) + ", facing " + face, "Green");
                KeepInFront();
            });
        }
    }

    /// <summary>
    /// Cloud Deviation: how far the model sits from the scan, element by element; colour in view OK / Check / Off; export
    /// the as-built CSV. Port of pcv_deviation.py's DeviationWindow.
    /// </summary>
    public sealed class CvDeviationWindow : CvWindow
    {
        private static readonly string[][] Boxes = { new[] { "OkBox", "ok_mm" }, new[] { "WarnBox", "warn_mm" }, new[] { "MarginBox", "margin_mm" } };

        private readonly ObservableCollection<DeviationRow> rows = new ObservableCollection<DeviationRow>();
        private readonly DataGrid grid;
        private List<ElementId> ids = new List<ElementId>();

        public CvDeviationWindow(UIApplication uiapp)
            : base(uiapp, CvDeviation.Tool, CvXaml.DeviationBody,
                   CvXaml.Button("SelectBtn", "Select in Revit") + CvXaml.Button("ClearBtn", "Clear colours") + CvXaml.Button("ExportBtn", "Export CSV") +
                   CvXaml.Button("ColourBtn", "Colour in view") + CvXaml.Button("MeasureBtn", "Measure", true, "Harvest the cloud round each element and compare"),
                   new[] { "UseSelBtn", "PickBtn", "MeasureBtn", "ColourBtn", "ClearBtn", "ExportBtn", "SelectBtn" })
        {
            grid = N<DataGrid>("Grid");
            grid.ItemsSource = rows;
            foreach (string[] b in Boxes)
            {
                N<TextBox>(b[0]).Text = CvCore.Get(Settings, b[1], CvCore.Defaults[Tool][b[1]]);
                N<TextBox>(b[0]).LostFocus += (s, a) => NumbersChanged();
            }
            N<Button>("UseSelBtn").Click += (s, a) => Take(false);
            N<Button>("PickBtn").Click += (s, a) => Take(true);
            N<Button>("MeasureBtn").Click += (s, a) => Measure();
            N<Button>("ColourBtn").Click += (s, a) => Colour(true);
            N<Button>("ClearBtn").Click += (s, a) => Colour(false);
            N<Button>("ExportBtn").Click += (s, a) => Export();
            N<Button>("SelectBtn").Click += (s, a) => SelectInRevit();
            Status("Use the Revit selection or pick elements, then Measure");
        }

        private void NumbersChanged()
        {
            foreach (string[] b in Boxes)
            {
                string text = N<TextBox>(b[0]).Text.Trim();
                double v;
                if (CvCore.TryNumber(text, out v))
                {
                    if (v > 0) Settings[b[1]] = text;
                }
                else N<TextBox>(b[0]).Text = CvCore.Get(Settings, b[1]);
            }
            SaveSettings();
        }

        private void Take(bool pick)
        {
            Submit("take", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (pick)
                {
                    try
                    {
                        IList<Reference> refs = uidoc.Selection.PickObjects(ObjectType.Element, new CvRevit.NotCloud(),
                            "Cloud Deviation: pick elements, then Finish");
                        return refs.Select(r => r.ElementId).ToList();
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        return null;
                    }
                }
                return uidoc.Selection.GetElementIds().Where(i => !(uidoc.Document.GetElement(i) is PointCloudInstance)).ToList();
            }, (result, error) =>
            {
                if (error != null) Status("Could not read the elements - see the debug log", "Red");
                else if (result != null)
                {
                    ids = (List<ElementId>)result;
                    CvCore.Log(Tool, (pick ? "picked " : "selection: ") + ids.Count + " elements");
                    Status(ids.Count + " elements ready - press Measure");
                }
            });
        }

        private void Measure()
        {
            if (ids.Count == 0)
            {
                Status("Use selection or Pick elements first", "Orange");
                return;
            }
            List<ElementId> todo = ids.ToList();
            var settings = new Dictionary<string, string>(Settings);
            Status("Measuring " + todo.Count + " elements...");
            Submit("measure", app =>
            {
                Document doc = app.ActiveUIDocument.Document;
                List<PointCloudInstance> clouds = CvRevit.Clouds(doc);
                if (clouds.Count == 0) return null;
                double okFt = CvCore.MmToFt(CvCore.Number(settings, "ok_mm", 10));
                double warnFt = CvCore.MmToFt(CvCore.Number(settings, "warn_mm", 25));
                CvCore.Log(Tool, "measure: " + todo.Count + " elements, " + clouds.Count + " clouds, ok " + CvCore.Get(settings, "ok_mm") + " mm, check " +
                                 CvCore.Get(settings, "warn_mm") + " mm, margin " + CvCore.Get(settings, "margin_mm") + " mm, spacing " +
                                 CvCore.Get(settings, "spacing_mm") + " mm, cap " + CvCore.Get(settings, "max_points"));
                var output = new List<DeviationRow>();
                DateTime started = DateTime.Now;
                foreach (ElementId i in todo)
                {
                    Element el = doc.GetElement(i);
                    if (el == null) continue;
                    string kind, size;
                    DevResult res;
                    try
                    {
                        res = CvDeviation.MeasureOne(el, settings, clouds, out kind, out size);
                    }
                    catch (Exception ex)
                    {
                        CvCore.Log(Tool, "element " + CvRevit.IdValue(i) + " failed: " + ex.Message);
                        kind = "?";
                        size = "";
                        res = new DevResult { Kind = "?", Points = 0, Hint = "no data" };
                    }
                    CvCore.Log(Tool, CvRevit.IdValue(i) + " " + kind + " " + size + ": " + res);
                    output.Add(CvDeviation.RowFor(el, size, res, okFt, warnFt));
                }
                CvCore.Log(Tool, "measured " + output.Count + " elements in " + (DateTime.Now - started).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s");
                return output;
            }, (result, error) =>
            {
                if (error != null)
                {
                    Status("Measure failed - see the debug log", "Red");
                    return;
                }
                if (result == null)
                {
                    Status("This model has no point clouds", "Red");
                    return;
                }
                var read = (List<DeviationRow>)result;
                rows.Clear();
                foreach (DeviationRow r in read) rows.Add(r);
                Func<string, int> count = k => read.Count(r => r.StatusKey == k);
                Status(read.Count + " measured: " + count("OK") + " OK, " + count("Check") + " Check, " + count("Off") + " Off, " + count("No data") + " no data");
            });
        }

        private void Colour(bool on)
        {
            List<DeviationRow> list = rows.ToList();
            if (on && list.Count == 0)
            {
                Status("Measure first", "Orange");
                return;
            }
            Submit("colour", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                Document doc = uidoc.Document;
                View view = doc.ActiveView;
                string key = "coloured_" + CvRevit.IdValue(view.Id).ToString(CultureInfo.InvariantCulture);
                List<string> before = CvCore.Get(Settings, key).Split(',').Where(v => v.Length > 0).ToList();
                ElementId fill = CvDeviation.SolidFill(doc);
                var done = new List<string>();
                string why;
                bool ok = CvRevit.Transact(doc, CvDeviation.TxColour, () =>
                {
                    if (on)
                    {
                        foreach (DeviationRow r in list)
                        {
                            Element el = doc.GetElement(CvRevit.MakeId(long.Parse(r.ID, CultureInfo.InvariantCulture)));
                            if (el == null) continue;
                            view.SetElementOverrides(el.Id, CvDeviation.ColourOverrides(CvCore.StatusColour(r.StatusKey), fill));
                            done.Add(r.ID);
                        }
                    }
                    else
                    {
                        foreach (string v in before)
                        {
                            long idv;
                            if (!long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out idv)) continue;
                            Element el = doc.GetElement(CvRevit.MakeId(idv));
                            if (el == null) continue;
                            view.SetElementOverrides(el.Id, new OverrideGraphicSettings());
                            done.Add(v);
                        }
                    }
                }, out why);
                if (ok)
                {
                    List<string> kept = on ? before.Union(done).OrderBy(v => v, StringComparer.Ordinal).ToList() : new List<string>();
                    Settings[key] = string.Join(",", kept);
                    SaveSettings();
                    try
                    {
                        uidoc.RefreshActiveView();
                    }
                    catch (Exception)
                    {
                    }
                }
                CvCore.Log(Tool, "colour " + on + " in '" + CvRevit.SafeName(view) + "': " + done.Count + ", ok=" + ok + " " + why);
                return Tuple.Create(ok, done.Count, why);
            }, (result, error) =>
            {
                var r = result as Tuple<bool, int, string>;
                if (error != null || r == null || !r.Item1)
                    Status("Could not change the colours: " + (r != null ? r.Item3 : "see the debug log"), "Red");
                else Status((on ? "Coloured " : "Cleared ") + r.Item2 + " elements in the active view", "Green");
            });
        }

        private void SelectInRevit()
        {
            List<string> chosen = grid.SelectedItems.OfType<DeviationRow>().Select(r => r.ID).ToList();
            if (chosen.Count == 0) chosen = rows.Select(r => r.ID).ToList();
            Submit("select", app =>
            {
                var list = chosen.Select(v => CvRevit.MakeId(long.Parse(v, CultureInfo.InvariantCulture))).ToList();
                app.ActiveUIDocument.Selection.SetElementIds(list);
                return list.Count;
            }, (result, error) => Status(error == null ? "Selected " + result + " in Revit" : "Select failed"));
        }

        private void Export()
        {
            List<DeviationRow> list = rows.ToList();
            if (list.Count == 0)
            {
                Status("Measure first", "Orange");
                return;
            }
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV (*.csv)|*.csv",
                FileName = "Cloud Deviation " + DateTime.Now.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture) + ".csv",
            };
            if (dlg.ShowDialog(Win) != true) return;
            try
            {
                var sb = new StringBuilder();
                sb.Append(CvCore.CsvLine(CvCore.ReportColumns)).Append('\n');
                foreach (DeviationRow r in list) sb.Append(CvCore.CsvLine(r.Report())).Append('\n');
                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                CvCore.Log(Tool, "exported " + list.Count + " rows to " + dlg.FileName);
                Status("Saved " + dlg.FileName, "Green");
            }
            catch (Exception ex)
            {
                Status("Could not save: " + ex.Message, "Red");
            }
        }
    }

    /// <summary>
    /// Cloud View Settings: the settings the pick-only tools cannot ask for - Cloud Slice's section view type, depth, margins
    /// and ticks; Scan Navigator's camera size and box radius. Written to those tools' own settings files; nothing touches the
    /// model. Port of pcv_settings.py.
    /// </summary>
    public sealed class CvSettingsWindow : CvWindow
    {
        public const string ToolName = "settings";

        public sealed class TypeRow
        {
            public string Name { get; set; }
        }

        /// <summary>(box, tool, key, smallest allowed).</summary>
        private static readonly object[][] Numbers =
        {
            new object[] { "ThickBox", "slice", "thickness_mm", 10.0 },
            new object[] { "BelowBox", "slice", "below_mm", 0.0 },
            new object[] { "AboveBox", "slice", "above_mm", 0.0 },
            new object[] { "NoAboveBox", "slice", "no_level_above_mm", 500.0 },
            new object[] { "WideBox", "scans", "fov_wide", 1.0 },
            new object[] { "TallBox", "scans", "fov_tall", 1.0 },
            new object[] { "RadiusBox", "scans", "radius_mm", 1000.0 },
        };

        private static readonly string[][] Ticks = { new[] { "OrthoTick", "orthogonal" }, new[] { "KeepTplTick", "keep_type_template" } };

        private readonly Dictionary<string, string> slice, scans;
        private readonly List<string> types;
        private readonly ObservableCollection<TypeRow> typeRows = new ObservableCollection<TypeRow>();
        private readonly DataGrid typeGrid;
        private string chosen;

        public CvSettingsWindow(UIApplication uiapp)
            : base(uiapp, ToolName, CvXaml.SettingsBody, CvXaml.Button("SaveBtn", "Save", true, "Save these settings"), new[] { "SaveBtn" })
        {
            slice = CvCore.LoadSettings("slice");
            scans = CvCore.LoadSettings("scans");
            try
            {
                types = CvRevit.ViewTypes(uiapp.ActiveUIDocument.Document, ViewFamily.Section).Select(t => t.Key).ToList();
            }
            catch (Exception)
            {
                types = new List<string>();
            }
            int pick = CvCore.PickType(types, CvCore.Get(slice, "section_type"));
            chosen = pick >= 0 ? types[pick] : "";
            CvCore.Log(Tool, types.Count + " section view types; asked '" + CvCore.Get(slice, "section_type") + "', using '" + chosen + "'");
            typeGrid = N<DataGrid>("TypeGrid");
            typeGrid.ItemsSource = typeRows;
            Fill("");
            N<TextBox>("TypeSearch").TextChanged += (s, a) => Fill(N<TextBox>("TypeSearch").Text);
            typeGrid.SelectionChanged += (s, a) => Picked();
            foreach (object[] n in Numbers)
                N<TextBox>((string)n[0]).Text = CvCore.Get((string)n[1] == "slice" ? slice : scans, (string)n[2]);
            foreach (string[] t in Ticks) N<CheckBox>(t[0]).IsChecked = CvCore.Get(slice, t[1], "on") == "on";
            N<Button>("SaveBtn").Click += (s, a) => Save();
            Note();
        }

        private void Fill(string text)
        {
            string t = (text ?? "").Trim().ToLowerInvariant();
            typeRows.Clear();
            foreach (string name in types)
                if (t.Length == 0 || name.ToLowerInvariant().Contains(t)) typeRows.Add(new TypeRow { Name = name });
            foreach (TypeRow item in typeRows)
            {
                if (item.Name != chosen) continue;
                typeGrid.SelectedItem = item;
                typeGrid.ScrollIntoView(item);
            }
        }

        private void Picked()
        {
            var item = typeGrid.SelectedItem as TypeRow;
            if (item == null) return;
            chosen = item.Name;
            Note();
        }

        private void Note()
        {
            N<TextBlock>("TypeNote").Text = types.Count == 0
                ? "This model has no section view types."
                : "Cloud Slice will use: " + (string.IsNullOrEmpty(chosen) ? types[0] : chosen);
        }

        private void Save()
        {
            var values = new Dictionary<string, string>();
            var bad = new List<string>();
            foreach (object[] n in Numbers)
            {
                string text = N<TextBox>((string)n[0]).Text ?? "";
                double v;
                if (CvCore.TryNumber(text, out v) && v >= (double)n[3]) values[(string)n[1] + "|" + (string)n[2]] = text.Trim();
                else bad.Add((string)n[0]);
            }
            if (bad.Count > 0)
            {
                Status("Check the highlighted numbers", "Red");
                foreach (string b in bad) N<TextBox>(b).SetResourceReference(Control.BorderBrushProperty, "Red");
                return;
            }
            foreach (object[] n in Numbers)
            {
                N<TextBox>((string)n[0]).SetResourceReference(Control.BorderBrushProperty, "Border");
                ((string)n[1] == "slice" ? slice : scans)[(string)n[2]] = values[(string)n[1] + "|" + (string)n[2]];
            }
            foreach (string[] t in Ticks) slice[t[1]] = N<CheckBox>(t[0]).IsChecked == true ? "on" : "off";
            if (!string.IsNullOrEmpty(chosen)) slice["section_type"] = chosen;
            // the camera size is the only part of the scans file this window owns: the rest is read fresh, never put back stale
            Dictionary<string, string> scansNow = CvCore.LoadSettings("scans");
            foreach (string k in new[] { "fov_wide", "fov_tall", "radius_mm" }) scansNow[k] = scans[k];
            Dictionary<string, string> sliceNow = CvCore.LoadSettings("slice");
            foreach (var kv in slice) sliceNow[kv.Key] = kv.Value;
            bool ok = CvCore.SaveSettings("slice", sliceNow) && CvCore.SaveSettings("scans", scansNow);
            CvCore.Log(Tool, "saved: type '" + chosen + "', slice " + CvCore.Get(slice, "thickness_mm") + " mm deep, below " + CvCore.Get(slice, "below_mm") +
                             ", above " + CvCore.Get(slice, "above_mm") + ", no level above " + CvCore.Get(slice, "no_level_above_mm") + ", square " +
                             CvCore.Get(slice, "orthogonal") + ", keep template " + CvCore.Get(slice, "keep_type_template") + ", camera " +
                             CvCore.Get(scans, "fov_wide") + " x " + CvCore.Get(scans, "fov_tall") + ", radius " + CvCore.Get(scans, "radius_mm") + " mm: " + ok);
            Status(ok ? "Saved" : "Could not write the settings files", ok ? "Green" : "Red");
        }
    }

    /// <summary>
    /// Cloud Cleaner: temporarily hide parts of the point cloud. Cut away (click the edge of what to keep, then a dot in what to
    /// hide; repeats until Esc), Keep box, Undo last, Reset. Uses the clouds' selection filter: temporary, shown in every view,
    /// reset when the window closes. Port of pcv_cleaner.py's CleanerWindow.
    /// </summary>
    public sealed class CvCleanerWindow : CvWindow
    {
        public sealed class StepRow
        {
            public string No { get; set; }
            public string Kind { get; set; }
            public string View { get; set; }
        }

        private readonly ObservableCollection<StepRow> table = new ObservableCollection<StepRow>();
        private List<CleanStep> steps = new List<CleanStep>();

        public CvCleanerWindow(UIApplication uiapp)
            : base(uiapp, CvCleaner.Tool, CvXaml.CleanerBody, CvXaml.Button("CutFooterBtn", "Cut away", true, "Click keep edge, then a dot to hide"),
                   new[] { "CutBtn", "BoxBtn", "UndoBtn", "ResetBtn", "CutFooterBtn" })
        {
            N<DataGrid>("StepGrid").ItemsSource = table;
            N<Button>("CutBtn").Click += (s, a) => Cut();
            N<Button>("CutFooterBtn").Click += (s, a) => Cut();
            N<Button>("BoxBtn").Click += (s, a) => KeepBox();
            N<Button>("UndoBtn").Click += (s, a) => Undo();
            N<Button>("ResetBtn").Click += (s, a) => Reset(false);
            Status("Nothing hidden");
        }

        /// <summary>The probed filter side is written to the file by the Revit job.</summary>
        protected override string[] FileOwnedKeys => new[] { "plane_sign" };

        private void ShowSteps()
        {
            table.Clear();
            for (int i = 0; i < steps.Count; i++)
                table.Add(new StepRow { No = (i + 1).ToString(CultureInfo.InvariantCulture), Kind = steps[i].Kind, View = steps[i].View });
            if (steps.Count > 0) Status(steps.Count + " step(s) hiding part of the cloud", "Orange");
            else Status("Nothing hidden - the cloud is back to normal", "Green");
        }

        private void Cut()
        {
            Submit("cut", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                View view = uidoc.Document.ActiveView;
                V3 viewDir = CvRevit.Tup(view.ViewDirection);
                while (true)
                {
                    V3? keep = CvRevit.PickCloudPoint(uidoc, "Cloud Cleaner: click the edge of what to KEEP (Esc to stop)");
                    if (keep == null) break;
                    V3? hide = CvRevit.PickCloudPoint(uidoc, "Cloud Cleaner: click a dot in what to HIDE (Esc to stop)");
                    if (hide == null) break;
                    CutPlane plane;
                    try
                    {
                        plane = CvCore.MakeCutPlane(keep.Value, hide.Value, viewDir);
                    }
                    catch (CvUserError ex)
                    {
                        CvCore.Log(Tool, "cut skipped: " + ex.Message);
                        continue;
                    }
                    var step = new CleanStep { Kind = "Cut away", View = CvRevit.SafeName(view), Planes = new List<CutPlane> { plane } };
                    CvCore.Log(Tool, "cut in '" + step.View + "': keep " + keep.Value.Mm() + ", hide " + hide.Value.Mm() + ", normal " + plane.Normal);
                    string why;
                    if (CvCleaner.ApplySteps(uidoc, steps.Concat(new[] { step }).ToList(), out why)) steps.Add(step);
                    else return why;
                }
                return "";
            }, AfterPick);
        }

        private void KeepBox()
        {
            Submit("box", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                View view = uidoc.Document.ActiveView;
                PickedBox box;
                try
                {
                    box = uidoc.Selection.PickBox(PickBoxStyle.Directional, "Cloud Cleaner: drag a box round what to KEEP");
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    return "";
                }
                List<CutPlane> planes;
                try
                {
                    planes = CvCore.BoxPlanesOnScreen(CvRevit.Tup(box.Min), CvRevit.Tup(box.Max), CvRevit.Tup(view.RightDirection), CvRevit.Tup(view.UpDirection));
                }
                catch (CvUserError ex)
                {
                    return ex.Message;
                }
                var step = new CleanStep { Kind = "Keep box", View = CvRevit.SafeName(view), Planes = planes };
                CvCore.Log(Tool, "keep box in '" + step.View + "': " + CvRevit.Tup(box.Min).Mm() + " to " + CvRevit.Tup(box.Max).Mm());
                string why;
                if (!CvCleaner.ApplySteps(uidoc, steps.Concat(new[] { step }).ToList(), out why)) return why;
                steps.Add(step);
                return "";
            }, AfterPick);
        }

        private void AfterPick(object result, string error)
        {
            if (error != null)
            {
                Status("Failed - see the debug log", "Red");
                return;
            }
            ShowSteps();
            var why = result as string;
            if (!string.IsNullOrEmpty(why)) Status(why, "Red");
        }

        private void Undo()
        {
            if (steps.Count == 0)
            {
                Status("Nothing to undo", "Orange");
                return;
            }
            List<CleanStep> remaining = steps.Take(steps.Count - 1).ToList();
            ApplyThen("undo", remaining, false, "Undo failed - see the debug log");
        }

        private void Reset(bool force)
        {
            ApplyThen("reset", new List<CleanStep>(), force, "Reset failed - see the debug log");
        }

        private void ApplyThen(string label, List<CleanStep> target, bool force, string failText)
        {
            Submit(label, app =>
            {
                string why;
                bool ok = CvCleaner.ApplySteps(app.ActiveUIDocument, target, out why);
                return Tuple.Create(ok, why);
            }, (result, error) =>
            {
                var r = result as Tuple<bool, string>;
                if (error == null && r != null && r.Item1)
                {
                    steps = target;
                    ShowSteps();
                }
                else Status(r != null && !string.IsNullOrEmpty(r.Item2) ? r.Item2 : failText, "Red");
            }, force);
        }

        protected override void OnClosing()
        {
            if (steps.Count > 0)
            {
                // temporary means temporary
                CvCore.Log(Tool, "closing with " + steps.Count + " step(s): resetting the clouds");
                Reset(true);
            }
        }
    }
}
