# -*- coding: utf-8 -*-
"""Import a family configuration file (including shared parameters) into the open family.

The family configuration file is the YAML file Export Family Config writes; its
structure is described in that script. The shared parameters are distinguished
from the family parameters by the presence of a GUID in the YAML file, and are
added from the shared parameter definitions stored under ``xref_sharedparams``.

Type and group names written by the other Revit generation are translated, see
`type_names`.

If a parameter in Revit has the same name as one in the YAML file, it keeps its
definition, and the value or formula from the YAML file takes precedence.
The parameters in Revit that are not in the YAML file will not be affected by
the import.
"""

# pylint: disable=import-error,invalid-name,broad-except
from collections import namedtuple

from pyrevit import forms, script
from pyrevit import HOST_APP
from pyrevit import revit, DB
from pyrevit.coreutils import (
    applocales,
    escape_for_output,
    get_enum_value,
    get_file_name,
    yaml,
)
from pyrevit.framework import clr, System

import type_names


logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


# yaml sections and keys ------------------------------------------------------
PARAM_SECTION_NAME = "parameters"
PARAM_SECTION_TYPE = "type"
PARAM_SECTION_CAT = "category"
PARAM_SECTION_GROUP = "group"
PARAM_SECTION_INST = "instance"
PARAM_SECTION_REPORT = "reporting"
PARAM_SECTION_FORMULA = "formula"
PARAM_SECTION_DEFAULT = "default"
PARAM_SECTION_GUID = "GUID"  # To store unique id of shared parameters

TYPES_SECTION_NAME = "types"

SHAREDPARAM_DEF = "xref_sharedparams"
SHAREDPARAM_GROUP = "Exported Parameters"
# -----------------------------------------------------------------------------

# ParameterType ParameterGroup deprecated in 2023
if HOST_APP.is_newer_than(2022):
    DEFAULT_TYPE = DB.SpecTypeId.String.Text
    DEFAULT_PARAM_GROUP = DB.GroupTypeId.Construction
else:
    DEFAULT_TYPE = "Text"
    DEFAULT_PARAM_GROUP = "PG_CONSTRUCTION"


FAMILY_SYMBOL_SEPARATOR = " : "
ELECTRICAL_LOAD_CLASS = "ELECTRICAL_LOAD_CLASS"
TEMP_TYPENAME = "Default"
INTERNAL_VALUE_PREFIX = "internal:"
LEGACY_FAMILY_TYPE = "FamilyType"
FAMILY_TYPE_ID_PREFIX = "autodesk.revit.category"


ParamConfig = namedtuple(
    "ParamConfig",
    [
        "name",
        "bigroup",
        "bitype",
        "famcat",
        "isinst",
        "isreport",
        "formula",
        "default",
        "GUID",
    ],
)


ParamValueConfig = namedtuple("ParamValueConfig", ["name", "value"])


TypeConfig = namedtuple("TypeConfig", ["name", "param_values"])


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def parse_familysymbol_refvalue(param_value):
    """Split a "family-name : symbol-name" value, as Revit shows it, in two.

    Returns:
        (list[str] | None): the two names, or None when the value is not made of
            exactly two names
    """
    names = param_value.split(FAMILY_SYMBOL_SEPARATOR)
    if len(names) != 2:
        return None
    return names


def get_symbol_id(param_value):
    names = parse_familysymbol_refvalue(param_value)
    if not names:
        return None
    fam_name, sym_name = names
    for fsym in revit.query.get_types_by_class(DB.FamilySymbol, doc=revit.doc):
        famname = revit.query.get_name(fsym.Family)
        symname = revit.query.get_name(fsym)
        if famname == fam_name and symname == sym_name:
            return fsym.Id


def get_load_class_id(param_value):
    """Find the load classification by name, and create it when it is missing."""
    names = parse_familysymbol_refvalue(param_value)
    if not names or names[0] != ELECTRICAL_LOAD_CLASS:
        return None
    load_class_name = names[1]
    for lc in (
        DB.FilteredElementCollector(revit.doc)
        .OfClass(DB.Electrical.ElectricalLoadClassification)
        .ToElements()
    ):
        if load_class_name == lc.Name:
            return lc.Id

    new_load_class = DB.Electrical.ElectricalLoadClassification.Create(
        revit.doc, load_class_name
    )
    if new_load_class:
        return new_load_class.Id


def get_member_ids(forge_class_name):
    """Map each member of `SpecTypeId` or `GroupTypeId` to its ForgeTypeId string.

    Revit 2021 has no `GroupTypeId`, so the mapping is empty there.
    """
    forge_class = getattr(DB, forge_class_name, None)
    if forge_class is None:
        return {}
    flags = (
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static
    )
    root = clr.GetClrType(forge_class)
    return {
        type_names.normalize(prop.Name): prop.GetValue(None).TypeId
        for class_type in [root] + list(root.GetNestedTypes())
        for prop in class_type.GetProperties(flags)
        if prop.PropertyType.Name == "ForgeTypeId"
    }


def get_forge_type_id(param_opts, key, default, to_id, forge_class_name):
    """Return the ForgeTypeId the file gives, translating a legacy name."""
    if key not in param_opts:
        return default
    value = param_opts[key] or ""
    if value and not type_names.is_forge_id(value):
        value = to_id(value, get_member_ids(forge_class_name)) or value
    return DB.ForgeTypeId(value)


def get_legacy_type_name(value, known_names):
    """Return the `ParameterType` name for the type the file gives."""
    if not type_names.is_forge_id(value):
        return value
    if value.startswith(FAMILY_TYPE_ID_PREFIX):
        return LEGACY_FAMILY_TYPE
    return (
        type_names.legacy_name(
            value, known_names, get_member_ids("SpecTypeId"), type_names.spec_id
        )
        or value
    )


def get_legacy_group_name(value, known_names):
    """Return the `BuiltInParameterGroup` name for the group the file gives."""
    if not type_names.is_forge_id(value):
        return value or "INVALID"
    return (
        type_names.legacy_name(
            value, known_names, get_member_ids("GroupTypeId"), type_names.group_id
        )
        or DEFAULT_PARAM_GROUP
    )


def get_param_config(param_name, param_opts):
    """Extract parameter configurations from given dict.

    Returns:
        (ParamConfig): the configuration. `bitype` is None for a type this Revit
            version does not know. From Revit 2023 an unknown group becomes
            "Other"; before that `bigroup` is None.
    """
    param_famtype = None
    famcat_name = param_opts.get(PARAM_SECTION_CAT, None)
    if HOST_APP.is_newer_than(2022):  # ParameterType deprecated in 2023
        param_group = get_forge_type_id(
            param_opts,
            PARAM_SECTION_GROUP,
            DEFAULT_PARAM_GROUP,
            type_names.group_id,
            "GroupTypeId",
        )
        if param_group.TypeId and not DB.ParameterUtils.IsBuiltInGroup(param_group):
            param_group = DB.ForgeTypeId("")
        if param_opts.get(PARAM_SECTION_TYPE) == LEGACY_FAMILY_TYPE:
            if famcat_name:
                param_famtype = revit.query.get_category(famcat_name)
            param_type = DB.ForgeTypeId("") if param_famtype else None
        else:
            param_type = get_forge_type_id(
                param_opts,
                PARAM_SECTION_TYPE,
                DEFAULT_TYPE,
                type_names.spec_id,
                "SpecTypeId",
            )
            if DB.Category.IsBuiltInCategory(param_type):
                if famcat_name:
                    param_famtype = revit.query.get_category(famcat_name)
                if not param_famtype:
                    param_famtype = revit.query.get_category(
                        DB.Category.GetBuiltInCategory(param_type)
                    )
            elif not DB.SpecUtils.IsSpec(param_type):
                param_type = None
    else:
        param_group = get_enum_value(
            DB.BuiltInParameterGroup,
            get_legacy_group_name(
                param_opts.get(PARAM_SECTION_GROUP, DEFAULT_PARAM_GROUP),
                System.Enum.GetNames(DB.BuiltInParameterGroup),
            ),
        )
        param_type = get_enum_value(
            DB.ParameterType,
            get_legacy_type_name(
                param_opts.get(PARAM_SECTION_TYPE, DEFAULT_TYPE),
                System.Enum.GetNames(DB.ParameterType),
            ),
        )
        if param_type == DB.ParameterType.FamilyType and famcat_name:
            param_famtype = revit.query.get_category(famcat_name)

    return ParamConfig(
        name=param_name,
        bigroup=param_group,
        bitype=param_type,
        famcat=param_famtype,
        isinst=param_opts.get(PARAM_SECTION_INST, "false").lower() == "true",
        isreport=param_opts.get(PARAM_SECTION_REPORT, "false").lower() == "true",
        formula=param_opts.get(PARAM_SECTION_FORMULA, None),
        default=param_opts.get(PARAM_SECTION_DEFAULT, None),
        GUID=param_opts.get(PARAM_SECTION_GUID, None),
    )


def is_yes_no(fparam):
    if HOST_APP.is_newer_than(2022):
        return DB.SpecTypeId.Boolean.YesNo == fparam.Definition.GetDataType()
    return fparam.Definition.ParameterType == DB.ParameterType.YesNo


def is_family_type_param(fparam):
    if HOST_APP.is_newer_than(2022):
        return DB.Category.IsBuiltInCategory(fparam.Definition.GetDataType())
    return fparam.Definition.ParameterType == DB.ParameterType.FamilyType


def is_load_classification(fparam):
    if HOST_APP.is_newer_than(2022):
        return (
            fparam.Definition.GetDataType()
            == DB.SpecTypeId.Reference.LoadClassification
        )
    return fparam.Definition.ParameterType == DB.ParameterType.LoadClassification


def set_reference_value(fm, fparam, reference_id, value):
    if reference_id is None:
        raise ValueError(_t("reference_not_found").format(value))
    fm.Set(fparam, reference_id)


def set_fparam_value(pvcfg, fparam):
    """Set the value on the parameter in the current family type.

    Family type values are resolved from their "family-name : symbol-name" text,
    as the file can not store element ids.

    Returns:
        (bool): True when a value was set; False for parameters driven by a
            formula, values the file leaves empty, and element references other
            than family types and load classifications

    Raises:
        Exception: Revit refuses the value, or the referenced family type is
            not loaded in this family
    """
    fm = revit.doc.FamilyManager

    if fparam.Formula:
        logger.debug("can not set parameter value with formula: %s", pvcfg.name)
        return False

    if not pvcfg.value:
        logger.debug("skipping parameter with no value: %s", pvcfg.name)
        return False

    if fparam.StorageType == DB.StorageType.ElementId:
        if is_family_type_param(fparam):
            set_reference_value(fm, fparam, get_symbol_id(pvcfg.value), pvcfg.value)
        elif is_load_classification(fparam):
            set_reference_value(fm, fparam, get_load_class_id(pvcfg.value), pvcfg.value)
        else:
            return False
    elif fparam.StorageType == DB.StorageType.String:
        fm.Set(fparam, pvcfg.value)
    elif fparam.StorageType == DB.StorageType.Integer:
        if is_yes_no(fparam):
            fm.Set(fparam, 1 if pvcfg.value.lower() == "true" else 0)
        else:
            fm.Set(fparam, int(pvcfg.value))
    elif pvcfg.value.startswith(INTERNAL_VALUE_PREFIX):
        fm.Set(fparam, float(pvcfg.value[len(INTERNAL_VALUE_PREFIX) :]))
    else:
        fm.SetValueString(fparam, pvcfg.value)
    return True


def ensure_param_value(fm, fparam, pcfg, failed_params):
    """Set the formula, or else the default value, and the reporting state.

    Returns:
        (list[str]): the localized steps done or failed, for the report
    """
    steps = []
    if pcfg.formula:
        logger.debug("Setting formula for: %s", pcfg.name)
        try:
            fm.SetFormula(fparam, pcfg.formula)
            steps.append(_t("step_formula"))
        except Exception as formula_ex:
            logger.debug("Failed to set formula on: %s | %s", pcfg.name, formula_ex)
            if any(x in pcfg.formula for x in failed_params):
                steps.append(_t("step_formula_failed_param"))
            else:
                steps.append(_t("step_formula_failed").format(formula_ex))
    elif pcfg.default and not fparam.IsReporting:
        logger.debug("Setting default value for: %s", pcfg.name)
        try:
            if set_fparam_value(
                ParamValueConfig(name=pcfg.name, value=pcfg.default), fparam
            ):
                steps.append(_t("step_default"))
        except Exception as defaultval_ex:
            logger.debug(
                "Failed to set default value for: %s | %s", pcfg.name, defaultval_ex
            )
            steps.append(_t("step_default_failed").format(defaultval_ex))

    if pcfg.isreport and not pcfg.formula and not fparam.IsReporting:
        try:
            fm.MakeReporting(fparam)
            steps.append(_t("step_reporting"))
        except Exception as makereport_ex:
            logger.debug("Failed to make reporting: %s | %s", pcfg.name, makereport_ex)
            steps.append(_t("step_reporting_failed").format(makereport_ex))
    return steps


def find_shared_param_def(guid):
    sparam_file = HOST_APP.app.OpenSharedParameterFile()
    if not sparam_file:
        return None
    for def_grp in sparam_file.Groups:
        if def_grp.Name == SHAREDPARAM_GROUP:
            for sparam_def in def_grp.Definitions:
                if str(sparam_def.GUID) == guid:
                    return sparam_def


def ensure_param(fm, pcfg):
    """Return the family parameter with the configured name, adding it when missing.

    An existing parameter is returned whether or not this Revit version knows the
    type and group the file gives it.

    Returns:
        (tuple[DB.FamilyParameter | None, str]): the parameter, or None when it
            could not be added, and the localized result for the report
    """
    logger.debug("ensuring parameter: %s", pcfg.name)
    logger.debug(
        "%s %s %s %s %s",
        pcfg.bigroup,
        pcfg.bitype,
        pcfg.famcat.Name if pcfg.famcat else None,
        pcfg.isinst,
        pcfg.formula,
    )

    fparam = revit.query.get_family_parameter(pcfg.name, revit.doc)
    if fparam:
        return fparam, _t("result_existing")

    if pcfg.bigroup is None or (pcfg.GUID is None and not pcfg.bitype):
        return None, _t("result_unknown_type")

    try:
        if pcfg.GUID is not None:
            sparam_def = find_shared_param_def(pcfg.GUID)
            if not sparam_def:
                return None, _t("result_shared_missing")
            fparam = fm.AddParameter(sparam_def, pcfg.bigroup, pcfg.isinst)
        else:
            fparam = fm.AddParameter(
                pcfg.name,
                pcfg.bigroup,
                pcfg.famcat if pcfg.famcat else pcfg.bitype,
                pcfg.isinst,
            )
    except Exception as addparam_ex:
        logger.debug("Error creating parameter: %s | %s", pcfg.name, addparam_ex)
        if pcfg.famcat:
            return None, _t("result_failed_nested").format(
                pcfg.famcat.Name, addparam_ex
            )
        return None, _t("result_failed").format(addparam_ex)

    logger.debug("Created: %s", fparam)
    return fparam, _t("result_created")


def ensure_params(fconfig):
    """Add the parameters of the file, then set their formulas and default values.

    Formulas are set once every parameter exists, as they may refer to each other.

    Returns:
        (list[list[str]]): report rows of parameter, result and value steps
    """
    rows = []
    params_with_value = []
    failed_params = []
    fm = revit.doc.FamilyManager
    for pname, popts in (fconfig.get(PARAM_SECTION_NAME) or {}).items():
        if not (pname and popts):
            continue
        pcfg = get_param_config(pname, popts)
        fparam, result = ensure_param(fm, pcfg)
        row = [pname, result, []]
        rows.append(row)
        if not fparam:
            failed_params.append(pname)
        elif pcfg.formula or pcfg.default or pcfg.isreport:
            params_with_value.append((fparam, pcfg, row))

    for fparam, pcfg, row in params_with_value:
        row[2] = ensure_param_value(fm, fparam, pcfg, failed_params)
    return rows


def set_type_values(type_config):
    """Set the values of the current family type.

    Returns:
        (tuple[int, list[str]]): number of values set, and the localized
            problems of the values that were not set
    """
    values_set = 0
    problems = []
    for pvcfg in type_config.param_values:
        logger.debug("setting value for: %s", pvcfg.name)
        fparam = revit.query.get_family_parameter(pvcfg.name, revit.doc)
        if not fparam:
            problems.append(_t("value_missing_param").format(pvcfg.name))
            continue
        if fparam.IsReporting:
            problems.append(_t("value_reporting").format(pvcfg.name))
            continue
        try:
            if set_fparam_value(pvcfg, fparam):
                values_set += 1
        except Exception as value_ex:
            logger.debug("Failed to set %s: %s", pvcfg.name, value_ex)
            problems.append(_t("value_failed").format(pvcfg.name, value_ex))
    return values_set, problems


def find_family_type(type_name):
    """Return the family type of that name, ignoring surrounding spaces."""
    wanted = type_name.strip()
    for family_type in revit.doc.FamilyManager.Types:
        if family_type.Name.strip() == wanted:
            return family_type
    return None


def ensure_types(fconfig):
    """Create the family types of the file that are missing, and set their values.

    Returns:
        (list[list]): report rows of type, result, values set and problems
    """
    rows = []
    fm = revit.doc.FamilyManager
    for tname, topts in (fconfig.get(TYPES_SECTION_NAME) or {}).items():
        logger.debug("ensuring type: %s", tname)
        tcfg = TypeConfig(
            name=tname,
            param_values=[
                ParamValueConfig(name=pname, value=pvalue)
                for pname, pvalue in (topts or {}).items()
            ],
        )
        ftype = find_family_type(tcfg.name)
        result = _t("type_updated")
        if not ftype:
            try:
                ftype = fm.NewType(tcfg.name)
            except Exception as newtype_ex:
                logger.debug("Could not create type %s: %s", tname, newtype_ex)
                rows.append([tname, _t("type_skipped").format(newtype_ex), 0, []])
                continue
            result = _t("type_created")
        fm.CurrentType = ftype
        values_set, problems = set_type_values(tcfg)
        rows.append([tname, result, values_set, problems])
    return rows


def delete_temporary_type(temporary_type, fconfig):
    """Delete the type added for the formulas once the family has other types."""
    fm = revit.doc.FamilyManager
    file_types = fconfig.get(TYPES_SECTION_NAME) or {}
    if fm.Types.Size < 2 or TEMP_TYPENAME in [name.strip() for name in file_types]:
        return
    fm.CurrentType = temporary_type
    fm.DeleteCurrentType()


def recover_sharedparam_defs(sharedparam_def_contents, config_path):
    """Write the stored shared parameter definitions to a temporary file and return its path."""
    temp_defs_filepath = script.get_instance_data_file(
        file_id=get_file_name(config_path), add_cmd_name=True
    )
    revit.files.write_text(temp_defs_filepath, sharedparam_def_contents)
    return temp_defs_filepath


def load_config_file(config_path):
    """Read the file, or alert and exit when it holds no parameters or types."""
    try:
        family_configs = yaml.load_as_dict(config_path)
    except Exception as read_ex:
        logger.debug("Could not read %s: %s", config_path, read_ex)
        forms.alert(_t("unreadable_file"), sub_msg=str(read_ex), exitscript=True)
    if not isinstance(family_configs, dict) or not (
        family_configs.get(PARAM_SECTION_NAME) or family_configs.get(TYPES_SECTION_NAME)
    ):
        forms.alert(_t("empty_file"), exitscript=True)
    return family_configs


def import_configs(family_configs):
    """Apply the configuration in one transaction.

    The current type is kept. A family without types gets a temporary "Default"
    type first, otherwise setting formulas fails; it is deleted again when the
    file adds types.

    Returns:
        (tuple[list, list]): parameter and type report rows
    """
    family_mgr = revit.doc.FamilyManager
    with revit.Transaction(_t("transaction")) as transaction:
        ctype = family_mgr.CurrentType
        temporary_type = None if ctype else family_mgr.NewType(TEMP_TYPENAME)
        param_rows = ensure_params(family_configs)
        type_rows = ensure_types(family_configs)
        if temporary_type:
            delete_temporary_type(temporary_type, family_configs)
        else:
            family_mgr.CurrentType = ctype
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)
    return param_rows, type_rows


def join_steps(steps):
    return "; ".join(escape_for_output(step) for step in steps)


def print_report(param_rows, type_rows):
    if param_rows:
        output.print_table(
            [
                [escape_for_output(name), escape_for_output(result), join_steps(steps)]
                for name, result, steps in param_rows
            ],
            title=_t("params_title"),
            columns=[
                _t("column_parameter"),
                _t("column_result"),
                _t("column_value"),
            ],
        )
    if type_rows:
        output.print_table(
            [
                [
                    escape_for_output(name),
                    escape_for_output(result),
                    values_set,
                    join_steps(problems),
                ]
                for name, result, values_set, problems in type_rows
            ],
            title=_t("types_title"),
            columns=[
                _t("column_type"),
                _t("column_result"),
                _t("column_values_set"),
                _t("column_values_not_set"),
            ],
        )


def main():
    forms.check_familydoc(exitscript=True)
    config_path = forms.pick_file(file_ext="yaml", title=_t("pick_title"))
    if not config_path:
        script.exit()

    family_configs = load_config_file(config_path)
    logger.debug(family_configs)

    existing_sharedparam_file = HOST_APP.app.SharedParametersFilename
    try:
        if SHAREDPARAM_DEF in family_configs:
            HOST_APP.app.SharedParametersFilename = recover_sharedparam_defs(
                family_configs[SHAREDPARAM_DEF] or "", config_path
            )
        param_rows, type_rows = import_configs(family_configs)
    except Exception:
        logger.exception("Importing the family configuration failed.")
        script.exit()
    finally:
        HOST_APP.app.SharedParametersFilename = existing_sharedparam_file

    print_report(param_rows, type_rows)


if __name__ == "__main__":
    main()
