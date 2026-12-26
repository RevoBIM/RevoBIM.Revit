# -*- coding: utf-8 -*-
"""Runs the shipped code against the stand-in Revit in bench_stubs.

    python bench_logic.py              every check
    python bench_logic.py --selftest   break the code on purpose, one way at a
                                       time, and make sure each is caught
Plain Python 3, from the tool's folder. Revit never loads this."""

import os
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
os.environ['APPDATA'] = tempfile.mkdtemp()

import bench_stubs as fake  # noqa: E402

STORE = fake.install(HERE)

import lgs_core as core  # noqa: E402
import lgs_revit as engine  # noqa: E402
import lgs_window  # noqa: E402

MM = 304.8
FAILED = []
COUNT = [0]


def check(what, ok):
    COUNT[0] += 1
    if not ok:
        FAILED.append(what)


def near(a, b, tol=1e-6):
    if isinstance(a, (int, float)):
        return abs(a - b) < tol
    return len(a) == len(b) and all(near(x, y, tol) for x, y in zip(a, b))


def ft(*mm):
    out = tuple(v / MM for v in mm)
    return out if len(out) > 1 else out[0]


# ==========================================================================
# the plan, on its own
# ==========================================================================
def test_scale_words():
    for text, value in (('50', 50), ('1:50', 50), (' 1 : 75 ', 75),
                        ('1/20', 20), ('1,250', 1250)):
        check('reads {0!r}'.format(text), core.parse_scale(text) == value)
    for text in ('', None, 'abc', '0', '1:0', '2:50', '-5', '24001', '1:',
                 '5.5', u'5\u00b2'):
        check('refuses {0!r}'.format(text), core.parse_scale(text) is None)


def item(key, kind, *box, **more):
    return core.Item(key, kind, tuple(float(v) for v in box), **more)


def test_paper_positions_hold():
    items = [item('t', core.TEXT, 10, 5, 14, 6, anchor=(10.0, 6.0)),
             item('c', core.COMPONENT, 0, 0, 4, 4, loose=True)]
    for old, new in ((100, 50), (50, 100), (20, 75)):
        plan = core.Plan(items, old, new, True)
        for one in items:
            to = plan.target(one)
            for n in (0, 1):
                check('paper position 1:{0} to 1:{1}'.format(old, new), near(
                    (one.anchor[n] - plan.fixed[n]) / old,
                    (to[n] - plan.fixed[n]) / new))
    check('the top left corner stays put',
          core.Plan(items, 100, 50, True).fixed == (0.0, 6.0))


def test_leader_stays_on_its_component():
    items = [item('t', core.TEXT, 10, 0, 14, 1, anchor=(10.0, 1.0),
                  leaders=[('end', (4.0, 2.0)), ('elbow', (9.0, 1.0))]),
             item('c', core.COMPONENT, 0, 0, 4, 4, loose=True)]
    plan = core.Plan(items, 100, 50, True)
    end = plan.leader_point(items[0], 'end', (4.0, 2.0))
    after = plan.after_box(items[1])
    check('a leader end stays on the family edge', near(end[0], after[2]))
    elbow = plan.leader_point(items[0], 'elbow', (9.0, 1.0))
    text = plan.target(items[0])
    check('the landing stays level with its text', near(elbow[1], text[1]))
    check('the landing keeps its paper length',
          near((text[0] - elbow[0]) / 50, 1.0 / 100))


def test_drawing_kept_at_real_size():
    box = [item('l{0}'.format(n), core.LINE, *b) for n, b in enumerate(
        ((0, 0, 10, 0), (10, 0, 10, 8), (0, 8, 10, 8), (0, 0, 0, 8)))]
    far = item('far', core.LINE, 40, 0, 41, 0)
    notes = [item('n{0}'.format(n), core.TEXT, 12, y - 1, 16, y,
                  anchor=(12.0, float(y))) for n, y in enumerate((8, 5, 2))]
    label = item('in', core.TEXT, 4, 3, 6, 4, anchor=(4.0, 4.0))
    plan = core.Plan(box + [far] + notes + [label], 10, 5, False)
    check('lines that touch are one piece', len(plan.pieces) == 2)
    check('the frame is the drawing',
          plan.main is not None and len(plan.main.keys) == 4)
    deltas = [(plan.target(i)[0] - i.anchor[0], plan.target(i)[1] -
               i.anchor[1]) for i in box]
    check('its lines move together', all(near(d, deltas[0]) for d in deltas))
    check('a label inside goes with it', near(
        (plan.target(label)[0] - 4.0, plan.target(label)[1] - 4.0),
        deltas[0]))
    edge = 10 + deltas[0][0]
    for n in notes:
        check('a note beside it keeps its gap on paper', near(
            (plan.target(n)[0] - edge) / 5, 2.0 / 10))
    drops = [plan.target(a)[1] - plan.target(b)[1]
             for a, b in zip(notes, notes[1:])]
    check('the notes keep their spacing on paper',
          all(near(d / 5, 3.0 / 10) for d in drops))


def test_overlaps():
    rows = []
    for n in range(4):
        y = -3.0 * n
        rows.append(item('c{0}'.format(n), core.COMPONENT, 0, y - 1, 2, y + 1,
                         loose=True))
        rows.append(item('t{0}'.format(n), core.TEXT, 3, y - .3, 9, y + .3,
                         anchor=(3.0, y + .3)))
    check('nothing touches at 1:50', not core.Plan(
        rows, 100, 80, True).new_overlaps())
    hit = core.Plan(rows, 100, 25, True).new_overlaps()
    check('a big jump is reported', sorted(hit) == ['c0', 'c1', 'c2', 'c3'])
    touching = [item('a', core.COMPONENT, 0, 0, 5, 5, loose=True),
                item('b', core.TEXT, 4, 1, 9, 2, anchor=(4.0, 2.0))]
    check('what already touched is not news', not core.Plan(
        touching, 100, 50, True).new_overlaps())


def test_sheet_maths():
    for rotation in (core.NONE, core.CLOCKWISE, core.ANTICLOCKWISE):
        spot = core.on_sheet((1.0, 2.0), (0.3, 0.1), 50, (12.0, 7.0),
                             rotation)
        back = core.viewport_centre(spot, (0.3, 0.1), 50, (12.0, 7.0),
                                    rotation)
        check('sheet and back, rotation {0}'.format(rotation),
              near(back, (1.0, 2.0)))
    check('a turned viewport turns',
          near(core.on_sheet((0, 0), (0, 0), 1, (1.0, 0.0), core.CLOCKWISE),
               (0.0, -1.0)))


def test_theme():
    check('UITheme.Dark is 0 and still dark', core.theme_name(0) == core.DARK)
    check('a failed read is not dark', core.theme_name(None) is None)
    check('a white canvas is light',
          core.theme_from_canvas((255, 255, 255)) == core.LIGHT)
    check('a black canvas is dark',
          core.theme_from_canvas((18, 18, 18)) == core.DARK)
    check('a set theme wins', core.resolve_theme('light', 'dark') == 'light')
    check('auto follows', core.resolve_theme('follow', 'light') == 'light')
    order = ['follow']
    for _ in range(3):
        order.append(core.next_theme(order[-1]))
    check('the chip goes round', order == ['follow', 'dark', 'light',
                                           'follow'])
    pairs = {'Text': 'WinBg Card Field Bar HoverBg BtnFill Paper',
             'Muted': 'WinBg Card Field Bar', 'Blue': 'Card Bar Paper',
             'Orange': 'Card Bar', 'Red': 'Card Bar', 'SelText': 'Sel',
             'OnAccent': 'Green GreenHover Blue'}
    for theme, p in core.PALETTES.items():
        for front in pairs:
            for back in pairs[front].split():
                check('{0}: {1} reads on {2}'.format(theme, front, back),
                      core.contrast(p[front], p[back]) >= 4.5)


def test_settings():
    check('defaults', core.parse_settings('') == core.DEFAULTS)
    made = core.parse_settings('theme=light\nnonsense\nwho=me\ndebug = 0\n')
    check('read back', made['theme'] == 'light' and made['debug'] == '0' and
          'who' not in made)
    check('a bad theme falls back',
          core.parse_settings('theme=pink')['theme'] == 'follow')
    check('round trip',
          core.parse_settings(core.dump_settings(made)) == made)


# ==========================================================================
# the drawer
# ==========================================================================
class Host(object):
    """Ticks come from the test, never from inside start(): a real timer does
    not call back while it is being started."""

    def __init__(self, work=(0, 0, 1920, 1040)):
        self.at = [100.0, 200.0, 900.0, 680.0]
        self.area = work
        self.time = 0.0
        self.tick = None
        self.log = []
        self.break_put = False

    def bounds(self):
        return tuple(self.at)

    def work(self):
        return self.area

    def bar(self):
        return 54.0

    def put(self, top, high):
        if self.break_put:
            self.break_put = False
            raise Exception('window gone')
        self.at[1], self.at[3] = top, high

    def clock(self):
        return self.time

    def start(self, tick):
        self.tick = tick

    def stop(self):
        self.tick = None

    def before(self, closing):
        self.log.append('close' if closing else 'open')

    def landed(self, parked):
        self.log.append('parked' if parked else 'up')

    def play(self, step=0.05):
        for _ in range(40):
            if self.tick is None:
                return
            self.time += step
            try:
                self.tick()
            except Exception as problem:
                self.log.append('escaped {0}'.format(problem))
                return


def test_drawer():
    for area in ((0, 0, 1920, 1040), (0, -1080, 1920, 1080)):
        host = Host(area)
        host.at[1] = area[1] + 200.0
        drawer = core.Drawer(host)
        drawer.toggle()
        check('it slides rather than jumps', drawer.sliding and
              host.at[3] == 680.0)
        host.time += 0.1
        host.tick()
        check('part way down', 54.0 < host.at[3] < 680.0)
        host.play()
        check('parked above the taskbar', drawer.parked and
              near(host.at[1], area[1] + area[3] - 54 - 8) and
              host.at[3] == 54.0)
        check('its real size is still known',
              drawer.full_bounds()[3] == 680.0)
        drawer.toggle()
        host.play()
        check('back where it was', not drawer.parked and
              near(host.at[1], area[1] + 200.0) and host.at[3] == 680.0)
    host = Host()
    drawer = core.Drawer(host)
    drawer.park()
    host.play()
    host.at[1] = 500.0
    drawer.reopen()
    host.play()
    check('a carried bar opens on the screen', host.at[1] == 1040 - 680)
    host = Host()
    drawer = core.Drawer(host)
    drawer.park()
    host.time += 0.05
    host.break_put = True
    host.tick()
    check('a frame that fails lands it', not drawer.sliding and
          drawer.parked and host.tick is None)


# ==========================================================================
# end to end, on the stand-in Revit
# ==========================================================================
class Scene(object):
    """A legend at 1:100 with one of everything in it."""

    def __init__(self, scale=100, group=True):
        doc = self.doc = fake.Document()
        view = self.view = fake.View(doc, fake.ViewType.Legend, scale,
                                     'WIP_Pipework Legend')
        self.texts, self.comps, self.lines = [], [], []
        for n in range(5):
            y = -900.0 * n
            self.comps.append(fake.LegendComponent(
                doc, view, ft(0, y - 200), ft(500), ft(400)))
            self.texts.append(fake.TextNote(
                doc, view, ft(1000, y + 125), ft(40), ft(2.5)))
        self.mark = fake.LegendComponent(doc, view, ft(0, -4700), ft(300),
                                         ft(300), mark=ft(4))
        self.wall = fake.LegendComponent(doc, view, ft(0, -5600), ft(600),
                                         ft(100), length=ft(600))
        for a, b in (((-200, 400), (6000, 400)), ((-200, -6000),
                     (6000, -6000)), ((-200, 400), (-200, -6000)),
                     ((6000, 400), (6000, -6000))):
            self.lines.append(fake.CurveElement(
                doc, view, fake.Line(fake.XYZ(*ft(*a)), fake.XYZ(*ft(*b))),
                doc.styles[0]))
        self.circle = fake.CurveElement(doc, view, fake.Circle(
            fake.XYZ(*ft(5000, -3000)), ft(150)), doc.styles[0])
        square = [(3000, -200), (3500, -200), (3500, 200), (3000, 200)]
        self.region = fake.FilledRegion(doc, view, [[
            fake.Line(fake.XYZ(*ft(*a)), fake.XYZ(*ft(*b)))
            for a, b in zip(square, square[1:] + square[:1])]])
        self.region.edges[0][1].LineStyle = doc.styles[1]
        self.region.params['Comments'].Set('LTHW')
        view.overrides[self.region.Id.Value] = 'half'
        self.over = fake.CurveElement(doc, view, fake.Line(
            fake.XYZ(*ft(3000, 0)), fake.XYZ(*ft(3500, 0))), doc.styles[1])
        self.symbol = fake.AnnotationSymbol(doc, view, ft(4000, -900), ft(6),
                                            ft(4))
        self.item = fake.FamilyInstance(doc, view, ft(4000, -1800), ft(250),
                                        ft(250))
        self.span = fake.DetailLineItem(doc, view, ft(4000, -2700),
                                        ft(4700, -2700))
        self.image = fake.ImageInstance(doc, view, ft(5000, -4500), ft(800),
                                        ft(400))
        self.pointer = fake.TextNote(
            doc, view, ft(2500, -4300), ft(30), ft(2.5),
            leaders=[(ft(500, -3600), ft(2300, -4300))])
        self.hidden = fake.LegendComponent(doc, view, ft(4000, -5400),
                                           ft(200), ft(200))
        self.hidden.hidden = True
        self.texts[2].Pinned = True
        self.group = None
        if group:
            self.inner = [fake.TextNote(doc, view, ft(2500, -5200), ft(20),
                                        ft(2.5)),
                          fake.CurveElement(doc, view, fake.Line(
                              fake.XYZ(*ft(2500, -5500)),
                              fake.XYZ(*ft(3300, -5500))), doc.styles[0])]
            self.group = fake.Group(doc, view, self.inner)
            self.group.GroupType.Name = 'Key note'
        self.sheets = [fake.ViewSheet(doc, 'M-5701'),
                       fake.ViewSheet(doc, 'M-5702')]
        self.ports = [fake.Viewport(doc, self.sheets[0], view, (1.0, 0.5)),
                      fake.Viewport(doc, self.sheets[1], view, (0.4, 0.9),
                                    'Clockwise')]
        self.ports[1].Pinned = True
        self.uidoc = fake.UIDocument(doc, view)

    def run(self, new, resize=True, hold=True, free=False):
        self.log = core.Log(False)
        return engine.Scaler(self.uidoc, self.view, new, resize, hold, free,
                             self.log).run()

    def region_now(self):
        return [e for e in self.doc.elements.values()
                if isinstance(e, fake.FilledRegion)][0]

    def paper(self):
        """Every point that has to hold still, in paper feet."""
        out = {}
        s = float(self.view.live)

        def put(name, x, y):
            out[name] = (x / s, y / s)

        for n, t in enumerate(self.texts + [self.pointer]):
            put('text {0}'.format(n), t.Coord.X, t.Coord.Y)
            out['width {0}'.format(n)] = (t.Width, 0)
        elbow = self.pointer.leaders[0].Elbow
        put('elbow', elbow.X, elbow.Y)
        for name, e in [('family {0}'.format(n), c)
                        for n, c in enumerate(self.comps)] + [
                ('wall', self.wall),
                ('hidden', self.hidden), ('item', self.item)]:
            put(name, *core.centre(e.box()))
        put('marked', self.mark.at[0] + self.mark.wide,
            self.mark.at[1] + self.mark.high / 2)
        p = self.symbol.Location.Point
        put('symbol', p.X, p.Y)
        for name, e in [('line {0}'.format(n), c)
                        for n, c in enumerate(self.lines)] + [
                ('circle', self.circle), ('over', self.over),
                ('image', self.image), ('region', self.region_now())]:
            b = e.box()
            put(name + ' low', b[0], b[1])
            put(name + ' high', b[2], b[3])
        c = self.span.Location.Curve
        put('span a', c.a.X, c.a.Y)
        put('span b', c.b.X, c.b.Y)
        b = self.wall.box()
        out['wall length'] = ((b[2] - b[0]) / s, 0)
        if self.group:
            put('in group', self.inner[0].Coord.X, self.inner[0].Coord.Y)
            b = self.inner[1].box()
            put('grouped line', b[0], b[1])
            put('grouped line end', b[2], b[3])
        return out

    def on_sheets(self):
        """Where each row of text shows on each sheet."""
        out = []
        o = self.view.Outline
        mid = ((o.Min.U + o.Max.U) / 2, (o.Min.V + o.Max.V) / 2)
        for port, turn in zip(self.ports, (core.NONE, core.CLOCKWISE)):
            for t in self.texts:
                out.append(core.on_sheet(
                    (port.at.X, port.at.Y), mid, float(self.view.live),
                    (t.Coord.X, t.Coord.Y), turn))
        return out


def moved(before, after):
    """Names that are not the same distance from text 0 on paper as before."""
    bx, by = before['text 0']
    ax, ay = after['text 0']
    out = []
    for name in before:
        b, a = before[name], after[name]
        if name.startswith('width') or name == 'wall length':
            ok = near(a, b)
        else:
            ok = near((a[0] - ax, a[1] - ay), (b[0] - bx, b[1] - by))
        if not ok:
            out.append(name)
    return out


def test_layout_holds():
    for new in (50, 200, 75, 20):
        scene = Scene()
        before, sheets = scene.paper(), scene.on_sheets()
        report = scene.run(new)
        check('1:{0} runs: {1}'.format(new, report.message), report.ok)
        check('1:{0} is set'.format(new), scene.view.Scale == new)
        off = moved(before, scene.paper())
        check('1:{0} paper layout holds: {1}'.format(new, off), not off)
        check('1:{0} rows hold still on both sheets'.format(new),
              near(scene.on_sheets(), sheets))
        check('families keep their real size',
              near(core.width(scene.comps[0].box()), ft(500)))


def test_image_sized_on_paper():
    scene = Scene()
    scene.image.on_paper = True
    scene.image._wide, scene.image.Height = ft(80), ft(40)
    scene.region.edges[0][1].LineStyle = scene.doc.styles[0]
    before = scene.paper()
    scene.run(50)
    check('an image Revit sizes by itself is not sized twice',
          not moved(before, scene.paper()))


def cad_scene(new, explode):
    """The four in the legend that was sent in: two sharing a type, and two
    whose scale is out of reach. And one with a scale of its own."""
    if True:
        scene = Scene()
        doc, view = scene.doc, scene.view
        shared = fake.Element(doc)
        shared.params[fake.BuiltInParameter.IMPORT_SCALE] = \
            fake.Parameter('s', 1.0)
        cads = [fake.ImportInstance(doc, view, ft(4600, -300 - 900 * n),
                                    ft(400), kind, own)
                for n, (kind, own) in enumerate((
                    (shared, False), (shared, False), (None, False),
                    (None, False), (None, True)))]
        s = 100.0
        first = scene.texts[0].Coord
        was = [tuple((v - o) / s for v, o in zip(
            c.box(), (first.X, first.Y) * 2)) for c in cads]
        before = scene.paper()
        report = engine.Scaler(scene.uidoc, view, new, True, True, False,
                               core.Log(False), explode=explode).run()
        check('CAD at 1:{0}: {1}'.format(new, report.message), report.ok)
        check('the rest still holds', not moved(before, scene.paper()))
        first = scene.texts[0].Coord
        now = []
        for c in cads:
            if c.Id.Value in doc.elements:
                now.append(c.box())
        kept = len(now)
        for g in doc.elements.values():
            if isinstance(g, fake.Group) and len(g.members) > 4:
                boxes = [doc.GetElement(i).box() for i in g.members]
                now.append(core.union(boxes))
        now = [tuple((v - o) / new for v, o in zip(b, (first.X, first.Y) * 2))
               for b in now]
        right = [n for n in now if [w for w in was if near(w, n)]]
        words = u' '.join(report.notes)
        if not explode:
            check('left whole, three can be scaled', kept == 5 and
                  len(right) == 3 and u'2 CAD imports would not' in words)
            return
        check('every block is a group: {0}'.format(kept), kept == 0 and
              len(now) == 5)
        check('each prints where and as big as it did', len(right) == 5)
        check('and that is said', u'5 CAD blocks exploded' in words)
        looks = [v for v in view.overrides.values()
                 if isinstance(v, fake.OverrideGraphicSettings)]
        check('in their layer\'s colour', looks and looks[0].weight == 3 and
              looks[0].colour.Red == 200)


def test_cad_blocks():
    scene = Scene()
    for n in range(2):
        cad = fake.ImportInstance(scene.doc, scene.view,
                                  ft(4600, -300 - 900 * n), ft(400))
        cad.params[fake.BuiltInParameter.IMPORT_SYMBOL_NAME] = \
            fake.Parameter('n', 'Gate Valve')
    scene.run(50)
    names = sorted(e.Name for e in scene.doc.elements.values()
                   if isinstance(e, fake.GroupType))
    check('blocks are named: {0}'.format(names), names == [
        'Key note', 'SCH_IMPORT_Gate Valve', 'SCH_IMPORT_Gate Valve (2)'])
    for new in (1, 50, 200):
        cad_scene(new, True)
        cad_scene(new, False)


def test_cad_scale_that_does_nothing():
    scene = Scene()
    cad = fake.ImportInstance(scene.doc, scene.view, ft(4600, -300), ft(400),
                              None, True)
    cad.factor = lambda: 1.0
    report = engine.Scaler(scene.uidoc, scene.view, 50, True, True, False,
                           core.Log(False), explode=False).run()
    check('a scale that takes and does nothing is not believed',
          [n for n in report.notes if u'1 CAD import would not' in n])


def test_shared_cad_elsewhere():
    scene = Scene()
    doc = scene.doc
    kind = fake.Element(doc)
    p = kind.params[fake.BuiltInParameter.IMPORT_SCALE] = \
        fake.Parameter('s', 1.0)
    other = fake.View(doc, fake.ViewType.Legend, 100, 'Other')
    there = fake.ImportInstance(doc, other, (0, 0), 1.0, kind)
    fake.ImportInstance(doc, scene.view, ft(4600, -300), ft(400), kind)
    engine.Scaler(scene.uidoc, scene.view, 50, True, True, False,
                  core.Log(False), explode=False).run()
    check('a copy in another view keeps its size', near(
        core.width(there.box()), 1.0) and near(p.value, 1.0))


def test_redraw_families():
    scene = Scene()
    shape = lambda options: scene_lines(scene)  # noqa: E731
    scene.item.get_Geometry = shape
    before = scene.paper()
    shot = engine.snapshot(scene.uidoc, core.Log(False))
    check('only a flat family is offered',
          [i.key for i in shot.items if i.flat] == [str(scene.item.Id.Value)])
    log = core.Log(False)
    report = engine.Scaler(scene.uidoc, scene.view, 25, True, True, False,
                           log, True).run()
    check('the family is lines now: {0}'.format(report.message), report.ok and
          scene.item.Id.Value not in scene.doc.elements)
    before.pop('item')
    after = scene.paper()
    check('and nothing else moved', not moved(before, after))


def scene_lines(scene):
    b = scene.item.box()
    at = [fake.XYZ(b[0], b[1]), fake.XYZ(b[2], b[1]), fake.XYZ(b[2], b[3])]
    lines = [fake.Line(at[0], at[1]), fake.Line(at[1], at[2])]
    for line in lines:
        line.GraphicsStyleId = scene.doc.layer.Id
    return lines


def test_steps():
    pts = [(0.0, 0.0), (0.1, 0.0), (1.0, 0.0), (1.95, 0.0), (2.0, 0.0)]
    check('short steps are merged, the ends kept',
          core.longer_steps(pts, .5) == [(0.0, 0.0), (1.0, 0.0), (2.0, 0.0)])
    check('a speck is dropped', core.longer_steps(pts, 5) == [])


def test_scale_name():
    scene = Scene()
    log = core.Log(False)

    def run(new, name):
        return engine.Scaler(scene.uidoc, scene.view, new, True, True, False,
                             log, name=name).run()

    report = run(1, u'N.T.S.')
    check('named', report.ok and engine.scale_name(scene.view) == u'N.T.S.'
          and scene.view.Scale == 1)
    group = [e for e in scene.doc.elements.values()
             if isinstance(e, fake.Group)][0]
    report = run(1, u'Varies')
    check('a new name alone leaves the view be', report.ok and
          group.Id.Value in scene.doc.elements and
          engine.scale_name(scene.view) == u'Varies')
    run(50, u'')
    check('and can be taken off', engine.scale_name(scene.view) == u'')
    named = scene.view.params[fake.BuiltInParameter.VIEW_SCALE_CUSTOMNAME]
    named.Set = lambda v: None
    check('a name Revit drops is reported', run(20, u'N.T.S.').notes)


def test_there_and_back():
    scene = Scene()
    first = dict((k, (v[0] * 100, v[1] * 100))
                 for k, v in scene.paper().items())
    scene.run(50)
    scene.run(100)
    second = dict((k, (v[0] * 100, v[1] * 100))
                  for k, v in scene.paper().items())
    gap = (second['text 0'][0] - first['text 0'][0],
           second['text 0'][1] - first['text 0'][1])
    check('there and back changes nothing but where it starts', all(
        near((second[k][0] - first[k][0], second[k][1] - first[k][1]), gap)
        for k in first if not k.startswith('w')))


def test_report():
    scene = Scene()
    report = scene.run(50)
    placed = 5 + 5 + 2 + 4 + 9 + 2
    check('every element counted once: {0}'.format(report.placed),
          report.placed == placed)
    check('sheets counted', report.sheets == 2)
    check('nothing to say when nothing went wrong: {0}'.format(report.notes),
          not report.notes)
    check('one undo step', len(scene.doc.undo) == 1)
    errors = [x for x in scene.log.lines if x.startswith(u'!')]
    check('no errors swallowed: {0}'.format(errors), not errors)


def test_symbols_in_families():
    """The fire alarm legend: symbols in one column, bodies off to one side."""
    for old, new in ((100, 1), (100, 50), (1, 100), (50, 200)):
        scene = Scene(old, group=False)
        devices = [fake.NestedFamily(
            scene.doc, scene.view, ft(-3000 - 40 * n, -900 * n), ft(body),
            ft(*off), ft(4)) for n, (body, off) in enumerate((
                (100, (50, 50)), (300, (0, 700)), (600, (300, -900)),
                (450, (-500, 200))))]
        row = scene.texts[0]

        def spots():
            s = float(scene.view.live)
            return [((d.symbol()[0] - row.Coord.X) / s,
                     (d.symbol()[1] - row.Coord.Y) / s) for d in devices]

        before = spots()
        report = scene.run(new)
        check('1:{0} to 1:{1}: each symbol stays by its text {2}'.format(
            old, new, report.message), report.ok and
            near(spots(), before, 1e-5))


def test_votes():
    check('the majority settles it', core.shared_offset(
        [(9, 9, False), (1, 2, False), (1, 2, False), (4, 4, False)]) ==
        (1, 2))
    check('one voice alone does not', core.shared_offset(
        [(9, 9, False), (4, 4, False)]) is None)
    check('unless it is certain', core.shared_offset(
        [(9, 9, False), (4, 4, True)]) == (4, 4))


def device_scene(way, old, new, told):
    scene = Scene(old, group=False)
    doc = scene.doc
    # the dots: smaller than their symbol, bigger, and much the same
    kinds = [fake.DeviceType(doc, ft(100), ft(5), None, 0, told),
             fake.DeviceType(doc, ft(200), ft(4), ft(0, -1000), ft(9), told),
             fake.DeviceType(doc, ft(90), ft(6), None, 0, told),
             fake.DeviceType(doc, ft(80), ft(6), ft(700, 1300), ft(3), told),
             fake.DeviceType(doc, ft(120), ft(5), ft(-600, 0), ft(5), told)]
    if way != 'type swap':          # nothing to swap: only equal dots show
        kinds = [kinds[0], kinds[2], fake.DeviceType(
            doc, ft(120), ft(5), ft(0, -900), ft(5), told)]
    rows, devices = [], []
    for n, kind in enumerate(kinds * 2):
        y = -8000.0 - 450 * n
        rows.append(fake.TextNote(doc, scene.view, ft(1000, y), ft(40),
                                  ft(2.5)))
        box = rows[-1].box()
        devices.append(fake.Device(
            doc, scene.view, (ft(-3000), (box[1] + box[3]) / 2), kind,
            way == 'type swap'))
        # true, or one that has nothing to do with the view
        devices[-1].placement = (0.0, 0.0) if way == 'geometry' \
            else (77.0, 5.0)
    devices[1].Pinned = True

    def spots():
        s = float(scene.view.live)
        return [((d.at[0] - r.Coord.X) / s, (d.at[1] - r.Coord.Y) / s)
                for d, r in zip(devices, rows)]

    before = spots()
    report = scene.run(new)
    said = [x for x in scene.log.lines if u'(' + way + u')' in x]
    name = '{0}, 1:{1} to 1:{2}, told {3}'.format(way, old, new, told)
    check('{0}: symbols stay in line {1}'.format(name, report.message),
          report.ok and near(spots(), before, 1e-5))
    check('{0}: that way was used'.format(name), way == 'text rows' or said)
    check('{0}: each has its own family again'.format(name),
          devices[1].Pinned and (way != 'type swap' or all(
              d.params[fake.BuiltInParameter.LEGEND_COMPONENT].value.Value
              == d.kind.Id.Value for d in devices)))


def test_room_calculation_points():
    """However the insertion point is come by, the symbols stay in line."""
    for way in ('type swap', 'geometry', 'text rows'):
        for old, new in ((100, 1), (100, 50), (1, 100)):
            for told in (False, True):
                device_scene(way, old, new, told)


def test_fire_alarm_legend():
    """The legend that was sent in: every family has a calculation point,
    drawn bigger than its symbol. On the detectors it sits on the insertion
    point; on the rest it is 8 to 170 mm away."""
    for new in (5, 1, 50, 200):
        scene = Scene(100, group=False)
        doc = scene.doc
        kinds = [fake.DeviceType(doc, ft(127), ft(5), (0.0, 0.0), ft(7.5),
                                 True) for _ in range(6)]
        kinds += [fake.DeviceType(doc, ft(body), ft(4), ft(0, off), ft(7),
                                  True)
                  for body, off in ((125, 8), (250, 18), (188, 37),
                                    (400, 168), (415, 110))]
        rows, devices = [], []
        for n, kind in enumerate(kinds):
            y = -8000.0 - 450 * n
            rows.append(fake.TextNote(doc, scene.view, ft(1000, y), ft(40),
                                      ft(2.5)))
            devices.append(fake.Device(doc, scene.view, ft(-3000, y - 125),
                                       kind))

        def spots():
            s = float(scene.view.live)
            return [((d.at[0] - r.Coord.X) / s, (d.at[1] - r.Coord.Y) / s)
                    for d, r in zip(devices, rows)]

        before = spots()
        report = scene.run(new)
        check('fire alarm at 1:{0}: every symbol in its row {1}'.format(
            new, report.message), report.ok and near(spots(), before, 1e-5))


def test_block_names():
    for raw, name in ((u'Gate Valve', u'SCH_IMPORT_Gate Valve'),
                      (u'valves.dwg', u'SCH_IMPORT_valves'),
                      (u'Import Symbol: legend.dwg.GV-01',
                       u'SCH_IMPORT_GV-01'),
                      (u'A:B{1}', u'SCH_IMPORT_A_B_1_'),
                      (u'', u'SCH_IMPORT_Block')):
        check('{0!r} is {1!r}'.format(raw, core.block_name(raw)),
              core.block_name(raw) == name)


def test_family_sizes_told():
    scene = Scene()
    report = scene.run(1)
    check('families that swamp the page are told: {0}'.format(report.notes),
          [n for n in report.notes if u'families print up to 100 times larger'
           in n] and str(scene.comps[0].Id.Value) in report.grown)


def test_leader():
    scene = Scene()
    scene.run(25)
    end = scene.pointer.leaders[0].End
    check('the arrow is still on the edge of its family',
          near(end.X, scene.comps[4].box()[2]))


def test_region_carries_everything():
    scene = Scene()
    was = scene.region.Id.Value
    scene.run(50)
    new = scene.region_now()
    check('drawn again, once', new.Id.Value != was and
          was not in scene.doc.elements)
    check('comments kept', new.params['Comments'].value == 'LTHW')
    check('overrides kept',
          scene.view.overrides.get(new.Id.Value) == 'half')
    styles = [e.LineStyle for e in new.edges[0]]
    check('each edge keeps its line style', styles == [
        scene.doc.styles[0], scene.doc.styles[1], scene.doc.styles[0],
        scene.doc.styles[0]])
    order = scene.doc.order
    check('it is still behind the line across it',
          order.index(new.Id.Value) < order.index(scene.over.Id.Value))
    check('and in front of the frame',
          order.index(new.Id.Value) > order.index(scene.lines[0].Id.Value))


def test_pins_and_groups():
    scene = Scene()
    scene.run(50)
    check('a pinned note is pinned again', scene.texts[2].Pinned)
    check('a pinned viewport is pinned again', scene.ports[1].Pinned)
    groups = [e for e in scene.doc.elements.values()
              if isinstance(e, fake.Group)]
    check('the group is a group again', len(groups) == 1 and
          len(groups[0].members) == 2)
    check('under its own name', groups[0].GroupType.Name == 'Key note')
    scene = Scene()
    other = fake.View(scene.doc, fake.ViewType.Legend, 100, 'Other')
    kind = scene.group.GroupType
    fake.Group(scene.doc, other, [fake.TextNote(scene.doc, other, (0, 0), .1,
                                                .01)], kind)
    report = scene.run(50)
    names = sorted(e.GroupType.Name for e in scene.doc.elements.values()
                   if isinstance(e, fake.Group))
    check('a group used elsewhere is left alone: {0}'.format(names),
          names == ['Key note', 'Key note 1-50'])
    check('and that is said', len(report.notes) == 1)


def test_oddities():
    scene = Scene()
    scene.region.Pinned = True
    door = fake.LegendComponent(scene.doc, scene.view, ft(4000, -3600),
                                ft(900), ft(200), length=ft(3000))
    door.box = lambda: (door.at[0], door.at[1], door.at[0] + ft(900),
                        door.at[1] + ft(200))
    lost = fake.LegendComponent(scene.doc, scene.view, ft(0, 0), ft(1), ft(1))
    lost.box = lambda: None
    fake.Sketch(scene.doc, scene.view)
    report = scene.run(50)
    check('a pinned region is pinned again', scene.region_now().Pinned)
    length = door.params[fake.BuiltInParameter.LEGEND_COMPONENT_LENGTH]
    check('a door\'s host length is left alone', near(length.value, ft(3000)))
    check('only what is really left behind is reported: {0}'.format(
        report.notes), len(report.notes) == 1 and
        report.notes[0].startswith(u'1 element is hidden'))


def test_refusals():
    scene = Scene()
    scene.lines[1].stuck = True
    before = scene.paper()
    report = scene.run(50)
    after = scene.paper()
    check('one stuck line costs only itself', report.ok and not [
        n for n in moved(before, after) if not n.startswith('line 1')])
    check('and is reported', len(report.notes) == 1 and
          u'1 line ' in report.notes[0])
    scene = Scene()
    kept = scene.doc.keep()[0]
    scene.doc.fail = 'Constraints are not satisfied'
    scene.doc.fail_at = 2       # the groups are open by then
    report = scene.run(50)
    check('a refused commit changes nothing', not report.ok and
          scene.view.Scale == 100 and sorted(kept) ==
          sorted(scene.doc.elements))
    check('the group is still there', scene.group.Id.Value in
          scene.doc.elements and not scene.doc.undo)
    check('Revit\'s own words are passed on',
          'Constraints are not satisfied' in report.message)


def test_tiny_line():
    scene = Scene()
    scene.lines.append(fake.CurveElement(scene.doc, scene.view, fake.Line(
        fake.XYZ(1, 1), fake.XYZ(1.004, 1)), scene.doc.styles[0]))
    report = scene.run(50)
    check('a line too short to shrink is moved and reported',
          report.ok and len(report.notes) == 1)


def test_worksharing():
    scene = Scene()
    scene.doc.IsWorkshared = True
    scene.doc.held[scene.texts[1].Id.Value] = 'Sam'
    report = scene.run(50)
    check('someone else\'s view is left alone', not report.ok and
          'Sam' in report.message and scene.view.Scale == 100)
    scene = Scene()
    scene.doc.IsWorkshared = True
    scene.doc.held[scene.ports[0].Id.Value] = 'Sam'
    report = scene.run(50)
    check('someone else\'s sheet does not stop it', report.ok and
          report.sheets == 1 and 'M-5701' in report.notes[0])
    scene = Scene()
    scene.doc.IsWorkshared = True
    scene.doc.held[scene.lines[0].Id.Value] = ''
    check('an id Revit lends with its view is not a refusal',
          scene.run(50).ok)


def test_template():
    scene = Scene()
    template = fake.View(scene.doc, fake.ViewType.Legend, 100, 'Legends')
    template.IsTemplate = True
    scene.view.template = template.Id
    log = core.Log(False)
    check('the template that sets the scale is named',
          engine.snapshot(scene.uidoc, log).template == 'Legends')
    report = scene.run(50)
    check('it is not overruled', not report.ok and scene.view.Scale == 100)
    report = scene.run(50, free=True)
    check('unless asked to be', report.ok and scene.view.Scale == 50)


def test_dimensions():
    scene = Scene(group=False)
    doc, view = scene.doc, scene.view
    walls = [fake.CurveElement(doc, view, fake.Line(
        fake.XYZ(*ft(x, -1000)), fake.XYZ(*ft(x, -2000))), doc.styles[0])
        for x in (2000, 2600)]
    dim = fake.Dimension(doc, view, walls[0], walls[1], ft(-2300), True)
    row = scene.texts[0]
    before = (dim.y - row.Coord.Y) / 100
    shot = engine.snapshot(scene.uidoc, core.Log(False))
    check('dimensions are counted', shot.dims == 1)
    scene.run(50)
    check('the dimension line keeps its place',
          near((dim.y - row.Coord.Y) / 50, before))
    check('it is locked again', dim.IsLocked)

    scene = Scene(group=False)
    doc, view = scene.doc, scene.view
    walls = [fake.CurveElement(doc, view, fake.Line(
        fake.XYZ(*ft(x, -1000)), fake.XYZ(*ft(x, -2000))), doc.styles[0])
        for x in (2000, 2600)]
    fake.CurveElement(doc, view, fake.Line(
        fake.XYZ(*ft(2000, -1000)), fake.XYZ(*ft(2600, -1000))),
        doc.styles[0])
    dim = fake.Dimension(doc, view, walls[0], walls[1], ft(-2300))
    gap = dim.y - walls[0].box()[1]
    report = scene.run(50, resize=False)
    check('with sizes kept it still reads 600', report.ok and
          near(dim.value(), ft(600)))
    check('and sits as far from the drawing', near(
        dim.y - walls[0].box()[1], gap))
    check('the region is not touched',
          scene.region.Id.Value in doc.elements)


def test_other_views():
    scene = Scene()
    log = core.Log(False)
    plan = fake.View(scene.doc, fake.ViewType.FloorPlan, 100, 'L00')
    scene.uidoc.ActiveView = plan
    shot = engine.snapshot(scene.uidoc, log)
    check('a floor plan is turned away', not shot.ok and shot.message)
    scene.uidoc.Selection.ids = [scene.ports[0].Id]
    scene.uidoc.ActiveView = scene.sheets[0]
    shot = engine.snapshot(scene.uidoc, log)
    check('a viewport picked on a sheet will do',
          shot.ok and shot.sheets == ['M-5701', 'M-5702'])
    check('no project, no crash', not engine.snapshot(None, log).ok)
    empty = fake.View(scene.doc, fake.ViewType.DraftingView, 10, 'New')
    scene.uidoc.ActiveView = empty
    shot = engine.snapshot(scene.uidoc, log)
    check('an empty view reads', shot.ok and not shot.items)


def test_screen():
    scene = Scene()
    was = [(c.X, c.Y) for c in scene.uidoc.open[0].corners]
    scene.run(50)
    now = [(c.X, c.Y) for c in scene.uidoc.open[0].corners]
    check('the screen zooms with it',
          near((now[1][0] - now[0][0]) * 2, was[1][0] - was[0][0]))


def test_preview():
    scene = Scene()
    shot = engine.snapshot(scene.uidoc, core.Log(False))
    plan = core.Plan(shot.items, 100, 50, True)
    before, after, whole = core.preview(plan)
    check('a shape for each thing', len(before) == len(after) >= 20)
    texts = [(b, a) for b, a in zip(before, after) if b[0] == 'text']
    check('text prints where it did', all(near(b[1], a[1])
                                          for b, a in texts))
    s, dx, dy = core.fit(whole, 300, 200)
    corners = [(dx + s * whole[0], dy - s * whole[3]),
               (dx + s * whole[2], dy - s * whole[1])]
    check('it fits the canvas', corners[0][0] >= 9.9 and corners[0][1] >= 9.9
          and corners[1][0] <= 290.1 and corners[1][1] <= 190.1)


# ==========================================================================
# the window
# ==========================================================================
class Keys(object):
    Handled = False

    def __init__(self, key):
        self.Key = key


def open_window(scene):
    app = fake.UIApplication(scene.uidoc)
    fake.ExternalEvent.answers[:] = []
    tool = lgs_window.launch(app)

    def revit():
        fake.ExternalEvent.live.handler.Execute(app)

    return tool, revit


def test_window():
    scene = Scene()
    tool, revit = open_window(scene)
    check('no errors opening: {0}'.format(tool.log.lines),
          not [x for x in tool.log.lines if x.startswith(u'!') and
               'egg' not in x and 'icon' not in x])
    check('it reports the scale', tool.ScaleNow.Text == u'1:100')
    check('and the view', tool.ViewName.Text == u'WIP_Pipework Legend')
    check('and its sheets', 'M-5701, M-5702' in tool.ViewWhere.Text)
    check('Run waits for a scale', not tool.RunBtn.IsEnabled)
    check('the present scale cannot be picked',
          not tool.chips[100].IsEnabled and tool.chips[50].IsEnabled)
    tool.CustomBox.Text = '1:7x'
    check('nonsense is explained', not tool.RunBtn.IsEnabled and
          'Type a scale' in tool.Status.Text)
    tool.CustomBox.Text = '20'
    check('a typed standard scale lights its chip',
          tool.chips[20].IsChecked and tool.RunBtn.IsEnabled)
    tool.CustomBox.Text = '75'
    check('any other scale will do', tool.choice == 75 and
          not tool.chips[20].IsChecked and tool.RunBtn.IsEnabled)
    tool.chips[50].IsChecked = True
    check('a chip clears the typed one', tool.choice == 50 and
          tool.CustomBox.Text == '')
    check('the preview is drawn', len(tool.AfterCanvas.Children) == 3)
    tool.RunBtn.Click.fire()
    check('Run waits for Revit', tool.busy and scene.view.Scale == 100)
    revit()
    check('and then it runs', scene.view.Scale == 50 and not tool.busy)
    check('the result is told: {0}'.format(tool.Status.Text),
          tool.Status.Text.startswith(u'Done, 1:100 to 1:50. 27 elements '
                                      u'hold their place and the view is '
                                      u'held on 2 sheets.'))
    check('the window has moved on', tool.ScaleNow.Text == u'1:50' and
          tool.choice is None and not tool.RunBtn.IsEnabled)
    tool.window.Activated.fire()
    revit()
    check('looking again does not wipe the result',
          tool.Status.Text.startswith(u'Done'))


def ran_window():
    scene = Scene()
    tool, revit = open_window(scene)
    tool.chips[50].IsChecked = True
    tool.RunBtn.Click.fire()
    revit()
    return scene, tool


def test_window_asks():
    scene, tool = ran_window()
    drawer = tool.chrome.drawer
    closed = []
    tool.window.Closed += lambda s, a: closed.append(1)
    check('it slides away after a run', drawer.sliding and not tool.asking)
    drawer.land()
    bar = tool.asking
    check('then asks', drawer.parked and bar is not None and
          bar.FindName('AskDetail').Text == u'Done, 1:100 to 1:50')
    bar.FindName('ChangeBtn').Click.fire()
    drawer.land()
    check('Change opens the tool again', not drawer.parked and
          tool.asking is None and not closed)
    scene, tool = ran_window()
    closed = []
    tool.window.Closed += lambda s, a: closed.append(1)
    tool.chrome.drawer.land()
    tool.asking.FindName('ConfirmBtn').Click.fire()
    check('Confirm closes it', closed == [1] and tool.asking is None)
    scene, tool = ran_window()
    tool.chrome.drawer.land()
    gone = []
    tool.asking.Closed += lambda s, a: gone.append(1)
    tool.chrome.shrink.Click.fire()
    tool.chrome.drawer.land()
    check('the green arrow does the same as Change', gone == [1] and
          tool.asking is None)
    tool.chrome.shrink.Click.fire()
    tool.chrome.drawer.land()
    check('shrinking by hand does not ask', tool.asking is None)


def test_window_cad():
    scene = Scene()
    tool, revit = open_window(scene)
    check('no CAD, no question', tool.CadBox.Visibility == 'Collapsed')
    scene = Scene()
    cad = fake.ImportInstance(scene.doc, scene.view, ft(4600, -300), ft(400))
    tool, revit = open_window(scene)
    check('CAD blocks are pointed out', tool.CadBox.Visibility == 'Visible'
          and tool.CadText.Text == u'1 DWG import block in this view.' and
          tool.ExplodeTick.IsChecked)
    tool.ExplodeTick.IsChecked = False
    tool.ExplodeTick.Click.fire()
    tool.chips[50].IsChecked = True
    tool.RunBtn.Click.fire()
    revit()
    check('and left alone if asked', cad.Id.Value in scene.doc.elements)


def test_window_names():
    scene = Scene()
    tool, revit = open_window(scene)
    tool.NameBox.Text = 'N.T.S.'
    check('a name on its own can run', tool.RunBtn.IsEnabled and
          'N.T.S.' in tool.Status.Text)
    tool.CustomBox.Text = '1'
    tool.RunBtn.Click.fire()
    revit()
    check('scale and name both land', scene.view.Scale == 1 and
          'Shown as "N.T.S."' in tool.ViewWhere.Text and
          tool.NameBox.Text == 'N.T.S.' and not tool.RunBtn.IsEnabled)
    tool.chips[50].IsChecked = True
    check('a standard scale drops the name', tool.NameBox.Text == '')
    tool.RunBtn.Click.fire()
    revit()
    check('in Revit too', engine.scale_name(scene.view) == u'')


def test_window_follows_revit():
    scene = Scene()
    tool, revit = open_window(scene)
    other = fake.View(scene.doc, fake.ViewType.DraftingView, 20, 'Detail')
    fake.TextNote(scene.doc, other, (0, 0), .1, .01)
    tool.chips[50].IsChecked = True
    scene.uidoc.ActiveView = other
    tool.RunBtn.Click.fire()
    revit()
    check('another view is never scaled by mistake',
          other.Scale == 20 and scene.view.Scale == 100 and
          'has changed' in tool.Status.Text and
          tool.ScaleNow.Text == u'1:20')
    twin = fake.View(scene.doc, fake.ViewType.Legend, 100, 'Twin')
    fake.TextNote(scene.doc, twin, (0, 0), .1, .01)
    scene.uidoc.ActiveView = scene.view
    tool.window.MouseEnter.fire()
    revit()
    tool.chips[50].IsChecked = True
    scene.uidoc.ActiveView = twin
    tool.RunBtn.Click.fire()
    revit()
    check('nor one that happens to share its scale', twin.Scale == 100 and
          tool.ViewName.Text == u'Twin')
    scene.uidoc.ActiveView = scene.view
    tool.window.MouseEnter.fire()
    revit()
    check('it follows the view in Revit', tool.ScaleNow.Text == u'1:100')
    fake.UIThemeManager.CurrentCanvasTheme = 'Light'
    tool.window.Activated.fire()
    revit()
    check('and the canvas theme', tool._theme() == core.LIGHT)
    fake.UIThemeManager.CurrentCanvasTheme = 'Dark'
    tool.ThemeBtn.Click.fire()
    check('the chip overrides it',
          tool.settings['theme'] == 'dark' and tool.ThemeText.Text == 'Dark')
    tool.ThemeBtn.Click.fire()
    tool.ThemeBtn.Click.fire()


def test_window_refusals():
    scene = Scene()
    tool, revit = open_window(scene)
    fake.ExternalEvent.answers[:] = [fake.ExternalEventRequest.Denied]
    tool.chips[50].IsChecked = True
    tool.RunBtn.Click.fire()
    check('a refused job does not lock the window', not tool.busy and
          not tool.runner.jobs and tool.RunBtn.IsEnabled)
    fake.ExternalEvent.answers[:] = [fake.ExternalEventRequest.Pending]
    tool.RunBtn.Click.fire()
    check('a pending one is kept', tool.busy and len(tool.runner.jobs) == 1)
    scene.doc.fail = 'No'
    revit()
    check('a failure is told and the choice kept', not tool.busy and
          'Nothing was changed' in tool.Status.Text and tool.choice == 50 and
          tool.RunBtn.IsEnabled)


def test_window_is_safe():
    scene = Scene()
    tool, revit = open_window(scene)
    tool.chips[50].IsChecked = True
    tool.RunBtn.Click.fire()
    tool.window.Close()
    revit()
    check('closing calls off a run that is waiting', scene.view.Scale == 100)
    tool, revit = open_window(scene)
    tool._show = None
    try:
        tool.ResizeTick.Click.fire()
        escaped = False
    except Exception:
        escaped = True
    check('a handler that fails stays inside the window', not escaped and
          [x for x in tool.log.lines if x.startswith(u'!') and
           '_on_resize' in x])


def test_window_overlaps():
    scene = Scene()
    tool, revit = open_window(scene)
    check('nothing to warn of yet',
          tool.NoticeBox.Visibility == 'Collapsed')
    tool.chips[20].IsChecked = True
    check('a tight fit is flagged before the run: {0}'.format(
        tool.NoticeText.Text), tool.overlaps and
        tool.NoticeBox.Visibility == 'Visible')
    tool.SelectBtn.Click.fire()
    revit()
    check('and can be selected', sorted(
        str(i.Value) for i in scene.uidoc.Selection.ids) ==
        sorted(tool.overlaps))


def test_window_template_and_dims():
    scene = Scene()
    template = fake.View(scene.doc, fake.ViewType.Legend, 100, 'Legends')
    template.IsTemplate = True
    scene.view.template = template.Id
    tool, revit = open_window(scene)
    tool.chips[50].IsChecked = True
    check('a template holds Run back', not tool.RunBtn.IsEnabled and
          tool.TemplateBox.Visibility == 'Visible')
    tool.FreeTick.IsChecked = True
    tool.FreeTick.Click.fire()
    check('until it is let go', tool.RunBtn.IsEnabled)
    scene = Scene(group=False)
    fake.Dimension(scene.doc, scene.view, scene.lines[2], scene.lines[3], 0.0)
    tool, revit = open_window(scene)
    check('a view with dimensions keeps its drawn sizes to begin with',
          tool.resize is False and 'dimension' in tool.ResizeHint.Text)


def test_window_keys():
    scene = Scene()
    tool, revit = open_window(scene)
    drawer = tool.chrome.drawer
    closed = []
    tool.window.Closed += lambda s, a: closed.append(1)
    tool.window.PreviewKeyDown.fire(None, Keys('Esc'))
    check('Escape does not close it', not closed)
    tool.chrome.shrink.Click.fire()
    drawer.land()
    check('parked: only the header is left',
          tool.window.FindName('Body').Visibility == 'Collapsed' and
          tool.window.FindName('Footer').Visibility == 'Collapsed' and
          tool.chrome.shrink.Tag == 'shrunk')
    tool.window.PreviewKeyDown.fire(None, Keys('Esc'))
    drawer.land()
    check('Escape opens it again', not drawer.parked and
          tool.window.FindName('Body').Visibility == 'Visible' and
          tool.chrome.shrink.Tag is None and
          tool.window.MinHeight == 650.0)


TESTS = [(n, f) for n, f in sorted(globals().items())
         if n.startswith('test_')]


def run_all():
    for name, test in TESTS:
        try:
            test()
        except Exception as problem:
            import traceback
            FAILED.append('{0} crashed: {1!r}\n{2}'.format(
                name, problem, traceback.format_exc()))
    for line in FAILED:
        print('FAIL  ' + line)
    print('{0} checks in {1} tests, {2} failed'.format(
        COUNT[0], len(TESTS), len(FAILED)))
    return 1 if FAILED else 0


# ==========================================================================
# break it on purpose
# ==========================================================================
BREAKAGES = (
    ('lgs_core.py', 'self.k = self.new / self.old',
     'self.k = self.old / self.new'),
    ('lgs_core.py', 'self.fixed = (whole[0], whole[3])',
     'self.fixed = (0.0, 0.0)'),
    ('lgs_core.py', "return self.after(item, p) if name == 'elbow' "
     "else self.leader_target(p)", 'return self.scaled(p)'),
    ('lgs_core.py', 'push = (1.0 - self.k) / 2.0', 'push = 0.0'),
    ('lgs_core.py', 'if ra != rb:', 'if False:'),
    ('lgs_core.py', 'if (a, b) in was:', 'if False:'),
    ('lgs_core.py', 'return (v[1], -v[0])', 'return (-v[1], v[0])'),
    ('lgs_core.py', "word.endswith(u'dark') or word == u'0'",
     "word.endswith(u'dark')"),
    ('lgs_core.py', "if left != u'1':", 'if False:'),
    ('lgs_core.py', 'return work[1] + work[3] - bar - PARK_GAP',
     'return work[3] - bar - PARK_GAP'),
    ('lgs_core.py', 'return max(work[1], min(top, lowest))', 'return top'),
    ('lgs_core.py', '''                          self._from[1] + (self._to[1] - self._from[1]) * e)
        except Exception:
            self.land()''', '''                          self._from[1] + (self._to[1] - self._from[1]) * e)
        except ZeroDivisionError:
            self.land()'''),
    ('lgs_revit.py', 'self._set_name()\n            '
     'self.doc.Regenerate()', 'self._set_name()'),
    ('lgs_revit.py', 'pinned = self._unpin()', 'pinned = []'),
    ('lgs_revit.py', 'opened = self._open_groups()', 'opened = []'),
    ('lgs_revit.py', 'self._restack(order)', 'pass'),
    ('lgs_revit.py', 'self._hold_viewports(ports)', 'pass'),
    ('lgs_revit.py', 'self._leaders()\n            self._text_widths()',
     'self._text_widths()'),
    ('lgs_revit.py', 'self._lock(locked)', 'pass'),
    ('lgs_revit.py', 'if value > 0 and shows else None',
     'if value > 0 else None'),
    ('lgs_revit.py', 'return word in (u\'Model\', u\'Annotation\')',
     'return False'),
    ('lgs_revit.py', '                            self.reading.elements[key])',
     '                            self.doc.GetElement(DB.ElementId(int(key))))'),
    ('lgs_revit.py', 'self._move_dims()\n\n', 'pass\n\n'),
    ('lgs_revit.py', 'element.SetGeometryCurve(self._grown(curve), True)',
     'element.SetGeometryCurve(self._grown(curve), False)'),
    ('lgs_revit.py', 'DB.FilteredElementCollector(doc)'
     '.OwnedByView(view.Id),', ''),
    ('lgs_revit.py', 'self._set_edge_styles(new, styles)', 'pass'),
    ('lgs_revit.py', 'self._copy_values(element, new)', 'pass'),
    ('lgs_revit.py', 'self.view.SetElementOverrides(new.Id, look)', 'pass'),
    ('lgs_revit.py', 'item.host * self.plan.k)', 'item.host)'),
    ('lgs_revit.py', 'if status != DB.TransactionStatus.Committed:',
     'if False:'),
    ('lgs_revit.py', 'if whole.HasStarted() and not whole.HasEnded():\n'
     '                whole.RollBack()', 'if False:\n                pass'),
    ('lgs_revit.py', 'DB.CheckoutStatus.OwnedByOtherUser:',
     'DB.CheckoutStatus.OwnedByCurrentUser:'),
    ('lgs_revit.py', 'if self.free_template:\n                '
     'self.view.ViewTemplateId = DB.ElementId.InvalidElementId\n'
     '            self._probe()',
     'if False:\n                pass\n            self._probe()'),
    ('lgs_revit.py', 'return template if (wanted & can) - free else None',
     'return None'),
    ('lgs_revit.py', 'self._show(corners)', 'pass'),
    ('lgs_revit.py', 'z = 0.0             # a full circle has no ends',
     'raise'),
    ('lgs_revit.py', "name = node['name']\n        else:",
     "name = u'Group'\n        else:"),
    ('lgs_runner.py', 'self.jobs.remove(job)', 'pass'),
    ('lgs_runner.py', 'ExternalEventRequest.Pending):',
     'ExternalEventRequest.Accepted):'),
    ('lgs_window.py', 'lgs_revit.key_of(view) != shot.view_key or',
     'False or'),
    ('lgs_window.py', 'if sight == self.sight:', 'if False:'),
    ('lgs_window.py', 'self.chrome.drawer.park()', 'pass'),
    ('lgs_window.py', 'self.ask_next = False\n            self._ask()',
     'self._ask()'),
    ('lgs_revit.py', 'if not self._is_resized(item, element):',
     'if False and item:'),
    ('lgs_revit.py', "raise ValueError('the same CAD import is used "
     "elsewhere')", 'pass'),
    ('lgs_revit.py', 'self.redrawn.add(item.key)', 'pass'),
    ('lgs_revit.py', 'self._probe()\n', 'pass\n'),
    ('lgs_revit.py', 'if box and first:', 'if False:'),
    ('lgs_revit.py', 'core.SAME for n in (0, 1)):', '1e9 for n in (0, 1)):'),
    ('lgs_revit.py', '        part.RollBack()\n        self.doc.Regenerate()\n'
     '        votes = []', '        part.Commit()\n        votes = []'),
    ('lgs_core.py', 'return best if most >= 2 else None',
     'return votes[-1][:2]'),
    ('lgs_core.py', 'else insertion\n', 'else middle\n'),
    ('lgs_core.py', 'if insertion is not None and dotted:', 'if False:'),
    ('lgs_revit.py', '            if mine is not None:\n',
     '            if mine is not None and dotted[key] is not True:\n'),
    ('lgs_core.py', 'return min(pins, key=lambda p: min(abs(p - h) for h in '
     'hints))', 'return pins[0]'),
    ('lgs_revit.py', 'self._quiet(u\'line look\', self._look_like, line, '
     'style)', 'pass'),
    ('lgs_revit.py', 'has.Set(1 if self.name else 0)', 'has.Set(1)'),
    ('lgs_revit.py', 'if self.new == self.old:', 'if False:'),
    ('lgs_window.py', 'del self.runner.jobs[:]', 'pass'),
    ('lgs_window.py', 'self.resize = not shot.dims', 'self.resize = True'),
    ('lgs_window.py', 'if self.shot.template and not self.free:',
     'if False:'),
    ('lgs_window.py', '            if self.filling:\n                return\n'
     '            self.filling = True\n            self.CustomBox.Text',
     '            self.filling = False\n            self.CustomBox.Text'),
    ('lgs_ui.py', "c.shrink.Tag = 'shrunk' if parked else None", 'pass'),
    ('lgs_ui.py', 'c.window.MinHeight = self.low', 'pass'),
    ('lgs_ui.py', 'if args.Key in (Key.Escape, Key.Enter, Key.F11):',
     'if False:'),
)


def selftest():
    missed = 0
    for number, (name, good, bad) in enumerate(BREAKAGES, 1):
        folder = tempfile.mkdtemp()
        copy = os.path.join(folder, 'tool')
        shutil.copytree(HERE, copy, ignore=shutil.ignore_patterns(
            '__pycache__'))
        path = os.path.join(copy, name)
        with open(path, encoding='utf-8') as handle:
            text = handle.read()
        if text.count(good) != 1:
            print('STALE  {0}: {1!r} found {2} times'.format(
                name, good[:60], text.count(good)))
            missed += 1
        else:
            with open(path, 'w', encoding='utf-8') as handle:
                handle.write(text.replace(good, bad))
            run = subprocess.run([sys.executable, 'bench_logic.py'], cwd=copy,
                                 capture_output=True, text=True)
            if run.returncode == 0:
                print('MISSED {0}: {1!r}'.format(name, good[:60]))
                missed += 1
        shutil.rmtree(folder)
    print('{0} breakages, {1} caught'.format(len(BREAKAGES),
                                             len(BREAKAGES) - missed))
    return 1 if missed else 0


if __name__ == '__main__':
    sys.exit(selftest() if '--selftest' in sys.argv else run_all())
