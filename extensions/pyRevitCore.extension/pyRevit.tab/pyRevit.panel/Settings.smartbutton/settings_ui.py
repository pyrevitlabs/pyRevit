"""Shows the preferences window for pyRevit"""

# pylint: disable=E0401,W0703,W0613,C0111,C0103
import os
import os.path as op
import re

from pyrevit import HOST_APP, EXEC_PARAMS, HOME_DIR
from pyrevit.compat import NETCORE
from pyrevit.framework import System, Windows, Controls, Documents
from pyrevit.runtime.types import EventType, EventUtils
from pyrevit.loader import hooks
from pyrevit import coreutils
from pyrevit import routes
from pyrevit import telemetry
from pyrevit import script
from pyrevit import forms
from pyrevit import output
from pyrevit.labs import TargetApps, PyRevit
from pyrevit.coreutils import envvars
from pyrevit.coreutils import apidocs
from pyrevit.coreutils import applocales
from pyrevit.userconfig import user_config
from pyrevit.revit import tabs

import pyrevitcore_globals
from settings_search import SettingsSearch


logger = script.get_logger()
available_revit_versions = [
    "2027",
    "2026",
    "2025",
    "2024",
    "2023",
    "2022",
    "2021",
]


class EnvVariable(object):
    """List item for an environment variable.

    Attributes:
        Id (str): Env Variable name
        Value (str): Env Variable value
    """

    def __init__(self, var_id, value):
        self.Id = var_id
        self._value = value

    @property
    def Value(self):
        # if its the hook, get a list of hooks and display in human-readable
        if self.Id == envvars.HOOKS_ENVVAR:
            return coreutils.join_strings([x.UniqueId for x in hooks.get_event_hooks()])
        else:
            return self._value

    def __repr__(self):
        return "<EnvVariable Name: {} Value: {}>".format(self.Id, self._value)


class PyRevitEngineConfig(object):
    def __init__(self, engine):
        self.engine = engine

    @property
    def name(self):
        return "{} ({}): {}".format(
            self.engine.KernelName, self.engine.Version, self.engine.Description
        )


class RevitVersionCB:
    """Represents a Revit version Checkbox for binding with XAML."""

    def __init__(self, version, is_checked=False, is_enabled=False):
        self.Content = "Revit {}".format(version)  # Display name in the UI
        self.Version = version  # YEAR version (e.g., '2024')
        self.IsChecked = is_checked  # Whether the checkbox is checked
        self.IsEnabled = is_enabled  # Whether the checkbox is enabled


def engine_lock_message_key(attachment_type):
    """Return the message key explaining why saving can not change the engine.

    Returns None for an attachment that saving rewrites. The keys must cover the
    attachment types that update_addinfiles leaves untouched.
    """
    return {
        PyRevit.PyRevitAttachmentType.PerLaunch: "CoreSettings.ActiveEngine.PerLaunch",
        PyRevit.PyRevitAttachmentType.AllUsers: "CoreSettings.ActiveEngine.AllUsers",
    }.get(attachment_type)


def addinfile_checkbox_state(is_all_users, clone_path, running_clone_path):
    """Return the (is_checked, is_enabled) state for an attached Revit year.

    Only years attached to the running clone are editable. Years attached to
    another clone or for all users stay disabled so that saving never rewrites
    or detaches them.
    """
    if is_all_users:
        return True, False
    same_clone = bool(clone_path) and op.normcase(
        op.normpath(clone_path)
    ) == op.normcase(op.normpath(running_clone_path))
    return same_clone, same_clone


def plan_addinfile_calls(running_year, checkboxes):
    """Return the ("attach" | "detach", year) calls that saving must make.

    The running year is attached once, first, whatever its checkbox. Disabled checkboxes are never
    planned: they hold years that belong to another clone or to all users.
    """
    calls = [("attach", int(running_year))]
    for checkbox in checkboxes:
        if not checkbox.IsEnabled:
            continue
        year = int(checkbox.Version)
        if not checkbox.IsChecked:
            calls.append(("detach", year))
        elif year != int(running_year):
            calls.append(("attach", year))
    return calls


_AGENT_POLICY_RANK = {"readonly": 0, "ask": 1, "auto": 2}


def _get_agent_pipe_name():
    """Return the agent host's pipe name when it runs in this Revit, else None."""
    try:
        from PyRevitLabs.PyRevit.Runtime.Agent import AgentHost

        return AgentHost.PipeName if AgentHost.IsRunning else None
    except Exception as agent_err:
        logger.debug("Agent host status unavailable | %s", agent_err)
        return None


def _run_pyrevit_cli(arguments):
    """Run this clone's pyrevit CLI and return (exit code, combined output).

    Uses the clone's own bin/pyrevit.exe, so the MCP server a client registers
    belongs to the pyRevit that is loaded in this Revit.
    """
    cli_path = op.join(HOME_DIR, "bin", "pyrevit.exe")
    if not op.isfile(cli_path):
        return -1, "pyRevit CLI not found at {}".format(cli_path)

    start_info = System.Diagnostics.ProcessStartInfo(cli_path)
    start_info.Arguments = " ".join(arguments)
    start_info.UseShellExecute = False
    start_info.CreateNoWindow = True
    start_info.RedirectStandardOutput = True
    start_info.RedirectStandardError = True
    process = System.Diagnostics.Process.Start(start_info)
    stdout_task = process.StandardOutput.ReadToEndAsync()
    stderr_task = process.StandardError.ReadToEndAsync()
    process.WaitForExit()
    output_text = stdout_task.Result + stderr_task.Result
    return process.ExitCode, output_text.strip()


class SettingsWindow(forms.WPFWindow):
    """pyRevit Settings window that handles setting the pyRevit configs"""

    resolve_theme = True

    def __init__(self, xaml_file_name):
        """Sets up the settings ui"""
        forms.WPFWindow.__init__(self, xaml_file_name)
        try:
            self._setup_core_options()
        except Exception as setup_params_err:
            logger.error(
                "Error setting up a parameter. Please update "
                "pyRevit again. | {}".format(setup_params_err)
            )

        self.reload_requested = False
        self.textchange_timer = None
        self._setup_engines()
        self._setup_user_extensions_list()
        self._setup_env_vars_list()

        # check boxes for each version of Revit
        self.supported_revit_versions_CB = [
            RevitVersionCB(rvt_ver, is_checked=False, is_enabled=False)
            for rvt_ver in available_revit_versions
        ]
        # Bind the SupportedVersions to the XAML's DataContext
        self.DataContext = self

        self.set_image_source(self.lognone, "lognone.png")
        self.set_image_source(self.logverbose, "logverbose.png")
        self.set_image_source(self.logdebug, "logdebug.png")

        self._setup_uiux()
        self._setup_routes()
        self._setup_agent()
        self._setup_telemetry()
        self._setup_addinfiles()
        self._setup_search()

    def _setup_search(self):
        envvar_texts = [
            self.get_locale_string("EnvironmentVariables.ListView.VariableName"),
            self.get_locale_string("EnvironmentVariables.ListView.VariableValue"),
        ]
        envvar_texts.extend(x.Id for x in self.envvars_lb.ItemsSource)
        self._search = SettingsSearch(
            self.sections_sp,
            {
                self.envvars_ex: envvar_texts,
                self.revitversions_ex: [
                    x.Content for x in self.supported_revit_versions_CB
                ],
            },
        )

    def search_changed(self, sender, args):
        """Show only the settings that match the search box."""
        query = self.search_tb.Text.strip()
        found = True
        if query:
            found = self._search.apply(query)
        else:
            self._search.clear()
        if self.search_tb.Text:
            self.hide_element(self.search_placeholder_tb)
            self.show_element(self.clearsearch_b)
        else:
            self.show_element(self.search_placeholder_tb)
            self.hide_element(self.clearsearch_b)
        if found:
            self.hide_element(self.search_noresults_tb)
        else:
            self.show_element(self.search_noresults_tb)
        self.sections_sv.ScrollToTop()

    def clear_search(self, sender, args):
        """Empty the search box."""
        self.search_tb.Clear()
        self.search_tb.Focus()

    def handle_input_key(self, sender, args):
        """Clear the search on Escape, or close the window when it is empty."""
        if args.Key == Windows.Input.Key.Escape and self.search_tb.Text:
            self.clear_search(sender, args)
            args.Handled = True
            return
        forms.WPFWindow.handle_input_key(self, sender, args)

    def _setup_core_options(self):
        """Sets up the pyRevit core configurations"""
        if user_config.bin_cache:
            self.bincache_rb.IsChecked = True
            self.asciicache_rb.IsChecked = False
        else:
            self.bincache_rb.IsChecked = False
            self.asciicache_rb.IsChecked = True

        self.checkupdates_cb.IsChecked = user_config.check_updates

        self.rocketmode_cb.IsChecked = user_config.rocket_mode

        if user_config.log_level == PyRevit.PyRevitLogLevels.Quiet:
            self.noreporting_rb.IsChecked = True
            self.verbose_rb.IsChecked = False
            self.debug_rb.IsChecked = False
        elif user_config.log_level == PyRevit.PyRevitLogLevels.Verbose:
            self.noreporting_rb.IsChecked = False
            self.verbose_rb.IsChecked = True
            self.debug_rb.IsChecked = False
        elif user_config.log_level == PyRevit.PyRevitLogLevels.Debug:
            self.noreporting_rb.IsChecked = False
            self.verbose_rb.IsChecked = False
            self.debug_rb.IsChecked = True

        self.filelogging_cb.IsChecked = user_config.file_logging

        self.startup_log_timeout.Text = str(user_config.startuplog_timeout)
        self.requiredhostbuild_tb.Text = str(user_config.required_host_build)
        self.minhostdrivefreespace_tb.Text = str(user_config.min_host_drivefreespace)

        self.loadbetatools_cb.IsChecked = user_config.load_beta

        self.read_script_metadata_cb.IsChecked = user_config.read_script_metadata

        self.minimize_consoles_cb.IsChecked = user_config.output_close_others

        mode = user_config.output_close_mode_enum
        if mode == PyRevit.OutputCloseMode.CurrentCommand:
            self.closewindows_current_rb.IsChecked = True
            self.closewindows_close_all_rb.IsChecked = False
        else:
            self.closewindows_current_rb.IsChecked = False
            self.closewindows_close_all_rb.IsChecked = True

    def _setup_engines(self):
        """Sets up the list of available engines."""
        attachment = user_config.get_current_attachment()
        if not attachment or not attachment.Clone:
            logger.debug("Error determining current attached clone.")
            self.disable_element(self.availableEngines)
            return

        self._setup_runtime_engines(attachment)
        self._setup_cpython_engines(attachment)

    def _setup_runtime_engines(self, attachment):
        """Sets up the list of available runtime engines."""
        engine_cfgs = [
            PyRevitEngineConfig(x)
            for x in attachment.Clone.GetEngines(NETCORE)
            if x.Runtime
        ]
        engine_cfgs = sorted(engine_cfgs, key=lambda x: x.engine.Version, reverse=True)

        # add engines to ui
        self.availableEngines.ItemsSource = engine_cfgs

        # now select the current runtime engine
        self.availableEngines.SelectedItem = next(
            (
                cfg
                for cfg in engine_cfgs
                if cfg.engine.Version == int(EXEC_PARAMS.engine_ver)
            ),
            None,
        )

        # if addin-file is not writable, lock changing of the engine
        if attachment.IsReadOnly():
            self.availableEngines.IsEnabled = False

        lock_message_key = engine_lock_message_key(attachment.AttachmentType)
        if lock_message_key:
            self.availableEngines.IsEnabled = False
            self.engine_lock_tb.Text = self.get_locale_string(lock_message_key)
            self.show_element(self.engine_lock_tb)

    def _setup_cpython_engines(self, attachment):
        """Sets up the list of available cpython engines."""
        cengine_cfgs = [
            PyRevitEngineConfig(x) for x in attachment.Clone.GetCPythonEngines()
        ]
        cengine_cfgs = sorted(
            cengine_cfgs, key=lambda x: x.engine.Version, reverse=True
        )
        self.cpythonEngines.ItemsSource = cengine_cfgs

        # now select the current cpython engine
        self.active_cpyengine = user_config.get_active_cpython_engine()
        if not self.active_cpyengine:
            logger.debug("Failed getting active cpython engine.")
            self.cpythonEngines.IsEnabled = False
            return
        self.cpythonEngines.SelectedItem = next(
            cfg
            for cfg in cengine_cfgs
            if cfg.engine.Version == self.active_cpyengine.Version
        )

    def _setup_user_extensions_list(self):
        """Reads the user extension folders and updates the list"""
        self.extfolders_lb.ItemsSource = user_config.get_thirdparty_ext_root_dirs(
            include_default=False
        )

    def _setup_env_vars_list(self):
        """Reads the pyRevit environment variables and updates the list"""
        env_vars_list = [
            EnvVariable(k, v)
            for k, v in sorted(
                envvars.get_pyrevit_env_vars().items(), key=lambda kv: str(kv[0])
            )
        ]

        self.envvars_lb.ItemsSource = env_vars_list

    def _setup_uiux(self):
        applocale = applocales.get_current_applocale()
        sorted_applocales = sorted(
            applocales.APP_LOCALES, key=lambda x: str(x.lang_type)
        )
        self.applocales_cb.ItemsSource = [str(x) for x in sorted_applocales]
        self.applocales_cb.SelectedItem = str(applocale)

        # colorize docs
        self.colordocs_cb.IsChecked = user_config.colorize_docs

        # tab style color themes
        theme = tabs.get_tabcoloring_theme(user_config)
        self.tab_theme = theme
        self.filtercolor_counter = 1

        self.doc_ordercolor_lb.ItemsSource = theme.TabOrderRules
        self.doc_filtercolor_lb.ItemsSource = theme.TabFilterRules

        # tab styles (must set after the color themes)
        self.project_tabstyle_cb.ItemsSource = theme.AvailableStyles
        self.project_tabstyle_cb.SelectedItem = theme.TabStyle

        self.family_tabstyle_cb.ItemsSource = theme.AvailableStyles
        self.family_tabstyle_cb.SelectedItem = theme.FamilyTabStyle

        self.sortdocs_cb.IsChecked = theme.SortDocTabs

        # output settings
        self.cur_stylesheet_tb.Text = output.get_stylesheet()
        self.outputonrevitmonitor_cb.IsChecked = (
            user_config.core.OutputOpenOnRevitMonitor
        )
        self.outputkeepontop_cb.IsChecked = user_config.core.OutputKeepOnTop
        # pyrevit gui settings
        self.loadtooltipex_cb.IsChecked = user_config.tooltip_debug_info
        self.showtabicons_cb.IsChecked = user_config.core.ShowTabIcons

    def _get_event_telemetry_checkboxes(self):
        return list(
            [
                x
                for x in self.event_telemetry_sp.Children
                if isinstance(x, Controls.CheckBox)
            ]
        )

    def _setup_event_telemetry_checkboxes(self):
        supportedEvents = EventUtils.GetSupportedEventTypes()
        for event_type in coreutils.get_enum_values(EventType):
            # verify event type is supported in telemetry system
            # grab the two parts of the event type name
            api_name, api_event = str(event_type).split("_")

            # figure out the namespace
            api_namespace = "Autodesk.Revit.ApplicationServices."
            if api_name in ["UIApplication", "AddInCommandBinding"]:
                api_namespace = "Autodesk.Revit.UI."

            # figure out the ui title
            api_title = api_event
            api_obj = api_name + "." + api_event

            cbox = Controls.CheckBox()
            cbox.Margin = Windows.Thickness(0, 10, 0, 0)
            cbox.FontFamily = Windows.Media.FontFamily("Consolas")
            cbox.IsChecked = False
            tblock = Controls.TextBlock()
            tblock.Margin = Windows.Thickness(0, 2, 0, 0)
            # if event does not have interesting telemetry data, hide from user
            if event_type in [
                EventType.AddInCommandBinding_BeforeExecuted,
                EventType.AddInCommandBinding_CanExecute,
                EventType.AddInCommandBinding_Executed,
                EventType.Application_JournalUpdated,
            ]:
                cbox.IsEnabled = False
                cbox.Visibility = Windows.Visibility.Collapsed

            # if the event type is not supported in running revit, inform user
            elif event_type not in supportedEvents:
                cbox.IsEnabled = False
                tblock.Inlines.Add(
                    Documents.Run(
                        "{}\n".format(" ".join(coreutils.split_words(str(api_title))))
                    )
                )
                tblock.Inlines.Add(
                    Documents.Run(self.get_locale_string("Events.NotSupport"))
                )

            # if event is JournalCommandExecuted, create better user interface
            elif event_type == EventType.Application_JournalCommandExecuted:
                tblock.Inlines.Add(
                    Documents.Run(self.get_locale_string("Events.CommandExecuted"))
                )
                tblock.Inlines.Add(
                    Documents.Run(
                        self.get_locale_string("Events.CommandExecuted.EventType")
                    )
                )
                tblock.Inlines.Add(
                    Documents.Run(
                        self.get_locale_string("Events.CommandExecuted.TracksExecution")
                    )
                )
                tblock.Inlines.Add(
                    Documents.Run(
                        self.get_locale_string("Events.CommandExecuted.BuiltinCommands")
                    )
                )
                tblock.Inlines.Add(
                    Documents.Run(
                        self.get_locale_string(
                            "Events.CommandExecuted.ThirdPartyCommands"
                        )
                    )
                )
                tblock.Inlines.Add(
                    Documents.Run(
                        self.get_locale_string("Events.CommandExecuted.pyRevitCommands")
                    )
                )

            # otherwise prepare the option for the event type
            elif event_type in supportedEvents:
                tblock.Inlines.Add(
                    Documents.Run(
                        "{}\n".format(" ".join(coreutils.split_words(str(api_title))))
                    )
                )
                tblock.Inlines.Add(
                    Documents.Run(self.get_locale_string("Events.TypeEvent"))
                )
                hyperlink = Documents.Hyperlink(Documents.Run(api_obj + "\n"))
                hyperlink.NavigateUri = System.Uri(
                    apidocs.make_event_uri(api_namespace + api_obj)
                )
                hyperlink.Click += self.handle_url_click
                tblock.Inlines.Add(hyperlink)
                tblock.Inlines.Add(
                    Documents.Run(
                        self.get_locale_string("Events.pyRevitHook").format(
                            EventUtils.GetEventName(event_type)
                        )
                    )
                )
            cbox.Content = tblock
            self.event_telemetry_sp.Children.Add(cbox)

    def _setup_routes(self):
        self.routes_cb.IsChecked = user_config.routes_server
        self.coreapi_cb.IsChecked = user_config.load_core_api
        active_server = routes.get_active_server()
        if active_server:
            self.update_status_lights(
                {"status": "pass", "message": str(active_server)},
                self.routesserver_statusbox,
                self.routesserver_statusmsg,
            )
            # setup example
            self.show_element(self.routes_exampleblock)
            self.routes_example.Text = "GET http://{}:{}/routes/status".format(
                coreutils.get_my_ip(), user_config.routes_port
            )

    def _setup_agent(self):
        self._agent_enabled_at_open = PyRevit.PyRevitConfigs.GetAgentEnabled()
        self.agent_cb.IsChecked = self._agent_enabled_at_open
        self._agent_session_start_at_open = (
            PyRevit.PyRevitConfigs.GetAgentSessionStart()
        )
        self.agent_session_auto_rb.IsChecked = (
            self._agent_session_start_at_open == "auto"
        )
        self.agent_session_user_rb.IsChecked = (
            self._agent_session_start_at_open != "auto"
        )
        self._agent_recording_start_at_open = (
            PyRevit.PyRevitConfigs.GetAgentRecordingStart()
        )
        self.agent_recording_auto_rb.IsChecked = (
            self._agent_recording_start_at_open == "auto"
        )
        self.agent_recording_user_rb.IsChecked = (
            self._agent_recording_start_at_open != "auto"
        )
        self.agent_tab_highlight_cb.IsChecked = (
            PyRevit.PyRevitConfigs.GetAgentTabHighlight()
        )
        policy = PyRevit.PyRevitConfigs.GetAgentPolicy()
        self.agent_policy_readonly_rb.IsChecked = policy == "readonly"
        self.agent_policy_auto_rb.IsChecked = policy == "auto"
        self.agent_policy_ask_rb.IsChecked = policy not in ("readonly", "auto")
        cpython = PyRevit.PyRevitConfigs.GetAgentEngine() == "cpython"
        self.agent_engine_cpython_rb.IsChecked = cpython
        self.agent_engine_ironpython_rb.IsChecked = not cpython
        self._setup_agent_admin_lock(policy)

        pipe_name = _get_agent_pipe_name()
        if pipe_name:
            self.update_status_lights(
                {
                    "status": "pass",
                    "message": self.get_locale_string("Agent.Running").format(
                        pipe_name
                    ),
                },
                self.agent_statusbox,
                self.agent_statusmsg,
            )
        else:
            self.agent_statusbox.Background = self.Resources["pyRevitDarkBrush"]
            self.agent_statusmsg.Text = self.get_locale_string("Agent.NotRunning")

    def _setup_agent_admin_lock(self, policy):
        """Disable the agent controls an administrator has pinned.

        A pinned policy is a ceiling, so only the choices above it are
        disabled and the user can still pick a stricter one. What is pinned
        is read again when saving, because an administrator can lock a
        setting while this window is open.
        """
        configs = PyRevit.PyRevitConfigs
        consts = PyRevit.PyRevitConsts
        enabled_managed = configs.IsAgentKeyManaged(consts.ConfigsAgentEnabledKey)
        engine_managed = configs.IsAgentKeyManaged(consts.ConfigsAgentEngineKey)
        session_managed = configs.IsAgentKeyManaged(consts.ConfigsAgentSessionStartKey)
        recording_managed = configs.IsAgentKeyManaged(
            consts.ConfigsAgentRecordingStartKey
        )
        ceiling = configs.GetAgentPolicyCeiling()
        self._agent_policy_at_open = policy

        self.agent_cb.IsEnabled = not enabled_managed
        self.agent_connect_gb.IsEnabled = not (
            enabled_managed and not configs.GetAgentEnabled()
        )
        self.agent_engine_ironpython_rb.IsEnabled = not engine_managed
        self.agent_engine_cpython_rb.IsEnabled = not engine_managed
        self.agent_session_user_rb.IsEnabled = not session_managed
        self.agent_session_auto_rb.IsEnabled = not session_managed
        self.agent_recording_user_rb.IsEnabled = not recording_managed
        self.agent_recording_auto_rb.IsEnabled = not recording_managed
        if ceiling in ("readonly", "ask"):
            self.agent_policy_auto_rb.IsEnabled = False
        if ceiling == "readonly":
            self.agent_policy_ask_rb.IsEnabled = False

        if (
            enabled_managed
            or engine_managed
            or session_managed
            or recording_managed
            or ceiling is not None
        ):
            self.show_element(self.agent_managed_note)

    def agent_install_client(self, sender, args):
        """Register the pyRevit MCP server with the MCP client named by the button tag."""
        client = sender.Tag
        exit_code, output_text = _run_pyrevit_cli(["mcp", "install", client])
        if exit_code == 0:
            forms.alert(
                self.get_locale_string("Agent.InstallDone").format(sender.Content),
                sub_msg=output_text,
                warn_icon=False,
            )
            if not PyRevit.PyRevitConfigs.IsAgentKeyManaged(
                PyRevit.PyRevitConsts.ConfigsAgentEnabledKey
            ):
                self.agent_cb.IsChecked = True
        else:
            forms.alert(
                self.get_locale_string("Agent.InstallFailed").format(sender.Content),
                sub_msg=output_text,
            )

    def _setup_telemetry(self):
        """Reads the pyRevit telemetry config and updates the ui"""
        self._setup_event_telemetry_checkboxes()

        self.telemetry_timestamp_cb.IsChecked = telemetry.get_telemetry_utc_timestamp()
        self.telemetry_cb.IsChecked = telemetry.get_telemetry_state()
        self.cur_telemetryfile_tb.Text = telemetry.get_telemetry_file_path()
        self.cur_telemetryfile_tb.IsReadOnly = True
        self.telemetryfile_tb.Text = telemetry.get_telemetry_file_dir()
        self.telemetry_hooks_cb.IsChecked = telemetry.get_telemetry_include_hooks()

        self.telemetryserver_tb.Text = telemetry.get_telemetry_server_url()

        self.apptelemetry_cb.IsChecked = telemetry.get_apptelemetry_state()
        self.apptelemetryserver_tb.Text = telemetry.get_apptelemetry_server_url()
        event_flags = telemetry.get_apptelemetry_event_flags()
        for event_checkbox, event_type in zip(
            self._get_event_telemetry_checkboxes(),
            telemetry.get_apptelemetry_event_types(),
        ):
            event_checkbox.IsChecked = telemetry.get_apptelemetry_event_state(
                event_flags, event_type
            )

    def _setup_addinfiles(self):
        """Gets the installed Revit versions and sets up the ui"""
        installed_revits = {
            str(x.ProductYear): x
            for x in TargetApps.Revit.RevitProduct.ListInstalledProducts()
        }
        attachments = {
            str(x.Product.ProductYear): x
            for x in PyRevit.PyRevitAttachments.GetAttachments()
        }

        running = user_config.get_current_attachment()
        running_clone = running.Clone if running else None
        running_clone_path = running_clone.ClonePath if running_clone else ""

        for checkbox in self.supported_revit_versions_CB:
            # checkbox.IsEnabled and checkbox.IsChecked are False by default
            if checkbox.Version not in installed_revits:
                checkbox.Content += self.get_locale_string(
                    "RevitAttachment.NotInstalled"
                )
                continue
            product = installed_revits[checkbox.Version]
            checkbox.Content += " | {} | {}({}) ".format(
                product.Name, product.BuildNumber, product.BuildTarget
            )
            checkbox.IsEnabled = True
            if checkbox.Version not in attachments:
                checkbox.Content += self.get_locale_string(
                    "RevitAttachment.NotAttached"
                )
                continue
            attached = attachments[checkbox.Version]
            attached_clone = attached.Clone
            is_all_users = (
                attached.AttachmentType == PyRevit.PyRevitAttachmentType.AllUsers
            )
            checkbox.IsChecked, checkbox.IsEnabled = addinfile_checkbox_state(
                is_all_users,
                attached_clone.ClonePath if attached_clone else None,
                running_clone_path,
            )
            if checkbox.Version == HOST_APP.version:
                checkbox.Content += self.get_locale_string("RevitAttachment.Current")
            if is_all_users:
                checkbox.Content += self.get_locale_string("RevitAttachment.AllUsers")
            elif not checkbox.IsEnabled:
                checkbox.Content += " <{}>".format(
                    attached_clone.Name if attached_clone else "?"
                )

    def is_same_version_as_running(self, version):
        return str(version) == EXEC_PARAMS.engine_ver

    def update_addinfiles(self):
        """Attach the running version and apply the enabled checkboxes of the others."""
        # read fresh: this attachment is rewritten below, so a value cached
        # before an out-of-process change must not be written back
        attachment = user_config.get_current_attachment(cached=False)
        if attachment:
            # if attachment is for all users dont attempt at making changes
            # user probably does not have write access and this fails
            if attachment.AttachmentType == PyRevit.PyRevitAttachmentType.AllUsers:
                return

            if attachment.AttachmentType == PyRevit.PyRevitAttachmentType.PerLaunch:
                return

            # notify use to restart if engine has changed
            if self.availableEngines.SelectedItem:
                new_engine = self.availableEngines.SelectedItem.engine.Version
                if not self.is_same_version_as_running(new_engine):
                    forms.alert(self.get_locale_string("Engines.WasChanged"))
                # configure the engine on this version
                for action, year in plan_addinfile_calls(
                    HOST_APP.version, self.supported_revit_versions_CB
                ):
                    if action == "attach":
                        PyRevit.PyRevitAttachments.Attach(
                            year, attachment.Clone, new_engine, False
                        )
                    else:
                        PyRevit.PyRevitAttachments.Detach(year)
        else:
            logger.error("Error determining current attached clone.")

    def resetreportinglevel(self, sender, args):
        """Callback method for resetting logging levels to defaults"""
        self.verbose_rb.IsChecked = True
        self.noreporting_rb.IsChecked = False
        self.debug_rb.IsChecked = False
        self.filelogging_cb.IsChecked = False

    def reset_requiredhostbuild(self, sender, args):
        """Callback method for resetting requried host version to current"""
        self.requiredhostbuild_tb.Text = HOST_APP.build

    def resetcache(self, sender, args):
        """Callback method for resetting cache config to defaults"""
        self.bincache_rb.IsChecked = True

    def copy_envvar_value(self, sender, args):
        """Callback method for copying selected env var value to clipboard"""
        script.clipboard_copy(self.envvars_lb.SelectedItem.Value)

    def copy_envvar_id(self, sender, args):
        """Callback method for copying selected env var name to clipboard"""
        script.clipboard_copy(self.envvars_lb.SelectedItem.Id)

    def addfolder(self, sender, args):
        """Callback method for adding extension folder to configs and list"""
        new_path = forms.pick_folder(owner=self)
        if new_path:
            new_path = os.path.normpath(new_path)

        if self.extfolders_lb.ItemsSource:
            uniq_items = set(self.extfolders_lb.ItemsSource)
            uniq_items.add(new_path)
            self.extfolders_lb.ItemsSource = list(uniq_items)
        else:
            self.extfolders_lb.ItemsSource = [new_path]

    def removefolder(self, sender, args):
        """Callback method for removing extension folder from configs"""
        selected_path = self.extfolders_lb.SelectedItem
        if selected_path and self.extfolders_lb.ItemsSource:
            uniq_items = set(self.extfolders_lb.ItemsSource)
            uniq_items.remove(selected_path)
            self.extfolders_lb.ItemsSource = list(uniq_items)

    def removeallfolders(self, sender, args):
        """Callback method for removing all extension folders"""
        self.extfolders_lb.ItemsSource = []

    def openextfolder(self, sender, args):
        selected_path = self.extfolders_lb.SelectedItem
        if selected_path:
            script.show_file_in_explorer(selected_path)

    def pick_telemetry_folder(self, sender, args):
        """Callback method for picking destination folder for telemetry files"""
        new_path = forms.pick_folder(owner=self)
        if new_path:
            self.telemetryfile_tb.Text = os.path.normpath(new_path)

    def reset_telemetry_folder(self, sender, args):
        """Callback method for resetting telemetry file folder to defaults"""
        self.telemetryfile_tb.Text = telemetry.get_default_telemetry_filepath()

    def open_telemetry_folder(self, sender, args):
        """Callback method for opening destination folder for telemetry files"""
        cur_log_folder = op.dirname(self.cur_telemetryfile_tb.Text)
        if cur_log_folder:
            coreutils.open_folder_in_explorer(cur_log_folder)

    def validate_telemetry_url(self, urlbox):
        url = urlbox.Text
        if url and not url.endswith("/"):
            urlbox.Text = url + "/"

    def update_status_lights(self, status, serverbox, servermsg):
        """Update given status light by given status"""
        if status and status["status"] == "pass":
            serverbox.Background = self.Resources["pyRevitAccentBrush"]
            custom_msg = status.get("message", None)
            servermsg.Text = ""
            if custom_msg:
                servermsg.Text = custom_msg
            else:
                for check, check_status in status["checks"].items():
                    servermsg.Text += "\u2713 {} ({})".format(
                        check, check_status["version"]
                    )
            return
        serverbox.Background = self.Resources["pyRevitDarkBrush"]
        servermsg.Text = self.get_locale_string("Telemetry.Status")

    def telemetryserver_changed(self, sender, args):
        """Reset telemetry server status light"""
        self.validate_telemetry_url(self.telemetryserver_tb)
        self.update_status_lights(
            None, self.telemetryserver_statusbox, self.telemetryserver_statusmsg
        )

    def apptelemetryserver_changed(self, sender, args):
        """Reset app telemetry server status light"""
        self.validate_telemetry_url(self.apptelemetryserver_tb)
        self.update_status_lights(
            None, self.apptelemetryserver_statusbox, self.apptelemetryserver_statusmsg
        )

    def update_telemetry_status(self, status):
        """Update telemetry server status light"""
        self.update_status_lights(
            status, self.telemetryserver_statusbox, self.telemetryserver_statusmsg
        )

    def update_apptelemetry_status(self, status):
        """Update app telemetry server status light"""
        self.update_status_lights(
            status, self.apptelemetryserver_statusbox, self.apptelemetryserver_statusmsg
        )

    def update_all_telemetry_status_lights(self):
        """Check the status of all telemetry servers and update status lights"""
        # test telemetry server status
        server_stat = telemetry.get_status_from_url(
            telemetry.get_telemetry_server_url()
        )
        self.dispatch(self.update_telemetry_status, server_stat)
        # test telemetry app-server status
        appserver_status = telemetry.get_status_from_url(
            telemetry.get_apptelemetry_server_url()
        )
        self.dispatch(self.update_apptelemetry_status, appserver_status)

    def update_telemetry_status_lights(self, sender, args):
        """Check the status of all telemetry servers"""
        self.dispatch(self.update_all_telemetry_status_lights)

    def update_telemetryserver_status_lights(self, sender, args):
        """Check the status of telemetry server"""
        status = telemetry.get_status_from_url(self.telemetryserver_tb.Text)
        self.update_telemetry_status(status)

    def update_apptelemetryserver_status_lights(self, sender, args):
        """Check the status of app telemetry server"""
        status = telemetry.get_status_from_url(self.apptelemetryserver_tb.Text)
        self.update_apptelemetry_status(status)

    def toggle_event_cbs(self, sender, args):
        for event_db in self._get_event_telemetry_checkboxes():
            event_db.IsChecked = not event_db.IsChecked

    def pick_stylesheet(self, sender, args):
        """Callback method for picking custom style sheet file"""
        new_stylesheet = forms.pick_file(file_ext="css")
        if new_stylesheet:
            self.cur_stylesheet_tb.Text = os.path.normpath(new_stylesheet)

    def reset_stylesheet(self, sender, args):
        """Callback method for resetting custom style sheet file"""
        self.cur_stylesheet_tb.Text = output.get_default_stylesheet()

    # tab styles
    def tabstyling_changed(self, sender, args):
        # update theme settings
        self.tab_theme.SortDocTabs = self.sortdocs_cb.IsChecked
        if self.project_tabstyle_cb.SelectedItem:
            tabs.update_tabstyle(self.tab_theme, self.project_tabstyle_cb.SelectedItem)
        if self.family_tabstyle_cb.SelectedItem:
            tabs.update_family_tabstyle(
                self.tab_theme, self.family_tabstyle_cb.SelectedItem
            )
        # refresh previews
        self.update_tab_previews()

    def prompt_for_color(self, default=None):
        color = forms.ask_for_color(default=default or "#FF000000")
        if color and color.lower() != "#ffffffff":
            return color

    # project order and filter colors
    def add_ordercolor(self, sender, args):
        color = self.prompt_for_color()
        if color:
            tabs.add_tab_orderrule(self.tab_theme, color)
            self.doc_ordercolor_lb.ItemsSource = list(self.tab_theme.TabOrderRules)
            self.update_tab_previews()

    def remove_ordercolor(self, sender, args):
        selected_ordercolor_idx = self.doc_ordercolor_lb.SelectedIndex
        if selected_ordercolor_idx >= 0:
            tabs.remove_tab_orderrule(self.tab_theme, selected_ordercolor_idx)
            self.doc_ordercolor_lb.ItemsSource = list(self.tab_theme.TabOrderRules)
            new_count = len(self.tab_theme.TabOrderRules)
            new_index = (
                selected_ordercolor_idx
                if selected_ordercolor_idx < new_count
                else (new_count - 1)
            )
            self.doc_ordercolor_lb.SelectedIndex = new_index
            self.update_tab_previews()

    def reset_ordercolors(self, sender, args):
        tabs.reset_tab_ordercolors(user_config, self.tab_theme)
        new_rules = list(self.tab_theme.TabOrderRules)
        if new_rules:
            self.doc_ordercolor_lb.ItemsSource = new_rules
            self.update_tab_previews()

    def selected_ordercolor_changed(self, sender, args):
        pass

    def doc_ordercolor_changecolor(self, sender, args):
        selected_ordercolor_idx = self.doc_ordercolor_lb.SelectedIndex
        if selected_ordercolor_idx >= 0:
            rule_color = tabs.get_tab_orderrule(self.tab_theme, selected_ordercolor_idx)
            new_color = self.prompt_for_color(rule_color)
            if new_color:
                tabs.update_tab_orderrule(
                    self.tab_theme, selected_ordercolor_idx, new_color
                )
            self.doc_ordercolor_lb.ItemsSource = list(self.tab_theme.TabOrderRules)
            self.update_tab_previews()

    def add_filtercolor(self, sender, args):
        color = self.prompt_for_color()
        if color:
            tabs.add_tab_filterrule(
                self.tab_theme, color, "Project %s" % self.filtercolor_counter
            )
            self.doc_filtercolor_lb.ItemsSource = list(self.tab_theme.TabFilterRules)
            self.filtercolor_counter += 1
            self.update_tab_previews()

    def remove_filtercolor(self, sender, args):
        selected_filtercolor_idx = self.doc_filtercolor_lb.SelectedIndex
        if selected_filtercolor_idx >= 0:
            tabs.remove_tab_filterrule(self.tab_theme, selected_filtercolor_idx)
            self.doc_filtercolor_lb.ItemsSource = list(self.tab_theme.TabFilterRules)
            new_count = len(self.tab_theme.TabFilterRules)
            new_index = (
                selected_filtercolor_idx
                if selected_filtercolor_idx < new_count
                else (new_count - 1)
            )
            self.doc_filtercolor_lb.SelectedIndex = new_index
            # updateing filter text will trigger a preview
            self.filtercolor_filter_tb.Text = ""

    def selected_filtercolor_changed(self, sender, args):
        selected_filtercolor_idx = self.doc_filtercolor_lb.SelectedIndex
        if selected_filtercolor_idx >= 0:
            _, rule_title_filter = tabs.get_tab_filterrule(
                self.tab_theme, selected_filtercolor_idx
            )
            self.filtercolor_filter_tb.Text = rule_title_filter

    def filtercolor_filter_changed(self, sender, args):
        self.hide_element(self.filtercolor_filter_warn)
        selected_filtercolor_idx = self.doc_filtercolor_lb.SelectedIndex
        if selected_filtercolor_idx >= 0:
            try:
                re.compile(self.filtercolor_filter_tb.Text)
                tabs.update_tab_filterrule(
                    self.tab_theme,
                    selected_filtercolor_idx,
                    title_filter=self.filtercolor_filter_tb.Text,
                )
                self.update_tab_previews()
            except Exception:
                self.show_element(self.filtercolor_filter_warn)

    def doc_filtercolor_changecolor(self, sender, args):
        selected_filtercolor_idx = self.doc_filtercolor_lb.SelectedIndex
        if selected_filtercolor_idx >= 0:
            rule_color, _ = tabs.get_tab_filterrule(
                self.tab_theme, selected_filtercolor_idx
            )
            color = self.prompt_for_color(rule_color)
            if color:
                tabs.update_tab_filterrule(
                    self.tab_theme, selected_filtercolor_idx, color=color
                )
            self.doc_filtercolor_lb.ItemsSource = list(self.tab_theme.TabFilterRules)
            self.update_tab_previews()

    # tab previews
    def update_tab_previews(self):
        coloring_rules = list(self.doc_ordercolor_lb.ItemsSource)
        coloring_rules_count = len(coloring_rules)
        # project preview controls
        prj_tab_ctrls = [self.tabProjA, self.tabProjB]
        # project preview controls
        family_tab_ctrls = [self.tabFamilyA, self.tabFamilyB]

        # current project tab style
        prj_tabstyle = self.project_tabstyle_cb.SelectedItem
        if prj_tabstyle:
            # reset all
            for tab_ctrl in prj_tab_ctrls:
                tab_ctrl.Style = self.Resources["revitTab"]

            # apply by order - project
            for idx, tab_ctrl in enumerate(prj_tab_ctrls):
                if idx < coloring_rules_count:
                    coloring_rule = coloring_rules[idx]
                    style = prj_tabstyle.CreateStyle(tab_ctrl, coloring_rule)
                    tab_ctrl.Style = style

        # current project tab style
        family_tabstyle = self.family_tabstyle_cb.SelectedItem
        if family_tabstyle:
            # reset all
            for tab_ctrl in family_tab_ctrls:
                tab_ctrl.Style = self.Resources["revitTab"]

            # apply by order - project
            for idx, tab_ctrl in enumerate(family_tab_ctrls):
                if idx + len(prj_tab_ctrls) < coloring_rules_count:
                    coloring_rule = coloring_rules[idx + len(prj_tab_ctrls)]
                    style = family_tabstyle.CreateStyle(tab_ctrl, coloring_rule)
                    tab_ctrl.Style = style

    # save configs
    def _save_core_options(self):
        # update the logging system changes first and update.
        user_config.bin_cache = self.bincache_rb.IsChecked

        # set config values to values set in ui items
        user_config.check_updates = self.checkupdates_cb.IsChecked

        user_config.rocket_mode = self.rocketmode_cb.IsChecked

        if self.verbose_rb.IsChecked:
            logger.set_verbose_mode()
        if self.debug_rb.IsChecked:
            logger.set_debug_mode()

        if self.noreporting_rb.IsChecked:
            user_config.log_level = PyRevit.PyRevitLogLevels.Quiet
        elif self.verbose_rb.IsChecked:
            user_config.log_level = PyRevit.PyRevitLogLevels.Verbose
        elif self.debug_rb.IsChecked:
            user_config.log_level = PyRevit.PyRevitLogLevels.Debug

        user_config.file_logging = self.filelogging_cb.IsChecked
        user_config.startuplog_timeout = int(self.startup_log_timeout.Text)
        user_config.required_host_build = self.requiredhostbuild_tb.Text
        try:
            min_freespace = int(self.minhostdrivefreespace_tb.Text)
            user_config.min_host_drivefreespace = min_freespace
        except ValueError:
            logger.error("Minimum free space value must be an integer.")
            user_config.min_host_drivefreespace = 0

        user_config.load_beta = self.loadbetatools_cb.IsChecked

        metadata_setting_changed = (
            self.read_script_metadata_cb.IsChecked != user_config.read_script_metadata
        )
        user_config.read_script_metadata = self.read_script_metadata_cb.IsChecked

        user_config.output_close_others = self.minimize_consoles_cb.IsChecked
        if self.closewindows_current_rb.IsChecked:
            user_config.output_close_mode_enum = PyRevit.OutputCloseMode.CurrentCommand
        else:
            user_config.output_close_mode_enum = PyRevit.OutputCloseMode.CloseAll

        if self.reload_requested:
            return False
        if metadata_setting_changed:
            return forms.alert(
                self.get_locale_string(
                    "CoreSettings.Loader.ReadScriptMetadata.Changed"
                ),
                yes=True,
                no=True,
            )
        return False

    def _save_engines(self):
        # set active cpython engine
        engine_cfg = self.cpythonEngines.SelectedItem
        if engine_cfg:
            user_config.set_active_cpython_engine(engine_cfg.engine)
            if (
                self.active_cpyengine.Version != engine_cfg.engine.Version
                and not self.reload_requested
            ):
                forms.alert(self.get_locale_string("Engines.CPython.WasChanged"))

    def _save_user_extensions_list(self):
        # set extension folders from the list, after cleanup empty items
        if isinstance(self.extfolders_lb.ItemsSource, list):
            user_config.set_thirdparty_ext_root_dirs(
                coreutils.filter_null_items(self.extfolders_lb.ItemsSource)
            )
        else:
            user_config.set_thirdparty_ext_root_dirs([])

    def _save_uiux(self):
        request_reload = False
        current_applocale = applocales.get_current_applocale()
        if self.applocales_cb.SelectedItem:
            for applocale in applocales.APP_LOCALES:
                if str(applocale) == self.applocales_cb.SelectedItem:
                    user_config.user_locale = applocale.locale_code
                    if current_applocale != applocale and not self.reload_requested:
                        request_reload = forms.alert(
                            self.get_locale_string("UI-UX.LangChanged"),
                            yes=True,
                            no=True,
                        )
        # colorize docs
        user_config.colorize_docs = self.colordocs_cb.IsChecked

        # save colorize theme
        tabs.set_tabcoloring_theme(user_config, self.tab_theme)
        tabs.init_doc_colorizer(user_config)

        # output settings
        output.set_stylesheet(self.cur_stylesheet_tb.Text)
        default_stylesheet = output.get_default_stylesheet()
        if self.cur_stylesheet_tb.Text != default_stylesheet:
            user_config.output_stylesheet = self.cur_stylesheet_tb.Text
        elif user_config.output_stylesheet != default_stylesheet:
            user_config.output_stylesheet = None
        user_config.core.OutputOpenOnRevitMonitor = (
            self.outputonrevitmonitor_cb.IsChecked
        )
        user_config.core.OutputKeepOnTop = self.outputkeepontop_cb.IsChecked
        # pyrevit gui settings
        if (
            self.loadtooltipex_cb.IsChecked != user_config.tooltip_debug_info
            and not self.reload_requested
            and not request_reload
        ):
            request_reload = forms.alert(
                self.get_locale_string("UI-UX.NeedReload"), yes=True, no=True
            )
        user_config.tooltip_debug_info = self.loadtooltipex_cb.IsChecked

        if (
            self.showtabicons_cb.IsChecked != user_config.core.ShowTabIcons
            and not self.reload_requested
            and not request_reload
        ):
            request_reload = forms.alert(
                self.get_locale_string("UI-UX.NeedReload"), yes=True, no=True
            )
        user_config.core.ShowTabIcons = self.showtabicons_cb.IsChecked

        return request_reload

    def _save_routes(self):
        request_reload = False

        # decide to turn off or on
        if self.routes_cb.IsChecked:
            if not user_config.routes_server:
                request_reload = forms.alert(
                    self.get_locale_string("Routes.Changed"), yes=True, no=True
                )
        else:
            routes.deactivate_server()

        if (
            user_config.load_core_api != self.coreapi_cb.IsChecked
            and not request_reload
        ):
            request_reload = forms.alert(
                self.get_locale_string("Routes.RestChanged"), yes=True, no=True
            )

        # save configs
        user_config.routes_server = self.routes_cb.IsChecked
        user_config.load_core_api = self.coreapi_cb.IsChecked

        return request_reload

    def _save_agent(self):
        configs = PyRevit.PyRevitConfigs
        consts = PyRevit.PyRevitConsts
        request_reload = False
        enabled_managed = configs.IsAgentKeyManaged(consts.ConfigsAgentEnabledKey)
        session_managed = configs.IsAgentKeyManaged(consts.ConfigsAgentSessionStartKey)
        recording_managed = configs.IsAgentKeyManaged(
            consts.ConfigsAgentRecordingStartKey
        )
        enabled = bool(self.agent_cb.IsChecked)
        session_start = "auto" if self.agent_session_auto_rb.IsChecked else "user"
        recording_start = "auto" if self.agent_recording_auto_rb.IsChecked else "user"
        start_changed = (
            not session_managed and session_start != self._agent_session_start_at_open
        ) or (
            not recording_managed
            and recording_start != self._agent_recording_start_at_open
        )
        enabled_changed = not enabled_managed and enabled != self._agent_enabled_at_open
        if enabled_changed or (enabled and start_changed):
            request_reload = forms.alert(
                self.get_locale_string("Agent.Changed"), yes=True, no=True
            )

        if not enabled_managed:
            configs.SetAgentEnabled(enabled)
        if not session_managed:
            configs.SetAgentSessionStart(session_start)
        if not recording_managed:
            configs.SetAgentRecordingStart(recording_start)
        configs.SetAgentTabHighlight(bool(self.agent_tab_highlight_cb.IsChecked))

        if self.agent_policy_readonly_rb.IsChecked:
            policy = "readonly"
        elif self.agent_policy_auto_rb.IsChecked:
            policy = "auto"
        else:
            policy = "ask"
        ceiling = configs.GetAgentPolicyCeiling()
        if ceiling is None or (
            policy != self._agent_policy_at_open
            and _AGENT_POLICY_RANK[policy] <= _AGENT_POLICY_RANK[ceiling]
        ):
            configs.SetAgentPolicy(policy)

        if not configs.IsAgentKeyManaged(consts.ConfigsAgentEngineKey):
            configs.SetAgentEngine(
                "cpython" if self.agent_engine_cpython_rb.IsChecked else "ironpython"
            )
        return request_reload

    def _save_telemetry(self):
        # set telemetry configs
        # pyrevit telemetry
        telemetry.set_telemetry_utc_timestamp(self.telemetry_timestamp_cb.IsChecked)
        telemetry.set_telemetry_state(self.telemetry_cb.IsChecked)
        telemetry.set_telemetry_file_dir(self.telemetryfile_tb.Text)
        telemetry.set_telemetry_server_url(self.telemetryserver_tb.Text)
        telemetry.set_telemetry_include_hooks(self.telemetry_hooks_cb.IsChecked)
        # host app telemetry
        telemetry.set_apptelemetry_state(self.apptelemetry_cb.IsChecked)
        telemetry.set_apptelemetry_server_url(self.apptelemetryserver_tb.Text)

        event_flags = telemetry.get_apptelemetry_event_flags()
        for event_checkbox, event_type in zip(
            self._get_event_telemetry_checkboxes(),
            telemetry.get_apptelemetry_event_types(),
        ):
            if event_checkbox.IsChecked:
                event_flags = telemetry.set_apptelemetry_event_state(
                    event_flags, event_type
                )
            else:
                event_flags = telemetry.unset_apptelemetry_event_state(
                    event_flags, event_type
                )
        telemetry.set_apptelemetry_event_flags(event_flags)
        telemetry.setup_telemetry()

    def _reload(self):
        from pyrevit.loader.sessionmgr import (
            execute_command,
        )  # pylint: disable=import-outside-toplevel

        execute_command(pyrevitcore_globals.PYREVIT_CORE_RELOAD_COMMAND_NAME)

    def save_settings(self, sender, args):
        """Callback method for saving pyRevit settings"""
        self.reload_requested = self._save_core_options() or self.reload_requested
        self.reload_requested = self._save_engines() or self.reload_requested
        self.reload_requested = (
            self._save_user_extensions_list() or self.reload_requested
        )
        self.reload_requested = self._save_uiux() or self.reload_requested
        self.reload_requested = self._save_routes() or self.reload_requested
        self.reload_requested = self._save_agent() or self.reload_requested
        self.reload_requested = self._save_telemetry() or self.reload_requested

        # save all new values into config file
        user_config.save_changes()

        # update addin files
        self.update_addinfiles()
        self.Close()
        # if reload requested by any of the save methods, then reload
        if self.reload_requested:
            self._reload()

    def save_settings_and_reload(self, sender, args):
        """Callback method for saving pyRevit settings and reloading"""
        self.reload_requested = True
        self.save_settings(sender, args)
