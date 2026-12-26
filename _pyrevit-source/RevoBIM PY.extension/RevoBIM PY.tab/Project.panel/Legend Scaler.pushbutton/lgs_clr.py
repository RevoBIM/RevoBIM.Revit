# -*- coding: utf-8 -*-
"""Every assembly the tool needs, referenced one at a time so a name that does
not exist on a given Revit release is skipped instead of taking the rest with
it. Imported before anything from System or Autodesk."""

ASSEMBLIES = (
    'mscorlib', 'System', 'System.Core', 'System.Xml', 'System.Xaml',
    'System.Drawing', 'System.Windows.Forms', 'PresentationFramework',
    'PresentationCore', 'WindowsBase', 'System.Runtime', 'System.Collections',
    'System.ObjectModel', 'System.Drawing.Primitives',
    'System.Windows.Forms.Primitives', 'System.Diagnostics.Process',
)

MISSING = []

try:
    import clr
except ImportError:      # the bench, under plain Python
    clr = None

if clr is not None:
    for _name in ASSEMBLIES:
        try:
            clr.AddReference(_name)
        except Exception:
            MISSING.append(_name)
