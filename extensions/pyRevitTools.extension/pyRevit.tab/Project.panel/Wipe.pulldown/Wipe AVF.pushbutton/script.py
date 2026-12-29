# -*- coding: utf-8 -*-
from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def get_views_with_sfm():
    """Map each view whose SpatialFieldManager holds results to that manager."""
    v_sfm_dict = {}
    for v in revit.query.get_all_views():
        try:
            if not v.AllowsAnalysisDisplay():
                continue
            sfm = DB.Analysis.SpatialFieldManager.GetSpatialFieldManager(v)
            if sfm is None or not sfm.GetRegisteredResults():
                continue
            v_sfm_dict[v] = sfm
        except Exception as ex:
            logger.debug("Skipped view {}: {}".format(getattr(v, "Id", v), ex))
    return v_sfm_dict


def pick_views(views):
    return forms.SelectFromList.show(
        sorted(views, key=lambda view: view.Name),
        name_attr="Name",
        multiselect=True,
        title=_t("picker_title"),
        button_name=_t("picker_button"),
    )


def purge(view, sfm):
    try:
        sfm.Clear()
        return True
    except Exception:
        logger.exception("Failed purging AVF on view {}".format(view.Name))
        return False


def report(results):
    output.print_table(
        [
            [
                escape_for_output(view.Name),
                output.linkify(view.Id),
                _t("result_purged") if purged else _t("result_failed"),
            ]
            for view, purged in results
        ],
        title=_t("table_title"),
        columns=[_t("column_view"), _t("column_id"), _t("column_result")],
    )
    purged_count = len([purged for _, purged in results if purged])
    output.print_md(_t("summary").format(purged_count, len(results) - purged_count))


def main():
    v_sfm_dict = get_views_with_sfm()
    if not v_sfm_dict:
        forms.alert(_t("no_views"), exitscript=True)

    selection = pick_views(v_sfm_dict.keys())
    if not selection:
        script.exit()

    # Transaction not necessary, added to safeguard in case future Revit versions require it
    with revit.Transaction(_t("transaction")):
        results = [(view, purge(view, v_sfm_dict[view])) for view in selection]

    revit.uidoc.RefreshActiveView()
    report(results)


if __name__ == "__main__":
    main()
