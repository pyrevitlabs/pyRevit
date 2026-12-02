"""Base module for handling extensions parsing."""

# Extension types
# ------------------------------------------------------------------------------
LIB_EXTENSION_POSTFIX = ".lib"
UI_EXTENSION_POSTFIX = ".extension"


class UIExtensionType:
    """UI extension type."""

    ID = "extension"
    POSTFIX = ".extension"


class LIBExtensionType:
    """Library extension type."""

    ID = "lib"
    POSTFIX = ".lib"


class ExtensionTypes:
    """Extension types."""

    UI_EXTENSION = UIExtensionType
    LIB_EXTENSION = LIBExtensionType

    @classmethod
    def get_ext_types(cls):
        ext_types = set()
        for attr in dir(cls):
            if attr.endswith("_EXTENSION"):
                ext_types.add(getattr(cls, attr))
        return ext_types


# -----------------------------------------------------------------------------
# supported scripting languages
PYTHON_LANG = "python"
CSHARP_LANG = "csharp"
VB_LANG = "visualbasic"
RUBY_LANG = "ruby"
DYNAMO_LANG = "dynamobim"
GRASSHOPPER_LANG = "grasshopper"
PYTHON_ENGINE_CPYTHON = "cpython"
PYTHON_ENGINE_IRONPYTHON = "ironpython"
PYTHON_ENGINES = {PYTHON_ENGINE_CPYTHON, PYTHON_ENGINE_IRONPYTHON}
CPYTHON_HASHBANG = "#! python3"
CPYTHON_FIRST_LINE_MARKERS = ("python3", "cpython")

# supported script files
PYTHON_SCRIPT_FILE_FORMAT = ".py"
CSHARP_SCRIPT_FILE_FORMAT = ".cs"
VB_SCRIPT_FILE_FORMAT = ".vb"
RUBY_SCRIPT_FILE_FORMAT = ".rb"
DYNAMO_SCRIPT_FILE_FORMAT = ".dyn"
GRASSHOPPER_SCRIPT_FILE_FORMAT = ".gh"
GRASSHOPPERX_SCRIPT_FILE_FORMAT = ".ghx"
CONTENT_FILE_FORMAT = ".rfa"

# extension startup script
EXT_STARTUP_NAME = "startup"
PYTHON_EXT_STARTUP_FILE = EXT_STARTUP_NAME + PYTHON_SCRIPT_FILE_FORMAT
CSHARP_EXT_STARTUP_FILE = EXT_STARTUP_NAME + CSHARP_SCRIPT_FILE_FORMAT
VB_EXT_STARTUP_FILE = EXT_STARTUP_NAME + VB_SCRIPT_FILE_FORMAT
RUBY_EXT_STARTUP_FILE = EXT_STARTUP_NAME + RUBY_SCRIPT_FILE_FORMAT

# -----------------------------------------------------------------------------
# supported metadata formats
YAML_FILE_FORMAT = ".yaml"
JSON_FILE_FORMAT = ".json"

# metadata filenames
EXT_MANIFEST_NAME = "extension"
EXT_MANIFEST_FILE = EXT_MANIFEST_NAME + JSON_FILE_FORMAT

DEFAULT_BUNDLEMATA_NAME = "bundle"
BUNDLEMATA_POSTFIX = DEFAULT_BUNDLEMATA_NAME + YAML_FILE_FORMAT

# metadata schema: Exensions

# metadata schema: Bundles
MDATA_UI_TITLE = "title"
MDATA_TOOLTIP = "tooltip"
MDATA_AUTHOR = "author"
MDATA_AUTHORS = "authors"
MDATA_LAYOUT = "layout"
MDATA_CONTENT = "content"
MDATA_CONTENT_ALT = "content_alt"
MDATA_COMMAND_HELP_URL = "help_url"
MDATA_COMMAND_CONTEXT = "context"
MDATA_COMMAND_CONTEXT_TYPE = "type"
MDATA_COMMAND_CONTEXT_NOT = "not_"
MDATA_COMMAND_CONTEXT_ANY = "any"
MDATA_COMMAND_CONTEXT_ALL = "all"
MDATA_COMMAND_CONTEXT_EXACT = "exact"
MDATA_COMMAND_CONTEXT_NOTANY = MDATA_COMMAND_CONTEXT_NOT + MDATA_COMMAND_CONTEXT_ANY
MDATA_COMMAND_CONTEXT_NOTALL = MDATA_COMMAND_CONTEXT_NOT + MDATA_COMMAND_CONTEXT_ALL
MDATA_COMMAND_CONTEXT_NOTEXACT = MDATA_COMMAND_CONTEXT_NOT + MDATA_COMMAND_CONTEXT_EXACT
MDATA_COMMAND_CONTEXT_ANY_SEP = "|"
MDATA_COMMAND_CONTEXT_ALL_SEP = "&"
MDATA_COMMAND_CONTEXT_EXACT_SEP = ";"
MDATA_COMMAND_CONTEXT_RULE = "({rule})"
MDATA_MIN_REVIT_VERSION = "min_revit_version"
MDATA_MAX_REVIT_VERSION = "max_revit_version"
MDATA_BETA_SCRIPT = "is_beta"
MDATA_ENGINE = "engine"
MDATA_ENGINE_TYPE = "type"
MDATA_ENGINE_TYPE_EXPLICIT = "type_explicit"
ENGINE_CONFIG_CPYTHON = "CPython"
MDATA_ENGINE_CLEAN = "clean"
MDATA_ENGINE_FULLFRAME = "full_frame"
MDATA_ENGINE_PERSISTENT = "persistent"
MDATA_ENGINE_MAINTHREAD = "mainthread"
MDATA_LINK_BUTTON_MODULES = "modules"
MDATA_LINK_BUTTON_ASSEMBLY = "assembly"
MDATA_LINK_BUTTON_COMMAND_CLASS = "command_class"
MDATA_LINK_BUTTON_AVAIL_COMMAND_CLASS = "availability_class"
MDATA_URL_BUTTON_HYPERLINK = "hyperlink"
MDATA_CHECKBOX_CHECKED = "checked"
MDATA_TEMPLATES_KEY = "templates"
MDATA_BACKGROUND_KEY = "background"
MDATA_BACKGROUND_PANEL_KEY = "panel"
MDATA_BACKGROUND_TITLE_KEY = "title"
MDATA_BACKGROUND_SLIDEOUT_KEY = "slideout"
MDATA_HIGHLIGHT_KEY = "highlight"
MDATA_SHORTCUTS_KEY = "shortcuts"
MDATA_HIGHLIGHT_TYPE_NEW = "new"
MDATA_HIGHLIGHT_TYPE_UPDATED = "updated"
MDATA_COLLAPSED_KEY = "collapsed"
# metadata schema: DynamoBIM bundles
MDATA_ENGINE_DYNAMO_AUTOMATE = "automate"
MDATA_ENGINE_DYNAMO_PATH = "dynamo_path"
# MDATA_ENGINE_DYNAMO_PATH_EXEC = 'dynamo_path_exec'
MDATA_ENGINE_DYNAMO_PATH_CHECK_EXIST = "dynamo_path_check_existing"
MDATA_ENGINE_DYNAMO_FORCE_MANUAL_RUN = "dynamo_force_manual_run"
MDATA_ENGINE_DYNAMO_MODEL_NODES_INFO = "dynamo_model_nodes_info"

# metadata schema: Bundles | legacy
UI_TITLE_PARAM = "__title__"
DOCSTRING_PARAM = "__doc__"
AUTHOR_PARAM = "__author__"
AUTHORS_PARAM = "__authors__"
COMMAND_HELP_URL_PARAM = "__helpurl__"
COMMAND_CONTEXT_PARAM = "__context__"
MIN_REVIT_VERSION_PARAM = "__min_revit_ver__"
MAX_REVIT_VERSION_PARAM = "__max_revit_ver__"
SHIFT_CLICK_PARAM = "__shiftclick__"
BETA_SCRIPT_PARAM = "__beta__"
HIGHLIGHT_SCRIPT_PARAM = "__highlight__"
CLEAN_ENGINE_SCRIPT_PARAM = "__cleanengine__"
FULLFRAME_ENGINE_PARAM = "__fullframeengine__"
PERSISTENT_ENGINE_PARAM = "__persistentengine__"

# -----------------------------------------------------------------------------
# supported bundles
TAB_POSTFIX = ".tab"
PANEL_POSTFIX = ".panel"
LINK_BUTTON_POSTFIX = ".linkbutton"
INVOKE_BUTTON_POSTFIX = ".invokebutton"
PUSH_BUTTON_POSTFIX = ".pushbutton"
SMART_BUTTON_POSTFIX = ".smartbutton"
PULLDOWN_BUTTON_POSTFIX = ".pulldown"
STACK_BUTTON_POSTFIX = ".stack"
SPLIT_BUTTON_POSTFIX = ".splitbutton"
SPLITPUSH_BUTTON_POSTFIX = ".splitpushbutton"
PANEL_PUSH_BUTTON_POSTFIX = ".panelbutton"
NOGUI_COMMAND_POSTFIX = ".nobutton"
CONTENT_BUTTON_POSTFIX = ".content"
URL_BUTTON_POSTFIX = ".urlbutton"
COMBOBOX_POSTFIX = ".combobox"
CHECKBOX_POSTFIX = ".checkbox"
CONTEXT_MENU_POSTFIX = ".contextmenu"

# known bundle sub-directories
COMP_LIBRARY_DIR_NAME = "lib"
COMP_BIN_DIR_NAME = "bin"
COMP_HOOKS_DIR_NAME = "hooks"
COMP_CHECKS_DIR_NAME = "checks"
COMP_CHECK_POSTFIX = "_check.py"

# unique ids
UNIQUE_ID_SEPARATOR = "_"

# bundle layout elements
SEPARATOR_IDENTIFIER = "---"
SLIDEOUT_IDENTIFIER = ">>>"

# bundle icon
ICON_FILE_FORMAT = ".png"


def _engine_type_of(engine_meta):
    if not hasattr(engine_meta, "strip"):
        return None
    return engine_meta.strip()


def get_declared_engine_value(metadata):
    """Return the raw engine declaration of an extension manifest, if any.

    Accepts ``"engine": "cpython"`` and the bundle-style mapping
    ``"engine": {"type": "cpython", ...}`` that the C# loader also reads. A
    mapping without ``type`` only configures engine behavior and declares
    nothing. The value is returned as written, so a non-string ``type`` stays
    visible to callers that report unsupported declarations.
    """
    if not isinstance(metadata, dict):
        return None
    engine_meta = metadata.get(MDATA_ENGINE)
    if isinstance(engine_meta, dict):
        return engine_meta.get(MDATA_ENGINE_TYPE)
    return engine_meta


def get_declared_engine_type(metadata):
    """Return the string engine type an extension manifest declares, trimmed."""
    return _engine_type_of(get_declared_engine_value(metadata))


def get_bundle_engine_type(metadata):
    """Return the ``engine.type`` of a bundle's metadata, if any, trimmed.

    Unlike an extension manifest, a bundle declares its engine only through
    the ``engine:`` mapping; a scalar ``engine:`` is ignored, as the C#
    ``BundleParser`` ignores it. Mapping keys match case-insensitively and
    ignoring padding, as ``BundleParser`` normalizes them.
    """
    if not isinstance(metadata, dict):
        return None
    engine_meta = metadata.get(MDATA_ENGINE)
    if not isinstance(engine_meta, dict):
        return None
    for key, value in engine_meta.items():
        if hasattr(key, "strip") and key.strip().lower() == MDATA_ENGINE_TYPE:
            return _engine_type_of(value)
    return None


def first_line_selects_cpython(first_line):
    """Return whether a Python script's first line selects the CPython engine.

    Invariant:
        Mirrors ``ScriptRuntime.EngineType`` in C#: a case-sensitive substring
        match for any of ``CPYTHON_FIRST_LINE_MARKERS``, with or without
        ``#!``. It applies only when no bundle ``engine.type`` or extension
        ``cpython`` declaration has decided the engine already.
    """
    return any(marker in first_line for marker in CPYTHON_FIRST_LINE_MARKERS)


def get_declared_python_engine(metadata):
    """Return a valid extension-level Python engine declaration, if any."""
    declared_engine = get_declared_engine_type(metadata)
    if declared_engine is None:
        return None
    normalized_engine = declared_engine.strip().lower()
    if normalized_engine in PYTHON_ENGINES:
        return normalized_engine
    return None


ICON_DARK_SUFFIX = ".dark"
DEFAULT_ICON_FILE = "icon" + ICON_FILE_FORMAT
DEFAULT_ON_ICON_FILE = "on" + ICON_FILE_FORMAT
DEFAULT_OFF_ICON_FILE = "off" + ICON_FILE_FORMAT

# bundle media for tooltips
DEFAULT_MEDIA_FILENAME = "tooltip"

# bundle scripts
DEFAULT_SCRIPT_NAME = "script"
DEFAULT_CONFIG_NAME = "config"

# script files
PYTHON_SCRIPT_POSTFIX = DEFAULT_SCRIPT_NAME + PYTHON_SCRIPT_FILE_FORMAT
PYTHON_CONFIG_SCRIPT_POSTFIX = DEFAULT_CONFIG_NAME + PYTHON_SCRIPT_FILE_FORMAT

CSHARP_SCRIPT_POSTFIX = DEFAULT_SCRIPT_NAME + CSHARP_SCRIPT_FILE_FORMAT
CSHARP_CONFIG_SCRIPT_POSTFIX = DEFAULT_CONFIG_NAME + CSHARP_SCRIPT_FILE_FORMAT

VB_SCRIPT_POSTFIX = DEFAULT_SCRIPT_NAME + VB_SCRIPT_FILE_FORMAT
VB_CONFIG_SCRIPT_POSTFIX = DEFAULT_CONFIG_NAME + VB_SCRIPT_FILE_FORMAT

RUBY_SCRIPT_POSTFIX = DEFAULT_SCRIPT_NAME + RUBY_SCRIPT_FILE_FORMAT
RUBY_CONFIG_SCRIPT_POSTFIX = DEFAULT_CONFIG_NAME + RUBY_SCRIPT_FILE_FORMAT

DYNAMO_SCRIPT_POSTFIX = DEFAULT_SCRIPT_NAME + DYNAMO_SCRIPT_FILE_FORMAT
DYNAMO_CONFIG_SCRIPT_POSTFIX = DEFAULT_CONFIG_NAME + DYNAMO_SCRIPT_FILE_FORMAT

GRASSHOPPER_SCRIPT_POSTFIX = DEFAULT_SCRIPT_NAME + GRASSHOPPER_SCRIPT_FILE_FORMAT
GRASSHOPPER_CONFIG_SCRIPT_POSTFIX = DEFAULT_CONFIG_NAME + GRASSHOPPER_SCRIPT_FILE_FORMAT

GRASSHOPPERX_SCRIPT_POSTFIX = DEFAULT_SCRIPT_NAME + GRASSHOPPERX_SCRIPT_FILE_FORMAT
GRASSHOPPERX_CONFIG_SCRIPT_POSTFIX = (
    DEFAULT_CONFIG_NAME + GRASSHOPPERX_SCRIPT_FILE_FORMAT
)

# bundle content
DEFAULT_CONTENT_NAME = "content"
DEFAULT_ALT_CONTENT_NAME = "other"

CONTENT_POSTFIX = DEFAULT_CONTENT_NAME + CONTENT_FILE_FORMAT
CONTENT_VERSION_POSTFIX = DEFAULT_CONTENT_NAME + "_{version}" + CONTENT_FILE_FORMAT

ALT_CONTENT_POSTFIX = DEFAULT_ALT_CONTENT_NAME + CONTENT_FILE_FORMAT
ALT_CONTENT_VERSION_POSTFIX = (
    DEFAULT_ALT_CONTENT_NAME + "_{version}" + CONTENT_FILE_FORMAT
)

# bundle help
HELP_FILE_PATTERN = r".*help\..+"

# -----------------------------------------------------------------------------
# Command bundle defaults
CTX_SELETION = "selection"
CTX_ZERODOC = "zero-doc"
