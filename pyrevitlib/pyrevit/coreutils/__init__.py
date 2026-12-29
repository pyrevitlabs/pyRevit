"""Misc Helper functions for pyRevit.

Examples:
    ```python
    from pyrevit import coreutils
    coreutils.cleanup_string('some string')
    ```
"""

# pylint: disable=invalid-name
import os
import os.path as op
import re
import ast
import hashlib
import time
import datetime
import shutil
import random
import stat
import codecs
import math
from collections import defaultdict

# pylint: disable=E0401
from pyrevit import HOST_APP, PyRevitException
from pyrevit.compat import PY3, PY2
from pyrevit.compat import safe_strtype
from pyrevit.compat import winreg as wr
from pyrevit import framework

# RE: https://github.com/pyrevitlabs/pyRevit/issues/413
# import uuid
from System import Guid

# pylint: disable=W0703,C0302
DEFAULT_SEPARATOR = ";"

# extracted from
# https://www.fileformat.info/info/unicode/block/general_punctuation/images.htm
# fmt: off
UNICODE_NONPRINTABLE_CHARS = [
    u"\u2000",
    u"\u2001",
    u"\u2002",
    u"\u2003",
    u"\u2004",
    u"\u2005",
    u"\u2006",
    u"\u2007",
    u"\u2008",
    u"\u2009",
    u"\u200a",
    u"\u200b",
    u"\u200c",
    u"\u200d",
    u"\u200e",
    u"\u200f",
    u"\u2028",
    u"\u2029",
    u"\u202a",
    u"\u202b",
    u"\u202c",
    u"\u202d",
    u"\u202e",
    u"\u202f",
    u"\u205f",
    u"\u2060",
    u"\u2066",
    u"\u2067",
    u"\u2068",
    u"\u2069",
    u"\u206a",
    u"\u206b",
    u"\u206c\u206d",
    u"\u206e",
    u"\u206f",
]
# fmt: on


class Timer(object):
    """Timer class using python native time module.

    Examples:
        ```python
        timer = Timer()
        timer.get_time()
        ```
        12
    """

    def __init__(self):
        """Initialize and Start Timer."""
        self.start = time.time()

    def restart(self):
        """Restart Timer."""
        self.start = time.time()

    def get_time(self):
        """Get Elapsed Time."""
        return time.time() - self.start


class ScriptFileParser(object):
    """Parse python script to extract variables and docstrings.

    Primarily designed to assist pyRevit in determining script configurations
    but can work for any python script.

    Examples:
        ```python
        finder = ScriptFileParser('/path/to/coreutils/__init__.py')
        finder.docstring()
        ```
        "Misc Helper functions for pyRevit."
        ```python
        finder.extract_param('SomeValue', [])
        ```
        []
    """

    def __init__(self, file_address):
        """Initialize and read provided python script.

        Args:
            file_address (str): python script file path
        """
        self.ast_tree = None
        self.file_addr = file_address
        with codecs.open(file_address, "r", "utf-8") as source_file:
            contents = source_file.read()
            if contents:
                self.ast_tree = ast.parse(contents)

    def extract_node_value(self, node):
        """Manual extraction of values from node."""
        if isinstance(node, ast.Assign):
            node_value = node.value
        else:
            node_value = node

        if isinstance(node_value, ast.Num):
            return node_value.n
        elif PY2 and isinstance(node_value, ast.Name):
            return node_value.id
        elif PY3 and isinstance(node_value, ast.NameConstant):
            return node_value.value
        elif isinstance(node_value, ast.Str):
            return node_value.s
        elif isinstance(node_value, ast.List):
            return node_value.elts
        elif isinstance(node_value, ast.Dict):
            return {
                self.extract_node_value(k): self.extract_node_value(v)
                for k, v in zip(node_value.keys, node_value.values)
            }

    def get_docstring(self):
        """Get global docstring."""
        if self.ast_tree:
            doc_str = ast.get_docstring(self.ast_tree)
            if doc_str:
                return doc_str if PY3 else doc_str.decode("utf-8")

    def extract_param(self, param_name, default_value=None):
        """Find variable and extract its value.

        Args:
            param_name (str): variable name
            default_value (any):
                default value to be returned if variable does not exist

        Returns:
            (Any): value of the variable or None
        """
        if self.ast_tree:
            try:
                for node in ast.iter_child_nodes(self.ast_tree):
                    if isinstance(node, ast.Assign):
                        for target in node.targets:
                            if hasattr(target, "id") and target.id == param_name:
                                return ast.literal_eval(node.value)
            except Exception as err:
                raise PyRevitException(
                    "Error parsing parameter: {} in script file for : {} | {}".format(
                        param_name, self.file_addr, get_exception_message(err)
                    )
                )
        return default_value


class FileWatcher(object):
    """Simple file version watcher.

    This is a simple utility class to look for changes in a file based on
    its timestamp.

    Examples:
        ```
        watcher = FileWatcher('/path/to/file.ext')
        watcher.has_changed
        ```
        True
    """

    def __init__(self, filepath):
        """Initialize and read timestamp of provided file.

        Args:
            filepath (str): file path
        """
        self._cached_stamp = 0
        self._filepath = filepath
        self.update_tstamp()

    def update_tstamp(self):
        """Update the cached timestamp for later comparison."""
        self._cached_stamp = os.stat(self._filepath).st_mtime

    @property
    def has_changed(self):
        """Compare current file timestamp to the cached timestamp."""
        return os.stat(self._filepath).st_mtime != self._cached_stamp


class SafeDict(dict):
    """Dictionary that does not fail on any key.

    This is a dictionary subclass to help with string formatting with unknown
    key values.

    Examples:
        ```python
        string = '{target} {attr} is {color}.'
        safedict = SafeDict({'target': 'Apple',
                             'attr':   'Color'})
        string.format(safedict)  # will not fail with missing 'color' key
        ```
        'Apple Color is {color}.'
    """

    def __missing__(self, key):
        return "{" + key + "}"


_STACK_TRACE_LINE = re.compile(
    r"^   at (?:[^\s(]+\.[^\s(]+\(.*\)|[^\s(]+\(Closure\b.*\))", re.MULTILINE
)
_STACK_TRACE_END = re.compile(
    r"^[ \t]*--- End of (?:inner exception stack trace|stack trace"
    r"(?: from previous location(?: where exception was thrown)?)?) ---[ \t\r]*$",
    re.MULTILINE,
)
_INNER_DEPTH_LIMIT = 8
_INNER_MESSAGES_SHOWN = 3


def _is_dotnet_exception(ex):
    try:
        return hasattr(ex, "GetType") and hasattr(type(ex), "Message")
    except Exception:
        return True


def _dotnet_message(ex):
    try:
        message = safe_strtype(ex.Message or "")
    except Exception:
        message = ""
    if message:
        return message
    try:
        return ex.GetType().Name
    except Exception:
        return ""


def _strip_stack_trace(text):
    match = _STACK_TRACE_LINE.search(text)
    end = _STACK_TRACE_END.search(text)
    cuts = [found.start() for found in (match, end) if found]
    if not cuts:
        return text
    return text[: min(cuts)].rstrip()


def _exception_text(ex):
    for read in (str, safe_strtype, repr):
        try:
            return read(ex)
        except Exception:
            continue
    return type(ex).__name__


def _inner_messages(ex):
    messages = []
    seen = set([id(ex)])
    keep_alive = [ex]
    current = ex
    for _ in range(_INNER_DEPTH_LIMIT):
        try:
            current = current.InnerException
        except Exception:
            break
        if current is None or id(current) in seen:
            break
        seen.add(id(current))
        keep_alive.append(current)
        messages.append(_dotnet_message(current))
    return messages


def _with_inner_messages(message, dotnet_exception):
    shown = []
    text = message
    for inner_message in reversed(_inner_messages(dotnet_exception)):
        if len(shown) == _INNER_MESSAGES_SHOWN:
            break
        if inner_message and inner_message not in text:
            shown.append(inner_message)
            text = "%s | Inner: %s" % (text, inner_message)
    for inner_message in reversed(shown):
        message = "%s | Inner: %s" % (message, inner_message)
    return message


def _is_raised_by_python(ex, clr_exception):
    try:
        return (
            type(ex).__module__ not in ("builtins", "exceptions")
            or clr_exception.GetType().FullName.startswith("IronPython.")
            or clr_exception.InnerException is ex.__context__.clsException
        )
    except Exception:
        return False


def get_exception_message(ex):
    """Return an exception's message without its .NET stack trace.

    For .NET exceptions (CPython/pythonnet, or a .NET exception caught by
    IronPython) this returns ``Message`` only, since ``str()`` includes the
    stack trace under pythonnet. The ``InnerException`` chain is followed up to
    8 levels (cycles are cut) and the innermost three distinct messages are
    appended as `` | Inner: <message>``; a message already contained in the
    text so far is skipped (a substring heuristic, not an exact match).

    An empty or null message, outer or inner, is replaced by the exception
    type name, except that IronPython returns an empty string for a .NET
    exception caught with ``except Exception``. Reading the message never
    raises, whatever exception ``Message`` or a custom ``__str__`` throws. An
    unreadable ``Message`` falls back to the type name, then to the text of
    the exception as read for a Python exception.

    Python exceptions give ``str(ex)`` unchanged (custom ``__str__``, errno
    tuples, integer ``KeyError`` keys); when ``str()`` raises,
    ``safe_strtype``, ``repr()`` and the type name are tried in that order. On
    IronPython every Python exception also carries ``clsException``; it is used only to reach the .NET
    ``InnerException`` chain to append, and to supply the .NET message when
    ``str(ex)`` holds nothing but a .NET stack trace. A stack trace inside
    ``str(ex)`` is cut off. It is recognized by whole lines as .NET writes
    them: a frame indented by exactly three spaces (``   at Foo.Bar(...)``) or
    an ``--- End of ... stack trace ---`` marker, so other text that mentions
    a call or a marker is kept.

    Note:
        IronPython 3 also stores the exception that was being handled as
        ``InnerException`` of a Python exception raised by a script. As on the
        other engines, that text is left out, also when it comes from .NET.
        It can still show when the Python exception is caught as
        ``System.Exception``, when a .NET exception wraps it, or when it is a
        built-in with a plain .NET type, such as ``KeyError``, that was raised
        again or raised ``from`` another exception.
    """
    if _is_dotnet_exception(ex):
        message = _dotnet_message(ex)
        return _with_inner_messages(message, ex) or _exception_text(ex)
    text = _exception_text(ex)
    message = _strip_stack_trace(text)
    try:
        clr_exception = ex.clsException
    except Exception:
        clr_exception = None
    if clr_exception is None or not _is_dotnet_exception(clr_exception):
        return message
    if not message and text:
        message = _dotnet_message(clr_exception)
    if _is_raised_by_python(ex, clr_exception):
        return message
    return _with_inner_messages(message, clr_exception)


def get_all_subclasses(parent_classes):
    """Return all subclasses of a python class.

    Args:
        parent_classes (list): list of python classes

    Returns:
        (list): list of python subclasses
    """
    sub_classes = []
    # if super-class, get a list of sub-classes.
    # Otherwise use component_class to create objects.
    for parent_class in parent_classes:
        try:
            derived_classes = parent_class.__subclasses__()
            if not derived_classes:
                sub_classes.append(parent_class)
            else:
                sub_classes.extend(derived_classes)
        except AttributeError:
            sub_classes.append(parent_class)
    return sub_classes


def get_sub_folders(search_folder):
    """Get a list of all subfolders directly inside provided folder.

    Args:
        search_folder (str): folder path

    Returns:
        (list[str]): list of subfolder names
    """
    sub_folders = []
    for sub_folder in os.listdir(search_folder):
        if op.isdir(op.join(search_folder, sub_folder)):
            sub_folders.append(sub_folder)
    return sub_folders


def verify_directory(folder):
    """Check if the folder exists and if not create the folder.

    Args:
        folder (str): path of folder to verify

    Returns:
        (str): path of verified folder, equals to provided folder

    Raises:
        OSError: on folder creation error.
    """
    if not op.exists(folder):
        try:
            os.makedirs(folder)
        except OSError as err:
            raise err
    return folder


def join_strings(str_list, separator=DEFAULT_SEPARATOR):
    """Join strings using provided separator.

    Args:
        str_list (list): list of string values
        separator (str): single separator character,
            defaults to DEFAULT_SEPARATOR

    Returns:
        (str): joined string
    """
    if str_list:
        if any(not isinstance(x, str) for x in str_list):
            str_list = [str(x) for x in str_list]
        return separator.join(str_list)
    return ""


# character replacement list for cleaning up file names
SPECIAL_CHARS = {
    " ": "",
    "~": "",
    "!": "EXCLAM",
    "@": "AT",
    "#": "SHARP",
    "$": "DOLLAR",
    "%": "PERCENT",
    "^": "",
    "&": "AND",
    "*": "STAR",
    "+": "PLUS",
    ";": "",
    ":": "",
    ",": "",
    '"': "",
    "{": "",
    "}": "",
    "[": "",
    "]": "",
    r"\(": "",
    r"\)": "",
    "-": "MINUS",
    "=": "EQUALS",
    "<": "",
    ">": "",
    "?": "QMARK",
    ".": "DOT",
    "_": "UNDERS",
    "|": "VERT",
    r"\/": "",
    "\\": "",
}


def cleanup_string(input_str, skip=None):
    """Replace special characters in string with another string.

    This function was created to help cleanup pyRevit command unique names from
    any special characters so C# class names can be created based on those
    unique names.

    ``coreutils.SPECIAL_CHARS`` is the conversion table for this function.

    Args:
        input_str (str): input string to be cleaned
        skip (Container[str]): special characters to keep

    Examples:
        ```python
        src_str = 'TEST@Some*<value>'
        cleanup_string(src_str)
        ```
        "TESTATSomeSTARvalue"
    """
    # remove spaces and special characters from strings
    for char, repl in SPECIAL_CHARS.items():
        if skip and char in skip:
            continue
        input_str = input_str.replace(char, repl)

    return input_str


def get_revit_instance_count():
    """Return number of open host app instances.

    Returns:
        (int): number of open host app instances.
    """
    return len(list(framework.Process.GetProcessesByName(HOST_APP.proc_name)))


def run_process(proc, cwd="C:"):
    """Run shell process silently.

    Args:
        proc (str): process executive name
        cwd (str): current working directory

    Exmaple:
        ```python
        run_process('notepad.exe', 'c:/')
        ```
    """
    import subprocess

    return subprocess.Popen(
        proc, stdout=subprocess.PIPE, stderr=subprocess.PIPE, cwd=cwd, shell=True
    )


def inspect_calling_scope_local_var(variable_name):
    """Trace back the stack to find the variable in the caller local stack.

    PyRevitLoader defines __revit__ in builtins and __window__ in locals.
    Thus, modules have access to __revit__ but not to __window__.
    This function is used to find __window__ in the caller stack.

    Args:
        variable_name (str): variable name to look up in caller local scope
    """
    import inspect

    frame = inspect.stack()[1][0]
    while variable_name not in frame.f_locals:
        frame = frame.f_back
        if frame is None:
            return None
    return frame.f_locals[variable_name]


def inspect_calling_scope_global_var(variable_name):
    """Trace back the stack to find the variable in the caller global stack.

    Args:
        variable_name (str): variable name to look up in caller global scope
    """
    import inspect

    frame = inspect.stack()[1][0]
    while variable_name not in frame.f_globals:
        frame = frame.f_back
        if frame is None:
            return None
    return frame.f_locals[variable_name]


def make_canonical_name(*args):
    """Join arguments with dot creating a unique id.

    Args:
        *args (str): Variable length argument list

    Returns:
        (str): dot separated unique name

    Examples:
        ```python
        make_canonical_name('somename', 'someid', 'txt')
        ```
        "somename.someid.txt"
    """
    return ".".join(args)


def get_canonical_parts(canonical_string):
    """Splots argument using dot, returning all composing parts.

    Args:
        canonical_string (str): Source string e.g. "Config.SubConfig"

    Returns:
        (list[str]): list of composing parts

    Examples:
        ```python
        get_canonical_parts("Config.SubConfig")
        ```
        ['Config', 'SubConfig']
    """
    return canonical_string.split(".")


def get_file_name(file_path):
    """Return file basename of the given file.

    Args:
        file_path (str): file path
    """
    return op.splitext(op.basename(file_path))[0]


def get_str_hash(source_str):
    """Calculate hash value of given string.

    Current implementation uses :func:`hashlib.md5` hash function.

    Args:
        source_str (str): source str

    Returns:
        (str): hash value as string
    """
    return hashlib.md5(source_str.encode("utf-8", "ignore")).hexdigest()


def calculate_dir_hash(dir_path, dir_filter, file_filter):
    r"""Create a unique hash to represent state of directory.

    Args:
        dir_path (str): target directory
        dir_filter (str): exclude directories matching this regex
        file_filter (str): exclude files matching this regex

    Returns:
        (str): hash value as string

    Examples:
        ```python
        calculate_dir_hash(source_path, '\.extension', '\.json')
        ```
        "1a885a0cae99f53d6088b9f7cee3bf4d"
    """
    mtime_sum = 0
    for root, dirs, files in os.walk(dir_path):  # pylint: disable=W0612
        if re.search(dir_filter, op.basename(root), flags=re.IGNORECASE):
            mtime_sum += op.getmtime(root)
            for filename in files:
                if re.search(file_filter, filename, flags=re.IGNORECASE):
                    modtime = op.getmtime(op.join(root, filename))
                    mtime_sum += modtime
    return get_str_hash(safe_strtype(mtime_sum))


def prepare_html_str(input_string):
    """Reformat html string and prepare for pyRevit output window.

    pyRevit output window renders html content. But this means that < and >
    characters in outputs from python (e.g. <class at xxx>) will be treated
    as html tags. To avoid this, all <> characters that are defining
    html content need to be replaced with special phrases. pyRevit output
    later translates these phrases back in to < and >. That is how pyRevit
    distinquishes between <> printed from python and <> that define html.

    Args:
        input_string (str): input html string

    Examples:
        ```python
        prepare_html_str('<p>Some text</p>')
        ```
        "&clt;p&cgt;Some text&clt;/p&cgt;"
    """
    return input_string.replace("<", "&clt;").replace(">", "&cgt;")


def reverse_html(input_html):
    """Reformat codified pyRevit output html string back to normal html.

    pyRevit output window renders html content. But this means that < and >
    characters in outputs from python (e.g. <class at xxx>) will be treated
    as html tags. To avoid this, all <> characters that are defining
    html content need to be replaced with special phrases. pyRevit output
    later translates these phrases back in to < and >. That is how pyRevit
    distinquishes between <> printed from python and <> that define html.

    Args:
        input_html (str): input codified html string

    Examples:
        ```python
        prepare_html_str('&clt;p&cgt;Some text&clt;/p&cgt;')
        ```
        "<p>Some text</p>"
    """
    return input_html.replace("&clt;", "<").replace("&cgt;", ">")


def escape_for_html(input_string):
    return input_string.replace("<", "&lt;").replace(">", "&gt;")


_MARKDOWN_SPECIAL_CHARACTERS = "|*_`["


def escape_for_output(text):
    """Make model text render literally in output window tables and headings.

    The output window renders Markdown, and a table written with
    ``print_md`` splits cells on pipes, so pipes, emphasis and link
    characters are encoded as entities (``print_table`` encodes pipes in its
    cells itself). Ampersands are
    encoded so names such as "&copy;" are not read as entities, and line
    breaks become spaces so a name stays on one table row.

    Args:
        text (str): text taken from the model, such as an element or type name

    Returns:
        (str): text safe to embed in Markdown or table cells
    """
    escaped = escape_for_html(" ".join(text.splitlines()).replace("&", "&#38;"))
    for character in _MARKDOWN_SPECIAL_CHARACTERS:
        escaped = escaped.replace(character, "&#{};".format(ord(character)))
    return escaped


def read_url(url_to_open):
    """Get the url and return response.

    Args:
        url_to_open (str): url to check access for
    """
    client = framework.WebClient()
    return client.DownloadString(url_to_open)


def touch(fname, times=None):
    """Update the timestamp on the given file.

    Args:
        fname (str): target file path
        times (int): number of times to touch the file
    """
    with open(fname, "a"):
        os.utime(fname, times)


def read_source_file(source_file_path):
    """Read text file and return contents.

    Args:
        source_file_path (str): target file path

    Returns:
        (str): file contents

    Raises:
        PyRevitException: on read error
    """
    try:
        with open(source_file_path, "r") as code_file:
            return code_file.read()
    except Exception as read_err:
        raise PyRevitException(
            "Error reading source file: {} | {}".format(
                source_file_path, get_exception_message(read_err)
            )
        )


def open_folder_in_explorer(folder_path):
    """Open given folder in Windows Explorer.

    Args:
        folder_path (str): directory path
    """
    import subprocess

    subprocess.Popen(r'explorer /open,"{}"'.format(os.path.normpath(folder_path)))


def show_entry_in_explorer(entry_path):
    """Show given entry in Windows Explorer.

    Args:
        entry_path (str): directory or file path
    """
    import subprocess

    subprocess.Popen(r'explorer /select,"{}"'.format(os.path.normpath(entry_path)))


def fully_remove_dir(dir_path):
    """Remove directory recursively.

    Args:
        dir_path (str): directory path
    """

    def del_rw(action, name, exc):  # pylint: disable=W0613
        """Force delete entry."""
        os.chmod(name, stat.S_IWRITE)
        os.remove(name)

    shutil.rmtree(dir_path, onerror=del_rw)


def cleanup_filename(file_name, windows_safe=False):
    """Cleanup file name from special characters.

    Args:
        file_name (str): file name
        windows_safe (bool): apply Windows naming rules instead of keeping
            only word characters: remove slashes, ``:*?"<>|`` and control
            characters, then trim leading spaces and trailing spaces and
            dots. Leading dots are kept.

    Returns:
        (str): cleaned up file name

    Invariant:
        `pathtemplate` cleans every folder name with ``windows_safe=True``,
        so changing that branch changes Print Sheets output folders too.

    Examples:
        ```python
        cleanup_filename('Myfile-(3).txt')
        ```
        "Myfile(3).txt"

        ```python
        cleanup_filename('Perforations 1/8" (New)')
        ```
        "Perforations 18 (New).txt"
    """
    if windows_safe:
        cleaned = re.sub(r'[\\/:*?"<>|\x00-\x1f\x7f]', "", file_name)
        return cleaned.lstrip(" ").rstrip(" .")
    else:
        return re.sub(r'[^\w_.() -#]|["]', "", file_name)


def _inc_or_dec_string(str_id, shift, refit=False, logger=None):
    """Increment or decrement identifier.

    Args:
        str_id (str): identifier e.g. A310a
        shift (int): number of steps to change the identifier
        refit (bool): whether to refit the identifier
        logger (logging.Logger): logger

    Returns:
        (str): modified identifier

    Examples:
        ```python
        _inc_or_dec_string('A319z')
        ```
        'A320a'
    """
    # if no shift, return given string
    if shift == 0:
        return str_id

    # otherwise lets process the shift
    next_str = ""
    index = len(str_id) - 1
    carry = shift

    while index >= 0:
        # pick chars from right
        # A1.101a <--
        this_char = str_id[index]

        # determine character range (# of chars, starting index)
        if this_char.isdigit():
            char_range = ("0", "9")
        elif this_char.isalpha():
            # if this_char.isupper()
            char_range = ("A", "Z")
            if this_char.islower():
                char_range = ("a", "z")
        else:
            next_str += this_char
            index -= 1
            continue

        # get character range properties
        direction = int(carry / abs(carry)) if carry != 0 else 1
        start_char, end_char = char_range if direction > 0 else char_range[::-1]
        char_steps = abs(ord(end_char) - ord(start_char)) + 1
        # calculate offset

        # positive carry -> start_char=0    end_char=9
        # +----------++        ++          +  char_steps
        # +--------+                          dist
        #          +---------------+          carry (abs)
        # 01234567[8]9012345678901[2]3456789
        # ----------------------+==+          offset

        # negative carry -> start_char=9    end_char=0
        # +----------++        ++          +  char_steps
        # +-------+                           dist
        #         +---------------+           carry (abs)
        # 9876543[2]1098765432109[8]76543210
        # ----------------------+=+           offset

        dist = abs(ord(this_char) - ord(start_char))
        offset = (dist + abs(carry)) % char_steps
        next_char = chr(ord(start_char) + (offset * direction))
        next_str += next_char
        carry = int((dist + abs(carry)) / char_steps) * direction
        if logger:
            logger.debug(
                '"{}" index={} start_char="{}" end_char="{}" '
                'next_carry={} direction={} dist={} offset={} next_char="{}"'.format(
                    this_char,
                    index,
                    start_char,
                    end_char,
                    carry,
                    direction,
                    dist,
                    offset,
                    next_char,
                )
            )
        index -= 1
        # refit the final value
        # 009 --> 9
        # ZZA --> ZA
        if refit and index == -1:
            if carry > 0:
                str_id = start_char + str_id
                if start_char.isalpha():
                    carry -= 1
                index = 0
            elif direction == -1:
                if next_str.endswith(start_char):
                    next_str = next_str[:-1]
                else:
                    while next_str.endswith(end_char):
                        next_str = next_str[:-1]

    return next_str[::-1]


def increment_str(input_str, step=1, expand=False):
    """Incremenet identifier.

    Args:
        input_str (str): identifier e.g. A310a
        step (int): number of steps to change the identifier
        expand (bool): removes leading zeroes and duplicate letters

    Returns:
        (str): modified identifier

    Examples:
        ```python
        increment_str('A319z')
        ```
        'A320a'
    """
    return _inc_or_dec_string(input_str, abs(step), refit=expand)


def decrement_str(input_str, step=1, shrink=False):
    """Decrement identifier.

    Args:
        input_str (str): identifier e.g. A310a
        step (int): number of steps to change the identifier
        shrink (bool): removes leading zeroes or duplicate letters

    Returns:
        (str): modified identifier

    Examples:
        ```python
        decrement_str('A310a')
        ```
        'A309z'
    """
    return _inc_or_dec_string(input_str, -abs(step), refit=shrink)


def extend_counter(input_str, upper=True, use_zero=False):
    """Add a new level to identifier. e.g. A310 -> A310A.

    Args:
        input_str (str): identifier e.g. A310
        upper (bool): use UPPERCASE characters for extension
        use_zero (bool): start from 0 for numeric extension

    Returns:
        (str): extended identifier

    Examples:
        ```python
        extend_counter('A310')
        ```
        'A310A'
        ```python
        extend_counter('A310A', use_zero=True)
        ```
        'A310A0'
    """
    if input_str[-1].isdigit():
        return input_str + ("A" if upper else "a")
    else:
        return input_str + ("0" if use_zero else "1")


def filter_null_items(src_list):
    """Remove None items in the given list.

    Args:
        src_list (list[Any]): list of any items

    Returns:
        (list[Any]): cleaned list
    """
    return list(filter(bool, src_list))


def reverse_dict(input_dict):
    """Reverse the key, value pairs.

    Args:
        input_dict (dict): source ordered dict

    Returns:
        (defaultdict): reversed dictionary

    Examples:
        ```python
        reverse_dict({1: 2, 3: 4})
        ```
        defaultdict(<type 'list'>, {2: [1], 4: [3]})
    """
    output_dict = defaultdict(list)
    for key, value in input_dict.items():
        output_dict[value].append(key)
    return output_dict


def timestamp():
    """Return timestamp for current time.

    Returns:
        (str): timestamp in string format

    Examples:
        ```python
        timestamp()
        ```
        '01003075032506808'
    """
    return datetime.datetime.now().strftime("%m%j%H%M%S%f")


def current_time():
    """Return formatted current time.

    Current implementation uses %H:%M:%S to format time.

    Returns:
        (str): formatted current time.

    Examples:
        ```python
        current_time()
        ```
        '07:50:53'
    """
    return datetime.datetime.now().strftime("%H:%M:%S")


def current_date():
    """Return formatted current date.

    Current implementation uses %Y-%m-%d to format date.

    Returns:
        (str): formatted current date.

    Examples:
        ```python
        current_date()
        ```
        '2018-01-03'
    """
    return datetime.datetime.now().strftime("%Y-%m-%d")


def is_blank(input_string):
    """Check if input string is blank (multiple white spaces is blank).

    Args:
        input_string (str): input string

    Returns:
        (bool): True if string is blank

    Examples:
        ```python
        is_blank('   ')
        ```
        True
    """
    if input_string and input_string.strip():
        return False
    return True


def is_url_valid(url_string):
    """Check if given URL is in valid format.

    Args:
        url_string (str): URL string

    Returns:
        (bool): True if URL is in valid format

    Examples:
        ```python
        is_url_valid('https://www.google.com')
        ```
        True
    """
    regex = re.compile(
        r"^(?:http|ftp)s?://"  # http:// or https://
        r"(?:(?:[A-Z0-9](?:[A-Z0-9-]{0,61}[A-Z0-9])?\.)+"
        r"(?:[A-Z]{2,6}\.?|[A-Z0-9-]{2,}\.?)|"  # domain...
        r"localhost|"  # localhost...
        r"\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3})"  # ...or ip
        r"(?::\d+)?"  # optional port
        r"(?:/?|[/?]\S+)$",
        re.IGNORECASE,
    )

    return regex.match(url_string)


def reformat_string(orig_str, orig_format, new_format):
    """Reformat a string into a new format.

    Extracts information from a string based on a given pattern,
    and recreates a new string based on the given new pattern.

    Args:
        orig_str (str): Original string to be reformatted
        orig_format (str): Pattern of the original str (data to be extracted)
        new_format (str): New pattern (how to recompose the data)

    Returns:
        (str): Reformatted string

    Examples:
        ```python
        reformat_string('150 - FLOOR/CEILING - WD - 1 HR - FLOOR ASSEMBLY',
                            '{section} - {loc} - {mat} - {rating} - {name}',
                            '{section}:{mat}:{rating} - {name} ({loc})'))
        ```
        '150:WD:1 HR - FLOOR ASSEMBLY (FLOOR/CEILING)'
    """
    # find the tags
    tag_extractor = re.compile("{(.+?)}")
    tags = tag_extractor.findall(orig_format)

    # replace the tags with regex patterns
    # to create a regex pattern that finds values
    tag_replacer = re.compile("{.+?}")
    value_extractor_pattern = tag_replacer.sub("(.+)", orig_format)
    # find all values
    value_extractor = re.compile(value_extractor_pattern)
    match = value_extractor.match(orig_str)
    values = match.groups()

    # create a dictionary of tags and values
    reformat_dict = {}
    for key, value in zip(tags, values):
        reformat_dict[key] = value

    # use dictionary to reformat the string into new
    return new_format.format(**reformat_dict)


def get_mapped_drives_dict():
    """Return a dictionary of currently mapped network drives."""
    searcher = framework.ManagementObjectSearcher(
        "root\\CIMV2", "SELECT * FROM Win32_MappedLogicalDisk"
    )

    return {x["DeviceID"]: x["ProviderName"] for x in searcher.Get()}


def dletter_to_unc(dletter_path):
    """Convert drive letter path into UNC path of that drive.

    Args:
        dletter_path (str): drive letter path

    Returns:
        (str): UNC path

    Examples:
        ```python
        # assuming J: is mapped to //filestore/server/jdrive
        dletter_to_unc('J:/somefile.txt')
        ```
        '//filestore/server/jdrive/somefile.txt'
    """
    drives = get_mapped_drives_dict()
    dletter = dletter_path[:2]
    for mapped_drive, server_path in drives.items():
        if dletter.lower() == mapped_drive.lower():
            return dletter_path.replace(dletter, server_path)


def unc_to_dletter(unc_path):
    """Convert UNC path into drive letter path.

    Args:
        unc_path (str): UNC path

    Returns:
        (str): drive letter path

    Examples:
        ```python
        # assuming J: is mapped to //filestore/server/jdrive
        unc_to_dletter('//filestore/server/jdrive/somefile.txt')
        ```
        'J:/somefile.txt'
    """
    drives = get_mapped_drives_dict()
    for mapped_drive, server_path in drives.items():
        if server_path in unc_path:
            return unc_path.replace(server_path, mapped_drive)


def random_color():
    """Return a random color channel value (between 0 and 255)."""
    return random.randint(0, 255)


def random_alpha():
    """Return a random alpha value (between 0 and 1.00)."""
    return round(random.random(), 2)


def random_hex_color():
    """Return a random color in hex format.

    Examples:
        ```python
        random_hex_color()
        ```
        '#FF0000'
    """
    return "#%02X%02X%02X" % (random_color(), random_color(), random_color())


def random_rgb_color():
    """Return a random color in rgb format.

    Examples:
        ```python
        random_rgb_color()
        ```
        'rgb(255, 0, 0)'
    """
    return "rgb(%d, %d, %d)" % (random_color(), random_color(), random_color())


def random_rgba_color():
    """Return a random color in rgba format.

    Examples:
        ```python
        random_rgba_color()
        ```
        'rgba(255, 0, 0, 0.5)'
    """
    return "rgba(%d, %d, %d, %.2f)" % (
        random_color(),
        random_color(),
        random_color(),
        random_alpha(),
    )


def _color_distance_sq(c1, c2):
    """Return euclidean distance between two RGB colors."""
    return (c1[0] - c2[0]) ** 2 + (c1[1] - c2[1]) ** 2 + (c1[2] - c2[2]) ** 2


def distinct_rgb_colors(count, attempts=200):
    """Generate visually distinct RGB colors.

    Uses a greedy max-distance approach: each new color is chosen so its
    minimum distance to existing colors is maximized.

    Args:
        count (int): number of colors to generate
        attempts (int): random candidates evaluated per color

    Returns:
        list: list of (r, g, b) tuples
    """
    colors = []

    for _ in range(count):
        best_color = None
        best_distance = -1

        for _ in range(attempts):
            candidate = (
                random.randint(0, 255),
                random.randint(0, 255),
                random.randint(0, 255),
            )

            if not colors:
                best_color = candidate
                break

            min_dist = min(_color_distance_sq(candidate, c) for c in colors)

            if min_dist > best_distance:
                best_distance = min_dist
                best_color = candidate

        colors.append(best_color)

    return colors


def distinct_hex_colors(count):
    """Return visually distinct colors in hex format."""
    colors = distinct_rgb_colors(count)
    return ["#%02X%02X%02X" % c for c in colors]


def distinct_rgb_strings(count):
    """Return visually distinct colors in rgb(...) format."""
    colors = distinct_rgb_colors(count)
    return ["rgb(%d, %d, %d)" % c for c in colors]


def distinct_rgba_strings(count, alpha=None):
    """Return visually distinct colors in rgba(...) format. If alpha is None, it will get randomized."""
    colors = distinct_rgb_colors(count)

    result = []
    for r, g, b in colors:
        a = alpha if alpha is not None else random_alpha()
        result.append("rgba(%d, %d, %d, %.2f)" % (r, g, b, a))

    return result


def extract_range(formatted_str, max_range=500):
    """Extract range from formatted string.

    String must be formatted as below
    A103            No range
    A103-A106       A103 to A106
    A103:A106       A103 to A106
    A103,A105a      A103 and A105a
    A103;A105a      A103 and A105a

    Args:
        formatted_str (str): string specifying range
        max_range (int): maximum number of items to create.

    Returns:
        (list[str]): names in the specified range

    Examples:
        ```python
        exract_range('A103:A106')
        ```
        ['A103', 'A104', 'A105', 'A106']
        ```python
        exract_range('S203-S206')
        ```
        ['S203', 'S204', 'S205', 'S206']
        ```python
        exract_range('M00A,M00B')
        ```
        ['M00A', 'M00B']
    """
    for rchar, rchartype in {
        "::": "range",
        "--": "range",
        ",": "list",
        ";": "list",
    }.items():
        if rchar in formatted_str:
            if rchartype == "range" and formatted_str.count(rchar) == 1:
                items = []
                start, end = formatted_str.split(rchar)
                assert len(start) == len(end), (
                    "Range start and end must have same length"
                )
                items.append(start)
                item = increment_str(start, 1)
                safe_counter = 0
                while item != end:
                    items.append(item)
                    item = increment_str(item, 1)
                    safe_counter += 1
                    assert safe_counter < max_range, "Max range reached."
                items.append(end)
                return items
            elif rchartype == "list":
                return [x.strip() for x in formatted_str.split(rchar)]
    return [formatted_str]


def check_encoding_bom(filename, bom_bytes=codecs.BOM_UTF8):
    """Check if given file contains the given BOM bytes at the start.

    Args:
        filename (str): file path
        bom_bytes (bytes, optional): BOM bytes to check
    """
    with open(filename, "rb") as rtfile:
        return rtfile.read()[: len(bom_bytes)] == bom_bytes


def has_nonprintable(input_str):
    """Check input string for non-printable characters.

    Args:
        input_str (str): input string

    Returns:
        (bool): True if contains non-printable characters
    """
    return any([x in input_str for x in UNICODE_NONPRINTABLE_CHARS])


def get_enum_values(enum_type):
    """Returns enum values."""
    return framework.Enum.GetValues(enum_type)


def get_enum_value(enum_type, value_string):
    """Return enum value matching given value string (case insensitive)."""
    for ftype in get_enum_values(enum_type):
        if str(ftype).lower() == value_string.lower():
            return ftype


def get_enum_none(enum_type):
    """Returns the None value in given Enum."""
    for val in get_enum_values(enum_type):
        if str(val) == "None":
            return val


def extract_guid(source_str):
    """Extract GUID number from a string."""
    guid_match = re.match(
        ".*([0-9A-Fa-f]{8}"
        "[-][0-9A-Fa-f]{4}"
        "[-][0-9A-Fa-f]{4}"
        "[-][0-9A-Fa-f]{4}"
        "[-][0-9A-Fa-f]{12}).*",
        source_str,
    )
    if guid_match:
        return guid_match.groups()[0]


def format_hex_rgb(rgb_value):
    """Formats rgb value as #RGB value string."""
    if isinstance(rgb_value, str):
        if not rgb_value.startswith("#"):
            return "#%s" % rgb_value
        else:
            return rgb_value
    elif isinstance(rgb_value, int):
        return "#%x" % rgb_value


def new_uuid():
    """Create a new UUID (using dotnet Guid.NewGuid)."""
    # RE: https://github.com/pyrevitlabs/pyRevit/issues/413
    # return uuid.uuid1()
    return str(Guid.NewGuid())


def is_box_visible_on_screens(left, top, width, height):
    """Check if given box is visible on any screen."""
    bounds = framework.Drawing.Rectangle(
        framework.Convert.ToInt32(0 if math.isnan(left) else left),
        framework.Convert.ToInt32(0 if math.isnan(top) else top),
        framework.Convert.ToInt32(0 if math.isnan(width) else width),
        framework.Convert.ToInt32(0 if math.isnan(height) else height),
    )
    for scr in framework.Forms.Screen.AllScreens:
        if bounds.IntersectsWith(scr.Bounds):
            return True
    return False


def fuzzy_search_ratio(target_string, sfilter, regex=False):
    """Match target string against the filter and return a match ratio.

    Args:
        target_string (str): target string
        sfilter (str): search term
        regex (bool): treat the sfilter as regular expression pattern

    Returns:
        (int): integer between 0 to 100, with 100 being the exact match
    """
    tstring = target_string

    # process regex here. It's a yes no situation (100 or 0)
    if regex:
        try:
            if re.search(sfilter, tstring):
                return 100
        except Exception:
            pass
        return 0

    # 100 for identical matches
    if sfilter == tstring:
        return 100

    # 98 to 99 reserved (2 scores)

    # 97 for identical non-case-sensitive matches
    lower_tstring = tstring.lower()
    lower_sfilter_str = sfilter.lower()
    if lower_sfilter_str == lower_tstring:
        return 97

    # 95  to 96 reserved (2 scores)

    # 93 to 94 for inclusion matches
    if sfilter in tstring:
        return 94
    if lower_sfilter_str in lower_tstring:
        return 93

    # 91  to 92 reserved (2 scores)

    # 80 to 90 for parts matches
    tstring_parts = tstring.split()
    sfilter_parts = sfilter.split()
    if all(x in tstring_parts for x in sfilter_parts):
        return 90

    # 88 to 89 reserved (2 scores)

    lower_tstring_parts = [x.lower() for x in tstring_parts]
    lower_sfilter_parts = [x.lower() for x in sfilter_parts]
    # exclude override
    if any(x[0] == "!" for x in sfilter_parts):
        exclude_list = [x for x in lower_sfilter_parts if x[0] == "!"]
        lower_sfilter_parts = [x for x in lower_sfilter_parts if x[0] != "!"]
        for e in exclude_list:
            # doesn't contain
            if len(e) > 1:
                exclude_string = e[1:]
                if any([exclude_string in part for part in lower_tstring_parts]):
                    return 0
    if all(x in lower_tstring_parts for x in lower_sfilter_parts):
        return 87

    # 85 to 86 reserved (2 scores)

    if all(x in tstring for x in sfilter_parts):
        return 84

    # 82 to 83 reserved (2 scores)

    if all(x in lower_tstring for x in lower_sfilter_parts):
        return 81

    # 80 reserved

    return 0


def get_exe_version(exepath):
    """Extract Product Version value from EXE file."""
    version_info = framework.Diagnostics.FileVersionInfo.GetVersionInfo(exepath)
    return version_info.ProductVersion


def get_reg_key(key, subkey):
    """Get value of the given Windows registry key and subkey.

    Args:
        key (PyHKEY): parent registry key
        subkey (str): subkey path

    Returns:
        (PyHKEY): registry key if found, None if not found

    Examples:
        ```python
        get_reg_key(wr.HKEY_CURRENT_USER, 'Control Panel/International')
        ```
        <PyHKEY at 0x...>
    """
    try:
        return wr.OpenKey(key, subkey, 0, wr.KEY_READ)
    except Exception:
        return None


def kill_tasks(task_name):
    """Kill running tasks matching task_name.

    Args:
        task_name (str): task name

    Examples:
        ```python
        kill_tasks('Revit.exe')
        ```
    """
    os.system("taskkill /f /im %s" % task_name)


def int2hex_long(number):
    """Integer to hexadecimal string."""
    # python 2 fix of addin 'L' to long integers
    return hex(number).replace("L", "")


def hex2int_long(hex_string):
    """Hexadecimal string to Integer."""
    # python 2 fix of addin 'L' to long integers
    hex_string.replace("L", "")
    return int(hex_string, 16)


def split_words(input_string):
    """Splits given string by uppercase characters.

    Args:
        input_string (str): input string

    Returns:
        (list[str]): split string

    Examples:
        ```python
        split_words("UIApplication_ApplicationClosing")
        ```
        ['UIApplication', 'Application', 'Closing']
    """
    parts = []
    part = ""
    for c in input_string:
        if c.isalpha():
            if c.isupper() and part and part[-1].islower():
                if part:
                    parts.append(part.strip())
                part = c
            else:
                part += c
    parts.append(part)
    return parts


def get_paper_sizes(printer_name=None):
    """Get paper sizes defined on this system.

    Returns:
        (list[]): list of papersize instances
    """
    print_settings = framework.Drawing.Printing.PrinterSettings()
    if printer_name:
        print_settings.PrinterName = printer_name
    return list(print_settings.PaperSizes)


def get_integer_length(number):
    """Return digit length of given number."""
    return 1 if number == 0 else (math.floor(math.log10(number)) + 1)


def get_my_ip():
    """Return the local IPv4 address of this machine.

    Note:
        The lookup passes an empty name instead of the computer name: a name
        made only of digits is read as an address literal, which fails on
        IronPython and returns a wrong address from .NET.

    Returns:
        (str): First local IPv4 address, or "127.0.0.1" if none resolves.
    """
    from System.Net import Dns
    from System.Net.Sockets import AddressFamily, SocketException

    try:
        for address in Dns.GetHostAddresses(""):
            if address.AddressFamily == AddressFamily.InterNetwork:
                return str(address)
    except SocketException:
        pass
    return "127.0.0.1"


def unique_name(base_name, existing_names):
    """Return a name that does not collide with any existing name.

    Appends " (2)", " (3)", ... until unique.

    Args:
        base_name: preferred name
        existing_names: pre-fetched set of existing  names

    Returns:
        str: a unique view name
    """
    name = base_name
    counter = 2
    while name in existing_names:
        name = "{0} ({1})".format(base_name, counter)
        counter += 1
    return name
