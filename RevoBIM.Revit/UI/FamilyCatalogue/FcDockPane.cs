using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FamilyCatalogue;

using Border = System.Windows.Controls.Border;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.FamilyCatalogue
{
    /// <summary>
    /// The docked Family Catalogue: FcDock (shared with the app, which draws it without Revit) inside a Revit dockable
    /// pane. Revit only sets a pane up while it is starting, so Register is called from App.OnStartup; the pane stays
    /// hidden until the large window's "Docked app" button asks for it, and its "Large" button goes back the other way.
    /// Loading goes through its own FcHandler, like the large window's.
    /// </summary>
    internal static class FcDockPane
    {
        private static readonly Guid PaneGuid = new Guid("6B0E5E0C-5B8E-4E63-9B4B-1F3C2B7A9D41");
        private const string Title = "RevoBIM Family Catalogue";

        private static bool registered;
        private static int year;
        private static UIApplication uiapp;
        private static FcHandler handler;
        private static ExternalEvent switcher;
        private static bool toDock;
        private static Border shell;
        private static FcDock dock;
        private static FcSettings settings;
        private static bool built;
        private static DateTime lastAsked = DateTime.MinValue;

        /// <summary>The pane exists in this Revit session: the large window can offer to switch to it.</summary>
        public static bool Registered { get { return registered; } }

        private static DockablePaneId PaneId() { return new DockablePaneId(PaneGuid); }

        /// <summary>Called from App.OnStartup. Never throws: without the pane the large window simply has no Docked app button.</summary>
        public static void Register(UIControlledApplication app)
        {
            try
            {
                int.TryParse(app.ControlledApplication.VersionNumber, out year);
                if (year < FcCore.MinRevitYear) return;

                app.ControlledApplication.ApplicationInitialized += (sender, args) =>
                {
                    try { uiapp = new UIApplication((Autodesk.Revit.ApplicationServices.Application)sender); }
                    catch (Exception err) { FcCore.Log("dock pane uiapp: " + err.Message); }
                };

                shell = new Border { Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x32, 0x3F)) };
                shell.IsVisibleChanged += (a, e) =>
                {
                    if ((bool)e.NewValue) OnShown();
                };
                // the project may have gained or lost families while the mouse was elsewhere
                shell.MouseEnter += (a, e) => AskProject();

                app.RegisterDockablePane(PaneId(), Title, new Provider());
                registered = true;

                try
                {
                    handler = new FcHandler();
                    handler.Event = ExternalEvent.Create(handler);
                    handler.Done = Done;
                    switcher = ExternalEvent.Create(new Switch());
                }
                catch (Exception err)
                {
                    // made on first use instead (see Events)
                    handler = null;
                    switcher = null;
                    FcCore.Log("dock pane events at start up: " + err.Message);
                }

                app.ViewActivated += (sender, args) =>
                {
                    try
                    {
                        if (dock != null && shell.IsVisible) dock.SetInProject(FcHandler.FamilyNames(args.Document));
                    }
                    catch (Exception err)
                    {
                        FcCore.Log("dock pane view activated: " + err.Message);
                    }
                };
#if !REVIT2023
                app.ThemeChanged += (sender, args) =>
                {
                    try { dock?.RefreshTheme(); }
                    catch (Exception err) { FcCore.Log("dock pane theme: " + err.Message); }
                };
#endif
                try
                {
                    // on its Auto theme the pane follows Windows, so it is told when Windows switches light / dark
                    RevoBIM.Helpers.SystemTheme.Watch(() =>
                    {
                        try { dock?.RefreshTheme(); }
                        catch (Exception err) { FcCore.Log("dock pane theme: " + err.Message); }
                    });
                }
                catch (Exception err)
                {
                    FcCore.Log("dock pane Windows theme watch: " + err.Message);
                }
            }
            catch (Exception err)
            {
                registered = false;
                FcCore.Log("dock pane not registered: " + err);
            }
        }

        private static string RevitTheme()
        {
            string system = RevoBIM.Helpers.SystemTheme.Name();
            if (system != null) return system;
            try { return UIThemeManager.CurrentTheme == UITheme.Dark ? "dark" : "light"; }
            catch (Exception) { return "dark"; }
        }

        private static void Done(System.Collections.Generic.ICollection<string> names, string message, bool bad)
        {
            if (dock == null) return;
            if (names != null) dock.SetInProject(names);
            if (message != null) dock.Status(message, bad);
        }

        /// <summary>
        /// The two external events, made in a command or an event when they could not be made at start up. False when
        /// there are still none (Revit only makes one inside an API call).
        /// </summary>
        private static bool Events()
        {
            if (handler != null && switcher != null) return true;
            try
            {
                handler = new FcHandler();
                handler.Event = ExternalEvent.Create(handler);
                handler.Done = Done;
                switcher = ExternalEvent.Create(new Switch());
                return true;
            }
            catch (Exception err)
            {
                handler = null;
                switcher = null;
                FcCore.Log("dock pane events: " + err.Message);
                return false;
            }
        }

        /// <summary>Asks Revit (through the external event, with nothing queued) which families the project holds now.</summary>
        private static void AskProject()
        {
            try
            {
                if (dock == null || handler == null || handler.Queue.Count > 0) return;
                if ((DateTime.Now - lastAsked).TotalSeconds < 3) return;
                lastAsked = DateTime.Now;
                handler.Event.Raise();
            }
            catch (Exception err)
            {
                FcCore.Log("dock pane refresh: " + err.Message);
            }
        }

        private static void OnShown()
        {
            Build();
            if (dock == null) return;
            try
            {
                settings.Reread();   // the app or the large window may have changed the libraries
                dock.Shown();
                lastAsked = DateTime.MinValue;
                AskProject();
            }
            catch (Exception err)
            {
                FcCore.Log("dock pane shown: " + err);
            }
        }

        /// <summary>The catalogue is built the first time the pane is seen, not while Revit starts.</summary>
        private static void Build()
        {
            if (built) return;
            built = true;
            try
            {
                settings = FcSettings.Load();
                var host = new FcHost
                {
                    Manage = false,
                    RevitYear = year,
                    User = uiapp?.Application.Username ?? Environment.UserName,
                    Owner = MainWindow(),
                    AutoTheme = RevitTheme,
                    Load = (records, place) =>
                    {
                        if (!Events())
                        {
                            dock.Status("Revit is busy: try again in a moment.", true);
                            return;
                        }
                        handler.Root = dock.Root;
                        handler.Queue = records.ToList();
                        handler.Place = place;
                        handler.Event.Raise();
                    },
                    OpenWindow = () => SwitchTo(false),
                };
                dock = new FcDock(host, settings);
                shell.Child = dock.View;

                // three slow clicks on the logo open the RevoBIM Arcade; the logo only. A pane has no window of its own,
                // so the count is kept here rather than through EggHook (which also keeps a window on its screen).
                var counter = new SlowClickCounter();
                dock.Logo.PreviewMouseLeftButtonDown += (a, e) =>
                {
                    try
                    {
                        if (!counter.Click(e.Timestamp)) return;
                        e.Handled = true;
                        ArcadeLauncher.Launch(null, dock.Theme);
                    }
                    catch (Exception)
                    {
                    }
                };

                FcCore.Log("===== Family Catalogue " + FcCore.Version + " docked in Revit " + year + " | add-in "
                           + Assembly.GetExecutingAssembly().GetName().Version + " | " + Assembly.GetExecutingAssembly().Location + " =====");
            }
            catch (Exception err)
            {
                dock = null;
                FcCore.Log("dock pane build failed: " + err);
                shell.Child = new TextBox
                {
                    Text = "The docked Family Catalogue could not be built. Copy this and send it over.\n\n" + err,
                    IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10), BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent, Foreground = Brushes.White, FontSize = 11.5,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                };
            }
        }

        private static IntPtr MainWindow()
        {
            try { if (uiapp != null) return uiapp.MainWindowHandle; }
            catch (Exception) { }
            try { return System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle; }
            catch (Exception) { return IntPtr.Zero; }
        }

        /// <summary>
        /// Large window to docked pane (true) or back (false). Showing a pane and opening the window both belong inside
        /// a Revit API call, so the switch runs as an external event.
        /// </summary>
        public static void SwitchTo(bool docked)
        {
            try
            {
                if (!Events()) return;
                toDock = docked;
                switcher.Raise();
            }
            catch (Exception err)
            {
                FcCore.Log("dock pane switch: " + err.Message);
            }
        }

        /// <summary>Called from the Family Catalogue command, inside the API: the events can always be made here.</summary>
        public static void Prepare() { Events(); }

        private sealed class Switch : IExternalEventHandler
        {
            public string GetName() { return "RevoBIM Family Catalogue: switch"; }

            public void Execute(UIApplication app)
            {
                try
                {
                    uiapp = app;
                    DockablePane pane = app.GetDockablePane(PaneId());
                    if (toDock)
                    {
                        pane.Show();
                        FcRevitWindow.Close();
                    }
                    else
                    {
                        FcRevitWindow.Run(app);
                        pane.Hide();
                    }
                }
                catch (Exception err)
                {
                    FcCore.Log("dock pane switch failed: " + err);
                    TaskDialog.Show(Title, "The catalogue could not switch between its docked panel and its window.\n\n" + err.Message);
                }
            }
        }

        private sealed class Provider : IDockablePaneProvider
        {
            public void SetupDockablePane(DockablePaneProviderData data)
            {
                data.FrameworkElement = shell;
                // a tall, narrow list sits well as a tab beside the Project Browser
                var state = new DockablePaneState { DockPosition = DockPosition.Tabbed, TabBehind = DockablePanes.BuiltInDockablePanes.ProjectBrowser };
                data.InitialState = state;
                try { data.VisibleByDefault = false; } catch (Exception) { }
            }
        }
    }
}
