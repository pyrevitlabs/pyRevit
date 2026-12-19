"""Show line and bar charts and a gauge using the Python ECharts API."""

from pyrevit import script

output = script.get_output()
output.set_title("ECharts Sample")

chart = output.make_echarts_line()
chart.set_title("Open model issues by week")
chart.data.labels = ["Week 1", "Week 2", "Week 3", "Week 4"]
series = chart.data.new_dataset("Open issues")
series.data = [18, 12, 14, 6]
series.set_color("#5470c6")
chart.draw()

chart = output.make_echarts_line()
chart.set_smooth()
chart.set_title("Open model issues by week (smoothed)")
chart.data.labels = ["Week 1", "Week 2", "Week 3", "Week 4"]
series = chart.data.new_dataset("Open issues")
series.data = [18, 12, 14, 6]
series.set_color("#5470c6")
chart.draw()

chart = output.make_echarts_line()
chart.set_area()
chart.set_title("Open model issues by week (area)")
chart.data.labels = ["Week 1", "Week 2", "Week 3", "Week 4"]
series = chart.data.new_dataset("Open issues")
series.data = [18, 12, 14, 6]
series.set_color("#5470c6")
chart.draw()

chart = output.make_echarts_line()
chart.set_stack()
chart.set_title("Open model issues by discipline")
chart.data.labels = ["Week 1", "Week 2", "Week 3", "Week 4"]

architecture = chart.data.new_dataset("Architecture")
architecture.data = [10, 7, 8, 4]
architecture.set_color("#5470c6")

structure = chart.data.new_dataset("Structure")
structure.data = [8, 5, 6, 2]
structure.set_color("#d97706")
chart.draw()

chart = output.make_echarts_line()
chart.set_stack()
chart.set_area()
chart.set_title("Open model issues by discipline (area)")
chart.data.labels = ["Week 1", "Week 2", "Week 3", "Week 4"]

architecture = chart.data.new_dataset("Architecture")
architecture.data = [10, 7, 8, 4]
architecture.set_color("#5470c6")

structure = chart.data.new_dataset("Structure")
structure.data = [8, 5, 6, 2]
structure.set_color("#d97706")
chart.draw()

chart = output.make_echarts_bar()
chart.set_title("Model contents")
chart.data.labels = ["Walls", "Doors", "Windows"]
series = chart.data.new_dataset("Count")
series.data = [12, 4, 7]
series.set_color("#5470c6")
chart.draw()

chart = output.make_echarts_bar()
chart.set_title("Doors highlighted")
chart.data.labels = ["Walls", "Doors", "Windows"]
series = chart.data.new_dataset("Count")
series.data = [12, 4, 7]
series.set_color("#5470c6")
series.set_item_style(1, color="#d97706", border_radius=[6, 6, 0, 0])
chart.draw()

chart = output.make_echarts_pie(style="doughnut")
chart.set_title("Model issues by status")
chart.data.labels = ["Open", "In review", "Resolved"]
series = chart.data.new_dataset("Issues")
series.data = [12, 7, 21]
chart.draw()

chart = output.make_echarts_pie(style="padded", pad_angle=5)
chart.set_title("Model issues by status (padded pie)")
chart.data.labels = ["Open", "In review", "Resolved"]
series = chart.data.new_dataset("Issues")
series.data = [12, 7, 21]
chart.draw()

chart = output.make_echarts_scatter(x_label="Room area (sq m)", y_label="Occupancy")
chart.set_title("Room area and occupancy")
series = chart.data.new_dataset("Rooms")
series.data = [
    (12, 2),
    (18, 4),
    (24, 6),
    (30, 5),
    (36, 9),
    (44, 10),
    (52, 14),
    (60, 12),
]
series.set_color("#5470c6")
chart.draw()

chart = output.make_echarts_radar()
chart.set_title("Model-check scores")
chart.set_max(100)
chart.data.labels = [
    "Naming",
    "Parameters",
    "Coordination",
    "Documentation",
    "Warnings",
]

architecture = chart.data.new_dataset("Architecture")
architecture.data = [92, 68, 81, 95, 64]
architecture.set_color("#5470c6")

structure = chart.data.new_dataset("Structure")
structure.data = [74, 88, 95, 67, 82]
structure.set_color("#d97706")
chart.draw()

chart = output.make_echarts_radar(style="customized", layout="overlay")
chart.set_title("Model-check profiles")
chart.set_radar_grid(shape="polygon", rings=5, label_color="#334155", label_size=12)
chart.data.labels = ["Naming", "Parameters", "Coordination", "Docs", "Warnings"]
chart.set_radar_axis_scale("Warnings", minimum=0, maximum=120)

architecture = chart.data.new_dataset("Architecture")
architecture.data = [92, 68, 81, 95, 64]
architecture.set_color("#3569b8")
architecture.set_fill(color="#5470c6", opacity=0.20)
architecture.set_line(width=3, style="solid", hover_width=5)
architecture.set_marker(shape="circle", size=8, border_color="#ffffff", border_width=2)
architecture.set_score_labels("always")

structure = chart.data.new_dataset("Structure")
structure.data = [74, 88, 95, 67, 82]
structure.set_color("#b45309")
structure.set_fill(color="#d97706", opacity=0.12)
structure.set_line(color="#b45309", width=2, style="dashed", hover_width=4)
structure.set_marker(shape="diamond", size=9, border_color="#ffffff", border_width=2)
structure.set_score_labels("hover")
chart.draw()

chart = output.make_echarts_calendar_heatmap("2026")
chart.set_title("Model checks in 2026")
chart.set_height(265)
from datetime import date, timedelta

first_day = date(2026, 1, 1)
next_year = date(first_day.year + 1, 1, 1)
checks = chart.data.new_dataset("Checks")
checks.data = [
    ((first_day + timedelta(days=index)).isoformat(), (index * 7 + index // 7) % 13)
    for index in range((next_year - first_day).days)
]
chart.draw()

gauge = output.make_echarts_gauge()
gauge.set_title("Completion")
gauge.set_min(0)
gauge.set_max(100)
gauge.set_value_format("{value}%")
reading = gauge.data.new_dataset("Complete")
reading.set_value(72)
gauge.draw()


gauge = output.make_echarts_gauge(preset="stage")
gauge.set_title("Coordination readiness by stage")
gauge.set_bands([(0.4, "#e86971"), (0.75, "#e0ae48"), (1, "#5bbd9b")])
gauge.set_value_format("{value}%")
gauge.data.new_dataset("Readiness").set_value(68)
gauge.draw()

gauge = output.make_echarts_gauge(preset="grade")
gauge.set_title("Model quality grade")
gauge.set_value_format("{value}/100")
gauge.data.new_dataset("Grade B").set_value(73)
gauge.draw()

gauge = output.make_echarts_gauge(preset="custom", color="#7c3aed")
gauge.set_title("Review progress")
gauge.set_value_format("{value}%")
gauge.data.new_dataset("Reviewed").set_value(81)
gauge.draw()


chart = output.make_echarts_race("line", interval=1000)
chart.set_title("Issue closures by week")
chart.data.labels = ["Week 1", "Week 2", "Week 3", "Week 4", "Week 5"]
chart.data.new_dataset("Architecture").data = [4, 9, 12, 20, 23]
chart.data.new_dataset("Structure").data = [2, 7, 15, 16, 26]
chart.draw()

chart = output.make_echarts_bar_drilldown()
chart.set_title("Model elements by category")
counts = chart.data.new_dataset("Element counts")
counts.data = [
    ("Walls", [("Exterior", 24), ("Interior", 18)]),
    ("Doors", [("Single", 18), ("Double", 7)]),
    ("Windows", [("Fixed", 12), ("Operable", 9)]),
]
chart.draw()

chart = output.make_echarts_race("bar", interval=1000)
chart.set_title("Review activity by discipline")
chart.data.labels = ["Week 1", "Week 2", "Week 3", "Week 4"]
chart.data.new_dataset("Architecture").data = [16, 24, 28, 42]
chart.data.new_dataset("Structure").data = [10, 28, 34, 38]
chart.data.new_dataset("MEP").data = [8, 15, 39, 48]
chart.draw()


chart = output.make_echarts_bar3d(
    x_label="Week", y_label="Discipline", z_label="Issues"
)
chart.set_title("Issue counts by week and discipline")
issues = chart.data.new_dataset("Issues")
issues.data = [
    ("Week 1", "Architecture", 10),
    ("Week 1", "Structure", 8),
    ("Week 2", "Architecture", 7),
    ("Week 2", "Structure", 5),
    ("Week 3", "Architecture", 8),
    ("Week 3", "Structure", 6),
    ("Week 4", "Architecture", 4),
    ("Week 4", "Structure", 2),
]
chart.draw()

chart = output.make_echarts_scatter3d(x_label="X (m)", y_label="Y (m)", z_label="Z (m)")
chart.set_title("Review points by position")
points = chart.data.new_dataset("Review points")
points.set_color("#7c3aed")
points.data = [
    (1, 2, 2),
    (2, 3, 5),
    (3, 6, 4),
    (4, 1, 7),
    (6, 5, 3),
    (8, 4, 6),
    (9, 7, 8),
]
chart.draw()
