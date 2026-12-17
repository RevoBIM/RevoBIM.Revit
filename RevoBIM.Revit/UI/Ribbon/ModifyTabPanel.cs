using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using AW = Autodesk.Windows;

namespace RevoBIM.UI.Ribbon
{
    /// <summary>
    /// Three RevoBIM panels on Revit's Modify tab, each shown only for the selection it is for:
    ///
    /// - "RevoBIM" (Pro Sheets Exporter, Revision Manager): while a sheet or a view is selected -
    ///   in the Project Browser, a view placed on a sheet (a viewport counts as its view), or the
    ///   sheet's title block picked in the sheet view (that is how a sheet is selected on screen).
    /// - "Revisions" (Revision Manager alone): while a revision cloud is selected. Not shown beside
    ///   the "RevoBIM" panel, which already has the button.
    /// - "Nudge" (Nudge Up, Nudge Down): while model elements are selected.
    /// - "Electrical Wire" (Apply Wire Types, Re-Route Wires, Align Wire Ends): while a wire, an
    ///   electrical circuit, an electrical fixture or a lighting fixture is selected (built in App.cs).
    /// - "CAD Link" (Open CAD Link): while a linked CAD file (DWG, DXF, DGN...) is selected (built in App.cs).
    /// - "FAB Parts" (FAB Connect): while a fabrication ductwork part is selected (built in App.cs).
    ///
    /// With nothing selected, or anything else, all are hidden.
    ///
    /// Revit's API can only add panels to an add-in's own tab, so the panels are built on the
    /// RevoBIM tab with the normal API (App.cs builds "RevoBIM" and "Nudge"; Install builds
    /// "Revisions") and then moved across with AdWindows, the ribbon library Revit itself is
    /// built on. The buttons keep their command bindings through the move.
    ///
    /// Why this is more than flipping IsVisible on each selection: Revit rebuilds parts of the
    /// Modify tab as the selection changes (it becomes "Modify | Walls" and so on) and can put a
    /// panel back on show behind our back. So the wanted state is remembered and put back
    /// whenever a panel, the tab or the active tab changes, and again a moment after each
    /// selection change. The selection itself is read from SelectionChanged and, as a backup for
    /// a change that raises no event, from Idling.
    ///
    /// Nothing here may throw into Revit's startup. What it saw and did goes to
    /// %APPDATA%\RevoBIM\logs\modify_tab_panel.txt (rewritten each session) so one pasted log
    /// settles any "it showed when it should not have".
    /// </summary>
    public static class ModifyTabPanel
    {
        public const string PanelName = "RevoBIM";
        /// <summary>The "Nudge" panel (Nudge Up, Nudge Down) moved to the Modify tab alongside it.</summary>
        public const string NudgePanelName = "Nudge";
        /// <summary>The "Revisions" panel (Revision Manager alone) shown for a selected revision cloud.</summary>
        public const string CloudPanelName = "Revisions";
        /// <summary>The "Electrical Wire" panel (Apply Wire Types, Re-Route Wires, Align Wire Ends) shown for a wire, circuit or fixture.</summary>
        public const string WirePanelName = "Electrical Wire";
        /// <summary>The "CAD Link" panel (Open CAD Link) shown while a linked CAD file is selected.</summary>
        public const string CadPanelName = "CAD Link";
        /// <summary>The "FAB Parts" panel (FAB Connect) shown while a fabrication ductwork part is selected.</summary>
        public const string FabPanelName = "FAB Parts";
        /// <summary>The "CoordScape" panel (CoordScape) shown while a 3D view is the active view (and while a section box is selected).</summary>
        public const string BoxPanelName = "CoordScape";
        private const string ModifyTabId = "Modify";

        private static string ownTab;
        private static Dispatcher ui;
        private static AW.RibbonTab modify;
        private static AW.RibbonPanel sheetPanel;
        private static AW.RibbonPanel nudgePanel;
        private static AW.RibbonPanel cloudPanel;
        private static AW.RibbonPanel wirePanel;
        private static AW.RibbonPanel cadPanel;
        private static AW.RibbonPanel fabPanel;
        private static AW.RibbonPanel boxPanel;

        // What the current selection says each panel should do.
        private static bool wantSheet;
        private static bool wantNudge;
        private static bool wantCloud;
        private static bool wantWire;
        private static bool wantCad;
        private static bool wantFab;
        private static bool wantBox;
        private static string seenToken = "";
        private static bool applying;
        private static int settleLeft;
        private static DispatcherTimer settle;
        private static readonly Stopwatch idleClock = Stopwatch.StartNew();
        private static long idleLast;

        // The log is for diagnosis, not a trace of every click: the tab dumps are capped, "fix" lines
        // are limited per selection, and the file stops growing past 256 KB.
        private static int dumps;
        private const int MaxDumps = 10;
        private static int fixLogged;
        private static string lastKind = "";
        private const long MaxLogBytes = 262144;

        /// <summary>Move the panels now if the ribbon is ready, else once Revit has started. Never throws.</summary>
        public static void Install(UIControlledApplication app, string tabName)
        {
            ownTab = tabName;
            try
            {
                ui = Dispatcher.CurrentDispatcher;
                LogReset("RevoBIM Modify tab panels - " + BuildInfo());
                CreateCloudPanel(app, tabName);
                if (!Move())
                {
                    app.ControlledApplication.ApplicationInitialized += (sender, args) =>
                    {
                        if (sheetPanel == null)
                            Move();
                    };
                }
                app.SelectionChanged += OnSelectionChanged;
                app.Idling += OnIdling;
            }
            catch (Exception err)
            {
                Log("install failed: " + err);
            }
        }

        // ======================================================================
        // the Revisions panel
        // ======================================================================

        /// <summary>
        /// Build the "Revisions" panel (Revision Manager alone) on the RevoBIM tab, to be moved to the
        /// Modify tab with the others. A failure here only loses this panel.
        /// </summary>
        private static void CreateCloudPanel(UIControlledApplication app, string tabName)
        {
            try
            {
                RibbonPanel panel = app.CreateRibbonPanel(tabName, CloudPanelName);
                panel.AddItem(new PushButtonData(
                    "RevoBIM_RevisionManager_Cloud", "Revision\nManager", Assembly.GetExecutingAssembly().Location,
                    typeof(Commands.RevisionManagerCommand).FullName)
                {
                    ToolTip = "RevoBIM Revision Manager. Add, edit, reorder, merge and delete the project's revisions, " +
                              "with how many sheets use each one.\n\nOpens modeless, and picking a revision cloud in a " +
                              "view takes the list to its revision. Nothing is written until Apply.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("RevisionManager", 32),
                    Image = Icon("RevisionManager", 16),
                });
            }
            catch (Exception err)
            {
                Log("could not build the Revisions panel: " + err.Message);
            }
        }

        /// <summary>A tool's embedded ribbon icon (Resources\&lt;tool&gt;\icon.png), or null if it cannot be read.</summary>
        private static System.Windows.Media.Imaging.BitmapImage Icon(string tool, int size)
        {
            try
            {
                using (Stream stream = Assembly.GetExecutingAssembly()
                                               .GetManifestResourceStream("RevoBIM.Resources." + tool + ".icon.png"))
                {
                    if (stream == null) return null;
                    var image = new System.Windows.Media.Imaging.BitmapImage();
                    image.BeginInit();
                    image.StreamSource = stream;
                    image.DecodePixelWidth = size;
                    image.DecodePixelHeight = size;
                    image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ======================================================================
        // moving the panels across
        // ======================================================================

        private static bool Move()
        {
            try
            {
                AW.RibbonControl ribbon = AW.ComponentManager.Ribbon;
                if (ribbon == null)
                    return false;
                AW.RibbonTab own = ribbon.Tabs.FirstOrDefault(tab => tab.Id == ownTab);
                AW.RibbonTab found = ribbon.Tabs.FirstOrDefault(tab => tab.Id == ModifyTabId);
                if (own == null || found == null)
                    return false;
                AW.RibbonPanel sheet = own.Panels.FirstOrDefault(p => p.Source != null && p.Source.Title == PanelName);
                if (sheet == null)
                    return false;
                AW.RibbonPanel nudge = own.Panels.FirstOrDefault(p => p.Source != null && p.Source.Title == NudgePanelName);

                own.Panels.Remove(sheet);
                found.Panels.Add(sheet);
                sheet.IsVisible = false;
                sheetPanel = sheet;
                modify = found;

                // A failure with the Nudge panel must not stop the sheet/view panel working.
                try
                {
                    if (nudge != null)
                    {
                        own.Panels.Remove(nudge);
                        found.Panels.Add(nudge);
                        nudge.IsVisible = false;
                        nudgePanel = nudge;
                    }
                }
                catch (Exception err)
                {
                    Log("could not move the Nudge panel to the Modify tab: " + err);
                }

                // Likewise the Revisions panel.
                try
                {
                    AW.RibbonPanel cloud = own.Panels.FirstOrDefault(p => p.Source != null && p.Source.Title == CloudPanelName);
                    if (cloud != null)
                    {
                        own.Panels.Remove(cloud);
                        found.Panels.Add(cloud);
                        cloud.IsVisible = false;
                        cloudPanel = cloud;
                    }
                }
                catch (Exception err)
                {
                    Log("could not move the Revisions panel to the Modify tab: " + err);
                }

                // Likewise the Electrical Wire panel.
                try
                {
                    AW.RibbonPanel wire = own.Panels.FirstOrDefault(p => p.Source != null && p.Source.Title == WirePanelName);
                    if (wire != null)
                    {
                        own.Panels.Remove(wire);
                        found.Panels.Add(wire);
                        wire.IsVisible = false;
                        wirePanel = wire;
                    }
                }
                catch (Exception err)
                {
                    Log("could not move the Electrical Wire panel to the Modify tab: " + err);
                }

                // Likewise the CAD Link panel.
                try
                {
                    AW.RibbonPanel cad = own.Panels.FirstOrDefault(p => p.Source != null && p.Source.Title == CadPanelName);
                    if (cad != null)
                    {
                        own.Panels.Remove(cad);
                        found.Panels.Add(cad);
                        cad.IsVisible = false;
                        cadPanel = cad;
                    }
                }
                catch (Exception err)
                {
                    Log("could not move the CAD Link panel to the Modify tab: " + err);
                }

                // Likewise the FAB Parts panel.
                try
                {
                    AW.RibbonPanel fab = own.Panels.FirstOrDefault(p => p.Source != null && p.Source.Title == FabPanelName);
                    if (fab != null)
                    {
                        own.Panels.Remove(fab);
                        found.Panels.Add(fab);
                        fab.IsVisible = false;
                        fabPanel = fab;
                    }
                }
                catch (Exception err)
                {
                    Log("could not move the FAB Parts panel to the Modify tab: " + err);
                }

                // Likewise the CoordScape panel.
                try
                {
                    AW.RibbonPanel box = own.Panels.FirstOrDefault(p => p.Source != null && p.Source.Title == BoxPanelName);
                    if (box != null)
                    {
                        own.Panels.Remove(box);
                        found.Panels.Add(box);
                        box.IsVisible = false;
                        boxPanel = box;
                    }
                }
                catch (Exception err)
                {
                    Log("could not move the CoordScape panel to the Modify tab: " + err);
                }

                Watch(ribbon);
                Log("moved to the Modify tab, all hidden until a selection asks for them: RevoBIM panel" +
                    (nudgePanel != null ? ", Nudge panel" : " (Nudge panel not found)") +
                    (cloudPanel != null ? ", Revisions panel" : " (Revisions panel not found)") +
                    (wirePanel != null ? ", Electrical Wire panel" : " (Electrical Wire panel not found)") +
                    (cadPanel != null ? ", CAD Link panel" : " (CAD Link panel not found)") +
                    (fabPanel != null ? ", FAB Parts panel" : " (FAB Parts panel not found)") +
                    (boxPanel != null ? ", CoordScape panel" : " (CoordScape panel not found)"));
                DumpTabs("after the move");
                return true;
            }
            catch (Exception err)
            {
                Log("could not move the panels to the Modify tab: " + err);
                return false;
            }
        }

        /// <summary>Put the wanted state back whenever Revit touches the panels, the Modify tab or the active tab.</summary>
        private static void Watch(AW.RibbonControl ribbon)
        {
            try
            {
                foreach (AW.RibbonPanel panel in Panels())
                {
                    AW.RibbonPanel p = panel;
                    p.PropertyChanged += (sender, args) =>
                    {
                        if (!applying && args.PropertyName == "IsVisible" && p.IsVisible != Wanted(p))
                        {
                            // Revit does this several times per selection: the first few are enough for the log.
                            if (fixLogged++ < 2)
                                Log("fix: Revit set the " + NameOf(p) + " panel to " + (p.IsVisible ? "shown" : "hidden") +
                                    ", the selection wants it " + (Wanted(p) ? "shown" : "hidden") + " - put back");
                            Settle();
                        }
                    };
                }
                modify.PropertyChanged += (sender, args) => { if (!applying) Settle(); };
                ribbon.PropertyChanged += (sender, args) =>
                {
                    if (!applying && args.PropertyName == "ActiveTab")
                        Settle();
                };
            }
            catch (Exception err)
            {
                Log("could not watch the ribbon: " + err.Message);
            }
        }

        // ======================================================================
        // reading the selection
        // ======================================================================

        private static void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (sheetPanel == null)
                return;
            try
            {
                // When the sender gives no view, the idle check keeps in3D right.
                UIDocument open = (sender as UIApplication)?.ActiveUIDocument;
                if (open != null) in3D = Is3D(open);
                Decide(args.GetDocument(), args.GetSelectedElements(), "selection");
            }
            catch (Exception err)
            {
                Log("selection: could not read it: " + err.Message);
                wantSheet = false;
                wantNudge = false;
                wantCloud = false;
                wantWire = false;
                wantCad = false;
                wantFab = false;
                wantBox = false;
                Settle();
            }
        }

        /// <summary>
        /// Backup for a selection change that raises no SelectionChanged. Runs on Revit's idle,
        /// at most four times a second, and only does work when the selection is not what was
        /// last seen.
        /// </summary>
        private static void OnIdling(object sender, Autodesk.Revit.UI.Events.IdlingEventArgs args)
        {
            if (sheetPanel == null)
                return;
            long now = idleClock.ElapsedMilliseconds;
            if (now - idleLast < 250)
                return;
            idleLast = now;
            try
            {
                UIDocument uidoc = (sender as UIApplication)?.ActiveUIDocument;
                if (uidoc == null)
                {
                    if (seenToken != "none|0|0")
                        Decide(null, new List<ElementId>(), "idle: no document");
                    return;
                }
                ICollection<ElementId> ids = uidoc.Selection.GetElementIds();
                // Another view made active changes nothing selected, but may want the CoordScape panel or not.
                bool now3D = Is3D(uidoc);
                if (Token(uidoc.Document, ids) != seenToken || now3D != in3D)
                {
                    in3D = now3D;
                    Decide(uidoc.Document, ids, "idle");
                }
            }
            catch (Exception)
            {
                // Idling must never throw into Revit; the next selection event sets things right.
            }
        }

        /// <summary>The active view is a 3D view (not a template): CoordScape can show it.</summary>
        private static bool in3D;

        private static bool Is3D(UIDocument uidoc)
        {
            try
            {
                return uidoc != null && !uidoc.Document.IsFamilyDocument && uidoc.ActiveView is View3D view && !view.IsTemplate;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Token(Document doc, ICollection<ElementId> ids)
        {
            long sum = 0;
            foreach (ElementId id in ids.Take(2000))
                sum = unchecked(sum * 31 + id.Value);
            return (doc == null ? "none" : doc.Title) + "|" + ids.Count + "|" + sum;
        }

        /// <summary>
        /// Sort the selection: a sheet or view (Project Browser, or a viewport on a sheet) wants the
        /// RevoBIM panel; a revision cloud wants the Revisions panel (unless the RevoBIM panel, which has
        /// the same button, is already showing); a model element wants the Nudge panel; anything else
        /// wants none.
        /// </summary>
        private static void Decide(Document doc, ICollection<ElementId> ids, string source)
        {
            int sheets = 0, views = 0, viewports = 0, clouds = 0, models = 0, other = 0, wires = 0, cads = 0, fabs = 0, boxes = 0;
            var otherKinds = new List<string>();
            if (doc != null && ids != null)
            {
                foreach (ElementId id in ids.Take(500))
                {
                    Element element = doc.GetElement(id);
                    if (element == null) continue;
                    // Counted apart from the kinds below: a wire or fixture also wants the Nudge panel.
                    if (IsWireItem(element)) wires++;
                    // A linked CAD file wants the CAD Link panel, whatever else it counts as.
                    if (Tools.OpenCadLink.OclRevit.IsCadLink(element)) cads++;
                    // A fabrication ductwork part wants the FAB Parts panel (and the Nudge panel, as a model element).
                    if (IsFabDuct(element)) fabs++;
                    // A 3D view's section box wants the CoordScape panel.
                    if (IsSectionBox(element)) boxes++;
                    // A sheet, or its title block picked in the sheet view, counts as a sheet.
                    if (element is ViewSheet || IsSheetItem(element)) sheets++;
                    else if (element is Viewport) viewports++;
                    else if (element is RevisionCloud) clouds++;
                    else if (element is View view) { if (!view.IsTemplate) views++; else other++; }
                    else if (element.Category != null && element.Category.CategoryType == CategoryType.Model) models++;
                    else
                    {
                        other++;
                        // What it was, so a selection that should have counted can be seen in the log.
                        if (otherKinds.Count < 3)
                            otherKinds.Add(element.GetType().Name + " / " + (element.Category?.Name ?? "no category"));
                    }
                }
            }
            seenToken = Token(doc, ids ?? new List<ElementId>());

            // The sheet and view tools are for projects: not offered in the family editor.
            bool project = doc != null && !doc.IsFamilyDocument;
            bool wantedSheet = project && (sheets + views + viewports) > 0;
            bool wantedCloud = project && clouds > 0 && !wantedSheet;
            bool wantedNudge = models > 0;
            bool wantedWire = project && wires > 0;
            bool wantedCad = cads > 0;
            bool wantedFab = project && fabs > 0;
            bool wantedBox = project && (boxes > 0 || in3D);
            bool changed = wantedSheet != wantSheet || wantedNudge != wantNudge || wantedCloud != wantCloud || wantedWire != wantWire ||
                           wantedCad != wantCad || wantedFab != wantFab || wantedBox != wantBox;
            wantBox = wantedBox;
            wantFab = wantedFab;
            wantSheet = wantedSheet;
            wantNudge = wantedNudge;
            wantCloud = wantedCloud;
            wantWire = wantedWire;
            wantCad = wantedCad;

            // One line per different kind of selection, not per click.
            string kind = sheets + "/" + views + "/" + viewports + "/" + clouds + "/" + models + "/" + other + "/" + wires + "/" +
                          cads + "/" + fabs + "/" + boxes + "/" + in3D + "/" + string.Join(",", otherKinds);
            if (changed || kind != lastKind)
            {
                lastKind = kind;
                fixLogged = 0;
                Log(string.Format("{0}: sheets={1} views={2} viewports={3} revision clouds={4} model={5} other={6} wires/circuits/fixtures={12}{7} -> RevoBIM panel {8}, Revisions panel {9}, Nudge panel {10}, Electrical Wire panel {13}{11}",
                    source, sheets, views, viewports, clouds, models, other,
                    otherKinds.Count > 0 ? " [" + string.Join("; ", otherKinds) + "]" : "",
                    wantSheet ? "SHOWN" : "hidden", wantCloud ? "SHOWN" : "hidden", wantNudge ? "SHOWN" : "hidden",
                    doc == null ? "" : "  doc=" + doc.Title, wires, wantWire ? "SHOWN" : "hidden") +
                    "  | CAD links=" + cads + " -> CAD Link panel " + (wantCad ? "SHOWN" : "hidden") +
                    "  | FAB ducts=" + fabs + " -> FAB Parts panel " + (wantFab ? "SHOWN" : "hidden") +
                    "  | section boxes=" + boxes + ", 3D view=" + in3D + " -> CoordScape panel " + (wantBox ? "SHOWN" : "hidden"));
                if (changed && (wantSheet || wantNudge || wantCloud || wantWire || wantCad || wantFab || wantBox))
                    DumpTabs("when a panel is wanted");
            }
            Settle();
        }

        // ======================================================================
        // putting the wanted state on the ribbon
        // ======================================================================

        /// <summary>
        /// True for what stands for "the sheet" when it is picked in the drawing area: anything in the
        /// Sheets category, and the sheet's title block - the frame family you click to select the sheet
        /// itself in a sheet view.
        /// </summary>
        private static bool IsSheetItem(Element element)
        {
            try
            {
                if (element.Category == null)
                    return false;
                BuiltInCategory category = element.Category.BuiltInCategory;
                return category == BuiltInCategory.OST_Sheets || category == BuiltInCategory.OST_TitleBlocks;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// True for what the Electrical Wire panel is for: a wire, an electrical circuit, an
        /// electrical fixture or a lighting fixture.
        /// </summary>
        private static bool IsWireItem(Element element)
        {
            try
            {
                if (element is Autodesk.Revit.DB.Electrical.Wire || element is Autodesk.Revit.DB.Electrical.ElectricalSystem)
                    return true;
                if (element.Category == null)
                    return false;
                BuiltInCategory category = element.Category.BuiltInCategory;
                return category == BuiltInCategory.OST_Wire ||
                       category == BuiltInCategory.OST_ElectricalCircuit ||
                       category == BuiltInCategory.OST_ElectricalFixtures ||
                       category == BuiltInCategory.OST_LightingFixtures;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>True for a fabrication ductwork part (hangers are their own category and do not count).</summary>
        private static bool IsFabDuct(Element element)
        {
            try
            {
                return element is FabricationPart && element.Category != null &&
                       element.Category.BuiltInCategory == BuiltInCategory.OST_FabricationDuctwork;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>True for a 3D view's section box.</summary>
        private static bool IsSectionBox(Element element)
        {
            try
            {
                return element.Category != null && element.Category.BuiltInCategory == BuiltInCategory.OST_SectionBox;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The panels that were found and moved to the Modify tab.</summary>
        private static IEnumerable<AW.RibbonPanel> Panels()
        {
            return new[] { sheetPanel, nudgePanel, cloudPanel, wirePanel, cadPanel, fabPanel, boxPanel }.Where(panel => panel != null);
        }

        private static bool Wanted(AW.RibbonPanel panel)
        {
            if (ReferenceEquals(panel, fabPanel)) return wantFab;
            if (ReferenceEquals(panel, boxPanel)) return wantBox;
            if (ReferenceEquals(panel, cadPanel)) return wantCad;
            if (ReferenceEquals(panel, sheetPanel)) return wantSheet;
            if (ReferenceEquals(panel, cloudPanel)) return wantCloud;
            if (ReferenceEquals(panel, wirePanel)) return wantWire;
            return wantNudge;
        }

        private static string NameOf(AW.RibbonPanel panel)
        {
            if (ReferenceEquals(panel, fabPanel)) return FabPanelName;
            if (ReferenceEquals(panel, boxPanel)) return BoxPanelName;
            if (ReferenceEquals(panel, cadPanel)) return CadPanelName;
            if (ReferenceEquals(panel, sheetPanel)) return PanelName;
            if (ReferenceEquals(panel, cloudPanel)) return CloudPanelName;
            if (ReferenceEquals(panel, wirePanel)) return WirePanelName;
            return NudgePanelName;
        }

        /// <summary>Apply now, and again a moment later: Revit finishes changing the tab after the event.</summary>
        private static void Settle()
        {
            Apply();
            try
            {
                settleLeft = 3;
                if (settle == null)
                {
                    settle = new DispatcherTimer(DispatcherPriority.ApplicationIdle, ui ?? Dispatcher.CurrentDispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(150),
                    };
                    settle.Tick += (sender, args) =>
                    {
                        Apply();
                        if (--settleLeft <= 0)
                            settle.Stop();
                    };
                }
                if (!settle.IsEnabled)
                    settle.Start();
            }
            catch (Exception)
            {
            }
        }

        private static void Apply()
        {
            if (applying)
                return;
            applying = true;
            try
            {
                foreach (AW.RibbonPanel panel in Panels())
                {
                    if (panel.IsVisible != Wanted(panel))
                        panel.IsVisible = Wanted(panel);
                }
            }
            catch (Exception err)
            {
                Log("could not set a panel: " + err.Message);
            }
            finally
            {
                applying = false;
            }
        }

        // ======================================================================
        // the log
        // ======================================================================

        /// <summary>Which build this is: add-in version, build date, and the DLL it was loaded from.</summary>
        private static string BuildInfo()
        {
            try
            {
                string path = Assembly.GetExecutingAssembly().Location;
                return "add-in " + Commands.AboutCommand.Version + ", built " + Commands.AboutCommand.ReleaseDate +
                       ", " + path + " (" + File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss") + ")";
            }
            catch (Exception)
            {
                return "add-in " + Commands.AboutCommand.Version;
            }
        }

        /// <summary>Every ribbon tab with the flags that decide where a panel can show, and which hold our panels.</summary>
        private static void DumpTabs(string why)
        {
            if (dumps >= MaxDumps)
                return;
            dumps++;
            try
            {
                AW.RibbonControl ribbon = AW.ComponentManager.Ribbon;
                if (ribbon == null) return;
                var text = new StringBuilder("tabs (" + why + "), active=" + (ribbon.ActiveTab?.Id ?? "?") + ":");
                foreach (AW.RibbonTab tab in ribbon.Tabs)
                {
                    bool ours = Panels().Any(panel => tab.Panels.Contains(panel));
                    if (!tab.IsVisible && !tab.IsContextualTab && !ours) continue; // the hidden ordinary tabs are noise
                    text.Append("\n    ").Append(tab.Id).Append(" \"").Append(tab.Title).Append("\" contextual=").Append(tab.IsContextualTab)
                        .Append(" merged=").Append(tab.IsMergedContextualTab).Append(" visible=").Append(tab.IsVisible)
                        .Append(" active=").Append(tab.IsActive).Append(" panels=").Append(tab.Panels.Count)
                        .Append(ours ? "  <- holds RevoBIM panels (" +
                                       string.Join(", ", Panels().Select(panel => NameOf(panel) + " visible=" + panel.IsVisible)) + ")" : "");
                }
                Log(text.ToString());
            }
            catch (Exception err)
            {
                Log("tabs: could not list them: " + err.Message);
            }
        }

        private static string LogPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                "RevoBIM", "logs", "modify_tab_panel.txt");
        }

        private static void LogReset(string first)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath()));
                File.WriteAllText(LogPath(), first + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        private static void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath()));
                var info = new FileInfo(LogPath());
                if (info.Exists && info.Length > MaxLogBytes)
                    return;
                File.AppendAllText(LogPath(), DateTime.Now.ToString("HH:mm:ss") + "  " + text + "\n",
                                   new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
