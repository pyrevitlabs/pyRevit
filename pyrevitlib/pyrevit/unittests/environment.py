"""Environment detection for hosted unit tests that need a command context."""

import unittest


def in_agent_run():
    """Return whether the tests are executing inside a ``pyrevit agent run``.

    Returns:
        (bool): False when ``pyrevit.agent`` is unavailable or no run is active.
    """
    try:
        import pyrevit.agent
    except ImportError:
        return False
    return pyrevit.agent.run_active()


def skip_in_agent_run(reason):
    """Skip a test or test class while an agent run is active.

    An agent run swaps the output window for a headless stand-in and has no
    command bundle, so tests of those command-context features cannot pass.

    Important:
        The condition is evaluated when the decorator is applied, at import
        time of the test module.

    Args:
        reason (str): Skip reason shown in the test report.

    Returns:
        (callable): A ``unittest.skipIf`` decorator.
    """
    return unittest.skipIf(in_agent_run(), reason)
