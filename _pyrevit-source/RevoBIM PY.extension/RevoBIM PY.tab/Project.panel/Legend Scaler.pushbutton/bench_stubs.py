# -*- coding: utf-8 -*-
"""A small Revit and WPF for the bench, under plain Python.

It behaves like Revit where that matters to this tool: text is sized on paper,
a new scale shows only after a regenerate, pinned and grouped elements refuse
to move, a view's collector leaves out what is hidden, a region drawn again
lands on top, and a rollback really puts everything back."""

import copy
import os
import re
import sys
import types


# ==========================================================================
# geometry
# ==========================================================================
class XYZ(object):
    def __init__(self, x=0.0, y=0.0, z=0.0):
        self.X, self.Y, self.Z = float(x), float(y), float(z)


class UV(object):
    def __init__(self, u, v):
        self.U, self.V = u, v


class Bounds(object):
    def __init__(self, low, high):
        self.Min, self.Max = low, high


class Transform(object):
    def __init__(self, k=1.0, origin=None):
        self.k = k
        self.Origin = origin or XYZ()

    def ScaleBasis(self, k):
        return Transform(self.k * k, self.Origin)

    def of(self, p):
        return XYZ(self.k * p.X + self.Origin.X, self.k * p.Y + self.Origin.Y,
                   self.k * p.Z + self.Origin.Z)


Transform.Identity = Transform()


class Curve(object):
    pass


class Line(Curve):
    def __init__(self, a, b):
        self.a, self.b = a, b

    @property
    def Origin(self):
        return self.a

    @property
    def ApproximateLength(self):
        return ((self.a.X - self.b.X) ** 2 + (self.a.Y - self.b.Y) ** 2) ** .5

    @property
    def Direction(self):
        n = self.ApproximateLength
        return XYZ((self.b.X - self.a.X) / n, (self.b.Y - self.a.Y) / n)

    def GetEndPoint(self, i):
        return self.b if i else self.a

    def Tessellate(self):
        return [self.a, self.b]

    @staticmethod
    def CreateBound(a, b):
        return Line(a, b)

    def CreateTransformed(self, t):
        return Line(t.of(self.a), t.of(self.b))


class Circle(Curve):
    """Closed, so it has no ends to ask for."""

    def __init__(self, c, r):
        self.c, self.r = c, r

    @property
    def ApproximateLength(self):
        return 6.2831853 * self.r

    def GetEndPoint(self, i):
        raise Exception('The curve is not bound')

    def Tessellate(self):
        c, r = self.c, self.r
        return [XYZ(c.X + r, c.Y), XYZ(c.X, c.Y + r), XYZ(c.X - r, c.Y),
                XYZ(c.X, c.Y - r), XYZ(c.X + r, c.Y)]

    def CreateTransformed(self, t):
        return Circle(t.of(self.c), self.r * t.k)


class CurveLoop(object):
    def __init__(self, curves=None):
        self.curves = list(curves or [])

    def Append(self, curve):
        if curve.ApproximateLength < 0.0026:
            raise Exception('Curve length is too small')
        self.curves.append(curve)

    def __iter__(self):
        return iter(self.curves)


# ==========================================================================
# enums and collections
# ==========================================================================
class Member(object):
    def __init__(self, name, value):
        self.name, self.value = name, value

    def __int__(self):
        return self.value

    def __str__(self):
        return self.name

    __repr__ = __str__


def enum(*names):
    cls = type('Enum', (object,), {})
    for n, name in enumerate(names):
        setattr(cls, name, Member(name, n))
    return cls


class _Generic(type):
    def __getitem__(cls, item):
        return cls


class List(list, metaclass=_Generic):
    def Add(self, item):
        self.append(item)


class HashSet(list, metaclass=_Generic):
    def Add(self, item):
        self.append(item)


class ElementId(object):
    def __init__(self, value):
        self.Value = value


ElementId.InvalidElementId = ElementId(-1)

ViewType = enum('FloorPlan', 'DraftingView', 'Legend', 'DrawingSheet')
CurveElementType = enum('Invalid', 'DetailCurve')
StorageType = enum('None_', 'Integer', 'Double', 'String', 'ElementId')
LeaderEndCondition = enum('Attached', 'Free')
FailureSeverity = enum('None_', 'Warning', 'Error')
FailureProcessingResult = enum('Continue', 'ProceedWithCommit',
                               'ProceedWithRollBack')
TransactionStatus = enum('Uninitialized', 'Started', 'RolledBack', 'Committed')
CheckoutStatus = enum('OwnedByCurrentUser', 'OwnedByOtherUser', 'NotOwned')
ModelUpdatesStatus = enum('CurrentWithCentral', 'NotYetInCentral',
                          'DeletedInCentral', 'UpdatedInCentral')
BuiltInCategory = enum('OST_LegendComponents', 'OST_Lines', 'OST_SketchLines',
                       'OST_TextNotes', 'OST_DetailComponents',
                       'OST_GenericAnnotation', 'OST_Dimensions',
                       'OST_Constraints', 'OST_WeakDims', 'OST_Views',
                       'OST_Viewports', 'OST_Sheets', 'OST_RasterImages',
                       'OST_IOSDetailGroups')
BuiltInParameter = enum('VIEW_SCALE', 'VIEW_SCALE_PULLDOWN_METRIC',
                        'LEGEND_COMPONENT_LENGTH', 'IMPORT_SCALE',
                        'LEGEND_COMPONENT', 'LEGEND_COMPONENT_VIEW',
                        'ROOM_CALCULATION_POINT',
                        'IMPORT_INSTANCE_SCALE', 'IMPORT_SYMBOL_NAME', 'VIEW_SCALE_HAVENAME',
                        'VIEW_SCALE_CUSTOMNAME')
GraphicsStyleType = enum('None_', 'Projection')


class Category(object):
    def __init__(self, member):
        self.Id = ElementId(int(member))
        self.CategoryType = 'Internal' if member is \
            BuiltInCategory.OST_SketchLines else 'Annotation'


class Parameter(object):
    def __init__(self, definition, value, read_only=False):
        self.Definition = definition
        self.value = value
        self.IsReadOnly = read_only
        self.HasValue = value is not None
        self.StorageType = StorageType.Double if isinstance(value, float) \
            else StorageType.Integer if isinstance(value, int) \
            else StorageType.String

    def AsDouble(self):
        return self.value

    AsString = AsInteger = AsDouble

    def Set(self, value):
        self.value = value


# ==========================================================================
# elements
# ==========================================================================
class Element(object):
    category = None

    def __init__(self, doc, owner=None):
        self.doc = doc
        doc.count += 1
        self.Id = ElementId(doc.count)
        doc.elements[doc.count] = self
        self.OwnerViewId = owner.Id if owner is not None \
            else ElementId.InvalidElementId
        self.GroupId = ElementId.InvalidElementId
        self.Pinned = False
        self.Name = type(self).__name__
        self.Location = None
        self.hidden = False
        self.type_id = ElementId.InvalidElementId
        self.params = {}
        if owner is not None:
            doc.order.append(doc.count)

    @property
    def Category(self):
        return Category(self.category) if self.category else None

    @property
    def Parameters(self):
        return list(self.params.values())

    def get_Parameter(self, which):
        return self.params.get(which)

    def GetTypeId(self):
        return self.type_id

    def get_Geometry(self, options):
        return []

    def IsHidden(self, view):
        return self.hidden

    def get_BoundingBox(self, view):
        if view is not None and self.hidden:
            return None
        b = self.box()
        return Bounds(XYZ(b[0], b[1]), XYZ(b[2], b[3])) if b else None

    def box(self):
        return None

    def view(self):
        return self.doc.GetElement(self.OwnerViewId)

    def move(self, dx, dy):
        raise Exception('{0} cannot be moved'.format(self.Name))


class View(Element):
    def __init__(self, doc, kind, scale, name):
        Element.__init__(self, doc)
        self.ViewType = kind
        self.Name = name
        self.IsTemplate = False
        self.template = ElementId.InvalidElementId
        self.asked = self.live = scale      # live is what is drawn
        self.Origin = XYZ()
        self.overrides = {}
        self.params[BuiltInParameter.VIEW_SCALE_HAVENAME] = Parameter('h', 0)
        self.params[BuiltInParameter.VIEW_SCALE_CUSTOMNAME] = \
            Parameter('n', '')

    def GetCategoryHidden(self, one):
        return False

    @property
    def ViewTemplateId(self):
        return self.template

    @ViewTemplateId.setter
    def ViewTemplateId(self, value):
        self.template = value

    @property
    def Scale(self):
        return self.asked

    @Scale.setter
    def Scale(self, value):
        if self.template.Value > 0:
            raise Exception('The scale is controlled by the view template')
        self.asked = value

    @property
    def Outline(self):
        boxes = [e.box() for e in self.doc.elements.values()
                 if e.OwnerViewId.Value == self.Id.Value and e.box()]
        s = float(self.live)
        return Bounds(UV(min(b[0] for b in boxes) / s,
                         min(b[1] for b in boxes) / s),
                      UV(max(b[2] for b in boxes) / s,
                         max(b[3] for b in boxes) / s))

    def GetTemplateParameterIds(self):
        return [ElementId(int(BuiltInParameter.VIEW_SCALE)), ElementId(99)]

    def GetNonControlledTemplateParameterIds(self):
        return [ElementId(99)]

    def GetElementOverrides(self, one):
        return self.overrides.get(one.Value)

    def SetElementOverrides(self, one, look):
        self.overrides[one.Value] = look

    def HideElements(self, ids):
        for one in ids:
            self.doc.GetElement(one).hidden = True


class ViewSheet(View):
    def __init__(self, doc, number):
        View.__init__(self, doc, ViewType.DrawingSheet, 1, 'Sheet')
        self.SheetNumber = number


class Leader(object):
    def __init__(self, end, elbow):
        self.End, self.Elbow = XYZ(*end), XYZ(*elbow)

    def shift(self, dx, dy):
        self.End = XYZ(self.End.X + dx, self.End.Y + dy)
        self.Elbow = XYZ(self.Elbow.X + dx, self.Elbow.Y + dy)


class TextNote(Element):
    category = BuiltInCategory.OST_TextNotes

    def __init__(self, doc, view, at, wide, high, leaders=()):
        """wide and high are on paper, in feet"""
        Element.__init__(self, doc, view)
        self.Coord = XYZ(*at)
        self.Width, self.Height = wide, high
        self.leaders = [Leader(*pair) for pair in leaders]
        self.HorizontalAlignment = 'Left'
        self.VerticalAlignment = 'Top'

    LeaderCount = property(lambda self: len(self.leaders))

    def GetLeaders(self):
        return self.leaders

    def GetMinimumAllowedWidth(self):
        return 0.001

    def GetMaximumAllowedWidth(self):
        return 10.0

    def box(self):
        s = self.view().live
        x, y = self.Coord.X, self.Coord.Y
        xs = [x, x + self.Width * s] + [k.End.X for k in self.leaders]
        ys = [y, y - self.Height * s] + [k.End.Y for k in self.leaders]
        return (min(xs), min(ys), max(xs), max(ys))

    def move(self, dx, dy):
        self.Coord = XYZ(self.Coord.X + dx, self.Coord.Y + dy)
        for leader in self.leaders:
            leader.shift(dx, dy)


class LocationPoint(object):
    def __init__(self, p):
        self.Point = p


class LocationCurve(object):
    def __init__(self, curve):
        self.Curve = curve


class FamilyInstance(Element):
    category = BuiltInCategory.OST_DetailComponents

    def __init__(self, doc, view, at, wide, high):
        Element.__init__(self, doc, view)
        self.Location = LocationPoint(XYZ(*at))
        self.wide, self.high = wide, high

    def box(self):
        p = self.Location.Point
        return (p.X, p.Y, p.X + self.wide, p.Y + self.high)

    def move(self, dx, dy):
        p = self.Location.Point
        self.Location = LocationPoint(XYZ(p.X + dx, p.Y + dy))


class DetailLineItem(FamilyInstance):
    """A line based detail item, such as a break line."""

    def __init__(self, doc, view, a, b):
        Element.__init__(self, doc, view)
        self.Location = LocationCurve(Line(XYZ(*a), XYZ(*b)))

    def box(self):
        c = self.Location.Curve
        return (min(c.a.X, c.b.X), min(c.a.Y, c.b.Y) - 0.05,
                max(c.a.X, c.b.X), max(c.a.Y, c.b.Y) + 0.05)

    def move(self, dx, dy):
        c = self.Location.Curve
        self.Location.Curve = Line(XYZ(c.a.X + dx, c.a.Y + dy),
                                   XYZ(c.b.X + dx, c.b.Y + dy))


class AnnotationSymbol(FamilyInstance):
    category = BuiltInCategory.OST_GenericAnnotation

    def __init__(self, doc, view, at, wide, high):
        FamilyInstance.__init__(self, doc, view, at, wide, high)
        self.leaders = []

    def GetLeaders(self):
        return self.leaders

    def box(self):
        """Drawn to one side of its insertion point, sized on paper."""
        s = self.view().live
        p = self.Location.Point
        return (p.X, p.Y, p.X + self.wide * s, p.Y + self.high * s)


class LegendComponent(Element):
    """No class of its own in the API and no location either. `mark` is a
    symbol nested on its right side, which is sized on paper."""
    category = BuiltInCategory.OST_LegendComponents

    def __init__(self, doc, view, at, wide, high, mark=0.0, length=None):
        Element.__init__(self, doc, view)
        self.at, self.wide, self.high = at, wide, high
        self.mark = mark
        if length is not None:
            self.params[BuiltInParameter.LEGEND_COMPONENT_LENGTH] = \
                Parameter('Host Length', length)

    def box(self):
        wide = self.wide
        p = self.params.get(BuiltInParameter.LEGEND_COMPONENT_LENGTH)
        if p is not None:
            wide = p.value
        x, y = self.at
        return (x, y, x + wide + self.mark * self.view().live, y + self.high)

    def move(self, dx, dy):
        self.at = (self.at[0] + dx, self.at[1] + dy)


class NestedFamily(LegendComponent):
    """A body at real size and, `off` from its corner, a symbol sized on
    paper: how a fire alarm device is made."""

    def __init__(self, doc, view, at, body, off, paper):
        LegendComponent.__init__(self, doc, view, at, body, body)
        self.off, self.paper = off, paper

    def symbol(self):
        return (self.at[0] + self.off[0], self.at[1] + self.off[1])

    def box(self):
        x, y = self.at
        r = self.paper * self.view().live / 2
        sx, sy = self.symbol()
        return (min(x, sx - r), min(y, sy - r), max(x + self.wide, sx + r),
                max(y + self.high, sy + r))


class DeviceType(Element):
    """body: real size, drawn from the insertion point. paper: the symbol's
    size. dot: where the room calculation point is, or None."""

    def __init__(self, doc, body, paper, dot=None, size=0.0164, told=False):
        Element.__init__(self, doc)
        self.size = size
        self.Family = Element(doc)
        if told:
            self.Family.params[BuiltInParameter.ROOM_CALCULATION_POINT] = \
                Parameter('r', 1 if dot else 0)
        self.body, self.paper, self.dot = body, paper, dot


class IdParameter(Parameter):
    def AsElementId(self):
        return self.value


class Device(LegendComponent):
    """A legend component whose box takes in a room calculation point."""
    placement = None

    def __init__(self, doc, view, at, kind, swaps=True):
        LegendComponent.__init__(self, doc, view, at, 0, 0)
        self.kind = kind
        if swaps:
            self.params[BuiltInParameter.LEGEND_COMPONENT] = \
                IdParameter('Component Type', kind.Id)

    def box(self):
        p = self.params.get(BuiltInParameter.LEGEND_COMPONENT)
        t = self.doc.GetElement(p.value) if p is not None else self.kind
        s = self.view().live
        x, y = self.at
        r = t.paper * s / 2
        parts = [(x, y, x + t.body, y + t.body), (x - r, y - r, x + r, y + r)]
        if t.dot:
            r = t.size * s / 2
            dx, dy = x + t.dot[0], y + t.dot[1]
            parts.append((dx - r, dy - r, dx + r, dy + r))
        return (min(b[0] for b in parts), min(b[1] for b in parts),
                max(b[2] for b in parts), max(b[3] for b in parts))

    def get_Geometry(self, options):
        if self.placement is None:
            return []
        thing = GeometryInstance([])
        thing.Transform = Transform(1.0, XYZ(
            self.at[0] + self.placement[0], self.at[1] + self.placement[1]))
        return [thing]


class CurveElement(Element):
    category = BuiltInCategory.OST_Lines

    def __init__(self, doc, view, curve, style=None):
        Element.__init__(self, doc, view)
        self.GeometryCurve = curve
        self.LineStyle = style
        self.stuck = False

    def SetGeometryCurve(self, curve, override):
        if self.stuck:
            raise Exception('Constraints are not satisfied')
        if curve.ApproximateLength < 0.0026:
            raise Exception('Curve length is too small')
        if not override:
            raise Exception('joined neighbours would be dragged along')
        self.GeometryCurve = curve

    def box(self):
        pts = self.GeometryCurve.Tessellate()
        return (min(p.X for p in pts), min(p.Y for p in pts),
                max(p.X for p in pts), max(p.Y for p in pts))

    def move(self, dx, dy):
        t = Transform(1.0, XYZ(dx, dy))
        self.GeometryCurve = self.GeometryCurve.CreateTransformed(t)


class SketchLine(CurveElement):
    category = BuiltInCategory.OST_SketchLines


class FilledRegion(Element):
    category = BuiltInCategory.OST_DetailComponents
    IsMasking = False

    def __init__(self, doc, view, loops, type_id=None):
        Element.__init__(self, doc, view)
        self.type_id = type_id or ElementId.InvalidElementId
        self.edges = [[SketchLine(doc, view, c, doc.styles[0]) for c in loop]
                      for loop in loops]
        for loop in self.edges:
            for edge in loop:
                doc.order.remove(edge.Id.Value)
        self.params['Comments'] = Parameter('Comments', '')

    @staticmethod
    def Create(doc, type_id, view_id, loops):
        return FilledRegion(doc, doc.GetElement(view_id), loops, type_id)

    def GetBoundaries(self):
        return [CurveLoop([e.GeometryCurve for e in loop])
                for loop in self.edges]

    def GetDependentElements(self, wanted):
        return [e.Id for loop in self.edges for e in loop]

    def SetLineStyleId(self, one):
        for loop in self.edges:
            for edge in loop:
                edge.LineStyle = self.doc.GetElement(one)

    def box(self):
        boxes = [e.box() for loop in self.edges for e in loop]
        return (min(b[0] for b in boxes), min(b[1] for b in boxes),
                max(b[2] for b in boxes), max(b[3] for b in boxes))

    def move(self, dx, dy):
        for loop in self.edges:
            for edge in loop:
                edge.move(dx, dy)


class ImageInstance(Element):
    category = BuiltInCategory.OST_RasterImages
    LockProportions = True
    on_paper = False

    def __init__(self, doc, view, middle, wide, high):
        Element.__init__(self, doc, view)
        self.middle = middle
        self._wide, self.Height = wide, high

    @property
    def Width(self):
        return self._wide

    @Width.setter
    def Width(self, value):
        self.Height *= value / self._wide
        self._wide = value

    def box(self):
        x, y = self.middle
        s = self.view().live if self.on_paper else 1.0
        return (x - s * self._wide / 2, y - s * self.Height / 2,
                x + s * self._wide / 2, y + s * self.Height / 2)

    def move(self, dx, dy):
        self.middle = (self.middle[0] + dx, self.middle[1] + dy)


class Options(object):
    View = None


class OverrideGraphicSettings(object):
    colour = weight = None

    def SetProjectionLineColor(self, c):
        self.colour = c

    def SetProjectionLineWeight(self, n):
        self.weight = n


class _Layer(object):
    Id = ElementId(7)
    LineColor = type('C', (object,), {'IsValid': True, 'Red': 200,
                                      'Green': 0, 'Blue': 0})()

    def GetLineWeight(self, kind):
        return 3


class GraphicsStyle(Element):
    GraphicsStyleCategory = _Layer()


class PolyLine(object):
    def __init__(self, points):
        self.points = points

    def GetCoordinates(self):
        return self.points


class Solid(object):
    pass


class GeometryInstance(object):
    GraphicsStyleId = ElementId.InvalidElementId

    def __init__(self, things):
        self.things = things

    def GetInstanceGeometry(self):
        return self.things


class ImportInstance(Element):
    """A CAD valve: a frame of lines, a circle and a bow tie in one polyline.
    Its scale sits on the copy, on its type, or nowhere it can be reached."""
    category = BuiltInCategory.OST_RasterImages

    def __init__(self, doc, view, middle, size, kind=None, own=False):
        Element.__init__(self, doc, view)
        self.middle, self.size = middle, size
        self.type_id = (kind or Element(doc)).Id
        if own:
            self.params[BuiltInParameter.IMPORT_INSTANCE_SCALE] = \
                Parameter('s', 1.0)

    def factor(self):
        f = 1.0
        for holder, name in ((self, 'IMPORT_INSTANCE_SCALE'),
                             (self.doc.GetElement(self.type_id),
                              'IMPORT_SCALE')):
            p = holder.params.get(getattr(BuiltInParameter, name))
            f *= p.value if p is not None else 1.0
        return f

    def box(self):
        r = self.size * self.factor() / 2
        x, y = self.middle
        return (x - r, y - r, x + r, y + r)

    def move(self, dx, dy):
        self.middle = (self.middle[0] + dx, self.middle[1] + dy)

    def get_Geometry(self, options):
        assert options.View is not None
        b = self.box()
        at = [XYZ(b[0], b[1]), XYZ(b[2], b[1]), XYZ(b[2], b[3]),
              XYZ(b[0], b[3])]
        things = [Line(p, q) for p, q in zip(at, at[1:] + at[:1])]
        things.append(Circle(XYZ(*self.middle), (b[2] - b[0]) / 4))
        things.append(PolyLine([at[0], at[2], at[1], at[3], at[0]]))
        for thing in things:
            thing.GraphicsStyleId = self.doc.layer.Id
        return [GeometryInstance(things)]


class Reference(object):
    def __init__(self, element):
        self.ElementId = element.Id


class Dimension(Element):
    category = BuiltInCategory.OST_Dimensions

    def __init__(self, doc, view, a, b, y, locked=False):
        """Between two upright lines, with its own line at height y"""
        Element.__init__(self, doc, view)
        self.ends = (a, b)
        self.y = y
        self.IsLocked = locked

    @property
    def References(self):
        return [Reference(e) for e in self.ends]

    @property
    def Curve(self):
        xs = [e.GeometryCurve.a.X for e in self.ends]
        return Line(XYZ(xs[0], self.y), XYZ(xs[1], self.y))

    Segments = ()

    def value(self):
        return self.Curve.ApproximateLength

    def box(self):
        c = self.Curve
        return (min(c.a.X, c.b.X), self.y, max(c.a.X, c.b.X), self.y + 0.1)

    def move(self, dx, dy):
        self.y += dy


class IndependentTag(Element):
    category = BuiltInCategory.OST_GenericAnnotation


class Sketch(Element):
    pass


class SketchPlane(Element):
    pass


class GroupSet(object):
    def __init__(self, n):
        self.IsEmpty = n == 0


class GroupType(Element):
    @property
    def Groups(self):
        return GroupSet(len([g for g in self.doc.elements.values()
                             if isinstance(g, Group) and
                             g.GroupType is self]))


class Group(Element):
    category = BuiltInCategory.OST_IOSDetailGroups

    def __init__(self, doc, view, members, kind=None):
        Element.__init__(self, doc, view)
        doc.order.remove(self.Id.Value)
        self.GroupType = kind or GroupType(doc)
        self.members = [m.Id for m in members]
        for member in members:
            member.GroupId = self.Id

    def box(self):
        return None

    def UngroupMembers(self):
        for one in self.members:
            self.doc.GetElement(one).GroupId = self.GroupId
        del self.doc.elements[self.Id.Value]
        return self.members


class Viewport(Element):
    category = BuiltInCategory.OST_Viewports

    def __init__(self, doc, sheet, view, at, rotation='None'):
        Element.__init__(self, doc, sheet)
        self.SheetId, self.ViewId = sheet.Id, view.Id
        self.at = XYZ(*at)
        self.Rotation = rotation

    def GetBoxCenter(self):
        return self.at

    def SetBoxCenter(self, p):
        if self.Pinned:
            raise Exception('pinned')
        self.at = p


# ==========================================================================
# the document
# ==========================================================================
class _Create(object):
    def __init__(self, doc):
        self.doc = doc

    def NewDetailCurve(self, view, curve):
        if curve.ApproximateLength < 0.0026:
            raise Exception('Curve length is too small')
        return CurveElement(self.doc, view, curve)

    def NewGroup(self, ids):
        members = [self.doc.GetElement(i) for i in ids]
        if None in members:
            raise Exception('The referenced object is not valid')
        return Group(self.doc, members[0].view(), members)


class _Application(object):
    ShortCurveTolerance = 0.0026
    VersionNumber = '2024'
    BackgroundColor = None


class Document(object):
    Title = 'Bench'

    def __init__(self):
        self.count = 100
        self.elements = {}
        self.order = []         # draw order, back to front
        self.IsWorkshared = False
        self.held = {}          # id value -> who has it
        self.fail = None        # an error to raise at a commit
        self.fail_at = 1        # which commit, counting from now
        self.undo = []
        self.Application = _Application()
        self.Create = _Create(self)
        self.styles = [Element(self), Element(self)]
        self.layer = GraphicsStyle(self)

    def GetElement(self, one):
        return self.elements.get(one.Value) if one is not None else None

    def Regenerate(self):
        for e in self.elements.values():
            if isinstance(e, View):
                e.live = e.asked

    def Delete(self, one):
        e = self.elements.pop(one.Value)
        if one.Value in self.order:
            self.order.remove(one.Value)
        if isinstance(e, FilledRegion):
            for loop in e.edges:
                for edge in loop:
                    self.elements.pop(edge.Id.Value, None)

    # ------------------------------------------------- putting it all back
    def keep(self):
        table = {}
        for key, e in self.elements.items():
            state = {}
            for name, value in e.__dict__.items():
                if isinstance(value, dict):
                    value = dict((k, copy.copy(v)) for k, v in value.items())
                elif isinstance(value, list):
                    value = [copy.copy(v) if isinstance(v, Leader) else v
                             for v in value]
                elif isinstance(value, (LocationPoint, LocationCurve)):
                    value = copy.copy(value)
                state[name] = value
            table[key] = (e, state)
        return table, list(self.order)

    def restore(self, kept):
        table, order = kept
        self.elements = {}
        for key, (e, state) in table.items():
            e.__dict__.clear()
            e.__dict__.update(state)
            self.elements[key] = e
        self.order = order


class _Options(object):
    preprocessor = None

    def SetFailuresPreprocessor(self, it):
        self.preprocessor = it

    def SetClearAfterRollback(self, on):
        pass


class _Failure(object):
    def __init__(self, text):
        self.text = text

    def GetSeverity(self):
        return FailureSeverity.Error

    def GetDescriptionText(self):
        return self.text


class _Accessor(object):
    def __init__(self, text):
        self.text = text

    def GetFailureMessages(self):
        return [_Failure(self.text)]


class _Undoable(object):
    def __init__(self, doc, name=''):
        self.doc = doc
        self.kept = None
        self.ended = False
        self.options = _Options()

    def Start(self):
        self.kept = self.doc.keep()

    def HasStarted(self):
        return self.kept is not None

    def HasEnded(self):
        return self.ended

    def RollBack(self):
        self.ended = True
        self.doc.restore(self.kept)

    def GetFailureHandlingOptions(self):
        return self.options

    def SetFailureHandlingOptions(self, options):
        self.options = options


class Transaction(_Undoable):
    def Commit(self):
        self.doc.fail_at -= 1
        if self.doc.fail and self.doc.fail_at < 1:
            text, self.doc.fail = self.doc.fail, None
            answer = self.options.preprocessor.PreprocessFailures(
                _Accessor(text))
            if answer is FailureProcessingResult.ProceedWithRollBack:
                self.RollBack()
                return TransactionStatus.RolledBack
        self.ended = True
        self.doc.Regenerate()
        return TransactionStatus.Committed


class SubTransaction(_Undoable):
    def Commit(self):
        self.ended = True


class TransactionGroup(_Undoable):
    def Assimilate(self):
        self.ended = True
        self.doc.undo.append(self.kept)


class FilteredElementCollector(object):
    def __init__(self, doc, view_id=None):
        self.doc = doc
        self.found = list(doc.elements.values())
        if view_id is not None:
            self.found = [e for e in self.found
                          if e.OwnerViewId.Value == view_id.Value and
                          not e.hidden]

    def OwnedByView(self, view_id):
        self.found = [e for e in self.found
                      if e.OwnerViewId.Value == view_id.Value]
        return self

    def OfClass(self, cls):
        self.found = [e for e in self.found if isinstance(e, cls)]
        return self

    def WhereElementIsNotElementType(self):
        self.found = [e for e in self.found if not isinstance(e, GroupType)]
        return self

    def GetElementCount(self):
        return len(self.found)

    def __iter__(self):
        return iter(self.found)


class ElementTransformUtils(object):
    @staticmethod
    def MoveElement(doc, one, v):
        e = doc.GetElement(one)
        if e.Pinned:
            raise Exception('The element is pinned')
        if e.GroupId.Value > 0:
            raise Exception('The element is in a group')
        e.move(v.X, v.Y)

    @staticmethod
    def MoveElements(doc, ids, v):
        for one in ids:
            ElementTransformUtils.MoveElement(doc, one, v)


class DetailElementOrderUtils(object):
    @staticmethod
    def IsDetailElement(doc, view, one):
        return isinstance(doc.GetElement(one),
                          (CurveElement, FilledRegion, FamilyInstance)) and \
            not isinstance(doc.GetElement(one), AnnotationSymbol)

    @staticmethod
    def GetDrawOrderForDetails(view, ids):
        wanted = set(i.Value for i in ids)
        return [ElementId(v) for v in view.doc.order if v in wanted]

    @staticmethod
    def BringToFront(doc, view, one):
        doc.order.remove(one.Value)
        doc.order.append(one.Value)

    @staticmethod
    def SendToBack(doc, view, one):
        doc.order.remove(one.Value)
        doc.order.insert(0, one.Value)


class WorksharingUtils(object):
    @staticmethod
    def CheckoutElements(doc, ids):
        return [i for i in ids if i.Value not in doc.held]

    @staticmethod
    def GetCheckoutStatus(doc, one):
        return CheckoutStatus.OwnedByOtherUser if doc.held.get(one.Value) \
            else CheckoutStatus.NotOwned

    @staticmethod
    def GetModelUpdatesStatus(doc, one):
        return ModelUpdatesStatus.CurrentWithCentral

    @staticmethod
    def GetWorksharingTooltipInfo(doc, one):
        info = type('Info', (object,), {})()
        info.Owner = doc.held.get(one.Value, '')
        return info


class IFailuresPreprocessor(object):
    pass


# ==========================================================================
# the user interface side
# ==========================================================================
class UIView(object):
    def __init__(self, view):
        self.ViewId = view.Id
        self.corners = [XYZ(-10, -10), XYZ(30, 20)]

    def GetZoomCorners(self):
        return self.corners

    def ZoomAndCenterRectangle(self, a, b):
        self.corners = [a, b]


class Selection(object):
    def __init__(self):
        self.ids = []

    def GetElementIds(self):
        return self.ids

    def SetElementIds(self, ids):
        self.ids = list(ids)


class UIDocument(object):
    def __init__(self, doc, view):
        self.Document = doc
        self.ActiveView = view
        self.Selection = Selection()
        self.open = [UIView(view)]

    def GetOpenUIViews(self):
        return self.open


class UIApplication(object):
    MainWindowHandle = 1

    def __init__(self, uidoc):
        self.ActiveUIDocument = uidoc
        self.Application = _Application()


ExternalEventRequest = enum('Accepted', 'Pending', 'Denied', 'TimedOut')


class ExternalEvent(object):
    answers = []            # what the next Raise() calls will say
    live = None

    def __init__(self, handler):
        self.handler = handler
        self.raised = 0

    @staticmethod
    def Create(handler):
        ExternalEvent.live = ExternalEvent(handler)
        return ExternalEvent.live

    def Raise(self):
        self.raised += 1
        return self.answers.pop(0) if self.answers \
            else ExternalEventRequest.Accepted


class UIThemeManager(object):
    CurrentCanvasTheme = 'Dark'
    CurrentTheme = 'Light'


# ==========================================================================
# WPF, as far as the window's own logic goes
# ==========================================================================
class Event(object):
    def __init__(self):
        self.handlers = []

    def __iadd__(self, handler):
        self.handlers.append(handler)
        return self

    def fire(self, sender=None, args=None):
        for handler in list(self.handlers):
            handler(sender, args)


EVENTS = ('Click', 'Checked', 'TextChanged', 'SizeChanged', 'Activated',
          'MouseEnter', 'Closed', 'DragDelta', 'MouseLeftButtonDown',
          'PreviewKeyDown', 'Tick')


class NetObject(object):
    """Refuses attributes of Python's own, as a real .NET object does."""

    def __init__(self, *args):
        for name in EVENTS:
            object.__setattr__(self, name, Event())
        for name, value in (('Text', ''), ('IsChecked', False), ('Tag', None),
                            ('IsEnabled', True), ('Visibility', 'Visible'),
                            ('ActualWidth', 300.0), ('ActualHeight', 300.0),
                            ('Left', 100.0), ('Top', 100.0),
                            ('Width', 900.0), ('Height', 720.0),
                            ('MinWidth', 800.0), ('MinHeight', 650.0),
                            ('Children', Children())):
            object.__setattr__(self, name, value)

    def __setattr__(self, name, value):
        if name[0].islower() or name[0] == '_':
            raise AttributeError("'{0}' object has no attribute '{1}'".format(
                type(self).__name__, name))
        was = getattr(self, name, None)
        object.__setattr__(self, name, value)
        if name == 'IsChecked' and value and not was:
            self.Checked.fire(self)
        if name == 'Text' and value != was:
            self.TextChanged.fire(self)

    def SetResourceReference(self, prop, key):
        pass

    def Close(self):
        self.Closed.fire(self)

    def DragMove(self):
        pass

    def Start(self):
        pass

    Stop = Start

    def Show(self):
        pass

    def Freeze(self):
        pass

    def BeginAnimation(self, prop, value):
        pass

    def Open(self):
        return Pen()


class Pen(object):
    def BeginFigure(self, at, filled, closed):
        pass

    def PolyLineTo(self, points, stroked, smooth):
        pass

    def Close(self):
        pass


class Children(list):
    def Add(self, item):
        self.append(item)

    def Clear(self):
        del self[:]


class FakeWindow(NetObject):
    """FindName hands back the same control every time, as WPF does, and
    None for a name the layout does not have."""

    def __init__(self, names=()):
        NetObject.__init__(self)
        object.__setattr__(self, 'Resources', {})
        object.__setattr__(self, 'named',
                           dict((n, NetObject()) for n in names))

    def FindName(self, name):
        return self.named.get(name)


class _Static(object):
    def __init__(self, **names):
        self.__dict__.update(names)


def install(tool_folder):
    """Put the stand-ins where the tool will import them from. Each name is
    declared in the namespace the real API keeps it in, so an import from the
    wrong place fails here as it would in Revit."""
    here = sys.modules[__name__]

    def module(name, **members):
        m = types.ModuleType(name)
        m.__dict__.update(members)
        m.__path__ = []
        sys.modules[name] = m
        if '.' in name:
            parent, leaf = name.rsplit('.', 1)
            if parent in sys.modules:
                setattr(sys.modules[parent], leaf, m)
        return m

    store = {}
    domain = _Static(GetData=store.get, SetData=store.__setitem__)
    module('System', Double=_Static(NaN=float('nan')), TimeSpan=_Static(
        FromMilliseconds=lambda n: n), EventHandler=lambda f: f,
        AppDomain=_Static(CurrentDomain=domain))
    module('System.IO', File=_Static(ReadAllBytes=lambda p: p),
           MemoryStream=lambda b: b)
    module('System.Collections')
    module('System.Collections.Generic', List=List, HashSet=HashSet)

    def load(source):
        text = open(source, encoding='utf-8').read()
        w = FakeWindow(re.findall(r'x:Name="(\w+)"', text))
        OPENED.append(w)
        object.__setattr__(w, 'Resources', _Resources())
        return w

    seen = _Static(Visible='Visible', Collapsed='Collapsed')
    module('System.Windows', Visibility=seen, CornerRadius=lambda *a: a,
           PresentationSource=None, SystemParameters=_Static(
               WorkArea=_Static(Left=0, Top=0, Width=1920, Height=1040)),
           SizeToContent=_Static(Manual=0),
           VerticalAlignment=_Static(Top=0, Stretch=1),
           Window=_Static(TopProperty=0, HeightProperty=1),
           FrameworkElement=_Static(StyleProperty=0),
           Point=lambda x, y: (x, y))
    module('System.Windows.Forms', Screen=None)
    module('System.Windows.Input', Key=_Static(H='H', Escape='Esc',
                                               Enter='Enter', F11='F11'),
           Keyboard=_Static(Modifiers=0),
           ModifierKeys=_Static(Control=2, Shift=4))
    module('System.Windows.Interop', WindowInteropHelper=lambda w: _Static(Owner=0))
    module('System.Windows.Markup', XamlReader=_Static(Load=load))
    module('System.Windows.Media', Color=_Static(FromRgb=lambda *a: a),
           SolidColorBrush=lambda c: _Static(colour=c, Freeze=lambda: None),
           StreamGeometry=NetObject)
    module('System.Windows.Media.Imaging', BitmapImage=lambda: _Static(
        BeginInit=lambda: None, EndInit=lambda: None),
        BitmapCacheOption=_Static(OnLoad=1))
    module('System.Windows.Threading', DispatcherTimer=NetObject)
    module('System.Windows.Controls', RadioButton=NetObject)
    module('System.Windows.Shapes', Path=NetObject,
           Shape=_Static(StrokeProperty=0, FillProperty=1))
    module('Autodesk')
    module('Autodesk.Revit')
    members = dict((k, v) for k, v in here.__dict__.items()
                   if not k.startswith('_'))
    module('Autodesk.Revit.DB', **members)
    module('Autodesk.Revit.UI', ExternalEvent=ExternalEvent,
           ExternalEventRequest=ExternalEventRequest,
           IExternalEventHandler=object, UIThemeManager=UIThemeManager)
    return store


OPENED = []


class _Resources(dict):
    MergedDictionaries = Children()
