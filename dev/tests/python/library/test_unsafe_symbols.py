"""The reviewed list of library functions that are unsafe from an agent run (issue #4309)."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

import ast
import json
import unittest
from pathlib import Path

LIBRARY = Path(__file__).resolve().parents[4] / "pyrevitlib"
LIST_PATH = LIBRARY / "pyrevit" / "agent" / "unsafe_symbols.json"


def _entries():
    return json.loads(LIST_PATH.read_text(encoding="utf-8"))["entries"]


def _module_file(parts):
    """Return the longest module prefix of ``parts`` as a file, and the rest."""
    for end in range(len(parts), 0, -1):
        base = LIBRARY.joinpath(*parts[:end])
        if base.with_suffix(".py").is_file():
            return base.with_suffix(".py"), parts[end:]
        if (base / "__init__.py").is_file():
            return base / "__init__.py", parts[end:]
    return None, parts


def _defined_names(body):
    names = {}
    for node in body:
        if isinstance(node, (ast.FunctionDef, ast.ClassDef)):
            names[node.name] = node
        elif isinstance(node, ast.Assign):
            for target in node.targets:
                if isinstance(target, ast.Name):
                    names[target.id] = node
    return names


def _node(name):
    path, rest = _module_file(name.split("."))
    if path is None or not rest:
        return None
    tree = ast.parse(path.read_text(encoding="utf-8"))
    owner = _defined_names(tree.body).get(rest[0])
    if owner is None or len(rest) == 1:
        return owner
    if len(rest) == 2 and isinstance(owner, ast.ClassDef):
        return _defined_names(owner.body).get(rest[1])
    return None


def _resolves(name):
    return _node(name) is not None


_REFUSALS = {"refuse_during_run", "refuse_in_agent_run"}
_TRACKING = {"_track_for_agent_run", "add_handler", "register_handler"}


def _calls(node, names):
    for child in ast.walk(node):
        if isinstance(child, ast.Call):
            function = child.func
            called = getattr(function, "attr", None) or getattr(function, "id", None)
            if called in names:
                return True
    return False


class UnsafeSymbolListTests(unittest.TestCase):
    """Every reviewed name must still exist, so renames and moves fail CI."""

    def test_every_entry_has_a_name_a_tier_and_a_warning(self):
        """The index serves tier and warning verbatim, so none may be empty."""
        for entry in _entries():
            self.assertIn(entry["tier"], ("deny", "managed", "warn"), entry["name"])
            self.assertTrue(entry["warning"].strip(), entry["name"])
            self.assertIsInstance(entry.get("aliases", []), list, entry["name"])

    def test_names_are_unique(self):
        """A symbol appears once, so a lookup has one verdict."""
        names = [entry["name"] for entry in _entries()]
        self.assertEqual(len(names), len(set(names)))

    def test_every_entry_resolves_to_a_symbol_in_the_source(self):
        """A moved or renamed function fails here instead of silently losing its flag."""
        unresolved = [
            entry["name"] for entry in _entries() if not _resolves(entry["name"])
        ]
        self.assertEqual([], unresolved)

    def test_the_reviewed_entries_keep_their_tier(self):
        """Moving one of these between tiers needs a deliberate edit to this test."""
        tiers = {entry["name"]: entry["tier"] for entry in _entries()}
        expected = {
            "deny": (
                "pyrevit._HostApplication.post_command",
                "pyrevit.revit.RevitWrapper.post_command",
                "pyrevit.revit.events.execute_in_revit_context",
                "pyrevit.forms.base.WPFWindow",
            ),
            "managed": (
                "pyrevit.revit.events.add_handler",
                "pyrevit.revit.events.register_handler",
                "pyrevit.revit.events.handle",
                "pyrevit.revit.events.replace_handler",
            ),
            "warn": (
                "pyrevit.coreutils.kill_tasks",
                "pyrevit.coreutils.run_process",
                "rpw.ui.forms.resources.Exit",
                "pyrevit.routes.server.activate_server",
                "pyrevit.coreutils.credentials.get_credential",
            ),
        }
        for tier, names in expected.items():
            for name in names:
                self.assertEqual(tier, tiers.get(name), name)

    def test_tiers_match_what_the_code_does(self):
        """Every deny entry is refused in the source, every managed entry is tracked."""
        entries = {entry["name"]: entry for entry in _entries()}
        for name, entry in entries.items():
            node = _node(name)
            if entry["tier"] == "deny":
                via = entry.get("refused_via")
                if via is not None:
                    self.assertEqual("deny", entries[via]["tier"], name)
                    self.assertTrue(_calls(_node(via), _REFUSALS), name)
                else:
                    self.assertTrue(_calls(node, _REFUSALS), name)
            elif entry["tier"] == "managed":
                self.assertTrue(_calls(node, _TRACKING), name)
            else:
                self.assertIsNone(entry.get("refused_via"), name)
                self.assertFalse(_calls(node, _REFUSALS | _TRACKING), name)

    def test_the_resolver_rejects_a_missing_name(self):
        """The check above would pass vacuously if the resolver accepted anything."""
        self.assertFalse(_resolves("pyrevit.coreutils.no_such_function"))
        self.assertFalse(_resolves("pyrevit.revit.RevitWrapper.no_such_method"))


if __name__ == "__main__":
    unittest.main()
