using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.IfcExport;
using RevoBIM.Tools.IfcToRevit;
using RevoBIM.Tools.ModelCleanup;
using RevoBIM.Tools.ProSheets;
using RevoBIM.UI.ProSheets;
using static RevoBIM.Tools.ModelCleanup.McuCore;

namespace RevoBIM.UI.ModelCleanup
{
    /// <summary>
    /// The IFC Export and NWC Export tools: one format, the same settings and the same exporters as Model Cleanup and Pro Sheets.
    /// Modal, so every read, setup save and export runs inside the command, where Revit allows it.
    /// </summary>
    internal sealed class SingleExportWindow : IMcuPanelHost
    {
        public const string Version = "1.1.0";

        private readonly bool ifc;
        private readonly UIApplication uiapp;
        private readonly Document doc;
        private readonly McuThemeState theme;
        private readonly Window window;
        private readonly McuFinder find;
        private readonly McuProgressBar progress;
        private readonly McuIfcPanel ifcPanel;
        private readonly McuNwcPanel nwcPanel;
        private readonly Dictionary<string, string> saved;
        private readonly string modelName;
        private PsIfcJobWindow follow;
        private bool busy;

        Window IMcuPanelHost.PanelWindow { get { return window; } }
        McuFinder IMcuPanelHost.PanelFind { get { return find; } }
        McuThemeState IMcuPanelHost.PanelTheme { get { return theme; } }
        bool IMcuPanelHost.AllIfcSettings { get { return ifc; } }

        private string Format { get { return ifc ? "IFC" : "NWC"; } }
        private string ToolName { get { return Format + " Export"; } }
        private string ViewsKey { get { return ifc ? McuIfc.ViewsKey : "nwc_views"; } }
        private string PrimaryKey { get { return ifc ? McuIfc.PrimaryKey : "nwc_primary"; } }
        private string SettingsFile { get { return Path.Combine(AppDataDir(), ifc ? "ifc_export_tool.txt" : "nwc_export_tool.txt"); } }
        private string ReportFile { get { return Path.Combine(AppDataDir(), "logs", LogName + ".txt"); } }
        private string LogName { get { return ifc ? "ifc_export_debug" : "nwc_export_debug"; } }
        private bool Debugging { get { return find.Check("DebugCheck").IsChecked == true; } }
        // The views and the folder belong to a model, the settings to the user.
        private string ModelKey(string what) { return what + "@" + modelName.Replace('=', '-'); }

        public SingleExportWindow(UIApplication uiapp, bool ifc)
        {
            this.uiapp = uiapp;
            this.ifc = ifc;
            doc = uiapp.ActiveUIDocument.Document;
            modelName = McuNwc.SafePart(ModelStem(McuModel.ModelTitle(doc)));
            theme = new McuThemeState(uiapp, LoadGlobal())
            {
                ToolName = ToolName, Version = Version, Icon = "RevoBIM.Resources." + (ifc ? "IfcExport" : "NwcExport") + ".icon.png",
            };
            var standard = McuUi.StandardWindow("SingleExport.xaml", theme, () => busy);
            window = standard.Window;
            find = standard.Find;
            window.Title = ToolName;
            find.Text("ToolTitleText").Text = ToolName;
            McuUi.OwnToRevit(window, uiapp);
            progress = new McuProgressBar(window, find);
            find["IfcCard"].Visibility = ifc ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            find["NwcCard"].Visibility = ifc ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
            find["BackgroundCheck"].Visibility = find["IfcCard"].Visibility;
            find.Button("ExportButton").Content = "Export " + Format;

            saved = ReadKv(SettingsFile);
            Dictionary<string, string> start = MergeDefaults(saved, TemplateDefaults);
            start["export_ifc"] = start["export_nwc"] = "1";
            start[ViewsKey] = saved.Get(ModelKey(ViewsKey));
            start[PrimaryKey] = saved.Get(ModelKey(PrimaryKey));
            if (start[ViewsKey].Length == 0) start[ViewsKey] = start[PrimaryKey] = ActiveView();
            if (ifc)
            {
                ifcPanel = new McuIfcPanel(this);
                ifcPanel.Push(start);
                ifcPanel.Load(doc);
            }
            else
            {
                nwcPanel = new McuNwcPanel(this);
                nwcPanel.Push(start);
                nwcPanel.Load(doc);
            }

            find.Check("BackgroundCheck").IsChecked = AsBool(saved.Get("background"));
            find.Check("DebugCheck").IsChecked = AsBool(saved.Get("debug"));
            find.Check("DebugCheck").Click += McuUi.Safe(window, (s, a) => ShowDebug(true), theme, "debug mode");
            Wire("OpenDebugButton", OpenReport);
            ShowDebug(false);
            find.Box("FolderBox").Text = StartFolder();
            find.Box("FileNameBox").TextChanged += (s, a) =>
            {
                string name = find.Box("FileNameBox").Text;
                if (ifc) ifcPanel.Rename(name); else nwcPanel.Rename(name);
            };
            find.Box("FileNameBox").Text = modelName;
            Wire("ModelNameButton", () => find.Box("FileNameBox").Text = modelName);
            Wire("BrowseButton", () =>
            {
                string picked = PsUi.BrowseFolder(Folder, "Where should the " + Format + " go?");
                if (!string.IsNullOrEmpty(picked)) find.Box("FolderBox").Text = picked;
            });
            Wire("OpenFolderButton", OpenFolder);
            Wire("CancelButton", () => window.Close());
            Wire("ExportButton", Export);
            window.Closing += OnClosing;
            if (!ifc && !McuModel.NwcAvailable())
            {
                find["ExportButton"].IsEnabled = false;
                SetStatus("Install Autodesk's Navisworks exporter for this Revit to export NWC.");
            }
        }

        private void Wire(string name, Action action)
        {
            find.Button(name).Click += McuUi.Safe(window, (s, a) => action(), theme, name);
        }

        private void SetStatus(string text) { find.Text("StatusText").Text = text; }

        private string Folder { get { return find.Box("FolderBox").Text.Trim(); } }

        public void Show()
        {
            window.ShowDialog();
            // Modeless, and only once this window has let go of Revit.
            if (follow != null) follow.Start();
        }

        private string ActiveView()
        {
            var view = doc.ActiveView as View3D;
            return view != null && !view.IsTemplate ? McuModel.ElementName(view) : "";
        }

        private string StartFolder()
        {
            string folder = saved.Get(ModelKey("folder"));
            if (folder.Length > 0) return folder;
            try
            {
                if (!McuModel.IsCloud(doc) && doc.PathName.Length > 0) return Path.GetDirectoryName(doc.PathName) ?? "";
            }
            catch (Exception) { }
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        private void OpenFolder()
        {
            if (Directory.Exists(Folder)) Process.Start(new ProcessStartInfo(Folder) { UseShellExecute = true });
            else SetStatus("That folder does not exist yet. Export makes it.");
        }

        // ============================================================
        // debug mode
        // ============================================================
        private void ShowDebug(bool say)
        {
            find["OpenDebugButton"].Visibility = Debugging && LastReport().Length > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            if (say) SetStatus(Debugging ? "Debug mode on: each export keeps its own report" : "Debug mode off");
        }

        /// <summary>The newest report of this tool, from this session or an earlier one, or "".</summary>
        private string LastReport()
        {
            try
            {
                return Directory.GetFiles(Path.GetDirectoryName(ReportFile), LogName + "*.txt").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() ?? "";
            }
            catch (Exception) { return ""; }
        }

        private void OpenReport()
        {
            string path = LastReport();
            if (path.Length == 0) SetStatus("There is no report yet. Export first.");
            else Reveal(path);
        }

        private static void Reveal(string file) { Process.Start("explorer.exe", "/select,\"" + file + "\""); }

        /// <summary>The log of one export. In debug mode it has a file of its own and starts with the model and the views.</summary>
        private DebugReport NewReport(IEnumerable<string> views)
        {
            string path = ReportFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (Debugging) path = Path.Combine(Path.GetDirectoryName(path), LogName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", Inv) + ".txt");
            var debug = new DebugReport(true, file: path, title: ToolName + " v" + Version + ", add-in " + GetType().Assembly.GetName().Version);
            if (!Debugging) return debug;
            debug.Section("Revit and the model");
            debug.Values(McuModel.Environment(uiapp, doc));
            Dictionary<string, long> known = McuModel.ThreeDViews(doc);
            debug.Section("Views");
            foreach (string view in views.Where(known.ContainsKey))
            {
                debug.Values(McuModel.ViewFacts(doc, known[view]));
                debug.Line();
            }
            debug.Live = true;
            debug.Flush();
            return debug;
        }

        private string Journal()
        {
            try { return uiapp.Application.RecordingJournalFilename ?? ""; }
            catch (Exception) { return ""; }
        }

        private void OnClosing(object sender, CancelEventArgs args)
        {
            if (busy)
            {
                args.Cancel = true;
                return;
            }
            try { Save(Pull()); }
            catch (Exception error) { Log(ToolName + " settings: " + FormatException(error)); }
        }

        private Dictionary<string, string> Pull()
        {
            Dictionary<string, string> values = DefaultTemplate();
            return ifc ? ifcPanel.Pull(values) : nwcPanel.Pull(values);
        }

        private void Save(Dictionary<string, string> values)
        {
            string prefix = ifc ? "ifc_" : "nwc_";
            saved["settings_version"] = SettingsVersion.ToString(Inv);
            foreach (var pair in values.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal) && p.Key != ViewsKey && p.Key != PrimaryKey))
                saved[pair.Key] = pair.Value;
            saved[ModelKey(ViewsKey)] = values.Get(ViewsKey);
            saved[ModelKey(PrimaryKey)] = values.Get(PrimaryKey);
            saved[ModelKey("folder")] = Folder;
            saved["debug"] = BoolText(Debugging);
            saved["background"] = BoolText(find.Check("BackgroundCheck").IsChecked == true);
            WriteKv(SettingsFile, saved, "RevoBIM " + ToolName + " settings");
        }

        private void Export()
        {
            Dictionary<string, string> values = Pull();
            var (views, primary) = McuNwc.Normalise(SplitRetain(values.Get(ViewsKey)), values.Get(PrimaryKey));
            if (views.Count == 0)
            {
                McuUi.Tell(window, ToolName, "Tick at least one 3D view to export.", theme);
                return;
            }
            string folder = Folder;
            if (folder.Length == 0 || !Path.IsPathRooted(folder))
            {
                McuUi.Tell(window, ToolName, "Choose a folder to export to.", theme);
                return;
            }
            string name = find.Box("FileNameBox").Text.Trim();
            if (name.Length == 0) name = modelName;
            string extension = ifc ? McuIfc.Extension(values) : ".nwc";
            var planned = McuNwc.FileNames(name, views, primary);
            var existing = planned.Select(p => p.File + extension).Where(f => File.Exists(Path.Combine(folder, f))).ToList();
            if (existing.Count > 0 && !McuUi.Confirm(window, "Replace files", "Already in the folder, and replaced by this export:\n\n" +
                string.Join("\n", existing.Take(10)) + (existing.Count > 10 ? "\nand " + (existing.Count - 10) + " more" : ""),
                "Replace", "OrangeButton", theme)) return;
            Directory.CreateDirectory(folder);
            Save(values);
            if (ifc && find.Check("BackgroundCheck").IsChecked == true && InBackground(values, planned, folder)) return;
            Run(values, views, folder, name);
        }

        /// <summary>True when there is nothing more to do here: the export was handed to a second Revit, or the user backed out.</summary>
        private bool InBackground(Dictionary<string, string> values, List<(string View, string File)> planned, string folder)
        {
            var (found, missing) = McuNwc.Resolve(McuModel.ThreeDViews(doc), planned);
            var jobs = found.Select(f => new PsExport.Job(f.Id, f.View, McuModel.ToElementId(f.Id), f.File,
                                                          new Dictionary<string, string> { ["ifc"] = folder })).ToList();
            string why;
            IfxRun run = IfxRun.Plan(doc, jobs, McuIfc.Profile(doc, values), out why);
            if (run == null)
                return !McuUi.Confirm(window, "Background export", "This cannot be exported in the background: " + why +
                                      ".\n\nExport it in this Revit instead? Revit is busy until it is done.", "Export here", "GreenButton", theme);
            try
            {
                if (Debugging)
                {
                    DebugReport head = NewReport(found.Select(f => f.View));
                    head.Section("Background export");
                    run.Job.Profile["ifc.debug"] = "1";
                    run.ReportPath = head.Path;
                    run.ReportHead = string.Join("\n", head.Lines) + "\n";
                }
                follow = new PsIfcJobWindow(run, uiapp, theme.Resolved, outcome => { }) { ShowWhenDone = true };
            }
            catch (Exception)
            {
                run.Cancel();
                throw;
            }
            if (missing.Count > 0) McuUi.Tell(window, ToolName, "Not in this model, so not exported: " + string.Join(", ", missing), theme);
            window.Close();
            return true;
        }

        private void Run(Dictionary<string, string> values, List<string> views, string folder, string name)
        {
            List<(string View, string Path)> written;
            List<(string View, string Reason)> failures;
            var notes = new List<string>();
            SetStatus(Debugging ? "Reading the model for the debug report" : "");
            McuUi.Pump(window);
            DebugReport debug = NewReport(views);
            string journal = Journal();
            long from = I2rDebug.Length(journal);
            busy = true;
            find["BodyGrid"].IsEnabled = find["FooterBar"].IsEnabled = false;
            progress.Begin("Starting the " + Format + " export");
            string state = "fail";
            try
            {
                Action<double, string> step = (fraction, label) => progress.Update(fraction, label);
                if (ifc) (written, failures, notes) = McuOps.ExportIfc(uiapp, doc, values, folder, name, step, debug);
                else (written, failures) = McuOps.ExportNwc(uiapp, doc, values, folder, name, step, debug);
                state = failures.Count == 0 ? "ok" : written.Count > 0 ? "warn" : "fail";
            }
            catch (Exception error)
            {
                debug.Exception(Format + " export", FormatException(error));
                throw;
            }
            finally
            {
                if (debug.Live)
                {
                    debug.Section("Revit's journal, the lines that tell of trouble");
                    debug.Line(journal);
                    foreach (string line in I2rDebug.Journal(journal, from)) debug.Line("  " + line);
                }
                ShowDebug(false);
                busy = false;
                find["BodyGrid"].IsEnabled = find["FooterBar"].IsEnabled = true;
                progress.Finish(state == "ok" ? "Export finished" : state == "warn" ? "Finished, with views that failed" : "Nothing was exported", state);
                McuUi.BringToFront(window);
            }
            var text = new List<string>();
            if (written.Count > 0)
                text.Add("Written to " + folder + ":\n" + string.Join("\n", written.Take(12).Select(w => Path.GetFileName(w.Path) + "  (" + Size(w.Path) + ")")) +
                         (written.Count > 12 ? "\nand " + (written.Count - 12) + " more" : ""));
            if (failures.Count > 0)
                text.Add("Not exported:\n" + string.Join("\n", failures.Take(8).Select(f => f.View + ": " + f.Reason)));
            if (notes.Count > 0) text.Add(string.Join("\n\n", notes));
            if (failures.Count > 0 || debug.Live) text.Add((debug.Live ? "Debug report: " : "The full log is in ") + debug.Path);
            SetStatus(written.Count + " file(s) written" + (failures.Count > 0 ? ", " + failures.Count + " failed" : ""));
            var buttons = new List<McuButton> { new McuButton("Close", "", "BaseButton") };
            if (debug.Live) buttons.Add(new McuButton("Open debug report", "debug", "OrangeButton"));
            if (written.Count > 0) buttons.Add(new McuButton("Open folder", "folder", "GreenButton"));
            string answer = McuUi.Prompt(window, state == "ok" ? Format + " exported" : Format + " export", string.Join("\n\n", text), buttons, theme) as string;
            if (answer == "folder") Reveal(written[0].Path);
            else if (answer == "debug") Reveal(debug.Path);
        }

        private static string Size(string path)
        {
            try { return (new FileInfo(path).Length / 1048576.0).ToString("0.0", Inv) + " MB"; }
            catch (Exception) { return "size unknown"; }
        }
    }
}
