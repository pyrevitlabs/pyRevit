"""Wrapper for YamlDotNet."""

from collections import OrderedDict
import io

from pyrevit.framework import StringReader, KeyValuePair, List, Dictionary, System
from pyrevit.labs import libyaml
from pyrevit.compat import PY3, PY2, IRONPY


def _convert_yamldotnet_to_dict(ynode, level=0):
    if isinstance(ynode, libyaml.RepresentationModel.YamlMappingNode):
        d = OrderedDict()
        for child in ynode.Children:
            if isinstance(
                child,
                KeyValuePair[
                    libyaml.RepresentationModel.YamlNode,
                    libyaml.RepresentationModel.YamlNode,
                ],
            ):
                d[child.Key.Value] = _convert_yamldotnet_to_dict(
                    child.Value, level=level + 1
                )
        return d
    elif isinstance(ynode, libyaml.RepresentationModel.YamlSequenceNode):
        v = []
        for child in ynode.Children:
            v.append(_convert_yamldotnet_to_dict(child, level=level + 1))
        return v
    elif isinstance(ynode, libyaml.RepresentationModel.YamlScalarNode):
        return ynode.Value


def _convert_to_dotnet(value):
    """Convert Python dicts, lists and ints into .NET values YamlDotNet can serialize.

    IronPython hands its own dicts and lists to .NET as .NET collections. CPython does not:
    a dict reaches YamlDotNet as a Python object, and an int as a reference to one,
    as a key or as a value.
    """
    if isinstance(value, dict):
        mapping = Dictionary[System.Object, System.Object]()
        for key, item in value.items():
            mapping[_convert_to_dotnet(key)] = _convert_to_dotnet(item)
        return mapping
    if isinstance(value, (list, tuple)):
        sequence = List[System.Object]()
        for item in value:
            sequence.Add(_convert_to_dotnet(item))
        return sequence
    if isinstance(value, int) and not isinstance(value, bool):
        return System.Int64(value)
    return value


def load(yaml_file):
    """Load Yaml file into YamlDotNet object.

    Args:
        yaml_file (str): file path to yaml file

    Returns:
        (YamlDotNet.RepresentationModel.YamlMappingNode): yaml node
    """
    if PY3:
        with open(yaml_file, "r", encoding="utf8") as yamlfile:
            yamlstr = libyaml.RepresentationModel.YamlStream()
            yamldata = yamlfile.read()
            yamlstr.Load(StringReader(yamldata))
            if yamlstr.Documents.Count >= 1:
                return yamlstr.Documents[0].RootNode
    else:
        with open(yaml_file, "r") as yamlfile:
            yamlstr = libyaml.RepresentationModel.YamlStream()
            yamldata = yamlfile.read().decode("utf-8")
            yamlstr.Load(StringReader(yamldata))
            if yamlstr.Documents.Count >= 1:
                return yamlstr.Documents[0].RootNode


def load_as_dict(yaml_file):
    """Load Yaml file into python dict object.

    Args:
        yaml_file (str): file path to yaml file

    Returns:
        (dict[str, Any]): dictionary representing yaml data
    """
    return _convert_yamldotnet_to_dict(load(yaml_file))


def dump_dict(dict_object, yaml_file):
    """Save YamlDotNet object to Yaml file.

    Args:
        dict_object (dict): dict object to be serialized into yaml
        yaml_file (str): file path to yaml file
    """
    ybuilder = libyaml.Serialization.SerializerBuilder().Build()
    graph = dict_object if IRONPY else _convert_to_dotnet(dict_object)
    serialized_yaml = ybuilder.Serialize(graph)
    with io.open(yaml_file, "w", encoding="utf-8", newline="") as yamlfile:
        yamlfile.write(serialized_yaml.replace("\r\n", "\n"))
