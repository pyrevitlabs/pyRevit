"""Find definitions nothing in the model depends on, by test-deleting them.

Revit's Purge Unused does not cover line styles, line patterns, fill patterns
or shared parameters, and the API has no "is this used?" query for them.
Instead, each candidate is deleted inside a transaction group that is always
rolled back, and `DocumentChanged` reports what else the deletion touched.
A candidate is unused when the deletion removed only the candidate itself
and changed nothing else.

Some usages raise no `DocumentChanged` entry, so they are excluded up front:
line patterns set in Object Styles, line and fill patterns set in the
category or filter overrides of any view or view template, and shared
parameters bound as project parameters are never offered. Deleting a pattern
used by a category override in the active view is not reliably reported.
The Object Styles and override scans cover every category and subcategory
the document resolves from `BuiltInCategory`, not only
`doc.Settings.Categories`, because categories such as Internal Origin are
missing there and their usage raises no `DocumentChanged` entry either.

Warning:
    Any usage that is neither scanned up front nor reported by
    `DocumentChanged` makes a used pattern look unused. Known unscanned
    usages are per-element graphic overrides (`View.GetElementOverrides`)
    and graphics the API does not expose, such as phase graphic overrides.
    Their detection relies on `DocumentChanged` alone, which has not been
    confirmed for them.
"""

from collections import OrderedDict, namedtuple

from pyrevit import EXEC_PARAMS
from pyrevit import revit, DB
from pyrevit.revit import query, events
from pyrevit.compat import get_elementid_value_func
from pyrevit.coreutils.logger import get_logger


LINE_STYLES = "Line Styles"
LINE_PATTERNS = "Line Patterns"
FILL_PATTERNS = "Fill Patterns"
SHARED_PARAMETERS = "Shared Parameters"

logger = get_logger(__name__)

get_elementid_value = get_elementid_value_func()


class PurgeCandidate(
    namedtuple(
        "PurgeCandidate",
        ["kind", "element_id", "name", "detail", "own_ids", "witness_id"],
    )
):
    """Something that may be purged.

    `own_ids` holds the element id values that belong to the candidate itself,
    e.g. the graphics styles of a line style. Deleting or changing them is not
    evidence that anything else depends on the candidate.

    `witness_id` is an element that exists exactly as long as the candidate
    does. It differs from `element_id` for line styles, whose subcategory id
    is not an element.
    """

    __slots__ = ()


def _make_candidate(kind, element_id, name, detail="", companion_ids=()):
    own_ids = {get_elementid_value(element_id)}
    own_ids.update(get_elementid_value(x) for x in companion_ids)
    witness_id = companion_ids[0] if companion_ids else element_id
    return PurgeCandidate(
        kind, element_id, name, detail, frozenset(own_ids), witness_id
    )


def _is_user_defined(element_id):
    return get_elementid_value(element_id) > 0


def _collect_line_styles(doc, _pattern_usage):
    candidates = []
    for subcategory in query.get_line_categories(doc=doc):
        if not _is_user_defined(subcategory.Id):
            continue
        graphics_styles = [
            subcategory.GetGraphicsStyle(style_type)
            for style_type in (
                DB.GraphicsStyleType.Projection,
                DB.GraphicsStyleType.Cut,
            )
        ]
        candidates.append(
            _make_candidate(
                LINE_STYLES,
                subcategory.Id,
                subcategory.Name,
                companion_ids=[x.Id for x in graphics_styles if x],
            )
        )
    return candidates


def _iter_builtin_categories(doc):
    """Yield the categories that `BuiltInCategory` values resolve to.

    `Category.GetCategory` raises `InvalidOperationException` for some values
    (on Revit 2026: OST_HostTemplate, OST_MassFaceSplitter, OST_MassCutter and
    OST_ZoningEnvelope). Those values are skipped so one of them cannot stop
    the whole collection.
    """
    for builtin_category in DB.BuiltInCategory.GetValues(DB.BuiltInCategory):
        try:
            category = DB.Category.GetCategory(doc, builtin_category)
        except Exception as category_error:  # pylint: disable=broad-except
            logger.debug(
                "Skipping %s, which has no category: %s",
                builtin_category,
                category_error,
            )
            continue
        if category is not None:
            yield category


def _get_style_categories(doc):
    """Return every category and subcategory once, in a stable order.

    `doc.Settings.Categories` does not list every category (which ones it
    misses varies between Revit versions), so categories resolved from
    `BuiltInCategory` are added too.
    """
    style_categories = OrderedDict()
    for category in list(doc.Settings.Categories) + list(_iter_builtin_categories(doc)):
        for style_category in [category] + list(category.SubCategories):
            style_categories.setdefault(
                get_elementid_value(style_category.Id), style_category
            )
    return list(style_categories.values())


def _get_object_style_line_pattern_ids(style_categories):
    pattern_ids = set()
    for style_category in style_categories:
        for style_type in (
            DB.GraphicsStyleType.Projection,
            DB.GraphicsStyleType.Cut,
        ):
            pattern_ids.add(
                get_elementid_value(style_category.GetLinePatternId(style_type))
            )
    return pattern_ids


OVERRIDE_PATTERN_PROPERTIES = (
    "ProjectionLinePatternId",
    "CutLinePatternId",
    "SurfaceForegroundPatternId",
    "SurfaceBackgroundPatternId",
    "CutForegroundPatternId",
    "CutBackgroundPatternId",
)


def _get_override_pattern_ids(overrides):
    return {
        get_elementid_value(getattr(overrides, name))
        for name in OVERRIDE_PATTERN_PROPERTIES
    }


def _iter_view_overrides(view, category_ids):
    for filter_id in view.GetFilters():
        yield view.GetFilterOverrides(filter_id)
    for category_id in category_ids:
        if view.IsCategoryOverridable(category_id):
            yield view.GetCategoryOverrides(category_id)


def _get_view_override_pattern_ids(doc, style_categories):
    category_ids = [x.Id for x in style_categories]
    pattern_ids = set()
    for view in query.get_elements_by_class(DB.View, doc=doc):
        if not view.AreGraphicsOverridesAllowed():
            continue
        for overrides in _iter_view_overrides(view, category_ids):
            pattern_ids.update(_get_override_pattern_ids(overrides))
    return pattern_ids


class _PatternUsage(object):
    """Pattern ids referenced in ways `DocumentChanged` does not reveal.

    The view scan visits every category of every view, so it runs at most
    once per collection and only when a pattern kind is collected.
    """

    def __init__(self, doc):
        self._doc = doc
        self._style_categories = None
        self._view_override_ids = None

    @property
    def style_categories(self):
        if self._style_categories is None:
            self._style_categories = _get_style_categories(self._doc)
        return self._style_categories

    @property
    def view_override_ids(self):
        if self._view_override_ids is None:
            self._view_override_ids = _get_view_override_pattern_ids(
                self._doc, self.style_categories
            )
        return self._view_override_ids

    @property
    def line_pattern_ids(self):
        return (
            _get_object_style_line_pattern_ids(self.style_categories)
            | self.view_override_ids
        )

    @property
    def fill_pattern_ids(self):
        return self.view_override_ids


def _collect_line_patterns(doc, pattern_usage):
    used_pattern_ids = pattern_usage.line_pattern_ids
    return [
        _make_candidate(LINE_PATTERNS, x.Id, query.get_name(x))
        for x in query.get_elements_by_class(DB.LinePatternElement, doc=doc)
        if _is_user_defined(x.Id) and get_elementid_value(x.Id) not in used_pattern_ids
    ]


def _collect_fill_patterns(doc, pattern_usage):
    candidates = []
    used_pattern_ids = pattern_usage.fill_pattern_ids
    for element in query.get_elements_by_class(DB.FillPatternElement, doc=doc):
        pattern = element.GetFillPattern()
        if (
            pattern.IsSolidFill
            or not _is_user_defined(element.Id)
            or get_elementid_value(element.Id) in used_pattern_ids
        ):
            continue
        candidates.append(
            _make_candidate(
                FILL_PATTERNS,
                element.Id,
                query.get_name(element),
                detail=str(pattern.Target),
            )
        )
    return candidates


def _collect_shared_parameters(doc, _pattern_usage):
    bindings = doc.ParameterBindings
    return [
        _make_candidate(
            SHARED_PARAMETERS,
            x.Id,
            query.get_name(x),
            detail=str(x.GuidValue),
        )
        for x in query.get_elements_by_class(DB.SharedParameterElement, doc=doc)
        if not bindings.Contains(x.GetDefinition())
    ]


COLLECTORS = (
    (LINE_STYLES, _collect_line_styles),
    (LINE_PATTERNS, _collect_line_patterns),
    (FILL_PATTERNS, _collect_fill_patterns),
    (SHARED_PARAMETERS, _collect_shared_parameters),
)


def collect_candidates(doc, kinds=None):
    """Collect purge candidates per kind, in the order of `COLLECTORS`.

    Args:
        doc (DB.Document): document to search.
        kinds (list[str], optional): kinds to collect. Defaults to all.

    Returns:
        (list[tuple[str, list[PurgeCandidate]]]): kind and its candidates,
            sorted by name.
    """
    pattern_usage = _PatternUsage(doc)
    return [
        (kind, sorted(collector(doc, pattern_usage), key=lambda x: x.name.lower()))
        for kind, collector in COLLECTORS
        if kinds is None or kind in kinds
    ]


class PurgeProbeFailureRecorder(DB.IFailuresPreprocessor):
    """Rolls back a transaction on any failure and remembers it did.

    A deletion that raises warnings or errors touches something besides the
    candidate, so it must count as in use, and no dialog may interrupt a run
    over hundreds of candidates.
    """

    __namespace__ = EXEC_PARAMS.exec_id

    def __init__(self):
        self.failed = False

    def PreprocessFailures(self, failuresAccessor):  # noqa: N802, N803
        """Required IFailuresPreprocessor interface method."""
        if failuresAccessor.GetFailureMessages().Count == 0:
            return DB.FailureProcessingResult.Continue
        self.failed = True
        return DB.FailureProcessingResult.ProceedWithRollBack


class _ChangeRecorder(object):
    def __init__(self, doc):
        self._doc = doc
        self.commit_seen = False
        self.reset()

    def reset(self):
        self.changed = False
        self.deleted = set()
        self.touched = set()

    def record(self, sender, args):  # pylint: disable=unused-argument
        if args.Operation != DB.Events.UndoOperation.TransactionCommitted:
            return
        if not args.GetDocument().Equals(self._doc):
            return
        self.changed = True
        self.commit_seen = True
        self.deleted.update(get_elementid_value(x) for x in args.GetDeletedElementIds())
        for element_ids in (
            args.GetDeletedElementIds(),
            args.GetModifiedElementIds(),
            args.GetAddedElementIds(),
        ):
            self.touched.update(get_elementid_value(x) for x in element_ids)


def _delete_and_roll_back(doc, candidate, failures):
    with revit.DryTransactionGroup("Deep Purge check", doc=doc):
        with revit.Transaction(
            "Deep Purge check",
            doc=doc,
            clear_after_rollback=True,
            log_errors=False,
            failures_preprocessor=failures,
        ):
            doc.Delete(candidate.element_id)


def _is_unused(doc, candidate, recorder, committed_checks):
    recorder.reset()
    failures = PurgeProbeFailureRecorder()
    try:
        _delete_and_roll_back(doc, candidate, failures)
    except Exception as check_error:  # pylint: disable=broad-except
        logger.debug(
            "Deep Purge check failed for %s %s: %s",
            candidate.kind,
            candidate.name,
            check_error,
        )
        return False
    if failures.failed:
        return False
    committed_checks.append(candidate)
    if not recorder.changed:
        return False
    return (
        get_elementid_value(candidate.witness_id) in recorder.deleted
        and recorder.touched <= candidate.own_ids
    )


def find_unused(doc, candidates, progress_bar=None):
    """Return the candidates that can be deleted without affecting anything else.

    Args:
        doc (DB.Document): document the candidates belong to.
        candidates (list[PurgeCandidate]): items to check.
        progress_bar (forms.ProgressBar, optional): updated per candidate;
            checking stops early when it is cancelled.

    Returns:
        (list[PurgeCandidate]): unused candidates, in input order.

    Important:
        Call outside any open transaction or transaction group. Each check
        has to commit for Revit to raise `DocumentChanged`.

    Invariant:
        The document is unchanged afterwards, and the `DocumentChanged`
        handler is removed even when a check raises.

    Warning:
        Logs a warning when checks committed but no `DocumentChanged` event
        was ever recorded, since then every candidate silently counts as in
        use (for example when the handler itself raises).
    """
    recorder = _ChangeRecorder(doc)
    handler = events.create_handler(recorder.record, DB.Events.DocumentChangedEventArgs)
    doc.Application.DocumentChanged += handler
    unused = []
    committed_checks = []
    try:
        for index, candidate in enumerate(candidates, 1):
            if progress_bar:
                if progress_bar.cancelled:
                    break
                progress_bar.update_progress(index, len(candidates))
            if _is_unused(doc, candidate, recorder, committed_checks):
                unused.append(candidate)
    finally:
        doc.Application.DocumentChanged -= handler
    if committed_checks and not recorder.commit_seen:
        logger.warning(
            "Deep Purge committed %d checks but recorded no change event; "
            "every item was treated as in use.",
            len(committed_checks),
        )
    return unused


def _is_workshared(doc):
    try:
        return bool(doc.IsWorkshared)
    except Exception:  # pylint: disable=broad-except
        return False


def confirm_workshared_check(doc, candidate_count, ask):
    """Warn about ownership side effects before checking a workshared model.

    Args:
        doc (DB.Document): document about to be checked.
        candidate_count (int): number of items the check will test.
        ask (callable): `ask(message, sub_msg)` shows the warning and returns
            True to continue.

    Returns:
        (bool): True when the check may run. Always True without a dialog
        for a non-workshared document, or one whose `IsWorkshared` cannot
        be read.

    Note:
        Revit does not release the ownership a rolled-back trial deletion
        takes, and `WorksharingUtils.RelinquishOwnership` cannot be limited
        to the tested elements, so the check only warns.
    """
    if not _is_workshared(doc):
        return True
    return bool(
        ask(
            "Checking {} item{} can check them out.".format(
                candidate_count, "" if candidate_count == 1 else "s"
            ),
            "Each item is deleted and rolled back. In a workshared model "
            "Revit can leave the items it tests checked out to you, and "
            "does not release them on rollback. Synchronize with central "
            "and relinquish your elements afterwards. Continue?",
        )
    )


ROLLED_BACK = "Revit rolled back the purge"


def purge(doc, candidates):
    """Delete the candidates in one transaction.

    Returns:
        (tuple[list[PurgeCandidate], list[tuple[PurgeCandidate, str]]]):
            purged candidates, and candidates that failed with the error.

    Invariant:
        A candidate is reported as purged only if it is gone from the
        document after the transaction ends, so a rolled-back commit is
        reported as a failure for every candidate.
    """
    delete_errors = {}
    failures = PurgeProbeFailureRecorder()
    with revit.Transaction("Deep Purge", doc=doc, failures_preprocessor=failures):
        for index, candidate in enumerate(candidates):
            try:
                doc.Delete(candidate.element_id)
            except Exception as delete_error:  # pylint: disable=broad-except
                delete_errors[index] = str(delete_error)
    purged = []
    failed = []
    for index, candidate in enumerate(candidates):
        if index in delete_errors:
            failed.append((candidate, delete_errors[index]))
        elif doc.GetElement(candidate.witness_id) is not None:
            failed.append((candidate, ROLLED_BACK))
        else:
            purged.append(candidate)
    return purged, failed
