# -*- coding: utf-8 -*-
"""Legend Scaler - reading the view and writing the new layout.

Nothing here decides where an element goes: that is lgs_core.Plan. This module
measures, asks the plan, moves, then measures again."""

import lgs_clr  # noqa: F401  (assemblies first)

from System.Collections.Generic import HashSet, List

import Autodesk.Revit.DB as DB

import lgs_core as core

PAPER_TOL = 0.2 / core.MM     # 0.2 mm on paper counts as landed


# ==========================================================================
# small helpers that hide the differences between releases
# ==========================================================================
def eid_value(element_id):
    if element_id is None:
        return -1
    try:
        return element_id.Value
    except Exception:
        pass
    try:
        return getattr(element_id, 'IntegerValue')
    except Exception:
        return -1


def key_of(thing):
    """An element's or an id's number as text."""
    try:
        thing = thing.Id
    except Exception:
        pass
    return u'{0}'.format(eid_value(thing))


def bip(name):
    return getattr(DB.BuiltInParameter, name, None)


_CATEGORIES = {}


def category_number(name):
    if name not in _CATEGORIES:
        member = getattr(DB.BuiltInCategory, name, None)
        _CATEGORIES[name] = None if member is None else int(member)
    return _CATEGORIES[name]


def category_is(element, *names):
    try:
        have = eid_value(element.Category.Id)
    except Exception:
        return False
    return have in [category_number(name) for name in names]


def is_a(element, *names):
    for name in names:
        cls = getattr(DB, name, None)
        if cls is not None and isinstance(element, cls):
            return True
    return False


def name_of(element, fallback=u''):
    try:
        return u'{0}'.format(element.Name)
    except Exception:
        pass
    try:
        return u'{0}'.format(DB.Element.Name.GetValue(element))
    except Exception:
        return fallback


def set_name(element, name):
    """Which of the two works depends on the IronPython version."""
    try:
        element.Name = name
    except Exception:
        DB.Element.Name.SetValue(element, name)


def id_list(ids):
    out = List[DB.ElementId]()
    for one in ids:
        out.Add(one)
    return out


def id_set(ids):
    out = HashSet[DB.ElementId]()
    for one in ids:
        out.Add(one)
    return out


def flat(p):
    return (p.X, p.Y)


def view_word(view):
    return u'Legend' if view.ViewType == DB.ViewType.Legend \
        else u'Drafting view'


# ==========================================================================
# which view
# ==========================================================================
def is_scalable(view):
    try:
        return (not view.IsTemplate and
                view.ViewType in (DB.ViewType.Legend,
                                  DB.ViewType.DraftingView))
    except Exception:
        return False


def find_view(uidoc):
    """The open legend or drafting view - or, with a sheet open, the one whose
    viewport is selected; or one picked in the Project Browser."""
    doc = uidoc.Document
    active = uidoc.ActiveView
    if is_scalable(active):
        return active
    try:
        picked = list(uidoc.Selection.GetElementIds())
    except Exception:
        picked = []
    for one in picked:
        element = doc.GetElement(one)
        if is_a(element, 'Viewport'):
            element = doc.GetElement(element.ViewId)
        if element is not None and is_a(element, 'View') and \
                is_scalable(element):
            return element
    return None


def scale_template(doc, view):
    """The view template that holds this view's scale, or None."""
    template = doc.GetElement(view.ViewTemplateId)
    if template is None:
        return None
    names = ('VIEW_SCALE', 'VIEW_SCALE_PULLDOWN_METRIC',
             'VIEW_SCALE_PULLDOWN_IMPERIAL')
    wanted = set()
    for name in names:
        member = bip(name)
        if member is not None:
            wanted.add(int(member))
    try:
        can = set(eid_value(i) for i in template.GetTemplateParameterIds())
        free = set(eid_value(i) for i in
                   template.GetNonControlledTemplateParameterIds())
    except Exception:
        return template
    return template if (wanted & can) - free else None


# ==========================================================================
# reading
# ==========================================================================
def box_in(element, view):
    """The element's box in the view. A hidden element has none there, so its
    own box stands in."""
    for where in (view, None):
        try:
            b = element.get_BoundingBox(where)
        except Exception:
            b = None
        if b is not None:
            return (b.Min.X, b.Min.Y, b.Max.X, b.Max.Y)
    return None


def curve_points(curve, most=24):
    try:
        points = [flat(p) for p in curve.Tessellate()]
    except Exception:
        points = [flat(curve.GetEndPoint(0)), flat(curve.GetEndPoint(1))]
    if len(points) > most:
        step = (len(points) - 1) / float(most - 1)
        points = [points[int(round(i * step))] for i in range(most)]
    return points


def leader_points(holder):
    out = []
    try:
        leaders = list(holder.GetLeaders())
    except Exception:
        return out
    for leader in leaders:
        for name in ('End', 'Elbow'):
            try:
                out.append((name.lower(), flat(getattr(leader, name))))
            except Exception:
                pass
    return out


def tag_points(tag):
    """A tag's elbows, and its leader ends where they are free. An attached
    end follows the element by itself."""
    out = []
    try:
        if not tag.HasLeader:
            return out
        refs = list(tag.GetTaggedReferences())
    except Exception:
        return out
    for ref in refs:
        try:
            if tag.LeaderEndCondition == DB.LeaderEndCondition.Free:
                out.append(('end', flat(tag.GetLeaderEnd(ref))))
        except Exception:
            pass
        try:
            if tag.HasLeaderElbow(ref):
                out.append(('elbow', flat(tag.GetLeaderElbow(ref))))
        except Exception:
            pass
    return out


class Drawing(object):
    """What an element looks like in a view, as curves and polylines."""

    def __init__(self):
        self.curves = []        # (curve, graphics style id)
        self.chains = []        # ([points], graphics style id)
        self.fills = 0
        self.solid = False      # real 3D, which has no single flat outline


def drawing_of(doc, element, view):
    out = Drawing()
    options = DB.Options()
    options.View = view
    _walk(doc, element.get_Geometry(options), view, out)
    return out


def _walk(doc, things, view, out):
    for thing in things or ():
        style = thing.GraphicsStyleId
        if is_a(thing, 'GeometryInstance'):
            _walk(doc, thing.GetInstanceGeometry(), view, out)
        elif _layer_off(doc, style, view):
            continue
        elif is_a(thing, 'PolyLine'):
            out.chains.append(([flat(p) for p in thing.GetCoordinates()],
                               style))
        elif is_a(thing, 'Curve'):
            out.curves.append((thing, style))
        elif is_a(thing, 'Solid'):
            if abs(thing.Volume) > 1e-9:
                out.solid = True
            elif thing.Edges.Size:
                out.fills += 1
                for edge in thing.Edges:
                    out.curves.append((edge.AsCurve(), style))


def layer_of(doc, style_id):
    style = doc.GetElement(style_id)
    return style.GraphicsStyleCategory if style is not None else None


def _layer_off(doc, style_id, view):
    try:
        layer = layer_of(doc, style_id)
        return layer is not None and view.GetCategoryHidden(layer.Id)
    except Exception:
        return False


def scale_name(view):
    """The name shown in place of the scale, such as N.T.S., or nothing."""
    try:
        if view.get_Parameter(bip('VIEW_SCALE_HAVENAME')).AsInteger() != 1:
            return u''
        return core.clean_name(
            view.get_Parameter(bip('VIEW_SCALE_CUSTOMNAME')).AsString())
    except Exception:
        return u''


def text_box(note, view, scale):
    """The text on its own. Revit's box takes in the leaders as well, which
    would have a note overlapping everything it points at."""
    try:
        if note.LeaderCount == 0:
            return box_in(note, view)
        x, y = flat(note.Coord)
        w, h = note.Width * scale, note.Height * scale
        across = u'{0}'.format(note.HorizontalAlignment)
        left = x - (w / 2.0 if across == u'Center' else
                    w if across == u'Right' else 0.0)
        down = u'{0}'.format(note.VerticalAlignment)
        top = y + (h / 2.0 if down == u'Middle' else
                   h if down == u'Bottom' else 0.0)
        return (left, top - h, left + w, top)
    except Exception:
        return box_in(note, view)


def host_length(element, box):
    """A wall, floor or pipe sample's Host Length, when that is what sets its
    size. Doors carry the parameter too, for the wall they are shown in, and
    theirs is left alone unless it is what is seen."""
    member = bip('LEGEND_COMPONENT_LENGTH')
    if member is None:
        return None
    try:
        p = element.get_Parameter(member)
        if p is None or p.IsReadOnly or not p.HasValue:
            return None
        value = p.AsDouble()
        near = 0.02 * value
        shows = abs(core.width(box) - value) < near or \
            abs(core.height(box) - value) < near
        return value if value > 0 and shows else None
    except Exception:
        return None


def location_curve(element):
    try:
        where = element.Location
        if is_a(where, 'LocationCurve'):
            return where.Curve
    except Exception:
        pass
    return None


def location_point(element):
    try:
        where = element.Location
        if is_a(where, 'LocationPoint'):
            return flat(where.Point)
    except Exception:
        pass
    return None


SKIP = ('OST_SketchLines', 'OST_Constraints', 'OST_WeakDims', 'OST_Views',
        'OST_Viewports', 'OST_Sheets')


def read_item(element, view, scale):
    """One element as an Item, or None for something with nothing to place."""
    key = key_of(element)
    if is_a(element, 'Group', 'Sketch', 'SketchPlane') or \
            category_is(element, *SKIP):
        return None

    if is_a(element, 'TextNote'):
        return core.Item(key, core.TEXT, text_box(element, view, scale),
                         anchor=flat(element.Coord),
                         leaders=leader_points(element))

    if is_a(element, 'IndependentTag'):
        return core.Item(key, core.TAG, box_in(element, view),
                         anchor=flat(element.TagHeadPosition),
                         leaders=tag_points(element))

    if is_a(element, 'AnnotationSymbol'):
        return core.Item(key, core.SYMBOL, box_in(element, view),
                         anchor=location_point(element),
                         leaders=leader_points(element))

    if is_a(element, 'CurveElement'):
        points = curve_points(element.GeometryCurve)
        return core.Item(key, core.LINE, core.box_of(points),
                         strokes=[points])

    if is_a(element, 'FilledRegion'):
        strokes = []
        for loop in element.GetBoundaries():
            line = []
            for curve in loop:
                line.extend(curve_points(curve, 12))
            if line:
                strokes.append(line)
        box = core.union([core.box_of(s) for s in strokes])
        return core.Item(key, core.REGION, box, strokes=strokes) \
            if box else None

    if is_a(element, 'Dimension'):
        curve = element.Curve
        anchor = flat(curve.Origin) if is_a(curve, 'Line') else None
        refs = []
        try:
            for ref in element.References:
                refs.append(key_of(ref.ElementId))
        except Exception:
            pass
        box = box_in(element, view)
        if box is None and anchor is None:
            return None
        item = core.Item(key, core.DIM, box or anchor + anchor,
                         anchor=anchor, refs=refs)
        item.straight = anchor is not None
        return item

    box = box_in(element, view)
    if box is None:
        at = location_point(element)
        if at is None:
            return None
        box = at + at

    if is_a(element, 'ImageInstance'):
        return core.Item(key, core.IMAGE, box)
    if is_a(element, 'ImportInstance'):
        return core.Item(key, core.IMPORT, box)
    if category_is(element, 'OST_LegendComponents'):
        return core.Item(key, core.COMPONENT, box, loose=True,
                         host=host_length(element, box))
    along = location_curve(element)
    if along is not None:
        return core.Item(key, core.SPAN, box)
    if is_a(element, 'FamilyInstance'):
        return core.Item(key, core.COMPONENT, box)
    return core.Item(key, core.OTHER, box)


def is_drawn(element):
    """False for the view's own workings - sketches, its work plane grid -
    which have no place on the drawing to keep."""
    if is_a(element, 'Group', 'Sketch', 'SketchPlane') or \
            category_is(element, *SKIP):
        return False
    try:
        word = u'{0}'.format(element.Category.CategoryType)
    except Exception:
        return True
    return word in (u'Model', u'Annotation')


class Reading(object):
    """What a view holds. elements: {key: element}."""

    def __init__(self):
        self.items = []
        self.elements = {}
        self.groups = []
        self.lost = []


def collect(doc, view):
    """Everything the view owns, hidden things included: a collector on the
    view alone returns only what is showing, and the rest would be left
    behind at the old spacing."""
    seen = {}
    order = []
    for collector in (DB.FilteredElementCollector(doc).OwnedByView(view.Id),
                      DB.FilteredElementCollector(doc, view.Id)):
        for element in collector.WhereElementIsNotElementType():
            key = key_of(element)
            if key in seen or key == key_of(view):
                continue
            owned = eid_value(element.OwnerViewId) == eid_value(view.Id)
            if not owned and not category_is(element, 'OST_LegendComponents'):
                continue
            seen[key] = True
            order.append(element)
    return order


def read_items(doc, view, log):
    out = Reading()
    for element in collect(doc, view):
        if is_a(element, 'Group'):
            out.groups.append(element)
            continue
        try:
            if element.Category is None:
                continue
            item = read_item(element, view, view.Scale)
        except Exception as problem:
            log.error(u'reading {0}'.format(key_of(element)), problem)
            out.lost.append(key_of(element))
            continue
        if item is None or item.box is None:
            if is_drawn(element):
                log(u'no box: {0} {1}'.format(type(element).__name__,
                                              key_of(element)))
                out.lost.append(key_of(element))
            continue
        out.items.append(item)
        out.elements[item.key] = element
    _find_flat(doc, view, out, log)
    return out


def _find_flat(doc, view, reading, log):
    """Which families are nothing but lines. One with a tag is left out: the
    tag would go with it."""
    tagged = set()
    for item in reading.items:
        if item.kind == core.TAG:
            try:
                for one in reading.elements[item.key] \
                        .GetTaggedLocalElementIds():
                    tagged.add(key_of(one))
            except Exception as problem:
                log.error(u'reading a tag', problem)
    for item in reading.items:
        if item.kind != core.COMPONENT or item.host or item.key in tagged:
            continue
        try:
            seen = drawing_of(doc, reading.elements[item.key], view)
            item.flat = bool(seen.curves or seen.chains) and not seen.solid
        except Exception as problem:
            log.error(u'geometry of {0}'.format(item.key), problem)


def viewports_of(doc, view):
    out = []
    for port in DB.FilteredElementCollector(doc).OfClass(DB.Viewport):
        if eid_value(port.ViewId) == eid_value(view.Id) and \
                doc.GetElement(port.SheetId) is not None:
            out.append(port)
    return out


def sheet_word(doc, port):
    sheet = doc.GetElement(port.SheetId)
    try:
        return u'{0}'.format(sheet.SheetNumber)
    except Exception:
        return name_of(sheet, u'a sheet')


class Snapshot(object):
    """What the window shows about a view."""

    def __init__(self):
        self.ok = False
        self.message = u''
        self.view_id = None
        self.view_key = u''
        self.name = u''
        self.word = u''
        self.scale = 0
        self.scale_name = u''
        self.template = u''
        self.sheets = []
        self.items = []
        self.dims = 0
        self.groups = 0
        self.lost = 0


def snapshot(uidoc, log):
    shot = Snapshot()
    if uidoc is None:
        shot.message = u'Open a project first.'
        return shot
    doc = uidoc.Document
    view = find_view(uidoc)
    if view is None:
        shot.message = (u'Open a legend or a drafting view, or select one '
                        u'on a sheet.')
        return shot
    reading = read_items(doc, view, log)
    shot.ok = True
    shot.view_id = view.Id
    shot.view_key = key_of(view)
    shot.name = name_of(view)
    shot.word = view_word(view)
    shot.scale = int(view.Scale)
    shot.scale_name = scale_name(view)
    template = scale_template(doc, view)
    shot.template = name_of(template) if template is not None else u''
    shot.sheets = sorted(sheet_word(doc, p) for p in viewports_of(doc, view))
    shot.items = reading.items
    shot.dims = len([i for i in reading.items if i.kind == core.DIM])
    shot.groups = len(reading.groups)
    shot.lost = len(reading.lost)
    log(u'read {0} "{1}" at 1:{2}: {3}; {4} group(s), {5} unreadable'.format(
        shot.word, shot.name, shot.scale, core.contents_text(shot.items),
        shot.groups, shot.lost))
    return shot


def glance(uidoc):
    """Enough to tell whether the view needs reading again, without reading
    it: which view, its scale, its template and how much it owns."""
    if uidoc is None:
        return None
    view = find_view(uidoc)
    if view is None:
        return None
    owned = DB.FilteredElementCollector(uidoc.Document) \
        .OwnedByView(view.Id).GetElementCount()
    return (uidoc.Document.Title, key_of(view), int(view.Scale),
            scale_name(view), eid_value(view.ViewTemplateId), owned)


# ==========================================================================
# writing
# ==========================================================================
class Failures(DB.IFailuresPreprocessor):
    """Warnings are cleared; an error is kept as words and the step undone."""

    def __init__(self):
        self.errors = []

    def PreprocessFailures(self, accessor):
        stop = False
        for failure in list(accessor.GetFailureMessages()):
            if failure.GetSeverity() == DB.FailureSeverity.Warning:
                accessor.DeleteWarning(failure)
            else:
                self.errors.append(u'{0}'.format(failure.GetDescriptionText()))
                stop = True
        return DB.FailureProcessingResult.ProceedWithRollBack if stop \
            else DB.FailureProcessingResult.Continue


class Refused(Exception):
    """A reason, in words, for stopping and putting everything back."""


class Step(object):
    """One transaction that either commits or raises Refused."""

    def __init__(self, doc, title):
        self.failures = Failures()
        self.transaction = DB.Transaction(doc, title)

    def __enter__(self):
        self.transaction.Start()
        options = self.transaction.GetFailureHandlingOptions()
        options.SetFailuresPreprocessor(self.failures)
        options.SetClearAfterRollback(True)
        self.transaction.SetFailureHandlingOptions(options)
        return self

    def __exit__(self, kind, problem, trace):
        if kind is not None:
            if self.transaction.HasStarted() and \
                    not self.transaction.HasEnded():
                self.transaction.RollBack()
            return False
        status = self.transaction.Commit()
        if status != DB.TransactionStatus.Committed:
            raise Refused(u'; '.join(self.failures.errors[:3]) or
                          u'Revit undid the change without saying why')
        return False


class Report(object):
    def __init__(self):
        self.ok = False
        self.message = u''
        self.old = self.new = 0
        self.placed = 0
        self.texts = 0
        self.notes = []
        self.overlaps = []
        self.grown = []         # families that print at another size now
        self.sheets = 0


class Scaler(object):
    """Changes one view's scale and puts everything back where it printed."""

    def __init__(self, uidoc, view, new, resize, hold_sheets, free_template,
                 log, redraw=False, name=None, explode=True):
        self.uidoc = uidoc
        self.doc = uidoc.Document
        self.view = view
        self.old = int(view.Scale)
        self.new = int(new)
        self.resize = resize
        self.hold_sheets = hold_sheets
        self.free_template = free_template
        self.redraw = redraw
        self.explode = explode
        self.name = name        # None leaves the scale's name alone
        self.log = log
        self.report = Report()
        self.report.old, self.report.new = self.old, self.new
        self.swapped = {}       # old key -> the ElementId that replaced it
        self.probed = {}        # key -> its box before moving, new scale
        self.redrawn = set()    # keys that are now groups of detail lines
        self.rescaled = set()   # CAD types already given their new scale
        self.dropped = self.fills = 0
        self.kept = []          # words for what could not be resized
        self.reading = None
        self.plan = None
        self.widths = {}        # text key -> its width on paper
        self.closed_ports = set()

    # ------------------------------------------------------------ the run
    def run(self):
        corners = self._corners()
        try:
            self._borrow()
        except Refused as problem:
            self.report.message = u'{0}'.format(problem)
            return self.report
        whole = DB.TransactionGroup(
            self.doc, 'Legend Scaler 1:{0} to 1:{1}'.format(self.old,
                                                            self.new))
        whole.Start()
        try:
            if self.new == self.old:
                self._only_name()
                whole.Assimilate()
                self.report.ok = True
                return self.report
            opened = self._open_groups()
            ports = self._note_viewports()
            self._scale()
            self._close_groups(opened)
            self._hold_viewports(ports)
            whole.Assimilate()
        except Exception as problem:
            self.log.error(u'run', problem)
            if whole.HasStarted() and not whole.HasEnded():
                whole.RollBack()
            self.report.message = (u'Nothing was changed. Revit said: '
                                   u'{0}'.format(problem))
            return self.report
        self.report.ok = True
        self._show(corners)
        return self.report

    def _only_name(self):
        with Step(self.doc, 'Name the scale'):
            if self.free_template:
                self.view.ViewTemplateId = DB.ElementId.InvalidElementId
            self._set_name()
        self._check_name()

    def _set_name(self):
        """A custom scale's Display Name. The tick is set on both sides of the
        name, since Revit can clear one when the other changes."""
        if self.name is None:
            return
        has = self.view.get_Parameter(bip('VIEW_SCALE_HAVENAME'))
        shown = self.view.get_Parameter(bip('VIEW_SCALE_CUSTOMNAME'))
        try:
            if self.name:
                has.Set(1)
                shown.Set(self.name)
            has.Set(1 if self.name else 0)
        except Exception as problem:
            self.log.error(u'naming the scale', problem)

    def _check_name(self):
        if self.name is not None and scale_name(self.view) != self.name:
            self.note(u'Revit did not keep the scale name "{0}"'.format(
                self.name) if self.name else
                u'Revit kept the old scale name')

    def note(self, text):
        self.report.notes.append(text)
        self.log(u'note: {0}'.format(text))

    # -------------------------------------------------------- worksharing
    def _borrow(self):
        """In a shared model, take the view and all it holds first. Moving
        half a legend is worse than moving none of it."""
        if not self.doc.IsWorkshared:
            return
        wanted = [self.view.Id]
        wanted.extend(e.Id for e in collect(self.doc, self.view))
        ports = viewports_of(self.doc, self.view) if self.hold_sheets else []
        wanted.extend(p.Id for p in ports)
        got = DB.WorksharingUtils.CheckoutElements(self.doc, id_list(wanted))
        have = set(eid_value(i) for i in got)
        optional = set(eid_value(p.Id) for p in ports)
        for one in wanted:
            value = eid_value(one)
            if value in have:
                continue
            why = self._held(one)
            if not why:
                continue        # Revit lends some ids with their view
            if value in optional:
                self.closed_ports.add(value)
                continue
            raise Refused(u'Nothing was changed: {0}.'.format(why))

    def _held(self, element_id):
        """Why an element cannot be edited here, or nothing if it can."""
        utils = DB.WorksharingUtils
        if utils.GetCheckoutStatus(self.doc, element_id) == \
                DB.CheckoutStatus.OwnedByOtherUser:
            owner = u''
            try:
                owner = utils.GetWorksharingTooltipInfo(self.doc,
                                                        element_id).Owner
            except Exception as problem:
                self.log.error(u'owner', problem)
            return u'{0} has part of this view'.format(owner or
                                                       u'someone else')
        behind = (DB.ModelUpdatesStatus.UpdatedInCentral,
                  DB.ModelUpdatesStatus.DeletedInCentral)
        if utils.GetModelUpdatesStatus(self.doc, element_id) in behind:
            return u'this view has newer changes in the central model, so ' \
                   u'sync first'
        return u''

    # ------------------------------------------------------------- groups
    def _open_groups(self):
        """Notes inside a detail group cannot be re-spaced while it is a
        group, so each is opened, scaled with the rest and grouped again."""
        groups = [g for g in collect(self.doc, self.view)
                  if is_a(g, 'Group') and eid_value(g.GroupId) < 0]
        if not groups:
            return []
        with Step(self.doc, 'Open detail groups'):
            opened = [self._open(g) for g in groups]
        return opened

    def _open(self, group):
        kind = group.GroupType
        node = {'name': name_of(kind, u'Group'), 'type': kind.Id,
                'pinned': bool(group.Pinned), 'ids': [], 'inner': []}
        if group.Pinned:
            group.Pinned = False
        for one in list(group.UngroupMembers()):
            member = self.doc.GetElement(one)
            if is_a(member, 'Group'):
                node['inner'].append(self._open(member))
            else:
                node['ids'].append(one)
        return node

    def _close_groups(self, opened):
        if not opened:
            return
        try:
            with Step(self.doc, 'Group again'):
                taken = set(name_of(t) for t in
                            DB.FilteredElementCollector(self.doc)
                            .OfClass(DB.GroupType))
                for node in opened:
                    self._close(node, taken)
        except Refused as problem:
            self.note(u'{0} left open: {1}'.format(
                core.count_text(len(opened), u'detail group'), problem))

    def _close(self, node, taken):
        ids = [self.swapped.get(key_of(i), i) for i in node['ids']]
        ids = [i for i in ids if self.doc.GetElement(i) is not None]
        for inner in node['inner']:
            again = self._close(inner, taken)
            if again is not None:
                ids.append(again)
        if not ids:
            return None
        group = self.doc.Create.NewGroup(id_list(ids))
        old_kind = self.doc.GetElement(node['type'])
        try:
            spare = old_kind is not None and old_kind.Groups.IsEmpty
        except Exception:
            spare = False
        if old_kind is None:
            # its last copy was in this view and has already been renamed
            name = core.free_name(node['name'], taken)
        elif spare:
            self.doc.Delete(old_kind.Id)
            taken.discard(node['name'])
            name = node['name']
        else:
            name = core.free_name(u'{0} 1-{1}'.format(node['name'],
                                                      self.new), taken)
            self.note(u'Group "{0}" is used elsewhere, so this copy is now '
                      u'"{1}"'.format(node['name'], name))
        try:
            set_name(group.GroupType, name)
            taken.add(name)
        except Exception as problem:
            self.log.error(u'naming a group', problem)
        if node['pinned']:
            group.Pinned = True
        return group.Id

    # ----------------------------------------------------------- the view
    def _scale(self):
        self.reading = read_items(self.doc, self.view, self.log)
        items = self.reading.items
        self.plan = core.Plan(items, self.old, self.new, self.resize,
                              self.redraw, self.explode)
        self.log(u'k = {0}, fixed point {1}, resize {2}, {3} piece(s)'.format(
            self.plan.k, self.plan.fixed, self.resize, len(self.plan.pieces)))
        self.widths = dict((i.key, self.reading.elements[i.key].Width)
                           for i in items if i.kind == core.TEXT)
        order = self._draw_order(items)
        with Step(self.doc, 'Scale and lay out'):
            if self.free_template:
                self.view.ViewTemplateId = DB.ElementId.InvalidElementId
            self._probe()
            self.view.Scale = self.new
            self._set_name()
            self.doc.Regenerate()
            self._note_boxes()
            pinned = self._unpin()
            locked = self._unlock()
            self._resize_drawn()
            self.doc.Regenerate()
            self._move()
            self.doc.Regenerate()
            self._leaders()
            self._text_widths()
            self.doc.Regenerate()
            self._check()
            self._sizes()
            self._restack(order)
            self._lock(locked)
            for key in pinned:      # by key: a region may be a new element
                self._quiet(u'pinning', self._pin,
                            self.reading.elements[key])
        self._check_name()
        if self.reading.lost:
            self.note(u'{0} hidden in the view and stayed put'.format(
                core.count_text(len(self.reading.lost), u'element is',
                                u'elements are')))
        for words in self.kept:
            self.note(words)
        self.report.overlaps = self.plan.new_overlaps(self._measured())
        self.report.texts = len([i for i in items if i.kind == core.TEXT])

    def _quiet(self, what, call, *args):
        try:
            return call(*args)
        except Exception as problem:
            self.log.error(what, problem)
            return None

    @staticmethod
    def _pin(element):
        element.Pinned = True

    def _unpin(self):
        out = []
        for key, element in self.reading.elements.items():
            try:
                if element.Pinned:
                    element.Pinned = False
                    out.append(key)
            except Exception as problem:
                self.log.error(u'unpinning', problem)
        return out

    def _unlock(self):
        """A locked dimension holds its lines at their old spacing."""
        out = []
        if not self.resize:
            return out
        for item in self.reading.items:
            if item.kind != core.DIM:
                continue
            element = self.reading.elements[item.key]
            try:
                parts = list(element.Segments) or [element]
            except Exception:
                parts = [element]
            for part in parts:      # a string of them is locked one by one
                try:
                    if part.IsLocked:
                        part.IsLocked = False
                        out.append(part)
                except Exception as problem:
                    self.log.error(u'unlocking {0}'.format(item.key), problem)
        return out

    def _lock(self, elements):
        for element in elements:
            try:
                element.IsLocked = True
            except Exception as problem:
                self.log.error(u'locking a dimension', problem)

    # --------------------------------------------------------- resizing
    def _transform(self, z):
        k = self.plan.k
        fx, fy = self.plan.fixed
        grow = DB.Transform.Identity.ScaleBasis(k)
        grow.Origin = DB.XYZ(fx * (1.0 - k), fy * (1.0 - k), z * (1.0 - k))
        return grow

    def _grown(self, curve):
        try:
            z = curve.GetEndPoint(0).Z
        except Exception:
            z = 0.0             # a full circle has no ends
        return curve.CreateTransformed(self._transform(z))

    def _short(self, curve):
        try:
            least = self.doc.Application.ShortCurveTolerance
            return curve.ApproximateLength * self.plan.k <= least
        except Exception:
            return False

    def _resize_drawn(self):
        """Lines, regions, line based items, images, CAD and the lengths of
        wall and pipe samples."""
        refused = {}
        if self.resize:
            jobs = {core.LINE: self._resize_line,
                    core.REGION: self._resize_region,
                    core.SPAN: self._resize_span,
                    core.IMAGE: self._resize_image,
                    core.IMPORT: self._resize_import}
            # every line before anything can regenerate, so lines aligned or
            # joined to each other are never seen at two different sizes
            turn = {core.LINE: 0, core.REGION: 2}
            for item in sorted(self.reading.items,
                               key=lambda i: turn.get(i.kind, 1)):
                if item.kind in jobs:
                    done = self._attempt(jobs[item.kind], item)
                elif self.plan.resizes(item):
                    done = self._attempt(self._redraw, item)
                elif item.host:
                    done = self._attempt(self._resize_host, item)
                else:
                    continue
                if not done:
                    refused.setdefault(item.kind, []).append(item.key)
        for kind, one, many in core.KIND_WORDS:
            if kind in refused:
                self.kept.append(u'{0} would not resize, so now {1} {2}'.format(
                    core.count_text(len(refused[kind]), one, many),
                    u'prints' if len(refused[kind]) == 1 else u'print',
                    core.times_text(self.old, self.new)))
                self.log(u'kept size: {0}'.format(u', '.join(refused[kind])))
        cad = len([i for i in self.reading.items
                   if i.kind == core.IMPORT and i.key in self.redrawn])
        if cad:
            self.kept.append(u'{0} exploded, scaled and grouped again'.format(
                core.count_text(cad, u'CAD block')))
        if self.fills:
            self.kept.append(u'{0} in them now an outline'.format(
                core.count_text(self.fills, u'solid fill is',
                                u'solid fills are')))
        if self.dropped:
            self.kept.append(u'{0} too small for Revit to draw at this '
                             u'size'.format(core.count_text(
                                 self.dropped, u'tiny line was',
                                 u'tiny lines were')))

    def _attempt(self, job, item):
        """One element in its own sub-transaction, so a refusal costs that
        element and nothing else."""
        part = DB.SubTransaction(self.doc)
        part.Start()
        try:
            job(item, self.reading.elements[item.key])
            part.Commit()
            return True
        except Exception as problem:
            self.log.error(u'resizing {0} {1}'.format(item.kind, item.key),
                           problem)
            part.RollBack()
            return False

    def _resize_line(self, item, element):
        curve = element.GeometryCurve
        if self._short(curve):
            raise ValueError('too short for Revit at the new size')
        element.SetGeometryCurve(self._grown(curve), True)

    def _resize_span(self, item, element):
        element.Location.Curve = self._grown(element.Location.Curve)

    def _resize_host(self, item, element):
        element.get_Parameter(bip('LEGEND_COMPONENT_LENGTH')).Set(
            item.host * self.plan.k)

    def _resize_image(self, item, element):
        """Measured, so it does not matter whether Revit has already sized the
        picture to suit the new scale."""
        now = box_in(element, self.view)
        factor = core.width(item.box) * self.plan.k / core.width(now)
        wide, high = element.Width * factor, element.Height * factor
        element.Width = wide
        if not element.LockProportions:
            element.Height = high

    def _resize_import(self, item, element):
        """Exploded, scaled and grouped again when that was asked for.
        Otherwise by its own scale factor, or its type's. Those are measured,
        because a parameter that takes a value does not always act on it."""
        if self.explode:
            self._redraw(item, element)
            return
        if eid_value(element.GetTypeId()) in self.rescaled and \
                self._is_resized(item, element):
            return
        for way in (self._scale_instance, self._scale_type):
            if self._attempt(way, item):
                return
        raise ValueError('neither of its scale factors can be changed')

    def _is_resized(self, item, element):
        now = box_in(element, self.view)
        want = max(core.width(item.box), core.height(item.box)) * self.plan.k
        return now is not None and abs(
            max(core.width(now), core.height(now)) - want) <= 0.02 * want

    def _set_factor(self, item, element, holder, name):
        p = holder.get_Parameter(bip(name)) if holder is not None else None
        if p is None or p.IsReadOnly:
            raise ValueError('{0} cannot be changed'.format(name))
        p.Set(p.AsDouble() * self.plan.k)
        self.doc.Regenerate()
        if not self._is_resized(item, element):
            raise ValueError('{0} made no difference'.format(name))

    def _scale_instance(self, item, element):
        self._set_factor(item, element, element, 'IMPORT_INSTANCE_SCALE')

    def _scale_type(self, item, element):
        kind = self.doc.GetElement(element.GetTypeId())
        ours = set(self.reading.elements)
        for other in DB.FilteredElementCollector(self.doc) \
                .OfClass(DB.ImportInstance):
            if eid_value(other.GetTypeId()) == eid_value(kind.Id) and \
                    key_of(other) not in ours:
                raise ValueError('the same CAD import is used elsewhere')
        self._set_factor(item, element, kind, 'IMPORT_SCALE')
        self.rescaled.add(eid_value(kind.Id))

    # -------------------------------------------------- drawn again as lines
    def _redraw(self, item, element):
        """The same picture in detail lines at the new size, grouped so it is
        still one thing to pick up."""
        seen = drawing_of(self.doc, element, self.view)
        if seen.solid:
            raise ValueError('it is a 3D model, not a flat symbol')
        if len(seen.curves) + sum(len(c[0]) for c in seen.chains) > 5000:
            raise ValueError('it has too many lines to redraw')
        least = self.doc.Application.ShortCurveTolerance * 1.05
        made, dropped = [], 0
        for curve, style in seen.curves:
            if self._short(curve):
                dropped += 1
                continue
            one = self._detail(curve.CreateTransformed(self._flatten(curve)),
                               style)
            made.append(one) if one is not None else None
            dropped += one is None
        for points, style in seen.chains:
            grown = core.longer_steps([self.plan.scaled(p) for p in points],
                                      least)
            dropped += not grown
            for a, b in zip(grown, grown[1:]):
                one = self._detail(DB.Line.CreateBound(
                    DB.XYZ(a[0], a[1], 0.0), DB.XYZ(b[0], b[1], 0.0)), style)
                made.append(one) if one is not None else None
        if not made:
            raise ValueError('nothing in it could be redrawn')
        hidden = element.IsHidden(self.view)
        name = core.block_name(self._block(element)) \
            if item.kind == core.IMPORT else None
        self.doc.Delete(element.Id)
        new = made[0]
        if len(made) > 1 or name:
            new = self.doc.Create.NewGroup(id_list(e.Id for e in made))
        if name:
            self._quiet(u'naming a block', self._name_group, new, name)
        if hidden:
            self.view.HideElements(id_list([new.Id]))
        self.swapped[item.key] = new.Id
        self.reading.elements[item.key] = new
        self.redrawn.add(item.key)
        self.dropped += dropped
        self.fills += seen.fills

    def _block(self, element):
        """The CAD block's name, from wherever this import keeps it."""
        kind = self.doc.GetElement(element.GetTypeId())
        for holder in (element, kind):
            try:
                p = holder.get_Parameter(bip('IMPORT_SYMBOL_NAME'))
                name = core.clean_name(p.AsString() or p.AsValueString())
                if name:
                    return name
            except Exception:
                pass            # not every import has one
        name = name_of(kind) if kind is not None else u''
        if not name:
            try:
                name = u'{0}'.format(element.Category.Name)
            except Exception:
                name = u''
        self.log(u'block {0}: named from "{1}"'.format(key_of(element), name))
        return name

    def _name_group(self, group, name):
        taken = set(name_of(t) for t in
                    DB.FilteredElementCollector(self.doc)
                    .OfClass(DB.GroupType))
        set_name(group.GroupType, core.free_name(name, taken))

    def _flatten(self, curve):
        """The plan's scaling, landing on the plane of the view."""
        try:
            z = curve.GetEndPoint(0).Z
        except Exception:
            z = curve.Tessellate()[0].Z
        grow = self._transform(0.0)
        grow.Origin = DB.XYZ(grow.Origin.X, grow.Origin.Y, -self.plan.k * z)
        return grow

    def _detail(self, curve, style):
        try:
            line = self.doc.Create.NewDetailCurve(self.view, curve)
        except Exception as problem:
            self.log.error(u'redrawing a line', problem)
            return None
        self._quiet(u'line look', self._look_like, line, style)
        return line

    def _look_like(self, line, style):
        """Its CAD layer's colour and weight. White and black are left to the
        line style: either would vanish on one canvas or the other."""
        layer = layer_of(self.doc, style)
        if layer is None:
            return
        look = DB.OverrideGraphicSettings()
        c = layer.LineColor
        if c is not None and c.IsValid and \
                60 < int(c.Red) + int(c.Green) + int(c.Blue) < 705:
            look.SetProjectionLineColor(c)
        weight = layer.GetLineWeight(DB.GraphicsStyleType.Projection)
        if weight:
            look.SetProjectionLineWeight(weight)
        self.view.SetElementOverrides(line.Id, look)

    # A filled region's outline cannot be edited from outside, so it is drawn
    # again at the new size and everything about the old one carried over.
    def _resize_region(self, item, element):
        loops = List[DB.CurveLoop]()
        for loop in element.GetBoundaries():
            fresh = DB.CurveLoop()
            for curve in loop:
                if self._short(curve):
                    raise ValueError('an edge is too short for Revit')
                fresh.Append(self._grown(curve))
            loops.Add(fresh)
        styles = self._edge_styles(element)
        new = self._new_region(element, loops)
        self._copy_values(element, new)
        self._set_edge_styles(new, styles)
        look = self.view.GetElementOverrides(element.Id)
        self.view.SetElementOverrides(new.Id, look)
        if element.IsHidden(self.view):
            self.view.HideElements(id_list([new.Id]))
        self.doc.Delete(element.Id)
        self.swapped[item.key] = new.Id
        self.reading.elements[item.key] = new

    def _new_region(self, element, loops):
        maker = getattr(DB.FilledRegion, 'CreateMaskingRegion', None)
        if element.IsMasking and maker is not None:
            try:
                return maker(self.doc, self.view.Id, loops)
            except Exception as problem:
                self.log.error(u'masking region', problem)
        return DB.FilledRegion.Create(self.doc, element.GetTypeId(),
                                      self.view.Id, loops)

    def _edges(self, region):
        out = []
        try:
            for one in region.GetDependentElements(None):
                edge = self.doc.GetElement(one)
                if is_a(edge, 'CurveElement'):
                    points = curve_points(edge.GeometryCurve)
                    out.append((edge, core.centre(core.box_of(points))))
        except Exception as problem:
            self.log.error(u'reading region edges', problem)
        return out

    def _edge_styles(self, region):
        return [(self.plan.scaled(middle), edge.LineStyle.Id)
                for edge, middle in self._edges(region)
                if edge.LineStyle is not None]

    def _set_edge_styles(self, region, styles):
        if not styles:
            return
        if len(set(eid_value(s[1]) for s in styles)) == 1:
            self._quiet(u'region line style', region.SetLineStyleId,
                        styles[0][1])
            return
        self.doc.Regenerate()
        for edge, middle in self._edges(region):
            nearest = min(styles, key=lambda s: (s[0][0] - middle[0]) ** 2 +
                          (s[0][1] - middle[1]) ** 2)
            try:
                edge.LineStyle = self.doc.GetElement(nearest[1])
            except Exception as problem:
                self.log.error(u'region edge style', problem)

    def _copy_values(self, old, new):
        kinds = DB.StorageType
        for p in old.Parameters:
            try:
                if p.IsReadOnly or not p.HasValue:
                    continue
                to = new.get_Parameter(p.Definition)
                if to is None or to.IsReadOnly:
                    continue
                if p.StorageType == kinds.String:
                    to.Set(p.AsString() or '')
                elif p.StorageType == kinds.Double:
                    to.Set(p.AsDouble())
                elif p.StorageType == kinds.Integer:
                    to.Set(p.AsInteger())
            except Exception as problem:
                self.log.error(u'copying a region value', problem)

    # ------------------------------------------------------- draw order
    def _draw_order(self, items):
        """Back to front, noted before any region is drawn again: a new one
        lands on top of everything it used to sit behind."""
        if not self.resize or \
                not [i for i in items if i.kind == core.REGION]:
            return None
        utils = DB.DetailElementOrderUtils
        ids = []
        for item in items:
            one = self.reading.elements[item.key].Id
            try:
                if utils.IsDetailElement(self.doc, self.view, one):
                    ids.append(one)
            except Exception:
                pass
        reader = getattr(utils, 'GetDrawOrderForDetails', None)
        if reader is not None:
            try:
                return [key_of(i) for i in reader(self.view, id_set(ids))]
            except Exception as problem:
                self.log.error(u'reading the draw order', problem)
        return []               # Revit 2023 cannot say

    def _restack(self, order):
        regions = [k for k in self.swapped if k not in self.redrawn]
        if order is None or not regions:
            return
        utils = DB.DetailElementOrderUtils
        try:
            if order:
                first = min(order.index(k) for k in regions if k in order)
                for key in order[first:]:
                    if key in self.reading.elements and \
                            key not in self.redrawn:
                        utils.BringToFront(self.doc, self.view,
                                           self.reading.elements[key].Id)
            else:
                for key in sorted(regions, key=int, reverse=True):
                    utils.SendToBack(self.doc, self.view, self.swapped[key])
        except Exception as problem:
            self.log.error(u'draw order', problem)
            self.note(u'Check the filled regions sit behind their text')

    # ---------------------------------------------------------- placing
    def _anchor_now(self, item):
        """Where the element's anchor is at this moment, measured the same way
        as before. Symbols nested in a family change size with the scale, so
        the middle of a component has to be taken again."""
        element = self.reading.elements[item.key]
        if item.kind == core.TEXT:
            return flat(element.Coord)
        if item.kind == core.TAG:
            return flat(element.TagHeadPosition)
        if item.kind == core.SYMBOL:
            at = location_point(element)
            if at is not None:
                return at
        if item.kind == core.LINE:
            return core.centre(core.box_of(
                curve_points(element.GeometryCurve)))
        if item.kind == core.REGION:
            points = []
            for loop in element.GetBoundaries():
                for curve in loop:
                    points.extend(curve_points(curve, 12))
            return core.centre(core.box_of(points))
        box = box_in(element, self.view)
        first = self.probed.get(item.key)
        if box and first:       # the symbol has gone as far as its box has
            return (item.anchor[0] + box[0] - first[0],
                    item.anchor[1] + box[1] - first[1])
        return core.centre(box) if box else item.anchor

    def _gap(self, item):
        now = self._anchor_now(item)
        to = self.plan.target(item)
        return (to[0] - now[0], to[1] - now[1])

    def _far(self, gap):
        return max(abs(gap[0]), abs(gap[1])) > PAPER_TOL * self.new

    def _shift(self, item, gap):
        element = self.reading.elements[item.key]
        if item.kind == core.TAG:
            head = element.TagHeadPosition
            element.TagHeadPosition = DB.XYZ(head.X + gap[0], head.Y + gap[1],
                                             head.Z)
            return
        DB.ElementTransformUtils.MoveElement(
            self.doc, element.Id, DB.XYZ(gap[0], gap[1], 0.0))

    def _move(self):
        moved_as_one = set()
        for piece in self.plan.pieces:
            if len(piece.keys) < 2:
                continue
            ids = id_list(self.reading.elements[k].Id for k in piece.keys)
            try:
                DB.ElementTransformUtils.MoveElements(
                    self.doc, ids,
                    DB.XYZ(piece.delta[0], piece.delta[1], 0.0))
                moved_as_one.update(piece.keys)
            except Exception as problem:
                self.log.error(u'moving a drawing in one', problem)
        gaps = []
        for item in self.reading.items:
            if item.kind == core.DIM or item.key in moved_as_one or \
                    item.key in self.redrawn:      # drawn in its place
                continue
            gaps.append((item, self._quiet(u'measuring', self._gap, item)))
        for item, gap in gaps:
            if gap is not None and max(abs(gap[0]), abs(gap[1])) > 1e-9:
                self._quiet(u'moving {0} {1}'.format(item.kind, item.key),
                            self._shift, item, gap)
        self.doc.Regenerate()
        self._move_dims()

    def _move_dims(self):
        """The ends of a dimension follow what it measures. Only the line
        itself has to be brought across, square to its own direction."""
        curved = 0
        for item in self.reading.items:
            if item.kind != core.DIM:
                continue
            if not item.straight:
                curved += 1
                continue
            element = self.reading.elements[item.key]
            try:
                line = element.Curve
                at, along = flat(line.Origin), flat(line.Direction)
                to = self.plan.target(item)
                across = (-along[1], along[0])
                off = ((to[0] - at[0]) * across[0] +
                       (to[1] - at[1]) * across[1])
                if abs(off) > 1e-9:
                    self._shift(item, (across[0] * off, across[1] * off))
            except Exception as problem:
                self.log.error(u'dimension {0}'.format(item.key), problem)
        if curved:
            self.kept.append(u'{0} not straight, so check where the text '
                             u'sits'.format(core.count_text(
                                 curved, u'dimension is', u'dimensions are')))

    def _leaders(self):
        for item in self.reading.items:
            if not item.leaders:
                continue
            element = self.reading.elements[item.key]
            try:
                if item.kind == core.TAG:
                    self._tag_leaders(item, element)
                else:
                    self._note_leaders(item, element)
            except Exception as problem:
                self.log.error(u'leader on {0}'.format(item.key), problem)
                self.kept.append(u'A leader on {0} needs a look'.format(
                    item.key))

    def _to(self, item, name, point, z):
        x, y = self.plan.leader_point(item, name, point)
        return DB.XYZ(x, y, z)

    def _note_leaders(self, item, element):
        """Ends first: moving an end can take the elbow with it."""
        leaders = list(element.GetLeaders())
        for wanted in ('end', 'elbow'):
            points = [p for n, p in item.leaders if n == wanted]
            for leader, point in zip(leaders, points):
                if wanted == 'end':
                    leader.End = self._to(item, wanted, point, leader.End.Z)
                else:
                    leader.Elbow = self._to(item, wanted, point,
                                            leader.Elbow.Z)

    def _tag_leaders(self, item, element):
        ends = [p for n, p in item.leaders if n == 'end']
        elbows = [p for n, p in item.leaders if n == 'elbow']
        for ref in element.GetTaggedReferences():
            if ends:
                z = element.GetLeaderEnd(ref).Z
                element.SetLeaderEnd(ref, self._to(item, 'end', ends.pop(0),
                                                   z))
            if elbows and element.HasLeaderElbow(ref):
                z = element.GetLeaderElbow(ref).Z
                element.SetLeaderElbow(ref, self._to(item, 'elbow',
                                                     elbows.pop(0), z))

    def _text_widths(self):
        """Revit holds a text box's width on paper, so there should be nothing
        to do here. It is checked, not assumed: a note whose box has changed
        would wrap differently and push its row out of line."""
        for key, was in self.widths.items():
            note = self.reading.elements[key]
            try:
                if abs(note.Width - was) > 1e-6:
                    self.log(u'text {0}: width {1} back to {2}'.format(
                        key, note.Width, was))
                    note.Width = min(max(was, note.GetMinimumAllowedWidth()),
                                     note.GetMaximumAllowedWidth())
            except Exception as problem:
                self.log.error(u'text width {0}'.format(key), problem)

    def _check(self):
        """Measure everything again, put right whatever is off, and count only
        what is really in place."""
        off = self._off()
        if off:
            self.log(u'second pass on {0}'.format(
                u', '.join(i.key for i, _ in off)))
            for item, gap in off:
                self._quiet(u'second pass {0}'.format(item.key),
                            self._shift, item, gap)
            self.doc.Regenerate()
            self._leaders()     # a note takes its leaders along when it moves
            off = self._off()
        placeable = [i for i in self.reading.items if i.kind != core.DIM]
        self.report.placed = len(placeable) - len(off)
        if off:
            self.kept.append(u'{0} would not go where it should'.format(
                core.count_text(len(off), u'element')))
            for item, gap in off:
                self.log(u'off: {0} {1} by {2}'.format(item.kind, item.key,
                                                       gap))

    def _sizes(self):
        """How big each family really prints now. It cannot be worked out
        beforehand: a symbol nested in one is sized on paper, its body is
        not. The biggest are the ones that hide or swamp the rest."""
        grown = []
        for item in self.reading.items:
            if item.kind not in core.REAL or item.key in self.redrawn:
                continue
            box = box_in(self.reading.elements[item.key], self.view)
            was = max(core.width(item.box), core.height(item.box)) / self.old
            if box is None or was <= 0:
                self.log(u'{0} has nothing to show at this scale'.format(
                    item.key))
                continue
            now = max(core.width(box), core.height(box)) / self.new
            self.log(u'family {0} "{1}": {2:.1f} mm on paper, was {3:.1f}'
                     .format(item.key,
                             name_of(self.reading.elements[item.key]),
                             now * core.MM, was * core.MM))
            if now > 2.5 * was or was > 2.5 * now:      # more than a step
                grown.append((now / was, item.key))
        self.report.grown = [key for _, key in grown]
        if grown:
            big = max(grown)[0]
            words = u'up to {0:.0f} times larger'.format(big) if big > 1 \
                else u'much smaller'
            self.kept.append(u'{0} {1} {2}, as families keep their real '
                             u'size'.format(
                core.count_text(len(grown), u'family', u'families'),
                u'prints' if len(grown) == 1 else u'print', words))

    def _probe(self):
        """Find the symbol inside each family and hold that in place. The box
        round a family also takes in its body and its room calculation point,
        so the middle of the box is no guide to where the symbol is."""
        items = [i for i in self.reading.items if i.kind in core.REAL and
                 not i.host and i.key not in self.plan.piece_of]
        if not items:
            return
        pins = self._pins(items)
        items = [i for i in items if i.key in pins]
        dotted = dict((i.key, self._has_calc_point(i)) for i in items)
        origins = {}
        for key, at in self._swap_origins(
                [i for i in items if i.loose], pins, dotted).items():
            origins[key] = (at, u'type swap')
        for item in items:
            if item.key not in origins and (pins[item.key][0] or
                                            pins[item.key][1]):
                at = self._quiet(u'insertion of {0}'.format(item.key),
                                 self._geometry_origin, item, pins[item.key])
                if at is not None:
                    origins[item.key] = (at, u'geometry')
        rows = [core.centre(i.box)[1] for i in self.reading.items
                if i.kind == core.TEXT]
        column = core.median([sum(pins[i.key][0]) / 2.0 for i in items
                              if core.agree(pins[i.key][0])])
        for item in items:
            xs, ys = pins[item.key]
            at, source = origins.get(item.key, (None, u'none'))
            middle = item.anchor
            item.anchor = (
                core.choose_pin(xs, at[0] if at else None,
                                [column] if column is not None else [],
                                middle[0], dotted[item.key]),
                core.choose_pin(ys, at[1] if at else None, rows, middle[1],
                                dotted[item.key]))
            self.probed[item.key] = None
            self.log(u'family {0} "{1}": pins x {2} y {3}, insertion {4} '
                     u'({5}), calc point {7}, held at {6}'.format(
                         item.key,
                         name_of(self.reading.elements[item.key]),
                         self._mm(xs, middle[0]), self._mm(ys, middle[1]),
                         [self._mm([at[n]], middle[n])[0]
                          for n in (0, 1)] if at else u'-', source,
                         [self._mm([item.anchor[n]], middle[n])[0]
                          for n in (0, 1)], dotted[item.key]))

    @staticmethod
    def _mm(values, start):
        return [int(round((v - start) * core.MM)) for v in values]

    def _pins(self, items):
        """{key: pins}, from each family's box at the two probe scales."""
        seen = []
        for scale in core.PROBE:
            self.view.Scale = scale
            self.doc.Regenerate()
            seen.append(dict((i.key, box_in(self.reading.elements[i.key],
                                            self.view)) for i in items))
        return dict((i.key, core.pins_of(seen[0][i.key], seen[1][i.key]))
                    for i in items if seen[0][i.key] and seen[1][i.key])

    def _geometry_origin(self, item, pins):
        """The insertion point, from a placed family's location or from the
        geometry's own placement. Believed only when it falls on a pin: some
        legend components give one that has nothing to do with the view."""
        element = self.reading.elements[item.key]
        at = location_point(element)
        if at is not None:
            return at
        options = DB.Options()
        options.View = self.view
        for thing in element.get_Geometry(options) or ():
            if not is_a(thing, 'GeometryInstance'):
                continue
            at = flat(thing.Transform.Origin)
            if all(not pins[n] or min(abs(p - at[n]) for p in pins[n]) <=
                   core.SAME for n in (0, 1)):
                return at
            self.log(u'geometry of {0} is placed {1} mm from its middle, '
                     u'not used'.format(item.key, [
                         self._mm([at[n]], item.anchor[n])[0]
                         for n in (0, 1)]))
        return None

    def _has_calc_point(self, item):
        """The family's own Room Calculation Point setting, or None when it
        cannot be read."""
        element = self.reading.elements[item.key]
        try:
            p = element.get_Parameter(bip('LEGEND_COMPONENT'))
            kind = self.doc.GetElement(p.AsElementId() if p is not None
                                       else element.GetTypeId())
            return kind.Family.get_Parameter(
                bip('ROOM_CALCULATION_POINT')).AsInteger() == 1
        except Exception:
            return None

    def _swap_origins(self, items, own, dotted):
        """A legend component has no insertion point to read, but it keeps the
        same one when its family is changed. So all of them are lent one and
        the same family and measured, then given their own back by undoing the
        step. How far the stand-in itself is out is settled by the rest."""
        which, facing = bip('LEGEND_COMPONENT'), bip('LEGEND_COMPONENT_VIEW')
        ready = [i for i in items if core.one_point(own[i.key]) and
                 self.reading.elements[i.key].get_Parameter(which) is not None]
        if not ready:
            return {}
        ready.sort(key=lambda i: {False: 0, None: 1, True: 2}[dotted[i.key]])
        lender = self.reading.elements[ready[0].key]
        found = {}
        part = DB.SubTransaction(self.doc)
        part.Start()
        try:
            kind = lender.get_Parameter(which).AsElementId()
            way = lender.get_Parameter(facing)
            way = way.AsInteger() if way is not None else None
            lent = []
            for item in items:
                element = self.reading.elements[item.key]
                try:
                    if element.Pinned:
                        element.Pinned = False
                    element.get_Parameter(which).Set(kind)
                    if way is not None:
                        element.get_Parameter(facing).Set(way)
                    lent.append(item)
                except Exception as problem:
                    self.log.error(u'lending to {0}'.format(item.key),
                                   problem)
            for key, pins in self._pins(lent).items():
                at = core.one_point(pins)
                if at is not None:
                    found[key] = at
        except Exception as problem:
            self.log.error(u'finding insertion points', problem)
        part.RollBack()
        self.doc.Regenerate()
        votes = []
        for key, at in found.items():
            mine = core.one_point(own[key])
            if mine is not None:
                votes.append((mine[0] - at[0], mine[1] - at[1],
                              dotted[key] is False))
        out = core.shared_offset(votes)
        self.log(u'stand-in {0}: {1} lent, {2} votes, out by {3}'.format(
            name_of(lender), len(found), len(votes),
            self._mm(out, 0) if out else u'- (not settled)'))
        if out is None:
            return {}
        return dict((k, (at[0] + out[0], at[1] + out[1]))
                    for k, at in found.items())

    def _note_boxes(self):
        for key in list(self.probed):
            box = box_in(self.reading.elements[key], self.view)
            if box is None:
                del self.probed[key]
            else:
                self.probed[key] = box

    def _measured(self):
        out = {}
        for item in self.reading.items:
            if item.kind in core.REAL and item.key not in self.redrawn:
                out[item.key] = box_in(self.reading.elements[item.key],
                                       self.view)
        return out

    def _off(self):
        out = []
        for item in self.reading.items:
            if item.kind == core.DIM or item.key in self.redrawn:
                continue
            gap = self._quiet(u'checking', self._gap, item)
            if gap is not None and self._far(gap):
                out.append((item, gap))
        return out

    # -------------------------------------------------------- the sheets
    def _outline(self):
        o = self.view.Outline
        return ((o.Min.U + o.Max.U) / 2.0, (o.Min.V + o.Max.V) / 2.0)

    def _uv(self, p):
        """A point of the view measured the way View.Outline measures."""
        origin = self.view.Origin
        return (p[0] - origin.X, p[1] - origin.Y)

    @staticmethod
    def _turned(port):
        word = u'{0}'.format(port.Rotation)
        if word == u'Clockwise':
            return core.CLOCKWISE
        if word == u'Counterclockwise':
            return core.ANTICLOCKWISE
        return core.NONE

    def _note_viewports(self):
        if not self.hold_sheets:
            return []
        out = []
        for port in viewports_of(self.doc, self.view):
            if eid_value(port.Id) in self.closed_ports:
                self.note(u'Sheet {0} is in use by someone else, so check the '
                          u'view on it'.format(sheet_word(self.doc, port)))
                continue
            try:
                out.append((port, flat(port.GetBoxCenter()), self._outline(),
                            self._turned(port)))
            except Exception as problem:
                self.log.error(u'viewport', problem)
        return out

    def _hold_viewports(self, ports):
        """The viewport's middle is the middle of whatever the view holds, and
        that moves when families print at a new size. The layout's fixed point
        is what has to stay still on the sheet."""
        if not ports:
            return
        fixed = self._uv(self.plan.fixed)
        try:
            with Step(self.doc, 'Hold the view on its sheets'):
                self.doc.Regenerate()
                outline = self._outline()
                for port, middle, before, rotation in ports:
                    spot = core.on_sheet(middle, before, self.old, fixed,
                                         rotation)
                    to = core.viewport_centre(spot, outline, self.new, fixed,
                                              rotation)
                    pinned = port.Pinned
                    if pinned:
                        port.Pinned = False
                    port.SetBoxCenter(DB.XYZ(to[0], to[1],
                                             port.GetBoxCenter().Z))
                    if pinned:
                        port.Pinned = True
            self.report.sheets = len(ports)
        except Exception as problem:
            self.log.error(u'sheets', problem)
            self.note(u'Check where the view sits on its sheets')

    # -------------------------------------------------------- the screen
    def _ui_view(self):
        for one in self.uidoc.GetOpenUIViews():
            if eid_value(one.ViewId) == eid_value(self.view.Id):
                return one
        return None

    def _corners(self):
        try:
            return [(p.X, p.Y, p.Z) for p in self._ui_view().GetZoomCorners()]
        except Exception:
            return None         # the view is not open

    def _show(self, corners):
        """Zoom by the same factor, so the screen looks as it did."""
        if not corners:
            return
        try:
            a, b = [DB.XYZ(*(self.plan.scaled(c[:2]) + (c[2],)))
                    for c in corners]
            self._ui_view().ZoomAndCenterRectangle(a, b)
        except Exception as problem:
            self.log.error(u'zoom', problem)
