using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using RevoBIM.Helpers;
using RevoBIM.Tools.DuctAccessoryResize;

namespace RevoBIM.UI.DuctAccessoryResize
{
    /// <summary>
    /// The tool's chrome configuration and palettes. The window, header, theme chip (Auto follows Revit's canvas, then Dark,
    /// then Light), shrink-to-taskbar drawer, full screen, grips and logo easter egg are the house chrome
    /// (Helpers\RevoChrome.cs), replacing dar_ui.py and dar_drawer.Drawer. The palettes are the pyRevit tool's own
    /// (dar_core.PALETTES, Revit's dark slate), keyed as Theme.xaml names its brushes.
    /// </summary>
    internal static class DarUi
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "BgBrush", "#3B4453" }, { "CardBrush", "#333B49" }, { "FieldBrush", "#2C3440" },
            { "BarBrush", "#222933" }, { "EdgeBrush", "#515C6B" }, { "WindowEdgeBrush", "#5C6878" },
            { "TextBrush", "#F5F5F5" }, { "MutedBrush", "#9DA5B0" }, { "BlueBrush", "#4FA3E3" },
            { "OrangeBrush", "#E8912D" }, { "GreenBrush", "#3FA75A" },
            { "GreenHoverBrush", "#4EC06D" }, { "RedBrush", "#D9534F" }, { "SelectBrush", "#2D5B80" },
            { "HoverBrush", "#414B5A" }, { "OrangeWashBrush", "#665341" },
            { "GreenWashBrush", "#365942" }, { "RedWashBrush", "#61424B" },
            { "BlueWashBrush", "#3A556F" }, { "OnAccentBrush", "#FFFFFF" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "BgBrush", "#F3F3F5" }, { "CardBrush", "#FFFFFF" }, { "FieldBrush", "#FAFAFB" },
            { "BarBrush", "#E6E6EA" }, { "EdgeBrush", "#C9C9CF" }, { "WindowEdgeBrush", "#B5B5BC" },
            { "TextBrush", "#1E1E22" }, { "MutedBrush", "#6A6A72" }, { "BlueBrush", "#1B72BE" },
            { "OrangeBrush", "#B96A12" }, { "GreenBrush", "#2E8546" },
            { "GreenHoverBrush", "#379B53" }, { "RedBrush", "#C0392B" }, { "SelectBrush", "#CFE3F5" },
            { "HoverBrush", "#ECECF0" }, { "OrangeWashBrush", "#FBEBD6" },
            { "GreenWashBrush", "#DDF1E2" }, { "RedWashBrush", "#F8DCDA" },
            { "BlueWashBrush", "#DCEAF8" }, { "OnAccentBrush", "#FFFFFF" },
        };

        public const string LayoutPrefix = "RevoBIM.UI.DuctAccessoryResize.Layouts.";
        public const string IconResource = "RevoBIM.Resources.DuctAccessoryResize.icon.png";

        /// <summary>The window's log, so the chrome's own lines land in it.</summary>
        public static DarLog Log;

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = LayoutPrefix,
            IconResource = IconResource,
            Version = DarCore.Version,
            // the settings file is shared with the pyRevit tool, which calls the canvas-following theme "auto"
            ThemeSetting = () =>
            {
                string s = DarSettings.Get("theme");
                return s == "dark" || s == "light" ? s : "follow";
            },
            SetThemeSetting = s =>
            {
                DarSettings.Set("theme", s == "dark" || s == "light" ? s : "auto");
                DarSettings.Save();
            },
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = s =>
            {
                if (Log != null) Log.Add(s);
            },
        };

        public static string ReadLayout(string file)
        {
            return ThemedWindow.ReadResource(LayoutPrefix + file);
        }

        /// <summary>One eased slide (dar_drawer.run_slide): step(progress) draws a frame, land() puts the end state in place.</summary>
        public static DispatcherTimer Slide(Action<double> step, Action land)
        {
            const double slideMs = 280.0;
            int frames = (int)Math.Round(slideMs / 15.0);
            int n = 0;
            DispatcherTimer timer = null;
            Action finish = () =>
            {
                try
                {
                    if (timer != null) timer.Stop();
                }
                catch (Exception)
                {
                }
                try
                {
                    land();
                }
                catch (Exception)
                {
                }
            };
            try
            {
                timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
                timer.Tick += (s, a) =>
                {
                    try
                    {
                        n++;
                        double progress = (double)n / frames;
                        if (progress >= 1.0)
                        {
                            finish();
                            return;
                        }
                        step(progress);
                    }
                    catch (Exception)
                    {
                        finish();
                    }
                };
                timer.Start();
            }
            catch (Exception)
            {
                timer = null;
                finish();
            }
            return timer;
        }
    }

    /// <summary>
    /// A collapsible section in the left panel (dar_drawer.SectionDrawer): the same hand-eased slide as the window drawer,
    /// on a body's height. The chevron's Tag ("shut") swaps its glyph by a style trigger; the summary shows while shut, so
    /// what was chosen stays readable.
    /// </summary>
    internal sealed class DarSection
    {
        private const string Shut = "shut";
        private readonly FrameworkElement body;
        private readonly FrameworkElement chevron;
        private readonly FrameworkElement summary;
        private readonly FrameworkElement widthOf;

        public bool IsOpen { get; private set; }
        public bool Sliding { get; private set; }

        public DarSection(FrameworkElement body, FrameworkElement chevron, FrameworkElement summary, FrameworkElement widthOf, bool isOpen)
        {
            this.body = body;
            this.chevron = chevron;
            this.summary = summary;
            this.widthOf = widthOf;
            IsOpen = isOpen;
            Show(isOpen);
        }

        private void Show(bool open)
        {
            try
            {
                body.Height = double.NaN;
                body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                chevron.Tag = open ? null : Shut;
                if (summary != null) summary.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>How tall the body wants to be, measured before it is shown.</summary>
        private double NaturalHeight()
        {
            try
            {
                body.Height = double.NaN;
                body.Visibility = Visibility.Visible;
                double width = widthOf != null ? widthOf.ActualWidth : 0.0;
                if (!(width > 0)) width = body.ActualWidth;
                if (!(width > 0)) width = double.PositiveInfinity;
                body.Measure(new Size(width, double.PositiveInfinity));
                return body.DesiredSize.Height;
            }
            catch (Exception)
            {
                return 0.0;
            }
        }

        public bool Toggle()
        {
            return IsOpen ? Close() : Open();
        }

        private bool Close()
        {
            if (Sliding || !IsOpen) return false;
            double start = body.ActualHeight;
            IsOpen = false;
            Sliding = true;
            chevron.Tag = Shut;
            body.Height = start;
            DarUi.Slide(p => body.Height = start + (0.0 - start) * RevoChrome.EaseOutCubic(p), () =>
            {
                Sliding = false;
                Show(false);
            });
            return true;
        }

        private bool Open()
        {
            if (Sliding || IsOpen) return false;
            if (summary != null) summary.Visibility = Visibility.Collapsed;
            double end = NaturalHeight();
            IsOpen = true;
            Sliding = true;
            chevron.Tag = null;
            body.Height = 0.0;
            DarUi.Slide(p => body.Height = end * RevoChrome.EaseOutCubic(p), () =>
            {
                Sliding = false;
                Show(true);
            });
            return true;
        }
    }

    /// <summary>
    /// The parameter dropdown with its search inside (dar_picker.ParamPicker). Click the box and the list drops down with a
    /// search field at its top. Type to narrow it; Up and Down move through it; Enter or a click picks; Escape closes. The
    /// closed box only ever shows the chosen parameter, and nothing but a pick changes it.
    /// </summary>
    internal sealed class DarPicker
    {
        private const int Page = 8;

        private readonly FrameworkElement root;
        private readonly Border frame;
        private readonly TextBlock valueText;
        private readonly Popup popup;
        private readonly TextBox search;
        private readonly ListBox list;
        private readonly TextBlock count;
        private readonly DarPickerState state;
        private readonly Action<string> onPick;
        private readonly DarLog log;
        private int total;
        private bool filling;

        public DarPicker(Border host, string dim, Action<string> onPick, DarLog log)
        {
            root = (FrameworkElement)XamlReader.Parse(DarUi.ReadLayout("ParamPicker.xaml"));
            host.Child = root;
            frame = (Border)root.FindName("PickFrame");
            valueText = (TextBlock)root.FindName("PickValue");
            popup = (Popup)root.FindName("PickPopup");
            search = (TextBox)root.FindName("PickSearch");
            list = (ListBox)root.FindName("PickList");
            count = (TextBlock)root.FindName("PickCount");
            state = new DarPickerState(dim);
            this.onPick = onPick;
            this.log = log;

            frame.MouseLeftButtonDown += (s, a) => Guard("frame", () => OnFrame(a));
            search.TextChanged += (s, a) => Guard("type", OnType);
            search.PreviewKeyDown += (s, a) => Guard("key", () => OnKey(a));
            popup.Opened += (s, a) => Guard("opened", OnOpened);
            popup.Closed += (s, a) => Guard("closed", () =>
            {
                frame.Tag = null;
                state.Reset();
            });
            PaintValue();
        }

        public string Value { get { return state.Value; } }

        public bool IsOpen { get { return popup.IsOpen; } }

        private void Guard(string name, Action fn)
        {
            try
            {
                fn();
            }
            catch (Exception err)
            {
                if (log != null) log.Add("picker " + name + " failed: " + err);
            }
        }

        private void PaintValue()
        {
            string value = state.Value;
            valueText.Text = string.IsNullOrEmpty(value) ? "choose a parameter" : value;
            valueText.SetResourceReference(TextBlock.ForegroundProperty, string.IsNullOrEmpty(value) ? "MutedBrush" : "TextBrush");
        }

        public void Load(List<string> names, Dictionary<string, DarParamInfo> info, int typeCount)
        {
            total = typeCount;
            state.Load(names, info);
            PaintValue();
            if (popup.IsOpen) Render();
        }

        /// <summary>Show the chosen parameter without telling anyone - this is the window restoring a setting, not the user picking.</summary>
        public void SetValue(string name)
        {
            state.Value = name ?? "";
            state.Refresh();
            PaintValue();
        }

        public void Close()
        {
            popup.IsOpen = false;
        }

        /// <summary>
        /// The list stays down while it is searched in - the popup does not close itself (StaysOpen), because a self-closing
        /// popup opened on a mouse press shuts again on that press's own release. The window calls this on any press of its
        /// own; a press inside the list is in the popup's own window and never arrives here, and a press on this picker's box
        /// is its toggle.
        /// </summary>
        public void CloseIfOutside()
        {
            if (popup.IsOpen && !frame.IsMouseOver) Close();
        }

        private ListBoxItem Item(string name, bool matches)
        {
            var item = new ListBoxItem { Tag = name };
            var dock = new DockPanel { LastChildFill = true };
            var tag = new TextBlock
            {
                FontSize = 10.5,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Text = matches ? DarCore.ParamTag(state.Info.ContainsKey(name) ? state.Info[name] : null, total) : "chosen",
            };
            tag.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            DockPanel.SetDock(tag, Dock.Right);
            var label = new TextBlock
            {
                Text = name,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, matches ? "TextBrush" : "MutedBrush");
            if (name == state.Value) label.FontWeight = FontWeights.SemiBold;
            dock.Children.Add(tag);
            dock.Children.Add(label);
            item.Content = dock;
            item.PreviewMouseLeftButtonUp += (s, a) => Guard("click", () =>
            {
                if (state.Pick(name))
                {
                    Close();
                    Commit(name);
                }
                a.Handled = true;
            });
            return item;
        }

        private void Render()
        {
            list.Items.Clear();
            foreach (KeyValuePair<string, bool> entry in state.Shown) list.Items.Add(Item(entry.Key, entry.Value));
            string query = state.Query.Trim();
            if (query.Length > 0 && state.Matched == 0) count.Text = "Nothing matches '" + query + "'";
            else if (query.Length > 0) count.Text = state.Matched + " of " + state.Items.Count + " match";
            else count.Text = state.Items.Count + " length parameters - type to narrow";
            Highlight();
        }

        private void Highlight()
        {
            try
            {
                list.SelectedIndex = state.Cursor;
                if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
            }
            catch (Exception)
            {
            }
        }

        private void OnFrame(MouseButtonEventArgs args)
        {
            if (popup.IsOpen)
            {
                Close();
                args.Handled = true;
                return;
            }
            filling = true;
            try
            {
                search.Text = "";
            }
            finally
            {
                filling = false;
            }
            state.Reset();
            Render();
            frame.Tag = "open";
            popup.IsOpen = true;
            args.Handled = true;
        }

        private void OnOpened()
        {
            root.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                search.Focus();
                Keyboard.Focus(search);
            }));
        }

        private void OnType()
        {
            if (filling) return;
            // narrows the list and moves the highlight - never picks
            state.TypeText(search.Text);
            Render();
        }

        private void OnKey(KeyEventArgs args)
        {
            switch (args.Key)
            {
                case Key.Down:
                    state.Move(1);
                    break;
                case Key.Up:
                    state.Move(-1);
                    break;
                case Key.PageDown:
                    state.Move(Page);
                    break;
                case Key.PageUp:
                    state.Move(-Page);
                    break;
                case Key.Enter:
                    string name = state.Enter();
                    if (name.Length > 0)
                    {
                        Close();
                        Commit(name);
                    }
                    args.Handled = true;
                    return;
                case Key.Escape:
                    Close();
                    args.Handled = true;
                    return;
                case Key.Tab:
                    Close();
                    return;
                default:
                    return;
            }
            Highlight();
            args.Handled = true;
        }

        private void Commit(string name)
        {
            PaintValue();
            if (onPick != null) onPick(name);
        }
    }
}
