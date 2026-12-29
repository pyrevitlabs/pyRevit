"""Check coreutils.get_exception_message without Revit (regression for #4182)."""

import ast
import re
from pathlib import Path
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

COREUTILS = (
    Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/coreutils/__init__.py"
)


_HELPER_NAMES = (
    "_is_dotnet_exception",
    "_dotnet_message",
    "_strip_stack_trace",
    "_exception_text",
    "_inner_messages",
    "_with_inner_messages",
    "_is_raised_by_python",
    "get_exception_message",
)
_HELPER_CONSTANTS = (
    "_STACK_TRACE_LINE",
    "_STACK_TRACE_END",
    "_INNER_DEPTH_LIMIT",
    "_INNER_MESSAGES_SHOWN",
)


def _load_get_exception_message(safe_strtype=str):
    tree = ast.parse(COREUTILS.read_text(encoding="utf-8"))
    nodes = [
        n
        for n in tree.body
        if (isinstance(n, ast.FunctionDef) and n.name in _HELPER_NAMES)
        or (
            isinstance(n, ast.Assign)
            and getattr(n.targets[0], "id", None) in _HELPER_CONSTANTS
        )
    ]
    namespace = {"safe_strtype": safe_strtype, "re": re}
    exec(
        compile(ast.Module(body=nodes, type_ignores=[]), str(COREUTILS), "exec"),
        namespace,
    )
    return namespace["get_exception_message"]


class _DotNetType:
    def __init__(self, name, namespace="System"):
        self.Name = name
        self.FullName = "{}.{}".format(namespace, name)


class _Data:
    def __init__(self, *keys):
        self.Keys = keys


class _DotNetException(Exception):
    Message = "Printer not found"
    Data = _Data()

    def GetType(self):
        return _DotNetType(type(self).__name__)

    def __str__(self):
        return "System.Exception: {}\n   at Foo.Bar()\n   at Baz.Qux()".format(
            self.Message
        )


class _PythonWithClr(Exception):
    """The built-in exception IronPython hands out for a .NET one."""

    __module__ = "builtins"

    def __init__(self, clr_exception, text):
        Exception.__init__(self, text)
        self.clsException = clr_exception


class _ScriptError(Exception):
    """An exception class defined in a script."""


class _IronPythonException(_DotNetException):
    def GetType(self):
        return _DotNetType("ValueErrorException", "IronPython.Runtime.Exceptions")


def _raised_while_handling(context, ex, clr_exception):
    clr_exception.InnerException = context.clsException
    ex.clsException = clr_exception
    ex.__context__ = context
    return ex


def _raised_again(ex):
    ex.__context__ = ex
    return ex


def _chain(*messages):
    head = None
    for message in reversed(messages):
        node = _DotNetException()
        node.Message = message
        node.InnerException = head
        head = node
    return head


@pytest.mark.regression
class GetExceptionMessageTests(unittest.TestCase):
    def setUp(self):
        self.get_exception_message = _load_get_exception_message()

    def test_dotnet_exception_returns_message_without_trace(self):
        message = self.get_exception_message(_DotNetException())
        self.assertEqual(message, "Printer not found")
        self.assertNotIn("at Foo.Bar", message)

    def test_python_exception_text_goes_through_safe_strtype(self):
        class _NonAsciiError(Exception):
            def __str__(self):
                raise UnicodeEncodeError("ascii", "caf\u00e9", 3, 4, "ordinal")

        get_exception_message = _load_get_exception_message(
            safe_strtype=lambda ex: "caf\u00e9"
        )
        self.assertEqual(get_exception_message(_NonAsciiError()), "caf\u00e9")

    def test_python_exception_whose_str_always_fails_falls_back_to_repr(self):
        class _UnprintableError(Exception):
            def __str__(self):
                raise UnicodeEncodeError("ascii", "caf\u00e9", 3, 4, "ordinal")

        self.assertEqual(
            self.get_exception_message(_UnprintableError(7)), "_UnprintableError(7)"
        )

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

    def test_outer_message_raising_attribute_error_falls_back_to_type_name(self):
        class BrokenOuter(_DotNetException):
            @property
            def Message(self):
                raise AttributeError("broken")

        self.assertEqual(self.get_exception_message(BrokenOuter()), "BrokenOuter")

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

    def test_cls_exception_supplies_inner_chain_but_not_main_text(self):
        inner = _DotNetException()
        inner.Message = "inn" + chr(233) + "r"
        clr_exception = _DotNetException()
        clr_exception.Message = "caf" + chr(233)
        clr_exception.InnerException = inner
        self.assertEqual(
            self.get_exception_message(_PythonWithClr(clr_exception, "wrapper text")),
            "wrapper text | Inner: inn" + chr(233) + "r",
        )

    def _handled_key_error(self):
        context = KeyError("L1")
        context.clsException = _DotNetException()
        context.clsException.Message = "L1"
        context.clsException.Data = _Data(
            "IronPython.Runtime.Exceptions.PythonExceptions+BaseException"
        )
        return context

    def test_python_context_is_not_reported_as_an_inner_message(self):
        for ex, clr_exception in (
            (_ScriptError("Pick a level first"), _DotNetException()),
            (ValueError("Pick a level first"), _IronPythonException()),
            (NotImplementedError("Pick a level first"), _DotNetException()),
        ):
            with self.subTest(ex=ex):
                _raised_while_handling(self._handled_key_error(), ex, clr_exception)
                self.assertEqual(self.get_exception_message(ex), "Pick a level first")

    def test_python_context_is_not_reported_when_raised_again(self):
        for ex, clr_exception in (
            (_ScriptError("Pick a level first"), _DotNetException()),
            (ValueError("Pick a level first"), _IronPythonException()),
        ):
            with self.subTest(ex=ex):
                _raised_while_handling(self._handled_key_error(), ex, clr_exception)
                self.assertEqual(
                    self.get_exception_message(_raised_again(ex)), "Pick a level first"
                )

    def test_inner_message_is_kept_when_a_dotnet_exception_is_raised_again(self):
        caught_before = _DotNetException()
        caught_before.Data = _Data(
            "IronPython.Runtime.Exceptions.PythonExceptions+BaseException"
        )
        for inner in (_DotNetException(), caught_before, _IronPythonException()):
            with self.subTest(inner=inner):
                clr_exception = _DotNetException()
                clr_exception.InnerException = inner
                ex = _raised_again(_PythonWithClr(clr_exception, "Could not load"))
                self.assertEqual(
                    self.get_exception_message(ex),
                    "Could not load | Inner: Printer not found",
                )

    def test_python_message_inside_a_dotnet_wrapper_is_kept(self):
        inner = _DotNetException()
        inner.Message = "Pick a level first"
        inner.Data = _Data(
            "IronPython.Runtime.Exceptions.PythonExceptions+BaseException"
        )
        clr_exception = _DotNetException()
        clr_exception.InnerException = inner
        self.assertEqual(
            self.get_exception_message(_PythonWithClr(clr_exception, "Wrapper")),
            "Wrapper | Inner: Pick a level first",
        )

    def test_dotnet_inner_message_is_kept_on_ironpython_2(self):
        class IronPython2Error(_PythonWithClr):
            __module__ = "exceptions"

        ex = IronPython2Error(
            _chain("Could not load", "Printer not found"), "Could not load"
        )
        self.assertEqual(
            self.get_exception_message(ex),
            "Could not load | Inner: Printer not found",
        )

    def test_integer_key_error_keeps_the_key(self):
        try:
            {}[311]
        except KeyError as ex:
            ex.clsException = _DotNetException()
            self.assertEqual(self.get_exception_message(ex), "311")

    def test_custom_str_is_kept(self):
        class LevelError(Exception):
            def __str__(self):
                return "Level 2: no elevation"

        ex = LevelError()
        ex.clsException = _DotNetException()
        self.assertEqual(self.get_exception_message(ex), "Level 2: no elevation")

    def test_multi_argument_value_error_keeps_all_arguments(self):
        ex = ValueError("first", "second")
        ex.clsException = _DotNetException()
        self.assertEqual(self.get_exception_message(ex), "('first', 'second')")

    def test_io_error_keeps_errno_text(self):
        ex = IOError(2, "No such file", "x.txt")
        ex.clsException = _DotNetException()
        self.assertEqual(self.get_exception_message(ex), str(ex))
        self.assertIn("No such file", self.get_exception_message(ex))

    def test_empty_python_exception_stays_empty(self):
        ex = ValueError()
        ex.clsException = _DotNetException()
        self.assertEqual(self.get_exception_message(ex), "")

    def test_python_exception_with_stack_trace_in_str_is_stripped(self):
        trace = (
            "Access to the path 'C:\\Windows' is denied.\n"
            "   at System.IO.__Error.WinIOError(Int32 errorCode, String maybeFullPath)\n"
            "   at System.IO.FileStream.Init(String path)"
        )
        ex = IOError(trace)
        ex.clsException = _DotNetException()
        self.assertEqual(
            self.get_exception_message(ex),
            "Access to the path 'C:\\Windows' is denied.",
        )

    def test_python_exception_with_only_stack_trace_uses_dotnet_message(self):
        ex = IOError("   at Foo.Bar(Int32 x)\n--- End of stack trace ---")
        ex.clsException = _DotNetException()
        self.assertEqual(self.get_exception_message(ex), "Printer not found")

    def test_python_message_that_mentions_an_end_marker_is_kept(self):
        ex = ValueError("Expected --- End of file marker")
        self.assertEqual(
            self.get_exception_message(ex), "Expected --- End of file marker"
        )

    def test_python_exception_with_end_of_stack_marker_is_cut(self):
        ex = IOError("failed\n--- End of inner exception stack trace ---")
        self.assertEqual(self.get_exception_message(ex), "failed")

    def test_deep_inner_chain_is_followed_to_the_end(self):
        ex = _chain(
            "One or more errors occurred.",
            "An error occurred while sending the request.",
            "No connection could be made",
        )
        self.assertEqual(
            self.get_exception_message(ex),
            "One or more errors occurred. | Inner: An error occurred while sending"
            " the request. | Inner: No connection could be made",
        )

    def test_inner_chain_shows_only_the_innermost_messages(self):
        ex = _chain("m0", "m1", "m2", "m3", "m4")
        self.assertEqual(
            self.get_exception_message(ex), "m0 | Inner: m2 | Inner: m3 | Inner: m4"
        )

    def test_repeated_inner_messages_are_not_appended(self):
        ex = _chain("Wrapper", "Same", "Same")
        self.assertEqual(self.get_exception_message(ex), "Wrapper | Inner: Same")

    def test_duplicates_do_not_consume_the_display_limit(self):
        ex = _chain("Outer", "Access denied", "Repeated", "Repeated", "Repeated")
        self.assertEqual(
            self.get_exception_message(ex),
            "Outer | Inner: Access denied | Inner: Repeated",
        )

    def test_inner_chain_survives_reused_wrapper_identity(self):
        class Fresh:
            def __init__(self, node):
                self.node = node

            @property
            def InnerException(self):
                inner = self.node.InnerException
                return None if inner is None else Fresh(inner)

            Message = property(lambda self: self.node.Message)

            def GetType(self):
                return _DotNetType("Fresh")

        head = Fresh(_chain("m0", "m1", "m2", "m3"))
        self.assertEqual(
            self.get_exception_message(head), "m0 | Inner: m1 | Inner: m2 | Inner: m3"
        )

    def test_python_message_lines_starting_with_at_are_kept(self):
        message = "Invalid coordinate\nat row 3 (col 2)\nExpected a positive value"
        self.assertEqual(self.get_exception_message(ValueError(message)), message)

    def test_python_message_that_quotes_a_trace_marker_is_kept(self):
        for message in (
            "Expected --- End of stack trace marker",
            "Expected --- End of stack trace ---",
            "Bad log\n--- End of stack trace --- was not found",
        ):
            self.assertEqual(self.get_exception_message(ValueError(message)), message)

    def test_python_message_with_an_unindented_call_line_is_kept(self):
        message = "Invalid input\nat parser.validate(row)\nMissing required column"
        ex = ValueError(message)
        self.assertEqual(self.get_exception_message(ex), message)
        ex.clsException = _DotNetException()
        self.assertEqual(self.get_exception_message(ex), message)

    def test_every_dotnet_marker_line_is_cut(self):
        for marker in (
            "   --- End of inner exception stack trace ---",
            "--- End of stack trace from previous location ---",
            "--- End of stack trace from previous location"
            " where exception was thrown ---",
        ):
            for newline in ("\n", "\r\n"):
                text = newline.join(["failed", marker, "tail"])
                self.assertEqual(self.get_exception_message(IOError(text)), "failed")

    def test_dotnet_frames_with_file_generics_and_crlf_are_stripped(self):
        for frame in (
            "   at Foo.Bar.Run(String path) in C:\\src\\Bar.cs:line 12",
            "   at Foo.List`1.Map[T](Func`2 f)",
            "   at Foo.<>c__DisplayClass1_0.<Run>b__0(Object x)",
        ):
            text = "failed\r\n%s\r\n   at Example.Run()" % frame
            self.assertEqual(self.get_exception_message(IOError(text)), "failed")

    def test_str_that_raises_any_error_never_escapes(self):
        class _BrokenStr(Exception):
            def __str__(self):
                raise RuntimeError("broken")

        class _BrokenStrAndRepr(_BrokenStr):
            def __repr__(self):
                raise RuntimeError("broken")

        self.assertEqual(self.get_exception_message(_BrokenStr(7)), "_BrokenStr(7)")
        self.assertEqual(
            self.get_exception_message(_BrokenStrAndRepr()), "_BrokenStrAndRepr"
        )

    def test_unreadable_dotnet_exception_never_escapes(self):
        class _Unreadable(_DotNetException):
            Message = ""

            def GetType(self):
                raise RuntimeError("broken")

            def __str__(self):
                raise RuntimeError("broken")

        self.assertEqual(self.get_exception_message(_Unreadable()), "_Unreadable()")

    def test_dynamic_method_frame_is_stripped(self):
        text = "failed\n   at lambda_method1(Closure, Object)\n   at Example.Run()"
        self.assertEqual(self.get_exception_message(ValueError(text)), "failed")

    def test_dynamic_method_frames_with_spaces_or_suffix_are_stripped(self):
        for frame in (
            "at lambda_method(Closure )",
            "at lambda_method(Closure , Object , String )",
            "at lambda_method5445(Closure)",
        ):
            text = "failed\n   %s\n   at Example.Run()" % frame
            self.assertEqual(self.get_exception_message(ValueError(text)), "failed")

    def test_root_message_survives_display_limit(self):
        ex = _chain(
            "Outer",
            "Disk quota exceeded",
            "Context A",
            "Context B",
            "Context C",
            "quota exceeded",
        )
        self.assertEqual(
            self.get_exception_message(ex),
            "Outer | Inner: Context B | Inner: Context C | Inner: quota exceeded",
        )

    def test_inner_chain_cycle_terminates(self):
        ex = _DotNetException()
        ex.Message = "loop"
        ex.InnerException = ex
        self.assertEqual(self.get_exception_message(ex), "loop")

    def test_inner_chain_depth_is_capped(self):
        ex = _chain(*["level%d" % n for n in range(20)])
        message = self.get_exception_message(ex)
        self.assertIn("level8", message)
        self.assertNotIn("level9", message)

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

    def test_python_exception_with_gettype_and_no_message_returns_str(self):
        class IronPythonStyle(Exception):
            __module__ = "builtins"
            clsException = None

            def GetType(self):
                return _DotNetType("BaseException")

        self.assertEqual(self.get_exception_message(IronPythonStyle(311)), "311")
        clr_exception = _chain("outer", "inner")
        ex = IronPythonStyle("custom text")
        ex.clsException = clr_exception
        self.assertEqual(self.get_exception_message(ex), "custom text | Inner: inner")


if __name__ == "__main__":
    unittest.main()
