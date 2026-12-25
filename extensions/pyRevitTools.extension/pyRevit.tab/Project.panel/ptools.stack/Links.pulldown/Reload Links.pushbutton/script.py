# -*- coding: utf-8 -*-
"""Reload the Revit links or CAD links the user picks."""
# pylint: disable=import-error,invalid-name,broad-except,superfluous-parens

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")
LINK_KINDS = [
    ("revit_links", DB.RevitLinkType),
    ("cad_links", DB.CADLinkType),
]


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def choose_link_kind():
    kinds_by_label = {_t("option_" + kind[0]): kind for kind in LINK_KINDS}
    selected_label = forms.CommandSwitchWindow.show(
        [_t("option_" + key) for key, _ in LINK_KINDS], message=_t("prompt_link_kind")
    )
    return kinds_by_label.get(selected_label, (None, None))


def is_reloadable(link_type):
    """Whether Revit can reload the type.

    CAD imports are left out. A CAD link served by an external resource server
    is not an external file reference, so it is matched by its resource
    reference instead.
    """
    if isinstance(link_type, DB.RevitLinkType):
        return True
    return (
        link_type.IsExternalFileReference()
        or link_type.RefersToExternalResourceReferences()
    )


def choose_links(links):
    if len(links) == 1:
        return links
    return forms.SelectFromList.show(
        links,
        title=_t("select_links_title"),
        width=500,
        button_name=_t("select_links_button"),
        multiselect=True,
    )


def reload_revit_link_locally(link_type):
    if not link_type.LocallyUnloaded:
        link_type.UnloadLocally(None)
    status = link_type.RevertLocalUnloadStatus()
    return None if status == DB.LinkedFileStatus.Loaded else status


def load_failure(load_result):
    if DB.LinkLoadResult.IsCodeSuccess(load_result.LoadResult):
        return None
    return load_result.LoadResult


def reload_link(xref, reload_locally):
    """Reload one link.

    Returns:
        The Revit load result or file status when the link did not load,
        ``None`` when it did. Revit reports most load failures this way
        instead of raising.
    """
    if isinstance(xref.link, DB.CADLinkType):
        with revit.Transaction(_t("transaction_reload_cad")):
            return load_failure(xref.reload())
    if reload_locally:
        return reload_revit_link_locally(xref.link)
    return load_failure(xref.reload())


def main():
    kind_key, link_class = choose_link_kind()
    if not link_class:
        script.exit()

    links = [
        revit.db.ExternalRef(link_type, None)
        for link_type in revit.query.get_types_by_class(link_class, doc=revit.doc)
        if is_reloadable(link_type)
    ]
    if not links:
        forms.alert(_t("no_" + kind_key), exitscript=True)

    selected_links = choose_links(links)
    if not selected_links:
        script.exit()

    reload_locally = False
    if revit.doc.IsWorkshared and link_class is DB.RevitLinkType:
        reload_locally = forms.alert(
            _t("reload_locally_message"),
            title=_t("reload_locally_title"),
            yes=True,
            no=True,
        )

    failed_count = 0
    for xref in selected_links:
        output.print_md(_t("reloading").format(escape_for_output(xref.name)))
        try:
            failure = reload_link(xref, reload_locally)
        except Exception:
            failed_count += 1
            logger.exception("Reloading link {} failed.".format(xref.name))
            continue
        if failure is not None:
            failed_count += 1
            logger.error("Reloading link {} failed: {}.".format(xref.name, failure))
    if failed_count:
        output.print_md(_t("reload_failed").format(failed_count, len(selected_links)))
    else:
        output.print_md(_t("reload_completed"))


if __name__ == "__main__":
    main()
