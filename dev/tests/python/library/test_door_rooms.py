"""Check revit.query reads a door's rooms on every engine (regression for #4426)."""

import ast
from pathlib import Path
import types
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/revit/db/query.py"
PHASES = {1: "Existing", 2: "New Construction"}


class _Door:
    """A door as CPython exposes it.

    ``FromRoom`` and ``ToRoom`` each exist with and without a phase. pythonnet
    resolves the name to the one without, which is None for a door that has no
    room in the last phase, so only the accessors take a phase.
    """

    FromRoom = None
    ToRoom = None

    def __init__(self, phase_id, from_rooms=None, to_rooms=None):
        self.CreatedPhaseId = phase_id
        self.Document = types.SimpleNamespace(GetElement=PHASES.get)
        self._from_rooms = from_rooms or {}
        self._to_rooms = to_rooms or {}

    def get_FromRoom(self, phase):
        return self._from_rooms.get(phase)

    def get_ToRoom(self, phase):
        return self._to_rooms.get(phase)


def _load_query(doors):
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    functions = [
        node
        for node in tree.body
        if isinstance(node, ast.FunctionDef)
        and node.name in ("get_door_rooms", "get_doors")
    ]
    namespace = {
        "DB": types.SimpleNamespace(
            BuiltInCategory=types.SimpleNamespace(OST_Doors="doors")
        ),
        "DOCS": types.SimpleNamespace(doc=object()),
        "get_elements_by_categories": lambda categories, elements, doc: doors,
    }
    exec(
        compile(ast.Module(body=functions, type_ignores=[]), str(SCRIPT), "exec"),
        namespace,
    )
    return types.SimpleNamespace(**namespace)


@pytest.mark.regression
class DoorRoomsTests(unittest.TestCase):
    """Rooms are read for the phase the door was created in."""

    def setUp(self):
        """Create two rooms and doors that connect them in different phases."""
        self.kitchen = types.SimpleNamespace(Id=10)
        self.hall = types.SimpleNamespace(Id=20)
        self.inner = _Door(
            2,
            from_rooms={"Existing": self.hall, "New Construction": self.kitchen},
            to_rooms={"Existing": self.kitchen, "New Construction": self.hall},
        )
        self.entrance = _Door(1, to_rooms={"Existing": self.hall})
        self.outside = _Door(1)
        self.doors = [self.inner, self.entrance, self.outside]
        self.query = _load_query(self.doors)

    def test_rooms_come_from_the_phase_the_door_was_created_in(self):
        """Return the from and to rooms of the creation phase, in that order."""
        self.assertEqual(
            (self.kitchen, self.hall), self.query.get_door_rooms(self.inner)
        )

    def test_a_side_without_a_room_is_none(self):
        """Return None for a side that opens to no room."""
        self.assertEqual((None, self.hall), self.query.get_door_rooms(self.entrance))
        self.assertEqual((None, None), self.query.get_door_rooms(self.outside))

    def test_doors_are_filtered_by_room(self):
        """Find the doors on either side of a room."""
        self.assertEqual([self.inner], self.query.get_doors(room_id=10))
        self.assertEqual([self.inner, self.entrance], self.query.get_doors(room_id=20))

    def test_all_doors_are_returned_without_a_room(self):
        """Return every door when no room is given."""
        self.assertEqual(self.doors, self.query.get_doors())


if __name__ == "__main__":
    unittest.main()
