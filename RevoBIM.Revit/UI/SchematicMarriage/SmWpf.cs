using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevoBIM.Helpers;
using RevoBIM.Tools.SchematicMarriage;

namespace RevoBIM.UI.SchematicMarriage
{
    /// <summary>
    /// Dark and light palettes (port of the palette half of sm_wpf.py). Theme.xaml holds every brush with its dark value;
    /// Apply writes the chosen palette onto an element's own resources, which WPF looks in before a merged dictionary,
    /// so every DynamicResource re-resolves live. Dark is Revit's own dark UI (house values).
    /// </summary>
    public static class SmTheme
    {
        public static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "BgBrush", "#353C4A" }, { "CardBrush", "#3C4454" }, { "FieldBrush", "#2D3441" },
            { "BarBrush", "#222933" }, { "HeadBrush", "#323C48" }, { "EdgeBrush", "#515C6B" },
            { "FrameBrush", "#515C6B" }, { "TextBrush", "#EEF0F4" }, { "MutedBrush", "#A4AAB1" },
            { "BlueBrush", "#5AAEEB" }, { "OrangeBrush", "#E8912D" }, { "GreenBrush", "#3FA75A" },
            { "GreenHoverBrush", "#4EC06D" }, { "RedBrush", "#D9534F" }, { "SelBrush", "#3A7392" },
            { "HoverBrush", "#444E5E" }, { "RowAltBrush", "#404858" }, { "OnAccentBrush", "#FFFFFF" },
            { "HoverOverlayBrush", "#1EFFFFFF" }, { "DisabledBrush", "#4A5263" }, { "ScrollBrush", "#5A6475" },
            { "OrangeSoftBrush", "#4E4538" }, { "BlueSoftBrush", "#34495E" },
        };

        public static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "BgBrush", "#F3F3F5" }, { "CardBrush", "#FFFFFF" }, { "FieldBrush", "#FAFAFB" },
            { "BarBrush", "#E7E7EB" }, { "HeadBrush", "#EDEDF1" }, { "EdgeBrush", "#CDCDD3" }, { "FrameBrush", "#B8B8C0" },
            { "TextBrush", "#1F1F23" }, { "MutedBrush", "#6B6B73" }, { "BlueBrush", "#1B72BE" },
            { "OrangeBrush", "#B96A12" }, { "GreenBrush", "#2E8546" }, { "GreenHoverBrush", "#379C53" },
            { "RedBrush", "#C0392B" }, { "SelBrush", "#CFE3F6" }, { "HoverBrush", "#ECEFF3" },
            { "RowAltBrush", "#F6F7F9" }, { "OnAccentBrush", "#FFFFFF" }, { "HoverOverlayBrush", "#14000000" },
            { "DisabledBrush", "#D0D0D6" }, { "ScrollBrush", "#C4C4CC" }, { "OrangeSoftBrush", "#F8E9D6" },
            { "BlueSoftBrush", "#DCEAF7" },
        };

        private static readonly Dictionary<string, SolidColorBrush> Cache = new Dictionary<string, SolidColorBrush>();

        public static SolidColorBrush Make(string hex)
        {
            SolidColorBrush got;
            if (Cache.TryGetValue(hex, out got)) return got;
            try
            {
                got = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            }
            catch (Exception)
            {
                got = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
            }
            got.Freeze();
            Cache[hex] = got;
            return got;
        }

        public static void Apply(ResourceDictionary resources, string mode)
        {
            foreach (KeyValuePair<string, string> entry in mode == "light" ? Light : Dark)
            {
                try
                {
                    resources[entry.Key] = Make(entry.Value);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>dark / light: a fixed setting, or Revit's canvas when following (dark when unreadable).</summary>
        public static string Resolve(string setting)
        {
            if (setting == "dark" || setting == "light") return setting;
            return RevoChrome.ResolveTheme("follow", ChromeConfig.CanvasIsDark());
        }
    }

    /// <summary>Run fn once, ms after the last poke.</summary>
    public sealed class Debounce
    {
        private readonly DispatcherTimer timer;
        private readonly Action fn;
        private readonly Action<string> onError;

        public Debounce(int ms, Action fn, Action<string> onError = null)
        {
            this.fn = fn;
            this.onError = onError;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, a) =>
            {
                timer.Stop();
                try
                {
                    this.fn();
                }
                catch (Exception ex)
                {
                    if (this.onError != null) this.onError(ex.ToString());
                }
            };
        }

        public void Poke()
        {
            timer.Stop();
            timer.Start();
        }

        public void Stop()
        {
            try
            {
                timer.Stop();
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// A short animation driven by CompositionTarget.Rendering - WPF's own once-per-frame callback, in step with the
    /// screen - rather than a DispatcherTimer, which drifts against the refresh and stutters. step(e) gets e from 0 to 1
    /// (ease-out cubic unless Ease is false), then done() runs. The clock starts on the first rendered frame, so the time
    /// spent building the animation never shows up as a jump; a slow frame (Revit busy) advances at most 34 ms.
    /// </summary>
    public sealed class Tween
    {
        private const double MaxFrameMs = 34.0;
        private readonly double ms;
        private readonly Action<double> step;
        private readonly Action done;
        private readonly Action firstFrame;
        public bool Ease = true;
        private bool started;
        private double elapsed;
        private double last = double.NaN;
        public bool Running;

        public Tween(double ms, Action<double> step, Action done = null, Action firstFrame = null)
        {
            this.ms = ms;
            this.step = step;
            this.done = done;
            this.firstFrame = firstFrame;
        }

        public void Start()
        {
            started = false;
            elapsed = 0;
            last = double.NaN;
            if (!Running)
            {
                Running = true;
                CompositionTarget.Rendering += Tick;
            }
        }

        public void Stop()
        {
            if (!Running) return;
            Running = false;
            try
            {
                CompositionTarget.Rendering -= Tick;
            }
            catch (Exception)
            {
            }
        }

        private void Tick(object sender, EventArgs args)
        {
            if (!Running) return;
            double now;
            var re = args as RenderingEventArgs;
            if (re != null) now = re.RenderingTime.TotalMilliseconds;
            else now = System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (!double.IsNaN(last) && now <= last) return;         // Rendering can fire twice for one frame
            if (!started)
            {
                started = true;
                if (firstFrame != null)
                {
                    try
                    {
                        firstFrame();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            else elapsed += Math.Min(now - last, MaxFrameMs);
            last = now;
            double t = Math.Min(1.0, elapsed / ms);
            double e = Ease ? 1.0 - Math.Pow(1.0 - t, 3) : t;
            try
            {
                step(e);
            }
            catch (Exception)
            {
                t = 1.0;
            }
            if (t >= 1.0)
            {
                Stop();
                if (done != null)
                {
                    try
                    {
                        done();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }
    }

    /// <summary>Bind the row object itself and let code decide the value.</summary>
    public sealed class FuncConverter : IValueConverter
    {
        private readonly Func<object, string, object> fn;

        public FuncConverter(Func<object, string, object> fn)
        {
            this.fn = fn;
        }

        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            object outValue;
            try
            {
                outValue = fn(value, parameter as string);
            }
            catch (Exception)
            {
                outValue = null;
            }
            return outValue ?? DependencyProperty.UnsetValue;
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            return null;
        }
    }

    /// <summary>Table columns, list items, the genie and other WPF helpers (port of sm_wpf.py).</summary>
    public static class SmUi
    {
        public const string LayoutPrefix = "RevoBIM.UI.SchematicMarriage.Layouts.";
        public const string IconResource = "RevoBIM.Resources.SchematicMarriage.icon.png";
        public const string Dot = "  ·  ";

        /// <summary>Only the parked-bar bookkeeping of the shared drawer is used.</summary>
        public static readonly ChromeConfig Chrome = new ChromeConfig { LayoutPrefix = LayoutPrefix, Version = SmStore.Version };

        public static object LoadXaml(string name)
        {
            return XamlReader.Parse(ThemedWindow.ReadResource(LayoutPrefix + name));
        }

        private static Binding Bind(IValueConverter conv, string key)
        {
            return new Binding(".") { Converter = conv, ConverterParameter = key };
        }

        /// <summary>A live header element: name above a keyword filter box.</summary>
        public static StackPanel HeaderWithFilter(string title, string brushKey, TextChangedEventHandler onChanged, bool filters, out TextBox box)
        {
            var panel = new StackPanel();
            var label = new TextBlock { Text = title };
            if (!string.IsNullOrEmpty(brushKey)) label.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            panel.Children.Add(label);
            box = null;
            if (filters)
            {
                box = new TextBox
                {
                    Tag = "filter",
                    FontWeight = FontWeights.Normal,
                    FontSize = 11,
                    MinHeight = 22,
                    Padding = new Thickness(4, 1, 4, 1),
                    Margin = new Thickness(0, 4, 0, 0),
                };
                if (onChanged != null) box.TextChanged += onChanged;
                panel.Children.Add(box);
            }
            return panel;
        }

        /// <summary>
        /// A TextBlock style whose foreground is baseValue (a Binding or a DynamicResourceExtension) but turns white while
        /// the row / item it sits in is selected - coloured and muted text is under 2.5:1 on Revit's selection blue.
        /// The colour goes in a Setter, not set locally, so the trigger can win.
        /// </summary>
        public static Style SelectedAwareStyle(Type ancestorType, object baseValue)
        {
            var st = new Style(typeof(TextBlock));
            st.Setters.Add(new Setter(TextBlock.ForegroundProperty, baseValue));
            var dt = new DataTrigger
            {
                Binding = new Binding("IsSelected") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, ancestorType, 1) },
                Value = true,
            };
            dt.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("OnAccentBrush")));
            st.Triggers.Add(dt);
            return st;
        }

        /// <summary>Show the cell's tooltip only when its text does not fit.</summary>
        private static void OnlyWhenTrimmed(object sender, ToolTipEventArgs args)
        {
            try
            {
                var tb = (TextBlock)sender;
                tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (tb.DesiredSize.Width <= tb.ActualWidth + 0.5) args.Handled = true;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Tooltip content that wraps instead of running off the screen.</summary>
        public static TextBlock TipBlock(string text)
        {
            return new TextBlock { Text = text ?? "", TextWrapping = TextWrapping.Wrap, MaxWidth = 560 };
        }

        public static DataGridTemplateColumn TextColumn(object header, string key, IValueConverter textConv, double star, double minWidth,
                                                        IValueConverter brushConv = null, bool bold = false, IValueConverter tipConv = null)
        {
            var col = new DataGridTemplateColumn
            {
                Header = header,
                SortMemberPath = key,
                Width = new DataGridLength(star, DataGridLengthUnitType.Star),
                MinWidth = minWidth,
            };
            var f = new FrameworkElementFactory(typeof(TextBlock));
            f.SetBinding(TextBlock.TextProperty, Bind(textConv, key));
            if (brushConv != null) f.SetValue(FrameworkElement.StyleProperty, SelectedAwareStyle(typeof(DataGridRow), Bind(brushConv, key)));
            f.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 6, 0));
            f.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            f.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            if (bold) f.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            if (tipConv != null)
            {
                // full description underneath the cell, only when the cell is cut short
                f.SetBinding(FrameworkElement.ToolTipProperty, Bind(tipConv, key));
                f.SetValue(ToolTipService.PlacementProperty, PlacementMode.Bottom);
                f.SetValue(ToolTipService.InitialShowDelayProperty, 350);
                f.SetValue(ToolTipService.ShowDurationProperty, 30000);
                f.AddHandler(FrameworkElement.ToolTipOpeningEvent, new ToolTipEventHandler(OnlyWhenTrimmed));
            }
            col.CellTemplate = new DataTemplate { VisualTree = f };
            return col;
        }

        public static DataGridTemplateColumn ButtonColumn(object header, string key, IValueConverter textConv, RoutedEventHandler onClick,
                                                          double star, double minWidth, IValueConverter brushConv, IValueConverter bgConv,
                                                          IValueConverter borderConv)
        {
            var col = new DataGridTemplateColumn
            {
                Header = header,
                SortMemberPath = key,
                Width = new DataGridLength(star, DataGridLengthUnitType.Star),
                MinWidth = minWidth,
            };
            var f = new FrameworkElementFactory(typeof(Button));
            f.SetResourceReference(FrameworkElement.StyleProperty, "CellBtn");
            f.SetBinding(ContentControl.ContentProperty, Bind(textConv, key));
            if (brushConv != null) f.SetBinding(Control.ForegroundProperty, Bind(brushConv, key));
            if (bgConv != null) f.SetBinding(Control.BackgroundProperty, Bind(bgConv, key));
            if (borderConv != null) f.SetBinding(Control.BorderBrushProperty, Bind(borderConv, key));
            f.AddHandler(ButtonBase.ClickEvent, onClick);
            col.CellTemplate = new DataTemplate { VisualTree = f };
            return col;
        }

        public static ListSortDirection SortDirection(bool descending)
        {
            return descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        }

        public static ListBoxItem ListItem(string text, string note, object tag, bool muted = false)
        {
            var item = new ListBoxItem();
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            var t = new TextBlock { Text = text };
            if (muted) t.Style = SelectedAwareStyle(typeof(ListBoxItem), new DynamicResourceExtension("MutedBrush"));
            panel.Children.Add(t);
            if (!string.IsNullOrEmpty(note))
            {
                var n = new TextBlock
                {
                    Text = "   " + note,
                    FontSize = 11,
                    Style = SelectedAwareStyle(typeof(ListBoxItem), new DynamicResourceExtension("MutedBrush")),
                };
                panel.Children.Add(n);
            }
            item.Content = panel;
            item.Tag = tag;
            return item;
        }

        public static T Ancestor<T>(object start) where T : DependencyObject
        {
            var dep = start as DependencyObject;
            while (dep != null)
            {
                var hit = dep as T;
                if (hit != null) return hit;
                try
                {
                    dep = dep is Visual || dep is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(dep) : LogicalTreeHelper.GetParent(dep);
                }
                catch (Exception)
                {
                    dep = null;
                }
            }
            return null;
        }

        /// <summary>Let WPF repaint. Only ever called BETWEEN transactions.</summary>
        public static void DoEvents()
        {
            SmRevit.DoEvents();
        }

        private static double Smooth(double p)
        {
            p = Math.Max(0.0, Math.Min(1.0, p));
            return p * p * p * (p * (p * 6.0 - 15.0) + 10.0);
        }

        private static void DeviceScale(Visual v, out double sx, out double sy)
        {
            sx = 1.0;
            sy = 1.0;
            PresentationSource src = PresentationSource.FromVisual(v);
            if (src != null && src.CompositionTarget != null)
            {
                Matrix m = src.CompositionTarget.TransformToDevice;
                if (m.M11 != 0) sx = m.M11;
                if (m.M22 != 0) sy = m.M22;
            }
        }

        /// <summary>
        /// Mac-style "minimise to the dock": snapshot the window, cut it into horizontal strips, and pour them into the
        /// point (tx, ty) - the bottom strips narrow and move first, the top ones follow, so it funnels down like the genie
        /// effect. reverse plays it backwards: the window pours OUT of (tx, ty). Every strip is laid out once at full size
        /// and only its MatrixTransform changes per frame. Any failure just calls done().
        /// </summary>
        public static void Genie(Window win, double tx, double ty, Action done, Window owner = null, double ms = 600.0, int strips = 56, bool reverse = false)
        {
            try
            {
                double W = win.ActualWidth, H = win.ActualHeight;
                double L = win.Left, T = win.Top;
                double sx, sy;
                DeviceScale(win, out sx, out sy);
                int pw = (int)Math.Round(W * sx), ph = (int)Math.Round(H * sy);
                var rtb = new RenderTargetBitmap(pw, ph, 96.0 * sx, 96.0 * sy, PixelFormats.Pbgra32);
                rtb.Render((Visual)win.Content);
                rtb.Freeze();

                double ox = Math.Min(L, tx - 30.0);
                double oy = Math.Min(T, ty - 30.0);
                double ow = Math.Max(L + W, tx + 30.0) - ox;
                double oh = Math.Max(T + H, ty + 30.0) - oy;
                var over = new Window
                {
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    UseLayoutRounding = false,
                    SnapsToDevicePixels = false,
                    Left = ox,
                    Top = oy,
                    Width = ow,
                    Height = oh,
                };
                if (owner != null) over.Owner = owner;
                var canvas = new Canvas();
                over.Content = canvas;

                int n = Math.Max(8, strips);
                double sh = H / n;
                var parts = new List<KeyValuePair<MatrixTransform, double>>();
                for (int i = 0; i < n; i++)
                {
                    int yPx = (int)Math.Round(i * sh * sy);
                    int hPx = Math.Max(1, Math.Min(ph - yPx, (int)Math.Round((i + 1) * sh * sy) - yPx));
                    if (yPx >= ph) break;
                    var img = new Image
                    {
                        Source = new CroppedBitmap(rtb, new Int32Rect(0, yPx, pw, hPx)),
                        Stretch = Stretch.Fill,
                        Width = W,                 // laid out once at full size ...
                        Height = sh + 0.8,         // ... with a hair of overlap to hide seams
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Linear);
                    var mt = new MatrixTransform();
                    img.RenderTransform = mt;      // ... and only this changes per frame
                    canvas.Children.Add(img);
                    parts.Add(new KeyValuePair<MatrixTransform, double>(mt, T + i * sh - oy));
                }
                int count = parts.Count;
                double cx0 = L + W / 2.0 - ox;
                double txl = tx - ox, tyl = ty - oy;
                const double endW = 22.0;
                double minHs = Math.Min(1.0, 1.4 / Math.Max(sh, 1.0));   // a strip never thinner than ~1.4px (no shimmer)
                const double lag = 0.45;                                  // top strip starts this much later than the bottom one

                Action<double> place = t =>
                {
                    for (int i = 0; i < count; i++)
                    {
                        double y0 = parts[i].Value;
                        double delay = lag * (1.0 - (double)(i + 1) / count);
                        double p = Math.Max(0.0, Math.Min(1.0, (t - delay) / (1.0 - lag)));
                        double pe = Smooth(p);
                        double pwe = Smooth(Math.Min(1.0, p * 1.6));      // narrowing leads the fall
                        double width = W + (endW - W) * pwe;
                        double cx = cx0 + (txl - cx0) * pwe;
                        double y = y0 + (tyl - y0) * pe;
                        double hs = Math.Max(minHs, 1.0 - 0.92 * pe);
                        parts[i].Key.Matrix = new Matrix(width / W, 0.0, 0.0, hs, cx - width / 2.0, y);
                    }
                    // long, soft fade so the last few frames are already nearly invisible
                    canvas.Opacity = t < 0.62 ? 1.0 : Math.Max(0.0, 1.0 - Smooth((t - 0.62) / 0.38));
                };

                place(reverse ? 1.0 : 0.0);
                over.Show();

                Action closeOverlay = () =>
                {
                    try
                    {
                        over.Close();
                    }
                    catch (Exception)
                    {
                    }
                };
                var tw = new Tween(ms, e => place(reverse ? 1.0 - e : e), () =>
                {
                    if (reverse)
                    {
                        // real window in first, overlay away only after that frame has been drawn
                        win.Opacity = 1.0;
                        win.Dispatcher.BeginInvoke(DispatcherPriority.Background, closeOverlay);
                    }
                    else closeOverlay();
                    done();
                }, () =>
                {
                    // hide the real window only once the overlay has painted a frame, so there is never a blink
                    if (!reverse) win.Opacity = 0.0;
                });
                tw.Ease = false;                   // strips carry their own easing
                tw.Start();
                over.Tag = tw;                     // keep it alive until it ends
            }
            catch (Exception)
            {
                try
                {
                    win.Opacity = 1.0;
                }
                catch (Exception)
                {
                }
                done();
            }
        }
    }

    /// <summary>
    /// A TextBox that shows the chosen item and, as you type, a drop-down of the entries narrowed to every word typed.
    /// Down / Up move, Enter or a click picks, Escape or leaving the box puts the current choice back. The list and its
    /// items are not focusable, so clicking one never takes focus from the box - the pick is made from the click itself.
    /// </summary>
    public sealed class SearchPick
    {
        private const int Limit = 400;
        private readonly TextBox box;
        private readonly Popup popup;
        private readonly ListBox lst;
        private readonly Func<SmRevit.CategoryEntry, bool> onPick;
        private List<SmRevit.CategoryEntry> entries = new List<SmRevit.CategoryEntry>();
        private List<SmRevit.CategoryEntry> shown = new List<SmRevit.CategoryEntry>();
        private string curId = "", curName = "";
        private bool quiet, skipFocus;

        public SearchPick(TextBox box, Popup popup, ListBox lst, Func<SmRevit.CategoryEntry, bool> onPick)
        {
            this.box = box;
            this.popup = popup;
            this.lst = lst;
            this.onPick = onPick;
            box.TextChanged += (s, a) =>
            {
                if (quiet || !box.IsKeyboardFocused) return;
                Open(Typed());
            };
            box.PreviewKeyDown += OnKey;
            box.GotKeyboardFocus += (s, a) =>
            {
                if (skipFocus)          // focus coming back after a pick's own prompt
                {
                    skipFocus = false;
                    return;
                }
                Open(Typed());
                try
                {
                    box.SelectAll();
                }
                catch (Exception)
                {
                }
            };
            box.PreviewMouseLeftButtonUp += (s, a) =>
            {
                if (!popup.IsOpen && box.IsEnabled) Open(Typed());
            };
            box.LostKeyboardFocus += (s, a) => Revert();
            lst.PreviewMouseLeftButtonUp += OnListClick;
        }

        public void SetEntries(IEnumerable<SmRevit.CategoryEntry> list)
        {
            entries = list.ToList();
            if (popup.IsOpen) Fill(Typed());
        }

        public void SetCurrent(string id, string name)
        {
            curId = id ?? "";
            curName = name ?? "";
            SetText(curName);
        }

        private void SetText(string text)
        {
            quiet = true;
            try
            {
                box.Text = text;
            }
            finally
            {
                quiet = false;
            }
        }

        private string Typed()
        {
            string text = box.Text ?? "";
            return text == curName ? "" : text;
        }

        private void Fill(string text)
        {
            lst.Items.Clear();
            shown = entries.Where(e => SmStore.MatchesKeywords(e.Name + " " + (e.Group ?? ""), text)).ToList();
            foreach (SmRevit.CategoryEntry e in shown.Take(Limit))
            {
                var bits = new List<string>();
                if (!string.IsNullOrEmpty(e.Group)) bits.Add(e.Group);
                if (e.Count > 0) bits.Add(e.Count + " elements");
                ListBoxItem item = SmUi.ListItem(e.Name, string.Join("  ·  ", bits), e.Id);
                item.Focusable = false;
                lst.Items.Add(item);
            }
            if (shown.Count == 0)
            {
                ListBoxItem item = SmUi.ListItem("Nothing matches \"" + text + "\"", "", null, true);
                item.Focusable = false;
                lst.Items.Add(item);
                return;
            }
            int index = 0;
            if (text.Length == 0)
            {
                List<SmRevit.CategoryEntry> top = shown.Take(Limit).ToList();
                for (int i = 0; i < top.Count; i++)
                    if (top[i].Id == curId) index = i;
            }
            lst.SelectedIndex = index;
            try
            {
                lst.ScrollIntoView(lst.Items[index]);
            }
            catch (Exception)
            {
            }
        }

        public void Open(string text)
        {
            Fill(text ?? "");
            popup.IsOpen = true;
        }

        public void Close()
        {
            popup.IsOpen = false;
        }

        private void OnKey(object sender, KeyEventArgs args)
        {
            Key k = args.Key;
            if (k == Key.Down || k == Key.Up)
            {
                if (!popup.IsOpen) Open(Typed());
                int n = Math.Min(shown.Count, Limit);
                if (n > 0)
                {
                    int i = lst.SelectedIndex + (k == Key.Down ? 1 : -1);
                    lst.SelectedIndex = Math.Max(0, Math.Min(n - 1, i));
                    try
                    {
                        lst.ScrollIntoView(lst.SelectedItem);
                    }
                    catch (Exception)
                    {
                    }
                }
                args.Handled = true;
            }
            else if (k == Key.Enter || k == Key.Return)
            {
                var item = popup.IsOpen ? lst.SelectedItem as ListBoxItem : null;
                if (item != null && item.Tag != null) Commit((string)item.Tag);
                args.Handled = true;
            }
            else if (k == Key.Escape)
            {
                Revert();
                args.Handled = true;
            }
        }

        private void OnListClick(object sender, MouseButtonEventArgs args)
        {
            var item = SmUi.Ancestor<ListBoxItem>(args.OriginalSource);
            if (item != null && item.Tag != null)
            {
                Commit((string)item.Tag);
                args.Handled = true;
            }
        }

        public void Revert()
        {
            Close();
            SetText(curName);
        }

        public void Commit(string id)
        {
            SmRevit.CategoryEntry entry = null;
            foreach (SmRevit.CategoryEntry e in entries)
                if (e.Id == id) entry = e;
            Close();
            if (entry == null)
            {
                Revert();
                return;
            }
            string oldId = curId, oldName = curName;
            SetCurrent(entry.Id, entry.Name);
            if (entry.Id != oldId)
            {
                skipFocus = true;
                if (!onPick(entry)) SetCurrent(oldId, oldName);
            }
        }
    }

    /// <summary>
    /// Window base: layout + Theme.xaml + palette + chrome (port of ThemedWindow in sm_wpf.py). Header drag, full
    /// screen (F11, double-click the bar), eight resize grips, the theme chip, close, and shrink to taskbar through the
    /// shared WindowDrawer (Ctrl+Shift+H; Esc, Enter or F11 reopen; double-click the parked bar).
    /// </summary>
    public class SmWindowBase
    {
        private static readonly string[] Grips = { "ThW", "ThE", "ThN", "ThS", "ThNW", "ThNE", "ThSW", "ThSE" };

        public readonly SmState State;
        public readonly Window Win;
        public readonly WindowDrawer Drawer;
        public string Mode;
        /// <summary>Bounds before full screen; null when not full screen.</summary>
        public double[] Full;
        public bool Closing;
        private readonly List<UIElement> body = new List<UIElement>();
        private ResourceDictionary menuDict;

        public SmWindowBase(SmState state, string layout)
        {
            State = state;
            Win = (Window)SmUi.LoadXaml(layout);
            Win.Resources.MergedDictionaries.Add((ResourceDictionary)SmUi.LoadXaml("Theme.xaml"));
            Mode = SmTheme.Resolve(state.Setting("theme"));
            SmTheme.Apply(Win.Resources, Mode);

            var header = N<Border>("HeaderBar");
            var inner = header.Parent as Panel;
            if (inner != null)
                foreach (UIElement child in inner.Children)
                    if (!ReferenceEquals(child, header)) body.Add(child);
            UIElement grips = null;
            var root = Win.Content as Grid;
            if (root != null && root.Children.Count > 1) grips = root.Children[1];
            if (grips != null) body.Add(grips);
            Drawer = new WindowDrawer(SmUi.Chrome, Win, header, inner, N<Button>("BtnDrawer"), N<UIElement>("DrawerDown"), N<UIElement>("DrawerUp"), grips,
                                      body.Where(b => !ReferenceEquals(b, grips)));
            WireChrome(header);
        }

        public T N<T>(string name) where T : class
        {
            object el = Win.FindName(name);
            var hit = el as T;
            if (hit == null) throw new KeyNotFoundException("XAML element not found: " + name);
            return hit;
        }

        public FrameworkElement N(string name)
        {
            return N<FrameworkElement>(name);
        }

        private void WireChrome(Border header)
        {
            try
            {
                N<TextBlock>("TxtVersion").Text = "v" + SmStore.Version;
            }
            catch (Exception)
            {
            }
            try
            {
                ThemedWindow.LoadIcon(N<Image>("HeaderIcon"), SmUi.IconResource);
            }
            catch (Exception)
            {
            }
            header.MouseLeftButtonDown += OnHeaderDown;
            N<Button>("BtnClose").Click += (s, a) => OnCloseClick();
            N<Button>("BtnFull").Click += (s, a) => ToggleFull();
            N<Button>("BtnTheme").Click += (s, a) => State.CycleTheme();
            Win.KeyDown += OnChromeKey;
            Win.Activated += (s, a) =>
            {
                // following the canvas: pick up a change made in Revit while open
                if (State.Setting("theme") == "follow" && SmTheme.Resolve("follow") != Mode) State.ApplyThemeEverywhere();
            };
            foreach (string name in Grips)
            {
                string edge = name.Substring(2);
                N<Thumb>(name).DragDelta += (s, a) => Grip(edge, a);
            }
            ShowThemeLabel();
        }

        private void OnHeaderDown(object sender, MouseButtonEventArgs args)
        {
            try
            {
                if (args.ClickCount == 2)
                {
                    if (!Drawer.OnHeaderDoubleClick()) ToggleFull();      // double-click the floating bar pulls it back up
                    return;
                }
                if (State.Runner.Busy || !Drawer.CanDrag()) return;     // DragMove is a modal loop - never mid-job
                Full = null;
                Win.DragMove();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>While a job runs the body and the other header controls go deaf, but the shrink button stays live.</summary>
        public void SetBusy(bool on)
        {
            Drawer.Busy = on;
            foreach (UIElement el in body)
            {
                try
                {
                    el.IsHitTestVisible = !on;
                }
                catch (Exception)
                {
                }
            }
            foreach (string name in new[] { "BtnClose", "BtnFull", "BtnTheme" })
            {
                try
                {
                    N<UIElement>(name).IsHitTestVisible = !on;
                }
                catch (Exception)
                {
                }
            }
        }

        protected virtual void OnCloseClick()
        {
            Close();
        }

        private void OnChromeKey(object sender, KeyEventArgs args)
        {
            Key key = args.Key == Key.System ? args.SystemKey : args.Key;
            if (Drawer.OnKey(key, RevoChrome.CtrlDown(), RevoChrome.ShiftDown()))
            {
                args.Handled = true;
                return;
            }
            if (key == Key.F11)
            {
                ToggleFull();
                args.Handled = true;
            }
        }

        private void Grip(string edge, DragDeltaEventArgs args)
        {
            try
            {
                if (Drawer.Parked || Drawer.Sliding) return;
                Window w = Win;
                Full = null;
                double dx = args.HorizontalChange, dy = args.VerticalChange;
                if (edge.Contains("E")) w.Width = Math.Max(w.MinWidth, w.Width + dx);
                if (edge.Contains("S")) w.Height = Math.Max(w.MinHeight, w.Height + dy);
                if (edge.Contains("W"))
                {
                    double nw = Math.Max(w.MinWidth, w.Width - dx);
                    w.Left = w.Left + (w.Width - nw);
                    w.Width = nw;
                }
                if (edge.Contains("N"))
                {
                    double nh = Math.Max(w.MinHeight, w.Height - dy);
                    w.Top = w.Top + (w.Height - nh);
                    w.Height = nh;
                }
            }
            catch (Exception)
            {
            }
        }

        public void ScreenArea(out double left, out double top, out double right, out double bottom)
        {
            RevoChrome.WorkArea(Win, out left, out top, out right, out bottom);
        }

        public void ToggleFull()
        {
            if (Drawer.Parked || Drawer.Sliding)
            {
                if (Drawer.Parked) Drawer.Toggle();
                return;
            }
            Window w = Win;
            if (Full != null)
            {
                double[] r = Full;
                Full = null;
                w.Left = r[0];
                w.Top = r[1];
                w.Width = r[2];
                w.Height = r[3];
                return;
            }
            Full = new[] { w.Left, w.Top, w.Width, w.Height };
            double l, t, rr, b;
            ScreenArea(out l, out t, out rr, out b);
            w.Left = l;
            w.Top = t;
            w.Width = rr - l;
            w.Height = b - t;
        }

        public void ApplyTheme()
        {
            Mode = SmTheme.Resolve(State.Setting("theme"));
            SmTheme.Apply(Win.Resources, Mode);
            ShowThemeLabel();
            AfterTheme();
        }

        protected virtual void AfterTheme()
        {
        }

        private void ShowThemeLabel()
        {
            try
            {
                N<TextBlock>("TxtTheme").Text = SmStore.ThemeLabel(State.Setting("theme"), Mode);
            }
            catch (Exception)
            {
            }
        }

        public Brush Res(string key)
        {
            return Win.Resources[key] as Brush ?? Win.TryFindResource(key) as Brush ?? Brushes.Gray;
        }

        public void SetStatus(string text, string kind)
        {
            try
            {
                var t = N<TextBlock>("TxtStatus");
                t.Text = text ?? "";
                string key = kind == "bad" ? "RedBrush" : kind == "warn" ? "OrangeBrush" : kind == "ok" ? "GreenBrush" : "MutedBrush";
                t.SetResourceReference(TextBlock.ForegroundProperty, key);
            }
            catch (Exception)
            {
            }
        }

        // ---- menus

        public ContextMenu Menu()
        {
            if (menuDict == null) menuDict = (ResourceDictionary)SmUi.LoadXaml("Theme.xaml");
            var m = new ContextMenu();
            m.Resources.MergedDictionaries.Add(menuDict);
            SmTheme.Apply(m.Resources, Mode);
            try
            {
                m.Style = menuDict[typeof(ContextMenu)] as Style;
            }
            catch (Exception)
            {
            }
            return m;
        }

        public static MenuItem MenuAdd(ContextMenu menu, string text, Action handler = null, bool enabled = true, string brushKey = null, bool bold = false)
        {
            var item = new MenuItem();
            var label = new TextBlock { Text = text };
            if (!string.IsNullOrEmpty(brushKey)) label.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            if (bold) label.FontWeight = FontWeights.SemiBold;
            item.Header = label;
            item.IsEnabled = enabled;
            if (handler != null) item.Click += (s, a) => handler();
            menu.Items.Add(item);
            return item;
        }

        public void Close()
        {
            try
            {
                Win.Close();
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>The themed prompt's answer.</summary>
    public sealed class PromptResult
    {
        public bool Ok, Alt;
        public int? Index;
        public string Text;
        public string Error;
    }

    /// <summary>The themed modal dialog (SMPrompt.xaml): message, optional list, text box, copy-able report, third button.</summary>
    public static class SmPrompt
    {
        public static PromptResult Show(SmWindowBase owner, string title, string message, string ok = "OK", string cancel = "Cancel", bool danger = false,
                                        IList<string> choices = null, int? selected = 0, string inputText = null, bool showCancel = true,
                                        string copyText = null, string alt = null)
        {
            var result = new PromptResult();
            try
            {
                var win = (Window)SmUi.LoadXaml("SMPrompt.xaml");
                win.Resources.MergedDictionaries.Add((ResourceDictionary)SmUi.LoadXaml("Theme.xaml"));
                string mode = owner != null ? owner.Mode : SmTheme.Resolve("follow");
                SmTheme.Apply(win.Resources, mode);
                Func<string, object> find = win.FindName;
                ((TextBlock)find("TxtTitle")).Text = title;
                ((TextBlock)find("TxtVersion")).Text = "v" + SmStore.Version;
                ((TextBlock)find("TxtMessage")).Text = message;
                ((TextBlock)find("TxtOk")).Text = ok;
                ((TextBlock)find("TxtCancel")).Text = cancel;
                var btnOk = (Button)find("BtnOk");
                var btnCancel = (Button)find("BtnCancel");
                if (danger) btnOk.SetResourceReference(FrameworkElement.StyleProperty, "RedBtn");
                if (!showCancel) btnCancel.Visibility = Visibility.Collapsed;
                var lst = (ListBox)find("LstChoices");
                var box = (TextBox)find("TxtInput");
                if (choices != null && choices.Count > 0)
                {
                    lst.Visibility = Visibility.Visible;
                    foreach (string c in choices)
                        lst.Items.Add(new ListBoxItem { Content = new TextBlock { Text = c ?? "", TextWrapping = TextWrapping.Wrap } });
                    if (selected != null && selected.Value >= 0 && selected.Value < choices.Count) lst.SelectedIndex = selected.Value;
                }
                if (inputText != null)
                {
                    box.Visibility = Visibility.Visible;
                    box.Text = inputText;
                }
                if (copyText != null)
                {
                    // debug report: read-only, scrollable, monospaced, with a Copy button
                    win.Width = 760;
                    box.Visibility = Visibility.Visible;
                    box.Text = copyText;
                    box.IsReadOnly = true;
                    box.AcceptsReturn = true;
                    box.Height = 360;
                    box.VerticalContentAlignment = VerticalAlignment.Top;
                    box.FontFamily = new FontFamily("Consolas");
                    box.FontSize = 11;
                    ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
                    ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
                    var copyBtn = (Button)find("BtnCopy");
                    copyBtn.Visibility = Visibility.Visible;
                    copyBtn.Click += (s, a) =>
                    {
                        try
                        {
                            Clipboard.SetText(copyText);
                            ((TextBlock)find("TxtCopy")).Text = "Copied - paste it to Claude";
                        }
                        catch (Exception ex)
                        {
                            ((TextBlock)find("TxtCopy")).Text = "Copy failed: " + ex.Message;
                        }
                    };
                }

                Action<bool> finish = okPressed =>
                {
                    result.Ok = okPressed;
                    if (okPressed && choices != null && choices.Count > 0) result.Index = lst.SelectedIndex >= 0 ? (int?)lst.SelectedIndex : null;
                    if (okPressed && inputText != null) result.Text = box.Text;
                    win.Close();
                };
                btnOk.Click += (s, a) => finish(true);
                if (!string.IsNullOrEmpty(alt))
                {
                    ((TextBlock)find("TxtAlt")).Text = alt;
                    var btnAlt = (Button)find("BtnAlt");
                    btnAlt.Visibility = Visibility.Visible;
                    btnAlt.Click += (s, a) =>
                    {
                        result.Alt = true;
                        finish(false);
                    };
                }
                btnCancel.Click += (s, a) => finish(false);

                var header = (Border)find("HeaderBar");
                var inner = header.Parent as Panel;
                var siblings = new List<UIElement>();
                if (inner != null)
                    foreach (UIElement child in inner.Children)
                        if (!ReferenceEquals(child, header)) siblings.Add(child);
                if (owner != null)
                {
                    try
                    {
                        win.Owner = owner.Win;
                    }
                    catch (Exception)
                    {
                    }
                    // centred on a parked bar it would open half off the screen
                    if (owner.Drawer.Parked) win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                }
                // after Owner, so shrinking this dialog takes its owner down too
                var drawer = new WindowDrawer(SmUi.Chrome, win, header, inner, (Button)find("BtnDrawer"), (UIElement)find("DrawerDown"),
                                              (UIElement)find("DrawerUp"), null, siblings);
                if (owner != null) drawer.SetOwner(owner.Drawer);

                win.KeyDown += (s, a) =>
                {
                    Key key = a.Key == Key.System ? a.SystemKey : a.Key;
                    if (drawer.OnKey(key, RevoChrome.CtrlDown(), RevoChrome.ShiftDown()))
                    {
                        a.Handled = true;
                        return;
                    }
                    if (key == Key.Escape) finish(false);
                    else if (copyText == null && (key == Key.Enter || key == Key.Return)) finish(true);
                };
                header.MouseLeftButtonDown += (s, a) =>
                {
                    try
                    {
                        if (a.ClickCount == 2 && drawer.OnHeaderDoubleClick()) return;
                        if (drawer.CanDrag()) win.DragMove();
                    }
                    catch (Exception)
                    {
                    }
                };
                if (inputText != null)
                    win.Loaded += (s, a) =>
                    {
                        box.Focus();
                        box.SelectAll();
                    };
                win.ShowDialog();
            }
            catch (Exception ex)
            {
                result.Error = ex.ToString();
            }
            return result;
        }

        public static PromptResult Info(SmWindowBase owner, string title, string message, IList<string> lines = null)
        {
            return Show(owner, title, message, "OK", choices: lines, selected: null, showCancel: false);
        }
    }
}
