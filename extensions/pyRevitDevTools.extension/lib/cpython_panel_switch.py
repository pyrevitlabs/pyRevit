"""Opt-in switch for the DevTools CPython dockable pane.

Registering the pane at startup imports ``pyrevit.forms`` under CPython and
builds the panel, which adds startup time to a session that loads DevTools.
The pane is therefore off unless the user config enables it. When it is off,
only that import and the registration are skipped; the loader still boots the
CPython engine to run ``startup.cpython.py``.

Note:
    This module must not import ``pyrevit.forms``; ``startup.cpython.py``
    reads the switch before deciding to pay for that import.
"""

CONFIG_SECTION = "devtools_examples"
OPTION = "register_cpython_panel"


def panel_enabled():
    """Return whether the user config opts in to the CPython dockable pane.

    Set ``register_cpython_panel = true`` in the ``[devtools_examples]``
    section of the pyRevit config and restart Revit; Revit accepts pane
    registrations only during startup. Only a stored boolean true enables it;
    a missing config, section or option, or any other value, leaves it off.
    """
    from pyrevit.userconfig import user_config

    if user_config is None or not user_config.has_section(CONFIG_SECTION):
        return False
    section = user_config.get_section(CONFIG_SECTION)
    return section.get_option(OPTION, default_value=False) is True
