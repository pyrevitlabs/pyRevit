"""Build ECharts charts and gauges for WebView2 output."""

import json
import random
import re
import uuid
from numbers import Number
from xml.sax.saxutils import escape

from pyrevit.compat import safe_strtype

_CDN = "https://cdn.jsdelivr.net/npm/echarts@5.5.1/dist/echarts.min.js"
_CDN_INTEGRITY = (
    "sha384-Mx5lkUEQPM1pOJCwFtUICyX45KNojXbkWdYhkKUKsbv391mavbfoAmONbzkgYPzR"
)
_TABLE_MARKUP = re.compile(r"[&<>|\[\]\x60*_\\\r\n\t]")

_RENDER = """
(function () {
    const chartId = %s;
    const option = %s;
    const prepare = %s;
    const attach = %s;
    const fallback = %s;

    function showFallback(container, error) {
        const message = document.createElement("p");
        message.textContent = "Could not render ECharts. " +
            (error?.message || "Check access to cdn.jsdelivr.net and the chart options.");
        container.replaceChildren(message);
        container.style.height = "auto";
        const [rows, columns, title] = fallback;
        if (!rows.length) return;

        const table = document.createElement("table");
        table.createCaption().textContent = title;
        const header = table.createTHead().insertRow();
        for (const name of columns) {
            const cell = document.createElement("th");
            cell.scope = "col";
            cell.textContent = name;
            header.appendChild(cell);
        }
        const body = table.createTBody();
        for (const values of rows) {
            const row = body.insertRow();
            for (const value of values) row.insertCell().textContent = value;
        }
        container.appendChild(table);
    }

    const asList = value => Array.isArray(value) ? value : [value];

    function literalTooltipText(value) {
        return String(value).replace(/\\{[a-zA-Z0-9_]+\\|[^}]*\\}/g,
            token => "{pyrevitLiteral|" + token + "}");
    }

    function defaultTextTooltip(params) {
        const items = asList(params);
        const first = items[0];
        const axis = Array.isArray(params);
        const series = asList(option.series);
        const header = axis ? first?.axisValueLabel : series[first?.seriesIndex]?.name;
        const rows = items.map(item => {
            const spec = series[item.seriesIndex];
            const label = axis ? spec?.name : item.name;
            const values = asList(item.value);
            if (spec?.type === "radar") {
                const radars = asList(option.radar);
                const radar = spec.radarId == null
                    ? radars[spec.radarIndex || 0]
                    : radars.find(radar => radar?.id === spec.radarId);
                const scores = values.map((value, index) => {
                    const axisName = radar?.indicator?.[index]?.name;
                    return literalTooltipText(axisName ? axisName + ": " + value : value);
                });
                return [(item.marker || "") + literalTooltipText(label || ""), ...scores].join("\\n");
            }
            const value = values.join(", ");
            const row = label && label !== header ? label + ": " + value : value;
            return (item.marker || "") + literalTooltipText(row);
        });
        return (header ? literalTooltipText(header) + "\\n" : "") + rows.join("\\n");
    }

    function configureTextTooltips(echarts, option, hasDeferredLabels) {
        const containsClosingBrace = value => {
            if (typeof value === "string") return value.includes("}");
            return value && typeof value === "object"
                && Object.entries(value).some(([key, child]) =>
                    !["tooltip", "title", "formatter"].includes(key) && containsClosingBrace(child));
        };
        const needsLiteralDefault = hasDeferredLabels || containsClosingBrace(option);
        const normalize = (owner, useDefault) => {
            for (const tooltip of asList(owner?.tooltip)) {
                if (!tooltip || typeof tooltip !== "object") continue;
                tooltip.renderMode = "richText";
                const formatter = tooltip.formatter;
                if (typeof formatter === "string") {
                    tooltip.formatter = params => {
                        const first = asList(params)[0];
                        const template = first?.axisType?.includes("time")
                            ? echarts.time.format(first.axisValue, formatter, option.useUTC)
                            : formatter;
                        return literalTooltipText(echarts.format.formatTpl(template, params, false));
                    };
                } else if (typeof formatter === "function") {
                    tooltip.formatter = (...args) => literalTooltipText(formatter(...args));
                } else if (useDefault && formatter == null) {
                    tooltip.formatter = defaultTextTooltip;
                }
            }
        };

        normalize(option, needsLiteralDefault);
        for (const series of asList(option.series)) {
            normalize(series, false);
            if (Array.isArray(series?.data)) {
                for (const item of series.data) normalize(item, false);
            }
        }
    }

    function mount() {
        const container = document.getElementById(chartId);
        if (!container) return false;
        if (!window.pyrevitEChartsReady) {
            window.pyrevitEChartsReady = new Promise((resolve, reject) => {
                const library = document.createElement("script");
                library.integrity = %s;
                library.crossOrigin = "anonymous";
                library.src = %s;
                library.onload = () => window.echarts
                    ? resolve(window.echarts)
                    : reject(new Error("ECharts did not initialize."));
                library.onerror = () => reject(new Error("The verified ECharts script could not load."));
                document.head.appendChild(library);
            });
            window.pyrevitEChartsReady.catch(() => { delete window.pyrevitEChartsReady; });
        }
        let chart;
        window.pyrevitEChartsReady.then(async echarts => {
            const hasDeferredLabels = await prepare(echarts, option, container);
            configureTextTooltips(echarts, option, hasDeferredLabels);
            chart = echarts.init(container);
            chart.setOption(option);
            attach(chart, option, container);
            new ResizeObserver(() => chart.resize()).observe(container);
        }).catch(error => {
            chart?.dispose();
            console.error(error);
            showFallback(container, error);
        });
        return true;
    }
    if (!mount()) {
        const observer = new MutationObserver(() => {
            if (mount()) observer.disconnect();
        });
        observer.observe(document.body, {childList: true, subtree: true});
    }
})();
"""


def _js_data(value):
    return json.dumps(value, ensure_ascii=False, allow_nan=False).replace(
        "<", "\\u003c"
    )


def _literal_table_text(value):
    if value is None:
        return ""
    return _TABLE_MARKUP.sub(
        lambda match: "&#{};".format(ord(match.group())), safe_strtype(value)
    )


class EChartsDataset(object):
    """Holds chart values and styles or one gauge reading."""

    def __init__(self, label):
        self.label = label
        self.data = []
        self.backgroundColor = None
        self._item_styles = {}
        self._radar_style = {}

    def set_color(self, color, green=None, blue=None, alpha=1):
        """Set the series color from a CSS string or RGBA components."""
        if green is None and blue is None:
            self.backgroundColor = color
        else:
            self.backgroundColor = "rgba({},{},{},{})".format(color, green, blue, alpha)

    def set_item_style(self, index, color=None, border_radius=None):
        """Style one data point by its zero-based position in this dataset."""
        style = {}
        if color is not None:
            style["color"] = color
        if border_radius is not None:
            style["borderRadius"] = border_radius
        self._item_styles[index] = style

    def set_fill(self, color=None, opacity=0.25):
        """Set a radar profile's fill color and opacity from 0 to 1."""
        if not 0 <= opacity <= 1:
            raise ValueError("Radar fill opacity must be between 0 and 1.")
        fill = {"opacity": opacity}
        if color is not None:
            fill["color"] = color
        self._radar_style["areaStyle"] = fill

    def set_line(self, color=None, width=None, style=None, hover_width=None):
        """Set a radar profile's line color, width, dash style, or hover width."""
        line = self._radar_style.setdefault("lineStyle", {})
        for key, value in (("color", color), ("width", width), ("type", style)):
            if value is not None:
                line[key] = value
        if hover_width is not None:
            self._radar_style.setdefault("emphasis", {})["lineStyle"] = {
                "width": hover_width
            }

    def set_marker(self, shape=None, size=None, border_color=None, border_width=None):
        """Set radar marker shape, size, and outline. Sizes are in pixels."""
        if shape is not None:
            self._radar_style["symbol"] = shape
        if size is not None:
            self._radar_style["symbolSize"] = size
        outline = self._radar_style.setdefault("itemStyle", {})
        if border_color is not None:
            outline["borderColor"] = border_color
        if border_width is not None:
            outline["borderWidth"] = border_width

    def set_score_labels(self, mode="always"):
        """Show radar scores beside markers using always, hover, or hidden."""
        if mode not in ("always", "hover", "hidden"):
            raise ValueError("Radar label mode must be 'always', 'hover', or 'hidden'.")
        self._radar_style["label"] = {"show": mode == "always"}
        self._radar_style.setdefault("emphasis", {})["label"] = {
            "show": mode != "hidden"
        }

    def set_value(self, value):
        """Set the gauge reading using the same data list as a bar series."""
        self.data = [value]

    def _series_values(self, default_color=None):
        values = []
        for index, value in enumerate(self.data):
            if default_color is None and index not in self._item_styles:
                values.append(value)
                continue
            style = {} if default_color is None else {"color": default_color}
            style.update(self._item_styles.get(index, {}))
            values.append({"value": value, "itemStyle": style})
        return values

    def _gauge_value(self):
        value = {"name": self.label, "value": next(iter(self.data), None)}
        if self.backgroundColor is not None:
            value["itemStyle"] = {"color": self.backgroundColor}
        return value


class EChartsData(object):
    """Stores category labels and datasets in display order."""

    def __init__(self):
        self.labels = []
        self.datasets = []

    def new_dataset(self, name):
        """Create a named chart dataset or gauge reading."""
        dataset = EChartsDataset(name)
        self.datasets.append(dataset)
        return dataset


def _css_size(value):
    return "{}px".format(value) if isinstance(value, Number) else value


class EChartsChart(object):
    """Configure and render an ECharts chart in a pyRevit output window."""

    def __init__(
        self,
        output,
        chart_type,
        pad_angle=0,
        axis_labels=("X", "Y"),
        radar_layout="overlay",
    ):
        self._output = output
        self._chart_type = chart_type
        self._pad_angle = pad_angle
        self._axis_labels = axis_labels
        self._radar_layout = radar_layout
        self._radar_grid = {}
        self._radar_scales = {}
        self._title = None
        self._width = "100%"
        self._height = 320
        self._style = None
        self._min = 0
        self._max = 100
        self._value_format = "{value}"
        self._smooth = False
        self._area = False
        self._stack = None
        self.data = EChartsData()
        self.extra = {}

    def set_title(self, text):
        """Set the title drawn inside the chart."""
        self._title = text

    def set_width(self, value):
        """Set the width in pixels or as a CSS length."""
        self._width = value

    def set_height(self, value):
        """Set the height in pixels or as a CSS length."""
        self._height = value

    def set_style(self, css):
        """Replace the default container sizing with inline CSS."""
        self._style = css

    def set_smooth(self, smooth=True):
        """Smooth line series using a boolean or a strength from 0 to 1."""
        self._smooth = smooth

    def set_area(self, enabled=True):
        """Fill the space below each line series."""
        self._area = enabled

    def set_stack(self, group="total"):
        """Stack line series in a shared group. Use None to disable stacking."""
        self._stack = group

    def set_min(self, value):
        """Set the lower bound of the gauge or radar scale."""
        self._min = value

    def set_max(self, value):
        """Set the upper bound of the gauge or radar scale."""
        self._max = value

    def set_radar_grid(self, shape=None, rings=None, label_color=None, label_size=None):
        """Set radar grid shape, ring count, and axis label appearance."""
        if shape is not None:
            if shape not in ("circle", "polygon"):
                raise ValueError("Radar grid shape must be 'circle' or 'polygon'.")
            self._radar_grid["shape"] = shape
        if rings is not None:
            self._radar_grid["splitNumber"] = rings
        labels = self._radar_grid.setdefault("axisName", {})
        if label_color is not None:
            labels["color"] = label_color
        if label_size is not None:
            labels["fontSize"] = label_size

    def set_radar_axis_scale(self, label, minimum=None, maximum=None):
        """Override the scale for one radar axis by its category label."""
        scale = self._radar_scales.setdefault(label, {})
        if minimum is not None:
            scale["min"] = minimum
        if maximum is not None:
            scale["max"] = maximum

    def set_value_format(self, formatter):
        """Set the gauge reading format, using {value} for the number."""
        self._value_format = formatter

    def randomize_colors(self):
        """Assign a random opaque color to each dataset."""
        for dataset in self.data.datasets:
            dataset.set_color(*(random.randint(0, 255) for _ in range(3)))

    def _pie_dataset(self):
        if len(self.data.datasets) > 1:
            raise ValueError(
                "A pie or doughnut chart takes one dataset of slice values."
            )
        return next(iter(self.data.datasets), None)

    def _pie_label(self, index):
        if index < len(self.data.labels):
            return self.data.labels[index]
        return "Slice {}".format(index + 1)

    def _pie_option(self):
        slices = []
        dataset = self._pie_dataset()
        dataset_name = dataset.label if dataset is not None else ""
        if dataset is not None:
            for index, value in enumerate(dataset._series_values()):
                item = {"name": self._pie_label(index)}
                item.update(value if isinstance(value, dict) else {"value": value})
                slices.append(item)
        series = {
            "type": "pie",
            "name": dataset_name,
            "radius": "68%",
            "center": ["50%", "48%"],
            "label": {"show": False},
            "data": slices,
        }
        if self._chart_type == "rounded_doughnut":
            series["radius"] = ["40%", "68%"]
            series["itemStyle"] = {"borderRadius": 8}
        legend = {"bottom": 0}
        if self._chart_type == "padded_pie":
            series.update(
                {
                    "radius": ["40%", "70%"],
                    "center": ["50%", "55%"],
                    "padAngle": self._pad_angle,
                    "avoidLabelOverlap": False,
                    "itemStyle": {"borderRadius": 10},
                    "label": {"show": False, "position": "center"},
                    "emphasis": {
                        "label": {"show": True, "fontSize": 22, "fontWeight": "bold"}
                    },
                    "labelLine": {"show": False},
                }
            )
            legend = {"top": 32, "left": "center"}
        return {
            "tooltip": {"trigger": "item", "formatter": "{b}: {c} ({d}%)"},
            "legend": legend,
            "series": [series],
        }

    def _validate_radar_layout(self):
        if self._radar_layout == "side_by_side" and len(self.data.datasets) > 2:
            raise ValueError(
                "Side-by-side radar takes up to two datasets. Use overlay for more."
            )

    def _radar_option(self):
        self._validate_radar_layout()
        indicators = [
            dict(
                {"name": label, "min": self._min, "max": self._max},
                **self._radar_scales.get(label, {}),
            )
            for label in self.data.labels
        ]
        profiles = []
        for dataset in self.data.datasets:
            profile = {"name": dataset.label, "value": dataset.data}
            if dataset.backgroundColor is not None:
                profile["itemStyle"] = {"color": dataset.backgroundColor}
                profile["lineStyle"] = {"color": dataset.backgroundColor}
            profiles.append(profile)
        radar = {
            "center": ["50%", "51%"],
            "radius": "58%",
            "indicator": indicators,
        }
        if self._chart_type == "customized_radar":
            radar.update(
                {
                    "shape": "circle",
                    "splitNumber": 4,
                    "axisName": {"color": "#245685"},
                    "splitArea": {
                        "areaStyle": {
                            "color": ["#f5fcfd", "#e5f7fa", "#cbeef5", "#b3e4ef"]
                        }
                    },
                    "splitLine": {"lineStyle": {"color": "#8bc6d5"}},
                }
            )
            for index, profile in enumerate(profiles):
                profile["areaStyle"] = {"opacity": 0.25}
                if index % 2:
                    profile["symbol"] = "rect"
                    profile.setdefault("lineStyle", {})["type"] = "dashed"
        for key, value in self._radar_grid.items():
            if key == "axisName":
                radar.setdefault(key, {}).update(value)
            else:
                radar[key] = value
        for dataset, profile in zip(self.data.datasets, profiles):
            for key, value in dataset._radar_style.items():
                if isinstance(value, dict):
                    profile.setdefault(key, {}).update(value)
                else:
                    profile[key] = value
        series = [{"type": "radar", "data": profiles}]
        if self._radar_layout == "side_by_side" and len(profiles) == 2:
            radar = [
                dict(radar, center=[center, "51%"], radius="46%")
                for center in ("25%", "75%")
            ]
            series = [
                {"type": "radar", "radarIndex": index, "data": [profile]}
                for index, profile in enumerate(profiles)
            ]
        return {
            "tooltip": {"trigger": "item"},
            "legend": {"bottom": 0, "data": [profile["name"] for profile in profiles]},
            "radar": radar,
            "series": series,
        }

    def _gauge_option(self):
        return {
            "tooltip": {"formatter": "{b}: {c}"},
            "series": [
                {
                    "type": "gauge",
                    "min": self._min,
                    "max": self._max,
                    "progress": {"show": True},
                    "detail": {
                        "valueAnimation": False,
                        "formatter": self._value_format,
                    },
                    "data": [dataset._gauge_value() for dataset in self.data.datasets],
                }
            ],
        }

    def _option(self):
        if self._chart_type == "gauge":
            option = self._gauge_option()
        elif self._chart_type in ("radar", "customized_radar"):
            option = self._radar_option()
        elif self._chart_type in ("rounded_doughnut", "padded_pie"):
            option = self._pie_option()
        else:
            series = []
            for dataset in self.data.datasets:
                chart_series = {
                    "name": dataset.label,
                    "type": self._chart_type,
                    "data": dataset._series_values(),
                }
                if dataset.backgroundColor is not None:
                    chart_series["itemStyle"] = {"color": dataset.backgroundColor}
                    if self._chart_type == "line":
                        chart_series["lineStyle"] = {"color": dataset.backgroundColor}
                if self._chart_type == "line" and self._area:
                    chart_series["areaStyle"] = {}
                if self._chart_type == "line" and self._smooth:
                    chart_series["smooth"] = self._smooth
                if self._chart_type == "line" and self._stack:
                    chart_series["stack"] = self._stack
                series.append(chart_series)
            option = {
                "tooltip": {"trigger": "axis"},
                "legend": {"bottom": 0} if len(series) > 1 else {"show": False},
                "xAxis": {"type": "category", "data": self.data.labels},
                "yAxis": {"type": "value", "minInterval": 1},
                "series": series,
            }
            if self._chart_type == "scatter":
                x_label, y_label = self._axis_labels
                option["tooltip"] = {"trigger": "item"}
                option["xAxis"] = {
                    "type": "value",
                    "name": x_label,
                    "nameLocation": "middle",
                    "nameGap": 28,
                }
                option["yAxis"] = {
                    "type": "value",
                    "name": y_label,
                    "nameLocation": "middle",
                    "nameGap": 36,
                }
                option["grid"] = {"left": 72, "bottom": 78 if len(series) > 1 else 60}
            elif len(series) > 1:
                option["grid"] = {"bottom": 60}
        if self._title is not None:
            option["title"] = {"text": self._title}
        option.update(self.extra)
        return option

    def _fallback_data(self):
        rows = []
        if self._chart_type == "gauge":
            for dataset in self.data.datasets:
                rows.append([dataset.label, dataset._gauge_value()["value"]])
            columns = ["Reading", "Value"]
        elif self._chart_type == "scatter":
            for dataset in self.data.datasets:
                for x, y in dataset.data:
                    rows.append([dataset.label, x, y])
            columns = ["Series"] + list(self._axis_labels)
        elif self._chart_type in ("radar", "customized_radar"):
            self._validate_radar_layout()
            rows = [
                [dataset.label, label, score]
                for dataset in self.data.datasets
                for label, score in zip(self.data.labels, dataset.data)
            ]
            columns = ["Profile", "Axis", "Score"]
        elif self._chart_type in ("rounded_doughnut", "padded_pie"):
            dataset = self._pie_dataset()
            if dataset is not None:
                rows = [
                    [dataset.label, self._pie_label(index), value]
                    for index, value in enumerate(dataset.data)
                ]
            columns = ["Series", "Category", "Value"]
        else:
            for dataset in self.data.datasets:
                for index, value in enumerate(dataset.data):
                    label = (
                        self.data.labels[index] if index < len(self.data.labels) else ""
                    )
                    rows.append([dataset.label, label, value])
            columns = ["Series", "Category", "Value"]
        return rows, columns, self._title or "Chart data"

    def _print_fallback(self):
        rows, columns, title = self._fallback_data()
        self._output.print_table(
            [[_literal_table_text(value) for value in row] for row in rows],
            columns=[_literal_table_text(column) for column in columns],
            title=_literal_table_text(title),
        )

    def _runtime_hooks(self):
        return "() => {}", "() => {}"

    def draw(self):
        """Render the chart or print its data when WebView2 is unavailable.

        Tooltips use canvas text so chart labels never become HTML elements.
        If the chart cannot load, its data appears as a table.
        """
        if not self._output.supports_messages:
            self._print_fallback()
            return

        option = self._option()
        chart_id = "echarts-" + uuid.uuid4().hex
        style = self._style
        if style is None:
            style = "width:{};height:{}".format(
                _css_size(self._width), _css_size(self._height)
            )
        option = _js_data(option)
        prepare, attach = self._runtime_hooks()
        rows, columns, title = self._fallback_data()
        fallback = (
            [
                ["" if value is None else safe_strtype(value) for value in row]
                for row in rows
            ],
            columns,
            title,
        )
        self._output.print_html(
            '<div id="{}" style="{}"></div>'.format(
                chart_id, escape(style, {'"': "&quot;"})
            )
        )
        self._output.inject_script(
            _RENDER
            % (
                _js_data(chart_id),
                option,
                prepare,
                attach,
                _js_data(fallback),
                _js_data(_CDN_INTEGRITY),
                _js_data(_CDN),
            ),
            body=True,
        )
