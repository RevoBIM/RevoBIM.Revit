using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevoBIM.Tools.FamilyCatalogue;
using RevoBIM.Tools.FamilyHarvester;
using RevoBIM.UI.FamilyCatalogue;

namespace RevoBIM.Catalogue
{
    /// <summary>
    /// RevoBIM Family Catalogue, the app. The window is the add-in's own (UI\FamilyCatalogue\FcBrowser.cs) in its organise
    /// mode: groups, tags, descriptions and hidden families, written into the repository's manifest.json.
    ///
    ///   RevoBIM.Catalogue.exe                       the app (one at a time: a second start brings the first to the front)
    ///   --repo "folder"                             open on this repository's library (added under its folder's name when new)
    ///   --selftest "report.txt" ["folder"]          logic checks on a scratch copy; exit code 0 = all passed
    ///   --snapshot "image.png" --repo "folder"      draw the window to an image and exit; nothing is saved
    ///       [--light] [--list] [--search "text"] [--select n] [--size 170]
    ///       [--page all | "discipline"]  (the start page without it)  [--fold]  [--wheel -3]  [--width 1320] [--height 820]
    ///       [--name "library name"] [--desc "home page words"] [--logo "picture"] [--repo2 "folder"]  (a second library)
    ///       [--settings]  (the Settings window)
    ///       [--dock]  (Revit's docked catalogue; without --repo, its Add Library button)  with [--bar] [--page "discipline"]
    ///           [--open "category"] [--search "text"] [--inproject n] [--select n] [--scale 0.8] [--dialog guide | family | type | caution]
    ///   --icons "image.png"                         every category's symbol on one sheet, to check them by eye
    /// </summary>
    public static class Program
    {
        private const string WindowTitle = "RevoBIM Family Catalogue";

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                string selftest = Value(args, "--selftest");
                if (selftest != null) return SelfTest.Run(selftest, args.Length > 2 ? args[2] : null);

                string icons = Value(args, "--icons");
                if (icons != null) return IconSheet(icons);

                string snapshot = Value(args, "--snapshot");
                if (snapshot != null) return Snapshot(args, snapshot);

                bool first;
                using (var mutex = new Mutex(true, "RevoBIM.Catalogue.SingleInstance", out first))
                {
                    if (!first)
                    {
                        IntPtr other = FindWindow(null, WindowTitle);
                        if (other != IntPtr.Zero)
                        {
                            if (IsIconic(other)) ShowWindow(other, 9); // SW_RESTORE
                            SetForegroundWindow(other);
                        }
                        return 0;
                    }
                    return RunApp(args);
                }
            }
            catch (Exception err)
            {
                FcCore.Log("app failed: " + err);
                MessageBox.Show("RevoBIM Family Catalogue stopped.\n\n" + err.Message + "\n\nDetails are in " + FcCore.LogPath(),
                                WindowTitle, MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        private static string Value(string[] args, string name)
        {
            int at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }

        private static ImageSource AppIcon()
        {
            try
            {
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("RevoBIM.Catalogue.catalogue.ico"))
                    return stream == null ? null : BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static int RunApp(string[] args)
        {
            FcCore.Log("===== Family Catalogue app " + FcCore.Version + " | " + Assembly.GetExecutingAssembly().Location
                       + " | built " + File.GetLastWriteTime(Assembly.GetExecutingAssembly().Location).ToString("yyyy-MM-dd HH:mm") + " =====");
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (a, e) =>
            {
                FcCore.Log("unhandled: " + e.Exception);
                MessageBox.Show(e.Exception.Message + "\n\nDetails are in " + FcCore.LogPath(), WindowTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                e.Handled = true;
            };

            FcSettings settings = FcSettings.Load();
            string repo = Value(args, "--repo");
            if (!string.IsNullOrWhiteSpace(repo))
            {
                settings.StartLibrary = settings.Ensure(repo);
                settings.Save();
            }

            var browser = new FcBrowser(new FcHost { Manage = true, User = Environment.UserName }, settings);
            browser.Win.Icon = AppIcon();
            return app.Run(browser.Win);
        }

        /// <summary>Every category's symbol with its name, and a few tag categories, on one sheet.</summary>
        private static int IconSheet(string png)
        {
            var names = FcIcons.KnownCategories.ToList();
            names.AddRange(new[] { "Air Terminal Tags", "Duct Accessory Tags", "Data Device Tags", "Lighting Fixture Tags", "Door Tags", "Multi-Category Tags", "Some Unknown Category" });
            var panel = new System.Windows.Controls.WrapPanel { Width = 1500, Background = new SolidColorBrush(Color.FromRgb(0x37, 0x40, 0x51)) };
            foreach (string name in names)
            {
                var cell = new System.Windows.Controls.StackPanel { Width = 125, Margin = new Thickness(0, 8, 0, 6) };
                cell.Children.Add(FcIcons.Flat(FcIcons.Category(name), new SolidColorBrush(Color.FromRgb(0x5A, 0xAE, 0xEB)), 44));
                cell.Children.Add(FcIcons.Flat(FcIcons.Category(name), Brushes.White, 14));
                cell.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = name, Foreground = Brushes.White, FontSize = 10.5, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 3, 3, 0),
                });
                panel.Children.Add(cell);
            }
            panel.Measure(new Size(1500, double.PositiveInfinity));
            panel.Arrange(new Rect(panel.DesiredSize));
            panel.UpdateLayout();
            var target = new RenderTargetBitmap(1500, (int)Math.Ceiling(panel.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
            target.Render(panel);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            using (FileStream fs = File.Create(png)) encoder.Save(fs);
            return 0;
        }

        /// <summary>
        /// The docked catalogue (Revit's dockable pane) in a bare window of a pane's shape, drawn to a PNG; or one of its
        /// dialogs. Reads only; saves nothing.
        /// </summary>
        private static int DockSnapshot(string[] args, string png, Application app, FcSettings settings)
        {
            settings.DockTheme = args.Contains("--light") ? "light" : "dark";
            settings.DockSort = FcQuery.SortNameAz;
            settings.DockBarOpen = args.Contains("--bar");
            var host = new FcHost { Manage = false, User = "snapshot", RevitYear = 2024, Load = (families, place) => { }, OpenWindow = () => { } };
            var dock = new FcDock(host, settings);
            double wide, high;
            var win = new Window
            {
                Content = dock.View, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 0,
                Width = double.TryParse(Value(args, "--width"), out wide) ? wide : 340, Height = double.TryParse(Value(args, "--height"), out high) ? high : 900,
            };
            win.Show();

            string repo = Value(args, "--repo");
            int loaded;
            if (repo != null && int.TryParse(Value(args, "--inproject"), out loaded))
                dock.SetInProject(CatalogueStore.Load(repo).Families.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Skip(1).Take(loaded).Select(f => f.Name));
            string page = Value(args, "--page");
            if (page != null && page != "all") dock.ShowDiscipline(page);
            double scale;
            if (double.TryParse(Value(args, "--scale"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out scale)) dock.Scale(scale);
            if (Value(args, "--search") != null) dock.Search(Value(args, "--search"));
            bool opened = false;

            Window drawn = win;
            int ticks = 0, settled = 0, exit = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (a, b) =>
            {
                ticks++;
                if (ticks < 3) return;
                // a category opens from the list of categories once that list is drawn, as a click does
                if (!opened)
                {
                    opened = true;
                    if (Value(args, "--open") != null) dock.OpenCategory(Value(args, "--open"));
                    return;
                }
                if (dock.PendingThumbnails > 0 && ticks < 120) return;
                settled++;
                if (settled == 1)
                {
                    int pick;
                    if (int.TryParse(Value(args, "--select"), out pick)) dock.SelectFamilies(pick);
                    FcFamilyView first = dock.FirstFamily();
                    string dialog = Value(args, "--dialog");
                    Window made = null;
                    if (dialog == "guide") made = FcGuide.Build(dock.DialogOwner(), null);
                    else if (dialog == "caution")
                        made = FcAsk.ConfirmWindow(dock.DialogOwner(), "Update already loaded family",
                            "Only update if you know the family. This version could be at a different state to the host family.\n\nTo update: " + (first?.Record.Name ?? "the family"),
                            "Proceed anyway", true, null);
                    else if (dialog == "family" && first != null) made = FcFamilyDialog.Build(dock.DialogOwner(), first);
                    else if (dialog == "type" && first != null)
                        made = FcTypeDialog.Build(dock.DialogOwner(), first.Record.Name, first.FullPath, (first.Record.Types ?? new List<string>()).FirstOrDefault() ?? "", first.Record);
                    if (made != null)
                    {
                        made.WindowStartupLocation = WindowStartupLocation.Manual;
                        made.Left = -6000;
                        made.Top = 0;
                        made.ShowActivated = false;
                        made.Show();
                        drawn = made;
                    }
                    return;
                }
                if (settled < 4) return;
                timer.Stop();
                try
                {
                    drawn.UpdateLayout();
                    var content = (FrameworkElement)drawn.Content;
                    var target = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    var background = new DrawingVisual();
                    using (DrawingContext dc = background.RenderOpen())
                        dc.DrawRectangle(drawn.Background ?? Brushes.White, null, new Rect(0, 0, target.PixelWidth, target.PixelHeight));
                    target.Render(background);
                    target.Render(content);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(target));
                    using (FileStream fs = File.Create(png)) encoder.Save(fs);
                }
                catch (Exception err)
                {
                    File.WriteAllText(png + ".error.txt", err.ToString());
                    exit = 1;
                }
                app.Shutdown(exit);
            };
            timer.Start();
            app.Run();
            return exit;
        }

        /// <summary>The real window, off screen, drawn to a PNG once its thumbnails are in. Reads only; saves nothing.</summary>
        private static int Snapshot(string[] args, string png)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var settings = new FcSettings
            {
                Transient = true,
                RepositoryPath = Value(args, "--repo"),
                Theme = args.Contains("--light") ? "light" : "dark",
                ListView = args.Contains("--list"),
                Sort = FcQuery.SortNameAz,
                CardSize = double.TryParse(Value(args, "--size"), out double size) ? size : 170,
            };
            settings.Migrate();
            if (settings.Libraries.Count > 0)
            {
                if (Value(args, "--name") != null) settings.Libraries[0].Name = Value(args, "--name");
                settings.Libraries[0].Logo = Value(args, "--logo");
                settings.Libraries[0].Description = Value(args, "--desc");
            }
            if (Value(args, "--repo2") != null) settings.Add("Client Library", Value(args, "--repo2"));
            if (args.Contains("--dock")) return DockSnapshot(args, png, app, settings);
            bool revit = args.Contains("--revit");
            var host = new FcHost { Manage = !revit, User = "snapshot", RevitYear = revit ? 2024 : 0 };
            if (revit)
            {
                host.Load = (families, place) => { };
                host.OpenDock = () => { };
            }

            var browser = new FcBrowser(host, settings);
            Window win = browser.Win;
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Left = -6000;
            win.Top = 0;
            win.ShowInTaskbar = false;
            win.ShowActivated = false;
            double wide, high;
            if (double.TryParse(Value(args, "--width"), out wide)) win.Width = wide;
            if (double.TryParse(Value(args, "--height"), out high)) win.Height = high;
            win.Show();
            Window drawn = win;
            if (args.Contains("--settings"))
            {
                drawn = browser.SettingsWindow();
                drawn.WindowStartupLocation = WindowStartupLocation.Manual;
                drawn.Left = -6000;
                drawn.Top = 900;
                drawn.ShowActivated = false;
                drawn.Show();
            }

            string page = Value(args, "--page");
            if (page == "all") browser.ShowAllFamilies();
            else if (page != null) browser.ShowDiscipline(page);
            if (args.Contains("--fold")) browser.FoldLibraryBar(true);
            int wheel;
            if (int.TryParse(Value(args, "--wheel"), out wheel)) browser.WheelSteps(wheel);

            string search = Value(args, "--search");
            if (search != null) ((System.Windows.Controls.TextBox)win.FindName("tbSearch")).Text = search;

            int ticks = 0;
            int exit = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (a, b) =>
            {
                ticks++;
                if (ticks < 3 || (browser.PendingThumbnails > 0 && ticks < 120)) return;
                if (ticks == 3 || timer.Tag == null)
                {
                    // one more pass after the thumbnails land: select, then let the layout settle
                    timer.Tag = "selected";
                    var list = (System.Windows.Controls.ListBox)win.FindName("list");
                    int pick;
                    if (int.TryParse(Value(args, "--select"), out pick) && pick >= 0 && pick < list.Items.Count) list.SelectedIndex = pick;
                    return;
                }
                timer.Stop();
                try
                {
                    drawn.UpdateLayout();
                    var content = (FrameworkElement)drawn.Content;
                    var target = new RenderTargetBitmap((int)(content.ActualWidth + content.Margin.Left + content.Margin.Right), (int)(content.ActualHeight + content.Margin.Top + content.Margin.Bottom), 96, 96, PixelFormats.Pbgra32);
                    var background = new DrawingVisual();
                    using (DrawingContext dc = background.RenderOpen())
                        dc.DrawRectangle(drawn.Background, null, new Rect(0, 0, target.PixelWidth, target.PixelHeight));
                    target.Render(background);
                    target.Render(content);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(target));
                    using (FileStream fs = File.Create(png)) encoder.Save(fs);
                }
                catch (Exception err)
                {
                    File.WriteAllText(png + ".error.txt", err.ToString());
                    exit = 1;
                }
                app.Shutdown(exit);
            };
            timer.Start();
            app.Run();
            return exit;
        }
    }

    /// <summary>
    /// The catalogue's logic, checked without a window: search, sorting, the tree, every manifest edit and what a harvest
    /// keeps of them, and the thumbnail reader. Works on a scratch copy of the manifest; the repository given is only read.
    /// </summary>
    internal static class SelfTest
    {
        private static readonly List<string> Lines = new List<string>();
        private static int failed;

        private static void Check(bool ok, string what)
        {
            if (!ok) failed++;
            Lines.Add((ok ? "ok    " : "FAIL  ") + what);
        }

        public static int Run(string report, string repository)
        {
            string scratch = Path.Combine(Path.GetTempPath(), "RevoBIM_CatalogueSelfTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(scratch);
                Logic(scratch);
                if (!string.IsNullOrWhiteSpace(repository)) Repository(repository);
            }
            catch (Exception err)
            {
                failed++;
                Lines.Add("FAIL  exception: " + err);
            }
            finally
            {
                try { Directory.Delete(scratch, true); } catch (Exception) { /* temp folder */ }
            }
            Lines.Add("");
            Lines.Add(failed == 0 ? "ALL PASSED" : failed + " FAILED");
            File.WriteAllLines(report, Lines, new UTF8Encoding(false));
            return failed == 0 ? 0 : 1;
        }

        private static FamilyRecord Family(string name, string discipline, string category, string year, bool system = false)
        {
            return new FamilyRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                Category = category,
                Discipline = discipline,
                SystemFamily = system,
                RevitVersion = year,
                Version = "1.0.0",
                RelativePath = PathRules.RelativePathFor(discipline, system, category, name),
                PublishedOn = DateTime.UtcNow.ToString("o"),
                Types = new List<string> { "Standard", "600x600" },
            };
        }

        private static void Logic(string root)
        {
            var seed = new Manifest { SourceModel = "Test" };
            seed.Families.Add(Family("BGL_Pump_Inline", "Mechanical & Plumbing", "Mechanical Equipment", "2024"));
            seed.Families.Add(Family("BGL_Grille_Door Transfer", "Mechanical & Plumbing", "Air Terminals", "2024"));
            seed.Families.Add(Family("BGL_Louvre_Beehive", "Mechanical & Plumbing", "Air Terminals", "2025"));
            seed.Families.Add(Family("BGL_Socket_Twin", "Electrical", "Electrical Fixtures", "2024"));
            seed.Families.Add(Family("BGL_Bend_Tray", "Electrical", "Cable Tray Fittings", "2024", true));
            ManifestStore.Save(root, seed);

            // the catalogue's 256 px images live in a folder the Harvester's mirror must never delete from
            Check(PathRules.IsReserved(PathRules.ThumbPathFor("abc123")) && PathRules.ThumbPathFor("") == null
                  && !PathRules.IsReserved(@"Electrical\_catalogue.rfa") && !PathRules.IsReserved(@"_catalogue.rfa"),
                  "catalogue images are kept out of the mirror");

            // a Desktop Connector folder is kept as a link every user can open: the workspace is each user's own
            string ws = Path.Combine(root, "_ws");
            string synced = Path.Combine(ws, "ACCDocs", "Acme Hub", "Container", "Project Files", "90 Family Library");
            Directory.CreateDirectory(synced);
            string[] mine = { Path.Combine(root, "_elsewhere"), ws };
            const string forma = "Autodesk Forma://Acme Hub/Container/Project Files/90 Family Library";
            Check(AccLink.ToLink(synced, mine) == forma, "a Desktop Connector folder becomes its link");
            Check(AccLink.ToLink(@"C:\Users\someone.else\DC\ACCDocs\Acme Hub\Container\Project Files\90 Family Library\", mine) == forma,
                  "a colleague's local path becomes the same link");
            Check(string.Equals(AccLink.ToLocal(forma, mine), synced, StringComparison.OrdinalIgnoreCase)
                  && string.Equals(AccLink.ToLocal("autodesk docs://Acme Hub/Container/Project Files/90 Family Library/", mine), synced, StringComparison.OrdinalIgnoreCase),
                  "a link opens the folder in the workspace that has it, Forma or Docs spelling");
            Check(AccLink.ToLocal("Autodesk Forma://Acme Hub/Not Synced/Project Files", mine)
                  == Path.Combine(root, "_elsewhere", "ACCDocs", "Acme Hub", "Not Synced", "Project Files"),
                  "a link not synced yet points into the first workspace");
            Check(AccLink.ToLink(@"D:\Library\Families", mine) == null && AccLink.ToLocal(@"D:\Library\Families", mine) == null
                  && AccLink.Resolve(@"D:\Library\Families") == @"D:\Library\Families" && !AccLink.IsLink(@"\\server\share"),
                  "an ordinary folder stays an ordinary path");

            // MEP Ancillary Framing is the Hangers discipline, whatever folder an earlier harvest filed it under
            FamilyRecord hanger = Family("BGL_Hanger_Trapeze", "Mechanical & Plumbing", FcCore.HangerCategory, "2024");
            Check(FcCore.DisciplineOf(hanger) == FcCore.Hangers && FcCore.DisciplineOf(seed.Families[0]) == "Mechanical & Plumbing"
                  && FcTree.DisciplineRank(FcCore.Hangers) == FcTree.DisciplineRank("Electrical") + 1,
                  "MEP Ancillary Framing shows under Hangers, after Electrical");

            FamilyRecord nurse = Family("BGL_NurseCall_Point", "Mechanical & Plumbing", FcCore.NurseCallCategory, "2024");
            Check(FcCore.DisciplineOf(nurse) == FcCore.Electrical, "Nurse Call Devices shows under Electrical, whatever folder an earlier harvest filed it under");

            // no two categories share a symbol, and a tag category takes the symbol of what it tags
            List<string> known = FcIcons.KnownCategories.ToList();
            List<string> shared = known.GroupBy(FcIcons.Category).Where(g => g.Count() > 1).Select(g => string.Join(" = ", g)).ToList();
            Check(known.Count > 90 && shared.Count == 0, "every category has a symbol of its own (" + known.Count + " categories" + (shared.Count == 0 ? "" : "; shared: " + string.Join("; ", shared)) + ")");
            bool drawn = true;
            foreach (string name in known.Concat(new[] { "Air Terminal Tags", "Duct Accessory Tags", "Wall Tags" }))
            {
                try { if (FcIcons.Shape(FcIcons.Category(name)).Bounds.IsEmpty) drawn = false; }
                catch (Exception) { drawn = false; Lines.Add("      symbol does not parse: " + name); }
            }
            Check(drawn, "every category symbol can be drawn");
            Check(FcIcons.Category("Air Terminal Tags") != FcIcons.Category("Air Terminals") && FcIcons.Category("Air Terminal Tags") != FcIcons.Category("Duct Accessory Tags")
                  && FcIcons.Category("Duct Accessory Tags") != FcIcons.Category("Multi-Category Tags"), "a tag category shows what it tags");

            // an old manifest has none of the catalogue's fields: it still loads, everything Ungrouped
            Manifest m = CatalogueStore.Load(root);
            Check(m.Families.Count == 5 && m.Groups.Count == 0 && m.Families.All(f => f.Tags != null && f.Group == ""), "manifest without catalogue fields loads");

            // search
            Func<string, bool> q = FcQuery.Parse("air terminals");
            Check(m.Families.Count(f => q(FcQuery.Haystack(f))) == 2, "words together must all match");
            q = FcQuery.Parse("pump OR socket");
            Check(m.Families.Count(f => q(FcQuery.Haystack(f))) == 2, "OR matches either");
            q = FcQuery.Parse("air !louvre");
            Check(m.Families.Count(f => q(FcQuery.Haystack(f))) == 1, "! leaves a word out");
            q = FcQuery.Parse("\"door transfer\"");
            Check(m.Families.Count(f => q(FcQuery.Haystack(f))) == 1, "quotes keep a phrase");
            q = FcQuery.Parse("600x600 2025");
            Check(m.Families.Count(f => q(FcQuery.Haystack(f))) == 1, "type names and the Revit version are searched");
            Check(FcQuery.Parse("   ") == null, "an empty box is no filter");
            List<string> words = FcQuery.Words("pump 600X !louvre OR \"door transfer\"");
            Check(words.SequenceEqual(new[] { "pump", "600x", "door transfer" }) && FcQuery.TypeHit(m.Families[0], words) == "Type: 600x600"
                  && FcQuery.TypeHit(m.Families[0], FcQuery.Words("pump")) == null && FcQuery.TypeHit(m.Families[0], FcQuery.Words("0 standard")) == "Type: Standard  (+1 more)",
                  "a family found by a type name says which type");

            // a type's parameters come out of the family file itself (its part atom), without Revit
            RfaFacts facts = RfaTypes.Parse("<entry xmlns=\"http://www.w3.org/2005/Atom\" xmlns:A=\"urn:schemas-autodesk-com:partatom\"><title>F</title>"
                + "<A:features><A:feature><A:title>Family Parameters</A:title><A:group><A:title>Other</A:title><Shared type=\"system\" typeOfParameter=\"Yes/No\">No</Shared></A:group></A:feature></A:features>"
                + "<A:family type=\"user\"><A:variationCount>2</A:variationCount><A:part type=\"user\"><title>600x600</title>"
                + "<Tile_Width displayName=\"Tile Width\" type=\"custom\" typeOfParameter=\"Length\" units=\"mm\">600</Tile_Width><BGL_Mark type=\"shared\" typeOfParameter=\"Text\"></BGL_Mark></A:part>"
                + "<A:part type=\"user\"><title>Standard</title></A:part></A:family></entry>");
            RfaType sized = facts.Find("600X600");
            Check(facts.Types.Count == 2 && sized != null && sized.Parameters.Count == 2 && sized.Parameters[0].Name == "Tile Width" && sized.Parameters[0].Shown == "600 mm"
                  && sized.Parameters[1].Name == "BGL_Mark" && sized.Parameters[1].Shown == "-" && facts.Family.Count == 1 && facts.Family[0].Group == "Other"
                  && facts.Find("Standard").Parameters.Count == 0 && RfaTypes.Parse(null).Types.Count == 0,
                  "a type's parameters and values are read from the family file's part atom");
            string mail = FcRequest.Mailto();
            Check(mail.StartsWith("mailto:andrew.eaton@RevoBIM.com?subject=Revit%20Content%20Request%20-%20", StringComparison.Ordinal) && mail.Contains("&body=Content%20checklist")
                  && mail.Contains("Content%20name") && mail.Contains("Equipment%20datasheet%20or%20weblink") && mail.Contains("Further%20comments"),
                  "without the request form, Request content opens an email to the right address with the checklist");
            Check(FcRequestForm.Arguments("a@b.com", "dark", "C:\\Some folder\\r.json") == "--request --to \"a@b.com\" --theme \"dark\" --result \"C:\\Some folder\\r.json\""
                  && FcRequestForm.Arguments("", "dark", "C:\\x\\") == "--request --theme \"dark\" --result \"C:\\x\\\\\"",
                  "the request form is told who to write to and where to answer");
            FcRequestResult made = FcRequestForm.Read("{ \"Sent\": true, \"File\": \"C:\\\\A b\\\\x.familyrequest\", \"EmailDraft\": \"\", \"Family\": \"Fan \\\"A\\\"\" }");
            Check(made.Sent && made.File == "C:\\A b\\x.familyrequest" && made.EmailDraft == "" && made.Family == "Fan \"A\"" && !FcRequestForm.Read("{ \"Sent\": false }").Sent,
                  "the request form's answer is read");

            // libraries: a repository under a name, in the user's order
            var prefs = new FcSettings { Transient = true, RepositoryPath = synced };
            prefs.Migrate();
            Check(prefs.Libraries.Count == 1 && prefs.Libraries[0].Name == "90 Family Library" && prefs.Default() == prefs.Libraries[0],
                  "a repository from before libraries becomes the first library, named after its folder");
            FcLibrary second = prefs.Add("90 Family Library", @"D:\Other\Families");
            Check(second.Name == "90 Family Library 2" && prefs.NameTaken("90 family library", second) && !prefs.NameTaken("90 Family Library 2", second)
                  && prefs.Find(@"D:\Other\Families\") == second && prefs.Ensure(@"D:\Other\Families") == second && prefs.Libraries.Count == 2,
                  "a library's name is its own, and a repository is one library");
            prefs.DefaultLibrary = second.Name;
            Check(prefs.Default() == second, "the default library is the one set");
            prefs.DefaultLibrary = "gone";
            Check(prefs.Default() == prefs.Libraries[0] && FcSettings.NameFor("Autodesk Forma://Acme Hub/Container/Project Files/Lib/") == "Lib"
                  && FcSettings.NameFor(@"C:\") == "Family Library", "no default set: the first library; a library is named after its last folder");

            // sort
            Check(FcQuery.Sort(m.Families, FcQuery.SortNameAz).First().Name == "BGL_Bend_Tray", "sort name A to Z");
            Check(FcQuery.Sort(m.Families, FcQuery.SortNameZa).First().Name == "BGL_Socket_Twin", "sort name Z to A");
            Check(FcQuery.Sort(m.Families, FcQuery.SortYear).Last().Name == "BGL_Louvre_Beehive", "sort by Revit version");

            // edits
            List<string> air = m.Families.Where(f => f.Category == "Air Terminals").Select(FcCore.Key).ToList();
            m = CatalogueStore.AddGroup(root, "tester", "Standard");
            m = CatalogueStore.AddGroup(root, "tester", "Client A");
            m = CatalogueStore.SetGroup(root, "tester", air, "Client A");
            Check(m.Groups.SequenceEqual(new[] { "Standard", "Client A" }) && m.Families.Count(f => f.Group == "Client A") == 2, "groups made and families filed");
            m = CatalogueStore.MoveGroup(root, "tester", "Client A", -1);
            Check(m.Groups[0] == "Client A", "group order");
            m = CatalogueStore.RenameGroup(root, "tester", "Client A", "Client B");
            Check(m.Groups.Contains("Client B") && !m.Groups.Contains("Client A") && m.Families.Count(f => f.Group == "Client B") == 2, "rename carries the families");
            m = CatalogueStore.SetTags(root, "tester", air, new List<string> { "ventilation" }, false);
            m = CatalogueStore.SetTags(root, "tester", air.Take(1).ToList(), CatalogueStore.ParseTags("grille, Ventilation ; door"), false);
            FamilyRecord first = m.Families.First(f => FcCore.Key(f) == air[0]);
            Check(first.Tags.SequenceEqual(new[] { "ventilation", "grille", "door" }), "tags added once, whatever the case");
            m = CatalogueStore.SetHidden(root, "tester", air.Take(1).ToList(), true);
            m = CatalogueStore.SetDescription(root, "tester", air.Take(1).ToList(), "  For door undercuts.  ");
            first = m.Families.First(f => FcCore.Key(f) == air[0]);
            Check(first.Hidden && first.Description == "For door undercuts." && m.CatalogueEditedBy == "tester", "hidden, description and who edited");

            // tree: Group, Discipline, (System Families,) Category
            List<FcBranch> tree = FcTree.Build(m.Families, m.Groups, true);
            Check(tree[0].Label == "All families" && tree[0].Count == 5, "tree starts with All families");
            Check(tree.Select(b => b.Label).SequenceEqual(new[] { "All families", "Client B", "Standard", "Mechanical & Plumbing", "Electrical" }),
                  "groups in order, empty one shown, then the disciplines of the families in no group, with no Ungrouped heading");
            FcBranch electrical = tree.Last();
            var ungrouped = new FcBranch { Scope = new FcScope { Group = FcCore.Ungrouped } };
            Check(electrical.Children.Select(b => b.Label).SequenceEqual(new[] { "Electrical Fixtures", PathRules.SystemFolder }), "system families in their own folder");
            Check(FcTree.Build(m.Families, m.Groups, false).All(b => b.Label != "Standard"), "the Revit window leaves empty groups out");
            Check(m.Families.Count(electrical.Children[1].Scope.Holds) == 1 && m.Families.Count(ungrouped.Scope.Holds) == 3, "a tree line filters to its families");

            // a harvest rewrites the manifest from the model: the catalogue's part must come through
            var harvested = new Manifest { SourceModel = "Test", HarvestedBy = "harvester" };
            foreach (FamilyRecord f in m.Families.Take(4))
                harvested.Families.Add(new FamilyRecord { Id = f.Id, Name = f.Name, Category = f.Category, Discipline = f.Discipline, RelativePath = f.RelativePath, Version = "1.1.0", RevitVersion = f.RevitVersion });
            harvested.Families.Add(Family("BGL_New", "Electrical", "Lighting Fixtures", "2024"));
            harvested.TakeCatalogueFrom(ManifestStore.Load(root));
            ManifestStore.Save(root, harvested);
            m = CatalogueStore.Load(root);
            first = m.Families.First(f => FcCore.Key(f) == air[0]);
            Check(m.Groups.SequenceEqual(new[] { "Client B", "Standard" }) && first.Group == "Client B" && first.Hidden && first.Tags.Count == 3
                  && first.Version == "1.1.0" && m.Families.First(f => f.Name == "BGL_New").Group == "", "a harvest keeps groups, tags and hidden flags");

            // an edit is applied to the file as it is now, not as the app last read it
            Manifest other = ManifestStore.Load(root);
            other.Families.RemoveAll(f => f.Name == "BGL_New");
            ManifestStore.Save(root, other);
            m = CatalogueStore.DeleteGroup(root, "tester", "Client B");
            Check(m.Families.Count == 4 && m.Families.All(f => f.Group == "") && !m.Groups.Contains("Client B"), "edits start from the file on disk; deleting a group ungroups its families");
        }

        /// <summary>The real repository, read only: every family file gives up its preview and its Revit version.</summary>
        private static void Repository(string root)
        {
            Manifest m = CatalogueStore.Load(root);
            Lines.Add("");
            Lines.Add("repository " + root + ": " + m.Families.Count + " families, groups " + m.Groups.Count);
            int previews = 0, years = 0, missing = 0, typed = 0;
            foreach (FamilyRecord f in m.Families)
            {
                string path = Path.Combine(root, f.RelativePath ?? "");
                if (!File.Exists(path)) { missing++; Lines.Add("      missing file: " + f.RelativePath); continue; }
                byte[] png = RfaFile.ReadPreviewPng(path);
                int year = RfaFile.ReadRevitYear(path);
                string size = "";
                if (png != null)
                {
                    previews++;
                    try
                    {
                        using (var ms = new MemoryStream(png))
                        {
                            BitmapFrame frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                            size = frame.PixelWidth + "x" + frame.PixelHeight;
                        }
                    }
                    catch (Exception err)
                    {
                        previews--;
                        size = "undecodable: " + err.Message;
                    }
                }
                if (year > 0 && year.ToString() == (f.RevitVersion ?? "").Trim()) years++;
                RfaFacts inFile = RfaTypes.Read(path);
                if ((f.Types ?? new List<string>()).All(t => inFile.Find(t) != null)) typed++;
                Lines.Add("      " + f.Name + " | preview " + (png == null ? "none" : png.Length + " bytes " + size) + " | file says Revit " + year + ", manifest " + f.RevitVersion);
            }
            int there = m.Families.Count - missing;
            Check(there > 0 && previews == there, "every family file present has a readable preview (" + previews + " of " + there + ", " + missing + " missing)");
            Check(years == there, "the Revit version read from each file matches the manifest (" + years + " of " + there + ")");
            Lines.Add("      type parameters readable for every type: " + typed + " of " + there + " families");
        }
    }
}
