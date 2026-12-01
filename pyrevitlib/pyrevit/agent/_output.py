"""Plain-text stand-in for the output window during an agent run.

An agent run has no output window: everything printed is captured from
``sys.stdout`` and returned to the agent. :func:`pyrevit.output.get_output`
returns :class:`RunOutput` while a run is active.

Invariant:
    Must stay importable by IronPython 2.7 and must not forward unknown
    attributes to the real output window.
"""

import sys

_TEXT_TYPES = (type(""), type(b"".decode("ascii")))


def _text(value):
    if isinstance(value, _TEXT_TYPES):
        return value
    return str(value)


class RunOutput(object):
    """Output wrapper that writes plain text to ``sys.stdout``.

    Window controls (``show``, ``hide``, ``set_title``, progress) do nothing.
    A name that is not defined here raises ``AttributeError`` instead of
    reaching the real output window.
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
                pattern = formats[index] if formats and index < len(formats) else ""
                cells.append(pattern.format(cell) if pattern else _text(cell))
            self._write(" | ".join(cells))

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

    def show(self):
        """Do nothing: a run has no output window."""

    def hide(self):
        """Do nothing: a run has no output window."""

    def set_title(self, new_title):
        """Do nothing: a run has no output window."""

    def update_progress(self, cur_value, max_value):
        """Do nothing: a run has no output window."""

    def reset_progress(self):
        """Do nothing: a run has no output window."""

    def hide_progress(self):
        """Do nothing: a run has no output window."""

    def unhide_progress(self):
        """Do nothing: a run has no output window."""

    def indeterminate_progress(self, state):
        """Do nothing: a run has no output window."""
