"""Tests for the runtime log comparison tool, on invented log text."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"


import importlib.util
import json
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[3] / "scripts" / "compare_perf_logs.py"
SPEC = importlib.util.spec_from_file_location("compare_perf_logs", SCRIPT)
tool = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(tool)

DEBUG = "2026-01-01 10:00:00,000 DEBUG [pyRevitAssemblyBuilder.SessionManager.LoggingHelper] "
INFO = "2026-01-01 10:00:00,000 INFO [pyRevitAssemblyBuilder.SessionManager.LoggingHelper] "

RELOAD_START = "Loading session using C# LoadSession method..."


def _debug(message):
    return DEBUG + message


def _session(total, preload=6000, build_ui=1700, extras=()):
    lines = [
        _debug("[PERF] SeedEnvironmentDictionary: 50ms"),
        _debug(
            "[PERF] Preload: %dms (new engine 200ms, execute %dms)"
            % (preload, preload - 200)
        ),
        _debug("[PERF] ParseAllExtensions: 400ms (2 ui, 0 lib)"),
        _debug("[PERF]   parse 'pyRevitCore.extension': 120ms"),
        _debug("[PERF]   1 under 10ms: 5ms"),
        _debug("[PERF] pyRevitCore - Build: 70ms, Load: 3ms"),
        _debug(
            "[PERF] pyRevitTools - StartupScript: 1400ms (cached engine 0ms, execute 1400ms)"
        ),
        _debug(
            "[PERF] pyRevitCore - BuildUI: %dms (ribbon layout 179ms, smartbuttons 1510ms (x1))"
            % build_ui
        ),
        _debug("[PERF]   pyRevitCore/SmartButton 'Update': 1210ms"),
        _debug("[PERF]   pyRevitCore/Post: 12ms (x4)"),
        _debug("[PERF] pyRevitTools - BuildUI: 600ms"),
        _debug("[PERF] Revit running before pyRevit startup: 49000ms (not in total)"),
        _debug("[PERF] Unaccounted: 120ms"),
        *extras,
        INFO + "Session loaded in %dms" % total,
    ]
    return lines


class ParsingTests(unittest.TestCase):
    """The patterns match the lines the loader emits."""

    def _phases(self, lines, trailing=()):
        return tool.session_phases(lines, trailing)

    def test_every_phase_kind_is_extracted(self):
        """Every phase kind is extracted."""
        phases = self._phases(
            [tool.ENTRY.match(line).group(1) for line in _session(14000)]
        )
        self.assertEqual(14000, phases["Session loaded"])
        self.assertEqual(6000, phases["Preload"])
        self.assertEqual(200, phases["Preload/new engine"])
        self.assertEqual(5800, phases["Preload/execute"])
        self.assertEqual(400, phases["ParseAllExtensions"])
        self.assertEqual(120, phases["ParseAllExtensions/pyRevitCore"])
        self.assertEqual(73, phases["Build+Load/pyRevitCore"])
        self.assertEqual(1400, phases["StartupScript/pyRevitTools"])
        self.assertEqual(1700, phases["BuildUI/pyRevitCore"])
        self.assertEqual(600, phases["BuildUI/pyRevitTools"])
        self.assertEqual(1210, phases["SmartButton/pyRevitCore/Update"])
        self.assertEqual(
            49000, phases["Revit running before pyRevit startup (not in total)"]
        )
        self.assertEqual(120, phases["Unaccounted"])

    def test_cached_engine_detail_is_split(self):
        """Cached engine detail is split."""
        phases = self._phases(
            ["[PERF] Preload: 2000ms (cached engine 0ms, execute 2000ms)"]
        )
        self.assertEqual(0, phases["Preload/cached engine"])
        self.assertEqual(2000, phases["Preload/execute"])

    def test_rollup_icons_and_python_checkpoints_are_not_phases(self):
        """Rollup icons and python checkpoints are not phases."""
        phases = self._phases(
            [
                "[PERF]   5 under 10ms: 22ms",
                "[PERF]   pyRevitCore/Icons: hits=3, misses=0, decode=0ms",
                "[PERF:py] pyrevit.runtime:entry: 276ms",
            ]
        )
        self.assertEqual({}, phases)

    def test_agent_warm_up_may_follow_the_summary_line(self):
        """Agent warm up may follow the summary line."""
        phases = self._phases(
            ["Session loaded in 5ms"],
            ["[PERF] agent engine warm-up: exit code 0 in 1234 ms"],
        )
        self.assertEqual(1234, phases["Agent warm-up"])

    def test_failed_warm_up_is_not_a_timing(self):
        """A warm-up with a nonzero exit code is reported separately."""
        phases = self._phases(
            ["Session loaded in 5ms"],
            ["[PERF] agent engine warm-up: exit code 1 in 40 ms"],
        )
        self.assertNotIn("Agent warm-up", phases)
        self.assertEqual(40, phases["Agent warm-up failed (exit code 1)"])


class SessionSelectionTests(unittest.TestCase):
    """The last session of a log is the one that is measured."""

    TEST_LEVEL = "Integration"

    def _write(self, directory, name, lines):
        path = Path(directory) / name
        path.write_text("\n".join(lines) + "\n", encoding="utf-8")
        return str(path)

    def test_last_of_two_sessions_is_used(self):
        """Last of two sessions is used."""
        reload_lines = [
            _debug("[PERF] Preload: 2000ms (cached engine 0ms, execute 2000ms)"),
            INFO + "Session loaded in 5000ms",
        ]
        with tempfile.TemporaryDirectory() as directory:
            path = self._write(directory, "a.log", [*_session(14000), *reload_lines])
            phases = tool.parse_log(path)
        self.assertEqual(5000, phases["Session loaded"])
        self.assertEqual(2000, phases["Preload"])
        self.assertNotIn("BuildUI/pyRevitCore", phases)

    def test_nested_reload_selects_the_nested_load(self):
        """The nested load finishes before the outer load logs its marker."""
        outer = [
            _debug("[PERF] Preload: 9999ms (cached engine 0ms, execute 9999ms)"),
            _debug("[PERF] Gone - BuildUI: 700ms"),
            INFO + RELOAD_START,
        ]
        nested = [
            _debug("[PERF] Preload: 2500ms (cached engine 0ms, execute 2500ms)"),
            INFO + "Session loaded in 4000ms",
            _debug(
                "Postload triggered a nested reload; skipping this load's timing summary."
            ),
        ]
        with tempfile.TemporaryDirectory() as directory:
            path = self._write(directory, "a.log", [*_session(14000), *outer, *nested])
            phases = tool.parse_log(path)
        self.assertEqual(4000, phases["Session loaded"])
        self.assertEqual(2500, phases["Preload"])
        self.assertNotIn("BuildUI/Gone", phases)

    def test_reload_after_a_nested_reload_keeps_its_own_lines(self):
        """The outer marker does not cut off a later reload."""
        marker = _debug("Postload triggered a nested reload; skipping.")
        later = [
            INFO + RELOAD_START,
            _debug("[PERF] Preload: 1500ms (cached engine 0ms, execute 1500ms)"),
            _debug("[PERF] Late - BuildUI: 300ms"),
            INFO + "Session loaded in 3000ms",
        ]
        with tempfile.TemporaryDirectory() as directory:
            path = self._write(directory, "a.log", [*_session(14000), marker, *later])
            phases = tool.parse_log(path)
        self.assertEqual(3000, phases["Session loaded"])
        self.assertEqual(300, phases["BuildUI/Late"])

    def test_reload_session_excludes_the_previous_session(self):
        """A reload starts at its LoadSession line."""
        reload_lines = [
            INFO + RELOAD_START,
            INFO + "Session loaded in 2000ms",
        ]
        with tempfile.TemporaryDirectory() as directory:
            path = self._write(directory, "a.log", [*_session(14000), *reload_lines])
            phases = tool.parse_log(path)
        self.assertEqual({"Session loaded": 2000}, phases)

    def test_unfinished_reload_warns_on_stderr(self):
        """A reload that never logged Session loaded is reported on stderr."""
        trailing = [INFO + RELOAD_START, _debug("[PERF] Preload: 1ms (execute 1ms)")]
        with tempfile.TemporaryDirectory() as directory:
            path = self._write(directory, "a.log", [*_session(14000), *trailing])
            err = StringIO()
            with redirect_stderr(err):
                phases = tool.parse_log(path)
        self.assertEqual(14000, phases["Session loaded"])
        self.assertIn("did not finish", err.getvalue())

    def test_warm_up_after_an_unfinished_reload_is_ignored(self):
        """A warm-up logged after the unfinished reload's start is not used."""
        warm_up = "[PERF] agent engine warm-up: exit code 0 in %d ms"
        trailing = [
            _debug(warm_up % 1000),
            INFO + RELOAD_START,
            _debug(warm_up % 5),
        ]
        with tempfile.TemporaryDirectory() as directory:
            path = self._write(directory, "a.log", [*_session(14000), *trailing])
            with redirect_stderr(StringIO()):
                phases = tool.parse_log(path)
        self.assertEqual(1000, phases["Agent warm-up"])

    def test_missing_log_is_a_clean_error(self):
        """A log path that does not exist ends in a message and a nonzero exit."""
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaises(SystemExit) as raised:
                tool.parse_log(str(Path(directory) / "absent.log"))
        self.assertIn("cannot read", str(raised.exception))

    def test_finished_log_does_not_warn(self):
        """A log whose last load finished prints no warning."""
        with tempfile.TemporaryDirectory() as directory:
            path = self._write(directory, "a.log", _session(14000))
            err = StringIO()
            with redirect_stderr(err):
                tool.parse_log(path)
        self.assertEqual("", err.getvalue())

    def test_unfinished_trailing_session_is_ignored(self):
        """Unfinished trailing session is ignored."""
        with tempfile.TemporaryDirectory() as directory:
            path = self._write(
                directory,
                "a.log",
                [*_session(14000), _debug("[PERF] Preload: 1ms (execute 1ms)")],
            )
            phases = tool.parse_log(path)
        self.assertEqual(6000, phases["Preload"])

    def test_malformed_lines_are_ignored(self):
        """Malformed lines are ignored."""
        junk = [
            "",
            "not a log line",
            "[PERF] Preload: 1ms",
            "2026-01-01 10:00:00 DEBUG [x] [PERF] Preload: 1ms",
            "continuation of a multi-line message",
        ]
        with tempfile.TemporaryDirectory() as directory:
            path = self._write(directory, "a.log", [*junk, *_session(14000), *junk])
            phases = tool.parse_log(path)
        self.assertEqual(6000, phases["Preload"])

    def test_log_without_a_finished_session_is_an_error(self):
        """Log without a finished session is an error."""
        with tempfile.TemporaryDirectory() as directory:
            path = self._write(directory, "a.log", [_debug("[PERF] Preload: 1ms")])
            with self.assertRaises(SystemExit):
                tool.parse_log(path)


class ComparisonTests(unittest.TestCase):
    """Medians, percent deltas and filtering."""

    def test_percent_delta_and_order(self):
        """Percent delta and order."""
        rows = tool.compare(
            {"Session loaded": 10000, "Preload": 5000},
            {"Session loaded": 12500, "Preload": 5050},
            0,
        )
        self.assertEqual(["Session loaded", "Preload"], [row.phase for row in rows])
        self.assertAlmostEqual(25.0, rows[0].delta_pct)
        self.assertAlmostEqual(1.0, rows[1].delta_pct)

    def test_phase_on_one_side_has_no_percent(self):
        """Phase on one side has no percent."""
        rows = tool.compare({"a": 100}, {"b": 300}, 0)
        self.assertEqual(
            [("b", None, 300, None), ("a", 100, None, None)],
            [tuple(row)[:4] for row in rows],
        )

    def test_min_ms_hides_small_phases_on_both_sides(self):
        """Min ms hides small phases on both sides."""
        rows = tool.compare({"small": 10, "big": 100}, {"small": 20, "big": 100}, 50)
        self.assertEqual(["big"], [row.phase for row in rows])

    def test_zero_baseline_has_no_percent(self):
        """Zero baseline has no percent."""
        rows = tool.compare({"x": 0}, {"x": 80}, 0)
        self.assertIsNone(rows[0].delta_pct)


class ComparisonFromLogsTests(unittest.TestCase):
    """Medians and sample counts over log files."""

    TEST_LEVEL = "Integration"

    def test_median_across_logs(self):
        """Median across logs."""
        with tempfile.TemporaryDirectory() as directory:
            paths = []
            for index, total in enumerate((10000, 30000, 12000)):
                path = Path(directory) / ("a%d.log" % index)
                path.write_text("\n".join(_session(total)) + "\n", encoding="utf-8")
                paths.append(str(path))
            phases = tool.median_phases(tool.parse_logs(paths))
        self.assertEqual(12000, phases["Session loaded"])

    def test_sample_counts_show_phases_missing_from_some_logs(self):
        """A median over a subset of the logs reports how many logs it used."""
        with tempfile.TemporaryDirectory() as directory:
            paths = []
            for index, extras in enumerate(([], [], [_debug("[PERF] Odd: 90ms")])):
                path = Path(directory) / ("a%d.log" % index)
                path.write_text(
                    "\n".join(_session(10000, extras=extras)) + "\n", encoding="utf-8"
                )
                paths.append(str(path))
            sessions = tool.parse_logs(paths)
        counts = tool.sample_counts(sessions)
        self.assertEqual(3, counts["Session loaded"])
        self.assertEqual(1, counts["Odd"])
        rows = tool.compare(
            tool.median_phases(sessions),
            tool.median_phases(sessions),
            0,
            counts,
            counts,
        )
        row = next(row for row in rows if row.phase == "Odd")
        self.assertEqual((1, 1), (row.a_samples, row.b_samples))
        self.assertIn("1/1", tool.render([row]))


class FailedWarmUpReportTests(unittest.TestCase):
    """A failed warm-up shows in the default output whatever its duration."""

    TEST_LEVEL = "Integration"

    def test_fast_failure_survives_the_default_cutoff(self):
        """A 40 ms failure is kept by the default --min-ms in text and JSON."""
        failure = "[PERF] agent engine warm-up: exit code 1 in 40 ms"
        with tempfile.TemporaryDirectory() as directory:
            a = Path(directory) / "a.log"
            b = Path(directory) / "b.log"
            a.write_text("\n".join(_session(10000)) + "\n", encoding="utf-8")
            b.write_text(
                "\n".join([*_session(10000), _debug(failure)]) + "\n", encoding="utf-8"
            )
            out = StringIO()
            with redirect_stdout(out):
                tool.main(["--a", str(a), "--b", str(b)])
            as_json = StringIO()
            with redirect_stdout(as_json):
                tool.main(["--a", str(a), "--b", str(b), "--json"])
        self.assertIn("Agent warm-up failed (exit code 1)", out.getvalue())
        phases = [row["phase"] for row in json.loads(as_json.getvalue())]
        self.assertIn("Agent warm-up failed (exit code 1)", phases)


class CommandLineTests(unittest.TestCase):
    """The command line prints the table and the JSON form."""

    TEST_LEVEL = "Integration"

    def run_main(self, *extra):
        """Run main."""
        with tempfile.TemporaryDirectory() as directory:
            a = Path(directory) / "a.log"
            b = Path(directory) / "b.log"
            a.write_text("\n".join(_session(10000)) + "\n", encoding="utf-8")
            b.write_text(
                "\n".join(_session(12000, build_ui=2200)) + "\n", encoding="utf-8"
            )
            out = StringIO()
            with redirect_stdout(out):
                code = tool.main(["--a", str(a), "--b", str(b), *extra])
        return code, out.getvalue()

    def test_table(self):
        """The table keeps phases at or above --min-ms and shows percent deltas."""
        code, output = self.run_main("--min-ms", "100")
        self.assertEqual(0, code)
        self.assertIn("Session loaded", output)
        self.assertIn("+20.0", output)
        self.assertNotIn("SeedEnvironmentDictionary", output)

    def test_json(self):
        """The JSON rows carry both medians and the percent delta."""
        code, output = self.run_main("--json", "--min-ms", "100")
        rows = {row["phase"]: row for row in json.loads(output)}
        self.assertEqual(0, code)
        self.assertEqual(10000, rows["Session loaded"]["a"])
        self.assertEqual(12000, rows["Session loaded"]["b"])
        self.assertAlmostEqual(29.4, rows["BuildUI/pyRevitCore"]["delta_pct"], places=1)


if __name__ == "__main__":
    unittest.main()
