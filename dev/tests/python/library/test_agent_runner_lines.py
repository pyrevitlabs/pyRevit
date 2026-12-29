"""Host-free regression tests for agent-script source locations and narrowing."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"


import ast
import builtins
import contextlib
import importlib.abc
import importlib.machinery
import importlib.util
import linecache
import os
import re
import shutil
import sys
import tempfile
import threading
import time
import tokenize
import traceback
import types
import unittest
import zipfile
from pathlib import Path
from unittest import mock

import pytest


REPO_ROOT = str(Path(__file__).resolve().parents[4])
RUNNER_PATH = os.path.join(REPO_ROOT, "pyrevitlib", "pyrevit", "agent", "_runner.py")
SAMPLE = """from contextlib import contextmanager
def decorate(fn):
    return fn
@contextmanager
def scope():
    yield
@decorate
def work():
    with scope():
        pass
    raise ValueError('campaign line 11')
work()
"""


def _load_runner():
    system = types.ModuleType("System")
    for name in ("Int16", "Int32", "Int64", "UInt16", "UInt32", "UInt64"):
        setattr(system, name, int)
    for name in ("Single", "Double", "Decimal"):
        setattr(system, name, float)
    pyrevit = types.ModuleType("pyrevit")
    pyrevit.__path__ = []
    api = types.ModuleType("pyrevit.api")
    api.DB = types.SimpleNamespace(
        SubTransaction=type("SubTransaction", (), {}),
        Transaction=type("Transaction", (), {}),
        TransactionGroup=type("TransactionGroup", (), {}),
        TransactionStatus=types.SimpleNamespace(
            Started="Started", RolledBack="RolledBack", Pending="Pending"
        ),
    )
    api.UI = types.SimpleNamespace()
    compat = types.ModuleType("pyrevit.compat")
    compat.get_elementid_value_func = lambda: int
    compat.PY2 = False
    compat.IRONPY = False
    agent_spec = importlib.util.spec_from_file_location(
        "pyrevit.agent", os.path.join(os.path.dirname(RUNNER_PATH), "__init__.py")
    )
    agent = importlib.util.module_from_spec(agent_spec)
    agent_spec.loader.exec_module(agent)
    pyrevit.agent = agent
    modules = {
        "System": system,
        "pyrevit": pyrevit,
        "pyrevit.agent": agent,
        "pyrevit.api": api,
        "pyrevit.compat": compat,
    }
    with mock.patch.dict(sys.modules, modules):
        spec = importlib.util.spec_from_file_location(
            "agent_runner_lines_test", RUNNER_PATH
        )
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
    return module


class AgentRunnerLinesTests(unittest.TestCase):
    """Exercise production compilation without importing Revit or the CLR."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def _traceback_frames(self, source, exception_frames=None):
        """Capture yield frames before CPython contextlib removes them on rethrow."""
        code, problem, _ = self.runner._compile_source(source)
        self.assertIsNone(problem)

        def trace(frame, event, arg):
            if (
                exception_frames is not None
                and event == "exception"
                and frame.f_code.co_filename == self.runner.SOURCE_NAME
            ):
                exception_frames.extend(
                    (entry.name, entry.lineno)
                    for entry in traceback.extract_tb(arg[2])
                    if entry.filename == self.runner.SOURCE_NAME
                )
            return trace

        previous_trace = sys.gettrace()
        sys.settrace(trace)
        try:
            exec(code, {})
        except ValueError as error:
            return [
                (frame.name, frame.lineno)
                for frame in traceback.extract_tb(error.__traceback__)
                if frame.filename == self.runner.SOURCE_NAME
            ]
        finally:
            sys.settrace(previous_trace)
        self.fail("The script did not raise ValueError")

    def test_source_lines_matches_reference_splitter(self):
        """Match a character-based reference for every physical newline style."""

        def reference_split(source):
            lines = []
            start = 0
            index = 0
            while index < len(source):
                character = source[index]
                index += 1
                if character not in ("\r", "\n"):
                    continue
                if character == "\r" and source[index : index + 1] == "\n":
                    index += 1
                lines.append(source[start:index])
                start = index
            if start < len(source):
                lines.append(source[start:])
            return lines

        for source in (
            "",
            "first\nsecond",
            "first\nsecond\n",
            "first\r\nsecond",
            "first\r\nsecond\r\n",
            "first\rsecond",
            "first\rsecond\r",
            "first\r\nsecond\rthird\nfourth",
            "first\r\nsecond\rthird\nfourth\r\n",
            "\n\r\n\r",
            "markers = '\x0c\x1c\x1d\x1e\x85\u2028\u2029'",
            "markers = '\x0c\x1c\x1d\x1e\x85\u2028\u2029'\nresult = markers\n",
        ):
            with self.subTest(source=source):
                self.assertEqual(
                    reference_split(source), self.runner._source_lines(source)
                )

    def test_source_line_count_matches_ast_locations(self):
        """Count the same physical lines as the parser in sample scripts."""
        samples = (
            SAMPLE,
            SAMPLE.replace("        pass", "        raise ValueError('inside with')"),
            SAMPLE + "try:\n    pass\nexcept:\n    pass\n",
            "try:\n    raise ValueError()\nexcept (\n    BaseException,\n"
            "    SystemExit\n) as error:\n    raise\n",
            "markers = '\x0c\x1c\x1d\x1e\x85\u2028\u2029'\n"
            "try:\n    pass\nexcept BaseException:\n    pass\n",
        )
        for sample in samples:
            for newline in ("\n", "\r\n", "\r"):
                for trailing_newline in (False, True):
                    source = sample.rstrip("\n").replace("\n", newline)
                    if trailing_newline:
                        source += newline
                    with self.subTest(source=source):
                        tree = ast.parse(source)
                        last_line = max(
                            node.lineno
                            for node in ast.walk(tree)
                            if hasattr(node, "lineno")
                        )
                        self.assertEqual(
                            last_line, len(self.runner._source_lines(source))
                        )

    def test_decorated_function_after_with(self):
        """Keep the original call and raise lines after a completed with block."""
        self.assertEqual(
            [("<module>", 12), ("work", 11)], self._traceback_frames(SAMPLE)
        )

    def test_bare_handler_reraise_inside_decorated_with(self):
        """Keep the measured IronPython regression's raise, call and yield lines."""
        source = SAMPLE.replace(
            "        pass\n    raise ValueError('campaign line 11')",
            "        try:\n"
            "            raise ValueError('campaign line 11')\n"
            "        except:\n"
            "            raise",
        )
        exception_frames = []
        self.assertEqual(
            [("<module>", 14), ("work", 11)],
            self._traceback_frames(source, exception_frames),
        )
        self.assertIn(("scope", 6), exception_frames)

    def test_exception_inside_with_body(self):
        """Keep the contextmanager yield line when its body throws."""
        source = SAMPLE.replace(
            "        pass", "        raise ValueError('inside with')"
        )
        exception_frames = []
        self.assertEqual(
            [("<module>", 12), ("work", 10)],
            self._traceback_frames(source, exception_frames),
        )
        self.assertIn(("scope", 6), exception_frames)

    def test_decorated_function_called_from_loop(self):
        """Keep nested function lines even when another handler is narrowed."""
        source = SAMPLE.replace("work()\n", "for item in range(1):\n    work()\n")
        source += "try:\n    pass\nexcept BaseException:\n    pass\n"
        self.assertEqual(
            [("<module>", 13), ("work", 11)], self._traceback_frames(source)
        )

    def test_narrowed_with_body_keeps_yield_line(self):
        """Preserve generator frames while rewriting a bare handler elsewhere."""
        source = SAMPLE.replace(
            "        pass", "        raise ValueError('inside with')"
        )
        source += "try:\n    pass\nexcept:\n    pass\n"
        exception_frames = []
        self.assertEqual(
            [("<module>", 12), ("work", 10)],
            self._traceback_frames(source, exception_frames),
        )
        self.assertIn(("scope", 6), exception_frames)

    def test_compiler_uses_source_for_valid_rewrite(self):
        """Avoid IronPython's line-one AST compiler path on successful rewrites."""
        original_compile = builtins.compile

        def compile_source(source, *args, **kwargs):
            self.assertNotIsInstance(source, ast.AST)
            return original_compile(source, *args, **kwargs)

        with mock.patch("builtins.compile", side_effect=compile_source):
            code, problem, _ = self.runner._compile_source(
                "try:\n    raise ValueError()\nexcept BaseException:\n    result = 1\n"
            )
        self.assertIsNone(problem)
        namespace = {}
        exec(code, namespace)
        self.assertEqual(1, namespace["result"])

    @unittest.skipIf(sys.version_info < (3, 11), "Requires exception groups")
    def test_except_star_keeps_exception_group_and_lines(self):
        """Preserve exception groups and source lines when narrowing star handlers."""
        for header in (
            "except* BaseException as error:",
            "except \t* \tBaseException as error:",
            "except* (\n    BaseException\n) as error:",
        ):
            with self.subTest(header=header):
                source = (
                    "import sys\n"
                    "try:\n"
                    "    raise ValueError('x')\n" + header + "\n"
                    "    result = (type(error).__name__, len(error.exceptions), "
                    "error.exceptions[0].__traceback__.tb_lineno, "
                    "sys._getframe().f_lineno)\n"
                )
                narrower = self.runner._NarrowBroadHandlers()
                narrower.visit(ast.parse(source))
                self.assertEqual(1, len(narrower.narrowed))
                self.assertEqual("Exception", narrower.narrowed[0].type.id)
                rewritten = self.runner._narrow_source_handlers(
                    source, narrower.narrowed
                )
                self.assertEqual(source.count("\n"), rewritten.count("\n"))
                code, problem, _ = self.runner._compile_source(source)
                self.assertIsNone(problem)
                namespace = {}
                exec(code, namespace)
                self.assertEqual(
                    ("ExceptionGroup", 1, 3, len(source.splitlines())),
                    namespace["result"],
                )

    @unittest.skipIf(sys.version_info < (3, 11), "Requires exception groups")
    def test_spaced_except_star_source_keeps_star(self):
        """Retain the star when whitespace separates it from the except keyword."""
        source = "try:\n    pass\nexcept *BaseException:\n    pass\n"
        narrower = self.runner._NarrowBroadHandlers()
        narrower.visit(ast.parse(source))
        self.assertEqual(
            "try:\n    pass\nexcept * (Exception) :\n    pass\n",
            self.runner._narrow_source_handlers(source, narrower.narrowed),
        )

    def test_replacement_node_copies_location(self):
        """Copy start and available end positions from the replaced handler type."""
        for header in ("except:", "except BaseException:"):
            tree = ast.parse("try:\n    pass\n" + header + "\n    pass\n")
            handler = tree.body[0].handlers[0]
            original = handler.type or handler
            self.runner._NarrowBroadHandlers().visit(tree)
            for attribute in ("lineno", "col_offset", "end_lineno", "end_col_offset"):
                self.assertEqual(
                    getattr(original, attribute), getattr(handler.type, attribute)
                )

    def test_multiline_tuple_and_binding(self):
        """Narrow the entire tuple and retain multiline handler body positions."""
        source = (
            "try:\n"
            "    raise ValueError('caught')\n"
            "except (\n"
            "    BaseException,\n"
            "    SystemExit\n"
            ") as error:\n"
            "    raise ValueError('handler')\n"
        )
        self.assertEqual([("<module>", 7)], self._traceback_frames(source))
        code, problem, _ = self.runner._compile_source(
            source.replace("ValueError('caught')", "SystemExit()")
        )
        self.assertIsNone(problem)
        with self.assertRaises(SystemExit):
            exec(code, {})

    def test_multiple_handlers_and_inline_suites(self):
        """Narrow every broad header without changing ordinary exception handlers."""
        source = (
            "try: raise KeyError()\n"
            "except KeyError: result = 1\n"
            "except BaseException: result = 2\n"
            "try: raise ValueError()\n"
            "except: result += 3\n"
        )
        code, problem, _ = self.runner._compile_source(source)
        self.assertIsNone(problem)
        namespace = {}
        exec(code, namespace)
        self.assertEqual(4, namespace["result"])
        for exception in ("SystemExit", "RunTimedOut"):
            code, problem, _ = self.runner._compile_source(
                source.replace("ValueError()", exception + "()")
            )
            self.assertIsNone(problem)
            with self.assertRaises((SystemExit, self.runner.RunTimedOut)):
                exec(code, {"RunTimedOut": self.runner.RunTimedOut})

    def test_string_separators_keep_handler_offsets_and_lines(self):
        """Match AST physical lines without splitting separators inside strings."""
        for newline in ("\n", "\r\n", "\r"):
            with self.subTest(newline=newline):
                source = newline.join(
                    (
                        "markers = '\x0c\x1c\x1d\x1e\x85\u2028\u2029'",
                        "def work():",
                        "    try:",
                        "        raise ValueError('original line')",
                        "    except:",
                        "        raise",
                        "work()",
                        "",
                    )
                )
                tree = ast.parse(source)
                handler = tree.body[1].body[0].handlers[0]
                self.assertEqual((5, 4), (handler.lineno, handler.col_offset))
                lines = self.runner._source_lines(source)
                self.assertEqual(7, len(lines))
                self.assertEqual(
                    "except:" + newline,
                    lines[handler.lineno - 1][handler.col_offset :],
                )
                self.assertEqual(
                    [("<module>", 7), ("work", 4)],
                    self._traceback_frames(source),
                )
                code, problem, _ = self.runner._compile_source(
                    source.replace("ValueError('original line')", "RunTimedOut()")
                )
                self.assertIsNone(problem)
                with self.assertRaises(self.runner.RunTimedOut):
                    exec(code, {"RunTimedOut": self.runner.RunTimedOut})

    def test_invalid_header_rewrite_falls_back_to_narrowed_ast(self):
        """Keep timeout exceptions uncaught even if replacement source is invalid."""
        source = "try:\n    raise error\nexcept:\n    result = 'caught'\n"
        with mock.patch.object(
            self.runner, "_narrow_source_handlers", return_value="except ("
        ):
            code, problem, _ = self.runner._compile_source(source)
        self.assertIn("SyntaxError", problem)
        self.assertIn("compiled the narrowed AST instead", problem)
        self.assertIn("source line numbers may be unavailable", problem)
        namespace = {"error": ValueError()}
        exec(code, namespace)
        self.assertEqual("caught", namespace["result"])
        with self.assertRaises(self.runner.RunTimedOut):
            exec(code, {"error": self.runner.RunTimedOut()})

    def test_python_two_binding_header(self):
        """Retain legacy exception bindings without needing a Python 2 host."""
        source = "try:\n    pass\nexcept BaseException, error:\n    pass\n"
        handlers = [types.SimpleNamespace(lineno=3, col_offset=0)]
        rewritten = self.runner._narrow_source_handlers(source, handlers)
        self.assertEqual(
            "try:\n    pass\nexcept (Exception) , error:\n    pass\n", rewritten
        )

    def test_workspace_cleanup_ignores_relative_module_paths(self):
        """Do not unload standard-library modules reported with relative paths."""
        module = types.SimpleNamespace(__file__="importlib\\__init__.py")
        self.assertFalse(self.runner._is_under(module.__file__, REPO_ROOT))

    def test_workspace_cleanup_preserves_runtime_modules(self):
        """Do not unload interpreter libraries installed below the workspace."""
        module_file = os.path.join(sys.prefix, "Lib", "io.py")
        self.assertTrue(self.runner._is_runtime_module(module_file))

    def test_workspace_goes_after_the_library_paths_on_sys_path(self):
        """A workspace module can't shadow a module an earlier path entry provides."""
        folder = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, folder, True)
        saved_path = list(sys.path)
        self.addCleanup(lambda: sys.path.__setitem__(slice(None), saved_path))
        token = self.runner._enter_workspace(folder)
        self.assertEqual((folder, []), token)
        self.assertEqual(folder, sys.path[-1])
        self.assertEqual(saved_path, sys.path[:-1])

    def test_compile_reports_whether_loops_are_guarded(self):
        """Guard loops only when asked, and report it."""
        source = "for item in range(2):\n    pass\n"
        self.assertFalse(self.runner._compile_source(source)[2])
        code, problem, guarded = self.runner._compile_source(source, True)
        self.assertIsNone(problem)
        self.assertTrue(guarded)


LOOP_SHAPES = {
    "simple_for": "s = 0\nfor i in range(5):\n    s += i\nresult = s\n",
    "tuple_target": "s = []\nfor (a, b) in [(1, 2), (3, 4)]:\n    s.append(a * b)\nresult = s\n",
    "bare_tuple_iter": "s = []\nfor x in 1, 2, 3:\n    s.append(x)\nresult = s\n",
    "ternary_iter": "c = False\ns = []\nfor x in [1] if c else [2, 3]:\n    s.append(x)\nresult = s\n",
    "slice_iter": "s = []\nfor x in [1, 2, 3, 4][1:]:\n    s.append(x)\nresult = s\n",
    "in_inside_iter": "s = []\nfor x in (1 in [1], 2 in [3]):\n    s.append(x)\nresult = s\n",
    "for_else": "s = 0\nfor x in []:\n    s = 1\nelse:\n    s = 2\nresult = s\n",
    "one_line_for": "s = 0\nfor x in range(3): s += x\nresult = s\n",
    "multiline_iter": "s = []\nfor x in (1,  # comment\n          2):\n    s.append(x)\nresult = s\n",
    "backslash_iter": "s = []\nfor x in 1, \\\n        2:\n    s.append(x)\nresult = s\n",
    "no_space_in": "s = []\nfor x in(1, 2):\n    s.append(x)\nresult = s\n",
    "while": "i = 0\nwhile i < 5:\n    i += 1\nresult = i\n",
    "while_or": "i = 0\nwhile i < 3 or False:\n    i += 1\nresult = i\n",
    "while_one_line": "i = 0\nwhile i < 3: i += 1\nresult = i\n",
    "while_not": "i = 0\nwhile not i >= 4:\n    i += 1\nresult = i\n",
    "while_comment_colon": "i = 0\nwhile i < 2:  # note: colon\n    i += 1\nresult = i\n",
    "while_break_else": (
        "i = 0\nwhile True:\n    i += 1\n    if i > 2:\n        break\n"
        "else:\n    i = -1\nresult = i\n"
    ),
    "list_comp": "result = [x * 2 for x in range(4)]\n",
    "list_comp_if": "result = [x for x in range(6) if x % 2]\n",
    "comp_if_next_line": "data = [1, 2, 3]\nresult = [\n    x\n    for x in data\n    if x > 1\n]\n",
    "nested_comp": "result = [(x, y) for x in range(3) for y in range(x) if y]\n",
    "comp_in_iter": "result = [y for y in [x for x in range(3)]]\n",
    "dict_comp": "result = {k: v for k, v in [('a', 1), ('b', 2)]}\n",
    "set_comp": "result = sorted({x % 3 for x in range(9)})\n",
    "gen_arg": "result = sum(x for x in range(5))\n",
    "gen_with_kw": "result = sorted((x for x in [3, 1, 2]), reverse=True)\n",
    "ternary_element": "result = [x if x else -1 for x in [0, 1, 2]]\n",
    "lambda_in_comp": "result = [f(2) for f in [lambda v: v + 1, lambda v: v * 3]]\n",
    "keywords_in_strings": "s = 'for x in y: while'  # for while in\nresult = [c for c in s if c == 'w']\n",
    "nested_loops_in_function": (
        "def f(n):\n    out = []\n    for i in range(n):\n        j = 0\n"
        "        while j < i:\n            out.append((i, j))\n            j += 1\n"
        "    return out\nresult = f(4)\n"
    ),
    "class_body": (
        "class A:\n    items = [x for x in range(3)]\n    for k in range(2):\n"
        "        pass\nresult = A.items\n"
    ),
    "crlf": "s = 0\r\nfor i in range(3):\r\n    s += i\r\nresult = s\r\n",
    "unicode": "s = 'Привет мир'\nresult = [c for c in s if c in 'ир']\n",
}


class AgentRunnerLoopGuardTests(unittest.TestCase):
    """Loop-header guards, timeout tracking and tracer scope, without Revit."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def _guards(self, timed_out=False):
        state = {"timed_out": timed_out}
        tick, loop = self.runner._loop_guards(5, state, {})
        return state, {"__agent_tick__": tick, "__agent_loop__": loop}

    def _run_guarded(self, source, namespace=None):
        code, problem, guarded = self.runner._compile_source(source, True)
        self.assertIsNone(problem)
        self.assertTrue(guarded)
        scope = self._guards()[1]
        scope.update(namespace or {})
        exec(code, scope)
        return scope

    def test_loop_shapes_keep_results_and_lines(self):
        """Every loop shape behaves the same, gets one guard, and keeps its lines."""
        for name, source in sorted(LOOP_SHAPES.items()):
            with self.subTest(shape=name):
                guarded = self.runner._guard_loop_headers(source)
                expected = {}
                exec(compile(source, "<original>", "exec"), expected)
                actual = self._run_guarded(source)
                self.assertEqual(expected["result"], actual["result"])
                self.assertEqual(
                    len(self.runner._source_lines(source)),
                    len(self.runner._source_lines(guarded)),
                )
                guards = guarded.count("__agent_tick__") + guarded.count(
                    "__agent_loop__"
                )
                loops = sum(
                    1
                    for token in self.runner._significant_tokens(source)
                    if token[1] in ("for", "while")
                )
                self.assertEqual(loops, guards)
                for before, after in zip(source.splitlines(), guarded.splitlines()):
                    if before == after:
                        continue
                    closer_only = any(
                        after.replace(closer, "", 1) == before for closer in ("))", ")")
                    )
                    self.assertTrue(
                        closer_only or re.search(r"\b(for|while)\b", before),
                        (before, after),
                    )

    def test_guards_stop_a_loop_that_swallows_the_timeout(self):
        """A handler the runner can't narrow still can't keep the loop running."""
        source = (
            "Base = BaseException\n"
            "count = 0\n"
            "while True:\n"
            "    count += 1\n"
            "    try:\n"
            "        trip()\n"
            "    except Base:\n"
            "        pass\n"
        )
        code, problem, guarded = self.runner._compile_source(source, True)
        state, scope = self._guards()

        def trip():
            state["timed_out"] = True
            raise self.runner.RunTimedOut(5)

        scope["trip"] = trip
        with self.assertRaises(self.runner.RunTimedOut):
            exec(code, scope)
        self.assertEqual(1, scope["count"])

    def test_generator_expression_iterates_its_source_immediately(self):
        """Create the outermost iterator when the generator expression is built."""
        source = "d = {1: 1}\ng = (k for k in d)\nd.clear()\nresult = list(g)\n"
        with self.assertRaises(RuntimeError):
            exec(compile(source, "<original>", "exec"), {})
        with self.assertRaises(RuntimeError):
            self._run_guarded(source)

    @unittest.skipIf(sys.version_info < (3, 7), "Requires asyncio.run")
    def test_async_loops_are_left_alone(self):
        """Leave async for loops to the CPython watchdog instead of breaking them."""
        source = (
            "import asyncio\n"
            "async def numbers():\n"
            "    for value in range(3):\n"
            "        yield value\n"
            "async def collect():\n"
            "    found = [value async for value in numbers()]\n"
            "    async for value in numbers():\n"
            "        found.append(value)\n"
            "    return found\n"
            "result = asyncio.run(collect())\n"
        )
        guarded = self.runner._guard_loop_headers(source)
        self.assertIn("[value async for value in numbers()]", guarded)
        self.assertIn("    async for value in numbers():", guarded)
        self.assertEqual([0, 1, 2, 0, 1, 2], self._run_guarded(source)["result"])

    def test_dynamic_code_is_detected(self):
        """Spot code compiled at run time, but not attribute calls named compile."""
        for source in (
            "exec(inputs['code'])\n",
            "value = eval('1 + 1')\n",
            "code = compile('x = 1', '<s>', 'exec')\n",
        ):
            with self.subTest(source=source):
                self.assertTrue(self.runner._runs_dynamic_code(source))
        for source in (
            "import re\npattern = re.compile('a+')\n",
            "text = 'exec eval compile'  # exec\n",
        ):
            with self.subTest(source=source):
                self.assertFalse(self.runner._runs_dynamic_code(source))

    def test_loops_in_single_token_fstrings_are_detected(self):
        """Find loops in f-strings the tokenizer returns as one string token."""
        cases = {
            ("", 'f"{sum(1 for _ in range(9))}"'): True,
            ("", "F'{[x for x in y]}'"): True,
            ("", "rf'''{next(i for i in z)}'''"): True,
            ("f", '"{sum(1 for _ in range(9))}"'): True,
            ("rf", "'{[x for x in y]}'"): True,
            ("", "f'{x} for {y}'"): False,
            ("", "'{x for x in y}'"): False,
            ("if", "'{x for x in y}'"): False,
            ("f", "'{value}'"): False,
        }
        for (prefix, text), expected in sorted(cases.items()):
            tokens = [(tokenize.STRING, text, (1, 7), (1, 9), "")]
            if prefix:
                tokens.insert(0, (tokenize.NAME, prefix, (1, 5), (1, 7), ""))
            with (
                self.subTest(prefix=prefix, token=text),
                mock.patch.object(
                    self.runner, "_significant_tokens", return_value=tokens
                ),
            ):
                self.assertEqual(expected, self.runner._hides_loops_in_fstrings(""))

    def test_hidden_fstring_loops_get_the_line_checker_without_a_watchdog(self):
        """With no CPython watchdog, a loop the rewriter can't see is checked per line."""
        for hidden in (True, False):
            with (
                self.subTest(hidden=hidden),
                mock.patch.object(
                    self.runner, "_set_async_exc_function", return_value=None
                ),
                mock.patch.object(
                    self.runner, "_hides_loops_in_fstrings", return_value=hidden
                ),
                mock.patch.object(sys, "settrace", wraps=sys.settrace) as settrace,
            ):
                self.assertEqual([], self._run_with_timeout("result = 1\n", 5))
            installed = [call for call in settrace.call_args_list if call.args[0]]
            self.assertEqual(hidden, bool(installed))

    def test_transaction_tracking_needs_an_unrecorded_start_or_a_workspace(self):
        """Skip the tracer only when every start the script can reach is recorded."""
        needs = self.runner._needs_transaction_tracking
        self.assertFalse(needs(None, True, False))
        self.assertTrue(needs(r"C:\work", True, False))
        self.assertTrue(needs(None, False, False))
        self.assertTrue(needs(None, True, True))

    def _tracked(self, source):
        transactions = {}
        tracer = self.runner._execution_tracer(
            5, {"timed_out": False}, transactions, False, True
        )
        code, problem, guarded = self.runner._compile_source(source, True)
        scope = self._guards()[1]
        scope["DB"] = self.runner.DB
        scope["Labelled"] = type(
            "Labelled",
            (self.runner.DB.Transaction,),
            {"__init__": lambda self, label: setattr(self, "label", label)},
        )
        previous = sys.gettrace()
        sys.settrace(tracer)
        try:
            exec(code, scope)
        finally:
            sys.settrace(previous)
        return sorted(
            getattr(value, "label", "?") for _, value in transactions.values()
        )

    def test_helpers_that_never_name_a_transaction_are_tracked(self):
        """Find transactions held under aliases, factory results and parameters."""
        source = (
            "T = Labelled\n"
            "def make(label):\n"
            "    return T(label)\n"
            "def aliased():\n"
            "    t = T('alias')\n"
            "def from_factory():\n"
            "    txn = make('factory')\n"
            "def start(txn):\n"
            "    pass\n"
            "aliased()\n"
            "from_factory()\n"
            "start(make('parameter'))\n"
        )
        self.assertEqual(["alias", "factory", "parameter"], self._tracked(source))

    def test_tracking_keeps_module_comprehensions_intact(self):
        """Reading frame locals must not clobber inlined comprehension variables."""
        source = (
            "label = 'transaction'\n"
            "values = [10, 20, 30]\n"
            "result = [\n"
            "    value\n"
            "    for value in values\n"
            "    if value is not None\n"
            "]\n"
        )
        transactions = {}
        tracer = self.runner._execution_tracer(
            5, {"timed_out": False}, transactions, False, True
        )
        code, problem, guarded = self.runner._compile_source(source, True)
        scope = self._guards()[1]
        previous = sys.gettrace()
        sys.settrace(tracer)
        try:
            exec(code, scope)
        finally:
            sys.settrace(previous)
        self.assertEqual([10, 20, 30], scope["result"])

    def test_helpers_that_rebind_or_delete_a_transaction_are_tracked(self):
        """Keep a transaction found after its only variable is rebound or deleted."""
        source = (
            "def rebound():\n"
            "    t = Labelled('rebound')\n"
            "    t = None\n"
            "def deleted():\n"
            "    t = Labelled('deleted')\n"
            "    del t\n"
            "rebound()\n"
            "deleted()\n"
        )
        self.assertEqual(["deleted", "rebound"], self._tracked(source))

    def test_tracking_keeps_class_body_comprehensions_intact(self):
        """Class bodies have dict locals too; tracking must not clobber them."""
        source = (
            "label = 'transaction'\n"
            "class A:\n"
            "    values = [10, 20, 30]\n"
            "    picked = [\n"
            "        value\n"
            "        for value in values\n"
            "        if value > 10\n"
            "    ]\n"
            "result = A.picked\n"
        )
        tracer = self.runner._execution_tracer(5, {"timed_out": False}, {}, False, True)
        code, problem, guarded = self.runner._compile_source(source, True)
        scope = self._guards()[1]
        previous = sys.gettrace()
        sys.settrace(tracer)
        try:
            exec(code, scope)
        finally:
            sys.settrace(previous)
        self.assertEqual([20, 30], scope["result"])

    def _run_with_timeout(self, source, timeout_s):
        errors = []
        context = types.SimpleNamespace(
            Source=source,
            Workspace=None,
            TimeoutSeconds=timeout_s,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=lambda *args: None,
            SetOutput=lambda *args: None,
            SetError=lambda *args: errors.append(args[0]),
        )
        with mock.patch.object(self.runner, "_WATCHDOG_ESCALATE_SECONDS", 0.2):
            self.runner.run(context)
        return errors

    @unittest.skipUnless(
        hasattr(sys, "monitoring"), "Escalation needs CPython 3.12+ sys.monitoring"
    )
    def test_escalation_stops_loops_the_guards_never_see(self):
        """Stop swallowing loops in async for and in code compiled at run time."""
        sources = {
            "exec": (
                "exec('while True:\\n    try:\\n        for i in range(10 ** 9):\\n"
                "            pass\\n    except:\\n        pass\\n')\n"
            ),
            "async_for": (
                "import asyncio\n"
                "Base = BaseException\n"
                "async def forever():\n"
                "    while True:\n"
                "        yield 1\n"
                "async def main():\n"
                "    async for value in forever():\n"
                "        try:\n"
                "            await asyncio.sleep(0)\n"
                "        except Base:\n"
                "            pass\n"
                "asyncio.run(main())\n"
            ),
        }
        for name, source in sorted(sources.items()):
            with self.subTest(loop=name):
                started = time.time()
                self.assertEqual(["timeout"], self._run_with_timeout(source, 0.2))
                self.assertLess(time.time() - started, 5)
                for tool_id in self.runner._ESCALATION_TOOL_IDS:
                    self.assertIsNone(sys.monitoring.get_tool(tool_id))

    def test_rank_cache_is_cleared_after_a_run(self):
        """Never keep a run's script classes, and through them its namespace."""
        context = types.SimpleNamespace(
            Source="class Holder(object):\n    pass\nkeep = Holder()\nresult = 1\n",
            Workspace=None,
            TimeoutSeconds=5,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=lambda *args: None,
            SetOutput=lambda *args: None,
            SetError=lambda *args: self.fail(args),
        )
        self.runner.run(context)
        self.assertEqual({}, self.runner._TRANSACTION_RANKS)
        self.assertEqual({}, self.runner._ATTRIBUTE_HOLDERS)

    def test_the_script_source_leaves_linecache_after_a_run(self):
        """Never keep the last script's source alive in the shared engine."""
        context = types.SimpleNamespace(
            Source="result = 1\n",
            Workspace=None,
            TimeoutSeconds=5,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=lambda *args: None,
            SetOutput=lambda *args: None,
            SetError=lambda *args: self.fail(args),
        )
        self.runner.run(context)
        self.assertNotIn(self.runner.SOURCE_NAME, linecache.cache)

    def test_transactions_held_in_object_attributes_are_tracked(self):
        """Find the transaction inside a wrapper such as pyrevit.revit.Transaction."""
        source = (
            "class Wrapper(object):\n"
            "    def __init__(self, label):\n"
            "        self._rvtxn = Labelled(label)\n"
            "def helper():\n"
            "    held = Wrapper('local')\n"
            "helper()\n"
            "kept = Wrapper('global')\n"
        )
        self.assertEqual(["global", "local"], self._tracked(source))

    def test_a_local_that_gains_a_transaction_attribute_later_is_tracked(self):
        """Revisit an object whose type held no transaction the first time it was seen."""
        source = (
            "class Holder(object):\n"
            "    pass\n"
            "def helper():\n"
            "    held = Holder()\n"
            "    held.txn = Labelled('later')\n"
            "    held = None\n"
            "helper()\n"
        )
        self.assertEqual(["later"], self._tracked(source))

    def test_an_attribute_rebound_to_a_transaction_is_tracked(self):
        """Notice a transaction that replaces an attribute's value in place."""
        source = (
            "class Holder(object):\n"
            "    def __init__(self):\n"
            "        self.txn = None\n"
            "def helper():\n"
            "    held = Holder()\n"
            "    held.txn = Labelled('swapped')\n"
            "    held.txn = None\n"
            "helper()\n"
        )
        self.assertEqual(["swapped"], self._tracked(source))


LOOP_PAST_TIMEOUT = (
    "import time\n"
    "deadline = time.time() + 0.4\n"
    "count = 0\n"
    "while time.time() < deadline:\n"
    "    count += 1\n"
    "result = count\n"
)


class AgentRunnerRecklessTests(unittest.TestCase):
    """Reckless runs (issue #3815) skip the in-script checks; default runs keep them."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def _run(self, source, reckless, timeout_s=5):
        errors = []
        results = []
        context = types.SimpleNamespace(
            Source=source,
            Workspace=None,
            TimeoutSeconds=timeout_s,
            Reckless=reckless,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=results.append,
            SetOutput=lambda *args: None,
            SetError=lambda *args: errors.append(args[0]),
        )
        with mock.patch.object(self.runner, "_WATCHDOG_ESCALATE_SECONDS", 0.2):
            self.runner.run(context)
        return errors, results

    def _trace_functions_installed(self, source, reckless):
        with mock.patch.object(sys, "settrace", wraps=sys.settrace) as settrace:
            errors, _ = self._run(source, reckless)
        self.assertEqual([], errors)
        return [call.args[0] for call in settrace.call_args_list if call.args[0]]

    def test_reckless_runs_the_source_unrewritten(self):
        """No loop-header guards and no handler narrowing touch the source."""
        runner = self.runner
        with (
            mock.patch.object(
                runner, "_compile_source", wraps=runner._compile_source
            ) as compile_source,
            mock.patch.object(
                runner, "_guard_loop_headers", wraps=runner._guard_loop_headers
            ) as guard_loops,
        ):
            errors, results = self._run(
                "names = [n for n in globals() if n.startswith('__agent')]\n"
                "for _ in range(2):\n    pass\n"
                "try:\n    pass\nexcept:\n    pass\n"
                "result = names\n",
                reckless=True,
            )
        self.assertEqual([], errors)
        self.assertEqual(["[]"], results)
        compile_source.assert_not_called()
        guard_loops.assert_not_called()

    def test_reckless_installs_no_trace_function(self):
        """A script that names a transaction still runs with no tracer at all."""
        source = "label = 'DB.Transaction'\nresult = [v for v in range(3)]\n"
        self.assertEqual([], self._trace_functions_installed(source, reckless=True))

    def test_default_run_traces_a_script_that_reaches_start_indirectly(self):
        """The checked default traces when a start could bypass the recorder."""
        source = "name = 'Start'\nresult = [v for v in range(3)]\n"
        self.assertNotEqual([], self._trace_functions_installed(source, reckless=False))

    def test_reckless_does_not_stop_a_loop_past_its_timeout(self):
        """The timeout is not enforced: no watchdog, no timeout error."""
        with mock.patch.object(
            self.runner, "_start_watchdog", wraps=self.runner._start_watchdog
        ) as watchdog:
            errors, results = self._run(LOOP_PAST_TIMEOUT, True, timeout_s=0.05)
        self.assertEqual([], errors)
        self.assertEqual(1, len(results))
        watchdog.assert_not_called()

    def test_default_run_still_stops_a_loop_past_its_timeout(self):
        """Checked execution stays the default and still enforces the timeout."""
        errors, results = self._run(LOOP_PAST_TIMEOUT, False, timeout_s=0.05)
        self.assertEqual(["timeout"], errors)
        self.assertEqual([], results)

    def test_reckless_still_rolls_back_transactions_left_open_in_globals(self):
        """The end-of-run cleanup of script globals runs in reckless mode too."""
        created = []

        class OpenTransaction(self.runner.DB.Transaction):
            def __init__(self):
                self.started = False
                self.rolled_back = False
                created.append(self)

            def Start(self):
                self.started = True

            def HasStarted(self):
                return self.started

            def HasEnded(self):
                return self.rolled_back

            def RollBack(self):
                self.rolled_back = True
                return "RolledBack"

        doubles = types.ModuleType("reckless_doubles")
        doubles.OpenTransaction = OpenTransaction
        with mock.patch.dict(sys.modules, {"reckless_doubles": doubles}):
            errors, _ = self._run(
                "from reckless_doubles import OpenTransaction\n"
                "kept = [OpenTransaction()]\n"
                "kept[0].Start()\n"
                "t = OpenTransaction()\n"
                "t.Start()\n"
                "result = 1\n",
                reckless=True,
            )
        self.assertEqual(["transaction_left_open"], errors)
        self.assertEqual(2, len(created))
        self.assertTrue(all(transaction.rolled_back for transaction in created))


START_SHAPES = {
    "name": ("t.Start()\n", "__agent_start__(t).Start()\n"),
    "attribute_chain": (
        "self.tx.Start('x')\n",
        "__agent_start__(self.tx).Start('x')\n",
    ),
    "constructed": (
        "DB.Transaction(doc, 'a').Start()\n",
        "__agent_start__(DB.Transaction(doc, 'a')).Start()\n",
    ),
    "subscript": ("make()[0].Start()\n", "__agent_start__(make()[0]).Start()\n"),
    "parenthesized": ("(t).Start()\n", "__agent_start__((t)).Start()\n"),
    "after_keyword": (
        "def f():\n    return (t).Start()\n",
        "def f():\n    return __agent_start__((t)).Start()\n",
    ),
    "ternary": (
        "x = a if c else b.Start()\n",
        "x = a if c else __agent_start__(b).Start()\n",
    ),
    "chained": (
        "a.Start().Start()\n",
        "__agent_start__(__agent_start__(a).Start()).Start()\n",
    ),
    "spaced": ("t . Start ()\n", "__agent_start__(t) . Start ()\n"),
    "continued": (
        "x = t \\\n    .Start()\n",
        "x = __agent_start__(t) \\\n    .Start()\n",
    ),
    "multiline_object": (
        "(DB.Transaction(doc,\n    'x')).Start()\n",
        "__agent_start__((DB.Transaction(doc,\n    'x'))).Start()\n",
    ),
    "comprehension": (
        "s = [t.Start() for t in ts]\n",
        "s = [__agent_start__(t).Start() for t in ts]\n",
    ),
    "comparison": (
        "ok = t.Start() == DB.TransactionStatus.Started\n",
        "ok = __agent_start__(t).Start() == DB.TransactionStatus.Started\n",
    ),
    "not": ("ok = not t.Start()\n", "ok = not __agent_start__(t).Start()\n"),
    "lambda": ("f = lambda: t.Start()\n", "f = lambda: __agent_start__(t).Start()\n"),
    "argument": ("print(t.Start())\n", "print(__agent_start__(t).Start())\n"),
    "getattr_type": (
        "getattr(DB, 'Trans' + 'action')(doc, 'x').Start()\n",
        "__agent_start__(getattr(DB, 'Trans' + 'action')(doc, 'x')).Start()\n",
    ),
    "string_object": ("'a'.Start()\n", "__agent_start__('a').Start()\n"),
    "crlf": (
        "t.Start()\r\nu.Start()\r\n",
        "__agent_start__(t).Start()\r\n__agent_start__(u).Start()\r\n",
    ),
}


def _transaction_double(runner, created):
    class OpenTransaction(runner.DB.Transaction):
        def __init__(self, *args):
            self.started = False
            self.rolled_back = False
            created.append(self)

        def Start(self, *args):
            self.started = True

        def Commit(self):
            self.rolled_back = True

        def HasStarted(self):
            return self.started

        def HasEnded(self):
            return self.rolled_back

        def RollBack(self):
            self.rolled_back = True
            return "RolledBack"

    return OpenTransaction


class AgentRunnerStartRecorderTests(unittest.TestCase):
    """Recording transaction starts without a trace function."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def test_start_calls_are_wrapped_in_place(self):
        """Wrap only the object of each .Start( call and keep every line."""
        for name, (source, expected) in sorted(START_SHAPES.items()):
            with self.subTest(shape=name):
                rewritten, complete = self.runner._record_transaction_starts(source)
                self.assertEqual(expected, rewritten)
                self.assertTrue(complete)
                self.assertEqual(
                    len(self.runner._source_lines(source)),
                    len(self.runner._source_lines(rewritten)),
                )

    def test_source_without_start_is_left_alone(self):
        """A script that never calls Start needs no rewrite and no tracer."""
        source = "label = 'DB.Transaction'\nresult = [1, 2]\n"
        self.assertEqual((source, True), self.runner._record_transaction_starts(source))

    def test_starts_the_rewrite_cannot_see_are_reported(self):
        """Report a Start reached any way other than a direct call."""
        for source in (
            "getattr(t, 'Start')()\n",
            "start = t.Start\nstart()\n",
            "class A(object):\n    def Start(self):\n        pass\n",
            'from operator import methodcaller\nmethodcaller("Start")(t)\n',
        ):
            with self.subTest(source=source):
                self.assertFalse(self.runner._record_transaction_starts(source)[1])

    def test_unprovable_rewrites_fall_back_to_the_source(self):
        """Keep the source unchanged when the rewrite can't be checked."""
        with mock.patch.object(
            self.runner, "_primary_start", side_effect=lambda tokens, index: index
        ):
            source = "a.b.Start()\n"
            self.assertEqual(
                (source, False), self.runner._record_transaction_starts(source)
            )

    def test_start_hidden_in_one_string_token_falls_back(self):
        """IronPython 3.4 tokenizes an f-string, calls included, as one string."""
        source = "def helper():\n    msg = f'{t.Start()}'\nhelper()\n"
        tokens_without_the_call = list(
            self.runner._significant_tokens(
                "def helper():\n    msg = '...'\nhelper()\n"
            )
        )
        with mock.patch.object(
            self.runner, "_significant_tokens", return_value=tokens_without_the_call
        ):
            self.assertEqual(
                (source, False), self.runner._record_transaction_starts(source)
            )

    def test_start_only_in_text_needs_no_tracer(self):
        """A Start that is no call, as in a comment or a message, changes nothing."""
        source = "# Start here\nmessage = 'Start the work'\n"
        self.assertEqual((source, True), self.runner._record_transaction_starts(source))

    def _run(self, source, timeout_s=5, workspace=None):
        created = []
        errors = []
        traces = []
        OpenTransaction = _transaction_double(self.runner, created)
        doubles = types.ModuleType("start_doubles")
        doubles.OpenTransaction = OpenTransaction
        context = types.SimpleNamespace(
            Source=source,
            Workspace=workspace,
            TimeoutSeconds=timeout_s,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=lambda *args: None,
            SetOutput=lambda *args: None,
            SetError=lambda *args: errors.append(args[:2]),
        )
        with (
            mock.patch.dict(sys.modules, {"start_doubles": doubles}),
            mock.patch.object(self.runner.DB, "Transaction", OpenTransaction),
            mock.patch.object(sys, "settrace", wraps=sys.settrace) as settrace,
            mock.patch.object(self.runner, "_WATCHDOG_ESCALATE_SECONDS", 0.2),
        ):
            self.runner.run(context)
        traces = [call.args[0] for call in settrace.call_args_list if call.args[0]]
        return [error[0] for error in errors], created, traces

    def test_transactions_left_open_are_found_without_a_tracer(self):
        """The cases verified in Revit stay covered with no trace function."""
        prefix = "from start_doubles import OpenTransaction as T\n"
        sources = {
            "helper": "def change():\n    t = T()\n    t.Start()\nchange()\n",
            "factory": (
                "def make():\n    return T()\n"
                "def change():\n    t = make()\n    t.Start()\nchange()\n"
            ),
            "rebound": "def change():\n    t = T()\n    t.Start()\n    t = None\nchange()\n",
            "deleted": "def change():\n    t = T()\n    t.Start()\n    del t\nchange()\n",
            "getattr_type": (
                "def change():\n"
                "    t = getattr(DB, 'Trans' + 'action')(doc, 'x')\n"
                "    t.Start()\n"
                "change()\n"
            ),
            "unbound": "def change():\n    t = T()\n    DB.Transaction.Start(t)\nchange()\n",
            "comprehension": "def change():\n    [T().Start() for _ in range(2)]\nchange()\n",
        }
        for name, body in sorted(sources.items()):
            with self.subTest(case=name):
                errors, created, traces = self._run(prefix + body)
                self.assertEqual(["transaction_left_open"], errors)
                self.assertTrue(created)
                self.assertTrue(all(t.rolled_back for t in created if t.started))
                self.assertEqual([], traces)

    def test_timeout_in_a_helper_rolls_back_its_transaction(self):
        """A timeout inside a helper still rolls back what only it held."""
        errors, created, _ = self._run(
            "from start_doubles import OpenTransaction as T\n"
            "def change():\n"
            "    t = T()\n"
            "    t.Start()\n"
            "    t = None\n"
            "    while True:\n"
            "        pass\n"
            "change()\n",
            timeout_s=0.2,
        )
        self.assertEqual(["timeout"], errors)
        self.assertEqual(1, len(created))
        self.assertTrue(created[0].rolled_back)

    def test_committed_transactions_are_not_reported(self):
        """A transaction the script ends is neither reported nor touched."""
        errors, created, traces = self._run(
            "from start_doubles import OpenTransaction as T\n"
            "def change():\n    t = T()\n    t.Start()\n    t.Commit()\n"
            "change()\nresult = 1\n"
        )
        self.assertEqual([], errors)
        self.assertEqual(1, len(created))
        self.assertEqual([], traces)

    def _workspace(self, files):
        folder = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, folder, True)
        for name, body in files.items():
            path = os.path.join(folder, name)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as handle:
                handle.write(body)
        return folder

    def test_loops_in_workspace_modules_are_guarded_for_the_run(self):
        """A loop inside a workspace module or package stops at the deadline."""
        folder = self._workspace(
            {
                "spin.py": "def go():\n    while True:\n        pass\n",
                "pkg/__init__.py": "",
                "pkg/inner.py": "def go():\n    for _ in iter(int, 1):\n        pass\n",
            }
        )
        for source in (
            "import spin\nspin.go()\n",
            "from pkg import inner\ninner.go()\n",
        ):
            with self.subTest(source=source):
                started = time.time()
                with mock.patch.object(
                    self.runner, "_set_async_exc_function", lambda: None
                ):
                    errors, _, _ = self._run(source, timeout_s=0.3, workspace=folder)
                self.assertEqual(["timeout"], errors)
                self.assertLess(time.time() - started, 3)

    def test_workspace_module_does_not_shadow_an_earlier_path_entry(self):
        """A workspace module named like an earlier module loses; a unique one imports."""
        earlier = self._workspace({"shared_name.py": "SOURCE = 'earlier'\n"})
        workspace = self._workspace(
            {
                "shared_name.py": "SOURCE = 'workspace'\n",
                "unique_workspace_name.py": "SOURCE = 'workspace'\n",
            }
        )
        with (
            mock.patch.object(sys, "path", [earlier] + sys.path),
            mock.patch.dict(sys.modules),
        ):
            errors, _, _ = self._run(
                "import shared_name\nimport unique_workspace_name\n"
                "assert shared_name.SOURCE == 'earlier'\n"
                "assert unique_workspace_name.SOURCE == 'workspace'\n",
                workspace=workspace,
            )
        self.assertEqual([], errors)

    def test_workspace_module_does_not_shadow_a_zip_on_sys_path(self):
        """A module a ZIP entry provides wins over a workspace module of that name."""
        archive_folder = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, archive_folder, True)
        archive = os.path.join(archive_folder, "provider.zip")
        with zipfile.ZipFile(archive, "w") as handle:
            handle.writestr("zip_shadowed_name.py", "SOURCE = 'zip'\n")
        workspace = self._workspace(
            {
                "zip_shadowed_name.py": "SOURCE = 'workspace'\n",
                "zip_unique_name.py": "SOURCE = 'workspace'\n",
            }
        )
        with (
            mock.patch.object(sys, "path", [archive] + sys.path),
            mock.patch.dict(sys.modules),
        ):
            errors, _, _ = self._run(
                "import zip_shadowed_name\nimport zip_unique_name\n"
                "assert zip_shadowed_name.SOURCE == 'zip'\n"
                "assert zip_unique_name.SOURCE == 'workspace'\n",
                workspace=workspace,
            )
        self.assertEqual([], errors)

    def test_workspace_module_does_not_shadow_a_meta_path_finder(self):
        """A module another meta path finder provides wins over a workspace one."""

        class Provider(importlib.abc.MetaPathFinder, importlib.abc.Loader):
            def find_spec(self, fullname, path, target=None):
                if fullname != "finder_shadowed_name":
                    return None
                return importlib.machinery.ModuleSpec(fullname, self)

            def create_module(self, spec):
                return None

            def exec_module(self, module):
                module.SOURCE = "finder"

        workspace = self._workspace(
            {"finder_shadowed_name.py": "SOURCE = 'workspace'\n"}
        )
        with (
            mock.patch.object(sys, "meta_path", [Provider()] + sys.meta_path),
            mock.patch.dict(sys.modules),
        ):
            errors, _, _ = self._run(
                "import finder_shadowed_name\n"
                "assert finder_shadowed_name.SOURCE == 'finder'\n",
                workspace=workspace,
            )
        self.assertEqual([], errors)

    def test_provider_after_a_path_finder_still_wins_over_the_workspace(self):
        """A find_module-only finder placed after the path finder beats a workspace module."""

        class Legacy(object):
            def find_module(self, fullname, path=None):
                return self if fullname == "legacy_shadowed_name" else None

            def create_module(self, spec):
                return None

            def exec_module(self, module):
                module.SOURCE = "legacy"

            def load_module(self, fullname):
                module = types.ModuleType(fullname)
                module.SOURCE = "legacy"
                sys.modules[fullname] = module
                return module

        workspace = self._workspace(
            {
                "legacy_shadowed_name.py": "SOURCE = 'workspace'\n",
                "legacy_unique_name.py": "SOURCE = 'workspace'\n",
            }
        )
        with (
            mock.patch.object(sys, "meta_path", sys.meta_path + [Legacy()]),
            mock.patch.dict(sys.modules),
        ):
            errors, _, _ = self._run(
                "import legacy_shadowed_name\nimport legacy_unique_name\n"
                "assert legacy_shadowed_name.SOURCE == 'legacy'\n"
                "assert legacy_unique_name.SOURCE == 'workspace'\n",
                workspace=workspace,
            )
        self.assertEqual([], errors)

    def test_legacy_loader_is_delegated_only_outside_the_workspace(self):
        """A find_module loader for a workspace file stays guarded; a library one is delegated."""
        outside = self._workspace({"loader_outside_name.py": "SOURCE = 'outside'\n"})
        workspace = self._workspace(
            {
                "loader_inside_name.py": "SOURCE = 'inside'\n",
                "loader_outside_name.py": "SOURCE = 'workspace'\n",
            }
        )
        files = {
            "loader_inside_name": os.path.join(workspace, "loader_inside_name.py"),
            "loader_outside_name": os.path.join(outside, "loader_outside_name.py"),
        }

        class Legacy(object):
            def find_module(self, fullname, path=None):
                if fullname not in files:
                    return None
                return importlib.machinery.SourceFileLoader(fullname, files[fullname])

        with (
            mock.patch.object(sys, "meta_path", sys.meta_path + [Legacy()]),
            mock.patch.dict(sys.modules),
        ):
            errors, _, _ = self._run(
                "import loader_inside_name\nimport loader_outside_name\n"
                "assert loader_inside_name.SOURCE == 'inside'\n"
                "assert '__agent_tick__' in vars(loader_inside_name)\n"
                "assert loader_outside_name.SOURCE == 'outside'\n"
                "assert '__agent_tick__' not in vars(loader_outside_name)\n",
                workspace=workspace,
            )
        self.assertEqual([], errors)

    def test_workspace_already_early_on_sys_path_is_moved_behind_for_the_run(self):
        """A pre-existing early workspace entry loses to later entries, then returns."""
        earlier = self._workspace({"early_shadowed_name.py": "SOURCE = 'earlier'\n"})
        workspace = self._workspace(
            {
                "early_shadowed_name.py": "SOURCE = 'workspace'\n",
                "early_unique_name.py": "SOURCE = 'workspace'\n",
            }
        )
        original = [workspace, earlier] + sys.path
        patched = list(original)
        with (
            mock.patch.object(sys, "path", patched),
            mock.patch.dict(sys.modules),
        ):
            errors, _, _ = self._run(
                "import early_shadowed_name\nimport early_unique_name\n"
                "assert early_shadowed_name.SOURCE == 'earlier'\n"
                "assert early_unique_name.SOURCE == 'workspace'\n",
                workspace=workspace,
            )
            self.assertEqual(original, patched)
        self.assertEqual([], errors)

    def test_leaving_the_workspace_restores_its_place_after_the_preceding_entry(self):
        """The workspace entry returns after the entry that preceded it, not at its old index."""
        folder = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, folder, True)
        for edits, expected in (
            ([], ["A", folder, "B"]),
            ([("insert", 0, "X")], ["X", "A", folder, "B"]),
            ([("insert", 0, "X"), ("remove", "A")], ["X", "B", folder]),
            ([("remove", "A"), ("remove", "B")], [folder]),
        ):
            with self.subTest(edits=edits):
                patched = ["A", folder, "B"]
                with mock.patch.object(sys, "path", patched):
                    token = self.runner._enter_workspace(folder)
                    self.assertEqual(["A", "B", folder], patched)
                    for edit in edits:
                        if edit[0] == "insert":
                            patched.insert(edit[1], edit[2])
                        else:
                            patched.remove(edit[1])
                    self.runner._leave_workspace(folder, token)
                    self.assertEqual(expected, patched)

    def test_bare_folder_earlier_on_the_path_does_not_block_the_workspace(self):
        """A folder without __init__ is no module: the workspace module or package still imports."""
        earlier = self._workspace(
            {
                "bare_module_name/data.txt": "x",
                "bare_package_name/data.txt": "x",
                "real_package_name/__init__.py": "SOURCE = 'earlier'\n",
            }
        )
        workspace = self._workspace(
            {
                "bare_module_name.py": "SOURCE = 'workspace'\n",
                "bare_package_name/__init__.py": "SOURCE = 'workspace'\n",
                "real_package_name.py": "SOURCE = 'workspace'\n",
            }
        )
        with (
            mock.patch.object(sys, "path", [earlier] + sys.path),
            mock.patch.dict(sys.modules),
        ):
            errors, _, _ = self._run(
                "import bare_module_name\nimport bare_package_name\n"
                "import real_package_name\n"
                "assert bare_module_name.SOURCE == 'workspace'\n"
                "assert bare_package_name.SOURCE == 'workspace'\n"
                "assert real_package_name.SOURCE == 'earlier'\n",
                workspace=workspace,
            )
        self.assertEqual([], errors)

    def test_sys_path_order_still_picks_the_module(self):
        """A folder placed before the workspace keeps winning its imports."""
        workspace = self._workspace({"shared.py": "SOURCE = 'workspace'\n"})
        earlier = self._workspace({"shared.py": "SOURCE = 'earlier'\n"})
        errors, _, _ = self._run(
            "import sys\nsys.path.insert(0, {!r})\nimport shared\n"
            "assert shared.SOURCE == 'earlier'\n"
            "assert '__agent_tick__' not in vars(shared)\n".format(earlier),
            workspace=workspace,
        )
        self.assertEqual([], errors)

    def test_relative_sys_path_entries_to_the_workspace_are_guarded(self):
        """A relative path to the workspace still gets the loop guards."""
        parent = self._workspace({"inside/relmod.py": "VALUE = 1\n"})
        self.addCleanup(os.chdir, os.getcwd())
        os.chdir(parent)
        errors, _, _ = self._run(
            "import sys\nsys.path.insert(0, 'inside')\nimport relmod\n"
            "assert '__agent_tick__' in vars(relmod)\n",
            workspace=os.path.join(parent, "inside"),
        )
        self.assertEqual([], errors)

    def test_library_folders_inside_the_workspace_stay_unguarded(self):
        """A library under the workspace is never rewritten by the hook."""
        folder = self._workspace({"lib/libmod.py": "VALUE = 1\n"})
        library = os.path.join(folder, "lib")
        with mock.patch.object(self.runner, "_PYREVITLIB_PATH", library):
            errors, _, _ = self._run(
                "import sys\nsys.path.append({!r})\nimport libmod\n"
                "assert '__agent_tick__' not in vars(libmod)\n".format(library),
                workspace=folder,
            )
        self.assertEqual([], errors)

    def test_a_workspace_module_that_cannot_be_rewritten_is_line_checked(self):
        """The deadline is still enforced inside an unrewritable module."""
        folder = self._workspace(
            {"stubborn.py": "def spin():\n    while lambda: True:\n        pass\n"}
        )
        started = time.time()
        with mock.patch.object(self.runner, "_set_async_exc_function", lambda: None):
            errors, _, _ = self._run(
                "import stubborn\nstubborn.spin()\n", timeout_s=0.3, workspace=folder
            )
        self.assertEqual(["timeout"], errors)
        self.assertLess(time.time() - started, 3)

    def test_workspace_packages_can_read_their_data_files(self):
        """pkgutil.get_data still returns a workspace package's resource."""
        folder = self._workspace(
            {"datapkg/__init__.py": "", "datapkg/settings.json": "{}"}
        )
        errors, _, _ = self._run(
            "import pkgutil, datapkg\n"
            "assert pkgutil.get_data('datapkg', 'settings.json') == b'{}'\n",
            workspace=folder,
        )
        self.assertEqual([], errors)

    def test_non_string_sys_path_entries_do_not_break_imports(self):
        """An empty or bytes sys.path entry is skipped by the hook.

        Note:
            A ``None`` entry takes the same falsy branch as the empty one, but
            coverage.py raises on ``None`` in ``sys.path`` while measuring.
        """
        folder = self._workspace({"quiet.py": "VALUE = 1\n"})
        saved_path = list(sys.path)
        self.addCleanup(lambda: sys.path.__setitem__(slice(None), saved_path))
        errors, _, _ = self._run(
            "import sys\nsys.path.insert(0, '')\nsys.path.insert(0, b'x')\n"
            "import quiet, colorsys\n",
            workspace=folder,
        )
        self.assertEqual([], errors)

    def test_bare_except_in_a_workspace_module_is_narrowed(self):
        """Workspace handlers are narrowed like the script's own."""
        folder = self._workspace(
            {
                "swallow.py": "def go():\n    try:\n        raise BaseException()\n"
                "    except:\n        return 'swallowed'\n"
            }
        )
        errors, _, _ = self._run("import swallow\nswallow.go()\n", workspace=folder)
        self.assertEqual(["BaseException"], errors)

    def test_workspace_source_honours_its_encoding_cookie(self):
        """A latin-1 workspace module with a cookie imports intact."""
        folder = self._workspace({})
        with open(os.path.join(folder, "latin.py"), "wb") as handle:
            handle.write(b"# -*- coding: latin-1 -*-\nNAME = '\xe9'\n")
        errors, _, _ = self._run(
            "import latin\nassert latin.NAME == '\xe9'\n", workspace=folder
        )
        self.assertEqual([], errors)

    def test_the_pep302_protocol_loads_a_guarded_module(self):
        """find_module and load_module, used by IronPython 2.7, work too."""
        folder = self._workspace({"old.py": "VALUE = 7\n"})
        guards = {"__agent_tick__": lambda: True, "__agent_loop__": iter}
        hook = self.runner._WorkspaceLoopGuard(folder, guards)
        sys.path.insert(0, folder)
        self.addCleanup(sys.path.remove, folder)
        self.addCleanup(sys.modules.pop, "old", None)
        self.assertIs(hook, hook.find_module("old"))
        module = hook.load_module("old")
        self.assertEqual(7, module.VALUE)
        self.assertIs(guards["__agent_tick__"], module.__agent_tick__)
        self.assertIsNone(hook.find_module("json"))

    def test_reload_reuses_the_module_and_keeps_it_when_the_new_source_fails(self):
        """A reload runs in the existing module; only a first load that fails is removed."""
        folder = self._workspace({"again.py": "VALUE = 1\n"})
        guards = {"__agent_tick__": lambda: True, "__agent_loop__": iter}
        hook = self.runner._WorkspaceLoopGuard(folder, guards)
        sys.path.insert(0, folder)
        self.addCleanup(sys.path.remove, folder)
        self.addCleanup(sys.modules.pop, "again", None)
        sys.modules.pop("again", None)
        first = hook.load_module("again")
        with open(os.path.join(folder, "again.py"), "w") as handle:
            handle.write("VALUE = 2\n")
        self.assertIs(first, hook.load_module("again"))
        self.assertEqual(2, first.VALUE)
        with open(os.path.join(folder, "again.py"), "w") as handle:
            handle.write("raise RuntimeError('broken')\n")
        with self.assertRaises(RuntimeError):
            hook.load_module("again")
        self.assertIs(first, sys.modules.get("again"))

    def test_a_failed_first_load_leaves_no_module_behind(self):
        """A module that raises while it is first imported is not left in sys.modules."""
        folder = self._workspace({"broken.py": "raise RuntimeError('broken')\n"})
        guards = {"__agent_tick__": lambda: True, "__agent_loop__": iter}
        hook = self.runner._WorkspaceLoopGuard(folder, guards)
        sys.path.insert(0, folder)
        self.addCleanup(sys.path.remove, folder)
        self.addCleanup(sys.modules.pop, "broken", None)
        sys.modules.pop("broken", None)
        with self.assertRaises(RuntimeError):
            hook.load_module("broken")
        self.assertNotIn("broken", sys.modules)

    def test_runtime_compiled_workspace_code_turns_on_line_checks(self):
        """On IronPython, a workspace module with exec asks for per-line deadline checks."""
        folder = self._workspace(
            {"dyn.py": "def go(code):\n    exec(code)\n", "plain.py": "VALUE = 1\n"}
        )
        guards = {"__agent_tick__": lambda: True, "__agent_loop__": iter}
        sys.path.insert(0, folder)
        self.addCleanup(sys.path.remove, folder)
        for name in ("dyn", "plain"):
            self.addCleanup(sys.modules.pop, name, None)
        for implementation, module, expected in (
            ("ironpython", "dyn", 1),
            ("ironpython", "plain", 0),
            ("cpython", "dyn", 0),
        ):
            calls = []
            hook = self.runner._WorkspaceLoopGuard(
                folder, guards, lambda: calls.append(1)
            )
            sys.modules.pop(module, None)
            self.assertIs(hook, hook.find_module(module))
            with mock.patch.object(
                self.runner, "_implementation", return_value=implementation
            ):
                hook.load_module(module)
            self.assertEqual(expected, len(calls), (implementation, module))

    def test_the_workspace_hook_is_removed_after_the_run(self):
        """The import hook never outlives the run that installed it."""
        folder = self._workspace({"quiet.py": "VALUE = 1\n"})
        before = list(sys.meta_path)
        self._run("import quiet\nresult = quiet.VALUE\n", workspace=folder)
        self.assertEqual(before, sys.meta_path)

    def test_modules_outside_the_workspace_stay_unguarded(self):
        """Only workspace code is rewritten; other imports are untouched."""
        folder = self._workspace({"quiet.py": "VALUE = 1\n"})
        errors, _, _ = self._run(
            "import quiet, json\nassert '__agent_tick__' not in vars(json)\n"
            "assert '__agent_tick__' in vars(quiet)\n",
            workspace=folder,
        )
        self.assertEqual([], errors)

    def test_workspace_and_indirect_starts_keep_the_tracer(self):
        """Starts the rewrite can't see still get the trace function."""
        source = "from start_doubles import OpenTransaction as T\nresult = 1\n"
        self.assertNotEqual([], self._run(source, workspace=os.getcwd())[2])
        indirect = (
            "from start_doubles import OpenTransaction as T\n"
            "def change():\n    t = T()\n    getattr(t, 'Start')()\n    t = None\n"
            "change()\n"
        )
        errors, created, traces = self._run(indirect)
        self.assertNotEqual([], traces)
        self.assertEqual(["transaction_left_open"], errors)


class AgentRunnerTracebackTests(unittest.TestCase):
    """Reported tracebacks show the script, not the runner."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def _run(self, source, timeout_s=5):
        errors = []
        context = types.SimpleNamespace(
            Source=source,
            Workspace=None,
            TimeoutSeconds=timeout_s,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=lambda *args: None,
            SetOutput=lambda *args: None,
            SetError=lambda *args: errors.append(args),
        )
        with mock.patch.object(self.runner, "_WATCHDOG_ESCALATE_SECONDS", 0.2):
            self.runner.run(context)
        self.assertEqual(1, len(errors))
        return errors[0]

    def _script_lines(self, text):
        return [
            int(match)
            for match in re.findall(r'File "<agent-script>", line (\d+)', text)
        ]

    def test_timeout_traceback_ends_at_the_script_line(self):
        """A timeout names the script's frames only, ending in the running loop."""
        source = "def spin():\n    while True:\n        pass\nspin()\n"
        error_type, _, text = self._run(source, timeout_s=0.2)
        self.assertEqual("timeout", error_type)
        self.assertNotIn(RUNNER_PATH, text)
        self.assertNotIn("_runner.py", text)
        lines = self._script_lines(text)
        self.assertEqual(4, lines[0])
        self.assertIn(lines[-1], (2, 3))

    def test_guard_raised_timeout_points_at_the_loop_header(self):
        """A timeout raised inside __agent_tick__ reports the while line."""
        state = {"timed_out": True}
        tick, loop = self.runner._loop_guards(5, state, {})
        code, _, _ = self.runner._compile_source("x = 1\nwhile x:\n    x = 2\n", True)
        try:
            exec(code, {"__agent_tick__": tick, "__agent_loop__": loop})
        except self.runner.RunTimedOut:
            text = self.runner._format_script_traceback()
        else:
            self.fail("The guard did not raise")
        self.assertNotIn("_runner.py", text)
        self.assertNotIn("in agent_tick", text)
        self.assertEqual([2], self._script_lines(text))
        self.assertTrue(text.startswith("Traceback (most recent call last):\n"))
        self.assertTrue(text.rstrip().endswith("RunTimedOut: 5"))

    def test_timeout_noticed_after_the_script_ends_names_the_blocking_call(self):
        """A limit passed inside one uninterruptible call says so, with no bare traceback."""
        with mock.patch.object(
            self.runner, "_set_async_exc_function", return_value=None
        ):
            error_type, message, text = self._run(
                "import time\ntime.sleep(0.4)\n", timeout_s=0.2
            )
        self.assertEqual("timeout", error_type)
        self.assertIn("could not be interrupted", message)
        self.assertEqual("", text)

    def test_timeout_injected_while_converting_the_result_is_not_an_interruption(self):
        """A limit passed after the script ended gets the late message on CPython too."""
        convert = self.runner._to_jsonable

        def slow_convert(value):
            ends = time.time() + 0.6
            while time.time() < ends:
                pass
            return convert(value)

        source = "class Slow(object):\n    pass\nresult = [Slow()]\n"
        with mock.patch.object(self.runner, "_to_jsonable", slow_convert):
            error_type, message, text = self._run(source, timeout_s=0.2)
        self.assertEqual("timeout", error_type)
        self.assertIn("could not be interrupted", message)
        self.assertEqual("", text)

    def test_swallowed_timeout_does_not_blame_an_uninterruptible_call(self):
        """A loop whose timeout an aliased handler swallowed is not called uninterruptible."""
        source = "B = BaseException\ntry:\n    while True:\n        pass\nexcept B:\n    pass\n"
        without_injection = mock.patch.object(
            self.runner, "_set_async_exc_function", return_value=None
        )
        for engine in (without_injection, contextlib.nullcontext()):
            with self.subTest(engine=engine), engine:
                error_type, message, text = self._run(source, timeout_s=0.2)
                self.assertEqual("timeout", error_type)
                self.assertNotIn("could not be interrupted", message)
                self.assertEqual("", text)

    def test_a_timeout_raised_in_runner_code_is_not_an_interruption(self):
        """Only a script frame the tracer stops marks the run as interrupted."""
        for filename, interrupted in (
            (self.runner._RUNNER_FILENAME, False),
            (self.runner.SOURCE_NAME, True),
        ):
            state = {"timed_out": True, "interrupted": False, "check_lines": False}
            trace = self.runner._execution_tracer(5, state, {}, True, False)
            code = types.SimpleNamespace(co_filename=filename, co_name="f", co_flags=0)
            frame = types.SimpleNamespace(f_code=code)
            with mock.patch.object(self.runner, "_track_stack_transactions"):
                with self.assertRaises(self.runner.RunTimedOut):
                    trace(frame, "call", None)(frame, "line", None)
            self.assertEqual(interrupted, state["interrupted"], filename)

    def test_error_traceback_keeps_the_script_frames(self):
        """A script error still names each script frame and the error."""
        source = "def fail():\n    raise ValueError('boom')\nfail()\n"
        error_type, _, text = self._run(source)
        self.assertEqual("ValueError", error_type)
        self.assertNotIn("_runner.py", text)
        self.assertEqual([3, 2], self._script_lines(text))
        self.assertIn("ValueError: boom", text)

    def test_chained_exceptions_drop_runner_frames_too(self):
        """Frames of the runner are dropped from every exception in the chain."""
        source = (
            "x = 1\n"
            "def spin():\n"
            "    try:\n"
            "        while x:\n"
            "            pass\n"
            "    finally:\n"
            "        raise ValueError('after')\n"
            "spin()\n"
        )
        tick, loop = self.runner._loop_guards(5, {"timed_out": True}, {})
        code, _, _ = self.runner._compile_source(source, True)
        try:
            exec(code, {"__agent_tick__": tick, "__agent_loop__": loop})
        except ValueError:
            text = self.runner._format_script_traceback()
        else:
            self.fail("The script did not raise")
        self.assertNotIn("_runner.py", text)
        self.assertIn("RunTimedOut", text)
        self.assertEqual([4, 8, 7], self._script_lines(text))


TRACED_LIMIT_SOURCE = """import sys
start = getattr(sys, 'Start', None)
result = sys.getrecursionlimit()
"""
UNTRACED_LIMIT_SOURCE = """import sys
result = sys.getrecursionlimit()
"""
RAISED_LIMIT_SOURCE = """import sys
start = getattr(sys, 'Start', None)
sys.setrecursionlimit(1000)
def limit():
    return sys.getrecursionlimit()
result = limit()
"""


class AgentRunnerTracedRecursionTests(unittest.TestCase):
    """Traced IronPython runs get a lower recursion limit (issue #3918)."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def _context(self, source, results, errors):
        return types.SimpleNamespace(
            Source=source,
            Workspace=None,
            TimeoutSeconds=5,
            Reckless=False,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=results.append,
            SetOutput=lambda *args: None,
            SetError=lambda *args: errors.append(args),
        )

    def _limit_seen(self, source, implementation):
        errors = []
        results = []
        before = sys.getrecursionlimit()
        with mock.patch.object(
            self.runner, "_implementation", return_value=implementation
        ):
            self.runner.run(self._context(source, results, errors))
        self.assertEqual([], errors)
        self.assertEqual(before, sys.getrecursionlimit())
        return int(results[0])

    def test_traced_ironpython_run_uses_the_lower_limit(self):
        """A run with a trace function sees the traced limit, then gets the old one back."""
        self.assertEqual(
            self.runner.IRONPYTHON_TRACED_RECURSION_LIMIT,
            self._limit_seen(TRACED_LIMIT_SOURCE, "ironpython"),
        )

    def test_traced_ironpython_run_cannot_raise_its_limit(self):
        """A script that raises its limit while traced is held at the traced limit."""
        self.assertEqual(
            self.runner.IRONPYTHON_TRACED_RECURSION_LIMIT,
            self._limit_seen(RAISED_LIMIT_SOURCE, "ironpython"),
        )

    def test_limit_is_restored_when_tracing_fails_to_start(self):
        """A failing settrace still gives the engine its old limit back."""
        errors = []
        before = sys.getrecursionlimit()
        real_settrace = sys.settrace
        self.addCleanup(real_settrace, sys.gettrace())

        def refuse_tracers(tracer):
            if tracer is not None:
                raise RuntimeError("no tracing")
            real_settrace(tracer)

        with (
            mock.patch.object(
                self.runner, "_implementation", return_value="ironpython"
            ),
            mock.patch.object(sys, "settrace", side_effect=refuse_tracers),
        ):
            self.runner.run(self._context(TRACED_LIMIT_SOURCE, [], errors))
        self.assertEqual(["RuntimeError"], [error[0] for error in errors])
        self.assertEqual(before, sys.getrecursionlimit())

    def test_a_nested_run_gives_the_caller_its_trace_function_back(self):
        """An inner run restores the outer run's tracer instead of clearing it."""
        previous = sys.gettrace()
        self.addCleanup(sys.settrace, previous)

        def outer_tracer(frame, event, arg):
            return None

        results = []
        errors = []
        sys.settrace(outer_tracer)
        with mock.patch.object(
            self.runner, "_implementation", return_value="ironpython"
        ):
            self.runner.run(self._context(TRACED_LIMIT_SOURCE, results, errors))
        restored = sys.gettrace()
        sys.settrace(previous)
        self.assertEqual([], errors)
        self.assertEqual(1, len(results))
        self.assertIs(outer_tracer, restored)

    def test_untraced_ironpython_run_keeps_the_engine_limit(self):
        """Without a trace function the engine's own limit applies."""
        self.assertEqual(
            sys.getrecursionlimit(),
            self._limit_seen(UNTRACED_LIMIT_SOURCE, "ironpython"),
        )

    def test_traced_cpython_run_keeps_the_engine_limit(self):
        """CPython frames don't grow under tracing, so its limit is left alone."""
        self.assertEqual(
            sys.getrecursionlimit(),
            self._limit_seen(TRACED_LIMIT_SOURCE, "cpython"),
        )


class AgentRunnerOutputTests(unittest.TestCase):
    """Printed output is capped while the script runs (issue #3922)."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def test_output_is_capped_while_printing(self):
        """Keep one character past the host cap so it still reports truncation."""
        outputs = []
        context = types.SimpleNamespace(
            Source="import sys\nfor _ in range(200):\n    print('x' * 4096)\n"
            "sys.stderr.write('tail')\nresult = 1\n",
            Workspace=None,
            TimeoutSeconds=5,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=lambda *args: None,
            SetOutput=outputs.append,
            SetOutputGap=lambda text: None,
            SetError=lambda *args: self.fail(args),
        )
        self.runner.run(context)
        self.assertEqual([self.runner._MAX_OUTPUT_CHARS + 1], [len(o) for o in outputs])
        self.assertEqual(64 * 1024, self.runner._MAX_OUTPUT_CHARS)
        self.assertTrue(outputs[0].startswith("xxxx"))
        self.assertTrue(outputs[0].endswith("x\ntail"))

    @pytest.mark.regression
    def test_long_output_keeps_its_start_and_its_end(self):
        """Issue #4548: the verdict a script prints last is not lost."""
        captured = self.runner._CappedOutput(4, 6)
        captured.write("head")
        for _ in range(100):
            captured.write("middle")
        captured.write("end")
        self.assertEqual("headdleend", captured.getvalue())

    @pytest.mark.regression
    def test_truncate_over_a_dropped_middle_still_reports_it(self):
        """Issue #4548: output shrunk below the host's cap does not hide its gap."""
        outputs, gaps = [], []
        context = types.SimpleNamespace(
            Source="import sys\nsys.stdout.write('x' * 100000)\n"
            "sys.stdout.truncate(40000)\n",
            Workspace=None,
            TimeoutSeconds=5,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=lambda *args: None,
            SetOutput=outputs.append,
            SetOutputGap=gaps.append,
            SetError=lambda *args: self.fail(args),
        )
        self.runner.run(context)
        self.assertEqual([40000], [len(o) for o in outputs])
        self.assertEqual(["x" * (32 * 1024)], gaps)

    def test_a_gap_is_reported_only_while_text_is_missing(self):
        """A truncate that cuts in front of the dropped middle removes the gap."""
        for written, size, before in (
            ("abcyz", None, None),
            ("abcxyz", None, "abc"),
            ("abcxyz", 4, "abc"),
            ("abcxyz", 3, None),
            ("abcxyz", 0, None),
        ):
            captured = self.runner._CappedOutput(3, 2)
            captured.write(written)
            captured.truncate(size)
            self.assertEqual(before, captured.text_before_gap(), (written, size))

    def test_one_long_write_fills_both_ends(self):
        """A single write past both limits is split between them."""
        captured = self.runner._CappedOutput(3, 3)
        captured.write("abcdefghij")
        self.assertEqual("abchij", captured.getvalue())

    def test_output_within_the_limits_is_whole(self):
        """Nothing is dropped while head and tail together hold it."""
        captured = self.runner._CappedOutput(3, 4)
        captured.writelines(["ab", "cd", "efg"])
        self.assertEqual("abcdefg", captured.getvalue())

    def test_the_tail_stays_bounded(self):
        """Printing without limit does not accumulate the dropped middle."""
        captured = self.runner._CappedOutput(5, 50)
        for index in range(10000):
            captured.write(str(index))
        self.assertLessEqual(captured._tail_length, 60)
        self.assertEqual(55, len(captured.getvalue()))

    def test_writes_past_the_cap_are_dropped(self):
        """Without a tail, print and writelines both stop at the head."""
        captured = self.runner._CappedOutput(10)
        print("abc", file=captured)
        captured.writelines(["de", "fghijkl"])
        self.assertEqual("abc\ndefghi", captured.getvalue())

    def test_writelines_goes_through_the_capped_write(self):
        """IronPython 3.4's StringIO.writelines skips an overridden write."""
        self.assertIn("writelines", vars(self.runner._CappedOutput))
        captured = self.runner._CappedOutput(10)
        written = []
        real_write = captured.write
        captured.write = lambda text: written.append(text) or real_write(text)
        captured.writelines(line for line in ["ab", "cd"])
        self.assertEqual(["ab", "cd"], written)
        self.assertEqual("abcd", captured.getvalue())

    def test_writelines_keeps_the_cap_and_partial_lines(self):
        """Lines go through write, so a line straddling the cap is cut."""
        captured = self.runner._CappedOutput(5)
        captured.writelines(iter(["ab", "cd", "efgh", "ij"]))
        self.assertEqual("abcde", captured.getvalue())

    def test_the_cap_is_not_given_back_by_truncate(self):
        """Truncating after the cap was reached still drops later writes."""
        captured = self.runner._CappedOutput(3, 2)
        captured.write("abcdef")
        captured.truncate(0)
        captured.write("xyz")
        self.assertEqual("yz", captured.getvalue())

    def test_truncate_keeps_the_tail_the_size_reaches(self):
        """The size applies to the head and tail together."""
        for size, kept in ((None, "abcyz"), (5, "abcyz"), (4, "abcy"), (2, "ab")):
            captured = self.runner._CappedOutput(3, 2)
            captured.write("abcxyz")
            captured.truncate(size)
            self.assertEqual(kept, captured.getvalue(), size)

    def test_a_refused_truncate_keeps_the_output(self):
        """A size the stream rejects changes nothing."""
        captured = self.runner._CappedOutput(3, 2)
        captured.write("abcxyz")
        with self.assertRaises(ValueError):
            captured.truncate(-1)
        self.assertEqual("abcyz", captured.getvalue())

    def test_truncate_does_not_deadlock_on_a_base_that_reads_itself(self):
        """IronPython 2.7's StringIO.truncate calls the overridden getvalue."""
        real = self.runner.StringIO

        class SelfReadingStringIO(object):
            tell = real.tell
            seek = real.seek
            write = real.write
            getvalue = real.getvalue

            @staticmethod
            def truncate(stream, size):
                head = stream.getvalue()[:size]
                real.truncate(stream, size)
                return head

        captured = self.runner._CappedOutput(3, 2)
        with mock.patch.object(self.runner, "StringIO", SelfReadingStringIO):
            captured.write("abcxyz")
            worker = threading.Thread(target=captured.truncate, args=(4,))
            worker.daemon = True
            worker.start()
            worker.join(5)
            self.assertFalse(worker.is_alive())
        self.assertEqual("abcy", captured.getvalue())

    def test_a_seek_cannot_grow_the_output_past_the_cap(self):
        """Writes after a seek append, so no padded gap bypasses the cap."""
        captured = self.runner._CappedOutput(10)
        captured.write("abc")
        captured.seek(1000000)
        captured.write("de")
        captured.seek(0)
        captured.write("fg")
        self.assertEqual("abcdefg", captured.getvalue())

    def test_appends_do_not_seek_while_the_cursor_is_at_the_end(self):
        """IronPython 2.7's StringIO joins its buffer on every seek."""
        real = self.runner.StringIO
        seeks = []

        class CountingStringIO(object):
            tell = real.tell
            write = real.write

            @staticmethod
            def seek(stream, *args):
                seeks.append(args)
                return real.seek(stream, *args)

        captured = self.runner._CappedOutput(100)
        with mock.patch.object(self.runner, "StringIO", CountingStringIO):
            for _ in range(5):
                captured.write("x")
        self.assertEqual([], seeks)
        self.assertEqual("xxxxx", captured.getvalue())

    def test_writes_after_a_truncate_leave_no_gap(self):
        """Truncating the stream moves the end the next write appends at."""
        captured = self.runner._CappedOutput(100)
        captured.write("hello world")
        captured.truncate(0)
        captured.seek(0)
        captured.write("abc")
        self.assertEqual("abc", captured.getvalue())

    def test_a_second_writer_waits_for_the_first(self):
        """Script threads share one buffer for stdout and stderr."""
        real = self.runner.StringIO
        inside = threading.Event()
        release = threading.Event()
        entered = []

        class GatedStringIO(object):
            tell = real.tell
            seek = real.seek

            @staticmethod
            def write(stream, text):
                entered.append(text)
                if text == "first":
                    inside.set()
                    release.wait(5)
                return real.write(stream, text)

        captured = self.runner._CappedOutput(100)
        with mock.patch.object(self.runner, "StringIO", GatedStringIO):
            first = threading.Thread(target=captured.write, args=("first",))
            second = threading.Thread(target=captured.write, args=("second",))
            first.start()
            self.assertTrue(inside.wait(5))
            second.start()
            second.join(0.3)
            entered_while_held = list(entered)
            release.set()
            first.join(5)
            second.join(5)
        self.assertFalse(first.is_alive() or second.is_alive())
        self.assertEqual(["first"], entered_while_held)
        self.assertEqual("firstsecond", captured.getvalue())

    def test_non_text_is_written_as_text_on_python_two(self):
        """IronPython 2.7 scripts may write any object, as StringIO allowed."""
        captured = self.runner._CappedOutput(10)
        with mock.patch.object(self.runner, "PY2", True):
            captured.write(12345)
        self.assertEqual("12345", captured.getvalue())


class AgentRunnerSourceTests(unittest.TestCase):
    """Constraints on the runner file itself."""

    def test_runner_source_is_ascii_for_ironpython_two(self):
        """IronPython 2.7 refuses a non-ASCII module without a coding line."""
        with open(RUNNER_PATH, "rb") as runner_file:
            source = runner_file.read()
        offending = [
            number
            for number, line in enumerate(source.splitlines(), 1)
            if any(byte > 127 for byte in line)
        ]
        self.assertEqual([], offending)


class AgentRunnerWorkspaceTests(unittest.TestCase):
    """Which modules a workspace unloads from the shared engine."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def _unloaded(self, workspace, libraries, files):
        modules = {
            name: types.SimpleNamespace(__file__=file) for name, file in files.items()
        }
        with (
            mock.patch.object(self.runner, "_LIBRARY_PATHS", libraries),
            mock.patch.dict(sys.modules, modules),
        ):
            self.runner._unload_modules_under(workspace)
            return sorted(name for name in modules if name not in sys.modules)

    def test_workspace_modules_are_unloaded(self):
        """A module imported from the workspace is dropped so the next run re-imports it."""
        workspace = os.path.abspath("work")
        unloaded = self._unloaded(
            workspace,
            [workspace],
            {
                "house_ws": os.path.join(workspace, "house.py"),
                "tool_ws": os.path.join(workspace, "tool.pyw"),
            },
        )
        self.assertEqual(["house_ws", "tool_ws"], unloaded)

    def test_library_folders_inside_the_workspace_stay_loaded(self):
        """A drive-root workspace doesn't unload the stdlib or pyrevitlib."""
        root = os.path.abspath(os.sep)
        stdlib = os.path.join(root, "python", "Lib")
        library = os.path.join(root, "pyRevit", "pyrevitlib")
        unloaded = self._unloaded(
            root,
            [root, stdlib, library],
            {
                "json_ws": os.path.join(stdlib, "json", "__init__.py"),
                "pyrevit_ws": os.path.join(library, "pyrevit", "__init__.py"),
                "scratch_ws": os.path.join(root, "scratch.py"),
            },
        )
        self.assertEqual(["scratch_ws"], unloaded)

    def test_pyrevitlib_as_the_workspace_stays_loaded(self):
        """A workspace that is pyrevitlib itself doesn't unload pyrevit or the runner."""
        library = os.path.dirname(os.path.dirname(os.path.dirname(RUNNER_PATH)))
        unloaded = self._unloaded(
            library,
            [library],
            {
                "pyrevit_ws": os.path.join(library, "pyrevit", "__init__.py"),
                "runner_ws": RUNNER_PATH,
            },
        )
        self.assertEqual([], unloaded)

    def test_helper_folders_the_agent_adds_to_sys_path_are_reloaded(self):
        """A workspace subfolder on sys.path that isn't a library folder is still unloaded."""
        workspace = os.path.abspath("work")
        helpers = os.path.join(workspace, "helpers")
        with mock.patch.object(sys, "path", [workspace, helpers]):
            unloaded = self._unloaded(
                workspace,
                [],
                {"helper_ws": os.path.join(helpers, "helper.py")},
            )
        self.assertEqual(["helper_ws"], unloaded)

    def test_modules_without_an_absolute_python_source_stay_loaded(self):
        """Relative stdlib paths, assembly names and .NET modules are never unloaded."""
        root = os.path.abspath(os.sep)
        unloaded = self._unloaded(
            root,
            [root],
            {
                "abc_ws": "abc.py",
                "revitapi_ws": "RevitAPI, Version=26.0.0.0, Culture=neutral",
                "clr_ws": "unknown",
                "autodesk_ws": os.path.join(
                    root, "Program Files", "Autodesk", "RevitAPI.dll"
                ),
                "scratch_ws": os.path.join(root, "scratch.py"),
            },
        )
        self.assertEqual(["scratch_ws"], unloaded)

    def test_namespace_packages_in_the_workspace_are_unloaded(self):
        """Packages without __init__.py, nested too, have no __file__ but are unloaded (#3949)."""
        workspace = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, workspace)
        os.makedirs(os.path.join(workspace, "nspkg_ws", "inner"))
        with open(
            os.path.join(workspace, "nspkg_ws", "inner", "part.py"), "w"
        ) as handle:
            handle.write("VALUE = 1\n")
        with (
            mock.patch.object(self.runner, "_LIBRARY_PATHS", []),
            mock.patch.object(sys, "path", [workspace] + sys.path),
            mock.patch.dict(sys.modules),
        ):
            importlib.import_module("nspkg_ws.inner.part")
            self.assertIsNone(getattr(sys.modules["nspkg_ws"], "__file__", None))
            self.runner._unload_modules_under(workspace)
            for name in ("nspkg_ws", "nspkg_ws.inner", "nspkg_ws.inner.part"):
                self.assertIsNone(sys.modules.get(name), name)

    def test_namespace_packages_outside_the_workspace_stay_loaded(self):
        """A namespace package with any portion outside the workspace stays loaded."""
        workspace = os.path.abspath("work")
        outside = os.path.abspath("elsewhere")
        package = types.SimpleNamespace(
            __file__=None,
            __path__=[os.path.join(workspace, "ns"), os.path.join(outside, "ns")],
        )
        with (
            mock.patch.object(self.runner, "_LIBRARY_PATHS", []),
            mock.patch.dict(sys.modules, {"split_ns_ws": package}),
        ):
            self.runner._unload_modules_under(workspace)
            self.assertIn("split_ns_ws", sys.modules)


if __name__ == "__main__":
    unittest.main()
