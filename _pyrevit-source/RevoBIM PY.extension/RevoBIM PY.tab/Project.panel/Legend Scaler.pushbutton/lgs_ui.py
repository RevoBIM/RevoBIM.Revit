# -*- coding: utf-8 -*-
"""Legend Scaler - theme, window chrome and the shrink to taskbar drawer."""

import lgs_clr  # noqa: F401  (assemblies first)

import os
import sys
import time

from System import Double, EventHandler, TimeSpan
from System.IO import File, MemoryStream
from System.Windows import (CornerRadius, PresentationSource, SizeToContent,
                            SystemParameters, VerticalAlignment, Visibility,
                            Window)
from System.Windows.Forms import Screen
from System.Windows.Input import Key, Keyboard, ModifierKeys
from System.Windows.Interop import WindowInteropHelper
from System.Windows.Markup import XamlReader
from System.Windows.Media import Color, SolidColorBrush
from System.Windows.Media.Imaging import BitmapCacheOption, BitmapImage
from System.Windows.Threading import DispatcherTimer

import lgs_core as core

HERE = os.path.dirname(os.path.abspath(__file__))


def guard(log, call):
    """An event handler that cannot take Revit down with it: an exception
    leaving a window's handler lands in Revit's own message loop."""
    def handler(sender, args):
        try:
            call(sender, args)
        except Exception as problem:
            log.error(getattr(call, '__name__', 'handler'), problem)
            log.flush()
    return handler


# ==========================================================================
# loading
# ==========================================================================
def _read(name):
    return XamlReader.Load(MemoryStream(
        File.ReadAllBytes(os.path.join(HERE, name))))


def load_window(name):
    """The layout, with the shared styles merged in behind it. That happens
    after the layout is parsed, which is why it uses DynamicResource only."""
    window = _read(name)
    window.Resources.MergedDictionaries.Add(_read('Theme.xaml'))
    return window


def picture(name):
    """An image from its bytes: System.Uri moved assemblies in Revit 2025."""
    image = BitmapImage()
    image.BeginInit()
    image.CacheOption = BitmapCacheOption.OnLoad
    image.StreamSource = MemoryStream(
        File.ReadAllBytes(os.path.join(HERE, name)))
    image.EndInit()
    return image


# ==========================================================================
# theme
# ==========================================================================
def brush(hex_colour):
    r, g, b = [int(hex_colour[n:n + 2], 16) for n in (1, 3, 5)]
    made = SolidColorBrush(Color.FromRgb(r, g, b))
    made.Freeze()
    return made


def paint(window, theme):
    """Brushes written onto the window sit in front of Theme.xaml's, so an
    open window changes colour at once and loses nothing."""
    for key, value in core.PALETTES[theme].items():
        window.Resources[key] = brush(value)


def canvas_theme(uiapp):
    """The theme of the canvas being drawn on: Revit 2024's own setting, then
    the background colour itself, which is all 2023 has."""
    manager = None
    try:
        import Autodesk.Revit.UI as revit_ui
        manager = getattr(revit_ui, 'UIThemeManager', None)
    except Exception:
        pass
    found = _manager_theme(manager, 'CurrentCanvasTheme')
    if found is None:
        try:
            c = uiapp.Application.BackgroundColor
            found = core.theme_from_canvas((c.Red, c.Green, c.Blue))
        except Exception:
            found = None
    if found is None:
        found = _manager_theme(manager, 'CurrentTheme')
    return found


def _manager_theme(manager, name):
    if manager is None:
        return None
    try:
        return core.theme_name(getattr(manager, name))
    except Exception:
        return None


# ==========================================================================
# screens
# ==========================================================================
def _dpi(window):
    try:
        m = PresentationSource.FromVisual(window) \
            .CompositionTarget.TransformToDevice
        return (m.M11 or 1.0, m.M22 or 1.0)
    except Exception:
        return (1.0, 1.0)


def work_area(window):
    """The working area of the screen the window is on, in WPF units."""
    try:
        a = Screen.FromHandle(WindowInteropHelper(window).Handle).WorkingArea
        sx, sy = _dpi(window)
        return (a.Left / sx, a.Top / sy, a.Width / sx, a.Height / sy)
    except Exception:
        a = SystemParameters.WorkArea
        return (a.Left, a.Top, a.Width, a.Height)


# ==========================================================================
# the chrome: drag, stretch, full screen, shrink
# ==========================================================================
class DrawerHost(object):
    """core.Drawer's hands on a real window."""

    def __init__(self, chrome):
        self.chrome = chrome
        self.timer = None
        self.low = 0.0

    def bounds(self):
        w = self.chrome.window
        return (w.Left, w.Top, w.ActualWidth, w.ActualHeight)

    def work(self):
        return work_area(self.chrome.window)

    def bar(self):
        return float(self.chrome.header.ActualHeight) + 2.0

    def put(self, top, height):
        w = self.chrome.window
        w.Top = top
        w.Height = max(1.0, height)

    def clock(self):
        return time.time()

    def start(self, tick):
        self.timer = DispatcherTimer()
        self.timer.Interval = TimeSpan.FromMilliseconds(15)
        self.timer.Tick += EventHandler(lambda s, e: tick())
        self.timer.Start()

    def stop(self):
        if self.timer is not None:
            self.timer.Stop()
            self.timer = None

    def before(self, closing):
        """Ready for the slide: nothing may hold the height back, and the body
        is pinned so it is drawn away rather than squashed."""
        c = self.chrome
        w = c.window
        for prop in (Window.TopProperty, Window.HeightProperty):
            w.BeginAnimation(prop, None)
        w.SizeToContent = SizeToContent.Manual
        if closing:
            self.low = w.MinHeight
            w.MinHeight = 0.0
            c.root.Height = c.root.ActualHeight
        else:
            c.show_body(True)
            c.root.Height = c.drawer.home[3]
        c.root.VerticalAlignment = VerticalAlignment.Top
        c.grips.Visibility = Visibility.Collapsed

    def landed(self, parked):
        c = self.chrome
        c.root.Height = Double.NaN
        c.root.VerticalAlignment = VerticalAlignment.Stretch
        c.show_body(not parked)
        c.header.CornerRadius = CornerRadius(5.0) if parked \
            else CornerRadius(5.0, 5.0, 0.0, 0.0)
        c.shrink.Tag = 'shrunk' if parked else None
        c.shrink.ToolTip = u'Open the window again (Ctrl+Shift+H)' if parked \
            else u'Shrink to the taskbar (Ctrl+Shift+H)'
        if not parked:
            c.window.MinHeight = self.low
            c.grips.Visibility = Visibility.Visible
        if c.on_landed is not None:
            c.on_landed(parked)


GRIPS = {
    # name: left, top, right, bottom edge follows the mouse
    'GripL': (1, 0, 0, 0), 'GripR': (0, 0, 1, 0),
    'GripT': (0, 1, 0, 0), 'GripB': (0, 0, 0, 1),
    'GripTL': (1, 1, 0, 0), 'GripTR': (0, 1, 1, 0),
    'GripBL': (1, 0, 0, 1), 'GripBR': (0, 0, 1, 1),
}


class Chrome(object):
    """The parts every RevoBIM window shares."""

    def __init__(self, window, log):
        self.window = window
        find = window.FindName
        self.root = find('Root')
        self.header = find('Header')
        self.body = find('Body')
        self.footer = find('Footer')
        self.grips = find('Grips')
        self.shrink = find('ShrinkBtn')
        self.filled = None          # the bounds to go back to
        self.busy = False
        self.on_landed = None       # called with True once parked
        self.drawer = core.Drawer(DrawerHost(self))
        self.shrink.Click += guard(log, self._on_shrink)
        find('FullBtn').Click += guard(log, self._on_full)
        find('CloseBtn').Click += guard(log, self._on_close)
        self.header.MouseLeftButtonDown += guard(log, self._on_header)
        window.PreviewKeyDown += guard(log, self._on_key)
        for name in GRIPS:
            find(name).DragDelta += guard(log, self._grip(GRIPS[name]))

    def show_body(self, on):
        """Only the header is left on a parked bar, with the way back and the
        way out on it."""
        seen = Visibility.Visible if on else Visibility.Collapsed
        for part in (self.body, self.footer, self.window.FindName('FullBtn'),
                     self.window.FindName('ThemeBtn')):
            part.Visibility = seen

    # -------------------------------------------------------------- events
    def _on_shrink(self, sender, args):
        self.drawer.toggle()

    def _on_full(self, sender, args):
        self.toggle_full()

    def _on_close(self, sender, args):
        self.window.Close()

    def _on_header(self, sender, args):
        if args.ClickCount == 2:
            if self.drawer.parked:
                self.drawer.reopen()
            else:
                self.toggle_full()
            return
        if self.busy or self.drawer.sliding:
            return
        self.filled = None if not self.drawer.parked else self.filled
        try:
            self.window.DragMove()
        except Exception:
            pass                    # the button came up before the drag began

    def _on_key(self, sender, args):
        both = ModifierKeys.Control | ModifierKeys.Shift
        if args.Key == Key.H and (Keyboard.Modifiers & both) == both:
            self.drawer.toggle()
            args.Handled = True
        elif self.drawer.parked:
            if args.Key in (Key.Escape, Key.Enter, Key.F11):
                self.drawer.reopen()
            args.Handled = True
        elif args.Key == Key.F11:
            self.toggle_full()
            args.Handled = True

    def toggle_full(self):
        """By bounds: maximising a window like this covers the taskbar."""
        w = self.window
        if self.drawer.parked or self.drawer.sliding:
            return
        if self.filled is not None:
            w.Left, w.Top, w.Width, w.Height = self.filled
            self.filled = None
            return
        self.filled = (w.Left, w.Top, w.ActualWidth, w.ActualHeight)
        w.Left, w.Top, w.Width, w.Height = work_area(w)

    def _grip(self, edges):
        left, top, right, bottom = edges

        def drag(sender, args):
            w = self.window
            self.filled = None
            dx, dy = args.HorizontalChange, args.VerticalChange
            if left:
                wide = max(w.MinWidth, w.ActualWidth - dx)
                w.Left += w.ActualWidth - wide
                w.Width = wide
            if right:
                w.Width = max(w.MinWidth, w.ActualWidth + dx)
            if top:
                high = max(w.MinHeight, w.ActualHeight - dy)
                w.Top += w.ActualHeight - high
                w.Height = high
            if bottom:
                w.Height = max(w.MinHeight, w.ActualHeight + dy)
        return drag

    def size_to_keep(self):
        if self.filled is not None:
            return (self.filled[2], self.filled[3])
        full = self.drawer.full_bounds()
        return (full[2], full[3])


# ==========================================================================
# the easter egg - the extension's own, only pointed at this logo
# ==========================================================================
def attach_egg(window, logo, theme, log):
    try:
        folder = HERE
        while folder and not folder.lower().endswith('.extension'):
            up = os.path.dirname(folder)
            if up == folder:
                return
            folder = up
        lib = os.path.join(folder, 'lib')
        if not os.path.isdir(os.path.join(lib, 'revobim', 'egg')):
            return
        if lib not in sys.path:
            sys.path.append(lib)
        from revobim.egg import egg_hook
        whole = getattr(egg_hook, 'attach_to_window', None)
        if whole is not None:
            whole(window, theme=theme, tool='Legend Scaler')
        else:
            egg_hook.attach(logo, host_window=window, theme=theme)
    except Exception as problem:
        log.error(u'egg', problem)
