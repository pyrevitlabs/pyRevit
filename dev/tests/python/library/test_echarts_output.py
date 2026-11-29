"""Regression tests for ECharts output buffering, literal data, and library loading."""

import html
import importlib.util
from pathlib import Path
import re
import sys
import types
import unittest
from unittest.mock import Mock, patch

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

_OUTPUT = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/output"


class EChartsOutputTests(unittest.TestCase):
    """Exercise the Python chart API with a host-free output window."""

    def setUp(self):
        """Load chart modules with the host text conversion stubbed."""
        modules = {"pyrevit.compat": types.SimpleNamespace(safe_strtype=str)}
        active = patch.dict(sys.modules, modules)
        active.start()
        self.addCleanup(active.stop)
        self.chart_module = self._load("echarts")
        self.presets = self._load("echarts_presets")
        self.output = Mock(supports_messages=True)

    @staticmethod
    def _load(name):
        spec = importlib.util.spec_from_file_location(
            "pyrevit.output." + name, _OUTPUT / (name + ".py")
        )
        module = importlib.util.module_from_spec(spec)
        sys.modules[spec.name] = module
        spec.loader.exec_module(module)
        return module

    def test_draw_queues_container_through_normal_buffered_output(self):
        """Keep the chart container on the path used by frozen output."""
        chart = self.chart_module.EChartsChart(self.output, "bar")
        chart.draw()

        self.output.inject_to_body.assert_not_called()
        self.assertEqual(
            [call[0] for call in self.output.mock_calls],
            ["print_html", "inject_script"],
        )
        container = self.output.print_html.call_args.args[0]
        initializer = self.output.inject_script.call_args.args[0]
        chart_id = re.search(r'id="(echarts-[a-f0-9]+)"', container).group(1)
        self.assertIn('const chartId = "{}"'.format(chart_id), initializer)
        self.assertIn("new MutationObserver", initializer)
        self.assertIn("observer.disconnect()", initializer)

    def test_all_fallbacks_escape_titles_and_literal_cells(self):
        """Preserve markup characters in cells, headers, and titles."""
        label = "<unassigned> A|B **score** [source](example) & \u03b1\r\nnext"
        self.output.supports_messages = False
        for chart, rows in (
            (self.chart_module.EChartsChart(self.output, "bar"), [5]),
            (self.presets.EChartsCalendar(self.output, "2026"), [("2026-01-01", 5)]),
            (self.presets.EChartsDrilldown(self.output), [(label, [(label, 5)])]),
            (
                self.presets.EChartsGLChart(self.output, "bar3D", (label, "Y", "Z")),
                [(label, label, 5)],
            ),
        ):
            with self.subTest(chart=type(chart).__name__):
                chart.set_title(label)
                chart.data.labels = [label]
                chart.data.new_dataset(label).data = rows
                chart.draw()

                call = self.output.print_table.call_args
                cells = (
                    call.args[0][0] + call.kwargs["columns"] + [call.kwargs["title"]]
                )
                literal_cells = [cell for cell in cells if "unassigned" in cell]
                self.assertTrue(literal_cells)
                self.assertTrue(
                    all(html.unescape(cell) == label for cell in literal_cells)
                )
                for cell in literal_cells:
                    self.assertFalse(any(mark in cell for mark in "<>|*[]\r\n"))

    def test_line_race_reuses_styled_data_in_initial_and_later_frames(self):
        """Keep line series colors and point overrides throughout playback."""
        chart = self.presets.EChartsRace(self.output, "line", 1000)
        chart.data.labels = ["First", "Second"]
        dataset = chart.data.new_dataset("Architecture")
        dataset.data = [1, 2]
        dataset.set_color("blue")
        dataset.set_item_style(0, color="gold")
        dataset.set_item_style(1, color="red")
        expected = [
            {"value": 1, "itemStyle": {"color": "gold"}},
            {"value": 2, "itemStyle": {"color": "red"}},
        ]

        self.assertEqual(chart._option()["series"][0]["data"], expected[:1])
        self.assertEqual(chart._option()["series"][0]["lineStyle"]["color"], "blue")
        self.assertEqual(chart._frames()[1]["series"][0]["data"], expected)

    def test_bar_race_merges_dataset_color_with_point_overrides(self):
        """Apply the default bar color unless a point overrides it."""
        chart = self.presets.EChartsRace(self.output, "bar", 1000)
        chart.data.labels = ["First", "Second"]
        dataset = chart.data.new_dataset("Architecture")
        dataset.data = [3, 4]
        dataset.set_color("blue")
        dataset.set_item_style(0, border_radius=5)
        dataset.set_item_style(1, color="red")
        unstyled = chart.data.new_dataset("Structure")
        unstyled.data = [8, 9]

        initial = [{"value": 3, "itemStyle": {"color": "blue", "borderRadius": 5}}, 8]
        final = [{"value": 4, "itemStyle": {"color": "red"}}, 9]
        self.assertEqual(chart._option()["series"][0]["data"], initial)
        self.assertEqual(chart._frames()[1]["series"][0]["data"], final)

    def test_both_script_loaders_set_integrity_and_cors_before_loading(self):
        """Require integrity pins on both dependencies in the renderer."""
        chart = self.presets.EChartsGLChart(self.output, "bar3D")
        chart.draw()

        initializer = self.output.inject_script.call_args.args[0]
        for url in (self.chart_module._CDN, self.presets._GL_LIBRARY):
            pattern = (
                r'library\.integrity = "sha384-[A-Za-z0-9+/]{64}";\s*'
                r'library\.crossOrigin = "anonymous";\s*library\.src = "'
                + re.escape(url)
                + r'";'
            )
            self.assertRegex(initializer, pattern)
        self.assertNotIn("Promise.resolve(window.echarts)", initializer)
