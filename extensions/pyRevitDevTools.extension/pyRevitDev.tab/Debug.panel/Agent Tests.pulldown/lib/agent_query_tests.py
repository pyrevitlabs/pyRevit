"""Agent query runs on both engines: results, errors, timeouts, workspaces and records."""

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "E2E"


import json
import os
import os.path as op

import agent_harness as harness
from agent_harness import ENGINES, TestCase, run


def _script_lines(response):
    traceback = (response.get("error") or {}).get("traceback") or ""
    return [line.strip() for line in traceback.splitlines() if "<agent-script>" in line]


class ResultTests(TestCase):
    """How run results and printed output come back."""

    def test_results_serialize_revit_objects_and_capture_prints(self):
        """Results serialize XYZ, elements and ids, and prints are captured."""
        for engine in ENGINES:
            response = run(
                "print('hello ' + inputs['who'])\n"
                "wall = DB.FilteredElementCollector(doc).OfClass(DB.Wall).FirstElement()\n"
                "result = {'doubled': inputs['n'] * 2, 'point': DB.XYZ(1, 2, 3),"
                " 'wall': wall, 'id': wall.Id, 'items': [1, 'a', None]}\n",
                engine=engine,
                inputs={"n": 21, "who": "agent"},
            )
            self.assertEqual("ok", response["status"], engine)
            self.assertEqual(engine, response["engine"]["implementation"])
            self.assertIn("hello agent", response["output"], engine)
            result = response["result"]
            self.assertEqual(42, result["doubled"], engine)
            self.assertEqual([1.0, 2.0, 3.0], result["point"], engine)
            self.assertEqual(result["wall"]["id"], result["id"], engine)
            self.assertEqual([1, "a", None], result["items"], engine)

    def test_transaction_tracking_keeps_module_comprehensions_intact(self):
        """Tracking transactions must not clobber a module-level comprehension (CPython 3.12)."""
        for engine in ENGINES:
            response = run(
                "label = 'transaction'\n"
                "values = [10, 20, 30]\n"
                "result = [\n"
                "    value\n"
                "    for value in values\n"
                "    if value is not None\n"
                "]\n",
                engine=engine,
            )
            self.assertEqual("ok", response["status"], engine)
            self.assertEqual([10, 20, 30], response["result"], engine)

    def test_timeout_applies_while_serializing_an_iterable_result(self):
        """Result materialization cannot continue after the run deadline."""
        script = (
            "import time\n"
            "def values():\n"
            "    for index in range(4):\n"
            "        time.sleep(0.4)\n"
            "        yield index\n"
            "result = values()\n"
        )
        for engine in ENGINES:
            response = run(script, engine=engine, timeout=1)
            self.assertEqual("timeout", response["error"]["type"], engine)


class ErrorTests(TestCase):
    """How script errors are reported."""

    def test_runtime_errors_point_at_the_script_line(self):
        """A runtime error's traceback names the failing script line."""
        for engine in ENGINES:
            response = run("a = 1\nb = 2\nc = undefined_name", engine=engine)
            self.assertEqual("NameError", response["error"]["type"], engine)
            self.assertTrue(
                any("line 3" in line for line in _script_lines(response)), engine
            )

    def test_syntax_errors_are_reported(self):
        """A syntax error is reported as SyntaxError."""
        for engine in ENGINES:
            response = run("a = 1\nb = (\n", engine=engine)
            self.assertEqual("SyntaxError", response["error"]["type"], engine)


DEEP_RAISE = (
    "class Ctx(object):\n"
    "    def __enter__(self):\n"
    "        return self\n"
    "    def __exit__(self, *args):\n"
    "        return False\n"
    "def r(n):\n"
    "    if n == inputs['depth']:\n"
    "        raise ValueError(n)\n"
    "    with Ctx():\n"
    "        try:\n"
    "            return r(n + 1)\n"
    "        finally:\n"
    "            pass\n"
    "try:\n"
    "    r(1)\n"
    "except ValueError as error:\n"
    "    result = error.args[0]\n"
)


UNBOUNDED_RECURSION = "def r(n):\n    return r(n + 1)\nr(0)\n"
TRACED_UNBOUNDED_RECURSION = (
    "start = getattr(object(), 'Start', None)\n" + UNBOUNDED_RECURSION
)
REPEATED_RECURSION = (
    "def r(n):\n"
    "    return r(n + 1)\n"
    "caught = 0\n"
    "for _ in range(inputs['runs']):\n"
    "    try:\n"
    "        r(0)\n"
    "    except RuntimeError:\n"
    "        caught += 1\n"
    "result = caught\n"
)


class RecursionTests(TestCase):
    """Deep Python calls fail as script errors instead of crashing Revit (#3918)."""

    def test_unbounded_recursion_is_a_script_error(self):
        """Endless recursion ends the run with a recursion error, run after run."""
        for engine in ENGINES:
            for source in (UNBOUNDED_RECURSION, TRACED_UNBOUNDED_RECURSION):
                for _ in range(2):
                    response = run(source, engine=engine)
                    self.assertEqual("error", response["status"], engine)
                    self.assertIn(
                        response["error"]["type"],
                        ("RecursionError", "RuntimeError"),
                        engine,
                    )

    def test_recursion_stays_limited_after_many_errors_in_one_function(self):
        """A function that raised more than 20 times still stops at the limit."""
        for engine in ENGINES:
            response = run(REPEATED_RECURSION, engine=engine, inputs={"runs": 50})
            self.assertEqual("ok", response["status"], engine)
            self.assertEqual(50, response["result"], engine)

    def test_an_error_raised_deep_in_handler_dense_frames_is_caught(self):
        """An exception raised 300 calls deep, through with and finally blocks, is caught."""
        for engine in ENGINES:
            response = run(DEEP_RAISE, engine=engine, inputs={"depth": 300})
            self.assertEqual("ok", response["status"], engine)
            self.assertEqual(300, response["result"], engine)


class TimeoutTests(TestCase):
    """The run timeout."""

    def test_timeout_message_writes_the_limit_with_a_decimal_point(self):
        """The limit reads the same on every engine and under any OS culture."""
        for engine in ENGINES:
            response = run(
                "while True:\n    pass\n",
                engine=engine,
                timeout=1.5,
            )
            self.assertEqual("timeout", response["error"]["type"], engine)
            self.assertIn("1.5 second limit", response["error"]["message"], engine)

    def test_timeout_stops_a_script_that_catches_everything(self):
        """The timeout stops a loop even when it catches every exception."""
        for engine in ENGINES:
            response = run(
                "while True:\n    try:\n        pass\n    except:\n        pass\n",
                engine=engine,
                timeout=3,
            )
            self.assertEqual("timeout", response["error"]["type"], engine)

    def test_timeout_stops_a_loop_that_swallows_it_through_an_alias(self):
        """A handler the runner can't narrow still can't keep a loop running past the timeout."""
        for engine in ENGINES:
            response = run(
                "import itertools\n"
                "Base = BaseException\n"
                "while True:\n"
                "    try:\n"
                "        for i in itertools.count():\n"
                "            pass\n"
                "    except Base:\n"
                "        pass\n",
                engine=engine,
                timeout=2,
            )
            self.assertEqual("timeout", response["error"]["type"], engine)

    def test_timeout_guard_does_not_slow_a_tight_loop(self):
        """A 200k-step loop stays fast under the timeout guard (issue #3815)."""
        for engine in ENGINES:
            response = run(
                "s = 0\nfor i in range(200000):\n    s += i\nresult = s\n",
                engine=engine,
            )
            self.assertEqual("ok", response["status"], engine)
            self.assertLess(response["timings_ms"]["script.exec"], 2000, engine)


class ModelGuardTests(TestCase):
    """Query runs must leave the model unchanged."""

    def test_query_that_changes_the_model_is_rolled_back(self):
        """A query that writes fails with query_modified_model and leaves the model as it was."""
        wall = harness.session().wall_ids[0]
        before = harness.comment(wall)
        response = run(
            harness.set_comment_script(),
            inputs={"id": wall, "text": "agent-query-write"},
        )
        self.assertEqual("query_modified_model", response["error"]["type"])
        self.assertEqual(before, harness.comment(wall))


class DialogTests(TestCase):
    """Dialogs Revit raises while a run executes."""

    def test_a_dialog_shown_by_a_script_is_dismissed_and_reported(self):
        """A TaskDialog opened by the script is closed, listed in the response, and doesn't stall the run."""
        response = run(
            "UI.TaskDialog.Show('Agent test', 'dialog from a run')\n"
            "result = 'after the dialog'"
        )
        self.assertEqual("ok", response["status"])
        self.assertEqual("after the dialog", response["result"])
        self.assertTrue(response["dialogs"])
        for dialog in response["dialogs"]:
            self.assertTrue(dialog["dismissed"])
        self.assertIn(
            "dialog from a run",
            " ".join(dialog["message"] for dialog in response["dialogs"]),
        )


class LibraryGuardTests(TestCase):
    """Library calls refused or adapted while an agent run is active (issue 4309)."""

    def test_calls_that_outlive_the_run_or_wait_for_a_user_are_refused(self):
        """post_command, execute_in_revit_context and forms windows fail at once."""
        for engine in ENGINES:
            for call in (
                "from pyrevit import HOST_APP\nHOST_APP.post_command('ID_REVIT_FILE_SAVE')",
                "from pyrevit.revit import events\nevents.execute_in_revit_context(lambda: None)",
                "from pyrevit import forms\nforms.pick_file()",
            ):
                response = run(call, engine=engine)
                self.assertEqual("error", response["status"], (engine, call))
                self.assertIn(
                    "agent run guard", response["error"]["message"], (engine, call)
                )

    def test_handlers_added_by_a_run_are_detached_when_it_ends(self):
        """A handler subscribed through revit.events is tracked, then detached and forgotten."""
        for engine in ENGINES:
            added = run(
                "from pyrevit import agent\n"
                "from pyrevit.revit import events\n"
                "events.register_handler('view-activated', lambda s, a: None, 'agent-guard-test')\n"
                "result = len(agent._run_handlers)\n",
                engine=engine,
            )
            self.assertEqual("ok", added["status"], engine)
            self.assertEqual(1, added["result"], engine)
            self.assertNotIn("Could not detach", added["output"], engine)
            after = run(
                "from pyrevit import agent\n"
                "from pyrevit.revit import events\n"
                "registered = events._get_registered_handlers()\n"
                "result = [len(agent._run_handlers),"
                " registered.ContainsKey('agent-guard-test')]\n",
                engine=engine,
            )
            self.assertEqual([0, False], after["result"], engine)

    def test_the_output_window_is_replaced_by_plain_text(self):
        """get_output prints to the captured output and ignores window controls."""
        for engine in ENGINES:
            response = run(
                "from pyrevit import script\n"
                "out = script.get_output()\n"
                "out.set_title('t')\nout.print_md('hello guard')\n",
                engine=engine,
            )
            self.assertEqual("ok", response["status"], engine)
            self.assertIn("hello guard", response["output"], engine)


class WorkspaceTests(TestCase):
    """The workspace folder put on sys.path for a run."""

    def test_workspace_modules_are_fresh_across_runs_and_folders(self):
        """A workspace module is re-imported every run and never leaks into another workspace."""
        root = harness.session().folder
        first = op.join(root, "workspace-a")
        second = op.join(root, "workspace-b")
        harness.write_module(first, "agent_helper", "VALUE = 'a1'\n")
        harness.write_module(second, "agent_helper", "VALUE = 'b1'\n")
        script = "import agent_helper\nresult = agent_helper.VALUE"
        for engine in ENGINES:
            self.assertEqual(
                "a1", run(script, engine=engine, workspace=first)["result"], engine
            )
            harness.write_module(first, "agent_helper", "VALUE = 'a2'\n")
            self.assertEqual(
                "a2", run(script, engine=engine, workspace=first)["result"], engine
            )
            self.assertEqual(
                "b1", run(script, engine=engine, workspace=second)["result"], engine
            )
            harness.write_module(first, "agent_helper", "VALUE = 'a1'\n")


class RecordTests(TestCase):
    """Output limits and the run record written to disk."""

    def test_long_output_is_truncated_and_recorded_on_disk(self):
        """Long output is truncated in the response and the run record is written to disk."""
        response = run(
            "for i in range(4000):\n    print('output line %d' % i)\nresult = 'done'"
        )
        self.assertTrue(response["output_truncated"])
        self.assertTrue(op.isdir(response["run_dir"]))
        with open(op.join(response["run_dir"], "request.json")) as handle:
            self.assertEqual("query", json.load(handle)["mode"])
        self.assertTrue(
            any(name.startswith("response") for name in os.listdir(response["run_dir"]))
        )
