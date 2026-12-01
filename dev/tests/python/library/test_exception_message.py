"""Check coreutils.get_exception_message without Revit (regression for #4182)."""

import ast
from pathlib import Path
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

COREUTILS = (
    Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/coreutils/__init__.py"
)


def _load_get_exception_message(safe_strtype=str):
    tree = ast.parse(COREUTILS.read_text(encoding="utf-8"))
    nodes = [
        n
        for n in tree.body
        if isinstance(n, ast.FunctionDef)
        and n.name
        in ("_is_dotnet_exception", "_dotnet_message", "get_exception_message")
    ]
    namespace = {"safe_strtype": safe_strtype}
    exec(
        compile(ast.Module(body=nodes, type_ignores=[]), str(COREUTILS), "exec"),
        namespace,
    )
    return namespace["get_exception_message"]


class _DotNetType:
    def __init__(self, name):
        self.Name = name


class _DotNetException(Exception):
    Message = "Printer not found"

    def GetType(self):
        return _DotNetType(type(self).__name__)

    def __str__(self):
        return "System.Exception: {}\n   at Foo.Bar()\n   at Baz.Qux()".format(
            self.Message
        )


@pytest.mark.regression
class GetExceptionMessageTests(unittest.TestCase):
    def setUp(self):
        self.get_exception_message = _load_get_exception_message()

    def test_dotnet_exception_returns_message_without_trace(self):
        message = self.get_exception_message(_DotNetException())
        self.assertEqual(message, "Printer not found")
        self.assertNotIn("at Foo.Bar", message)

    def test_python_exception_returns_str(self):
        self.assertEqual(
            self.get_exception_message(ValueError("bad value")), "bad value"
        )

    def test_dotnet_exception_with_empty_message_returns_type_name(self):
        ex = _DotNetException()
        ex.Message = ""
        self.assertEqual(self.get_exception_message(ex), "_DotNetException")

    def test_dotnet_exception_with_none_message_returns_type_name(self):
        ex = _DotNetException()
        ex.Message = None
        self.assertEqual(self.get_exception_message(ex), "_DotNetException")

    def test_inner_exception_message_is_appended(self):
        ex = _DotNetException()
        ex.Message = "Exception has been thrown by the target of an invocation."
        ex.InnerException = _DotNetException()
        self.assertEqual(
            self.get_exception_message(ex),
            "Exception has been thrown by the target of an invocation."
            " | Inner: Printer not found",
        )

    def test_inner_message_already_in_message_is_not_repeated(self):
        ex = _DotNetException()
        ex.Message = "Wrapped: Printer not found"
        ex.InnerException = _DotNetException()
        self.assertEqual(self.get_exception_message(ex), "Wrapped: Printer not found")

    def test_empty_outer_message_with_inner_keeps_inner_text(self):
        ex = _DotNetException()
        ex.Message = ""
        ex.InnerException = _DotNetException()
        self.assertEqual(
            self.get_exception_message(ex),
            "_DotNetException | Inner: Printer not found",
        )

    def test_empty_inner_message_uses_inner_type_name(self):
        inner = _DotNetException()
        inner.Message = ""
        ex = _DotNetException()
        ex.Message = "Wrapper"
        ex.InnerException = inner
        self.assertEqual(
            self.get_exception_message(ex), "Wrapper | Inner: _DotNetException"
        )

    def test_inner_message_that_raises_is_ignored_for_text(self):
        class BrokenInner(_DotNetException):
            @property
            def Message(self):
                raise RuntimeError("broken")

        ex = _DotNetException()
        ex.Message = "Wrapper"
        ex.InnerException = BrokenInner()
        self.assertEqual(self.get_exception_message(ex), "Wrapper | Inner: BrokenInner")

    def test_outer_message_that_raises_falls_back_to_type_name(self):
        class BrokenOuter(_DotNetException):
            @property
            def Message(self):
                raise RuntimeError("broken")

        self.assertEqual(self.get_exception_message(BrokenOuter()), "BrokenOuter")

    def test_non_ascii_message_and_inner_are_preserved(self):
        ex = _DotNetException()
        ex.Message = "Pr" + chr(252) + "fung fehlgeschlagen"
        inner = _DotNetException()
        inner.Message = "Zugriff verweigert " + chr(8211)
        ex.InnerException = inner
        self.assertEqual(
            self.get_exception_message(ex),
            "Pr"
            + chr(252)
            + "fung fehlgeschlagen | Inner: Zugriff verweigert "
            + chr(8211),
        )

    def test_cls_exception_reaches_wrapped_dotnet_exception(self):
        class PythonWrapper(Exception):
            def __init__(self, clr_exception):
                super().__init__("wrapper text")
                self.clsException = clr_exception

        inner = _DotNetException()
        inner.Message = "inn" + chr(233) + "r"
        clr_exception = _DotNetException()
        clr_exception.Message = "caf" + chr(233)
        clr_exception.InnerException = inner
        self.assertEqual(
            self.get_exception_message(PythonWrapper(clr_exception)),
            "caf" + chr(233) + " | Inner: inn" + chr(233) + "r",
        )

    def test_none_cls_exception_falls_back_to_str(self):
        ex = ValueError("bad value")
        ex.clsException = None
        self.assertEqual(self.get_exception_message(ex), "bad value")

    def test_none_inner_exception_is_ignored(self):
        ex = _DotNetException()
        ex.InnerException = None
        self.assertEqual(self.get_exception_message(ex), "Printer not found")

    def test_python_exception_does_not_use_safe_strtype(self):
        def failing_safe_strtype(value):
            raise UnicodeDecodeError("ascii", b"x", 0, 1, "ordinal")

        get_message = _load_get_exception_message(failing_safe_strtype)
        self.assertEqual(get_message(ValueError("caf" + chr(233))), "caf" + chr(233))


if __name__ == "__main__":
    unittest.main()
