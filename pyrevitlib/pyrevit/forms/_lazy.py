"""Modules ``pyrevit.forms`` exports but imports only on first use.

Importing either one costs about 200 ms under IronPython 2.7. That engine has
no module-level ``__getattr__``, hence the stand-in objects.
"""

import importlib


class LazyModule(object):
    """Stand-in that imports the named module on first attribute access.

    It is not the module itself: ``isinstance(x, ModuleType)`` is false and
    attributes set on it do not reach the module.
    """

    def __init__(self, name):
        self.__name__ = name

    def __getattr__(self, attr):
        if "__name__" not in self.__dict__:
            raise AttributeError(attr)
        return getattr(importlib.import_module(self.__name__), attr)

    def __dir__(self):
        return dir(importlib.import_module(self.__name__))


colors = LazyModule("pyrevit.coreutils.colors")
webbrowser = LazyModule("webbrowser")
