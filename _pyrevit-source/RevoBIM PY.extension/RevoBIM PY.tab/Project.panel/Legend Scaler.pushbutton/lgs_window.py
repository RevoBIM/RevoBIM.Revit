# -*- coding: utf-8 -*-
"""Legend Scaler - the window: what scale the view has, what it should have,
and how both print."""

import lgs_clr  # noqa: F401  (assemblies first)

from System import AppDomain
from System.Collections.Generic import List
from System.Windows import FrameworkElement, Point, Visibility
from System.Windows.Controls import RadioButton
from System.Windows.Interop import WindowInteropHelper
from System.Windows.Media import StreamGeometry
from System.Windows.Shapes import Path, Shape

import lgs_core as core
import lgs_revit
import lgs_ui as ui
from lgs_runner import Runner
from lgs_version import __version__

LIVE = 'RevoBIM.LegendScaler.Window'
WAITING = (u'Running in Revit. If nothing happens, press Escape in Revit to '
           u'end the command that is open.')


def seen(on):
    return Visibility.Visible if on else Visibility.Collapsed


class LegendScalerWindow(object):

    def __init__(self, uiapp, log, settings):
        self.log = log
        self.settings = settings
        self.runner = Runner(log)
        self.window = ui.load_window('LegendScaler.xaml')
        self.chrome = ui.Chrome(self.window, log)
        self.canvas = ui.canvas_theme(uiapp)
        self.shot = lgs_revit.Snapshot()
        self.choice = None          # the scale picked, as a number
        self.resize = True
        self.free = False
        self.redraw = False
        self.explode = True
        self.asking = None          # the bar asking if the change is right
        self.ask_next = False
        self.busy = False
        self.filling = False        # the window is changing its own controls
        self.result = u''           # what the last run did
        self.last_notes = []
        self.overlaps = []          # families the picked scale runs together
        self.touching = ()          # families the last run ran together
        self.sight = None
        self.pictures = None

        find = self.window.FindName
        for name in ('LogoIcon', 'Logo', 'ThemeBtn', 'ThemeText',
                     'VersionText', 'RefreshBtn', 'ViewName', 'ViewWhere',
                     'ScaleNow', 'Contents', 'TemplateBox', 'TemplateText',
                     'FreeTick', 'Chips', 'CustomBox', 'NameBox', 'RedrawTick',
                     'CadBox', 'CadText', 'ExplodeTick', 'ResizeTick',
                     'ResizeHint', 'SheetTick', 'BeforeCanvas', 'AfterCanvas',
                     'AfterEmpty', 'BeforeScale', 'BeforeSize', 'AfterScale',
                     'AfterSize', 'NoticeBox', 'NoticeText', 'SelectBtn',
                     'DebugTick', 'Status', 'RunBtn'):
            setattr(self, name, find(name))

        self.VersionText.Text = u'v{0}'.format(__version__)
        try:
            self.LogoIcon.Source = ui.picture('icon.png')
        except Exception as problem:
            log.error(u'icon', problem)
        self.chips = self._make_chips()
        self.SheetTick.IsChecked = settings['hold_sheets'] == '1'
        self.DebugTick.IsChecked = settings['debug'] == '1'
        self.window.Width = core.number(settings['width'], 800, 4000, 900)
        self.window.Height = min(
            core.number(settings['height'], 650, 3000, 720),
            max(650, ui.SystemParameters.WorkArea.Height))
        self.chrome.on_landed = self._landed
        self._paint()
        self._wire()
        WindowInteropHelper(self.window).Owner = uiapp.MainWindowHandle
        ui.attach_egg(self.window, self.Logo, self._theme, log)

    # ---------------------------------------------------------- building
    def _make_chips(self):
        out = {}
        for scale in core.STANDARD_SCALES:
            chip = RadioButton()
            chip.Content = core.scale_text(scale)
            chip.GroupName = 'scale'
            chip.SetResourceReference(FrameworkElement.StyleProperty,
                                      'ScaleChip')
            chip.Checked += ui.guard(self.log, self._chip_handler(scale))
            self.Chips.Children.Add(chip)
            out[scale] = chip
        return out

    def _chip_handler(self, scale):
        def picked(sender, args):
            if self.filling:
                return
            self.filling = True
            self.CustomBox.Text = ''
            self.NameBox.Text = ''      # a standard scale shows as itself
            self.filling = False
            self._choose(scale)
        return picked

    def _wire(self):
        self.ThemeBtn.Click += ui.guard(self.log, self._on_theme)
        self.RefreshBtn.Click += ui.guard(self.log, self._on_refresh)
        self.CustomBox.TextChanged += ui.guard(self.log, self._on_custom)
        self.NameBox.TextChanged += ui.guard(self.log, self._on_name)
        self.RedrawTick.Click += ui.guard(self.log, self._on_redraw)
        self.ExplodeTick.Click += ui.guard(self.log, self._on_explode)
        self.ResizeTick.Click += ui.guard(self.log, self._on_resize)
        self.FreeTick.Click += ui.guard(self.log, self._on_free)
        self.SheetTick.Click += ui.guard(self.log, self._on_sheets)
        self.DebugTick.Click += ui.guard(self.log, self._on_debug)
        self.SelectBtn.Click += ui.guard(self.log, self._on_select)
        self.RunBtn.Click += ui.guard(self.log, self._on_run)
        self.BeforeCanvas.SizeChanged += ui.guard(self.log, self._on_canvas_size)
        self.window.Activated += ui.guard(self.log, self._on_look)
        self.window.MouseEnter += ui.guard(self.log, self._on_look)
        self.window.Closed += ui.guard(self.log, self._on_closed)

    # ------------------------------------------------------------- theme
    def _theme(self):
        return core.resolve_theme(self.settings['theme'], self.canvas)

    def _paint(self):
        ui.paint(self.window, self._theme())
        if self.asking is not None:
            ui.paint(self.asking, self._theme())
        setting = self.settings['theme']
        self.ThemeText.Text = core.THEME_WORDS[setting]
        self.ThemeBtn.ToolTip = (
            u'Following Revit\'s canvas, which is {0}'.format(
                core.THEME_WORDS[self._theme()].lower())
            if setting == core.FOLLOW else
            u'Always {0}'.format(core.THEME_WORDS[setting].lower()))

    def _on_theme(self, sender, args):
        self.settings['theme'] = core.next_theme(self.settings['theme'])
        core.save_settings(self.settings)
        self._paint()

    # ----------------------------------------------------- reading the view
    def _on_look(self, sender, args):
        """The user is back at the window: has anything changed in Revit? A
        glance is cheap; the view is only read again when it differs."""
        if self.busy:
            return
        self.runner.ask(u'look', self._look, self._looked, quiet=True)

    def _look(self, uiapp):
        sight = lgs_revit.glance(uiapp.ActiveUIDocument)
        canvas = ui.canvas_theme(uiapp)
        if sight == self.sight:
            return (canvas, None, sight)
        return (canvas, lgs_revit.snapshot(uiapp.ActiveUIDocument, self.log),
                sight)

    def _looked(self, answer, problem):
        if problem is not None:
            self._say(u'The view could not be read: {0}'.format(problem))
            return
        canvas, shot, sight = answer
        if canvas != self.canvas:
            self.canvas = canvas
            self._paint()
        if shot is not None:
            self.sight = sight
            self.touching = ()
            self.result = u''
            self.last_notes = []
            self._fill(shot)

    def _on_refresh(self, sender, args):
        self.sight = None
        self.runner.ask(u'refresh', self._look, self._looked)

    def show_first(self, uiapp):
        self._looked(self._look(uiapp), None)

    def _fill(self, shot, keep_choice=False):
        other = shot.view_key != self.shot.view_key
        self.shot = shot
        if other:
            self.resize = not shot.dims
            self.free = False
            self.redraw = False
            self.explode = True
        self.filling = True
        self.ViewName.Text = shot.name if shot.ok else u'No view to scale'
        self.ViewName.ToolTip = shot.name if shot.ok else None
        self.ViewWhere.Text = self._where() if shot.ok else shot.message
        self.ScaleNow.Text = core.scale_text(shot.scale) if shot.ok else u''
        self.Contents.Text = core.contents_text(shot.items) if shot.ok \
            else u''
        self.Contents.ToolTip = self.Contents.Text or None
        self.TemplateBox.Visibility = seen(bool(shot.template))
        self.TemplateText.Text = (
            u'Its scale is set by the view template "{0}".'.format(
                shot.template))
        self.FreeTick.IsChecked = self.free
        cads = len([i for i in shot.items if i.kind == core.IMPORT])
        self.CadBox.Visibility = seen(bool(cads))
        self.CadText.Text = u'{0} in this view.'.format(
            core.count_text(cads, u'DWG import block'))
        for scale, chip in self.chips.items():
            chip.IsEnabled = shot.ok and scale != shot.scale
            chip.ToolTip = u'The scale it has now' if scale == shot.scale \
                else None
        self.filling = False
        if not keep_choice or self.choice == shot.scale:
            self._clear_choice()
        self._show()

    def _where(self):
        sheets = self.shot.sheets
        named = u'Shown as "{0}". '.format(self.shot.scale_name) \
            if self.shot.scale_name else u''
        if not sheets:
            return u'{0}{1}, not on a sheet'.format(named, self.shot.word)
        return u'{0}{1} on {2} {3}'.format(
            named, self.shot.word,
            u'sheet' if len(sheets) == 1 else u'sheets', u', '.join(sheets))

    # ------------------------------------------------------- the new scale
    def _clear_choice(self):
        self.filling = True
        self.choice = None
        for chip in self.chips.values():
            chip.IsChecked = False
        self.CustomBox.Text = ''
        self.NameBox.Text = self.shot.scale_name
        self.filling = False

    def _on_custom(self, sender, args):
        if self.filling:
            return
        value = core.parse_scale(self.CustomBox.Text)
        self.filling = True
        for scale, chip in self.chips.items():
            chip.IsChecked = scale == value and chip.IsEnabled
        self.filling = False
        self._choose(value)

    def _choose(self, value):
        self.choice = value
        self.touching = ()
        self.result = u''
        self.last_notes = []
        self._show()

    def _name(self):
        return core.clean_name(self.NameBox.Text)

    def _renamed(self):
        return self._name() != self.shot.scale_name

    def _new_scale(self):
        """The scale to run at: the view's own when only its name changes."""
        return self.shot.scale if self.choice is None else self.choice

    def _on_name(self, sender, args):
        if not self.filling:
            self._choose(self.choice)

    def _on_explode(self, sender, args):
        self.explode = bool(self.ExplodeTick.IsChecked)
        self._show()

    def _on_redraw(self, sender, args):
        self.redraw = bool(self.RedrawTick.IsChecked)
        self._show()

    def _on_resize(self, sender, args):
        self.resize = bool(self.ResizeTick.IsChecked)
        self._show()

    def _on_free(self, sender, args):
        self.free = bool(self.FreeTick.IsChecked)
        self._show()

    def _on_sheets(self, sender, args):
        self.settings['hold_sheets'] = '1' if self.SheetTick.IsChecked \
            else '0'
        core.save_settings(self.settings)

    def _on_debug(self, sender, args):
        self.log.on = bool(self.DebugTick.IsChecked)
        self.settings['debug'] = '1' if self.log.on else '0'
        core.save_settings(self.settings)

    # ------------------------------------------------------------- showing
    def _why_not(self):
        """What stands between the user and Run, or nothing."""
        if self.busy:
            return WAITING
        if not self.shot.ok:
            return self.shot.message
        typed = u'{0}'.format(self.CustomBox.Text or u'').strip()
        if self.choice is None:
            if typed:
                return u'Type a scale from 1 to 24000, such as 75 or 1:75.'
            if not self._renamed():
                return u'Pick a new scale, or give this one a name.'
        elif self.choice == self.shot.scale and not self._renamed():
            return u'The view is already at {0}.'.format(
                core.scale_text(self.choice))
        if self.shot.template and not self.free:
            return u'Tick "Take the template off this view" to change it here.'
        return u''

    def _show(self):
        shot = self.shot
        why = self._why_not()
        ready = not why
        self.RunBtn.IsEnabled = ready
        self.ResizeTick.IsChecked = self.resize
        self.ResizeTick.IsEnabled = shot.ok
        self.ExplodeTick.IsChecked = self.explode and self.resize
        self.ExplodeTick.IsEnabled = self.resize
        self.RedrawTick.IsChecked = self.redraw
        self.RedrawTick.IsEnabled = shot.ok and self.resize and \
            bool([i for i in shot.items if i.flat])
        self.ResizeHint.Text = core.resize_hint(shot.dims, self.resize)
        picked = shot.ok and self.choice is not None and \
            self.choice != shot.scale
        plan = None
        self.overlaps = []
        if shot.ok:
            plan = core.Plan(shot.items, shot.scale,
                             self.choice if picked else shot.scale,
                             self.resize, self.redraw, self.explode)
            if picked:
                self.overlaps = plan.new_overlaps()
        self._draw(plan, picked)
        self._notice()
        if self.result and self.choice is None:
            self._say(self.result)
        elif why:
            self._say(why)
        elif not picked:
            self._say(u'The scale will show as {0}.'.format(self._shown()))
        else:
            self._say(u'{0} to {1}. Everything keeps its place on '
                      u'paper.'.format(core.scale_text(shot.scale),
                                       self._shown()))

    def _shown(self):
        """The scale to come, with its name when it has one."""
        scale = core.scale_text(self._new_scale())
        name = self._name()
        return u'{0} (as "{1}")'.format(scale, name) if name else scale

    def _notice(self):
        lines = list(self.last_notes)
        if self.overlaps:
            one = len(self.overlaps) == 1
            lines.insert(0, u'{0} {1} {2} and will touch what is next to '
                            u'{3}.'.format(
                                core.count_text(len(self.overlaps), u'family',
                                                u'families'),
                                u'prints' if one else u'print',
                                core.times_text(self.shot.scale, self.choice),
                                u'it' if one else u'them'))
            if not self._name():
                lines.insert(1, u'If you only want it to say N.T.S., keep '
                                u'{0} and just type the name.'.format(
                                    core.scale_text(self.shot.scale)))
        shown = lines[:3]
        if len(lines) > 3:
            shown.append(u'{0} more in the debug log.'.format(len(lines) - 3))
        self.NoticeText.Text = u'\n'.join(shown)
        self.NoticeBox.Visibility = seen(bool(lines))
        self.SelectBtn.Visibility = seen(bool(self._to_select()))

    def _to_select(self):
        return self.overlaps or self.touching

    def _say(self, text):
        self.Status.Text = text
        self.Status.ToolTip = text

    # ------------------------------------------------------------- drawing
    def _on_canvas_size(self, sender, args):
        self._draw_again()

    def _draw(self, plan, picked):
        self.AfterEmpty.Visibility = seen(not picked and self.shot.ok)
        self.BeforeScale.Text = self.AfterScale.Text = u''
        self.BeforeSize.Text = self.AfterSize.Text = u''
        self.pictures = None
        if plan is not None:
            before, after, whole = core.preview(plan)
            self.pictures = (before, after if picked else [], whole)
            self.BeforeScale.Text = u'Now, {0}'.format(
                core.scale_text(self.shot.scale))
            self.BeforeSize.Text = core.paper_size_text(
                core.shapes_box(before))
            if picked:
                self.AfterScale.Text = u'After, {0}'.format(
                    core.scale_text(self.choice))
                self.AfterSize.Text = core.paper_size_text(
                    core.shapes_box(after))
        self._draw_again()

    def _draw_again(self):
        self.BeforeCanvas.Children.Clear()
        self.AfterCanvas.Children.Clear()
        wide = self.BeforeCanvas.ActualWidth
        high = self.BeforeCanvas.ActualHeight
        if self.pictures is None or wide < 20 or high < 20:
            return
        before, after, whole = self.pictures
        place = core.fit(whole, wide, high)
        self._sketch(self.BeforeCanvas, before, place)
        self._sketch(self.AfterCanvas, after, place)

    def _sketch(self, canvas, shapes, place):
        """One path for each kind of thing, so a view with thousands of lines
        still draws at once."""
        s, dx, dy = place
        for group, key, filled in (('line', 'Text', False),
                                   ('family', 'Blue', False),
                                   ('text', 'Muted', True)):
            lines = [pts for g, pts in shapes if g == group and len(pts) > 1]
            if not lines:
                continue
            shape = StreamGeometry()
            pen = shape.Open()
            for pts in lines:
                at = [Point(dx + s * p[0], dy - s * p[1]) for p in pts]
                pen.BeginFigure(at[0], filled, filled)
                rest = List[Point]()
                for p in at[1:]:
                    rest.Add(p)
                pen.PolyLineTo(rest, not filled, False)
            pen.Close()
            shape.Freeze()
            path = Path()
            path.Data = shape
            if filled:
                path.SetResourceReference(Shape.FillProperty, key)
                path.Opacity = 0.55
            else:
                path.SetResourceReference(Shape.StrokeProperty, key)
                path.StrokeThickness = 1.4 if group == 'family' else 1.0
            canvas.Children.Add(path)

    # ------------------------------------------------------------- running
    def _on_select(self, sender, args):
        keys = set(self._to_select())
        view_key = self.shot.view_key

        def select(uiapp):
            uidoc = uiapp.ActiveUIDocument
            view = lgs_revit.find_view(uidoc)
            if view is None or lgs_revit.key_of(view) != view_key:
                return 0
            ids = [e.Id for e in lgs_revit.collect(uidoc.Document, view)
                   if lgs_revit.key_of(e) in keys]
            uidoc.Selection.SetElementIds(lgs_revit.id_list(ids))
            return len(ids)

        def selected(count, problem):
            if problem is None:
                self._say(u'{0} selected in Revit.'.format(
                    core.count_text(count, u'family', u'families')))
            else:
                self._say(u'They could not be selected: {0}'.format(problem))

        self.runner.ask(u'select', select, selected)

    def _on_run(self, sender, args):
        if self._why_not():
            return
        shot, new = self.shot, self._new_scale()
        redraw = self.redraw and self.resize
        explode = self.explode
        name = self._name() if self._name() or shot.scale_name else None
        resize, free = self.resize, self.free and bool(shot.template)
        hold = bool(self.SheetTick.IsChecked)

        def scale(uiapp):
            uidoc = uiapp.ActiveUIDocument
            view = lgs_revit.find_view(uidoc) if uidoc is not None else None
            if view is None or lgs_revit.key_of(view) != shot.view_key or \
                    int(view.Scale) != shot.scale:
                return (None, lgs_revit.snapshot(uidoc, self.log),
                        lgs_revit.glance(uidoc))
            self.log(u'--- {0} to 1:{1}, resize {2}, hold {3}, free {4}, '
                     u'redraw {5}, name {6}, explode {7}'.format(
                         core.scale_text(shot.scale), new, resize, hold, free,
                         redraw, name, explode))
            report = lgs_revit.Scaler(uidoc, view, new, resize, hold, free,
                                      self.log, redraw, name,
                                      explode).run()
            return (report, lgs_revit.snapshot(uidoc, self.log),
                    lgs_revit.glance(uidoc))

        if self.runner.ask(u'scale', scale, self._ran):
            self._set_busy(True)
        else:
            self._say(u'Revit is busy. Finish the command that is open, then '
                      u'try again.')

    def _set_busy(self, on):
        self.busy = self.chrome.busy = on
        self.window.FindName('Body').IsEnabled = not on
        self.RunBtn.IsEnabled = not on and not self._why_not()
        if on:
            self._say(WAITING)

    def _ran(self, answer, problem):
        self._set_busy(False)
        if problem is not None:
            self._say(u'Nothing was changed. Revit said: {0}'.format(problem))
            return
        report, shot, sight = answer
        self.sight = sight
        self.touching = ()
        if report is None:
            self._fill(shot)
            self._say(u'The view in Revit has changed. Check the scale, then '
                      u'run it again.')
            return
        if not report.ok:
            self._fill(shot, keep_choice=True)
            self._say(report.message)
            return
        after = core.scale_text(report.new)
        if shot.scale_name:
            after = u'{0} (as "{1}")'.format(after, shot.scale_name)
        self.result = u'Done, the scale now shows as {0}.'.format(after) \
            if report.old == report.new else \
            u'Done, {0} to {1}. {2}{3}. Undo in Revit puts it ' \
            u'back.'.format(
                core.scale_text(report.old), after,
                core.count_text(report.placed, u'element holds its place',
                                u'elements hold their place'),
                u' and the view is held on {0}'.format(
                    core.count_text(report.sheets, u'sheet'))
                if report.sheets else u'')
        self.last_notes = list(report.notes)
        if report.overlaps:
            self.touching = tuple(report.overlaps)
            self.last_notes.insert(0, u'{0} now {1} what is next to '
                                      u'{2}.'.format(
                core.count_text(len(report.overlaps), u'family', u'families'),
                u'touches' if len(report.overlaps) == 1 else u'touch',
                u'it' if len(report.overlaps) == 1 else u'them'))
        self.touching = self.touching or tuple(report.grown)
        self._fill(shot)
        self.ask_next = True
        if self.chrome.drawer.parked:
            self._landed(True)
        else:
            self.chrome.drawer.park()

    # ------------------------------------------------ happy with the change?
    def _landed(self, parked):
        """The window has finished sliding, one way or the other."""
        if not parked:
            self._stop_asking()
        elif self.ask_next:
            self.ask_next = False
            self._ask()

    def _ask(self):
        self._stop_asking()
        bar = ui.load_window('ConfirmBar.xaml')
        ui.paint(bar, self._theme())
        find = bar.FindName
        find('AskDetail').Text = self.result.split(u'. ')[0].rstrip(u'.')
        if self.last_notes:
            find('AskNote').Text = u'\n'.join(self.last_notes[:3])
            find('AskNote').Visibility = seen(True)
        find('ConfirmBtn').Click += ui.guard(self.log, self._on_confirm)
        find('ChangeBtn').Click += ui.guard(self.log, self._on_change)
        find('AskBar').MouseLeftButtonDown += ui.guard(
            self.log, lambda s, a: bar.DragMove())
        bar.Closed += ui.guard(self.log, self._on_ask_closed)
        WindowInteropHelper(bar).Owner = \
            WindowInteropHelper(self.window).Owner
        self.asking = bar
        bar.Show()
        # over the parked bar, once its own size is known
        w = self.window
        area = ui.work_area(w)
        left = w.Left + (w.ActualWidth - bar.ActualWidth) / 2.0
        bar.Left = max(area[0], min(left, area[0] + area[2] -
                                    bar.ActualWidth))
        bar.Top = max(area[1], self.chrome.drawer.parked_at -
                      bar.ActualHeight - 10.0)

    def _stop_asking(self):
        bar, self.asking = self.asking, None
        if bar is not None:
            bar.Close()

    def _on_confirm(self, sender, args):
        self._stop_asking()
        self.window.Close()

    def _on_change(self, sender, args):
        self._stop_asking()
        self.chrome.drawer.reopen()

    def _on_ask_closed(self, sender, args):
        if self.asking is not None:     # closed without an answer
            self.asking = None
            self.chrome.drawer.reopen()

    def _on_closed(self, sender, args):
        self.ask_next = False
        self._stop_asking()
        del self.runner.jobs[:]     # a run still waiting is called off
        wide, high = self.chrome.size_to_keep()
        self.settings['width'] = str(int(wide))
        self.settings['height'] = str(int(high))
        core.save_settings(self.settings)
        self.log.flush()
        AppDomain.CurrentDomain.SetData(LIVE, None)


# one window, kept from being collected while it is open
_OPEN = []


def launch(uiapp):
    settings = core.load_settings()
    log = core.Log(settings['debug'] == '1')
    log(u'Legend Scaler {0}, Revit {1}, assemblies skipped: {2}'.format(
        __version__, uiapp.Application.VersionNumber,
        u', '.join(lgs_clr.MISSING) or u'none'))
    old = AppDomain.CurrentDomain.GetData(LIVE)
    if old is not None:
        try:
            old.Close()     # it may belong to an engine that has gone
        except Exception as problem:
            log.error(u'closing the last window', problem)
    tool = LegendScalerWindow(uiapp, log, settings)
    tool.show_first(uiapp)
    del _OPEN[:]
    _OPEN.append(tool)
    AppDomain.CurrentDomain.SetData(LIVE, tool.window)
    tool.window.Show()
    log.flush()
    return tool

