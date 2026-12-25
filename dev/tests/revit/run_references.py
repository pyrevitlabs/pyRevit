"""Journal entry point for #4544: assembly references by name in a ``pyrevit run`` Revit.

Run with ``pyrevit run <absolute-script-path> --revit=<year> --purge``, adding ``--clone=<clone>``
to test a clone that is not attached. The execution log ends with ``PASSED`` or ``FAILED``.

Important:
    Nothing here may import ``pyrevit``, which adds the binary folders to ``sys.path`` itself.
"""

import clr

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "Integration"

ASSEMBLY_NAMES = ("pyRevitLabs.PyRevit", "pyRevitAssemblyBuilder")


def run():
    """Reference one assembly from each folder the runner loads, by name."""
    failures = 0
    for name in ASSEMBLY_NAMES:
        try:
            clr.AddReference(name)
            print("OK {}".format(name))
        except Exception as error:
            failures += 1
            print("ERROR {}: {}".format(name, error))
    print("FAILED" if failures else "PASSED")


if __name__ == "__main__":
    run()
