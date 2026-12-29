# -*- coding: utf-8 -*-
"""Element Properties dockable pane.

Generic parameter inspector/editor for any Revit element.
Always-present rows: Workset (editable) and Design Option (read-only).
All other parameters are user-configured via the config dialog.
"""

import os.path as op
from collections import Counter, namedtuple

from pyrevit import forms, HOST_APP, framework, revit, script
from pyrevit import DB, UI
from pyrevit.revit import get_parameter_data_type, is_yesno_parameter, query
from pyrevit.revit.events import execute_in_revit_context
from pyrevit.revit.valuecodec import UNIT_INTERNAL, ValueCodec
from pyrevit.revit.db import create as revit_create
from pyrevit.userconfig import user_config
from pyrevit.compat import get_elementid_value_func, get_elementid_from_value_func
from pyrevit.coreutils import applocales, unique_name

from panes.panel_ids import CUSTOM_PROPERTIES_PANEL_ID
from match.match_utils import PropKeyValue
from match import filter_utils

get_elementid_value = get_elementid_value_func()
get_elementid_from_value = get_elementid_from_value_func()

CONFIG_SECTION = "PYREVITTOOLS_CUSTOMPROPS_CONFIG"
WS_POSTFIX = "_WS_INFO"
ADD_PARAMS = "additional_parameters"
SHOW_WS_INFO = "show_worksharing_info"

_SEL_CB_TAG = "sel_checkbox"
_COPIED_INTEGER_TAG = "_copied_integer"
_PASTED_NUMBER_TAG = "_pasted_number"

PastedNumber = namedtuple("PastedNumber", ["text", "internal_value", "data_type"])

# ---------------------------------------------------------------------------
# Config helpers
# ---------------------------------------------------------------------------


_HEADER_PREFIX = "#"


def get_pane_config():
    """Reload user config and return (entries, show_worksharing_info).
    First call caches data, subsequent calls use the cached data.

    entries is a list of ("param", name) / ("header", text) tuples, parsed
    from the "additional_parameters" option. A line starting with the
    header prefix ("#") is a section header/separator instead of a
    parameter name; any text after the prefix becomes its label, or the
    line renders as a plain separator if nothing follows it.
    """
    raw = script.get_envvar(CONFIG_SECTION)
    show_worksharing = bool(script.get_envvar(CONFIG_SECTION + WS_POSTFIX))
    if not raw:
        try:
            user_config.reload()
            if not user_config.has_section(CONFIG_SECTION):
                return [], True
            section = getattr(user_config, CONFIG_SECTION)
            raw = section.get_option(ADD_PARAMS, "")
            show_worksharing = bool(section.get_option(SHOW_WS_INFO, True))
            script.set_envvar(CONFIG_SECTION, raw)
            script.set_envvar(CONFIG_SECTION + WS_POSTFIX, show_worksharing)
        except Exception:
            return [], True

    entries = []
    for line in raw.splitlines():
        line = line.strip()
        if not line:
            continue
        if line.startswith(_HEADER_PREFIX):
            entries.append(("header", line[len(_HEADER_PREFIX) :].strip()))
        else:
            entries.append(("param", line))
    return entries, show_worksharing


# ---------------------------------------------------------------------------
# Revit query helpers
# ---------------------------------------------------------------------------


def _get_workset_name(doc, element):
    try:
        if not doc.IsWorkshared:
            return ""
        param = element.get_Parameter(DB.BuiltInParameter.ELEM_PARTITION_PARAM)
        if param:
            return param.AsValueString() or ""
    except Exception:
        pass
    return ""


def _get_design_option_name(element, main_model_label="Main Model"):
    try:
        do = element.DesignOption
        if not do:
            return main_model_label
        doc = element.Document
        try:
            option_filter = DB.ElementCategoryFilter(
                DB.BuiltInCategory.OST_DesignOptions
            )
            sets = (
                DB.FilteredElementCollector(doc)
                .OfCategory(DB.BuiltInCategory.OST_DesignOptionSets)
                .WhereElementIsNotElementType()
                .ToElements()
            )
            for dos in sets:
                if do.Id in dos.GetDependentElements(option_filter):
                    return "{}: {}".format(dos.Name, do.Name)
        except Exception:
            pass
        return do.Name
    except Exception:
        pass
    return main_model_label


def _collect_worksets(doc):
    items = []
    try:
        if not doc.IsWorkshared:
            return items
        col = (
            DB.FilteredWorksetCollector(doc)
            .OfKind(DB.WorksetKind.UserWorkset)
            .ToWorksets()
        )
        for ws in col:
            items.append((ws.Name, ws.Id))
    except Exception:
        pass
    items.sort(key=lambda t: t[0])
    return items


def _get_ws_info(doc, element):
    """Get Creator, LastChangedBy and Owner."""
    try:
        if not doc or not element or not doc.IsWorkshared:
            return "", "", ""
        tooltip_info = DB.WorksharingUtils.GetWorksharingTooltipInfo(doc, element.Id)
        if tooltip_info:
            creator = tooltip_info.Creator or ""
            last_changed_by = tooltip_info.LastChangedBy or ""
            owner = tooltip_info.Owner or ""
            return creator, last_changed_by, owner
    except Exception:
        pass
    return "", "", ""


def _is_workset_parameter(definition):
    return (
        getattr(definition, "BuiltInParameter", None)
        == DB.BuiltInParameter.ELEM_PARTITION_PARAM
    )


def _reference_label(element):
    """Return the text that names a referenced element in the pane.

    Element types are qualified with their family. Two families can have a type
    of the same name, and ``ValueCodec`` resolves the bare name to the one in
    use or refuses it as ambiguous.
    """
    name = query.get_name(element)
    if isinstance(element, DB.ElementType) and element.FamilyName:
        return "{}: {}".format(element.FamilyName, name)
    return name


def _reference_options(elements, category_id):
    """Return the sorted labels of the elements in a category, or of all."""
    labels = set(
        _reference_label(element)
        for element in elements
        if category_id is None
        or (element.Category and element.Category.Id == category_id)
    )
    labels.discard("")
    return sorted(labels)


def _filter_base_name(pkv):
    """Return a view filter name; Revit does not allow a colon in one."""
    name = "{} == {}".format(pkv.name, pkv.display_value or pkv.value)
    return name.replace(":", " -")


def _has_design_options(doc):
    """Check if document has any design options."""
    try:
        if not doc:
            return False
        sets = (
            DB.FilteredElementCollector(doc)
            .OfCategory(DB.BuiltInCategory.OST_DesignOptionSets)
            .WhereElementIsNotElementType()
            .ToElements()
        )
        return len(sets) > 0
    except Exception:
        return False


# ---------------------------------------------------------------------------
# Apply helpers (run inside a Transaction via ExternalEvent)
# ---------------------------------------------------------------------------


def _set_workset(doc, element, workset_id):
    try:
        param = element.get_Parameter(DB.BuiltInParameter.ELEM_PARTITION_PARAM)
        if param and not param.IsReadOnly:
            param.Set(workset_id.IntegerValue)
            return True
    except Exception:
        pass
    return False


def _pasted_number(field):
    """Return the copied number that a field still shows, or None."""
    tag = getattr(field, "Tag", None)
    if isinstance(tag, tuple) and len(tag) == 2 and tag[0] == _PASTED_NUMBER_TAG:
        if field.Text == tag[1].text:
            return tag[1]
    return None


def _write_param(codec, element, param_name, value, refusals):
    """Write what a pane field holds; record why it could not be written.

    A pasted number is written with its exact internal value to a parameter of
    the data type it was copied from, and as its shown text to any other. An
    element without the parameter is skipped.
    """
    try:
        param = element.LookupParameter(param_name)
        if param is None:
            return
        if isinstance(value, PastedNumber):
            if get_parameter_data_type(param.Definition) == value.data_type:
                ValueCodec(codec.doc, UNIT_INTERNAL).write(param, value.internal_value)
                return
            value = value.text
        codec.write(param, value)
    except Exception as ex:
        refusals[(param_name, str(ex))] += 1


# ---------------------------------------------------------------------------
# Other helpers
# ---------------------------------------------------------------------------


# ---------------------------------------------------------------------------
# Dockable panel
# ---------------------------------------------------------------------------


class CustomPropertiesPanel(forms.WPFPanel):
    panel_title = applocales.get_locale_string(
        {
            "en_us": "Custom Properties",
            "de_de": "Benutzerdefinierte Eigenschaften",
            "fr_fr": "Propriétés personnalisées",
            "es_es": "Propiedades personalizadas",
            "pt_br": "Propriedades personalizadas",
            "ru": "Свойства элемента",
            "chinese_s": "自定义属性",
            "ko": "사용자 지정 속성",
        }
    )
    panel_id = CUSTOM_PROPERTIES_PANEL_ID
    panel_source = op.join(op.dirname(__file__), "pane_ui.xaml")
    resolve_theme = True

    def __init__(self):
        forms.WPFPanel.__init__(self)

        self._elements = []
        self._doc = None
        self._worksets = []  # [(name, WorksetId)]
        self._codec = None

        self._copy_clipboard = []  # list of PropKeyValue
        self._suppress_dirty = False

        self._param_entries = []  # [("param", name) | ("header", text), ...]
        self._show_worksharing_info = True

        try:
            self._varies = self.get_locale_string("Varies")
        except Exception:
            self._varies = "Varies"
        try:
            self._main_model = self.get_locale_string("MainModel")
        except Exception:
            self._main_model = "Main Model"
        try:
            label = DB.LabelUtils.GetLabelForBuiltInParameter(
                DB.BuiltInParameter.ELEM_PARTITION_PARAM
            )
            if label:
                self.Resources["LblWorkset"] = label
        except Exception:
            pass

        self._setup_events()
        self._wire_fixed_param_events()
        self._set_status(self.get_locale_string("StatusNoSelection"))

    # ── event wiring ─────────────────────────────────────────────────────────

    def _setup_events(self):
        try:
            self._sel_handler = framework.EventHandler[
                UI.Events.SelectionChangedEventArgs
            ](self._on_selection_changed)
            self._doc_handler = framework.EventHandler[
                DB.Events.DocumentChangedEventArgs
            ](self._on_doc_changed)
            self._view_handler = framework.EventHandler[
                UI.Events.ViewActivatedEventArgs
            ](self._on_view_activated)

            HOST_APP.uiapp.SelectionChanged += self._sel_handler
            HOST_APP.app.DocumentChanged += self._doc_handler
            HOST_APP.uiapp.ViewActivated += self._view_handler
        except Exception as ex:
            self.logger.warning("Event wiring failed: {}".format(ex))

        self.Unloaded += framework.Windows.RoutedEventHandler(self._on_unloaded)

    def _wire_fixed_param_events(self):
        """Wire selection-checkbox and dirty events for the XAML-defined fixed rows."""
        try:
            self.workset_cb.Checked += framework.Windows.RoutedEventHandler(
                lambda s, e: self._on_sel_cb_changed()
            )
            self.workset_cb.Unchecked += framework.Windows.RoutedEventHandler(
                lambda s, e: self._on_sel_cb_changed()
            )
            self.workset_combo.SelectionChanged += self._on_workset_combo_changed
            self.workset_undo_btn.Click += framework.Windows.RoutedEventHandler(
                self._on_workset_undo_clicked
            )
        except Exception as ex:
            self.logger.warning("Fixed param event wiring failed: {}".format(ex))

    def _on_workset_combo_changed(self, sender, args):
        if not self._suppress_dirty:
            self._mark_field_dirty(sender)

    def _on_unloaded(self, sender, args):
        try:
            HOST_APP.uiapp.SelectionChanged -= self._sel_handler
            HOST_APP.app.DocumentChanged -= self._doc_handler
            HOST_APP.uiapp.ViewActivated -= self._view_handler
        except Exception:
            pass

    def _on_selection_changed(self, sender, args):
        try:
            uidoc = HOST_APP.uiapp.ActiveUIDocument
            if not uidoc:
                self._safe_ui(self._update_display, [])
                return
            doc = uidoc.Document
            ids = list(uidoc.Selection.GetElementIds())
            elements = [doc.GetElement(eid) for eid in ids]
            elements = [e for e in elements if e is not None]
            self._safe_ui(self._refresh_worksets_if_needed, doc)
            self._safe_ui(self._update_display, elements, doc)
        except Exception as ex:
            self.logger.warning("SelectionChanged handler error: {}".format(ex))

    def _safe_ui(self, func, *args):
        def guarded():
            try:
                func(*args)
            except Exception as ex:
                self.logger.warning("Deferred pane update failed: {}".format(ex))

        self.Dispatcher.BeginInvoke(
            framework.Threading.DispatcherPriority.Background,
            framework.System.Action(guarded),
        )

    def _on_doc_changed(self, sender, args):
        try:
            uidoc = HOST_APP.uiapp.ActiveUIDocument
            if not uidoc:
                return
            doc = uidoc.Document
            self._safe_ui(self._refresh_worksets_if_needed, doc)
            if not self._elements or not args.GetDocument().Equals(doc):
                return
            modified = set(args.GetModifiedElementIds())
            deleted = set(args.GetDeletedElementIds())
            has_invalid = any(not e.IsValidObject for e in self._elements)
            current_ids = set(e.Id for e in self._elements if e.IsValidObject)
            if has_invalid or current_ids & (modified | deleted):
                selected_ids = [
                    eid for eid in uidoc.Selection.GetElementIds() if eid not in deleted
                ]
                live_elements = [doc.GetElement(eid) for eid in selected_ids]
                live_elements = [e for e in live_elements if e is not None]
                self._safe_ui(self._update_display, live_elements, doc)
        except Exception:
            pass

    def _on_view_activated(self, sender, args):
        try:
            uidoc = HOST_APP.uiapp.ActiveUIDocument
            if uidoc:
                self._safe_ui(self._refresh_worksets_if_needed, uidoc.Document)
                self._safe_ui(self._update_display, [], uidoc.Document)
        except Exception:
            pass

    # ── workset refresh ───────────────────────────────────────────────────────

    def _refresh_worksets_if_needed(self, doc):
        if doc is None or doc is self._doc:
            return
        self._doc = doc
        self._worksets = _collect_worksets(doc)
        self._fill_combo(self.workset_combo, [n for n, _ in self._worksets])

    def _fill_combo(self, combo, names):
        self._suppress_dirty = True
        try:
            combo.Items.Clear()
            for n in names:
                combo.Items.Add(n)
        finally:
            self._suppress_dirty = False

    # ── display update ────────────────────────────────────────────────────────

    def _update_display(self, elements, doc=None):
        self._suppress_dirty = True
        try:
            elements = [e for e in elements if e.IsValidObject]
            self._elements = elements
            if doc is None and elements:
                try:
                    self._doc = HOST_APP.uiapp.ActiveUIDocument.Document
                except Exception:
                    pass
            elif doc is not None:
                self._doc = doc

            count = len(self._elements)
            if count == 0:
                self._set_status(self.get_locale_string("StatusNoSelection"))
                self._clear_fields()
            else:
                self._set_status(
                    self.get_locale_string("StatusOneElement")
                    if count == 1
                    else self.get_locale_string("StatusElements").format(count)
                )
                self._param_entries, self._show_worksharing_info = get_pane_config()
                self._show_fixed()
                self._show_params()
        finally:
            self._suppress_dirty = False

        self._update_button_states()

    def _clear_fields(self):
        self._suppress_dirty = True
        try:
            self.workset_combo.Text = ""
            self.design_option_tb.Text = ""
            self.worksharing_creator_tb.Text = ""
            self.worksharing_last_changed_by_tb.Text = ""
            self.worksharing_owner_tb.Text = ""
            self.additional_panel.Children.Clear()

            self.fixed_params_separator.Visibility = forms.WPF_COLLAPSED
            self.fixed_params_grid.Visibility = forms.WPF_COLLAPSED
            self.design_option_lbl.Visibility = forms.WPF_COLLAPSED
            self.design_option_tb.Visibility = forms.WPF_COLLAPSED
            self.workset_cb.Visibility = forms.WPF_COLLAPSED
            self.workset_lbl.Visibility = forms.WPF_COLLAPSED
            self.workset_combo.Visibility = forms.WPF_COLLAPSED
            self.workset_undo_btn.Visibility = forms.WPF_COLLAPSED
            self.worksharing_separator.Visibility = forms.WPF_COLLAPSED
            self.worksharing_creator_lbl.Visibility = forms.WPF_COLLAPSED
            self.worksharing_creator_tb.Visibility = forms.WPF_COLLAPSED
            self.worksharing_last_changed_by_lbl.Visibility = forms.WPF_COLLAPSED
            self.worksharing_last_changed_by_tb.Visibility = forms.WPF_COLLAPSED
            self.worksharing_owner_lbl.Visibility = forms.WPF_COLLAPSED
            self.worksharing_owner_tb.Visibility = forms.WPF_COLLAPSED
        finally:
            self._suppress_dirty = False
        try:
            self._clear_background(self.workset_combo)
        except Exception:
            pass

    def _show_fixed(self):
        doc = self._doc

        has_design_options = _has_design_options(doc)
        has_worksets = bool(self._worksets)

        if not has_design_options and not has_worksets:
            self.fixed_params_separator.Visibility = forms.WPF_COLLAPSED
            self.fixed_params_grid.Visibility = forms.WPF_COLLAPSED
            return

        self.fixed_params_separator.Visibility = forms.WPF_VISIBLE
        self.fixed_params_grid.Visibility = forms.WPF_VISIBLE

        design_option_visibility = (
            forms.WPF_VISIBLE if has_design_options else forms.WPF_COLLAPSED
        )
        self.design_option_lbl.Visibility = design_option_visibility
        self.design_option_tb.Visibility = design_option_visibility
        do_names = [
            _get_design_option_name(e, self._main_model) for e in self._elements
        ]
        self.design_option_tb.Text = self._summarize_values(do_names)

        workset_visibility = forms.WPF_VISIBLE if has_worksets else forms.WPF_COLLAPSED
        self.workset_cb.Visibility = workset_visibility
        self.workset_lbl.Visibility = workset_visibility
        self.workset_combo.Visibility = workset_visibility

        if has_worksets:
            ws_names = [_get_workset_name(doc, e) for e in self._elements]
            self._set_combo_value(self.workset_combo, ws_names)
            try:
                self._clear_background(self.workset_combo)
                self.workset_undo_btn.Tag = self._summarize_values(ws_names)
                self.workset_undo_btn.Visibility = forms.WPF_COLLAPSED
            except Exception:
                pass

        show_worksharing = has_worksets and self._show_worksharing_info
        worksharing_visibility = (
            forms.WPF_VISIBLE if show_worksharing else forms.WPF_COLLAPSED
        )
        self.worksharing_separator.Visibility = worksharing_visibility
        self.worksharing_creator_lbl.Visibility = worksharing_visibility
        self.worksharing_creator_tb.Visibility = worksharing_visibility
        self.worksharing_last_changed_by_lbl.Visibility = worksharing_visibility
        self.worksharing_last_changed_by_tb.Visibility = worksharing_visibility
        self.worksharing_owner_lbl.Visibility = worksharing_visibility
        self.worksharing_owner_tb.Visibility = worksharing_visibility

        if show_worksharing:
            creators, last_changed, owners = zip(
                *[_get_ws_info(doc, e) for e in self._elements]
            )

            self.worksharing_creator_tb.Text = self._summarize_values(creators)
            self.worksharing_last_changed_by_tb.Text = self._summarize_values(
                last_changed
            )
            self.worksharing_owner_tb.Text = self._summarize_values(owners)

    def _summarize_values(self, values):
        if not values:
            return ""
        unique = list(set(values))
        return unique[0] if len(unique) == 1 else self._varies

    def _set_combo_value(self, combo, values):
        self._suppress_dirty = True
        try:
            text = self._summarize_values(values)
            idx = combo.Items.IndexOf(text)
            if idx >= 0:
                combo.SelectedIndex = idx
            else:
                combo.SelectedIndex = -1
                combo.Text = text
        finally:
            self._suppress_dirty = False

    # ── parameters section ────────────────────────────────────────────────────

    def _show_params(self):
        self.additional_panel.Children.Clear()
        entries = self._param_entries
        if not entries:
            return
        doc = self._doc
        self._codec = ValueCodec(doc)
        for kind, value in entries:
            if kind == "header":
                row = self._make_header_row(value)
            else:
                row = self._make_param_row(value, doc)
            if row is not None:
                self.additional_panel.Children.Add(row)

    def _make_param_row(self, param_name, doc):
        storage_type = None
        for e in self._elements:
            p = e.LookupParameter(param_name)
            if p:
                storage_type = p.StorageType
                break

        if storage_type is None:
            return self._build_text_row(
                param_name,
                "",
                readonly=True,
                tooltip=self.get_locale_string("TooltipParamNotFound"),
            )

        if storage_type == DB.StorageType.ElementId:
            return self._make_elementid_row(param_name, doc)

        return self._make_text_row(param_name, doc)

    def _make_text_row(self, param_name, doc):
        vals = []
        missing_param = False
        readonly_param = False
        opaque_int_param = False
        yesno_param = False

        for e in self._elements:
            try:
                p = e.LookupParameter(param_name)
                if not p:
                    missing_param = True
                    continue
                if p.IsReadOnly:
                    readonly_param = True
                st = p.StorageType
                if st in (DB.StorageType.String, DB.StorageType.Double):
                    vals.append(self._codec.read(p))
                elif st == DB.StorageType.Integer:
                    if not yesno_param:
                        yesno_param = is_yesno_parameter(p.Definition)
                    if yesno_param:
                        vals.append(str(p.AsInteger()))
                    else:
                        val_str = self._codec.read(p)
                        vals.append(val_str)
                        if val_str and not opaque_int_param:
                            try:
                                int(val_str)
                            except (ValueError, TypeError):
                                opaque_int_param = True
            except Exception:
                vals.append("")

        if yesno_param and not missing_param:
            return self._make_yesno_row(param_name, vals, readonly_param)

        readonly = readonly_param or opaque_int_param or missing_param
        tooltip = None
        if missing_param:
            tooltip = self.get_locale_string("TooltipParamMissing")
        elif readonly_param:
            tooltip = self.get_locale_string("TooltipParamReadOnly")
        elif opaque_int_param:
            tooltip = self.get_locale_string("TooltipParamOpaque")

        text = "" if missing_param else self._summarize_values(vals)
        sel_readonly = readonly_param or missing_param
        return self._build_text_row(
            param_name,
            text,
            readonly=readonly,
            tooltip=tooltip,
            sel_readonly=sel_readonly,
        )

    def _make_yesno_row(self, param_name, int_vals, readonly):
        grid, _, sel_cb, undo_btn = self._make_row_grid(param_name, readonly=readonly)
        cb = framework.Controls.CheckBox()
        cb.VerticalAlignment = framework.Windows.VerticalAlignment.Center
        unique = list(set(int_vals))
        mixed = len(unique) != 1
        original_checked = False if mixed else unique[0] == "1"
        cb.IsChecked = original_checked
        cb.IsEnabled = not readonly and not mixed
        cb.ToolTip = (
            self.get_locale_string("TooltipParamReadOnly")
            if readonly
            else self.get_locale_string("TooltipMixedValues")
            if mixed
            else None
        )

        cb.Checked += self._on_field_yesno_changed
        cb.Unchecked += self._on_field_yesno_changed

        framework.Controls.Grid.SetColumn(cb, 2)
        grid.Children.Add(cb)
        undo_btn.Tag = original_checked
        return grid

    def _on_field_yesno_changed(self, sender, args):
        if not self._suppress_dirty:
            self._mark_field_dirty(sender)

    def _make_elementid_row(self, param_name, doc):
        current_names = []
        ref_class = None
        ref_category_id = None
        ref_bic = None
        has_invalid = False

        for e in self._elements:
            try:
                p = e.LookupParameter(param_name)
                if not p:
                    continue

                eid = p.AsElementId()

                if eid == DB.ElementId.InvalidElementId:
                    has_invalid = True
                    current_names.append("")
                    continue

                ref_el = doc.GetElement(eid)
                if ref_el is None:
                    continue

                if ref_class is None:
                    ref_class = ref_el.GetType()
                    if ref_el.Category:
                        ref_category_id = ref_el.Category.Id

                if ref_bic is None:
                    try:
                        cat = ref_el.Category
                        if cat:
                            ref_bic = cat.BuiltInCategory
                    except Exception:
                        pass

                current_names.append(_reference_label(ref_el))

            except Exception:
                pass

        if not current_names:
            return None

        options = []

        if ref_class is not None:
            try:
                collector = query.get_types_by_class(ref_class, doc=doc)
                options = _reference_options(collector, ref_category_id)
            except Exception:
                pass

        if not options and ref_bic is not None:
            try:
                collector = query.get_elements_by_categories([ref_bic], doc=doc)
                options = _reference_options(collector, None)
            except Exception:
                pass

        grid, _, sel_cb, undo_btn = self._make_row_grid(param_name, readonly=False)
        if has_invalid and not options:
            sel_cb.IsEnabled = False
            return grid
        combo = framework.Controls.ComboBox()
        combo.Height = 22
        combo.FontSize = 11
        combo.IsEditable = True
        combo.Margin = framework.Windows.Thickness(0, 2, 0, 2)
        combo.VerticalContentAlignment = framework.Windows.VerticalAlignment.Center
        for opt in options:
            combo.Items.Add(opt)

        unique = list(set(current_names))
        original_text = self._summarize_values(current_names)
        self._suppress_dirty = True
        try:
            if len(unique) == 1:
                idx = combo.Items.IndexOf(unique[0])
                if idx >= 0:
                    combo.SelectedIndex = idx
                else:
                    combo.Text = unique[0]
            else:
                combo.SelectedIndex = -1
                combo.Text = self._varies
        finally:
            self._suppress_dirty = False

        combo.SelectionChanged += self._on_field_combo_changed

        framework.Controls.Grid.SetColumn(combo, 2)
        grid.Children.Add(combo)
        undo_btn.Tag = original_text
        return grid

    def _on_field_combo_changed(self, sender, args):
        if not self._suppress_dirty:
            self._mark_field_dirty(sender)

    # ── row / grid builders ───────────────────────────────────────────────────

    def _make_header_row(self, text):
        """Build a non-interactive separator row for the parameters list.

        Not selectable, not copyable/pasteable, and never sent to Apply —
        the existing row-scanning helpers only act on rows that pair a
        TextBlock label with a value field, which this row never has.
        """
        panel = framework.Controls.StackPanel()
        panel.Margin = framework.Windows.Thickness(0, 10, 0, 4)
        if text:
            lbl = framework.Controls.TextBlock()
            lbl.Text = text
            lbl.FontSize = 11
            lbl.FontWeight = framework.Windows.FontWeights.SemiBold
            lbl.SetResourceReference(
                framework.Controls.TextBlock.ForegroundProperty,
                "pyRevitWindowForegroundBrush",
            )
            lbl.Margin = framework.Windows.Thickness(0, 0, 0, 3)
            panel.Children.Add(lbl)
        line = framework.Controls.Border()
        line.Height = 1
        line.SetResourceReference(
            framework.Controls.Border.BackgroundProperty,
            "pyRevitControlBorderBrush",
        )
        panel.Children.Add(line)
        return panel

    def _make_row_grid(self, param_name, readonly=False, sel_readonly=None):
        """Return (grid, label, sel_checkbox, undo_button). Caller puts field in col 2."""
        grid = framework.Controls.Grid()
        col0 = framework.Controls.ColumnDefinition()
        col1 = framework.Controls.ColumnDefinition()
        col2 = framework.Controls.ColumnDefinition()
        col3 = framework.Controls.ColumnDefinition()
        col0.Width = framework.Windows.GridLength(20)
        col1.Width = framework.Windows.GridLength(
            1, framework.Windows.GridUnitType.Star
        )
        col2.Width = framework.Windows.GridLength(
            1, framework.Windows.GridUnitType.Star
        )
        col3.Width = framework.Windows.GridLength(20)
        grid.ColumnDefinitions.Add(col0)
        grid.ColumnDefinitions.Add(col1)
        grid.ColumnDefinitions.Add(col2)
        grid.ColumnDefinitions.Add(col3)
        grid.Margin = framework.Windows.Thickness(0, 2, 0, 2)

        sel_cb = framework.Controls.CheckBox()
        sel_cb.VerticalAlignment = framework.Windows.VerticalAlignment.Center
        sel_cb.IsEnabled = not (sel_readonly if sel_readonly is not None else readonly)
        sel_cb.Tag = _SEL_CB_TAG
        sel_cb.Checked += framework.Windows.RoutedEventHandler(
            lambda s, e: self._on_sel_cb_changed()
        )
        sel_cb.Unchecked += framework.Windows.RoutedEventHandler(
            lambda s, e: self._on_sel_cb_changed()
        )
        framework.Controls.Grid.SetColumn(sel_cb, 0)
        grid.Children.Add(sel_cb)

        lbl = framework.Controls.TextBlock()
        lbl.Text = param_name
        lbl.VerticalAlignment = framework.Windows.VerticalAlignment.Center
        lbl.FontSize = 11
        framework.Controls.Grid.SetColumn(lbl, 1)
        grid.Children.Add(lbl)

        undo_btn = framework.Controls.Button()
        undo_btn.Content = "↺"
        undo_btn.Width = 18
        undo_btn.Height = 18
        undo_btn.FontSize = 12
        undo_btn.Padding = framework.Windows.Thickness(0)
        undo_btn.VerticalAlignment = framework.Windows.VerticalAlignment.Center
        undo_btn.Visibility = forms.WPF_COLLAPSED
        undo_btn.ToolTip = self.get_locale_string("TooltipUndo")
        undo_btn.Click += self._on_undo_clicked
        framework.Controls.Grid.SetColumn(undo_btn, 3)
        grid.Children.Add(undo_btn)

        return grid, lbl, sel_cb, undo_btn

    def _build_text_row(
        self, param_name, text, readonly=False, tooltip=None, sel_readonly=None
    ):
        grid, _, sel_cb, undo_btn = self._make_row_grid(
            param_name, readonly=readonly, sel_readonly=sel_readonly
        )
        tb = framework.Controls.TextBox()
        tb.Height = 22
        tb.FontSize = 11
        tb.VerticalContentAlignment = framework.Windows.VerticalAlignment.Center
        tb.Padding = framework.Windows.Thickness(4, 2, 4, 2)
        tb.Text = text
        tb.IsReadOnly = readonly
        if tooltip:
            tb.ToolTip = tooltip

        tb.TextChanged += self._on_field_text_changed

        framework.Controls.Grid.SetColumn(tb, 2)
        grid.Children.Add(tb)
        undo_btn.Tag = text
        return grid

    def _on_field_text_changed(self, sender, args):
        if not self._suppress_dirty:
            sender.Tag = None
            self._mark_field_dirty(sender)

    # ── UI helpers ────────────────────────────────────────────────────────────

    def _set_status(self, text):
        self.status_tb.Text = text

    def _mark_field_dirty(self, field):
        if not self._is_field_changed(field):
            self._clear_field_dirty(field)
            return
        self._set_resource_background(field, "pyRevitSelectionBackgroundBrush")
        try:
            if field is self.workset_combo:
                self.workset_undo_btn.Visibility = forms.WPF_VISIBLE
            else:
                parent = getattr(field, "Parent", None)
                if parent is not None:
                    for child in parent.Children:
                        if isinstance(child, framework.Controls.Button):
                            child.Visibility = forms.WPF_VISIBLE
                            break
        except Exception:
            pass

    def _get_field_original(self, field):
        try:
            if field is self.workset_combo:
                return getattr(self.workset_undo_btn, "Tag", None)
            parent = getattr(field, "Parent", None)
            if parent is not None:
                for child in parent.Children:
                    if isinstance(child, framework.Controls.Button):
                        return child.Tag
        except Exception:
            pass
        return None

    def _is_field_changed(self, field):
        try:
            if _pasted_number(field) is not None:
                return True
            original = self._get_field_original(field)
            if isinstance(field, framework.Controls.TextBox):
                return field.Text != (original if original is not None else "")
            elif isinstance(field, framework.Controls.CheckBox):
                return bool(field.IsChecked) != bool(original)
            elif isinstance(field, framework.Controls.ComboBox):
                if field.SelectedItem is not None:
                    current = str(field.SelectedItem)
                else:
                    current = field.Text or ""
                return current != (original if original is not None else "")
        except Exception:
            return True
        return True

    def _set_background(self, control, brush):
        try:
            control.Background = brush
        except Exception:
            pass

    def _set_resource_background(self, control, resource_key):
        try:
            control.SetResourceReference(
                framework.Controls.Control.BackgroundProperty, resource_key
            )
        except Exception:
            pass

    def _clear_background(self, control):
        self._set_background(control, None)

    def _clear_field_dirty(self, field):
        self._clear_background(field)
        try:
            if field is self.workset_combo:
                self.workset_undo_btn.Visibility = forms.WPF_COLLAPSED
            else:
                parent = getattr(field, "Parent", None)
                if parent is not None:
                    for child in parent.Children:
                        if isinstance(child, framework.Controls.Button):
                            child.Visibility = forms.WPF_COLLAPSED
                            break
        except Exception:
            pass

    def _on_undo_clicked(self, sender, args):
        original_value = getattr(sender, "Tag", None)
        parent = getattr(sender, "Parent", None)
        if parent is None:
            return
        field = None
        for child in parent.Children:
            if framework.Controls.Grid.GetColumn(child) == 2:
                field = child
                break
        if field is None:
            return
        self._suppress_dirty = True
        try:
            if isinstance(field, framework.Controls.TextBox):
                field.Text = original_value if original_value is not None else ""
                field.Tag = None
            elif isinstance(field, framework.Controls.ComboBox):
                text = original_value if original_value is not None else ""
                idx = field.Items.IndexOf(text)
                if idx >= 0:
                    field.SelectedIndex = idx
                else:
                    field.SelectedIndex = -1
                    field.Text = text
            elif isinstance(field, framework.Controls.CheckBox):
                field.IsChecked = bool(original_value)
        finally:
            self._suppress_dirty = False
        self._clear_background(field)
        sender.Visibility = forms.WPF_COLLAPSED

    def _on_workset_undo_clicked(self, sender, args):
        original_text = getattr(sender, "Tag", None)
        if original_text is None:
            return
        self._suppress_dirty = True
        try:
            idx = self.workset_combo.Items.IndexOf(original_text)
            if idx >= 0:
                self.workset_combo.SelectedIndex = idx
            else:
                self.workset_combo.SelectedIndex = -1
                self.workset_combo.Text = original_text
        finally:
            self._suppress_dirty = False
        self._clear_background(self.workset_combo)
        sender.Visibility = forms.WPF_COLLAPSED

    # ── Button state management ───────────────────────────────────────────────

    def _on_sel_cb_changed(self):
        self._update_button_states()

    def _update_button_states(self):
        has_elements = bool(self._elements)
        checked_names = self._get_checked_param_names()
        workset_checked = False
        try:
            workset_checked = bool(self.workset_cb.IsChecked) and has_elements
        except Exception:
            pass
        has_checked = bool(checked_names) or workset_checked

        self.copy_btn.IsEnabled = has_elements and has_checked
        self.filter_btn.IsEnabled = (
            has_elements
            and has_checked
            and self._all_checked_filterable(checked_names, workset_checked)
        )
        self.paste_btn.IsEnabled = bool(self._copy_clipboard)

    def _all_checked_filterable(self, checked_names, workset_checked):
        """Return True only if every checked parameter is filterable for the current categories."""
        if not self._elements or not self._doc:
            return True
        doc = self._doc
        try:
            cat_ids = list(set(e.Category.Id for e in self._elements if e.Category))
            if not cat_ids:
                return True
            filterable_vals = set(
                get_elementid_value(fid)
                for fid in DB.ParameterFilterUtilities.GetFilterableParametersInCommon(
                    doc, framework.to_clr_list(DB.ElementId, cat_ids)
                )
            )
        except AttributeError:
            return True  # API not available in this Revit version
        except Exception:
            return True

        def _pid(param_name):
            try:
                if param_name == "Workset":
                    return get_elementid_value(
                        DB.ElementId(int(DB.BuiltInParameter.ELEM_PARTITION_PARAM))
                    )
                p = self._elements[0].LookupParameter(param_name)
                return get_elementid_value(p.Definition.Id) if p else None
            except Exception:
                return None

        if workset_checked:
            pid = _pid("Workset")
            if pid is not None and pid not in filterable_vals:
                return False
        for name in checked_names:
            pid = _pid(name)
            if pid is not None and pid not in filterable_vals:
                return False
        return True

    # ── Copy ──────────────────────────────────────────────────────────────────

    def copy_clicked(self, sender, args):
        if not self._elements or not self._doc:
            return
        doc = self._doc
        props = []

        # Fixed: workset
        try:
            if self.workset_cb.IsChecked:
                pkv = self._build_workset_pkv(doc)
                if pkv:
                    props.append(pkv)
        except Exception:
            pass

        # Additional params
        for name in self._get_checked_param_names():
            pkv = self._build_pkv_for_param(name, doc)
            if pkv:
                props.append(pkv)

        if props:
            self._copy_clipboard = props
            self._set_status(self.get_locale_string("StatusCopied").format(len(props)))
            self._update_button_states()

    def _build_workset_pkv(self, doc):
        if not self._elements:
            return None
        try:
            element = self._elements[0]
            param = element.get_Parameter(DB.BuiltInParameter.ELEM_PARTITION_PARAM)
            if not param:
                return None
            ws_id_int = param.AsInteger()
            ws_name = param.AsValueString() or str(ws_id_int)
            return PropKeyValue(
                name="Workset",
                datatype=DB.StorageType.Integer,
                value=ws_id_int,
                istype=False,
                display_value=ws_name,
                categories=[element.Category] if element.Category else [],
            )
        except Exception:
            return None

    def _build_pkv_for_param(self, param_name, doc):
        """Build a PropKeyValue by reading the raw value from the first element."""
        if not self._elements:
            return None
        element = self._elements[0]
        param = element.LookupParameter(param_name)
        if not param:
            return None

        st = param.StorageType
        try:
            codec = ValueCodec(doc)
            if st == DB.StorageType.String:
                raw_value = param.AsString() or ""
                ui_text = raw_value
            elif st == DB.StorageType.Double:
                raw_value = param.AsDouble()
                ui_text = codec.read(param)
            elif st == DB.StorageType.Integer:
                raw_value = param.AsInteger()
                if is_yesno_parameter(param.Definition):
                    ui_text = str(raw_value)
                else:
                    ui_text = codec.read(param) or str(raw_value)
            elif st == DB.StorageType.ElementId:
                eid = param.AsElementId()
                raw_value = get_elementid_value(eid)
                ref_el = doc.GetElement(eid)
                if eid == DB.ElementId.InvalidElementId:
                    ui_text = ""
                else:
                    ui_text = _reference_label(ref_el) if ref_el else str(raw_value)
            else:
                return None
        except Exception:
            return None

        pkv = PropKeyValue(
            name=param_name,
            datatype=st,
            value=raw_value,
            istype=False,
            display_value=ui_text,
            categories=[element.Category] if element.Category else [],
        )
        pkv.display_value = ui_text
        if st == DB.StorageType.Integer:
            pkv.paste_value = (
                ui_text if _is_workset_parameter(param.Definition) else raw_value
            )
        if st == DB.StorageType.Double:
            pkv.data_type = get_parameter_data_type(param.Definition)
        return pkv

    def _get_checked_param_names(self):
        """Return names of additional-panel rows whose selection checkbox is ticked."""
        names = []
        for child in self.additional_panel.Children:
            try:
                sel_cb = None
                lbl = None
                for cc in child.Children:
                    if getattr(cc, "Tag", None) == _SEL_CB_TAG:
                        sel_cb = cc
                    elif isinstance(cc, framework.Controls.TextBlock):
                        lbl = cc
                if sel_cb and lbl and sel_cb.IsChecked:
                    names.append(lbl.Text)
            except Exception:
                pass
        return names

    # ── Paste ─────────────────────────────────────────────────────────────────

    def paste_clicked(self, sender, args):
        if not self._copy_clipboard:
            return

        self._suppress_dirty = True
        try:
            for pkv in self._copy_clipboard:
                if pkv.name == "Workset":
                    try:
                        idx = self.workset_combo.Items.IndexOf(pkv.display_value)
                        if idx >= 0:
                            self.workset_combo.SelectedIndex = idx
                        else:
                            self.workset_combo.Text = pkv.display_value
                    except Exception:
                        pass
                    continue

                field = self._find_field_for_param(pkv.name)
                if field is None:
                    continue

                if isinstance(field, framework.Controls.TextBox):
                    if not field.IsReadOnly:
                        field.Text = pkv.display_value
                        if pkv.datatype == DB.StorageType.Double and pkv.display_value:
                            field.Tag = (
                                _PASTED_NUMBER_TAG,
                                PastedNumber(
                                    pkv.display_value, pkv.value, pkv.data_type
                                ),
                            )
                    elif pkv.datatype == DB.StorageType.Integer:
                        field.Text = pkv.display_value
                        field.Tag = (_COPIED_INTEGER_TAG, pkv.paste_value)
                elif isinstance(field, framework.Controls.ComboBox):
                    idx = field.Items.IndexOf(pkv.display_value)
                    if idx >= 0:
                        field.SelectedIndex = idx
                    else:
                        field.Text = pkv.display_value
                elif isinstance(field, framework.Controls.CheckBox):
                    if field.IsEnabled:
                        field.IsChecked = pkv.value == 1
        finally:
            self._suppress_dirty = False

        # Mark dirty after suppress is lifted
        try:
            for pkv in self._copy_clipboard:
                if pkv.name == "Workset":
                    self._mark_field_dirty(self.workset_combo)
                    continue
                field = self._find_field_for_param(pkv.name)
                if field:
                    self._mark_field_dirty(field)
        except Exception:
            pass

    def _find_field_for_param(self, param_name):
        """Return the value widget (TextBox/ComboBox/CheckBox) for param_name."""
        for child in self.additional_panel.Children:
            try:
                lbl = None
                field = None
                for cc in child.Children:
                    if getattr(cc, "Tag", None) == _SEL_CB_TAG:
                        continue
                    if isinstance(cc, framework.Controls.TextBlock):
                        lbl = cc
                    elif isinstance(
                        cc,
                        (
                            framework.Controls.TextBox,
                            framework.Controls.ComboBox,
                            framework.Controls.CheckBox,
                        ),
                    ):
                        field = cc
                if lbl and field and lbl.Text == param_name:
                    return field
            except Exception:
                pass
        return None

    # ── Filter ────────────────────────────────────────────────────────────────

    def filter_clicked(self, sender, args):
        uidoc = HOST_APP.uiapp.ActiveUIDocument
        if not uidoc:
            return
        doc = uidoc.Document
        view = uidoc.ActiveView

        if not isinstance(view, DB.View):
            forms.alert(
                applocales.get_locale_string(
                    {
                        "en_us": "Active view is not suitable for filters.",
                        "de_de": "Die aktive Ansicht ist für Filter nicht geeignet.",
                        "fr_fr": "La vue active ne convient pas aux filtres.",
                        "es_es": "La vista activa no es adecuada para filtros.",
                        "pt_br": "A vista ativa não é adequada para filtros.",
                        "ru": "Активный вид не подходит для фильтров.",
                        "chinese_s": "当前视图不适用于过滤器。",
                        "ko": "활성 뷰에는 필터를 사용할 수 없습니다.",
                    }
                )
            )
            return

        checked_names = self._get_checked_param_names()
        if not checked_names:
            return

        # Build PKVs and ask for colours on the UI thread (before ExternalEvent)
        work_items = []
        for name in checked_names:
            pkv = self._build_pkv_for_param(name, doc)
            if not pkv:
                continue
            if not self._is_param_filterable(doc, pkv):
                self.logger.warning(
                    "Parameter '{}' is not filterable for these categories; skipped.".format(
                        name
                    )
                )
                continue
            chosen_hex = forms.ask_for_color()
            if not chosen_hex:
                continue
            revit_color = self._hex_to_revit_color(chosen_hex)
            if revit_color is None:
                continue
            work_items.append((pkv, revit_color))

        if not work_items:
            return

        elements_snap = list(self._elements)

        def _do_filters():
            try:
                solid_fill_id = getattr(
                    revit.query.get_solid_fillpattern_element(doc), "Id", None
                )
                with revit.Transaction("Custom Properties Pane - Filters", doc=doc):
                    for pkv, revit_color in work_items:
                        self._apply_one_filter(
                            doc, view, pkv, revit_color, solid_fill_id, elements_snap
                        )
            except Exception as ex:
                self.logger.error("Filter creation failed: {}".format(ex))

        execute_in_revit_context(_do_filters)

    @staticmethod
    def _hex_to_revit_color(hex_str):
        """Convert '#AARRGGBB' or '#RRGGBB' hex string to DB.Color."""
        try:
            s = hex_str.lstrip("#")
            if len(s) == 8:
                r = int(s[2:4], 16)
                g = int(s[4:6], 16)
                b = int(s[6:8], 16)
            elif len(s) == 6:
                r = int(s[0:2], 16)
                g = int(s[2:4], 16)
                b = int(s[4:6], 16)
            else:
                return None
            return DB.Color(r, g, b)
        except Exception:
            return None

    def _is_param_filterable(self, doc, pkv):
        """Return True if the parameter can be used in a filter for element categories."""
        if not self._elements:
            return False
        try:
            param_id = self._get_param_id(doc, pkv)
            if not param_id:
                return False
            cat_ids = list(set(e.Category.Id for e in self._elements if e.Category))
            if not cat_ids:
                return False
            filterable = DB.ParameterFilterUtilities.GetFilterableParametersInCommon(
                doc,
                framework.to_clr_list(DB.ElementId, cat_ids),
            )
            param_id_val = get_elementid_value(param_id)
            return any(get_elementid_value(fid) == param_id_val for fid in filterable)
        except AttributeError:
            return True  # method not available in this Revit version
        except Exception:
            return True

    def _get_param_id(self, doc, pkv):
        """Return the ElementId of the parameter definition."""
        if pkv.name == "Workset":
            return DB.ElementId(int(DB.BuiltInParameter.ELEM_PARTITION_PARAM))
        if not self._elements:
            return None
        element = self._elements[0]
        param = element.LookupParameter(pkv.name)
        if not param:
            return None
        try:
            return param.Definition.Id
        except Exception:
            return None

    def _find_matching_filter(self, doc, pkv):
        """Search the document for an existing equals ParameterFilterElement matching the PKV."""
        try:
            collector = query.get_rule_filters(doc)
            for f in collector:
                info = filter_utils.dissect_parameter_filter(doc, f)
                if not info:
                    continue
                if not (
                    info["parameter_name"] == pkv.name
                    and info["storage_type"] == pkv.datatype
                    and info["value"] == pkv.value
                ):
                    continue
                # Require at least one overlapping category so filters scoped
                # to different categories (e.g. Walls vs. Doors) are not reused.
                if pkv.categories and info["categories"]:
                    pkv_cat_ids = set(
                        get_elementid_value(c.Id)
                        for c in pkv.categories
                        if c and hasattr(c, "Id")
                    )
                    filter_cat_ids = set(
                        get_elementid_value(c.Id)
                        for c in info["categories"]
                        if c and hasattr(c, "Id")
                    )
                    if filter_cat_ids and not pkv_cat_ids.intersection(filter_cat_ids):
                        continue
                return f
        except Exception:
            pass
        return None

    def _apply_one_filter(self, doc, view, pkv, revit_color, solid_fill_id, elements):
        """Create or reuse a ParameterFilterElement and apply colour override to view."""
        existing = self._find_matching_filter(doc, pkv)

        if existing:
            filter_id = existing.Id
        else:
            param_id = self._get_param_id(doc, pkv)
            if not param_id:
                return

            bic_list = []
            for e in elements:
                if e.Category:
                    try:
                        bic = e.Category.BuiltInCategory
                        if bic not in bic_list:
                            bic_list.append(bic)
                    except Exception:
                        pass

            base_name = _filter_base_name(pkv)
            if len(base_name) > 100:
                base_name = base_name[:97] + "..."
            existing = set(f.Name for f in query.get_rule_filters(doc))
            filter_name = unique_name(base_name, existing)

            # Convert value to the type create_param_value_filter expects
            if pkv.datatype == DB.StorageType.ElementId:
                param_value = get_elementid_from_value(pkv.value)
            else:
                param_value = pkv.value

            try:
                new_filter = revit_create.create_param_value_filter(
                    filter_name=filter_name,
                    param_id=param_id,
                    param_values=[param_value],
                    evaluator="==",
                    category_list=bic_list if bic_list else None,
                    doc=doc,
                )
                filter_id = new_filter.Id
            except Exception as ex:
                self.logger.warning(
                    "Failed to create filter for '{}': {}".format(pkv.name, ex)
                )
                return

        # Apply to view
        existing_filter_ids = list(view.GetFilters())
        if filter_id not in existing_filter_ids:
            view.AddFilter(filter_id)

        ogs = DB.OverrideGraphicSettings()
        ogs.SetSurfaceForegroundPatternColor(revit_color)
        if solid_fill_id:
            ogs.SetSurfaceForegroundPatternId(solid_fill_id)
            ogs.SetSurfaceForegroundPatternVisible(True)
        view.SetFilterOverrides(filter_id, ogs)
        view.SetFilterVisibility(filter_id, True)
        view.SetIsFilterEnabled(filter_id, True)

    # ── Apply ─────────────────────────────────────────────────────────────────

    def apply_clicked(self, sender, args):
        if not self._elements or not self._doc:
            return
        pending = self._collect_pending()
        doc = self._doc
        elements = list(self._elements)

        def _do_apply():
            codec = ValueCodec(doc)
            refusals = Counter()
            try:
                with revit.Transaction("Custom Properties Pane - Apply", doc=doc):
                    for element in elements:
                        self._apply_to_element(doc, element, pending, codec, refusals)
            except Exception as ex:
                self.logger.error("Apply failed: {}".format(ex))
            for (param_name, reason), count in refusals.most_common():
                self.logger.warning(
                    "'{}' was not set on {} of {} elements: {}".format(
                        param_name, count, len(elements), reason
                    )
                )

        execute_in_revit_context(_do_apply)

    def _collect_pending(self):
        """Return the edited fields; untouched ones must not be written back.

        Shown numbers are rounded, so writing an unedited field would change
        the value.
        """
        p = {}

        ws_text = self.workset_combo.Text.strip()
        if (
            ws_text
            and ws_text != self._varies
            and self._is_field_changed(self.workset_combo)
        ):
            match = [wid for name, wid in self._worksets if name == ws_text]
            p["workset_id"] = match[0] if match else None

        p["additional"] = {}
        for child in self.additional_panel.Children:
            try:
                lbl = None
                field = None
                for cc in child.Children:
                    if getattr(cc, "Tag", None) == _SEL_CB_TAG:
                        continue
                    if isinstance(cc, framework.Controls.TextBlock):
                        lbl = cc
                    elif isinstance(cc, framework.Controls.TextBox):
                        field = cc
                    elif isinstance(cc, framework.Controls.ComboBox):
                        field = cc
                    elif isinstance(cc, framework.Controls.CheckBox):
                        field = cc
                if lbl and field and self._is_field_changed(field):
                    if isinstance(field, framework.Controls.CheckBox):
                        if not field.IsEnabled:
                            continue
                        val = "1" if bool(field.IsChecked) else "0"
                    elif _pasted_number(field) is not None:
                        val = _pasted_number(field)
                    else:
                        tag = getattr(field, "Tag", None)
                        copied_integer = (
                            tag[1]
                            if isinstance(tag, tuple)
                            and len(tag) == 2
                            and tag[0] == _COPIED_INTEGER_TAG
                            else None
                        )
                        if (
                            isinstance(field, framework.Controls.TextBox)
                            and field.IsReadOnly
                        ):
                            if copied_integer is None:
                                continue  # opaque int not pasted — nothing to apply
                            val = str(copied_integer)
                        else:
                            val = field.Text.strip()
                            if not val or val == self._varies:
                                continue
                            if copied_integer is not None:
                                val = str(copied_integer)
                    p["additional"][lbl.Text] = val
            except Exception:
                pass

        return p

    def _apply_to_element(self, doc, element, pending, codec, refusals):
        if "workset_id" in pending and pending["workset_id"] is not None:
            _set_workset(doc, element, pending["workset_id"])

        for pname, pval in (pending.get("additional") or {}).items():
            _write_param(codec, element, pname, pval, refusals)
