# -*- coding: utf-8 -*-
"""Static rules for Legend Scaler: the mistakes that only show inside Revit,
usually as a blank white window.

    python import_check.py              every rule
    python import_check.py --selftest   break each rule on purpose
Plain Python 3, from the tool's folder. Revit never loads this."""

import ast
import os
import re
import shutil
import sys
import tempfile
from xml.dom import minidom

HERE = os.path.dirname(os.path.abspath(__file__))
SHIPPED = ('script.py', 'lgs_version.py', 'lgs_clr.py', 'lgs_core.py',
           'lgs_revit.py', 'lgs_runner.py', 'lgs_ui.py', 'lgs_window.py')

# which assemblies can provide a namespace, on 4.8 and on .NET 8
PROVIDES = {
    'System': ('mscorlib', 'System'),
    'System.IO': ('mscorlib',),
    'System.Collections.Generic': ('System.Core',),
    'System.Windows': ('PresentationFramework',),
    'System.Windows.Controls': ('PresentationFramework',),
    'System.Windows.Forms': ('System.Windows.Forms',),
    'System.Windows.Input': ('PresentationCore',),
    'System.Windows.Interop': ('PresentationFramework',),
    'System.Windows.Markup': ('PresentationFramework',),
    'System.Windows.Media': ('PresentationCore',),
    'System.Windows.Media.Imaging': ('PresentationCore',),
    'System.Windows.Shapes': ('PresentationFramework',),
    'System.Windows.Threading': ('WindowsBase',),
}


class Tool(object):
    def __init__(self, folder):
        self.folder = folder
        self.text = {}
        for name in SHIPPED + ('Theme.xaml', 'LegendScaler.xaml',
                               'ConfirmBar.xaml', 'CHANGELOG.md', 'bundle.yaml'):
            with open(os.path.join(folder, name), encoding='utf-8') as h:
                self.text[name] = h.read()
        self.tree = dict((n, ast.parse(self.text[n])) for n in SHIPPED)

    def xml(self, name):
        return minidom.parseString(self.text[name].encode('utf-8'))

    def styles(self):
        out = {}
        for style in self.xml('Theme.xaml').getElementsByTagName('Style'):
            if style.hasAttribute('x:Key'):
                out[style.getAttribute('x:Key')] = re.search(
                    r'x:Type (\w+)', style.getAttribute('TargetType')).group(1)
        return out

    def brushes(self):
        return dict((b.getAttribute('x:Key'), b.getAttribute('Color'))
                    for b in self.xml('Theme.xaml')
                    .getElementsByTagName('SolidColorBrush'))


# ==========================================================================
# the rules: each hands back a list of what is wrong
# ==========================================================================
def rule_xaml_parses(t):
    out = []
    for name in ('Theme.xaml', 'LegendScaler.xaml', 'ConfirmBar.xaml'):
        try:
            t.xml(name)
        except Exception as problem:
            out.append('{0}: {1}'.format(name, problem))
    return out


def rule_layout_resources(t):
    layout = t.text['LegendScaler.xaml'] + t.text['ConfirmBar.xaml']
    out = ['StaticResource in the layout'] if 'StaticResource' in layout \
        else []
    keys = set(t.styles()) | set(t.brushes())
    for name in ('LegendScaler.xaml', 'ConfirmBar.xaml', 'Theme.xaml'):
        for key in set(re.findall(r'\{DynamicResource (\w+)\}',
                                  t.text[name])):
            if key not in keys:
                out.append('{0} asks for {1}'.format(name, key))
    both = set(t.styles()) & set(t.brushes())
    out.extend('{0} is a brush and a style'.format(k) for k in both)
    return out


def rule_styles_fit(t):
    styles = t.styles()
    out = []
    for e in t.xml('LegendScaler.xaml').getElementsByTagName('*') + \
            t.xml('ConfirmBar.xaml').getElementsByTagName('*'):
        m = re.match(r'\{DynamicResource (\w+)\}', e.getAttribute('Style'))
        if m and styles.get(m.group(1)) != e.tagName:
            out.append('{0} on a {1}'.format(m.group(1), e.tagName))
    return out


def rule_no_handlers_in_layout(t):
    names = ('Click', 'Checked', 'TextChanged', 'Loaded', 'MouseDown',
             'SelectionChanged')
    return ['{0} handler on {1}'.format(a, e.tagName)
            for e in t.xml('LegendScaler.xaml').getElementsByTagName('*')
            for a in names if e.hasAttribute(a)]


def rule_named_parts_exist(t):
    named = set(re.findall(r'x:Name="(\w+)"', t.text['LegendScaler.xaml'] +
                           t.text['ConfirmBar.xaml']))
    asked = set(re.findall(r"(?:find|FindName)\('(\w+)'\)",
                           t.text['lgs_ui.py'] + t.text['lgs_window.py']))
    asked |= set(re.findall(r"'(Grip\w+)':", t.text['lgs_ui.py']))
    loop = re.search(r'for name in \((.*?)\):\s+setattr',
                     t.text['lgs_window.py'], re.S)
    asked |= set(re.findall(r"'(\w+)'", loop.group(1)))
    return sorted(asked - named)


def rule_old_python(t):
    """Anything IronPython 2.7 cannot read."""
    out = []
    for name in SHIPPED:
        try:
            t.text[name].encode('ascii')
        except UnicodeEncodeError:
            out.append(name + ': not plain ASCII')
        for n in ast.walk(t.tree[name]):
            bad = None
            if isinstance(n, ast.JoinedStr):
                bad = 'an f-string'
            elif isinstance(n, (ast.Nonlocal, ast.AnnAssign, ast.YieldFrom,
                                ast.NamedExpr, ast.AsyncFunctionDef)):
                bad = type(n).__name__
            elif isinstance(n, ast.Raise) and n.cause is not None:
                bad = 'raise from'
            elif isinstance(n, (ast.FunctionDef, ast.Lambda)) and (
                    n.args.kwonlyargs or getattr(n, 'returns', None) or
                    [a for a in n.args.args if a.annotation]):
                bad = 'keyword only or annotated arguments'
            elif isinstance(n, ast.Call) and isinstance(n.func, ast.Name) \
                    and n.func.id in ('print', 'super'):
                bad = n.func.id
            elif isinstance(n, ast.Attribute) and n.attr == 'IntegerValue':
                bad = '.IntegerValue, gone in Revit 2026'
            elif isinstance(n, ast.ImportFrom) and \
                    [a for a in n.names if a.name == 'Uri']:
                bad = 'System.Uri, moved in Revit 2025'
            if bad:
                out.append('{0}:{1} {2}'.format(name, n.lineno, bad))
    return out


def _imports(tree):
    out = []
    for n in tree.body:
        if isinstance(n, ast.Import):
            out.extend((a.name, n.lineno) for a in n.names)
        elif isinstance(n, ast.ImportFrom):
            out.append((n.module, n.lineno))
    return out


def rule_assemblies_first(t):
    out = []
    listed = ast.literal_eval(re.search(
        r'ASSEMBLIES = (\(.*?\n\))', t.text['lgs_clr.py'], re.S).group(1))
    for name in SHIPPED:
        ready = name == 'lgs_clr.py'
        for module, line in _imports(t.tree[name]):
            if module == 'lgs_clr':
                ready = True
            net = module == 'System' or module.startswith(('System.',
                                                           'Autodesk'))
            if net and not ready:
                out.append('{0}:{1} {2} before lgs_clr'.format(name, line,
                                                               module))
            if module.startswith('System'):
                if module not in PROVIDES:
                    out.append('{0}: no assembly known for {1}'.format(
                        name, module))
                elif not set(PROVIDES[module]) & set(listed):
                    out.append('{0}: nothing references {1}'.format(name,
                                                                    module))
    if 'Autodesk' in t.text['lgs_core.py'] or \
            re.search(r'^(from|import) System', t.text['lgs_core.py'], re.M):
        out.append('lgs_core.py reaches for .NET')
    return out


def rule_enums_late(t):
    """Revit's enum members change between releases, so none is touched while
    a module loads."""
    out = []
    for name in SHIPPED:
        for n in t.tree[name].body:
            if isinstance(n, (ast.FunctionDef, ast.ClassDef)):
                continue
            for a in ast.walk(n):
                if isinstance(a, ast.Attribute) and a.attr.startswith(
                        'BuiltIn'):
                    out.append('{0}:{1}'.format(name, a.lineno))
    return out


def rule_defined_once(t):
    out = []
    for name in SHIPPED:
        for scope in [t.tree[name]] + [n for n in ast.walk(t.tree[name])
                                       if isinstance(n, ast.ClassDef)]:
            seen = set()
            for n in scope.body:
                if isinstance(n, (ast.FunctionDef, ast.ClassDef)):
                    if n.name in seen:
                        out.append('{0}: {1}'.format(name, n.name))
                    seen.add(n.name)
    return out


def rule_self_exists(t):
    """Every self.x that is read is set somewhere or is a method."""
    out = []
    for name in SHIPPED:
        for c in [n for n in t.tree[name].body
                  if isinstance(n, ast.ClassDef)]:
            have = set(n.name for n in c.body
                       if isinstance(n, ast.FunctionDef))
            have |= set(x.id for n in c.body if isinstance(n, ast.Assign)
                        for x in n.targets if isinstance(x, ast.Name))
            read = set()
            for n in ast.walk(c):
                if isinstance(n, ast.Attribute) and \
                        isinstance(n.value, ast.Name) and n.value.id == 'self':
                    (have if isinstance(n.ctx, ast.Store) else read).add(
                        n.attr)
            if c.name == 'LegendScalerWindow':
                have |= set(re.findall(r'x:Name="(\w+)"',
                                       t.text['LegendScaler.xaml']))
            out.extend('{0}: {1}.{2}'.format(name, c.name, a)
                       for a in read - have)
    return out


def rule_no_attributes_on_net_objects(t):
    """IronPython refuses new attributes on a .NET object."""
    out = []
    for name in ('lgs_ui.py', 'lgs_window.py'):
        for m in re.finditer(r'\b(?:window|w|chip|path|shape|image)'
                             r'\.([a-z_]\w*) = ', t.text[name]):
            out.append('{0}: .{1}'.format(name, m.group(1)))
    return out


def rule_palettes(t):
    space = {}
    exec(re.search(r"FOLLOW, DARK.*?^PALETTES = \{.*?^\}",
                   t.text['lgs_core.py'], re.S | re.M).group(0), space)
    dark, light = space['PALETTES']['dark'], space['PALETTES']['light']
    out = ['{0} is in one palette only'.format(k)
           for k in set(dark) ^ set(light)]
    if t.brushes() != dark:
        out.append('Theme.xaml does not start out as the dark palette')
    return out


def rule_version(t):
    version = re.search(r'__version__ = "([\d.]+)"',
                        t.text['lgs_version.py']).group(1)
    out = []
    if '## {0}'.format(version) not in t.text['CHANGELOG.md']:
        out.append('CHANGELOG.md has no {0}'.format(version))
    if version in t.text['LegendScaler.xaml']:
        out.append('the version is typed into the layout')
    if "self.VersionText.Text = u'v{0}'.format(__version__)" not in \
            t.text['lgs_window.py']:
        out.append('the window does not show the version')
    return out


def rule_loader(t):
    s = t.text['script.py']
    out = []
    if '__persistentengine__ = True' not in s:
        out.append('no persistent engine: the window dies with the command')
    if 'legend_scaler_last_error.txt' not in s:
        out.append('a failed start is not written down')
    if 'title: Legend Scaler' not in t.text['bundle.yaml']:
        out.append('the ribbon name has changed')
    return out


def rule_header(t):
    """Theme chip, version, shrink, full screen, close - in that order, with
    a shrink button that turns into the green up arrow."""
    layout = t.text['LegendScaler.xaml']
    order = ['ThemeBtn', 'VersionText', 'ShrinkBtn', 'FullBtn', 'CloseBtn']
    at = [layout.find('x:Name="{0}"'.format(n)) for n in order]
    out = [] if -1 not in at and at == sorted(at) else ['the header order']
    swap = False
    for style in t.xml('Theme.xaml').getElementsByTagName('Style'):
        if style.getAttribute('x:Key') != 'ShrinkBtnLook':
            continue
        for trigger in style.getElementsByTagName('Trigger'):
            if trigger.getAttribute('Property') == 'Tag' and \
                    trigger.getAttribute('Value') == 'shrunk':
                swap = 'Up' in [s.getAttribute('TargetName') for s in
                                trigger.getElementsByTagName('Setter')
                                if s.getAttribute('Value') == 'Visible']
        up = [p for p in style.getElementsByTagName('Path')
              if p.getAttribute('x:Name') == 'Up']
        if not up or 'Green' not in up[0].getAttribute('Stroke'):
            out.append('the up arrow is not green')
    if not swap:
        out.append('nothing shows the up arrow')
    if 'self.shrink.Click += guard(log, self._on_shrink)' not in \
            t.text['lgs_ui.py']:
        out.append('the shrink button is not wired')
    return out


def rule_drawer(t):
    s = t.text['lgs_ui.py']
    out = []
    if 'w.BeginAnimation(prop, None)' not in s:
        out.append('animations are not released before a slide')
    if 'w.MinHeight = 0.0' not in s or \
            'w.SizeToContent = SizeToContent.Manual' not in s:
        out.append('MinHeight or SizeToContent would hold it half shut')
    if 'c.root.Height = c.root.ActualHeight' not in s:
        out.append('the body is not pinned')
    if 'c.grips.Visibility = Visibility.Collapsed' not in s:
        out.append('the grips are left over the bar')
    return out


def rule_escape_never_closes(t):
    keys = re.search(r'def _on_key\(.*?\n    def ', t.text['lgs_ui.py'],
                     re.S).group(0)
    return ['a key closes the window'] if 'Close()' in keys else []


def rule_raise_is_read(t):
    return [n for n in SHIPPED
            if re.search(r'^\s*[\w.]*\.Raise\(\)\s*$', t.text[n], re.M)]


def rule_handlers_guarded(t):
    """An exception leaving a handler goes into Revit's message loop."""
    out = []
    for name in ('lgs_ui.py', 'lgs_window.py'):
        for m in re.finditer(r'\.([A-Z]\w+) \+= (.*)', t.text[name]):
            if m.group(1) not in ('Left', 'Top', 'Tick') and \
                    'guard(' not in m.group(2):
                out.append('{0}: {1}'.format(name, m.group(1)))
    return out


def rule_writes_in_order(t):
    """The scale and its layout are one undo step, checked at commit."""
    s = t.text['lgs_revit.py']
    out = []
    if 'DB.TransactionGroup(' not in s or \
            s.count('whole.Assimilate()') != 2:
        out.append('more than one undo step')
    if 'SetFailuresPreprocessor' not in s:
        out.append('Revit would stop to show its warnings')
    if 'self._check()' not in s:
        out.append('nothing is measured afterwards')
    return out


def rule_nothing_shared(t):
    """startup.py, hooks, lib and a panel's bundle.yaml belong to the whole
    extension; shipping one would overwrite somebody else's."""
    folder = t.folder
    out = []
    while folder and not folder.endswith('.extension'):
        up = os.path.dirname(folder)
        if up == folder:
            return []
        folder = up
    for name in ('startup.py', 'hooks', 'lib',
                 os.path.join('RevoBIM PY.tab', 'Project.panel',
                              'bundle.yaml')):
        if os.path.exists(os.path.join(folder, name)):
            out.append(name)
    return out


RULES = [(n[5:].replace('_', ' '), f) for n, f in sorted(globals().items())
         if n.startswith('rule_')]


def problems_in(folder):
    try:
        tool = Tool(folder)
    except Exception as problem:
        return ['cannot be read: {0}'.format(problem)]
    out = []
    for name, rule in RULES:
        try:
            out.extend('{0}: {1}'.format(name, p) for p in rule(tool))
        except Exception as problem:
            out.append('{0}: {1}'.format(name, problem))
    return out


# ==========================================================================
# break each rule on purpose: (rule, file, good, bad)
# ==========================================================================
BREAKAGES = (
    ('xaml parses', 'LegendScaler.xaml', '<!-- the view -->',
     '<!-- -- the view -->'),
    ('layout resources', 'LegendScaler.xaml',
     'Style="{DynamicResource RunBtnLook}"',
     'Style="{StaticResource RunBtnLook}"'),
    ('layout resources', 'Theme.xaml', '<Style x:Key="Quiet"',
     '<Style x:Key="Card"'),
    ('styles fit', 'LegendScaler.xaml',
     'x:Name="CustomBox" Grid.Column="1" Style="{DynamicResource ScaleBox}"',
     'x:Name="CustomBox" Grid.Column="1" Style="{DynamicResource Tick}"'),
    ('no handlers in layout', 'LegendScaler.xaml', 'x:Name="RunBtn"',
     'x:Name="RunBtn" Click="run"'),
    ('named parts exist', 'LegendScaler.xaml', 'x:Name="Contents"',
     'x:Name="Content"'),
    ('named parts exist', 'LegendScaler.xaml', 'x:Name="GripBL"',
     'x:Name="GripLB"'),
    ('old python', 'lgs_core.py', "return u'1:{0}'.format(int(scale))",
     "return f'1:{scale}'"),
    ('old python', 'lgs_revit.py', "getattr(element_id, 'IntegerValue')",
     'element_id.IntegerValue'),
    ('old python', 'lgs_core.py', 'MM = 304.8', 'MM = 304.8  # \u00b2'),
    ('assemblies first', 'lgs_ui.py',
     'import lgs_clr  # noqa: F401  (assemblies first)\n', ''),
    ('assemblies first', 'lgs_clr.py', "'PresentationCore', ", ''),
    ('enums late', 'lgs_revit.py', 'PAPER_TOL = 0.2 / core.MM',
     'LINES = DB.BuiltInCategory.OST_Lines\nPAPER_TOL = 0.2 / core.MM'),
    ('defined once', 'lgs_window.py', 'def _on_free(', 'def _on_debug('),
    ('self exists', 'lgs_window.py', 'self.runner = Runner(log)',
     'self.runer = Runner(log)'),
    ('self exists', 'lgs_revit.py', 'self._text_widths()\n',
     'self._text_width()\n'),
    ('no attributes on net objects', 'lgs_window.py',
     'chip.Content = core.scale_text(scale)', 'chip.scale = scale'),
    ('palettes', 'lgs_core.py', "'Paper': '#2D3441'", "'Page': '#2D3441'"),
    ('palettes', 'Theme.xaml', 'x:Key="Sel" Color="#3A7392"',
     'x:Key="Sel" Color="#2B5473"'),
    ('version', 'lgs_version.py', '__version__ = "', '__version__ = "9.'),
    ('loader', 'script.py', '__persistentengine__ = True',
     '__persistentengine__ = False'),
    ('header', 'LegendScaler.xaml', 'x:Name="ShrinkBtn"',
     'x:Name="ShrinkButton"'),
    ('header', 'Theme.xaml', '<Trigger Property="Tag" Value="shrunk">',
     '<Trigger Property="Tag" Value="parked">'),
    ('header', 'lgs_ui.py',
     'self.shrink.Click += guard(log, self._on_shrink)', 'pass'),
    ('handlers guarded', 'lgs_window.py',
     'self.RunBtn.Click += ui.guard(self.log, self._on_run)',
     'self.RunBtn.Click += self._on_run'),
    ('drawer', 'lgs_ui.py', 'w.BeginAnimation(prop, None)', 'pass'),
    ('drawer', 'lgs_ui.py', 'w.MinHeight = 0.0', 'pass'),
    ('escape never closes', 'lgs_ui.py',
     '                self.drawer.reopen()\n            args.Handled = True',
     '                self.window.Close()\n            args.Handled = True'),
    ('raise is read', 'lgs_runner.py', 'answer = self.event.Raise()',
     'self.event.Raise()'),
    ('writes in order', 'lgs_revit.py',
     '            self._hold_viewports(ports)\n            whole.Assimilate()',
     '            self._hold_viewports(ports)\n            whole.Commit()'),
    ('writes in order', 'lgs_revit.py', '            self._check()\n', ''),
)


def selftest():
    missed = 0
    for wanted, name, good, bad in BREAKAGES:
        folder = os.path.join(tempfile.mkdtemp(), 'tool')
        shutil.copytree(HERE, folder,
                        ignore=shutil.ignore_patterns('__pycache__'))
        path = os.path.join(folder, name)
        with open(path, encoding='utf-8') as handle:
            text = handle.read()
        if text.count(good) != 1:
            print('STALE  {0}: {1!r} found {2} times'.format(
                wanted, good[:50], text.count(good)))
            missed += 1
        else:
            with open(path, 'w', encoding='utf-8') as handle:
                handle.write(text.replace(good, bad))
            caught = [p for p in problems_in(folder)
                      if p.startswith(wanted) or p.startswith('cannot')]
            if not caught:
                print('MISSED {0}: {1!r}'.format(wanted, good[:50]))
                missed += 1
        shutil.rmtree(os.path.dirname(folder))
    # a shared file in the delivery
    root = tempfile.mkdtemp()
    ext = os.path.join(root, 'X.extension')
    folder = os.path.join(ext, 'a', 'tool')
    shutil.copytree(HERE, folder,
                    ignore=shutil.ignore_patterns('__pycache__'))
    open(os.path.join(ext, 'startup.py'), 'w').close()
    if not [p for p in problems_in(folder) if p.startswith('nothing shared')]:
        print('MISSED nothing shared')
        missed += 1
    shutil.rmtree(root)
    total = len(BREAKAGES) + 1
    print('{0} rules, {1} breakages, {2} caught'.format(
        len(RULES), total, total - missed))
    return 1 if missed else 0


def main():
    found = problems_in(HERE)
    for line in found:
        print('FAIL  ' + line)
    print('{0} rules, {1} problems'.format(len(RULES), len(found)))
    return 1 if found else 0


if __name__ == '__main__':
    sys.exit(selftest() if '--selftest' in sys.argv else main())
