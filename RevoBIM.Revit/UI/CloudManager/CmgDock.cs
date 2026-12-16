using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.CloudManager;
using RevoBIM.Tools.CloudView;
using RevoBIM.UI.ClickToRvt;
using RevoBIM.UI.CloudView;

using Border = System.Windows.Controls.Border;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.CloudManager
{
    /// <summary>
    /// Cloud Manager's Revit dockable pane: <see cref="CmgPane"/> in a host registered from App.OnStartup (Revit takes a pane
    /// only then) and built the first time it is seen. Every press runs as one job in the pane's ExternalEvent and comes back
    /// with a fresh reading of the project.
    /// </summary>
    internal static class CmgDock
    {
        private static readonly Guid PaneGuid = new Guid("c2f4a9d1-63be-4a57-9d08-71e5b04c8f36");
        private const string Title = "RevoBIM Cloud Manager";
        private const string Tool = CmgCore.Tool;

        private static bool registered, built;
        /// <summary>Only a background refresh is waiting: nobody needs telling when Revit is too busy for it.</summary>
        private static bool quiet;
        private static ApiRunner runner;
        private static Border shell;
        private static CmgPane pane;
        private static DateTime lastAsked = DateTime.MinValue;

        private static DockablePaneId PaneId() => new DockablePaneId(PaneGuid);

        /// <summary>Called from App.OnStartup. Never throws.</summary>
        public static void Register(UIControlledApplication app)
        {
            try
            {
                shell = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x32, 0x3F)),
                    Child = new TextBlock { Text = "Cloud Manager opens here.", Foreground = Brushes.White, Margin = new Thickness(12) },
                };
                shell.IsVisibleChanged += (s, e) =>
                {
                    if (!(bool)e.NewValue) return;
                    Build();
                    lastAsked = DateTime.MinValue;
                    AskRead();
                };
                // an undo in Revit, or a new cloud or scope box, while the mouse was in the model
                shell.MouseEnter += (s, e) => AskRead();
                app.RegisterDockablePane(PaneId(), Title, new Provider());
                registered = true;
                app.ViewActivated += (s, e) =>
                {
                    if (pane == null || !shell.IsVisible || pane.Editing) return;
                    Fill(() => CmgRevit.Read(new UIDocument(e.Document)));
                };
#if !REVIT2023
                app.ThemeChanged += (s, e) => Retheme();
#endif
                SystemTheme.Watch(Retheme);
                Events();
            }
            catch (Exception err)
            {
                CvCore.Log(Tool, "pane registration: " + err);
            }
            try
            {
                CmgRevit.WatchOpening(app);
            }
            catch (Exception err)
            {
                CvCore.Log(Tool, "open hook not set: " + err.Message);
            }
        }

        private static void Retheme()
        {
            try
            {
                if (pane != null) pane.View.Dispatcher.BeginInvoke(new Action(pane.RefreshTheme));
            }
            catch (Exception)
            {
            }
        }

        private static bool Events()
        {
            if (runner != null) return true;
            try
            {
                runner = new ApiRunner("RevoBIM Cloud Manager").CreateEvent();
                runner.Dispatcher = shell.Dispatcher;
                runner.DropOnWatchdog = true;
                runner.Log = s =>
                {
                    if (!s.Contains("'read'")) CvCore.Log(Tool, s);
                };
                runner.OnBusy = on => pane?.Busy(on);
                runner.OnWatchdog = n =>
                {
                    if (!quiet) pane?.Status("Revit did not answer: finish what it is doing and try again", "Orange");
                };
                return true;
            }
            catch (Exception err)
            {
                runner = null;
                CvCore.Log(Tool, "pane event: " + err.Message);
                return false;
            }
        }

        /// <summary>From the ribbon button: show the pane, or say why it cannot be.</summary>
        public static void Open(UIApplication app)
        {
            if (!registered) throw new CvUserError("Revit did not accept the Cloud Manager pane when it started. Restart Revit and try again.");
            Events();
            DockablePane p = app.GetDockablePane(PaneId());
            p.Show();
            Build();
            Fill(() => CmgRevit.Read(app.ActiveUIDocument));
        }

        private static void Fill(Func<CmgSnap> read)
        {
            try
            {
                if (pane != null) pane.Show(read());
            }
            catch (Exception err)
            {
                CvCore.Log(Tool, "read failed: " + err);
            }
        }

        private static void Build()
        {
            if (built) return;
            built = true;
            try
            {
                pane = new CmgPane { Send = Send, AutoDark = () => ChromeConfig.CanvasIsDark() == true };
                pane.RefreshTheme();
                shell.Child = pane.View;
                // three slow clicks on the logo open the RevoBIM Arcade (a pane has no window of its own for EggHook)
                var counter = new SlowClickCounter();
                pane.Logo.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    try
                    {
                        if (!counter.Click(e.Timestamp)) return;
                        e.Handled = true;
                        ArcadeLauncher.Launch(null, pane.Theme);
                    }
                    catch (Exception)
                    {
                    }
                };
                CvCore.LogStart(Tool, "pane built");
            }
            catch (Exception err)
            {
                pane = null;
                CvCore.Log(Tool, "pane build failed: " + err);
                shell.Child = new TextBox
                {
                    Text = "Cloud Manager could not be built. Copy this and send it over.\n\n" + err, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(10), BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Brushes.White,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                };
            }
        }

        /// <summary>A quiet refresh, at most every three seconds, never over a running job or a name being typed.</summary>
        private static void AskRead()
        {
            if (pane == null || runner == null || runner.Busy || pane.Editing) return;
            if ((DateTime.Now - lastAsked).TotalSeconds < 3) return;
            lastAsked = DateTime.Now;
            quiet = true;
            runner.OnBusy = null;   // no flicker for a refresh
            runner.Submit("read", app => CmgRevit.Read(app.ActiveUIDocument), (result, error) =>
            {
                if (result != null && !pane.Editing) pane.Show((CmgSnap)result);
            });
            runner.OnBusy = on => pane?.Busy(on);
        }

        private static bool Send(string verb, string[] a)
        {
            if (!Events()) return false;
            quiet = false;
            CvCore.Log(Tool, "asked: " + verb + " " + string.Join(" | ", a));
            return runner.Submit(verb, app =>
            {
                string message = "";
                bool bad = false;
                try
                {
                    UIDocument uidoc = app.ActiveUIDocument;
                    if (uidoc == null || uidoc.Document.IsFamilyDocument) throw new CvUserError("open a project first");
                    message = Do(app, uidoc, verb, a) ?? "";
                }
                catch (CvUserError err)
                {
                    message = err.Message.Length == 0 ? "Failed" : char.ToUpper(err.Message[0], CultureInfo.CurrentCulture) + err.Message.Substring(1);
                    bad = true;
                    CvCore.Log(Tool, verb + " refused: " + err.Message);
                }
                catch (Exception err)
                {
                    message = "That did not work: " + err.Message + " (details in " + CvCore.LogPath(Tool) + ")";
                    bad = true;
                    CvCore.Log(Tool, verb + " failed: " + err);
                }
                CmgSnap s = CmgRevit.Read(app.ActiveUIDocument);
                s.Message = message;
                s.Bad = bad;
                return s;
            }, (result, error) =>
            {
                if (result != null) pane?.Show((CmgSnap)result);
                else pane?.Status("The project could not be read - see " + CvCore.LogPath(Tool), "Red");
            });
        }

        private static string Do(UIApplication app, UIDocument uidoc, string verb, string[] a)
        {
            Func<string, string> orNull = s => string.IsNullOrEmpty(s) ? null : s;
            Func<string, long> id = s => long.Parse(s, CultureInfo.InvariantCulture);
            switch (verb)
            {
                case "apply":
                    var state = new CmgState { ZoneId = a[0], Bottom = a[1], Top = a[2] };
                    CmgRevit.Apply(uidoc, state);
                    return state.Empty ? "Whole cloud showing" : "Done";
                case "undo":
                    CmgRevit.Step(uidoc, true);
                    return "Undone";
                case "redo":
                    CmgRevit.Step(uidoc, false);
                    return "Redone";
                case "reset":
                    CmgRevit.Reset(uidoc);
                    return "Whole cloud showing";
                case "draw": return CmgRevit.DrawZone(uidoc, orNull(a[0]));
                case "click": return CmgRevit.ClickZone(uidoc);
                case "selection": return CmgRevit.ZonesFromSelection(uidoc);
                case "scope": return CmgRevit.ZonesFromScopeBoxes(uidoc, a.Skip(1).ToList(), a[0] == "1");
                case "preset": return CmgRevit.SavePreset(uidoc, orNull(a[0]));
                case "look": return CmgRevit.SaveLook(uidoc, orNull(a[0]));
                case "applylook":
                    CmgRevit.ApplyLook(uidoc, a[0]);
                    return "Look used on this view";
                case "rename": return CmgRevit.Rename(uidoc, a[0], a[1]);
                case "duplicate": return CmgRevit.Duplicate(uidoc, a[0]);
                case "delete": return CmgRevit.Delete(uidoc, a[0]);
                case "show":
                    CmgRevit.ShowCloud(uidoc, id(a[0]), a[1] == "1");
                    return "Done";
                case "showall":
                    CmgRevit.ShowAll(uidoc, a[0] == "1");
                    return "Done";
                case "only":
                    CmgRevit.Only(uidoc, id(a[0]));
                    return "Done";
                case "zoom":
                    CmgRevit.ZoomTo(uidoc, id(a[0]));
                    return "";
                case "mode":
                    CmgRevit.SetMode(uidoc, a[0]);
                    return "Coloured: " + CmgCore.ModeLabel(a[0]).ToLowerInvariant();
                case "graphics":
                    CmgRevit.SetGraphics(uidoc, a[0] == "1", int.Parse(a[1], CultureInfo.InvariantCulture));
                    return "Done";
                case "convert":
                    C2rWindow.Launch(app);
                    return "Click to RVT is open";
                case "check":
                    int n = CmgRevit.SelectInZone(uidoc);
                    if (n == 0) return "No pipes, ducts, trays, conduits or structure modelled in this area yet";
                    if (!CvWindow.BringBackOpen(CvDeviation.Tool)) new CvDeviationWindow(app).Show();
                    return n + " elements selected: press Use selection, then Measure, in Cloud Deviation";
                case "cleaner":
                    if (!CvWindow.BringBackOpen(CvCleaner.Tool)) new CvCleanerWindow(app).Show();
                    return "Cloud Cleaner is open";
                default:
                    throw new CvUserError("unknown request " + verb);
            }
        }

        private sealed class Provider : IDockablePaneProvider
        {
            public void SetupDockablePane(DockablePaneProviderData data)
            {
                data.FrameworkElement = shell;
                data.InitialState = new DockablePaneState { DockPosition = DockPosition.Tabbed, TabBehind = DockablePanes.BuiltInDockablePanes.ProjectBrowser };
                try
                {
                    data.VisibleByDefault = false;
                }
                catch (Exception)
                {
                }
            }
        }
    }
}
