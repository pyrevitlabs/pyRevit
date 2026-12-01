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


def _resolves(name):
    path, rest = _module_file(name.split("."))
    if path is None or not rest:
        return False
    tree = ast.parse(path.read_text(encoding="utf-8"))
    module_names = _defined_names(tree.body)
    owner = module_names.get(rest[0])
    if owner is None:
        return False
    if len(rest) == 1:
        return True
    if len(rest) == 2 and isinstance(owner, ast.ClassDef):
        return rest[1] in _defined_names(owner.body)
    return False


class UnsafeSymbolListTests(unittest.TestCase):
    """Every reviewed name must still exist, so renames and moves fail CI."""

    def test_every_entry_has_a_name_a_tier_and_a_warning(self):
        """The index serves tier and warning verbatim, so none may be empty."""
        for entry in _entries():
            self.assertIn(entry["tier"], ("deny", "warn"), entry["name"])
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

    def test_the_reviewed_deny_list_is_present(self):
        """Dropping one of these needs a deliberate edit to this test."""
        deny = {entry["name"] for entry in _entries() if entry["tier"] == "deny"}
        for name in (
            "pyrevit.coreutils.kill_tasks",
            "pyrevit.coreutils.run_process",
            "rpw.ui.forms.resources.Exit",
            "pyrevit._HostApplication.post_command",
            "pyrevit.revit.RevitWrapper.post_command",
            "pyrevit.revit.events.execute_in_revit_context",
            "pyrevit.revit.events.add_handler",
            "pyrevit.revit.events.register_handler",
            "pyrevit.revit.events.handle",
            "pyrevit.revit.events.replace_handler",
            "pyrevit.routes.server.activate_server",
            "pyrevit.coreutils.credentials.get_credential",
        ):
            self.assertIn(name, deny)

    def test_the_resolver_rejects_a_missing_name(self):
        """The check above would pass vacuously if the resolver accepted anything."""
        self.assertFalse(_resolves("pyrevit.coreutils.no_such_function"))
        self.assertFalse(_resolves("pyrevit.revit.RevitWrapper.no_such_method"))


if __name__ == "__main__":
    unittest.main()
