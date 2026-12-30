"""Base classes for pyRevit extension components."""

import os
import os.path as op
import re
import json
import codecs

from pyrevit import PyRevitException, HOST_APP
from pyrevit.compat import safe_strtype
from pyrevit import framework
from pyrevit import coreutils
from pyrevit.coreutils.logger import get_logger
import pyrevit.extensions as exts
from pyrevit.extensions.genericcomps import GenericComponent
from pyrevit.extensions.genericcomps import GenericUIContainer
from pyrevit.extensions.genericcomps import GenericUICommand
from pyrevit import versionmgr


# pylint: disable=W0703,C0302,C0103
mlogger = get_logger(__name__)


EXT_HASH_VALUE_KEY = "dir_hash_value"
EXT_HASH_VERSION_KEY = "pyrvt_version"


# Derived classes here correspond to similar elements in Revit ui.
# Under Revit UI:
# Packages contain Tabs, Tabs contain, Panels, Panels contain Stacks,
# Commands, or Command groups
# ------------------------------------------------------------------------------
class NoButton(GenericUICommand):
    """This is not a button."""

    type_id = exts.NOGUI_COMMAND_POSTFIX


class NoScriptButton(GenericUICommand):
    """Base for buttons that doesn't run a script."""

    def __init__(self, cmp_path=None, needs_commandclass=False):
        # using classname otherwise exceptions in superclasses won't show
        GenericUICommand.__init__(self, cmp_path=cmp_path, needs_script=False)
        self.assembly = self.command_class = self.avail_command_class = None
        # read metadata from metadata file
        if self.meta:
            # get the target assembly from metadata
            self.assembly = self.meta.get(exts.MDATA_LINK_BUTTON_ASSEMBLY, None)

            # get the target command class from metadata
            self.command_class = self.meta.get(
                exts.MDATA_LINK_BUTTON_COMMAND_CLASS, None
            )

            # get the target command class from metadata
            self.avail_command_class = self.meta.get(
                exts.MDATA_LINK_BUTTON_AVAIL_COMMAND_CLASS, None
            )

            # for invoke buttons there is no script source so
            # assign the metadata file to the script
            self.script_file = self.config_script_file = self.meta_file
        else:
            mlogger.debug("%s does not specify target assembly::class.", self)

        if self.directory and not self.assembly:
            mlogger.error("%s does not specify target assembly.", self)

        if self.directory and needs_commandclass and not self.command_class:
            mlogger.error("%s does not specify target command class.", self)

        mlogger.debug(
            "%s assembly.class: %s.%s", self, self.assembly, self.command_class
        )

    def get_target_assembly(self, required=False):
        assm_file = self.assembly.lower()
        if not assm_file.endswith(framework.ASSEMBLY_FILE_TYPE):
            assm_file += "." + framework.ASSEMBLY_FILE_TYPE

        # try finding assembly for this specific host version
        target_asm_by_host = self.find_bundle_module(assm_file, by_host=True)
        if target_asm_by_host:
            return target_asm_by_host
        # try find assembly by its name
        target_asm = self.find_bundle_module(assm_file)
        if target_asm:
            return target_asm

        if required:
            mlogger.error("%s can not find target assembly.", self)

        return ""


class LinkButton(NoScriptButton):
    """Link button."""

    type_id = exts.LINK_BUTTON_POSTFIX

    def __init__(self, cmp_path=None):
        # using classname otherwise exceptions in superclasses won't show
        NoScriptButton.__init__(self, cmp_path=cmp_path, needs_commandclass=True)

        if self.context:
            mlogger.warn(
                'Linkbutton bundles do not support "context:". '
                'Use "availability_class:" instead and specify name of '
                "availability class in target assembly | %s",
                self,
            )
            self.context = None


class InvokeButton(NoScriptButton):
    """Invoke button."""

    type_id = exts.INVOKE_BUTTON_POSTFIX

    def __init__(self, cmp_path=None):
        # using classname otherwise exceptions in superclasses won't show
        NoScriptButton.__init__(self, cmp_path=cmp_path)


class PushButton(GenericUICommand):
    """Push button."""

    type_id = exts.PUSH_BUTTON_POSTFIX


class PanelPushButton(GenericUICommand):
    """Panel push button."""

    type_id = exts.PANEL_PUSH_BUTTON_POSTFIX


class SmartButton(GenericUICommand):
    """Smart button."""

    type_id = exts.SMART_BUTTON_POSTFIX


class CheckBoxButton(GenericUICommand):
    """Ribbon checkbox whose script defines ``__chk_*__`` event handlers.

    Note:
        Revit's API has no ribbon checkbox, so the C# loader builds this one
        as an AdWindows ``RibbonCheckBox``. Its handlers run outside Revit API
        context and must not open transactions, and a stack can hold it only
        alongside other checkboxes.
    """

    type_id = exts.CHECKBOX_POSTFIX


class ContentButton(GenericUICommand):
    """Content Button."""

    type_id = exts.CONTENT_BUTTON_POSTFIX

    def __init__(self, cmp_path=None):
        # using classname otherwise exceptions in superclasses won't show
        GenericUICommand.__init__(self, cmp_path=cmp_path, needs_script=False)

        # Initialize content paths
        self.content = None
        self.content_alt = None

        # Try to get content file from metadata first
        if self.meta:
            content_from_meta = self.meta.get(exts.MDATA_CONTENT, None)
            if content_from_meta:
                resolved_path = self._resolve_content_path(content_from_meta)
                if resolved_path:
                    self.script_file = resolved_path
                else:
                    mlogger.error(
                        "Content file specified in metadata not found: %s",
                        content_from_meta,
                    )

            alt_content_from_meta = self.meta.get(exts.MDATA_CONTENT_ALT, None)
            if alt_content_from_meta:
                resolved_alt_path = self._resolve_content_path(alt_content_from_meta)
                if resolved_alt_path:
                    self.config_script_file = resolved_alt_path
                else:
                    mlogger.error(
                        "Alternative content file specified in metadata not found: %s",
                        alt_content_from_meta,
                    )

        # Fall back to naming convention if not found in metadata
        # find content file
        if not self.script_file:
            self.script_file = self.find_bundle_file(
                [
                    exts.CONTENT_VERSION_POSTFIX.format(version=HOST_APP.version),
                ]
            )
            if not self.script_file:
                self.script_file = self.find_bundle_file(
                    [
                        exts.CONTENT_POSTFIX,
                    ]
                )
        # requires at least one bundles
        if self.directory and not self.script_file:
            mlogger.error("Command %s: Does not have content file.", self)
            self.script_file = ""

        # find alternative content file
        if not self.config_script_file:
            self.config_script_file = self.find_bundle_file(
                [
                    exts.ALT_CONTENT_VERSION_POSTFIX.format(version=HOST_APP.version),
                ]
            )
            if not self.config_script_file:
                self.config_script_file = self.find_bundle_file(
                    [
                        exts.ALT_CONTENT_POSTFIX,
                    ]
                )
        if not self.config_script_file:
            self.config_script_file = self.script_file

    def _resolve_content_path(self, path):
        # Check if it's an absolute path
        if op.isabs(path):
            if op.exists(path):
                if not path.lower().endswith(exts.CONTENT_FILE_FORMAT):
                    mlogger.error(
                        "Content file must be a Revit family (.rfa): %s", path
                    )
                    return None
                return path
            else:
                mlogger.error("Content file specified in metadata not found: %s", path)
                return None

        # Treat as relative to bundle directory
        if self.directory:
            # Normalize the path to handle .. and . properly
            bundle_path = op.normpath(op.join(self.directory, path))
            if op.exists(bundle_path):
                if not bundle_path.lower().endswith(exts.CONTENT_FILE_FORMAT):
                    mlogger.error(
                        "Content file must be a Revit family (.rfa): %s", bundle_path
                    )
                    return None
                return bundle_path
            else:
                mlogger.error(
                    "Content file specified in metadata not found: %s (resolved to: %s)",
                    path,
                    bundle_path,
                )
                return None

        mlogger.error(
            "Content file specified in metadata not found: %s (no bundle directory)",
            path,
        )
        return None


class URLButton(GenericUICommand):
    """URL button."""

    type_id = exts.URL_BUTTON_POSTFIX

    def __init__(self, cmp_path=None):
        # using classname otherwise exceptions in superclasses won't show
        GenericUICommand.__init__(self, cmp_path=cmp_path, needs_script=False)
        self.target_url = None
        # read metadata from metadata file
        if self.meta:
            # get the target url from metadata
            self.target_url = self.meta.get(exts.MDATA_URL_BUTTON_HYPERLINK, None)
            # for url buttons there is no script source so
            # assign the metadata file to the script
            self.script_file = self.config_script_file = self.meta_file
        else:
            mlogger.debug("%s does not specify target assembly::class.", self)

        if self.directory and not self.target_url:
            mlogger.error("%s does not specify target url.", self)

        mlogger.debug("%s target url: %s", self, self.target_url)

    def get_target_url(self):
        return self.target_url or ""


class GenericUICommandGroup(GenericUIContainer):
    """Generic UI command group.

    Command groups only include commands.
    These classes can include GenericUICommand as sub components.
    """

    allowed_sub_cmps = [GenericUICommand, NoScriptButton]

    @property
    def control_id(self):
        # stacks don't have control id
        if self.parent_ctrl_id:
            deepend_parent_id = self.parent_ctrl_id.replace(
                "_%CustomCtrl", "_%CustomCtrl_%CustomCtrl"
            )
            return deepend_parent_id + "%{}".format(self.name)
        else:
            return "%{}%".format(self.name)

    def has_commands(self):
        for component in self:
            if isinstance(component, GenericUICommand):
                return True


class PullDownButtonGroup(GenericUICommandGroup):
    """Pulldown button group."""

    type_id = exts.PULLDOWN_BUTTON_POSTFIX


class ComboBoxGroup(GenericUICommandGroup):
    """ComboBox group."""

    type_id = exts.COMBOBOX_POSTFIX

    def __init__(self, cmp_path=None):
        GenericUICommandGroup.__init__(self, cmp_path=cmp_path)
        self.members = []

        # Read members from metadata
        if not self.meta:
            return
        raw_members = self.meta.get("members", [])
        if isinstance(raw_members, list):
            # Process list of members - preserve full dict for rich metadata (icons, tooltips, etc.)
            processed_members = []
            for m in raw_members:
                if isinstance(m, dict) or (hasattr(m, "get") and hasattr(m, "keys")):
                    # OrderedDict or dict format: {'id': 'settings', 'text': 'Settings', 'icon': '...', ...}
                    # Preserve the full dictionary to keep all properties (icon, tooltip, group, etc.)
                    processed_members.append(m)
                elif isinstance(m, (list, tuple)) and len(m) >= 2:
                    # Tuple/list format: ('id', 'text') - convert to dict for consistency
                    processed_members.append({"id": m[0], "text": m[1]})
                elif isinstance(m, str):
                    # String format: 'Option 1' - convert to dict for consistency
                    processed_members.append({"id": m, "text": m})
            self.members = processed_members
        elif isinstance(raw_members, dict):
            # Dict format: {'A': 'Option A'} - convert to list of dicts
            self.members = [{"id": k, "text": v} for k, v in raw_members.items()]


class SplitPushButtonGroup(GenericUICommandGroup):
    """Split push button group."""

    type_id = exts.SPLITPUSH_BUTTON_POSTFIX


class SplitButtonGroup(GenericUICommandGroup):
    """Split button group."""

    type_id = exts.SPLIT_BUTTON_POSTFIX


class GenericStack(GenericUIContainer):
    """Generic UI stack.

    Stacks include GenericUICommand, or GenericUICommandGroup.
    """

    type_id = exts.STACK_BUTTON_POSTFIX

    allowed_sub_cmps = [GenericUICommandGroup, GenericUICommand, NoScriptButton]

    @property
    def control_id(self):
        # stacks don't have control id
        return self.parent_ctrl_id if self.parent_ctrl_id else ""

    def has_commands(self):
        for component in self:
            if not component.is_container:
                if isinstance(component, GenericUICommand):
                    return True
            else:
                if component.has_commands():
                    return True


class StackButtonGroup(GenericStack):
    """Stack buttons group."""

    type_id = exts.STACK_BUTTON_POSTFIX


class Panel(GenericUIContainer):
    """Panel container.

    Panels include GenericStack, GenericUICommand, or GenericUICommandGroup
    """

    type_id = exts.PANEL_POSTFIX
    allowed_sub_cmps = [
        GenericStack,
        GenericUICommandGroup,
        GenericUICommand,
        NoScriptButton,
    ]

    def __init__(self, cmp_path=None):
        # using classname otherwise exceptions in superclasses won't show
        GenericUIContainer.__init__(self, cmp_path=cmp_path)
        self.panel_background = self.title_background = self.slideout_background = None
        # read metadata from metadata file
        if self.meta:
            # check for background color configs
            self.panel_background = self.meta.get(exts.MDATA_BACKGROUND_KEY, None)
            if self.panel_background:
                if isinstance(self.panel_background, dict):
                    self.title_background = self.panel_background.get(
                        exts.MDATA_BACKGROUND_TITLE_KEY, None
                    )
                    self.slideout_background = self.panel_background.get(
                        exts.MDATA_BACKGROUND_SLIDEOUT_KEY, None
                    )
                    self.panel_background = self.panel_background.get(
                        exts.MDATA_BACKGROUND_PANEL_KEY, None
                    )
                elif not isinstance(self.panel_background, str):
                    mlogger.error("%s bad background definition in metadata.", self)

    def has_commands(self):
        for component in self:
            if not component.is_container:
                if isinstance(component, GenericUICommand):
                    return True
            else:
                if component.has_commands():
                    return True

    def contains(self, item_name):
        # Panels contain stacks. But stacks itself does not have any ui and its
        # subitems are displayed within the ui of the parent panel.
        # This is different from pulldowns and other button groups.
        # Button groups, contain and display their sub components in their
        # own drop down menu. So when checking if panel has a button,
        # panel should check all the items visible to the user and respond.
        item_exists = GenericUIContainer.contains(self, item_name)
        if item_exists:
            return True
        else:
            # if child is a stack item, check its children too
            for component in self:
                if isinstance(component, GenericStack) and component.contains(
                    item_name
                ):
                    return True


class Tab(GenericUIContainer):
    """Tab container for Panels."""

    type_id = exts.TAB_POSTFIX
    allowed_sub_cmps = [Panel]

    def has_commands(self):
        for panel in self:
            if panel.has_commands():
                return True
        return False


class ContextSubMenu(GenericUIContainer):
    """Pulldown inside a context menu, which Revit shows as a submenu.

    Unlike a ribbon pulldown it can hold further pulldowns, as the C# loader
    nests them.
    """

    type_id = exts.PULLDOWN_BUTTON_POSTFIX
    allowed_sub_cmps = []


CONTEXT_MENU_ITEM_TYPES = [ContextSubMenu, PushButton, URLButton, InvokeButton]
ContextSubMenu.allowed_sub_cmps = CONTEXT_MENU_ITEM_TYPES


class ContextMenu(GenericUIContainer):
    """Container of commands that Revit 2025 and newer show in its right-click menu.

    Note:
        Only the C# loader builds the menu. This class lets Python code find the
        commands, which have no ribbon button.
    """

    type_id = exts.CONTEXT_MENU_POSTFIX
    allowed_sub_cmps = CONTEXT_MENU_ITEM_TYPES


class Extension(GenericUIContainer):
    """UI Tools extension."""

    type_id = exts.ExtensionTypes.UI_EXTENSION.POSTFIX
    allowed_sub_cmps = [Tab, ContextMenu]
    script_engine = None

    def __init__(self, cmp_path=None):
        self.pyrvt_version = None
        self.dir_hash_value = None
        self.script_engine = None
        # using classname otherwise exceptions in superclasses won't show
        GenericUIContainer.__init__(self, cmp_path=cmp_path)

    def _calculate_extension_dir_hash(self):
        """Creates a unique hash # to represent state of directory."""
        # search does not include png files:
        #   if png files are added the parent folder mtime gets affected
        #   cache only saves the png address and not the contents so they'll
        #   get loaded everytime
        #       see http://stackoverflow.com/a/5141710/2350244
        dir_pattern = "|".join(
            re.escape(name)
            for name in (
                exts.TAB_POSTFIX,
                exts.PANEL_POSTFIX,
                exts.PULLDOWN_BUTTON_POSTFIX,
                exts.SPLIT_BUTTON_POSTFIX,
                exts.SPLITPUSH_BUTTON_POSTFIX,
                exts.STACK_BUTTON_POSTFIX,
                exts.PUSH_BUTTON_POSTFIX,
                exts.SMART_BUTTON_POSTFIX,
                exts.LINK_BUTTON_POSTFIX,
                exts.PANEL_PUSH_BUTTON_POSTFIX,
                exts.PANEL_PUSH_BUTTON_POSTFIX,
                exts.CONTENT_BUTTON_POSTFIX,
                exts.COMBOBOX_POSTFIX,
                exts.CHECKBOX_POSTFIX,
                exts.CONTEXT_MENU_POSTFIX,
                exts.COMP_LIBRARY_DIR_NAME,
                exts.COMP_HOOKS_DIR_NAME,
            )
        )
        file_pattern = "|".join(
            re.escape(name)
            for name in (
                exts.PYTHON_SCRIPT_FILE_FORMAT,
                exts.CSHARP_SCRIPT_FILE_FORMAT,
                exts.VB_SCRIPT_FILE_FORMAT,
                exts.RUBY_SCRIPT_FILE_FORMAT,
                exts.DYNAMO_SCRIPT_FILE_FORMAT,
                exts.GRASSHOPPER_SCRIPT_FILE_FORMAT,
                exts.GRASSHOPPERX_SCRIPT_FILE_FORMAT,
                exts.CONTENT_FILE_FORMAT,
                exts.YAML_FILE_FORMAT,
                exts.JSON_FILE_FORMAT,
            )
        )
        from pyrevit.revit import ui

        return coreutils.calculate_dir_hash(
            self.directory, dir_pattern, file_pattern
        ) + str(ui.get_current_theme())

    def _update_from_directory(self):  # pylint: disable=W0221
        # using classname otherwise exceptions in superclasses won't show
        GenericUIContainer._update_from_directory(self)
        try:
            manifest = self.get_manifest()
        except (IOError, OSError) as manifest_err:
            mlogger.warning(
                "Can not read extension manifest: %s | %s",
                self.get_manifest_file(),
                manifest_err,
            )
            manifest = None
        self.script_engine = exts.get_declared_python_engine(manifest)
        declared_engine = exts.get_declared_engine_value(manifest)
        if declared_engine is not None and self.script_engine is None:
            mlogger.warning(
                "Ignoring unsupported extension Python engine declaration: %s",
                declared_engine,
            )
        self.pyrvt_version = versionmgr.get_pyrevit_version().get_formatted()

        # extensions can store event hooks under
        # hooks/ inside the component folder
        hooks_path = op.join(self.directory, exts.COMP_HOOKS_DIR_NAME)
        self.hooks_path = hooks_path if op.exists(hooks_path) else None

        # extensions can store preflight checks under
        # checks/ inside the component folder
        checks_path = op.join(self.directory, exts.COMP_CHECKS_DIR_NAME)
        self.checks_path = checks_path if op.exists(checks_path) else None

        self.dir_hash_value = self._calculate_extension_dir_hash()

    @property
    def control_id(self):
        return None

    @property
    def startup_script(self):
        return self.find_bundle_file(
            [
                exts.PYTHON_EXT_STARTUP_FILE,
                exts.CSHARP_EXT_STARTUP_FILE,
                exts.VB_EXT_STARTUP_FILE,
                exts.RUBY_EXT_STARTUP_FILE,
            ]
        )

    def get_hash(self):
        return coreutils.get_str_hash(safe_strtype(self.get_cache_data()))

    def get_all_commands(self):
        return self.find_components_of_type(GenericUICommand)

    def get_manifest_file(self):
        return self.get_bundle_file(exts.EXT_MANIFEST_FILE)

    def get_manifest(self):
        manifest_file = self.get_manifest_file()
        if manifest_file:
            with codecs.open(manifest_file, "r", "utf-8") as mfile:
                try:
                    manifest_cfg = json.load(mfile)
                    return manifest_cfg
                except Exception as manfload_err:
                    reported = self.__dict__.setdefault(
                        "_reported_manifest_errors", set()
                    )
                    if manifest_file not in reported:
                        reported.add(manifest_file)
                        print(
                            "Can not parse ext manifest file: {} | {}".format(
                                manifest_file,
                                coreutils.get_exception_message(manfload_err),
                            )
                        )
                    return

    def configure(self):
        cfg_dict = self.get_manifest()
        if cfg_dict:
            for component in self:
                component.configure(cfg_dict)

    def get_extension_modules(self):
        modules = []
        if self.binary_path and op.exists(self.binary_path):
            for item in os.listdir(self.binary_path):
                item_path = op.join(self.binary_path, item)
                item_name = item.lower()
                if op.isfile(item_path) and item_name.endswith(
                    framework.ASSEMBLY_FILE_TYPE
                ):
                    modules.append(item_path)
        return modules

    def get_command_modules(self):
        referenced_modules = set()
        for cmd in self.get_all_commands():
            for module in cmd.modules:
                cmd_module = cmd.find_bundle_module(module)
                if cmd_module:
                    referenced_modules.add(cmd_module)
        return referenced_modules

    def get_hooks(self):
        hook_scripts = os.listdir(self.hooks_path) if self.hooks_path else []
        return [op.join(self.hooks_path, x) for x in hook_scripts]

    def get_checks(self):
        """Get the preflight check scripts of this extension.

        Only files ending in ``_check.py`` (case-insensitive) are checks. Any
        other file in ``checks/`` is a helper module and is never loaded as a
        check.

        Returns:
            list[str]: full paths of the check scripts.
        """
        check_scripts = os.listdir(self.checks_path) if self.checks_path else []
        return [
            op.join(self.checks_path, x)
            for x in check_scripts
            if x.lower().endswith(exts.COMP_CHECK_POSTFIX)
        ]


class LibraryExtension(GenericComponent):
    """Library extension."""

    type_id = exts.ExtensionTypes.LIB_EXTENSION.POSTFIX

    def __init__(self, cmp_path=None):
        # using classname otherwise exceptions in superclasses won't show
        GenericComponent.__init__(self)
        self.directory = cmp_path

        if self.directory:
            self.name = op.splitext(op.basename(self.directory))[0]

    def __repr__(self):
        return "<type_id '{}' name '{}' @ '{}'>".format(
            self.type_id, self.name, self.directory
        )

    @classmethod
    def matches(cls, component_path):
        return component_path.lower().endswith(cls.type_id)


class ComboBoxContext(object):
    """Context object providing access to ComboBox state and data.

    This object is passed to event handlers and provides a convenient
    interface to access the current ComboBox state.

    Attributes:
        combobox: The raw Revit ComboBox API object
        component: The parsed component metadata
        ui_item: The pyRevit UI wrapper for the ComboBox
        uiapp: The Revit UIApplication instance
    """

    def __init__(self, component, ui_item, uiapp, combobox=None):
        """Initialize the ComboBoxContext.

        Args:
            component: The parsed component metadata
            ui_item: The pyRevit UI wrapper for the ComboBox
            uiapp: The Revit UIApplication instance
            combobox: The raw Revit ComboBox API object (optional)
        """
        self._component = component
        self._ui_item = ui_item
        self._uiapp = uiapp
        self._combobox = combobox
        self._user_data = {}

    @property
    def combobox(self):
        """Get the raw Revit ComboBox API object.

        Returns:
            (Autodesk.Revit.UI.ComboBox): The Revit ComboBox control
        """
        if self._combobox:
            return self._combobox
        if self._ui_item and hasattr(self._ui_item, "get_rvtapi_object"):
            return self._ui_item.get_rvtapi_object()
        return None

    @property
    def current_item(self):
        """Get the currently selected ComboBoxMemberData.

        Returns:
            (Autodesk.Revit.UI.ComboBoxMemberData): Current selected item or None
        """
        cmb = self.combobox
        if cmb and hasattr(cmb, "Current"):
            return cmb.Current
        return None

    @property
    def current_value(self):
        """Get the text of the currently selected item.

        Returns:
            (str): The ItemText of the current selection, or empty string
        """
        item = self.current_item
        if item and hasattr(item, "ItemText"):
            return item.ItemText
        return ""

    @property
    def current_name(self):
        """Get the name/id of the currently selected item.

        Returns:
            (str): The Name of the current selection, or empty string
        """
        item = self.current_item
        if item and hasattr(item, "Name"):
            return item.Name
        return ""

    @property
    def items(self):
        """Get all items in the ComboBox.

        Returns:
            (list): List of ComboBoxMemberData items
        """
        cmb = self.combobox
        if cmb and hasattr(cmb, "GetItems"):
            return list(cmb.GetItems())
        return []

    @property
    def item_count(self):
        """Get the number of items in the ComboBox.

        Returns:
            (int): Number of items
        """
        return len(self.items)

    @property
    def item_texts(self):
        """Get the text values of all items.

        Returns:
            (list[str]): List of item text values
        """
        return [item.ItemText for item in self.items if hasattr(item, "ItemText")]

    @property
    def item_names(self):
        """Get the names/ids of all items.

        Returns:
            (list[str]): List of item names
        """
        return [item.Name for item in self.items if hasattr(item, "Name")]

    @property
    def component(self):
        """Get the parsed component metadata.

        Returns:
            The component metadata object
        """
        return self._component

    @property
    def ui_item(self):
        """Get the pyRevit UI wrapper.

        Returns:
            The pyRevit UI wrapper for the ComboBox
        """
        return self._ui_item

    @property
    def uiapp(self):
        """Get the Revit UIApplication instance.

        Returns:
            (Autodesk.Revit.UI.UIApplication): The UIApplication
        """
        return self._uiapp

    @property
    def directory(self):
        """Get the component's bundle directory.

        Returns:
            (str): Path to the component directory
        """
        if hasattr(self._component, "directory"):
            return self._component.directory
        return ""

    @property
    def name(self):
        """Get the component name.

        Returns:
            (str): Component name
        """
        if hasattr(self._component, "name"):
            return self._component.name
        return ""

    @property
    def display_name(self):
        """Get the component display name.

        Returns:
            (str): Component display name
        """
        if hasattr(self._component, "display_name"):
            return self._component.display_name
        return ""

    @property
    def user_data(self):
        """Get the user data dictionary for storing custom data.

        Returns:
            (dict): Dictionary for storing custom data between events
        """
        return self._user_data

    def set_current(self, item_name_or_text):
        """Set the current selection by name or text.

        Args:
            item_name_or_text (str): The Name or ItemText of the item to select

        Returns:
            (bool): True if item was found and selected
        """
        cmb = self.combobox
        if not cmb:
            return False

        for item in self.items:
            if (hasattr(item, "Name") and item.Name == item_name_or_text) or (
                hasattr(item, "ItemText") and item.ItemText == item_name_or_text
            ):
                try:
                    cmb.Current = item
                    return True
                except Exception as ex:
                    mlogger.debug("Error setting current item: %s", ex)
                    return False
        return False

    def get_item_by_name(self, name):
        """Get an item by its Name.

        Args:
            name (str): The Name to search for

        Returns:
            (ComboBoxMemberData): The item or None
        """
        for item in self.items:
            if hasattr(item, "Name") and item.Name == name:
                return item
        return None

    def get_item_by_text(self, text):
        """Get an item by its ItemText.

        Args:
            text (str): The ItemText to search for

        Returns:
            (ComboBoxMemberData): The item or None
        """
        for item in self.items:
            if hasattr(item, "ItemText") and item.ItemText == text:
                return item
        return None
