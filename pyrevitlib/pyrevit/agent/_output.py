"""Plain-text stand-in for the output window during an agent run.

An agent run has no output window: everything printed is captured from
``sys.stdout`` and returned to the agent. :func:`pyrevit.output.get_output`
returns :class:`RunOutput` while a run is active.

Invariant:
    Must stay importable by IronPython 2.7 and must not forward unknown
    attributes to the real output window.
"""

import sys

_UNICODE = type(b"".decode("ascii"))


def _text(value):
    if isinstance(value, _UNICODE):
        return value
    if isinstance(value, bytes):
        return value.decode("utf-8", "replace")
    return _UNICODE(value)


class _InertChart(object):
    """Chart stand-in: every attribute and call does nothing and returns itself."""

    def __getattr__(self, name):
        return self

    def __setattr__(self, name, value):
        pass

    def __call__(self, *args, **kwargs):
        return self


def _do_nothing(self, *args, **kwargs):
    return None


def _inert_chart(self, version=None):
    return _InertChart()


class RunOutput(object):
    """Output wrapper that writes plain text to ``sys.stdout``.

    Printing helpers (``print_md``, ``print_html``, ``print_code``,
    ``print_table``, ``print_html_table``, ``print_image``, ``insert_divider``
    and the ``log_*`` methods) write plain text. ``linkify`` returns the
    element ids as text. Window controls (``show``, ``hide``, ``close``,
    ``set_title``, ``set_width``, ``set_height``, ``resize``, ``center``,
    ``set_font``, ``set_icon``, ``lock_size``, ``freeze``, the progress and
    log-panel methods and the like) do nothing, and the ``make_*chart``
    methods return an inert object.

    Members that need a real window (``inject_*``, ``add_style``,
    ``on_message``, ``post_message``, ``save_contents``, ``print_button``)
    are left out on purpose: a name that is not defined here raises
    ``AttributeError`` instead of reaching the real output window.
    """

    def _write(self, text):
        sys.stdout.write(_text(text) + "\n")

    def print_md(self, md_str):
        """Write markdown source as text."""
        self._write(md_str)

    def print_html(self, html_str):
        """Write html source as text."""
        self._write(html_str)

    def print_code(self, code_str):
        """Write code as text."""
        self._write(code_str)

    def print_image(self, image_path):
        """Write the image path as text."""
        self._write("[image: " + _text(image_path) + "]")

    def insert_divider(self, level=""):
        """Write a divider line."""
        self._write("----")

    def print_table(
        self, table_data, columns=None, formats=None, title="", last_line_style=""
    ):
        """Write a table as ``|``-separated rows, with its title and columns first."""
        if title:
            self._write(title)
        if columns:
            self._write(" | ".join(_text(column) for column in columns))
        for row in table_data:
            cells = []
            for index, cell in enumerate(row):
                if isinstance(cell, bytes):
                    cell = _text(cell)
                pattern = formats[index] if formats and index < len(formats) else ""
                if pattern:
                    cells.append(_text(pattern).format(cell))
                else:
                    cells.append(_text(cell))
            self._write(" | ".join(cells))

    def print_html_table(
        self,
        table_data,
        columns=None,
        formats=None,
        title="",
        last_line_style="",
        **kwargs
    ):  # fmt: skip
        """Write a table as plain text, like :meth:`print_table`."""
        self.print_table(table_data, columns, formats, title, last_line_style)

    @staticmethod
    def linkify(element_ids, title=None, output=None):
        """Return ``title``, or the element ids, as text."""
        if title:
            return _text(title)
        if isinstance(element_ids, (list, tuple)):
            return ", ".join(_text(element_id) for element_id in element_ids)
        return _text(element_ids)

    def log_debug(self, message):
        """Write a DEBUG log line."""
        self._write("DEBUG: " + _text(message))

    def log_success(self, message):
        """Write a SUCCESS log line."""
        self._write("SUCCESS: " + _text(message))

    def log_info(self, message):
        """Write an INFO log line."""
        self._write("INFO: " + _text(message))

    def log_warning(self, message):
        """Write a WARNING log line."""
        self._write("WARNING: " + _text(message))

    def log_error(self, message):
        """Write an ERROR log line."""
        self._write("ERROR: " + _text(message))

    def get_title(self):
        """Return an empty title: a run has no output window."""
        return ""

    show = hide = close = close_others = _do_nothing
    set_title = set_width = set_height = resize = center = _do_nothing
    set_font = set_icon = reset_icon = scroll_to_top = self_destruct = _do_nothing
    lock_size = unlock_size = freeze = unfreeze = next_page = _do_nothing
    update_progress = reset_progress = hide_progress = unhide_progress = _do_nothing
    indeterminate_progress = show_logpanel = hide_logpanel = _do_nothing

    make_chart = make_line_chart = make_stacked_chart = _inert_chart
    make_bar_chart = make_radar_chart = make_polar_chart = _inert_chart
    make_pie_chart = make_doughnut_chart = make_bubble_chart = _inert_chart
