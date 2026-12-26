# -*- coding: utf-8 -*-
"""Modeless panel of sliders, checkboxes and value boxes bound to the parameters of the family being edited."""

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.revit import events, query
from pyrevit.framework import Controls, Input, Media, SolidColorBrush, Windows
from pyrevit.coreutils import applocales

import famslide_actions
import famslide_paramutils

logger = script.get_logger()

FAMSLIDE_WINDOW_KEY = "PYREVITTOOLS_FAMSLIDE_WINDOW"

# Path to the base XAML file, used to locate this bundle's
# FamSlideWindow.ResourceDictionary.<locale>.xaml files for translation
# lookups (see applocales.get_locale_string_from_xaml).
XAML_FILE = script.get_bundle_file("FamSlideWindow.xaml")


def _t(key):
    """str: localized string for `key`, falling back to `key` itself."""
    return applocales.get_locale_string_from_xaml(XAML_FILE, key)


# group_key -> resource dictionary key for that group's header text.
GROUP_TITLE_KEYS = {
    "value": "GroupTitleValue",
    "builtin": "GroupTitleBuiltin",
    "yesno": "GroupTitleYesNo",
}
GROUP_ORDER = ["value", "builtin", "yesno"]

# ParamRow.tags() returns stable ids (never localized) so the color
# lookup keeps working regardless of the active locale. TAG_LABEL_KEYS
# maps each id to the resource key for its display text.
TAG_COLORS = {
    "in_use": "#FFB48A00",
    "used_in_formula": "#FF7A3FA0",
    "has_formula": "#FFB33A3A",
    "built_in": "#FFCC5A1E",
    "instance": "#FF2E86C1",
    "type": "#FF1E8449",
    "associated": "#FF6C757D",
    "locked": "#FF566573",
}
TAG_TEXT_COLORS = {
    "in_use": "#FF000000",
    "used_in_formula": "#FFFFFFFF",
    "has_formula": "#FFFFFFFF",
    "built_in": "#FF000000",
    "instance": "#FF000000",
    "type": "#FFFFFFFF",
    "associated": "#FFFFFFFF",
    "locked": "#FFFFFFFF",
}
TAG_LABEL_KEYS = {
    "in_use": "TagInUse",
    "used_in_formula": "TagUsedInFormula",
    "has_formula": "TagHasFormula",
    "built_in": "TagBuiltIn",
    "instance": "TagInstance",
    "type": "TagType",
    "associated": "TagAssociated",
    "locked": "TagLocked",
}


def _solid_brush(argb_hex):
    return SolidColorBrush(Media.ColorConverter.ConvertFromString(argb_hex))


# module-level handle to the single live FamSlide window, so the
# doc-changed event hook (which pyRevit binds at import time, outside
# any instance) can reach it. None while no window is open.
ui = None


class FamSlideWindow(forms.WPFWindow):
    """Modeless FamSlide panel."""

    resolve_theme = True

    def __init__(self, xaml_file):
        forms.WPFWindow.__init__(self, xaml_file)

        self._rows = []
        self._show_editable_only = False
        self._show_labels = True
        self._expanded_state = {"value": True, "builtin": True, "yesno": True}
        # doc.Title -> {param_elementid: raw_value}. Keyed per family
        # document (not globally) so switching between open families
        # can't accidentally apply one family's preset to another.
        self._presets = {}
        self._units = None

        self._apply_locale()

        self.RefreshButton.Click += self.on_refresh_click
        self.ShuffleButton.Click += self.on_shuffle_click
        self.DeleteUnusedButton.Click += self.on_delete_unused_click
        self.ToggleEditableButton.Click += self.on_toggle_editable_click
        self.ToggleLabelsButton.Click += self.on_toggle_labels_click
        self.SavePresetButton.Click += self.on_save_preset_click
        self.RestorePresetButton.Click += self.on_restore_preset_click
        self.CloseButton.Click += self.on_close_click
        self.Closed += self.on_closed
        self._show_toggle_states()

        script.restore_window_position(self)

        self.refresh_from_document()

    def _apply_locale(self):
        """Push localized text into the XAML-defined controls.

        The XAML ships with English text as a design-time fallback;
        this overwrites it with the resource-dictionary string for the
        active locale (or leaves the English fallback untouched if no
        matching key is found - see get_locale_string_from_xaml).
        """
        self.RefreshButton.Content = _t("BtnRefresh")
        self.RefreshButton.ToolTip = _t("TooltipRefresh")
        self.ShuffleButton.ToolTip = _t("TooltipShuffle")
        self.DeleteUnusedButton.ToolTip = _t("TooltipDeleteUnused")
        self.ToggleEditableButton.ToolTip = _t("TooltipToggleEditable")
        self.ToggleLabelsButton.ToolTip = _t("TooltipToggleLabels")
        self.SavePresetButton.ToolTip = _t("TooltipSavePreset")
        self.RestorePresetButton.ToolTip = _t("TooltipRestorePreset")
        self.CloseButton.Content = _t("BtnClose")
        self.CloseButton.ToolTip = _t("TooltipClose")
        self.FamilyNameLabel.Text = _t("NoFamilyLoaded")

    # ------------------------------------------------------------------
    # document (re)loading - only ever called from a valid API context
    # (window construction, the doc-changed/view-activated hook, or
    # from inside a bridged callable)
    # ------------------------------------------------------------------
    def refresh_from_document(self):
        doc = revit.doc
        if doc is None or not doc.IsFamilyDocument:
            self.FamilyNameLabel.Text = _t("NoFamilyDocument")
            self.GroupsHost.Children.Clear()
            self._rows = []
            return

        self.FamilyNameLabel.Text = doc.Title
        self._units = doc.GetUnits()
        fm = doc.FamilyManager
        if fm.CurrentType is None:
            self.GroupsHost.Children.Clear()
            self._rows = []
            return
        self._rows = famslide_paramutils.classify_parameters(doc, fm)
        self._build_ui(fm)
        if doc.Title not in self._presets:
            self._presets[doc.Title] = self._capture_preset(doc)

    def _build_ui(self, fm):
        self.GroupsHost.Children.Clear()
        rows_by_group = dict((g, []) for g in GROUP_ORDER)
        for row in self._rows:
            rows_by_group[row.group].append(row)

        for group_key in GROUP_ORDER:
            group_rows = rows_by_group[group_key]
            if not group_rows:
                continue

            visible_rows = [
                r
                for r in group_rows
                if not (self._show_editable_only and not r.is_editable)
            ]
            if not visible_rows:
                continue

            expander = Controls.Expander()
            expander.Header = "{} ({})".format(
                _t(GROUP_TITLE_KEYS[group_key]), len(visible_rows)
            )
            expander.IsExpanded = self._expanded_state.get(group_key, True)
            expander.Margin = Windows.Thickness(0, 6, 0, 6)
            expander.Tag = group_key
            expander.Expanded += self.on_group_toggled
            expander.Collapsed += self.on_group_toggled

            body = Controls.StackPanel()
            for row in visible_rows:
                body.Children.Add(self._build_row(fm, row))
            expander.Content = body
            self.GroupsHost.Children.Add(expander)

    def _build_row(self, fm, row):
        outer = Controls.Border()
        outer.CornerRadius = Windows.CornerRadius(16)
        outer.SetResourceReference(
            Controls.Border.BackgroundProperty, "pyRevitControlBackgroundBrush"
        )
        outer.Margin = Windows.Thickness(0, 3, 0, 3)
        outer.Padding = Windows.Thickness(10, 6, 10, 6)

        # Built-in parameters can't be renamed or converted between
        # Instance/Type via the API, so there's nothing useful to put
        # in a context menu for them.
        if not row.is_builtin:
            outer.ContextMenu = self._build_context_menu(row)

        grid = Controls.Grid()
        col_name = Controls.ColumnDefinition()
        col_name.Width = Windows.GridLength(150)
        col_slider = Controls.ColumnDefinition()
        col_slider.Width = Windows.GridLength(1, Windows.GridUnitType.Star)
        col_value = Controls.ColumnDefinition()
        col_value.Width = Windows.GridLength(84)
        grid.ColumnDefinitions.Add(col_name)
        grid.ColumnDefinitions.Add(col_slider)
        grid.ColumnDefinitions.Add(col_value)

        name_panel = self._build_name_panel(row)
        Controls.Grid.SetColumn(name_panel, 0)
        grid.Children.Add(name_panel)

        input_control, value_display = self._build_input(fm, row)
        Controls.Grid.SetColumn(input_control, 1)
        grid.Children.Add(input_control)

        value_cell = self._build_value_cell(row, value_display)
        Controls.Grid.SetColumn(value_cell, 2)
        grid.Children.Add(value_cell)

        outer.Child = grid
        return outer

    def _build_name_panel(self, row):
        name_panel = Controls.StackPanel()
        name_panel.VerticalAlignment = Windows.VerticalAlignment.Center
        name_text = Controls.TextBlock()
        name_text.Text = row.name
        name_text.FontWeight = Windows.FontWeights.SemiBold
        name_text.TextWrapping = Windows.TextWrapping.Wrap
        name_panel.Children.Add(name_text)

        tags = row.tags()
        if self._show_labels and tags:
            tag_wrap = Controls.WrapPanel()
            tag_wrap.Margin = Windows.Thickness(0, 3, 0, 0)
            for tag in tags:
                tag_wrap.Children.Add(self._build_tag_pill(tag))
            name_panel.Children.Add(tag_wrap)
        return name_panel

    def _build_input(self, fm, row):
        """Return the control for the middle column and the text for the value cell.

        Yes/No parameters get a checkbox, numeric ones a slider, and text and
        element parameters an empty placeholder.
        """
        if row.group == "yesno":
            raw = fm.CurrentType.AsInteger(row.param)
            checkbox = Controls.CheckBox()
            checkbox.VerticalAlignment = Windows.VerticalAlignment.Center
            checkbox.HorizontalAlignment = Windows.HorizontalAlignment.Left
            checkbox.IsEnabled = row.is_editable
            checkbox.IsChecked = bool(raw)
            checkbox.Tag = row
            checkbox.Click += self.on_checkbox_click
            return checkbox, _t("ValueYes") if raw else _t("ValueNo")

        if row.storage_type in (DB.StorageType.Double, DB.StorageType.Integer):
            if row.storage_type == DB.StorageType.Double:
                current_raw = fm.CurrentType.AsDouble(row.param)
            else:
                current_raw = fm.CurrentType.AsInteger(row.param)

            lo, hi = famslide_paramutils.default_range(row, current_raw)

            slider = Controls.Slider()
            slider.Minimum = lo
            slider.Maximum = hi
            slider.Value = current_raw if current_raw is not None else lo
            slider.IsEnabled = row.is_editable
            slider.VerticalAlignment = Windows.VerticalAlignment.Center
            slider.Margin = Windows.Thickness(8, 0, 8, 0)
            slider.IsMoveToPointEnabled = True
            slider.SmallChange = famslide_paramutils.slider_step(self._units, row)
            slider.Tag = row
            slider.ValueChanged += self.on_slider_value_changed
            slider.PreviewMouseUp += self.on_slider_mouse_up
            slider.KeyUp += self.on_slider_key_up
            return slider, self._numeric_text(fm, row, current_raw)

        # String / ElementId user parameters: no meaningful slider.
        spacer = Controls.TextBlock()
        # AsValueString does not work for familyparameters
        # see https://jeremytammik.github.io/tbc/a/0245_family_param_value.htm
        value_display = None
        if row.storage_type == DB.StorageType.String:
            value_display = fm.CurrentType.AsString(row.param)
        elif row.storage_type == DB.StorageType.ElementId:
            value_display = self._referenced_name(fm, row.param)
        return spacer, value_display

    def _numeric_text(self, fm, row, current_raw):
        """str: the value Revit shows, formatted here when Revit gives none."""
        return fm.CurrentType.AsValueString(
            row.param
        ) or famslide_paramutils.format_value(self._units, row, current_raw)

    def _referenced_name(self, fm, param):
        try:
            value_el = revit.doc.GetElement(fm.CurrentType.AsElementId(param))
            return query.get_name(value_el) if value_el else None
        except Exception:
            logger.exception(
                "Failed reading the value of parameter %s", param.Definition.Name
            )
            return None

    def _build_value_cell(self, row, value_display):
        """Return the rounded value cell: a TextBox for editable rows, else a TextBlock.

        Border doesn't clip its Child to CornerRadius, so a control with its own
        opaque background (TextBox) paints square corners right over the rounded
        border. For editable rows we still need a real TextBox to type into, so
        we make its background transparent and zero out MinWidth (some base
        styles set a MinWidth that's wider than this column, which is what
        pushed text past the rounded edge). Read-only rows never need editing,
        so they get a TextBlock instead - TextBlock supports real ellipsis
        trimming, which a TextBox does not.
        """
        value_border = Controls.Border()
        value_border.CornerRadius = Windows.CornerRadius(14)
        value_border.SetResourceReference(
            Controls.Border.BackgroundProperty, "pyRevitControlBackgroundBrush"
        )
        value_border.SetResourceReference(
            Controls.Border.BorderBrushProperty, "pyRevitControlBorderBrush"
        )
        value_border.BorderThickness = Windows.Thickness(1)
        value_border.VerticalAlignment = Windows.VerticalAlignment.Center

        if row.is_editable:
            value_box = Controls.TextBox()
            value_box.Text = value_display
            value_box.Background = Media.Brushes.Transparent
            value_box.BorderThickness = Windows.Thickness(0)
            value_box.Padding = Windows.Thickness(6, 4, 6, 4)
            value_box.TextAlignment = Windows.TextAlignment.Center
            value_box.MinWidth = 0.0
            value_box.Tag = row
            value_box.KeyDown += self.on_value_box_key_down
            value_box.LostFocus += self.on_value_box_lost_focus
            value_border.Child = value_box
            row.value_cell = value_box
            row.shown_text = value_box.Text
        else:
            value_text = Controls.TextBlock()
            value_text.Text = value_display
            value_text.Padding = Windows.Thickness(6, 4, 6, 4)
            value_text.TextAlignment = Windows.TextAlignment.Center
            value_text.TextTrimming = Windows.TextTrimming.CharacterEllipsis
            value_text.VerticalAlignment = Windows.VerticalAlignment.Center
            if value_display:
                value_text.ToolTip = value_display
            value_border.Child = value_text
        return value_border

    def _build_tag_pill(self, tag_id):
        pill = Controls.Border()
        pill.Style = self.Resources["PillTag"]
        pill.Background = _solid_brush(TAG_COLORS.get(tag_id, "#FF8A8A8A"))
        text = Controls.TextBlock()
        text.Style = self.Resources["PillTagText"]
        text.Text = _t(TAG_LABEL_KEYS.get(tag_id, tag_id))
        text.Foreground = _solid_brush(TAG_TEXT_COLORS.get(tag_id, "#FF000000"))
        pill.Child = text
        return pill

    def _build_context_menu(self, row):
        """ContextMenu: right-click actions for a single parameter row.

        Only offered for non-built-in parameters (see _build_row).
        """
        menu = Controls.ContextMenu()

        rename_item = Controls.MenuItem()
        rename_item.Header = _t("MenuRename")
        rename_item.Tag = row
        rename_item.Click += self.on_rename_click
        menu.Items.Add(rename_item)

        # Formula-driven parameters are forced to be Type parameters by
        # Revit itself, so offering to flip them to Instance would only
        # fail - disable the item instead of letting the user hit an
        # avoidable error.
        toggle_item = Controls.MenuItem()
        toggle_item.Header = (
            _t("MenuMakeType") if row.is_instance else _t("MenuMakeInstance")
        )
        toggle_item.Tag = row
        toggle_item.IsEnabled = not row.has_formula
        toggle_item.Click += self.on_toggle_instance_type_click
        menu.Items.Add(toggle_item)

        return menu

    # ------------------------------------------------------------------
    # UI-thread-only handlers (no Revit API access here directly)
    # ------------------------------------------------------------------
    def on_group_toggled(self, sender, args):
        self._expanded_state[sender.Tag] = sender.IsExpanded

    def _show_toggle_states(self):
        for button, is_on in (
            (self.ToggleEditableButton, self._show_editable_only),
            (self.ToggleLabelsButton, self._show_labels),
        ):
            button.Style = self.Resources[
                "ToggledToolbarButton" if is_on else "ToolbarButton"
            ]

    def on_toggle_editable_click(self, sender, args):
        self._show_editable_only = not self._show_editable_only
        self._show_toggle_states()
        doc = revit.doc
        if doc is not None and doc.IsFamilyDocument:
            self._build_ui(doc.FamilyManager)

    def on_toggle_labels_click(self, sender, args):
        self._show_labels = not self._show_labels
        self._show_toggle_states()
        doc = revit.doc
        if doc is not None and doc.IsFamilyDocument:
            self._build_ui(doc.FamilyManager)

    def on_close_click(self, sender, args):
        self.Close()

    def on_closed(self, sender, args):
        global ui
        try:
            events.stop_events()
            script.save_window_position(self)
        finally:
            ui = None
            script.set_envvar(FAMSLIDE_WINDOW_KEY, None)

    # --- controls that must hand off to Revit --------------------------------
    def on_rename_click(self, sender, args):
        row = sender.Tag
        new_name = forms.ask_for_string(
            default=row.name,
            prompt=_t("PromptRenameParameter"),
            title=_t("DialogRenameTitle"),
        )
        if not new_name or new_name == row.name:
            return
        events.execute_in_revit_context(self._commit_rename, row, new_name)

    def on_toggle_instance_type_click(self, sender, args):
        row = sender.Tag
        events.execute_in_revit_context(self._commit_toggle_instance_type, row)

    def on_save_preset_click(self, sender, args):
        events.execute_in_revit_context(self._do_save_preset)

    def on_restore_preset_click(self, sender, args):
        doc = revit.doc
        if doc is None or not doc.IsFamilyDocument or doc.Title not in self._presets:
            forms.alert(_t("AlertNoPresetSaved"))
            return
        if not forms.alert(
            _t("ConfirmRestorePresetMessage"),
            yes=True,
            no=True,
        ):
            return
        events.execute_in_revit_context(self._do_restore_preset)

    def on_slider_value_changed(self, sender, args):
        row = sender.Tag
        if row.value_cell is None:
            return
        row.shown_text = famslide_paramutils.format_value(
            self._units, row, sender.Value
        )
        row.value_cell.Text = row.shown_text

    def on_slider_mouse_up(self, sender, args):
        row = sender.Tag
        value = sender.Value
        events.execute_in_revit_context(self._commit_numeric, row, value)

    def on_slider_key_up(self, sender, args):
        # arrow-key nudges also count as a "release"
        if args.Key in (
            Input.Key.Left,
            Input.Key.Right,
            Input.Key.Up,
            Input.Key.Down,
            Input.Key.Home,
            Input.Key.End,
        ):
            row = sender.Tag
            value = sender.Value
            events.execute_in_revit_context(self._commit_numeric, row, value)

    def on_checkbox_click(self, sender, args):
        row = sender.Tag
        new_value = 1 if sender.IsChecked else 0
        events.execute_in_revit_context(self._commit_numeric, row, new_value)

    def on_value_box_key_down(self, sender, args):
        if args.Key == Input.Key.Enter:
            self._submit_value_box(sender)

    def on_value_box_lost_focus(self, sender, args):
        self._submit_value_box(sender)

    def _submit_value_box(self, value_box):
        """Commit the typed text once, and only when it differs from the value shown."""
        row = value_box.Tag
        if not row.is_editable or value_box.Text == row.shown_text:
            return
        previous_text = row.shown_text
        row.shown_text = value_box.Text
        if not events.execute_in_revit_context(
            self._commit_text, value_box, row.shown_text, previous_text
        ):
            row.shown_text = previous_text

    def on_refresh_click(self, sender, args):
        events.execute_in_revit_context(self.refresh_from_document)

    def on_shuffle_click(self, sender, args):
        if not forms.alert(
            _t("ConfirmShuffleMessage"),
            yes=True,
            no=True,
        ):
            return
        events.execute_in_revit_context(self._do_shuffle)

    def on_delete_unused_click(self, sender, args):
        if not forms.alert(
            _t("ConfirmDeleteUnusedMessage"),
            yes=True,
            no=True,
        ):
            return
        events.execute_in_revit_context(self._do_delete_unused)

    # ------------------------------------------------------------------
    # bridged callables - these run inside a valid Revit API context
    # ------------------------------------------------------------------
    def _commit_numeric(self, row, value):
        doc = revit.doc
        if doc is None or not doc.IsFamilyDocument or not row.is_editable:
            return
        fm = doc.FamilyManager

        def set_value():
            if row.group == "yesno" or row.storage_type == DB.StorageType.Integer:
                fm.Set(row.param, int(round(value)))
            else:
                fm.Set(row.param, float(value))

        self._commit_value(row, set_value, self.refresh_from_document)

    def _commit_text(self, value_box, text, previous_text):
        row = value_box.Tag
        doc = revit.doc
        if doc is None or not doc.IsFamilyDocument or not row.is_editable:
            return
        fm = doc.FamilyManager

        def set_value():
            if row.storage_type == DB.StorageType.Integer:
                fm.Set(row.param, int(text.strip()))
            elif row.storage_type == DB.StorageType.Double:
                fm.SetValueString(row.param, text)
            elif row.storage_type == DB.StorageType.String:
                fm.Set(row.param, str(text))

        def show_previous_value():
            row.shown_text = previous_text
            value_box.Text = previous_text

        self._commit_value(row, set_value, show_previous_value)

    def _commit_value(self, row, set_value, revert):
        """Set a value in a transaction and revert the row when Revit drops it.

        Important: Revit's error dialog is forced to be modal so `committed`
        is final, and `revert` runs before any alert takes the focus away from
        the value box.
        """
        transaction = revit.Transaction(
            _t("TransactionSetValue").format(row.name),
            doc=revit.doc,
            show_error_dialog=True,
            log_errors=False,
        )
        try:
            with transaction:
                set_value()
        except Exception as error:
            revert()
            self._report_refused_value(row, error)
            return
        if transaction.committed:
            return
        revert()
        if transaction.commit_status is None:
            self._report_refused_value(row, "")

    def _report_refused_value(self, row, error):
        logger.debug("Revit refused a value for %s: %s", row.name, error)
        forms.alert(_t("AlertValueRefused").format(row.name), sub_msg=str(error))

    def _do_shuffle(self):
        doc = revit.doc
        if doc is None or not doc.IsFamilyDocument:
            return
        famslide_actions.shuffle_parameter_values(
            doc, doc.FamilyManager, self._rows, _t("TransactionShuffle")
        )

    def _do_delete_unused(self):
        doc = revit.doc
        if doc is None or not doc.IsFamilyDocument:
            return
        famslide_actions.delete_unused_parameters(
            doc, doc.FamilyManager, self._rows, _t("TransactionDeleteUnused")
        )

    def _commit_rename(self, row, new_name):
        doc = revit.doc
        if doc is None or not doc.IsFamilyDocument or row.is_builtin:
            return
        fm = doc.FamilyManager
        with revit.Transaction(_t("TransactionRename").format(row.name), doc=doc):
            try:
                fm.RenameParameter(row.param, new_name)
            except Exception:
                # most likely a duplicate name - nothing was changed,
                # so just let the transaction commit as a no-op.
                logger.exception(
                    "FamSlide: could not rename parameter '{}'".format(row.name)
                )
                forms.alert(_t("AlertRenameFailed").format(row.name))

    def _commit_toggle_instance_type(self, row):
        doc = revit.doc
        if doc is None or not doc.IsFamilyDocument or row.is_builtin:
            return
        fm = doc.FamilyManager
        with revit.Transaction(
            _t("TransactionToggleInstanceType").format(row.name), doc=doc
        ):
            try:
                if row.is_instance:
                    fm.MakeType(row.param)
                else:
                    fm.MakeInstance(row.param)
            except Exception:
                # e.g. formula-driven parameters must stay Type - the
                # menu item is disabled for those, but guard here too
                # in case classification is stale after a quick edit.
                logger.exception(
                    "FamSlide: could not toggle instance/type for '{}'".format(row.name)
                )
                forms.alert(_t("AlertToggleInstanceTypeFailed").format(row.name))

    def _capture_preset(self, doc):
        fm = doc.FamilyManager
        preset = {}
        for row in self._rows:
            if not row.is_editable:
                continue
            param_id = famslide_paramutils.get_elementid_value(row.param.Id)
            if row.group == "yesno" or row.storage_type == DB.StorageType.Integer:
                preset[param_id] = fm.CurrentType.AsInteger(row.param)
            elif row.storage_type == DB.StorageType.Double:
                preset[param_id] = fm.CurrentType.AsDouble(row.param)
            elif row.storage_type == DB.StorageType.String:
                preset[param_id] = fm.CurrentType.AsString(row.param)
        return preset

    def _do_save_preset(self):
        doc = revit.doc
        if (
            doc is None
            or not doc.IsFamilyDocument
            or doc.FamilyManager.CurrentType is None
        ):
            return
        preset = self._capture_preset(doc)
        self._presets[doc.Title] = preset
        forms.alert(_t("AlertPresetSaved").format(len(preset)))

    def _do_restore_preset(self):
        doc = revit.doc
        if (
            doc is None
            or not doc.IsFamilyDocument
            or doc.FamilyManager.CurrentType is None
        ):
            return
        preset = self._presets.get(doc.Title)
        if not preset:
            return
        fm = doc.FamilyManager
        with revit.Transaction(_t("TransactionRestorePreset"), doc=doc):
            for row in self._rows:
                if not row.is_editable:
                    continue
                param_id = famslide_paramutils.get_elementid_value(row.param.Id)
                if param_id not in preset:
                    continue
                value = preset[param_id]
                try:
                    if value is None or value == "":
                        if row.storage_type == DB.StorageType.String:
                            fm.Set(row.param, "")
                        else:
                            continue

                    elif (
                        row.group == "yesno"
                        or row.storage_type == DB.StorageType.Integer
                    ):
                        fm.Set(row.param, int(value))
                    elif row.storage_type == DB.StorageType.Double:
                        fm.Set(row.param, float(value))
                    elif row.storage_type == DB.StorageType.String:
                        fm.Set(row.param, str(value))
                except Exception:
                    logger.exception(
                        "FamSlide: could not restore preset value for '{}'".format(
                            row.name
                        )
                    )
                    continue
        revit.uidoc.RefreshActiveView()


def _gate_family_editor():
    doc = revit.doc
    if doc is None:
        forms.alert(_t("AlertNoActiveDocument"), exitscript=True)
    if not doc.IsFamilyDocument:
        forms.alert(_t("AlertFamilyEditorOnly"), exitscript=True)


if __name__ == "__main__":
    if not forms.activate_open_window(FAMSLIDE_WINDOW_KEY):
        _gate_family_editor()
        ui = FamSlideWindow("FamSlideWindow.xaml")
        ui.show(modal=False)
        script.set_envvar(FAMSLIDE_WINDOW_KEY, ui)

        @events.handle("doc-changed", "view-activated", "doc-opened")
        def famslide_on_revit_event(sender, args):
            if ui is not None:
                ui.refresh_from_document()
