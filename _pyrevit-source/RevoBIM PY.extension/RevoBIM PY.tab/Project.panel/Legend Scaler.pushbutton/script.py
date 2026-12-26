# -*- coding: utf-8 -*-
"""Change the scale of a legend or drafting view and keep its layout: every
text note, symbol and family stays where it was on paper."""

__title__ = "Legend Scaler"
__author__ = "RevoBIM"
__persistentengine__ = True

import os
import sys
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)


def _report(stage, text):
    """A failure to open says which step failed, on screen and on file."""
    from Autodesk.Revit.UI import TaskDialog
    body = u'Legend Scaler could not open.\n\nStage: {0}\n\n{1}'.format(
        stage, text)
    try:
        folder = os.path.join(os.environ.get('APPDATA', HERE), 'RevoBIM')
        if not os.path.isdir(folder):
            os.makedirs(folder)
        path = os.path.join(folder, 'legend_scaler_last_error.txt')
        with open(path, 'wb') as handle:
            handle.write(body.encode('utf-8'))
    except Exception:
        pass
    TaskDialog.Show('RevoBIM Legend Scaler', body)


def _start():
    stage = 'clearing the last run'
    try:
        # the engine is kept alive, so an updated file would not be read
        for name in [n for n in sys.modules if n.startswith('lgs_')]:
            del sys.modules[name]
        stage = 'loading the assemblies'
        import lgs_clr  # noqa: F401
        stage = 'loading the modules'
        import lgs_window
        stage = 'opening the window'
        lgs_window.launch(__revit__)  # noqa: F821
    except Exception:
        _report(stage, traceback.format_exc())


_start()
