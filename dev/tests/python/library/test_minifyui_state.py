"""Which Minify UI state a session load restores and which clicks save it (#4536).

Session load clears pyRevit's env vars, so `restore_minifyui_state` has to
rebuild the toggle state from the script config or, when the state is not
remembered, from the tab hiding that survives a pyRevit reload.
"""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

import importlib.util
import sys
from pathlib import Path
from types import ModuleType, SimpleNamespace

import pytest


MINIFYUI = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitTools.extension/pyRevit.tab/Toggles.panel"
    / "toggles1.stack/MinifyUI.smartbutton/minifyui.py"
)


class FakeConfig(SimpleNamespace):
    def get_option(self, name, default):
        return getattr(self, name, default)


@pytest.fixture
def session(monkeypatch):
    envvars = {}
    saves = []
    tabs = SimpleNamespace(IsHidingTabs=False)
    tabs.StartHidingTabs = lambda titles: setattr(tabs, "IsHidingTabs", True)
    tabs.StopHidingTabs = lambda: setattr(tabs, "IsHidingTabs", False)

    script = ModuleType("pyrevit.script")
    script.get_logger = lambda: None
    script.get_envvar = envvars.get
    script.set_envvar = envvars.__setitem__
    script.save_config = lambda: saves.append(True)
    script.toggle_icon = lambda state: None

    modules = {name: ModuleType(name) for name in ("pyrevit", "pyrevit.coreutils")}
    modules["pyrevit"].script = script
    modules["pyrevit.coreutils"].ribbon = ModuleType("pyrevit.coreutils.ribbon")
    modules["pyrevit.runtime"] = ModuleType("pyrevit.runtime")
    modules["pyrevit.runtime"].types = SimpleNamespace(RibbonTabVisibilityUtils=tabs)
    for name, module in modules.items():
        monkeypatch.setitem(sys.modules, name, module)

    spec = importlib.util.spec_from_file_location("minifyui_under_test", MINIFYUI)
    minifyui = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(minifyui)
    return SimpleNamespace(minifyui=minifyui, envvars=envvars, saves=saves, tabs=tabs)


@pytest.mark.parametrize("saved_state", [True, False])
def test_remembered_state_is_restored_from_config(session, saved_state):
    config = FakeConfig(remember_state=True, minifyui_active=saved_state)

    assert session.minifyui.restore_minifyui_state(config) is saved_state
    assert session.envvars["MINIFYUIACTIVE"] is saved_state


def test_saved_state_is_ignored_when_not_remembered(session):
    config = FakeConfig(remember_state=False, minifyui_active=True)

    assert session.minifyui.restore_minifyui_state(config) is False


@pytest.mark.regression
def test_reload_keeps_state_matching_the_hidden_tabs(session):
    config = FakeConfig(hidden_tabs=["Precast"])
    session.minifyui.toggle_minifyui(config)
    session.envvars.clear()

    assert session.minifyui.restore_minifyui_state(config) is True


def test_toggle_saves_nothing_unless_remembered(session):
    config = FakeConfig(hidden_tabs=["Precast"])

    session.minifyui.toggle_minifyui(config)

    assert session.saves == []
    assert not hasattr(config, "minifyui_active")


def test_remembering_saves_the_current_state_and_every_toggle(session):
    config = FakeConfig(hidden_tabs=["Precast"])
    session.minifyui.toggle_minifyui(config)

    session.minifyui.set_state_remembered(True, config)
    assert config.minifyui_active is True

    session.minifyui.toggle_minifyui(config)
    assert config.minifyui_active is False
    assert len(session.saves) == 2


def _tab(name, native=True, visible=True):
    return SimpleNamespace(name=name, visible=visible, is_native=lambda: native)


def test_hiding_every_shown_revit_tab_is_detected(session):
    tabs = [_tab("Modify"), _tab("Analyze", visible=False), _tab("Addin", False)]
    hides_all = session.minifyui.hides_every_native_tab

    assert hides_all(tabs, ["Modify"], []) is True
    assert hides_all(tabs, ["Addin"], []) is False


def test_tabs_hidden_by_minify_count_as_shown(session):
    tabs = [_tab("Modify"), _tab("Insert", visible=False)]
    hides_all = session.minifyui.hides_every_native_tab

    assert hides_all(tabs, ["Modify"], ["Insert"]) is False
