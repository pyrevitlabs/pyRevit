"""Manage information about pyRevit sessions."""

import sys
from collections import namedtuple

from pyrevit import HOST_APP, HOME_DIR

from pyrevit._perf import time_block as _perfblock
from pyrevit import versionmgr
from pyrevit.compat import safe_strtype
from pyrevit.versionmgr import about
from pyrevit import coreutils
from pyrevit.coreutils.logger import get_logger
from pyrevit.coreutils import envvars
from pyrevit.userconfig import user_config
from pyrevit import runtime
from pyrevit.loader.systemdiag import system_diag


# pylint: disable=W0703,C0302,C0103
mlogger = get_logger(__name__)


RuntimeInfo = namedtuple(
    "RuntimeInfo", ["pyrevit_version", "engine_version", "host_version"]
)
"""Session runtime information tuple.

Args:
    pyrevit_version (str): formatted pyRevit version
    engine_version (str): active IronPython engine version
    host_version (str): Current Revit version
"""


def setup_runtime_vars():
    """Setup runtime environment variables with session information.

    Note:
        Without an attachment that names both a clone and one of its engines, the
        clone name is "Unknown" and the IronPython version is "0".
    """
    # set pyrevit version
    with _perfblock("pyrevit.loader.sessioninfo:pyrevit version"):
        pyrvt_ver = versionmgr.get_pyrevit_version().get_formatted()
    envvars.set_pyrevit_env_var(envvars.VERSION_ENVVAR, pyrvt_ver)

    # set app version env var
    with _perfblock("pyrevit.loader.sessioninfo:host subversion"):
        envvars.set_pyrevit_env_var(envvars.APPVERSION_ENVVAR, HOST_APP.subversion)

    # set ironpython engine version env var
    with _perfblock("pyrevit.loader.sessioninfo:attachment"):
        attachment = user_config.get_current_attachment()
    clone = attachment.Clone if attachment else None
    engine = attachment.Engine if clone else None
    if engine:
        envvars.set_pyrevit_env_var(envvars.CLONENAME_ENVVAR, clone.Name)
        envvars.set_pyrevit_env_var(envvars.IPYVERSION_ENVVAR, str(engine.Version))
    else:
        if clone:
            mlogger.warning(
                'No engine of clone "%s" contains "%s", named by manifest "%s".',
                clone.ClonePath,
                attachment.Manifest.Assembly,
                attachment.Manifest.FilePath,
            )
        else:
            mlogger.debug("Can not determine attachment.")
        envvars.set_pyrevit_env_var(envvars.CLONENAME_ENVVAR, "Unknown")
        envvars.set_pyrevit_env_var(envvars.IPYVERSION_ENVVAR, "0")

    # set cpython engine version env var
    with _perfblock("pyrevit.loader.sessioninfo:active cpython engine"):
        cpyengine = user_config.get_active_cpython_engine()
    if cpyengine:
        envvars.set_pyrevit_env_var(envvars.CPYVERSION_ENVVAR, str(cpyengine.Version))
    else:
        envvars.set_pyrevit_env_var(envvars.CPYVERSION_ENVVAR, "0")

    # set a list of important assemblies
    # this is required for dotnet script execution
    with _perfblock("pyrevit.loader.sessioninfo:referenced assemblies"):
        set_loaded_pyrevit_referenced_modules(runtime.get_references())


def get_runtime_info():
    """Return runtime information tuple.

    Returns:
        (RuntimeInfo): runtime info tuple

    Examples:
        ```python
        sessioninfo.get_runtime_info()
        ```
    """
    return RuntimeInfo(
        pyrevit_version=envvars.get_pyrevit_env_var(envvars.VERSION_ENVVAR),
        engine_version=envvars.get_pyrevit_env_var(envvars.IPYVERSION_ENVVAR),
        host_version=envvars.get_pyrevit_env_var(envvars.APPVERSION_ENVVAR),
    )


def set_session_uuid(uuid_str):
    """Set session uuid on environment variable.

    Args:
        uuid_str (str): session uuid string
    """
    envvars.set_pyrevit_env_var(envvars.SESSIONUUID_ENVVAR, uuid_str)


def get_session_uuid():
    """Read session uuid from environment variable.

    Returns:
        (str): session uuid string
    """
    return envvars.get_pyrevit_env_var(envvars.SESSIONUUID_ENVVAR)


def new_session_uuid():
    """Create a new uuid for a pyRevit session.

    Returns:
        (str): session uuid string
    """
    uuid_str = safe_strtype(coreutils.new_uuid())
    set_session_uuid(uuid_str)
    return uuid_str


def get_loaded_pyrevit_assemblies():
    """Return list of loaded pyRevit assemblies from environment variable.

    Returns:
        (list[str]): list of loaded assemblies
    """
    loaded_assms_str = envvars.get_pyrevit_env_var(envvars.LOADEDASSMS_ENVVAR)
    if loaded_assms_str:
        return loaded_assms_str.split(coreutils.DEFAULT_SEPARATOR)
    else:
        return []


def set_loaded_pyrevit_assemblies(loaded_assm_name_list):
    """Set the environment variable with list of loaded assemblies.

    Args:
        loaded_assm_name_list (list[str]): list of assembly names
    """
    envvars.set_pyrevit_env_var(
        envvars.LOADEDASSMS_ENVVAR,
        coreutils.DEFAULT_SEPARATOR.join(loaded_assm_name_list),
    )


def get_loaded_pyrevit_referenced_modules():
    loaded_assms_str = envvars.get_pyrevit_env_var(envvars.REFEDASSMS_ENVVAR)
    if loaded_assms_str:
        return set(loaded_assms_str.split(coreutils.DEFAULT_SEPARATOR))
    else:
        return set()


def set_loaded_pyrevit_referenced_modules(loaded_assm_name_list):
    envvars.set_pyrevit_env_var(
        envvars.REFEDASSMS_ENVVAR,
        coreutils.DEFAULT_SEPARATOR.join(loaded_assm_name_list),
    )


def update_loaded_pyrevit_referenced_modules(loaded_assm_name_list):
    loaded_modules = get_loaded_pyrevit_referenced_modules()
    loaded_modules.update(loaded_assm_name_list)
    set_loaded_pyrevit_referenced_modules(loaded_modules)


def report_env():
    """Report python version, home directory, config file, etc."""
    # run diagnostics
    system_diag()

    # get python version that includes last commit hash
    mlogger.info(
        "pyRevit version: %s - </> with :growing_heart: in %s",
        envvars.get_pyrevit_env_var(envvars.VERSION_ENVVAR),
        about.get_pyrevit_about().madein,
    )

    if user_config.rocket_mode:
        mlogger.info("pyRevit Rocket Mode enabled. :rocket:")

    mlogger.info("Host is %s pid: %s", HOST_APP.pretty_name, HOST_APP.proc_id)
    # ipy 2.7.10 has a new line in its sys.version :rolling-eyes-emoji:
    mlogger.info("Running on: %s", sys.version.replace("\n", " "))
    mlogger.info("User is: %s", HOST_APP.username)
    mlogger.info("Home Directory is: %s", HOME_DIR)
    mlogger.info("Session uuid is: %s", get_session_uuid())
    mlogger.info("Runtime assembly is: %s", runtime.RUNTIME_ASSM_NAME)
    mlogger.info(
        "Config file is (%s): %s", user_config.config_type, user_config.config_file
    )
