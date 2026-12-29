# -*- coding: utf-8 -*-
"""Export parameters and types of the open family to a family configuration file.

The family configuration file is a YAML file that Import Family Config reads back
into another family. It holds the definition of the picked parameters and,
depending on the user's answers, the values of every family type or the current
values as defaults. Shared parameters carry their GUID, and the text of a shared
parameter file with their definitions is stored under ``xref_sharedparams``.

The structure of this config file is as shown below:

Parameters are written in the order of the Family Types dialog.

parameters:
    <parameter-name>:
        type: <Autodesk.Revit.DB.ParameterType> or
        <Autodesk.Revit.DB.SpecTypeId TypeId> (2023+)
        group: <Autodesk.Revit.DB.BuiltInParameterGroup> or
        <Autodesk.Revit.DB.GroupTypeId TypeId> (2023+)
        instance: <true|false>
        reporting: <true|false>
        formula: <str>
        default: <str>
        category: <BuiltInCategory name of a family type parameter>
        GUID: <GUID of a shared parameter>
types:
    <type-name>:
        <parameter-name>: <value>
        <parameter-name>: <value>
        ...
xref_sharedparams: <shared parameter file text>

Values of measured parameters, such as lengths, are written as
``internal:<number>`` in Revit's internal units, so they do not depend on the
units or decimal separator of the family that wrote them. Import also reads a
value string in the family's units.


Example:
parameters:
    Shelf Height (Upper):
        type: Length or autodesk.spec.aec:length-2.0.0 (2023+)
        group: PG_GEOMETRY or autodesk.parameter.group:dimensions-1.0.0 (2023+)
        instance: false
types:
    24D"x36H":
        Shelf Height (Upper): internal:3.0

Note: If a parameter is in the revit file and the yaml file,
but shared in one and family in the other, after import,
the parameter won't change. So if it was shared in the revit file,
but family in the yaml file, it will remain shared.
"""
# pylint: disable=import-error,invalid-name,broad-except

from collections import OrderedDict

from pyrevit import forms, script
from pyrevit import HOST_APP
from pyrevit import revit, DB
from pyrevit.coreutils import applocales, escape_for_output, get_file_name, yaml

from Autodesk.Revit import Exceptions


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

FAMILY_SYMBOL_FORMAT = "{} : {}"
ELECTRICAL_LOAD_CLASS_FORMAT = "ELECTRICAL_LOAD_CLASS : {}"
INTERNAL_VALUE_FORMAT = "internal:{!r}"


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def is_yes_no(fparam):
    if HOST_APP.is_newer_than(2022):
        return fparam.Definition.GetDataType() == DB.SpecTypeId.Boolean.YesNo
    return fparam.Definition.ParameterType == DB.ParameterType.YesNo


def is_family_type(fparam):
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


def get_symbol_name(symbol_id):
    """Return the referenced family type as Revit shows it, "family-name : type-name"."""
    symbol = revit.doc.GetElement(symbol_id)
    if isinstance(symbol, DB.FamilySymbol):
        return FAMILY_SYMBOL_FORMAT.format(
            revit.query.get_name(symbol.Family), revit.query.get_name(symbol)
        )


def get_load_class_name(load_class_id):
    load_class = revit.doc.GetElement(load_class_id)
    if load_class:
        return ELECTRICAL_LOAD_CLASS_FORMAT.format(load_class.Name)


def get_param_typevalue(ftype, fparam):
    """Return the value of the parameter in the family type, as the file stores it.

    Parameters that reference other elements are stored by name, not by element
    id, since the same element will most probably have a different id in another
    document. Yes/No values are stored as "true" or "false", integers as numbers
    and measured values in internal units.
    """
    if fparam.StorageType == DB.StorageType.ElementId:
        if is_family_type(fparam):
            return get_symbol_name(ftype.AsElementId(fparam))
        if is_load_classification(fparam):
            return get_load_class_name(ftype.AsElementId(fparam))
        return None
    if fparam.StorageType == DB.StorageType.String:
        return ftype.AsString(fparam)
    if fparam.StorageType == DB.StorageType.Integer:
        if is_yes_no(fparam):
            return "true" if ftype.AsInteger(fparam) == 1 else "false"
        return ftype.AsInteger(fparam)
    value = ftype.AsDouble(fparam)
    return None if value is None else INTERNAL_VALUE_FORMAT.format(value)


def include_type_configs(cfgs_dict, fparams):
    for ftype in revit.doc.FamilyManager.Types:
        cfgs_dict[TYPES_SECTION_NAME][ftype.Name] = OrderedDict(
            (fparam.Definition.Name, get_param_typevalue(ftype, fparam))
            for fparam in fparams
        )


def add_default_values(cfgs_dict, fparams):
    current_type = revit.doc.FamilyManager.CurrentType
    for fparam in fparams:
        fparam_value = get_param_typevalue(current_type, fparam)
        if fparam_value not in (None, ""):
            param_config = cfgs_dict[PARAM_SECTION_NAME][fparam.Definition.Name]
            param_config[PARAM_SECTION_DEFAULT] = fparam_value


def get_famtype_famcat(fparam):
    """Return the BuiltInCategory name of a family type parameter's category.

    The name is the same in every Revit language. Before Revit 2023 the API does
    not tell which category a family type parameter is for, so the category comes
    from the nested type the current family type points to, and is None when that
    value is empty.
    """
    if HOST_APP.is_newer_than(2022):
        return str(DB.Category.GetBuiltInCategory(fparam.Definition.GetDataType()))
    current_type = revit.doc.FamilyManager.CurrentType
    famtype = revit.doc.GetElement(current_type.AsElementId(fparam))
    if not famtype:
        return None
    builtin_category = revit.query.get_builtincategory(famtype.Category)
    return str(builtin_category) if builtin_category else None


def get_param_config(fparam):
    if HOST_APP.is_newer_than(2022):
        fparam_type = fparam.Definition.GetDataType().TypeId
        fparam_group = fparam.Definition.GetGroupTypeId().TypeId
    else:
        fparam_type = str(fparam.Definition.ParameterType)
        fparam_group = str(fparam.Definition.ParameterGroup)

    param_config = OrderedDict(
        [
            (PARAM_SECTION_TYPE, fparam_type),
            (PARAM_SECTION_GROUP, fparam_group),
            (PARAM_SECTION_INST, fparam.IsInstance),
            (PARAM_SECTION_REPORT, fparam.IsReporting),
            (PARAM_SECTION_FORMULA, fparam.Formula),
        ]
    )
    if fparam.IsShared:
        param_config[PARAM_SECTION_GUID] = fparam.GUID
    if is_family_type(fparam):
        category_name = get_famtype_famcat(fparam)
        if category_name:
            param_config[PARAM_SECTION_CAT] = category_name
    return param_config


def in_family_order(fparams):
    """Return the given parameters in the order of the Family Types dialog."""
    names = {fparam.Definition.Name for fparam in fparams}
    return [
        fparam
        for fparam in revit.doc.FamilyManager.GetParameters()
        if fparam.Definition.Name in names
    ]


def read_configs(fparams, include_types=False, include_defaults=False):
    """Read the definitions and values of the given family parameters.

    Returns:
        (tuple[dict, list[DB.FamilyParameter]]): the configuration to write,
            and the shared parameters among the given ones
    """
    cfgs_dict = OrderedDict(
        [
            (PARAM_SECTION_NAME, OrderedDict()),
            (TYPES_SECTION_NAME, OrderedDict()),
            (SHAREDPARAM_DEF, ""),
        ]
    )
    ordered_params = in_family_order(fparams)
    shared_params = []
    for fparam in ordered_params:
        cfgs_dict[PARAM_SECTION_NAME][fparam.Definition.Name] = get_param_config(fparam)
        if fparam.IsShared:
            shared_params.append(fparam)

    if include_types:
        include_type_configs(cfgs_dict, ordered_params)
    elif include_defaults:
        add_default_values(cfgs_dict, ordered_params)

    return cfgs_dict, shared_params


def store_sharedparam_def(shared_params):
    """Create the definitions of the shared parameters in the open shared parameter file."""
    sparam_file = HOST_APP.app.OpenSharedParameterFile()
    exported_sparams_grp = sparam_file.Groups.Create(SHAREDPARAM_GROUP)
    for sparam in shared_params:
        if HOST_APP.is_newer_than(2022):  # ParameterType deprecated in 2023
            param_type = sparam.Definition.GetDataType()
        else:
            param_type = sparam.Definition.ParameterType
        sparamdef_create_options = DB.ExternalDefinitionCreationOptions(
            sparam.Definition.Name, param_type
        )
        sparamdef_create_options.GUID = sparam.GUID
        try:
            exported_sparams_grp.Definitions.Create(sparamdef_create_options)
        except Exceptions.ArgumentException:
            forms.alert(
                _t("duplicate_guid"),
                sub_msg=_t("duplicate_guid_detail").format(sparam.Definition.Name),
            )


def get_shared_param_def_contents(shared_params, config_path):
    """Return the text of a shared parameter file that defines the shared parameters.

    Revit writes the file: the Revit shared parameter file setting points to a
    temporary file while the definitions are created.

    Important:
        The user's shared parameter file setting is restored even when creating
        a definition fails.
    """
    temp_defs_filepath = script.get_instance_data_file(
        file_id=get_file_name(config_path), add_cmd_name=True
    )
    open(temp_defs_filepath, "wb").close()
    existing_sharedparam_file = HOST_APP.app.SharedParametersFilename
    HOST_APP.app.SharedParametersFilename = temp_defs_filepath
    try:
        store_sharedparam_def(shared_params)
    finally:
        HOST_APP.app.SharedParametersFilename = existing_sharedparam_file
    return revit.files.read_text(temp_defs_filepath)


def ask_value_options():
    """Ask what values to write.

    Returns:
        (tuple[bool, bool]): include every family type, include the current
            values as defaults
    """
    if forms.alert(_t("ask_types"), yes=True, no=True):
        return True, False
    include_defaults = forms.alert(_t("ask_defaults"), yes=True, no=True)
    return False, bool(include_defaults)


def print_summary(config_path, family_configs, shared_params, include_types):
    if include_types:
        values_text = _t("summary_types").format(
            len(family_configs[TYPES_SECTION_NAME])
        )
    elif any(
        PARAM_SECTION_DEFAULT in param_config
        for param_config in family_configs[PARAM_SECTION_NAME].values()
    ):
        values_text = _t("summary_defaults")
    else:
        values_text = _t("summary_no_values")
    output.print_md(
        _t("summary").format(
            len(family_configs[PARAM_SECTION_NAME]),
            len(shared_params),
            values_text,
            escape_for_output(config_path).replace("\\", "&#92;"),
        )
    )


def main():
    forms.check_familydoc(exitscript=True)

    config_path = forms.save_file(file_ext="yaml", title=_t("save_title"))
    if not config_path:
        script.exit()

    family_params = forms.select_family_parameters(
        revit.doc, title=_t("select_title"), button_name=_t("select_button")
    )
    if not family_params:
        script.exit()

    include_types, include_defaults = ask_value_options()
    family_configs, shared_params = read_configs(
        family_params, include_types=include_types, include_defaults=include_defaults
    )
    logger.debug(family_configs)

    if shared_params:
        family_configs[SHAREDPARAM_DEF] = get_shared_param_def_contents(
            shared_params, config_path
        )

    yaml.dump_dict(family_configs, config_path)
    print_summary(config_path, family_configs, shared_params, include_types)


if __name__ == "__main__":
    main()
