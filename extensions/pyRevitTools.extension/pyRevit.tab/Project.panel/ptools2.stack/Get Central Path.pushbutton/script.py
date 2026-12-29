"""Print the full path to the central model (workshared) or the local model path."""

# pylint: disable=E0401,invalid-name
from pyrevit import forms, script
from pyrevit import EXEC_PARAMS, HOST_APP
from pyrevit import revit, DB
from pyrevit.coreutils import applocales

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def _is_cloud_path(model_path):
    return bool(getattr(model_path, "CloudPath", None))


def _get_acc_url(model_path):
    if HOST_APP.is_newer_than(2026):
        regions = list(DB.ModelPathUtils.GetAllCloudRegions())
        emea = next((r for r in regions if "EMEA" in str(r)), None)
        is_emea = emea is not None and model_path.Region == emea
    else:
        is_emea = model_path.Region == DB.ModelPathUtils.CloudRegionEMEA
    domain = "eu" if is_emea else "com"
    if HOST_APP.is_newer_than(2021):
        project_id = revit.doc.GetProjectId()
        if project_id.startswith("b."):
            project_id = project_id[2:]
    else:
        project_id = str(model_path.GetProjectGUID()).lower()
    return "https://acc.autodesk.{}/docs/files/projects/{}".format(domain, project_id)


if revit.doc.IsWorkshared:
    model_path = revit.doc.GetWorksharingCentralModelPath()
    path_str = DB.ModelPathUtils.ConvertModelPathToUserVisiblePath(model_path)
else:
    model_path = revit.doc.GetCloudModelPath() if revit.doc.IsModelInCloud else None
    path_str = revit.doc.PathName

if not path_str:
    forms.alert(_t("not_saved"), warn_icon=True, exitscript=True)

if EXEC_PARAMS.config_mode:
    if model_path and _is_cloud_path(model_path):
        script.open_url(_get_acc_url(model_path))
    else:
        script.show_file_in_explorer(path_str)
else:
    print(path_str)
