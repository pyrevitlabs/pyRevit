"""Regression tests for ECharts output buffering, literal data, and library loading."""

import html
import importlib.util
import json
from pathlib import Path
import re
import subprocess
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
        self.assertNotIn("const fallback = ", initializer)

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
        runtime_data = initializer.split("const runtimeData = ", 1)[1].split(";\n", 1)[
            0
        ]
        self.assertIn(label.replace("<", "\\u003c"), runtime_data)
        self.assertEqual(json.loads(runtime_data)["labels"], ["Start", label])

        drilldown = self.presets.EChartsDrilldown(self.output)
        drilldown.data.new_dataset("Doors").data = [(label, [(label, 4)])]
        drilldown.draw()
        initializer = self.output.inject_script.call_args.args[0]
        runtime_data = initializer.split("const runtimeData = ", 1)[1].split(";\n", 1)[
            0
        ]
        self.assertIn(label.replace("<", "\\u003c"), runtime_data)
        self.assertEqual(json.loads(runtime_data)["groups"][0]["rows"], [[label, 4]])

    def test_line_race_preserves_axis_overrides_and_scales_fractional_data(self):
        """Keep caller-owned options untouched through repeated draws."""
        chart = self.presets.EChartsRace(self.output, "line", 1000.0)
        chart.data.labels = ["First", "Second", "Third"]
        chart.data.new_dataset("Doors").data = [0.1, None, 0.25]
        self.assertLess(chart._option()["yAxis"]["max"], 1)

        original = {"min": -1, "max": 100}
        chart.extra["yAxis"] = original.copy()
        chart.draw()
        self.assertEqual(chart._option()["yAxis"]["max"], 100)
        self.assertEqual(chart.extra["yAxis"], original)
        self.assertIsNone(chart._playback_values()[0][1])

    def test_calendar_and_drilldown_accept_missing_values(self):
        """Use nonempty values for bounds and totals while preserving gaps."""
        calendar = self.presets.EChartsCalendar(self.output, "2026")
        calendar.data.new_dataset("Doors").data = [("2026-01-01", None)]
        self.assertEqual(calendar._option()["visualMap"]["max"], 1)
        drill = self.presets.EChartsDrilldown(self.output)
        drill.data.new_dataset("Doors").data = [("A", [("Missing", None), ("B", 7)])]
        self.assertEqual(drill._option()["series"][0]["data"][0]["value"], 7)
        self.assertEqual(drill._fallback_data()[0][0], ["A", "Missing", None])

    def test_chart_load_failure_builds_the_table_from_the_option(self):
        """Keep fallback rows out of the page until the browser needs them."""
        chart = self.chart_module.EChartsChart(self.output, "bar")
        label = "<unassigned> A|B"
        chart.data.labels = [label]
        chart.data.new_dataset("Doors").data = [7]
        chart.draw()
        initializer = self.output.inject_script.call_args.args[0]
        self.assertIn("function fallbackFromOption", initializer)
        self.assertNotIn("const fallback = ", initializer)
        option = json.loads(
            initializer.split("const option = ", 1)[1].split(";\n", 1)[0]
        )
        self.assertEqual(option["xAxis"]["data"], [label])
        self.assertEqual(option["series"][0]["data"], [7])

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

    def test_render_script_handles_safe_tooltips_and_fallback(self):
        """Execute the generated JavaScript for both success and load failure."""
        chart = self.chart_module.EChartsChart(self.output, "radar")
        chart.data.labels = ["{3D} Cost", "Quality"]
        chart.data.new_dataset("<b>Option A</b>").data = [70, 90]
        chart.draw()
        fixtures = {"radar": self.output.inject_script.call_args.args[0]}
        chart.data.labels = ["Cost", "Quality"]
        chart.set_title("Radar {3D}")
        chart.draw()
        fixtures["titleOnly"] = self.output.inject_script.call_args.args[0]

        drilldown = self.presets.EChartsDrilldown(self.output)
        drilldown.extra["title"] = None
        drilldown.data.new_dataset("Doors").data = [
            ("Lobby", [("{tag|Door}", 4), (7, 2)])
        ]
        drilldown.draw()
        fixtures["drilldown"] = self.output.inject_script.call_args.args[0]

        bars = self.presets.EChartsGLChart(self.output, "bar3D")
        bars.data.new_dataset("Doors").data = [("A", "B", 7)]
        bars.draw()
        fixtures["bar3D"] = self.output.inject_script.call_args.args[0]

        scatter_js = self.chart_module.EChartsChart(self.output, "scatter")
        scatter_js.data.new_dataset("Points").data = [(1, 2, 8), None]
        scatter_js.draw()
        fixtures["scatter"] = self.output.inject_script.call_args.args[0]

        unterminated = self.chart_module.EChartsChart(self.output, "bar")
        unterminated.data.labels = ["Phase 2"]
        unterminated.data.new_dataset("Pipe {DN|50").data = [12000.5]
        unterminated.draw()
        fixtures["unterminated"] = self.output.inject_script.call_args.args[0]
        script = """
const assert = require("node:assert/strict");
const vm = require("node:vm");
const sources = JSON.parse(require("node:fs").readFileSync(0, "utf8"));
function element() {
    return {
        children: [], style: {},
        addEventListener(name, callback) {this[name] = callback;},
        appendChild(child) {this.children.push(child); return child;},
        replaceChildren(...children) {this.children = children;},
        remove() {},
        createCaption() {return this.appendChild(element());},
        createTHead() {return this.appendChild(element());},
        createTBody() {return this.appendChild(element());},
        insertRow() {return this.appendChild(element());},
        insertCell() {return this.appendChild(element());}
    };
}
async function run(kind, blocked = false) {
    const updates = [];
    const events = {};
    const root = element();
    const document = {
        getElementById: () => root,
        createElement: element,
        head: {appendChild: script => blocked ? script.onerror() : script.onload()}
    };
    const chart = {
        setOption: value => updates.push(value),
        on: (name, query, callback) => {events[name] = callback;}
    };
    const echarts = {init: () => chart};
    const context = {document, window: {echarts,
        pyrevitEChartsGLReady: Promise.resolve()},
        ResizeObserver: class {observe() {}}, console: {error() {}},
        setTimeout, clearTimeout};
    vm.runInNewContext(sources[kind], context);
    await new Promise(resolve => setImmediate(resolve));
    const option = updates[0];
    if (blocked === "timeout") {
        assert.match(root.children[0].textContent, /timed out/i);
    } else if (blocked) {
        assert.match(root.children[0].textContent, /Could not render/);
        if (kind === "bar3D") {
            const headerCells = root.children[1].children[1].children[0].children;
            assert.deepEqual(headerCells.map(cell => cell.textContent), ["Series", "X", "Y", "Z"]);
            const rowCells = root.children[1].children[2].children[0].children;
            assert.deepEqual(rowCells.map(cell => cell.textContent), ["Doors", "A", "B", "7"]);
        } else if (kind === "scatter") {
            const row0 = root.children[1].children[2].children[0].children;
            const row1 = root.children[1].children[2].children[1].children;
            assert.deepEqual(row0.map(cell => cell.textContent), ["Points", "1", "2"]);
            assert.deepEqual(row1.map(cell => cell.textContent), ["Points", "", ""]);
        } else {
            const cells = root.children[1].children[2].children[0].children;
            assert.deepEqual(cells.map(cell => cell.textContent), ["<b>Option A</b>", "{3D} Cost", "70"]);
        }
    } else if (kind === "titleOnly") {
        assert.equal(option.tooltip.renderMode, "richText");
        assert.equal(option.tooltip.formatter, undefined);
    } else if (kind === "unterminated") {
        assert.equal(option.tooltip.renderMode, "richText");
        assert.equal(typeof option.tooltip.formatter, "function");
        const text = option.tooltip.formatter([{seriesIndex:0, axisValueLabel:"Phase 2", value:12000.5}]);
        assert.equal(text, "Phase 2\\nPipe {pyrevitLiteral|{}DN|50: 12000.5");
        context.window.echarts.format = {addCommas: v => "12,000.5"};
        const formatted = option.tooltip.formatter([{seriesIndex:0, axisValueLabel:"Phase 2", value:12000.5}]);
        assert.equal(formatted, "Phase 2\\nPipe {pyrevitLiteral|{}DN|50: 12,000.5");
    } else if (kind === "drilldown") {
        assert.equal(option.title, null);
        events.click({data:{groupId:"category-0"}});
        const detail = updates[1];
        assert.equal(detail.xAxis.data[0], "{tag|Door}");
        assert.equal(detail.title, undefined);
        const text = option.tooltip.formatter({seriesIndex:0, name:detail.xAxis.data[0], value:4});
        assert.equal(text, "{pyrevitLiteral|{}tag|Door}: 4");
        const back = root.children[0];
        assert.equal(back.hidden, false);
        back.click();
        assert.equal(back.hidden, true);
        assert.equal(updates[2].xAxis.data[0], "Lobby");
        assert.equal(updates[2].title, undefined);
    } else if (kind === "bar3D") {
        assert.equal(option.grid3D.axisPointer.label.formatter("7"), "7");
    } else {
        assert.equal(option.tooltip.renderMode, "richText");
        const text = option.tooltip.formatter({seriesIndex:0, name:"<b>Option A</b>", value:[70,90]});
        assert(text.includes("<b>Option A</b>"));
        assert(text.includes("{pyrevitLiteral|{}3D} Cost: 70"));
        assert(text.includes("Quality: 90"));
        assert(!text.includes("series 0"));
    }
}
async function runLateMountAndTimeout(source) {
    let mounted = false;
    let observerCallback;
    let observerDisconnected = false;
    const root = element();
    const pendingTimeouts = [];
    const chart = {setOption() {}, on() {}};
    const document = {
        body: {},
        getElementById: () => mounted ? root : null,
        createElement: element,
        head: {appendChild() {}}
    };
    const context = {
        document,
        window: {echarts: {init: () => chart}},
        ResizeObserver: class {observe() {}},
        MutationObserver: class {
            constructor(callback) {observerCallback = callback;}
            observe() {}
            disconnect() {observerDisconnected = true;}
        },
        console: {error() {}},
        setTimeout: fn => {pendingTimeouts.push(fn); return pendingTimeouts.length;},
        clearTimeout() {}
    };
    vm.runInNewContext(source, context);
    assert.equal(pendingTimeouts.length, 0);
    mounted = true;
    observerCallback();
    assert.equal(observerDisconnected, true);
    assert.equal(pendingTimeouts.length, 1);
    pendingTimeouts[0]();
    await new Promise(resolve => setImmediate(resolve));
    assert.match(root.children[0].textContent, /timed out/i);
    assert.equal(context.window.pyrevitEChartsReady, undefined);
}
Promise.all([
    run("radar"),
    run("radar", true),
    run("titleOnly"),
    run("unterminated"),
    run("drilldown"),
    run("bar3D"),
    run("bar3D", true),
    run("scatter", true),
    runLateMountAndTimeout(sources.radar)
]).catch(error => {
    console.error(error);
    process.exitCode = 1;
});
"""
        result = subprocess.run(
            ["node", "-e", script],
            input=json.dumps(fixtures),
            encoding="utf-8",
            capture_output=True,
            timeout=15,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stderr)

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

    def test_review_followups_for_scales_merges_and_invalid_setters(self):
        """Lock the scale, merge, and validation fixes from the #4299 review."""
        bar = self.chart_module.EChartsChart(self.output, "bar")
        bar.data.labels = ["A"]
        bar.data.new_dataset("Doors").data = [0.12]
        self.assertNotIn("minInterval", bar._option()["yAxis"])
        bar.data.datasets[0].data = [4]
        self.assertEqual(bar._option()["yAxis"]["minInterval"], 1)
        with self.assertRaises(ValueError):
            bar.set_smooth()
        bar.extra = {"xAxis": {"axisLabel": {"rotate": 45}}}
        self.assertEqual(bar._option()["xAxis"]["data"], ["A"])
        self.assertEqual(bar._option()["xAxis"]["axisLabel"]["rotate"], 45)

        scatter = self.chart_module.EChartsChart(self.output, "scatter")
        scatter.data.new_dataset("Points").data = [(1, 2, 8), None]
        scatter.draw()
        self.assertEqual(scatter._fallback_data()[0], [["Points", 1, 2], ["Points", None, None]])

        radar = self.chart_module.EChartsChart(self.output, "radar")
        radar.data.labels = ["Cost"]
        radar.data.new_dataset("A").data = [1450]
        self.assertEqual(radar._option()["radar"]["indicator"][0]["max"], 1450)

        line = self.chart_module.EChartsChart(self.output, "line")
        line.data.labels = ["A"]
        line.data.new_dataset("Doors").data = [float("nan")]
        line.draw()
        option = json.loads(
            self.output.inject_script.call_args.args[0].split("const option = ", 1)[1].split(";\n", 1)[0]
        )
        self.assertIsNone(option["series"][0]["data"][0])

        pie = self.chart_module.EChartsChart(self.output, "pie")
        self.assertEqual(pie._option()["series"][0]["radius"], "68%")
        with self.assertRaises(ValueError):
            self.presets.EChartsRace(self.output, "area", 1000)

        bar.set_stack("total")
        self.assertEqual(bar._option()["series"][0]["stack"], "total")
        with self.assertRaises(ValueError):
            bar.set_max(10)

        drilldown = self.presets.EChartsDrilldown(self.output)
        drilldown.data.new_dataset("Doors").data = [
            ("A", [("Missing", float("nan")), ("B", 7)])
        ]
        self.assertEqual(drilldown._option()["series"][0]["data"][0]["value"], 7)
        with self.assertRaises(ValueError):
            drilldown.set_stack()
        drilldown.data.new_dataset("Extra").data = []
        with self.assertRaises(ValueError):
            drilldown._option()

        line_race = self.presets.EChartsRace(self.output, "line", 1000)
        line_race.data.labels = ["First", "Second"]
        line_race.data.new_dataset("Doors").data = [4, float("nan")]
        line_race.set_stack("total")
        line_race.extra = {"grid": {"top": 90}}
        race_option = line_race._option()
        self.assertIsInstance(race_option["yAxis"]["max"], int)
        self.assertEqual(race_option["grid"]["left"], 56)
        self.assertEqual(race_option["grid"]["top"], 90)
        self.assertEqual(race_option["series"][0]["stack"], "total")
        with self.assertRaises(ValueError):
            self.presets.EChartsRace(self.output, "line", 50)
        bad_race = self.presets.EChartsRace(self.output, "bar", 1000)
        bad_race.data.labels = ["First", "Second"]
        bad_race.data.new_dataset("Doors").data = [1]
        with self.assertRaises(ValueError):
            bad_race._option()

        bar_race = self.presets.EChartsRace(self.output, "bar", 1000)
        bar_race.data.labels = ["First", "Second"]
        bar_race.data.new_dataset("Doors").data = [10, float("inf")]
        self.assertIsInstance(bar_race._option()["xAxis"]["max"], int)
        with self.assertRaises(ValueError):
            bar_race.set_stack()

        calendar = self.presets.EChartsCalendar(self.output, "2026")
        calendar.data.new_dataset("Doors").data = [("2026-01-01", float("inf"))]
        self.assertEqual(calendar._option()["visualMap"]["max"], 1)
        self.assertEqual(
            calendar._fallback_data()[0], [["Doors", "2026-01-01", float("inf")]]
        )

        gl = self.presets.EChartsGLChart(self.output, "scatter3D")
        gl.data.new_dataset("Points").data = [(1, 2, 3, 4), None]
        self.assertEqual(gl._option()["series"][0]["type"], "scatter3D")
        self.assertEqual(
            gl._fallback_data()[0], [["Points", 1, 2, 3], ["Points", None, None, None]]
        )
        with self.assertRaises(ValueError):
            self.presets.EChartsGLChart(self.output, "mesh")

        stage = self.presets.EChartsGaugePreset(self.output, "stage")
        stage.set_title("Stage")
        stage.data.new_dataset("Readiness").set_value(50)
        self.assertEqual(stage._option()["title"]["text"], "Stage")
        self.assertEqual(stage._runtime_hooks(), ("() => {}", "() => {}"))
        grade = self.presets.EChartsGaugePreset(self.output, "grade")
        self.assertEqual(grade._option()["series"][0]["startAngle"], 180)
        self.assertIn("axisLabel.formatter", grade._runtime_hooks()[0])
        with self.assertRaises(ValueError):
            self.presets.EChartsGaugePreset(self.output, "dial")
        with self.assertRaises(ValueError):
            stage.set_bands([(0.5, "red")])

        custom_radar = self.chart_module.EChartsChart(
            self.output, "customized_radar", radar_layout="side_by_side"
        )
        custom_radar.set_min(0)
        custom_radar.set_max(100)
        custom_radar.set_radar_grid(
            shape="circle", rings=4, label_color="#111", label_size=11
        )
        custom_radar.set_radar_axis_scale("Cost", minimum=10, maximum=90)
        custom_radar.data.labels = ["Cost", "Quality"]
        p1 = custom_radar.data.new_dataset("A")
        p1.data = [40, 80]
        p1.set_color(10, 20, 30, 0.8)
        p1.set_fill("#123456", opacity=0.3)
        p1.set_line("#123456", width=2, style="dashed", hover_width=4)
        p1.set_marker("rect", size=6, border_color="#fff", border_width=1)
        p1.set_score_labels("always")
        p2 = custom_radar.data.new_dataset("B")
        p2.data = [50, 70]
        radar_opt = custom_radar._option()
        self.assertEqual(len(radar_opt["radar"]), 2)
        self.assertEqual(radar_opt["radar"][0]["indicator"][0]["min"], 10)

        gauge = self.chart_module.EChartsChart(self.output, "gauge")
        gauge.set_min(10)
        gauge.set_max(90)
        gauge.set_value_format("{value}%")
        gauge.data.new_dataset("Done").set_value(45)
        self.assertEqual(gauge._option()["series"][0]["detail"]["formatter"], "{value}%")

        scatter_extra = self.chart_module.EChartsChart(self.output, "scatter")
        scatter_extra.data.new_dataset("Pts").data = [{"value": [3, 4]}, 5]
        self.assertEqual(
            scatter_extra._fallback_data()[0], [["Pts", 3, 4], ["Pts", None, 5]]
        )

        self.assertNotIn("isfinite", (_OUTPUT / "echarts.py").read_text(encoding="utf-8"))
        self.assertNotIn(
            "isfinite", (_OUTPUT / "echarts_presets.py").read_text(encoding="utf-8")
        )

    def test_eleven_factory_families_and_validation_on_output_window(self):
        """Expose only the 11 agreed ECharts factories and reject invalid variants."""
        output_init = _OUTPUT / "__init__.py"

        def make_mod(name, **attrs):
            mod = types.ModuleType(name)
            mod.__dict__.update(attrs)
            return mod

        envvars = make_mod(
            "pyrevit.coreutils.envvars",
            OUTPUT_STYLESHEET_ENVVAR="x",
            set_pyrevit_env_var=lambda *a: None,
        )
        charts = make_mod("pyrevit.coreutils.charts")
        logger = make_mod("pyrevit.coreutils.logger", get_logger=lambda name: Mock())
        coreutils = make_mod(
            "pyrevit.coreutils", envvars=envvars, charts=charts, logger=logger
        )
        linkmaker = make_mod("pyrevit.output.linkmaker")
        events = make_mod("pyrevit.revit.events")
        output_pkg = make_mod(
            "pyrevit.output",
            linkmaker=linkmaker,
            echarts=self.chart_module,
            echarts_presets=self.presets,
        )
        modules = {
            "pyrevit": make_mod(
                "pyrevit",
                HOST_APP=None,
                EXEC_PARAMS=None,
                DB=None,
                framework=None,
                coreutils=coreutils,
            ),
            "pyrevit.compat": make_mod(
                "pyrevit.compat", IRONPY=False, PY3=True, safe_strtype=str
            ),
            "pyrevit.coreutils": coreutils,
            "pyrevit.coreutils.envvars": envvars,
            "pyrevit.coreutils.charts": charts,
            "pyrevit.coreutils.logger": logger,
            "pyrevit.runtime": make_mod("pyrevit.runtime"),
            "pyrevit.runtime.types": make_mod(
                "pyrevit.runtime.types", ScriptConsoleManager=None, ScriptOutput=None
            ),
            "pyrevit.userconfig": make_mod(
                "pyrevit.userconfig",
                user_config=types.SimpleNamespace(output_stylesheet=None),
            ),
            "pyrevit.output": output_pkg,
            "pyrevit.output.linkmaker": linkmaker,
            "pyrevit.output.echarts": self.chart_module,
            "pyrevit.output.echarts_presets": self.presets,
            "pyrevit.revit": make_mod("pyrevit.revit", events=events),
            "pyrevit.revit.events": events,
        }
        with patch.dict(sys.modules, modules):
            spec = importlib.util.spec_from_file_location(
                "pyrevit_output_test", output_init
            )
            module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(module)
            window = module.PyRevitOutputWindow.__new__(module.PyRevitOutputWindow)
            factories = sorted(
                name for name in dir(window) if name.startswith("make_echarts_")
            )
            self.assertEqual(
                factories,
                [
                    "make_echarts_bar",
                    "make_echarts_bar3d",
                    "make_echarts_bar_drilldown",
                    "make_echarts_calendar_heatmap",
                    "make_echarts_gauge",
                    "make_echarts_line",
                    "make_echarts_pie",
                    "make_echarts_race",
                    "make_echarts_radar",
                    "make_echarts_scatter",
                    "make_echarts_scatter3d",
                ],
            )
            self.assertEqual(window.make_echarts_pie("filled")._chart_type, "pie")
            self.assertEqual(
                window.make_echarts_pie("doughnut")._chart_type, "rounded_doughnut"
            )
            self.assertEqual(
                window.make_echarts_pie("padded")._chart_type, "padded_pie"
            )
            self.assertEqual(window.make_echarts_radar("default")._chart_type, "radar")
            self.assertEqual(
                window.make_echarts_radar("customized", "side_by_side")._radar_layout,
                "side_by_side",
            )
            self.assertEqual(window.make_echarts_gauge()._chart_type, "gauge")
            self.assertEqual(window.make_echarts_gauge("stage")._preset, "stage")
            self.assertEqual(window.make_echarts_race("line")._chart_type, "line")
            for bad in (
                lambda: window.make_echarts_pie("ring"),
                lambda: window.make_echarts_radar("fancy"),
                lambda: window.make_echarts_radar("default", "grid"),
                lambda: window.make_echarts_gauge("dial"),
                lambda: window.make_echarts_race("area"),
            ):
                with self.assertRaises(ValueError):
                    bad()

    def test_stacked_line_race_bounds_cover_stacked_totals(self):
        """Scale stacked line races from per-step positive and negative totals."""
        stacked = self.presets.EChartsRace(self.output, "line", 1000)
        stacked.set_stack("total")
        stacked.data.labels = ["Week 1", "Week 2"]
        stacked.data.new_dataset("Arch").data = [10, 10]
        stacked.data.new_dataset("Struct").data = [10, 10]
        self.assertEqual(stacked._option()["yAxis"]["min"], 0)
        self.assertEqual(stacked._option()["yAxis"]["max"], 21)

        signed = self.presets.EChartsRace(self.output, "line", 1000)
        signed.set_stack("total")
        signed.data.labels = ["Week 1", "Week 2"]
        signed.data.new_dataset("Arch").data = [-5, 10]
        signed.data.new_dataset("Struct").data = [-6, 15]
        self.assertEqual(signed._option()["yAxis"]["min"], -12)
        self.assertEqual(signed._option()["yAxis"]["max"], 27)

        mixed = self.presets.EChartsRace(self.output, "line", 1000)
        mixed.set_stack("total")
        mixed.data.labels = ["Week 1", "Week 2"]
        mixed.data.new_dataset("Arch").data = [10, -4]
        mixed.data.new_dataset("Struct").data = [-3, 12]
        self.assertEqual(mixed._option()["yAxis"]["min"], -5)
        self.assertEqual(mixed._option()["yAxis"]["max"], 13)

        fractional = self.presets.EChartsRace(self.output, "line", 1000)
        fractional.set_stack("total")
        fractional.data.labels = ["Week 1", "Week 2"]
        fractional.data.new_dataset("Arch").data = [0.1, 0.25]
        fractional.data.new_dataset("Struct").data = [0.2, 0.35]
        self.assertEqual(fractional._option()["yAxis"]["min"], 0)
        self.assertAlmostEqual(fractional._option()["yAxis"]["max"], 0.63)

        with_gaps = self.presets.EChartsRace(self.output, "line", 1000)
        with_gaps.set_stack("total")
        with_gaps.data.labels = ["Week 1", "Week 2"]
        with_gaps.data.new_dataset("Arch").data = [10, float("nan")]
        with_gaps.data.new_dataset("Struct").data = [None, 8]
        self.assertEqual(with_gaps._option()["yAxis"]["max"], 11)

    def test_race_and_drilldown_browser_fallbacks_preserve_full_data(self):
        """Show every race frame, bar-race label, and drill-down detail on CDN failure."""
        line_race = self.presets.EChartsRace(self.output, "line", 1000)
        line_race.set_title("Line race")
        line_race.data.labels = ["Week 1", "Week 2", "Week 3"]
        arch = line_race.data.new_dataset("Architecture")
        arch.data = [4, None, 12]
        arch.set_item_style(2, color="gold")
        line_race.data.new_dataset("Structure").data = [2, 7, 15]
        line_race.draw()
        line_race_script = self.output.inject_script.call_args.args[0]

        bar_race = self.presets.EChartsRace(self.output, "bar", 1000)
        bar_race.set_title("Bar race")
        bar_race.data.labels = ["Q1", "Q2"]
        bar_arch = bar_race.data.new_dataset("Architecture")
        bar_arch.data = [16, 24]
        bar_arch.set_color("#5470c6")
        bar_race.data.new_dataset("Structure").data = [10, 28]
        bar_race.draw()
        bar_race_script = self.output.inject_script.call_args.args[0]

        drilldown = self.presets.EChartsDrilldown(self.output)
        drilldown.set_title("Model elements")
        drilldown.data.new_dataset("Count").data = [
            ("Walls", [("Exterior", 24), ("Interior", 18)]),
            ("Doors", [("Missing", None), ("Single", 7)]),
        ]
        drilldown.draw()
        drilldown_script = self.output.inject_script.call_args.args[0]

        fixtures = {
            "lineRace": line_race_script,
            "barRace": bar_race_script,
            "drilldown": drilldown_script,
        }
        script = """
const assert = require("node:assert/strict");
const vm = require("node:vm");
const sources = JSON.parse(require("node:fs").readFileSync(0, "utf8"));
function element() {
    return {
        children: [], style: {}, isConnected: true,
        addEventListener(name, callback) {this[name] = callback;},
        appendChild(child) {this.children.push(child); return child;},
        replaceChildren(...children) {this.children = children;},
        remove() {},
        createCaption() {return this.appendChild(element());},
        createTHead() {return this.appendChild(element());},
        createTBody() {return this.appendChild(element());},
        insertRow() {return this.appendChild(element());},
        insertCell() {return this.appendChild(element());}
    };
}
async function runFallback(kind) {
    const root = element();
    const document = {
        getElementById: () => root,
        createElement: element,
        head: {appendChild: script => script.onerror()}
    };
    const context = {
        document,
        window: {},
        ResizeObserver: class {observe() {}},
        console: {error() {}},
        setTimeout,
        clearTimeout
    };
    vm.runInNewContext(sources[kind], context);
    await new Promise(resolve => setImmediate(resolve));
    const table = root.children[1];
    return {
        caption: table.children[0].textContent,
        headers: table.children[1].children[0].children.map(cell => cell.textContent),
        rows: table.children[2].children.map(row => row.children.map(cell => cell.textContent))
    };
}
async function runPlayback(kind) {
    const updates = [];
    const intervals = [];
    const root = element();
    const document = {
        getElementById: () => root,
        createElement: element,
        head: {appendChild: script => script.onload()}
    };
    const chart = {
        isDisposed: () => false,
        setOption: value => updates.push(value)
    };
    const context = {
        document,
        window: {echarts: {init: () => chart}},
        ResizeObserver: class {observe() {}},
        console: {error() {}},
        setTimeout,
        clearTimeout,
        setInterval: fn => {intervals.push(fn); return intervals.length;},
        clearInterval() {}
    };
    vm.runInNewContext(sources[kind], context);
    await new Promise(resolve => setImmediate(resolve));
    intervals[0]();
    return updates;
}
(async () => {
    const lineTable = await runFallback("lineRace");
    assert.equal(lineTable.caption, "Line race");
    assert.deepEqual(lineTable.headers, ["Series", "Category", "Value"]);
    assert.deepEqual(lineTable.rows, [
        ["Architecture", "Week 1", "4"],
        ["Architecture", "Week 2", ""],
        ["Architecture", "Week 3", "12"],
        ["Structure", "Week 1", "2"],
        ["Structure", "Week 2", "7"],
        ["Structure", "Week 3", "15"]
    ]);

    const barTable = await runFallback("barRace");
    assert.equal(barTable.caption, "Bar race");
    assert.deepEqual(barTable.headers, ["Series", "Category", "Value"]);
    assert.deepEqual(barTable.rows, [
        ["Architecture", "Q1", "16"],
        ["Architecture", "Q2", "24"],
        ["Structure", "Q1", "10"],
        ["Structure", "Q2", "28"]
    ]);

    const drillTable = await runFallback("drilldown");
    assert.equal(drillTable.caption, "Model elements");
    assert.deepEqual(drillTable.headers, ["Category", "Detail", "Value"]);
    assert.deepEqual(drillTable.rows, [
        ["Walls", "Exterior", "24"],
        ["Walls", "Interior", "18"],
        ["Doors", "Missing", ""],
        ["Doors", "Single", "7"]
    ]);

    const lineUpdates = await runPlayback("lineRace");
    assert.equal(lineUpdates[2].series[0].data.length, 2);
    const barUpdates = await runPlayback("barRace");
    assert.equal(barUpdates[2].title.subtext, "Q2");
})().catch(error => {
    console.error(error);
    process.exitCode = 1;
});
"""
        result = subprocess.run(
            ["node", "-e", script],
            input=json.dumps(fixtures),
            encoding="utf-8",
            capture_output=True,
            timeout=15,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
