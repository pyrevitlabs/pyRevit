# -*- coding: utf-8 -*-
import os

from pyrevit import forms, script
from pyrevit import DB
from pyrevit.compat import get_elementid_value_func
from pyrevit.coreutils import Timer, applocales, escape_for_output
from pyrevit.framework import List
from pyrevit.preflight import PreflightTestCase
from pyrevit.revit import query

logger = script.get_logger()

_XAML = os.path.join(
    os.path.dirname(os.path.abspath(__file__)), "locale", "Checks.xaml"
)


def _t(key):
    return applocales.get_locale_string_from_xaml(_XAML, key)


VIEW_CLIPPING_DISABLED = "b37b2ae0-6eab-423d-bec7-59c5598d1c82"
VIEW_INTERIOR_CATEGORIES_VISIBLE = "5d4c01d2-a2c7-40aa-a29e-f9669cf5aeaa"
VIEW_DETAIL_LEVEL_TOO_HIGH = "10c1bac3-9b90-4772-8731-92ee7b9aca7b"
OVERLAPPING_WALLS = "cbb14baa-a57c-48ee-aab4-4137fcad779e"
DUPLICATE_INSTANCES = "b341a0f3-a468-4fad-8b26-39237d8486e7"
UNUSED_FAMILIES_AND_TYPES = "e8c63650-70b7-435a-9010-ec97660c1bda"

COUNT_ONLY_NOTES = {
    VIEW_CLIPPING_DISABLED: "PerfAdviserNoteViews",
    VIEW_INTERIOR_CATEGORIES_VISIBLE: "PerfAdviserNoteViews",
    VIEW_DETAIL_LEVEL_TOO_HIGH: "PerfAdviserNoteViews",
    OVERLAPPING_WALLS: "PerfAdviserNoteWarnings",
    DUPLICATE_INSTANCES: "PerfAdviserNoteWarnings",
    UNUSED_FAMILIES_AND_TYPES: "PerfAdviserNoteUnused",
}

STATUS_DONE = "done"
STATUS_DISABLED = "disabled"
STATUS_FAILED = "failed"

MAX_FINDINGS_PER_RULE = 100
MAX_ELEMENTS_PER_FINDING = 5
OUTPUT_WIDTH = 1100


class RuleResult(object):
    def __init__(self, guid, name, status, messages=None, seconds=0.0):
        self.guid = guid
        self.name = name
        self.status = status
        self.messages = list(messages or [])
        self.seconds = seconds

    @property
    def note_key(self):
        return COUNT_ONLY_NOTES.get(self.guid)

    @property
    def has_details(self):
        return bool(self.messages) and self.note_key is None

    @property
    def needs_summary_row(self):
        return bool(self.messages) or self.status != STATUS_DONE

    def element_count(self):
        get_value = get_elementid_value_func()
        return len(
            set(
                get_value(element_id)
                for message in self.messages
                for element_id in message.GetFailingElements()
            )
        )


def run_rule(adviser, document, rule_id):
    guid = str(rule_id.Guid).lower()
    name = adviser.GetRuleName(rule_id)
    if not adviser.IsRuleEnabled(rule_id):
        return RuleResult(guid, name, STATUS_DISABLED)

    rule_ids = List[DB.PerformanceAdviserRuleId]()
    rule_ids.Add(rule_id)
    timer = Timer()
    try:
        messages = adviser.ExecuteRules(document, rule_ids)
    except Exception:
        logger.exception("Performance Adviser rule failed: {}".format(guid))
        return RuleResult(guid, name, STATUS_FAILED, seconds=timer.get_time())
    return RuleResult(guid, name, STATUS_DONE, messages, timer.get_time())


def run_rules(document, output):
    adviser = DB.PerformanceAdviser.GetPerformanceAdviser()
    rule_ids = list(adviser.GetAllRuleIds())
    results = []
    for index, rule_id in enumerate(rule_ids):
        results.append(run_rule(adviser, document, rule_id))
        output.update_progress(index + 1, len(rule_ids))
    output.hide_progress()
    return results


def get_loaded_link_documents(document):
    link_documents = []
    for link_document in query.get_all_linkeddocs(document):
        if not any(link_document.Equals(known) for known in link_documents):
            link_documents.append(link_document)
    return sorted(link_documents, key=lambda linked: linked.Title)


def select_link_documents(document):
    link_documents = get_loaded_link_documents(document)
    if not link_documents:
        return []

    host_only = _t("PerfAdviserScopeHost")
    with_links = _t("PerfAdviserScopeLinks")
    choice = forms.CommandSwitchWindow.show(
        [host_only, with_links], message=_t("PerfAdviserScopeMessage")
    )
    if not choice:
        script.exit()
    return link_documents if choice == with_links else []


def is_selectable(element):
    return element is not None and not isinstance(element, (DB.Family, DB.ElementType))


def describe_element(element):
    if isinstance(element, DB.Family):
        category = element.FamilyCategory
        names = [query.get_name(element)]
    elif isinstance(element, DB.FamilySymbol):
        category = element.Category
        names = [query.get_name(element.Family), query.get_name(element)]
    elif isinstance(element, DB.FamilyInstance):
        category = element.Category
        names = [query.get_family_name(element), query.get_name(element.Symbol)]
    else:
        category = element.Category
        names = [query.get_name(element)]

    label = " : ".join(name for name in names if name)
    if category is None:
        return label
    return "{} - {}".format(category.Name, label) if label else category.Name


def join_limited(texts, total):
    joined = ", ".join(texts)
    hidden = total - len(texts)
    if hidden > 0:
        joined = "{}, {}".format(joined, _t("PerfAdviserMoreElements").format(hidden))
    return joined


def format_finding(document, message, output, link_elements):
    element_ids = list(message.GetFailingElements())
    elements = [document.GetElement(element_id) for element_id in element_ids]
    shown = [
        escape_for_output(describe_element(element))
        for element in elements[:MAX_ELEMENTS_PER_FINDING]
        if element is not None
    ]
    row = [
        escape_for_output(message.GetDescriptionText()),
        join_limited(shown, len(element_ids)),
    ]

    if link_elements:
        selectable_ids = [
            element_id
            for element_id, element in zip(element_ids, elements)
            if is_selectable(element)
        ]
        row.append(
            output.linkify(selectable_ids, title=_t("PerfAdviserSelect"))
            if selectable_ids
            else "-"
        )
    else:
        get_value = get_elementid_value_func()
        ids = [str(get_value(x)) for x in element_ids[:MAX_ELEMENTS_PER_FINDING]]
        row.append(join_limited(ids, len(element_ids)))
    return row


def format_summary_row(result):
    if result.status == STATUS_DISABLED:
        counts = ["-", "-"]
        note = _t("PerfAdviserRuleDisabled")
    elif result.status == STATUS_FAILED:
        counts = ["-", "-"]
        note = _t("PerfAdviserRuleFailed")
    else:
        counts = [len(result.messages), result.element_count()]
        note = _t(result.note_key) if result.note_key else "-"
    return (
        [escape_for_output(result.name)]
        + counts
        + ["{:.1f}".format(result.seconds), escape_for_output(note)]
    )


def print_summary(output, results):
    rows = [
        format_summary_row(result)
        for result in sorted(results, key=lambda r: (not r.has_details, r.name))
        if result.needs_summary_row
    ]
    if rows:
        output.print_table(
            table_data=rows,
            columns=[
                _t("PerfAdviserColumnRule"),
                _t("PerfAdviserColumnFindings"),
                _t("PerfAdviserColumnElements"),
                _t("PerfAdviserColumnSeconds"),
                _t("PerfAdviserColumnNote"),
            ],
        )

    clean_rules = sorted(r.name for r in results if not r.needs_summary_row)
    if clean_rules:
        output.print_md(
            "{} {}".format(
                _t("PerfAdviserNoFindings"),
                escape_for_output(", ".join(clean_rules)),
            )
        )


def print_details(output, document, result, link_elements):
    output.print_md("### {}".format(escape_for_output(result.name)))
    rows = [
        format_finding(document, message, output, link_elements)
        for message in result.messages[:MAX_FINDINGS_PER_RULE]
    ]
    last_column = "PerfAdviserSelect" if link_elements else "PerfAdviserColumnIds"
    output.print_table(
        table_data=rows,
        columns=[
            _t("PerfAdviserColumnFinding"),
            _t("PerfAdviserColumnElements"),
            _t(last_column),
        ],
    )
    if len(result.messages) > MAX_FINDINGS_PER_RULE:
        output.print_md(
            _t("PerfAdviserShowingFirst").format(
                MAX_FINDINGS_PER_RULE, len(result.messages)
            )
        )


def report_document(output, document, link_elements):
    results = run_rules(document, output)
    print_summary(output, results)
    for result in sorted(results, key=lambda r: r.name):
        if result.has_details:
            print_details(output, document, result, link_elements)


def check_model(document, output):
    link_documents = select_link_documents(document)
    timer = Timer()
    output.close_others()
    output.set_width(OUTPUT_WIDTH)
    output.print_md(
        "# {}".format(_t("PerfAdviserTitle").format(escape_for_output(document.Title)))
    )

    report_document(output, document, link_elements=True)
    for link_document in link_documents:
        output.insert_divider()
        output.print_md(
            "## {}".format(
                _t("PerfAdviserLinkedModel").format(
                    escape_for_output(link_document.Title)
                )
            )
        )
        report_document(output, link_document, link_elements=False)

    output.print_md(_t("PerfAdviserDuration").format("{:.1f}".format(timer.get_time())))


class ModelChecker(PreflightTestCase):
    name = _t("CheckName_PerformanceAdviser")
    author = "Wurschdhaud"

    def startTest(self, doc, output):
        check_model(doc, output)


ModelChecker.__doc__ = _t("CheckDescription_PerformanceAdviser")
