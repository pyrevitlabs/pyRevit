"""Revit application wrapper."""

import types
import sys

from pyrevit import HOST_APP, DOCS
from pyrevit import PyRevitException
from pyrevit import framework
from pyrevit.coreutils.logger import get_logger
from pyrevit import DB, UI
from pyrevit._perf import mark as _perfmark

_perfmark("pyrevit.revit:entry")

# pylint: disable=W0401
from pyrevit.revit.db import *

_perfmark("pyrevit.revit:after `from pyrevit.revit.db import *`")
from pyrevit.revit.db import query
from pyrevit.revit.db import select
from pyrevit.revit.db import create
from pyrevit.revit.db import update
from pyrevit.revit.db import ensure
from pyrevit.revit.db import delete
from pyrevit.revit.db import count

_perfmark("pyrevit.revit:after db.query/select/create/update/ensure/delete/count")
from pyrevit.revit.db.transaction import *

_perfmark("pyrevit.revit:after db.transaction *")
from pyrevit.revit.db import failure

_perfmark("pyrevit.revit:after db.failure")
from pyrevit.revit.db.pickling import *

_perfmark("pyrevit.revit:after db.pickling *")
from pyrevit.revit.journals import *

_perfmark("pyrevit.revit:after journals *")
from pyrevit.revit.selection import *

_perfmark("pyrevit.revit:after selection *")
from pyrevit.revit import ui

_perfmark("pyrevit.revit:after ui")
from pyrevit.revit import tabs

_perfmark("pyrevit.revit:after tabs")
from pyrevit.revit import events

_perfmark("pyrevit.revit:after events")
from pyrevit.revit import report

_perfmark("pyrevit.revit:after report")
from pyrevit.revit import files

_perfmark("pyrevit.revit:after files")
from pyrevit.revit import serverutils

_perfmark("pyrevit.revit:after serverutils")
from pyrevit.revit import geom

_perfmark("pyrevit.revit:after geom")
from pyrevit.revit import units

_perfmark("pyrevit.revit:after units")
from pyrevit.revit import valuecodec

_perfmark("pyrevit.revit:after valuecodec")
from pyrevit.revit import features

_perfmark("pyrevit.revit:after features")
from pyrevit.revit import bim360
from pyrevit.revit import dc3dserver

if HOST_APP.is_newer_than(2021):
    from pyrevit.revit import tmpgfx
_perfmark("pyrevit.revit:after bim360/dc3dserver/tmpgfx (exit)")
from pyrevit.revit import avf

_perfmark("pyrevit.revit:after avf (exit)")


# pylint: disable=W0703,C0302,C0103
mlogger = get_logger(__name__)


def get_imported_symbol(symbol_name):
    """Geth an imported symbol by its name.

    Args:
        symbol_name (str): symbol name

    Returns:
        (Any): imported symbol, if found, None otherwise.
    """
    return globals().get(symbol_name, None)


class RevitWrapper(types.ModuleType):
    """Revit application wrapper."""

    def __init__(self):
        pass

    def __getattribute__(self, attr_name):
        attr = get_imported_symbol(attr_name)
        return attr or object.__getattribute__(self, attr_name)

    def __getattr__(self, attr_name):
        attr = get_imported_symbol(attr_name)
        if not attr:
            raise AttributeError(
                "'module' object has no attribute '{}'".format(attr_name)
            )
        return attr

    @property
    def uidoc(self):
        """Active UI Document."""
        return HOST_APP.uidoc

    @property
    def doc(self):
        """Active document."""
        return DOCS.doc

    @property
    def docs(self):
        """Active documents."""
        return DOCS.docs

    @property
    def active_view(self):
        """Active view."""
        return HOST_APP.active_view

    @active_view.setter
    def active_view(self, value):
        HOST_APP.active_view = value

    @property
    def active_ui_view(self):
        """Active UI view."""
        if isinstance(self.active_view, DB.View):
            for uiview in self.uidoc.GetOpenUIViews():
                if uiview.ViewId == self.active_view.Id:
                    return uiview

    @property
    def servers(self):
        """Available revit server names."""
        return HOST_APP.available_servers

    @staticmethod
    def open_doc(doc_path):
        """Open document at given path.

        Args:
            doc_path (str): document file path

        Returns:
            (DB.Document): opened document
        """
        return HOST_APP.app.OpenDocumentFile(doc_path)

    @staticmethod
    def close_doc(doc):
        """Close given document.

        Args:
            doc (DB.Document): document
        """
        return doc.Close()

    @staticmethod
    def post_command(command_id):
        """Request Revit to run a command.

        Args:
            command_id (str): command identifier e.g. ID_REVIT_SAVE_AS_TEMPLATE

        Raises:
            AgentGuardError: during any agent run, through
                ``HOST_APP.post_command``.
        """
        HOST_APP.post_command(command_id)


class ErrorSwallower:
    """Suppresses warnings during script execution.

    Examples:
        ```python
        with ErrorSwallower() as swallower:
            for fam in families:
                revit.doc.EditFamily(fam)
                if swallower.get_swallowed():
                    logger.warn("Warnings swallowed")
        ```
    """

    def __init__(self, log_errors=True):
        self._fswallower = failure.FailureSwallower()
        self._logerror = log_errors
        self._subscription = None

    def on_failure_processing(self, _, event_args):
        """Failure processing event handler."""
        try:
            failure_accesssor = event_args.GetFailuresAccessor()
            mlogger.debug("request for failure processing...")
            result = event_args.GetProcessingResult()
            mlogger.debug("current failure processing result: %s", result)
            result = self._fswallower.preprocess_failures(failure_accesssor)
            mlogger.debug("setting failure processing results to: %s", result)
            event_args.SetProcessingResult(result)
        except Exception as fpex:
            mlogger.error("Error occurred while processing failures. | %s", fpex)

    def get_swallowed_errors(self):
        """Return swallowed errors."""
        return self._fswallower.get_swallowed_failures()

    def reset(self):
        """Reset swallowed errors."""
        self._fswallower.reset()

    def __enter__(self):
        """Start listening to failure processing events.

        Note:
            Attached through the event's ``EventInfo``, as ``revit.events``
            does, not ``FailuresProcessing +=``: ``HOST_APP.app`` returns a new
            ``Application`` wrapper on every access, and on CPython ``-=``
            only finds a handler added through the same wrapper.
        """
        source = HOST_APP.app
        clr_event = source.GetType().GetEvent("FailuresProcessing")
        handler = events.create_handler(
            self.on_failure_processing, DB.Events.FailuresProcessingEventArgs
        )
        clr_event.AddEventHandler(source, handler)
        self._subscription = (source, clr_event, handler)
        return self

    def __exit__(self, exception, exception_value, traceback):
        """Stop listening to failure processing events."""
        if self._subscription is not None:
            source, clr_event, handler = self._subscription
            self._subscription = None
            clr_event.RemoveEventHandler(source, handler)
        if exception and self._logerror:
            mlogger.error(
                "Error in ErrorSwallower Context. | %s:%s", exception, exception_value
            )


sys.modules[__name__] = RevitWrapper()
