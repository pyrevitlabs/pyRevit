# -*- coding: utf-8 -*-
# type: ignore
"""Section Box Navigator - Modeless window for section box navigation."""

from pyrevit import revit, script, forms
from pyrevit.coreutils import get_exception_message
from pyrevit.framework import System, Controls, Media
from pyrevit.revit import events, units
from pyrevit import DB
from pyrevit.coreutils import applocales

from sectionbox_navigation import (
    get_all_levels,
    get_all_grids,
    get_cardinal_direction,
    get_level_at,
    get_next_level_above,
    get_next_level_below,
    find_next_grid_in_direction,
)
from sectionbox_utils import (
    format_amount,
    is_2d_view,
    get_view_range_and_crop,
    section_box_from_crop,
    align_crop_by_transform,
    align_crop_by_shape,
)
from sbox.sbox_actions import toggle, hide, align_to_face, temp_switch
from sectionbox_preview import PreviewSession
from sectionbox_sources import create_box_from_chosen_source
from sectionbox_geometry import (
    get_box_info,
    get_crop_edit_blocker,
    get_section_box_info,
    get_section_box_face_info,
    select_best_face_for_direction,
    make_xy_transform_only,
)

# --------------------
# Initialize Variables
# --------------------

uidoc = None
doc = None
active_view = None

logger = script.get_logger()
output = script.get_output()
output.close_others()

my_config = script.get_config()

sb_form = None

length_unit = None
length_unit_label = None
length_unit_symbol_label = None

config_level_nudge_value = my_config.get_option("level_nudge_value", 1.64042)
config_grid_nudge_value = my_config.get_option("grid_nudge_value", 1.64042)
config_expand_nudge_value = my_config.get_option("expand_nudge_value", 1.64042)

TOLERANCE = 1e-5
LEVEL_TARGETS = ("top", "bottom", "both")
GRID_SIDE_STRINGS = {
    "north": "SideNorth",
    "south": "SideSouth",
    "east": "SideEast",
    "west": "SideWest",
}
EXPAND_DIRECTIONS = ("expand", "shrink")
DATAFILENAME = "SectionBox"
TEMP_DATAFILE = script.get_instance_data_file("SectionBoxTemp")
WINDOW_POSITION = "sbnavigator_window_pos"
SBNAV_WINDOW_KEY = "PYREVITTOOLS_SBNAV_WINDOW"
LIGHT_AND_DARK_BRUSHES = {
    "error": (Media.Brushes.Red, Media.Brushes.LightCoral),
    "warning": (Media.Brushes.Orange, Media.Brushes.Gold),
    "info": (Media.Brushes.Blue, Media.Brushes.LightSkyBlue),
    "success": (Media.Brushes.Green, Media.Brushes.LightGreen),
    "default_subtle": (Media.Brushes.Gray, Media.Brushes.LightGray),
    "default_text": (Media.Brushes.Black, Media.Brushes.White),
}


def theme_brush(name):
    """Return the brush for a status color in the current Revit theme."""
    light, dark = LIGHT_AND_DARK_BRUSHES[name]
    return dark if forms.is_dark_theme() else light


def initialize_globals():
    global uidoc, doc, active_view
    global length_unit, length_unit_label, length_unit_symbol_label
    global level_nudge_value, grid_nudge_value, expand_nudge_value

    uidoc = revit.uidoc
    doc = revit.doc
    active_view = revit.active_view

    length_unit, length_unit_label, _, length_unit_symbol_label = units.get_unit_info(
        DB.SpecTypeId.Length, doc
    )

    level_nudge_value = DB.UnitUtils.Convert(
        config_level_nudge_value, DB.UnitTypeId.Feet, length_unit
    )
    grid_nudge_value = DB.UnitUtils.Convert(
        config_grid_nudge_value, DB.UnitTypeId.Feet, length_unit
    )
    expand_nudge_value = DB.UnitUtils.Convert(
        config_expand_nudge_value, DB.UnitTypeId.Feet, length_unit
    )


# --------------------
# Helper Functions
# --------------------


def on_view_or_doc_changed(sender, args):
    try:
        try:
            doc_changed = revit.doc != doc
        except Exception:
            # old doc was invalidated (all docs closed then a new one opened)
            doc_changed = True
        if doc_changed:
            try:
                initialize_globals()
            except Exception:
                if sb_form:
                    sb_form.Dispatcher.Invoke(System.Action(sb_form._on_no_document))
                return
            if sb_form:
                sb_form.Dispatcher.Invoke(System.Action(sb_form._on_document_available))
                sb_form.Dispatcher.Invoke(
                    System.Action(sb_form.update_grids_and_levels)
                )
        if not sb_form:
            return
        sb_form.Dispatcher.Invoke(System.Action(sb_form.update_window_title))
        sb_form.Dispatcher.Invoke(System.Action(sb_form.update_info))
        sb_form.sync_preview_view()
        logger.debug("Form updated due to view or document change.")
    except Exception as ex:
        logger.exception("Failed to update form: {}".format(ex))


def on_doc_closed(sender, args):
    try:
        if any(True for _ in (revit.docs or [])):
            return  # at least one document still open
        if sb_form:
            sb_form.Dispatcher.Invoke(System.Action(sb_form._on_no_document))
    except Exception as ex:
        logger.exception("Failed to handle doc close: {}".format(ex))


def create_preview_mesh(section_box, color):
    """Create a mesh for DC3D preview."""
    try:
        mesh = revit.dc3dserver.Mesh.from_boundingbox(
            section_box, color, black_edges=False
        )
        return mesh
    except Exception:
        logger.exception("Error creating preview mesh.")
        return None


def show_preview_mesh(box, preview_server):
    color = DB.ColorWithTransparency(100, 150, 255, 150)
    mesh = create_preview_mesh(box, color)
    if mesh:
        preview_server.meshes = [mesh]
        uidoc.RefreshActiveView()


def create_adjusted_box(
    info, min_x=0, max_x=0, min_y=0, max_y=0, min_z=0, max_z=0, new_transform=None
):
    """
    Create a new bounding box with adjustments applied.

    Args:
        info: Section box info dictionary from get_section_box_info()
        min_x, max_x, min_y, max_y, min_z, max_z: Adjustments to apply
        new_transform: Optional new transform (if None, uses existing)

    Returns:
        DB.BoundingBoxXYZ or None if invalid dimensions
    """
    min_point = info["min_point"]
    max_point = info["max_point"]
    transform = new_transform if new_transform else info["transform"]

    new_min = DB.XYZ(
        min_point.X + min_x,
        min_point.Y + min_y,
        min_point.Z + min_z,
    )

    new_max = DB.XYZ(
        max_point.X + max_x,
        max_point.Y + max_y,
        max_point.Z + max_z,
    )

    # Validate dimensions
    if new_max.X <= new_min.X or new_max.Y <= new_min.Y or new_max.Z <= new_min.Z:
        return None

    new_box = DB.BoundingBoxXYZ()
    new_box.Min = new_min
    new_box.Max = new_max
    new_box.Transform = transform

    return new_box


# --------------------
# Main Form
# --------------------


class SectionBoxNavigatorForm(forms.WPFWindow):
    """Modeless form for section box navigation."""

    resolve_theme = True

    def __init__(self, xaml_file_name):
        forms.WPFWindow.__init__(self, xaml_file_name, handle_esc=False)
        self.syncing_preview = False
        self.preview = PreviewSession(
            output,
            self,
            self.get_locale_string,
            DATAFILENAME,
            lambda: bool(self.chkIncludeLinks.IsChecked),
            lambda: (self.all_levels, self.all_grids),
            self.sync_after_preview_change,
            self.on_preview_hidden,
            config=my_config,
        )

        self.move_buttons = list(self._find_move_buttons(self.Content))
        self.MaxHeight = System.Windows.SystemParameters.WorkArea.Height

        self.chkIncludeLinks.IsChecked = my_config.get_option("chkLinks_state", False)
        self.chkPreview.IsChecked = my_config.get_option("chkPreview_state", True)
        self.rbLevel.IsChecked = my_config.get_option("rbLevel_state", True)
        self.rbLevelNudge.IsChecked = not self.rbLevel.IsChecked
        self.rbGrid.IsChecked = my_config.get_option("rbGrid_state", True)
        self.rbGridNudge.IsChecked = not self.rbGrid.IsChecked

        self.current_view = revit.active_view
        self.update_window_title()
        self.current_length_unit = length_unit
        self.all_levels = None
        self.all_grids = None
        self.update_grids_and_levels()
        self.preview_server = None

        # Initialize DC3D Server
        try:
            self.preview_server = revit.dc3dserver.Server(
                name="Section Box Navigator Preview",
                description="Preview for section box adjustments",
            )
        except Exception:
            logger.warning("Could not initialize DC3D server")

        self.pending_action = None

        self.update_fields_with_unit_dependencies()
        self.update_info()
        self.update_grid_status()
        self.update_expand_actions_status()
        self.update_dropdown_visibility()

        self.Closed += self.form_closed
        script.restore_window_position(self)
        self.show()
        if my_config.get_option("chkShow3D_state", False):
            self.chkShow3D.IsChecked = True

    def _on_theme_refresh(self):
        """Redo what a Revit theme switch does not repaint by itself."""
        forms.WPFWindow._on_theme_refresh(self)
        self.update_grid_status()
        self.update_expand_actions_status()
        self.clear_status_message(1)
        self.sync_preview_view()

    def update_window_title(self):
        view = revit.active_view
        if not view:
            return

        if isinstance(view, DB.View3D):
            navigator_type = self.get_locale_string("SectionBoxNavigatorTitle")
        elif is_2d_view(view):
            navigator_type = self.get_locale_string("CropBoxNavigatorTitle")
        else:
            navigator_type = self.get_locale_string("UnsupportedViewTypeTitle")

        self.Title = "{} | {}".format(navigator_type, revit.query.get_name(view))

    def update_fields_with_unit_dependencies(self):
        if not length_unit_symbol_label:
            self.show_element(self.project_unit_text)
            self.project_unit_text.Text = (
                self.get_locale_string("LengthLabelAdjust") + "\n" + length_unit_label
            )
        else:
            self.hide_element(self.project_unit_text)

        self.txtLevelNudgeAmount.Text = format_amount(level_nudge_value)
        self.txtLevelNudgeUnit.Text = length_unit_symbol_label or ""
        self.txtExpandAmount.Text = format_amount(expand_nudge_value)
        self.txtExpandUnit.Text = length_unit_symbol_label or ""
        self.txtGridNudgeAmount.Text = format_amount(grid_nudge_value)
        self.txtGridNudgeUnit.Text = length_unit_symbol_label or ""

    def update_dropdown_visibility(self):
        """Show/hide dropdown arrows based on Level mode."""
        visibility = (
            forms.WPF_VISIBLE if self.rbLevel.IsChecked else forms.WPF_COLLAPSED
        )

        self.btnTopUpDropdown.Visibility = visibility
        self.btnTopDownDropdown.Visibility = visibility
        self.btnBottomUpDropdown.Visibility = visibility
        self.btnBottomDownDropdown.Visibility = visibility
        self.btnBoxUpDropdown.Visibility = visibility
        self.btnBoxDownDropdown.Visibility = visibility

    def update_grids_and_levels(self):
        """Updates grids and levels"""
        self.all_levels = get_all_levels(doc, self.chkIncludeLinks.IsChecked)
        self.all_grids = get_all_grids(doc, self.chkIncludeLinks.IsChecked)

    def populate_level_menu(self, menu, direction, target):
        """Populate a level menu with all available levels in the given direction.

        Args:
            menu: StackPanel to populate with level buttons
            direction: 'up' or 'down'
            target: 'top', 'bottom', or 'both'
        """
        menu.Children.Clear()

        info = get_section_box_info(self.current_view, DATAFILENAME)
        if not info:
            return

        # Determine reference elevation based on target
        if target == "top":
            ref_elevation = info["transformed_max"].Z
        elif target == "bottom":
            ref_elevation = info["transformed_min"].Z
        elif target == "both":
            # For box movement, use the top elevation
            ref_elevation = info["transformed_max"].Z
        else:
            return

        # Collect all levels in the direction
        levels = []
        current_elevation = ref_elevation

        while True:
            if direction == "up":
                next_level, _ = get_next_level_above(
                    current_elevation, self.all_levels, TOLERANCE
                )
            else:
                next_level, _ = get_next_level_below(
                    current_elevation, self.all_levels, TOLERANCE
                )

            if not next_level:
                break

            levels.append(next_level)
            current_elevation = next_level.ProjectElevation

            # Limit to reasonable number of levels
            if len(levels) >= 20:
                break

        # Create buttons for each level
        for level in levels:
            level_elev = level.ProjectElevation

            is_valid = True

            if target == "top":
                if level_elev <= info["transformed_min"].Z:
                    is_valid = False

            elif target == "bottom":
                if level_elev >= info["transformed_max"].Z:
                    is_valid = False

            btn = Controls.Button()
            btn.Style = self.FindResource("LevelMenuItemStyle")

            # Disable buttons for invalid levels
            btn.IsEnabled = is_valid
            if not is_valid:
                btn.Opacity = 0.5

            # Format level name and elevation
            level_name = level.Name
            level_elev = units.format_length(level.ProjectElevation, doc)
            btn.Content = "{0} ({1})".format(level_name, level_elev)

            # Store level info in Tag
            btn.Tag = {
                "target": target,
                "direction": direction,
                "elevation": level.ProjectElevation,
            }

            # Wire up click and hover events
            btn.Click += self.btn_menu_item_click
            btn.MouseEnter += self.btn_preview_enter
            btn.MouseLeave += self.btn_preview_leave

            menu.Children.Add(btn)

        # If no levels found, add a disabled message
        if len(levels) == 0:
            lbl = Controls.TextBlock()
            lbl.Text = self.get_locale_string("NoLevelFoundInDirection")
            lbl.Margin = System.Windows.Thickness(10, 5, 10, 5)
            lbl.Foreground = theme_brush("default_subtle")
            menu.Children.Add(lbl)

    # ----------
    # STATUS MESSAGES
    # ----------

    def update_info(self):
        """Update the information display."""
        try:
            # I assume the event handler is sometimes faster than the init, causing a initial error message
            # therefore safeguard with:
            if not hasattr(self, "current_view"):
                return
            try:
                last_view = self.current_view.Id
            except Exception:
                # current_view was invalidated (doc closed/reopened); reset it
                self.current_view = revit.active_view
                if not self.current_view:
                    return
                last_view = None  # treat as view changed so status clears
            self.current_view = revit.active_view

            if self.current_length_unit != length_unit:
                self.current_length_unit = length_unit
                self.update_fields_with_unit_dependencies()

            self.update_move_tooltips()

            is_3d_view = isinstance(self.current_view, DB.View3D)
            is_2d_view_active = is_2d_view(self.current_view)
            is_plan_view = is_2d_view(self.current_view, only_plan=True)

            self.levelNavigationGroup.IsEnabled = is_3d_view
            self.gridNavigationGroup.IsEnabled = is_3d_view or is_2d_view_active
            self.expansionGroup.IsEnabled = is_3d_view or is_2d_view_active
            self.btnToggleBox.IsEnabled = is_3d_view or is_2d_view_active
            self.btnHideBox.IsEnabled = is_3d_view or is_2d_view_active
            self.btnAlignBoxToFace.IsEnabled = is_3d_view
            self.btnTempSwitch.IsEnabled = is_3d_view or is_2d_view_active
            self.btnAlignToView.IsEnabled = is_3d_view or is_plan_view

            if is_2d_view_active:
                self.btnAlignToView.Content = self.get_locale_string("AlignWith3DView")
                if last_view != self.current_view.Id:
                    self.clear_status_message()

            elif is_3d_view:
                self.btnAlignToView.Content = self.get_locale_string("AlignWith2DView")
                if last_view != self.current_view.Id:
                    self.clear_status_message()

            if not is_3d_view or not self.current_view.IsSectionBoxActive:
                has_crop_box = is_2d_view_active and self.current_view.CropBoxActive
                self.txtTopLevelAbove.Text = (
                    "" if has_crop_box else self._get_no_box_text()
                )
                self.txtTopPosition.Text = ""
                self.txtTopLevelBelow.Text = ""
                self.txtBottomLevelAbove.Text = ""
                self.txtBottomPosition.Text = ""
                self.txtBottomLevelBelow.Text = ""
                return

            info = get_section_box_info(self.current_view, DATAFILENAME)
            if not info:
                return

            transformed_max = info["transformed_max"]
            transformed_min = info["transformed_min"]

            # Get levels
            top_level_above, top_level_above_elevation = get_next_level_above(
                transformed_max.Z, self.all_levels, TOLERANCE
            )
            top_level_below, top_level_below_elevation = get_next_level_below(
                transformed_max.Z, self.all_levels, TOLERANCE
            )
            bottom_level_above, bottom_level_above_elevation = get_next_level_above(
                transformed_min.Z, self.all_levels, TOLERANCE
            )
            bottom_level_below, bottom_level_below_elevation = get_next_level_below(
                transformed_min.Z, self.all_levels, TOLERANCE
            )

            if top_level_above_elevation:
                top_level_above_elevation = units.format_length(
                    top_level_above_elevation, doc
                )
            if top_level_below_elevation:
                top_level_below_elevation = units.format_length(
                    top_level_below_elevation, doc
                )
            if bottom_level_above_elevation:
                bottom_level_above_elevation = units.format_length(
                    bottom_level_above_elevation, doc
                )
            if bottom_level_below_elevation:
                bottom_level_below_elevation = units.format_length(
                    bottom_level_below_elevation, doc
                )

            # Update top info
            if top_level_above:
                self.txtTopLevelAbove.Text = self.get_locale_string(
                    "AboveTopFormat"
                ).format(top_level_above.Name, top_level_above_elevation)
            else:
                self.txtTopLevelAbove.Text = self.get_locale_string("NoLevelAboveTop")
            if top_level_below:
                self.txtTopLevelBelow.Text = self.get_locale_string(
                    "BelowTopFormat"
                ).format(top_level_below.Name, top_level_below_elevation)
            else:
                self.txtTopLevelBelow.Text = self.get_locale_string("NoLevelBelowTop")

            self.txtTopPosition.Text = self._position_text(
                "TopOfBoxFormat", transformed_max.Z
            )

            # Update bottom info
            if bottom_level_above:
                self.txtBottomLevelAbove.Text = self.get_locale_string(
                    "AboveBottomFormat"
                ).format(bottom_level_above.Name, bottom_level_above_elevation)
            else:
                self.txtBottomLevelAbove.Text = self.get_locale_string(
                    "NoLevelAboveBottom"
                )
            if bottom_level_below:
                self.txtBottomLevelBelow.Text = self.get_locale_string(
                    "BelowBottomFormat"
                ).format(bottom_level_below.Name, bottom_level_below_elevation)
            else:
                self.txtBottomLevelBelow.Text = self.get_locale_string(
                    "NoLevelBelowBottom"
                )

            self.txtBottomPosition.Text = self._position_text(
                "BottomOfBoxFormat", transformed_min.Z
            )

        except Exception:
            logger.exception("Error updating info.")

    def _position_text(self, key, elevation):
        text = self.get_locale_string(key).format(units.format_length(elevation, doc))
        level = get_level_at(elevation, self.all_levels, TOLERANCE)
        if not level:
            return text
        return "{}  {}".format(
            text, self.get_locale_string("AtLevelFormat").format(level.Name)
        )

    def _get_no_box_text(self):
        key = "NoSectionBoxActive"
        if is_2d_view(self.current_view):
            key = "NoCropBoxActive"
        return self.get_locale_string(key)

    def show_status_message(self, column, message, message_type="info"):
        """
        Display a status message in the appropriate column's status section.

        Args:
            column: 1 (Vertical), 2 (Grid), 3 (Expand/Actions)
            message: Text to display
            message_type: "info", "error", "warning", "success" (for color coding)
        """
        try:
            color = theme_brush(message_type.lower())

            def update_ui():
                if column == 1:
                    self.txtVerticalStatus.Text = message
                    self.txtVerticalStatus.Foreground = color
                elif column == 2:
                    self.txtGridStatus.Text = message
                    self.txtGridStatus.Foreground = color
                elif column == 3:
                    self.txtExpandActionsStatus.Text = message
                    self.txtExpandActionsStatus.Foreground = color

            self.Dispatcher.Invoke(System.Action(update_ui))
        except Exception as ex:
            logger.error("Error showing status message: {}".format(ex))

    def clear_status_message(self, column=None):
        """Clear the status message for the specified column."""
        try:

            def update_ui():
                if column == 1:
                    self.txtVerticalStatus.Text = ""
                elif column == 2:
                    self.txtGridStatus.Text = ""
                elif column == 3:
                    self.txtExpandActionsStatus.Text = ""
                elif column is None:
                    self.txtVerticalStatus.Text = ""
                    self.txtGridStatus.Text = ""
                    self.txtExpandActionsStatus.Text = ""

            self.Dispatcher.Invoke(System.Action(update_ui))
        except Exception as ex:
            logger.error("Error clearing status message: {}".format(ex))

    def _on_no_document(self):
        """Disable all controls and clear status when no documents are open."""
        self.Content.IsEnabled = False
        self.preview.close()
        self.on_preview_hidden()
        self.hide_element(self.project_unit_text)
        self.txtVerticalStatus.Text = ""
        self.txtGridStatus.Text = ""
        self.txtExpandActionsStatus.Text = ""
        self.txtTopLevelAbove.Text = ""
        self.txtTopPosition.Text = ""
        self.txtTopLevelBelow.Text = ""
        self.txtBottomLevelAbove.Text = ""
        self.txtBottomPosition.Text = ""
        self.txtBottomLevelBelow.Text = ""

    def _on_document_available(self):
        """Re-enable all controls when a document becomes available."""
        self.Content.IsEnabled = True

    def update_grid_status(self):
        """Update the grid navigation status display."""
        try:

            def update_ui():
                info = get_box_info(self.current_view, DATAFILENAME)
                if not info:
                    self.txtGridStatus.Text = self._get_no_box_text()
                    self.txtGridStatus.Foreground = theme_brush("default_subtle")
                    return

                # Get current grid position info if needed
                self.txtGridStatus.Text = "..."
                self.txtGridStatus.Foreground = theme_brush("default_text")

            self.Dispatcher.Invoke(System.Action(update_ui))
        except Exception as ex:
            logger.error("Error updating grid status: {}".format(ex))

    def update_expand_actions_status(self):
        """Update the expand/shrink and actions status display."""
        try:

            def update_ui():
                info = get_box_info(self.current_view, DATAFILENAME)
                if not info:
                    self.txtExpandActionsStatus.Text = self._get_no_box_text()
                    self.txtExpandActionsStatus.Foreground = theme_brush(
                        "default_subtle"
                    )
                    return

                self.txtExpandActionsStatus.Text = "..."
                self.txtExpandActionsStatus.Foreground = theme_brush("default_text")

            self.Dispatcher.Invoke(System.Action(update_ui))
        except Exception as ex:
            logger.error("Error updating expand/actions status: {}".format(ex))

    # ----------
    # ACTIONS
    # ----------

    def execute_action(self, params):
        """Execute an action in Revit context."""
        try:
            action_type = params["action"]

            if action_type == "level_move":
                self.do_level_move(params)
            elif action_type == "toggle":
                self.do_toggle()
            elif action_type == "hide":
                self.do_hide()
            elif action_type == "align_to_face":
                self.do_align_to_face()
            elif action_type == "temp_switch":
                self.do_temp_switch()
            elif action_type == "expand_shrink":
                self.do_expand_shrink(params)
            elif action_type == "align_to_2d_view":
                self.do_align_to_2d_view(params)
            elif action_type == "align_to_3d_view":
                self.do_align_to_3d_view(params)
            elif action_type == "grid_move":
                self.do_grid_move(params)

            self.Dispatcher.Invoke(System.Action(self.update_info))
            self.preview.sync_box(revit.active_view)

        except Exception as ex:
            logger.exception("Error executing action: {}".format(ex))

    def do_level_move(self, params):
        """Move section box to level or by nudge amount."""
        target = params.get("target")  # 'top, 'bottom', 'both'
        direction = params.get("direction")  # 'up', 'down'
        nudge_amount = params.get("nudge_amount", 0)
        do_not_apply = params.get("do_not_apply", False)
        elevation = params.get(
            "elevation", None
        )  # picked from the level menu item preview

        info = get_section_box_info(self.current_view, DATAFILENAME)
        if not info:
            return None if do_not_apply else False

        move = self.plan_level_move(info, target, direction, nudge_amount, elevation)
        if "error" in move:
            if move["error"] and not do_not_apply:
                self.show_status_message(
                    1, self.get_locale_string(move["error"]), "error"
                )
            return None

        top_distance = move["top"]
        bottom_distance = move["bottom"]

        # Store level information for status messages
        next_top_level = move["top_level"]
        next_bottom_level = move["bottom_level"]

        # Create adjusted box
        if do_not_apply:
            new_box = create_adjusted_box(
                info,
                min_z=bottom_distance,
                max_z=top_distance,
            )
            return new_box

        # Apply the adjustment
        if self.adjust_section_box(
            min_z_change=bottom_distance,
            max_z_change=top_distance,
            min_x_change=0,
            max_x_change=0,
            min_y_change=0,
            max_y_change=0,
        ):
            # Success - show informative message
            if self.rbLevel.IsChecked and not elevation:
                # Level mode - show which level we moved to
                if target == "both":
                    if next_top_level and next_bottom_level:
                        self.show_status_message(
                            1,
                            self.get_locale_string("BoxMovedFormat").format(
                                direction, next_top_level.Name, next_bottom_level.Name
                            ),
                            "success",
                        )
                elif target == "top":
                    if next_top_level:
                        self.show_status_message(
                            1,
                            self.get_locale_string("TopMovedFormat").format(
                                direction, next_top_level.Name
                            ),
                            "success",
                        )
                elif target == "bottom":
                    if next_bottom_level:
                        self.show_status_message(
                            1,
                            self.get_locale_string("BottomMovedFormat").format(
                                direction, next_bottom_level.Name
                            ),
                            "success",
                        )
            elif elevation:
                self.show_status_message(
                    1,
                    self.get_locale_string("TopMovedFormat").format(
                        direction, "as selected"
                    ),
                    "success",
                )
                # Close all popups
                self.popupTopUp.IsOpen = False
                self.popupTopDown.IsOpen = False
                self.popupBottomUp.IsOpen = False
                self.popupBottomDown.IsOpen = False
                self.popupBoxUp.IsOpen = False
                self.popupBoxDown.IsOpen = False
            else:
                # Nudge mode - show nudge amount
                nudge_display = units.format_length(abs(nudge_amount), doc)

                self.show_status_message(
                    1,
                    self.get_locale_string("NudgedFormat").format(
                        target, nudge_display, direction
                    ),
                    "success",
                )

    def plan_level_move(self, info, target, direction, nudge_amount=0, elevation=None):
        """Work out where a level button, level menu item or nudge moves the box.

        The click, the hover preview and the button tooltip all use this result.

        Args:
            info (dict): section box info of the view.
            target (str): "top", "bottom" or "both".
            direction (str): "up" or "down".
            nudge_amount (float): distance in feet used in nudge mode.
            elevation (float | None): elevation picked from a level menu.

        Returns:
            dict: ``top`` and ``bottom`` distances in feet with ``top_level``
            and ``bottom_level`` (the levels snapped to, or None); or only
            ``error``, the locale key of why the box cannot move, which is
            None when there is nothing to say.
        """
        low = info["transformed_min"].Z
        high = info["transformed_max"].Z
        move = {"top": 0, "bottom": 0, "top_level": None, "bottom_level": None}

        if (
            self.rbLevel.IsChecked and elevation is None
        ):  # for levels at elevation 0.0 'not elevation:' won't work
            find_next = (
                get_next_level_above if direction == "up" else get_next_level_below
            )
            if target in ("top", "both"):
                move["top_level"], _ = find_next(high, self.all_levels, TOLERANCE)
            if target in ("bottom", "both"):
                move["bottom_level"], _ = find_next(low, self.all_levels, TOLERANCE)
            top_level, bottom_level = move["top_level"], move["bottom_level"]
            if target == "both" and not (top_level and bottom_level):
                return {"error": "CannotFindLevelsInDirection"}
            if target in ("top", "bottom") and not (top_level or bottom_level):
                return {"error": "NoLevelFoundInDirection"}
            new_high = top_level.ProjectElevation if top_level else high
            new_low = bottom_level.ProjectElevation if bottom_level else low
            if new_high <= new_low:
                return {"error": "WouldCreateInvalidBox"}
            move["top"] = new_high - high
            move["bottom"] = new_low - low

        elif (
            elevation is not None
        ):  # for levels at elevation 0.0 'elif elevation:' won't work
            if target == "top":
                if elevation <= low:
                    return {"error": "WouldCreateInvalidBox"}
                move["top"] = elevation - high
            elif target == "bottom":
                if elevation >= high:
                    return {"error": "WouldCreateInvalidBox"}
                move["bottom"] = elevation - low
            elif target == "both":
                move["top"] = move["bottom"] = elevation - high
            else:
                return {"error": None}

        else:
            distance = nudge_amount if direction == "up" else -nudge_amount
            if target in ("top", "both"):
                move["top"] = distance
            if target in ("bottom", "both"):
                move["bottom"] = distance

        return move

    def do_expand_shrink(self, params):
        """Expand or shrink the section box in all directions."""
        amount = params.get("amount", 0)
        is_expand = params.get("is_expand", True)

        # Calculate the adjustment (negative for shrink)
        adjustment = amount if is_expand else -amount

        depth_adjustment = adjustment if isinstance(self.current_view, DB.View3D) else 0
        if self.adjust_section_box(
            min_x_change=-adjustment,
            max_x_change=adjustment,
            min_y_change=-adjustment,
            max_y_change=adjustment,
            min_z_change=-depth_adjustment,
            max_z_change=depth_adjustment,
        ):
            # Success - show informative message
            amount_display = units.format_length(amount, doc)
            operation = (
                self.get_locale_string("Expanded")
                if is_expand
                else self.get_locale_string("Shrunk")
            )
            self.show_status_message(
                3,
                operation
                + " "
                + self.get_locale_string("ExpandedShrunkByFormat").format(
                    amount_display
                ),
                "success",
            )

    def do_grid_move(self, params):
        """Move section box side to next grid line or by nudge amount."""
        target = params.get("target")  # 'north', 'south', 'east', 'west'
        direction = params.get("direction")  # 'in', 'out'
        direction_name = "{} {}".format(target, direction)
        nudge_amount = params.get("nudge_amount", 0)
        do_not_apply = params.get("do_not_apply", False)

        info = get_box_info(self.current_view, DATAFILENAME)
        if not info:
            return None if do_not_apply else False

        cardinal_dir = target
        move = self.plan_grid_move(info, target, direction, nudge_amount)
        if "error" in move:
            if move["error"] and not do_not_apply and not move.get("silent"):
                self.show_status_message(
                    2,
                    self.get_locale_string(move["error"]).format(
                        direction_name.upper()
                    ),
                    move.get("message_type", "error"),
                )
            return None

        min_x_change = move["min_x"]
        max_x_change = move["max_x"]
        min_y_change = move["min_y"]
        max_y_change = move["max_y"]
        grid = move["grid"]

        # Create adjusted box if in preview mode
        if do_not_apply:
            new_box = create_adjusted_box(
                info,
                min_x_change,
                max_x_change,
                min_y_change,
                max_y_change,
                0,
                0,
            )
            return new_box

        # Apply the adjustment
        if self.adjust_section_box(
            min_x_change=min_x_change,
            max_x_change=max_x_change,
            min_y_change=min_y_change,
            max_y_change=max_y_change,
            min_z_change=0,
            max_z_change=0,
        ):
            # Success - show informative message
            if self.rbGrid.IsChecked:
                # Get grid name
                grid_name = self._grid_name(grid)
                direction_display = cardinal_dir.upper()
                self.show_status_message(
                    2,
                    self.get_locale_string("MovedToGridFormat").format(
                        grid_name, direction_display
                    ),
                    "success",
                )
            else:
                # Nudge mode
                nudge_display = units.format_length(nudge_amount, doc)

                direction_display = cardinal_dir.upper()
                self.show_status_message(
                    2,
                    self.get_locale_string("NudgedInDirectionFormat").format(
                        nudge_display, direction_display
                    ),
                    "success",
                )

    def _grid_name(self, grid):
        if grid:
            if hasattr(grid, "Element"):
                return grid.Element.Name
            if hasattr(grid, "Name"):
                return grid.Name
        return self.get_locale_string("Unknown")

    def plan_grid_move(self, info, target, direction, nudge_amount=0):
        """Work out how a grid or nudge button moves one side of the box.

        The click, the hover preview and the button tooltip all use this result.
        The directions follow the view: the camera in 3D, the sheet in 2D.

        Args:
            info (dict): section or crop box info of the view.
            target (str): "north", "south", "east" or "west".
            direction (str): "out" to grow the box, "in" to shrink it.
            nudge_amount (float): distance in feet used in nudge mode.

        Returns:
            dict: ``min_x``, ``max_x``, ``min_y``, ``max_y`` changes in feet
            and ``grid`` (the grid snapped to, or None); or ``error``, the
            locale key of why the side cannot move, or None. ``silent`` marks
            an error a click does not report, ``message_type`` how it does.
        """
        is_3d_view = isinstance(self.current_view, DB.View3D)

        # Get cardinal direction vector - this represents which FACE we want to move
        face_direction = get_cardinal_direction(target, self.current_view)

        # Transform to local coordinates
        transform = info["transform"]
        inverse_transform = transform.Inverse
        local_face_direction = inverse_transform.OfVector(face_direction)

        # Determine which axis the face is on
        abs_x = abs(local_face_direction.X)
        abs_y = abs(local_face_direction.Y)

        min_x_change = 0
        max_x_change = 0
        min_y_change = 0
        max_y_change = 0
        grid = None

        if self.rbGrid.IsChecked:
            # Grid mode - snap to next grid line
            # Get faces and select the face we want to move
            faces = get_section_box_face_info(info)
            _, face_info = select_best_face_for_direction(faces, face_direction)

            if not face_info:
                return {"error": "CouldNotDetermineFace"}

            # Determine the search direction:
            # "-out": search away from center (same as face direction)
            # "-in": search toward center (opposite of face direction)
            search_direction = (
                face_direction if direction == "out" else face_direction.Negate()
            )
            # if view is parallel to grid we won't find a solution, check flattened
            flat = DB.XYZ(search_direction.X, search_direction.Y, 0)
            if flat.GetLength() < TOLERANCE:
                return {"error": "NoGridFoundFormat", "silent": is_3d_view}

            # Find next grid in the search direction
            grid, intersection = find_next_grid_in_direction(
                face_info["center"], search_direction, self.all_grids, TOLERANCE
            )

            if not grid:
                return {"error": "NoGridFoundFormat"}

            # Calculate how far to move
            move_vector = intersection - face_info["center"]
            move_distance = move_vector.DotProduct(search_direction)

            if abs(move_distance) < TOLERANCE:
                return {"error": "AlreadyAtGridLine", "message_type": "info"}

            # Convert movement to local coordinates
            local_move_vector = inverse_transform.OfVector(move_vector)

            # Apply movement based on which face we're moving
            if abs_x > abs_y:
                # Face is on X axis
                if local_face_direction.X > 0:
                    max_x_change = local_move_vector.X
                else:
                    min_x_change = local_move_vector.X
            else:
                # Face is on Y axis
                if local_face_direction.Y > 0:
                    max_y_change = local_move_vector.Y
                else:
                    min_y_change = local_move_vector.Y

        else:
            # Nudge mode - move by specified amount
            # Determine the actual movement direction:
            # "-out": move away from center (same as face direction)
            # "-in": move toward center (opposite of face direction)
            movement_direction = (
                face_direction if direction == "out" else face_direction.Negate()
            )
            # if view is parallel to grid we won't find a solution, check flattened
            flat = DB.XYZ(movement_direction.X, movement_direction.Y, 0)
            if is_3d_view and flat.GetLength() < TOLERANCE:
                return {"error": None}

            # Get the movement in local coordinates
            local_movement = inverse_transform.OfVector(movement_direction).Multiply(
                nudge_amount
            )

            # Apply movement based on which face we're moving
            if abs_x > abs_y:
                # Face is on X axis
                if local_face_direction.X > 0:
                    max_x_change = local_movement.X
                else:
                    min_x_change = local_movement.X
            else:
                # Face is on Y axis
                if local_face_direction.Y > 0:
                    max_y_change = local_movement.Y
                else:
                    min_y_change = local_movement.Y

        return {
            "min_x": min_x_change,
            "max_x": max_x_change,
            "min_y": min_y_change,
            "max_y": max_y_change,
            "grid": grid,
        }

    def do_align_to_2d_view(self, params):
        """Align section box to a 2D view's range and crop."""
        view_data = params.get("view_data")
        if not view_data:
            return

        top_elevation = view_data.get("top_elevation", None)
        bottom_elevation = view_data.get("bottom_elevation", None)
        crop_box = view_data.get("crop_box", None)
        is_section = view_data.get("is_section", False)

        if not is_section and (top_elevation is None or bottom_elevation is None):
            self.show_status_message(
                1, self.get_locale_string("CouldNotGetViewRange"), "error"
            )
            return

        new_box = DB.BoundingBoxXYZ()

        if is_section:
            if not crop_box:
                self.show_status_message(
                    3, self.get_locale_string("CouldNotGetCropBox"), "error"
                )
                return
            new_box = section_box_from_crop(crop_box)

        elif crop_box:
            # For floor plans, use the existing logic
            xy_transform = make_xy_transform_only(crop_box.Transform)
            new_box.Min = DB.XYZ(crop_box.Min.X, crop_box.Min.Y, bottom_elevation)
            new_box.Max = DB.XYZ(crop_box.Max.X, crop_box.Max.Y, top_elevation)
            new_box.Transform = xy_transform
        else:
            # Fallback box
            source_view = view_data.get("view", None)
            elements = revit.query.get_all_elements_in_view(source_view)
            if not elements:
                self.show_status_message(
                    3, self.get_locale_string("NoCropboxOrElements"), "error"
                )
                return
            boxes = [
                b for b in [el.get_BoundingBox(source_view) for el in elements] if b
            ]
            min_x = min(b.Min.X for b in boxes if b)
            min_y = min(b.Min.Y for b in boxes if b)
            max_x = max(b.Max.X for b in boxes if b)
            max_y = max(b.Max.Y for b in boxes if b)
            new_box.Min = DB.XYZ(min_x, min_y, bottom_elevation)
            new_box.Max = DB.XYZ(max_x, max_y, top_elevation)

        # Show preview and ask for confirmation
        show_preview_mesh(new_box, self.preview_server)
        result = forms.alert(
            self.get_locale_string("ApplySectionBoxFormat").format(
                view_data["view"].Name
            ),
            title=self.get_locale_string("ConfirmSectionBox"),
            ok=True,
            cancel=True,
        )

        # Hide preview
        if self.preview_server:
            self.preview_server.meshes = []
            uidoc.RefreshActiveView()

        # Apply if confirmed
        if result:
            with revit.Transaction("Align to View"):
                self.current_view.SetSectionBox(new_box)
            self.show_status_message(
                3,
                self.get_locale_string("SectionBoxAlignedFormat").format(
                    view_data["view"].Name
                ),
                "success",
            )

    def do_align_to_3d_view(self, params):
        view_data = params.get("view_data")
        if not view_data:
            return

        section_box = view_data.get("section_box")
        if section_box is None:
            return

        is_view_plan = isinstance(self.current_view, DB.ViewPlan)

        scope_box_param = self.current_view.get_Parameter(
            DB.BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP
        )
        has_scope_box = (
            scope_box_param is not None
            and scope_box_param.AsElementId() != DB.ElementId.InvalidElementId
        )

        # Both alignment methods only support plan views without a scope box.
        if not is_view_plan:
            self.show_status_message(
                3,
                self.get_locale_string("UnsupportedViewType"),
                "warning",
            )
            return

        if has_scope_box:
            self.show_status_message(
                3,
                self.get_locale_string("ScopeBoxApplied"),
                "warning",
            )
            return

        result = forms.alert(
            "How should the 2D view be aligned to the 3D section box?",
            title="Align View to 3D View",
            options=[
                "Rotate Crop Element",
                "Set Crop Shape",
                "Cancel",
            ],
        )

        if result == "Cancel":
            return

        # The crop element needs to be activated in a separate transaction
        # before it can reliably be accessed/transformed.
        with revit.Transaction("Activate CropBox"):
            if not self.current_view.CropBoxActive:
                self.current_view.CropBoxActive = True

            if not self.current_view.CropBoxVisible:
                self.current_view.CropBoxVisible = True

        if result == "Rotate Crop Element":
            success = align_crop_by_transform(
                doc,
                self.current_view,
                section_box,
            )

        elif result == "Set Crop Shape":
            success = align_crop_by_shape(
                doc,
                self.current_view,
                section_box,
            )

        else:
            return

        if success:
            self.show_status_message(
                3,
                self.get_locale_string("CropBoxAlignedFormat").format(
                    view_data["view"].Name
                ),
                "success",
            )
        else:
            self.show_status_message(
                3,
                self.get_locale_string("UnsupportedViewType"),
                "warning",
            )

    def do_toggle(self):
        """Toggle section or crop box."""
        if isinstance(self.current_view, DB.View3D):
            was_active = self.current_view.IsSectionBoxActive
            if not was_active and not get_section_box_info(
                self.current_view, DATAFILENAME
            ):
                self.do_create_box_from_source()
                return
            toggle(doc, DATAFILENAME)
            is_now_active = self.current_view.IsSectionBoxActive
        elif is_2d_view(self.current_view):
            was_active = self.current_view.CropBoxActive
            with revit.Transaction("Toggle CropBox Active State"):
                self.current_view.CropBoxActive = not was_active
            is_now_active = self.current_view.CropBoxActive
        else:
            return
        if was_active != is_now_active:
            state = (
                self.get_locale_string("Activated")
                if is_now_active
                else self.get_locale_string("Deactivated")
            )
            self.show_status_message(3, "Box " + state, "success")
        else:
            self.show_status_message(
                3, self.get_locale_string("BoxToggleFailed"), "error"
            )

    def do_create_box_from_source(self):
        """Create a missing section box from a source the user chooses."""
        source = create_box_from_chosen_source(
            self.current_view, self.get_locale_string
        )
        if source:
            self.show_status_message(
                3,
                self.get_locale_string("BoxCreatedFormat").format(source),
                "success",
            )

    def do_hide(self):
        """Hide or Unhide section or crop box."""
        try:
            if isinstance(self.current_view, DB.View3D):
                was_hidden = hide(doc)
            elif is_2d_view(self.current_view):
                was_hidden = self.current_view.CropBoxVisible
                with revit.Transaction("Toggle CropBox Visibility"):
                    self.current_view.CropBoxVisible = not was_hidden
            else:
                return
            state = (
                self.get_locale_string("Hidden")
                if not was_hidden
                else self.get_locale_string("Unhidden")
            )
            self.show_status_message(3, "Box " + state, "success")
        except Exception:
            self.show_status_message(
                3, self.get_locale_string("ErrorInBoxVisibility"), "error"
            )

    def do_align_to_face(self):
        """Align to face"""
        if not isinstance(self.current_view, DB.View3D):
            return
        try:
            align_to_face(doc, uidoc)
            self.show_status_message(
                3, self.get_locale_string("SectionBoxAlignedToFace"), "success"
            )
        except Exception as ex:
            # User might have cancelled, don't show error for cancellation
            if "cancelled" not in str(ex).lower() and "cancel" not in str(ex).lower():
                self.show_status_message(
                    3,
                    self.get_locale_string("FailedToAlignToFaceFormat").format(
                        get_exception_message(ex)
                    ),
                    "error",
                )

    def do_temp_switch(self):
        """Set or restore an element-based temporary box on a 3D view."""
        if isinstance(self.current_view, DB.View3D):
            target_view = self.current_view
        elif is_2d_view(self.current_view):
            selected_view = forms.select_views(
                multiple=False,
                filterfunc=lambda view: isinstance(view, DB.View3D),
                doc=doc,
                title=self.get_locale_string("Select3DViewForTempBox"),
            )
            if not selected_view:
                return
            target_view = selected_view
        else:
            return

        try:
            result = temp_switch(doc, TEMP_DATAFILE, target_view=target_view)
            if result == "cancelled":
                return
            if result is None:
                raise RuntimeError("Could not set or restore a temporary section box")

            if target_view.Id != self.current_view.Id:
                uidoc.ActiveView = target_view

            self.show_status_message(
                3, self.get_locale_string("SuccessTempSwitch"), "success"
            )
        except Exception as ex:
            # User might have cancelled, don't show error for cancellation
            if "cancelled" not in str(ex).lower() and "cancel" not in str(ex).lower():
                self.show_status_message(
                    3,
                    self.get_locale_string("FailedTempSwitch").format(
                        get_exception_message(ex)
                    ),
                    "error",
                )

    def adjust_section_box(
        self,
        min_x_change=0,
        max_x_change=0,
        min_y_change=0,
        max_y_change=0,
        min_z_change=0,
        max_z_change=0,
    ):
        """Unified method to adjust the section box in any direction."""
        info = get_box_info(self.current_view, DATAFILENAME)
        if not info:
            return False

        if not isinstance(self.current_view, DB.View3D):
            blocker = get_crop_edit_blocker(self.current_view)
            if blocker:
                is_expand_action = min_x_change and min_x_change == -max_x_change
                blocker_key = (
                    "CropBoxDrivenByScopeBox"
                    if blocker == "scope_box"
                    else "CropBoxHasCustomShape"
                )
                self.show_status_message(
                    3 if is_expand_action else 2,
                    self.get_locale_string(blocker_key),
                    "warning",
                )
                return False

        new_box = create_adjusted_box(
            info,
            min_x_change,
            max_x_change,
            min_y_change,
            max_y_change,
            min_z_change,
            max_z_change,
        )

        if not new_box:
            # Determine which column to show error in based on what changed
            # If only Z changed, it's column 1 (vertical)
            # If X or Y changed, it's column 2 (grid)
            # If all changed, it's column 3 (expand/shrink)
            if min_z_change != 0 or max_z_change != 0:
                if (
                    min_x_change == 0
                    and max_x_change == 0
                    and min_y_change == 0
                    and max_y_change == 0
                ):
                    self.show_status_message(
                        1,
                        self.get_locale_string("InvalidSectionBoxDimensions"),
                        "error",
                    )
                else:
                    self.show_status_message(
                        3,
                        self.get_locale_string("InvalidSectionBoxDimensions"),
                        "error",
                    )
            elif (
                min_x_change != 0
                or max_x_change != 0
                or min_y_change != 0
                or max_y_change != 0
            ):
                self.show_status_message(
                    2, self.get_locale_string("InvalidSectionBoxDimensions"), "error"
                )
            else:
                self.show_status_message(
                    3, self.get_locale_string("InvalidSectionBoxDimensions"), "error"
                )
            return False

        if isinstance(self.current_view, DB.View3D):
            with revit.Transaction("Adjust Section Box"):
                self.current_view.SetSectionBox(new_box)
        else:
            with revit.Transaction("Adjust Crop Box"):
                self.current_view.CropBox = new_box

        return True

    def show_preview(self, preview_type="level_nudge", params=None):
        """Show preview of adjusted section box."""
        if not self.preview_server or not self.chkPreview.IsChecked:
            return

        if not isinstance(self.current_view, DB.View3D):
            return

        try:
            info = get_section_box_info(self.current_view, DATAFILENAME)
            if not info:
                return

            preview_box = None

            if preview_type == "toggle":
                preview_box = create_adjusted_box(info)

            elif preview_type == "expand_shrink":
                adjustment = params.get("adjustment", 0)

                preview_box = create_adjusted_box(
                    info,
                    min_x=-adjustment,
                    max_x=adjustment,
                    min_y=-adjustment,
                    max_y=adjustment,
                    min_z=-adjustment,
                    max_z=adjustment,
                )

            elif preview_type == "box":
                preview_box = params.get("box")

            if not preview_box:
                return

            show_preview_mesh(preview_box, self.preview_server)

        except Exception as ex:
            logger.error("Error showing preview: {}".format(ex))

    def hide_preview(self):
        """Hide the preview."""
        if self.preview_server:
            try:
                self.preview_server.meshes = []
                uidoc.RefreshActiveView()
            except Exception as ex:
                logger.warning("Error hiding preview: {}".format(ex))

    # ----------
    # Helper Functions
    # ----------

    def _handle_level_move(self, tag):
        """Helper to handle level movement based on mode."""
        tag = self._normalize_tag(tag)
        target = tag["target"]
        direction = tag["direction"]
        elevation = tag["elevation"]
        try:
            distance = self._get_validated_nudge_amount(self.txtLevelNudgeAmount, 1)
            self.pending_action = {
                "action": "level_move",
                "target": target,
                "direction": direction,
                "nudge_amount": distance,
                "elevation": elevation,
            }
            events.execute_in_revit_context(self.execute_action, self.pending_action)

        except ValueError:
            self.show_status_message(
                1, self.get_locale_string("PleaseEnterValidNumber"), "warning"
            )
            return
        except Exception as ex:
            logger.error("Error in level nudge: {}".format(ex))
            self.show_status_message(
                1,
                self.get_locale_string("AnErrorOccurredFormat").format(
                    get_exception_message(ex)
                ),
                "error",
            )
            return

    def _handle_grid_move(self, tag):
        """Helper to handle grid movement."""
        tag = self._normalize_tag(tag)
        target = tag["target"]
        direction = tag["direction"]
        try:
            distance = self._get_validated_nudge_amount(self.txtGridNudgeAmount, 2)
            self.pending_action = {
                "action": "grid_move",
                "target": target,
                "direction": direction,
                "nudge_amount": distance,
            }
            events.execute_in_revit_context(self.execute_action, self.pending_action)

        except ValueError:
            self.show_status_message(
                2, self.get_locale_string("PleaseEnterValidNumber"), "warning"
            )
            return
        except Exception as ex:
            logger.error("Error in horizontal nudge: {}".format(ex))
            self.show_status_message(
                2,
                self.get_locale_string("AnErrorOccurredFormat").format(
                    get_exception_message(ex)
                ),
                "error",
            )
            return

    def _get_validated_nudge_amount(self, text_control, column=None, unit=None):
        """Extract and validate nudge amount from text control.

        Returns:
            float: Converted distance in internal units, or None if invalid
        """
        if unit is None:
            unit = length_unit
        try:
            distance_text = text_control.Text.strip()
            if column and not distance_text:
                self.show_status_message(
                    column, self.get_locale_string("PleaseEnterNudgeAmount"), "warning"
                )
                return None

            distance = float(distance_text)
            if column and distance <= 0:
                self.show_status_message(
                    column,
                    self.get_locale_string("AmountMustBeGreaterThanZero"),
                    "warning",
                )
                return None

            return DB.UnitUtils.ConvertToInternalUnits(distance, unit)

        except ValueError:
            self.show_status_message(
                column, self.get_locale_string("PleaseEnterValidNumber"), "warning"
            )
            return None

    def _normalize_tag(self, tag):
        # Dynamic Buttons
        if isinstance(tag, dict):
            return {
                "target": tag.get("target"),
                "direction": tag.get("direction"),
                "elevation": tag.get("elevation"),
            }

        # XAML hardcoded Buttons
        if isinstance(tag, str):
            parts = tag.split("-")

            target = parts[0]
            direction = parts[1]

            return {"target": target, "direction": direction, "elevation": None}

    # ----------
    # Button Handlers
    # ----------

    def btn_top_up_click(self, sender, e):
        """Move top up."""
        self._handle_level_move(sender.Tag)

    def btn_top_down_click(self, sender, e):
        """Move top down."""
        self._handle_level_move(sender.Tag)

    def btn_bottom_up_click(self, sender, e):
        """Move bottom up."""
        self._handle_level_move(sender.Tag)

    def btn_bottom_down_click(self, sender, e):
        """Move bottom down."""
        self._handle_level_move(sender.Tag)

    def btn_box_up_click(self, sender, e):
        """Move entire box up."""
        self._handle_level_move(sender.Tag)

    def btn_box_down_click(self, sender, e):
        """Move entire box down."""
        self._handle_level_move(sender.Tag)

    def btn_menu_item_click(self, sender, e):
        """Menu item click handling."""
        self._handle_level_move(sender.Tag)

    def btn_expansion_top_up_click(self, sender, e):
        """Expand the section box."""
        try:
            amount = self._get_validated_nudge_amount(self.txtExpandAmount, 3)
            self.pending_action = {
                "action": "expand_shrink",
                "amount": amount,
                "is_expand": True,
            }
            events.execute_in_revit_context(self.execute_action, self.pending_action)
        except ValueError:
            self.show_status_message(
                3,
                self.get_locale_string("PleaseEnterValidNumberForExpansion"),
                "warning",
            )
        except Exception as ex:
            logger.error("Error in expansion: {}".format(ex))
            self.show_status_message(
                3,
                self.get_locale_string("AnErrorOccurredWhileExpandingFormat").format(
                    get_exception_message(ex)
                ),
                "error",
            )

    def btn_expansion_top_down_click(self, sender, e):
        """Shrink the section box."""
        try:
            amount_text = self.txtExpandAmount.Text.strip()
            if not amount_text:
                self.show_status_message(
                    3, self.get_locale_string("PleaseEnterShrinkAmount"), "warning"
                )
                return

            amount = float(amount_text)
            if amount <= 0:
                self.show_status_message(
                    3,
                    self.get_locale_string("ShrinkAmountMustBeGreaterThanZero"),
                    "warning",
                )
                return

            amount = DB.UnitUtils.ConvertToInternalUnits(amount, length_unit)
            self.pending_action = {
                "action": "expand_shrink",
                "amount": amount,
                "is_expand": False,
            }
            events.execute_in_revit_context(self.execute_action, self.pending_action)
        except ValueError:
            self.show_status_message(
                3, self.get_locale_string("PleaseEnterValidNumberForShrink"), "warning"
            )
        except Exception as ex:
            logger.error("Error in shrink: {}".format(ex))
            self.show_status_message(
                3,
                self.get_locale_string("AnErrorOccurredWhileShrinkingFormat").format(
                    get_exception_message(ex)
                ),
                "error",
            )

    def btn_align_box_to_view_click(self, sender, e):
        """Align section box to a selected view."""
        # Select the view to align
        if isinstance(self.current_view, DB.View3D):
            selected_view = forms.select_views(
                multiple=False,
                filterfunc=is_2d_view,
                title=self.get_locale_string("Select2DViewForSectionBox"),
            )

            if not selected_view:
                return

            # Get view range and crop information
            view_data = get_view_range_and_crop(selected_view, doc)
            self.pending_action = {
                "action": "align_to_2d_view",
                "view_data": view_data,
            }

        elif is_2d_view(self.current_view, only_plan=True):
            selected_view = forms.select_views(
                multiple=False,
                filterfunc=lambda v: isinstance(v, DB.View3D),
                title=self.get_locale_string("Select3DViewToCopyFrom"),
            )
            if not selected_view:
                return

            info = get_section_box_info(selected_view, DATAFILENAME)
            section_box = info.get("box")
            if not section_box:
                self.show_status_message(
                    3, self.get_locale_string("View3DHasNoSectionBox"), "error"
                )
                return

            view_data = {
                "view_type": self.current_view.ViewType,
                "section_box": section_box,
                "view": self.current_view,
            }
            self.pending_action = {
                "action": "align_to_3d_view",
                "view_data": view_data,
            }

        else:
            return

        if not view_data:
            self.show_status_message(
                3, self.get_locale_string("CouldNotExtractViewInformation"), "error"
            )
            return

        events.execute_in_revit_context(self.execute_action, self.pending_action)

    def _find_move_buttons(self, node):
        for child in System.Windows.LogicalTreeHelper.GetChildren(node):
            if not isinstance(child, System.Windows.DependencyObject):
                continue
            if isinstance(child, Controls.Button) and self._is_move_tag(child.Tag):
                yield child
            for button in self._find_move_buttons(child):
                yield button

    def _is_move_tag(self, tag):
        if not isinstance(tag, str):
            return False
        target, _, direction = tag.partition("-")
        if target == "box":
            return direction in EXPAND_DIRECTIONS
        return target in LEVEL_TARGETS or target in GRID_SIDE_STRINGS

    def update_move_tooltips(self):
        """Refresh where every move and resize button would take the box now."""
        for button in self.move_buttons:
            self.update_move_tooltip(button)

    def update_move_tooltip(self, button):
        """Set one button's tooltip, or clear it when nothing can be said."""
        try:
            button.ToolTip = self.describe_move(button.Tag)
        except Exception as ex:
            logger.debug("Could not describe a move: {}".format(ex))
            button.ToolTip = None

    def describe_move(self, tag):
        """Say where the button with ``tag`` would take the box, or why it cannot.

        Grid directions follow the 3D camera, so the text is only current at
        the moment it is built. Returns None without a document or when a
        click would do nothing without a message.
        """
        if doc is None or self.current_view is None:
            return None
        target, _, direction = tag.partition("-")
        info = (
            get_section_box_info(self.current_view, DATAFILENAME)
            if target in LEVEL_TARGETS
            else get_box_info(self.current_view, DATAFILENAME)
        )
        if not info:
            return self._get_no_box_text()
        if target in LEVEL_TARGETS:
            return self._describe_level_move(info, target, direction)
        if not isinstance(self.current_view, DB.View3D):
            blocker = get_crop_edit_blocker(self.current_view)
            if blocker:
                return self.get_locale_string(
                    "CropBoxDrivenByScopeBox"
                    if blocker == "scope_box"
                    else "CropBoxHasCustomShape"
                )
        if target == "box":
            return self._describe_expand(info, direction)
        return self._describe_grid_move(info, target, direction)

    def _read_amount(self, text_control):
        """Return ``(feet, None)`` or ``(None, why the typed amount cannot be used)``."""
        text = text_control.Text.strip()
        if not text:
            return None, self.get_locale_string("PleaseEnterNudgeAmount")
        try:
            amount = float(text)
        except ValueError:
            return None, self.get_locale_string("PleaseEnterValidNumber")
        if amount <= 0:
            return None, self.get_locale_string("AmountMustBeGreaterThanZero")
        return DB.UnitUtils.ConvertToInternalUnits(amount, length_unit), None

    def _describe_level_move(self, info, target, direction):
        amount = 0
        if not self.rbLevel.IsChecked:
            amount, problem = self._read_amount(self.txtLevelNudgeAmount)
            if problem:
                return problem
        move = self.plan_level_move(info, target, direction, amount)
        if "error" in move:
            return self.get_locale_string(move["error"]) if move["error"] else None
        if not create_adjusted_box(info, min_z=move["bottom"], max_z=move["top"]):
            return self.get_locale_string("InvalidSectionBoxDimensions")
        prefix = "Tooltip" + {"top": "Top", "bottom": "Bottom", "both": "Box"}[target]
        if not self.rbLevel.IsChecked:
            sign = "+" if direction == "up" else "-"
            return self.get_locale_string(prefix + "NudgeFormat").format(
                sign + units.format_length(amount, doc)
            )
        described = []
        for level in (move["top_level"], move["bottom_level"]):
            if level:
                described.append(level.Name)
                described.append(units.format_length(level.ProjectElevation, doc))
        return self.get_locale_string(prefix + "LevelFormat").format(*described)

    def _describe_grid_move(self, info, target, direction):
        amount = 0
        if not self.rbGrid.IsChecked:
            amount, problem = self._read_amount(self.txtGridNudgeAmount)
            if problem:
                return problem
        move = self.plan_grid_move(info, target, direction, amount)
        if "error" in move:
            if not move["error"]:
                return None
            return self.get_locale_string(move["error"]).format(
                "{} {}".format(target, direction).upper()
            )
        if not create_adjusted_box(
            info, move["min_x"], move["max_x"], move["min_y"], move["max_y"]
        ):
            return self.get_locale_string("InvalidSectionBoxDimensions")
        side = self.get_locale_string(GRID_SIDE_STRINGS[target])
        if self.rbGrid.IsChecked:
            return self.get_locale_string("TooltipGridFormat").format(
                side, self._grid_name(move["grid"])
            )
        key = "TooltipSideOutFormat" if direction == "out" else "TooltipSideInFormat"
        return self.get_locale_string(key).format(
            side, units.format_length(amount, doc)
        )

    def _describe_expand(self, info, direction):
        amount, problem = self._read_amount(self.txtExpandAmount)
        if problem:
            return problem
        adjustment = amount if direction == "expand" else -amount
        depth = adjustment if isinstance(self.current_view, DB.View3D) else 0
        if not create_adjusted_box(
            info, -adjustment, adjustment, -adjustment, adjustment, -depth, depth
        ):
            return self.get_locale_string("InvalidSectionBoxDimensions")
        key = "TooltipExpandFormat" if direction == "expand" else "TooltipShrinkFormat"
        return self.get_locale_string(key).format(units.format_length(amount, doc))

    def btn_preview_enter(self, sender, e):
        """Refresh the button's tooltip and preview what it would do."""
        if self._is_move_tag(sender.Tag):
            self.update_move_tooltip(sender)
        if not self.chkPreview.IsChecked:
            return

        try:
            tag = self._normalize_tag(sender.Tag)

            target = tag["target"]
            direction = tag["direction"]
            elevation = tag["elevation"]

            is_level_button = target in ("top", "bottom", "both")
            is_grid_button = target in ("north", "east", "south", "west")
            is_expansion_button = target == "box"
            is_toggle_button = direction == "toggle"

            box = None

            if is_level_button:
                distance = self._get_validated_nudge_amount(self.txtLevelNudgeAmount)
                if not self.rbLevel.IsChecked and distance is None:
                    return

                params = {
                    "target": target,
                    "direction": direction,
                    "nudge_amount": distance,
                    "do_not_apply": True,
                    "elevation": elevation,
                }
                box = self.do_level_move(params)

            elif is_grid_button:
                distance = self._get_validated_nudge_amount(self.txtGridNudgeAmount)
                if not self.rbGrid.IsChecked and distance is None:
                    return

                params = {
                    "target": target,
                    "direction": direction,
                    "nudge_amount": distance,
                    "do_not_apply": True,
                    "elevation": elevation,
                }
                box = self.do_grid_move(params)

            elif is_expansion_button and not is_toggle_button:
                amount = self._get_validated_nudge_amount(self.txtExpandAmount)
                if amount is None:
                    return

                is_expand = tag["direction"] == "expand"
                adjustment = amount if is_expand else -amount

                info = get_section_box_info(self.current_view, DATAFILENAME)
                if info:
                    box = create_adjusted_box(
                        info,
                        min_x=-adjustment,
                        max_x=adjustment,
                        min_y=-adjustment,
                        max_y=adjustment,
                        min_z=-adjustment,
                        max_z=adjustment,
                    )

            # Show preview if we got a valid box
            if box:
                params = {"box": box}
                self.show_preview("box", params)
            elif is_toggle_button:
                self.show_preview("toggle")

        except Exception as ex:
            logger.exception("Error in preview: {}".format(ex))

    def btn_preview_leave(self, sender, e):
        """Hide preview when leaving buttons."""
        self.hide_preview()

    def btn_toggle_box_click(self, sender, e):
        """Toggle section box."""
        self.pending_action = {
            "action": "toggle",
        }
        events.execute_in_revit_context(self.execute_action, self.pending_action)

    def btn_hide_box_click(self, sender, e):
        """Hide/unhide section box."""
        self.pending_action = {
            "action": "hide",
        }
        events.execute_in_revit_context(self.execute_action, self.pending_action)

    def btn_align_box_to_face_click(self, sender, e):
        """Align section box to face."""
        self.pending_action = {
            "action": "align_to_face",
        }
        events.execute_in_revit_context(self.execute_action, self.pending_action)

    def btn_temp_switch_click(self, sender, e):
        """Set or restore an element-based temporary box on a 3D view."""
        self.pending_action = {
            "action": "temp_switch",
        }
        events.execute_in_revit_context(self.execute_action, self.pending_action)

    def chkIncludeLinks_checked(self, sender, e):
        """Refresh levels and grids when checkbox is toggled."""
        self.update_grids_and_levels()
        self.update_info()
        events.execute_in_revit_context(self.preview.sync_links)

    def chkShow3D_changed(self, sender, e):
        """Open or hide the 3D preview window."""
        if self.syncing_preview:
            return
        if self.chkShow3D.IsChecked:
            events.execute_in_revit_context(self.open_preview)
        else:
            self.preview.close()

    def open_preview(self):
        """Open the 3D preview in API context, or explain why it cannot open.

        Runs after the toggle was ticked, so it does nothing when the toggle
        was unticked again or the navigator closed in the meantime.
        """
        if not self.chkShow3D.IsChecked or self.preview.shutting_down:
            return
        reason = None
        try:
            view = revit.active_view
            if not self.preview.supported:
                reason = "PreviewNeedsWebView2"
            elif not (isinstance(view, DB.View3D) or is_2d_view(view)):
                reason = "UnsupportedViewTypeTitle"
            elif not get_box_info(view, DATAFILENAME):
                reason = "PreviewNeedsBox"
            elif not self.preview.open(view):
                reason = "PreviewNeedsWebView2"
        except Exception as ex:
            logger.exception("Could not open the 3D preview: {}".format(ex))
            reason = "PreviewNeedsWebView2"
        if reason:
            self.Dispatcher.Invoke(System.Action(lambda: self.reject_preview(reason)))

    def reject_preview(self, reason):
        """Untick the preview toggle and say why it could not open."""
        self.on_preview_hidden()
        self.show_status_message(3, self.get_locale_string(reason), "warning")

    def on_preview_hidden(self):
        """Untick the preview toggle without reacting to the change."""

        def untick():
            self.syncing_preview = True
            self.chkShow3D.IsChecked = False
            self.syncing_preview = False

        self.Dispatcher.Invoke(System.Action(untick))

    def sync_after_preview_change(self):
        """Refresh the navigator after the preview moved the box."""
        self.Dispatcher.Invoke(System.Action(self.update_info))

    def sync_preview_view(self):
        """Show the active view in the preview, in API context."""
        try:
            self.preview.sync_view(revit.active_view)
        except Exception as ex:
            logger.exception("Could not update the 3D preview: {}".format(ex))

    # Grid Navigation Button Handlers

    def btn_grid_west_out_click(self, sender, e):
        """Move west side outward (west direction)."""
        self._handle_grid_move(sender.Tag)

    def btn_grid_west_in_click(self, sender, e):
        """Move west side inward (east direction)."""
        self._handle_grid_move(sender.Tag)

    def btn_grid_north_out_click(self, sender, e):
        """Move north side outward (north direction)."""
        self._handle_grid_move(sender.Tag)

    def btn_grid_north_in_click(self, sender, e):
        """Move north side inward (south direction)."""
        self._handle_grid_move(sender.Tag)

    def btn_grid_south_out_click(self, sender, e):
        """Move south side outward (south direction)."""
        self._handle_grid_move(sender.Tag)

    def btn_grid_south_in_click(self, sender, e):
        """Move south side inward (north direction)."""
        self._handle_grid_move(sender.Tag)

    def btn_grid_east_out_click(self, sender, e):
        """Move east side outward (east direction)."""
        self._handle_grid_move(sender.Tag)

    def btn_grid_east_in_click(self, sender, e):
        """Move east side inward (west direction)."""
        self._handle_grid_move(sender.Tag)

    def btn_top_up_dropdown_click(self, sender, e):
        """Show dropdown menu for top up levels."""
        if not self.rbLevel.IsChecked:
            return
        self.populate_level_menu(self.menuTopUp, "up", "top")
        self.popupTopUp.IsOpen = True

    def btn_top_down_dropdown_click(self, sender, e):
        """Show dropdown menu for top down levels."""
        if not self.rbLevel.IsChecked:
            return
        self.populate_level_menu(self.menuTopDown, "down", "top")
        self.popupTopDown.IsOpen = True

    def btn_bottom_up_dropdown_click(self, sender, e):
        """Show dropdown menu for bottom up levels."""
        if not self.rbLevel.IsChecked:
            return
        self.populate_level_menu(self.menuBottomUp, "up", "bottom")
        self.popupBottomUp.IsOpen = True

    def btn_bottom_down_dropdown_click(self, sender, e):
        """Show dropdown menu for bottom down levels."""
        if not self.rbLevel.IsChecked:
            return
        self.populate_level_menu(self.menuBottomDown, "down", "bottom")
        self.popupBottomDown.IsOpen = True

    def btn_box_up_dropdown_click(self, sender, e):
        """Show dropdown menu for box up levels."""
        if not self.rbLevel.IsChecked:
            return
        self.populate_level_menu(self.menuBoxUp, "up", "both")
        self.popupBoxUp.IsOpen = True

    def btn_box_down_dropdown_click(self, sender, e):
        """Show dropdown menu for box down levels."""
        if not self.rbLevel.IsChecked:
            return
        self.populate_level_menu(self.menuBoxDown, "down", "both")
        self.popupBoxDown.IsOpen = True

    def rb_level_mode_changed(self, sender, e):
        """Handle level/nudge mode radio button change."""
        self.update_dropdown_visibility()

    def form_closed(self, sender, args):
        """Cleanup when form is closed."""
        try:
            events.stop_events()

            script.save_window_position(self)
            self.preview.shutdown()

            # Cleanup form - shouldn't be necessary?
            global sb_form
            sb_form = None

            # Remove DC3D server
            if self.preview_server:
                try:
                    self.preview_server.remove_server()
                except Exception as ex:
                    logger.warning("Error removing DC3D server: {}".format(ex))

            # Refresh view - fetch fresh reference; cached uidoc may be stale
            try:
                _uidoc = revit.uidoc
                if _uidoc:
                    _uidoc.RefreshActiveView()
            except Exception:
                pass

            # Save nudge values and radio buttons
            level_nudge_value = self._get_validated_nudge_amount(
                self.txtLevelNudgeAmount
            )
            grid_nudge_value = self._get_validated_nudge_amount(self.txtGridNudgeAmount)
            expand_nudge_value = self._get_validated_nudge_amount(self.txtExpandAmount)
            if level_nudge_value is not None:
                my_config.set_option("level_nudge_value", level_nudge_value)
            if grid_nudge_value is not None:
                my_config.set_option("grid_nudge_value", grid_nudge_value)
            if expand_nudge_value is not None:
                my_config.set_option("expand_nudge_value", expand_nudge_value)
            my_config.set_option("rbLevel_state", self.rbLevel.IsChecked)
            my_config.set_option("rbGrid_state", self.rbGrid.IsChecked)
            my_config.set_option("chkLinks_state", self.chkIncludeLinks.IsChecked)
            my_config.set_option("chkPreview_state", self.chkPreview.IsChecked)
            my_config.set_option("chkShow3D_state", self.chkShow3D.IsChecked)
            script.save_config()

        except Exception:
            logger.exception("Error during cleanup.")

        finally:
            script.set_envvar(SBNAV_WINDOW_KEY, None)


# ---------
# Run main
# ---------


def ensure_box_exists(view, get_string):
    """Make sure the view has a box to navigate, offering to create one.

    Returns:
        bool: False when the user cancelled instead of providing a box.
    """
    if isinstance(view, DB.View3D):
        if view.IsSectionBoxActive:
            return True
        info = get_section_box_info(view, DATAFILENAME)
        stored_box = info.get("box") if info else None
        if stored_box:
            if forms.alert(
                get_string("StoredSectionBoxFound"),
                cancel=True,
                title=get_string("RestoreSectionBox"),
            ):
                with revit.Transaction("Restore SectionBox"):
                    view.SetSectionBox(stored_box)
            return True
    elif is_2d_view(view):
        if view.CropBoxActive:
            return True
    else:
        forms.alert(get_string("UnsupportedViewType"), exitscript=True)
    return bool(create_box_from_chosen_source(view, get_string))


if __name__ == "__main__":
    if not forms.activate_open_window(SBNAV_WINDOW_KEY):
        _xaml_path = script.get_bundle_file("SectionBoxNavigator.xaml")

        def _t(key):
            return applocales.get_locale_string_from_xaml(_xaml_path, key)

        try:
            initialize_globals()
            if not ensure_box_exists(active_view, _t):
                script.exit()

            sb_form = SectionBoxNavigatorForm("SectionBoxNavigator.xaml")
            script.set_envvar(SBNAV_WINDOW_KEY, sb_form)

            events.handle("view-activated", "doc-changed")(on_view_or_doc_changed)
            events.handle("doc-closed")(on_doc_closed)

        except Exception as ex:
            logger.exception("Error launching form: {}".format(ex))
            forms.alert(
                _t("AnErrorOccurredFormat").format(get_exception_message(ex)),
                title=_t("ErrorTitle"),
            )
