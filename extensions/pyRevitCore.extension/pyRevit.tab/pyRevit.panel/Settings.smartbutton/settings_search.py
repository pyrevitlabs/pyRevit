"""Filters the sections of the Settings window by a search query.

A section is an Expander. A section whose root panel has GroupBox children is
filtered group by group, any other section as a whole. A query is matched
against the visible text of a section or group and the keywords in its ``Tag``.
"""

import re

from pyrevit.framework import Windows, Controls, Documents


def matches_query(query, text):
    """True when every word of the query occurs in the text, ignoring case.

    One and two letter latin words must start a word, so that "ai" does not
    match "contains".
    """
    text = text.lower()
    return all(_has_term(text, term) for term in query.lower().split())


def _has_term(text, term):
    if len(term) < 3 and all(ord(char) < 128 for char in term):
        return re.search(r"(?<!\w)" + re.escape(term), text, re.UNICODE) is not None
    return term in text


def _iter_texts(node, skip=()):
    if isinstance(node, str):
        yield node
        return
    if not isinstance(node, Windows.DependencyObject):
        return
    visible = Windows.Visibility.Visible
    if getattr(node, "Visibility", visible) != visible:
        return
    if isinstance(node, (Controls.TextBlock, Documents.Run)):
        yield node.Text
    for child in Windows.LogicalTreeHelper.GetChildren(node):
        if child not in skip:
            for text in _iter_texts(child, skip):
                yield text


def _join_texts(texts):
    return " ".join(text for text in texts if text)


def _set_visible(element, visible):
    element.Visibility = (
        Windows.Visibility.Visible if visible else Windows.Visibility.Collapsed
    )


class SettingsSearch(object):
    """Shows the sections and groups that match, and restores them afterwards."""

    def __init__(self, sections_panel, extra_texts):
        """Search the Expander children of the panel.

        Args:
            sections_panel (System.Windows.Controls.Panel): holds the sections.
            extra_texts (dict): section to a list of texts it shows through
                data binding, which its element tree does not hold.
        """
        self._sections = [
            child
            for child in sections_panel.Children
            if isinstance(child, Controls.Expander)
        ]
        self._extra_texts = extra_texts
        self._index = None
        self._expanded_before_search = None

    def apply(self, query):
        """Show and expand what matches. Returns False when nothing does."""
        if self._index is None:
            self._index = [self._index_section(section) for section in self._sections]
        if self._expanded_before_search is None:
            self._expanded_before_search = [x.IsExpanded for x in self._sections]

        found = False
        for section, units in self._index:
            hits = [unit for unit, text in units if matches_query(query, text)]
            for unit, _ in units:
                _set_visible(unit, unit in hits)
            _set_visible(section, bool(hits))
            if hits:
                section.IsExpanded = True
                found = True
        return found

    def clear(self):
        """Show everything, with the sections expanded as before the search."""
        if self._expanded_before_search is None:
            return
        for (section, units), expanded in zip(
            self._index, self._expanded_before_search
        ):
            for unit, _ in units:
                _set_visible(unit, True)
            _set_visible(section, True)
            section.IsExpanded = expanded
        self._expanded_before_search = None

    def _index_section(self, section):
        groups = [
            child
            for child in section.Content.Children
            if isinstance(child, Controls.GroupBox)
        ]
        shared = [section.Header, section.Tag]
        shared.extend(self._extra_texts.get(section, []))
        shared.extend(_iter_texts(section.Content, skip=groups))
        if not groups:
            return section, [(section, _join_texts(shared))]
        return section, [
            (group, _join_texts(shared + [group.Tag] + list(_iter_texts(group))))
            for group in groups
        ]
