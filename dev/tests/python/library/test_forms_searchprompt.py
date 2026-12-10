"""Exercise SearchPrompt matching, arguments, switches and autocomplete without WPF.

The text box double raises the text-changed event the production XAML wires.
Native WPF input still needs a bench run.
"""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"


import ast
import os
import unittest
from collections import OrderedDict
from types import SimpleNamespace

import pytest


SEARCH = os.path.abspath(
    os.path.join(
        os.path.dirname(__file__),
        "..",
        "..",
        "..",
        "..",
        "pyrevitlib",
        "pyrevit",
        "forms",
        "search.py",
    )
)


def _load_search_prompt():
    """Compile the production class without its WPF window members."""
    with open(SEARCH, encoding="utf-8-sig") as source:
        tree = ast.parse(source.read())
    prompt = next(
        node
        for node in tree.body
        if isinstance(node, ast.ClassDef) and node.name == "SearchPrompt"
    )
    prompt.bases = [ast.Name(id="object", ctx=ast.Load())]
    prompt.body = [
        child
        for child in prompt.body
        if isinstance(child, ast.FunctionDef)
        and child.name not in {"__init__", "handle_kb_key", "show"}
    ]
    tree = ast.Module(body=[prompt], type_ignores=[])
    ast.fix_missing_locations(tree)
    scope = {
        "OrderedDict": OrderedDict,
        "mlogger": SimpleNamespace(debug=lambda *args: None),
    }
    exec(compile(tree, SEARCH, "exec"), scope)
    return scope["SearchPrompt"]


class _SearchBox:
    def __init__(self, changed):
        self._changed = changed
        self._text = ""
        self.CaretIndex = 0

    @property
    def Text(self):
        return self._text

    @Text.setter
    def Text(self, value):
        if value != self._text:
            self._text = value
            self._changed(self, None)


@pytest.mark.regression
class SearchPromptTests(unittest.TestCase):
    """Issue #4418: typed case, multi-word names and autocomplete."""

    COMMANDS = ["Align", "Align Views", "Pick Colors", "Settings"]

    def setUp(self):
        window = _load_search_prompt()()
        window.search_tip = ""
        window._search_db = {}
        window._search_db_keys = list(self.COMMANDS)
        window._search_res = None
        window._switches = ["/info", "/config"]
        for name in ("directmatch_tb", "wordsmatch_tb", "tooltip_tb"):
            setattr(window, name, SimpleNamespace(Text=""))
        window.tab_icon = SimpleNamespace()
        window.return_icon = SimpleNamespace()
        window.show_element = lambda element: setattr(element, "Visible", True)
        window.hide_element = lambda element: setattr(element, "Visible", False)
        window.search_tb = _SearchBox(window.search_txt_changed)
        window.set_search_results()
        self.window = window

    def _type(self, text):
        self.window.search_tb.Text = text

    def _accept(self):
        self.window._setup_response(response=self.window._search_res)
        return self.window.response

    def _autocomplete(self):
        self.window.update_results_display(fill_match=True)

    def test_capitalised_term_suggests_command(self):
        for typed in ("setting", "Setting", "SETTING"):
            with self.subTest(typed=typed):
                self._type(typed)
                self.assertEqual(["Settings"], self.window.search_matches)
                self.assertEqual(typed + "s", self.window.directmatch_tb.Text)

    def test_capitalised_term_matches_inside_name(self):
        self._type("Colors")
        self.assertEqual(["Pick Colors"], self.window.search_matches)
        self.assertEqual("- Pick Colors", self.window.wordsmatch_tb.Text)

    def test_arguments_keep_their_case(self):
        self._type("Settings FooBar")
        matched, arguments, _ = self._accept()
        self.assertEqual("Settings", matched)
        self.assertEqual(["FooBar"], arguments)

    def test_switch_case_is_ignored(self):
        self._type("/Info Settings /CONFIG")
        matched, arguments, switches = self._accept()
        self.assertEqual("Settings", matched)
        self.assertEqual([], arguments)
        self.assertEqual({"/info": True, "/config": True}, switches)

    def test_autocomplete_keeps_the_completed_command(self):
        self._type("Align")
        self.window._result_index = 1
        self.window.update_results_display()
        self.window.update_results_display(fill_match=True)
        self.assertEqual("Align Views", self.window.search_input)
        self.assertEqual(["Align Views"], self.window.search_matches)
        self.assertEqual("", self.window.wordsmatch_tb.Text)
        self.assertEqual("Align Views", self._accept()[0])

    def test_words_of_the_name_are_not_arguments(self):
        for typed in ("align views", "align v", "views align"):
            with self.subTest(typed=typed):
                self._type(typed)
                matched, arguments, _ = self._accept()
                self.assertEqual("Align Views", matched)
                self.assertEqual([], arguments)

    def test_overlapping_word_starts_stay_part_of_the_name(self):
        name = "Select All Clouds Of Specific Revision"
        self.window._search_db_keys = ["Select", name]
        for typed, expected in (
            ("s select", []),
            ("s select FooBar", ["FooBar"]),
            ("s s select", ["select"]),
        ):
            with self.subTest(typed=typed):
                self._type(typed)
                matched, arguments, _ = self._accept()
                self.assertEqual(name, matched)
                self.assertEqual(expected, arguments)

    def test_name_in_typed_order_wins_over_extra_words(self):
        self.window._search_db_keys = ["Restore All Grids", "Restore Grids"]
        for typed in ("restore grids", "restore grids FooBar"):
            with self.subTest(typed=typed):
                self._type(typed)
                self.assertEqual("Restore Grids", self._accept()[0])

    def test_arguments_follow_a_multi_word_name(self):
        self._type("Pick Colors FooBar colors")
        matched, arguments, _ = self._accept()
        self.assertEqual("Pick Colors", matched)
        self.assertEqual(["FooBar", "colors"], arguments)

    def test_word_inside_the_name_stays_an_argument(self):
        self._type("Settings ting")
        self.assertEqual(["ting"], self._accept()[1])

    def test_shorter_command_stays_reachable_with_its_argument(self):
        self._type("align views")
        self.window._result_index = 1
        self.window.update_results_display()
        matched, arguments, _ = self._accept()
        self.assertEqual("Align", matched)
        self.assertEqual(["views"], arguments)

    def test_autocomplete_keeps_switches_and_arguments(self):
        for typed, completed, expected in (
            ("/info sett", "/info Settings", []),
            ("sett /CONFIG", "Settings /CONFIG", []),
            ("/info pick co", "/info Pick Colors", []),
            ("pick FooBar /info", "Pick Colors FooBar /info", ["FooBar"]),
        ):
            with self.subTest(typed=typed):
                self._type(typed)
                self._autocomplete()
                self._autocomplete()
                self.assertEqual(completed, self.window.search_input)
                matched, arguments, switches = self._accept()
                self.assertIn(matched, completed)
                self.assertEqual(expected, arguments)
                self.assertTrue(any(switches.values()))

    def test_no_suggestion_returns_no_command(self):
        self.window._search_db = {"Settings": "Opens the settings"}
        for typed in ("settx", "/info", "   "):
            with self.subTest(typed=typed):
                self._type("sett")
                self.assertTrue(self.window.tooltip_tb.Visible)
                self._type(typed)
                self.assertFalse(self.window.tooltip_tb.Visible)
                self.assertIsNone(self._accept()[0])


if __name__ == "__main__":
    unittest.main()
