"""Drive the pyRevit agent host from inside Revit for the Agent Tests buttons.

Requests go through ``AgentHost.HandleRequest``: the same JSON-RPC requests the
pipe carries, executed synchronously on the Revit main thread, so a command can
exercise the runtime end to end without an external client.

Tests run against scratch documents this module creates in the temp folder and
closes again, never against the user's model. Every suite runs with sessions
started by the user and a session started on the scratch project, the way a user
would start one in Revit.
"""

import ctypes
import json
import os
import os.path as op
import platform
import shutil
import sys
import tempfile
import threading
import time
from contextlib import contextmanager
from unittest import TestCase as _TestCase

import clr

for _assembly in (
    "System",
    "System.Core",
    "System.Diagnostics.Process",
    "System.IO.Pipes",
):
    try:
        clr.AddReference(_assembly)
    except Exception:
        pass

import System
import System.IO
import System.Reflection as Reflection
from System.Diagnostics import Process, ProcessStartInfo
from System.Reflection import BindingFlags

from pyrevit import DB, HOME_DIR, HOST_APP
from pyrevit.coreutils import assmutils, get_exception_message
from pyrevit.labs import Common, PyRevit
from pyRevitLabs.Configurations.Ini import AgentAdminPolicy
from pyrevit.runtime import RUNTIME_ASSM
from pyrevit.unittests.runner import run_module_tests

COMMENTS = "DB.BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS"
INPUT_ELEMENT_ID = (
    "__import__('pyrevit.compat', fromlist=['compat'])"
    ".get_elementid_from_value_func()(inputs['id'])"
)
"""Agent-script expression for the ElementId of ``inputs['id']``.

``DB.ElementId(int)`` is ambiguous on IronPython 2.7 with Revit 2024+.
"""
CPYTHON_HOST = platform.python_implementation() == "CPython"
ENGINES = ("ironpython",) if CPYTHON_HOST else ("ironpython", "cpython")

CLI = op.join(HOME_DIR, "bin", "pyrevit.exe")
CLI_TIMEOUT_MS = 60000
PROGRESS_LOG = op.join(tempfile.gettempdir(), "pyrevit-agent-tests.log")

_HOST_TYPE = assmutils.find_type_by_name(
    RUNTIME_ASSM, "PyRevitLabs.PyRevit.Runtime.Agent.AgentHost"
)
_SESSIONS_TYPE = assmutils.find_type_by_name(
    RUNTIME_ASSM, "PyRevitLabs.PyRevit.Runtime.Agent.AgentSessions"
)
_PANEL_TYPE = assmutils.find_type_by_name(
    RUNTIME_ASSM, "PyRevitLabs.PyRevit.Runtime.Agent.AgentPanel"
)
_DOCUMENTS_TYPE = assmutils.find_type_by_name(
    RUNTIME_ASSM, "PyRevitLabs.PyRevit.Runtime.Agent.AgentDocuments"
)
_RECORDER_TYPE = assmutils.find_type_by_name(
    RUNTIME_ASSM, "PyRevitLabs.PyRevit.Runtime.Agent.AgentRecorder"
)
_HIDDEN_STATIC = BindingFlags.NonPublic | BindingFlags.Static
_HIDDEN_INSTANCE = BindingFlags.NonPublic | BindingFlags.Instance
_ADMIN_POLICY_TYPE = clr.GetClrType(AgentAdminPolicy)
_machine_config_stack = []
_session = None


class AgentRequestError(Exception):
    """A JSON-RPC error returned by the agent host; ``code`` is its ``data.type``."""

    def __init__(self, code, message):
        Exception.__init__(self, "{}: {}".format(code, message))
        self.code = code
        self.message = message


def request(method, **params):
    """Send one request to the agent host and return its ``result``.

    Raises:
        AgentRequestError: when the host answers with a JSON-RPC error.
    """
    payload = json.dumps(
        {"jsonrpc": "2.0", "id": 1, "method": method, "params": params}
    )
    saved = _save_interpreter_state()
    try:
        handle = _HOST_TYPE.GetMethod("HandleRequest")
        args = System.Array[System.Object]([HOST_APP.uiapp, payload])
        response = json.loads(str(handle.Invoke(None, args)))
    finally:
        _restore_interpreter_state(saved)
    if "error" in response:
        error = response["error"]
        raise AgentRequestError(
            (error.get("data") or {}).get("type", "unknown"), error.get("message")
        )
    return response["result"]


def run(script, mode="query", engine=None, inputs=None, timeout=None, **extra):
    """Run an agent script and return the run response."""
    params = dict(extra, script=script, mode=mode)
    if engine:
        params["engine"] = engine
    if inputs is not None:
        params["inputs"] = inputs
    if timeout is not None:
        params["timeout_s"] = timeout
    return request("run", **params)


def host_running():
    """Whether the agent host started its pipe in this Revit session."""
    return bool(_HOST_TYPE.GetProperty("IsRunning").GetValue(None))


def _sessions(name, *args):
    """Call a static method of ``AgentSessions``, the in-process session controls.

    Note:
        The members that give agents access are not public, so they are found
        among the non-public ones too.

    Raises:
        AgentRequestError: when the host refuses with an ``AgentException``.
    """
    method = _SESSIONS_TYPE.GetMethod(name) or _SESSIONS_TYPE.GetMethod(
        name, _HIDDEN_STATIC
    )
    try:
        return method.Invoke(None, System.Array[System.Object](list(args)))
    except System.Exception as error:
        refusal = getattr(error, "InnerException", None) or error
        code = getattr(refusal, "Code", None)
        if code is None:
            raise
        raise AgentRequestError(str(code), str(refusal.Message))


def _user_grant():
    """The agent panel's grant to give agents access, read from its private state.

    Note:
        Only the panel holds the grant, so only the user's click starts or resumes
        a session or adds a document to it. The tests take it to stand in for that
        click.

    Raises:
        AssertionError: when the agent panel isn't registered in this Revit session.
    """
    provider = _PANEL_TYPE.GetField("provider", _HIDDEN_STATIC).GetValue(None)
    if provider is None:
        raise AssertionError(
            "The agent panel isn't registered in this Revit session, so the tests "
            "can't start a session. Restart Revit and run them again."
        )
    return provider.GetType().GetField("userGrant", _HIDDEN_INSTANCE).GetValue(provider)


def _active_key():
    """The key of the active document, which the panel names its documents by."""
    keys = _DOCUMENTS_TYPE.GetField("Keys").GetValue(None)
    document = HOST_APP.uiapp.ActiveUIDocument.Document
    key_of = keys.GetType().GetMethod("KeyOf")
    return str(key_of.Invoke(keys, System.Array[System.Object]([document])))


def start_session():
    """Start an agent session on the active document, as the user does in the panel."""
    keys = System.Array[System.String]([_active_key()])
    return str(_sessions("Start", _user_grant(), HOST_APP.uiapp, keys))


def end_session():
    """End the agent session, if there is one."""
    _sessions("End")


def add_document():
    """Add the active document to the agent session, as the user does in the panel."""
    _sessions("Add", _user_grant(), _active_key())


def remove_document(key):
    """Take the document with ``key`` out of the agent session, as the user does in the panel."""
    _sessions("Remove", key)


def resume_session():
    """Resume a paused agent session, as the user does in the panel."""
    _sessions("Resume", _user_grant())


def session_start():
    """How agent sessions start: ``"user"`` or ``"auto"``."""
    automatic = _SESSIONS_TYPE.GetProperty("StartsAutomatically").GetValue(None)
    return "auto" if automatic else "user"


def set_session_start(mode, answer=None):
    """Apply ``[agent] session_start`` as a pyRevit load does: ``"user"`` or ``"auto"``.

    Args:
        mode (str): ``"user"`` (sessions start in the panel) or ``"auto"``.
        answer (int): the button pressed on the prompt that asks the user to
            confirm ``"auto"``: ``YES`` (the default) or ``NO``.

    Returns:
        list: the buttons pressed on the prompt; empty when the host didn't ask.

    Note:
        The host asks only when ``"auto"`` is looser than the mode in force, and
        asks again about a declined ``"auto"`` only after ``"user"`` was applied.
    """
    if mode != "auto":
        _sessions("Configure", HOST_APP.uiapp, mode)
        return []
    with answer_prompts(SESSIONS_PROMPT, YES if answer is None else answer) as pressed:
        _sessions("Configure", HOST_APP.uiapp, mode)
    return pressed


def set_recording_start(mode, answer=None):
    """Apply ``[agent] recording_start`` as a pyRevit load does: ``"user"`` or ``"auto"``.

    Args:
        mode (str): ``"user"`` (recordings start in the panel) or ``"auto"``.
        answer (int): the button pressed on the prompt that asks the user to
            confirm ``"auto"``: ``YES`` (the default) or ``NO``.

    Returns:
        list: the buttons pressed on the prompt; empty when the host didn't ask.
    """
    configure = _RECORDER_TYPE.GetMethod("Configure", _HIDDEN_STATIC)
    arguments = System.Array[System.Object]([mode])
    if mode != "auto":
        configure.Invoke(None, arguments)
        return []
    with answer_prompts(
        RECORDINGS_PROMPT, YES if answer is None else answer
    ) as pressed:
        configure.Invoke(None, arguments)
    return pressed


def session_titles():
    """Titles of the agent session's documents; empty when there is no session."""
    return [document["title"] for document in session_status()["documents"] or []]


def session_status():
    """The host's description of the agent session."""
    return request("session_status")


def restore_session():
    """Leave sessions started by the user and one active on the scratch project.

    Tests that change the session call this afterwards, so the next test starts
    from the state ``run_suites`` set up.
    """
    set_session_start("user")
    scratch = session()
    if session_titles() not in ([], [scratch.project.Title]):
        end_session()
    scratch.activate(scratch.project_path)
    state = session_status()["state"]
    if state == "paused":
        resume_session()
    elif state == "inactive":
        start_session()


def key_of(path):
    """Return the key get_context gives the open document saved at ``path``.

    Note:
        get_context gives a path only for documents in the session, so a document outside
        it is found by its title, the file name without its extension.
    """
    wanted = op.normcase(op.normpath(path))
    documents = request("get_context")["open_documents"]
    for document in documents:
        if (
            document.get("path")
            and op.normcase(op.normpath(document["path"])) == wanted
        ):
            return document["key"]
    title = op.splitext(op.basename(path))[0]
    titled = [document for document in documents if document["title"] == title]
    if len(titled) == 1:
        return titled[0]["key"]
    raise AssertionError("{} is not open".format(path))


def pipe_name():
    """The name of the host's named pipe."""
    return str(_HOST_TYPE.GetProperty("PipeName").GetValue(None))


def agent_dir():
    """The folder holding host registrations, run records and captures.

    Note:
        Resolved like the host does, so a per-launch session that pins the agent
        folder (``pyrevit launch --isolated``) is followed.
    """
    return str(Common.PyRevitLabsConsts.AgentPath)


def cli_start_info(*arguments):
    """Start info that runs the attached clone's ``pyrevit`` CLI without a window.

    Important:
        The file name and arguments are set as properties, never passed to
        ``ProcessStartInfo(fileName, arguments)``. On .NET 8 that constructor
        also takes an ``IEnumerable[str]``, which the CPython engine picks for a
        Python ``str`` and fills with one argument per character.
    """
    info = ProcessStartInfo()
    info.FileName = CLI
    info.Arguments = " ".join(arguments)
    info.UseShellExecute = False
    info.CreateNoWindow = True
    return info


def run_cli(*arguments):
    """Run the attached clone's ``pyrevit`` CLI and return its output text."""
    info = cli_start_info(*arguments)
    info.RedirectStandardOutput = True
    process = Process.Start(info)
    reading = process.StandardOutput.ReadToEndAsync()
    if not reading.Wait(CLI_TIMEOUT_MS):
        process.Kill()
        raise AssertionError(
            "pyrevit {} did not finish within {} ms".format(
                " ".join(arguments), CLI_TIMEOUT_MS
            )
        )
    process.WaitForExit(CLI_TIMEOUT_MS)
    return str(reading.Result)


def log_progress(text):
    """Append a line to the progress log, which survives a hung or killed Revit."""
    with open(PROGRESS_LOG, "a") as handle:
        handle.write(text + "\n")


class TestCase(_TestCase):
    """Base class of the agent tests: records each test before it starts.

    If Revit hangs, the last line of the progress log names the test that was
    running.
    """

    def run(self, result=None):
        """Log the test id, then run the test."""
        log_progress(self.id())
        return _TestCase.run(self, result)


def comment(element_id):
    """The Comments value of an element in the active document, read through a query run."""
    return run(
        "result = doc.GetElement({element}).get_Parameter({}).AsString()".format(
            COMMENTS, element=INPUT_ELEMENT_ID
        ),
        inputs={"id": element_id},
    ).get("result")


def set_comment_script():
    """Agent script that sets the Comments of ``inputs['id']`` to ``inputs['text']``."""
    return (
        "t = DB.Transaction(doc, 'agent test comment')\n"
        "t.Start()\n"
        "doc.GetElement({element}).get_Parameter({})"
        ".Set(inputs['text'])\n"
        "t.Commit()\n".format(COMMENTS, element=INPUT_ELEMENT_ID)
    )


def session():
    """The scratch documents of the current button run."""
    if _session is None:
        raise RuntimeError("Run the tests through agent_harness.run_suites.")
    return _session


YES = 6
NO = 7
POLICY_PROMPT = "pyRevit Agent policy"
SESSIONS_PROMPT = "pyRevit Agent sessions"
RECORDINGS_PROMPT = "pyRevit Agent recordings"


@contextmanager
def answer_prompts(title, button):
    """Press ``button`` on every native message box titled ``title`` during the block.

    The host's approval, policy and session-start prompts are native Windows
    message boxes, which Revit's dialog event can't answer, so a helper thread
    presses them.
    Only boxes owned by this Revit process are pressed, never another Revit's.
    Yields the list of presses.
    """
    user32 = ctypes.windll.user32
    user32.FindWindowExW.restype = ctypes.c_void_p
    revit_pid = os.getpid()
    pressed = []
    stop = threading.Event()

    def own_prompt():
        window = None
        while True:
            window = user32.FindWindowExW(
                None, ctypes.c_void_p(window) if window else None, "#32770", title
            )
            if not window:
                return None
            owner = ctypes.c_ulong()
            user32.GetWindowThreadProcessId(
                ctypes.c_void_p(window), ctypes.byref(owner)
            )
            if owner.value == revit_pid:
                return window

    def press():
        while not stop.is_set():
            window = own_prompt()
            if window:
                user32.PostMessageW(ctypes.c_void_p(window), 0x0111, button, 0)
                pressed.append(button)
                time.sleep(0.5)
            time.sleep(0.1)

    worker = threading.Thread(target=press)
    worker.daemon = True
    worker.start()
    try:
        yield pressed
    finally:
        stop.set()
        worker.join(5)


@contextmanager
def policy(name):
    """Set the agent policy for the block, restoring the previous value after."""
    previous = PyRevit.PyRevitConfigs.GetAgentPolicy()
    PyRevit.PyRevitConfigs.SetAgentPolicy(name)
    try:
        yield
    finally:
        PyRevit.PyRevitConfigs.SetAgentPolicy(previous)


def _override_machine_config(path):
    method = _ADMIN_POLICY_TYPE.GetMethod(
        "OverrideMachineConfigPath",
        Reflection.BindingFlags.Static | Reflection.BindingFlags.NonPublic,
    )
    method.Invoke(None, System.Array[System.Object]([path]))


@contextmanager
def admin_pins(**pins):
    """Replace the machine config for the block with a scratch one holding these pins.

    The agent settings read administrator pins from the machine config. Calling this
    without pins gives the block an empty one, so a lock deployed on the machine running
    the tests can't change their results. Blocks nest; leaving one restores the outer one.
    The real ``%ProgramData%`` config is never written.
    """
    folder = tempfile.mkdtemp(prefix="pyrevit-agent-admin-")
    path = op.join(folder, "pyRevit_config.ini")
    with open(path, "w") as handle:
        handle.write("[agent.admin]\n")
        for key, value in pins.items():
            handle.write("{} = {}\n".format(key, value))
    _machine_config_stack.append(path)
    _override_machine_config(path)
    try:
        yield
    finally:
        _machine_config_stack.pop()
        _override_machine_config(
            _machine_config_stack[-1] if _machine_config_stack else None
        )
        shutil.rmtree(folder, True)


@contextmanager
def unreadable_machine_config():
    """Hold the innermost ``admin_pins`` machine config open exclusively for the block.

    That is how another process can make the file unreadable. Enter it before
    anything reads the pins in that ``admin_pins`` block: a read that succeeded
    is cached by the file's timestamp and would hide the failure.
    """
    stream = System.IO.File.Open(
        _machine_config_stack[-1],
        System.IO.FileMode.Open,
        System.IO.FileAccess.Read,
        getattr(System.IO.FileShare, "None"),
    )
    try:
        yield
    finally:
        stream.Dispose()


def _policy_in_force():
    return request("get_context")["agent"]["policy"]


def _restore_policy_in_force(in_force_before):
    """Make the policy the host enforces the one it enforced before the tests.

    Note:
        The host only tightens the policy it enforces. After a test ran under a
        stricter policy, restoring the configured value leaves the stricter one
        enforced until a modify run starts and the user confirms the looser
        policy. The modify run therefore starts under ``in_force_before``
        itself: a policy the user had refused stays refused, because the host
        only asks about a policy looser than the enforced one. The caller must
        have ``answer_prompts(POLICY_PROMPT, YES)`` active so that the
        confirmation is pressed.

    Raises:
        AgentRequestError: for any host error other than ``policy_readonly``.
    """
    with policy(in_force_before):
        try:
            run("result = None", mode="modify", engine="ironpython")
        except AgentRequestError as error:
            if error.code != "policy_readonly":
                raise


def _refuse_reckless_runs():
    PyRevit.PyRevitConfigs.ReloadConfig()
    with admin_pins():
        reckless = PyRevit.PyRevitConfigs.GetAgentReckless()
    if reckless:
        raise AssertionError(
            "Reckless mode is on in your config, so the timeout tests would never end "
            "and Revit would hang. Set 'reckless = false' under [agent] in '{}', the "
            "config file this session reads, and run them again.".format(
                PyRevit.PyRevitConfigs.GetLoadedConfigFilePath()
            )
        )


def run_suites(modules):
    """Run test modules against fresh scratch documents and fail the button on any failure.

    Important: the tests start and end their own session, so they refuse to run while
    the user has one open rather than end it. A session that started automatically is
    ended, since the next agent request starts another anyway. They also refuse to run
    in reckless mode, where the loops of the timeout tests never end and hang Revit.

    Raises:
        AssertionError: when reckless mode is on, when an agent session is already open,
            or when any module has failures or errors; the details are already in the
            output window.
    """
    global _session
    print("Host engine: {}".format(sys.version.split()[0]))
    print(
        "Keep the mouse off the Revit window until the tests finish: a tooltip open while "
        "they switch documents can crash Revit."
    )
    start = session_start()
    _refuse_reckless_runs()
    open_session = session_status()
    if open_session["automatic"]:
        set_session_start("user")
        end_session()
    elif open_session["state"] != "inactive":
        raise AssertionError(
            "End the agent session on '{}' in the agent panel first: the tests start "
            "their own session on scratch documents.".format(
                ", ".join(session_titles())
            )
        )
    with open(PROGRESS_LOG, "w") as handle:
        handle.write("progress log of the last agent test run\n")
    _session = ScratchSession()
    problems = []
    try:
        _session.open()
        set_session_start("user")
        start_session()
        in_force_before = _policy_in_force()
        policy_answers = answer_prompts(POLICY_PROMPT, YES)
        with admin_pins(), policy_answers as _session.policy_presses:
            try:
                with policy("auto"):
                    for module in modules:
                        result = run_module_tests(module)
                        if result.failures or result.errors:
                            problems.append(
                                "{} (failures={}, errors={})".format(
                                    module.__name__,
                                    len(result.failures),
                                    len(result.errors),
                                )
                            )
            finally:
                _restore_policy_in_force(in_force_before)
    finally:
        set_session_start("user")
        end_session()
        set_session_start(start)
        _session.close()
        _session = None
        log_progress("finished")
    if problems:
        raise AssertionError("Agent test failures: " + "; ".join(problems))
    print("All agent test modules passed.")


class ScratchSession(object):
    """Two throwaway projects: the active one the tests change, and one more open beside it."""

    def __init__(self):
        self.uiapp = HOST_APP.uiapp
        self.app = self.uiapp.Application
        uidoc = self.uiapp.ActiveUIDocument
        self.original_path = uidoc.Document.PathName if uidoc else None
        self.folder = tempfile.mkdtemp(prefix="pyrevit-agent-tests-")
        self.project_path = op.join(self.folder, "agent-test-project.rvt")
        self.other_path = op.join(self.folder, "agent-test-other.rvt")
        self.project = None
        self.other = None
        self.wall_ids = []
        self.level_id = None
        self.extra_paths = []
        self.policy_presses = []

    @property
    def project_title(self):
        """Title of the active scratch project."""
        return op.splitext(op.basename(self.project_path))[0]

    @property
    def other_title(self):
        """Title of the scratch project open beside it."""
        return op.splitext(op.basename(self.other_path))[0]

    def open(self):
        """Create and save both projects, open them, and make the test project active."""
        self._create(self.other_path, with_walls=False)
        self._create(self.project_path, with_walls=True)
        self.other = self.uiapp.OpenAndActivateDocument(self.other_path).Document
        self.project = self.uiapp.OpenAndActivateDocument(self.project_path).Document
        self.level_id = (
            DB.FilteredElementCollector(self.project).OfClass(DB.Level).FirstElementId()
        )
        self.wall_ids = [
            id_value(wall.Id)
            for wall in DB.FilteredElementCollector(self.project).OfClass(DB.Wall)
        ]

    def activate(self, path):
        """Make the open project at ``path`` the active document."""
        if not self._is_active_path(path):
            self.uiapp.OpenAndActivateDocument(path)

    def create_extra(self, file_name):
        """Create and save one more empty project in the scratch folder; return its path.

        A test that opens it closes it, and ``close`` closes it if a failing test didn't.
        """
        path = op.join(self.folder, file_name)
        self._create(path, with_walls=False)
        self.extra_paths.append(path)
        return path

    def close(self):
        """Close every scratch project without saving, reactivating the original document first."""
        self._close_extras()
        for document in (self.project, self.other):
            if document is None or not document.IsValidObject:
                continue
            if self._is_active(document) and not self._reactivate_original():
                print(
                    "Left {} open: Revit can't close the active document, and no saved "
                    "document was open before the tests. Close it without saving.".format(
                        document.Title
                    )
                )
                continue
            try:
                document.Close(False)
            except Exception as ex:
                print(
                    "Could not close {}: {}".format(
                        document.Title, get_exception_message(ex)
                    )
                )
        shutil.rmtree(self.folder, ignore_errors=True)

    def _close_extras(self):
        extra_paths = set(op.normcase(path) for path in self.extra_paths)
        left_open = [
            document
            for document in self.app.Documents
            if op.normcase(str(document.PathName)) in extra_paths
        ]
        if left_open and self.project is not None and self.project.IsValidObject:
            self.activate(self.project_path)
        for document in left_open:
            try:
                document.Close(False)
            except Exception as ex:
                print(
                    "Could not close {}: {}".format(
                        document.Title, get_exception_message(ex)
                    )
                )

    def _create(self, path, with_walls):
        template = self.app.DefaultProjectTemplate
        if template and op.exists(template):
            document = self.app.NewProjectDocument(template)
        else:
            document = self.app.NewProjectDocument(DB.UnitSystem.Metric)
        transaction = DB.Transaction(document, "agent test model")
        transaction.Start()
        level = DB.FilteredElementCollector(document).OfClass(DB.Level).FirstElement()
        if level is None:
            level = DB.Level.Create(document, 0.0)
        if with_walls:
            for start, end in (((0, 0, 0), (20, 0, 0)), ((20, 0, 0), (20, 15, 0))):
                line = DB.Line.CreateBound(DB.XYZ(*start), DB.XYZ(*end))
                DB.Wall.Create(document, line, level.Id, False)
        transaction.Commit()
        options = DB.SaveAsOptions()
        options.OverwriteExistingFile = True
        document.SaveAs(path, options)
        document.Close(False)

    def _is_active(self, document):
        uidoc = self.uiapp.ActiveUIDocument
        return uidoc is not None and uidoc.Document.Equals(document)

    def _is_active_path(self, path):
        uidoc = self.uiapp.ActiveUIDocument
        return uidoc is not None and op.normcase(
            str(uidoc.Document.PathName)
        ) == op.normcase(path)

    def _reactivate_original(self):
        if not self.original_path or not op.exists(self.original_path):
            return False
        try:
            self.uiapp.OpenAndActivateDocument(self.original_path)
            return True
        except Exception:
            return False


def id_value(element_id):
    """The numeric id as a Python int; ``ElementId.Value`` is an Int64 that ``json`` rejects."""
    value = getattr(element_id, "Value", None)
    return int(value if value is not None else element_id.IntegerValue)


def _save_interpreter_state():
    if not CPYTHON_HOST:
        return None
    return (sys.stdout, sys.stderr, list(sys.path), list(sys.argv), sys.gettrace())


def _restore_interpreter_state(saved):
    if saved is None:
        return
    sys.stdout, sys.stderr, path, argv, trace = saved
    sys.path[:] = path
    sys.argv[:] = argv
    sys.settrace(trace)


def write_module(folder, name, text):
    """Write ``name.py`` into ``folder``, creating the folder when needed."""
    if not op.isdir(folder):
        os.makedirs(folder)
    with open(op.join(folder, name + ".py"), "w") as handle:
        handle.write(text)
