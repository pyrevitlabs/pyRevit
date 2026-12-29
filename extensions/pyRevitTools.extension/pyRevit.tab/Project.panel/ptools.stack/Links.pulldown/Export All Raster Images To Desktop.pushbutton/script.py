# -*- coding: utf-8 -*-
"""Export every raster image of the model and add the file size to its type name."""

import math
import os.path as op
import re

from System.Drawing.Imaging import ImageFormat

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import Timer, applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")
SIZE_UNITS = ("B", "KB", "MB", "GB", "TB", "PB", "EB", "ZB", "YB")
UMLAUT_REPLACEMENTS = [
    ("ü", "ue"),
    ("Ü", "Ue"),
    ("ö", "oe"),
    ("Ö", "Oe"),
    ("ä", "ae"),
    ("Ä", "Ae"),
    ("ß", "ss"),
]


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def format_file_size(size_bytes):
    if size_bytes == 0:
        return "0B"
    exponent = int(math.floor(math.log(size_bytes, 1024)))
    size = round(size_bytes / math.pow(1024, exponent), 2)
    return "{}{}".format(size, SIZE_UNITS[exponent])


def to_ascii_name(text):
    for umlaut, replacement in UMLAUT_REPLACEMENTS:
        text = text.replace(umlaut, replacement)
    text = re.sub(r"[^a-zA-Z0-9_\-]", "_", text)
    text = re.sub(r"_+", "_", text)
    return re.sub(r"(-_|_-)", "-", text)


def size_tagged_name(file_name, size_label):
    stem, extension = file_name.rsplit(".", 1)
    return "{}.{}.{}".format(to_ascii_name(stem), size_label, extension)


def unique_png_name(image_type, folder, used_names):
    """Return a PNG file name that neither the folder nor this run has taken.

    Pages of one PDF share their source file name, so they carry the page number.
    """
    stem, extension = op.splitext(op.basename(image_type.Path))
    if extension.lower() == ".pdf":
        stem = "{}_p{}".format(stem, image_type.PageNumber)
    name = stem + ".png"
    counter = 2
    while name.lower() in used_names or op.exists(op.join(folder, name)):
        name = "{}_{}.png".format(stem, counter)
        counter += 1
    used_names.add(name.lower())
    return name


def export_image(image_type, folder, used_names):
    """Save the image of an image type as PNG and rename the type after the file.

    Returns the file name and the file size label.
    """
    file_name = unique_png_name(image_type, folder, used_names)
    file_path = op.join(folder, file_name)
    image_type.GetImage().Save(file_path, ImageFormat.Png)
    size_label = format_file_size(op.getsize(file_path))
    image_type.Name = size_tagged_name(file_name, size_label)
    return file_name, size_label


def main():
    image_types = [
        image_type
        for image_type in revit.query.get_types_by_class(DB.ImageType, doc=revit.doc)
        if image_type.Path
    ]
    if not image_types:
        forms.alert(_t("no_images"), exitscript=True)

    folder = forms.pick_folder(title=_t("pick_folder_title"))
    if not folder:
        script.exit()

    timer = Timer()
    rows = []
    used_names = set()
    with revit.Transaction(_t("transaction_rename")):
        for image_type in image_types:
            try:
                file_name, size_label = export_image(image_type, folder, used_names)
            except Exception:
                logger.exception(
                    "Exporting image type {} failed.".format(image_type.Id)
                )
                continue
            rows.append(
                [
                    escape_for_output(file_name),
                    size_label,
                    escape_for_output(revit.query.get_name(image_type)),
                ]
            )

    if rows:
        output.print_table(
            rows,
            title=_t("table_title"),
            columns=[_t("column_file"), _t("column_size"), _t("column_type_name")],
        )
    output.print_md(
        _t("summary").format(
            len(rows), escape_for_output(folder), round(timer.get_time(), 1)
        )
    )


if __name__ == "__main__":
    main()
