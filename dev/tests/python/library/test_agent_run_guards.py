"""Library guards that apply only while an agent run is active (issue #4309)."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

import ast
import contextlib
import importlib.util
import io
import sys
import unittest
from pathlib import Path
from types import ModuleType, SimpleNamespace
from unittest import mock

LIBRARY = Path(__file__).resolve().parents[4] / "pyrevitlib" / "pyrevit"


def _load_module(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _load_members(path, names, scope, class_name=None):
    tree = ast.parse(path.read_text(encoding="utf-8"))
    body = tree.body
    if class_name:
        body = next(node for node in body if getattr(node, "name", None) == class_name)
        body = body.body
    tree.body = [node for node in body if getattr(node, "name", None) in names]
    exec(compile(tree, str(path), "exec"), scope)
    return scope


class _AgentState(unittest.TestCase):
    """Load a private copy of ``pyrevit.agent`` and expose it as ``pyrevit.agent``."""

    def setUp(self):
        """Start every test with no active run."""
        self.agent = _load_module("pyrevit.agent", LIBRARY / "agent" / "__init__.py")
        pyrevit = ModuleType("pyrevit")
        pyrevit.agent = self.agent
        patcher = mock.patch.dict(
            sys.modules, {"pyrevit": pyrevit, "pyrevit.agent": self.agent}
        )
        patcher.start()
        self.addCleanup(patcher.stop)
        self.addCleanup(self.agent.end_run)


class RefuseDuringRunTests(_AgentState):
    """The shared refusal helper."""

    def test_it_does_nothing_outside_a_run(self):
        """Regular scripts are never refused."""
        self.agent.refuse_during_run("anything", "advice")

    def test_it_names_the_guard_the_action_and_the_advice_during_a_run(self):
        """The error tells the agent what was refused and what to do instead."""
        self.agent.begin_run()
        with self.assertRaises(self.agent.AgentGuardError) as caught:
            self.agent.refuse_during_run("post_command", "Use another way.")
        self.assertEqual(
            "The agent run guard refused post_command. Use another way.",
            str(caught.exception),
        )

    def test_the_run_flag_follows_begin_and_end(self):
        """run_active is true exactly between begin_run and end_run."""
        self.assertFalse(self.agent.run_active())
        self.agent.begin_run()
        self.assertTrue(self.agent.run_active())
        self.agent.end_run()
        self.assertFalse(self.agent.run_active())

    def test_a_nested_run_keeps_the_outer_run_active_and_its_ledger(self):
        """An inner run ending must not clear the flag or detach the outer run's handlers."""
        removed = []
        event = SimpleNamespace(RemoveEventHandler=lambda s, h: removed.append(h))
        self.agent.begin_run()
        self.agent.track_handler("source", event, "outer")
        self.agent.begin_run()
        self.assertEqual(0, self.agent.end_run())
        self.assertTrue(self.agent.run_active())
        self.assertEqual([], removed)
        self.assertEqual(0, self.agent.end_run())
        self.assertFalse(self.agent.run_active())
        self.assertEqual(["outer"], removed)

    def test_an_unbalanced_end_leaves_no_run_active(self):
        """Ending a run that never began is harmless."""
        self.agent.end_run()
        self.agent.end_run()
        self.assertFalse(self.agent.run_active())
        self.agent.begin_run()
        self.assertTrue(self.agent.run_active())

    def test_cleanups_run_after_the_handlers_were_detached(self):
        """Library state held by a handler is dropped once the handler is gone."""
        order = []
        event = SimpleNamespace(RemoveEventHandler=lambda s, h: order.append("detach"))
        self.agent.begin_run()
        self.agent.track_handler("source", event, "handler")
        self.agent.track_cleanup(lambda: order.append("cleanup"))
        self.agent.end_run()
        self.assertEqual(["detach", "cleanup"], order)

    def test_cleanups_are_skipped_when_a_handler_could_not_be_detached(self):
        """A handler that is still subscribed keeps its registry entry for a retry."""
        order = []

        def refuse(source, handler):
            raise RuntimeError("refused")

        event = SimpleNamespace(RemoveEventHandler=refuse)
        self.agent.begin_run()
        self.agent.track_handler("source", event, "handler")
        self.agent.track_cleanup(lambda: order.append("cleanup"))
        self.assertEqual(1, self.agent.end_run())
        self.assertEqual([], order)

    def test_a_failing_cleanup_does_not_stop_the_others(self):
        """One broken cleanup leaves the rest to run."""
        order = []

        def broken():
            raise RuntimeError("broken")

        self.agent.begin_run()
        self.agent.track_cleanup(broken)
        self.agent.track_cleanup(lambda: order.append("second"))
        self.assertEqual(0, self.agent.end_run())
        self.assertEqual(["second"], order)

    def test_a_new_run_starts_with_an_empty_ledger(self):
        """A handler a previous run failed to record is not carried over."""
        removed = []
        event = SimpleNamespace(RemoveEventHandler=lambda s, h: removed.append(h))
        self.agent.track_handler("source", event, "stale")
        self.agent.begin_run()
        self.agent.end_run()
        self.assertEqual([], removed)


class PostCommandTests(_AgentState):
    """post_command is refused in every agent run, on both wrappers."""

    def setUp(self):
        """Load both wrappers against a recording Revit application."""
        super().setUp()
        self.posted = []
        lookup = SimpleNamespace(LookupCommandId=lambda command_id: command_id)
        scope = _load_members(
            LIBRARY / "__init__.py",
            {"post_command"},
            {"UI": SimpleNamespace(RevitCommandId=lookup)},
            class_name="_HostApplication",
        )

        class HostApplication(object):
            uiapp = SimpleNamespace(PostCommand=self.posted.append)
            post_command = scope["post_command"]

        host = HostApplication()
        wrapper = _load_members(
            LIBRARY / "revit" / "__init__.py",
            {"post_command"},
            {"HOST_APP": host, "staticmethod": staticmethod},
            class_name="RevitWrapper",
        )
        self.host = host
        self.revit_post_command = wrapper["post_command"]

    def test_both_wrappers_refuse_during_a_run(self):
        """No command is posted, whatever the run's mode or policy."""
        self.agent.begin_run()
        for post in (self.host.post_command, self.revit_post_command):
            with self.assertRaises(self.agent.AgentGuardError) as caught:
                post("ID_REVIT_FILE_SAVE")
            self.assertIn("ask the user", str(caught.exception))
        self.assertEqual([], self.posted)

    def test_a_host_without_the_agent_package_still_posts(self):
        """A test host that stages no pyrevit.agent has no run to guard."""
        with mock.patch.dict(sys.modules, {"pyrevit": ModuleType("pyrevit")}):
            sys.modules.pop("pyrevit.agent", None)
            self.host.post_command("ID_ONE")
        self.assertEqual(["ID_ONE"], self.posted)

    def test_both_wrappers_post_outside_a_run(self):
        """Regular scripts keep posting commands."""
        self.host.post_command("ID_ONE")
        self.revit_post_command("ID_TWO")
        self.assertEqual(["ID_ONE", "ID_TWO"], self.posted)


class RunOutputTests(_AgentState):
    """The output adapter returned by get_output during a run."""

    def setUp(self):
        """Load the adapter and the get_output switch."""
        super().setUp()
        self.module = _load_module(
            "pyrevit.agent._output", LIBRARY / "agent" / "_output.py"
        )
        sys.modules["pyrevit.agent._output"] = self.module
        self.addCleanup(sys.modules.pop, "pyrevit.agent._output", None)
        self.real = object()
        self.get_output = _load_members(
            LIBRARY / "output" / "__init__.py",
            {"get_output"},
            {"PyRevitOutputWindow": lambda: self.real},
        )["get_output"]

    def _capture(self, call):
        buffer = io.StringIO()
        with contextlib.redirect_stdout(buffer):
            call(self.module.RunOutput())
        return buffer.getvalue()

    def test_get_output_returns_the_real_window_outside_a_run(self):
        """Regular scripts keep their output window."""
        self.assertIs(self.real, self.get_output())

    def test_get_output_returns_the_real_window_without_the_agent_package(self):
        """A test host that stages no pyrevit.agent keeps the output window."""
        with mock.patch.dict(sys.modules, {"pyrevit": ModuleType("pyrevit")}):
            sys.modules.pop("pyrevit.agent", None)
            self.assertIs(self.real, self.get_output())

    def test_get_output_returns_the_adapter_during_a_run(self):
        """An agent run never reaches the real output window."""
        self.agent.begin_run()
        self.assertIsInstance(self.get_output(), self.module.RunOutput)

    def test_printing_helpers_write_plain_text_to_stdout(self):
        """Markdown, html, code and log lines land in the captured output."""
        self.assertEqual(
            "# Title\n", self._capture(lambda out: out.print_md("# Title"))
        )
        self.assertEqual(
            "<b>x</b>\n", self._capture(lambda out: out.print_html("<b>x</b>"))
        )
        self.assertEqual("a = 1\n", self._capture(lambda out: out.print_code("a = 1")))
        self.assertEqual(
            "WARNING: careful\n", self._capture(lambda out: out.log_warning("careful"))
        )
        self.assertEqual("ERROR: 3\n", self._capture(lambda out: out.log_error(3)))

    def test_print_table_writes_title_columns_and_formatted_rows(self):
        """Rows are bar-separated and honour per-column formats."""
        text = self._capture(
            lambda out: out.print_table(
                [["a", 80], ["b", 45]],
                columns=["Name", "Share"],
                formats=["", "{}%"],
                title="Sample",
            )
        )
        self.assertEqual("Sample\nName | Share\na | 80%\nb | 45%\n", text)

    def test_window_controls_do_nothing(self):
        """show, hide, set_title and progress are accepted and silent."""

        def controls(out):
            out.show()
            out.hide()
            out.set_title("title")
            out.update_progress(1, 2)
            out.reset_progress()
            out.indeterminate_progress(True)

        self.assertEqual("", self._capture(controls))

    def test_unknown_attributes_are_not_forwarded(self):
        """An unlisted member raises instead of reaching a real window."""
        output = self.module.RunOutput()
        for name in (
            "window",
            "inject_script",
            "add_style",
            "on_message",
            "post_message",
            "save_contents",
            "print_button",
            "not_a_member",
        ):
            with self.assertRaises(AttributeError, msg=name):
                getattr(output, name)

    def test_methods_of_the_real_window_have_harmless_stand_ins(self):
        """Helpers that call the output window keep working during a run."""
        output = self.module.RunOutput()
        self.assertEqual("1, 2", output.linkify([1, 2]))
        self.assertEqual("Wall", output.linkify([1], title="Wall"))
        self.assertEqual("", output.get_title())
        self.assertEqual(
            "----\n[image: a.png]\n",
            self._capture(lambda out: (out.insert_divider(), out.print_image("a.png"))),
        )

        def controls(out):
            for name in (
                "close",
                "close_others",
                "set_width",
                "set_height",
                "center",
                "lock_size",
                "next_page",
                "make_chart",
                "make_pie_chart",
            ):
                getattr(out, name)()
            chart = out.make_bar_chart()
            chart.data.datasets.new_dataset("x").data.append(1)
            chart.draw()

        self.assertEqual("", self._capture(controls))

    def test_a_chart_survives_attribute_assignment_between_datasets(self):
        """Assigning to a dataset does not replace the chart's own attributes."""
        chart = self.module.RunOutput().make_line_chart()
        first = chart.data.new_dataset("A")
        first.data = [1]
        first.name = "A"
        second = chart.data.new_dataset("B")
        second.data.append(2)
        chart.draw()

    def test_html_tables_are_written_as_plain_tables(self):
        """print_html_table accepts its extra keywords and prints like print_table."""
        text = self._capture(
            lambda out: out.print_html_table([[1, 2]], columns=["a", "b"], repeat=True)
        )
        self.assertEqual("a | b\n1 | 2\n", text)

    def test_tables_with_non_ascii_cells_and_formats_are_written(self):
        """Formatted and unformatted cells outside ASCII do not raise."""
        text = self._capture(
            lambda out: out.print_table(
                [["\u5c42", "\u00e9".encode("utf-8")]],
                columns=["\u5c42"],
                formats=["{}!", ""],
            )
        )
        self.assertEqual("\u5c42\n\u5c42! | \u00e9\n", text)

    def test_non_ascii_text_is_written(self):
        """Text outside ASCII is passed through unchanged."""
        self.assertEqual("层\n", self._capture(lambda out: out.print_md("层")))


if __name__ == "__main__":
    unittest.main()
