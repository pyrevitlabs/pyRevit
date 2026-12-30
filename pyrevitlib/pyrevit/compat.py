"""python engine compatibility module.

Examples:
    ```python
    from pyrevit.compat import IRONPY2711
    from pyrevit.compat import safe_strtype
    ```
"""

import sys
import System

PY2 = sys.version_info[0] == 2
PY3 = sys.version_info[0] == 3
IRONPY = ".net" in sys.version.lower()
IRONPY2 = PY2 and IRONPY
IRONPY3 = PY3 and IRONPY
NETCORE = System.Environment.Version.Major >= 8  # Revit 2025 onwards
NETFRAMEWORK = not NETCORE  # Revit 2024 and earlier
NO_REVIT = -1
REVIT_NETCORE_VERSION = 2025


class _LazyModule(object):
    """Stand-in for a module, imported on first attribute access.

    Note:
        A failed import surfaces at first attribute access rather than at
        the point this placeholder is created.
    """

    def __init__(self, module_name):
        self.__dict__["_module_name"] = module_name
        self.__dict__["_module"] = None

    def __getattr__(self, attr):
        module = self.__dict__["_module"]
        if module is None:
            module = __import__(self.__dict__["_module_name"])
            self.__dict__["_module"] = module
        return getattr(module, attr)


# pylint: disable=import-error,unused-import
if PY3:
    __builtins__["unicode"] = str

if PY2:
    import _winreg as winreg
    import ConfigParser as configparser
    from collections import Iterable, Callable
    from urlparse import urlparse

    urllib2 = _LazyModule("urllib2")

elif PY3:
    import winreg as winreg
    import configparser as configparser
    from collections.abc import Iterable, Callable
    import urllib
    from urllib.parse import urlparse

if IRONPY:
    import pyrevit.netrequests as requests
else:
    import requests


def _get_revit_version():
    """Returns the current Revit version as an integer, or NO_REVIT.

    Note:
        pyRevit injects ``__revit__`` as a UIApplication, so the UIApplication
        branch is the one that fires under a pyRevit engine. The remaining
        branches tolerate third-party hosts that bind the name to an Application
        or ControlledApplication themselves, and an undefined name outside any
        host resolves to NO_REVIT instead of raising.
    """
    try:
        host_app = __revit__
    except NameError:
        return NO_REVIT

    if host_app is None:
        return NO_REVIT
    try:
        # UIApplication
        return int(host_app.Application.VersionNumber)
    except AttributeError:
        pass
    try:
        # Application, (ControlledApplication)
        return int(host_app.VersionNumber)
    except AttributeError:
        pass
    try:
        # ControlledApplication
        return int(host_app.ControlledApplication.VersionNumber)
    except AttributeError:
        return NO_REVIT


# pylint: disable=C0103
safe_strtype = str
if PY2:
    # https://gist.github.com/gornostal/1f123aaf838506038710
    safe_strtype = lambda x: unicode(x)  # pylint: disable=E0602,unnecessary-lambda


def get_elementid_value_func():
    """Returns the ElementId value extraction function based on the Revit version.

    Follows API changes in Revit 2024.

    Returns:
        function: A function returns the value of an ElementId.

    Examples:
        ```python
        get_elementid_value = get_elementid_value_func()
        sheet_revids = {get_elementid_value(x) for x in self.revit_sheet.GetAllRevisionIds()}
        add_sheet_revids = {get_elementid_value(x) for x in self.revit_sheet.GetAdditionalRevisionIds()}
        ```
    """
    attr = "Value" if _get_revit_version() > 2023 else "IntegerValue"

    def from_elementid(item):
        return getattr(item, attr)

    return from_elementid


def get_elementid_from_value_func():
    """Returns the ElementId constructor function based on the Revit version.

    Follows API changes in Revit 2024.

    Returns:
        function: A function that takes a numeric value and returns an ElementId.

    Example:
        ```python
        get_elementid_from_value = get_elementid_from_value_func()
        element_id = get_elementid_from_value(123456)
        ```
    """
    from pyrevit.api import DB

    cast_class = System.Int64 if _get_revit_version() > 2023 else int

    def from_value(value):
        return DB.ElementId(cast_class(value))

    return from_value


def clr_implementation(value):
    """Return the runtime-typed object behind an interface-typed CLR value.

    pythonnet 3 wraps a value returned through an interface-typed member (such
    as ``PrintSetup.CurrentPrintSetting``, an ``IPrintSetting``) as that
    interface: the concrete type's members are missing and ``isinstance``
    against the concrete type fails. IronPython always exposes the runtime
    type, so this returns ``value`` unchanged there.
    """
    return getattr(value, "__implementation__", value)


def urlopen(url):
    """Urlopen wrapper.

    Args:
        url (str): request url
    """
    if PY3:
        from urllib import request

        return request.urlopen(url)
    return urllib2.urlopen(url)


def import_request_module():
    """Import what make_request needs; IronPython threads can't share its first import."""
    if PY3:
        from urllib import request
    else:
        urllib2.Request


def make_request(url, headers, data, timeout=None):
    """Urlopen wrapper to create and send a request.

    Args:
        url (str): request url
        headers (dict[str, str]): headers
        data (bytes | str | None): request data, sent as POST unless None. On
            Python 3 a str is sent as UTF-8.
        timeout (float | None): socket timeout in seconds; None keeps the default.
    """
    timeout_kwargs = {} if timeout is None else {"timeout": timeout}
    if PY3:
        from urllib import request

        if isinstance(data, str):
            data = data.encode("utf-8")
        req = request.Request(url, data=data, headers=headers)
        request.urlopen(req, **timeout_kwargs).close()
        return

    req = urllib2.Request(url, data=data, headers=headers)
    urllib2.urlopen(req, **timeout_kwargs).close()
