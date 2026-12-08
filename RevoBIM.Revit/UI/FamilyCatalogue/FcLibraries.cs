using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.Tools.FamilyCatalogue;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too): no Revit references.
namespace RevoBIM.UI.FamilyCatalogue
{
    // The user's libraries and the Settings window that keeps them: each is a repository folder under a name of the
    // user's own, with a logo if they attach one. The list's order is the order of the headings in the tree; the default
    // library (the first, unless another is set) is the one Home opens.
    public sealed partial class FcBrowser
    {
        private readonly Dictionary<string, ImageSource> logos = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A library's logo, read once; null when it has none or the picture cannot be read.</summary>
        private ImageSource LogoOf(FcLibrary lib)
        {
            string file = lib?.LogoFile();
            if (string.IsNullOrEmpty(file)) return null;
            ImageSource image;
            if (logos.TryGetValue(file, out image)) return image;
            try
            {
                image = File.Exists(file) ? Decode(File.ReadAllBytes(file)) : null;
            }
            catch (Exception err)
            {
                FcCore.Log("logo '" + file + "': " + err.Message);
                image = null;
            }
            logos[file] = image;
            return image;
        }

        /// <summary>The libraries were added to, renamed, reordered or removed: the window follows.</summary>
        private void LibrariesChanged()
        {
            if (library == null || !settings.Libraries.Contains(library)) OpenLibrary(settings.Default());
            else if (!string.Equals(AccLink.Resolve(library.Path), root, StringComparison.OrdinalIgnoreCase)) OpenLibrary(library);
            else
            {
                RebuildTree();
                ApplyFilter();
            }
            UpdateNav();
        }

        private void OpenSettings()
        {
            Window win = SettingsWindow();
            win.Owner = Win;
            win.ShowDialog();
        }

        /// <summary>The Settings window, built but not shown (the app's snapshot check draws it).</summary>
        public Window SettingsWindow()
        {
            var win = new Window
            {
                Title = "Family Catalogue settings",
                Width = 780,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13,
                UseLayoutRounding = true,
            };
            win.Resources.MergedDictionaries.Add(Win.Resources);
            win.SetResourceReference(Control.BackgroundProperty, "bWindow");
            win.SetResourceReference(Control.ForegroundProperty, "bText");

            var body = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            win.Content = body;
            body.Children.Add(new TextBlock { Text = "Libraries", FontSize = 18, FontWeight = FontWeights.Bold });
            var intro = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12),
                Text = "A library is a family repository (the folder Family Harvester publishes into) under a name of your own, with a logo if you "
                       + "attach one. Each library has its own heading on the left, in this order. The default library is the one Home opens, and "
                       + "the one the catalogue starts on: the first in the list unless you set another.",
            };
            intro.SetResourceReference(TextBlock.ForegroundProperty, "bMuted");
            body.Children.Add(intro);

            var rows = new StackPanel();
            body.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

            var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            body.Children.Add(buttons);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), MinHeight = 18 };
            body.Children.Add(status);
            var close = new Button { Content = "Close", MinWidth = 92, Padding = new Thickness(11, 6, 11, 6), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            close.Style = win.TryFindResource("BtnPrimary") as Style;
            close.Click += (a, b) => win.Close();
            body.Children.Add(close);
            win.PreviewKeyDown += (a, e) =>
            {
                if (e.Key == Key.Escape) { win.Close(); e.Handled = true; }
            };

            FcLibrary pick = library ?? settings.Libraries.FirstOrDefault();
            Action render = null;
            Action<string, bool> say = (text, bad) =>
            {
                status.Text = text ?? "";
                status.SetResourceReference(TextBlock.ForegroundProperty, bad ? "bOrange" : "bMuted");
            };
            // every change is saved as it is made, and the window behind follows it
            Action<string> changed = done =>
            {
                settings.Save();
                LibrariesChanged();
                render();
                say(done, false);
                FcCore.Log("libraries: " + done);
            };

            // the name a library goes by: asked for until it is one no other library has
            Func<string, string, FcLibrary, string> askName = (title, initial, except) =>
            {
                string label = "Library name (shown as its heading on the left and at the top of its Home page)";
                string name = initial;
                while (true)
                {
                    name = FcDialogs.Prompt(win, title, label, name);
                    if (name == null) return null;
                    if (!settings.NameTaken(name, except)) return name;
                    label = "There is already a library called " + name + ". Choose another name.";
                }
            };
            Func<string> askFolder = () =>
            {
                using (var dialog = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "Choose the family repository: the folder Family Harvester publishes into (it holds manifest.json).",
                    ShowNewFolderButton = false,
                })
                {
                    string start = AccLink.Resolve(pick?.Path);
                    if (start.Length > 0 && Directory.Exists(start)) dialog.SelectedPath = start;
                    return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.SelectedPath : null;
                }
            };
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
                    render();
                    say("That repository is already the library " + already.Name + ".", true);
                    return;
                }
                string name = askName("Name the new library", settings.UniqueName(FcSettings.NameFor(keepAs(given)), null), null);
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

            var needsPick = new List<Button>();
            Button up = null, down = null, makeDefault = null, clearLogo = null;
            Func<string, string, bool, Action, Button> button = (text, tip, selected, run) =>
            {
                var b = new Button { Content = text, ToolTip = tip, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(11, 6, 11, 6) };
                b.Style = win.TryFindResource("Btn") as Style;
                b.Click += (x, y) =>
                {
                    try { run(); }
                    catch (Exception err)
                    {
                        FcCore.Log("settings: " + err);
                        say(err.Message, true);
                    }
                };
                if (selected) needsPick.Add(b);
                buttons.Children.Add(b);
                return b;
            };

            button("Add folder...", "Add a library by choosing its repository folder, then naming it", false, () => add(askFolder()));
            button("Add link...", "Add a library by pasting a Desktop Connector link or a folder path, then naming it", false, () => add(askLink("")));
            button("Rename...", "Give the selected library another name", true, () =>
            {
                string old = pick.Name;
                string name = askName("Rename library", old, pick);
                if (name == null || name == old) return;
                if (string.Equals(settings.DefaultLibrary, old, StringComparison.OrdinalIgnoreCase)) settings.DefaultLibrary = name;
                pick.Name = name;
                changed("Library " + old + " renamed to " + name + ".");
            });
            button("Logo...", "Attach a picture as the selected library's logo: on its Home page and beside its heading", true, () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Choose a logo for " + pick.Name,
                    Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico;*.tif;*.tiff|All files|*.*",
                };
                if (dialog.ShowDialog(win) != true) return;
                try
                {
                    Decode(File.ReadAllBytes(dialog.FileName));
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
                pick.Logo = name;
                changed("Logo attached to " + pick.Name + ".");
            });
            clearLogo = button("Remove logo", "Take the logo off the selected library", true, () =>
            {
                dropLogoFile();
                pick.Logo = null;
                changed("Logo removed from " + pick.Name + ".");
            });
            makeDefault = button("Set as default", "Home, and the catalogue when it starts, open the selected library", true, () =>
            {
                settings.DefaultLibrary = pick.Name;
                changed(pick.Name + " is the default library.");
            });
            Action<int> move = by =>
            {
                int at = settings.Libraries.IndexOf(pick);
                int to = at + by;
                if (at < 0 || to < 0 || to >= settings.Libraries.Count) return;
                settings.Libraries.RemoveAt(at);
                settings.Libraries.Insert(to, pick);
                changed(pick.Name + (by < 0 ? " moved up." : " moved down."));
            };
            // the second line of buttons: an element too wide for the first line starts a new one
            buttons.Children.Add(new FrameworkElement { Width = 4000, Height = 0 });
            up = button("Move up", "Move the selected library up the list", true, () => move(-1));
            down = button("Move down", "Move the selected library down the list", true, () => move(1));
            button("Change folder...", "Point the selected library at another repository folder", true, () => repath(askFolder()));
            button("Change link...", "Point the selected library at a pasted Desktop Connector link or folder path", true, () => repath(askLink(pick.Path)));
            button("Copy link", "Copy the selected library's repository (a Desktop Connector link is the same for every user) to send to a colleague", true, () =>
            {
                try
                {
                    Clipboard.SetText(pick.Path ?? "");
                    say("Copied: " + pick.Path, false);
                }
                catch (Exception) { /* the clipboard is busy */ }
            });
            button("Open folder", "Open the selected library's repository folder", true, () => OpenFolder(AccLink.Resolve(pick.Path)));
            button("Remove", "Take the selected library off the list. Its repository folder and its families are not touched.", true, () =>
            {
                string name = pick.Name;
                if (!FcDialogs.Confirm(win, "Remove library", "Remove the library " + name + " from the catalogue? Its repository folder and its families are not touched.", "Remove")) return;
                dropLogoFile();
                int at = settings.Libraries.IndexOf(pick);
                settings.Libraries.Remove(pick);
                if (string.Equals(settings.DefaultLibrary, name, StringComparison.OrdinalIgnoreCase)) settings.DefaultLibrary = null;
                pick = settings.Libraries.Count == 0 ? null : settings.Libraries[Math.Min(Math.Max(at, 0), settings.Libraries.Count - 1)];
                changed("Library " + name + " removed.");
            });

            render = () =>
            {
                if (pick != null && !settings.Libraries.Contains(pick)) pick = settings.Libraries.FirstOrDefault();
                rows.Children.Clear();
                FcLibrary first = settings.Default();
                int number = 0;
                foreach (FcLibrary lib in settings.Libraries)
                {
                    FcLibrary mine = lib;
                    number++;
                    var line = new Grid();
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var order = new TextBlock { Text = number.ToString(), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
                    order.SetResourceReference(TextBlock.ForegroundProperty, "bMuted");
                    line.Children.Add(order);

                    ImageSource picture = LogoOf(mine);
                    FrameworkElement mark = picture != null
                        ? (FrameworkElement)new Image { Source = picture, Width = 44, Height = 44, Stretch = Stretch.Uniform }
                        : FcIcons.Flat(FcIcons.Library, FcTheme.Brush(win, "bMuted"), 26);
                    mark.HorizontalAlignment = HorizontalAlignment.Left;
                    mark.VerticalAlignment = VerticalAlignment.Center;
                    RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);
                    Grid.SetColumn(mark, 1);
                    line.Children.Add(mark);

                    var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    var head = new StackPanel { Orientation = Orientation.Horizontal };
                    head.Children.Add(new TextBlock { Text = mine.Name, FontWeight = FontWeights.Bold, FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center });
                    if (ReferenceEquals(mine, first))
                    {
                        var chip = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                        chip.SetResourceReference(Border.BackgroundProperty, "bGreen");
                        chip.Child = new TextBlock { Text = "Default", Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold };
                        head.Children.Add(chip);
                    }
                    text.Children.Add(head);
                    string local = AccLink.Resolve(mine.Path);
                    bool there = local.Length > 0 && Directory.Exists(local);
                    var path = new TextBlock
                    {
                        Text = (mine.Path ?? "") + (there ? "" : "   (not found on this PC)"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0),
                        ToolTip = AccLink.IsLink(mine.Path) ? "Desktop Connector link, the same for every user. On this PC: " + local : local,
                    };
                    path.SetResourceReference(TextBlock.ForegroundProperty, there ? "bMuted" : "bOrange");
                    text.Children.Add(path);
                    Grid.SetColumn(text, 2);
                    line.Children.Add(text);

                    bool on = ReferenceEquals(mine, pick);
                    var row = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1.5), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6), Child = line, Cursor = Cursors.Hand };
                    row.SetResourceReference(Border.BackgroundProperty, on ? "bSelect" : "bCard");
                    row.SetResourceReference(Border.BorderBrushProperty, on ? "bBlue" : "bEdge");
                    row.MouseLeftButtonDown += (a, e) =>
                    {
                        pick = mine;
                        render();
                        say("", false);
                    };
                    rows.Children.Add(row);
                }
                if (settings.Libraries.Count == 0)
                {
                    var none = new TextBlock { Text = "No library yet. Add your family repository with Add folder or Add link.", Margin = new Thickness(2, 6, 0, 10) };
                    none.SetResourceReference(TextBlock.ForegroundProperty, "bOrange");
                    rows.Children.Add(none);
                }

                int index = pick == null ? -1 : settings.Libraries.IndexOf(pick);
                foreach (Button b in needsPick) b.IsEnabled = pick != null;
                up.IsEnabled = index > 0;
                down.IsEnabled = index >= 0 && index < settings.Libraries.Count - 1;
                makeDefault.IsEnabled = pick != null && !ReferenceEquals(pick, first);
                clearLogo.IsEnabled = pick != null && !string.IsNullOrWhiteSpace(pick.Logo);
            };
            render();
            say("", false);
            return win;
        }
    }
}
