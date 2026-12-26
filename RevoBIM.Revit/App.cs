using System;
using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace RevoBIM
{
    /// <summary>Entry point: builds the RevoBIM ribbon tab when Revit starts.</summary>
    public class App : IExternalApplication
    {
        private const string TabName = "RevoBIM";
        private const string ExtendButtonId = UI.Extend3D.ExtSettingsWindow.ToolButtonId;

        public Result OnStartup(UIControlledApplication app)
        {
            // A second Revit started to export an IFC in the background (Tools\IfcExport): no ribbon and no tools, only that job.
            if (Tools.IfcExport.IfxWorker.IsWorker())
            {
                Tools.IfcExport.IfxWorker.Start(app);
                return Result.Succeeded;
            }

            // And one started by the RevoBIM IFC Converter app (Tools\IfcToRevit), in the same way.
            if (Tools.IfcToRevit.I2rWorker.IsWorker())
            {
                Tools.IfcToRevit.I2rWorker.Start(app);
                return Result.Succeeded;
            }

            // And one started by the RevoBIM Night Shift app (Tools\NightShift): opens a model, runs its routines and ends.
            if (Tools.NightShift.NsWorker.IsWorker())
            {
                Tools.NightShift.NsWorker.Start(app);
                return Result.Succeeded;
            }

            // A wake-up of the Night Shift app: an ordinary Revit with the ribbon, which also opens the wake-up's models once it has loaded.
            if (Tools.NightShift.NsWake.IsWake())
            {
                try { Tools.NightShift.NsWake.Start(app); }
                catch (Exception) { /* Revit still opens as usual */ }
            }

            try { app.CreateRibbonTab(TabName); } catch (Exception) { /* tab already exists */ }

            // Addin Manager's dockable pane: Revit only accepts a registration while it is starting up.
            UI.AddinManager.AmDock.Register(app);
            // Family Viewer's dockable pane, for the same reason: an empty host the ribbon button fills.
            UI.FamilyViewer.FvDock.Register(app);
            // Family Catalogue's docked panel, for the same reason: hidden until its large window's "Docked app" button.
            UI.FamilyCatalogue.FcDockPane.Register(app);
            // Cloud Manager's docked pane, for the same reason; it also puts the last zone back when a project opens.
            UI.CloudManager.CmgDock.Register(app);
            // Table Gen's sync on open: tables set to Auto Sync are drawn again when a project opens and their Excel range has changed.
            try
            {
                Tools.TableGen.TgAutoSync.Notify = UI.TableGen.TgToast.Show;
                Tools.TableGen.TgAutoSync.Register(app);
            }
            catch (Exception) { /* the tool still works from its button */ }

            string dll = Assembly.GetExecutingAssembly().Location;

            // --- Coordination (pyRevit: Coordination.panel). Routines is a dropdown that will collect
            //     the routine tools as they are converted; RevoBIM Arcade is its first member.
            // --- Annotation (pyRevit: Annotation.panel): the first panel on the tab, as in pyRevit.
            RibbonPanel annotation = app.CreateRibbonPanel(TabName, "Annotation");
            var annotationTools = new PulldownButtonData("RevoBIM_AnnotationTools", "Annotation\nTools")
            {
                ToolTip = "Annotation tools: Number Sequencer, Tag All, Bulk Rename and Sheet Name Push.",
                LargeImage = Icon("AnnotationToolsFolder", 32),
                Image = Icon("AnnotationToolsFolder", 16),
            };
            var annotationToolsButton = annotation.AddItem(annotationTools) as PulldownButton;
            annotationToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_NumberSequencer", "Number\nSequencer", dll, typeof(Commands.NumberSequencerCommand).FullName)
            {
                ToolTip = "RevoBIM Number Sequencer - number duct and pipe systems into a parameter you choose, branches first then on up the main. " +
                          "Sequencer tab: tab-select or pick systems. System Selector tab: every duct or pipe system in the active view, ordered in a " +
                          "table (drag to re-order), isolated with their tags and coloured to match the list, then Run. Revit stays usable while it is open.",
                LargeImage = Icon("NumberSequencer", 32),
                Image = Icon("NumberSequencer", 16),
            });
            // Tag All (pyRevit: Tag All.pushbutton): tag every family or room across one view or many.
            annotationToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_TagAll", "Tag All", dll, typeof(Commands.TagAllCommand).FullName)
            {
                ToolTip = "Tag every family or room across one view or many. Pick categories, families and types, choose the tag for each, " +
                          "set the offset, leader and elbow, and place them in one run. Works on linked models as well as this one.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("TagAll", 32),
                Image = Icon("TagAll", 16),
            });

            RibbonPanel coordination = app.CreateRibbonPanel(TabName, "Coordination");
            var findInView = new PushButtonData(
                "RevoBIM_FindInView", "Find in\nView", dll, typeof(Commands.FindInViewCommand).FullName)
            {
                ToolTip = "Select one or more elements, then pick the view you want them in. Narrow the list by view " +
                          "type and by keyword - the search covers the view name, type, sheet and scale at once. " +
                          "Show Me opens the view and zooms to the selection. If the selection is already drawn in " +
                          "the plan you are in, it just zooms there. With nothing selected, type an element id.",
                LargeImage = Icon("FindInView", 32),
                Image = Icon("FindInView", 16),
            };
            // Dropdowns come first on a panel; Find in View is added after them (below Routines).

            // Match Offset (pyRevit: Match Offset.pulldown): take the bottom, middle or top offset off one element and put the
            // elements clicked next on the same offset. Bottom, Middle and Top open no window; give them keyboard shortcuts.
            // Routines holds the Match Offset commands (a dropdown cannot sit inside another dropdown).
            var routines = new PulldownButtonData("RevoBIM_Routines", "Routines")
            {
                ToolTip = "Routine tools.",
                LargeImage = Icon("Routines", 32),
                Image = Icon("Routines", 16),
            };
            var routinesButton = coordination.AddItem(routines) as PulldownButton;
            var matchOffsetButton = routinesButton;
            if (matchOffsetButton != null)
            {
                matchOffsetButton.AddPushButton(new PushButtonData(
                    "RevoBIM_MatchOffsetBottom", "Match Offset Bottom", dll, typeof(Commands.MatchOffsetBottomCommand).FullName)
                {
                    ToolTip = "Match Offset Bottom. First click takes the bottom offset off an element; every click after it puts that " +
                              "element's bottom on the same offset. Escape finishes. Give it a keyboard shortcut and the whole tool is keys, click, click.",
                    Image = Icon("MatchOffsetBottom", 16),
                    LargeImage = Icon("MatchOffsetBottom", 24),
                });
                matchOffsetButton.AddPushButton(new PushButtonData(
                    "RevoBIM_MatchOffsetMiddle", "Match Offset Middle", dll, typeof(Commands.MatchOffsetMiddleCommand).FullName)
                {
                    ToolTip = "Match Offset Middle. First click takes the middle offset off an element; every click after it puts that " +
                              "element's middle on the same offset. Escape finishes. Give it a keyboard shortcut and the whole tool is keys, click, click.",
                    Image = Icon("MatchOffsetMiddle", 16),
                    LargeImage = Icon("MatchOffsetMiddle", 24),
                });
                matchOffsetButton.AddPushButton(new PushButtonData(
                    "RevoBIM_MatchOffsetTop", "Match Offset Top", dll, typeof(Commands.MatchOffsetTopCommand).FullName)
                {
                    ToolTip = "Match Offset Top. First click takes the top offset off an element; every click after it puts that " +
                              "element's top on the same offset. Escape finishes. Give it a keyboard shortcut and the whole tool is keys, click, click.",
                    Image = Icon("MatchOffsetTop", 16),
                    LargeImage = Icon("MatchOffsetTop", 24),
                });
                matchOffsetButton.AddPushButton(new PushButtonData(
                    "RevoBIM_MatchOffsetSlope", "Match Offset Slope", dll, typeof(Commands.MatchOffsetSlopeCommand).FullName)
                {
                    ToolTip = "Match Offset Slope. First click takes the fall and elevation off a main; every click after it puts a branch run " +
                              "on that fall and lands it on the main's centreline where the two cross in plan, then trims and fits it. " +
                              "For connecting an existing drainage run into a main.",
                    Image = Icon("MatchOffsetSlope", 16),
                    LargeImage = Icon("MatchOffsetSlope", 24),
                });
                matchOffsetButton.AddPushButton(new PushButtonData(
                    "RevoBIM_MatchOffsetSettings", "Match Offset Settings", dll, typeof(Commands.MatchOffsetSettingsCommand).FullName)
                {
                    ToolTip = "Rounding, what can be picked, how results are reported, and a one press mapping of the commands onto keyboard shortcuts.",
                    AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                    Image = Icon("MatchOffsetSettings", 16),
                    LargeImage = Icon("MatchOffsetSettings", 24),
                });
            }

            // Model Tools: tools that change and check the model geometry - 3D Align, 3D Extend, MEP Link, Service Spacing,
            // System Offset and Clash Analysis, each group after a separator (a dropdown cannot sit inside another dropdown).
            var modelTools = new PulldownButtonData("RevoBIM_ModelTools", "Model\nTools")
            {
                ToolTip = "Tools that change and check the geometry of the model: 3D Align, 3D Extend, MEP Link (Riser Link, Corner Link, " +
                          "Centreline Snap), Service Spacing, System Offset (Offset Break, Click System, Clash Offset), Clash Analysis " +
                          "and Unhide in View.",
                LargeImage = Icon("ModelToolsFolder", 32),
                Image = Icon("ModelToolsFolder", 16),
            };
            var modelToolsButton = coordination.AddItem(modelTools) as PulldownButton;
            if (modelToolsButton != null)
            {
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_Align3D", "3D Align", dll, typeof(Commands.Align3DCommand).FullName)
                {
                    ToolTip = "Centre one pipe, duct, cable tray or conduit on another, in plan.\n\n" +
                              "Click a vertical, then: another vertical is centred on it in X and Y; a horizontal has its centreline " +
                              "run through the vertical's centre. Click a horizontal, then a vertical: the vertical moves onto the " +
                              "horizontal's centreline. Nothing changes height or fall. Pre-select the first element to skip the " +
                              "first click. Keeps going until Escape.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("Align3D", 32),
                    Image = Icon("Align3D", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_Align3DSettings", "3D Align Settings", dll, typeof(Commands.Align3DSettingsCommand).FullName)
                {
                    ToolTip = "3D Align settings: keep going or stop after one, when the results window shows, what to do when " +
                              "Revit will not move an element with its connections, the largest move allowed, and the theme.",
                    AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                    LargeImage = Icon("Align3DSettings", 32),
                    Image = Icon("Align3DSettings", 16),
                });

                // 3D Extend (pyRevit: 3D Extend Tools.pulldown) and its settings.
                modelToolsButton.AddSeparator();
                modelToolsButton.AddPushButton(new PushButtonData(
                    ExtendButtonId, "3D Extend", dll, typeof(Commands.Extend3DCommand).FullName)
                {
                    ToolTip = "Extends cable trays, pipes or ducts up or down onto another run.\n\nSelect the runs you want to extend - all of one " +
                              "category - then run the tool and click the run you want them to reach. Each source is trimmed to the point where " +
                              "the two centrelines cross in plan, and a branch is modelled with a bend landing on the target's centreline.\n\n" +
                              "Pipes and ducts get a tee where the crossing falls inside the target. If the target stops short of the crossing it " +
                              "is brought out to meet the branch and joined with a bend instead. Cable trays can be connected with no fitting.\n\n" +
                              "Angles are set in 3D Extend Settings.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("Extend3D", 32),
                    Image = Icon("Extend3D", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    UI.Extend3D.ExtSettingsWindow.SettingsButtonId, "3D Extend Settings", dll, typeof(Commands.Extend3DSettingsCommand).FullName)
                {
                    ToolTip = "Settings for 3D Extend: drop angle for cable trays, pipes and ducts, whether a tray branch is connected into the " +
                              "tray system, shoe or tee for ducts, and the Revit keyboard shortcuts for both buttons.",
                    AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                    LargeImage = Icon("Extend3DSettings", 32),
                    Image = Icon("Extend3DSettings", 16),
                });

                // MEP Link (pyRevit: MEP Link.pulldown). A dropdown cannot sit inside another, so its four buttons follow a separator.
                modelToolsButton.AddSeparator();
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_MepRiserLink", "Riser Link", dll, typeof(Commands.MepRiserLinkCommand).FullName)
                {
                    ToolTip = "Link two level runs on the same X-Y line at different elevations.\n\nOpens no window: it reads the saved settings " +
                              "and goes straight to the picks, so a keyboard shortcut makes it keys, click, click. Settings are behind Link Settings.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("MepLinkRiser", 32),
                    Image = Icon("MepLinkRiser", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_MepCornerLink", "Corner Link", dll, typeof(Commands.MepCornerLinkCommand).FullName)
                {
                    ToolTip = "Link two runs at any rotation, slope or level, working out the route.\n\nOpens no window: it reads the saved settings " +
                              "and goes straight to the picks, so a keyboard shortcut makes it keys, click, click. Settings are behind Link Settings.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("MepLinkCorner", 32),
                    Image = Icon("MepLinkCorner", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_MepCentrelineSnap", "Centreline Snap", dll, typeof(Commands.MepCentrelineSnapCommand).FullName)
                {
                    ToolTip = "Rotate an element parallel to another and set it on its centreline.\n\nOpens no window: it reads the saved settings " +
                              "and goes straight to the picks, so a keyboard shortcut makes it keys, click, click. Settings are behind Link Settings.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("MepLinkSnap", 32),
                    Image = Icon("MepLinkSnap", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_MepLinkSettings", "Link Settings", dll, typeof(Commands.MepLinkSettingsCommand).FullName)
                {
                    ToolTip = "Settings for Riser Link, Corner Link and Centreline Snap. The one window in the set: everything else is a " +
                              "windowless command that reads what is set here, so it can be driven from a keyboard shortcut.",
                    AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                    LargeImage = Icon("MepLinkSettings", 32),
                    Image = Icon("MepLinkSettings", 16),
                });

                // Service Spacing (pyRevit: Service Spacing.pulldown) and its settings.
                modelToolsButton.AddSeparator();
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_ServiceSpacing", "Service Spacing", dll, typeof(Commands.ServiceSpacingCommand).FullName)
                {
                    ToolTip = "Space the selected services centre to centre.\n\nCentre to centre = half width + half width + clear gap + insulation, " +
                              "rounded up to the nearest 5mm. Services default to 75mm clear edge to edge, cable trays to 50mm, and trunking to 70mm " +
                              "against anything else. Part of the selection sitting more than 60mm above or below the rest is spaced as its own row.\n\n" +
                              "Runs straight off the current selection with no window and no prompts. With nothing selected it asks for the services - " +
                              "press Return to finish.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("ServiceSpacing", 32),
                    Image = Icon("ServiceSpacing", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_ServiceSpacingSettings", "Service Spacing Settings", dll, typeof(Commands.ServiceSpacingSettingsCommand).FullName)
                {
                    ToolTip = "Clear gaps, rounding, insulation, the spacing axis, the anchor and what travels with each service. Written to " +
                              "%APPDATA%\\RevoBIM\\service_spacing.txt; every later run uses them.",
                    AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                    LargeImage = Icon("ServiceSpacingSettings", 32),
                    Image = Icon("ServiceSpacingSettings", 16),
                });

                // System Offset Tools (pyRevit: System Offset Tools.pulldown): four windowless commands and their settings.
                modelToolsButton.AddSeparator();
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_SystemOffset", "System Offset", dll, typeof(Commands.SystemOffsetCommand).FullName)
                {
                    ToolTip = "Two clicks and a run is offset. Click the start of the offset on a pipe, duct, cable tray or conduit, then click the " +
                              "end. A prompt offers the distance and four directions; the middle length moves across at that distance and the four " +
                              "bends take elbow fittings from the element's own type. Select several parallel runs first to offset them together.\n\n" +
                              "No window before the picks, so it can be bound to a key in View > User Interface > Keyboard Shortcuts. Escape finishes.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("SystemOffset", 32),
                    Image = Icon("SystemOffset", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_OffsetBreak", "Offset Break", dll, typeof(Commands.OffsetBreakCommand).FullName)
                {
                    ToolTip = "Two clicks and a run steps onto a new line. Click where the break starts on a pipe, duct, cable tray or conduit, then " +
                              "click where to cut it. The prompt offers the distance and four directions, the same as System Offset, and the same " +
                              "settings drive both.\n\nThe run does not come back: it is cut at the second click, the piece between the clicks steps " +
                              "across on two bends, and whatever lies beyond the cut stays exactly where it was. Escape finishes.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("OffsetBreak", 32),
                    Image = Icon("OffsetBreak", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_ClickSystem", "Click System", dll, typeof(Commands.ClickSystemCommand).FullName)
                {
                    ToolTip = "Route a service by clicking. Click a pipe, duct, cable tray or conduit, then click where it should go: the run carries " +
                              "on to the corner, a bend goes in, and a new length runs out to the click. Every click after that adds another bend " +
                              "and another length. Set Up / Set Down take the run up or down at the next click.\n\nThe new lengths are copied from " +
                              "the run itself, so size, type, system, insulation, level and workset all come across. Escape reopens the prompt; " +
                              "Finish ends it.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("ClickSystem", 32),
                    Image = Icon("ClickSystem", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_ClashOffset", "Clash Offset", dll, typeof(Commands.ClashOffsetCommand).FullName)
                {
                    ToolTip = "Jog services around whatever is in the way. Select the services and the things to avoid together and press the " +
                              "button, or select nothing and it asks: the services, then what is in the way in this model, then in a link.\n\n" +
                              "A column is gone round, a beam is gone under, and a preference that costs far more than the alternative is given " +
                              "up for the shorter way. It shows what it worked out before it writes anything, and the direction can be overruled per clash.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("ClashOffset", 32),
                    Image = Icon("ClashOffset", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_SystemOffsetSettings", "System Offset Settings", dll, typeof(Commands.SystemOffsetSettingsCommand).FullName)
                {
                    ToolTip = "How far System Offset and Offset Break offset by default (a multiple of the service's width) and the bend angle, " +
                              "and the dark or light theme. Saved to %APPDATA%\\RevoBIM\\system_offset.txt and used by every later run.",
                    AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                    LargeImage = Icon("SystemOffsetSettings", 32),
                    Image = Icon("SystemOffsetSettings", 16),
                });

                // Clash Analysis (pyRevit: ClashAnalysis.pushbutton).
                modelToolsButton.AddSeparator();
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_ClashAnalysis", "Clash Analysis", dll, typeof(Commands.ClashAnalysisCommand).FullName)
                {
                    ToolTip = "Clash review for host and linked models. Build clash tests from categories and families (Set A vs Set B), save them " +
                              "to run again, count the clashes, place a clash family centred on each intersection with an \"A-vs-B\" comment, group " +
                              "them per floor as CLASH-<Year>_<Month>_<Day>_<Hour>-<Minute>_<Level>-<Clash name> (skipping clashes already marked) " +
                              "on a chosen workset (or create Z_BIM_Clash_Sphere), run on the whole project or the current view, schedule them in " +
                              "BIM_Clash Analysis Schedule, then review, re-workset or delete those groups. Opens modeless.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("ClashAnalysis", 32),
                    Image = Icon("ClashAnalysis", 16),
                });

                // Unhide in View (pyRevit: Unhide in View.pushbutton), moved here from Routines in 1.2.0.
                modelToolsButton.AddSeparator();
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_UnhideInView", "Unhide in View", dll, typeof(Commands.UnhideInViewCommand).FullName)
                {
                    ToolTip = "Lists every element hidden in the open view (Hide in View > Elements) and every category hidden in it. " +
                              "Open the Views drawer and tick more views to scan them too. Tick elements, categories or whole views " +
                              "and Unhide. Follows the view open in Revit. Modeless - Revit stays usable while it is open.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("UnhideInView", 32),
                    Image = Icon("UnhideInView", 16),
                });
            }

            // Open CAD Link (new, after RushForth Tools): opens the selected CAD links' files. In Model Tools since add-in 0.147.0.
            // Also on the Modify tab while a CAD link is selected ("CAD Link" panel, below) and, on 2025+, in the right-click menu.
            string openCadLinkTip = "Open the file behind each selected CAD link (DWG, DXF, DGN...) in the app Windows has for it, " +
                                    "each file once. With no CAD link selected, pick one. Ctrl + click shows the files in File Explorer " +
                                    "instead. Relative, network and Desktop Connector paths are followed; a missing file, an import or " +
                                    "a cloud-only link is explained, with the paths to copy.";
            string openCadFolderTip = "Open File Explorer at the folder of each selected CAD link's file (DWG, DXF, DGN...), with the " +
                                      "file selected; one window per folder. With no CAD link selected, pick one. The same paths are " +
                                      "followed as Open CAD Link; a missing file offers the nearest folder that is there.";
            string updateCadLinkTip = "Reload the file behind each selected CAD link (DWG, DXF, DGN...) from where it is stored, " +
                                      "as Manage Links > Reload does, keeping graphic overrides; each link once however many " +
                                      "of its instances are selected. With no CAD link selected, pick one. An import, or a file " +
                                      "that is not there, is explained.";
            if (modelToolsButton != null)
            {
                modelToolsButton.AddSeparator();
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_OpenCadLink", "Open CAD Link", dll, typeof(Commands.OpenCadLinkCommand).FullName)
                {
                    ToolTip = openCadLinkTip,
                    AvailabilityClassName = typeof(Commands.OpenCadLinkAvailability).FullName,
                    LargeImage = Icon("OpenCadLink", 32),
                    Image = Icon("OpenCadLink", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_OpenCadFolder", "Open CAD File Folder", dll, typeof(Commands.OpenCadFileFolderCommand).FullName)
                {
                    ToolTip = openCadFolderTip,
                    AvailabilityClassName = typeof(Commands.OpenCadLinkAvailability).FullName,
                    LargeImage = Icon("OpenCadFolder", 32),
                    Image = Icon("OpenCadFolder", 16),
                });
                modelToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_UpdateCadLink", "Update CAD Link", dll, typeof(Commands.UpdateCadLinkCommand).FullName)
                {
                    ToolTip = updateCadLinkTip,
                    AvailabilityClassName = typeof(Commands.OpenCadLinkAvailability).FullName,
                    LargeImage = Icon("UpdateCadLink", 32),
                    Image = Icon("UpdateCadLink", 16),
                });
            }

            if (routinesButton != null)
            {
                routinesButton.AddSeparator();
                annotation.AddItem(new PushButtonData(
                    "RevoBIM_BulkRename", "Bulk\nRename", dll, typeof(Commands.BulkRenameCommand).FullName)
                {
                    ToolTip = "Select views, sheets, schedules or families in the Project Browser, then run this to " +
                              "find and replace, add a prefix or add a suffix, with a live preview. Nothing is " +
                              "written until Apply.\n\nAlso on the right-click menu when several Project Browser " +
                              "items are selected.",
                    AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                    LargeImage = Icon("BulkRename", 32),
                    Image = Icon("BulkRename", 16),
                });
                annotationToolsButton?.AddPushButton(new PushButtonData(
                    "RevoBIM_SheetNamePush", "Sheet Name\nPush", dll, typeof(Commands.SheetNamePushCommand).FullName)
                {
                    ToolTip = "Browse, edit and stamp sheets in one window.\n\nTick sheets, click a row to highlight, Ctrl+click to add to " +
                              "the selection, Shift+click for a range. Double-click a sheet number or name to edit it; edits stage in orange " +
                              "and are only written when Apply Edits is pressed. Sheet numbers already in use are flagged red, with a filter " +
                              "to isolate them.\n\nFind & Replace and Prefix / Suffix stage changes the same way, on the ticked sheets (or " +
                              "everything shown if none are ticked).\n\nPush splits each Sheet Name on \"_\" and writes the three segments to " +
                              "the target parameters set behind the gear icon - BGL_Sheet Title 1 / 2 / 3 by default. The chosen text format " +
                              "is remembered between runs.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("SheetNamePush", 32),
                    Image = Icon("SheetNamePush", 16),
                });
                routinesButton.AddPushButton(new PushButtonData(
                    "RevoBIM_Arcade", "RevoBIM\nArcade", dll, typeof(Commands.ArcadeCommand).FullName)
                {
                    ToolTip = "Opens the RevoBIM Arcade: Pacman, Tetris and more.\n\n" +
                              "The arcade is its own Windows program, so it keeps playing while a tool is working " +
                              "and keeps playing if Revit is closed. Revit only starts it. It opens the game you " +
                              "starred as your default, or the game picker.\n\n" +
                              "Three slow clicks on the RevoBIM logo of any RevoBIM tool open it too.",
                    AvailabilityClassName = typeof(Commands.AlwaysAvailability).FullName,
                    Image = Icon("Arcade", 16),
                    LargeImage = Icon("Arcade", 24),
                });
            }

            coordination.AddItem(findInView);

            // CoordScape (new): the active 3D view live in the RevoBIM Revit Viewer, as Enscape does. Press again to update.
            // Also on the Modify tab while a section box is selected ("CoordScape" panel, below).
            string coordScapeTip = "Shows the active 3D view in the RevoBIM Revit Viewer, as it is shown here: hidden categories and elements, filters, " +
                                   "the section box, the phase and links are kept. Walk, orbit, cut and measure in the viewer while you work in Revit.\n\n" +
                                   "Press again (or the update button beside the model in the viewer) after changing the model or the view: only the parts " +
                                   "with changes are sent again, so an update takes seconds. The viewer also moves to Revit's camera.\n\n" +
                                   "AUTO SYNC, at the top right of the viewer, sends every change by itself. The section box is drawn in the viewer: " +
                                   "click its outline and pull a face, and Revit's section box moves with it (the only change made to the model).";
            coordination.AddItem(new PushButtonData(
                "RevoBIM_CoordScape", "CoordScape", dll, typeof(Commands.CoordScapeCommand).FullName)
            {
                ToolTip = coordScapeTip,
                LargeImage = Icon("CoordScape", 32),
                Image = Icon("CoordScape", 16),
            });

            // Markup to RVT (new): sends plans to its own app (RevoBIM.MarkupToRvt), and holds the stage 0 builder test. Not in installer\tools.txt until it is a tool.
            coordination.AddItem(new PushButtonData(
                "RevoBIM_MarkupToRvt", "Markup\nto RVT", dll, typeof(Commands.MarkupToRvtCommand).FullName)
            {
                ToolTip = "In progress. Sends the plans you tick to the Markup to RVT app, as they look now, with their grids and rooms and the project's systems, types and families. " +
                          "Plans selected in the Project Browser are ticked for you. Nothing in the model is changed.\n\nBuilder test: builds a short duct run in the active plan and checks it. One undo removes all of it.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("MarkupToRvt", 32),
                Image = Icon("MarkupToRvt", 16),
            });

            // Nudge Up / Down / Settings: the pyRevit "stack3" stack, three small buttons.
            string nudgeUpTip = "Raise elements by the Nudge increment (default 50mm). " +
                                "Select elements first to raise them all - press again to raise them again. " +
                                "Run with nothing selected and every element you click rises straight away, " +
                                "until you press Escape. Set the increment with Nudge Settings.";
            string nudgeDownTip = "Lower elements by the Nudge increment (default 50mm). " +
                                  "Select elements first to lower them all - press again to lower them again. " +
                                  "Run with nothing selected and every element you click drops straight away, " +
                                  "until you press Escape. Set the increment with Nudge Settings.";
            var nudgeUp = new PushButtonData("RevoBIM_NudgeUp", "Nudge Up", dll, typeof(Commands.NudgeUpCommand).FullName)
            {
                ToolTip = nudgeUpTip,
                Image = Icon("NudgeUp", 16),
                LargeImage = Icon("NudgeUp", 24),
            };
            var nudgeDown = new PushButtonData("RevoBIM_NudgeDown", "Nudge Down", dll, typeof(Commands.NudgeDownCommand).FullName)
            {
                ToolTip = nudgeDownTip,
                Image = Icon("NudgeDown", 16),
                LargeImage = Icon("NudgeDown", 24),
            };
            var nudgeSettings = new PushButtonData("RevoBIM_NudgeSettings", "Nudge Settings", dll, typeof(Commands.NudgeSettingsCommand).FullName)
            {
                ToolTip = "Set the increment used by Nudge Up and Nudge Down, and how they behave. Default 50mm. " +
                          "Settings are shared by all three buttons and are kept between sessions.",
                AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                Image = Icon("NudgeSettings", 16),
                LargeImage = Icon("NudgeSettings", 24),
            };
            // Nudge Up / Down / Settings live in Routines (menu entries use the small 16px icon).
            routinesButton?.AddSeparator();
            routinesButton?.AddPushButton(nudgeUp);
            routinesButton?.AddPushButton(nudgeDown);
            routinesButton?.AddPushButton(nudgeSettings);

            // --- BWIC Tools (pyRevit: BWIC Tools.panel)
            RibbonPanel bwicTools = app.CreateRibbonPanel(TabName, "BWIC Tools");
            var bwicIdPush = new PushButtonData(
                "RevoBIM_BwicIdPush", "BWIC ID\nPush", dll, typeof(Commands.BwicIdPushCommand).FullName)
            {
                ToolTip = "Push CLM_BWIC ID from a linked Generic Model element into BGL_BWIC ID on a host element. " +
                          "Click the linked source, then the host target; repeats until Escape. Finishes silently.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("BwicIdPush", 32),
                Image = Icon("BwicIdPush", 16),
            };
            var bwicDropdown = new PulldownButtonData("RevoBIM_BwicTools", "BWIC\nTools")
            {
                ToolTip = "BWIC tools: BWIC ID Push and BWIC Penetration.",
                LargeImage = Icon("BwicToolsFolder", 32),
                Image = Icon("BwicToolsFolder", 16),
            };
            var bwicDropdownButton = bwicTools.AddItem(bwicDropdown) as PulldownButton;
            bwicDropdownButton?.AddPushButton(bwicIdPush);
            var bwicPenetration = new PushButtonData(
                "RevoBIM_BwicPenetration", "BWIC\nPenetration", dll, typeof(Commands.BwicPenetrationCommand).FullName)
            {
                ToolTip = "Opens the RevoBIM BWIC Penetration window, with Wall, Slab and Global Placement tabs.\n\n" +
                          "Wall (rectangular or circular): select the services, press Return, then pick the wall in the linked model. " +
                          "Slab (rectangular, circular or automatic): select the services, press Return, then click the floor. " +
                          "Each tab opens on its family, with its preview and Family settings.\n" +
                          "Global Placement: sweeps the active view and places a BWIC around every group of pipes and cable trays passing " +
                          "through a fire rated or blockwork wall in the chosen link. The settings behind the gear hold clearances, rules " +
                          "and the workset; Global Placement uses the Wall tab's family. Escape returns to the window, which stays open " +
                          "while you navigate. A prompt at the top of the Revit window says what to pick next at each step.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("BwicPenetration", 32),
                Image = Icon("BwicPenetration", 16),
            };
            bwicDropdownButton?.AddPushButton(bwicPenetration);

            // --- Electrical (pyRevit: Electrical.panel): one "Electrical Tools" dropdown (a dropdown cannot sit inside
            //     another dropdown, so the Wires tools follow the others after a separator).
            RibbonPanel electrical = app.CreateRibbonPanel(TabName, "Electrical");
            var electricalTools = new PulldownButtonData("RevoBIM_ElectricalTools", "Electrical\nTools")
            {
                ToolTip = "Electrical tools: Circuit Manager, Colourise Circuits in View, Containment System Creator, Panel Template Manager and the Wires tools.",
                LargeImage = Icon("ElectricalToolsFolder", 32),
                Image = Icon("ElectricalToolsFolder", 16),
            };
            var electricalToolsButton = electrical.AddItem(electricalTools) as PulldownButton;
            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_CircuitManager", "Circuit Manager", dll, typeof(Commands.CircuitManagerCommand).FullName)
            {
                ToolTip = "Every electrical circuit in one Excel-style table: filter any column, add circuit parameters as columns, change Path Mode " +
                          "on many circuits from a dropdown and set Path Offset with Ctrl+C / Ctrl+V. Push to Excel and Pull from Excel round-trip " +
                          "the table (editable cells blue, read-only red). Nothing is written until Apply. Opens modeless.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("CircuitManager", 32),
                Image = Icon("CircuitManager", 16),
            });

            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_ColouriseCircuits", "Colourise Circuits in View", dll, typeof(Commands.ColouriseCircuitsCommand).FullName)
            {
                ToolTip = "Give every circuit in the active view its own temporary colour - elements, wires and tags - and list the circuits with " +
                          "their colour, level and element count (red over 20). Click circuits in the list to isolate them in the view; " +
                          "Unisolate shows the view again and Done - reset view puts it back exactly as it was.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ColouriseCircuits", 32),
                Image = Icon("ColouriseCircuits", 16),
            });

            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_ContainmentSystemCreator", "Containment System Creator", dll, typeof(Commands.ContainmentSystemCreatorCommand).FullName)
            {
                ToolTip = "Create a complete containment service type - cable tray or conduit - by duplicating an existing \"with fittings\" type " +
                          "together with every fitting type it references, renaming them to the new service and stamping BGL_Function and Type Mark " +
                          "on all of them. Also edits an existing system's name and parameters across all its fittings.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ContainmentSystemCreator", 32),
                Image = Icon("ContainmentSystemCreator", 16),
            });

            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_PanelTemplateMngr", "Panel Template\nMngr", dll, typeof(Commands.PanelTemplateManagerCommand).FullName)
            {
                ToolTip = "Panel Schedule Template Manager.\n\nEvery panel in the project with the panel schedule template it is using. Search and filter on every heading, " +
                          "add as many parameter columns as you need, swap templates by hand or with Auto Assign, and nothing is written to the model until Apply is pressed.\n\n" +
                          "The Template Duplicator tab lists every template with how many panels use it, isolates the unused ones, deletes or merges them, and duplicates one " +
                          "template into as many fixed slot counts as you pick.\n\nSettings are behind the gear in the tool's own header. Modeless - Revit stays usable while it is open.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("PanelTemplateManager", 32),
                Image = Icon("PanelTemplateManager", 16),
            });

            // The Wires tools (pyRevit: the Wires pulldown). A dropdown cannot sit inside another dropdown, so they follow the tools above after a separator.
            electricalToolsButton?.AddSeparator();
            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_AutoWire", "Auto Wire", dll, typeof(Commands.AutoWireCommand).FullName)
            {
                ToolTip = "Select circuits and only those circuits are wired; select fittings and only their circuits are wired. Select nothing and it asks " +
                          "\"Auto Wire all circuits not wired in view?\" - OK wires every circuit in the active plan that has no wires yet.\n\n" +
                          "One continuous snake per circuit rather than a spider, arc wires between fitting centres, trimmed back so the wire never runs over a symbol.\n\n" +
                          "The wire type comes from the fitting: emergency where the emergency parameter reads yes, permanent live where the run crosses from one switch " +
                          "system to the next, the lighting type otherwise. The home run is a short arc leaving the light the switch is wired to, pointing at that switch. " +
                          "One tag per circuit, with a leader.\n\nShuffle and Previous step through the route options. Keep leaves one undo step; Cancel puts the view back.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("AutoWire", 32),
                Image = Icon("AutoWire", 16),
            });
            // These three tips are shared with their copies on the Modify tab's "Electrical Wire" panel.
            string reRouteWiresTip =
                "Select a wire or a fitting on a circuit that is already wired. Its existing wires and tags are removed, and the circuit is redrawn to the same rules " +
                "Auto Wire uses - snake route, arc wires trimmed off the symbols, wire type by the emergency parameter, home run arc to the switch, one tag.\n\n" +
                "Shuffle and Previous step through the route options. Keep leaves one undo step; Cancel puts the view back exactly as it was.";
            string applyWireTypesTip =
                "Sets the wire type on wires that are already drawn, and changes nothing else. No wire is moved, redrawn, retagged or deleted.\n\n" +
                "Select a circuit, or a wire or a fitting on one, and only those circuits are done. Select nothing and it asks before doing every circuit with wires " +
                "in the active plan.\n\nThe type is decided by the same three questions Auto Wire draws with, in the same order: an emergency circuit is emergency " +
                "throughout; a wire bridging two legs is permanent live; everything else takes the lighting or power type.";
            string alignWireEndsTip =
                "Moves the point where a wire meets its fitting onto where it belongs - the small node you would otherwise drag by hand - and changes nothing else.\n\n" +
                "Select wires and only those are done. Select circuits and every wire on them is done. Select nothing and it asks before doing every wire in the active plan.\n\n" +
                "An end joined to nothing is left alone - Reconnect Wires is the button for those.";
            string selectionOnNewCircuitTip =
                "Select fittings that are already on a circuit and press this. They are taken off that circuit and their wires are deleted, " +
                "with any wire selected along with them.\n\nThe fittings stay selected, so Power puts them straight onto a new circuit - then Auto Wire " +
                "wires just that circuit. A circuit left with nothing on it is deleted. Nothing selected: pick the fittings, then Finish.";
            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_ReRouteWires", "Re-Route Wires", dll, typeof(Commands.ReRouteWiresCommand).FullName)
            {
                ToolTip = reRouteWiresTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ReRouteWires", 32),
                Image = Icon("ReRouteWires", 16),
            });
            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_ApplyWireTypes", "Apply Wire Types", dll, typeof(Commands.ApplyWireTypesCommand).FullName)
            {
                ToolTip = applyWireTypesTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ApplyWireTypes", 32),
                Image = Icon("ApplyWireTypes", 16),
            });
            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_AlignWireEnds", "Align Wire Ends", dll, typeof(Commands.AlignWireEndsCommand).FullName)
            {
                ToolTip = alignWireEndsTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("AlignWireEnds", 32),
                Image = Icon("AlignWireEnds", 16),
            });
            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_ReconnectWires", "Reconnect Wires", dll, typeof(Commands.ReconnectWiresCommand).FullName)
            {
                ToolTip = "Select the wires that have come away from their fittings and run this.\n\nEvery end that is connected to nothing is joined to the nearest lighting or " +
                          "electrical element within the search radius that already carries a circuit and has no wire on it yet. Joining the wire is what puts it on the circuit. " +
                          "Distance is measured in plan, so a ceiling light three metres above the plan is still found.\n\nNothing is deleted. A wire Revit refuses to join in " +
                          "place is rebuilt with Wire.Create on the same type, view and workset, and the refusal is reported.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ReconnectWires", 32),
                Image = Icon("ReconnectWires", 16),
            });
            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_SelectionOnNewCircuit", "Selection on New Circuit", dll, typeof(Commands.SelectionOnNewCircuitCommand).FullName)
            {
                ToolTip = selectionOnNewCircuitTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("SelectionOnNewCircuit", 32),
                Image = Icon("SelectionOnNewCircuit", 16),
            });
            electricalToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_WiresSettings", "Wire Settings", dll, typeof(Commands.WiresSettingsCommand).FullName)
            {
                ToolTip = "Search radius, which categories count as wireable, how far out of true an end has to be before it is worth pulling, the lighting and power wire types, " +
                          "the workset circuits go on, tags, and how results are reported. Written to %APPDATA%\\RevoBIM\\wires.txt as plain key=value text; the wire types " +
                          "and circuit workset are kept per project in wires_projects.txt, and the first wiring tool run in a project asks for them.",
                AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                LargeImage = Icon("WiresSettings", 32),
                Image = Icon("WiresSettings", 16),
            });

            // --- FAB Automation (pyRevit: FAB Automation.panel)
            RibbonPanel fabAutomation = app.CreateRibbonPanel(TabName, "FAB Automation");
            var hangerAutomation = new PushButtonData(
                "RevoBIM_HangerAutomation", "Hanger\nAutomation", dll, typeof(Commands.HangerAutomationCommand).FullName)
            {
                ToolTip = "Fabrication and family hangers - place, size, re-align and extend hangers on duct runs, " +
                          "with DW/144 spacing and chained dimensions.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("HangerAutomation", 32),
                Image = Icon("HangerAutomation", 16),
            };
            fabAutomation.AddItem(hangerAutomation);
            // FAB Connect (new, not in pyRevit): click two fabrication parts that sit close but will not connect.
            // The tip is shared with its copy on the Modify tab's "FAB Parts" panel.
            string fabConnectTip =
                "Join two fabrication parts that sit close together but will not connect. Click one part, then the part " +
                "next to it: the two nearest open ends are made into one connected run.\n\n" +
                "One of the two can be a Revit family with connectors: a duct accessory, air terminal, mechanical equipment and so on. " +
                "Equipment and air terminals stay where they are and the fabrication part is fitted to them; a duct accessory " +
                "connected to nothing can be moved onto the part.\n\n" +
                "In line with a small gap or overlap, a straight is lengthened or shortened onto the other end. A part connected " +
                "to nothing is moved and turned onto the other end. Otherwise a fitting with one open end is stretched and filled " +
                "with Revit's Stretch and Fit. A coupling is added where the connection types need one. Each pair is one undo step.\n\n" +
                "Select two parts first to join just those, or one part to start from it; otherwise it keeps asking for pairs until " +
                "Escape. No window, so it can go on a keyboard shortcut. Limits in %APPDATA%\\RevoBIM\\fab_connect.txt.";
            // Fabrication Tools (new, not in pyRevit): one folder of modelling and checking tools for fabrication parts.
            var fabricationTools = new PulldownButtonData("RevoBIM_FabricationTools", "Fabrication\nTools")
            {
                ToolTip = "Fabrication part tools: FAB Convert, FAB Connect, FAB Health Check, Split, Cut-In, Rotate / Flip, Resize / Change Service, Offset, " +
                          "Spool / Section and Spec Setter.",
                LargeImage = Icon("FabricationToolsFolder", 32),
                Image = Icon("FabricationToolsFolder", 16),
            };
            var fabricationToolsButton = fabAutomation.AddItem(fabricationTools) as PulldownButton;
            Action<string, string, Type, string, string> fabTool = (id, text, cmd, icon, tip) =>
                fabricationToolsButton?.AddPushButton(new PushButtonData(id, text, dll, cmd.FullName)
                {
                    ToolTip = tip,
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon(icon, 32),
                    Image = Icon(icon, 16),
                });
            fabTool("RevoBIM_FabConvert", "FAB Convert", typeof(Commands.FabConvertCommand), "FabConvert",
                "Turn design ducts and pipes into fabrication parts. Each design system is a node: drag from it to a fabrication service, and " +
                "from its fittings and dampers to the parts they should become. Current view, whole project or selection.\n\n" +
                "Preflight checks every system first (DW/144 limits, sizes the service does not offer, open ends). Trial run converts for " +
                "real, reports what happened and undoes it. Convert is one undo step. Disconnects lists the ends that do not meet, with the ways to join them.");
            fabricationToolsButton?.AddSeparator();
            // FAB Connect: in Fabrication Tools since add-in 0.147.0, first in it.
            fabTool("RevoBIM_FabConnect", "FAB Connect", typeof(Commands.FabConnectCommand), "FabConnect", fabConnectTip);
            fabricationToolsButton?.AddSeparator();
            fabTool("RevoBIM_FabHealthCheck", "FAB Health Check", typeof(Commands.FabHealthCheckCommand), "FabHealthCheck",
                "Check fabrication parts in the entire project, the active view or one floor: open ends, near-misses (ends that " +
                "sit close but are not joined), loose parts, short straights, duplicate part GUIDs, hangers with no host and parts " +
                "Revit marks invalid. Show selects and zooms to a row; Connect near-misses joins them with FAB Connect. Modeless.");
            fabTool("RevoBIM_FabSplit", "FAB Split", typeof(Commands.FabSplitCommand), "FabSplit",
                "Split fabrication straights every so many mm, where they cross a level (plus an offset for the slab), where they " +
                "cross a grid line, or at points you click. Pieces shorter than the limit you set are not made.");
            fabTool("RevoBIM_FabCutIn", "FAB Cut-In", typeof(Commands.FabCutInCommand), "FabCutIn",
                "Cut a damper, access door, test point or any fitting from a service button into fabrication straights, at the " +
                "straight's size: at clicked points, every so many mm, or a set distance from each fitting. Taps are placed as taps.");
            fabricationToolsButton?.AddSeparator();
            fabTool("RevoBIM_FabRotate90", "FAB Rotate 90", typeof(Commands.FabRotate90Command), "FabRotate",
                "Turn a connected fitting or tap 90 degrees on the end it is joined by (the connected end nearest your click). " +
                "Selected parts are all turned; otherwise it asks for parts until Escape. No window, for a keyboard shortcut.");
            fabTool("RevoBIM_FabRotate45", "FAB Rotate 45", typeof(Commands.FabRotate45Command), "FabRotate",
                "As FAB Rotate 90, by 45 degrees. Round parts only: Revit turns rectangular and oval parts in quarters.");
            fabTool("RevoBIM_FabFlip", "FAB Flip", typeof(Commands.FabFlipCommand), "FabFlip",
                "Reverse a directional part (tee, damper, valve...) where Revit allows it, or turn a tap 180 degrees. " +
                "Selected parts are all flipped; otherwise it asks for parts until Escape.");
            fabricationToolsButton?.AddSeparator();
            fabTool("RevoBIM_FabResize", "FAB Resize / Change Service", typeof(Commands.FabResizeCommand), "FabResize",
                "Change the service and palette of the selected fabrication parts, the size of their straights, or both, with " +
                "Revit's change tools; then every joint that came apart is rejoined. Parts Revit could not change are selected.");
            fabTool("RevoBIM_FabOffset", "FAB Offset", typeof(Commands.FabOffsetCommand), "FabOffset",
                "Move the selected fabrication parts up, down or across the view by a distance, with their hangers, and join them " +
                "back to the run: Stretch and Fit from the fittings either side adds the offset pieces.");
            fabricationToolsButton?.AddSeparator();
            fabTool("RevoBIM_FabSpool", "FAB Spool / Section", typeof(Commands.FabSpoolCommand), "FabSpool",
                "Group fabrication parts into spools by connected run (new spool at each floor, optional most parts), name them " +
                "from a pattern such as {level}-{service}-{n}, write the name to the parts' Spool (and a parameter), and colour " +
                "each spool in the view. Selection, active view, a floor or the entire project.");
            fabTool("RevoBIM_FabSpec", "FAB Spec Setter", typeof(Commands.FabSpecCommand), "FabSpec",
                "Size rules (largest side or diameter, from-to mm, shape) that give fabrication parts their specification, material " +
                "and insulation specification - and seams and stiffeners in Revit 2027. Check only lists and selects what differs; " +
                "Apply sets it.");

            // --- Management (pyRevit: Management.panel)
            RibbonPanel management = app.CreateRibbonPanel(TabName, "Management");
            var excelForRevit = new PushButtonData(
                "RevoBIM_ExcelForRevit", "Excel for\nRevit", dll, typeof(Commands.ExcelForRevitCommand).FullName)
            {
                ToolTip = "Opens the active or selected schedule as an editable spreadsheet grid. Instance parameter " +
                          "cells are blue, type parameter cells orange, cells that cannot be edited light red. Copy, " +
                          "paste, fill down, drag to sequence, formulas, numbering, prefixes, highlighting, find and " +
                          "replace, undo and redo, with a dark or light canvas. Export to Excel for editing or for " +
                          "issuing, and import an edited workbook back. Nothing is written to the model until APPLY, " +
                          "which runs every edit in one transaction.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ExcelForRevit", 32),
                Image = Icon("ExcelForRevit", 16),
            };
            var filterManager = new PushButtonData(
                "RevoBIM_FilterManager", "Filter\nManager", dll, typeof(Commands.FilterManagerCommand).FullName)
            {
                ToolTip = "RevoBIM Filter Manager. Tab 1 lists every view filter in the project and exposes its categories " +
                          "and rules for editing, with Create, Duplicate and Delete. Tab 2 is a table of every filter at once " +
                          "with Excel export and import. Tab 3 is the Filter Pusher: push filters and their graphic override " +
                          "settings from one host view template, or from the project's filter table, into any number of " +
                          "target view templates and views. Every change is logged.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("FilterManager", 32),
                Image = Icon("FilterManager", 16),
            };
            // Quick Filter: in the pyRevit tab it was the Filters panel's own button; here it sits beside Filter Manager.
            var quickFilter = new PushButtonData(
                "RevoBIM_QuickFilter", "Quick Filter", dll, typeof(Commands.QuickFilterCommand).FullName)
            {
                ToolTip = "Select elements, click Quick Filter. Makes a view filter for the selected categories with Family Name " +
                          "contains each selected family (OR), or a filter per row, each with its own graphics. Elements selected " +
                          "inside a link (Tab into it) make a filter named L_ + your name. Visibility off by default.\n\n" +
                          "Test in View uses Temporary View Properties, then apply to the view template or the view. Modeless.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("QuickFilter", 32),
                Image = Icon("QuickFilter", 16),
            };
            var modelCleanup = new PushButtonData(
                "RevoBIM_ModelCleanup", "Model\nCleanup", dll, typeof(Commands.ModelCleanupCommand).FullName)
            {
                ToolTip = "Model Cleanup. Sync the model, save a detached copy, then remove links, unplaced views " +
                          "and purge the copy ready to send. The live model is never cleaned.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ModelCleanup", 32),
                Image = Icon("ModelCleanup", 16),
            };
            var legendCreator = new PushButtonData(
                "RevoBIM_LegendCreator", "Legend\nCreator", dll, typeof(Commands.LegendCreatorCommand).FullName)
            {
                ToolTip = "Builds legends from the model. Family Legend lists the family types placed in the " +
                          "project, per category or combined. System Colour Legend builds Containment, Ductwork " +
                          "and Pipework colour keys from filter and system overrides. Debug tick for a pasteable report.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("LegendCreator", 32),
                Image = Icon("LegendCreator", 16),
            };

            var legendScaler = new PushButtonData(
                "RevoBIM_LegendScaler", "Legend\nScaler", dll, typeof(Commands.LegendScalerCommand).FullName)
            {
                ToolTip = "Change the scale of a legend or drafting view and keep its layout. Text, symbols and families stay " +
                          "where they were on paper, text boxes keep their width, lines and filled regions are resized to suit, " +
                          "and the view keeps its place on its sheets.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("LegendScaler", 32),
                Image = Icon("LegendScaler", 16),
            };

            var worksetManagement = new PushButtonData(
                "RevoBIM_WorksetManagement", "Workset\nManagement", dll, typeof(Commands.WorksetManagementCommand).FullName)
            {
                ToolTip = "Manage worksets in a sortable, filterable table - rename in bulk, delete or merge several at once moving their " +
                          "elements to one workset, create through Excel - see them in a 3D view coloured by workset, work on scope boxes, and " +
                          "assign elements onto worksets in order, by category or by routine templates built like Revit's view filters. " +
                          "Worksets are checked out automatically when a change needs it. Opens modeless.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("WorksetManagement", 32),
                Image = Icon("WorksetManagement", 16),
            };

            var viewManager = new PushButtonData(
                "RevoBIM_ViewManager", "View\nManager", dll, typeof(Commands.ViewManagerCommand).FullName)
            {
                ToolTip = "View Manager.\n\nCreate Views - plan views from the selected view templates x the selected levels on one scope box, " +
                          "named <template abbreviation>_<level abbreviation> (VENT_L01), with room tags if Add room tags is ticked.\n\n" +
                          "Dependent Views - dependents of the selected views on the selected scope boxes, named DEP_<host view>_<scope box abbreviation>.\n\n" +
                          "View Reference Manager - every view in the project in one grid. Filter by view type, add parameter columns with the + at the " +
                          "end of the header, edit View name, Title on sheet, Detail number, View template and Viewport type in the cells, push the list " +
                          "to Excel and pull it back. Edits are staged until Apply to Revit. The Title on Sheet and Detail Number builders rewrite view " +
                          "names into clean titles and numbers from rulesets you build.\n\nSettings has four tabs: level, template and scope box " +
                          "abbreviations, and tag settings. Opens modeless.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ViewManager", 32),
                Image = Icon("ViewManager", 16),
            };

            // View Range: View Manager opened straight on its View Range tab (not a pyRevit tool; View Manager 1.16.0).
            var viewRange = new PushButtonData(
                "RevoBIM_ViewRange", "View\nRange", dll, typeof(Commands.ViewRangeCommand).FullName)
            {
                ToolTip = "View Range Manager: opens View Manager on its View Range tab.\n\nThe top, cut plane, bottom and view depth of every " +
                          "plan view in one grid, each a level and an offset, edited in the cells or on every ticked view at once with Batch " +
                          "View Range Change. Edits are staged until Apply to Revit.\n\nSelect plan views first (in the Project Browser, as " +
                          "viewports, or through their sheets) and the grid opens on just those, ticked. In Revit 2025 and later it is also " +
                          "on the right-click menu as Open in View Range Manager.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ViewRange", 32),
                Image = Icon("ViewRange", 16),
            };

            var familyManagementPlacer = new PushButtonData(
                "RevoBIM_FamilyManagementPlacer", "Family Mgmt\nPlacer", dll, typeof(Commands.FamilyManagementPlacerCommand).FullName)
            {
                ToolTip = "Family Management Placer. Lays every ticked family and type out in tidy per-category columns on the active " +
                          "floor plan or drafting view, tags them with Multi-Category tags (family tag above each group, type tag beside " +
                          "each instance) and heads each column with the category name. Built for family review sheets. Row and column " +
                          "spacing, tag offsets, heading style and target workset are in Settings and follow the view's scale.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("FamilyManagementPlacer", 32),
                Image = Icon("FamilyManagementPlacer", 16),
            };

            var styleManager = new PushButtonData(
                "RevoBIM_StyleManager", "Style\nManager", dll, typeof(Commands.StyleManagerCommand).FullName)
            {
                ToolTip = "One window for view filters, line styles and text styles. Audit every style in the project, isolate duplicates " +
                          "that look identical under different names, merge them into a single style, rename in place or in bulk, delete " +
                          "with an impact warning, and round-trip the whole table through Excel. Every edit is staged until you press " +
                          "APPLY CHANGES, then written in one transaction.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("StyleManager", 32),
                Image = Icon("StyleManager", 16),
            };

            var viewTemplateManager = new PushButtonData(
                "RevoBIM_ViewTemplateManager", "View Template\nManager", dll, typeof(Commands.ViewTemplateManagerCommand).FullName)
            {
                ToolTip = "Every view template in the project as an editable table: what each one is set to, how many views use it, " +
                          "and which settings it actually controls. Double click to edit, copy and paste across cells, drag columns into the " +
                          "order you want, Apply to write, and delete the templates nothing is using.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ViewTemplateManager", 32),
                Image = Icon("ViewTemplateManager", 16),
            };

            var levelManager = new PushButtonData(
                "RevoBIM_LevelManager", "Level\nManager", dll, typeof(Commands.LevelManagerCommand).FullName)
            {
                ToolTip = "Every level with the elements associated to it, grouped by category, with parameter columns to filter by. " +
                          "Tick a level or Shift/Ctrl-select elements, then Assign Level - nothing moves, only the associated level changes.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("LevelManager", 32),
                Image = Icon("LevelManager", 16),
            };

            var spaceCreator = new PushButtonData(
                "RevoBIM_SpaceCreator", "Space\nCreator", dll, typeof(Commands.SpaceCreatorCommand).FullName)
            {
                ToolTip = "Creates and manages MEP spaces. Automatic fills every room in the view or project; Manual places spaces " +
                          "from rooms picked in a linked model; Manage lists every space with editable Base / Limit offsets and pushes " +
                          "selected spaces up to the underside of the floor above without running into a space above. Nothing is " +
                          "written until Apply.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("SpaceCreator", 32),
                Image = Icon("SpaceCreator", 16),
            };

            var paraManager = new PushButtonData(
                "RevoBIM_ParaManager", "ParaManager", dll, typeof(Commands.ParaManagerCommand).FullName)
            {
                ToolTip = "Project parameters, their categories and shared parameter file editing, in one window.\n\n" +
                          "Parameters: every project and shared parameter with Discipline, Type, Group Under and Instance/Type; add new " +
                          "ones by hand or from a shared parameter file, Excel export and import, batch actions. Categories: assign to one " +
                          "or many parameters, with saved category groups. Shared Editor: load, edit, duplicate, delete, new GUID, groups " +
                          "and rename, saved through Save As. Nothing is written to the model until Apply. Opens modeless.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ParaManager", 32),
                Image = Icon("ParaManager", 16),
            };

            var mepSystemManager = new PushButtonData(
                "RevoBIM_MepSystemManager", "MEP System Manager", dll, typeof(Commands.MepSystemManagerCommand).FullName)
            {
                ToolTip = "RevoBIM MEP System Manager. A tab each for pipes, ducts and containment: every system grouped by service type, " +
                          "sorted and filtered by system or run, type, size and count; checks and type standards; isolate the selection in " +
                          "a 3D view; change the type of the selection while keeping the parameter data chosen in Settings; export to Excel.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("MepSystemManager", 32),
                Image = Icon("MepSystemManager", 16),
            };

            // In the pyRevit tab it sat in Coordination > Routines; here it is with the other model-data tools in BIM Tools.
            var ductAccessoryResize = new PushButtonData(
                "RevoBIM_DuctAccessoryResize", "Duct Accessory Resize", dll, typeof(Commands.DuctAccessoryResizeCommand).FullName)
            {
                ToolTip = "RevoBIM Duct Accessory Resize. Resize ducts, duct accessory families and air terminals to one new size in one " +
                          "go - rectangular or circular, with each family's own width/height or diameter parameters. Modeless: Revit " +
                          "stays usable while it is open.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("DuctAccessoryResize", 32),
                Image = Icon("DuctAccessoryResize", 16),
            };

            var familyViewer = new PushButtonData(
                "RevoBIM_FamilyViewer", "Family Viewer", dll, typeof(Commands.FamilyViewerCommand).FullName)
            {
                ToolTip = "RevoBIM Family Viewer. Every family and type in the project in one list, grouped by family then type, with the " +
                          "family image, a live element count, and any project parameter you like as a column.\n\n" +
                          "Filter by category, by the active view and by phase. Pick families or types and select every instance of them " +
                          "across the project or in the active view.\n\n" +
                          "Double click a cell to edit it in place, or right click a set of rows for batch rename with find and replace, a " +
                          "prefix and a suffix. Changes are staged and nothing is written until Apply. The place button on each row hands " +
                          "you Revit's own placement command.\n\n" +
                          "Export the list to Excel, edit the orange cells, and import it back.\n\n" +
                          "The window docks into Revit's own pane beside Project Browser, stretches by its own edges, goes full screen with " +
                          "F11, and shrinks to the taskbar with Ctrl+Shift+H. Dark and light follow Windows.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("FamilyViewer", 32),
                Image = Icon("FamilyViewer", 16),
            };

            var sheetManager = new PushButtonData(
                "RevoBIM_SheetManager", "Sheet Manager", dll, typeof(Commands.SheetManagerCommand).FullName)
            {
                ToolTip = "RevoBIM Sheet Manager. Every sheet in the project in one table with the parameter columns you choose, Excel style " +
                          "column search and tick filters, and up to three levels of grouping you can cascade open and shut.\n\n" +
                          "Select any number of sheets and duplicate them together with the views on them - dependent views keep their parent " +
                          "and the rest of the family, new sheet numbers, names and view names come from find and replace rules with a live " +
                          "preview, and the project browser grouping is set as they are made.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("SheetManager", 32),
                Image = Icon("SheetManager", 16),
            };

            var spaceNameToElement = new PushButtonData(
                "RevoBIM_SpaceNameToElement", "Space Name To Element", dll, typeof(Commands.SpaceNameToElementCommand).FullName)
            {
                ToolTip = "Writes \"Space Name - Space Number\" from every intersecting space onto the elements you pick, into an instance " +
                          "parameter you pick. Elements sitting in several spaces get all of them, joined by \" / \". " +
                          "Pick whole categories or expand down to individual families and types. " +
                          "Revit stays usable while the window is open.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("SpaceNameToElement", 32),
                Image = Icon("SpaceNameToElement", 16),
            };

            var transferSingle = new PushButtonData(
                "RevoBIM_TransferSingle", "Transfer\nSingle", dll, typeof(Commands.TransferSingleCommand).FullName)
            {
                ToolTip = "Copy settings, standards and families from any model open in this Revit session, links included, into this " +
                          "model and any other model open for editing.\n\n" +
                          "Transfer Settings: object and line styles, line and fill patterns, materials, view templates, view filters, " +
                          "schedules, drafting views, colour schemes, every system type, project units, and the publish settings " +
                          "(view/sheet sets, DWG export setups, print settings). Transfer Families: every loadable family, by category.\n\n" +
                          "Tick what you want, tick the models to write to, and Transfer. Search either list by keyword.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("TransferSingle", 32),
                Image = Icon("TransferSingle", 16),
            };

            var tableGen = new PushButtonData(
                "RevoBIM_TableGen", "Table Gen", dll, typeof(Commands.TableGenCommand).FullName)
            {
                ToolTip = "Table Gen. Link a range of an Excel workbook to a drafting view, a legend or a schedule, with its fonts, " +
                          "colours, borders and merged cells. The links are stored in the project, so anyone with RevoBIM Tools can update them.\n\n" +
                          "The window shows which tables are out of date with their workbook. Tables set to Auto Sync are drawn again " +
                          "when the project is opened and their Excel range has changed.\n\n" +
                          "Hold Ctrl while clicking to update every changed table in this model without opening the window.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("TableGen", 32),
                Image = Icon("TableGen", 16),
            };

            // Ray Cast: new (not in pyRevit), its own group in BIM Tools. One window holds every cast direction.
            var rayCast = new PushButtonData(
                "RevoBIM_RayCast", "Ray Cast", dll, typeof(Commands.RayCastCommand).FullName)
            {
                ToolTip = "RevoBIM Ray Cast. Pick the categories to move, then cast a ray from each element and move it onto the surface " +
                          "it meets: up to the underside of ceilings, down onto floors, across to the nearest wall, forward or back along " +
                          "its facing, or along the active view's axes.\n\n" +
                          "Choose what to land on (ceilings, floors, walls, framing and more) in this model and in links, which point of " +
                          "the element lands (base point, leading face, centre, top, bottom), a gap and a search distance, and whether to " +
                          "turn the element to sit back-to-the-wall. Preview lists every element first; Move is one undo step. Modeless.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("RayCast", 32),
                Image = Icon("RayCast", 16),
            };

            // BIM Tools (first on the panel), in six groups: View Manager, View Range, View Template Manager, Sheet Manager, Table Gen | Filter Manager,
            // Quick Filter, Style Manager, ParaManager | Workset Management, Level Manager, Space Creator, Space Name To Element, MEP System
            // Manager, Duct Accessory Resize | Ray Cast | Model Cleanup, Project Template Builder, IFC to Revit, Night Shift. Transfer Single has its own button after it.
            var bimTools = new PulldownButtonData("RevoBIM_BIMTools", "BIM\nTools")
            {
                ToolTip = "BIM management tools: Filter Manager, Quick Filter, Model Cleanup, Workset Management, View Manager, View Range, View Template Manager, " +
                          "Level Manager, Space Creator, Space Name To Element, Style Manager, ParaManager, " +
                          "MEP System Manager, Duct Accessory Resize, Ray Cast, Project Template Builder, Sheet Manager and Table Gen.",
                LargeImage = Icon("BIMToolsFolder", 32),
                Image = Icon("BIMToolsFolder", 16),
            };
            // In groups, a separator between each: views and sheets; standards; the model's data; cleanup.
            var bimToolsButton = management.AddItem(bimTools) as PulldownButton;
            if (bimToolsButton != null)
            {
                bimToolsButton.AddPushButton(viewManager);
                bimToolsButton.AddPushButton(viewRange);
                bimToolsButton.AddPushButton(viewTemplateManager);
                bimToolsButton.AddPushButton(sheetManager);
                bimToolsButton.AddPushButton(tableGen);
                bimToolsButton.AddSeparator();
                bimToolsButton.AddPushButton(filterManager);
                bimToolsButton.AddPushButton(quickFilter);
                bimToolsButton.AddPushButton(styleManager);
                bimToolsButton.AddPushButton(paraManager);
                bimToolsButton.AddSeparator();
                bimToolsButton.AddPushButton(worksetManagement);
                bimToolsButton.AddPushButton(levelManager);
                bimToolsButton.AddPushButton(spaceCreator);
                bimToolsButton.AddPushButton(spaceNameToElement);
                bimToolsButton.AddPushButton(mepSystemManager);
                bimToolsButton.AddPushButton(ductAccessoryResize);
                bimToolsButton.AddSeparator();
                bimToolsButton.AddPushButton(rayCast);
                bimToolsButton.AddSeparator();
                bimToolsButton.AddPushButton(modelCleanup);
                // Project Template Builder: the open project published as clean templates, one for each Revit year.
                bimToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_TemplateBuilder", "Project Template Builder", dll, typeof(Commands.TemplateBuilderCommand).FullName)
                {
                    ToolTip = "Publish the open project as clean Revit templates (.rte) for 2024 to 2027, in one folder. Choose what to keep and " +
                              "remove, category by category; the next version number is worked out from a Project Information parameter.\n\n" +
                              "The work is done on a copy, by a Revit in the background for each year. The open project is never stripped, and the " +
                              "templates in the folder are only replaced once every year has been built and checked. Test build does all of it but " +
                              "the publishing. Needs Revit 2024 or later. Modeless.",
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon("TemplateBuilder", 32),
                    Image = Icon("TemplateBuilder", 16),
                });
                // IFC to Revit: the conversion engine (Tools\IfcToRevit) on one file.
                bimToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_IfcToRevit", "IFC to Revit", dll, typeof(Commands.IfcToRevitCommand).FullName)
                {
                    ToolTip = "Convert an IFC file to a Revit model with its categories put right. Pick the IFC and where to save. Elements " +
                              "Revit would leave in Generic Models are moved by IFC class, then by words in their name, and your own rules in " +
                              "%APPDATA%\\RevoBIM\\ifc_to_revit_rules.txt come first. A report beside the model lists what moved and why.\n\n" +
                              "Elements stay fixed shapes: a pipe is in Pipes but has no connectors. The open model is not changed. Revit is " +
                              "busy until it finishes.",
                    AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                    LargeImage = Icon("IfcToRevit", 32),
                    Image = Icon("IfcToRevit", 16),
                });
                // Night Shift: notes the open model down for the RevoBIM Night Shift app and opens it.
                bimToolsButton.AddPushButton(new PushButtonData(
                    "RevoBIM_NightShift", "Night Shift", dll, typeof(Commands.NightShiftCommand).FullName)
                {
                    ToolTip = "Opens the RevoBIM Night Shift app, which opens models at a set time with nobody there, runs Pro Sheets, IFC Export, " +
                              "NWC Export or a health check on them, synchronises, closes Revit and offers to shut the computer down.\n\n" +
                              "Press it in a model to add that model to the app's list, with its worksets, sheet series, 3D views and templates to " +
                              "choose from. A model on Autodesk Docs can only be added this way. The model is not changed.",
                    AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                    LargeImage = Icon("NightShift", 32),
                    Image = Icon("NightShift", 16),
                });
            }
            // Transfer Single: its own large button on the Management panel, straight after BIM Tools
            management.AddItem(transferSingle);
            management.AddItem(excelForRevit);
            // Data Link (new, after Ideate BIMLink and DiRoots SheetLink, built on Excel for Revit; Schedule Exporter before 2.0.0):
            // beside Excel for Revit.
            management.AddItem(new PushButtonData(
                "RevoBIM_DataLink", "Data\nLink", dll, typeof(Commands.DataLinkCommand).FullName)
            {
                ToolTip = "Link the model's data to Excel and back. Push schedules, the elements of any categories with the parameters " +
                          "you pick, or project data (project information, sheets, views, levels, rooms, materials, revisions, MEP " +
                          "systems...) to one workbook, and pull the edited workbook back. A schedule or category exports as an " +
                          "instance sheet (one row per element), a type sheet (one row per type, type parameters only) or both; click " +
                          "a schedule to preview either. Instance values are blue, type values orange, read-only cells red, parameters " +
                          "an element does not have grey. Rows are matched on Revit ID; a row with NEW as its Revit ID creates a sheet, " +
                          "an unplaced room or a space. Import shows every change first and writes " +
                          "them in one transaction.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("DataLink", 32),
                Image = Icon("DataLink", 16),
            });
            management.AddItem(legendCreator);
            management.AddItem(legendScaler);
            var familyFindReplace = new PushButtonData(
                "RevoBIM_FamilyFindReplace", "Family Find\n& Replace", dll, typeof(Commands.FamilyFindReplaceCommand).FullName)
            {
                ToolTip = "Swap one loadable family for another across the model. Find the original by category, family and type, or pick the " +
                          "elements straight out of the model. Choose which instance parameters travel with the swap. Each replacement lands on " +
                          "the original's insertion point and reads the same way round, and electrical circuits, tags and wires are carried across " +
                          "before the original is deleted. Orientation and height are set afterwards, on the whole set at once. " +
                          "In a drafting view it swaps import symbols (AutoCAD blocks) for detail items. Opens modeless.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("FamilyFindReplace", 32),
                Image = Icon("FamilyFindReplace", 16),
            };
            management.AddItem(familyFindReplace);
            management.AddItem(new PushButtonData(
                "RevoBIM_AddinManager", "Addin\nManager", dll, typeof(Commands.AddinManagerCommand).FullName)
            {
                ToolTip = "Every button any addin has put on Revit's ribbon, in one searchable dockable panel, grouped by the " +
                          "addin's tab. Search by name, or by what an addin does. Favourites, pins, Quick Access Toolbar and " +
                          "keyboard shortcuts from the right-click menu. Click to show the panel, click again to hide it.",
                AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                LargeImage = Icon("AddinManager", 32),
                Image = Icon("AddinManager", 16),
            });

            // --- Family Tools (pyRevit: Family Tools.panel): one "Family Tools" dropdown holding Family Harvester | the three
            // Family Thumbnail buttons (Revit cannot nest a dropdown in a dropdown, so the old Family Thumbnail pulldown is
            // flattened into it; the buttons keep their ids).
            RibbonPanel familyTools = app.CreateRibbonPanel(TabName, "Family Tools");
            var familyThumbnail = new PulldownButtonData("RevoBIM_FamilyTools", "Family\nTools")
            {
                ToolTip = "Family tools: Family Catalogue (Revit 2024 and later), Family Harvester, Family Recipes, Family Viewer, Family Management Placer, and Family Thumbnail (Update Current in a family, " +
                          "Update Batch in a project, Settings).",
                LargeImage = Icon("FamilyToolsFolder", 32),
                Image = Icon("FamilyToolsFolder", 16),
            };
            var familyThumbnailButton = familyTools.AddItem(familyThumbnail) as PulldownButton;
#if !REVIT2023
            // Family Catalogue: Revit 2024 and later only, because the library is built in Revit 2024.
            familyThumbnailButton?.AddPushButton(new PushButtonData(
                "RevoBIM_FamilyCatalogue", "Family Catalogue", dll, typeof(Commands.FamilyCatalogueCommand).FullName)
            {
                ToolTip = "Family Catalogue - the company family library, ready to pull into the project. It lists the families Family Harvester " +
                          "published to the repository, by group, then discipline, then category, each with its image, its name and the Revit " +
                          "version it is built in.\n\n" +
                          "Search by keyword (name, category, tag, type name), sort the list, switch between cards and a list. Load and place " +
                          "loads a family and starts placing it; Load into project loads every selected family. A family already in the project " +
                          "is marked and is reloaded from the repository; one built in a later Revit than this one is greyed out.\n\n" +
                          "The window stays open beside the model. The library is organised (groups, tags, descriptions, hidden families) in the " +
                          "RevoBIM Family Catalogue app, which the Organise library button opens. Revit 2024 and later.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("FamilyCatalogue", 32),
                Image = Icon("FamilyCatalogue", 16),
            });
#endif
            familyThumbnailButton?.AddPushButton(new PushButtonData(
                "RevoBIM_FamilyHarvester", "Family Harvester", dll, typeof(Commands.FamilyHarvesterCommand).FullName)
            {
                ToolTip = "Family Harvester - run it in the family container model. Tick the families to harvest in a list grouped by discipline " +
                          "and category (system families such as pipe, duct, cable tray and conduit fittings sit in their own folder and are left " +
                          "out by All). The ticked families are published to the repository folder (inside Desktop Connector) as " +
                          "Discipline\\Category\\Family.rfa, one file per family; anything there that is not a family of the model is deleted: " +
                          "Revit backups, copies, families no longer in the model, files in the wrong folder. The first run opens a setup window " +
                          "for the repository, the stamp parameters and the thumbnail look.\n\n" +
                          "Compare lists what will be added, updated and deleted before anything happens. Each published family is stamped with " +
                          "its version, creator and date and saved with a clean thumbnail (connectors, reference planes and dimensions hidden), " +
                          "using the look and the parameters set in Family Thumbnail's Settings. Each type also gets a 2D plan image, set as its Type Image " +
                          "and shown beside the type in the Family Catalogue. Each published family is loaded back into the container model, so the " +
                          "model stays the master copy (save it after the run). " +
                          "manifest.json in the repository lists every family with its version.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("FamilyHarvester", 32),
                Image = Icon("FamilyHarvester", 16),
            });
            // Family Recipes: opens its own app (RevoBIM.FamilyRecipes, .NET 8), so it works with no model open.
            familyThumbnailButton?.AddPushButton(new PushButtonData(
                "RevoBIM_FamilyRecipes", "Family Recipes", dll, typeof(Commands.FamilyRecipesCommand).FullName)
            {
                ToolTip = "Family Recipes - opens the Revit Family Recipes app. Queue up families with their datasheets and symbols, sketch a " +
                          "symbol or make its linework from a DWG, PDF or picture, and have Claude Code on this PC turn each into a recipe: every " +
                          "size, with the page it was read from, for you to check and approve.\n\n" +
                          "It stops at the approved recipe for now. Building the family in Revit comes later. The open model is not touched.",
                AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                LargeImage = Icon("FamilyRecipes", 32),
                Image = Icon("FamilyRecipes", 16),
            });
            // Family Viewer: moved here from BIM Tools (add-in 0.101.0), with the other family tools. Its button id is unchanged.
            familyThumbnailButton?.AddPushButton(familyViewer);
            // Family Management Placer: moved here from BIM Tools (add-in 0.108.0). Its button id is unchanged.
            familyThumbnailButton?.AddPushButton(familyManagementPlacer);
            familyThumbnailButton?.AddSeparator();
            familyThumbnailButton?.AddPushButton(new PushButtonData(
                "RevoBIM_FamilyThumbnailCurrent", "Thumbnail: Update Current", dll, typeof(Commands.FamilyThumbnailCurrentCommand).FullName)
            {
                ToolTip = "Family Thumbnail - in a family, creates or updates the 3D thumbnail view named in Settings, applies the " +
                          "appearance settings, saves the image to the export folder, then offers to open it. The thumbnail view keeps that " +
                          "appearance and becomes the family's preview view, so the image stored in the family when you save it is the clean one." +
                          "\n\nGreyed out in a project: use Update Batch there.",
                AvailabilityClassName = typeof(Commands.FamilyDocumentAvailability).FullName,
                LargeImage = Icon("FamilyThumbnailCurrent", 32),
                Image = Icon("FamilyThumbnailCurrent", 16),
            });
            familyThumbnailButton?.AddPushButton(new PushButtonData(
                "RevoBIM_FamilyThumbnailBatch", "Thumbnail: Update Batch", dll, typeof(Commands.FamilyThumbnailBatchCommand).FullName)
            {
                ToolTip = "Family Thumbnail - in a project, run this, then tick the families to update (families selected in a view or picked " +
                          "in the Project Browser are pre-ticked). Each ticked family is opened, given its thumbnail (and the BIM family parameters " +
                          "if enabled in Settings), saved with the thumbnail view as its own preview image and loaded back into the project." +
                          "\n\nGreyed out in the family editor: use Update Current there.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("FamilyThumbnailBatch", 32),
                Image = Icon("FamilyThumbnailBatch", 16),
            });
            familyThumbnailButton?.AddPushButton(new PushButtonData(
                "RevoBIM_FamilyThumbnailSettings", "Thumbnail: Settings", dll, typeof(Commands.FamilyThumbnailSettingsCommand).FullName)
            {
                ToolTip = "Family Thumbnail settings - appearance by family kind and category, view options, export folder and gradient background. " +
                          "Family Harvester uses the same look and the same creator, revision and date parameters.",
                AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                LargeImage = Icon("FamilyThumbnailSettings", 32),
                Image = Icon("FamilyThumbnailSettings", 16),
            });

            // --- Point Cloud (pyRevit: Point Cloud.panel): one "Point Cloud Tools" dropdown holding Cloud Manager, Click to RVT Element, the
            // nine Cloud View tools in pyRevit's (alphabetical) order, then Show/Hide Clouds, a separator between the groups
            // (a dropdown cannot sit inside another dropdown).
            RibbonPanel pointCloud = app.CreateRibbonPanel(TabName, "Point Cloud");
            var pointCloudTools = new PulldownButtonData("RevoBIM_PointCloudTools", "Point Cloud\nTools")
            {
                ToolTip = "Point cloud tools: Cloud Manager, Click to RVT Element, Clip Cloud, Cloud Cleaner, Cloud Deviation, Cloud Slice, Cloud View " +
                          "Settings, Colour Cycle, Point Cloud 3D Selection, Review View, Scan Navigator and Show/Hide Clouds. " +
                          "No tool ever changes a view template.",
                LargeImage = Icon("PointCloudToolsFolder", 32),
                Image = Icon("PointCloudToolsFolder", 16),
            };
            var pointCloudButton = pointCloud.AddItem(pointCloudTools) as PulldownButton;
            pointCloudButton?.AddPushButton(new PushButtonData("RevoBIM_CloudManager", "Cloud Manager", dll, typeof(Commands.CloudManagerCommand).FullName)
            {
                ToolTip = "A docked pane for the point clouds: show one zone or a run of storeys in every view, draw zones or make them from scope " +
                          "boxes, rooms or the selection, save presets for the team, and set which clouds a view shows and how they are coloured.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("CloudManager", 32),
                Image = Icon("CloudManager", 16),
            });
            pointCloudButton?.AddPushButton(new PushButtonData("RevoBIM_ClickToRvt", "Click to RVT Element", dll, typeof(Commands.ClickToRvtCommand).FullName)
            {
                ToolTip = "Drag a box round a group of scan points in a linked point cloud, say what they are (pipe, duct, cable tray, conduit, " +
                          "wall, floor, ceiling, column or beam) or leave it on Auto-detect, and the element is placed along the selection at the " +
                          "closest type and size the project has.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ClickToRvt", 32),
                Image = Icon("ClickToRvt", 16),
            });
            pointCloudButton?.AddSeparator();
            foreach (var cv in new[]
            {
                new[] { "CloudClip", "Clip Cloud", typeof(Commands.CloudClipCommand).FullName,
                        "Section box round the selection, a picked room/space/element, or (Esc) the plan's level range. Shift+click removes the box." },
                new[] { "CloudCleaner", "Cloud Cleaner", typeof(Commands.CloudCleanerCommand).FullName,
                        "Temporarily hide parts of the point cloud: cut away clutter or keep a box, undo, reset. Not saved with the model." },
                new[] { "CloudDeviation", "Cloud Deviation", typeof(Commands.CloudDeviationCommand).FullName,
                        "Measure how far modelled elements sit from the scan, colour them OK / Check / Off and export an as-built CSV." },
                new[] { "CloudSlice", "Cloud Slice", typeof(Commands.CloudSliceCommand).FullName,
                        "Two clicks on the cloud make a thin section slice view. Shift+click: a horizontal slab between two diagonal clicks." },
                new[] { "CloudViewSettings", "Cloud View Settings", typeof(Commands.CloudViewSettingsCommand).FullName,
                        "Cloud Slice section view type, depth and margins; Scan Navigator camera size." },
                new[] { "CloudColourCycle", "Colour Cycle", typeof(Commands.CloudColourCycleCommand).FullName,
                        "Step the active view's point clouds through RGB, Elevation, Intensity, Normals and Single colour. Shift+click goes back to RGB." },
                new[] { "CloudSelect3D", "Point Cloud 3D Selection", typeof(Commands.CloudSelect3DCommand).FullName,
                        "Click points on the cloud, press Finish, and a reused 3D view opens with its section box round them." },
                new[] { "CloudReviewView", "Review View", typeof(Commands.CloudReviewViewCommand).FullName,
                        "Open your own review 3D view (no template, clouds on) boxed to the area you were looking at. Click again in it to go back. " +
                        "Shift+click clears its colour overrides." },
                new[] { "CloudScanNavigator", "Scan Navigator", typeof(Commands.CloudScanNavigatorCommand).FullName,
                        "List scan positions, go to a scan in a perspective view, isolate or hide scans and colour each scan differently." },
            })
            {
                pointCloudButton?.AddPushButton(new PushButtonData("RevoBIM_" + cv[0], cv[1], dll, cv[2])
                {
                    ToolTip = cv[3],
                    AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                    LargeImage = Icon(cv[0], 32),
                    Image = Icon(cv[0], 16),
                });
            }
            pointCloudButton?.AddSeparator();
            pointCloudButton?.AddPushButton(new PushButtonData("RevoBIM_ShowHideClouds", "Show/Hide Clouds", dll, typeof(Commands.ShowHideCloudsCommand).FullName)
            {
                ToolTip = "Show or hide all point clouds in the active view. Hides the point cloud elements themselves, so view templates never get in the way.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ShowHideClouds", 32),
                Image = Icon("ShowHideClouds", 16),
            });

            // --- Sheet Tools (pyRevit: Sheet Tools.panel)
            RibbonPanel sheetTools = app.CreateRibbonPanel(TabName, "Sheet Tools");
            var proSheets = new PushButtonData(
                "RevoBIM_ProSheetsExporter", "Pro Sheets\nExporter", dll, typeof(Commands.ProSheetsExporterCommand).FullName)
            {
                ToolTip = "RevoBIM Pro Sheets Exporter. Batch export sheets and views to PDF and DWG with custom file " +
                          "naming built from sheet parameters, output folders driven by project parameters, and export " +
                          "templates saved per project.\n\nOpens modeless, so Revit stays usable while it is open. Sheets " +
                          "selected before launching arrive already isolated on the first page.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ProSheetsExporter", 32),
                Image = Icon("ProSheetsExporter", 16),
            };
            sheetTools.AddItem(proSheets);
            sheetTools.AddItem(new PushButtonData(
                "RevoBIM_IfcExport", "IFC\nExport", dll, typeof(Commands.IfcExportCommand).FullName)
            {
                ToolTip = "IFC Export. Export 3D views to IFC and nothing else, with the same setups, correct MEP classes and " +
                          "family rules as Pro Sheets Exporter and Model Cleanup. Reads the project's own IFC setups and can save " +
                          "one back to it. If Revit's exporter fails, it is tried again with simpler settings.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("IfcExport", 32),
                Image = Icon("IfcExport", 16),
            });
            sheetTools.AddItem(new PushButtonData(
                "RevoBIM_NwcExport", "NWC\nExport", dll, typeof(Commands.NwcExportCommand).FullName)
            {
                ToolTip = "NWC Export. Export 3D views to Navisworks and nothing else, with the same settings as Model Cleanup. " +
                          "Needs Autodesk's Navisworks exporter for this version of Revit.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("NwcExport", 32),
                Image = Icon("NwcExport", 16),
            });
            var revisionManager = new PushButtonData(
                "RevoBIM_RevisionManager", "Revision\nManager", dll, typeof(Commands.RevisionManagerCommand).FullName)
            {
                ToolTip = "RevoBIM Revision Manager. Add, edit, reorder, merge and delete the project's revisions, with " +
                          "how many sheets use each one, a search on every column, and columns of your own such as " +
                          "Revision notes - kept in the model and pushed into sheet or revision cloud parameters if you " +
                          "map them.\n\nNothing is written until Apply. Also opens from the Document Register tab in " +
                          "Pro Sheets Exporter.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("RevisionManager", 32),
                Image = Icon("RevisionManager", 16),
            };
            sheetTools.AddItem(revisionManager);
            var sheetToolsDropdown = new PulldownButtonData("RevoBIM_SheetTools", "Sheet\nTools")
            {
                ToolTip = "Sheet tools: Auto RevCloud, Callout to 3D, Floors to 3D and Redline.",
                LargeImage = Icon("SheetToolsFolder", 32),
                Image = Icon("SheetToolsFolder", 16),
            };
            var sheetToolsButton = sheetTools.AddItem(sheetToolsDropdown) as PulldownButton;
            sheetToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_AutoRevCloud", "Auto\nRevCloud", dll, typeof(Commands.AutoRevCloudCommand).FullName)
            {
                ToolTip = "Auto RevCloud - compare the model against a linked previous version and revision cloud what " +
                          "changed, grouped where the changes sit close together.\n\nLink the previous issue of the model, " +
                          "pick it, list the views to check and the revision the clouds go on. Opens modeless, so Revit " +
                          "stays usable while it is open.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("AutoRevCloud", 32),
                Image = Icon("AutoRevCloud", 16),
            });
            var calloutTo3D = new PushButtonData(
                "RevoBIM_CalloutTo3D", "Callout\nto 3D", dll, typeof(Commands.CalloutTo3DCommand).FullName)
            {
                ToolTip = "Every callout in the project in one table. Pick the callouts, set how many sections to cut " +
                          "across each one, and the tool creates a 3D cropped to the callout, the section array, and a " +
                          "new sheet with all of it laid out.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("CalloutTo3D", 32),
                Image = Icon("CalloutTo3D", 16),
            };
            sheetToolsButton?.AddPushButton(calloutTo3D);
            // Floors to 3D (new, not in pyRevit): a cropped 3D view of each floor.
            sheetToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_FloorsTo3D", "Floors\nto 3D", dll, typeof(Commands.FloorsTo3DCommand).FullName)
            {
                ToolTip = "A 3D view of each floor. Tick the plan views to build from, choose the view template and how far " +
                          "the section box reaches from the levels below and above, and check the names (a prefix, then the " +
                          "level). Every name, level, distance and template can be changed row by row before anything is made.\n\n" +
                          "Plan views selected in the Project Browser arrive ticked.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("FloorsTo3D", 32),
                Image = Icon("FloorsTo3D", 16),
            });
            // Redline (new, not in pyRevit): opens the RevoBIM Redline app (RevoBIM.Redline\), installed beside the add-in.
            sheetToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_Redline", "Redline", dll, typeof(Commands.RedlineCommand).FullName)
            {
                ToolTip = "Opens RevoBIM Redline, for looking through and marking up PDF drawings outside Revit: tabs, search, bookmarks and " +
                          "layers, dark paper, and printing to scale.\n\nIf it is already open, it comes to the front.",
                AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                LargeImage = Icon("Redline", 32),
                Image = Icon("Redline", 16),
            });

            // --- Schematic (pyRevit: Schematic.panel)
            RibbonPanel schematic = app.CreateRibbonPanel(TabName, "Schematic");
            var schematicTools = new PulldownButtonData("RevoBIM_SchematicTools", "Schematic\nTools")
            {
                ToolTip = "Schematic tools: Schematic Builder and Schematic Marriage.",
                LargeImage = Icon("SchematicToolsFolder", 32),
                Image = Icon("SchematicToolsFolder", 16),
            };
            var schematicToolsButton = schematic.AddItem(schematicTools) as PulldownButton;
            schematicToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_SchematicBuilder", "Schematic\nBuilder", dll, typeof(Commands.SchematicBuilderCommand).FullName)
            {
                ToolTip = "Build MEP schematics in drafting views from the model - level lines, equipment as detail items clustered by room, " +
                          "LV feeders routed from the circuits, and duct and pipe risers and branches from the systems joining the equipment. " +
                          "Tabs per schematic type; Settings for the shared standards.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("SchematicBuilder", 32),
                Image = Icon("SchematicBuilder", 16),
            });
            schematicToolsButton?.AddPushButton(new PushButtonData(
                "RevoBIM_SchematicMarriage", "Schematic\nMarriage", dll, typeof(Commands.SchematicMarriageCommand).FullName)
            {
                ToolTip = "Marry a source element to a target element or detail item, keep the pairs in the model, and push parameter " +
                          "values from each source to its target with Parameter Push Templates (Update Data).",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("SchematicMarriage", 32),
                Image = Icon("SchematicMarriage", 16),
            });

            // --- "RevoBIM" panel on the Modify tab, shown only while a sheet or view is selected.
            //     Built here with the normal API on the RevoBIM tab, then moved across by
            //     UI\Ribbon\ModifyTabPanel.cs: Revit's API cannot add to the Modify tab itself.
            RibbonPanel modifyPanel = app.CreateRibbonPanel(TabName, UI.Ribbon.ModifyTabPanel.PanelName);
            modifyPanel.AddItem(new PushButtonData(
                "RevoBIM_ProSheetsExporter_Modify", "Pro Sheets\nExporter", dll, typeof(Commands.ProSheetsExporterCommand).FullName)
            {
                ToolTip = proSheets.ToolTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ProSheetsExporter", 32),
                Image = Icon("ProSheetsExporter", 16),
            });
            modifyPanel.AddItem(new PushButtonData(
                "RevoBIM_RevisionManager_Modify", "Revision\nManager", dll, typeof(Commands.RevisionManagerCommand).FullName)
            {
                ToolTip = revisionManager.ToolTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("RevisionManager", 32),
                Image = Icon("RevisionManager", 16),
            });

            // --- "Nudge" panel on the Modify tab, shown only while model elements are selected:
            //     Nudge Up and Nudge Down.
            RibbonPanel nudgePanel = app.CreateRibbonPanel(TabName, UI.Ribbon.ModifyTabPanel.NudgePanelName);
            nudgePanel.AddItem(new PushButtonData(
                "RevoBIM_NudgeUp_Modify", "Nudge\nUp", dll, typeof(Commands.NudgeUpCommand).FullName)
            {
                ToolTip = nudgeUpTip,
                LargeImage = Icon("NudgeUp", 32),
                Image = Icon("NudgeUp", 16),
            });
            nudgePanel.AddItem(new PushButtonData(
                "RevoBIM_NudgeDown_Modify", "Nudge\nDown", dll, typeof(Commands.NudgeDownCommand).FullName)
            {
                ToolTip = nudgeDownTip,
                LargeImage = Icon("NudgeDown", 32),
                Image = Icon("NudgeDown", 16),
            });

            // --- "Electrical Wire" panel on the Modify tab, shown only while a wire, a circuit, an
            //     electrical fixture or a lighting fixture is selected: Apply Wire Types, Re-Route
            //     Wires and Align Wire Ends.
            RibbonPanel wirePanel = app.CreateRibbonPanel(TabName, UI.Ribbon.ModifyTabPanel.WirePanelName);
            wirePanel.AddItem(new PushButtonData(
                "RevoBIM_ApplyWireTypes_Modify", "Apply Wire\nTypes", dll, typeof(Commands.ApplyWireTypesCommand).FullName)
            {
                ToolTip = applyWireTypesTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ApplyWireTypes", 32),
                Image = Icon("ApplyWireTypes", 16),
            });
            wirePanel.AddItem(new PushButtonData(
                "RevoBIM_ReRouteWires_Modify", "Re-Route\nWires", dll, typeof(Commands.ReRouteWiresCommand).FullName)
            {
                ToolTip = reRouteWiresTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("ReRouteWires", 32),
                Image = Icon("ReRouteWires", 16),
            });
            wirePanel.AddItem(new PushButtonData(
                "RevoBIM_AlignWireEnds_Modify", "Align Wire\nEnds", dll, typeof(Commands.AlignWireEndsCommand).FullName)
            {
                ToolTip = alignWireEndsTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("AlignWireEnds", 32),
                Image = Icon("AlignWireEnds", 16),
            });
            wirePanel.AddItem(new PushButtonData(
                "RevoBIM_SelectionOnNewCircuit_Modify", "Selection on\nNew Circuit", dll, typeof(Commands.SelectionOnNewCircuitCommand).FullName)
            {
                ToolTip = selectionOnNewCircuitTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("SelectionOnNewCircuit", 32),
                Image = Icon("SelectionOnNewCircuit", 16),
            });
            // Modify tab only: it needs a fixture, wire or circuit selected, which is when this panel shows.
            wirePanel.AddItem(new PushButtonData(
                "RevoBIM_FindInCircuitManager_Modify", "Find in\nCircuit Manager", dll, typeof(Commands.FindInCircuitManagerCommand).FullName)
            {
                ToolTip = "Opens Circuit Manager and takes it to the circuit the selected lighting fixture, electrical fixture, wire or circuit is on: " +
                          "its row is selected, its panel group opened and scrolled into view. Several selected elements go to all their circuits.",
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("CircuitManager", 32),
                Image = Icon("CircuitManager", 16),
            });
            // --- "CAD Link" panel on the Modify tab, shown only while a linked CAD file is selected: Open CAD Link.
            RibbonPanel cadPanel = app.CreateRibbonPanel(TabName, UI.Ribbon.ModifyTabPanel.CadPanelName);
            cadPanel.AddItem(new PushButtonData(
                "RevoBIM_OpenCadLink_Modify", "Open CAD\nLink", dll, typeof(Commands.OpenCadLinkCommand).FullName)
            {
                ToolTip = openCadLinkTip,
                AvailabilityClassName = typeof(Commands.OpenCadLinkAvailability).FullName,
                LargeImage = Icon("OpenCadLink", 32),
                Image = Icon("OpenCadLink", 16),
            });
            cadPanel.AddItem(new PushButtonData(
                "RevoBIM_OpenCadFolder_Modify", "Open CAD\nFile Folder", dll, typeof(Commands.OpenCadFileFolderCommand).FullName)
            {
                ToolTip = openCadFolderTip,
                AvailabilityClassName = typeof(Commands.OpenCadLinkAvailability).FullName,
                LargeImage = Icon("OpenCadFolder", 32),
                Image = Icon("OpenCadFolder", 16),
            });
            cadPanel.AddItem(new PushButtonData(
                "RevoBIM_UpdateCadLink_Modify", "Update CAD\nLink", dll, typeof(Commands.UpdateCadLinkCommand).FullName)
            {
                ToolTip = updateCadLinkTip,
                AvailabilityClassName = typeof(Commands.OpenCadLinkAvailability).FullName,
                LargeImage = Icon("UpdateCadLink", 32),
                Image = Icon("UpdateCadLink", 16),
            });
            // --- "FAB Parts" panel on the Modify tab, shown only while a fabrication ductwork part is selected: FAB Connect.
            RibbonPanel fabPanel = app.CreateRibbonPanel(TabName, UI.Ribbon.ModifyTabPanel.FabPanelName);
            fabPanel.AddItem(new PushButtonData(
                "RevoBIM_FabConnect_Modify", "FAB\nConnect", dll, typeof(Commands.FabConnectCommand).FullName)
            {
                ToolTip = fabConnectTip,
                AvailabilityClassName = typeof(Commands.ProjectDocumentAvailability).FullName,
                LargeImage = Icon("FabConnect", 32),
                Image = Icon("FabConnect", 16),
            });
            // --- "CoordScape" panel on the Modify tab, shown only while a 3D view's section box is selected: CoordScape.
            RibbonPanel boxPanel = app.CreateRibbonPanel(TabName, UI.Ribbon.ModifyTabPanel.BoxPanelName);
            boxPanel.AddItem(new PushButtonData(
                "RevoBIM_CoordScape_Modify", "CoordScape", dll, typeof(Commands.CoordScapeCommand).FullName)
            {
                ToolTip = coordScapeTip,
                LargeImage = Icon("CoordScape", 32),
                Image = Icon("CoordScape", 16),
            });
            UI.Ribbon.ModifyTabPanel.Install(app, TabName);

            // --- About: always the last panel, on the right of the tab. Build version and release date.
            RibbonPanel about = app.CreateRibbonPanel(TabName, "About");
            about.AddItem(new PushButtonData(
                "RevoBIM_About", "About", dll, typeof(Commands.AboutCommand).FullName)
            {
                ToolTip = "RevoBIM Tools: the build version installed and the date it was released.",
                AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                LargeImage = Icon("About", 32),
                Image = Icon("About", 16),
            });
            about.AddItem(new PushButtonData(
                "RevoBIM_BringWindowsIn", "Bring\nWindows In", dll, typeof(Commands.BringWindowsInCommand).FullName)
            {
                ToolTip = "Brings every open RevoBIM tool window onto the monitor Revit is on: un-minimised, " +
                          "shrunk to fit and centred. Use it when a window is off-screen after a monitor was " +
                          "unplugged, or its title bar cannot be reached.",
                AvailabilityClassName = typeof(Commands.AlwaysAvailable).FullName,
                LargeImage = Icon("BringWindowsIn", 32),
                Image = Icon("BringWindowsIn", 16),
            });

#if !REVIT2023 && !REVIT2024
            // Right-click menu (Revit 2025+): one creator for every RevoBIM entry, so each shows once:
            // "Open in ProSheets", "Express Export", "Run Bulk Rename" and, with a CAD link selected, "Open CAD Link".
            Commands.RevoBimContextMenu.Register(app);
#endif

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication app) => Result.Succeeded;

        /// <summary>
        /// A tool's ribbon icon from Resources\&lt;tool&gt;\icon.png (embedded), or
        /// icon.dark.png when Revit's UI theme is dark. Null if it cannot be read,
        /// so a missing icon never stops the ribbon loading.
        /// </summary>
        private static BitmapImage Icon(string tool, int size)
        {
            try
            {
                string file = IsDarkUi() ? "icon.dark.png" : "icon.png";
                string name = "RevoBIM.Resources." + tool + "." + file;
                Assembly assembly = Assembly.GetExecutingAssembly();
                // A tool with no dark icon (the pyRevit original had none) uses its light one.
                using (Stream stream = assembly.GetManifestResourceStream(name)
                                       ?? assembly.GetManifestResourceStream("RevoBIM.Resources." + tool + ".icon.png"))
                {
                    if (stream == null) return null;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.StreamSource = stream;
                    image.DecodePixelWidth = size;
                    image.DecodePixelHeight = size;
                    image.CacheOption = BitmapCacheOption.OnLoad;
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

        private static bool IsDarkUi()
        {
            try
            {
                return UIThemeManager.CurrentTheme == UITheme.Dark;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
