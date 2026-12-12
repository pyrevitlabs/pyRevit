"""User-visible sites show get_exception_message, not str(ex) (regression for #4182).

On CPython (pythonnet) ``str()`` of a .NET exception includes the whole stack
trace. A broad ``except Exception as X`` handler that formats ``X`` into an
alert, the output window, a raised error or a status field must go through
``pyrevit.coreutils.get_exception_message``. The static check covers exactly
the files converted for #4182. Log sinks are skipped on purpose, and so is the
``raise ImportError`` in ``netrequests``, which runs while ``pyrevit`` is still
loading and cannot import ``pyrevit.coreutils`` yet.
"""

import ast
import re
from pathlib import Path
from types import SimpleNamespace
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

REPO = Path(__file__).resolve().parents[4]
TOOLS = REPO / "extensions/pyRevitTools.extension/pyRevit.tab"
DEV = REPO / "extensions/pyRevitDevTools.extension/pyRevitDev.tab"
CORE = REPO / "extensions/pyRevitCore.extension/pyRevit.tab/pyRevit.panel"
LIB = REPO / "pyrevitlib/pyrevit"
COREUTILS = LIB / "coreutils/__init__.py"

CONVERTED_FILES = (
    CORE / "Extensions.smartbutton/script.py",
    CORE / "Python Shell.pushbutton/script.py",
    TOOLS / "Drawing Set.panel/Keynotes.pushbutton/script.py",
    TOOLS / "Drawing Set.panel/Print Sheets.pushbutton/script.py",
    TOOLS
    / "Drawing Set.panel/Sheets.pulldown/Rename Selected Sheets.pushbutton/script.py",
    TOOLS
    / "Drawing Set.panel/views.stack/Legends.pulldown"
    / "Copy Legends to Other Documents.pushbutton/script.py",
    TOOLS
    / "Drawing Set.panel/views.stack/Schedules.pulldown"
    / "Create Schedule from CSV.pushbutton/script.py",
    TOOLS
    / "Drawing Set.panel/Documentation.pulldown"
    / "Automatic Dimensions.pushbutton/script.py",
    TOOLS / "Modify.panel/edit1.stack/Overkill.pushbutton/script.py",
    TOOLS
    / "Modify.panel/edit3.stack/Edit.pulldown/Place Origin Marker.pushbutton/script.py",
    TOOLS
    / "Project.panel/Wipe.pulldown/Wipe All Project Parameters.pushbutton/script.py",
    TOOLS / "Project.panel/Wipe.pulldown/Wipe Data Schema.pushbutton/script.py",
    TOOLS
    / "Project.panel/ptools.stack/Family.pulldown"
    / "Convert Family To Face Host Based.pushbutton/script.py",
    TOOLS
    / "Project.panel/ptools.stack/Family.pulldown"
    / "Wipe Family Parameters.pushbutton/script.py",
    TOOLS
    / "Analysis.panel/Tools.stack/Inspect.pulldown"
    / "Diagnose Invisibility.pushbutton/script.py",
    TOOLS / "Selection.panel/lib/selectionmemory.py",
    REPO
    / "extensions/pyRevitTags.extension/pyRevit.tab/Packages & Tags.panel"
    / "Manage Tags.pushbutton/script.py",
    DEV
    / "Debug.panel/Unit Tests.pulldown/Test Project Parameters.pushbutton/script.py",
    DEV / "Debug.panel/Unit Tests.pulldown/Run All Tests.pushbutton/script.py",
    DEV / "Developer Examples.panel/ExportIFC.pushbutton/script.py",
    DEV / "Developer Examples.panel/Modeless.pushbutton/script.py",
    DEV / "Developer Tools.panel/Migrate Bundle.pushbutton/script.py",
    DEV / "Debug.panel/Engine Tests.pulldown/Test CPython Engine.pushbutton/script.py",
    DEV / "Debug.panel/Engine Tests.pulldown/Test CPython Events.pushbutton/script.py",
    DEV / "Debug.panel/Engine Tests.pulldown/lib/revithandle.py",
    DEV / "Debug.panel/WebView2 Check.pushbutton/script.py",
    DEV / "Debug.panel/Agent Tests.pulldown/lib/agent_harness.py",
    LIB / "revit/avf.py",
    LIB / "revit/db/update.py",
    LIB / "revit/db/query.py",
    LIB / "netrequests.py",
    LIB / "extensions/components.py",
    LIB / "extensions/extpackages.py",
    LIB / "userconfig.py",
    LIB / "output/bridge.py",
)

BROAD_HANDLER_TYPES = ("Exception", "BaseException")
LOG_METHODS = ("debug", "info", "warning", "warn", "error", "exception", "critical")
STRINGIFIERS = ("str", "unicode", "repr", "safe_strtype")
SINK_CALLS = (
    "print",
    "print_md",
    "print_html",
    "print_code",
    "alert",
    "alert_ifnot",
    "Show",
)


def _callee_name(call):
    func = call.func
    if isinstance(func, ast.Name):
        return func.id
    if isinstance(func, ast.Attribute):
        return func.attr
    return None


def _is_modulo_operand(node, parents):
    parent = parents.get(node)
    if isinstance(parent, ast.Tuple):
        node, parent = parent, parents.get(parent)
    return isinstance(parent, ast.BinOp) and isinstance(parent.op, (ast.Mod, ast.Add))


def _is_allowed_sink(node):
    if not isinstance(node, ast.Call):
        return False
    if isinstance(node.func, ast.Attribute):
        return node.func.attr in LOG_METHODS
    return isinstance(node.func, ast.Name) and node.func.id == "ImportError"


def _inside_allowed_sink(node, parents):
    while node in parents:
        node = parents[node]
        if _is_allowed_sink(node):
            return True
    return False


def _unconverted_uses(path):
    tree = ast.parse(path.read_bytes().decode("utf-8-sig"))
    parents = {}
    for node in ast.walk(tree):
        for child in ast.iter_child_nodes(node):
            parents[child] = node
    found = []
    for handler in ast.walk(tree):
        if not isinstance(handler, ast.ExceptHandler) or not handler.name:
            continue
        broad = handler.type is None or (
            isinstance(handler.type, ast.Name)
            and handler.type.id in BROAD_HANDLER_TYPES
        )
        if not broad:
            continue
        for statement in handler.body:
            for node in ast.walk(statement):
                if not (isinstance(node, ast.Name) and node.id == handler.name):
                    continue
                if _inside_allowed_sink(node, parents):
                    continue
                parent = parents[node]
                if isinstance(parent, ast.keyword):
                    parent = parents[parent]
                if isinstance(parent, ast.Call):
                    name = _callee_name(parent)
                    unsafe = name in STRINGIFIERS or name == "format"
                    unsafe = unsafe or name in SINK_CALLS
                else:
                    unsafe = _is_modulo_operand(node, parents) or (
                        isinstance(parent, ast.Attribute) and parent.attr == "message"
                    )
                if unsafe:
                    found.append((node.lineno, handler.name))
    return found


@pytest.mark.regression
class ConvertedSitesStaticTests(unittest.TestCase):
    """No converted file formats a broad handler's exception directly."""

    def test_converted_files_exist(self):
        for path in CONVERTED_FILES:
            self.assertTrue(path.is_file(), str(path))

    def test_no_broad_handler_formats_the_exception_directly(self):
        offenders = []
        for path in CONVERTED_FILES:
            for line, name in _unconverted_uses(path):
                offenders.append(
                    "{}:{} ({})".format(path.relative_to(REPO), line, name)
                )
        self.assertEqual(offenders, [])

    def test_every_converted_file_uses_the_helper(self):
        for path in CONVERTED_FILES:
            self.assertIn(
                "get_exception_message",
                path.read_bytes().decode("utf-8-sig"),
                str(path),
            )

    def test_checker_flags_the_old_patterns(self):
        sample = (
            "try:\n    pass\n"
            "except Exception as ex:\n"
            "    forms.alert('a {}'.format(ex))\n"
            "    forms.alert('b ' + str(ex))\n"
            "    print_md('c %s' % ex)\n"
            "    logger.error('ok %s', ex)\n"
            "    forms.alert(get_exception_message(ex))\n"
            "    forms.alert('d', sub_msg=str(ex))\n"
        )
        path = Path(__file__).with_name("_exception_sites_sample.tmp")
        try:
            path.write_text(sample, encoding="utf-8")
            lines = [line for line, _ in _unconverted_uses(path)]
        finally:
            path.unlink()
        self.assertEqual(lines, [4, 5, 6, 9])


class _DotNetType(object):
    def __init__(self, name):
        self.Name = name


class _DotNetException(Exception):
    Message = "Boom"
    InnerException = None

    def GetType(self):
        return _DotNetType("InvalidOperationException")

    def __str__(self):
        return "System.InvalidOperationException: Boom\n   at Foo.Bar()\n   at Baz()"


TRACE = "at Foo.Bar"


def _load_get_exception_message():
    helper_names = (
        "_is_dotnet_exception",
        "_dotnet_message",
        "_strip_stack_trace",
        "_inner_messages",
        "_with_inner_messages",
        "get_exception_message",
    )
    constants = (
        "_STACK_TRACE_LINE",
        "_STACK_TRACE_END",
        "_INNER_DEPTH_LIMIT",
        "_INNER_MESSAGES_SHOWN",
    )
    tree = ast.parse(COREUTILS.read_text(encoding="utf-8"))
    nodes = [
        n
        for n in tree.body
        if (isinstance(n, ast.FunctionDef) and n.name in helper_names)
        or (
            isinstance(n, ast.Assign) and getattr(n.targets[0], "id", None) in constants
        )
    ]
    namespace = {"safe_strtype": str, "re": re}
    exec(
        compile(ast.Module(body=nodes, type_ignores=[]), str(COREUTILS), "exec"),
        namespace,
    )
    return namespace["get_exception_message"]


def _extract(path, function_name, namespace):
    tree = ast.parse(path.read_bytes().decode("utf-8-sig"))
    for node in ast.walk(tree):
        if isinstance(node, ast.FunctionDef) and node.name == function_name:
            node.decorator_list = []
            module = ast.Module(body=[node], type_ignores=[])
            exec(compile(module, str(path), "exec"), namespace)
            return namespace[function_name]
    raise AssertionError("{} not found in {}".format(function_name, path))


class _AlertRecorder(object):
    def __init__(self):
        self.calls = []

    def alert(self, *args, **kwargs):
        self.calls.append((args, kwargs))


class _OutputRecorder(object):
    def __init__(self):
        self.lines = []

    def print_md(self, text):
        self.lines.append(text)


@pytest.mark.regression
class ConvertedSitesBehaviourTests(unittest.TestCase):
    """Representative converted sites show the message, never the trace."""

    def setUp(self):
        self.get_exception_message = _load_get_exception_message()
        self.coreutils = SimpleNamespace(
            get_exception_message=self.get_exception_message
        )

    def test_library_formula_error_has_no_trace(self):
        raised = []

        class _PyRevitException(Exception):
            pass

        class _FamilyManager(object):
            CurrentType = object()

            def SetFormula(self, parameter, formula):
                raise _DotNetException()

        namespace = {
            "PyRevitException": _PyRevitException,
            "get_exception_message": self.get_exception_message,
        }
        set_formula = _extract(LIB / "revit/db/update.py", "set_formula", namespace)
        parameter = SimpleNamespace(Definition=SimpleNamespace(Name="Width"))
        try:
            set_formula(_FamilyManager(), parameter, "a + b")
        except _PyRevitException as error:
            raised.append(str(error))
        self.assertEqual(len(raised), 1)
        self.assertIn("Boom", raised[0])
        self.assertNotIn(TRACE, raised[0])

    def test_extension_alert_has_no_trace(self):
        forms = _AlertRecorder()

        class _Doc(object):
            def Delete(self, element_id):
                raise _DotNetException()

        namespace = {"forms": forms, "coreutils": self.coreutils}
        safe_delete = _extract(
            TOOLS
            / "Drawing Set.panel/views.stack/Schedules.pulldown"
            / "Create Schedule from CSV.pushbutton/script.py",
            "safe_delete_keysched",
            namespace,
        )
        self.assertFalse(safe_delete(_Doc(), SimpleNamespace(Id=1)))
        ((args, kwargs),) = forms.calls
        self.assertEqual(kwargs["expanded"], "Boom")

    def test_output_window_line_has_no_trace(self):
        output = _OutputRecorder()

        def _fail():
            raise _DotNetException()

        namespace = {
            "output": output,
            "get_project_parameters": _fail,
            "get_exception_message": self.get_exception_message,
            "traceback": SimpleNamespace(print_exc=lambda: None),
        }
        run = _extract(
            DEV
            / "Debug.panel/Unit Tests.pulldown"
            / "Test Project Parameters.pushbutton/script.py",
            "test_debug_imports",
            namespace,
        )
        self.assertFalse(run())
        error_lines = [line for line in output.lines if "[ERROR]" in line]
        self.assertEqual(error_lines, ["   [ERROR] Error: Boom"])

    def test_selection_memory_report_has_no_trace(self):
        reports = []

        class _Pickle(object):
            @staticmethod
            def load(handle):
                raise _DotNetException()

        data_file = Path(__file__)
        namespace = {
            "op": SimpleNamespace(exists=lambda path: True),
            "pickle": _Pickle,
            "get_exception_message": self.get_exception_message,
        }
        load = _extract(
            TOOLS / "Selection.panel/lib/selectionmemory.py", "_load", namespace
        )
        self.assertIsNone(load(str(data_file), reports.append))
        self.assertEqual(len(reports), 1)
        self.assertTrue(reports[0].endswith("could not be read. | Boom"))

    def test_keynotes_setup_error_has_no_trace(self):
        class _SetupError(Exception):
            pass

        class _Adc(object):
            ADC_NAME = "ADC"

            @staticmethod
            def get_local_path(path):
                raise _DotNetException()

        namespace = {
            "KeynoteSetupError": _SetupError,
            "adc": _Adc,
            "coreutils": self.coreutils,
        }
        resolve = _extract(
            TOOLS / "Drawing Set.panel/Keynotes.pushbutton/script.py",
            "_resolve_adc_keynote",
            namespace,
        )
        with self.assertRaises(_SetupError) as caught:
            resolve(object(), "kfile")
        self.assertEqual(str(caught.exception), "ADC communication failed.\nBoom")


if __name__ == "__main__":
    unittest.main()
