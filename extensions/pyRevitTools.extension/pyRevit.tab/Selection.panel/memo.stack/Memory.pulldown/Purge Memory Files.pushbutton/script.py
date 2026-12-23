# -*- coding: utf-8 -*-
"""Delete the selection memory files of every document of this Revit version."""

import os
import os.path as op

from pyrevit import forms, script

import selectionmemory

logger = script.get_logger()
output = script.get_output()


def remove_files(paths):
    removed = []
    for path in paths:
        try:
            os.remove(path)
        except OSError:
            logger.exception("{} could not be removed.".format(path))
        else:
            removed.append(op.basename(path))
    return removed


def main():
    memory_files = selectionmemory.all_memory_files()
    if not memory_files:
        forms.alert(selectionmemory.text("purge_nothing"), exitscript=True)
    removed = remove_files(memory_files)
    output.print_md(selectionmemory.text("purge_done").format(len(removed)))
    for file_name in removed:
        output.print_md("- `{}`".format(file_name))


if __name__ == "__main__":
    main()
