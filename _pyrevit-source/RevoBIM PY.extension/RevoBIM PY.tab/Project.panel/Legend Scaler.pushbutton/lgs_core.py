# -*- coding: utf-8 -*-
"""Legend Scaler - every rule that needs no Revit and no .NET.

The idea the whole tool rests on
--------------------------------
Revit sizes text, symbols and tags on PAPER and everything else in the MODEL.
Change a legend from 1:100 to 1:50 and the text halves in the model while the
spacing between the rows stays as it was, so the layout falls apart.

Multiply every position by new / old about one fixed point and each element
lands on the same place on paper as before. Text needs no resizing at all: its
width is held on paper, so once its position is right its box is right.

    k = new scale / old scale
    new position = fixed point + k * (old position - fixed point)

Points are plain (x, y) tuples in feet, in the view's own right / up axes.
Boxes are (x0, y0, x1, y1).
"""

import os
import re

MM = 304.8

# ==========================================================================
# what an element is, as far as scaling is concerned
# ==========================================================================
TEXT = 'text'            # text notes                     - sized on paper
SYMBOL = 'symbol'        # generic annotations            - sized on paper
TAG = 'tag'              # tags and keynotes              - sized on paper
COMPONENT = 'component'  # legend components, detail items - real size
OTHER = 'other'          # anything else that can be moved - real size
LINE = 'line'            # detail lines                   - can be resized
REGION = 'region'        # filled and masking regions     - can be resized
SPAN = 'span'            # line based detail items        - can be resized
IMAGE = 'image'          # pictures                       - can be resized
IMPORT = 'import'        # CAD imports                    - can be resized
DIM = 'dim'              # dimensions                     - follow what they measure

ON_PAPER = (TEXT, SYMBOL, TAG)
DRAWN = (LINE, REGION, SPAN, IMAGE, IMPORT)
REAL = (COMPONENT, OTHER)

STANDARD_SCALES = (1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000)
MIN_SCALE = 1
MAX_SCALE = 24000


def scale_text(scale):
    return u'1:{0}'.format(int(scale))


def parse_scale(text):
    """The scale somebody typed - 50, 1:50, 1 : 50 or 1/50 - or None."""
    raw = (u'{0}'.format(text or u'')).strip().replace(u' ', u'')
    raw = raw.replace(u',', u'')
    for mark in (u':', u'/'):
        if mark in raw:
            left, right = raw.split(mark, 1)
            if left != u'1':
                return None
            raw = right
            break
    if not re.match(u'[0-9]+$', raw):
        return None
    value = int(raw)
    if value < MIN_SCALE or value > MAX_SCALE:
        return None
    return value


# ==========================================================================
# boxes
# ==========================================================================
def box_of(points):
    xs = [p[0] for p in points]
    ys = [p[1] for p in points]
    if not xs:
        return None
    return (min(xs), min(ys), max(xs), max(ys))


def union(boxes):
    boxes = [b for b in boxes if b is not None]
    if not boxes:
        return None
    return (min(b[0] for b in boxes), min(b[1] for b in boxes),
            max(b[2] for b in boxes), max(b[3] for b in boxes))


def centre(box):
    return ((box[0] + box[2]) / 2.0, (box[1] + box[3]) / 2.0)


def width(box):
    return box[2] - box[0]


def height(box):
    return box[3] - box[1]


def area(box):
    return max(0.0, width(box)) * max(0.0, height(box))


def overlap(a, b, gap=0.0):
    """True when the boxes share more than `gap`. A negative gap lets boxes
    that only come close count as touching."""
    return (min(a[2], b[2]) - max(a[0], b[0]) > gap and
            min(a[3], b[3]) - max(a[1], b[1]) > gap)


def contains(box, point, tol=0.0):
    return (box[0] - tol <= point[0] <= box[2] + tol and
            box[1] - tol <= point[1] <= box[3] + tol)


def close_pairs(boxes, gap=0.0):
    """Index pairs of overlapping boxes, by a sweep along x rather than by
    comparing everything with everything."""
    order = sorted(range(len(boxes)), key=lambda i: boxes[i][0])
    live = []
    pairs = []
    for i in order:
        left = boxes[i][0]
        live = [j for j in live if boxes[j][2] - left > gap]
        for j in live:
            if overlap(boxes[i], boxes[j], gap):
                pairs.append((min(i, j), max(i, j)))
        live.append(i)
    return pairs


# ==========================================================================
# one element, as the plan sees it
# ==========================================================================
class Item(object):
    """key     - the element id as text
    box     - what it covers in the view
    anchor  - the point the tool places: a text note's own position, a
              symbol's insertion point, the middle of a component
    leaders - [(name, point)] leader ends and elbows
    strokes - polylines for the preview
    refs    - keys of the elements a dimension measures
    loose   - never joined to its neighbours (legend components)
    host    - a wall or pipe legend component's Host Length, else None"""

    def __init__(self, key, kind, box, anchor=None, leaders=None,
                 strokes=None, refs=None, loose=False, host=None):
        self.key = key
        self.kind = kind
        self.box = box
        self.anchor = anchor if anchor is not None else centre(box)
        self.leaders = leaders or []
        self.strokes = strokes or []
        self.refs = refs or []
        self.loose = loose
        self.host = host
        self.flat = False       # a family that is only lines, so can be redrawn


class Piece(object):
    """Drawn elements that touch, moved as one so a drawing stays whole."""

    def __init__(self, keys, box):
        self.keys = keys
        self.box = box
        self.delta = (0.0, 0.0)


TOUCH = 3.0 / MM         # drawn things this close belong together
LEADER_TOUCH = 5.0 / MM  # a leader this close to a component points at it
MAIN_SHARE = 0.5         # a piece with this much of the area is "the drawing"


def build_pieces(items):
    """Join up lines, regions and detail items that touch each other."""
    drawn = [i for i in items
             if i.box is not None and
             (i.kind in DRAWN or (i.kind in REAL and not i.loose))]
    parent = list(range(len(drawn)))

    def find(n):
        while parent[n] != n:
            parent[n] = parent[parent[n]]
            n = parent[n]
        return n

    for a, b in close_pairs([i.box for i in drawn], -TOUCH):
        ra, rb = find(a), find(b)
        if ra != rb:
            parent[rb] = ra
    groups = {}
    for n in range(len(drawn)):
        groups.setdefault(find(n), []).append(drawn[n])
    pieces = []
    for root in sorted(groups):
        members = groups[root]
        pieces.append(Piece([m.key for m in members],
                            union([m.box for m in members])))
    return pieces


# ==========================================================================
# the plan
# ==========================================================================
class Plan(object):
    """Where everything goes when a view changes from one scale to another.

    resize True  - lines, regions, images and CAD are resized with the
                   layout, so they print exactly as they did.
    resize False - they keep the size they were drawn at. Whatever touches
                   moves as one piece and the notes are laid out round it."""

    def __init__(self, items, old, new, resize, redraw=False, explode=True):
        self.old = float(old)
        self.new = float(new)
        self.k = self.new / self.old
        self.resize = bool(resize)
        self.redraw = bool(redraw)      # families too, as detail lines
        self.explode = bool(explode)    # CAD blocks become grouped lines
        self.items = items
        self.by_key = dict((i.key, i) for i in items)
        whole = union([i.box for i in items]) or (0.0, 0.0, 0.0, 0.0)
        # the top left corner stays put: that is where a legend is read from
        self.fixed = (whole[0], whole[3])
        self.pieces = []
        self.piece_of = {}
        self.main = None
        if not self.resize:
            self._make_pieces()

    def _make_pieces(self):
        self.pieces = build_pieces(self.items)
        if not self.pieces:
            return
        for piece in self.pieces:
            for key in piece.keys:
                self.piece_of[key] = piece
        biggest = max(self.pieces, key=lambda p: area(p.box))
        everything = sum(area(p.box) for p in self.pieces)
        if everything > 0 and area(biggest.box) >= MAIN_SHARE * everything:
            self.main = biggest
            biggest.delta = self._shift(centre(biggest.box))
        for piece in self.pieces:
            if piece is not self.main:
                middle = centre(piece.box)
                to = self.place(middle)
                piece.delta = (to[0] - middle[0], to[1] - middle[1])

    def _shift(self, p):
        q = self.scaled(p)
        return (q[0] - p[0], q[1] - p[1])

    # ---------------------------------------------------------- positions
    def scaled(self, p):
        """The same place on paper."""
        return (self.fixed[0] + self.k * (p[0] - self.fixed[0]),
                self.fixed[1] + self.k * (p[1] - self.fixed[1]))

    def place(self, p):
        """The same place on paper, allowing for a drawing that kept its real
        size: what sits inside it stays where it is on it, what sits beside it
        keeps its gap to the edge."""
        q = self.scaled(p)
        if self.main is None:
            return q
        box = self.main.box
        if contains(box, p):
            return (p[0] + self.main.delta[0], p[1] + self.main.delta[1])
        push = (1.0 - self.k) / 2.0
        if p[0] < box[0]:
            return (q[0] - push * width(box), q[1])
        if p[0] > box[2]:
            return (q[0] + push * width(box), q[1])
        if p[1] < box[1]:
            return (q[0], q[1] - push * height(box))
        return (q[0], q[1] + push * height(box))

    def piece_for(self, item):
        """The piece an element travels with, if any."""
        if item.key in self.piece_of:
            return self.piece_of[item.key]
        if item.kind == DIM:
            for ref in item.refs:
                if ref in self.piece_of:
                    return self.piece_of[ref]
        if item.kind in ON_PAPER and item.box is not None:
            middle = centre(item.box)
            inside = [p for p in self.pieces if contains(p.box, middle)]
            if inside:
                return min(inside, key=lambda p: area(p.box))
        return None

    def target(self, item):
        """Where the element's anchor point has to end up."""
        if self.resize:
            return self.scaled(item.anchor)
        piece = self.piece_for(item)
        if piece is not None:
            return (item.anchor[0] + piece.delta[0],
                    item.anchor[1] + piece.delta[1])
        return self.place(item.anchor)

    def resizes(self, item):
        return self.resize and (item.kind in DRAWN or
                                (self.redraw and item.flat))

    def leader_target(self, p):
        """Where a leader end or elbow goes. One that points at something kept
        at its real size has to stay on it, not on the bare paper position."""
        holder = None
        for item in self.items:
            if item.box is None or item.kind in ON_PAPER or item.kind == DIM:
                continue
            if self.resizes(item):
                continue
            if contains(item.box, p, LEADER_TOUCH):
                if holder is None or area(item.box) < area(holder.box):
                    holder = item
        if holder is not None:
            to = self.target(holder)
            return (p[0] + to[0] - holder.anchor[0],
                    p[1] + to[1] - holder.anchor[1])
        return self.scaled(p) if self.resize else self.place(p)

    def leader_point(self, item, name, p):
        """An elbow belongs to its text, so the landing stays level with it; an
        end belongs to whatever it points at."""
        return self.after(item, p) if name == 'elbow' else self.leader_target(p)

    # ------------------------------------------------------- after sizes
    def size_factor(self, item):
        """How the element's size in the model changes, (x, y)."""
        if item.kind in ON_PAPER or self.resizes(item):
            return (self.k, self.k)
        if self.resize and item.host:
            # a wall or pipe sample: only its length can be changed
            if abs(width(item.box) - item.host) < 0.02 * item.host:
                return (self.k, 1.0)
            if abs(height(item.box) - item.host) < 0.02 * item.host:
                return (1.0, self.k)
        return (1.0, 1.0)

    def after(self, item, p):
        """Where a point of the element ends up, for the preview."""
        fx, fy = self.size_factor(item)
        to = self.target(item)
        return (to[0] + fx * (p[0] - item.anchor[0]),
                to[1] + fy * (p[1] - item.anchor[1]))

    def after_box(self, item):
        a = self.after(item, (item.box[0], item.box[1]))
        b = self.after(item, (item.box[2], item.box[3]))
        return (min(a[0], b[0]), min(a[1], b[1]),
                max(a[0], b[0]), max(a[1], b[1]))

    # ---------------------------------------------------------- overlaps
    def new_overlaps(self, measured=None):
        """Keys of families that will run into something they were clear of.

        They print at a different size at the new scale - that is what the
        scale is for - so a big enough jump can close the gap to the text."""
        look = [i for i in self.items
                if i.box is not None and (i.kind in ON_PAPER or i.kind in REAL)]
        gap = 0.3 / MM
        was = set(close_pairs([_shrink(i.box, self.old) for i in look], gap))
        measured = measured or {}
        now = close_pairs([_shrink(measured.get(i.key) or self.after_box(i),
                                   self.new)
                           for i in look], gap)
        keys = []
        for a, b in now:
            if (a, b) in was:
                continue
            for item in (look[a], look[b]):
                if item.kind in REAL and item.key not in keys:
                    keys.append(item.key)
        return keys


def _shrink(box, scale):
    return tuple(v / scale for v in box)


# ==========================================================================
# the sheets
# ==========================================================================
NONE, CLOCKWISE, ANTICLOCKWISE = 0, 1, 2


def turn(v, rotation):
    if rotation == CLOCKWISE:
        return (v[1], -v[0])
    if rotation == ANTICLOCKWISE:
        return (-v[1], v[0])
    return v


def on_sheet(box_centre, outline_centre, scale, p, rotation=NONE):
    """Where a point of the view shows on the sheet. View.Outline is the
    view's extents divided by its scale, and its middle is the viewport's."""
    v = turn((p[0] / scale - outline_centre[0],
              p[1] / scale - outline_centre[1]), rotation)
    return (box_centre[0] + v[0], box_centre[1] + v[1])


def viewport_centre(sheet_point, outline_centre, scale, p, rotation=NONE):
    """The viewport middle that puts point p of the view at sheet_point."""
    v = turn((p[0] / scale - outline_centre[0],
              p[1] / scale - outline_centre[1]), rotation)
    return (sheet_point[0] - v[0], sheet_point[1] - v[1])


# ==========================================================================
# the preview
# ==========================================================================
def preview(plan, limit=1500):
    """(before, after, whole) - shapes as (kind group, polyline or box) in
    paper feet, both measured from the point that stays put, and the box that
    holds both so the two pictures can be drawn at one size."""
    before, after = [], []
    ox, oy = plan.fixed

    def was(p):
        return ((p[0] - ox) / plan.old, (p[1] - oy) / plan.old)

    def now(p):
        return ((p[0] - ox) / plan.new, (p[1] - oy) / plan.new)

    for item in plan.items[:limit]:
        if item.box is None:
            continue
        group = 'text' if item.kind in ON_PAPER else (
            'line' if item.kind in DRAWN or item.kind == DIM else 'family')
        if item.strokes:
            for stroke in item.strokes:
                before.append((group, [was(p) for p in stroke]))
                after.append((group, [now(plan.after(item, p))
                                      for p in stroke]))
        else:
            b = item.box
            corners = [(b[0], b[1]), (b[2], b[1]), (b[2], b[3]), (b[0], b[3])]
            if item.kind == DIM:
                continue
            before.append((group, [was(p) for p in corners] +
                           [was(corners[0])]))
            c = plan.after_box(item)
            corners = [(c[0], c[1]), (c[2], c[1]), (c[2], c[3]), (c[0], c[3])]
            after.append((group, [now(p) for p in corners] +
                          [now(corners[0])]))
    whole = union([box_of(s[1]) for s in before + after])
    return before, after, whole


def shapes_box(shapes):
    return union([box_of(s[1]) for s in shapes])


def fit(whole, wide, high, margin=10.0):
    """(scale, dx, dy) drawing `whole` centred in a wide x high canvas with y
    pointing down."""
    if whole is None:
        return (1.0, 0.0, 0.0)
    w = max(width(whole), 1e-9)
    h = max(height(whole), 1e-9)
    s = min(max(1.0, wide - 2 * margin) / w, max(1.0, high - 2 * margin) / h)
    dx = (wide - s * w) / 2.0 - s * whole[0]
    dy = (high - s * h) / 2.0 + s * whole[3]
    return (s, dx, dy)


def paper_size_text(box):
    if box is None:
        return u''
    return u'{0} x {1} mm on paper'.format(
        int(round(width(box) * MM)), int(round(height(box) * MM)))


# ==========================================================================
# wording
# ==========================================================================
def count_text(n, one, many=None):
    return u'{0} {1}'.format(n, one if n == 1 else (many or one + u's'))


KIND_WORDS = (
    (TEXT, u'text note', None),
    (COMPONENT, u'family', u'families'),
    (SYMBOL, u'symbol', None),
    (TAG, u'tag', None),
    (LINE, u'line', None),
    (REGION, u'filled region', None),
    (SPAN, u'line based item', None),
    (IMAGE, u'image', None),
    (IMPORT, u'CAD import', None),
    (DIM, u'dimension', None),
    (OTHER, u'other element', None),
)


def contents_text(items):
    counts = {}
    for item in items:
        counts[item.kind] = counts.get(item.kind, 0) + 1
    parts = [count_text(counts[kind], one, many)
             for kind, one, many in KIND_WORDS if counts.get(kind)]
    if not parts:
        return u'Nothing in this view yet'
    return u', '.join(parts)


def times_text(old, new):
    """How differently something of a fixed size prints: 100 times larger."""
    ratio = float(max(old, new)) / min(old, new)
    return u'{0:g} times {1}'.format(round(ratio, 1),
                                     u'larger' if old > new else u'smaller')


PROBE = (6000, 12000)       # scales at which a nested symbol outgrows its body


SAME = 5.0 / MM             # pins this close are one and the same
NEAR = 50.0 / MM


def pins_of(low, high):
    """Where the paper-sized parts of a family are pinned: ([x...], [y...]).

    The family's box is its body, at real size, and whatever in it is sized on
    paper. low and high are that box at the two PROBE scales, where every edge
    a paper-sized part reaches moves in a straight line with the scale. Run
    the line back to nothing and it ends at that part's pin.

    Two different pins on one axis mean two such parts: the symbol, and the
    dot Revit draws at a room calculation point some way off."""
    s1, s2 = float(PROBE[0]), float(PROBE[1])
    out = ([], [])
    for axis in (0, 1):
        for edge in (axis, axis + 2):
            slope = (high[edge] - low[edge]) / (s2 - s1)
            if abs(slope) > 0.02 / MM:          # 0.02 mm on paper
                out[axis].append(low[edge] - slope * s1)
    return out


def agree(pins):
    return len(pins) == 2 and abs(pins[0] - pins[1]) <= SAME


def one_point(pins):
    """The point both axes agree on, or None when a second part is in play."""
    if agree(pins[0]) and agree(pins[1]):
        return (sum(pins[0]) / 2.0, sum(pins[1]) / 2.0)
    return None


def choose_pin(pins, insertion, hints, middle, dotted):
    """The symbol's place on one axis. insertion is the family's insertion
    point, or None if it could not be found. dotted is True, False or None
    for a family with a room calculation point, without one, or not known.
    hints are where the neighbours say the symbol should be."""
    if dotted is False and agree(pins):
        return sum(pins) / 2.0      # nothing else in it could mislead
    if insertion is not None and dotted:
        return insertion            # any pin may be the calculation dot's
    if insertion is not None:
        near = [p for p in pins if abs(p - insertion) <= NEAR]
        return min(near, key=lambda p: abs(p - insertion)) if near \
            else insertion
    if not pins:
        return middle
    if hints and not agree(pins):
        return min(pins, key=lambda p: min(abs(p - h) for h in hints))
    return sum(pins) / len(pins) if agree(pins) else pins[0]


def shared_offset(votes):
    """votes: [(x, y, certain)] - for each family, how far its own symbol sits
    from the point the stand-in gave. Families with their symbol squarely on
    their insertion point all say the same, and that is how far the stand-in
    is out; calculation dots set off from their families each say something
    else. None without two that agree, or one that is certain."""
    best, most = None, 0
    for x, y, certain in votes:
        count = len([v for v in votes if abs(v[0] - x) <= SAME and
                     abs(v[1] - y) <= SAME]) + (1 if certain else 0)
        if count > most:
            best, most = (x, y), count
    return best if most >= 2 else None


def median(values):
    values = sorted(values)
    return values[len(values) // 2] if values else None


def block_name(raw):
    """SCH_IMPORT_ and the block's own name: no file name in front, no .dwg
    behind, and none of the characters Revit refuses."""
    name = clean_name(raw)
    parts = re.split(u'(?i)[.]dwg', name)
    parts = [p.strip(u' .:-_') for p in parts if p.strip(u' .:-_')]
    name = parts[-1] if parts else u'Block'
    name = re.sub(u'[\\\\:{}\\[\\]|;<>?`~]', u'_', name)
    return u'SCH_IMPORT_{0}'.format(name)


def clean_name(text):
    return (u'{0}'.format(text or u'')).strip()


def longer_steps(points, least):
    """A polyline with no step shorter than `least`, which Revit would
    refuse to draw. Its two ends stay where they are."""
    def gap(a, b):
        return ((a[0] - b[0]) ** 2 + (a[1] - b[1]) ** 2) ** 0.5
    if len(points) < 2:
        return []
    kept = [points[0]]
    for p in points[1:-1]:
        if gap(p, kept[-1]) > least:
            kept.append(p)
    while len(kept) > 1 and gap(kept[-1], points[-1]) <= least:
        kept.pop()
    if gap(kept[-1], points[-1]) <= least:
        return []
    return kept + [points[-1]]


def resize_hint(dims, resize):
    if not dims:
        if resize:
            return u'They print at the size they do now.'
        return (u'They keep the size they were drawn at. '
                u'Lines that touch move as one piece.')
    word = count_text(dims, u'dimension')
    if resize:
        return (u'{0} will read a different value, because the lines '
                u'they measure change size.'.format(word))
    return (u'Off because the view has {0}: the drawing keeps its real '
            u'size, so the values stay right.'.format(word))


# ==========================================================================
# names for groups that had to be opened
# ==========================================================================
def free_name(wanted, taken):
    if wanted not in taken:
        return wanted
    n = 2
    while u'{0} ({1})'.format(wanted, n) in taken:
        n += 1
    return u'{0} ({1})'.format(wanted, n)


# ==========================================================================
# theme
# ==========================================================================
FOLLOW, DARK, LIGHT = 'follow', 'dark', 'light'
THEME_WORDS = {FOLLOW: u'Auto', DARK: u'Dark', LIGHT: u'Light'}

PALETTES = {
    # Revit's own dark theme, accents lifted so text clears 4.5:1 on it
    DARK: {
        'WinBg': '#3C4454', 'Card': '#323C48', 'Field': '#2D3441',
        'Bar': '#222933', 'Edge': '#4D5666', 'EdgeStrong': '#515C6B',
        'Text': '#EEF0F4', 'Muted': '#ABB3BF', 'Disabled': '#6B7484',
        'Blue': '#72BAF0', 'Orange': '#F2A452', 'Green': '#4EC06D',
        'GreenHover': '#6AD187', 'Red': '#F08A86', 'CloseHover': '#C9403B',
        'Sel': '#3A7392', 'SelText': '#FFFFFF', 'HoverBg': '#444E5E',
        'BtnFill': '#465063', 'OnAccent': '#14181D', 'Paper': '#2D3441',
    },
    LIGHT: {
        'WinBg': '#F1F2F5', 'Card': '#FFFFFF', 'Field': '#FFFFFF',
        'Bar': '#E4E7EC', 'Edge': '#CBD0D8', 'EdgeStrong': '#9DA5B2',
        'Text': '#1F242B', 'Muted': '#565E6B', 'Disabled': '#9AA2AE',
        'Blue': '#1767AD', 'Orange': '#98540A', 'Green': '#26723B',
        'GreenHover': '#1E5E30', 'Red': '#B32D28', 'CloseHover': '#C9403B',
        'Sel': '#CFE4F6', 'SelText': '#12344F', 'HoverBg': '#D8DDE5',
        'BtnFill': '#DCE0E7', 'OnAccent': '#FFFFFF', 'Paper': '#FFFFFF',
    },
}


def next_theme(setting):
    order = (FOLLOW, DARK, LIGHT)
    if setting not in order:
        return FOLLOW
    return order[(order.index(setting) + 1) % len(order)]


def theme_name(value):
    """Dark or light from whatever Revit's UITheme hands back. Compared as
    words: UITheme.Dark is 0, so a truth test would call it a failed read."""
    word = (u'{0}'.format(value)).strip().lower() if value is not None else u''
    if word.endswith(u'dark') or word == u'0':
        return DARK
    if word.endswith(u'light') or word == u'1':
        return LIGHT
    return None


def theme_from_canvas(rgb):
    if rgb is None:
        return None
    r, g, b = rgb
    return DARK if (0.299 * r + 0.587 * g + 0.114 * b) < 128 else LIGHT


def resolve_theme(setting, canvas):
    if setting in (DARK, LIGHT):
        return setting
    return canvas if canvas in (DARK, LIGHT) else DARK


def luminance(hex_colour):
    out = []
    for n in (1, 3, 5):
        c = int(hex_colour[n:n + 2], 16) / 255.0
        out.append(c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4)
    return 0.2126 * out[0] + 0.7152 * out[1] + 0.0722 * out[2]


def contrast(a, b):
    la, lb = luminance(a), luminance(b)
    return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)


# ==========================================================================
# the shrink to taskbar drawer
# ==========================================================================
SLIDE_SECONDS = 0.28
PARK_GAP = 8.0


def ease(p):
    p = min(1.0, max(0.0, p))
    return 1.0 - (1.0 - p) ** 3


def parked_top(work, bar):
    """work is (left, top, width, height) of the screen the window is on. A
    screen above the main one has a negative top, and that is kept."""
    return work[1] + work[3] - bar - PARK_GAP


def reopened_top(work, full, home, parked_at, now_at):
    """Back where it was, or up from wherever the bar has been carried."""
    top = home if abs(now_at - parked_at) < 2.0 else now_at
    lowest = work[1] + work[3] - full
    return max(work[1], min(top, lowest))


class Drawer(object):
    """The state machine. The host owns the real window, clock and timer:

        host.bounds()   -> (left, top, width, height)
        host.work()     -> (left, top, width, height) of its screen
        host.bar()      -> height of the header on its own
        host.put(top, height)
        host.before(closing) / host.landed(parked)
        host.clock()    -> seconds
        host.start(tick) / host.stop()"""

    def __init__(self, host):
        self.host = host
        self.parked = False
        self.sliding = False
        self.home = None
        self.parked_at = None
        self._from = self._to = None
        self._began = 0.0
        self._closing = False

    def toggle(self):
        if self.sliding:
            return
        if self.parked:
            self.reopen()
        else:
            self.park()

    def park(self):
        if self.sliding or self.parked:
            return
        self.home = self.host.bounds()
        bar = self.host.bar()
        self.parked_at = parked_top(self.host.work(), bar)
        self._slide(True, (self.home[1], self.home[3]), (self.parked_at, bar))

    def reopen(self):
        if self.sliding or not self.parked:
            return
        now = self.host.bounds()
        full = self.home[3]
        top = reopened_top(self.host.work(), full, self.home[1],
                           self.parked_at, now[1])
        self._slide(False, (now[1], now[3]), (top, full))

    def _slide(self, closing, start, end):
        self._closing = closing
        self._from, self._to = start, end
        self.sliding = True
        try:
            self.host.before(closing)
            self._began = self.host.clock()
            self.host.start(self.tick)
        except Exception:
            self.land()

    def tick(self):
        if not self.sliding:
            return
        try:
            p = (self.host.clock() - self._began) / SLIDE_SECONDS
            if p >= 1.0:
                self.land()
                return
            e = ease(p)
            self.host.put(self._from[0] + (self._to[0] - self._from[0]) * e,
                          self._from[1] + (self._to[1] - self._from[1]) * e)
        except Exception:
            self.land()

    def land(self):
        """The final state is forced whatever went wrong on the way, so the
        drawer can never be left half shut."""
        try:
            self.host.stop()
        except Exception:
            pass
        self.sliding = False
        self.parked = self._closing
        try:
            self.host.landed(self.parked)
        finally:
            self.host.put(self._to[0], self._to[1])

    def full_bounds(self):
        """The window's real size, even while it is parked."""
        now = self.host.bounds()
        if (self.parked or self.sliding) and self.home is not None:
            return (now[0], self.home[1], self.home[2], self.home[3])
        return now


# ==========================================================================
# settings
# ==========================================================================
SETTINGS_VERSION = 1
MIGRATIONS = {}
DEFAULTS = {
    'theme': FOLLOW,
    'debug': '1',
    'hold_sheets': '1',
    'width': '900',
    'height': '720',
}


def parse_settings(text):
    out = dict(DEFAULTS)
    for line in (text or '').splitlines():
        if '=' not in line:
            continue
        key, value = line.split('=', 1)
        key = key.strip()
        if key in DEFAULTS:
            out[key] = value.strip()
    if out['theme'] not in THEME_WORDS:
        out['theme'] = FOLLOW
    return out


def dump_settings(values):
    lines = ['version={0}'.format(SETTINGS_VERSION)]
    for key in sorted(DEFAULTS):
        lines.append('{0}={1}'.format(key, values.get(key, DEFAULTS[key])))
    return '\n'.join(lines) + '\n'


def number(text, low, high, fallback):
    try:
        value = float(text)
    except Exception:
        return fallback
    return value if low <= value <= high else fallback


def data_folder():
    root = os.environ.get('APPDATA') or os.path.expanduser('~')
    return os.path.join(root, 'RevoBIM')


def data_file(name):
    return os.path.join(data_folder(), name)


def load_settings():
    try:
        with open(data_file('legend_scaler.txt'), 'r') as handle:
            return parse_settings(handle.read())
    except Exception:
        return dict(DEFAULTS)


def save_settings(values):
    try:
        if not os.path.isdir(data_folder()):
            os.makedirs(data_folder())
        with open(data_file('legend_scaler.txt'), 'w') as handle:
            handle.write(dump_settings(values))
        return True
    except Exception:
        return False


# ==========================================================================
# the debug log
# ==========================================================================
class Log(object):
    """Kept in memory; written to file only while the Debug tick is on."""

    def __init__(self, on=True):
        self.on = on
        self.lines = []

    def __call__(self, text):
        self.lines.append(u'{0}'.format(text))

    def error(self, where, problem):
        self(u'! {0}: {1}: {2}'.format(where, type(problem).__name__, problem))

    def flush(self):
        if not self.on:
            return
        try:
            if not os.path.isdir(data_folder()):
                os.makedirs(data_folder())
            body = u'\r\n'.join(self.lines) + u'\r\n'
            with open(data_file('legend_scaler_debug.txt'), 'wb') as handle:
                handle.write(body.encode('utf-8'))
        except Exception:
            pass
