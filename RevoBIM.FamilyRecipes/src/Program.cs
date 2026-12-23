using System;
using System.Threading;
using System.Windows;
using RevoBIM.FamilyRecipes.Core;
using RevoBIM.FamilyRecipes.UI;

namespace RevoBIM.FamilyRecipes
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // The Family Catalogue starts the tool with --request to show only the request form.
            if (args.Length > 0 && args[0] == "--request") { Request(RequestOptions.Parse(args)); return; }
            // Two copies would overwrite each other's jobs.
            using (var once = new Mutex(true, "RevoBIM.RevitFamilyRecipes", out var first))
            {
                if (!first) { MessageBox.Show("Revit Family Recipes is already open.", AppInfo.Name); return; }
                Run(settings => { var store = new JobStore(); return new MainWindow(settings, store, new ClaudeReader(store, settings)).Window; });
            }
        }

        static void Request(RequestOptions options)
        {
            Run(settings =>
            {
                if (options.Theme.Length > 0) { settings["theme"] = options.Theme; Theme.Apply(options.Theme); }
                return new RequestWindow(options, settings, new JobStore(System.IO.Path.Combine(AppInfo.Home, "RevitFamilyRecipes", "Requests"))).Window;
            });
        }

        static void Run(Func<Settings, Window> make)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (s, e) =>
            {
                Log.Error("unhandled", e.Exception);
                MessageBox.Show("Something went wrong: " + e.Exception.Message + "\n\nDetails are in " + Log.FilePath, AppInfo.Name);
                e.Handled = true;
            };
            try { var settings = Settings.Load(); Theme.Start(settings); app.Run(make(settings)); }
            catch (Exception ex)
            {
                Log.Error("start up", ex);
                MessageBox.Show("Revit Family Recipes could not start: " + ex.Message + "\n\nDetails are in " + Log.FilePath, AppInfo.Name);
            }
        }
    }
}
