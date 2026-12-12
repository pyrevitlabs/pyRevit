"""Build additional ECharts presets using the shared output chart API."""

import math
from numbers import Real

from pyrevit.compat import safe_strtype
from pyrevit.output.echarts import (
    EChartsChart,
    _all_integers,
    _deep_merge,
    _is_finite_real,
    _js_data,
    _point_coords,
)


class EChartsCalendar(EChartsChart):
    """Show dated counts on a calendar."""

    def __init__(self, output, start, end=None):
        super(EChartsCalendar, self).__init__(output, "heatmap")
        self._range = [start, end] if end is not None else start

    def _option(self):
        series = [
            {
                "type": "heatmap",
                "name": dataset.label,
                "coordinateSystem": "calendar",
                "data": dataset.data,
            }
            for dataset in self.data.datasets
        ]
        values = [
            value
            for dataset in self.data.datasets
            for _, value in dataset.data
            if _is_finite_real(value)
        ]
        option = {
            "title": {"text": self._title},
            "tooltip": {"position": "top"},
            "calendar": {
                "range": self._range,
                "top": 76,
                "bottom": 84,
                "left": 48,
                "right": 28,
                "cellSize": ["auto", "auto"],
                "dayLabel": {"firstDay": 1},
                "yearLabel": {"show": False},
                "itemStyle": {"borderWidth": 1, "borderColor": "#ffffff"},
            },
            "visualMap": {
                "min": 0,
                "max": max([1] + values),
                "left": "center",
                "bottom": 16,
                "orient": "horizontal",
                "inRange": {"color": ["#e2edfa", "#79b6e4", "#1d4e89"]},
            },
            "series": series,
        }
        option = _deep_merge(option, self.extra)
        return option

    def _fallback_data(self):
        rows = [
            [dataset.label] + _point_coords(entry, 2)
            for dataset in self.data.datasets
            for entry in dataset.data
        ]
        return rows, ["Series", "Date", "Value"], self._title or "Calendar data"


class EChartsGaugePreset(EChartsChart):
    """Create a stage, grade, or custom presentation of a gauge reading."""

    def __init__(self, output, preset, color="#3569b8"):
        super(EChartsGaugePreset, self).__init__(output, "gauge")
        if preset not in ("stage", "grade", "custom"):
            raise ValueError("Gauge preset must be 'stage', 'grade', or 'custom'.")
        self._preset = preset
        self._color = color
        self._bands = None

    def set_bands(self, bands):
        """Set increasing fractional endpoints and colors, ending at 1."""
        bands = list(bands)
        endpoints = [end for end, _ in bands]
        if (
            not endpoints
            or endpoints[-1] != 1
            or any(
                not previous < endpoint
                for previous, endpoint in zip([0] + endpoints, endpoints)
            )
        ):
            raise ValueError(
                "Gauge band endpoints must increase from above zero and end at 1."
            )
        self._bands = bands

    def _option(self):
        option = self._gauge_option()
        if self._title is not None:
            option["title"] = {"text": self._title}
        gauge = option["series"][0]
        gauge["progress"] = {"show": False}
        if self._preset == "stage":
            bands = self._bands or [(0.3, "#6bd5d9"), (0.7, "#399cdc"), (1, "#e86971")]
            gauge.update(
                {
                    "axisLine": {"lineStyle": {"width": 22, "color": bands}},
                    "pointer": {"itemStyle": {"color": "auto"}},
                    "axisTick": {
                        "distance": -22,
                        "length": 6,
                        "lineStyle": {"color": "#fff"},
                    },
                    "splitLine": {
                        "distance": -22,
                        "length": 18,
                        "lineStyle": {"color": "#fff", "width": 2},
                    },
                    "axisLabel": {"distance": 28},
                }
            )
        elif self._preset == "grade":
            bands = self._bands or [
                (0.25, "#e46c75"),
                (0.50, "#efc64c"),
                (0.75, "#57bdd8"),
                (1, "#61c49d"),
            ]
            gauge.update(
                {
                    "startAngle": 180,
                    "endAngle": 0,
                    "center": ["50%", "70%"],
                    "radius": "86%",
                    "splitNumber": 8,
                    "axisLine": {"lineStyle": {"width": 9, "color": bands}},
                    "pointer": {
                        "length": "60%",
                        "width": 5,
                        "itemStyle": {"color": "auto"},
                    },
                    "axisTick": {"lineStyle": {"color": "auto"}},
                    "splitLine": {"lineStyle": {"color": "auto"}, "length": 14},
                    "axisLabel": {"distance": 18},
                    "title": {"offsetCenter": [0, "43%"], "fontSize": 14},
                    "detail": dict(
                        gauge["detail"], offsetCenter=[0, "24%"], fontSize=26
                    ),
                }
            )
        else:
            gauge.update(
                {
                    "startAngle": 90,
                    "endAngle": -270,
                    "radius": "73%",
                    "axisLine": {
                        "roundCap": True,
                        "lineStyle": {
                            "width": 22,
                            "color": self._bands or [(1, "#e7edf4")],
                        },
                    },
                    "progress": {
                        "show": True,
                        "roundCap": True,
                        "width": 22,
                        "itemStyle": {"color": self._color},
                    },
                    "pointer": {"show": False},
                    "axisTick": {"show": False},
                    "splitLine": {"show": False},
                    "axisLabel": {"show": False},
                    "title": {"offsetCenter": [0, "22%"], "fontSize": 14},
                    "detail": dict(
                        gauge["detail"], offsetCenter=[0, "0%"], fontSize=38
                    ),
                }
            )
        option = _deep_merge(option, self.extra)
        return option

    def _runtime_hooks(self):
        if self._preset != "grade" or self._bands is not None:
            return super(EChartsGaugePreset, self)._runtime_hooks()
        prepare = """
        (echarts, option) => {
            const gauge = Array.isArray(option.series) ? option.series[0] : option.series;
            if (!gauge || gauge.type !== "gauge") return;
            const axisLabel = gauge.axisLabel ?? (gauge.axisLabel = {});
            if ("formatter" in axisLabel) return;
            const min = gauge.min ?? 0;
            const max = gauge.max ?? 100;
            axisLabel.formatter = value => {
                const tick = Math.round(8 * (value - min) / (max - min));
                return tick % 2 ? ["D", "C", "B", "A"][(tick - 1) / 2] : "";
            };
        }
        """
        return prepare, "() => {}"


_RACE = """
(chart, option, container) => {
    const values = asList(runtimeData?.values);
    const labels = runtimeData?.labels ?? null;
    const interval = runtimeData?.interval ?? 1000;
    const isLine = labels === null;
    const frameCount = isLine ? (values[0]?.length ?? 0) : labels.length;
    if (frameCount < 2) return;
    const frameAt = index => isLine
        ? {series: values.map(series => ({data: series.slice(0, index + 1)}))}
        : {title: {subtext: labels[index]}, series: [{data: values.map(series => series[index])}]};
    const replay = document.createElement("button");
    replay.textContent = "Replay";
    replay.type = "button";
    replay.style.cssText = "position:absolute;right:12px;top:8px;z-index:2";
    container.style.position = "relative";
    container.appendChild(replay);
    let timer;
    const start = () => {
        clearInterval(timer);
        chart.setOption(option, {notMerge: true});
        let index = 1;
        timer = setInterval(() => {
            if (!container.isConnected || chart.isDisposed() || index >= frameCount) {
                clearInterval(timer);
                return;
            }
            chart.setOption(frameAt(index++));
        }, interval);
    };
    replay.addEventListener("click", start);
    start();
}
"""


_DRILLDOWN = """
(chart, option, container) => {
    const groups = new Map(asList(runtimeData?.groups).map(group => [group.id, group]));
    const back = document.createElement("button");
    back.textContent = "Back";
    back.type = "button";
    back.hidden = true;
    const title = asList(option.title)[0];
    back.style.cssText = "position:absolute;right:12px;top:8px;z-index:2";
    container.style.position = "relative";
    container.appendChild(back);
    chart.on("click", "series.bar", event => {
        if (!back.hidden) return;
        const group = groups.get(event.data?.groupId);
        if (!group || !group.rows.length) return;
        chart.setOption({
            ...(title && { title: { subtext: group.name } }),
            xAxis: { data: group.rows.map(row => row[0]) },
            series: [{
                id: "drilldown",
                dataGroupId: group.id,
                data: group.rows.map(row => row[1]),
            }]
        });
        back.hidden = false;
    });
    back.addEventListener("click", () => {
        chart.setOption({
            ...(title && { title: { subtext: title.subtext ?? "" } }),
            xAxis: { data: option.xAxis.data },
            series: [{ id: "drilldown", dataGroupId: "", data: option.series[0].data }]
        });
        back.hidden = true;
    });
}
"""


class EChartsRace(EChartsChart):
    """Animate data series over a shared sequence of time labels."""

    def __init__(self, output, kind, interval):
        if kind not in ("line", "bar"):
            raise ValueError("Race kind must be 'line' or 'bar'.")
        super(EChartsRace, self).__init__(output, kind)
        if not isinstance(interval, Real) or not 100 <= interval < float("inf"):
            raise ValueError(
                "Race interval must be a finite number of at least 100 milliseconds."
            )
        self._interval = int(interval)

    def set_stack(self, group="total"):
        """Stack line race series in a shared group. Use None to disable stacking."""
        if self._chart_type != "line":
            raise ValueError("set_stack() applies to line charts and line races.")
        self._stack = group

    def _validate_data(self):
        labels = self.data.labels
        if not labels or any(
            len(dataset.data) != len(labels) for dataset in self.data.datasets
        ):
            raise ValueError("Each race dataset needs one value per time label.")

    def _playback_values(self):
        if self._chart_type == "line":
            return [dataset._series_values() for dataset in self.data.datasets]
        return [
            dataset._series_values(default_color=dataset.backgroundColor)
            for dataset in self.data.datasets
        ]

    def _option(self):
        self._validate_data()
        if self._chart_type == "line":
            option = super(EChartsRace, self)._option()
            option["series"] = [dict(series) for series in option["series"]]
            for dataset, series in zip(self.data.datasets, option["series"]):
                values = (
                    dataset._series_values()
                    if "series" in self.extra
                    else series["data"]
                )
                series.update(
                    {
                        "data": values[:1],
                        "showSymbol": True,
                        "endLabel": {"show": True, "formatter": "{a}: {c}"},
                        "labelLayout": {"moveOverlap": "shiftY"},
                    }
                )
            option["grid"] = {"left": 56, "right": 145, "bottom": 62}
            finite_values = [
                value
                for dataset in self.data.datasets
                for value in dataset.data
                if _is_finite_real(value)
            ]
            bounds = [0] + list(finite_values)
            stack_groups = {}
            for dataset, series in zip(self.data.datasets, option["series"]):
                group = series.get("stack")
                if group:
                    stack_groups.setdefault(group, []).append(dataset)
            for grouped in stack_groups.values():
                for step in range(len(self.data.labels)):
                    step_values = [
                        dataset.data[step]
                        for dataset in grouped
                        if _is_finite_real(dataset.data[step])
                    ]
                    bounds.append(sum(value for value in step_values if value > 0))
                    bounds.append(sum(value for value in step_values if value < 0))
            minimum = min(bounds)
            maximum = max(bounds)
            whole = _all_integers([0] + finite_values)

            def padded(bound, higher):
                scaled = bound * 1.05
                if not whole:
                    return scaled
                return int(math.ceil(scaled)) if higher else int(math.floor(scaled))

            option["yAxis"] = {
                "type": "value",
                "min": padded(minimum, False),
                "max": 1 if maximum == minimum else padded(maximum, True),
            }
            overrides = dict(self.extra)
            overrides.pop("series", None)
        else:
            values = [
                value
                for dataset in self.data.datasets
                for value in dataset.data
                if _is_finite_real(value)
            ]
            top_value = max([1] + values) * 1.15
            if _all_integers([1] + values):
                top_value = int(math.ceil(top_value))
            option = {
                "title": {"text": self._title, "subtext": self.data.labels[0]},
                "grid": {"left": 115, "right": 65, "top": 75, "bottom": 48},
                "xAxis": {"type": "value", "max": top_value},
                "yAxis": {
                    "type": "category",
                    "inverse": True,
                    "data": [dataset.label for dataset in self.data.datasets],
                },
                "series": [
                    {
                        "type": "bar",
                        "realtimeSort": True,
                        "data": [series[0] for series in self._playback_values()],
                        "label": {
                            "show": True,
                            "position": "right",
                            "valueAnimation": True,
                        },
                    }
                ],
            }
            overrides = self.extra
        option.update(
            {
                "animationDuration": 0,
                "animationDurationUpdate": min(600, self._interval - 50),
                "animationEasingUpdate": "linear",
            }
        )
        return _deep_merge(option, overrides)

    def _runtime_data(self):
        labels = None if self._chart_type == "line" else self.data.labels
        return {
            "kind": "race",
            "names": [dataset.label for dataset in self.data.datasets],
            "values": self._playback_values(),
            "labels": labels,
            "interval": self._interval,
        }

    def _runtime_hooks(self):
        return "() => {}", _RACE

    def _print_fallback(self):
        self._validate_data()
        super(EChartsRace, self)._print_fallback()


class EChartsDrilldown(EChartsChart):
    """Expand parent bar categories into named detail rows."""

    def __init__(self, output):
        super(EChartsDrilldown, self).__init__(output, "bar")

    def set_stack(self, group="total"):
        """Reject stacking because drill-down plots a single parent dataset."""
        raise ValueError("set_stack() does not apply to drill-down charts.")

    def _groups(self):
        if len(self.data.datasets) > 1:
            raise ValueError(
                "A drill-down chart takes one dataset of parent categories."
            )
        dataset = next(iter(self.data.datasets), None)
        return [
            {"name": name, "id": "category-{}".format(index), "rows": rows}
            for index, (name, rows) in enumerate(
                dataset.data if dataset is not None else []
            )
        ]

    def _plotted_values(self):
        return [value for group in self._groups() for _, value in group["rows"]]

    def _option(self):
        groups = self._groups()
        option = {
            "title": {"text": self._title, "subtext": "Click a bar for details"},
            "grid": {"top": 80, "bottom": 55},
            "tooltip": {"trigger": "item"},
            "xAxis": {"type": "category", "data": [group["name"] for group in groups]},
            "yAxis": self._value_axis(),
            "series": [
                {
                    "type": "bar",
                    "id": "drilldown",
                    "universalTransition": True,
                    "data": [
                        {
                            "value": sum(
                                value
                                for _, value in group["rows"]
                                if _is_finite_real(value)
                            ),
                            "groupId": group["id"],
                        }
                        for group in groups
                    ],
                }
            ],
            "animationDurationUpdate": 450,
        }
        option = _deep_merge(option, self.extra)
        return option

    def _runtime_data(self):
        return {"kind": "drilldown", "groups": self._groups()}

    def _runtime_hooks(self):
        groups = self._groups()
        has_deferred_labels = any(
            any(mark in safe_strtype(label) for mark in "{}")
            for group in groups
            for label, _ in group["rows"]
        )
        return "() => " + _js_data(has_deferred_labels), _DRILLDOWN

    def _fallback_data(self):
        rows = [
            [group["name"], label, value]
            for group in self._groups()
            for label, value in group["rows"]
        ]
        return rows, ["Category", "Detail", "Value"], self._title or "Chart data"


_GL_LIBRARY = "https://cdn.jsdelivr.net/npm/echarts-gl@2.0.8/dist/echarts-gl.min.js"
_GL_INTEGRITY = (
    "sha384-+oyoLxIbTXr6D1knGx5nrCVGFD2VcfNwha4XFzapxPPebT7P8lTsR5N+VodN+e5f"
)

_PREPARE_GL = """
async (echarts, option) => {
    if (!window.pyrevitEChartsGLReady) {
        window.pyrevitEChartsGLReady = new Promise((resolve, reject) => {
            const canvas = document.createElement("canvas");
            const context = canvas.getContext("webgl") || canvas.getContext("experimental-webgl");
            if (!context) {
                reject(new Error("WebGL is unavailable. This chart requires a WebGL-capable output window."));
                return;
            }
            context.getExtension("WEBGL_lose_context")?.loseContext();
            const library = document.createElement("script");
            library.integrity = %s;
            library.crossOrigin = "anonymous";
            library.src = %s;
            const fail = message => {
                clearTimeout(library.timeout);
                reject(new Error(message));
            };
            library.onload = () => {
                clearTimeout(library.timeout);
                const seriesReady = ["bar3D", "scatter3D"].every(type =>
                    echarts.SeriesModel.getClass("series", type, false) &&
                    echarts.ChartView.getClass(type)
                );
                if (seriesReady && echarts.ComponentModel.getClass("grid3D") &&
                    echarts.ComponentView.getClass("grid3D")) {
                    resolve();
                } else {
                    fail("ECharts-GL did not register the required 3D chart types.");
                }
            };
            library.onerror = () => fail("The verified ECharts-GL script could not load.");
            library.timeout = setTimeout(() => {
                library.remove();
                fail("The verified ECharts-GL script timed out.");
            }, 15000);
            document.head.appendChild(library);
        });
        window.pyrevitEChartsGLReady.catch(() => { delete window.pyrevitEChartsGLReady; });
    }
    await window.pyrevitEChartsGLReady;
    const axes = %s;
    if (asList(option.series).some(series => series?.type === "bar3D")) {
        for (const grid of asList(option.grid3D)) {
            if (!grid) continue;
            const pointer = grid.axisPointer ?? (grid.axisPointer = {});
            const label = pointer.label ?? (pointer.label = {});
            if (label.formatter == null) label.formatter = text => text;
        }
    }
    const tooltips = Array.isArray(option.tooltip) ? option.tooltip : [option.tooltip];
    for (const tooltip of tooltips) {
        if (!tooltip || typeof tooltip !== "object" || tooltip.formatter != null) continue;
        tooltip.formatter = params => [
            params.seriesName,
            ...axes.map((axis, index) => axis + ": " + (params.value?.[index] ?? ""))
        ].filter(Boolean).join("\\n");
    }
}
"""


class EChartsGLChart(EChartsChart):
    """Build 3D plot options and load ECharts-GL only when needed."""

    def __init__(self, output, kind, axes=("X", "Y", "Z")):
        if kind not in ("bar3D", "scatter3D"):
            raise ValueError("3D chart kind must be 'bar3D' or 'scatter3D'.")
        super(EChartsGLChart, self).__init__(output, kind)
        self._axes = axes

    def _option(self):
        bars = self._chart_type == "bar3D"
        option = {
            "title": {"text": self._title},
            "tooltip": {"show": True},
            "grid3D": {
                "show": True,
                "boxWidth": 90,
                "boxDepth": 76,
                "boxHeight": 65,
                "viewControl": {"alpha": 25, "beta": 26, "distance": 165},
                "light": {
                    "main": {"intensity": 1.4, "alpha": 37, "beta": 40},
                    "ambient": {"intensity": 0.65},
                },
            },
        }
        for index, axis in enumerate(("xAxis3D", "yAxis3D", "zAxis3D")):
            option[axis] = {
                "type": "category" if bars and index < 2 else "value",
                "name": self._axes[index],
                "show": True,
            }
        if bars:
            option["dataset"] = [
                {"dimensions": list(self._axes), "source": dataset.data}
                for dataset in self.data.datasets
            ]
            option["series"] = [
                {
                    "type": "bar3D",
                    "name": dataset.label,
                    "datasetIndex": index,
                    "encode": {"x": 0, "y": 1, "z": 2},
                    "shading": "lambert",
                    "itemStyle": {"color": dataset.backgroundColor or "#3569b8"},
                }
                for index, dataset in enumerate(self.data.datasets)
            ]
        else:
            option["series"] = [
                {
                    "type": "scatter3D",
                    "name": dataset.label,
                    "data": dataset.data,
                    "symbolSize": 9,
                    "itemStyle": {"color": dataset.backgroundColor or "#3569b8"},
                }
                for dataset in self.data.datasets
            ]
        option = _deep_merge(option, self.extra)
        return option

    def _runtime_hooks(self):
        return _PREPARE_GL % (
            _js_data(_GL_INTEGRITY),
            _js_data(_GL_LIBRARY),
            _js_data(self._axes),
        ), "() => {}"

    def _fallback_data(self):
        rows = [
            [dataset.label] + _point_coords(point, 3)
            for dataset in self.data.datasets
            for point in dataset.data
        ]
        columns = ["Series"] + list(self._axes)
        return rows, columns, self._title or "3D chart data"
