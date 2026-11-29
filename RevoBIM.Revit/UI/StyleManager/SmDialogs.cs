using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using RevoBIM.Tools.StyleManager;

using static RevoBIM.Tools.StyleManager.SmCore;
using Visibility = System.Windows.Visibility;
using Button = System.Windows.Controls.Button;
using Grid = System.Windows.Controls.Grid;

namespace RevoBIM.UI.StyleManager
{
    /// <summary>
    /// Slides a window down to a bar above the taskbar and back again (shrink to taskbar). Eased by hand on a timer,
    /// nothing animated; MinHeight and SizeToContent relaxed for the trip; the body pinned while sliding; resizing off
    /// while parked; Esc / Enter / F11 reopen while parked. A dialog that shrinks takes its owner down with it.
    /// </summary>
    public sealed class SmDrawer
    {
        const double DrawerMs = 280.0;
        const int TickMs = 15;
        const double Gap = 8.0;
        const double Stack = 4.0;

        static readonly Dictionary<int, SmDrawer> Slots = new Dictionary<int, SmDrawer>();
        static readonly List<SmDrawer> All = new List<SmDrawer>();

        readonly Window _window;
        readonly FrameworkElement _header;
        readonly Button _button;
        readonly UIElement _shrinkGlyph, _expandGlyph;
        readonly FrameworkElement _root;
        readonly SmDrawer _owner;
        public bool Parked, Sliding;
        bool _tookOwner;
        int? _slot;
        Saved _saved;
        double _bar, _parkedAt;
        DispatcherTimer _timer;
        public Action<string> Trace;

        sealed class Saved
        {
            public double Top, Left, Height, MinHeight;
            public SizeToContent SizeToContent;
            public ResizeMode Resize;
            public bool Maximised;
        }

        public static double Ease(double p)
        {
            p = Math.Max(0.0, Math.Min(1.0, p));
            return 1.0 - Math.Pow(1.0 - p, 3);
        }

        public static double ParkedTop(double workBottom, double bar, int slot)
        {
            return workBottom - Gap - bar - slot * (bar + Stack);
        }

        public static double ReopenTop(double barTop, double parkedAt, double bar, double height, double workTop, double restoreTop)
        {
            if (Math.Abs(barTop - parkedAt) <= 2.0) return restoreTop;
            return Math.Max(workTop, barTop + bar - height);
        }

        public SmDrawer(Window window, Window ownerWindow = null)
        {
            _window = window;
            _header = window.FindName("HeaderBar") as FrameworkElement;
            _button = window.FindName("BtnShrink") as Button;
            _shrinkGlyph = window.FindName("ShrinkGlyph") as UIElement;
            _expandGlyph = window.FindName("ExpandGlyph") as UIElement;
            _root = window.Content as FrameworkElement;
            _owner = Find(ownerWindow);
            Trace = _owner != null ? _owner.Trace : null;
            All.Add(this);
            if (_button != null) _button.Click += (s, e) =>
            {
                try { Toggle(); } catch (Exception) { Settle(); }
            };
            window.PreviewKeyDown += OnKey;
            window.Closing += (s, e) => { if (Parked || Sliding) Settle(); };
            window.Closed += OnClosed;
            if (_header != null) _header.PreviewMouseLeftButtonDown += OnHeaderDown;
        }

        public static SmDrawer Find(Window window)
        {
            if (window == null) return null;
            return All.FirstOrDefault(d => ReferenceEquals(d._window, window));
        }

        public void Toggle()
        {
            if (Sliding) return;
            if (Parked) Expand();
            else Shrink();
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            try
            {
                if (e.Key == Key.H && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
                {
                    e.Handled = true;
                    Toggle();
                    return;
                }
                if (Sliding)
                {
                    e.Handled = true;
                    return;
                }
                if (Parked)
                {
                    e.Handled = true;
                    if (e.Key == Key.Escape || e.Key == Key.Enter || e.Key == Key.Return || e.Key == Key.F11) Expand();
                }
            }
            catch (Exception)
            {
            }
        }

        void OnHeaderDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (Sliding) e.Handled = true;
                else if (Parked && e.ClickCount >= 2)
                {
                    e.Handled = true;
                    Expand();
                }
            }
            catch (Exception)
            {
            }
        }

        void OnClosed(object sender, EventArgs e)
        {
            Settle();
            if (_tookOwner && _owner != null && _owner.Parked) _owner.Expand(true);
            _tookOwner = false;
            All.Remove(this);
        }

        double MeasureBar()
        {
            try
            {
                Point p = _header.TranslatePoint(new Point(0, _header.ActualHeight), _window);
                if (p.Y > 0) return p.Y + 1.0;
            }
            catch (Exception)
            {
            }
            try { return _header.ActualHeight + 2.0; } catch (Exception) { return 40.0; }
        }

        void Note(string message)
        {
            if (Trace == null) return;
            try { Trace("drawer: " + message); } catch (Exception) { }
        }

        int TakeSlot()
        {
            int slot = 0;
            while (Slots.ContainsKey(slot)) slot++;
            Slots[slot] = this;
            _slot = slot;
            return slot;
        }

        void FreeSlot()
        {
            SmDrawer d;
            if (_slot != null && Slots.TryGetValue(_slot.Value, out d) && d == this) Slots.Remove(_slot.Value);
            _slot = null;
        }

        void Release()
        {
            try { _window.BeginAnimation(Window.TopProperty, null); } catch (Exception) { }
            try { _window.BeginAnimation(FrameworkElement.HeightProperty, null); } catch (Exception) { }
        }

        void Pin()
        {
            try
            {
                _root.Height = _root.ActualHeight;
                _root.VerticalAlignment = VerticalAlignment.Top;
            }
            catch (Exception)
            {
            }
        }

        void Unpin()
        {
            try
            {
                _root.Height = double.NaN;
                _root.VerticalAlignment = VerticalAlignment.Stretch;
            }
            catch (Exception)
            {
            }
        }

        void Slide(double start, double end, Action done, bool instant)
        {
            if (instant)
            {
                Finish(end, done);
                return;
            }
            DispatcherTimer timer;
            try { timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TickMs) }; }
            catch (Exception)
            {
                Finish(end, done);
                return;
            }
            DateTime began = DateTime.Now;
            Sliding = true;
            _timer = timer;
            timer.Tick += (s, e) =>
            {
                try
                {
                    double elapsed = (DateTime.Now - began).TotalMilliseconds;
                    if (elapsed >= DrawerMs)
                    {
                        timer.Stop();
                        Finish(end, done);
                        return;
                    }
                    _window.Top = start + (end - start) * Ease(elapsed / DrawerMs);
                }
                catch (Exception)
                {
                    try { timer.Stop(); } catch (Exception) { }
                    Finish(end, done);
                }
            };
            timer.Start();
        }

        void Finish(double end, Action done)
        {
            _timer = null;
            Sliding = false;
            try { _window.Top = end; } catch (Exception) { }
            try { done(); } catch (Exception) { Settle(); }
        }

        void ShowGlyph(bool parked)
        {
            try
            {
                _shrinkGlyph.Visibility = parked ? Visibility.Collapsed : Visibility.Visible;
                _expandGlyph.Visibility = parked ? Visibility.Visible : Visibility.Collapsed;
                _button.ToolTip = parked ? "Open the window again (Ctrl+Shift+H)" : "Shrink to taskbar (Ctrl+Shift+H)";
            }
            catch (Exception)
            {
            }
        }

        public void Shrink(bool instant = false)
        {
            if (Parked || Sliding) return;
            Window window = _window;
            if (_owner != null && !_owner.Parked)
            {
                _owner.Shrink(true);
                _tookOwner = true;
            }
            bool maximised = window.WindowState == WindowState.Maximized;
            if (maximised) window.WindowState = WindowState.Normal;
            if (window.WindowState == WindowState.Minimized) return;
            Release();
            double height = window.ActualHeight;
            _saved = new Saved
            {
                Top = window.Top,
                Left = window.Left,
                Height = height,
                MinHeight = window.MinHeight,
                SizeToContent = window.SizeToContent,
                Resize = window.ResizeMode,
                Maximised = maximised,
            };
            window.SizeToContent = SizeToContent.Manual;
            window.MinHeight = 0;
            window.Height = height;
            Pin();
            _bar = MeasureBar();
            Rect work = SystemParameters.WorkArea;
            double bottom = work.Bottom;
            _parkedAt = ParkedTop(bottom, _bar, TakeSlot());
            window.ResizeMode = ResizeMode.NoResize;
            Parked = true;
            ShowGlyph(true);
            Note(string.Format(Inv, "shrink \"{0}\" from top {1:0} height {2:0}{3} -> bar {4:0} slot {5} parked at {6:0} (work area bottom {7:0}){8}",
                               S(window.Title), _saved.Top, height, maximised ? " (was maximised)" : "", _bar, _slot, _parkedAt, bottom,
                               instant ? " instant" : ""));
            Slide(window.Top, _parkedAt, () => window.Height = _bar, instant);
        }

        public void Expand(bool instant = false)
        {
            if (!Parked || Sliding) return;
            Window window = _window;
            Rect work = SystemParameters.WorkArea;
            Saved saved = _saved;
            bool moved = Math.Abs(window.Top - _parkedAt) > 2.0;
            double top = ReopenTop(window.Top, _parkedAt, _bar, saved.Height, work.Top, saved.Top);
            if (!moved) window.Left = saved.Left;
            Note(string.Format(Inv, "expand \"{0}\" bar at {1:0} ({2}) -> top {3:0} height {4:0}", S(window.Title), window.Top,
                               moved ? "moved" : "where parked", top, saved.Height));
            FreeSlot();
            Release();
            window.Height = saved.Height;
            Parked = false;
            ShowGlyph(false);
            Slide(window.Top, top, Restore, instant);
            if (_tookOwner && _owner != null && _owner.Parked)
            {
                _owner.Expand(true);
                _tookOwner = false;
            }
        }

        void Restore()
        {
            Unpin();
            Saved saved = _saved;
            if (saved == null) return;
            try { _window.MinHeight = saved.MinHeight; } catch (Exception) { }
            try { _window.ResizeMode = saved.Resize; } catch (Exception) { }
            try { _window.SizeToContent = saved.SizeToContent; } catch (Exception) { }
            if (saved.Maximised)
            {
                try { _window.WindowState = WindowState.Maximized; } catch (Exception) { }
            }
            _saved = null;
        }

        /// <summary>Stop wherever it is and put the window back to normal.</summary>
        public void Settle()
        {
            if (_timer != null)
            {
                try { _timer.Stop(); } catch (Exception) { }
                _timer = null;
            }
            Sliding = false;
            Release();
            if (Parked || _saved != null) Note("settle \"" + S(_window.Title) + "\" (parked " + (Parked ? "True" : "False") + ")");
            if (Parked && _saved != null)
            {
                try
                {
                    _window.Height = _saved.Height;
                    _window.Top = _saved.Top;
                    _window.Left = _saved.Left;
                }
                catch (Exception)
                {
                }
            }
            Parked = false;
            FreeSlot();
            Restore();
            ShowGlyph(false);
        }
    }

    /// <summary>Base of the three dialogs: themed, drawer, draggable header, version.</summary>
    public abstract class SmDialogBase
    {
        public readonly Window Window;
        protected readonly SmDrawer Drawer;

        protected SmDialogBase(string layout, Window owner, string heading)
        {
            Window = SmUi.Load<Window>(layout);
            try { Window.Owner = owner; } catch (Exception) { }
            SmUi.ApplyWindowChrome(Window);
            SmUi.RegisterThemeWindow(Window);
            Drawer = new SmDrawer(Window, owner);
            Find<TextBlock>("VersionText").Text = "v" + ToolVersion;
            if (heading != null) Find<TextBlock>("HeadText").Text = "  |  " + heading;
            Find<FrameworkElement>("HeaderBar").MouseLeftButtonDown += (s, e) =>
            {
                try { Window.DragMove(); } catch (Exception) { }
            };
        }

        protected T Find<T>(string name) where T : class
        {
            return Window.FindName(name) as T;
        }

        protected void Close(bool result)
        {
            try { Window.DialogResult = result; } catch (Exception) { }
            Window.Close();
        }
    }

    public sealed class SmPromptDialog : SmDialogBase
    {
        readonly string _path;
        public bool Result;

        public SmPromptDialog(Window owner, string heading, string body, string detail = "", string primary = "OK",
                              string secondary = "Close", string openPath = null)
            : base("Prompt.xaml", owner, heading)
        {
            _path = openPath;
            Find<TextBlock>("BodyText").Text = body;
            Find<TextBlock>("PathText").Text = detail ?? "";
            var open = Find<Button>("BtnOpen");
            var close = Find<Button>("BtnClose");
            open.Content = primary;
            if (!string.IsNullOrEmpty(secondary)) close.Content = secondary;
            else close.Visibility = Visibility.Collapsed;
            open.Click += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_path)) SmUi.OpenInExplorer(_path);
                Result = true;
                Close(true);
            };
            close.Click += (s, e) =>
            {
                Result = false;
                Close(false);
            };
        }

        public bool Show()
        {
            try { Window.ShowDialog(); } catch (Exception) { }
            return Result;
        }
    }

    public sealed class SmConfirmDeleteDialog : SmDialogBase
    {
        public bool Result;

        public SmConfirmDeleteDialog(Window owner, string heading, string warning, string detail, IEnumerable<string> impact,
                                     string confirmLabel = "DELETE")
            : base("Confirm.xaml", owner, heading)
        {
            Find<TextBlock>("BodyText").Text = warning;
            Find<TextBlock>("SubText").Text = detail;
            Find<TextBox>("ImpactBox").Text = string.Join("\n", impact);
            Find<Button>("BtnDelete").Content = confirmLabel;
            Find<Button>("BtnCancel").Click += (s, e) =>
            {
                Result = false;
                Close(false);
            };
            Find<Button>("BtnDelete").Click += (s, e) =>
            {
                Result = true;
                Close(true);
            };
        }

        public bool Show()
        {
            try { Window.ShowDialog(); } catch (Exception) { }
            return Result;
        }
    }

    public sealed class SmMergeChoice
    {
        public long Keep;
        public List<long> Drop;
        public bool Overrides, Delete;
    }

    /// <summary>Pick the style to keep; unticking "Selection set only" widens the list to every possible target.</summary>
    public sealed class SmMergeDialog : SmDialogBase
    {
        readonly IList<SmRow> _rows;
        readonly IList<SmRow> _allTargets;
        readonly Func<SmRow, string> _summary;
        public SmMergeChoice Result;

        public SmMergeDialog(Window owner, IList<SmRow> rows, string thing = "filter", bool showOverrides = true,
                             Func<SmRow, string> summary = null, IList<SmRow> allTargets = null, bool checkGroups = true)
            : base("Merge.xaml", owner, "Merge " + thing + "s")
        {
            _rows = rows;
            _allTargets = allTargets ?? new List<SmRow>();
            _summary = summary;
            Find<TextBlock>("IntroText").Text = "Choose the " + thing + " to keep. Everything using the others will be repointed to it, " +
                                                "and the emptied " + thing + "s are then removed.";
            if (!showOverrides) Find<CheckBox>("ChkOverrides").Visibility = Visibility.Collapsed;
            var selectionBox = Find<CheckBox>("ChkSelectionSet");
            if (_allTargets.Count == 0)
            {
                selectionBox.Visibility = Visibility.Collapsed;
            }
            else
            {
                selectionBox.Checked += (s, e) => OnScopeChanged();
                selectionBox.Unchecked += (s, e) => OnScopeChanged();
            }
            var groups = new HashSet<string>(rows.Select(r => r.Group ?? ""));
            if (checkGroups && (groups.Count > 1 || groups.Contains("")))
            {
                var warn = Find<TextBlock>("WarnText");
                warn.Text = "Warning: these " + thing + "s are not all in the same duplicate group, so they do not look identical. " +
                            "Merging will change the appearance of everything that used the replaced ones.";
                warn.Visibility = Visibility.Visible;
            }
            FillList(rows);
            Find<Button>("BtnCancel").Click += (s, e) =>
            {
                Result = null;
                Close(false);
            };
            Find<Button>("BtnMerge").Click += (s, e) => OnMerge();
        }

        void FillList(IEnumerable<SmRow> rows)
        {
            var list = Find<ListBox>("FilterList");
            list.Items.Clear();
            foreach (SmRow row in rows.OrderBy(r => -(r.Usage ?? 0)).ThenBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal))
            {
                string usesText = row.Usage.HasValue ? row.Usage.Value + " use" + (row.Usage.Value == 1 ? "" : "s") : "usage not analysed";
                string label = row.Name + (row.Builtin ? "   [built in]" : "");
                string summary = _summary != null ? _summary(row) ?? "" : "";
                if (summary.Length > 170) summary = summary.Substring(0, 170);
                var item = new ListBoxItem
                {
                    Content = label + "      (" + usesText + ")   id " + row.Id + "\n     " + summary,
                    Tag = row.Id,
                    Padding = new Thickness(8, 6, 8, 6),
                };
                list.Items.Add(item);
            }
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        void OnScopeChanged()
        {
            try { FillList(Find<CheckBox>("ChkSelectionSet").IsChecked == true ? _rows : _allTargets); } catch (Exception) { }
        }

        void OnMerge()
        {
            var item = Find<ListBox>("FilterList").SelectedItem as ListBoxItem;
            if (item == null) return;
            long keep = (long)item.Tag;
            Result = new SmMergeChoice
            {
                Keep = keep,
                Drop = _rows.Where(r => r.Id != keep).Select(r => r.Id).ToList(),
                Overrides = Find<CheckBox>("ChkOverrides").IsChecked == true,
                Delete = Find<CheckBox>("ChkDelete").IsChecked == true,
            };
            Close(true);
        }

        public SmMergeChoice Show()
        {
            Window.ShowDialog();
            return Result;
        }
    }
}
