"""Agent-run detection for hosted unit tests that need a command context."""

import functools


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
        The condition is evaluated each time a test starts, not at import, so a
        cached test module follows the current run. A decorated class is skipped
        from its ``setUp``; its ``setUpClass`` still runs.

    Args:
        reason (str): Skip reason shown in the test report.

    Returns:
        (callable): A decorator for a test method or a ``TestCase`` class.
    """

    def decorate(target):
        if isinstance(target, type):
            original_setup = target.setUp

            def setUp(self):
                if in_agent_run():
                    self.skipTest(reason)
                original_setup(self)

            target.setUp = setUp
            return target

        @functools.wraps(target)
        def wrapper(self, *args, **kwargs):
            if in_agent_run():
                self.skipTest(reason)
            return target(self, *args, **kwargs)

        return wrapper

    return decorate
