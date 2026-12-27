#! python3
"""Register the DevTools CPython dockable panel during startup when opted in."""

from cpython_panel_switch import panel_enabled


if panel_enabled():
    from cpython_dockable_panel import register

    register()
