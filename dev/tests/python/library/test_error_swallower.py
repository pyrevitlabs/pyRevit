"""Check revit.ErrorSwallower unhooks its failure handler on CPython (regression for #4395)."""

import ast
from pathlib import Path
import types
import unittest
from unittest import mock


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/revit/__init__.py"


class _NativeEvent:
    """Revit's FailuresProcessing event, shared by every Application wrapper."""

    def __init__(self):
        self.handlers = []


class _EventBinding:
    """``wrapper.FailuresProcessing`` as pythonnet exposes it on CPython.

    pythonnet files each handler under the wrapper it was added through, and
    ``-=`` through any other wrapper raises ``ValueError: unknown event handler``.
    """

    def __init__(self, native):
        self._native = native
        self._added = []

    def __iadd__(self, handler):
        self._native.handlers.append(handler)
        self._added.append(handler)
        return self

    def __isub__(self, handler):
        if handler not in self._added:
            raise ValueError("unknown event handler")
        self._added.remove(handler)
        self._native.handlers.remove(handler)
        return self


class _EventInfo:
    """A CLR ``EventInfo``: add and remove act on the native event."""

    def __init__(self, native):
        self._native = native

    def AddEventHandler(self, source, handler):
        self._native.handlers.append(handler)

    def RemoveEventHandler(self, source, handler):
        self._native.handlers.remove(handler)


class _Application:
    """One managed wrapper of Revit's application."""

    def __init__(self, native):
        self._native = native
        self._binding = _EventBinding(native)

    @property
    def FailuresProcessing(self):
        return self._binding

    @FailuresProcessing.setter
    def FailuresProcessing(self, value):
        self._binding = value

    def GetType(self):
        native = self._native
        return types.SimpleNamespace(
            GetEvent=lambda name: (
                _EventInfo(native) if name == "FailuresProcessing" else None
            )
        )


class _Host:
    """``HOST_APP`` on CPython: ``app`` returns a new wrapper on every access."""

    def __init__(self, native):
        self._native = native

    @property
    def app(self):
        return _Application(self._native)


class _StableHost:
    """``HOST_APP`` on IronPython: ``app`` keeps returning one wrapper."""

    def __init__(self, native):
        self.app = _Application(native)


class _Delegate:
    """Stands in for ``EventHandler[FailuresProcessingEventArgs]``."""

    def __init__(self, function):
        self.function = function

    def __call__(self, sender, event_args):
        return self.function(sender, event_args)


class _FailureSwallower:
    def __init__(self):
        self.processed = []

    def preprocess_failures(self, failure_accessor):
        self.processed.append(failure_accessor)
        return "Continue"

    def get_swallowed_failures(self):
        return []

    def reset(self):
        pass


class _FailureEventArgs:
    def __init__(self):
        self.accessor = object()
        self.result = None

    def GetFailuresAccessor(self):
        return self.accessor

    def GetProcessingResult(self):
        return None

    def SetProcessingResult(self, result):
        self.result = result


def _load_error_swallower(host, logger):
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    classes = [
        node
        for node in tree.body
        if isinstance(node, ast.ClassDef) and node.name == "ErrorSwallower"
    ]
    namespace = {
        "HOST_APP": host,
        "DB": types.SimpleNamespace(
            Events=types.SimpleNamespace(FailuresProcessingEventArgs=object)
        ),
        "events": types.SimpleNamespace(
            create_handler=lambda function, args_type: _Delegate(function)
        ),
        "failure": types.SimpleNamespace(FailureSwallower=_FailureSwallower),
        "mlogger": logger,
    }
    exec(
        compile(ast.Module(body=classes, type_ignores=[]), str(SCRIPT), "exec"),
        namespace,
    )
    return namespace["ErrorSwallower"]


class ErrorSwallowerTests(unittest.TestCase):
    """The failure handler is attached inside the block and removed on exit."""

    def setUp(self):
        """Load ErrorSwallower against a host that wraps the app anew each time."""
        self.native = _NativeEvent()
        self.logger = mock.Mock()
        self.ErrorSwallower = _load_error_swallower(_Host(self.native), self.logger)

    def test_exit_removes_the_handler_without_raising(self):
        """Leaving the block detaches the handler entering it attached."""
        with self.ErrorSwallower():
            self.assertEqual(1, len(self.native.handlers))
        self.assertEqual([], self.native.handlers)

    def test_handler_processes_failures_inside_the_block(self):
        """The attached handler still hands failures to the swallower."""
        with self.ErrorSwallower() as swallower:
            event_args = _FailureEventArgs()
            self.native.handlers[0](object(), event_args)
        self.assertEqual([event_args.accessor], swallower._fswallower.processed)
        self.assertEqual("Continue", event_args.result)

    def test_one_swallower_can_be_entered_again(self):
        """A reused swallower attaches and removes its handler each time."""
        swallower = self.ErrorSwallower()
        for _ in range(2):
            with swallower:
                self.assertEqual(1, len(self.native.handlers))
        self.assertEqual([], self.native.handlers)

    def test_error_in_the_block_is_logged_and_the_handler_removed(self):
        """An error in the block is logged, re-raised, and the handler removed."""
        with self.assertRaises(RuntimeError):
            with self.ErrorSwallower():
                raise RuntimeError("edit failed")
        self.assertEqual([], self.native.handlers)
        self.logger.error.assert_called_once()

    def test_error_in_the_block_is_not_logged_when_disabled(self):
        """With log_errors=False the error is re-raised without a log entry."""
        with self.assertRaises(RuntimeError):
            with self.ErrorSwallower(log_errors=False):
                raise RuntimeError("edit failed")
        self.assertEqual([], self.native.handlers)
        self.logger.error.assert_not_called()

    def test_a_host_that_reuses_its_wrapper_keeps_working(self):
        """IronPython, which returns one Application wrapper, is unaffected."""
        ErrorSwallower = _load_error_swallower(_StableHost(self.native), self.logger)
        with ErrorSwallower():
            self.assertEqual(1, len(self.native.handlers))
        self.assertEqual([], self.native.handlers)


if __name__ == "__main__":
    unittest.main()
