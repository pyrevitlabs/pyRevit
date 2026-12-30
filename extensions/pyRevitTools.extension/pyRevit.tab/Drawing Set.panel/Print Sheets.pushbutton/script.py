# -*- coding: utf-8 -*-
# pylint: disable=unused-argument,too-many-lines
# pylint: disable=missing-function-docstring,missing-class-docstring
"""Print sheets in order from a sheet index.

Note:
When using the `Combine into one file` option
in Revit 2022 and earlier,
the tool adds non-printable character u'\u200e'
(Left-To-Right Mark) at the start of the sheet names
to push Revit's internal printing engine to sort
the sheets correctly per the drawing index order.

Make sure your drawings indices consider this
when filtering for sheet numbers.

Shift-Click:
Shift-Clicking the tool will remove all
non-printable characters from the sheet numbers,
in case an error in the tool causes these characters
to remain.
"""

# pylint: disable=import-error,invalid-name,broad-except,superfluous-parens
import codecs
import datetime
import locale
import os
import os.path as op
import re
from collections import namedtuple

from pyrevit import forms, script
from pyrevit import HOST_APP, EXEC_PARAMS
from pyrevit import revit, DB
from pyrevit import coreutils, framework
from pyrevit.framework import Windows, Drawing, ObjectModel, Forms, List
from pyrevit.compat import clr_implementation, get_elementid_value_func
from pyrevit.coreutils import applocales, pathtemplate


get_elementid_value = get_elementid_value_func()

logger = script.get_logger()
config = script.get_config()

# Non Printable Char
NPC = u"\u200e"  # fmt: skip
INDEX_FORMAT = "{{:0{digits}}}"


EXPORT_ENCODING = "utf_8"

IS_REVIT_2022_OR_NEWER = HOST_APP.is_newer_than(2021)

DEFAULT_SUBFOLDER_FORMAT = "{date}_{time}_PRINT"

PRINT_SHEETS_XAML = script.get_bundle_file("PrintSheets.xaml")


COMBINED_PDF_NAME = "Ordered Sheet Set"

STANDARD_PAPER_FORMATS = (
    "ANSI_A",
    "ANSI_B",
    "ANSI_C",
    "ANSI_D",
    "ANSI_E",
    "ARCH_A",
    "ARCH_B",
    "ARCH_C",
    "ARCH_D",
    "ARCH_E",
    "ARCH_E1",
    "ARCH_E2",
    "ARCH_E3",
    "ISO_A0",
    "ISO_A1",
    "ISO_A2",
    "ISO_A3",
    "ISO_A4",
    "ISO_B1",
    "ISO_B2",
    "ISO_B3",
    "ISO_B4",
)

PAPER_FORMAT_ALIASES = {
    "LETTER": "ANSI_A",
    "USLETTER": "ANSI_A",
    "TABLOID": "ANSI_B",
    "LEDGER": "ANSI_B",
}

MM_PER_INCH = 25.4
FEET_TO_MM = 304.8
CM_TO_MM = 10.0

STANDARD_PAPER_SIZES_MM = {
    "ANSI_A": (215.9, 279.4),
    "ANSI_B": (279.4, 431.8),
    "ANSI_C": (431.8, 558.8),
    "ANSI_D": (558.8, 863.6),
    "ANSI_E": (863.6, 1117.6),
    "ARCH_A": (228.6, 304.8),
    "ARCH_B": (304.8, 457.2),
    "ARCH_C": (457.2, 609.6),
    "ARCH_D": (609.6, 914.4),
    "ARCH_E": (914.4, 1219.2),
    "ARCH_E1": (762.0, 1066.8),
    "ARCH_E2": (660.4, 965.2),
    "ARCH_E3": (685.8, 990.6),
    "ISO_A0": (841.0, 1189.0),
    "ISO_A1": (594.0, 841.0),
    "ISO_A2": (420.0, 594.0),
    "ISO_A3": (297.0, 420.0),
    "ISO_A4": (210.0, 297.0),
    "ISO_B1": (707.0, 1000.0),
    "ISO_B2": (500.0, 707.0),
    "ISO_B3": (353.0, 500.0),
    "ISO_B4": (250.0, 353.0),
}

PAPER_SIZE_TOLERANCE_MM = 3.0
SHEET_OVERSIZE_EPSILON_MM = 0.5
FULL_SIZE_ZOOM_PERCENT = 100

PRINT_PARAMETER_BY_PDF_OPTION = (
    ("HideCropBoundaries", "HideCropBoundaries"),
    ("HideScopeBoxes", "HideScopeBoxes"),
    ("HideReferencePlane", "HideReforWorkPlanes"),
    ("HideUnreferencedViewTags", "HideUnreferencedViewTags"),
    ("MaskCoincidentLines", "MaskCoincidentLines"),
    ("ViewLinksInBlue", "ViewLinksinBlue"),
    ("ReplaceHalftoneWithThinLines", "ReplaceHalftoneWithThinLines"),
)

WARNED_PAPER_SIZES = set()


AvailableDoc = namedtuple("AvailableDoc", ["name", "hash", "linked"])

NamingFormatter = namedtuple("NamingFormatter", ["template", "desc"])

SheetRevision = namedtuple("SheetRevision", ["number", "desc", "date", "is_set"])
UNSET_REVISION = SheetRevision(number=None, desc=None, date=None, is_set=False)

TitleBlockPrintSettings = namedtuple(
    "TitleBlockPrintSettings", ["psettings", "set_by_param"]
)


def _t(key):
    return applocales.get_locale_string_from_xaml(PRINT_SHEETS_XAML, key)


class PrintUtils:
    """Utility functions for printing and exporting sheets."""

    @staticmethod
    def get_doc():
        return revit.doc

    @staticmethod
    def get_dir():
        return os.path.join(os.path.expanduser("~"), "Desktop", "pyRevit Print Folder")

    @staticmethod
    def ensure_dir(dp):
        if not os.path.exists(dp):
            os.makedirs(dp)
        return dp

    @staticmethod
    def open_dir(dp):
        try:
            os.startfile(dp)
        except Exception as open_err:
            logger.debug("Could not open %s: %s", dp, open_err)
        return dp

    @staticmethod
    def paper_dimensions_mm(name):
        """Read a paper size's measurements out of its name, in millimeters.

        Print drivers may include units after either dimension. Returns None
        when the name carries no usable pair of measurements.
        """
        # fmt: off
        text = (name or "").lower().replace(u"\u00d7", "x").replace(",", ".")
        unit = (
            u"(mm[.]?|cm[.]?|millimet(?:er|re)s?[.]?|"
            u'centimet(?:er|re)s?[.]?|in(?:ch(?:es)?)?[.]?|["\u2033])?'
        )
        # fmt: on
        found = re.search(
            r"(\d+(?:\.\d+)?)[\s_]*" + unit + r"[\s_]*x[\s_]*"
            r"(\d+(?:\.\d+)?)[\s_]*" + unit,
            text,
        )
        if not found:
            return None
        width, height = float(found.group(1)), float(found.group(3))
        if width <= 0 or height <= 0:
            return None
        recognized_units = [found.group(2), found.group(4)]
        recognized_units = [item for item in recognized_units if item]
        if recognized_units:
            scales = [PrintUtils._paper_unit_scale(item) for item in recognized_units]
            if any(value != scales[0] for value in scales):
                return None
            scale = scales[0]
        else:
            scale = 1.0 if max(width, height) >= 100 else MM_PER_INCH
        scaled_width, scaled_height = width * scale, height * scale
        return min(scaled_width, scaled_height), max(scaled_width, scaled_height)

    @staticmethod
    def _paper_unit_scale(unit):
        if unit.startswith("mm") or unit.startswith("millim"):
            return 1.0
        if unit.startswith("cm") or unit.startswith("centim"):
            return CM_TO_MM
        return MM_PER_INCH

    @staticmethod
    def paper_format_name(name):
        """Return the standard format a paper size's name refers to."""
        key = re.sub(r"[^A-Z0-9]", "", (name or "").upper())
        if not key:
            return None
        key = key.replace("ARCHITECTURE", "ARCH")
        if key.endswith("SHEET"):
            key = key[: -len("SHEET")]
        key = PAPER_FORMAT_ALIASES.get(key, key).replace("_", "")
        keys = {key}
        if key not in {"A", "B", "C", "D", "E"}:
            keys.update(("ISO" + key, "ANSI" + key, "ARCH" + key))
        for member in STANDARD_PAPER_FORMATS:
            if member.replace("_", "") in keys:
                return member
        return None

    @staticmethod
    def paper_format_size(name):
        """Return the standard format a paper size's measurements match."""
        dims = PrintUtils.paper_dimensions_mm(name)
        if not dims:
            return None
        width, height = dims
        for member in STANDARD_PAPER_FORMATS:
            standard = STANDARD_PAPER_SIZES_MM.get(member)
            if (
                standard
                and abs(standard[0] - width) <= PAPER_SIZE_TOLERANCE_MM
                and abs(standard[1] - height) <= PAPER_SIZE_TOLERANCE_MM
            ):
                return member
        return None

    @staticmethod
    def paper_format(paper_size):
        """Resolve a print setting's paper size to an ExportPaperFormat.

        Falls back to the sheet's own size, warning once per size, when the
        paper has no standard format that PDF export can represent.
        """
        name = getattr(paper_size, "Name", None) or ""
        member = PrintUtils.paper_format_name(name) or PrintUtils.paper_format_size(
            name
        )
        if member:
            paper_fmt = getattr(DB.ExportPaperFormat, member, None)
            if paper_fmt is not None:
                return paper_fmt
        if name and name not in WARNED_PAPER_SIZES:
            WARNED_PAPER_SIZES.add(name)
            logger.warning(
                'Paper size "%s" is not a standard size that PDF export can '
                "apply; exporting at sheet size instead.",
                name,
            )
        return DB.ExportPaperFormat.Default

    @staticmethod
    def sheet_size_mm(sheet):
        """Return a sheet's (width, height) in millimeters."""
        outline = sheet.Outline
        return (
            (outline.Max.U - outline.Min.U) * FEET_TO_MM,
            (outline.Max.V - outline.Min.V) * FEET_TO_MM,
        )

    @staticmethod
    def sheets_match_paper(sheets, paper_format, orientation):
        """Return True when every sheet fills the paper in the given orientation.

        A sheet may be up to ``PAPER_SIZE_TOLERANCE_MM`` smaller than the paper
        but never larger, since 100% zoom would clip the overhang. An
        orientation other than landscape or portrait leaves the paper's
        orientation open, so a sheet matches in either one.
        """
        paper = STANDARD_PAPER_SIZES_MM.get(str(paper_format))
        if not paper or not sheets:
            return False
        short_side, long_side = paper
        if orientation == DB.PageOrientationType.Landscape:
            accepted = [(long_side, short_side)]
        elif orientation == DB.PageOrientationType.Portrait:
            accepted = [(short_side, long_side)]
        else:
            accepted = [(long_side, short_side), (short_side, long_side)]
        for sheet in sheets:
            width, height = PrintUtils.sheet_size_mm(sheet)
            if not any(
                -SHEET_OVERSIZE_EPSILON_MM
                <= paper_width - width
                <= PAPER_SIZE_TOLERANCE_MM
                and -SHEET_OVERSIZE_EPSILON_MM
                <= paper_height - height
                <= PAPER_SIZE_TOLERANCE_MM
                for paper_width, paper_height in accepted
            ):
                return False
        return True

    @staticmethod
    def pdf_opts(
        hcb=True,
        hsb=True,
        hrp=True,
        hvt=True,
        mcl=True,
        print_params=None,
        sheets=None,
        use_sheet_size=False,
    ):
        """Build PDF export options and map compatible print settings.

        Args:
            hcb (bool): hide crop boundaries, without ``print_params``
            hsb (bool): hide scope boxes, without ``print_params``
            hrp (bool): hide reference and work planes, without ``print_params``
            hvt (bool): hide unreferenced view tags, without ``print_params``
            mcl (bool): mask coincident lines, without ``print_params``
            print_params (DB.PrintParameters): settings to follow, which win
                over the arguments above
            sheets (list[DB.ViewSheet]): sheets to export with these options

        Note:
            With use_sheet_size, Revit exports at the native sheet extent and
            ignores paper size, placement offsets and zoom from the print setup.
            Appearance options still come from the selected print setup.

            Revit's Fit to Page leaves a white border inside the PDF page even
            when the paper is exactly the sheet size. When ``sheets`` all have
            the size of the print setting's paper in its page orientation, Fit
            to Page is mapped to 100% zoom so the sheet fills the page edge to
            edge. Fit to Page is kept whenever 100% zoom could clip the sheet:
            a sheet in the other orientation, a sheet larger than the paper, or
            a print setting with a non-zero user-defined origin offset.
        """
        opts = DB.PDFExportOptions()  # compat-ignore: gated on IS_REVIT_2022_OR_NEWER
        opts.HideCropBoundaries = hcb
        opts.HideScopeBoxes = hsb
        opts.HideReferencePlane = hrp
        opts.HideUnreferencedViewTags = hvt
        opts.MaskCoincidentLines = mcl
        opts.PaperFormat = DB.ExportPaperFormat.Default
        if use_sheet_size:
            opts.PaperPlacement = DB.PaperPlacementType.Center
        if print_params:
            try:
                opts.ColorDepth = print_params.ColorDepth
            except Exception as ex:
                logger.debug("Could not map ColorDepth: %s", ex)
            try:
                opts.RasterQuality = print_params.RasterQuality
            except Exception as ex:
                logger.debug("Could not map RasterQuality: %s", ex)
            for option_name, param_name in PRINT_PARAMETER_BY_PDF_OPTION:
                try:
                    setattr(opts, option_name, getattr(print_params, param_name))
                except Exception as ex:
                    logger.debug("Could not map %s: %s", param_name, ex)
            try:
                opts.AlwaysUseRaster = (
                    print_params.HiddenLineViews
                    == DB.HiddenLineViewsType.RasterProcessing
                )
            except Exception as ex:
                logger.debug("Could not map HiddenLineViews: %s", ex)
            if use_sheet_size:
                return opts
            try:
                paper_format = PrintUtils.paper_format(print_params.PaperSize)
                opts.PaperFormat = paper_format
            except Exception as ex:
                logger.debug("Could not map PaperSize: %s", ex)
                paper_format = DB.ExportPaperFormat.Default
            if paper_format == DB.ExportPaperFormat.Default:
                opts.PaperPlacement = DB.PaperPlacementType.Center
            else:
                try:
                    opts.PaperOrientation = print_params.PageOrientation
                except Exception as ex:
                    logger.debug("Could not map PageOrientation: %s", ex)
                try:
                    opts.PaperPlacement = print_params.PaperPlacement
                except Exception as ex:
                    logger.debug("Could not map PaperPlacement: %s", ex)
                if PrintUtils._has_user_defined_margins(print_params):
                    try:
                        opts.OriginOffsetX = print_params.OriginOffsetX
                        opts.OriginOffsetY = print_params.OriginOffsetY
                    except Exception as ex:
                        logger.debug("Could not map OriginOffset: %s", ex)
                try:
                    opts.ZoomType = print_params.ZoomType
                    if (
                        opts.ZoomType == DB.ZoomType.FitToPage
                        and not PrintUtils._has_origin_offset(print_params)
                        and PrintUtils.sheets_match_paper(
                            sheets, paper_format, opts.PaperOrientation
                        )
                    ):
                        opts.ZoomType = DB.ZoomType.Zoom
                        opts.ZoomPercentage = FULL_SIZE_ZOOM_PERCENT
                    else:
                        opts.ZoomPercentage = int(print_params.Zoom)
                except Exception as ex:
                    logger.debug("Could not map Zoom: %s", ex)
        return opts

    @staticmethod
    def _has_user_defined_margins(print_params):
        try:
            return (
                print_params.PaperPlacement == DB.PaperPlacementType.Margins
                and print_params.MarginType == DB.MarginType.UserDefined
            )
        except Exception:
            return False

    @staticmethod
    def _has_origin_offset(print_params):
        if not PrintUtils._has_user_defined_margins(print_params):
            return False
        try:
            return bool(print_params.OriginOffsetX or print_params.OriginOffsetY)
        except Exception:
            return False

    @staticmethod
    def dwg_opts(sc=False, mv=True):
        opts = DB.DWGExportOptions()
        opts.SharedCoords = sc
        opts.MergedViews = mv
        return opts

    @staticmethod
    def export_sheet_pdf(dir_path, sheet, opt, doc, filename):
        """Export one sheet to PDF and raise if Revit reports a failure."""
        pdf_doc_name = op.splitext(filename)[0]
        opt.FileName = pdf_doc_name
        export_sheet = List[DB.ElementId]()
        export_sheet.Add(sheet.Id)
        if not doc.Export(dir_path, export_sheet, opt):
            raise RuntimeError("Revit reported an incomplete PDF export.")
        return True

    @staticmethod
    def export_combined_pdf(dir_path, sheet_ids, opt, doc, filename):
        """Export ordered sheets into one PDF and return Revit's result.

        The export writes a single file in ``dir_path`` using ``filename``
        without its extension. A false return means at least one sheet was
        not exported successfully.
        """
        opt.FileName = op.splitext(filename)[0]
        opt.Combine = True
        export_sheets = List[DB.ElementId]()
        for sheet_id in sheet_ids:
            export_sheets.Add(sheet_id)
        return doc.Export(dir_path, export_sheets, opt)

    @staticmethod
    def export_sheet_dwg(dir_path, sheet, opt, doc, filename):
        """Export a sheet to DWG, raising if Revit reports incomplete output."""
        base_name = op.splitext(filename)[0]
        dwg_doc_name = base_name + ".dwg"
        export_sheet = List[DB.ElementId]()
        export_sheet.Add(sheet.Id)
        if not doc.Export(dir_path, dwg_doc_name, export_sheet, opt):
            raise RuntimeError("Revit reported an incomplete DWG export.")
        return True


class NamingFormat(forms.Reactive):
    """Print File Naming Format"""

    def __init__(self, name, template, builtin=False):
        self._name = name
        self._template = self.verify_template(template)
        self.builtin = builtin

    @staticmethod
    def verify_template(value):
        """Verify template is valid"""
        if not value.lower().endswith(".pdf"):
            value += ".pdf"
        return value

    @forms.reactive
    def name(self):
        """Format name"""
        return self._name

    @name.setter
    def name(self, value):
        self._name = value

    @forms.reactive
    def template(self):
        """Format template string"""
        return self._template

    @template.setter
    def template(self, value):
        self._template = self.verify_template(value)


class ViewSheetListItem(forms.Reactive):
    """Revit Sheet show in Print Window"""

    def __init__(self, view_sheet, view_tblock, print_settings=None, rev_settings=None):
        self._sheet = view_sheet
        self._tblock = view_tblock
        if self._tblock:
            self._tblock_type = view_sheet.Document.GetElement(view_tblock.GetTypeId())
        else:
            self._tblock_type = None
        self.name = self._sheet.Name
        self.model_name = view_sheet.Document.Title
        self.number = (
            self._sheet.SheetNumber if hasattr(self._sheet, "SheetNumber") else ""
        )
        issue_date_param = self._sheet.get_Parameter(
            DB.BuiltInParameter.SHEET_ISSUE_DATE
        )
        self.issue_date = issue_date_param.AsString() if issue_date_param else ""
        self.printable = self._sheet.CanBePrinted
        self.revision_date_sortable = ""
        self._print_index = 0
        self._print_filename = ""

        self._tblock_psettings = print_settings
        self._print_settings = self._tblock_psettings.psettings
        self.all_print_settings = self._tblock_psettings.psettings
        if self.all_print_settings:
            self._print_settings = self.all_print_settings[0]
        self.read_only = self._tblock_psettings.set_by_param

        per_sheet_revisions = (
            rev_settings.RevisionNumbering == DB.RevisionNumbering.PerSheet
            if rev_settings
            else False
        )
        cur_rev = (
            revit.query.get_current_sheet_revision(self._sheet)
            if hasattr(self._sheet, "GetCurrentRevision")
            else ""
        )
        self.revision = UNSET_REVISION
        if cur_rev:
            on_sheet = self._sheet if per_sheet_revisions else None
            self.revision = SheetRevision(
                number=revit.query.get_rev_number(cur_rev, sheet=on_sheet),
                desc=cur_rev.Description,
                date=cur_rev.RevisionDate,
                is_set=True,
            )

    @property
    def revit_sheet(self):
        """Revit sheet instance"""
        return self._sheet

    @property
    def revit_tblock(self):
        """Revit titleblock instance"""
        return self._tblock

    @property
    def revit_tblock_type(self):
        """Revit titleblock type"""
        return self._tblock_type

    @forms.reactive
    def print_settings(self):
        """Sheet pring settings"""
        return self._print_settings

    @print_settings.setter
    def print_settings(self, value):
        self._print_settings = value

    @forms.reactive
    def print_index(self):
        """Sheet print index"""
        return self._print_index

    @print_index.setter
    def print_index(self, value):
        self._print_index = value

    @forms.reactive
    def print_filename(self):
        """Sheet print output filename"""
        return self._print_filename

    @print_filename.setter
    def print_filename(self, value):
        self._print_filename = coreutils.cleanup_filename(value, windows_safe=True)


class PrintSettingListItem(forms.TemplateListItem):
    """Print Setting shown in Print Window"""

    use_sheet_size = False

    def __init__(self, print_settings=None):
        super(PrintSettingListItem, self).__init__(print_settings)
        self.is_compatible = isinstance(self.item, DB.InSessionPrintSetting)

    @property
    def name(self):
        if isinstance(self.item, DB.InSessionPrintSetting):
            return "<In Session>"
        else:
            return self.item.Name

    @property
    def print_settings(self):
        return self.item

    @property
    def print_params(self):
        if self.print_settings:
            return self.print_settings.PrintParameters

    @property
    def paper_size(self):
        try:
            if self.print_params:
                return self.print_params.PaperSize
        except Exception as paper_err:
            logger.debug("Could not read the paper size: %s", paper_err)

    @property
    def allows_variable_paper(self):
        return False

    @property
    def is_user_defined(self):
        return not self.name.startswith("<")


class SheetSizePrintSettingListItem(PrintSettingListItem):
    """Use native sheet dimensions while keeping the current print appearance."""

    use_sheet_size = True

    def __init__(self, print_settings):
        PrintSettingListItem.__init__(self, print_settings)
        self.is_compatible = True

    @property
    def name(self):
        return "Use Sheet Size (100%)"

    @property
    def is_user_defined(self):
        return False


class VariablePaperPrintSettingListItem(PrintSettingListItem):
    def __init__(self):
        PrintSettingListItem.__init__(self, None)
        # always compatible
        self.is_compatible = True

    @property
    def name(self):
        return "<Variable Paper Size>"

    @property
    def allows_variable_paper(self):
        return True


class EachModelPrintSettingListItem(PrintSettingListItem):
    """Stands for the print setting each model currently has selected.

    Shown while the All Models scope is active, where every sheet prints with
    the current print setting of the model it belongs to.
    """

    def __init__(self):
        PrintSettingListItem.__init__(self, None)
        self.is_compatible = True

    @property
    def name(self):
        return _t("EachModelPrintSetting")


class EditNamingFormatsWindow(forms.WPFWindow):
    resolve_theme = True

    def __init__(self, xaml_file_name, start_with=None):
        forms.WPFWindow.__init__(self, xaml_file_name)

        self._drop_pos = 0
        self._starting_item = start_with
        self._saved = False

        self.reset_naming_formats()
        self.reset_formatters()

    @staticmethod
    def get_default_formatters():
        return [
            NamingFormatter(template="{index}", desc='Print Index Number e.g. "0001"'),
            NamingFormatter(template="{number}", desc='Sheet Number e.g. "A1.00"'),
            NamingFormatter(template="{name}", desc='Sheet Name e.g. "1ST FLOOR PLAN"'),
            NamingFormatter(
                template="{name_dash}",
                desc='Sheet Name (with - for space) e.g. "1ST-FLOOR-PLAN"',
            ),
            NamingFormatter(
                template="{name_underline}",
                desc='Sheet Name (with _ for space) e.g. "1ST_FLOOR_PLAN"',
            ),
            NamingFormatter(
                template="{current_date}", desc='Todays Date e.g. "2019-10-12"'
            ),
            NamingFormatter(
                template="{issue_date}", desc='Sheet Issue Date e.g. "2019-10-12"'
            ),
            NamingFormatter(template="{rev_number}", desc='Revision Number e.g. "01"'),
            NamingFormatter(
                template="{rev_desc}", desc='Revision Description e.g. "ASI01"'
            ),
            NamingFormatter(
                template="{rev_date}", desc='Revision Date e.g. "2019-10-12"'
            ),
            NamingFormatter(
                template="{proj_name}", desc='Project Name e.g. "MY_PROJECT"'
            ),
            NamingFormatter(
                template="{proj_number}", desc='Project Number e.g. "PR2019.12"'
            ),
            NamingFormatter(
                template="{proj_building_name}",
                desc='Project Building Name e.g. "BLDG01"',
            ),
            NamingFormatter(
                template="{proj_issue_date}",
                desc='Project Issue Date e.g. "2019-10-12"',
            ),
            NamingFormatter(
                template="{proj_org_name}",
                desc='Project Organization Name e.g. "MYCOMP"',
            ),
            NamingFormatter(
                template="{proj_status}", desc='Project Status e.g. "CD100"'
            ),
            NamingFormatter(
                template="{username}", desc='Active User e.g. "eirannejad"'
            ),
            NamingFormatter(
                template="{revit_version}", desc='Active Revit Version e.g. "2019"'
            ),
            NamingFormatter(
                template="{sheet_param:PARAM_NAME}",
                desc="Value of Given Sheet Parameter e.g. "
                "Replace PARAM_NAME with target parameter name",
            ),
            NamingFormatter(
                template="{tblock_param:PARAM_NAME}",
                desc="Value of Given TitleBlock Parameter e.g. "
                "Replace PARAM_NAME with target parameter name",
            ),
            NamingFormatter(
                template="{proj_param:PARAM_NAME}",
                desc="Value of Given Project Information Parameter e.g. "
                "Replace PARAM_NAME with target parameter name",
            ),
            NamingFormatter(
                template="{glob_param:PARAM_NAME}",
                desc="Value of Given Global Parameter. "
                "Replace PARAM_NAME with target parameter name",
            ),
        ]

    @staticmethod
    def get_default_naming_formats():
        return [
            NamingFormat(
                name="0001 A1.00 1ST FLOOR PLAN.pdf",
                template="{index} {number} {name}.pdf",
                builtin=True,
            ),
            NamingFormat(
                name="0001_A1.00_1ST FLOOR PLAN.pdf",
                template="{index}_{number}_{name}.pdf",
                builtin=True,
            ),
            NamingFormat(
                name="0001-A1.00-1ST FLOOR PLAN.pdf",
                template="{index}-{number}-{name}.pdf",
                builtin=True,
            ),
        ]

    @staticmethod
    def get_naming_formats():
        naming_formats = EditNamingFormatsWindow.get_default_naming_formats()
        naming_formats_dict = config.get_option("namingformats", {})
        for name, template in naming_formats_dict.items():
            naming_formats.append(NamingFormat(name=name, template=template))
        return naming_formats

    @staticmethod
    def set_naming_formats(naming_formats):
        naming_formats_dict = {
            x.name: x.template for x in naming_formats if not x.builtin
        }
        config.namingformats = naming_formats_dict
        script.save_config()

    @property
    def naming_formats(self):
        return self.formats_lb.ItemsSource

    @property
    def selected_naming_format(self):
        return self.formats_lb.SelectedItem

    @selected_naming_format.setter
    def selected_naming_format(self, value):
        self.formats_lb.SelectedItem = value
        forms.set_data_context(self.namingformat_edit, value)

    def reset_formatters(self):
        self.formatters_wp.ItemsSource = (
            EditNamingFormatsWindow.get_default_formatters()
        )

    def reset_naming_formats(self):
        self.formats_lb.ItemsSource = ObjectModel.ObservableCollection[object](
            EditNamingFormatsWindow.get_naming_formats()
        )
        if isinstance(self._starting_item, NamingFormat):
            for item in self.formats_lb.ItemsSource:
                if item.name == self._starting_item.name:
                    self.selected_naming_format = item
                    break

    # https://www.wpftutorial.net/DragAndDrop.html
    def start_drag(self, sender, args):
        name_formatter = args.OriginalSource.DataContext
        Windows.DragDrop.DoDragDrop(
            self.formatters_wp,
            Windows.DataObject("name_formatter", name_formatter),
            Windows.DragDropEffects.Copy,
        )

    # https://social.msdn.microsoft.com/Forums/vstudio/en-US/941f6bf2-a321-459e-85c9-501ec1e13204/how-do-you-get-a-drag-and-drop-event-for-a-wpf-textbox-hosted-in-a-windows-form
    def preview_drag(self, sender, args):
        mouse_pos = Forms.Cursor.Position
        mouse_po_pt = Windows.Point(mouse_pos.X, mouse_pos.Y)
        self._drop_pos = self.template_tb.GetCharacterIndexFromPoint(
            point=self.template_tb.PointFromScreen(mouse_po_pt), snapToText=True
        )
        self.template_tb.SelectionStart = self._drop_pos
        self.template_tb.SelectionLength = 0
        self.template_tb.Focus()
        args.Effects = Windows.DragDropEffects.Copy
        args.Handled = True

    def stop_drag(self, sender, args):
        name_formatter = args.Data.GetData("name_formatter")
        if name_formatter:
            new_template = (
                str(self.template_tb.Text)[: self._drop_pos]
                + name_formatter.template
                + str(self.template_tb.Text)[self._drop_pos :]
            )
            self.template_tb.Text = new_template
            self.template_tb.Focus()

    def namingformat_changed(self, sender, args):
        naming_format = self.selected_naming_format
        forms.set_data_context(self.namingformat_edit, naming_format)

    def duplicate_namingformat(self, sender, args):
        naming_format = self.selected_naming_format
        new_naming_format = NamingFormat(
            name="<unnamed>", template=naming_format.template
        )
        self.naming_formats.Add(new_naming_format)
        self.selected_naming_format = new_naming_format

    def delete_namingformat(self, sender, args):
        naming_format = self.selected_naming_format
        if naming_format.builtin:
            return
        item_index = self.naming_formats.IndexOf(naming_format)
        self.naming_formats.Remove(naming_format)
        next_index = min([item_index, self.naming_formats.Count - 1])
        self.selected_naming_format = self.naming_formats[next_index]

    def save_formats(self, sender, args):
        EditNamingFormatsWindow.set_naming_formats(self.naming_formats)
        self._saved = True
        self.Close()

    def cancelled(self, sender, args):
        if not self._saved:
            self.reset_naming_formats()

    def show_dialog(self):
        self.ShowDialog()


class SheetSetList(object):
    """List of sheets from a named Revit Sheet Set."""

    def __init__(self, view_sheetset):
        self.doc = view_sheetset.Document
        self.name = view_sheetset.Name
        self.sheetset = view_sheetset

    def get_sheets(self, doc):
        if doc == self.doc:
            return list(self.sheetset.Views)
        return []


class ScheduleSheetList(object):
    def __init__(self, view_shedule):
        self.doc = view_shedule.Document
        self.name = view_shedule.Name
        self.schedule = view_shedule

    def get_sheets(self, doc):
        return self._get_ordered_schedule_sheets(doc)

    def _get_schedule_text_data(self, view_shedule):
        schedule_data_file = script.get_instance_data_file(
            str(get_elementid_value(view_shedule.Id))
        )
        vseop = DB.ViewScheduleExportOptions()
        vseop.TextQualifier = coreutils.get_enum_none(DB.ExportTextQualifier)
        view_shedule.Export(
            op.dirname(schedule_data_file), op.basename(schedule_data_file), vseop
        )

        sched_data = []
        try:
            with codecs.open(
                schedule_data_file, "r", EXPORT_ENCODING
            ) as sched_data_file:
                return [x.strip() for x in sched_data_file.readlines()]
        except Exception as open_err:
            logger.error(
                "Error opening sheet index export: %s | %s",
                schedule_data_file,
                open_err,
            )
            return sched_data

    def _order_sheets_by_schedule_data(self, view_shedule, sheet_list):
        sched_data = self._get_schedule_text_data(view_shedule)

        if not sched_data:
            return sheet_list

        ordered_sheets_dict = {}
        for sheet in sheet_list:
            sheet_number = re.escape(sheet.SheetNumber)
            for line_no, data_line in enumerate(sched_data):
                match_pattern = r"(^|.*\t){}(\t.*|$)".format(sheet_number)
                if re.match(match_pattern, data_line):
                    ordered_sheets_dict[line_no] = sheet
                    break
            else:
                logger.debug(
                    "Sheet %s was not found in the schedule.", sheet.SheetNumber
                )

        sorted_keys = sorted(ordered_sheets_dict.keys())
        return [ordered_sheets_dict[x] for x in sorted_keys]

    def _get_ordered_schedule_sheets(self, doc):
        if doc == self.doc:
            sheets = (
                DB.FilteredElementCollector(self.doc, self.schedule.Id)
                .OfClass(framework.get_type(DB.ViewSheet))
                .WhereElementIsNotElementType()
                .ToElements()
            )

            return self._order_sheets_by_schedule_data(self.schedule, sheets)
        return []


class AllSheetsList(object):
    @property
    def name(self):
        return "<All Sheets>"

    def get_sheets(self, doc):
        return (
            DB.FilteredElementCollector(doc)
            .OfClass(framework.get_type(DB.ViewSheet))
            .WhereElementIsNotElementType()
            .ToElements()
        )


class UnlistedSheetsList(object):
    @property
    def name(self):
        return "<Unlisted Sheets>"

    def get_sheets(self, doc):
        scheduled_param_id = DB.ElementId(DB.BuiltInParameter.SHEET_SCHEDULED)
        param_prov = DB.ParameterValueProvider(scheduled_param_id)
        param_equality = DB.FilterNumericEquals()
        value_rule = DB.FilterIntegerRule(param_prov, param_equality, 0)
        param_filter = DB.ElementParameterFilter(value_rule)
        return (
            DB.FilteredElementCollector(doc)
            .OfClass(framework.get_type(DB.ViewSheet))
            .WherePasses(param_filter)
            .WhereElementIsNotElementType()
            .ToElements()
        )


class PrintSheetsWindow(forms.WPFWindow):
    resolve_theme = True

    def __init__(self, xaml_file_name):
        forms.WPFWindow.__init__(self, xaml_file_name)

        self._init_psettings = None
        self._scheduled_sheets = []
        self._all_sheets_list = []
        self._restoring_options = False

        self.sheet_cat_id = revit.query.get_category(DB.BuiltInCategory.OST_Sheets).Id

        self._setup_output_folder()
        self._setup_docs_list()
        self._setup_naming_formats()

        self._apply_projectinfo_naming_format_default()
        self._restore_options()

    @staticmethod
    def _doc_key(doc):
        try:
            return revit.query.get_central_path(doc) or doc.PathName or doc.Title
        except Exception:
            return doc.Title

    def _setup_output_folder(self):
        self.output_folder_tb.Text = _saved_text("output_folder", "")
        self.subfolder_tb.Text = _saved_text(
            "subfolder_format", DEFAULT_SUBFOLDER_FORMAT
        )

    def _restore_options(self):
        """Apply the options saved by `save_options` to the window.

        Each option is restored on its own and a bad saved value is skipped,
        so a damaged config section cannot stop the window from opening.
        """
        self._restoring_options = True
        try:
            for option_name, default, apply_option in self._restored_option_writers():
                try:
                    apply_option(config.get_option(option_name, default))
                except Exception as restore_err:
                    logger.debug(
                        "Could not restore option %s: %s", option_name, restore_err
                    )
        finally:
            self._restoring_options = False
        self.options_changed(None, None)

    def _restored_option_writers(self):
        return [
            ("reverse_order", False, lambda value: _check(self.reverse_cb, value)),
            (
                "show_placeholders",
                True,
                lambda value: _check(self.placeholder_cb, value),
            ),
            (
                "include_placeholders",
                True,
                lambda value: _check(self.indexspace_cb, value),
            ),
            ("combine", False, lambda value: _check_if_enabled(self.combine_cb, value)),
            (
                "export_dwg",
                False,
                lambda value: _check_if_enabled(self.export_dwg, value),
            ),
            ("index_start", 0, self._restore_index_start),
            ("index_digits", None, self._restore_index_digits),
        ]

    def _restore_index_start(self, value):
        self.indexstart_tb.Text = str(int(value))

    def _restore_index_digits(self, value):
        self._update_index_slider()
        if value is not None:
            self.index_slider.Value = int(value)

    def save_options(self, sender, args):
        """Remember the window's choices for the next run.

        Each option is saved on its own, so one unreadable control does not
        discard the others.

        Note:
            Runs on every close, including after printing, so a cancelled
            window still keeps its last folder and naming choices.
        """
        for option_name, read_option in self._saved_option_readers():
            try:
                setattr(config, option_name, read_option())
            except Exception as read_err:
                logger.debug("Could not save option %s: %s", option_name, read_err)
        try:
            script.save_config()
        except Exception as save_err:
            logger.debug("Could not save Print Sheets options: %s", save_err)

    def _saved_option_readers(self):
        return [
            ("output_folder", lambda: self.output_folder_tb.Text.strip()),
            ("subfolder_format", lambda: self.subfolder_tb.Text.strip()),
            ("printer", lambda: self.selected_printer or ""),
            ("naming_format", self._naming_format_to_save),
            ("reverse_order", lambda: bool(self.reverse_print)),
            ("show_placeholders", lambda: bool(self.show_placeholders)),
            ("include_placeholders", lambda: bool(self.include_placeholders)),
            (
                "combine",
                lambda: self._unlocked_option_to_save("combine", self.combine_cb),
            ),
            (
                "export_dwg",
                lambda: self._unlocked_option_to_save("export_dwg", self.export_dwg),
            ),
            ("index_digits", lambda: self.index_digits),
            ("index_start", lambda: self.index_start),
            ("sheet_lists", self._sheet_lists_to_save),
        ]

    def _unlocked_option_to_save(self, option_name, checkbox):
        """Return the checkbox state, or the saved choice while All Models locks it.

        All Models unchecks and disables the export options, so their state
        there says nothing about what the user chose for a single model.
        """
        if self.is_all_models:
            return bool(config.get_option(option_name, False))
        return bool(checkbox.IsChecked)

    def _naming_format_to_save(self):
        if self.selected_naming_format:
            return self.selected_naming_format.name
        return config.get_option("naming_format", "")

    def _sheet_lists_to_save(self):
        sheet_lists = _saved_sheet_lists()
        if self.selected_doc and self.selected_sheetlist and not self.is_all_models:
            sheet_lists[self._doc_key(self.selected_doc)] = self.selected_sheetlist.name
        return sheet_lists

    def browse_output_folder(self, sender, args):
        current = self.output_folder_tb.Text.strip()
        folder = forms.pick_folder(
            owner=self,
            init_dir=current if op.isdir(current) else PrintUtils.get_dir(),
        )
        if folder:
            self.output_folder_tb.Text = folder

    def _get_output_dir(self):
        """Create this run's output folder and return its path.

        Returns None after telling the user why the folder cannot be used,
        so callers can keep the window open for a correction.
        """
        sheet_index = self.selected_sheetlist.name if self.selected_sheetlist else ""
        try:
            dir_path = pathtemplate.resolve_folder(
                self.output_folder_tb.Text.strip() or PrintUtils.get_dir(),
                self.subfolder_tb.Text,
                values={"model": self.selected_doc.Title, "sheet_index": sheet_index},
            )
        except pathtemplate.NotFullPathError as root_err:
            forms.alert(
                'The output folder "{}" must be a full path, '
                "such as C:\\Prints or \\\\server\\share\\Prints.".format(
                    root_err.template
                )
            )
            return None
        except pathtemplate.InvalidTemplateError as template_err:
            forms.alert(
                "The folder name is not valid. Use {} only.".format(
                    ", ".join("{" + name + "}" for name in template_err.placeholders)
                ),
                expanded=template_err.template,
            )
            return None
        try:
            return PrintUtils.ensure_dir(dir_path)
        except Exception as dir_err:
            forms.alert(
                "Cannot create the output folder:\n{}".format(dir_path),
                expanded=coreutils.get_exception_message(dir_err),
            )
            return None

    def _planned_output_files(self, dir_path, target_sheets):
        if self.combine_print:
            return [op.join(dir_path, COMBINED_PDF_NAME + ".pdf")]
        planned = []
        for sheet in target_sheets:
            if not (sheet.printable and sheet.print_filename):
                continue
            planned.append(op.join(dir_path, sheet.print_filename))
            if self.export_dwg.IsChecked:
                dwg_name = op.splitext(sheet.print_filename)[0] + ".dwg"
                planned.append(op.join(dir_path, dwg_name))
        return planned

    def _replace_existing_outputs(self, dir_path, target_sheets):
        """Ask before printing into a folder that already holds this run's files.

        Print paths skip or overwrite existing files without telling the
        user, so this runs before the window closes.

        Returns:
            (_OutputReplacement): Recovery state, or None when the user cancels
                or a file cannot be moved aside.

        Warning:
            Existing files remain in backups until export completion is verified.
            External printer jobs retain backups for manual recovery because
            submission does not confirm that the driver has finished writing.
        """
        planned = self._planned_output_files(dir_path, target_sheets)
        existing = _existing_files(planned)
        if existing and not forms.alert(
            "{} file(s) this print creates already exist in:\n{}\n\n"
            "Replace them?".format(len(existing), dir_path),
            expanded="\n".join(op.basename(path) for path in existing),
            ok=False,
            yes=True,
            no=True,
        ):
            return None
        try:
            return _OutputReplacement(planned)
        except _LockedFileError as locked_err:
            forms.alert(
                "Cannot replace {}. Close it if it is open, then print again.".format(
                    op.basename(locked_err.path)
                ),
                expanded=coreutils.get_exception_message(locked_err.cause),
            )
            return None

    def copy_naming_format(self, sender, args):
        try:
            naming_format = sender.DataContext
            if not naming_format:
                return

            script.clipboard_copy(naming_format.name)

        except Exception as e:
            logger.error("Failed to copy naming format: %s", e)

    def _apply_projectinfo_naming_format_default(self):
        pi = self.selected_doc.ProjectInformation
        param = pi.LookupParameter("Naming Format") if pi else None
        param_value = param.AsString() if param else None
        saved_value = config.get_option("naming_format", None)

        selected_item = None
        for wanted in (param_value, saved_value):
            selected_item = next(
                (nf for nf in self.namingformat_cb.ItemsSource if nf.name == wanted),
                None,
            )
            if selected_item is not None:
                break

        if not selected_item and self.namingformat_cb.ItemsSource:
            selected_item = self.namingformat_cb.ItemsSource[0]

        self.namingformat_cb.SelectedItem = selected_item

    def sheet_search_changed(self, sender, args):
        self._apply_sheet_search()

    def _apply_sheet_search(self):
        """Show the sheets of the current list that match the search box.

        Note:
            `_all_sheets_list` must hold the unfiltered list `options_changed`
            last built, or the search runs on sheets of a previous model.
        """
        search_text = self.sheetsearch_tb.Text.strip().lower()
        if not self._all_sheets_list:
            return

        if not search_text:
            self.sheets_lb.ItemsSource = self._all_sheets_list
        else:
            filtered = []
            for sheet in self._all_sheets_list:
                number = sheet.number.lower() if sheet.number else ""
                name = sheet.name.lower() if sheet.name else ""
                if search_text in number or search_text in name:
                    filtered.append(sheet)
            self.sheets_lb.ItemsSource = filtered

    # doc and schedule
    @property
    def is_all_models(self):
        """True while the sheets of the host and every linked model are listed together."""
        return self.documents_cb.SelectedItem.hash is None

    @property
    def selected_doc(self):
        """The model the window works on; the host model for All Models."""
        selected_doc = self.documents_cb.SelectedItem
        if selected_doc.hash is None:
            return revit.doc
        for opened_doc in revit.docs:
            if opened_doc.GetHashCode() == selected_doc.hash:
                return opened_doc

    @property
    def selected_sheetlist(self):
        return self.schedules_cb.SelectedItem

    # misc
    @property
    def has_errors(self):
        return self.errormsg_tb.Text != ""

    # ordering configs
    @property
    def reverse_print(self):
        return self.reverse_cb.IsChecked

    @property
    def combine_print(self):
        return self.combine_cb.IsChecked

    @property
    def show_placeholders(self):
        return self.placeholder_cb.IsChecked

    @property
    def index_digits(self):
        return int(self.index_slider.Value)

    @property
    def index_start(self):
        return int(self.indexstart_tb.Text or 0)

    @property
    def include_placeholders(self):
        return self.indexspace_cb.IsChecked

    # print settings
    @property
    def selected_naming_format(self):
        return self.namingformat_cb.SelectedItem

    @property
    def selected_printer(self):
        return self.printers_cb.SelectedItem

    @property
    def selected_print_setting(self):
        return self.printsettings_cb.SelectedItem

    @property
    def has_print_settings(self):
        # self.selected_print_setting implements __nonzero__
        # manually check None-ness
        return self.selected_print_setting is not None

    @property
    def print_settings(self):
        return self.printsettings_cb.ItemsSource

    # sheet list
    @property
    def sheet_list(self):
        return self.sheets_lb.ItemsSource

    @sheet_list.setter
    def sheet_list(self, value):
        self.sheets_lb.ItemsSource = value

    @property
    def selected_sheets(self):
        return self.sheets_lb.SelectedItems

    @property
    def printable_sheets(self):
        return [x for x in self.sheet_list if x.printable]

    @property
    def selected_printable_sheets(self):
        return [x for x in self.selected_sheets if x.printable]

    # private utils
    def _is_sheet_index(self, schedule_view):
        return (
            self.sheet_cat_id == schedule_view.Definition.CategoryId
            and not schedule_view.IsTemplate
        )

    def _get_sheet_index_list(self):
        schedules = (
            DB.FilteredElementCollector(self.selected_doc)
            .OfClass(framework.get_type(DB.ViewSchedule))
            .WhereElementIsNotElementType()
            .ToElements()
        )

        return [ScheduleSheetList(s) for s in schedules if self._is_sheet_index(s)]

    def _get_printmanager(self, doc=None):
        try:
            return (doc or self.selected_doc).PrintManager
        except Exception as printerr:
            logger.critical(
                "Error getting printer manager from document. "
                "Most probably there is not a printer defined "
                "on your system. | %s",
                printerr,
            )
            script.exit()

    def _setup_docs_list(self):
        if not revit.doc.IsFamilyDocument:
            docs = [
                AvailableDoc(
                    name=revit.doc.Title, hash=revit.doc.GetHashCode(), linked=False
                )
            ]
            docs.extend(
                [
                    AvailableDoc(name=x.Title, hash=x.GetHashCode(), linked=True)
                    for x in revit.query.get_all_linkeddocs(doc=revit.doc)
                ]
            )
            if len(docs) > 1:
                docs.append(AvailableDoc(name=_t("AllModels"), hash=None, linked=False))
            self.documents_cb.ItemsSource = docs
            self.documents_cb.SelectedIndex = 0

    def _setup_naming_formats(self):
        self.namingformat_cb.ItemsSource = EditNamingFormatsWindow.get_naming_formats()
        self.namingformat_cb.SelectedIndex = 0

    def _setup_printers(self):
        printers = list(Drawing.Printing.PrinterSettings.InstalledPrinters)

        if IS_REVIT_2022_OR_NEWER:
            printers.insert(0, "Revit Internal Printer")

        self.printers_cb.ItemsSource = printers
        print_mgr = self._get_printmanager()
        restorable_printers = {"Revit Internal Printer", print_mgr.PrinterName}
        saved_printer = config.get_option("printer", "")
        if saved_printer in printers and saved_printer in restorable_printers:
            self.printers_cb.SelectedItem = saved_printer
        elif IS_REVIT_2022_OR_NEWER and "Revit Internal Printer" in printers:
            self.printers_cb.SelectedItem = "Revit Internal Printer"
        else:
            self.printers_cb.SelectedItem = print_mgr.PrinterName

    def _get_psetting_items(self, doc, psettings=None, include_varsettings=False):
        if include_varsettings:
            psetting_items = [VariablePaperPrintSettingListItem()]
        else:
            psetting_items = []

        psettings = psettings or revit.query.get_all_print_settings(doc=doc)
        psetting_items.extend([PrintSettingListItem(x) for x in psettings])

        print_mgr = self._get_printmanager()
        if (
            include_varsettings
            and IS_REVIT_2022_OR_NEWER
            and self.selected_printer == "Revit Internal Printer"
        ):
            psetting_items.insert(
                0,
                SheetSizePrintSettingListItem(
                    clr_implementation(print_mgr.PrintSetup.CurrentPrintSetting)
                ),
            )
        compatible_sizes = {x.Name for x in print_mgr.PaperSizes}
        for psetting_item in psetting_items:
            if isinstance(psetting_item, PrintSettingListItem):
                if (
                    psetting_item.paper_size
                    and psetting_item.paper_size.Name in compatible_sizes
                ):
                    psetting_item.is_compatible = True
        return psetting_items

    def _setup_print_settings(self):
        if self.is_all_models:
            each_model = EachModelPrintSettingListItem()
            self.printsettings_cb.ItemsSource = [each_model]
            self.printsettings_cb.SelectedItem = each_model
            self.disable_element(self.printsettings_cb)
            self._update_combine_option()
            return

        psetting_items = self._get_psetting_items(
            doc=self.selected_doc, include_varsettings=not self.selected_doc.IsLinked
        )
        self.printsettings_cb.ItemsSource = psetting_items

        print_mgr = self._get_printmanager()
        current_psetting = clr_implementation(print_mgr.PrintSetup.CurrentPrintSetting)
        if isinstance(current_psetting, DB.InSessionPrintSetting):
            in_session = PrintSettingListItem(current_psetting)
            psetting_items.append(in_session)
            self.printsettings_cb.SelectedItem = in_session
        else:
            self._init_psettings = current_psetting
            cur_psetting_name = current_psetting.Name
            for psetting_item in psetting_items:
                if psetting_item.name == cur_psetting_name:
                    self.printsettings_cb.SelectedItem = psetting_item

        if self.selected_doc.IsLinked:
            self.disable_element(self.printsettings_cb)
        else:
            self.enable_element(self.printsettings_cb)

        self._update_combine_option()

    def _update_combine_option(self):
        self.enable_element(self.combine_cb)
        if (
            self.is_all_models
            or self.selected_doc.IsLinked
            or (
                (self.selected_sheetlist and self.has_print_settings)
                and self.selected_print_setting.allows_variable_paper
            )
        ):
            self.disable_element(self.combine_cb)
            self.combine_cb.IsChecked = False

    def _setup_sheet_list(self):
        if self.is_all_models:
            self.schedules_cb.ItemsSource = [AllSheetsList()]
            self.schedules_cb.SelectedIndex = 0
            self.disable_element(self.schedules_cb)
            return

        sheet_indices = self._get_sheet_index_list()
        try:
            cl = DB.FilteredElementCollector(self.selected_doc)
            sheetsets = (
                cl.OfClass(framework.get_type(DB.ViewSheetSet))
                .WhereElementIsNotElementType()
                .ToElements()
            )
            for ss in sheetsets:
                sheet_indices.append(SheetSetList(ss))
        except Exception as e:
            logger.warning("Could not load sheet sets: {}".format(e))
        sheet_indices.append(AllSheetsList())
        sheet_indices.append(UnlistedSheetsList())

        self.schedules_cb.ItemsSource = sheet_indices
        saved_name = _saved_sheet_lists().get(self._doc_key(self.selected_doc))
        self.schedules_cb.SelectedItem = next(
            (x for x in sheet_indices if x.name == saved_name),
            sheet_indices[0] if sheet_indices else None,
        )
        if self.schedules_cb.ItemsSource:
            self.enable_element(self.schedules_cb)
        else:
            self.disable_element(self.schedules_cb)

    def _verify_print_filename(self, sheet_name, sheet_print_filepath):
        if op.exists(sheet_print_filepath):
            logger.warning(
                'Skipping sheet "%s" File already exist at %s.',
                sheet_name,
                sheet_print_filepath,
            )
            return False
        return True

    def _print_combined_sheets_in_order(self, target_sheets, dir_path):
        if IS_REVIT_2022_OR_NEWER and self.selected_printer == "Revit Internal Printer":
            self._export_combined_pdf_internal(target_sheets, dir_path)
            return
        # make sure we can access the print config
        print_mgr = self._get_printmanager()
        if not print_mgr:
            forms.alert(
                "Error getting print manager for this document", exitscript=True
            )
        with revit.TransactionGroup("Print Sheets in Order", doc=self.selected_doc):
            with revit.Transaction(
                "Set Printer Settings", doc=self.selected_doc, log_errors=False
            ):
                try:
                    print_mgr.PrintSetup.CurrentPrintSetting = (
                        self.selected_print_setting.print_settings
                    )
                    print_mgr.SelectNewPrintDriver(self.selected_printer)
                    print_mgr.PrintRange = DB.PrintRange.Select
                except Exception as set_print_error:
                    forms.alert(
                        "Print setting is incompatible with printer.",
                        expanded=coreutils.get_exception_message(set_print_error),
                    )
                    return
            # The OrderedViewList property was added to the IViewSheetSet
            # interface in Revit 2023 and makes the non-printable char
            # technique unnecessary.
            supports_ordered_view_list = HOST_APP.is_newer_than(2022)
            if supports_ordered_view_list:
                sheet_list = List[DB.View]()
                for sheet in target_sheets:
                    if sheet.printable:
                        sheet_list.Add(sheet.revit_sheet)
            else:
                # add non-printable char in front of sheet Numbers
                # to push revit to sort them per user
                sheet_set = DB.ViewSet()
                original_sheetnums = []
                with revit.Transaction("Fix Sheet Numbers", doc=self.selected_doc):
                    for idx, sheet in enumerate(target_sheets):
                        rvtsheet = sheet.revit_sheet
                        # removing any NPC from previous failed prints
                        if NPC in rvtsheet.SheetNumber:
                            rvtsheet.SheetNumber = rvtsheet.SheetNumber.replace(NPC, "")
                        # create a list of the existing sheet numbers
                        original_sheetnums.append(rvtsheet.SheetNumber)
                        # add a prefix (NPC) for sorting purposes
                        rvtsheet.SheetNumber = NPC * (idx + 1) + rvtsheet.SheetNumber
                        if sheet.printable:
                            sheet_set.Insert(rvtsheet)

            # Collect existing sheet sets
            cl = DB.FilteredElementCollector(self.selected_doc)
            viewsheetsets = (
                cl.OfClass(framework.get_type(DB.ViewSheetSet))
                .WhereElementIsNotElementType()
                .ToElements()
            )
            all_viewsheetsets = {vss.Name: vss for vss in viewsheetsets}

            sheetsetname = "OrderedPrintSet"

            with revit.Transaction("Remove Previous Print Set", doc=self.selected_doc):
                # Delete existing matching sheet set
                if sheetsetname in all_viewsheetsets:
                    print_mgr.ViewSheetSetting.CurrentViewSheetSet = all_viewsheetsets[
                        sheetsetname
                    ]
                    print_mgr.ViewSheetSetting.Delete()

            with revit.Transaction("Update Ordered Print Set", doc=self.selected_doc):
                try:
                    viewsheet_settings = print_mgr.ViewSheetSetting
                    if supports_ordered_view_list:
                        viewsheet_settings.CurrentViewSheetSet.IsAutomatic = False
                        viewsheet_settings.CurrentViewSheetSet.OrderedViewList = (
                            sheet_list
                        )
                    else:
                        viewsheet_settings.CurrentViewSheetSet.Views = sheet_set
                    viewsheet_settings.SaveAs(sheetsetname)
                except Exception as viewset_err:
                    sheet_report = ""
                    for sheet in sheet_set:
                        sheet_report += "{} {}\n".format(
                            sheet.SheetNumber
                            if isinstance(sheet, DB.ViewSheet)
                            else "---",
                            type(sheet),
                        )
                    logger.critical(
                        "Error setting sheet set on print mechanism. "
                        "These items are included in the viewset "
                        "object:\n%s",
                        sheet_report,
                    )
                    raise viewset_err

            # set print job configurations
            print_mgr.PrintOrderReverse = self.reverse_print
            try:
                print_mgr.CombinedFile = True
            except Exception as e:
                forms.alert(
                    coreutils.get_exception_message(e)
                    + "\nSet printer correctly in Print settings."
                )
                script.exit()
            print_filepath = op.join(dir_path, COMBINED_PDF_NAME + ".pdf")
            print_mgr.PrintToFile = True
            print_mgr.PrintToFileName = print_filepath

            with revit.Transaction("Reload Keynote File", doc=self.selected_doc):
                DB.KeynoteTable.GetKeynoteTable(revit.doc).Reload(None)
            print_mgr.Apply()
            print_mgr.SubmitPrint()
            if not supports_ordered_view_list:
                # now fix the sheet names
                with revit.Transaction("Restore Sheet Numbers", doc=self.selected_doc):
                    for sheet, sheetnum in zip(target_sheets, original_sheetnums):
                        rvtsheet = sheet.revit_sheet
                        rvtsheet.SheetNumber = sheetnum

            self._reset_psettings()

    def _export_combined_pdf_internal(self, target_sheets, dir_path):
        WARNED_PAPER_SIZES.clear()
        doc = self.selected_doc
        PrintUtils.open_dir(dir_path)

        sheet_ids = [x.revit_sheet.Id for x in target_sheets if x.printable]
        if not sheet_ids:
            return

        with revit.Transaction("Reload Keynote File", doc=doc):
            DB.KeynoteTable.GetKeynoteTable(doc).Reload(None)

        optspdf = PrintUtils.pdf_opts(
            print_params=self.selected_print_setting.print_params,
            sheets=[x.revit_sheet for x in target_sheets if x.printable],
            use_sheet_size=self.selected_print_setting.use_sheet_size,
        )
        try:
            with forms.ProgressBar(
                title="Exporting combined PDF...", indeterminate=True
            ):
                exported = PrintUtils.export_combined_pdf(
                    dir_path, sheet_ids, optspdf, doc, COMBINED_PDF_NAME
                )
                if exported:
                    self._completed_outputs.append(
                        op.join(dir_path, COMBINED_PDF_NAME + ".pdf")
                    )
        except Exception as e:
            logger.error("Failed to export combined PDF: %s", e)
            forms.alert(
                "Failed to export combined PDF: {}".format(
                    coreutils.get_exception_message(e)
                )
            )
        else:
            if not exported:
                message = (
                    "Combined PDF export was incomplete; some sheets may be missing."
                )
                logger.error(message)
                forms.alert(message)

    def _print_sheets_in_order(self, target_sheets, dir_path):
        WARNED_PAPER_SIZES.clear()
        # make sure we can access the print config
        print_mgr = self._get_printmanager()
        print_mgr.PrintToFile = True
        per_sheet_psettings = self.selected_print_setting.allows_variable_paper

        doc = self.selected_doc

        if (
            self.selected_printer == "Revit Internal Printer"
            or self.export_dwg.IsChecked
        ):
            PrintUtils.open_dir(dir_path)
        with revit.Transaction("Reload Keynote File", doc=self.selected_doc):
            DB.KeynoteTable.GetKeynoteTable(self.selected_doc).Reload(None)

        with revit.DryTransaction("Set Printer Settings", doc=self.selected_doc):
            try:
                if (
                    not per_sheet_psettings
                    and not self.selected_print_setting.use_sheet_size
                ):
                    print_mgr.PrintSetup.CurrentPrintSetting = (
                        self.selected_print_setting.print_settings
                    )
                if not (
                    IS_REVIT_2022_OR_NEWER
                    and self.selected_printer == "Revit Internal Printer"
                ):
                    print_mgr.SelectNewPrintDriver(self.selected_printer)
                print_mgr.PrintRange = DB.PrintRange.Current
            except Exception as set_print_error:
                forms.alert(
                    "Print setting is incompatible with printer.",
                    expanded=coreutils.get_exception_message(set_print_error),
                )
                return
            if target_sheets:
                if self.export_dwg.IsChecked:
                    with forms.ProgressBar(
                        step=1,
                        title="Exporting PDF & DWGs... " + "{value} of {max_value}",
                        cancellable=True,
                    ) as pb1:
                        progress_total = len(target_sheets) * 2
                        progress_count = 1
                        for sheet in target_sheets:
                            if pb1.cancelled:
                                break
                            else:
                                if sheet.printable:
                                    if sheet.print_filename:
                                        print_filepath = op.join(
                                            dir_path, sheet.print_filename
                                        )
                                        print_mgr.PrintToFileName = print_filepath

                                        # set the per-sheet print settings if required
                                        if per_sheet_psettings:
                                            print_mgr.PrintSetup.CurrentPrintSetting = (
                                                sheet.print_settings
                                            )

                                        if self._verify_print_filename(
                                            sheet.name, print_filepath
                                        ):
                                            try:
                                                pb1.update_progress(
                                                    progress_count, progress_total
                                                )
                                                progress_count += 1
                                                if (
                                                    IS_REVIT_2022_OR_NEWER
                                                    and self.selected_printer
                                                    == "Revit Internal Printer"
                                                ):
                                                    _params = (
                                                        sheet.print_settings.PrintParameters
                                                        if per_sheet_psettings
                                                        else self.selected_print_setting.print_params
                                                    )
                                                    optspdf = PrintUtils.pdf_opts(
                                                        print_params=_params,
                                                        sheets=[sheet.revit_sheet],
                                                        use_sheet_size=self.selected_print_setting.use_sheet_size,
                                                    )
                                                    PrintUtils.export_sheet_pdf(
                                                        dir_path,
                                                        sheet.revit_sheet,
                                                        optspdf,
                                                        doc,
                                                        sheet.print_filename,
                                                    )
                                                    self._completed_outputs.append(
                                                        print_filepath
                                                    )
                                                else:
                                                    print_mgr.SubmitPrint(
                                                        sheet.revit_sheet
                                                    )
                                            except Exception as e:
                                                logger.error(
                                                    "Failed to export PDF for sheet %s: %s",
                                                    sheet.number,
                                                    e,
                                                )

                                            try:
                                                pb1.update_progress(
                                                    progress_count, progress_total
                                                )
                                                progress_count += 1
                                                optsdwg = PrintUtils.dwg_opts()
                                                PrintUtils.export_sheet_dwg(
                                                    dir_path,
                                                    sheet.revit_sheet,
                                                    optsdwg,
                                                    doc,
                                                    sheet.print_filename,
                                                )
                                                self._completed_outputs.append(
                                                    op.splitext(print_filepath)[0]
                                                    + ".dwg"
                                                )
                                            except Exception as e:
                                                logger.error(
                                                    "Failed to export DWG for sheet %s: %s",
                                                    sheet.number,
                                                    e,
                                                )
                                    else:
                                        progress_count += 2
                                        logger.debug(
                                            "Sheet %s does not have a valid file name.",
                                            sheet.number,
                                        )
                                else:
                                    progress_count += 2
                                    logger.debug(
                                        "Sheet %s is not printable. Skipping print.",
                                        sheet.number,
                                    )
                else:
                    with forms.ProgressBar(
                        step=1,
                        title="Exporting PDFs... " + "{value} of {max_value}",
                        cancellable=True,
                    ) as pb1:
                        progress_total = len(target_sheets)
                        progress_count = 1
                        for sheet in target_sheets:
                            if pb1.cancelled:
                                break
                            else:
                                if sheet.printable:
                                    if sheet.print_filename:
                                        print_filepath = op.join(
                                            dir_path, sheet.print_filename
                                        )

                                        print_mgr.PrintToFileName = print_filepath

                                        if per_sheet_psettings:
                                            print_mgr.PrintSetup.CurrentPrintSetting = (
                                                sheet.print_settings
                                            )

                                        if self._verify_print_filename(
                                            sheet.name, print_filepath
                                        ):
                                            try:
                                                pb1.update_progress(
                                                    progress_count, progress_total
                                                )
                                                progress_count += 1
                                                if (
                                                    IS_REVIT_2022_OR_NEWER
                                                    and self.selected_printer
                                                    == "Revit Internal Printer"
                                                ):
                                                    _params = (
                                                        sheet.print_settings.PrintParameters
                                                        if per_sheet_psettings
                                                        else self.selected_print_setting.print_params
                                                    )
                                                    optspdf = PrintUtils.pdf_opts(
                                                        print_params=_params,
                                                        sheets=[sheet.revit_sheet],
                                                        use_sheet_size=self.selected_print_setting.use_sheet_size,
                                                    )
                                                    PrintUtils.export_sheet_pdf(
                                                        dir_path,
                                                        sheet.revit_sheet,
                                                        optspdf,
                                                        doc,
                                                        sheet.print_filename,
                                                    )
                                                    self._completed_outputs.append(
                                                        print_filepath
                                                    )
                                                else:
                                                    print_mgr.SubmitPrint(
                                                        sheet.revit_sheet
                                                    )
                                            except Exception as e:
                                                logger.error(
                                                    "Failed to export PDF for sheet %s: %s",
                                                    sheet.number,
                                                    e,
                                                )

                                    else:
                                        progress_count += 1
                                        logger.debug(
                                            "Sheet %s does not have a valid file name.",
                                            sheet.number,
                                        )
                                else:
                                    progress_count += 1
                                    logger.debug(
                                        "Sheet %s is not printable. Skipping print.",
                                        sheet.number,
                                    )

    def _configure_print_manager(self, doc):
        print_mgr = self._get_printmanager(doc)
        print_mgr.PrintToFile = True
        if not (
            IS_REVIT_2022_OR_NEWER and self.selected_printer == "Revit Internal Printer"
        ):
            print_mgr.SelectNewPrintDriver(self.selected_printer)
        print_mgr.PrintRange = DB.PrintRange.Current
        return print_mgr

    def _sheet_print_params(self, sheet):
        if self.is_all_models:
            return sheet.print_settings.PrintParameters
        return self.selected_print_setting.print_params

    def _print_linked_sheets_in_order(self, target_sheets, dir_path):
        """Print sheets one by one, each through the model it belongs to.

        Handles a linked model and the All Models scope alike: the sheets of
        every model are exported with that model's print manager, so the
        output is one file per sheet. Combined files and DWG are not supported.
        """
        WARNED_PAPER_SIZES.clear()
        print_managers = {}
        for sheet in target_sheets:
            doc = sheet.revit_sheet.Document
            if doc.GetHashCode() not in print_managers:
                print_managers[doc.GetHashCode()] = self._configure_print_manager(doc)

        if self.selected_printer == "Revit Internal Printer":
            PrintUtils.open_dir(dir_path)

        if target_sheets:
            with forms.ProgressBar(
                step=1,
                title="Exporting Linked PDFs... " + "{value} of {max_value}",
                cancellable=True,
            ) as pb1:
                progress_total = len(target_sheets)
                progress_count = 1
                for sheet in target_sheets:
                    if pb1.cancelled:
                        break
                    else:
                        if sheet.printable:
                            if sheet.print_filename:
                                doc = sheet.revit_sheet.Document
                                print_mgr = print_managers[doc.GetHashCode()]
                                print_filepath = op.join(dir_path, sheet.print_filename)
                                print_mgr.PrintToFileName = print_filepath

                                if self._verify_print_filename(
                                    sheet.name, print_filepath
                                ):
                                    try:
                                        pb1.update_progress(
                                            progress_count, progress_total
                                        )
                                        progress_count += 1
                                        if (
                                            IS_REVIT_2022_OR_NEWER
                                            and self.selected_printer
                                            == "Revit Internal Printer"
                                        ):
                                            optspdf = PrintUtils.pdf_opts(
                                                print_params=self._sheet_print_params(
                                                    sheet
                                                ),
                                                sheets=[sheet.revit_sheet],
                                            )
                                            PrintUtils.export_sheet_pdf(
                                                dir_path,
                                                sheet.revit_sheet,
                                                optspdf,
                                                doc,
                                                sheet.print_filename,
                                            )
                                            self._completed_outputs.append(
                                                print_filepath
                                            )
                                        else:
                                            print_mgr.SubmitPrint(sheet.revit_sheet)
                                    except Exception as e:
                                        logger.error(
                                            "Failed to export PDF for sheet %s: %s",
                                            sheet.number,
                                            e,
                                        )
                            else:
                                progress_count += 1
                                logger.debug(
                                    "Sheet %s does not have a valid file name.",
                                    sheet.number,
                                )
                        else:
                            progress_count += 1
                            logger.debug(
                                "Sheet %s is not printable. Skipping print.",
                                sheet.number,
                            )

    def _reset_error(self):
        self.enable_element(self.print_b)
        self.hide_element(self.errormsg_block)
        self.errormsg_tb.Text = ""

    def _set_error(self, err_msg):
        if self.errormsg_tb.Text != err_msg:
            self.disable_element(self.print_b)
            self.show_element(self.errormsg_block)
            self.errormsg_tb.Text = err_msg

    def _update_print_indices(self, sheet_list):
        start_idx = self.index_start
        for idx, sheet in enumerate(sheet_list):
            sheet.print_index = INDEX_FORMAT.format(digits=self.index_digits).format(
                idx + start_idx
            )

    def _update_filename_template(self, template, value_type, value_getter):
        finder_pattern = r"{" + value_type + r":(.*?)}"
        for param_name in re.findall(finder_pattern, template):
            param_value = value_getter(param_name)
            repl_pattern = r"{" + value_type + ":" + param_name + r"}"
            if param_value:
                template = re.sub(repl_pattern, str(param_value), template)
            template = re.sub(repl_pattern, "", template)
        return template

    def _update_print_filename(self, template, sheet, project_info):
        # resolve sheet-level custom param values
        # get titleblock param values
        template = self._update_filename_template(
            template=template,
            value_type="tblock_param",
            value_getter=lambda x: (
                revit.query.get_param_value(
                    revit.query.get_param(sheet.revit_tblock, x)
                )
                or revit.query.get_param_value(
                    revit.query.get_param(sheet.revit_tblock_type, x)
                )
            ),
        )

        # get sheet param values
        template = self._update_filename_template(
            template=template,
            value_type="sheet_param",
            value_getter=lambda x: revit.query.get_param_value(
                revit.query.get_param(sheet.revit_sheet, x)
            ),
        )

        # get date for sortable list
        rev_date_str = sheet.revision.date or ""
        sortable_date = ""

        # Try to detect user's locale
        locale_tuple = locale.getdefaultlocale()
        user_locale = locale_tuple[0] if locale_tuple and locale_tuple[0] else "en_GB"
        dayfirst = not user_locale.startswith("en_US")

        # Try several common patterns
        date_formats = ["%d.%m.%y", "%m.%d.%y", "%d/%m/%y", "%m/%d/%y"]
        if not dayfirst:
            date_formats = ["%m.%d.%y", "%m/%d/%y", "%d.%m.%y", "%d/%m/%y"]

        for fmt in date_formats:
            try:
                parsed = datetime.datetime.strptime(rev_date_str, fmt)
                sortable_date = parsed.strftime("%Y%m%d")
                break
            except (ValueError, TypeError):
                continue

        sheet.revision_date_sortable = sortable_date
        # resolved the fixed formatters
        try:
            output_fname = template.format(
                index=sheet.print_index,
                number=sheet.number,
                name=sheet.name,
                name_dash=sheet.name.replace(" ", "-"),
                name_underline=sheet.name.replace(" ", "_"),
                current_date=coreutils.current_date(),
                issue_date=sheet.issue_date,
                rev_number=sheet.revision.number if sheet.revision else "",
                rev_desc=sheet.revision.desc if sheet.revision else "",
                rev_date=sheet.revision.date if sheet.revision else "",
                proj_name=project_info.name,
                proj_number=project_info.number,
                proj_building_name=project_info.building_name,
                proj_issue_date=project_info.issue_date,
                proj_org_name=project_info.org_name,
                proj_status=project_info.status,
                username=HOST_APP.username,
                revit_version=HOST_APP.version,
            )
        except Exception as ferr:
            output_fname = ""
            if isinstance(ferr, KeyError):
                self._set_error("Unknown key in selected naming format")
        # and set the sheet file name
        sheet.print_filename = output_fname

    def _update_print_filenames(self, sheet_list):
        naming_fmt = self.selected_naming_format
        if not naming_fmt:
            return
        sheets_by_doc = {}
        for sheet in sheet_list:
            doc = sheet.revit_sheet.Document
            sheets_by_doc.setdefault(doc.GetHashCode(), (doc, []))[1].append(sheet)
        for doc, doc_sheets in sheets_by_doc.values():
            self._update_doc_print_filenames(doc, doc_sheets, naming_fmt)

    def _update_doc_print_filenames(self, doc, sheet_list, naming_fmt):
        project_info = revit.query.get_project_info(doc=doc)
        template = naming_fmt.template
        # resolve project-level custom param values
        # project info param values
        template = self._update_filename_template(
            template=template,
            value_type="proj_param",
            value_getter=lambda x: revit.query.get_param_value(
                doc.ProjectInformation.LookupParameter(x)
            ),
        )

        # global param values
        template = self._update_filename_template(
            template=template,
            value_type="glob_param",
            value_getter=lambda x: revit.query.get_param_value(
                revit.query.get_global_parameter(x, doc=doc)
            ),
        )

        for sheet in sheet_list:
            self._update_print_filename(template, sheet, project_info)

    def _find_sheet_tblock(self, revit_sheet, tblocks):
        for tblock in tblocks:
            view_sheet = revit_sheet.Document.GetElement(tblock.OwnerViewId)
            if view_sheet.Id == revit_sheet.Id:
                return tblock

    def _get_sheet_printsettings(self, tblocks, psettings):
        tblock_printsettings = {}
        sheet_printsettings = {}
        for tblock in tblocks:
            tblock_psetting = None
            sheet = self.selected_doc.GetElement(tblock.OwnerViewId)
            # build a unique id for this tblock
            tblock_tform = tblock.GetTotalTransform()
            tblock_tid = get_elementid_value(tblock.GetTypeId())
            tblock_tid = (
                tblock_tid * 100 + tblock_tform.BasisX.X * 10 + tblock_tform.BasisX.Y
            )
            # can not use None as default. see notes below
            tblock_psetting = tblock_printsettings.get(tblock_tid, None)
            # if found a tblock print settings, assign that to sheet
            if tblock_psetting:
                sheet_printsettings[sheet.SheetNumber] = tblock_psetting
            # otherwise, analyse the tblock and determine print settings
            else:
                # try the type parameter "Print Setting"
                tblock_type = tblock.Document.GetElement(tblock.GetTypeId())
                if tblock_type:
                    psparam = tblock_type.LookupParameter("Print Setting")
                    if psparam:
                        psetting_name = psparam.AsString()
                        psparam_psetting = next(
                            (x for x in psettings if x.Name == psetting_name), None
                        )
                        if psparam_psetting:
                            tblock_psetting = TitleBlockPrintSettings(
                                psettings=[psparam_psetting], set_by_param=True
                            )
                # otherwise, try to detect applicable print settings
                # based on title block geometric properties
                if not tblock_psetting:
                    tblock_psetting = TitleBlockPrintSettings(
                        psettings=revit.query.get_titleblock_print_settings(
                            tblock, self.selected_printer, psettings
                        ),
                        set_by_param=False,
                    )
                # the analysis result might be None
                tblock_printsettings[tblock_tid] = tblock_psetting
                sheet_printsettings[sheet.SheetNumber] = tblock_psetting
        return sheet_printsettings

    def _reset_psettings(self):
        if self._init_psettings:
            print_mgr = self._get_printmanager()
            with revit.Transaction("Revert to Original Print Settings"):
                print_mgr.PrintSetup.CurrentPrintSetting = self._init_psettings

    def _update_index_slider(self):
        index_digits = coreutils.get_integer_length(
            len(self._scheduled_sheets) + self.index_start
        )
        self.index_slider.Minimum = max([index_digits, 2])
        self.index_slider.Maximum = self.index_slider.Minimum + 3

    # event handlers
    def doclist_changed(self, sender, args):
        self._setup_printers()
        self._setup_print_settings()
        self._setup_sheet_list()

    def _all_models_sheet_items(self):
        sheet_items = []
        seen_models = set()
        for model in [revit.doc] + list(revit.query.get_all_linkeddocs(doc=revit.doc)):
            if model.GetHashCode() in seen_models:
                continue
            seen_models.add(model.GetHashCode())
            tblocks = revit.query.get_elements_by_categories(
                [DB.BuiltInCategory.OST_TitleBlocks], doc=model
            )
            rev_cfg = DB.RevisionSettings.GetRevisionSettings(model)
            current_setting = clr_implementation(
                self._get_printmanager(model).PrintSetup.CurrentPrintSetting
            )
            for sheet in self.selected_sheetlist.get_sheets(doc=model):
                sheet_items.append(
                    ViewSheetListItem(
                        view_sheet=sheet,
                        view_tblock=self._find_sheet_tblock(sheet, tblocks),
                        print_settings=TitleBlockPrintSettings(
                            psettings=[current_setting], set_by_param=False
                        ),
                        rev_settings=rev_cfg,
                    )
                )
        return sheet_items

    def sheetlist_changed(self, sender, args):
        """Rebuild the sheet list after the model or the sheet index changed.

        In All Models mode the list holds the sheets of the host and every
        linked model, each with that model's current print setting, and the
        Model column is shown.
        """
        if self.is_all_models:
            if self.selected_sheetlist:
                self.hide_element(self.varsizeguide)
                self.hide_element(self.psettingcol)
                self.show_element(self.modelcol)
                self._scheduled_sheets = self._all_models_sheet_items()
                self._update_combine_option()
                self.options_changed(None, None)
            return

        self.hide_element(self.modelcol)
        print_settings = None
        tblocks = revit.query.get_elements_by_categories(
            [DB.BuiltInCategory.OST_TitleBlocks], doc=self.selected_doc
        )
        if self.selected_sheetlist and self.has_print_settings:
            rev_cfg = DB.RevisionSettings.GetRevisionSettings(revit.doc)
            if self.selected_print_setting.allows_variable_paper:
                sheet_printsettings = self._get_sheet_printsettings(
                    tblocks, revit.query.get_all_print_settings(doc=self.selected_doc)
                )
                self.show_element(self.varsizeguide)
                self.show_element(self.psettingcol)
                self._scheduled_sheets = [
                    ViewSheetListItem(
                        view_sheet=x,
                        view_tblock=self._find_sheet_tblock(x, tblocks),
                        print_settings=sheet_printsettings.get(x.SheetNumber, None),
                        rev_settings=rev_cfg,
                    )
                    for x in self.selected_sheetlist.get_sheets(doc=self.selected_doc)
                ]
            else:
                print_settings = self.selected_print_setting.print_settings
                self.hide_element(self.varsizeguide)
                self.hide_element(self.psettingcol)
                self._scheduled_sheets = [
                    ViewSheetListItem(
                        view_sheet=x,
                        view_tblock=self._find_sheet_tblock(x, tblocks),
                        print_settings=TitleBlockPrintSettings(
                            psettings=[print_settings], set_by_param=False
                        ),
                        rev_settings=rev_cfg,
                    )
                    for x in self.selected_sheetlist.get_sheets(doc=self.selected_doc)
                ]
        self._update_combine_option()
        # self._update_index_slider()
        self.options_changed(None, None)

    def printers_changed(self, sender, args):
        if not self.selected_printer:
            return
        if self.selected_printer != "Revit Internal Printer":
            self._get_printmanager().SelectNewPrintDriver(self.selected_printer)
        self._setup_print_settings()

    def options_changed(self, sender, args):
        if self._restoring_options:
            return
        self._reset_error()

        # update index digit range
        self._update_index_slider()

        # reverse sheet if reverse is set
        sheet_list = [x for x in self._scheduled_sheets]
        if self.reverse_print:
            sheet_list.reverse()

        if self.combine_cb.IsChecked:
            self.hide_element(self.order_sp)
            self.hide_element(self.namingformat_dp)
            self.hide_element(self.pfilename)
            self.export_dwg.IsChecked = False
            self.export_dwg.IsEnabled = False
        else:
            self.show_element(self.order_sp)
            self.show_element(self.namingformat_dp)
            self.show_element(self.pfilename)
            self.export_dwg.IsEnabled = True

        if self.is_all_models or self.selected_doc.IsLinked:
            self.export_dwg.IsChecked = False
            self.export_dwg.IsEnabled = False

        # decide whether to show the placeholders or not
        if not self.show_placeholders:
            self.indexspace_cb.IsEnabled = True
            # update print indices with placeholder sheets
            self._update_print_indices(sheet_list)
            # remove placeholders if requested
            printable_sheets = []
            for sheet in sheet_list:
                if sheet.printable:
                    printable_sheets.append(sheet)
            # update print indices without placeholder sheets
            if not self.include_placeholders:
                self._update_print_indices(printable_sheets)
            self.sheet_list = printable_sheets
        else:
            self.indexspace_cb.IsChecked = True
            self.indexspace_cb.IsEnabled = False
            # update print indices
            self._update_print_indices(sheet_list)
            # Show all sheets
            self.sheet_list = sheet_list

        self._all_sheets_list = list(self.sheet_list)
        self._apply_sheet_search()

        # update sheet naming formats
        self._update_print_filenames(sheet_list)

    def _models_share_filenames(self, sheet_list):
        sheets_by_filename = {}
        for sheet in sheet_list:
            if sheet.printable and sheet.print_filename:
                key = sheet.print_filename.lower()
                sheets_by_filename.setdefault(key, set()).add(
                    sheet.revit_sheet.Document.GetHashCode()
                )
        return any(len(models) > 1 for models in sheets_by_filename.values())

    def set_sheet_printsettings(self, sender, args):
        if self.selected_printable_sheets:
            # make sure none of the sheets has readonly print setting
            if any(x.read_only for x in self.selected_printable_sheets):
                forms.alert(
                    "Print settings has been set by titleblock "
                    "for one or more sheets and can only be changed "
                    "by modifying the titleblock print setting"
                )
                return

            all_psettings = [x for x in self.print_settings if x.is_user_defined]
            sheet_psettings = self.selected_printable_sheets[0].all_print_settings
            if sheet_psettings:
                options = {
                    "Matching Print Settings": self._get_psetting_items(
                        doc=self.selected_doc, psettings=sheet_psettings
                    ),
                    "All Print Settings": all_psettings,
                }
            else:
                options = all_psettings or []

            if options:
                psetting_item = forms.SelectFromList.show(
                    options,
                    name_attr="name",
                    group_selector_title="Print Settings:",
                    default_group="Matching Print Settings",
                    title="Select Print Setting",
                    item_container_template=self.Resources["printSettingsItem"],
                    width=450,
                    height=400,
                )
                if psetting_item:
                    for sheet in self.selected_printable_sheets:
                        sheet.print_settings = psetting_item
            else:
                forms.alert("There are no print settings in this model.")

    def sheet_selection_changed(self, sender, args):
        if self.selected_printable_sheets:
            return self.enable_element(self.sheetopts_wp)
        self.disable_element(self.sheetopts_wp)

    def validate_index_start(self, sender, args):
        args.Handled = re.match(r"[^0-9]+", args.Text)

    def rest_index(self, sender, args):
        self.indexstart_tb.Text = "0"

    def edit_formats(self, sender, args):
        editfmt_wnd = EditNamingFormatsWindow(
            "EditNamingFormats.xaml", start_with=self.selected_naming_format
        )
        editfmt_wnd.show_dialog()
        self.namingformat_cb.ItemsSource = editfmt_wnd.naming_formats
        self.namingformat_cb.SelectedItem = editfmt_wnd.selected_naming_format

    def copy_filenames(self, sender, args):
        if self.selected_sheets:
            filenames = [x.print_filename for x in self.selected_sheets]
            script.clipboard_copy("\n".join(filenames))

    def print_sheets(self, sender, args):
        if self.sheet_list:
            selected_only = False
            if self.selected_sheets:
                opts = forms.alert(
                    "You have a series of sheets selected. Do you want to "
                    "print the selected sheets or all sheets?",
                    options=["Only Selected Sheets", "All Scheduled Sheets"],
                )
                selected_only = opts == "Only Selected Sheets"

            target_sheets = self.selected_sheets if selected_only else self.sheet_list

            if self.is_all_models and self._models_share_filenames(target_sheets):
                forms.alert(_t("SameFileNameAcrossModels"))
                return

            if not self.combine_print:
                # verify all sheets have print settings
                if self.selected_print_setting.allows_variable_paper and not all(
                    x.print_settings for x in target_sheets
                ):
                    forms.alert(
                        "Not all sheets have a print setting assigned to them. "
                        "Select sheets and assign print settings."
                    )
                    return
                # confirm print if a lot of sheets are going to be printed
                printable_count = len([x for x in target_sheets if x.printable])
                if printable_count > 5:
                    # prepare warning message
                    sheet_count = len(target_sheets)
                    message = str(printable_count)
                    if printable_count != sheet_count:
                        message += " (out of {} total)".format(sheet_count)

                    if not forms.alert(
                        "Are you sure you want to print {} "
                        "sheets individually? The process can "
                        "not be cancelled.".format(message),
                        ok=False,
                        yes=True,
                        no=True,
                    ):
                        return
            elif (
                self.selected_print_setting is not None
                and self.selected_print_setting.allows_variable_paper
            ):
                forms.alert(
                    "Combined export is unavailable when paper sizes vary by sheet."
                )
                return
            dir_path = self._get_output_dir()
            if not dir_path:
                return
            replacement = self._replace_existing_outputs(dir_path, target_sheets)
            if replacement is None:
                return
            self._completed_outputs = []
            try:
                self.Close()
                if self.combine_print:
                    self._print_combined_sheets_in_order(target_sheets, dir_path)
                elif self.is_all_models or self.selected_doc.IsLinked:
                    self._print_linked_sheets_in_order(target_sheets, dir_path)
                else:
                    self._print_sheets_in_order(target_sheets, dir_path)
            finally:
                replacement.finish(
                    self._completed_outputs,
                    asynchronous=self.selected_printer != "Revit Internal Printer",
                )


def _saved_text(option_name, default):
    value = config.get_option(option_name, default)
    return default if value is None else str(value)


def _saved_sheet_lists():
    sheet_lists = config.get_option("sheet_lists", {})
    return sheet_lists if isinstance(sheet_lists, dict) else {}


def _check(checkbox, value):
    checkbox.IsChecked = bool(value)


def _check_if_enabled(checkbox, value):
    if checkbox.IsEnabled:
        _check(checkbox, value)


class _OutputReplacement(object):
    def __init__(self, paths):
        self.paths = sorted(set(paths))
        self.backups = _set_aside_files(_existing_files(self.paths))

    def finish(self, completed, asynchronous=False):
        if asynchronous:
            if self.backups:
                forms.alert(
                    "External printer completion cannot be verified. Previous files "
                    "were kept as .replaced backups. Keep them until you verify the new exports.",
                    expanded="\n".join(backup for _, backup in self.backups),
                )
            return
        confirmed = set(op.normcase(path) for path in completed)
        if all(
            op.normcase(path) in confirmed and op.isfile(path) for path in self.paths
        ):
            _delete_set_aside_files(self.backups)
            return
        for path in self.paths:
            if op.exists(path):
                try:
                    os.remove(path)
                except Exception as remove_err:
                    logger.warning(
                        "Could not remove partial export %s: %s", path, remove_err
                    )
        _put_back_files(self.backups)
        forms.alert(
            "Export did not complete. Previous files were restored where possible. "
            "Any backup that could not be restored remains at its .replaced path; "
            "check the output log for recovery details."
        )


class _LockedFileError(Exception):
    def __init__(self, path, cause):
        super(_LockedFileError, self).__init__(path)
        self.path = path
        self.cause = cause


def _existing_files(paths):
    unique = {}
    for path in paths:
        if op.exists(path):
            unique.setdefault(op.normcase(path), path)
    return sorted(unique.values(), key=op.normcase)


def _set_aside_files(paths):
    set_aside = []
    for path in paths:
        backup = _unused_backup_path(path)
        try:
            os.rename(path, backup)
        except Exception as rename_err:
            if not op.exists(path):
                continue
            _put_back_files(set_aside)
            raise _LockedFileError(path, rename_err)
        set_aside.append((path, backup))
    return set_aside


def _put_back_files(set_aside):
    for original, backup in set_aside:
        try:
            if op.exists(original):
                raise OSError("The output still exists; its backup has been retained")
            os.rename(backup, original)
        except Exception as restore_err:
            logger.warning(
                "Could not restore %s from %s: %s", original, backup, restore_err
            )


def _delete_set_aside_files(set_aside):
    for _, backup in set_aside:
        try:
            os.remove(backup)
        except Exception as remove_err:
            logger.warning("Could not delete replaced file %s: %s", backup, remove_err)


def _unused_backup_path(path):
    backup = path + ".replaced"
    suffix = 1
    while op.exists(backup):
        backup = "{}.replaced{}".format(path, suffix)
        suffix += 1
    return backup


def cleanup_sheetnumbers(doc):
    sheets = revit.query.get_sheets(doc=doc)
    with revit.Transaction("Cleanup Sheet Numbers", doc=doc):
        for sheet in sheets:
            sheet.SheetNumber = sheet.SheetNumber.replace(NPC, "")


def main():
    # verify model is printable
    forms.check_modeldoc(exitscript=True)
    # ensure there is nothing selected
    revit.selection.get_selection().clear()

    # TODO: add copy filenames to sheet list
    if EXEC_PARAMS.config_mode:
        open_docs = forms.select_open_docs(check_more_than_one=False)
        if open_docs:
            for open_doc in open_docs:
                cleanup_sheetnumbers(open_doc)
    else:
        PrintSheetsWindow("PrintSheets.xaml").ShowDialog()


main()
