# -*- coding: utf-8 -*-
"""Work for Revit from a window that stays open beside it.

A modeless window may not touch the model. Each job goes out through an
ExternalEvent and runs when Revit is ready, on the same thread the window
lives on - so a job hands its answer straight back, and nothing ever waits."""

import lgs_clr  # noqa: F401  (assemblies first)

from Autodesk.Revit.UI import (ExternalEvent, ExternalEventRequest,
                               IExternalEventHandler)

from lgs_version import __version__


class _Handler(IExternalEventHandler):

    def __init__(self, runner):
        self.runner = runner

    def Execute(self, uiapp):
        self.runner.work(uiapp)

    def GetName(self):
        return 'RevoBIM Legend Scaler {0}'.format(__version__)


class Job(object):
    def __init__(self, name, call, done, quiet):
        self.name = name
        self.call = call
        self.done = done
        self.quiet = quiet


class Runner(object):

    def __init__(self, log):
        self.log = log
        self.jobs = []
        self.handler = _Handler(self)
        self.event = ExternalEvent.Create(self.handler)

    def ask(self, name, call, done, quiet=False):
        """call(uiapp) runs in Revit; done(result, problem) comes after.
        False when Revit will not take the job. Only that job is dropped:
        Pending means an earlier one is still waiting and will bring this one
        with it."""
        if quiet and self.jobs:
            return False
        job = Job(name, call, done, quiet)
        self.jobs.append(job)
        answer = self.event.Raise()
        if answer in (ExternalEventRequest.Accepted,
                      ExternalEventRequest.Pending):
            return True
        self.log(u'Revit refused "{0}": {1}'.format(name, answer))
        self.jobs.remove(job)
        return False

    def work(self, uiapp):
        while self.jobs:
            job = self.jobs.pop(0)
            result = problem = None
            try:
                result = job.call(uiapp)
            except Exception as error:
                problem = error
                self.log.error(job.name, error)
            try:
                job.done(result, problem)
            except Exception as error:
                self.log.error(u'after {0}'.format(job.name), error)
            self.log.flush()
