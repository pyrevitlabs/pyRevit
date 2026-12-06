"""Check how the Performance Adviser preflight check runs and reports rules."""

import importlib.util
from pathlib import Path
import re
import sys
import types
import unittest
from unittest.mock import MagicMock, patch
import xml.etree.ElementTree as ET


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

CHECKS = (
    Path(__file__).resolve().parents[4] / "extensions/pyRevitTools.extension/checks"
)
SCRIPT = CHECKS / "performance_adviser_check.py"
LOCALES = sorted((CHECKS / "locale").glob("Checks.ResourceDictionary.*.xaml"))
EN_US = CHECKS / "locale/Checks.ResourceDictionary.en_us.xaml"
XAML_KEY = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"


def _strings(path):
    return {node.get(XAML_KEY): node.text for node in ET.parse(str(path)).getroot()}


class _Element:
    def __init__(self, name, category="Floors"):
        self.name = name
        self.Category = types.SimpleNamespace(Name=category)


class _Family(_Element):
    def __init__(self, name, category="Mass"):
        super().__init__(name, category)
        self.FamilyCategory = self.Category


class _ElementType(_Element):
    pass


class _FamilySymbol(_ElementType):
    pass


class _FamilyInstance(_Element):
    pass


class _ClrList(list):
    def Add(self, item):
        self.append(item)


class _ClrListFactory:
    def __getitem__(self, item_type):
        return _ClrList


class _Exited(Exception):
    pass


def _load_check():
    strings = _strings(EN_US)

    pyrevit = types.ModuleType("pyrevit")
    pyrevit.forms = MagicMock()
    pyrevit.script = MagicMock()
    pyrevit.script.exit.side_effect = _Exited
    pyrevit.DB = types.SimpleNamespace(
        Family=_Family,
        ElementType=_ElementType,
        FamilySymbol=_FamilySymbol,
        FamilyInstance=_FamilyInstance,
        PerformanceAdviser=MagicMock(),
        PerformanceAdviserRuleId=object,
    )

    compat = types.ModuleType("pyrevit.compat")
    compat.get_elementid_value_func = lambda: int
    coreutils = types.ModuleType("pyrevit.coreutils")
    coreutils.Timer = lambda: types.SimpleNamespace(get_time=lambda: 0.25)
    coreutils.applocales = types.SimpleNamespace(
        get_locale_string_from_xaml=lambda _, key: strings[key]
    )
    coreutils.escape_for_output = lambda text: text
    framework = types.ModuleType("pyrevit.framework")
    framework.List = _ClrListFactory()
    preflight = types.ModuleType("pyrevit.preflight")
    preflight.PreflightTestCase = object
    revit = types.ModuleType("pyrevit.revit")
    revit.query = types.SimpleNamespace(
        get_name=lambda element: element.name,
        get_family_name=lambda element: element.family,
        get_all_linkeddocs=lambda document: document.links,
    )

    modules = {
        "pyrevit": pyrevit,
        "pyrevit.compat": compat,
        "pyrevit.coreutils": coreutils,
        "pyrevit.framework": framework,
        "pyrevit.preflight": preflight,
        "pyrevit.revit": revit,
    }
    with patch.dict(sys.modules, modules):
        spec = importlib.util.spec_from_file_location("_adviser_check", str(SCRIPT))
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
    return module


class _Message:
    def __init__(self, element_ids, text="finding"):
        self.element_ids = element_ids
        self.text = text

    def GetFailingElements(self):
        return self.element_ids

    def GetDescriptionText(self):
        return self.text


class _Adviser:
    def __init__(self, outcomes, disabled=()):
        self.outcomes = outcomes
        self.disabled = set(disabled)
        self.executed = []

    def GetAllRuleIds(self):
        return [types.SimpleNamespace(Guid=guid) for guid in self.outcomes]

    def GetRuleName(self, rule_id):
        return "Rule {}".format(rule_id.Guid)

    def IsRuleEnabled(self, rule_id):
        return rule_id.Guid not in self.disabled

    def ExecuteRules(self, document, rule_ids):
        guids = [rule_id.Guid for rule_id in rule_ids]
        self.executed.append(guids)
        outcome = self.outcomes[guids[0]]
        if isinstance(outcome, Exception):
            raise outcome
        return outcome


def _document(elements=None, links=(), title="Host", path="", identity=None, hash=7):
    document = types.SimpleNamespace(
        GetElement=(elements or {}).get,
        links=list(links),
        Title=title,
        PathName=path,
    )
    document.identity = object() if identity is None else identity
    document.GetHashCode = lambda: hash
    document.Equals = lambda other: other.identity == document.identity
    return document


def _output():
    output = MagicMock()
    output.linkify.side_effect = lambda ids, title=None: "link {}".format(ids)
    return output


class PerformanceAdviserRuleRunTests(unittest.TestCase):
    """Every rule runs alone, so one bad rule cannot hide the others."""

    def setUp(self):
        self.check = _load_check()

    def _run(self, adviser):
        self.check.DB.PerformanceAdviser.GetPerformanceAdviser.return_value = adviser
        return {r.guid: r for r in self.check.run_rules(_document(), _output())}

    def test_rules_are_executed_one_at_a_time(self):
        adviser = _Adviser({"a": [], "b": []})

        self._run(adviser)

        self.assertEqual([["a"], ["b"]], adviser.executed)

    def test_failing_rule_is_reported_and_the_rest_still_run(self):
        adviser = _Adviser({"a": RuntimeError("boom"), "b": [_Message([1])]})

        results = self._run(adviser)

        self.assertEqual(self.check.STATUS_FAILED, results["a"].status)
        self.assertEqual(self.check.STATUS_DONE, results["b"].status)
        self.assertTrue(results["a"].needs_summary_row)
        self.check.logger.exception.assert_called_once()

    def test_disabled_rule_is_not_executed_and_is_not_reported_as_clean(self):
        adviser = _Adviser({"a": [_Message([1])]}, disabled=["a"])

        results = self._run(adviser)

        self.assertEqual([], adviser.executed)
        self.assertEqual(self.check.STATUS_DISABLED, results["a"].status)
        self.assertTrue(results["a"].needs_summary_row)

    def test_rule_without_findings_needs_no_summary_row(self):
        results = self._run(_Adviser({"a": []}))

        self.assertFalse(results["a"].needs_summary_row)


class PerformanceAdviserReportTests(unittest.TestCase):
    """Noisy rules are only counted; everything else lists its elements."""

    def setUp(self):
        self.check = _load_check()

    def _result(self, guid, messages):
        return self.check.RuleResult(guid, guid, self.check.STATUS_DONE, messages)

    def test_view_warning_and_unused_rules_are_count_only(self):
        for guid in self.check.COUNT_ONLY_NOTES:
            self.assertFalse(self._result(guid, [_Message([1])]).has_details, guid)

    def test_rule_registered_by_another_addin_lists_its_findings(self):
        self.assertTrue(self._result("third-party", [_Message([1])]).has_details)

    def test_element_count_counts_each_element_once(self):
        result = self._result("a", [_Message([1, 2]), _Message([2, 3])])

        self.assertEqual(3, result.element_count())

    def test_families_and_types_get_no_select_link(self):
        document = _document({1: _Family("Void"), 2: _ElementType("Type")})
        output = _output()

        row = self.check.format_finding(document, _Message([1, 2]), output, True)

        self.assertEqual("-", row[2])
        output.linkify.assert_not_called()

    def test_select_link_covers_only_selectable_elements(self):
        document = _document({1: _Family("Void"), 2: _Element("Slab")})

        row = self.check.format_finding(document, _Message([1, 2]), _output(), True)

        self.assertEqual("link [2]", row[2])

    def test_linked_model_findings_show_ids_instead_of_links(self):
        document = _document({7: _Element("Slab")})
        output = _output()

        row = self.check.format_finding(document, _Message([7]), output, False)

        self.assertEqual("7", row[2])
        output.linkify.assert_not_called()

    def test_long_element_lists_are_cut_off(self):
        elements = {i: _Element("Slab {}".format(i)) for i in range(8)}

        row = self.check.format_finding(
            _document(elements), _Message(list(range(8))), _output(), False
        )

        self.assertEqual("0, 1, 2, 3, 4, +3 more", row[2])
        self.assertTrue(row[1].endswith("Floors - Slab 4, +3 more"))

    def test_long_finding_tables_are_cut_off_and_say_so(self):
        limit = self.check.MAX_FINDINGS_PER_RULE
        result = self._result("a", [_Message([1])] * (limit + 3))
        output = _output()

        self.check.print_details(output, _document(), result, False)

        self.assertEqual(limit, len(output.print_table.call_args.kwargs["table_data"]))
        output.print_md.assert_called_with(
            "Showing the first {} of {} findings.".format(limit, limit + 3)
        )


class PerformanceAdviserScopeTests(unittest.TestCase):
    """Linked models are checked only when the user asks for them."""

    def setUp(self):
        self.check = _load_check()
        self.show = self.check.forms.CommandSwitchWindow.show
        self.strings = _strings(EN_US)

    def test_model_without_loaded_links_asks_nothing(self):
        self.assertEqual([], self.check.select_link_documents(_document()))
        self.show.assert_not_called()

    def test_cancel_exits_the_script(self):
        self.show.return_value = None

        with self.assertRaises(_Exited):
            self.check.select_link_documents(_document(links=[_document()]))

    def test_host_only_choice_skips_links(self):
        self.show.return_value = self.strings["PerfAdviserScopeHost"]

        host = _document(links=[_document()])

        self.assertEqual([], self.check.select_link_documents(host))

    def test_link_placed_twice_is_checked_once(self):
        self.show.return_value = self.strings["PerfAdviserScopeLinks"]
        second = _document(title="B", identity=2)
        first = _document(title="A", identity=1)
        second_instance = _document(title="B", identity=2)
        host = _document(links=[second, first, second_instance])

        selected = self.check.select_link_documents(host)

        self.assertEqual(
            [("A", 1), ("B", 2)], [(d.Title, d.identity) for d in selected]
        )

    def test_different_links_with_the_same_name_and_hash_are_both_checked(self):
        self.show.return_value = self.strings["PerfAdviserScopeLinks"]
        links = [_document(title="A", identity=1), _document(title="A", identity=2)]

        selected = self.check.select_link_documents(_document(links=links))

        self.assertEqual(links, selected)


class PerformanceAdviserLocaleTests(unittest.TestCase):
    """Every shipped check locale defines the strings the check formats."""

    def _used_keys(self):
        source = SCRIPT.read_text(encoding="utf-8")
        keys = set(re.findall(r'"((?:Check\w+_)?PerfAdviser\w+)"', source))
        keys.update(
            re.findall(r'"(Check(?:Name|Description)_PerformanceAdviser)"', source)
        )
        return keys

    def test_every_locale_defines_every_used_key(self):
        used = self._used_keys()
        self.assertGreater(len(used), 20)
        for path in LOCALES:
            self.assertEqual(set(), used - set(_strings(path)), path.name)

    def test_placeholders_match_english(self):
        english = _strings(EN_US)
        for path in LOCALES:
            strings = _strings(path)
            for key in self._used_keys():
                self.assertEqual(
                    english[key].count("{}"),
                    strings[key].count("{}"),
                    "{} {}".format(path.name, key),
                )


if __name__ == "__main__":
    unittest.main()
