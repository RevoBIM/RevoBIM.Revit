using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Tools.FamilyCatalogue;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too): no Revit references.
namespace RevoBIM.UI.FamilyCatalogue
{
    // The Settings window: the libraries on the left (their order, adding one), the selected library on the right (its
    // name, the words on its Home page, its repository, its logo, whether it is the default). It has the catalogue's own
    // dark bar in place of Windows' title bar. Every change is saved as it is made.
    public static class FcSettingsUi
    {
        private static void OpenFolder(string folder)
        {
            try
            {
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
            }
            catch (Exception err)
            {
                FcCore.Log("open folder: " + err.Message);
            }
        }

        /// <summary>
        /// The Settings window, built but not shown. It is drawn with the resources given (the large window's, or the
        /// docked catalogue's) and stays above the owner window, or above the window with the owner handle.
        /// </summary>
        public static Window Build(ResourceDictionary resources, FcSettings settings, FcLibrary current, Action librariesChanged,
                                   Func<FcLibrary, ImageSource> LogoOf, Window ownerWindow, IntPtr ownerHandle)
        {
            var win = new Window
            {
                Title = "Family Catalogue settings",
                Width = 920,
                Height = 650,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13,
                UseLayoutRounding = true,
            };
            System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome
            {
                CaptionHeight = 40, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
            });
            win.Resources.MergedDictionaries.Add(resources);
            if (ownerWindow != null) win.Owner = ownerWindow;
            else if (ownerHandle != IntPtr.Zero) new System.Windows.Interop.WindowInteropHelper(win).Owner = ownerHandle;
            else win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            win.SetResourceReference(Control.BackgroundProperty, "bWindow");
            win.SetResourceReference(Control.ForegroundProperty, "bText");

            Func<string, string, TextBlock> text = (words, brush) =>
            {
                var tb = new TextBlock { Text = words, TextWrapping = TextWrapping.Wrap };
                if (brush != null) tb.SetResourceReference(TextBlock.ForegroundProperty, brush);
                return tb;
            };
            Func<string, TextBlock> caption = words =>
            {
                TextBlock tb = text(words, "bMuted");
                tb.FontSize = 11;
                tb.FontWeight = FontWeights.SemiBold;
                tb.Margin = new Thickness(0, 14, 0, 5);
                return tb;
            };
            Func<string, TextBlock> hint = words =>
            {
                TextBlock tb = text(words, "bMuted");
                tb.FontSize = 11.5;
                tb.Margin = new Thickness(0, 4, 0, 0);
                return tb;
            };

            var frame = new Border { BorderThickness = new Thickness(1) };
            frame.SetResourceReference(Border.BorderBrushProperty, "bEdge");
            win.Content = frame;
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            frame.Child = root;

            // ---- the bar ----
            var bar = new Border();
            bar.SetResourceReference(Border.BackgroundProperty, "bBar");
            var barGrid = new Grid();
            bar.Child = barGrid;
            var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
            TextBlock cog = text("", "bBlue");
            cog.FontFamily = new FontFamily("Segoe MDL2 Assets");
            cog.FontSize = 15;
            cog.VerticalAlignment = VerticalAlignment.Center;
            cog.Margin = new Thickness(0, 1, 9, 0);
            title.Children.Add(cog);
            title.Children.Add(new TextBlock { Text = "Settings", FontWeight = FontWeights.Bold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
            TextBlock product = text("Family Catalogue", "bOrange");
            product.FontWeight = FontWeights.SemiBold;
            product.FontSize = 15;
            product.Margin = new Thickness(8, 0, 0, 0);
            product.VerticalAlignment = VerticalAlignment.Center;
            title.Children.Add(product);
            barGrid.Children.Add(title);
            var x = new Button { Content = "", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Close" };
            x.Style = win.TryFindResource("BtnClose") as Style;
            x.Click += (a, b) => win.Close();
            barGrid.Children.Add(x);
            root.Children.Add(bar);

            // ---- the two halves: the libraries on the left, the selected one on the right ----
            var body = new Grid { Margin = new Thickness(14, 14, 14, 0) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            Func<Border> card = () =>
            {
                var c = new Border { CornerRadius = new CornerRadius(7) };
                c.SetResourceReference(Border.BackgroundProperty, "bCard");
                return c;
            };
            Border leftCard = card();
            body.Children.Add(leftCard);
            var left = new DockPanel { Margin = new Thickness(12, 0, 12, 12) };
            leftCard.Child = left;
            TextBlock leftCaption = caption("LIBRARIES");
            leftCaption.Margin = new Thickness(0, 12, 0, 2);
            DockPanel.SetDock(leftCaption, Dock.Top);
            left.Children.Add(leftCaption);
            TextBlock leftHint = hint("In this order on the left of the catalogue. Home opens the default.");
            leftHint.Margin = new Thickness(0, 0, 0, 8);
            DockPanel.SetDock(leftHint, Dock.Top);
            left.Children.Add(leftHint);
            var leftButtons = new StackPanel();
            DockPanel.SetDock(leftButtons, Dock.Bottom);
            left.Children.Add(leftButtons);
            var rows = new StackPanel();
            left.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

            Border rightCard = card();
            Grid.SetColumn(rightCard, 2);
            body.Children.Add(rightCard);
            var detail = new StackPanel { Margin = new Thickness(18, 4, 18, 16) };
            rightCard.Child = new ScrollViewer { Content = detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

            // ---- the foot: what happened, and Close ----
            var foot = new Grid { Margin = new Thickness(16, 10, 14, 12) };
            Grid.SetRow(foot, 2);
            root.Children.Add(foot);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 120, 0) };
            foot.Children.Add(status);
            var close = new Button { Content = "Close", MinWidth = 96, Padding = new Thickness(11, 7, 11, 7), HorizontalAlignment = HorizontalAlignment.Right };
            close.Style = win.TryFindResource("BtnPrimary") as Style;
            close.Click += (a, b) => win.Close();
            foot.Children.Add(close);

            FcLibrary pick = current ?? settings.Libraries.FirstOrDefault();
            Action renderList = null, renderDetail = null;
            Action flush = () => { };   // writes the name and description being typed into the library they belong to
            Action<string, bool> say = (words, bad) =>
            {
                status.Text = words ?? "";
                status.SetResourceReference(TextBlock.ForegroundProperty, bad ? "bOrange" : "bMuted");
            };
            // every change is saved as it is made, and the window behind follows it
            Action<string> changed = done =>
            {
                settings.Save();
                librariesChanged?.Invoke();
                renderList();
                renderDetail();
                say(done, false);
                FcCore.Log("libraries: " + done);
            };
            win.Closing += (a, b) => flush();
            win.PreviewKeyDown += (a, e) =>
            {
                if (e.Key == Key.Escape) { win.Close(); e.Handled = true; }
            };

            // the name a new library goes by: asked for until it is one no other library has
            Func<string, string> askName = initial =>
            {
                string label = "Library name (its heading on the left, and the title of its Home page)";
                string name = initial;
                while (true)
                {
                    name = FcDialogs.Prompt(win, "Name the new library", label, name);
                    if (name == null) return null;
                    if (!settings.NameTaken(name, null)) return name;
                    label = "There is already a library called " + name + ". Choose another name.";
                }
            };
            // changing a library's folder starts from where it is now; a new library starts from the Desktop Connector
            // folder, and the user's very first is led there by the setup guide
            Func<string> askFolder = () => FcAsk.Folder(AccLink.Resolve(pick?.Path));
            Func<string> askNewFolder = () => settings.Libraries.Count == 0 ? FcGuide.Show(new FcOwner { Resources = resources, Window = win }) : FcAsk.Folder(null);
            Func<string, string> askLink = initial => FcDialogs.Prompt(win, "Repository",
                "A Desktop Connector link (Autodesk Forma://Account/Project/Project Files/Folder) or a folder path:", initial);
            // a folder inside a Desktop Connector workspace is kept as its link, the same for every user
            Func<string, string> keepAs = given =>
            {
                string local = AccLink.Resolve(given);
                return AccLink.ToLink(local) ?? local;
            };

            Action<string> add = given =>
            {
                if (string.IsNullOrWhiteSpace(given)) return;
                FcLibrary already = settings.Find(given);
                if (already != null)
                {
                    pick = already;
                    renderList();
                    renderDetail();
                    say("That repository is already the library " + already.Name + ".", true);
                    return;
                }
                string name = askName(settings.UniqueName(FcSettings.NameFor(keepAs(given)), null));
                if (name == null)
                {
                    say("Not added: a library needs a name.", true);
                    return;
                }
                pick = settings.Add(name, given);
                changed("Library " + pick.Name + " added.");
            };
            Action<string> repath = given =>
            {
                if (pick == null || string.IsNullOrWhiteSpace(given)) return;
                FcLibrary other = settings.Find(given);
                if (other != null && !ReferenceEquals(other, pick))
                {
                    say("That repository is already the library " + other.Name + ".", true);
                    return;
                }
                pick.Path = keepAs(given);
                changed("Repository of " + pick.Name + " changed.");
            };
            Action dropLogoFile = () =>
            {
                // only the catalogue's own copy is deleted, never a picture somewhere else
                try
                {
                    if (pick != null && !string.IsNullOrWhiteSpace(pick.Logo) && !Path.IsPathRooted(pick.Logo) && File.Exists(pick.LogoFile())) File.Delete(pick.LogoFile());
                }
                catch (Exception err)
                {
                    FcCore.Log("old logo not deleted: " + err.Message);
                }
            };
            Action<int> move = by =>
            {
                int at = pick == null ? -1 : settings.Libraries.IndexOf(pick);
                int to = at + by;
                if (at < 0 || to < 0 || to >= settings.Libraries.Count) return;
                settings.Libraries.RemoveAt(at);
                settings.Libraries.Insert(to, pick);
                changed(pick.Name + (by < 0 ? " moved up." : " moved down."));
            };

            Func<string, string, Action, Button> button = (words, tip, run) =>
            {
                var b = new Button { Content = words, ToolTip = tip, Padding = new Thickness(11, 6, 11, 6) };
                b.Style = win.TryFindResource("Btn") as Style;
                b.Click += (s, e) =>
                {
                    try { run(); }
                    catch (Exception err)
                    {
                        FcCore.Log("settings: " + err);
                        say(err.Message, true);
                    }
                };
                return b;
            };
            // buttons side by side, sharing the width
            Func<Button[], UniformGrid> line = several =>
            {
                var g = new UniformGrid { Rows = 1, Margin = new Thickness(0, 6, 0, 0) };
                for (int i = 0; i < several.Length; i++)
                {
                    several[i].Margin = new Thickness(i == 0 ? 0 : 3, 0, i == several.Length - 1 ? 0 : 3, 0);
                    g.Children.Add(several[i]);
                }
                return g;
            };

            // under the list: the selected library's place in the order, and adding one
            Button up = button("▲  Move up", "Move the selected library up the list", () => move(-1));
            Button down = button("▼  Move down", "Move the selected library down the list", () => move(1));
            leftButtons.Children.Add(line(new[] { up, down }));
            leftButtons.Children.Add(line(new[]
            {
                button("+  Add folder...", "Add a library by choosing its repository folder, then naming it", () => add(askNewFolder())),
                button("+  Add link...", "Add a library by pasting a Desktop Connector link or a folder path, then naming it", () => add(askLink(""))),
            }));

            renderList = () =>
            {
                if (pick != null && !settings.Libraries.Contains(pick)) pick = settings.Libraries.FirstOrDefault();
                rows.Children.Clear();
                FcLibrary first = settings.Default();
                int number = 0;
                foreach (FcLibrary lib in settings.Libraries)
                {
                    FcLibrary mine = lib;
                    number++;
                    var cells = new Grid();
                    cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
                    cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
                    cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    TextBlock order = text(number.ToString(), "bMuted");
                    order.VerticalAlignment = VerticalAlignment.Center;
                    order.FontWeight = FontWeights.SemiBold;
                    cells.Children.Add(order);

                    ImageSource picture = LogoOf(mine);
                    FrameworkElement mark = picture != null
                        ? (FrameworkElement)new Image { Source = picture, Width = 36, Height = 36, Stretch = Stretch.Uniform }
                        : FcIcons.Flat(FcIcons.Library, FcTheme.Brush(win, "bMuted"), 22);
                    mark.HorizontalAlignment = HorizontalAlignment.Left;
                    mark.VerticalAlignment = VerticalAlignment.Center;
                    RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);
                    Grid.SetColumn(mark, 1);
                    cells.Children.Add(mark);

                    var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    words.Children.Add(new TextBlock { Text = mine.Name, FontWeight = FontWeights.Bold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
                    if (ReferenceEquals(mine, first))
                    {
                        var chip = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
                        chip.SetResourceReference(Border.BackgroundProperty, "bGreen");
                        chip.Child = new TextBlock { Text = "Default", Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold };
                        words.Children.Add(chip);
                    }
                    Grid.SetColumn(words, 2);
                    cells.Children.Add(words);

                    bool on = ReferenceEquals(mine, pick);
                    var row = new Border
                    {
                        CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1.5), Padding = new Thickness(9, 8, 9, 8), Margin = new Thickness(0, 0, 0, 6),
                        Child = cells, Cursor = Cursors.Hand, MinHeight = 56, ToolTip = mine.Path,
                    };
                    row.SetResourceReference(Border.BackgroundProperty, on ? "bSelect" : "bChip");
                    row.SetResourceReference(Border.BorderBrushProperty, on ? "bBlue" : "bEdge");
                    row.MouseLeftButtonDown += (a, e) =>
                    {
                        if (ReferenceEquals(pick, mine)) return;
                        flush();
                        pick = mine;
                        renderList();
                        renderDetail();
                        say("", false);
                    };
                    rows.Children.Add(row);
                }
                int index = pick == null ? -1 : settings.Libraries.IndexOf(pick);
                up.IsEnabled = index > 0;
                down.IsEnabled = index >= 0 && index < settings.Libraries.Count - 1;
            };

            renderDetail = () =>
            {
                flush = () => { };
                detail.Children.Clear();
                if (pick == null)
                {
                    TextBlock none = text("No library yet", null);
                    none.FontSize = 18;
                    none.FontWeight = FontWeights.Bold;
                    none.Margin = new Thickness(0, 14, 0, 6);
                    detail.Children.Add(none);
                    detail.Children.Add(text("A library is a family repository: the folder Family Harvester publishes into. Add yours with Add folder or Add link, "
                                             + "on the left, and give it a name.", "bMuted"));
                    return;
                }
                FcLibrary editing = pick;
                bool isDefault = ReferenceEquals(editing, settings.Default());

                // ---- its name, and the words on its Home page ----
                detail.Children.Add(caption("NAME"));
                var nameBox = new TextBox { Text = editing.Name, FontSize = 14, FontWeight = FontWeights.SemiBold };
                detail.Children.Add(nameBox);
                detail.Children.Add(hint("The library's heading on the left, and the title of its Home page."));

                detail.Children.Add(caption("HOME PAGE DESCRIPTION"));
                var descBox = new TextBox
                {
                    Text = editing.Description ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 58, MaxHeight = 104,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
                };
                detail.Children.Add(descBox);
                detail.Children.Add(hint("The words under the name on this library's Home page. Leave it empty for none."));

                flush = () =>
                {
                    if (!settings.Libraries.Contains(editing)) return;
                    bool any = false;
                    string note = null;
                    string name = nameBox.Text.Trim();
                    if (name != editing.Name)
                    {
                        if (name.Length == 0)
                        {
                            nameBox.Text = editing.Name;
                            note = "A library needs a name.";
                        }
                        else if (settings.NameTaken(name, editing))
                        {
                            nameBox.Text = editing.Name;
                            note = "There is already a library called " + name + ".";
                        }
                        else
                        {
                            if (string.Equals(settings.DefaultLibrary, editing.Name, StringComparison.OrdinalIgnoreCase)) settings.DefaultLibrary = name;
                            FcCore.Log("libraries: " + editing.Name + " renamed to " + name);
                            editing.Name = name;
                            any = true;
                        }
                    }
                    string typed = descBox.Text.Trim();
                    if (typed != (editing.Description ?? ""))
                    {
                        editing.Description = typed.Length == 0 ? null : typed;
                        any = true;
                    }
                    if (any)
                    {
                        // the list on the left is drawn again; this half stays, so a button being clicked is still there
                        settings.Save();
                        librariesChanged?.Invoke();
                        renderList();
                    }
                    if (note != null) say(note, true);
                    else if (any) say("Saved.", false);
                };
                nameBox.LostKeyboardFocus += (a, b) => flush();
                descBox.LostKeyboardFocus += (a, b) => flush();
                nameBox.KeyDown += (a, e) =>
                {
                    if (e.Key == Key.Enter) { flush(); e.Handled = true; }
                };

                // ---- where it is ----
                detail.Children.Add(caption("REPOSITORY"));
                string local = AccLink.Resolve(editing.Path);
                bool there = local.Length > 0 && Directory.Exists(local);
                var where = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Padding = new Thickness(9, 6, 9, 7) };
                where.SetResourceReference(Border.BackgroundProperty, "bField");
                where.SetResourceReference(Border.BorderBrushProperty, "bEdge");
                where.Child = text(string.IsNullOrWhiteSpace(editing.Path) ? "No folder chosen" : editing.Path, null);
                detail.Children.Add(where);
                TextBlock found = hint(!there ? "Not found on this PC" + (AccLink.IsLink(editing.Path) ? ": in Desktop Connector, select the project so it syncs. Looked in " + local : ".")
                    : AccLink.IsLink(editing.Path) ? "A Desktop Connector link, the same for every user. On this PC: " + local
                    : "A folder on this PC or the network.");
                if (!there) found.SetResourceReference(TextBlock.ForegroundProperty, "bOrange");
                detail.Children.Add(found);
                detail.Children.Add(line(new[]
                {
                    button("Change folder...", "Point this library at another repository folder", () => repath(askFolder())),
                    button("Paste link...", "Point this library at a pasted Desktop Connector link or folder path", () => repath(askLink(editing.Path))),
                    button("Copy link", "Copy the repository (a Desktop Connector link is the same for every user) to send to a colleague", () =>
                    {
                        try
                        {
                            Clipboard.SetText(editing.Path ?? "");
                            say("Copied: " + editing.Path, false);
                        }
                        catch (Exception) { /* the clipboard is busy */ }
                    }),
                    button("Open folder", "Open the repository folder", () => OpenFolder(local)),
                }));

                // ---- its logo ----
                detail.Children.Add(caption("LOGO"));
                var logoRow = new Grid();
                logoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                logoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ImageSource logo = LogoOf(editing);
                var preview = new Border { Width = 150, Height = 64, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Padding = new Thickness(8) };
                preview.SetResourceReference(Border.BackgroundProperty, "bWindow");
                preview.SetResourceReference(Border.BorderBrushProperty, "bEdge");
                if (logo != null)
                {
                    var image = new Image { Source = logo, Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                    preview.Child = image;
                }
                else
                {
                    TextBlock noLogo = text("No logo", "bMuted");
                    noLogo.HorizontalAlignment = HorizontalAlignment.Center;
                    noLogo.VerticalAlignment = VerticalAlignment.Center;
                    preview.Child = noLogo;
                }
                logoRow.Children.Add(preview);
                var logoSide = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                var logoButtons = new StackPanel { Orientation = Orientation.Horizontal };
                logoButtons.Children.Add(button(logo == null ? "Choose picture..." : "Change picture...", "Attach a picture as this library's logo", () =>
                {
                    var dialog = new Microsoft.Win32.OpenFileDialog
                    {
                        Title = "Choose a logo for " + editing.Name,
                        Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico;*.tif;*.tiff|All files|*.*",
                    };
                    if (dialog.ShowDialog(win) != true) return;
                    try
                    {
                        FcThumbs.Decode(File.ReadAllBytes(dialog.FileName));
                    }
                    catch (Exception err)
                    {
                        FcCore.Log("logo '" + dialog.FileName + "': " + err.Message);
                        say("That file is not a picture the catalogue can read. Use a PNG or a JPG.", true);
                        return;
                    }
                    // a copy is kept with the settings, so the logo stays when the picture it came from moves
                    Directory.CreateDirectory(FcCore.LogoDir());
                    string name = Guid.NewGuid().ToString("N") + Path.GetExtension(dialog.FileName).ToLowerInvariant();
                    File.Copy(dialog.FileName, Path.Combine(FcCore.LogoDir(), name), true);
                    dropLogoFile();
                    editing.Logo = name;
                    // and into the library itself (its manifest), from where the picture was chosen: the next user to add it gets it
                    string shared = editing.ShareLogo(dialog.FileName);
                    changed("Logo attached to " + editing.Name + "." + shared);
                }));
                Button clear = button("Remove", "Take the logo off this library", () =>
                {
                    dropLogoFile();
                    editing.Logo = null;
                    string shared = editing.ShareLogo(null);
                    changed("Logo removed from " + editing.Name + "." + shared);
                });
                clear.Margin = new Thickness(6, 0, 0, 0);
                clear.IsEnabled = editing.LogoFile() != null;
                logoButtons.Children.Add(clear);
                logoSide.Children.Add(logoButtons);
                logoSide.Children.Add(hint("At the top of the library's Home page and beside its heading. A PNG with a clear background looks best. It is saved in the library too, so everyone who adds this library gets it: choose a picture kept in the same ACC project and it is pathed there, any other picture is copied into the library."));
                Grid.SetColumn(logoSide, 1);
                logoRow.Children.Add(logoSide);
                detail.Children.Add(logoRow);

                // ---- whether it is the default, and taking it off the list ----
                detail.Children.Add(caption("DEFAULT LIBRARY"));
                var last = new Grid();
                last.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                last.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                if (isDefault)
                {
                    TextBlock told = text("This is the default library: Home, and the catalogue when it starts, open it.", "bMuted");
                    told.VerticalAlignment = VerticalAlignment.Center;
                    told.Margin = new Thickness(0, 0, 12, 0);
                    last.Children.Add(told);
                }
                else
                {
                    Button set = button("Set as default", "Home, and the catalogue when it starts, open this library", () =>
                    {
                        settings.DefaultLibrary = editing.Name;
                        changed(editing.Name + " is the default library.");
                    });
                    set.HorizontalAlignment = HorizontalAlignment.Left;
                    last.Children.Add(set);
                }
                Button remove = button("Remove library...", "Take this library off the list. Its repository folder and its families are not touched.", () =>
                {
                    string name = editing.Name;
                    if (!FcDialogs.Confirm(win, "Remove library", "Remove the library " + name + " from the catalogue? Its repository folder and its families are not touched.", "Remove")) return;
                    dropLogoFile();
                    int at = settings.Libraries.IndexOf(editing);
                    settings.Libraries.Remove(editing);
                    if (string.Equals(settings.DefaultLibrary, name, StringComparison.OrdinalIgnoreCase)) settings.DefaultLibrary = null;
                    pick = settings.Libraries.Count == 0 ? null : settings.Libraries[Math.Min(Math.Max(at, 0), settings.Libraries.Count - 1)];
                    changed("Library " + name + " removed.");
                });
                remove.SetResourceReference(Control.ForegroundProperty, "bRed");
                Grid.SetColumn(remove, 1);
                last.Children.Add(remove);
                detail.Children.Add(last);
            };

            renderList();
            renderDetail();
            say("", false);
            return win;
        }
    }
}
