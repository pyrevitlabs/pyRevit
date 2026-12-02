# -*- coding: utf-8 -*-
"""Hosted unit tests for how the Python parser reads ``.contextmenu`` bundles.

Run from Revit via the DevTools "Run All Tests" button. The C# loader builds the
right-click menu, but Python code such as preflight checks lists an extension's
commands through ``get_all_commands()``, so both must see the same commands
(pyRevit #4325).
"""

import os
import os.path as op
import shutil
import tempfile
import unittest

from pyrevit.extensions import components
from pyrevit.extensions.parser import get_parsed_extension

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "Integration"


def _make_bundle(*parts):
    path = op.join(*parts)
    os.makedirs(path)
    with open(op.join(path, "script.py"), "w") as script:
        script.write("pass\n")
    return path


def _submenu_names(container):
    names = []
    for child in container.components:
        if isinstance(child, components.ContextSubMenu):
            names.append(child.name)
            names.extend(_submenu_names(child))
    return names


class ContextMenuParsingTests(unittest.TestCase):
    """Commands inside a context menu are found at every submenu depth."""

    def setUp(self):
        """Create an extension with a context menu that nests two pulldowns."""
        self.root = tempfile.mkdtemp(prefix="pyrevit_ctxmenu_")
        extension_dir = op.join(self.root, "Menus.extension")
        menu_dir = op.join(extension_dir, "Tools.contextmenu")
        _make_bundle(menu_dir, "Top.pushbutton")
        _make_bundle(menu_dir, "Outer.pulldown", "Middle.pushbutton")
        _make_bundle(menu_dir, "Outer.pulldown", "Inner.pulldown", "Deep.pushbutton")
        _make_bundle(extension_dir, "Tab.tab", "Panel.panel", "Ribbon.pushbutton")
        _make_bundle(extension_dir, "Tools.tab", "Outer.panel", "Middle.pushbutton")
        self.extension = get_parsed_extension(
            components.Extension(cmp_path=extension_dir)
        )

    def tearDown(self):
        """Remove the temporary extension."""
        shutil.rmtree(self.root, ignore_errors=True)

    def test_all_commands_include_nested_menu_commands(self):
        """Commands at every depth of the menu are listed with the ribbon ones."""
        names = sorted(cmd.name for cmd in self.extension.get_all_commands())
        self.assertEqual(names, ["Deep", "Middle", "Middle", "Ribbon", "Top"])

    def test_menu_and_ribbon_commands_with_the_same_names_get_different_ids(self):
        """Ids match the C# loader's, which names the generated classes after them."""
        ids = sorted(
            cmd.unique_name
            for cmd in self.extension.get_all_commands()
            if cmd.name == "Middle"
        )
        self.assertEqual(
            ids, ["menus_tools_contextmenu_outer_middle", "menus_tools_outer_middle"]
        )

    def test_pulldowns_in_a_menu_are_submenus(self):
        """Pulldowns inside a context menu parse as submenus, at both levels."""
        menu = [c for c in self.extension if isinstance(c, components.ContextMenu)][0]
        self.assertEqual(sorted(_submenu_names(menu)), ["Inner", "Outer"])


if __name__ == "__main__":
    unittest.main()
