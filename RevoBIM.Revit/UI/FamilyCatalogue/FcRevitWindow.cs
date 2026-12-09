using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FamilyCatalogue;

namespace RevoBIM.UI.FamilyCatalogue
{
    /// <summary>
    /// Family Catalogue in Revit: the same window as the RevoBIM Family Catalogue app (FcBrowser), in its load mode. It
    /// stays open beside the model; Load and Load and place go through FcHandler's ExternalEvent. The library is organised
    /// in the app, which the "Organise library" button opens.
    /// </summary>
    internal static class FcRevitWindow
    {
        public const string AppExe = "RevoBIM.Catalogue.exe";

        private static FcBrowser current;
        private static FcHandler handler;

        public static void Run(UIApplication uiapp)
        {
            int year;
            int.TryParse(uiapp.Application.VersionNumber, out year);
            if (year < FcCore.MinRevitYear)
            {
                TaskDialog.Show("RevoBIM Family Catalogue",
                                "The family library is built in Revit " + FcCore.MinRevitYear + ", so it can only be loaded in Revit "
                                + FcCore.MinRevitYear + " or later. This is Revit " + uiapp.Application.VersionNumber + ".");
                return;
            }

            if (handler == null)
            {
                handler = new FcHandler();
                handler.Event = ExternalEvent.Create(handler);
            }
            FcDockPane.Prepare();

            // already open: bring it to the front rather than opening a second one
            if (current != null)
            {
                if (current.Win.WindowState == WindowState.Minimized) current.Win.WindowState = WindowState.Normal;
                current.Win.Activate();
                current.SetInProject(FcHandler.FamilyNames(uiapp.ActiveUIDocument?.Document));
                return;
            }

            FcSettings settings = FcSettings.Load();
            FcBrowser browser = null;
            var host = new FcHost
            {
                Manage = false,
                RevitYear = year,
                User = uiapp.Application.Username,
                Owner = uiapp.MainWindowHandle,
                OpenApp = () => OpenApp(browser),
                // only when Revit took the pane at start up
                OpenDock = FcDockPane.Registered ? new Action(() => FcDockPane.SwitchTo(true)) : null,
                Load = (records, place) =>
                {
                    handler.Root = browser.Root;
                    handler.Queue = records.ToList();
                    handler.Place = place;
                    handler.Event.Raise();
                },
            };
            browser = new FcBrowser(host, settings);
            FcBrowser mine = browser;

            handler.Done = (names, message, bad) =>
            {
                if (current != mine) return;
                if (names != null) mine.SetInProject(names);
                if (message != null) mine.Status(message, bad);
            };
            // the project may have changed while the window sat behind Revit: read its families again
            browser.Win.Activated += (a, b) =>
            {
                try
                {
                    if (handler.Queue.Count == 0) handler.Event.Raise();
                }
                catch (Exception err)
                {
                    FcCore.Log("refresh on activation: " + err.Message);
                }
            };
            browser.Win.Closed += (a, b) =>
            {
                if (current == mine) current = null;
            };

            // three slow clicks on the logo open the RevoBIM Arcade; the logo only, never the whole window
            EggHook.Attach(browser.Win, () => mine.Theme, browser.Logo);

            current = browser;
            browser.SetInProject(FcHandler.FamilyNames(uiapp.ActiveUIDocument?.Document));
            FcCore.Log("===== Family Catalogue " + FcCore.Version + " in Revit " + uiapp.Application.VersionNumber + " | add-in "
                       + Assembly.GetExecutingAssembly().GetName().Version + " | " + Assembly.GetExecutingAssembly().Location + " =====");
            browser.Win.Show();
        }

        /// <summary>The large window shuts: the docked panel takes over.</summary>
        public static void Close()
        {
            try { current?.Win.Close(); }
            catch (Exception err) { FcCore.Log("close window: " + err.Message); }
        }

        /// <summary>
        /// The installer puts the app in %AppData%\RevoBIM\CatalogueApp\ (when its box is ticked), beside the per-version
        /// folders. Null when it is not installed.
        /// </summary>
        public static string FindApp()
        {
            var places = new List<string>();
            try
            {
                string dll = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(dll)) places.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(dll), "..", "CatalogueApp", AppExe)));
            }
            catch (Exception)
            {
            }
            places.Add(Path.Combine(FcCore.DataDir(), "CatalogueApp", AppExe));
            return places.FirstOrDefault(File.Exists);
        }

        private static void OpenApp(FcBrowser browser)
        {
            string exe = FindApp();
            if (exe == null)
            {
                TaskDialog.Show("RevoBIM Family Catalogue",
                                "The RevoBIM Family Catalogue app is not installed on this PC.\n\nRun the RevoBIM Tools installer and tick "
                                + "\"Family Catalogue app\". The library is organised there: groups, tags, descriptions and hidden families.");
                return;
            }
            try
            {
                var start = new ProcessStartInfo(exe) { UseShellExecute = true };
                if (!string.IsNullOrWhiteSpace(browser?.Root)) start.Arguments = "--repo \"" + browser.Root.TrimEnd('\\') + "\"";
                Process.Start(start);
            }
            catch (Exception err)
            {
                FcCore.Log("open app: " + err);
                browser?.Status("The app could not be started: " + err.Message, true);
            }
        }
    }
}
