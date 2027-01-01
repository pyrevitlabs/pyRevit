"""In-engine runner for agent-submitted source.

The agent host writes an entry script that calls :func:`run` with the
``AgentScriptContext`` it built. The runner executes the agent source in a
fresh namespace, captures everything printed, serializes ``result`` to JSON,
and reports all of it back through the context.

Invariant:
    This module must stay parseable by IronPython 2.7, IronPython 3.4 and
    CPython 3, because the host picks the engine per request.

Invariant:
    pyrevitlib is loaded live while the host is a compiled DLL that only
    changes after a rebuild and a Revit restart, so this module can meet an
    older ``AgentScriptContext``. Read any context member added after the
    first release with ``getattr`` and a default that keeps the old behavior.
"""

import ast
import io
import json
import keyword
import linecache
import os.path as op
import re
import sys
import threading
import time
import tokenize
import traceback
import types
from collections import OrderedDict, deque
from itertools import compress

try:
    from StringIO import StringIO
except ImportError:
    from io import StringIO

import System

from pyrevit import agent as run_guard
from pyrevit.api import DB, UI
from pyrevit.compat import IRONPY, PY2, get_elementid_value_func

SOURCE_NAME = "<agent-script>"
IRONPYTHON_TRACED_RECURSION_LIMIT = 500
"""Python call depth a traced IronPython run may reach.

Warning:
    A trace function makes every IronPython frame larger, so on Revit's 1 MB
    main thread a traced run with several ``with`` or ``try`` blocks per frame
    overflows the stack and crashes Revit between 750 and 900 calls, below
    the engine's limit of 1000. Untraced runs keep the engine's limit.
"""

_WATCHDOG_RETRY_SECONDS = 0.2
_WATCHDOG_ESCALATE_SECONDS = 1.0
_ESCALATION_TOOL_IDS = (4, 3)
_START_RECORDER = "__agent_start__"
_CO_OPTIMIZED = 0x1
_MAX_OUTPUT_CHARS = 64 * 1024
_TEXT_TYPES = (type(""), type(b"".decode("ascii")))

_clock = getattr(time, "perf_counter", None) or time.time

_elementid_value_raw = get_elementid_value_func()

_NET_INTEGER_TYPES = (
    System.Int16,
    System.Int32,
    System.Int64,
    System.UInt16,
    System.UInt32,
    System.UInt64,
)
_NET_FLOAT_TYPES = (System.Single, System.Double, System.Decimal)


class RunTimedOut(BaseException):
    """Raised inside the agent script once its time limit has passed.

    Derives from ``BaseException`` so a script's ``except Exception`` can't
    swallow it. The runner narrows every bare ``except`` and ``except
    BaseException`` (or ``except builtins.BaseException``) in the script to
    ``except Exception`` before compiling, and records that the deadline
    passed so :func:`run` fails the run even if the script then ends
    normally. A handler that still catches it, such
    as one reached through an alias, is stopped at the next rewritten loop
    header, or on CPython 3.12+ by the watchdog's jump escalation.
    """


class _CappedOutput(StringIO):
    """Captured stdout/stderr that keeps the start and the end of the output.

    Keeps the first ``head`` and the last ``tail`` characters written and drops
    what lies between as it is written, so printing without limit holds a
    bounded amount of memory.

    Invariant:
        The runner sizes ``head`` and ``tail`` to one character past the host's
        64 KB output cap (``AgentRunService.MaxOutputChars``), so the host still
        sees long output as truncated and keeps both of its ends. ``truncate``
        can shrink output with a dropped middle to below that cap, so the runner
        also reports the gap from :meth:`read_with_gap` to the host.

    Note:
        The head limit counts every character ever written and none is given
        back: ``truncate`` shrinks what is kept, head and tail together, but
        frees no room, and ``seek`` is neutralised because writes always append.
        The lock must stay reentrant and the tail empty while
        ``StringIO.truncate`` runs: IronPython 2.7's calls ``getvalue``.
        ``writelines`` must stay defined here: IronPython 3.4's StringIO
        implements it in .NET without calling an overridden ``write``, and
        ``sys.stdout.writelines`` then raises ``TypeError``.
    """

    def __init__(self, head, tail=0):
        StringIO.__init__(self)
        self._room = head
        self._end = 0
        self._tail = deque()
        self._tail_limit = tail
        self._tail_length = 0
        self._tail_dropped = False
        self._lock = threading.RLock()

    def write(self, text):
        if PY2 and not isinstance(text, _TEXT_TYPES):
            text = str(text)
        with self._lock:
            past_head = text
            if self._room > 0:
                kept = text[: self._room]
                past_head = text[len(kept) :]
                self._room -= len(kept)
                if StringIO.tell(self) != self._end:
                    StringIO.seek(self, self._end)
                StringIO.write(self, kept)
                self._end += len(kept)
            if past_head and self._tail_limit:
                self._keep_tail(past_head)
        return len(text)

    def _keep_tail(self, text):
        if len(text) > self._tail_limit:
            self._tail_dropped = True
        text = text[-self._tail_limit :]
        self._tail.append(text)
        self._tail_length += len(text)
        while self._tail_length - len(self._tail[0]) >= self._tail_limit:
            self._tail_length -= len(self._tail.popleft())
            self._tail_dropped = True

    def _has_gap(self):
        return self._tail_dropped or self._tail_length > self._tail_limit

    def read_with_gap(self):
        """Captured text and the part of it in front of the dropped middle.

        Returns:
            tuple: ``getvalue()`` and that part, or ``None`` in its place when
                nothing is missing, both read under one lock.
        """
        with self._lock:
            before_gap = StringIO.getvalue(self) if self._has_gap() else None
            return self.getvalue(), before_gap

    def getvalue(self):
        with self._lock:
            head = StringIO.getvalue(self)
            if not self._tail:
                return head
            return head + "".join(self._tail)[-self._tail_limit :]

    def writelines(self, lines):
        for line in lines:
            self.write(line)

    def truncate(self, size=None):
        with self._lock:
            tail = "".join(self._tail)[-self._tail_limit :] if self._tail else ""
            if size is None:
                size = StringIO.tell(self)
                if size == self._end:
                    size += len(tail)
            kept_tail = tail
            has_gap = self._has_gap()
            self._tail.clear()
            self._tail_length = 0
            try:
                result = StringIO.truncate(self, min(size, self._end))
                kept_tail = tail[: max(size - self._end, 0)]
                self._end = min(self._end, size)
                has_gap = has_gap and bool(kept_tail)
            finally:
                if kept_tail:
                    self._keep_tail(kept_tail)
                self._tail_dropped = has_gap
            return result if result is None else size


class _NarrowBroadHandlers(ast.NodeTransformer):
    """Turn handlers that would catch ``RunTimedOut`` into ``except Exception``.

    Narrowing keeps ``RunTimedOut`` away from the handlers the runner can
    see. Code it does not rewrite, such as runtime-compiled code, relies on
    the jump escalation on CPython 3.12+ and on the trace function on
    IronPython, which Python removes once it has raised; a loop there that
    catches the timeout can't be stopped again.
    """

    def __init__(self):
        ast.NodeTransformer.__init__(self)
        self.narrowed = []

    def visit_ExceptHandler(self, node):
        self.generic_visit(node)
        if _catches_base_exception(node.type):
            original_type = node.type
            node.type = ast.copy_location(
                ast.Name(id="Exception", ctx=ast.Load()), original_type or node
            )
            self.narrowed.append(node)
        return node


def _catches_base_exception(handler_type):
    if handler_type is None:
        return True
    if isinstance(handler_type, ast.Name):
        return handler_type.id == "BaseException"
    if isinstance(handler_type, ast.Attribute):
        return handler_type.attr == "BaseException"
    if isinstance(handler_type, ast.Tuple):
        return any(_catches_base_exception(item) for item in handler_type.elts)
    return False


def _source_lines(source):
    """Split physical source lines without treating string contents as newlines."""
    lines = []
    start = 0
    for match in re.finditer(r"\r\n|\r|\n", source):
        lines.append(source[start : match.end()])
        start = match.end()
    if start < len(source):
        lines.append(source[start:])
    return lines


def _narrow_source_handlers(source, handlers):
    """Rewrite only handler headers without compiling an AST on IronPython.

    IronPython loses source lines when compiling ASTs even when their locations
    are populated. Keep the original source and its newline count instead,
    including multiline exception tuples and Python 2 exception bindings.
    Preserve the star in exception group handlers while narrowing their types.

    Raises:
        ValueError: not every handler header was found in the source; the
            caller then compiles the narrowed AST instead of source that would
            still catch the timeout.
    """
    positions = set((node.lineno, node.col_offset) for node in handlers)
    lines = _source_lines(source)
    offsets = [0]
    for line in lines:
        offsets.append(offsets[-1] + len(line))
    replacements = []
    header_start = None
    depth = 0
    token_source = source.replace("\r\n", "\n").replace("\r", "\n")
    for token in tokenize.generate_tokens(StringIO(token_source).readline):
        token_type, text, start, end, _ = token
        if header_start is None:
            if text == "except" and start in positions:
                header_start = end
                depth = 0
                type_started = False
            continue
        if not type_started:
            type_started = True
            if text == "*":
                header_start = end
                continue
        if depth == 0 and text in (":", "as", ","):
            first = offsets[header_start[0] - 1] + header_start[1]
            last = offsets[start[0] - 1] + start[1]
            newlines = "".join(re.findall(r"\r\n|\r|\n", source[first:last]))
            replacement = " (Exception" + newlines + ") "
            replacements.append((first, last, replacement))
            header_start = None
        elif token_type == tokenize.OP:
            if text in ("(", "[", "{"):
                depth += 1
            elif text in (")", "]", "}"):
                depth -= 1
    if len(replacements) != len(positions):
        raise ValueError(
            "rewrote {} of {} handler headers".format(len(replacements), len(positions))
        )
    for first, last, replacement in reversed(replacements):
        source = source[:first] + replacement + source[last:]
    return source


def _guard_loop_headers(source):
    """Make every loop in the source check the run deadline on each iteration.

    ``for`` loops and comprehensions iterate ``__agent_loop__((iterable))``
    and ``while`` conditions become ``__agent_tick__() and (condition)``.
    Only the header expressions change and every newline stays in place, so
    line numbers and tracebacks still match the submitted source. Closing
    parentheses go right after the expression's last token, so columns on
    the following lines stay put too. ``async for`` loops are left alone:
    only CPython runs them, and its watchdog interrupts them.

    Raises:
        Exception: the source could not be tokenized; compile it unguarded.
    """
    lines = _source_lines(source)
    offsets = [0]
    for line in lines:
        offsets.append(offsets[-1] + len(line))

    def offset_of(position):
        return offsets[position[0] - 1] + position[1]

    insertions = []
    open_headers = []
    depth = 0
    last_end = None
    previous = None
    for token in _significant_tokens(source):
        token_type, text, start, end, _ = token
        while open_headers and _ends_loop_header(open_headers[-1], token, depth):
            header = open_headers.pop()
            if header["guarded"]:
                insertions.append((offset_of(last_end), header["close"]))
        last_end = end
        if token_type == tokenize.NAME:
            if text == "while":
                insertions.append((offset_of(end), " __agent_tick__() and ("))
                open_headers.append(
                    {"depth": depth, "close": ")", "iterating": True, "guarded": True}
                )
            elif text == "for":
                open_headers.append(
                    {
                        "depth": depth,
                        "close": "))",
                        "iterating": False,
                        "guarded": previous != "async",
                    }
                )
            elif (
                text == "in"
                and open_headers
                and not open_headers[-1]["iterating"]
                and open_headers[-1]["depth"] == depth
            ):
                open_headers[-1]["iterating"] = True
                if open_headers[-1]["guarded"]:
                    insertions.append((offset_of(end), " __agent_loop__(("))
        elif token_type == tokenize.OP:
            if text in ("(", "[", "{"):
                depth += 1
            elif text in (")", "]", "}"):
                depth -= 1
        previous = text
    if open_headers:
        raise SyntaxError("unterminated loop header")
    for position, text in sorted(insertions, key=lambda item: item[0], reverse=True):
        source = source[:position] + text + source[position:]
    return source


class _WorkspaceLoopGuard(object):
    """Import hook that compiles the workspace's modules with guarded loops.

    Active only while a run is, on ``sys.meta_path``. A module found under the
    run's workspace folder, and only when ``sys.path`` order selects it, is
    compiled through :func:`_guard_loop_headers` and
    gets the run's ``__agent_tick__`` and ``__agent_loop__``, so a timeout
    stops loops inside workspace code. Everything outside the workspace,
    pyrevitlib and rpw included, imports as usual and stays unguarded.

    A top-level workspace module never shadows a module that another
    ``sys.meta_path`` finder or an earlier ``sys.path`` entry (a folder, a ZIP
    file) can already resolve, whatever form that module has: the hook hands
    the import to that provider, returning its spec or loader, so the result
    does not depend on where the provider sits in ``sys.meta_path``. The
    standard library, which some engines serve from archives or a resource
    importer, behind a path finder that would find the workspace first, is
    covered that way.

    Note:
        Both the PEP 302 protocol (``find_module``/``load_module``, IronPython
        2.7) and the PEP 451 one (``find_spec``/``exec_module``) are
        implemented. Modules get the same broad-handler narrowing as the
        script, so a bare ``except`` cannot swallow the timeout. Namespace
        packages are not rewritten. On engines without
        ``PyThreadState_SetAsyncExc``, importing a module whose loops the
        rewrite can't see (code compiled at run time, a loop inside an
        f-string) calls ``on_unguarded``, which turns on per-line deadline
        checks for the rest of the run.
    """

    def __init__(self, workspace, guards, on_unguarded=lambda: None):
        self._root = _folder_prefix(workspace)
        self._libraries = _library_prefixes(self._root)
        self._guards = guards
        self._on_unguarded = on_unguarded
        self._paths = {}

    def _locate(self, fullname, path):
        if path is None and fullname in sys.builtin_module_names:
            return None
        if path is not None and not self._owns_parent(fullname):
            return None
        name = fullname.rpartition(".")[2]
        folders = path if path is not None else sys.path
        folders = [op.abspath(f) for f in folders if f and isinstance(f, str)]
        for folder in folders:
            package = op.join(folder, name, "__init__.py")
            module = op.join(folder, name + ".py")
            found = (package, True) if op.isfile(package) else None
            found = found or ((module, False) if op.isfile(module) else None)
            if found:
                return found if self._is_workspace_file(found[0]) else None
        return None

    def _provided_elsewhere(self, fullname):
        for finder in list(sys.meta_path):
            if finder is not self:
                found = self._ask(finder, fullname, True)
                if found is not None:
                    return found
        import pkgutil

        for entry in list(sys.path):
            if not entry or not isinstance(entry, str):
                continue
            if _is_under(op.join(op.abspath(entry), "x"), self._root):
                break
            try:
                importer = pkgutil.get_importer(entry)
            except Exception:
                continue
            found = None if importer is None else self._ask(importer, fullname, False)
            if found is not None:
                return found
        return None

    def _ask(self, provider, fullname, is_finder):
        try:
            if hasattr(provider, "find_spec"):
                found = (
                    provider.find_spec(fullname, None)
                    if is_finder
                    else provider.find_spec(fullname)
                )
            elif hasattr(provider, "find_module"):
                found = (
                    provider.find_module(fullname, None)
                    if is_finder
                    else provider.find_module(fullname)
                )
            else:
                return None
        except Exception:
            return None
        if found is None or getattr(found, "loader", found) is None:
            return None
        origin = getattr(found, "origin", None) or getattr(found, "filename", None)
        if origin is None:
            loader = getattr(found, "loader", found)
            try:
                origin = loader.get_filename(fullname)
            except Exception:
                origin = None
        return None if self._is_workspace_file(origin) else found

    def _is_workspace_file(self, filename):
        return _is_under(filename, self._root) and not any(
            _is_under(filename, prefix) for prefix in self._libraries
        )

    def _owns_parent(self, fullname):
        parent = sys.modules.get(fullname.rpartition(".")[0])
        return getattr(parent, "__loader__", None) is self

    def find_module(self, fullname, path=None):
        if not self._locate(fullname, path):
            return None
        if path is None:
            provided = self._provided_elsewhere(fullname)
            if provided is not None:
                return getattr(provided, "loader", provided)
        self._paths[fullname] = path
        return self

    def load_module(self, fullname):
        filename, is_package = self._locate(fullname, self._paths.pop(fullname, None))
        module = sys.modules.get(fullname)
        created = module is None
        if created:
            module = types.ModuleType(fullname)
        module.__file__ = filename
        module.__loader__ = self
        if is_package:
            module.__path__ = [op.dirname(filename)]
            module.__package__ = fullname
        else:
            module.__package__ = fullname.rpartition(".")[0]
        sys.modules[fullname] = module
        try:
            self.exec_module(module)
        except BaseException:
            if created:
                sys.modules.pop(fullname, None)
            raise
        return module

    def find_spec(self, fullname, path=None, target=None):
        located = self._locate(fullname, path)
        if not located:
            return None
        import importlib.util

        if path is None:
            provided = self._provided_elsewhere(fullname)
            if provided is not None:
                if hasattr(provided, "loader"):
                    return provided
                return importlib.util.spec_from_loader(fullname, provided)

        filename, is_package = located
        return importlib.util.spec_from_file_location(
            fullname,
            filename,
            loader=self,
            submodule_search_locations=[op.dirname(filename)] if is_package else None,
        )

    def get_data(self, path):
        with open(path, "rb") as handle:
            return handle.read()

    def create_module(self, spec):
        return None

    def exec_module(self, module):
        with open(module.__file__, "rb") as handle:
            raw = handle.read()
        source = _decode_source(raw)
        code, rewrite_problem, guarded = _compile_source(source, True, module.__file__)
        if not guarded or (
            _set_async_exc_function() is None
            and (_runs_dynamic_code(source) or _hides_loops_in_fstrings(source))
        ):
            self._on_unguarded()
        if rewrite_problem:
            print(
                "[pyRevit agent] Could not fully rewrite {} ({}).".format(
                    module.__file__, rewrite_problem
                )
            )
        module.__dict__.update(self._guards)
        exec(code, module.__dict__)


def _decode_source(raw):
    if isinstance(raw, str):
        return raw
    encoding = tokenize.detect_encoding(io.BytesIO(raw).readline)[0]
    return raw.decode(encoding)


def _significant_tokens(source):
    token_source = source.replace("\r\n", "\n").replace("\r", "\n")
    for token in tokenize.generate_tokens(StringIO(token_source).readline):
        if token[0] not in _LAYOUT_TOKENS:
            yield token


def _runs_dynamic_code(source):
    """True when the source can compile and run code at run time.

    Code passed to ``exec``, ``eval``, ``execfile`` or the ``compile``
    builtin is never seen by :func:`_guard_loop_headers`, and IronPython 2.7's
    ``exec`` statement can't be intercepted, so such a run falls back to
    checking the deadline on every line of every frame. ``re.compile`` and
    other attribute calls named ``compile`` don't count.
    """
    previous = None
    for token in _significant_tokens(source):
        if token[0] == tokenize.NAME and token[1] in _DYNAMIC_CODE_NAMES:
            if token[1] != "compile" or previous != ".":
                return True
        previous = token[1]
    return False


_DYNAMIC_CODE_NAMES = ("exec", "eval", "execfile", "compile")


def _hides_loops_in_fstrings(source):
    """True when an f-string token holds a loop :func:`_guard_loop_headers` can't see.

    CPython before 3.12 tokenizes an f-string, replacement fields included,
    as one string token, and IronPython 3.4 as a name token for its prefix
    followed by one string token, so a comprehension inside one is never
    rewritten. Such a run falls back to checking the deadline on every line,
    like code compiled at run time.
    """
    previous = None
    for token in _significant_tokens(source):
        if token[0] == tokenize.STRING and _FIELD_LOOP.search(token[1]):
            prefix = re.match(r"[A-Za-z]*", token[1]).group()
            if _is_split_prefix(previous, token):
                prefix += previous[1]
            if "f" in prefix.lower():
                return True
        previous = token
    return False


def _is_split_prefix(previous, token):
    return (
        previous is not None
        and previous[0] == tokenize.NAME
        and set(previous[1].lower()) <= set("rbuf")
        and previous[3] == token[2]
    )


_FIELD_LOOP = re.compile(r"\{[^{}]*\b(?:for|while)\b")

_LAYOUT_TOKENS = (
    tokenize.NL,
    tokenize.NEWLINE,
    tokenize.COMMENT,
    tokenize.INDENT,
    tokenize.DEDENT,
)


def _ends_loop_header(header, token, depth):
    """True when ``token`` ends the guarded expression of an open loop header.

    A statement header (depth 0) ends at its colon. A comprehension's
    iterable ends at the next ``for``, ``if`` or ``async`` of the same
    comprehension, or at the bracket that closes it.
    """
    if not header["iterating"] or depth != header["depth"]:
        return False
    token_type, text = token[0], token[1]
    if header["depth"] == 0:
        return token_type == tokenize.OP and text == ":"
    if token_type == tokenize.NAME:
        return text in ("for", "if", "async")
    return token_type == tokenize.OP and text in (")", "]", "}")


def _compile_source(source, guard_loops=False, filename=SOURCE_NAME):
    """Compile the agent source with broad exception handlers narrowed.

    Args:
        source (str): the agent source.
        guard_loops (bool): also rewrite loop headers with
            :func:`_guard_loop_headers`.
        filename (str): the name the code object reports.

    Returns:
        tuple: the code object, None or a description of why source rewriting
        was skipped, and whether the loops are guarded. If rewritten source
        does not compile, compile the narrowed AST instead so broad handlers
        cannot swallow the timeout.

    Note:
        Prefer source text because IronPython reports every script frame as
        line 1 when compiling an AST. The fallback sacrifices source locations,
        not timeout safety.
    """
    tree = ast.parse(source, filename, "exec")
    narrower = _NarrowBroadHandlers()
    narrower.visit(tree)
    narrowed_source = source
    if narrower.narrowed:
        try:
            narrowed_source = _narrow_source_handlers(source, narrower.narrowed)
            compile(narrowed_source, filename, "exec")
        except Exception as ex:
            return (
                compile(ast.fix_missing_locations(tree), filename, "exec"),
                "{}: {}; compiled the narrowed AST instead; source line numbers "
                "may be unavailable".format(type(ex).__name__, _safe_text(ex)),
                False,
            )
    if guard_loops:
        try:
            guarded_source = _guard_loop_headers(narrowed_source)
            return compile(guarded_source, filename, "exec"), None, True
        except Exception as ex:
            return (
                compile(narrowed_source, filename, "exec"),
                "{}: {}; loops check the deadline through line tracing instead".format(
                    type(ex).__name__, _safe_text(ex)
                ),
                False,
            )
    return compile(narrowed_source, filename, "exec"), None, False


def _record_transaction_starts(source):
    """Route every ``<expr>.Start(...)`` call through ``__agent_start__``.

    ``t.Start()`` becomes ``__agent_start__(t).Start()``, which records ``t``
    if it is a Revit transaction before starting it. The object a start is
    called on is recorded whatever name, alias, factory or ``getattr`` it
    came from, and stays recorded after its variable is rebound, so these
    runs need no trace function to find a transaction left open. Only the
    object expression is wrapped and no newline is added, so line numbers
    still match the submitted source.

    Returns:
        tuple: the rewritten source, and whether every ``Start`` in the source
        is a wrapped call. It is False, and the source is returned unchanged,
        when the rewrite could not be proven to wrap exactly the ``.Start(``
        calls the parser sees; it is also False when ``Start`` appears any
        other way (``getattr(t, "Start")``, ``start = t.Start``, a name), since
        a start through it would not be recorded.

    Invariant:
        The rewrite is checked against the AST: the rewritten source must
        parse to the original tree with each ``.Start`` call's object wrapped
        in ``__agent_start__(...)``, and nothing else changed. The check also
        runs when the tokens show no ``Start`` call but the source contains
        the word, because IronPython 3.4 keeps an f-string, calls included,
        as one string token.
    """
    try:
        tokens = list(_significant_tokens(source))
    except Exception:
        return source, False
    lines = _source_lines(source)
    offsets = [0]
    for line in lines:
        offsets.append(offsets[-1] + len(line))

    def offset_of(position):
        return offsets[position[0] - 1] + position[1]

    insertions = []
    complete = True
    for index, token in enumerate(tokens):
        token_type, text = token[0], token[1]
        if token_type == tokenize.STRING and _is_start_literal(text):
            complete = False
        if token_type != tokenize.NAME or text != "Start":
            continue
        if not (
            0 < index < len(tokens) - 1
            and _is_op(tokens[index - 1], ".")
            and _is_op(tokens[index + 1], "(")
        ):
            complete = False
            continue
        first = _primary_start(tokens, index - 2)
        if first is None:
            return source, False
        insertions.append((offset_of(tokens[first][2]), _START_RECORDER + "("))
        insertions.append((offset_of(tokens[index - 2][3]), ")"))
    if not insertions and "Start" not in source:
        return source, complete
    rewritten = source
    for position, text in sorted(insertions, key=lambda item: item[0], reverse=True):
        rewritten = rewritten[:position] + text + rewritten[position:]
    try:
        expected = _WrapStartCalls().visit(ast.parse(source, SOURCE_NAME, "exec"))
        if ast.dump(expected) != ast.dump(ast.parse(rewritten, SOURCE_NAME, "exec")):
            return source, False
    except Exception:
        return source, False
    return rewritten, complete


class _WrapStartCalls(ast.NodeTransformer):
    """The AST :func:`_record_transaction_starts` must produce, built from the tree."""

    def visit_Call(self, node):
        self.generic_visit(node)
        if isinstance(node.func, ast.Attribute) and node.func.attr == "Start":
            recorder = ast.parse(_START_RECORDER + "(target)", mode="eval").body
            recorder.args[0] = node.func.value
            node.func.value = recorder
        return node


def _is_op(token, text):
    return token[0] == tokenize.OP and token[1] == text


def _is_start_literal(text):
    return text.lstrip("rRbBuUfF").strip("\"'") == "Start"


_CLOSING_BRACKETS = {")": "(", "]": "[", "}": "{"}


def _primary_start(tokens, index):
    """Index of the first token of the primary expression ending at ``index``.

    Walks back over names, attribute dots, strings and bracket groups: a
    group preceded by a name, a string or another group is a call or a
    subscript of it, while one preceded by a keyword or an operator starts
    the expression. Returns None for anything else.
    """
    while index >= 0:
        token_type, text = tokens[index][0], tokens[index][1]
        if token_type == tokenize.OP and text in _CLOSING_BRACKETS:
            index = _matching_bracket(tokens, index)
            if index is None:
                return None
            if index > 0 and _continues_primary(tokens[index - 1]):
                index -= 1
                continue
            return index
        if token_type == tokenize.NAME and not keyword.iskeyword(text):
            if index > 1 and _is_op(tokens[index - 1], "."):
                index -= 2
                continue
            return index
        if token_type == tokenize.STRING:
            while index > 0 and tokens[index - 1][0] == tokenize.STRING:
                index -= 1
            return index
        return None
    return None


def _matching_bracket(tokens, index):
    depth = 0
    while index >= 0:
        token_type, text = tokens[index][0], tokens[index][1]
        if token_type == tokenize.OP:
            if text in _CLOSING_BRACKETS:
                depth += 1
            elif text in ("(", "[", "{"):
                depth -= 1
                if depth == 0:
                    return index
        index -= 1
    return None


def _continues_primary(token):
    token_type, text = token[0], token[1]
    if token_type == tokenize.NAME:
        return not keyword.iskeyword(text)
    if token_type == tokenize.OP:
        return text in _CLOSING_BRACKETS
    return token_type == tokenize.STRING


def _needs_transaction_tracking(workspace, starts_recorded, dynamic_code):
    """True when transactions left open must be found by tracing script frames.

    A run whose every ``.Start(`` call goes through ``__agent_start__`` (see
    :func:`_record_transaction_starts`) needs no trace function. Tracing stays
    for starts the rewrite can't see: workspace helpers that return a
    started transaction, code compiled at run time, and ``Start`` reached
    any other way than a direct call.
    """
    return bool(workspace) or not starts_recorded or dynamic_code


def _start_recorder(transactions):
    """Return the ``__agent_start__`` function for one run.

    It records its argument in ``transactions`` when it is a Revit
    transaction and returns it, so the wrapped ``.Start(...)`` runs on the
    same object. Called on a transaction class itself, as in
    ``DB.Transaction.Start(t)``, it returns a stand-in whose ``Start``
    records ``t`` instead.
    """

    def agent_start(target):
        if isinstance(target, type) and _transaction_rank(target) is not None:
            return _UnboundStart(target, transactions)
        _track_transaction(target, transactions)
        return target

    return agent_start


class _UnboundStart(object):
    def __init__(self, kind, transactions):
        self._kind = kind
        self._transactions = transactions

    def Start(self, transaction, *args):
        _track_transaction(transaction, self._transactions)
        return self._kind.Start(transaction, *args)


def _execution_tracer(
    timeout_s, state, transactions, check_lines, track, recursion_cap=None
):
    """Build the ``sys.settrace`` function for one run.

    With ``track`` on, which :func:`run` only asks for when
    :func:`_needs_transaction_tracking` says the start recorder can't see
    every start, every frame running the agent source records the Revit
    transactions it holds on every line, so a transaction stays found even
    after its variable is rebound or deleted. The module frame does so
    through its globals. pyRevit, rpw and workspace code runs untraced. With
    ``check_lines`` on, every frame, the script's own and any code it
    compiles at run time or calls, also checks the watchdog's flag on each
    line. With ``recursion_cap`` set, every call puts a recursion limit the
    script raised above it back down to it.

    Warning:
        On CPython 3.12, never read ``f_locals`` from a line event of a frame
        whose locals are a plain dict: the module or a class body. The trace
        machinery writes the locals back into the frame, which clobbers the
        loop variable of an inlined comprehension (PEP 709); a module-level
        ``[v for v in values if v]`` silently came back empty. Function
        frames (``CO_OPTIMIZED``) are safe, so class bodies are read only
        when they return or an exception leaves them.

    Note:
        Line events are the dominant cost of a traced run: about 3
        microseconds each on IronPython, plus the cost of reading
        ``f_locals``. Tracing every line of every frame made a 200k-step
        loop take seconds (issue #3815), so loops are normally stopped by
        :func:`_guard_loop_headers` instead, and the module frame's globals
        are checked by type (see :func:`_track_globals`).
    """
    dict_locals_on_lines = _implementation() != "cpython"

    def raise_if_timed_out(frame):
        if state["timed_out"]:
            _track_stack_transactions(frame, transactions)
            if frame.f_code.co_filename != _RUNNER_FILENAME:
                state["interrupted"] = True
            raise RunTimedOut(timeout_s)

    def track_module(frame, event, arg):
        _track_globals(frame.f_globals, transactions)
        if event == "line":
            raise_if_timed_out(frame)
        return track_module

    def track_every_line(frame, event, arg):
        _track_frame_transactions(frame, transactions)
        if event == "line":
            raise_if_timed_out(frame)
        return track_every_line

    def track_on_exit(frame, event, arg):
        if event == "line":
            raise_if_timed_out(frame)
        else:
            _track_frame_transactions(frame, transactions)
        return track_on_exit

    def check_deadline(frame, event, arg):
        if event == "line":
            raise_if_timed_out(frame)
        return check_deadline

    def trace_call(frame, event, arg):
        if recursion_cap and sys.getrecursionlimit() > recursion_cap:
            sys.setrecursionlimit(recursion_cap)
        code = frame.f_code
        if not track or code.co_filename != SOURCE_NAME:
            return check_deadline if check_lines or state.get("check_lines") else None
        if code.co_name == "<module>":
            return track_module
        if dict_locals_on_lines or code.co_flags & _CO_OPTIMIZED:
            return track_every_line
        return track_on_exit

    return trace_call


def _loop_guards(timeout_s, state, transactions):
    """Return the ``__agent_tick__`` and ``__agent_loop__`` functions for one run.

    Both raise ``RunTimedOut`` once the watchdog has set
    ``state["timed_out"]``. They run in loop headers, outside any ``try`` in
    the loop body, so the script cannot swallow the timeout and keep looping.
    """

    def raise_timed_out():
        try:
            _track_stack_transactions(sys._getframe(2), transactions)
        except Exception:
            pass
        state["interrupted"] = True
        raise RunTimedOut(timeout_s)

    def agent_tick():
        if state["timed_out"]:
            raise_timed_out()
        return True

    def agent_loop(iterable):
        return guarded(iter(iterable))

    def guarded(iterator):
        for item in iterator:
            if state["timed_out"]:
                raise_timed_out()
            yield item

    return agent_tick, agent_loop


def _start_watchdog(timeout_s, state):
    """Set ``state["timed_out"]`` once ``timeout_s`` passes.

    The loop guards, or the line tracer when loops are unguarded, raise
    ``RunTimedOut`` when they next see the flag. On CPython the watchdog also
    keeps raising ``RunTimedOut`` in the script thread itself, which stops
    code the guards never see, such as a loop in a library function.

    An injection lands wherever the script happens to be, usually inside a
    loop body, so a handler the runner could not narrow, such as one
    reached through an alias or one in code compiled at run time, can
    swallow every one of them. If the run is still going
    ``_WATCHDOG_ESCALATE_SECONDS`` after the deadline, the watchdog arms a
    :class:`_JumpEscalation`, which raises at every backward jump: the end
    of a loop body, outside any ``try`` inside that body.

    Invariant:
        The script thread sets ``state["finished"]`` with a plain store once
        the script and the serialization of its ``result``, which can still
        run script code, are done, and at the latest when it stops the
        watchdog. From then on nothing new is
        raised in that thread, even if ``RunTimedOut`` interrupts the runner
        before it calls the returned function, so an injection can never
        outlive the run and reach other Python code on Revit's main thread.

    Returns:
        function: stops the watchdog and clears any injection still pending.
        It is also stored as ``state["stop_watchdog"]`` before the watchdog
        starts, so the runner can stop it even when ``RunTimedOut`` lands
        before this function has returned.
    """
    stopped = threading.Event()
    thread_id = threading.current_thread().ident
    inject = _timeout_injector(thread_id, state)
    escalation = _JumpEscalation(thread_id, timeout_s, state)

    def watch():
        if stopped.wait(timeout_s):
            return
        state["timed_out"] = True
        if inject is None:
            return
        escalate_at = _clock() + _WATCHDOG_ESCALATE_SECONDS
        while not stopped.is_set() and not state["finished"]:
            if not state.get("script_ended"):
                state["interrupted"] = True
            inject(RunTimedOut)
            if _clock() >= escalate_at:
                escalation.arm()
            stopped.wait(_WATCHDOG_RETRY_SECONDS)

    thread = threading.Thread(target=watch)
    thread.daemon = True

    def stop():
        state["finished"] = True
        stopped.set()
        if inject is None:
            return
        while True:
            try:
                thread.join()
                inject(None)
                escalation.release()
                return
            except RunTimedOut:
                pass

    state["stop_watchdog"] = stop
    thread.start()
    return stop


class _JumpEscalation(object):
    """Raise ``RunTimedOut`` at every backward jump of one thread (CPython 3.12+).

    Every loop iteration ends in a backward jump that sits after the loop
    body, so a ``try`` inside the body can't catch what is raised there. An
    enclosing loop that catches it hits its own backward jump next, so
    nothing that keeps looping can keep the run alive: not an aliased
    ``BaseException`` handler, an ``async for``, nor code compiled at run
    time. Uses a ``sys.monitoring`` tool id, so it costs nothing until it is
    armed and does nothing when no id is free or the engine lacks
    ``sys.monitoring``.

    Invariant:
        Once ``state["finished"]`` is set the callback never raises and
        :meth:`arm` does nothing. :meth:`release` must follow once the
        watchdog has stopped.
    """

    def __init__(self, thread_id, timeout_s, state):
        self._state = state
        self._thread_id = thread_id
        self._timeout_s = timeout_s
        self._tool_id = None
        self._lock = threading.Lock()

    def arm(self):
        monitoring = getattr(sys, "monitoring", None)
        with self._lock:
            if (
                monitoring is None
                or self._state["finished"]
                or self._tool_id is not None
            ):
                return
            for tool_id in _ESCALATION_TOOL_IDS:
                if monitoring.get_tool(tool_id) is None:
                    break
            else:
                return
            monitoring.use_tool_id(tool_id, "pyRevit agent timeout")
            self._tool_id = tool_id
            monitoring.register_callback(tool_id, monitoring.events.JUMP, self._on_jump)
            monitoring.set_events(tool_id, monitoring.events.JUMP)

    def release(self):
        with self._lock:
            tool_id, self._tool_id = self._tool_id, None
            if tool_id is None:
                return
            monitoring = sys.monitoring
            monitoring.set_events(tool_id, 0)
            monitoring.register_callback(tool_id, monitoring.events.JUMP, None)
            monitoring.free_tool_id(tool_id)

    def _on_jump(self, code, offset, destination):
        if (
            not self._state["finished"]
            and destination < offset
            and threading.get_ident() == self._thread_id
        ):
            if code.co_filename != _RUNNER_FILENAME:
                self._state["interrupted"] = True
            raise RunTimedOut(self._timeout_s)


def _timeout_injector(thread_id, state):
    """Return ``inject(exc_type)`` that raises in the script thread, or None.

    None on engines without :func:`_set_async_exc_function`.
    ``inject(None)`` clears an injection still pending.

    Invariant:
        ``inject(RunTimedOut)`` reads ``state["finished"]`` and calls
        ``PyThreadState_SetAsyncExc`` with prebuilt arguments and no Python
        call in between, so the GIL can't pass to the script thread between
        the check and the injection. Building the ctypes arguments inside
        ``inject`` would reopen that window.
    """
    raw = _set_async_exc_function()
    if raw is None:
        return None
    import ctypes

    target = ctypes.c_ulong(thread_id)
    timed_out = ctypes.py_object(RunTimedOut)

    def inject(exc_type):
        if exc_type is None:
            raw(target, None)
        elif not state["finished"]:
            raw(target, timed_out)

    return inject


def _set_async_exc_function():
    """Return CPython's ``PyThreadState_SetAsyncExc``, or None on other engines.

    Only CPython can raise an exception in a running thread from outside it;
    IronPython has no equivalent on .NET Core.
    """
    if _implementation() != "cpython":
        return None
    try:
        import ctypes

        return ctypes.pythonapi.PyThreadState_SetAsyncExc
    except (ImportError, AttributeError):
        return None


class _PhaseClock(object):
    """Report runner phase durations through ``context.ReportTiming``.

    Hosts built before ``ReportTiming`` existed get nothing reported.
    """

    def __init__(self, context):
        self._report = getattr(context, "ReportTiming", None)
        self._last = _clock()

    def lap(self, phase):
        now = _clock()
        if self._report is not None:
            try:
                self._report(phase, (now - self._last) * 1000.0)
            except Exception:
                self._report = None
        self._last = now


def _raise_if_past_deadline(timeout_s, started, state):
    if timeout_s and time.time() - started > timeout_s:
        state["timed_out"] = True
    if state["timed_out"]:
        raise RunTimedOut(timeout_s)


def _finish_and_stop_watchdog(state):
    """Mark the script finished and stop its watchdog, whatever is still pending.

    Invariant:
        Retries until both are done: an injection already in flight can land on
        any statement here, and leaving the watchdog running would keep raising
        ``RunTimedOut`` into Revit's main thread after the run.
    """
    while True:
        try:
            state["finished"] = True
            stop_watchdog = state.get("stop_watchdog")
            if stop_watchdog:
                stop_watchdog()
            return
        except RunTimedOut:
            pass


def _report_output(context, captured):
    output, before_gap = captured.read_with_gap()
    context.SetOutput(output)
    set_gap = getattr(context, "SetOutputGap", None)
    if before_gap is not None and set_gap is not None:
        set_gap(before_gap)


def run(context):
    """Execute ``context.Source`` and report the outcome on ``context``.

    Args:
        context (AgentScriptContext): run request and outcome sink from the host.

    Note:
        Never raises. Script errors, including a failure to serialize
        ``result`` and a ``BaseException`` such as ``KeyboardInterrupt``, are
        reported through ``context.SetError`` so the host can roll the run
        back. A run that passed its time limit reports no ``result``.

    Note:
        ``context.TimeoutSeconds`` is enforced by a watchdog thread that sets
        a flag every loop header of the agent source checks (see
        :func:`_guard_loop_headers`); on CPython it also raises
        ``RunTimedOut`` in the script thread. It stops Python code, including
        loops, but not a single blocking call such as a long Revit API call or
        ``time.sleep``, nor, on IronPython, a long loop inside a
        pyrevitlib or rpw function the script calls; the run fails with
        ``timeout`` once that call returns. Modules imported from the
        ``workspace`` folder get the same loop rewrite through an import hook
        (:class:`_WorkspaceLoopGuard`) that lives only as long as the run.
        On IronPython, a run with no trace function
        (see ``docs/agents/scripts.md``) has no check outside loop headers, so
        a callback passed to ``map``, ``filter`` or ``sorted`` over an endless
        iterable is not stopped.

    Note:
        While a trace function is installed, an IronPython run's recursion
        limit is held at :data:`IRONPYTHON_TRACED_RECURSION_LIMIT`, even if
        the script raises it, and the previous limit is restored when the
        script ends.

    Note:
        Transactions the script leaves open are found by rewriting each
        ``<expr>.Start(...)`` call to record its object first (see
        :func:`_record_transaction_starts`), so a script that opens
        transactions runs as fast as one that doesn't. A line tracer is only
        installed when that can't see every start: a ``workspace`` run, code
        compiled at run time, or ``Start`` reached other than by a direct
        call. Reported tracebacks leave out this module's frames.

    Warning:
        When ``context.Reckless`` is true (``[agent] reckless``, see
        ``docs/agents/approval.md``), none of the above applies: the source is
        compiled as submitted, no watchdog starts, no trace function is
        installed, and ``context.TimeoutSeconds`` is not enforced at all, so a
        runaway loop blocks Revit until the process is ended. Transactions
        left open are still rolled back, but only those reachable from the
        script's globals; one left open inside a function is not found and
        can crash Revit when it is finalized.

    Warning:
        The source is compiled with every bare ``except`` and ``except
        BaseException`` narrowed to ``except Exception``, so a script cannot
        swallow ``RunTimedOut`` there, and can no longer catch
        ``KeyboardInterrupt`` or ``SystemExit`` that way. A script that
        suppresses it some other way, such as through an alias, is stopped
        again at its next loop header, and on CPython 3.12+ at the end of
        any loop it is still in a second later (see :func:`_start_watchdog`).
    """
    phases = _PhaseClock(context)
    context.SetEngine(_implementation(), sys.version.split()[0], sys.version)
    source = context.Source
    linecache.cache[SOURCE_NAME] = (
        len(source),
        None,
        _source_lines(source),
        SOURCE_NAME,
    )
    captured = _CappedOutput(_MAX_OUTPUT_CHARS // 2, _MAX_OUTPUT_CHARS // 2 + 1)
    saved_stdout = sys.stdout
    saved_stderr = sys.stderr
    sys.stdout = captured
    sys.stderr = captured
    run_guard.begin_run()
    failed = False
    workspace = None
    workspace_guard = None
    workspace_folder = context.Workspace
    namespace = None
    left_open = 0
    unresolved = []
    reckless = bool(getattr(context, "Reckless", False))
    timeout_s = None if reckless else getattr(context, "TimeoutSeconds", None)
    state = {
        "timed_out": False,
        "interrupted": False,
        "script_ended": False,
        "finished": False,
        "check_lines": False,
    }
    script_finished = False
    tracked_transactions = {}
    try:
        workspace = _enter_workspace(context.Workspace)
        namespace = _build_namespace(context)
        guard_loops = bool(timeout_s)
        if guard_loops:
            (
                namespace["__agent_tick__"],
                namespace["__agent_loop__"],
            ) = _loop_guards(timeout_s, state, tracked_transactions)
            if workspace_folder:
                workspace_guard = _WorkspaceLoopGuard(
                    workspace_folder,
                    {
                        name: namespace[name]
                        for name in ("__agent_tick__", "__agent_loop__")
                    },
                    lambda: state.update(check_lines=True),
                )
                sys.meta_path.insert(0, workspace_guard)
        phases.lap("setup")
        if reckless:
            code = compile(source, SOURCE_NAME, "exec")
            rewrite_problem, track, unguarded_code = None, False, False
        else:
            namespace[_START_RECORDER] = _start_recorder(tracked_transactions)
            recorded_source, starts_recorded = _record_transaction_starts(source)
            code, rewrite_problem, loops_guarded = _compile_source(
                recorded_source, guard_loops
            )
            dynamic_code = _runs_dynamic_code(source)
            track = _needs_transaction_tracking(
                context.Workspace, starts_recorded, dynamic_code
            )
            unguarded_code = (
                not loops_guarded or dynamic_code or _hides_loops_in_fstrings(source)
            )
        phases.lap("compile")
        if rewrite_problem:
            print(
                "[pyRevit agent] Could not rewrite the script's headers ({}).".format(
                    rewrite_problem
                )
            )
        check_lines = (
            guard_loops and unguarded_code and _set_async_exc_function() is None
        )
        started = time.time()
        saved_recursion_limit = sys.getrecursionlimit()
        saved_trace = getattr(sys, "gettrace", lambda: None)()
        try:
            if timeout_s:
                _start_watchdog(timeout_s, state)
            if check_lines or track:
                sys.settrace(
                    _execution_tracer(
                        timeout_s,
                        state,
                        tracked_transactions,
                        check_lines,
                        track,
                        _limit_traced_recursion(),
                    )
                )
            script_exit = None
            try:
                exec(code, namespace)
            except SystemExit as ex:
                script_exit = ex
            finally:
                state["script_ended"] = True
                phases.lap("exec")

            script_finished = True
            if script_exit is not None:
                if not _is_successful_exit(script_exit):
                    failed = True
                    context.SetError(
                        "SystemExit", _system_exit_message(script_exit), ""
                    )
            _raise_if_past_deadline(timeout_s, started, state)
            serialized = None
            if not failed and "result" in namespace:
                try:
                    result = namespace["result"]
                    if PY2:
                        result = _utf8_bytes_as_text(result)
                    serialized = json.dumps(
                        result,
                        default=_to_jsonable,
                        ensure_ascii=False,
                    )
                except Exception as ex:
                    failed = True
                    context.SetError(
                        "ResultSerializationError",
                        _safe_text(ex),
                        _format_script_traceback(),
                    )
                phases.lap("result")

            state["finished"] = True
            _raise_if_past_deadline(timeout_s, started, state)
            if serialized is not None:
                context.SetResult(serialized)
        finally:
            _finish_and_stop_watchdog(state)
            sys.settrace(saved_trace)
            sys.setrecursionlimit(saved_recursion_limit)
    except BaseException as ex:
        failed = True
        if isinstance(ex, RunTimedOut) and state["timed_out"]:
            if script_finished and not state["interrupted"]:
                context.SetError("timeout", _late_timeout_message(timeout_s), "")
            else:
                context.SetError(
                    "timeout",
                    "The script ran longer than its {} second limit and was "
                    "stopped; its changes were rolled back. Pass a larger timeout_s "
                    "if the work needs more time.".format(_format_limit(timeout_s)),
                    "" if script_finished else _format_script_traceback(),
                )
        else:
            error_type, message = _describe_error(ex)
            context.SetError(error_type, message, _format_script_traceback())
    finally:
        undetached = run_guard.end_run()
        if undetached:
            print(
                "[pyRevit agent] Could not detach {} event handler(s) the script "
                "subscribed.".format(undetached)
            )
        if workspace_guard is not None:
            sys.meta_path[:] = [
                finder for finder in sys.meta_path if finder is not workspace_guard
            ]
        if namespace is not None:
            left_open, unresolved = _roll_back_open_transactions(
                namespace, tracked_transactions
            )
        _TRANSACTION_RANKS.clear()
        _UNTRACKED_TYPES.clear()
        _TRACKED_TYPES.clear()
        _ATTRIBUTE_HOLDERS.clear()
        linecache.cache.pop(SOURCE_NAME, None)
        phases.lap("rollback")
        sys.stdout = saved_stdout
        sys.stderr = saved_stderr
        _leave_workspace(context.Workspace, workspace)
        _report_output(context, captured)
        phases.lap("cleanup")

    if unresolved:
        _report_unresolved_rollbacks(context, unresolved)
        return
    if left_open and not failed:
        context.SetError(
            "transaction_left_open",
            "The script left {} transaction(s) open; they were rolled back. Commit or "
            "roll back every transaction it starts.".format(left_open),
            None,
        )
        return
    if failed or "result" not in namespace:
        return


def _format_limit(seconds):
    """Return seconds as text that does not depend on the OS culture.

    Note:
        ``format(x, "g")`` follows the current culture on IronPython 2.7, so a
        decimal-comma locale would print "1,5". ``repr`` of a float never does.
    """
    text = repr(float(seconds))
    return text[:-2] if text.endswith(".0") else text


def _late_timeout_message(timeout_s):
    return (
        "The script passed its {} second limit inside a call that could not be "
        "interrupted, such as a long Revit API call, and was stopped when it "
        "finished; its changes were rolled back. Pass a larger timeout_s if the "
        "work needs more time.".format(_format_limit(timeout_s))
    )


def _is_successful_exit(error):
    return error.code is None or error.code == 0


def _system_exit_message(error):
    if isinstance(error.code, int):
        return "The script exited with code {}".format(error.code)
    return "The script exited: {}".format(_safe_text(error.code))


_TRANSACTION_ORDER = (
    (DB.SubTransaction, 0),
    (DB.Transaction, 1),
    (DB.TransactionGroup, 2),
)


def _roll_back_open_transactions(namespace, tracked_transactions):
    """Roll back Revit transactions the script started and never ended.

    Revit keeps such a transaction open after the run, and the abandoned
    object is later finalized off the main thread, which crashes Revit. The
    runner records every transaction the script starts through
    ``__agent_start__`` (see :func:`_record_transaction_starts`), or, when
    that rewrite can't see every start, the transactions script frames hold
    while it executes; it then also inspects script globals, their immediate
    containers and the attributes of objects found there, such as
    ``pyrevit.revit.Transaction``. A reckless run records nothing while it
    executes, so only the globals are inspected.

    Only a ``RollBack()`` that returns ``TransactionStatus.RolledBack`` counts
    as rolled back. Revit returns ``Pending`` while failure handling for the
    transaction is unfinished; the runner never waits for it.

    Returns:
        tuple: how many transactions were rolled back, and a description of
        each one that was not, with the status Revit returned or the error
        ``RollBack()`` raised.
    """
    found = tracked_transactions
    for value in _reachable_values(namespace):
        _track_transaction(value, found)
    rolled_back = 0
    unresolved = []
    for _, transaction in sorted(found.values(), key=lambda item: item[0]):
        try:
            if not transaction.HasStarted() or transaction.HasEnded():
                continue
        except Exception:
            continue
        try:
            status = transaction.RollBack()
        except Exception as ex:
            unresolved.append(
                "{} raised {}".format(
                    _describe_transaction(transaction), _exception_text(ex)
                )
            )
            continue
        if status == DB.TransactionStatus.RolledBack:
            rolled_back += 1
        else:
            unresolved.append(
                "{} returned {}".format(_describe_transaction(transaction), status)
            )
    return rolled_back, unresolved


def _describe_transaction(transaction):
    kind = type(transaction).__name__
    try:
        name = transaction.GetName()
    except Exception:
        return kind
    return "{} '{}'".format(kind, _safe_text(name))


def _report_unresolved_rollbacks(context, unresolved):
    """Fail the run with the transactions Revit did not roll back.

    Replaces any earlier error, because an unfinished rollback leaves the
    model's state unknown, and keeps that error's type and message in the
    new message.
    """
    message = (
        "Revit did not roll back {} transaction(s) the script left open: {}. "
        "The host still rolls back the run; its 'decision' says whether that "
        "completed.".format(len(unresolved), "; ".join(unresolved))
    )
    earlier_type = getattr(context, "ErrorType", None)
    if earlier_type:
        message += " The script had already failed with {}: {}".format(
            earlier_type, getattr(context, "ErrorMessage", None)
        )
    context.SetError(
        "transaction_rollback_failed",
        message,
        getattr(context, "ErrorTraceback", None),
    )


def _track_frame_transactions(frame, transactions):
    try:
        code = frame.f_code
        if code.co_filename != SOURCE_NAME:
            return
        if code.co_name == "<module>":
            variables = frame.f_globals
        else:
            variables = frame.f_locals
    except Exception:
        return
    _track_values(variables, transactions)


def _track_values(variables, transactions):
    """Record the transactions among a frame's locals and their attributes.

    Note:
        This runs on every traced line. The attributes of all the locals are
        gathered and checked by type in one pass (see :func:`_track_typed`):
        visiting them one call at a time made a traced loop in a method whose
        ``self`` has 40 attributes about 30 times slower.
    """
    try:
        values = list(variables.values())
    except Exception:
        return
    attributes = []
    for value in values:
        if type(value) is _CELL_TYPE:
            try:
                value = value.cell_contents
            except ValueError:
                continue
        value_type = type(value)
        if value_type not in _UNTRACKED_TYPES:
            _track_transaction(value, transactions)
            continue
        holds = _ATTRIBUTE_HOLDERS.get(value_type)
        if holds is None:
            holds = _holds_attributes(value)
        if holds:
            held = getattr(value, "__dict__", None)
            if type(held) is dict:
                attributes.extend(held.values())
    if attributes:
        _track_typed(attributes, transactions)


def _track_globals(variables, transactions):
    """Record the transactions among the module's globals on a traced line.

    Globals hold the whole run namespace, so walking them value by value on
    every line of a module-level loop was the main cost of a traced run.
    Their types are compared with the types already classified in builtins
    instead, and only values of a transaction type are visited.
    """
    try:
        values = list(variables.values())
    except Exception:
        return
    _track_typed(values, transactions)


def _track_typed(values, transactions):
    """Record the transactions among ``values``, comparing their types in bulk.

    Types not seen yet are classified first, so the rest of the work is set
    operations done in builtins rather than one Python call per value.
    """
    kinds = set(map(type, values))
    for kind in kinds.difference(_UNTRACKED_TYPES, _TRACKED_TYPES):
        _transaction_rank(kind)
    if kinds.isdisjoint(_TRACKED_TYPES):
        return
    for value in compress(values, map(_TRACKED_TYPES.__contains__, map(type, values))):
        _record_transaction(value, transactions)


def _track_stack_transactions(frame, transactions):
    while frame is not None:
        _track_frame_transactions(frame, transactions)
        frame = frame.f_back


def _track_transaction(value, transactions):
    """Record ``value`` if it is a transaction, else the transactions it holds.

    A Python object's own attributes are checked one level deep, which finds
    the transaction inside ``pyrevit.revit.Transaction``, the rpw wrappers
    and the script's own classes. Modules and classes are skipped: walking
    their namespaces on every traced line would cost too much.
    """
    if type(value) is _CELL_TYPE:
        try:
            value = value.cell_contents
        except ValueError:
            return
    if _record_transaction(value, transactions) or not _holds_attributes(value):
        return
    attributes = getattr(value, "__dict__", None)
    if type(attributes) is dict:
        _track_typed(list(attributes.values()), transactions)


def _holds_attributes(value):
    """Whether ``value`` is an object whose attributes may hold a transaction.

    Cached per type like :func:`_transaction_rank`, and cleared with it, so a
    .NET object costs one dictionary lookup per traced line.
    """
    value_type = type(value)
    try:
        return _ATTRIBUTE_HOLDERS[value_type]
    except KeyError:
        pass
    except TypeError:
        return False
    try:
        holds = not issubclass(value_type, (type, _MODULE_TYPE)) and hasattr(
            value, "__dict__"
        )
    except Exception:
        holds = False
    _ATTRIBUTE_HOLDERS[value_type] = holds
    return holds


def _record_transaction(value, transactions):
    rank = _transaction_rank(type(value))
    if rank is None:
        return False
    transactions[id(value)] = (rank, value)
    return True


_TRANSACTION_RANKS = {}

_UNTRACKED_TYPES = set()
_TRACKED_TYPES = set()
"""Types :func:`_transaction_rank` found not to be, or to be, transactions.

Cleared with ``_TRANSACTION_RANKS`` for the same reason.
"""

_ATTRIBUTE_HOLDERS = {}

_CELL_TYPE = type((lambda value: lambda: value)(None).__closure__[0])
"""IronPython with full frames reports function locals as closure cells."""

_MODULE_TYPE = type(sys)


def _transaction_rank(value_type):
    """Rollback order of a transaction type, or None for any other type.

    Cached per type because the tracer asks for every local on every traced
    line, and ``isinstance`` against .NET types is slow on both engines.

    Invariant:
        :func:`run` clears the cache when the run ends. The engine is reused
        between runs, and a cached script class would keep that run's whole
        namespace alive through its methods' globals.
    """
    try:
        return _TRANSACTION_RANKS[value_type]
    except KeyError:
        pass
    except TypeError:
        return None
    rank = None
    for kind, kind_rank in _TRANSACTION_ORDER:
        try:
            if issubclass(value_type, kind):
                rank = kind_rank
                break
        except Exception:
            pass
    _TRANSACTION_RANKS[value_type] = rank
    if rank is None:
        _UNTRACKED_TYPES.add(value_type)
    else:
        _TRACKED_TYPES.add(value_type)
    return rank


def _reachable_values(namespace):
    """Yield script globals, and the items of global containers that hold a transaction.

    A container's items are only walked when one of their types is a
    transaction type, because a script often keeps every element of the
    model in one list and walking it item by item costs about 3
    microseconds per item on IronPython.
    """
    for value in list(namespace.values()):
        yield value
        if isinstance(value, dict):
            items = list(value.values())
        elif isinstance(value, (list, tuple)):
            items = value
        else:
            continue
        if any(_transaction_rank(kind) is not None for kind in set(map(type, items))):
            for item in items:
                yield item


def _limit_traced_recursion():
    if _implementation() != "ironpython":
        return None
    limit = min(sys.getrecursionlimit(), IRONPYTHON_TRACED_RECURSION_LIMIT)
    sys.setrecursionlimit(limit)
    return limit


def _implementation():
    return "ironpython" if IRONPY else "cpython"


def _build_namespace(context):
    uiapp = context.UIApp
    return {
        "__name__": "__main__",
        "uiapp": uiapp,
        "app": uiapp.Application,
        "uidoc": context.UIDocument,
        "doc": context.Document,
        "DB": DB,
        "UI": UI,
        "inputs": json.loads(context.InputsJson or "{}"),
        "export_dir": getattr(context, "ExportDir", None),
    }


def _enter_workspace(workspace):
    """Append the agent's workspace folder to sys.path with its modules unloaded.

    The folder goes last so a workspace module can't shadow a standard library
    or pyRevit module of the same name. An entry that is already on
    ``sys.path``, from an earlier run, a script or ``PYTHONPATH``, is moved to
    the end for the run and put back by :func:`_leave_workspace`, right after
    the entry that preceded it.

    Returns:
        A token for :func:`_leave_workspace`: ``(workspace, moved)``, where
        ``moved`` lists the ``(preceding_entry, entry)`` pairs taken out of
        ``sys.path`` in their original order, or None when no workspace is set.

    The script engine is reused between runs, so a module imported from the
    workspace would otherwise keep the code of the first run that imported
    it. Dropping those modules makes every run import the files as they are
    on disk now.
    """
    if not workspace:
        return None
    _unload_modules_under(workspace)
    root = _folder_prefix(workspace)
    original = list(sys.path)
    moved = [
        (original[index - 1] if index else None, entry)
        for index, entry in enumerate(original)
        if isinstance(entry, str) and entry and _folder_prefix(entry) == root
    ]
    sys.path[:] = [
        entry
        for entry in original
        if not (isinstance(entry, str) and entry and _folder_prefix(entry) == root)
    ]
    sys.path.append(workspace)
    return workspace, moved


def _is_under(module_file, root):
    """True when a module's file is inside ``root``.

    Loaded modules can have a ``__file__`` that isn't an absolute file path
    (built-in and dynamically created modules, assembly names, IronPython's
    relative stdlib paths); those are treated as outside the workspace, since
    ``op.abspath`` would resolve them against the current directory.
    """
    if not isinstance(module_file, str) or not op.isabs(module_file):
        return False
    try:
        root = op.normcase(op.abspath(root)).rstrip("/\\") + op.sep
        return (op.normcase(op.abspath(module_file)) + op.sep).startswith(root)
    except Exception:
        return False


def _folder_prefix(folder):
    return op.normcase(op.abspath(folder)).rstrip("/\\") + op.sep


_LIBRARY_PATHS = [entry for entry in sys.path if isinstance(entry, str) and entry]
_PYREVITLIB_PATH = op.dirname(op.dirname(op.dirname(op.abspath(__file__))))


def _library_prefixes(root):
    nested = [
        prefix
        for prefix in (_folder_prefix(entry) for entry in _LIBRARY_PATHS)
        if prefix != root and prefix.startswith(root)
    ]
    nested.append(_folder_prefix(_PYREVITLIB_PATH))
    return nested


def _unload_modules_under(folder):
    """Unload the modules imported from ``folder``.

    Invariant:
        Only Python source modules are unloaded, and one under a library
        folder (a ``sys.path`` entry from when this runner loaded) inside the
        workspace stays loaded. A workspace such as a drive root or the pyRevit
        clone never unloads the standard library, .NET namespace modules,
        pyrevitlib or this runner from the shared engine, while a folder the
        agent's own scripts put on ``sys.path`` is still reloaded. pyrevitlib
        stays loaded even when it is the workspace itself. A namespace package,
        which has no ``__file__``, is unloaded only when every folder of its
        ``__path__`` passes the same checks.
    """
    root = _folder_prefix(folder)
    nested = _library_prefixes(root)

    def in_workspace(path):
        return (
            _is_under(path, root)
            and not any(_is_under(path, prefix) for prefix in nested)
            and not _is_runtime_module(path)
        )

    def from_workspace(module):
        module_file = getattr(module, "__file__", None)
        if module_file is None:
            folders = _namespace_folders(module)
            return bool(folders) and all(in_workspace(path) for path in folders)
        return in_workspace(module_file) and module_file.lower().endswith(
            (".py", ".pyw", ".pyc")
        )

    unloaded = [
        name for name, module in list(sys.modules.items()) if from_workspace(module)
    ]
    for name in unloaded:
        sys.modules.pop(name, None)


def _namespace_folders(module):
    try:
        return list(getattr(module, "__path__", None) or [])
    except Exception:
        return []


def _is_runtime_module(module_file):
    prefixes = (
        getattr(sys, "prefix", None),
        getattr(sys, "base_prefix", None),
        getattr(sys, "exec_prefix", None),
        getattr(sys, "base_exec_prefix", None),
    )
    return any(_is_under(module_file, prefix) for prefix in prefixes if prefix)


def _leave_workspace(workspace, token):
    """Unload the workspace's modules and restore ``sys.path`` as it was before the run.

    ``token`` is what :func:`_enter_workspace` returned: the entry the run
    appended is removed and each entry it moved is put back right after the
    entry that preceded it, at the front when it was first, or at the end
    when that entry is gone.

    A module left loaded would shadow a module of the same name in a different
    workspace folder on a later run, since ``import`` returns the cached module
    without looking at ``sys.path``.
    """
    if workspace:
        _unload_modules_under(workspace)
    if token:
        appended, moved = token
        for index in range(len(sys.path) - 1, -1, -1):
            if sys.path[index] == appended:
                del sys.path[index]
                break
        for preceding, entry in moved:
            if preceding is None:
                sys.path.insert(0, entry)
            elif preceding in sys.path:
                sys.path.insert(sys.path.index(preceding) + 1, entry)
            else:
                sys.path.append(entry)


def _elementid_value(element_id):
    return int(_elementid_value_raw(element_id))


def _utf8_bytes_as_text(value, parents=()):
    r"""Return the result with IronPython 2 UTF-8 byte strings read as text.

    IronPython 2 has a single string type, so ``text.encode("utf-8")`` and
    ``open(path).read()`` give a ``str`` with one character per UTF-8 byte,
    which ``ensure_ascii=False`` would write out as mojibake (issue #4279).
    A string that is not valid UTF-8 is already text, like the non-ASCII
    names of issue #3812, and is kept as it is.

    Warning:
        Text whose characters all fall below U+0100 and also form valid
        UTF-8 is decoded too, since IronPython 2 cannot tell it from bytes.
        An uppercase Latin-1 letter followed by a non-breaking space is one
        such case: ``u"\u00d8\u00a0100"`` comes back as ``u"\u0620100"``.

    Note:
        Only strings inside dicts, lists, tuples, sets and generators are
        visited. .NET collections hold UTF-16 text and are left alone. Only
        string keys are decoded, an ``OrderedDict`` keeps its order, and two
        keys that decode to the same text raise ``ValueError``. A container
        that holds itself is returned unchanged, so ``json.dumps`` still
        reports the circular reference.
    """
    if isinstance(value, _TEXT_TYPES):
        try:
            return value.decode("utf-8")
        except UnicodeError:
            return value
    if isinstance(value, types.GeneratorType):
        value = list(value)
    if not isinstance(value, (dict, list, tuple, set, frozenset)):
        return value
    if id(value) in parents:
        return value
    parents = parents + (id(value),)
    if isinstance(value, dict):
        return _dict_with_utf8_bytes_as_text(value, parents)
    return [_utf8_bytes_as_text(item, parents) for item in value]


def _dict_with_utf8_bytes_as_text(value, parents):
    decoded = OrderedDict() if isinstance(value, OrderedDict) else {}
    for key, item in value.items():
        if isinstance(key, _TEXT_TYPES):
            key = _utf8_bytes_as_text(key, parents)
        if key in decoded:
            raise ValueError(
                "Two result keys are both {!r} once UTF-8 byte strings are "
                "read as text".format(key)
            )
        decoded[key] = _utf8_bytes_as_text(item, parents)
    return decoded


def _to_jsonable(value):
    if isinstance(value, (bytes, bytearray)):
        return bytes(value).decode("utf-8", "replace")
    if isinstance(value, _NET_INTEGER_TYPES):
        return int(value)
    if isinstance(value, _NET_FLOAT_TYPES):
        return float(value)
    if isinstance(value, DB.ElementId):
        return _elementid_value(value)
    if isinstance(value, DB.Element):
        return _describe_element(value)
    if isinstance(value, DB.XYZ):
        return [value.X, value.Y, value.Z]
    if isinstance(value, (set, frozenset)):
        return list(value)
    if hasattr(value, "Keys") and hasattr(value, "Values"):
        return dict((_safe_text(key), value[key]) for key in value.Keys)
    if hasattr(value, "__iter__"):
        return list(value)
    return _safe_text(value)


def _describe_element(element):
    category = element.Category
    try:
        name = element.Name
    except Exception:
        name = None
    return {
        "id": _elementid_value(element.Id),
        "category": category.Name if category else None,
        "name": name,
        "class": type(element).__name__,
    }


_GENERIC_ERROR_TYPES = ("Exception", "SystemError", "EnvironmentError", "OSError")
_MAX_INNER_EXCEPTIONS = 4


def _describe_error(ex):
    """Return (type, message) for a script error, surfacing the .NET exception.

    Revit API failures often reach Python as a generic "A managed exception
    was thrown..." whose real cause sits on the underlying .NET exception and
    its InnerException chain. The agent can only fix what it can read.
    """
    error_type = type(ex).__name__
    message = _exception_text(ex)
    clr_exception = _clr_exception(ex)
    if clr_exception is None:
        return error_type, message

    chain = []
    current = clr_exception
    while current is not None and len(chain) < _MAX_INNER_EXCEPTIONS:
        text = _safe_text(current.Message)
        type_name = current.GetType().FullName
        if text and text in message:
            chain.append(type_name)
        else:
            chain.append("%s: %s" % (type_name, text or current.GetType().Name))
        current = current.InnerException

    if error_type in _GENERIC_ERROR_TYPES:
        error_type = clr_exception.GetType().Name
    details = " <- ".join(chain)
    if details and details not in message:
        message = " ".join(part for part in (message, "[.NET: %s]" % details) if part)
    return error_type, message


def _clr_exception(ex):
    clr_exception = getattr(ex, "clsException", None)
    if clr_exception is not None:
        return clr_exception
    if hasattr(ex, "GetType") and hasattr(ex, "InnerException"):
        return ex
    try:
        import clr

        return clr.GetClrException(ex)
    except Exception:
        return None


def _format_script_traceback():
    """Format the exception being handled without this module's frames.

    The runner's frames (``run`` itself, the loop guards, the tracer) say
    nothing about the script, and a timeout raised inside one of them, such
    as one CPython injects as ``__agent_tick__`` is entered, would otherwise
    point at the runner instead of the script line that was running.
    """
    exc_type, exc_value, exc_tb = sys.exc_info()
    summary_type = getattr(traceback, "TracebackException", None)
    if summary_type is not None:
        summary = summary_type(exc_type, exc_value, exc_tb)
        _drop_runner_frames(summary, set())
        return "".join(summary.format())
    entries = [
        entry for entry in traceback.extract_tb(exc_tb) if entry[0] != _RUNNER_FILENAME
    ]
    lines = traceback.format_exception_only(exc_type, exc_value)
    if entries:
        lines = (
            ["Traceback (most recent call last):\n"]
            + traceback.format_list(entries)
            + lines
        )
    return "".join(lines)


def _drop_runner_frames(summary, seen):
    if summary is None or id(summary) in seen:
        return
    seen.add(id(summary))
    summary.stack = traceback.StackSummary.from_list(
        [frame for frame in summary.stack if frame.filename != _RUNNER_FILENAME]
    )
    _drop_runner_frames(summary.__cause__, seen)
    _drop_runner_frames(summary.__context__, seen)
    for nested in getattr(summary, "exceptions", None) or ():
        _drop_runner_frames(nested, seen)


_RUNNER_FILENAME = _format_script_traceback.__code__.co_filename


def _exception_text(ex):
    """Return the error text of ``ex`` without a .NET stack trace.

    Uses ``pyrevit.coreutils.get_exception_message``, which appends the
    InnerException chain. The import is lazy so this module stays loadable
    without ``pyrevit.coreutils`` (the runner is exercised host-free with only
    ``pyrevit.api`` and ``pyrevit.compat`` stubbed); any failure falls back to
    ``_safe_text``.
    """
    try:
        from pyrevit.coreutils import get_exception_message

        return get_exception_message(ex)
    except Exception:
        return _safe_text(ex)


def _safe_text(value):
    if isinstance(value, type("")):
        return value
    try:
        return str(value)
    except Exception:
        return repr(value)


_WARM_UP_SOURCE = (
    "class Probe(object):\n"
    "    def Start(self):\n"
    "        return 0\n"
    "values = []\n"
    "for index in range(3):\n"
    "    try:\n"
    "        values.append(index)\n"
    "    except:\n"
    "        pass\n"
    "Probe().Start()\n"
    "result = {\n"
    "    'values': values,\n"
    "    'unique': set(values),\n"
    "    'id': DB.ElementId.InvalidElementId,\n"
    "    'point': DB.XYZ(1.0, 2.0, 3.0),\n"
    "}\n"
)


class _NoApplication(object):
    ActiveUIDocument = None
    Application = None


class _WarmUpContext(object):
    """Run context for :func:`warm_up`: no Revit application, outcome kept here."""

    Source = _WARM_UP_SOURCE
    Workspace = None
    TimeoutSeconds = 60
    Reckless = False
    InputsJson = "{}"
    UIDocument = None
    Document = None

    def __init__(self):
        self.UIApp = _NoApplication()
        self.error = None

    def SetEngine(self, implementation, python_version, version_text):
        pass

    def SetResult(self, json_text):
        pass

    def SetOutput(self, text):
        pass

    def SetOutputGap(self, text_before_gap):
        pass

    def SetError(self, error_type, message, traceback_text):
        self.error = (error_type, message)


def warm_up():
    """Run a small script through :func:`run` so the first agent run finds the runner ready.

    The agent host calls this once per session load, after the first request
    an agent sends (see ``docs/agent-runtime-guard.md``). The script goes through
    source rewriting, compilation, loop guards, transaction recording, the
    watchdog, result serialization and the rollback scan, against a context
    with no Revit application: it reads no document, starts no transaction
    and leaves no run record.

    Raises:
        RuntimeError: the warm-up script reported an error. The host only
            logs it.
    """
    context = _WarmUpContext()
    run(context)
    if context.error is not None:
        raise RuntimeError("Agent warm-up failed: {}: {}".format(*context.error))
