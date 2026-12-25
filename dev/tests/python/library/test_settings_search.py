"""Host-free tests for the Settings window search (#4527)."""

import importlib.util
from pathlib import Path
import sys
from types import ModuleType, SimpleNamespace
import unittest
from unittest import mock
from xml.etree import ElementTree


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

BUNDLE = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitCore.extension/pyRevit.tab/pyRevit.panel"
    / "Settings.smartbutton"
)

PRESENTATION = "{http://schemas.microsoft.com/winfx/2006/xaml/presentation}"
XAML = "{http://schemas.microsoft.com/winfx/2006/xaml}"


class _Element(object):
    def __init__(self, *children, **attributes):
        self.Children = list(children)
        self.Visibility = "Visible"
        self.Header = None
        self.Tag = None
        self.__dict__.update(attributes)


class _Panel(_Element):
    pass


class _Expander(_Element):
    def __init__(self, header, content, **attributes):
        _Element.__init__(
            self, Header=header, Content=content, IsExpanded=False, **attributes
        )


class _GroupBox(_Element):
    pass


class _TextBlock(_Element):
    def __init__(self, text):
        _Element.__init__(self, Text=text)


def _logical_children(element):
    if isinstance(element, _Expander):
        return [element.Header, element.Content]
    if element.Header:
        return [element.Header] + element.Children
    return element.Children


def _load():
    framework = ModuleType("pyrevit.framework")
    framework.Windows = SimpleNamespace(
        DependencyObject=_Element,
        LogicalTreeHelper=SimpleNamespace(GetChildren=_logical_children),
        Visibility=SimpleNamespace(Visible="Visible", Collapsed="Collapsed"),
    )
    framework.Controls = SimpleNamespace(
        Expander=_Expander, GroupBox=_GroupBox, TextBlock=_TextBlock
    )
    framework.Documents = SimpleNamespace(Run=_TextBlock)
    spec = importlib.util.spec_from_file_location(
        "settings_search_under_test", str(BUNDLE / "settings_search.py")
    )
    module = importlib.util.module_from_spec(spec)
    stubs = {"pyrevit": ModuleType("pyrevit"), "pyrevit.framework": framework}
    with mock.patch.dict(sys.modules, stubs):
        spec.loader.exec_module(module)
    return module


settings_search = _load()


class MatchesQueryTests(unittest.TestCase):
    """Which queries match the text of a section."""

    def assert_matches(self, query, text):
        """Assert the query matches."""
        self.assertTrue(settings_search.matches_query(query, text))

    def assert_no_match(self, query, text):
        """Assert the query does not match."""
        self.assertFalse(settings_search.matches_query(query, text))

    def test_every_word_must_occur_in_any_order(self):
        """Every word must occur, in any order and case."""
        self.assert_matches("Cache  binary", "Binary CACHE")
        self.assert_no_match("binary telemetry", "Binary Cache")

    def test_longer_words_match_inside_a_word(self):
        """Longer words match inside a word."""
        self.assert_matches("color", "Colorize Open Documents")
        self.assert_matches("prüfung", "Startprüfung")

    def test_short_latin_words_must_start_a_word(self):
        """Short latin words must start a word."""
        self.assert_matches("ai", "mcp ai llm")
        self.assert_no_match("ai", "contains")
        self.assert_matches("ui", "UI / UX")
        self.assert_no_match("ui", "build")

    def test_short_words_of_other_scripts_match_anywhere(self):
        """Short words of other scripts match anywhere."""
        self.assert_matches("缓存", "清除缓存")
        self.assert_matches("캐시", "이진캐시")

    def test_regex_characters_are_literal(self):
        """Regex characters are literal."""
        self.assert_matches("c#", "bundles in c#")
        self.assert_no_match(".*", "anything")


class SettingsSearchTests(unittest.TestCase):
    """What stays visible and expanded while searching."""

    def setUp(self):
        """Build one grouped section and one plain section."""
        self.engines = _GroupBox(_TextBlock("Active Engine"), Header="Engines")
        self.caching = _GroupBox(
            _TextBlock("Binary Cache"), Header="Caching", Tag="rebuild"
        )
        self.core = _Expander("Core Settings", _Panel(self.engines, self.caching))
        restapi = _GroupBox(_TextBlock("REST API"), Header="Settings")
        self.routes = _Expander("Routes", _Panel(_Panel(restapi)), Tag="http")
        self.versions = _Expander("Supported Revit Versions", _Panel())
        self.search = settings_search.SettingsSearch(
            _Panel(_TextBlock("No match"), self.core, self.routes, self.versions),
            {self.versions: ["Revit 2026"]},
        )

    def visible(self):
        """Headers of the visible sections and groups."""
        return [
            x.Header
            for x in (
                self.core,
                self.engines,
                self.caching,
                self.routes,
                self.versions,
            )
            if x.Visibility == "Visible"
        ]

    def test_grouped_section_shows_only_the_matching_group(self):
        """A grouped section shows only the matching group."""
        self.assertTrue(self.search.apply("rebuild"))
        self.assertEqual(["Core Settings", "Caching"], self.visible())
        self.assertTrue(self.core.IsExpanded)
        self.assertFalse(self.routes.IsExpanded)

    def test_section_title_shows_every_group(self):
        """The section title shows every group."""
        self.search.apply("core")
        self.assertEqual(["Core Settings", "Engines", "Caching"], self.visible())

    def test_plain_section_matches_nested_text_and_keywords_as_a_whole(self):
        """A plain section matches as a whole."""
        for query in ("rest api", "http"):
            self.search.apply(query)
            self.assertEqual(["Routes"], self.visible())

    def test_text_of_hidden_elements_is_not_searched(self):
        """Text of hidden elements is not searched."""
        note = _TextBlock("Managed by your administrator")
        note.Visibility = "Collapsed"
        agent = _Expander("Agent", _Panel(note))
        search = settings_search.SettingsSearch(_Panel(agent), {})
        self.assertFalse(search.apply("administrator"))

    def test_data_bound_text_is_searched(self):
        """Data bound text is searched."""
        self.search.apply("2026")
        self.assertIn("Supported Revit Versions", self.visible())

    def test_no_match_hides_every_section(self):
        """No match hides every section."""
        self.assertFalse(self.search.apply("nothing like it"))
        self.assertEqual("Collapsed", self.core.Visibility)
        self.assertEqual("Collapsed", self.routes.Visibility)

    def test_clear_restores_visibility_and_expansion_from_before_the_search(self):
        """Clearing restores the state from before the search."""
        self.routes.IsExpanded = True
        self.search.apply("cache")
        self.search.apply("engine")
        self.search.clear()
        self.assertEqual(5, len(self.visible()))
        self.assertFalse(self.core.IsExpanded)
        self.assertTrue(self.routes.IsExpanded)

    def test_clear_without_a_search_changes_nothing(self):
        """Clearing without a search changes nothing."""
        self.core.IsExpanded = True
        self.search.clear()
        self.assertTrue(self.core.IsExpanded)


class SettingsSearchResourceTests(unittest.TestCase):
    """Every searchable unit has keywords and every language defines them."""

    def setUp(self):
        """Parse the window."""
        self.window = ElementTree.parse(str(BUNDLE / "SettingsWindow.xaml")).getroot()

    def _units(self):
        sections = self.window.find(
            ".//{0}StackPanel[@{1}Name='sections_sp']".format(PRESENTATION, XAML)
        )
        for section in sections.findall(PRESENTATION + "Expander"):
            panel = list(section)[0]
            groups = panel.findall(PRESENTATION + "GroupBox")
            for unit in groups or [section]:
                yield unit

    def test_every_section_or_group_has_keywords(self):
        """Every section or group has keywords."""
        missing = [x.get("Header") for x in self._units() if not x.get("Tag")]
        self.assertEqual([], missing)

    def test_every_language_defines_the_search_strings(self):
        """Every language defines the search strings."""
        keys = {"Search.Placeholder", "Search.NoResults"}
        keys.update(
            x.get("Tag").replace("{DynamicResource ", "").rstrip("}")
            for x in self._units()
        )
        dictionaries = sorted(BUNDLE.glob("SettingsWindow.ResourceDictionary.*.xaml"))
        self.assertEqual(8, len(dictionaries))
        for dictionary in dictionaries:
            defined = {
                x.get(XAML + "Key"): x.text
                for x in ElementTree.parse(str(dictionary)).getroot()
            }
            missing = sorted(key for key in keys if not defined.get(key))
            self.assertEqual([], missing, dictionary.name)


if __name__ == "__main__":
    unittest.main()
