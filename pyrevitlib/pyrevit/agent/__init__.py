"""Support for scripts executed by the pyRevit agent host.

The agent host (``PyRevitLabs.PyRevit.Runtime.Agent`` in the runtime) receives
Python source from a coding agent over a local named pipe and runs it through
the regular pyRevit script engines. ``pyrevit.agent._runner`` is the
in-engine half of that contract.

Agent scripts get ``doc``, ``uidoc``, ``app``, ``uiapp``, ``DB``, ``UI`` and
``inputs`` injected, and return data by assigning ``result``. They are meant to
use pyrevitlib (``pyrevit.revit``) and rpw rather than re-derive Revit API recipes.
See ``docs/agent-runtime.md`` for the design.
"""


class AgentGuardError(Exception):
    """Raised by a library function that is refused while an agent run is active."""


_run_active = False
_run_handlers = []


def run_active():
    """Return whether an agent run is executing a script right now.

    Library guards gate on this so that regular pyRevit scripts and buttons
    behave exactly as before.

    Returns:
        (bool): True between :func:`begin_run` and :func:`end_run`.
    """
    return _run_active


def begin_run():
    """Mark an agent run as active. Called by ``pyrevit.agent._runner.run``."""
    global _run_active
    del _run_handlers[:]
    _run_active = True


def end_run():
    """Mark the agent run as finished and detach the handlers it left subscribed.

    Engines are reused between runs, so the runner calls this on every path out
    of a run, exceptions included.

    Returns:
        (int): how many handlers could not be detached.

    Note:
        Only handlers subscribed through ``pyrevit.revit.events`` are tracked.
        A handler attached straight to a Revit event, such as
        ``uiapp.Idling += handler``, is invisible to this ledger and stays
        subscribed after the run.
    """
    global _run_active
    _run_active = False
    pending = list(_run_handlers)
    del _run_handlers[:]
    failed = 0
    for source, clr_event, handler in pending:
        try:
            clr_event.RemoveEventHandler(source, handler)
        except Exception:
            failed += 1
    return failed


def track_handler(source, clr_event, handler):
    """Record a subscribed event handler so the run can detach it when it ends.

    Args:
        source (object): object that raises the event.
        clr_event (System.Reflection.EventInfo): the event the handler is on.
        handler (object): the subscribed delegate.
    """
    _run_handlers.append((source, clr_event, handler))


def refuse_during_run(action, advice=""):
    """Raise :class:`AgentGuardError` when an agent run is active.

    Args:
        action (str): what the script tried, for the error message.
        advice (str, optional): what to do instead.

    Raises:
        AgentGuardError: when :func:`run_active` is true.
    """
    if _run_active:
        message = "The agent run guard refused {}.".format(action)
        if advice:
            message = "{} {}".format(message, advice)
        raise AgentGuardError(message)
