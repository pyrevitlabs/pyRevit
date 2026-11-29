"""Regression tests for ECharts output buffering, literal data, and library loading."""

import html
import importlib.util
import json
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
        self.assertEqual(chart._playback_values(), [expected])

        chart.extra["series"] = [{"type": "line", "symbol": "diamond"}]
        customized = chart._option()["series"][0]
        self.assertEqual(customized["data"], expected[:1])
        self.assertEqual(customized["symbol"], "diamond")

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
        self.assertEqual(chart._playback_values(), list(map(list, zip(initial, final))))

    def test_large_line_race_serializes_each_point_once_for_playback(self):
        """Keep the generated script linear in the number of points."""
        chart = self.presets.EChartsRace(self.output, "line", 1000)
        chart.data.labels = list(range(10000))
        chart.data.new_dataset("Architecture").data = [1234567] * 10000
        chart.draw()

        initializer = self.output.inject_script.call_args.args[0]
        self.assertEqual(initializer.count("1234567"), 10001)

    def test_line_race_fallback_skips_building_options_and_playback(self):
        """Print data straight to the fallback when WebView2 is unavailable."""
        self.output.supports_messages = False
        chart = self.presets.EChartsRace(self.output, "line", 1000)
        chart.data.labels = ["First", "Second"]
        chart.data.new_dataset("Architecture").data = [1, 2]
        with patch.object(chart, "_option") as option:
            with patch.object(chart, "_playback_values") as playback:
                chart.draw()

        option.assert_not_called()
        playback.assert_not_called()
        self.output.print_table.assert_called_once_with(
            [["Architecture", "First", "1"], ["Architecture", "Second", "2"]],
            columns=["Series", "Category", "Value"],
            title="Chart data",
        )

    def test_custom_gauge_uses_supplied_track_bands(self):
        """Keep the gray default and apply explicit bands to the custom track."""
        chart = self.presets.EChartsGaugePreset(self.output, "custom")
        self.assertEqual(
            chart._option()["series"][0]["axisLine"]["lineStyle"]["color"],
            [(1, "#e7edf4")],
        )
        chart.set_bands([(0.5, "red"), (1, "green")])
        self.assertEqual(
            chart._option()["series"][0]["axisLine"]["lineStyle"]["color"],
            [(0.5, "red"), (1, "green")],
        )

    def test_radar_fallback_prints_each_profile_score_with_its_axis(self):
        """Keep scores for each radar axis and profile individually labeled."""
        self.output.supports_messages = False
        chart = self.chart_module.EChartsChart(self.output, "customized_radar")
        chart.data.labels = ["Cost", "Quality"]
        chart.data.new_dataset("Actual").data = [70, 90]
        chart.data.new_dataset("Target").data = [80, 95]
        chart.draw()

        self.output.print_table.assert_called_once_with(
            [
                ["Actual", "Cost", "70"],
                ["Actual", "Quality", "90"],
                ["Target", "Cost", "80"],
                ["Target", "Quality", "95"],
            ],
            columns=["Profile", "Axis", "Score"],
            title="Chart data",
        )

    def test_pie_fallback_uses_the_same_explicit_and_generated_slice_names(self):
        """Keep table labels in sync with the names shown in the pie."""
        self.output.supports_messages = False
        for chart_type in ("padded_pie", "rounded_doughnut"):
            with self.subTest(chart_type=chart_type):
                chart = self.chart_module.EChartsChart(self.output, chart_type)
                chart.data.labels = ["Open"]
                chart.data.new_dataset("Doors").data = [12, 7]
                chart.draw()

                rows = self.output.print_table.call_args.args[0]
                slices = chart._option()["series"][0]["data"]
                self.assertEqual(
                    rows, [["Doors", "Open", "12"], ["Doors", "Slice 2", "7"]]
                )
                self.assertEqual(
                    [row[1] for row in rows], [item["name"] for item in slices]
                )

    def test_chart_and_preset_options_keep_unicode_and_escape_script_markup(self):
        """Preserve mixed-script labels in the option and preset hooks."""
        label = "\u0414\u0432\u0435\u0440\u044c caf\u00e9 </script>"
        chart = self.chart_module.EChartsChart(self.output, "bar")
        chart.set_title(label)
        chart.data.labels = [label]
        chart.data.new_dataset(label).data = [5]
        chart.draw()
        initializer = self.output.inject_script.call_args.args[0]
        self.assertIn(label.replace("<", "\\u003c"), initializer)
        option = json.loads(
            initializer.split("const option = ", 1)[1].split(";\n", 1)[0]
        )
        self.assertEqual(option["title"]["text"], label)
        self.assertEqual(option["xAxis"]["data"], [label])
        self.assertEqual(option["series"][0]["name"], label)

        race = self.presets.EChartsRace(self.output, "bar", 1000)
        race.data.labels = ["Start", label]
        race.data.new_dataset("Doors").data = [1, 4]
        race.draw()
        initializer = self.output.inject_script.call_args.args[0]
        labels = initializer.split("const labels = ", 1)[1].split(";\n", 1)[0]
        self.assertIn(label.replace("<", "\\u003c"), labels)
        self.assertEqual(json.loads(labels), ["Start", label])

        drilldown = self.presets.EChartsDrilldown(self.output)
        drilldown.data.new_dataset("Doors").data = [(label, [(label, 4)])]
        drilldown.draw()
        initializer = self.output.inject_script.call_args.args[0]
        groups = initializer.split("new Map(", 1)[1].split(".map(", 1)[0]
        self.assertIn(label.replace("<", "\\u003c"), groups)
        self.assertEqual(json.loads(groups)[0]["rows"], [[label, 4]])

    def test_renderer_uses_text_tooltips_with_unmodified_chart_labels(self):
        """Keep model labels literal even when a tooltip requests HTML."""
        chart = self.chart_module.EChartsChart(self.output, "rounded_doughnut")
        label = "{tag|Door} <b>Model label</b> & text"
        chart.data.labels = [label]
        chart.data.new_dataset("Doors").data = [7]
        chart.extra["tooltip"] = {
            "trigger": "item",
            "renderMode": "html",
            "formatter": "{b}: {c}",
        }
        chart.draw()

        initializer = self.output.inject_script.call_args.args[0]
        option = json.loads(
            initializer.split("const option = ", 1)[1].split(";\n", 1)[0]
        )
        self.assertEqual(option["series"][0]["data"][0]["name"], label)
        self.assertIn('tooltip.renderMode = "richText";', initializer)
        self.assertIn("echarts.format.formatTpl(template, params, false)", initializer)
        self.assertIn(
            "echarts.time.format(first.axisValue, formatter, option.useUTC)",
            initializer,
        )
        self.assertIn("normalize(series, false);", initializer)
        self.assertIn("normalize(item, false);", initializer)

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
