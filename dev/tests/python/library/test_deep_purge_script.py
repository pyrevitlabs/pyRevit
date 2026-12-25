"""Host-free tests for the Deep Purge button wiring around the workshared prompt."""

import os
import sys
import types
import unittest
from pathlib import Path


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"
BUNDLE = os.path.join(
    str(Path(__file__).resolve().parents[4]),
    "extensions",
    "pyRevitTools.extension",
    "pyRevit.tab",
    "Project.panel",
    "Wipe.pulldown",
    "Deep Purge.pushbutton",
)


class _Exit(Exception):
    pass


class _Candidate(object):
    def __init__(self, kind, name):
        self.kind = kind
        self.name = name
        self.detail = ""


def _run_script(workshared, answer, picked_kinds=("Line Patterns",), detached=False):
    alerts = []
    calls = []
    line_patterns = [_Candidate("Line Patterns", "a"), _Candidate("Line Patterns", "b")]
    fill_patterns = [_Candidate("Fill Patterns", "c")]

    def alert(message, **kwargs):
        alerts.append((message, kwargs))
        if kwargs.get("exitscript"):
            raise _Exit()
        return answer

    class _ProgressBar(object):
        cancelled = False

        def __init__(self, **_):
            pass

        def __enter__(self):
            return self

        def __exit__(self, *_):
            return False

    forms = types.ModuleType("pyrevit.forms")
    forms.TemplateListItem = type(
        "TemplateListItem", (), {"__init__": lambda self, item, checked=False: None}
    )
    forms.alert = alert
    forms.ProgressBar = _ProgressBar
    forms.SelectFromList = types.SimpleNamespace(
        show=lambda *args, **kwargs: list(picked_kinds)
    )

    def exit_script():
        raise _Exit()

    script = types.ModuleType("pyrevit.script")
    script.get_logger = lambda: None
    script.get_output = lambda: None
    script.exit = exit_script
    revit = types.ModuleType("pyrevit.revit")
    revit.doc = types.SimpleNamespace(IsWorkshared=workshared, IsDetached=detached)
    coreutils = types.ModuleType("pyrevit.coreutils")
    coreutils.escape_for_html = lambda text: text
    pyrevit = types.ModuleType("pyrevit")
    pyrevit.forms = forms
    pyrevit.script = script
    pyrevit.revit = revit
    pyrevit.coreutils = coreutils

    probe = types.ModuleType("purge_probe")
    probe.collect_candidates = lambda doc, kinds=None: [
        ("Line Patterns", line_patterns),
        ("Fill Patterns", fill_patterns),
    ]
    probe.has_central = lambda doc: doc.IsWorkshared and not doc.IsDetached

    def find_unused(doc, candidates, progress_bar=None):
        calls.append(len(candidates))
        return []

    probe.find_unused = find_unused

    stubs = {
        "pyrevit": pyrevit,
        "pyrevit.forms": forms,
        "pyrevit.script": script,
        "pyrevit.revit": revit,
        "pyrevit.coreutils": coreutils,
        "purge_probe": probe,
    }
    saved = {name: sys.modules.get(name) for name in stubs}
    sys.modules.update(stubs)
    try:
        with open(os.path.join(BUNDLE, "script.py"), "rb") as handle:
            code = compile(handle.read(), "script.py", "exec")
        try:
            exec(code, {"__name__": "deep_purge_script"})
        except _Exit:
            pass
    finally:
        for name, original in saved.items():
            if original is None:
                sys.modules.pop(name, None)
            else:
                sys.modules[name] = original
    return alerts, calls


class WorksharedPromptWiringTests(unittest.TestCase):
    """Check when the Deep Purge button shows the warning and runs the check."""

    def test_workshared_asks_with_selected_count_then_checks_on_yes(self):
        """Ask with the selected kinds' count and a Yes/No dialog, then check."""
        alerts, calls = _run_script(True, True)
        message, kwargs = alerts[0]
        self.assertIn("test 2 items", message)
        self.assertTrue(kwargs["yes"] and kwargs["no"])
        self.assertIn("Synchronize with Central", kwargs["sub_msg"])
        self.assertEqual(calls, [2])

    def test_workshared_no_never_checks(self):
        """Leave the model untouched when the user answers No."""
        alerts, calls = _run_script(True, False)
        self.assertEqual(len(alerts), 1)
        self.assertEqual(calls, [])

    def test_non_workshared_skips_the_prompt(self):
        """Run the check without any warning."""
        alerts, calls = _run_script(False, True)
        self.assertFalse([x for x in alerts if "will test" in x[0]])
        self.assertEqual(calls, [2])

    def test_detached_skips_the_prompt(self):
        """Run the check without a warning when there is no central."""
        alerts, calls = _run_script(True, True, detached=True)
        self.assertFalse([x for x in alerts if "will test" in x[0]])
        self.assertEqual(calls, [2])


if __name__ == "__main__":
    unittest.main()
