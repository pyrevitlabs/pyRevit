"""Provide access to output window and its functionality.

This module provides access to the output window for the currently running
pyRevit command. The proper way to access this wrapper object is through
the :func:`get_output` of :mod:`pyrevit.script` module. This method, in return
uses the `pyrevit.output` module to get access to the output wrapper.

Examples:
    ```python
    from pyrevit import script
    output = script.get_output()
    ```
"""

import functools
import json
import logging
import os.path as op
import weakref

from pyrevit import HOST_APP, EXEC_PARAMS, DB
from pyrevit import framework
from pyrevit.compat import PY3, safe_strtype
from pyrevit.coreutils import envvars
from pyrevit.coreutils import charts
from pyrevit.coreutils.logger import get_logger
from pyrevit.runtime.types import ScriptConsoleManager, ScriptOutput
from pyrevit.userconfig import user_config
from pyrevit.output import linkmaker
from pyrevit import coreutils

if PY3:
    from urllib.parse import quote as urlquote
else:
    from urllib import quote as urlquote


mlogger = get_logger(__name__)

DEFAULT_STYLESHEET_NAME = "outputstyles.css"


def docclosing_eventhandler(sender, args):
    """Close all output windows on document closing."""
    ScriptConsoleManager.CloseActiveOutputWindows()


def setup_output_closer():
    """Setup document closing event listener."""
    HOST_APP.app.DocumentClosing += framework.EventHandler[
        DB.Events.DocumentClosingEventArgs
    ](docclosing_eventhandler)


def set_stylesheet(stylesheet):
    """Set active css stylesheet used by output window.

    Args:
        stylesheet (str): full path to stylesheet file
    """
    if op.isfile(stylesheet):
        envvars.set_pyrevit_env_var(envvars.OUTPUT_STYLESHEET_ENVVAR, stylesheet)


def get_stylesheet():
    """Return active css stylesheet used by output window."""
    return envvars.get_pyrevit_env_var(envvars.OUTPUT_STYLESHEET_ENVVAR)


def get_default_stylesheet():
    """Return default css stylesheet used by output window."""
    return op.join(op.dirname(__file__), DEFAULT_STYLESHEET_NAME)


def reset_stylesheet():
    """Reset active stylesheet to default."""
    envvars.set_pyrevit_env_var(
        envvars.OUTPUT_STYLESHEET_ENVVAR, get_default_stylesheet()
    )


# setup output window stylesheet
active_stylesheet = user_config.output_stylesheet or get_default_stylesheet()
set_stylesheet(active_stylesheet)


def _command_runtime_output():
    """Return the ``ScriptOutput`` of the running command.

    Outside of a command (e.g. during session load) falls back to the session
    output.
    """
    out = None
    runtime = EXEC_PARAMS.script_runtime
    if runtime:
        out = getattr(runtime, "OutputService", None)
    if out is None:
        out = ScriptOutput.GetDefault()
    return out


def _log_without_reopening(log, message, *args):
    """Call ``log`` unless the record would show an output window that is hidden.

    Loggers write to the output of the running command, and writing to a window
    that is open but hidden shows it. A tool can hide its window when the user
    closes it, so such a record goes to the runtime log file only, at debug
    level, and is skipped when debug records are visible as well.

    Args:
        log (callable): bound logger method, e.g. ``mlogger.warning``.
        message (str): message with ``%``-style placeholders.
        *args (object): values for the placeholders.
    """
    target = _command_runtime_output()
    if target.IsWindowReady:
        window = target.window
        if window is None or not window.IsVisible:
            if not mlogger.is_enabled_for(logging.DEBUG):
                mlogger.debug(message, *args)
            return
    log(message, *args)


class _PageMessages(object):
    """The handlers for the page messages of one output window.

    All wrappers on a window share one, so a handler that was registered through
    two of them runs once per message. It exists from the first handler until the
    last one is removed or the window closes, and then lets go of the window and
    the handlers.

    Important:
        Only the window's events keep it alive. A strong reference here would
        keep a window that was never shown, since that never raises ``Closed``.
    """

    _open = weakref.WeakValueDictionary()

    def __init__(self, window):
        self._window = window
        self._window_id = window.OutputUniqueId
        self._handlers = []
        self._on_message = self._dispatch
        self._on_closed = self._forget
        window.WebMessageReceived += self._on_message
        window.Closed += self._on_closed
        self._open[self._window_id] = self

    @classmethod
    def of(cls, window):
        """Return the messages of a window, or None when it has no handlers."""
        return cls._open.get(window.OutputUniqueId)

    def add(self, handler, channel):
        if (handler, channel) not in self._handlers:
            self._handlers.append((handler, channel))

    def remove(self, handler):
        self._handlers = [entry for entry in self._handlers if entry[0] != handler]
        if not self._handlers:
            self._forget()

    def _forget(self, *_args):
        self._window.WebMessageReceived -= self._on_message
        self._window.Closed -= self._on_closed
        self._open.pop(self._window_id, None)
        self._handlers = []
        self._window = None

    def _dispatch(self, sender, args):
        """Decode one page message and schedule its handlers in API context.

        Each handler gets its own copy, since one may edit its message. A handler
        that cannot be scheduled is logged and does not keep the others from
        being scheduled.

        Note:
            ``execute_in_revit_context`` reports a rejected callback as an
            error itself, so a False return only adds the handler's name at
            debug level.
        """
        from pyrevit.revit import events

        text = args.Json
        try:
            message = json.loads(text)
        except ValueError:
            mlogger.debug("Ignoring output page message that is not valid JSON")
            return
        message_channel = message.get("channel") if isinstance(message, dict) else None
        wanted = []
        for handler, channel in self._handlers:
            if channel in (None, message_channel) and handler not in wanted:
                wanted.append(handler)
        for handler in wanted:
            name = getattr(handler, "__name__", handler)
            try:
                scheduled = events.execute_in_revit_context(handler, json.loads(text))
            except Exception as ex:
                _log_without_reopening(
                    mlogger.error,
                    "Output message handler '%s' was not scheduled: %s",
                    name,
                    coreutils.get_exception_message(ex),
                )
                continue
            if not scheduled:
                _log_without_reopening(
                    mlogger.debug, "Output message handler '%s' was not scheduled", name
                )


class PyRevitOutputWindow(object):
    """Wrapper to interact with the output window.

    The output window is an html-rendering console that scripts print to. This
    wrapper exposes the documented Python API for it: printing (html, markdown,
    code, tables, images), drawing charts, managing window geometry and icon,
    driving the progress bar and log panel, and saving the rendered contents.

    Each wrapper binds at construction to one ``ScriptOutput``: the running
    command's own window, or the shared session window when no command is
    running (e.g. session load). The binding is cached for the wrapper's
    lifetime, so retaining the wrapper also retains the correct output for
    deferred and modeless callbacks after the command returns.

    Members not listed here are forwarded to the underlying ``ScriptOutput``
    .NET object.

    Examples:
        ```python
        from pyrevit import script
        output = script.get_output()
        output.set_title('My Report')
        output.print_md('### Results')
        for i in range(10):
            output.update_progress(i + 1, 10)
        ```
    """

    def __init__(self):
        # Deferred callbacks must retain the command output selected while the
        # command runtime is still active.
        output = self._runtime_output()
        object.__setattr__(
            self, "linkify", functools.partial(self.linkify, output=output)
        )

    def _runtime_output(self):
        """Return the runtime ``ScriptOutput`` this wrapper is bound to.

        The binding is resolved during wrapper construction and reused for the
        wrapper's lifetime.
        """
        out = self.__dict__.get("_rt_out")
        if out is None:
            out = _command_runtime_output()
            object.__setattr__(self, "_rt_out", out)
        return out

    def __getattr__(self, name):
        """Forward unknown attribute reads to the bound ``ScriptOutput``."""
        return getattr(self._runtime_output(), name)

    def __setattr__(self, name, value):
        """Forward attribute writes to the bound ``ScriptOutput``.

        Private (``_``-prefixed) names and anything the runtime object rejects
        are stored on the wrapper instead.
        """
        if name.startswith("_"):
            object.__setattr__(self, name, value)
            return

        try:
            setattr(self._runtime_output(), name, value)
        except Exception:
            object.__setattr__(self, name, value)

    @property
    def window(self):
        """``PyRevitLabs.PyRevit.Runtime.ScriptConsole``: Return output window object."""
        return self._runtime_output().window

    @property
    def renderer(self):
        """Raise: the legacy IE ``WebBrowser`` renderer was removed.

        The output window now renders with Microsoft Edge WebView2 (Chromium).
        There is no live DOM object to reach for; use :func:`inject_to_head`,
        :func:`inject_to_body`, :func:`inject_script`, :func:`add_style`, and
        :func:`print_html` instead.
        """
        raise NotImplementedError(
            "output.renderer (System.Windows.Forms.WebBrowser) was removed. "
            "The output window renders with WebView2 (Chromium) now and does "
            "not expose a browser control. Use inject_to_head, "
            "inject_to_body, inject_script, add_style, or print_html."
        )

    @property
    def output_id(self):
        """str: Return id of the output window.

        In current implementation, Id of output window is equal to the
        unique id of the pyRevit command it belongs to. This means that all
        output windows belonging to the same pyRevit command, will have
        identical output_id values.
        """
        return self._runtime_output().output_id

    @property
    def output_uniqueid(self):
        """str: Return unique id of the output window.

        In current implementation, unique id of output window is a GUID string
        generated when the output window is opened. This id is unique to the
        instance of output window.
        """
        return self._runtime_output().output_uniqueid

    @property
    def is_closed_by_user(self):
        """Whether a window of this output has been closed.

        Stays True after a later write opens a new window.

        Note:
            A script holds Revit's UI thread, so a click on the close button
            takes effect only while window messages are processed, for example
            in a `forms.ProgressBar` update.
        """
        return self._runtime_output().is_closed_by_user

    @property
    def last_line(self):
        """Last line of the output window."""
        return self._runtime_output().last_line

    @property
    def debug_mode(self):
        """Set debug mode on output window and stream.

        This will cause the output window to print information about the
        buffer stream and other aspects of the output window mechanism.
        """
        return self._runtime_output().debug_mode

    @debug_mode.setter
    def debug_mode(self, value):
        self._runtime_output().debug_mode = value

    def self_destruct(self, seconds):
        """Set self-destruct (close window) timer.

        Args:
            seconds (int): number of seconds after which window is closed.
        """
        return self._runtime_output().self_destruct(seconds)

    def inject_to_head(self, element_tag, element_contents, attribs=None):
        """Inject html element to current html head of the output window.

        Args:
            element_tag (str): html tag of the element e.g. 'div'
            element_contents (str): html code of the element contents
            attribs (dict): dictionary of attribute names and value

        Examples:
            ```python
            output = pyrevit.output.get_output()
            output.inject_to_head('script',
                                  '',   # no script since it's a link
                                  {'src': js_script_file_path})
            ```
        """
        return self._runtime_output().inject_to_head(
            element_tag, element_contents, attribs
        )

    def inject_to_body(self, element_tag, element_contents, attribs=None):
        """Inject html element to current html body of the output window.

        Args:
            element_tag (str): html tag of the element e.g. 'div'
            element_contents (str): html code of the element contents
            attribs (dict): dictionary of attribute names and value

        Examples:
            ```python
            output = pyrevit.output.get_output()
            output.inject_to_body('script',
                                  '',   # no script since it's a link
                                  {'src': js_script_file_path})
            ```
        """
        return self._runtime_output().inject_to_body(
            element_tag, element_contents, attribs
        )

    def inject_script(self, script_code, attribs=None, body=False):
        """Inject script tag into current head (or body) of the output window.

        Note:
            A script and a :func:`post_message` right after it are not ordered:
            the page can receive the message before the script has run. Build
            what the message needs in the page's own message handler, or let the
            script post a message when it is done and answer that.

        Args:
            script_code (str): javascript code
            attribs (dict): dictionary of attribute names and value
            body (bool, optional): injects script into body instead of head

        Examples:
            ```python
            output = pyrevit.output.get_output()
            output.inject_script('',   # no script since it's a link
                                 {'src': js_script_file_path})
            ```
        """
        return self._runtime_output().inject_script(script_code, attribs, body)

    def add_style(self, style_code, attribs=None):
        """Inject style tag into current html head of the output window.

        Args:
            style_code (str): css styling code
            attribs (dict): dictionary of attribute names and value

        Examples:
            ```python
            output = pyrevit.output.get_output()
            output.add_style('body { color: blue; }')
            ```
        """
        return self._runtime_output().add_style(style_code, attribs)

    def get_head_html(self):
        """str: Return inner code of html head element."""
        return self._runtime_output().get_head_html()

    def set_title(self, new_title):
        """Set window title to the new title."""
        return self._runtime_output().set_title(new_title)

    def set_width(self, width):
        """Set window width to the new width."""
        return self._runtime_output().set_width(width)

    def set_height(self, height):
        """Set window height to the new height."""
        return self._runtime_output().set_height(height)

    def set_font(self, font_family, font_size):
        """Set window font family to the new font family and size.

        Args:
            font_family (str): font family name e.g. 'Courier New'
            font_size (int): font size e.g. 16
        """
        return self._runtime_output().set_font(font_family, font_size)

    def resize(self, width, height):
        """Resize window to the new width and height."""
        return self._runtime_output().resize(width, height)

    def center(self):
        """Center the output window on the screen."""
        return self._runtime_output().center()

    def get_title(self):
        """str: Return current window title."""
        return self._runtime_output().get_title()

    def get_width(self):
        """int: Return current window width."""
        return self._runtime_output().get_width()

    def get_height(self):
        """int: Return current window height."""
        return self._runtime_output().get_height()

    def scroll_to_top(self):
        """Scroll the output window to its first line.

        By default the window follows the end of the output while a script
        prints. Call this after the last print to show the beginning of long
        output instead. Everything printed so far is rendered before the scroll
        happens.

        Note:
            Output printed after this call keeps the window at the top, unless
            the page is short enough that the top is within 50 pixels of the
            bottom, where the window still follows new prints. Output printed
            while the window is frozen stays hidden until ``unfreeze()``, so
            unfreeze before scrolling.

        Examples:
            ```python
            output = pyrevit.output.get_output()
            for line in report_lines:
                output.print_md(line)
            output.scroll_to_top()
            ```
        """
        return self._runtime_output().scroll_to_top()

    def close(self):
        """Close the window."""
        return self._runtime_output().close()

    def close_others(self, all_open_outputs=False):
        """Close all other windows that belong to the current command.

        Args:
            all_open_outputs (bool): Close all any other windows if True
        """
        return self._runtime_output().close_others(all_open_outputs)

    def hide(self):
        """Hide the window."""
        return self._runtime_output().hide()

    def show(self):
        """Show the window."""
        return self._runtime_output().show()

    def lock_size(self):
        """Lock window size."""
        return self._runtime_output().lock_size()

    def unlock_size(self):
        """Unlock window size."""
        return self._runtime_output().unlock_size()

    def freeze(self):
        """Buffer new output until unfreeze while leaving visible content live.

        The progress bar, elements injected into the page, and their listeners
        stay in place. Printed output is held until :meth:`unfreeze`.
        """
        return self._runtime_output().freeze()

    def unfreeze(self):
        """Append buffered output while preserving visible content and scroll position.

        Output still sitting in the print stream is flushed into the release, so
        a fast report is included instead of arriving afterwards and scrolling
        the window. Content injected during the freeze stays, and it appears
        before the released output.
        """
        return self._runtime_output().unfreeze()

    def save_contents(self, dest_file):
        """Save html code of the window.

        Args:
            dest_file (str): full path of the destination html file
        """
        return self._runtime_output().save_contents(dest_file)

    def open_url(self, dest_url):
        """Open url page in output window.

        Args:
            dest_url (str): web url of the target page
        """
        return self._runtime_output().open_url(dest_url)

    def open_page(self, dest_file):
        """Open html page in output window.

        Args:
            dest_file (str): full path of the target html file
        """
        return self._runtime_output().open_page(dest_file)

    @property
    def supports_messages(self):
        """bool: Whether the page can exchange messages with Python.

        False when the window falls back to plain text (e.g. the WebView2
        runtime is missing) or has been closed by the user. Scripts should
        check this and fall back to a printed report.

        Note:
            Opens the output window and starts its renderer if needed, without
            waiting for it, but never reopens a window the user closed.
        """
        runtime_output = self._runtime_output()
        if runtime_output.IsWindowClosed:
            return False
        return runtime_output.window.SupportsWebMessages

    def on_message(self, handler, channel=None):
        """Register a handler for messages the output page posts to Python.

        The page sends with ``window.chrome.webview.postMessage(value)``. The
        handler receives the JSON-decoded value (``dict`` for a posted object)
        and runs in Revit API context through
        :func:`pyrevit.revit.events.execute_in_revit_context`, one call per
        message in arrival order. Return values are ignored; answer with
        :func:`post_message`. Handlers belong to the window and are released
        when it closes. Registering one again for the same ``channel``, also
        through another wrapper, has no effect. For another channel it adds that
        one, and each message still calls the handler once.

        Warning:
            A message is untrusted input to a handler that can modify the
            model. Any script in the output window's document can post one,
            including script that got there through unescaped text printed by
            this or an earlier command. Escape model data before printing it
            as HTML or Markdown, and validate each message before acting on it.

        Args:
            handler (function): ``handler(message)``; a plain function or
                method, as required by ``execute_in_revit_context``
            channel (str): only call the handler for posted objects whose
                ``channel`` has this value, instead of for every message

        Returns:
            (bool): False when the window cannot receive messages; see
            :attr:`supports_messages`.

        Important:
            Handlers outlive the command, so the bundle must run on a
            persistent engine (``engine: persistent`` in ``bundle.yaml``).

        Examples:
            ```python
            output = script.get_output()

            def select_elements(message):
                revit.get_selection().set_to(message["ids"])

            if output.on_message(select_elements):
                output.print_html(
                    '<button onclick="chrome.webview.postMessage('
                    '{ids: [1234]})">Select</button>'
                )
            else:
                output.print_md("Interactive actions need the WebView2 runtime.")
            ```
        """
        if not self.supports_messages:
            _log_without_reopening(
                mlogger.debug,
                "Output window cannot receive messages; handler '%s' was not registered",
                getattr(handler, "__name__", handler),
            )
            return False
        window = self._runtime_output().window
        messages = _PageMessages.of(window) or _PageMessages(window)
        messages.add(handler, channel)
        return True

    def off_message(self, handler):
        """Unregister a handler, for every channel and on any wrapper."""
        if not self._runtime_output().IsWindowReady:
            return
        messages = _PageMessages.of(self._runtime_output().window)
        if messages:
            messages.remove(handler)

    def post_message(self, data):
        """Send a JSON-serializable value to the page.

        The page receives it as the ``data`` of a ``message`` event:
        ``chrome.webview.addEventListener("message", e => e.data)``.

        Args:
            data (object): value to serialize with ``json.dumps``. Non-ASCII
                text is sent as is, not escaped as unicode sequences, because
                IronPython 2's ASCII-escaping encoder raises on some mixed
                Cyrillic and Latin-1 strings.

        Returns:
            (bool): True when the message was accepted for delivery, which does
            not mean the page received it: off the UI thread it is only queued,
            and while the page navigates itself it is held, then dropped if
            another page replaces this one.
            False when the window is closed or cannot accept messages,
            including while pyRevit loads a page (e.g. right after
            :func:`open_page`).
        """
        return self._post_json(json.dumps(data, ensure_ascii=False))

    def _post_json(self, text):
        """Send pre-encoded JSON to the page; returns as :func:`post_message`."""
        if not self._runtime_output().IsWindowReady:
            return False
        return self._runtime_output().window.PostWebMessage(text)

    def update_progress(self, cur_value, max_value):
        """Activate and update the output window progress bar.

        Args:
            cur_value (float): current progress value e.g. 50
            max_value (float): total value e.g. 100

        Examples:
            ```python
            output = pyrevit.output.get_output()
            for i in range(100):
                output.update_progress(i, 100)
            ```
        """
        return self._runtime_output().update_progress(cur_value, max_value)

    def reset_progress(self):
        """Reset output window progress bar to zero."""
        return self._runtime_output().reset_progress()

    def hide_progress(self):
        """Hide output window progress bar."""
        return self._runtime_output().hide_progress()

    def unhide_progress(self):
        """Unhide output window progress bar."""
        return self._runtime_output().unhide_progress()

    def indeterminate_progress(self, state):
        """Show or hide indeterminate progress bar."""
        return self._runtime_output().indeterminate_progress(state)

    def show_logpanel(self):
        """Show output window logging panel."""
        return self._runtime_output().show_logpanel()

    def hide_logpanel(self):
        """Hide output window logging panel."""
        return self._runtime_output().hide_logpanel()

    def log_debug(self, message):
        """Report DEBUG message into output logging panel."""
        return self._runtime_output().log_debug(safe_strtype(message))

    def log_success(self, message):
        """Report SUCCESS message into output logging panel."""
        return self._runtime_output().log_success(safe_strtype(message))

    def log_info(self, message):
        """Report INFO message into output logging panel."""
        return self._runtime_output().log_info(safe_strtype(message))

    def log_warning(self, message):
        """Report WARNING message into output logging panel."""
        return self._runtime_output().log_warning(safe_strtype(message))

    def log_error(self, message):
        """Report ERROR message into output logging panel."""
        return self._runtime_output().log_error(safe_strtype(message))

    def set_icon(self, iconpath):
        """Sets icon on the output window."""
        return self._runtime_output().set_icon(iconpath)

    def reset_icon(self):
        """Resets the output window icon to the default."""
        return self._runtime_output().reset_icon()

    def print_html(self, html_str):
        """Add the html code to the output window.

        Examples:
            ```python
            output = pyrevit.output.get_output()
            output.print_html('<strong>Title</strong>')
            ```
        """
        return self._runtime_output().print_html(safe_strtype(html_str))

    def print_code(self, code_str):
        """Print code to the output window with special formatting.

        Examples:
            ```python
            output = pyrevit.output.get_output()
            output.print_code('value = 12')
            ```
        """
        return self._runtime_output().print_code(safe_strtype(code_str))

    def print_md(self, md_str):
        """Process markdown code and print to output window.

        Examples:
            ```python
            output = pyrevit.output.get_output()
            output.print_md('### Title')
            ```
        """
        return self._runtime_output().print_md(safe_strtype(md_str))

    def print_table(
        self, table_data, columns=None, formats=None, title="", last_line_style=""
    ):
        """Print provided data in a table in output window.

        Args:
            table_data (list[iterable[Any]]): 2D array of data
            title (str): table title
            columns (list[str]): list of column names
            formats (list[str]): column data formats
            last_line_style (str): css style of last row

        Examples:
            ```python
            data = [
            ['row1', 'data', 'data', 80 ],
            ['row2', 'data', 'data', 45 ],
            ]
            output.print_table(
            table_data=data,
            title="Example Table",
            columns=["Row Name", "Column 1", "Column 2", "Percentage"],
            formats=['', '', '', '{}%'],
            last_line_style='color:red;'
            )
            ```
        """
        return self._runtime_output().print_table(
            table_data, columns, formats, title, last_line_style
        )

    def print_html_table(
        self,
        table_data,
        columns=None,
        formats=None,
        title="",
        last_line_style="",
        **kwargs
    ):  # fmt: skip
        """Print provided data in a HTML table in output window.

        The same window can output several tables, each with their own
        formatting options.

        Args:
            table_data (list[iterable[Any]]): 2D array of data
            title (str): table title
            columns (list[str]): list of column names
            formats (list[str]): column data formats using python string formatting
            last_line_style (str): css style of last row of data (NB applies to all tables in this output)
            **kwargs: extra formatting options:

                - column_head_align_styles (list[str]): css align-text styles for header row
                - column_data_align_styles (list[str]): css align-text styles for data rows
                - column_widths (list[str]): list of CSS widths in either px or %
                - column_vertical_border_style (str): CSS compact border definition
                - table_width_style (str): CSS width for the whole table, in either px or %
                - repeat_head_as_foot (bool): repeat the header row at the table foot (useful for long tables)
                - row_striping (bool): False to override the default white-grey row stripes and make all white

        Examples:
            ```python
            data = [
            ['row1', 'data', 'data', 80 ],
            ['row2', 'data', 'data', 45 ],
            ]
            output.print_html_table(
            table_data=data,
            title="Example Table",
            columns=["Row Name", "Column 1", "Column 2", "Percentage"],
            formats=['', '', '', '{}%'],
            last_line_style='color:red;',
            column_head_align_styles=["left", "left", "center", "right"],
            column_data_align_styles=["left", "left", "center", "right"],
            column_widths=["100px", "100px", "500px", "100px"],
            column_vertical_border_style="border:black solid 1px",
            table_width_style='width:100%',
            repeat_head_as_foot=True,
            row_striping=False
            )
            ```
        """
        return self._runtime_output().print_html_table(
            table_data,
            columns,
            formats,
            title,
            last_line_style,
            kwargs.get("column_head_align_styles", None),
            kwargs.get("column_data_align_styles", None),
            kwargs.get("column_widths", None),
            kwargs.get("column_vertical_border_style", None),
            kwargs.get("table_width_style", None),
            kwargs.get("repeat_head_as_foot", False),
            kwargs.get("row_striping", True),
        )

    def print_image(self, image_path):
        r"""Prints given image to the output.

        Examples:
            ```python
            output = pyrevit.output.get_output()
            output.print_image(r'C:\image.gif')
            ```
        """
        return self._runtime_output().print_image(image_path)

    @staticmethod
    def buttonify(uibutton, title=None):
        """Create an output-safe html button for a Revit ribbon button."""
        label = (
            title
            or getattr(uibutton, "Text", None)
            or getattr(uibutton, "AutomationName", None)
            or getattr(uibutton, "Name", None)
            or safe_strtype(uibutton)
        )
        control_id = (
            getattr(uibutton, "Id", None)
            or getattr(uibutton, "Name", None)
            or EXEC_PARAMS.command_controlid
        )
        label = (
            safe_strtype(label)
            .replace("&", "&amp;")
            .replace("<", "&lt;")
            .replace(">", "&gt;")
        )
        quoted_control_id = urlquote(safe_strtype(control_id))

        return coreutils.prepare_html_str(
            '<a href="revit://outputhelpers?command=button&controlid={}" '
            'style="display:inline-block;text-decoration:none;font:inherit;'
            "padding:4px 10px;border:1px solid #8a8f94;"
            'background:#f5f6f7;color:#233749;">{}</a>'.format(quoted_control_id, label)
        )

    def print_button(self, uibutton, title=None):
        """Print a Revit ribbon button as an embedded output button."""
        self.print_html(coreutils.reverse_html(self.buttonify(uibutton, title)))

    def insert_divider(self, level=""):
        """Add horizontal rule to the output window."""
        return self._runtime_output().insert_divider(level)

    def next_page(self):
        """Add hidden next page tag to the output window.

        This is helpful to silently separate the output to multiple pages
        for better printing.
        """
        return self._runtime_output().next_page()

    @staticmethod
    def linkify(element_ids, title=None, output=None):
        """Create clickable link for the provided element ids.

        This method, creates the link but does not print it directly. Any number
        of ids is supported: lists too long to fit in a url are stored in the
        output window and the link refers to them.

        Note:
            Called on an output wrapper, the link is bound to that wrapper's
            window. Called on the class, it is bound to the running command's.

        Args:
            element_ids (ElementId | list[ElementId]): single or multiple ids
            title (str): tile of the link. defaults to list of element ids
            output (ScriptOutput): output window that resolves the link when
                the ids are stored; defaults to the running command's output

        Returns:
            (str): clickable link

        Examples:
            ```python
            output = pyrevit.output.get_output()
            for idx, elid in enumerate(element_ids):
                print('{}: {}'.format(idx+1, output.linkify(elid)))
            ```
        """

        def register_ids(comma_separated_ids):
            target = output or _command_runtime_output()
            return target.register_element_ids(comma_separated_ids)

        return coreutils.prepare_html_str(
            linkmaker.make_link(element_ids, contents=title, register_ids=register_ids)
        )

    def make_echarts_line(self):
        """Create an Apache ECharts line chart for this output window."""
        from pyrevit.output.echarts import EChartsChart

        return EChartsChart(self, "line")

    def make_echarts_bar(self):
        """Create an Apache ECharts bar chart for this output window."""
        from pyrevit.output.echarts import EChartsChart

        return EChartsChart(self, "bar")

    def make_echarts_pie(self, style="filled", pad_angle=5):
        """Create an Apache ECharts pie or doughnut chart.

        Args:
            style (str): ``"filled"``, ``"doughnut"``, or ``"padded"``.
            pad_angle (int | float): Gap in degrees when ``style`` is ``"padded"``.

        Raises:
            ValueError: The style is not supported.
        """
        from pyrevit.output.echarts import EChartsChart

        chart_types = {
            "filled": "pie",
            "doughnut": "rounded_doughnut",
            "padded": "padded_pie",
        }
        if style not in chart_types:
            raise ValueError("Pie style must be 'filled', 'doughnut', or 'padded'.")
        return EChartsChart(self, chart_types[style], pad_angle=pad_angle)

    def make_echarts_scatter(self, x_label="X", y_label="Y"):
        """Create an Apache ECharts scatter chart for pairs of numeric values."""
        from pyrevit.output.echarts import EChartsChart

        return EChartsChart(self, "scatter", axis_labels=(x_label, y_label))

    def make_echarts_radar(self, style="default", layout="overlay"):
        """Create an Apache ECharts radar chart.

        Args:
            style (str): ``"default"`` or ``"customized"``.
            layout (str): ``"overlay"`` for one shared grid or ``"side_by_side"``
                to plot up to two datasets on individual grids.

        Raises:
            ValueError: The style or layout is not supported.
        """
        from pyrevit.output.echarts import EChartsChart

        styles = {"default": "radar", "customized": "customized_radar"}
        if style not in styles:
            raise ValueError("Radar style must be 'default' or 'customized'.")
        if layout not in ("overlay", "side_by_side"):
            raise ValueError("Radar layout must be 'overlay' or 'side_by_side'.")
        return EChartsChart(self, styles[style], radar_layout=layout)

    def make_echarts_gauge(self, preset="default", color="#3569b8"):
        """Create an Apache ECharts gauge.

        Args:
            preset (str): ``"default"``, ``"stage"``, ``"grade"``, or ``"custom"``.
            color (str): Progress arc color when ``preset`` is ``"custom"``.

        Raises:
            ValueError: The preset is not supported.
        """
        if preset == "default":
            from pyrevit.output.echarts import EChartsChart

            return EChartsChart(self, "gauge")
        if preset in ("stage", "grade", "custom"):
            from pyrevit.output.echarts_presets import EChartsGaugePreset

            return EChartsGaugePreset(self, preset, color)
        raise ValueError(
            "Gauge preset must be 'default', 'stage', 'grade', or 'custom'."
        )

    def make_echarts_calendar_heatmap(self, start, end=None):
        """Create a heatmap for a calendar year or an inclusive date range."""
        from pyrevit.output.echarts_presets import EChartsCalendar

        return EChartsCalendar(self, start, end)

    def make_echarts_bar_drilldown(self):
        """Create an animated bar chart with click-to-expand categories."""
        from pyrevit.output.echarts_presets import EChartsDrilldown

        return EChartsDrilldown(self)

    def make_echarts_race(self, kind="bar", interval=1000):
        """Create an animated line or bar race over a sequence of time labels.

        Args:
            kind (str): ``"bar"`` or ``"line"``.
            interval (int | float): Step interval in milliseconds, at least 100.

        Raises:
            ValueError: The kind or interval is invalid.
        """
        from pyrevit.output.echarts_presets import EChartsRace

        return EChartsRace(self, kind, interval)

    def make_echarts_bar3d(self, x_label="X", y_label="Y", z_label="Value"):
        """Plot dataset rows as 3D bars on two category axes and one value axis."""
        from pyrevit.output.echarts_presets import EChartsGLChart

        return EChartsGLChart(self, "bar3D", (x_label, y_label, z_label))

    def make_echarts_scatter3d(self, x_label="X", y_label="Y", z_label="Z"):
        """Plot numeric x, y, z positions as points in a 3D chart."""
        from pyrevit.output.echarts_presets import EChartsGLChart

        return EChartsGLChart(self, "scatter3D", (x_label, y_label, z_label))

    def make_chart(self, version=None):
        """:obj:`PyRevitOutputChart`: Return chart object."""
        return charts.PyRevitOutputChart(self, version=version)

    def make_line_chart(self, version=None):
        """:obj:`PyRevitOutputChart`: Return line chart object."""
        return charts.PyRevitOutputChart(
            self, chart_type=charts.LINE_CHART, version=version
        )

    def make_stacked_chart(self, version=None):
        """:obj:`PyRevitOutputChart`: Return stacked chart object."""
        chart = charts.PyRevitOutputChart(
            self, chart_type=charts.LINE_CHART, version=version
        )
        chart.options.scales = {
            "yAxes": [
                {
                    "stacked": True,
                }
            ]
        }
        return chart

    def make_bar_chart(self, version=None):
        """:obj:`PyRevitOutputChart`: Return bar chart object."""
        return charts.PyRevitOutputChart(
            self, chart_type=charts.BAR_CHART, version=version
        )

    def make_radar_chart(self, version=None):
        """:obj:`PyRevitOutputChart`: Return radar chart object."""
        return charts.PyRevitOutputChart(
            self, chart_type=charts.RADAR_CHART, version=version
        )

    def make_polar_chart(self, version=None):
        """:obj:`PyRevitOutputChart`: Return polar chart object."""
        return charts.PyRevitOutputChart(
            self, chart_type=charts.POLAR_CHART, version=version
        )

    def make_pie_chart(self, version=None):
        """:obj:`PyRevitOutputChart`: Return pie chart object."""
        return charts.PyRevitOutputChart(
            self, chart_type=charts.PIE_CHART, version=version
        )

    def make_doughnut_chart(self, version=None):
        """:obj:`PyRevitOutputChart`: Return doughnut chart object."""
        return charts.PyRevitOutputChart(
            self, chart_type=charts.DOUGHNUT_CHART, version=version
        )

    def make_bubble_chart(self, version=None):
        """:obj:`PyRevitOutputChart`: Return bubble chart object."""
        return charts.PyRevitOutputChart(
            self, chart_type=charts.BUBBLE_CHART, version=version
        )


def get_output():
    """:obj:`PyRevitOutputWindow`: Return a wrapper bound to current output.

    Retain the returned wrapper when it will be used by a deferred or modeless
    callback after the current command returns.

    During an agent run it returns ``pyrevit.agent._output.RunOutput``
    instead: printing writes plain text to ``sys.stdout``, window controls do
    nothing, and no other attribute reaches the real output window.
    """
    try:
        from pyrevit import agent
    except ImportError:
        return PyRevitOutputWindow()

    if agent.run_active():
        from pyrevit.agent._output import RunOutput

        return RunOutput()
    return PyRevitOutputWindow()
