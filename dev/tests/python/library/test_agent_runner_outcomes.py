"""Host-free tests of the outcomes the agent runner reports (issue #3921)."""

import builtins
import collections
import json
import sys
import time
import types
import unittest
from unittest import mock

from test_agent_runner_lines import _load_runner

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"


class _IronPython2Str(str):
    """IronPython 2 ``str``: text that also has the byte-string ``decode``."""

    def decode(self, encoding):
        return self.encode("latin-1").decode(encoding)


def _ipy2_utf8_bytes(text):
    return _IronPython2Str(text.encode("utf-8").decode("latin-1"))


class AgentRunnerOutcomeTests(unittest.TestCase):
    """Every run ends in one reported outcome, never an exception out of run()."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def _run(self, source, timeout_s=5):
        errors = []
        results = []
        context = types.SimpleNamespace(
            Source=source,
            Workspace=None,
            TimeoutSeconds=timeout_s,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=results.append,
            SetOutput=lambda *args: None,
            SetError=lambda *args: errors.append(args[:2]),
        )
        self.runner.run(context)
        return errors, results

    def test_a_run_past_its_timeout_returns_no_result(self):
        """A blocking call that outlives the limit fails the run without its result.

        IronPython can't interrupt the script thread, so the script reaches its
        ``result`` assignment after the deadline; emulate that on CPython.
        """
        with mock.patch.object(self.runner, "_set_async_exc_function", lambda: None):
            errors, results = self._run(
                "import time\ntime.sleep(0.3)\nresult = 1\n", 0.05
            )
        self.assertEqual(["timeout"], [error[0] for error in errors])
        self.assertEqual([], results)

    def test_a_result_that_outlives_the_deadline_while_converting_returns_no_result(
        self,
    ):
        """Converting the result counts toward the limit, so it can't keep a late run."""

        def slow_conversion(value):
            time.sleep(0.3)
            return "late"

        with (
            mock.patch.object(self.runner, "_set_async_exc_function", lambda: None),
            mock.patch.object(self.runner, "_to_jsonable", slow_conversion),
        ):
            errors, results = self._run("result = object()\n", 0.1)
        self.assertEqual(["timeout"], [error[0] for error in errors])
        self.assertEqual([], results)

    def test_keyboard_interrupt_is_reported_as_a_script_error(self):
        """A BaseException the script raises does not escape run()."""
        errors, results = self._run("raise KeyboardInterrupt()\n")
        self.assertEqual(["KeyboardInterrupt"], [error[0] for error in errors])
        self.assertEqual([], results)

    def test_a_script_raised_timeout_without_a_limit_is_a_script_error(self):
        """RunTimedOut with no timeout set is reported as raised, not as a crash."""
        with mock.patch.object(
            builtins, "RunTimedOut", self.runner.RunTimedOut, create=True
        ):
            errors, _ = self._run("raise RunTimedOut(1)\n", None)
        self.assertEqual(["RunTimedOut"], [error[0] for error in errors])

    def test_a_script_raised_timeout_before_the_deadline_is_a_script_error(self):
        """Only a deadline that passed is a timeout, not the exception type alone."""
        with mock.patch.object(
            builtins, "RunTimedOut", self.runner.RunTimedOut, create=True
        ):
            errors, _ = self._run("raise RunTimedOut(0)\n", 300)
        self.assertEqual(["RunTimedOut"], [error[0] for error in errors])

    def test_an_empty_message_has_no_leading_space_before_the_net_details(self):
        """IronPython's KeyboardInterrupt has no text of its own, only the .NET cause."""
        clr_type = types.SimpleNamespace(
            FullName="Microsoft.Scripting.KeyboardInterruptException",
            Name="KeyboardInterruptException",
        )
        clr_exception = types.SimpleNamespace(
            GetType=lambda: clr_type, Message="KeyboardInterrupt", InnerException=None
        )
        interrupt = KeyboardInterrupt()
        interrupt.clsException = clr_exception
        self.assertEqual(
            (
                "KeyboardInterrupt",
                "[.NET: Microsoft.Scripting.KeyboardInterruptException: "
                "KeyboardInterrupt]",
            ),
            self.runner._describe_error(interrupt),
        )

    def test_net_chain_keeps_every_type_name_and_drops_repeated_text(self):
        """Only message repetition is suppressed; empty messages show the type."""

        def clr(full_name, name, message, inner):
            clr_type = types.SimpleNamespace(FullName=full_name, Name=name)
            return types.SimpleNamespace(
                GetType=lambda: clr_type, Message=message, InnerException=inner
            )

        chain = clr(
            "System.Reflection.TargetInvocationException",
            "TargetInvocationException",
            "Wrapper",
            clr(
                "System.ArgumentException",
                "ArgumentException",
                "boom",
                clr(
                    "System.NullReferenceException",
                    "NullReferenceException",
                    "",
                    None,
                ),
            ),
        )
        error = RuntimeError("Wrapper | Inner: boom")
        error.clsException = chain
        self.assertEqual(
            (
                "RuntimeError",
                "Wrapper | Inner: boom [.NET: "
                "System.Reflection.TargetInvocationException <- "
                "System.ArgumentException <- "
                "System.NullReferenceException: NullReferenceException]",
            ),
            self.runner._describe_error(error),
        )

    def test_sys_exit_with_a_message_reports_the_message(self):
        """sys.exit('msg') is not an exit code."""
        errors, _ = self._run("import sys\nsys.exit('missing level')\n")
        self.assertEqual([("SystemExit", "The script exited: missing level")], errors)

    def test_sys_exit_with_unicode_message_keeps_the_text(self):
        """A non-ASCII exit message is reported as text."""
        errors, _ = self._run("import sys\nsys.exit(u'\\u5c42')\n")
        self.assertEqual([("SystemExit", "The script exited: \u5c42")], errors)

    def test_sys_exit_with_a_code_reports_the_code(self):
        """A numeric exit code keeps its message."""
        errors, _ = self._run("import sys\nsys.exit(3)\n")
        self.assertEqual([("SystemExit", "The script exited with code 3")], errors)

    def test_bytes_results_are_text(self):
        """A bytes result is decoded, not serialized as a list of integers."""
        errors, results = self._run("result = [b'abc', bytearray(b'de')]\n")
        self.assertEqual([], errors)
        self.assertEqual(['["abc", "de"]'], results)

    def test_utf8_byte_strings_are_text_on_ironpython_2(self):
        """UTF-8 bytes in an IronPython 2 ``str`` come back decoded (issue #4279).

        Text that is not valid UTF-8, the issue #3812 case, is kept as is.
        """
        utf8_bytes = "Caf\u00e9 Kitchen".encode("utf-8").decode("latin-1")
        doubles = types.ModuleType("ironpython2_strings")
        doubles.result = {
            _IronPython2Str("name"): _IronPython2Str(utf8_bytes),
            _IronPython2Str("text"): _IronPython2Str("Caf\u00e9"),
            _IronPython2Str("tags"): [_IronPython2Str(utf8_bytes), 1],
        }
        with (
            mock.patch.object(self.runner, "PY2", True),
            mock.patch.dict(sys.modules, {"ironpython2_strings": doubles}),
        ):
            errors, results = self._run("from ironpython2_strings import result\n")
        self.assertEqual([], errors)
        self.assertEqual(
            {
                "name": "Caf\u00e9 Kitchen",
                "text": "Caf\u00e9",
                "tags": ["Caf\u00e9 Kitchen", 1],
            },
            json.loads(results[0]),
        )

    def _run_on_ironpython_2(self, result):
        doubles = types.ModuleType("ironpython2_strings")
        doubles.result = result
        with (
            mock.patch.object(self.runner, "PY2", True),
            mock.patch.dict(sys.modules, {"ironpython2_strings": doubles}),
        ):
            return self._run("from ironpython2_strings import result\n")

    def test_ironpython_2_text_beyond_latin_1_is_kept(self):
        """Cyrillic, CJK and emoji text is not UTF-8 bytes and stays as it is."""
        texts = ["\u0421\u0442\u0435\u043d\u0430", "\u5899", "\U0001f9f1"]
        errors, results = self._run_on_ironpython_2([_IronPython2Str(t) for t in texts])
        self.assertEqual([], errors)
        self.assertEqual(texts, json.loads(results[0]))

    def test_ironpython_2_three_and_four_byte_utf8_is_decoded(self):
        """Multibyte UTF-8 sequences decode, CJK (3 bytes) and emoji (4 bytes)."""
        texts = ["\u5899 \u5c42", "\U0001f9f1 wall"]
        errors, results = self._run_on_ironpython_2(
            [_ipy2_utf8_bytes(t) for t in texts]
        )
        self.assertEqual([], errors)
        self.assertEqual(texts, json.loads(results[0]))

    def test_ironpython_2_non_ascii_keys_are_decoded(self):
        """A UTF-8 byte key is decoded and a text key is kept."""
        errors, results = self._run_on_ironpython_2(
            {
                _ipy2_utf8_bytes("Caf\u00e9"): 1,
                _IronPython2Str("\u5c42"): 2,
            }
        )
        self.assertEqual([], errors)
        self.assertEqual({"Caf\u00e9": 1, "\u5c42": 2}, json.loads(results[0]))

    def test_ironpython_2_keys_that_decode_to_the_same_text_fail_the_run(self):
        """Two keys that become one after decoding are reported, not merged."""
        errors, results = self._run_on_ironpython_2(
            {
                _IronPython2Str("Caf\u00e9"): 1,
                _ipy2_utf8_bytes("Caf\u00e9"): 2,
            }
        )
        self.assertEqual(["ResultSerializationError"], [e[0] for e in errors])
        self.assertIn("Caf\u00e9", errors[0][1])
        self.assertEqual([], results)

    def test_ironpython_2_tuple_keys_keep_the_json_key_error(self):
        """A tuple key is not turned into an unhashable list."""
        errors, _ = self._run_on_ironpython_2({(1, 2): _IronPython2Str("x")})
        self.assertEqual(["ResultSerializationError"], [e[0] for e in errors])
        self.assertIn("tuple", errors[0][1])
        self.assertNotIn("unhashable", errors[0][1])

    def test_ironpython_2_ordered_dict_keeps_its_type(self):
        """An OrderedDict result stays an OrderedDict so its order holds."""
        keys = [_IronPython2Str(k) for k in ("b", "a", "c")]
        value = self.runner._utf8_bytes_as_text(
            collections.OrderedDict((k, 1) for k in keys)
        )
        self.assertIsInstance(value, collections.OrderedDict)
        self.assertEqual(["b", "a", "c"], list(value))

    def test_ironpython_2_generator_items_are_decoded(self):
        """UTF-8 bytes yielded by a generator result are decoded too."""
        errors, results = self._run_on_ironpython_2(
            _ipy2_utf8_bytes(t) for t in ["Caf\u00e9"]
        )
        self.assertEqual([], errors)
        self.assertEqual(["Caf\u00e9"], json.loads(results[0]))

    def test_ironpython_2_list_that_holds_itself_reports_the_cycle(self):
        """A circular result still fails with json's circular reference error."""
        cyclic = [_IronPython2Str("x")]
        cyclic.append(cyclic)
        errors, results = self._run_on_ironpython_2(cyclic)
        self.assertEqual(["ResultSerializationError"], [e[0] for e in errors])
        self.assertIn("ircular", errors[0][1])
        self.assertEqual([], results)

    def test_ironpython_2_latin_1_text_that_is_valid_utf8_is_decoded(self):
        """Known limit: Latin-1 text that is also valid UTF-8 gets decoded.

        IronPython 2 has one string type, so an uppercase Latin-1 letter
        followed by a non-breaking space reads the same as UTF-8 bytes.
        """
        errors, results = self._run_on_ironpython_2(
            [
                _IronPython2Str("\u00d8\u00a0100"),
                _IronPython2Str("QUALIT\u00c9\u00a0: A"),
            ]
        )
        self.assertEqual([], errors)
        self.assertEqual(["\u0620100", "QUALIT\u0260: A"], json.loads(results[0]))


class AgentRunActiveTests(unittest.TestCase):
    """The run flag and the handler ledger never outlive a run (issue #4309)."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def _run(self, source, inputs=None):
        errors = []
        outputs = []
        context = types.SimpleNamespace(
            Source=source,
            Workspace=None,
            TimeoutSeconds=5,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=lambda *args: None,
            SetOutput=outputs.append,
            SetError=lambda *args: errors.append(args[:2]),
        )
        pyrevit = types.ModuleType("pyrevit")
        pyrevit.agent = self.runner.run_guard
        with mock.patch.dict(
            sys.modules, {"pyrevit": pyrevit, "pyrevit.agent": pyrevit.agent}
        ):
            with mock.patch.object(
                self.runner, "_build_namespace", self._namespace_with(inputs)
            ):
                self.runner.run(context)
        return errors, outputs

    def _namespace_with(self, inputs):
        build = self.runner._build_namespace

        def build_with_inputs(context):
            namespace = build(context)
            if inputs is not None:
                namespace["inputs"] = inputs
            return namespace

        return build_with_inputs

    def test_the_flag_is_set_while_the_script_runs_and_cleared_after(self):
        """Library guards see an active run only inside the script."""
        guard = self.runner.run_guard
        self.assertFalse(guard.run_active())
        _, outputs = self._run("from pyrevit import agent\nprint(agent.run_active())\n")
        self.assertEqual("True\n", outputs[0])
        self.assertFalse(guard.run_active())

    def test_the_flag_is_cleared_after_a_script_error(self):
        """A reused engine never starts the next script with a stale flag."""
        errors, _ = self._run("raise ValueError('boom')\n")
        self.assertEqual(["ValueError"], [error[0] for error in errors])
        self.assertFalse(self.runner.run_guard.run_active())

    def test_the_flag_is_cleared_after_a_keyboard_interrupt(self):
        """A BaseException the script raises still ends the run."""
        self._run("raise KeyboardInterrupt()\n")
        self.assertFalse(self.runner.run_guard.run_active())

    def test_the_flag_is_cleared_when_setup_fails(self):
        """A failure before the script starts still ends the run."""
        with mock.patch.object(
            self.runner, "_build_namespace", side_effect=RuntimeError("setup")
        ):
            errors, _ = self._run("pass\n")
        self.assertEqual(["RuntimeError"], [error[0] for error in errors])
        self.assertFalse(self.runner.run_guard.run_active())

    def test_handlers_the_script_subscribed_are_detached_when_it_ends(self):
        """A script that leaves a handler subscribed does not keep it after the run."""
        removed = []
        event = types.SimpleNamespace(
            RemoveEventHandler=lambda source, handler: removed.append(handler)
        )
        self._run(
            "from pyrevit import agent\n"
            "agent.track_handler('source', inputs['event'], 'handler')\n",
            inputs={"event": event},
        )
        self.assertEqual(["handler"], removed)
        self.assertEqual(0, self.runner.run_guard.end_run())
        self.assertEqual(["handler"], removed)

    def test_a_failed_detach_is_counted_and_does_not_stop_the_others(self):
        """One handler that cannot be removed leaves the rest detached."""
        removed = []

        def remove(source, handler):
            if handler == "bad":
                raise RuntimeError("refused")
            removed.append(handler)

        event = types.SimpleNamespace(RemoveEventHandler=remove)
        guard = self.runner.run_guard
        guard.begin_run()
        guard.track_handler("source", event, "bad")
        guard.track_handler("source", event, "good")
        self.assertEqual(1, guard.end_run())
        self.assertEqual(["good"], removed)


class AgentRunnerUnresolvedRollbackTests(unittest.TestCase):
    """A rollback Revit doesn't finish is reported, never counted as done (issue #4088)."""

    @classmethod
    def setUpClass(cls):
        """Load the shared runner against isolated host doubles."""
        cls.runner = _load_runner()

    def _run(self, source, rollback):
        runner = self.runner

        class OpenTransaction(runner.DB.Transaction):
            def __init__(self, name):
                self.name = name
                self.started = False

            def Start(self):
                self.started = True

            def GetName(self):
                return self.name

            def HasStarted(self):
                return self.started

            def HasEnded(self):
                return False

            def RollBack(self):
                return rollback()

        errors = []
        context = types.SimpleNamespace(
            Source="from rollback_doubles import OpenTransaction\n" + source,
            Workspace=None,
            TimeoutSeconds=5,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=lambda *args: None,
            SetOutput=lambda *args: None,
            SetError=lambda *args: errors.append(args[:2]),
        )
        doubles = types.ModuleType("rollback_doubles")
        doubles.OpenTransaction = OpenTransaction
        with mock.patch.dict(sys.modules, {"rollback_doubles": doubles}):
            runner.run(context)
        return errors

    def test_a_pending_rollback_fails_the_run_with_its_status(self):
        """``Pending`` from RollBack() is not a rollback."""
        errors = self._run(
            "t = OpenTransaction('wall')\nt.Start()\n",
            lambda: self.runner.DB.TransactionStatus.Pending,
        )
        self.assertEqual(["transaction_rollback_failed"], [e[0] for e in errors])
        self.assertIn("Transaction", errors[-1][1])
        self.assertIn("'wall' returned Pending", errors[-1][1])

    def test_a_rollback_that_raises_is_reported_with_its_error(self):
        """An exception from RollBack() is reported instead of swallowed."""

        def refuse():
            raise RuntimeError("group still open")

        errors = self._run("t = OpenTransaction('wall')\nt.Start()\n", refuse)
        self.assertEqual(["transaction_rollback_failed"], [e[0] for e in errors])
        self.assertIn("'wall' raised group still open", errors[-1][1])

    def test_a_completed_rollback_still_reports_a_transaction_left_open(self):
        """A ``RolledBack`` status keeps the existing outcome."""
        errors = self._run(
            "t = OpenTransaction('wall')\nt.Start()\n",
            lambda: self.runner.DB.TransactionStatus.RolledBack,
        )
        self.assertEqual([("transaction_left_open",)], [e[:1] for e in errors])

    def test_an_unresolved_rollback_after_a_script_error_keeps_that_error(self):
        """The earlier failure stays in the message of the rollback error."""
        errors = []
        context_errors = {}

        def set_error(kind, message, trace):
            errors.append((kind, message))
            context_errors.update(ErrorType=kind, ErrorMessage=message)

        runner = self.runner

        class OpenTransaction(runner.DB.Transaction):
            def Start(self):
                self.started = True

            def HasStarted(self):
                return True

            def HasEnded(self):
                return False

            def RollBack(self):
                return runner.DB.TransactionStatus.Pending

        class Context(types.SimpleNamespace):
            def __getattr__(self, name):
                if name in context_errors:
                    return context_errors[name]
                raise AttributeError(name)

        context = Context(
            Source=(
                "from rollback_doubles import OpenTransaction\n"
                "t = OpenTransaction()\nt.Start()\nraise ValueError('boom')\n"
            ),
            Workspace=None,
            TimeoutSeconds=5,
            InputsJson="{}",
            UIDocument=None,
            Document=None,
            UIApp=types.SimpleNamespace(ActiveUIDocument=None, Application=None),
            SetEngine=lambda *args: None,
            SetResult=lambda *args: None,
            SetOutput=lambda *args: None,
            SetError=set_error,
        )
        doubles = types.ModuleType("rollback_doubles")
        doubles.OpenTransaction = OpenTransaction
        with mock.patch.dict(sys.modules, {"rollback_doubles": doubles}):
            runner.run(context)
        self.assertEqual(
            ["ValueError", "transaction_rollback_failed"], [e[0] for e in errors]
        )
        self.assertIn("returned Pending", errors[-1][1])
        self.assertIn("ValueError: boom", errors[-1][1])


if __name__ == "__main__":
    unittest.main()
