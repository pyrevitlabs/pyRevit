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
import io
import ntpath
import re
import sys
import traceback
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
    CORE / "Extensions.smartbutton/extensions_ui.py",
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
    LIB / "coreutils/__init__.py",
    LIB / "coreutils/credentials.py",
    LIB / "coreutils/git.py",
    LIB / "routes/server/handler.py",
    LIB / "routes/server/server.py",
    DEV / "Debug.panel/Engine Tests.pulldown/Test CPython Command.pushbutton/script.py",
    DEV
    / "Debug.panel/Engine Tests.pulldown/Test CPython Regressions.pushbutton/script.py",
    TOOLS.parent / "checks/audit_all_check.py",
)

PYTHON_ONLY_TYPES = (
    "KeynoteSetupError",
    "PyRevitCredentialUnavailable",
    "PyRevitCPythonNotSupported",
    "ValueError",
    "OSError",
    "IOError",
    "KeyError",
    "TypeError",
    "AttributeError",
    "IndexError",
    "ImportError",
    "SkipTest",
    "re.error",
    "error",
)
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
        receiver = ast.unparse(node.func.value)
        return node.func.attr in LOG_METHODS and receiver.endswith("logger")
    return isinstance(node.func, ast.Name) and node.func.id == "ImportError"


def _inside_allowed_sink(node, parents):
    while node in parents:
        node = parents[node]
        if _is_allowed_sink(node):
            return True
    return False


def _handler_type_names(handler):
    if handler.type is None:
        return []
    nodes = handler.type.elts if isinstance(handler.type, ast.Tuple) else [handler.type]
    names = []
    for node in nodes:
        if isinstance(node, ast.Name):
            names.append(node.id)
        elif isinstance(node, ast.Attribute):
            names.append(node.attr)
        else:
            names.append("?")
    return names


def _aliases_of(handler):
    names = set([handler.name])
    for statement in handler.body:
        for node in ast.walk(statement):
            if (
                isinstance(node, ast.Assign)
                and isinstance(node.value, ast.Name)
                and node.value.id in names
            ):
                names.update(t.id for t in node.targets if isinstance(t, ast.Name))
    return names


def _unconverted_uses_in_source(source):
    tree = ast.parse(source)
    parents = {}
    for node in ast.walk(tree):
        for child in ast.iter_child_nodes(node):
            parents[child] = node
    found = []
    for handler in ast.walk(tree):
        if not isinstance(handler, ast.ExceptHandler) or not handler.name:
            continue
        type_names = _handler_type_names(handler)
        if type_names and all(name in PYTHON_ONLY_TYPES for name in type_names):
            continue
        tracked = _aliases_of(handler)
        for statement in handler.body:
            for node in ast.walk(statement):
                if not (isinstance(node, ast.Name) and node.id in tracked):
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
                    unsafe = (
                        isinstance(parent, ast.FormattedValue)
                        or _is_modulo_operand(node, parents)
                        or (
                            isinstance(parent, ast.Attribute)
                            and parent.attr == "message"
                        )
                    )
                if unsafe:
                    found.append((node.lineno, node.id))
    return found


def _unconverted_uses(path):
    return _unconverted_uses_in_source(path.read_bytes().decode("utf-8-sig"))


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
        lines = [line for line, _ in _unconverted_uses_in_source(sample)]
        self.assertEqual(lines, [4, 5, 6, 9])

    def test_checker_follows_tuples_and_aliases_and_allows_python_types(self):
        sample = (
            "try:\n    pass\n"
            "except (ValueError, RuntimeError) as ex:\n"
            "    print(ex)\n"
            "except SomeNetError as err:\n"
            "    shown = err\n"
            "    forms.alert('x {}'.format(shown))\n"
            "except ValueError as py_err:\n"
            "    print(py_err)\n"
            "except KeynoteSetupError as kex:\n"
            "    forms.alert(str(kex))\n"
        )
        lines = [line for line, _ in _unconverted_uses_in_source(sample)]
        self.assertEqual(lines, [4, 7])

    def test_checker_exempts_loggers_but_not_dialogs(self):
        sample = (
            "try:\n    pass\n"
            "except Exception as ex:\n"
            "    self.logger.warning('a {}'.format(ex))\n"
            "    forms.warning('b {}'.format(ex))\n"
        )
        lines = [line for line, _ in _unconverted_uses_in_source(sample)]
        self.assertEqual(lines, [5])

    def test_checker_flags_fstrings(self):
        sample = (
            "try:\n    pass\n"
            "except Exception as ex:\n"
            "    print(f'a {ex}')\n"
            "    print(f'b {ex!s}')\n"
            "    print(f'c {get_exception_message(ex)}')\n"
        )
        lines = [line for line, _ in _unconverted_uses_in_source(sample)]
        self.assertEqual(lines, [4, 5])

    def test_cpython_command_fstring_site_is_checked_and_converted(self):
        path = (
            DEV
            / "Debug.panel/Engine Tests.pulldown/Test CPython Command.pushbutton"
            / "script.py"
        )
        source = path.read_bytes().decode("utf-8-sig")
        self.assertTrue(source.startswith("#! python3"))
        self.assertIn("pandas load error: {get_exception_message(ex)}", source)
        self.assertEqual(_unconverted_uses(path), [])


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
        "_exception_text",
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

    def test_library_formula_error_with_empty_message_names_the_type(self):
        class _PyRevitException(Exception):
            pass

        class _FamilyManager(object):
            CurrentType = object()

            def SetFormula(self, parameter, formula):
                raise Exception()

        namespace = {
            "PyRevitException": _PyRevitException,
            "get_exception_message": self.get_exception_message,
        }
        set_formula = _extract(LIB / "revit/db/update.py", "set_formula", namespace)
        parameter = SimpleNamespace(Definition=SimpleNamespace(Name="Width"))
        with self.assertRaises(_PyRevitException) as caught:
            set_formula(_FamilyManager(), parameter, "a + b")
        self.assertIn("Exception.", str(caught.exception))

    def test_git_error_keeps_auth_matching_on_full_text_and_hides_trace(self):
        class _AuthError(Exception):
            pass

        class _GitError(Exception):
            pass

        class _AuthTraceException(_DotNetException):
            def __str__(self):
                return "LibGit2Sharp.LibGit2SharpException: Boom\n   at Foo.Bar()\n401"

        namespace = {
            "safe_strtype": str,
            "get_exception_message": self.get_exception_message,
            "PyRevitGitAuthenticationError": _AuthError,
            "PyRevitException": _GitError,
        }
        process = _extract(LIB / "coreutils/git.py", "_process_git_error", namespace)
        with self.assertRaises(_AuthError) as caught:
            process(_AuthTraceException())
        self.assertEqual(str(caught.exception), "Boom")
        with self.assertRaises(_GitError) as caught:
            process(_DotNetException())
        self.assertEqual(str(caught.exception), "Boom")

    def _run_failing_route(self, error):
        def handler():
            raise error

        namespace = {
            "sys": sys,
            "traceback": traceback,
            "get_exception_message": self.coreutils.get_exception_message,
            "excp": SimpleNamespace(
                RouteHandlerException=lambda **fields: SimpleNamespace(**fields)
            ),
        }
        run_handler = _extract(
            LIB / "routes/server/handler.py", "run_handler", namespace
        )
        return run_handler(handler, None)

    def test_route_error_keeps_the_dotnet_trace_in_its_own_field(self):
        error = _DotNetException()
        error.Source = "RevitAPI"
        error.StackTrace = "   at Foo.Bar()"
        error.TargetSite = None
        response = self._run_failing_route(error)
        self.assertEqual(response.message, "Boom")
        self.assertEqual(response.clsx_message, "Boom")
        self.assertEqual(response.clsx_source, "RevitAPI")
        self.assertIn(TRACE, response.clsx_stacktrace)
        self.assertEqual(response.clsx_targetsite, "")

    def test_route_error_of_a_python_exception_reports_the_python_traceback(self):
        response = self._run_failing_route(ValueError("bad"))
        self.assertEqual(response.clsx_message, "bad")
        self.assertIn("raise error", response.clsx_stacktrace)

    def test_route_error_with_only_some_dotnet_fields_is_a_python_error(self):
        error = ValueError("bad")
        error.StackTrace = "not a .NET trace"
        response = self._run_failing_route(error)
        self.assertEqual(response.clsx_message, "bad")
        self.assertIn("raise error", response.clsx_stacktrace)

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

    def test_locked_output_file_alert_has_no_trace(self):
        forms = _AlertRecorder()

        class _LockedFileError(Exception):
            path = "C:/out/A101.pdf"
            cause = _DotNetException()

        def _fail(planned):
            raise _LockedFileError()

        namespace = {
            "forms": forms,
            "coreutils": self.coreutils,
            "op": ntpath,
            "_existing_files": lambda planned: [],
            "_OutputReplacement": _fail,
            "_LockedFileError": _LockedFileError,
        }
        replace_outputs = _extract(
            TOOLS / "Drawing Set.panel/Print Sheets.pushbutton/script.py",
            "_replace_existing_outputs",
            namespace,
        )
        window = SimpleNamespace(_planned_output_files=lambda dir_path, sheets: [])
        self.assertIsNone(replace_outputs(window, "C:/out", []))
        ((args, kwargs),) = forms.calls
        self.assertIn("A101.pdf", args[0])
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

        namespace = {
            "open": lambda path, mode: io.BytesIO(),
            "op": SimpleNamespace(exists=lambda path: True),
            "pickle": _Pickle,
            "get_exception_message": self.get_exception_message,
        }
        load = _extract(
            TOOLS / "Selection.panel/lib/selectionmemory.py", "_load", namespace
        )
        self.assertIsNone(load("memory.pickle", reports.append))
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
