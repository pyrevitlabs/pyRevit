# -*- coding: utf-8 -*-
"""Translate family parameter type and group names between Revit generations.

Revit 2022 and earlier name types and groups as `ParameterType` and
`BuiltInParameterGroup` members; Revit 2023 and later identify them with
ForgeTypeId strings. The two are matched through the member names of
`SpecTypeId` and `GroupTypeId`, with aliases where Revit's names differ. Revit
2021 has no `GroupTypeId` and no `SpecTypeId` members for text, integer, yes/no
and reference types, so there the name is read from the id itself.

Every `ids` argument maps a normalized member name to its ForgeTypeId string.
"""

SPEC_ALIASES = {
    "DisplacementDeflection": "Displacement",
    "ElectricalApparentPower": "ApparentPower",
    "ElectricalCableTraySize": "CableTraySize",
    "ElectricalConduitSize": "ConduitSize",
    "ElectricalCurrent": "Current",
    "ElectricalDemandFactor": "DemandFactor",
    "ElectricalEfficacy": "Efficacy",
    "ElectricalIlluminance": "Illuminance",
    "ElectricalLuminance": "Luminance",
    "ElectricalLuminousFlux": "LuminousFlux",
    "ElectricalLuminousIntensity": "LuminousIntensity",
    "ElectricalWattage": "Wattage",
    "ForceLengthPerAngle": "RotationalPointSpringCoefficient",
    "ForcePerLength": "PointSpringCoefficient",
    "LinearForceLengthPerAngle": "RotationalLineSpringCoefficient",
    "LinearForcePerLength": "LineSpringCoefficient",
    "AreaForcePerLength": "AreaSpringCoefficient",
    "HVACAirflow": "AirFlow",
    "HVACAirflowDensity": "AirFlowDensity",
    "HVACAirflowDividedByCoolingLoad": "AirFlowDividedByCoolingLoad",
    "HVACAirflowDividedByVolume": "AirFlowDividedByVolume",
    "HVACAreaDividedByCoolingLoad": "AreaDividedByCoolingLoad",
    "HVACAreaDividedByHeatingLoad": "AreaDividedByHeatingLoad",
    "HVACCoefficientOfHeatTransfer": "HeatTransferCoefficient",
    "HVACCoolingLoad": "CoolingLoad",
    "HVACCoolingLoadDividedByArea": "CoolingLoadDividedByArea",
    "HVACCoolingLoadDividedByVolume": "CoolingLoadDividedByVolume",
    "HVACCrossSection": "CrossSection",
    "HVACDuctInsulationThickness": "DuctInsulationThickness",
    "HVACDuctLiningThickness": "DuctLiningThickness",
    "HVACDuctSize": "DuctSize",
    "HVACFactor": "Factor",
    "HVACHeatGain": "HeatGain",
    "HVACHeatingLoad": "HeatingLoad",
    "HVACHeatingLoadDividedByArea": "HeatingLoadDividedByArea",
    "HVACHeatingLoadDividedByVolume": "HeatingLoadDividedByVolume",
    "HVACPermeability": "Permeability",
    "HVACSpecificHeat": "SpecificHeat",
    "HVACSpecificHeatOfVaporization": "SpecificHeatOfVaporization",
    "HVACThermalConductivity": "ThermalConductivity",
    "HVACThermalMass": "ThermalMass",
    "HVACThermalResistance": "ThermalResistance",
    "PipeMass": "PipingMass",
    "PipingFlow": "Flow",
    "SurfaceArea": "SurfaceAreaPerUnitLength",
    "ThermalExpansion": "ThermalExpansionCoefficient",
    "TimeInterval": "Time",
    "WireSize": "WireDiameter",
}

GROUP_ALIASES = {
    "PG_CURTAIN_GRID_1": "CurtainGridn1",
    "PG_CURTAIN_GRID_2": "CurtainGridn2",
    "PG_CURTAIN_MULLION_1": "CurtainMullionn1",
    "PG_CURTAIN_MULLION_2": "CurtainMullionn2",
    "PG_PROFILE_1": "Profilen1",
    "PG_PROFILE_2": "Profilen2",
    "PG_TERMINTATION": "Termination",
}

ID_NAME_ALIASES = {
    "dimensions": "Geometry",
    "spec.bool": "YesNo",
    "spec.int64": "Integer",
    "spec.string": "Text",
}

GROUP_PREFIX = "PG_"


def normalize(member_name):
    """Return the form in which member and legacy names are compared."""
    return member_name.replace("_", "").lower()


def is_forge_id(value):
    """Tell a ForgeTypeId string from a legacy enum member name."""
    return ":" in value


def _without_version(type_id):
    return type_id.rsplit("-", 1)[0]


def spec_id(parameter_type_name, ids):
    """Return the ForgeTypeId string of a `ParameterType` name, or None."""
    member = SPEC_ALIASES.get(parameter_type_name, parameter_type_name)
    return ids.get(normalize(member))


def group_id(builtin_group_name, ids):
    """Return the ForgeTypeId string of a `BuiltInParameterGroup` name, or None."""
    member = builtin_group_name
    if member.startswith(GROUP_PREFIX):
        member = member[len(GROUP_PREFIX) :]
    member = GROUP_ALIASES.get(builtin_group_name, member)
    return ids.get(normalize(member))


def _ids_named_by(type_id):
    name = _without_version(type_id).rsplit(":", 1)[-1]
    return {normalize(ID_NAME_ALIASES.get(name, name)): type_id}


def legacy_name(type_id, legacy_names, ids, to_id):
    """Return the legacy name that stands for a ForgeTypeId string, or None.

    Ids are compared without their version suffix, which differs between Revit
    releases.

    Args:
        type_id (str): ForgeTypeId string read from the file.
        legacy_names (list[str]): the enum member names this Revit knows.
        ids (dict[str, str]): normalized member name to ForgeTypeId string.
        to_id (callable): `spec_id` or `group_id`.
    """
    wanted = _without_version(type_id)
    for candidates in (ids, _ids_named_by(type_id)):
        for name in legacy_names:
            found = to_id(name, candidates)
            if found and _without_version(found) == wanted:
                return name
    return None
