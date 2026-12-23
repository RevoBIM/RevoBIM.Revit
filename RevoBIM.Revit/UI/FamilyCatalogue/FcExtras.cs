using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using RevoBIM.Tools.FamilyCatalogue;
using RevoBIM.Tools.FamilyHarvester;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too): no Revit references.
namespace RevoBIM.UI.FamilyCatalogue
{
    /// <summary>
    /// Who a dialog belongs to: the palette and styles it is drawn with, and the window it stays above. The large
    /// catalogue is a WPF window; the docked catalogue sits in Revit's own window, known only by its handle.
    /// </summary>
    public sealed class FcOwner
    {
        public ResourceDictionary Resources;
        public Window Window;
        public IntPtr Handle;

        public FcOwner() { }
        public FcOwner(Window window) { Window = window; Resources = window.Resources; }

        /// <summary>The same palette, above another window (a dialog opened from a dialog).</summary>
        public FcOwner Over(Window window) { return new FcOwner { Resources = Resources, Window = window }; }
    }

    /// <summary>A family's picture, wherever it comes from.</summary>
    public static class FcThumbs
    {
        public static ImageSource Decode(byte[] png)
        {
            var image = new BitmapImage();
            using (var ms = new MemoryStream(png))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = ms;
                image.EndInit();
            }
            image.Freeze();
            return image;
        }

        /// <summary>The repository a family file sits in: its full path less the record's relative path. Null when they do not agree.</summary>
        public static string RootOf(string fullPath, FamilyRecord record)
        {
            string relative = record == null ? null : record.RelativePath;
            if (string.IsNullOrEmpty(fullPath) || string.IsNullOrEmpty(relative)) return null;
            if (!fullPath.EndsWith(relative, StringComparison.OrdinalIgnoreCase) || fullPath.Length <= relative.Length) return null;
            return fullPath.Substring(0, fullPath.Length - relative.Length).TrimEnd('\\', '/');
        }

        /// <summary>The 2D image Family Harvester made of one type (_catalogue\types\&lt;Id&gt;\&lt;type&gt;.png); null when there is none.</summary>
        public static ImageSource TypeImage(string root, string id, string type)
        {
            try
            {
                string relative = PathRules.TypeImagePathFor(id, type);
                if (string.IsNullOrEmpty(root) || relative == null) return null;
                string file = System.IO.Path.Combine(root, relative);
                return File.Exists(file) ? Decode(File.ReadAllBytes(file)) : null;
            }
            catch (Exception err)
            {
                FcCore.Log("type image '" + type + "': " + err.Message);
                return null;
            }
        }

        /// <summary>
        /// The Harvester's 256 px image when the family has one, else the 128 px preview inside the family file. Reads
        /// files: call it off the UI thread. Null with a note ("No preview", "File missing") when there is none.
        /// </summary>
        public static ImageSource Read(string root, FamilyRecord record, string fullPath, out string note)
        {
            note = "No preview";
            try
            {
                if (!File.Exists(fullPath))
                {
                    note = "File missing";
                    return null;
                }
                string sharp = PathRules.ThumbPathFor(record.Id);
                if (sharp != null) sharp = System.IO.Path.Combine(root, sharp);
                if (sharp != null && File.Exists(sharp))
                {
                    try { return Decode(File.ReadAllBytes(sharp)); }
                    catch (Exception err) { FcCore.Log("catalogue image '" + sharp + "': " + err.Message); }
                }
                byte[] png = RfaFile.CachedPreview(fullPath);
                return png == null ? null : Decode(png);
            }
            catch (Exception err)
            {
                FcCore.Log("thumbnail '" + fullPath + "': " + err.Message);
                return null;
            }
        }
    }

    /// <summary>One type in a family's list of types: its name, and its 2D image when Family Harvester made one.</summary>
    public sealed class FcTypeRow
    {
        public string Name { get; set; }
        public ImageSource Image { get; set; }
        public Visibility ImageVisibility { get { return Image == null ? Visibility.Collapsed : Visibility.Visible; } }
        public override string ToString() { return Name; }

        /// <summary>The rows for a family's types. Reads the small image files: a family's types are few.</summary>
        public static List<FcTypeRow> Of(FamilyRecord record, string fullPath)
        {
            var rows = new List<FcTypeRow>();
            if (record == null) return rows;
            string root = FcThumbs.RootOf(fullPath, record);
            foreach (string type in record.Types ?? new List<string>())
                rows.Add(new FcTypeRow { Name = type, Image = FcThumbs.TypeImage(root, record.Id, type) });
            return rows;
        }
    }

    /// <summary>The libraries' logos, each read once.</summary>
    public static class FcLogos
    {
        private static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource Of(FcLibrary lib)
        {
            string file = lib?.LogoFile();
            if (string.IsNullOrEmpty(file)) return null;
            ImageSource image;
            if (Cache.TryGetValue(file, out image)) return image;
            try
            {
                image = File.Exists(file) ? FcThumbs.Decode(File.ReadAllBytes(file)) : null;
            }
            catch (Exception err)
            {
                FcCore.Log("logo '" + file + "': " + err.Message);
                image = null;
            }
            Cache[file] = image;
            return image;
        }
    }

    /// <summary>The shell of every small window of the catalogue: its own dark bar in place of Windows' title bar.</summary>
    public static class FcChrome
    {
        /// <summary>A window with the bar and a close button; height 0 sizes it to what is put in <paramref name="body"/>.</summary>
        /// <summary>Lets a Shell window be stretched by its edges, no smaller than the given size.</summary>
        public static void Stretchy(Window win, double minWidth, double minHeight)
        {
            win.ResizeMode = ResizeMode.CanResize;
            win.MinWidth = minWidth;
            win.MinHeight = minHeight;
            System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome
            {
                CaptionHeight = 36, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
            });
        }

        /// <summary>
        /// For a Shell window made with height 0: it opens as tall as its content needs (no taller than maxHeight), then
        /// is an ordinary window the user can stretch, its content filling it.
        /// </summary>
        public static void FitThenFree(Window win, Border body, double maxHeight)
        {
            win.MaxHeight = maxHeight;
            bool done = false;
            win.Loaded += (a, b) =>
            {
                if (done) return;
                done = true;
                double tall = Math.Min(win.ActualHeight, maxHeight);
                win.SizeToContent = SizeToContent.Manual;
                win.Height = tall;
                win.MaxHeight = double.PositiveInfinity;
                var rows = body.Parent as Grid;
                if (rows != null && rows.RowDefinitions.Count > 1) rows.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
            };
        }

        public static Window Shell(FcOwner owner, string title, double width, double height, out Border body)
        {
            var win = new Window
            {
                Title = title,
                Width = width,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13,
                UseLayoutRounding = true,
            };
            if (height > 0) win.Height = height;
            else
            {
                win.SizeToContent = SizeToContent.Height;
                // a window without Windows' own frame measures itself before the frame is gone: once more when it is
                win.SourceInitialized += (a, b) => win.InvalidateMeasure();
            }
            System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome
            {
                CaptionHeight = 36, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
            });
            if (owner?.Resources != null) win.Resources.MergedDictionaries.Add(owner.Resources);
            if (owner?.Window != null) win.Owner = owner.Window;
            else if (owner != null && owner.Handle != IntPtr.Zero) new WindowInteropHelper(win).Owner = owner.Handle;
            else win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            win.SetResourceReference(Control.BackgroundProperty, "bWindow");
            win.SetResourceReference(Control.ForegroundProperty, "bText");

            var frame = new Border { BorderThickness = new Thickness(1) };
            frame.SetResourceReference(Border.BorderBrushProperty, "bEdge");
            win.Content = frame;
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            root.RowDefinitions.Add(new RowDefinition { Height = height > 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            frame.Child = root;

            var bar = new Border();
            bar.SetResourceReference(Border.BackgroundProperty, "bBar");
            var barGrid = new Grid();
            bar.Child = barGrid;
            barGrid.Children.Add(new TextBlock
            {
                Text = title, FontWeight = FontWeights.Bold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 50, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var x = new Button { Content = "", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Close" };
            x.Style = win.TryFindResource("BtnClose") as Style;
            x.Click += (a, b) => win.Close();
            barGrid.Children.Add(x);
            root.Children.Add(bar);

            body = new Border();
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            win.PreviewKeyDown += (a, e) =>
            {
                if (e.Key == Key.Escape) { win.Close(); e.Handled = true; }
            };
            return win;
        }

        public static Button MakeButton(Window win, string text, string style)
        {
            var b = new Button { Content = text, MinWidth = 96, Padding = new Thickness(12, 7, 12, 7) };
            b.Style = win.TryFindResource(style) as Style;
            return b;
        }

        /// <summary>A button in the house orange: for the things to think twice about.</summary>
        public static Button Orange(Window win, string text)
        {
            Button b = MakeButton(win, text, "Btn");
            b.SetResourceReference(Control.BackgroundProperty, "bOrange");
            b.Foreground = Brushes.White;
            b.FontWeight = FontWeights.SemiBold;
            return b;
        }

        public static TextBlock Text(string words, string brush, double size = 13, bool bold = false)
        {
            var tb = new TextBlock { Text = words, TextWrapping = TextWrapping.Wrap, FontSize = size };
            if (bold) tb.FontWeight = FontWeights.SemiBold;
            if (brush != null) tb.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return tb;
        }

        public static TextBlock Caption(string words)
        {
            TextBlock tb = Text(words, "bMuted", 11, true);
            tb.Margin = new Thickness(0, 14, 0, 5);
            return tb;
        }
    }

    /// <summary>The questions the catalogue asks: yes or no, a line of text, a folder.</summary>
    public static class FcAsk
    {
        /// <summary>A yes / no question. With caution, it is headed "Caution!" and the yes button is orange.</summary>
        public static bool Confirm(FcOwner owner, string title, string text, string yes, bool caution = false)
        {
            bool result = false;
            Window win = ConfirmWindow(owner, title, text, yes, caution, () => result = true);
            win.ShowDialog();
            return result;
        }

        /// <summary>The question's window, built but not shown (the app's snapshot check draws it).</summary>
        public static Window ConfirmWindow(FcOwner owner, string title, string text, string yes, bool caution, Action accepted)
        {
            Border body;
            Window win = FcChrome.Shell(owner, title, 440, 0, out body);
            var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
            body.Child = panel;
            if (caution)
            {
                TextBlock head = FcChrome.Text("Caution!", "bOrange", 20, true);
                head.FontWeight = FontWeights.Bold;
                head.Margin = new Thickness(0, 0, 0, 8);
                panel.Children.Add(head);
            }
            panel.Children.Add(FcChrome.Text(text, null, 13.5));
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            Button cancel = FcChrome.MakeButton(win, "Cancel", "Btn");
            Button ok = caution ? FcChrome.Orange(win, yes) : FcChrome.MakeButton(win, yes, "BtnPrimary");
            ok.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(cancel);
            row.Children.Add(ok);
            panel.Children.Add(row);
            ok.Click += (a, b) => { accepted?.Invoke(); win.Close(); };
            cancel.Click += (a, b) => win.Close();
            return win;
        }

        /// <summary>The text typed, trimmed; null when cancelled or left blank.</summary>
        public static string Line(FcOwner owner, string title, string label, string initial)
        {
            Border body;
            Window win = FcChrome.Shell(owner, title, 440, 0, out body);
            string result = null;
            var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
            body.Child = panel;
            TextBlock words = FcChrome.Text(label, null);
            words.Margin = new Thickness(0, 0, 0, 8);
            panel.Children.Add(words);
            var box = new TextBox { Text = initial ?? "" };
            panel.Children.Add(box);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            Button cancel = FcChrome.MakeButton(win, "Cancel", "Btn");
            Button ok = FcChrome.MakeButton(win, "OK", "BtnPrimary");
            ok.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(cancel);
            row.Children.Add(ok);
            panel.Children.Add(row);
            Action accept = () =>
            {
                string text = box.Text.Trim();
                if (text.Length == 0) return;
                result = text;
                win.Close();
            };
            ok.Click += (a, b) => accept();
            cancel.Click += (a, b) => win.Close();
            box.KeyDown += (a, e) =>
            {
                if (e.Key == Key.Enter) { accept(); e.Handled = true; }
            };
            win.Loaded += (a, b) => { box.Focus(); box.SelectAll(); };
            win.ShowDialog();
            return result;
        }

        /// <summary>
        /// The folder picker for a repository. It opens on the folder given; with none, on the Autodesk Desktop
        /// Connector folder, where a repository on ACC / Forma is. Null when cancelled.
        /// </summary>
        public static string Folder(string start)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Choose the family repository: the families folder in the project (it holds manifest.json).",
                ShowNewFolderButton = false,
            })
            {
                string from = start;
                if (string.IsNullOrWhiteSpace(from) || !Directory.Exists(from)) from = AccLink.StartFolder();
                if (!string.IsNullOrWhiteSpace(from) && Directory.Exists(from)) dialog.SelectedPath = from;
                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.SelectedPath : null;
            }
        }
    }

    /// <summary>
    /// The ACC / Forma repo setup guide: shown the first time a user adds a repository. The words are the owner's, and
    /// the picture is Resources\FamilyCatalogue\setup_guide.png (Desktop Connector: tray icon, Select Projects, the library
    /// project); a build without that file draws a placeholder in its place.
    /// </summary>
    public static class FcGuide
    {
        public const string Title = "ACC / Forma repo setup guide";
        public static readonly string[] Steps =
        {
            "Ask your BIM Manager to add you to the database.",
            "Enable that project in Desktop Connector: its icon by the clock, Select Projects, tick the library project, Save. (See image below)",
            "Then path the repo to the families folder in that project.",
            "Ensure you have an up to date version of Desktop Connector.",
        };

        /// <summary>The guide's picture, when the build carries one.</summary>
        public static ImageSource Picture()
        {
            try
            {
                Assembly here = Assembly.GetExecutingAssembly();
                string name = here.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("FamilyCatalogue.setup_guide.png", StringComparison.OrdinalIgnoreCase));
                if (name == null) return null;
                using (Stream stream = here.GetManifestResourceStream(name))
                using (var ms = new MemoryStream())
                {
                    stream.CopyTo(ms);
                    return FcThumbs.Decode(ms.ToArray());
                }
            }
            catch (Exception err)
            {
                FcCore.Log("setup guide picture: " + err.Message);
                return null;
            }
        }

        /// <summary>The guide's window, built but not shown; picked is told the folder the user chose.</summary>
        public static Window Build(FcOwner owner, Action<string> picked)
        {
            Border body;
            Window win = FcChrome.Shell(owner, Title, 860, 0, out body);
            var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };
            body.Child = panel;

            TextBlock head = FcChrome.Text(Title, null, 19, true);
            head.FontWeight = FontWeights.Bold;
            panel.Children.Add(head);
            TextBlock sub = FcChrome.Text("A library is a families folder in an ACC / Forma project, brought to this PC by Autodesk Desktop Connector.", "bMuted");
            sub.Margin = new Thickness(0, 4, 0, 10);
            panel.Children.Add(sub);

            int number = 0;
            foreach (string step in Steps)
            {
                number++;
                var line = new Grid { Margin = new Thickness(0, 5, 0, 5) };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var dot = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
                dot.SetResourceReference(Border.BackgroundProperty, "bBlue");
                dot.Child = new TextBlock { Text = number.ToString(), Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                line.Children.Add(dot);
                TextBlock words = FcChrome.Text(step, null, 14);
                words.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(words, 1);
                line.Children.Add(words);
                panel.Children.Add(line);
            }

            // the picture, or the place it will go
            ImageSource picture = Picture();
            var frame = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(6) };
            frame.SetResourceReference(Border.BackgroundProperty, "bCard");
            frame.SetResourceReference(Border.BorderBrushProperty, "bEdge");
            if (picture != null)
            {
                var image = new Image { Source = picture, Stretch = Stretch.Uniform, MaxHeight = 470 };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                frame.Child = image;
            }
            else
            {
                var hold = new Grid { Height = 190 };
                var dashes = new Rectangle { StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 5, 4 }, RadiusX = 5, RadiusY = 5 };
                dashes.SetResourceReference(Shape.StrokeProperty, "bEdge");
                hold.Children.Add(dashes);
                var note = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                TextBlock a = FcChrome.Text("Picture to follow", "bMuted", 15, true);
                a.TextAlignment = TextAlignment.Center;
                TextBlock b = FcChrome.Text("Where the families folder sits in the project, in Desktop Connector.", "bMuted", 12);
                b.TextAlignment = TextAlignment.Center;
                b.Margin = new Thickness(20, 4, 20, 0);
                note.Children.Add(a);
                note.Children.Add(b);
                hold.Children.Add(note);
                frame.Child = hold;
            }
            panel.Children.Add(frame);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            Button cancel = FcChrome.MakeButton(win, "Cancel", "Btn");
            Button add = FcChrome.MakeButton(win, "Add Repo folder", "BtnPrimary");
            add.Margin = new Thickness(8, 0, 0, 0);
            add.Padding = new Thickness(18, 8, 18, 8);
            add.ToolTip = "Choose the families folder. The folder list opens on the Autodesk Desktop Connector folder.";
            row.Children.Add(cancel);
            row.Children.Add(add);
            panel.Children.Add(row);
            cancel.Click += (x, y) => win.Close();
            add.Click += (x, y) =>
            {
                string folder = FcAsk.Folder(null);
                if (folder == null) return;
                picked?.Invoke(folder);
                win.Close();
            };
            return win;
        }

        /// <summary>The guide, then the folder picker: the folder chosen, or null.</summary>
        public static string Show(FcOwner owner)
        {
            string folder = null;
            Build(owner, f => folder = f).ShowDialog();
            return folder;
        }

        /// <summary>
        /// Adds a library: the guide when the user has none yet (their first), the folder picker, then its name. The
        /// library added (or the one already on that folder); null when the user backed out.
        /// </summary>
        public static FcLibrary AddLibrary(FcOwner owner, FcSettings settings)
        {
            string folder = settings.Libraries.Count == 0 ? Show(owner) : FcAsk.Folder(null);
            if (string.IsNullOrWhiteSpace(folder)) return null;
            FcLibrary already = settings.Find(folder);
            if (already != null) return already;

            string local = AccLink.Resolve(folder);
            string name = settings.UniqueName(FcSettings.NameFor(AccLink.ToLink(local) ?? local), null);
            string label = "Library name (its heading, and the title of its Home page)";
            while (true)
            {
                name = FcAsk.Line(owner, "Name the new library", label, name);
                if (name == null) return null;
                if (!settings.NameTaken(name, null)) break;
                label = "There is already a library called " + name + ". Choose another name.";
            }
            FcLibrary added = settings.Add(name, folder);
            settings.Save();
            FcCore.Log("libraries: " + added.Name + " added on " + added.Path);
            return added;
        }
    }

    /// <summary>One type of a family: every parameter the family file holds for it, and its value.</summary>
    public static class FcTypeDialog
    {
        /// <summary>How large the type's 2D symbol is drawn at the top of the dialog; Ctrl + wheel changes it, kept while the program runs.</summary>
        public static double SymbolSize = 150;
        /// <summary>How large each type's 2D image is in a list of types (the family dialog); Ctrl + wheel changes it.</summary>
        public static double ListImageSize = 44;

        public static void Show(FcOwner owner, string family, string fullPath, string type, FamilyRecord record = null)
        {
            Build(owner, family, fullPath, type, record).ShowDialog();
        }

        /// <summary>The window, built but not shown (the app's snapshot check draws it). With the family's record, the type's 2D image is at the top.</summary>
        public static Window Build(FcOwner owner, string family, string fullPath, string type, FamilyRecord record = null)
        {
            ImageSource symbol = record == null ? null : FcThumbs.TypeImage(FcThumbs.RootOf(fullPath, record), record.Id, type);
            RfaFacts facts = File.Exists(fullPath) ? RfaTypes.Read(fullPath) : new RfaFacts();
            RfaType found = facts.Find(type) ?? (facts.Types.Count == 1 ? facts.Types[0] : null);

            Border body;
            Window win = FcChrome.Shell(owner, "Type parameters", 600, symbol == null ? 680 : 760, out body);
            FcChrome.Stretchy(win, 420, 360);
            var root = new Grid { Margin = new Thickness(18, 14, 18, 14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // the parameters on the left; on the right a bar, "Family types", that slides the family's types out
            var outer = new Grid();
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outer.Children.Add(root);
            body.Child = outer;

            var head = new StackPanel();
            TextBlock name = FcChrome.Text(type, null, 17, true);
            name.FontWeight = FontWeights.Bold;
            head.Children.Add(name);
            head.Children.Add(FcChrome.Text(family, "bMuted"));
            Image image = null;
            Border plate = null;
            if (record != null)
            {
                // the type's 2D symbol, large, on a white plate; Ctrl + wheel anywhere in the window sizes it
                image = new Image { Source = symbol, Stretch = Stretch.Uniform, Width = SymbolSize, Height = SymbolSize };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                plate = new Border
                {
                    Visibility = symbol == null ? Visibility.Collapsed : Visibility.Visible,
                    Background = Brushes.White, CornerRadius = new CornerRadius(6), Padding = new Thickness(6), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = image,
                    ToolTip = "The type's 2D symbol. Hold Ctrl and roll the mouse wheel to make it larger or smaller",
                };
                head.Children.Add(plate);
                win.PreviewMouseWheel += (a, e) =>
                {
                    if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
                    SymbolSize = Math.Max(60, Math.Min(480, SymbolSize + (e.Delta > 0 ? 30 : -30)));
                    image.Width = image.Height = SymbolSize;
                    e.Handled = true;
                };
            }
            root.Children.Add(head);

            var filter = new TextBox { Margin = new Thickness(0, 12, 0, 8), ToolTip = "Type to narrow the list: part of a parameter's name or of its value" };
            var filterHint = FcChrome.Text("Filter parameters...", "bMuted");
            filterHint.IsHitTestVisible = false;
            filterHint.Margin = new Thickness(8, 12, 0, 8);
            filterHint.VerticalAlignment = VerticalAlignment.Center;
            var filterRow = new Grid();
            filterRow.Children.Add(filter);
            filterRow.Children.Add(filterHint);
            Grid.SetRow(filterRow, 1);
            root.Children.Add(filterRow);

            var list = new StackPanel();
            var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Grid.SetRow(scroll, 2);
            root.Children.Add(scroll);

            StringComparer cmp = StringComparer.OrdinalIgnoreCase;
            List<RfaParam> ofType = found == null ? new List<RfaParam>() : found.Parameters.OrderBy(p => p.Name, cmp).ToList();
            List<RfaParam> ofFamily = facts.Family.OrderBy(p => p.Group, cmp).ThenBy(p => p.Name, cmp).ToList();

            Action fill = () =>
            {
                string q = filter.Text.Trim().ToLowerInvariant();
                Func<RfaParam, bool> keep = p => q.Length == 0 || (p.Name ?? "").ToLowerInvariant().Contains(q) || p.Shown.ToLowerInvariant().Contains(q);
                list.Children.Clear();
                List<RfaParam> a = ofType.Where(keep).ToList();
                List<RfaParam> b = ofFamily.Where(keep).ToList();
                if (found == null)
                {
                    TextBlock none = FcChrome.Text(File.Exists(fullPath)
                        ? "The family file does not list this type's parameters. Revit writes them into the file when the family is saved with its types."
                        : "The family file is not in the repository on this PC: " + fullPath, "bOrange");
                    none.Margin = new Thickness(0, 6, 0, 6);
                    list.Children.Add(none);
                }
                else
                {
                    TextBlock caption = FcChrome.Caption("TYPE PARAMETERS (" + a.Count + (q.Length > 0 ? " of " + ofType.Count : "") + ")");
                    caption.Margin = new Thickness(0, 2, 0, 5);
                    list.Children.Add(caption);
                    AddRows(list, a);
                }
                if (ofFamily.Count > 0)
                {
                    list.Children.Add(FcChrome.Caption("FAMILY SETTINGS (" + b.Count + (q.Length > 0 ? " of " + ofFamily.Count : "") + ")"));
                    AddRows(list, b);
                }
            };
            filter.TextChanged += (x, y) =>
            {
                filterHint.Visibility = filter.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
                fill();
            };
            fill();

            // ---- the Family types bar: shut to start with; a press slides the list of types out to the right ----
            List<string> all = record != null && record.Types != null && record.Types.Count > 0
                ? record.Types.ToList() : facts.Types.Select(x => x.Name).Where(x => !string.IsNullOrEmpty(x)).ToList();
            if (all.Count > 0)
            {
                const double ListWidth = 270;
                var listPanel = new StackPanel { Margin = new Thickness(8, 14, 8, 10) };
                string shown = type;
                Action<string> pick = null;
                Action paint = () =>
                {
                    FillTypes(listPanel, win, owner, family, fullPath, all, record, pick);
                    foreach (Button b in listPanel.Children.OfType<Button>())
                        if (string.Equals(b.Tag as string, shown, StringComparison.OrdinalIgnoreCase))
                        {
                            b.FontWeight = FontWeights.Bold;
                            b.SetResourceReference(Control.BorderBrushProperty, "bBlue");
                        }
                };
                pick = t =>
                {
                    shown = t;
                    found = facts.Find(t) ?? (facts.Types.Count == 1 ? facts.Types[0] : null);
                    ofType = found == null ? new List<RfaParam>() : found.Parameters.OrderBy(p => p.Name, cmp).ToList();
                    name.Text = t;
                    if (plate != null)
                    {
                        ImageSource picture = FcThumbs.TypeImage(FcThumbs.RootOf(fullPath, record), record.Id, t);
                        image.Source = picture;
                        plate.Visibility = picture == null ? Visibility.Collapsed : Visibility.Visible;
                    }
                    fill();
                    paint();
                };
                paint();

                var inner = new Grid { Width = ListWidth, HorizontalAlignment = HorizontalAlignment.Left };
                inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                TextBlock listCaption = FcChrome.Caption("FAMILY TYPES (" + all.Count + ")");
                listCaption.Margin = new Thickness(10, 14, 0, 0);
                inner.Children.Add(listCaption);
                var listScroll = new ScrollViewer { Content = listPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                Grid.SetRow(listScroll, 1);
                inner.Children.Add(listScroll);
                var slide = new Border { Width = 0, ClipToBounds = true, Child = inner };
                Grid.SetColumn(slide, 2);
                outer.Children.Add(slide);

                var chevron = new TextBlock { Text = "\uE76C", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 10) };
                chevron.SetResourceReference(TextBlock.ForegroundProperty, "bMuted");
                var label = new TextBlock { Text = "FAMILY TYPES", FontSize = 11.5, FontWeight = FontWeights.SemiBold, LayoutTransform = new RotateTransform(90), HorizontalAlignment = HorizontalAlignment.Center };
                var barStack = new StackPanel();
                barStack.Children.Add(chevron);
                barStack.Children.Add(label);
                var bar = new Border
                {
                    Width = 30, BorderThickness = new Thickness(1, 0, 0, 0), Cursor = Cursors.Hand, Child = barStack,
                    ToolTip = "Family types: show or hide the list of this family's types. Click a type to see its parameters",
                };
                bar.SetResourceReference(Border.BackgroundProperty, "bCard");
                bar.SetResourceReference(Border.BorderBrushProperty, "bEdge");
                bar.MouseEnter += (a, e) => bar.SetResourceReference(Border.BackgroundProperty, "bHover");
                bar.MouseLeave += (a, e) => bar.SetResourceReference(Border.BackgroundProperty, "bCard");
                Grid.SetColumn(bar, 1);
                outer.Children.Add(bar);

                bool open = false;
                bar.MouseLeftButtonUp += (a, e) =>
                {
                    open = !open;
                    chevron.Text = open ? "\uE76B" : "\uE76C";
                    var time = TimeSpan.FromMilliseconds(220);
                    var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                    slide.BeginAnimation(FrameworkElement.WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(open ? ListWidth : 0, time) { EasingFunction = ease });
                    // the window grows to the right by the same amount, and shrinks back
                    double target = Math.Max(win.MinWidth, win.ActualWidth + (open ? ListWidth : -ListWidth));
                    var grow = new System.Windows.Media.Animation.DoubleAnimation(win.ActualWidth, target, time) { EasingFunction = ease, FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
                    grow.Completed += (x, y) => win.Width = target;
                    win.BeginAnimation(FrameworkElement.WidthProperty, grow);
                    e.Handled = true;
                };
            }

            var foot = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            TextBlock source = FcChrome.Text("Read from the family file, as it was published.", "bMuted", 11.5);
            source.VerticalAlignment = VerticalAlignment.Center;
            foot.Children.Add(source);
            Button close = FcChrome.MakeButton(win, "Close", "BtnPrimary");
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.Click += (x, y) => win.Close();
            foot.Children.Add(close);
            Grid.SetRow(foot, 3);
            root.Children.Add(foot);
            return win;
        }

        private static void AddRows(Panel into, List<RfaParam> rows)
        {
            bool shade = false;
            foreach (RfaParam p in rows)
            {
                var line = new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54, GridUnitType.Star) });
                TextBlock name = FcChrome.Text(p.Name, "bMuted");
                name.Margin = new Thickness(9, 5, 10, 5);
                name.ToolTip = string.IsNullOrEmpty(p.Kind) ? p.Source : p.Kind + (string.IsNullOrEmpty(p.Source) ? "" : "  (" + p.Source + ")");
                line.Children.Add(name);
                TextBlock value = FcChrome.Text(p.Shown, null, 13, true);
                value.Margin = new Thickness(0, 5, 9, 5);
                Grid.SetColumn(value, 1);
                line.Children.Add(value);
                var back = new Border { CornerRadius = new CornerRadius(3), Child = line };
                if (shade) back.SetResourceReference(Border.BackgroundProperty, "bChip");
                shade = !shade;
                into.Children.Add(back);
            }
        }

        /// <summary>How wide a type's button is where the types sit side by side in columns: room for the image and a name.</summary>
        public static double TypeWidth() { return 196 + ListImageSize; }

        /// <summary>A type's button face: its 2D image on a white plate to the left when it has one, then its name.</summary>
        public static FrameworkElement TypeFace(string type, ImageSource picture)
        {
            var name = new TextBlock { Text = type, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            if (picture == null) return name;
            var face = new Grid();
            face.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            face.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var image = new Image { Source = picture, Stretch = Stretch.Uniform, Width = ListImageSize, Height = ListImageSize };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            face.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(3), Padding = new Thickness(1), Margin = new Thickness(0, 0, 8, 0), Child = image });
            Grid.SetColumn(name, 1);
            face.Children.Add(name);
            return face;
        }

        /// <summary>
        /// The types of a family as buttons, one a line; a click opens that type's parameters. With the family's record,
        /// each type that has a 2D image (Family Harvester's) shows it to the left of its name.
        /// </summary>
        public static void FillTypes(Panel into, Window win, FcOwner owner, string family, string fullPath, IList<string> types, FamilyRecord record = null, Action<string> onPick = null)
        {
            into.Children.Clear();
            string root = FcThumbs.RootOf(fullPath, record);
            foreach (string t in types ?? new List<string>())
            {
                string type = t;
                ImageSource picture = record == null ? null : FcThumbs.TypeImage(root, record.Id, type);
                var b = new Button
                {
                    Content = TypeFace(type, picture), HorizontalContentAlignment = picture == null ? HorizontalAlignment.Left : HorizontalAlignment.Stretch,
                    Padding = picture == null ? new Thickness(10, 6, 10, 6) : new Thickness(4, 2, 10, 2), Margin = new Thickness(0, 0, into is WrapPanel ? 4 : 0, 4),
                    Width = into is WrapPanel ? TypeWidth() : double.NaN,
                    ToolTip = type + "\nClick for this type's parameters and their values",
                };
                b.Style = win.TryFindResource("Btn") as Style;
                b.Tag = type;
                b.Click += (x, y) => { if (onPick != null) onPick(type); else Show(owner, family, fullPath, type, record); };
                into.Children.Add(b);
            }
        }
    }

    /// <summary>What the docked catalogue's family dialog is shown: one family and where it stands in the project.</summary>
    public sealed class FcFamilyView
    {
        public FamilyRecord Record;
        public string FullPath;
        public ImageSource Image;
        public bool InProject;
        public bool Loadable = true;
        /// <summary>Why it cannot be loaded, when it cannot.</summary>
        public string Blocked;
        public Action<bool> Load;       // true: and start placing it
        public Action Update;
    }

    /// <summary>The docked catalogue's family dialog: the picture and the details on the left, the types at the side in columns, and the load buttons at the bottom.</summary>
    public static class FcFamilyDialog
    {
        /// <summary>The splitter's look: a one-pixel line down the middle of a wider strip to grab.</summary>
        private static ControlTemplate SplitTemplate()
        {
            var strip = new FrameworkElementFactory(typeof(Border));
            strip.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var line = new FrameworkElementFactory(typeof(Border));
            line.SetValue(FrameworkElement.WidthProperty, 1.0);
            line.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            line.SetResourceReference(Border.BackgroundProperty, "bEdge");
            strip.AppendChild(line);
            return new ControlTemplate(typeof(GridSplitter)) { VisualTree = strip };
        }

        public static void Show(FcOwner owner, FcFamilyView view)
        {
            Build(owner, view).ShowDialog();
        }

        public static Window Build(FcOwner owner, FcFamilyView view)
        {
            FamilyRecord r = view.Record;
            List<string> types = r.Types ?? new List<string>();
            // the family on the left; its types at the side, in as many columns as show them all without scrolling (three at most)
            // The window opens no taller than it needs and can be stretched; the line between the two sides can be dragged.
            const int Left = 320, RowsAColumn = 8;
            int typeColumns = types.Count == 0 ? 0 : Math.Min(3, (types.Count + RowsAColumn - 1) / RowsAColumn);
            Border body;
            Window win = FcChrome.Shell(owner, r.Name, Left + (typeColumns == 0 ? 60 : 7 + typeColumns * (FcTypeDialog.TypeWidth() + 4) + 40), 0, out body);
            FcChrome.Stretchy(win, 420, 380);
            FcChrome.FitThenFree(win, body, 760);
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = typeColumns == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(Left), MinWidth = 220 });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = typeColumns == 0 ? new GridLength(0) : new GridLength(7) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = typeColumns == 0 ? new GridLength(0) : new GridLength(1, GridUnitType.Star), MinWidth = typeColumns == 0 ? 0 : 150 });
            body.Child = root;

            var panel = new StackPanel { Margin = new Thickness(18, 16, 14, 16) };
            root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

            var picture = new Grid { Height = 170 };
            var plate = new Border { CornerRadius = new CornerRadius(7) };
            plate.SetResourceReference(Border.BackgroundProperty, "bThumb");
            picture.Children.Add(plate);
            if (view.Image != null)
            {
                var image = new Image { Source = view.Image, Stretch = Stretch.Uniform, Margin = new Thickness(10) };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                picture.Children.Add(image);
            }
            else picture.Children.Add(new TextBlock { Text = "No preview", Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0xA0)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            if (view.InProject)
            {
                var tag = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
                tag.SetResourceReference(Border.BackgroundProperty, "bGreen");
                tag.Child = new TextBlock { Text = "Already in project", Foreground = Brushes.White, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
                picture.Children.Add(tag);
            }
            panel.Children.Add(picture);

            TextBlock name = FcChrome.Text(r.Name, null, 17, true);
            name.FontWeight = FontWeights.Bold;
            name.Margin = new Thickness(0, 12, 0, 2);
            panel.Children.Add(name);
            panel.Children.Add(FcChrome.Text(FcCore.DisciplineOf(r) + "  /  " + FcCore.CategoryOf(r), "bMuted"));
            if (!string.IsNullOrWhiteSpace(r.Description))
            {
                TextBlock description = FcChrome.Text(r.Description.Trim(), null);
                description.Margin = new Thickness(0, 10, 0, 0);
                panel.Children.Add(description);
            }

            panel.Children.Add(FcChrome.Caption("DETAILS"));
            var facts = new Grid();
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int year = FcCore.YearOf(r);
            DateTime when = FcCore.PublishedOf(r);
            var lines = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Built in", year > 0 ? "Revit " + year : "Revit ?"),
                new KeyValuePair<string, string>("Version", r.Version ?? ""),
                new KeyValuePair<string, string>("Group", FcCore.GroupOf(r)),
                new KeyValuePair<string, string>("Published", (when == DateTime.MinValue ? "" : when.ToLocalTime().ToString("d MMM yyyy HH:mm")) + (string.IsNullOrEmpty(r.PublishedBy) ? "" : "  by " + r.PublishedBy)),
                new KeyValuePair<string, string>("Size", (r.SizeBytes / 1048576.0).ToString("0.0") + " MB"),
                new KeyValuePair<string, string>("Tags", r.Tags == null || r.Tags.Count == 0 ? "none" : string.Join(", ", r.Tags)),
            };
            foreach (KeyValuePair<string, string> line in lines)
            {
                facts.RowDefinitions.Add(new RowDefinition());
                TextBlock k = FcChrome.Text(line.Key, "bMuted");
                k.Margin = new Thickness(0, 3, 14, 3);
                Grid.SetRow(k, facts.RowDefinitions.Count - 1);
                facts.Children.Add(k);
                TextBlock v = FcChrome.Text(line.Value, null);
                v.Margin = new Thickness(0, 3, 0, 3);
                Grid.SetRow(v, facts.RowDefinitions.Count - 1);
                Grid.SetColumn(v, 1);
                facts.Children.Add(v);
            }
            panel.Children.Add(facts);

            if (typeColumns > 0)
            {
                var side = new Grid { Margin = new Thickness(6, 16, 10, 10) };
                side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                TextBlock caption = FcChrome.Caption("TYPES (" + types.Count + ")");
                caption.Margin = new Thickness(0, 0, 0, 7);
                side.Children.Add(caption);
                // side by side in as many columns as the width takes; Ctrl + wheel over them sizes their images
                var typePanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Top };
                FcTypeDialog.FillTypes(typePanel, win, owner.Over(win), r.Name, view.FullPath, types, r);
                side.ToolTip = null;
                side.Background = Brushes.Transparent;
                side.PreviewMouseWheel += (a, e) =>
                {
                    if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
                    FcTypeDialog.ListImageSize = Math.Max(20, Math.Min(160, FcTypeDialog.ListImageSize + (e.Delta > 0 ? 8 : -8)));
                    FcTypeDialog.FillTypes(typePanel, win, owner.Over(win), r.Name, view.FullPath, types, r);
                    e.Handled = true;
                };
                var typeScroll = new ScrollViewer { Content = typePanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                Grid.SetRow(typeScroll, 1);
                side.Children.Add(typeScroll);
                Grid.SetColumn(side, 2);
                root.Children.Add(side);
                // the middle line: drag it left or right
                var split = new GridSplitter
                {
                    Width = 7, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                    Background = Brushes.Transparent, Cursor = Cursors.SizeWE, Focusable = false, ToolTip = "Drag to make either side wider",
                    Template = SplitTemplate(),
                };
                Grid.SetColumn(split, 1);
                root.Children.Add(split);
            }

            // ---- the foot: bring it in ----
            var foot = new Border { Padding = new Thickness(18, 12, 18, 14), BorderThickness = new Thickness(0, 1, 0, 0) };
            foot.SetResourceReference(Border.BackgroundProperty, "bCard");
            foot.SetResourceReference(Border.BorderBrushProperty, "bEdge");
            Grid.SetRow(foot, 1);
            Grid.SetColumnSpan(foot, 3);
            root.Children.Add(foot);
            var actions = new StackPanel();
            foot.Child = actions;
            if (!view.Loadable)
            {
                actions.Children.Add(FcChrome.Text(view.Blocked ?? "This family cannot be loaded here.", "bOrange"));
            }
            else if (view.InProject)
            {
                TextBlock told = FcChrome.Text("This family is already in the project.", "bMuted");
                told.Margin = new Thickness(0, 0, 0, 8);
                actions.Children.Add(told);
                Button update = FcChrome.Orange(win, "Update already loaded family");
                update.ToolTip = "Reload the project's family from this one. You are asked first.";
                update.Click += (a, b) => { win.Close(); view.Update?.Invoke(); };
                actions.Children.Add(update);
            }
            else
            {
                Button place = FcChrome.MakeButton(win, "Load and place", "BtnPrimary");
                place.Padding = new Thickness(12, 9, 12, 9);
                place.ToolTip = "Load the family into this project and start placing it";
                place.Click += (a, b) => { win.Close(); view.Load?.Invoke(true); };
                actions.Children.Add(place);
                Button load = FcChrome.MakeButton(win, "Load into project", "Btn");
                load.Margin = new Thickness(0, 6, 0, 0);
                load.ToolTip = "Load the family into this project";
                load.Click += (a, b) => { win.Close(); view.Load?.Invoke(false); };
                actions.Children.Add(load);
            }
            return win;
        }
    }

    /// <summary>The Request content button.</summary>
    public static class FcRequestUi
    {
        public const string Tip = "Ask for a family the library does not have. Fill in the form (what it is, its datasheet and its symbol) and an email to "
                                  + FcRequest.To + " opens with the request attached, ready to send";

        /// <summary>
        /// Opens the request form. A PC without it (it comes with the Revit Family Recipes app) gets the checklist email instead.
        /// </summary>
        public static async void Start(string theme, Action<string, bool> status)
        {
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            Action<string, bool> say = (text, bad) => ui.BeginInvoke(new Action(() => status(text, bad)));
            try
            {
                if (!FcRequestForm.Installed)
                {
                    Checklist(say);
                    return;
                }
                if (FcRequestForm.IsOpen)
                {
                    say("The request form is already open.", false);
                    return;
                }
                FcCore.Log("request content: form opened");
                say("Fill in the request form. An email opens when it is complete.", false);
                FcRequestResult result = await FcRequestForm.OpenAsync(FcRequest.To, theme);
                FcCore.Log("request content: " + (result.Sent ? "made " + result.File + (result.EmailDraft.Length > 0 ? ", email opened" : ", no email") : "form closed, nothing sent"));
                if (!result.Sent) say("No request made.", false);
                else if (result.EmailDraft.Length > 0) say(result.Family + ": the request is in the email that opened. Press Send there to finish.", false);
                else say(result.Family + ": no email opened. Send this file to " + FcRequest.To + ": " + result.File, true);
            }
            catch (Exception err)
            {
                FcCore.Log("request content: " + err);
                Checklist(say);
            }
        }

        private static void Checklist(Action<string, bool> say)
        {
            string trouble;
            if (Open(out trouble)) say("The request form is not on this PC, so a new email is open instead: fill in the checklist, attach the datasheet and send it.", false);
            else say(trouble, true);
        }

        /// <summary>Opens a new email in the user's mail program. False, with why, when Windows has none to open.</summary>
        public static bool Open(out string problem)
        {
            problem = null;
            try
            {
                Process.Start(new ProcessStartInfo(FcRequest.Mailto()) { UseShellExecute = true });
                FcCore.Log("request content: mail opened");
                return true;
            }
            catch (Exception err)
            {
                FcCore.Log("request content: " + err.Message);
                problem = "No mail program opened. Send your request to " + FcRequest.To + ".";
                return false;
            }
        }
    }
}
