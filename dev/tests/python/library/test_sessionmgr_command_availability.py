"""Host-free regression tests for pairing session commands with their context.

PB-226: ``sessionmgr.find_all_commands`` looked for availability types named
``<command>-avail`` while the C# assembly builder emits ``<command>_avail``,
so no command found its availability type and pyRevit Search listed
context-limited buttons in every selection state.

The tests run the real ``find_all_commands`` and ``PyRevitExternalCommandType``
from ``sessionmgr.py`` with the real ``CMD_AVAIL_NAME_POSTFIX`` against fake
assembly types named with the suffix read from the C# generator source.
"""

import ast
from pathlib import Path
import re
from types import SimpleNamespace
import unittest

import pytest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

REPO_ROOT = Path(__file__).resolve().parents[4]
SESSIONMGR = REPO_ROOT / "pyrevitlib/pyrevit/loader/sessionmgr.py"
RUNTIME = REPO_ROOT / "pyrevitlib/pyrevit/runtime/__init__.py"
COMMAND_TYPE_GENERATOR = (
    REPO_ROOT
    / "dev/pyRevitLoader/pyRevitAssemblyBuilder/AssemblyMaker/CommandTypeGenerator.cs"
)
RUNTIME_NAMESPACE = "PyRevitLabs.PyRevit.Runtime"


def _builder_avail_suffix():
    source = COMMAND_TYPE_GENERATOR.read_text(encoding="utf-8")
    match = re.search(
        r"public class \{safeClassName\}(\w+) : ScriptCommandExtendedAvail", source
    )
    return match.group(1)


def _runtime_avail_postfix():
    tree = ast.parse(RUNTIME.read_text(encoding="utf-8"))
    for node in tree.body:
        if isinstance(node, ast.Assign) and [
            getattr(target, "id", None) for target in node.targets
        ] == ["CMD_AVAIL_NAME_POSTFIX"]:
            return ast.literal_eval(node.value)
    raise AssertionError("CMD_AVAIL_NAME_POSTFIX not found in runtime/__init__.py")


class _FakeType(object):
    def __init__(self, name, bases=(), factory=object):
        self.Name = name
        self.FullName = name
        self._bases = bases
        self._factory = factory

    def IsSubclassOf(self, base):  # noqa: N802
        return base in self._bases


class _FakeAvailability(object):
    def __init__(self, categories):
        self._categories = set(categories)

    def IsCommandAvailable(self, uiapp, category_set):  # noqa: N802
        return bool(self._categories & set(category_set))


class _FakeAssembly(object):
    def __init__(self, types):
        self._types = types

    def GetTypes(self):  # noqa: N802
        return list(self._types)


EXECUTOR_TYPE = _FakeType(RUNTIME_NAMESPACE + ".ScriptCommand")


def _load_sessionmgr(assembly_types):
    tree = ast.parse(SESSIONMGR.read_text(encoding="utf-8"))
    nodes = [
        node
        for node in tree.body
        if (
            isinstance(node, (ast.ClassDef, ast.FunctionDef))
            and node.name in ("PyRevitExternalCommandType", "find_all_commands")
        )
        or (
            isinstance(node, ast.Assign)
            and [getattr(target, "id", None) for target in node.targets]
            == ["pyrevit_extcmdtype_cache"]
        )
    ]
    namespace = {
        "framework": SimpleNamespace(
            System=SimpleNamespace(
                Activator=SimpleNamespace(CreateInstance=lambda t: t._factory())
            )
        ),
        "sessioninfo": SimpleNamespace(
            get_loaded_pyrevit_assemblies=lambda: ["agenttest"]
        ),
        "assmutils": SimpleNamespace(
            find_loaded_asm=lambda name: [_FakeAssembly(assembly_types)]
        ),
        "runtime": SimpleNamespace(
            CMD_AVAIL_NAME_POSTFIX=_runtime_avail_postfix(),
            RUNTIME_NAMESPACE=RUNTIME_NAMESPACE,
            CMD_EXECUTOR_TYPE=EXECUTOR_TYPE,
        ),
        "HOST_APP": SimpleNamespace(uidoc=object(), uiapp=object()),
    }
    exec(
        compile(ast.Module(body=nodes, type_ignores=[]), str(SESSIONMGR), "exec"),
        namespace,
    )
    return namespace["find_all_commands"]


def _command(name):
    return _FakeType(name, bases=(EXECUTOR_TYPE,))


def _availability(command_name, categories):
    return _FakeType(
        command_name + _builder_avail_suffix(),
        factory=lambda: _FakeAvailability(categories),
    )


WALLS_ONLY = "agenttest_agenttest_testpanel_wallsonly"
NO_CONTEXT = "agenttest_agenttest_testpanel_anytime"
NAMED_AVAIL = "agenttest_agenttest_testpanel_check_avail"


@pytest.mark.regression
class FindAllCommandsAvailabilityTests(unittest.TestCase):
    """PB-226: commands follow their bundle ``context`` in the current selection."""

    def setUp(self):
        self.find_all_commands = _load_sessionmgr(
            [
                _command(WALLS_ONLY),
                _availability(WALLS_ONLY, {"Walls"}),
                _command(NO_CONTEXT),
                _command(NAMED_AVAIL),
                _availability(NAMED_AVAIL, {"Columns"}),
            ]
        )

    def _names(self, category_set):
        return sorted(
            command.extcmd_type.Name
            for command in self.find_all_commands(
                category_set=category_set, cache=False
            )
        )

    def test_context_command_is_listed_when_selection_matches(self):
        self.assertEqual(sorted([NO_CONTEXT, WALLS_ONLY]), self._names({"Walls"}))

    def test_context_command_is_hidden_when_selection_does_not_match(self):
        self.assertEqual(sorted([NAMED_AVAIL, NO_CONTEXT]), self._names({"Columns"}))

    def test_every_command_listed_without_category_set(self):
        self.assertEqual(
            sorted([NAMED_AVAIL, NO_CONTEXT, WALLS_ONLY]), self._names(None)
        )

    def test_command_named_like_the_suffix_keeps_its_own_availability(self):
        """A bundle whose name ends in "avail" is a command, not an availability type."""
        commands = {
            command.extcmd_type.Name: command
            for command in self.find_all_commands(cache=False)
        }
        self.assertEqual(
            NAMED_AVAIL + _builder_avail_suffix(),
            commands[NAMED_AVAIL]._extcmd_availtype.Name,
        )


if __name__ == "__main__":
    unittest.main()
