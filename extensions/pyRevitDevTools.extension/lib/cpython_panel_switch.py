"""Opt-in switch for the DevTools CPython dockable pane.

Registering the pane at startup boots a CPython engine and imports
``pyrevit.forms`` under CPython, which added about 2 s to a session that loads
DevTools. The pane is therefore off unless the user config enables it.

Note:
    This module must not import ``pyrevit.forms``; ``startup.cpython.py``
    reads the switch before deciding to pay for that import.
"""

CONFIG_SECTION = "devtools_examples"
OPTION = "register_cpython_panel"


def is_enabled():
    """Return whether the user config opts in to the CPython dockable pane.

    Set ``register_cpython_panel = true`` in the ``[devtools_examples]``
    section of the pyRevit config and restart Revit; Revit accepts pane
    registrations only during startup.
    """
    from pyrevit.userconfig import user_config

    if not user_config.has_section(CONFIG_SECTION):
        return False
    section = user_config.get_section(CONFIG_SECTION)
    return bool(section.get_option(OPTION, default_value=False))
