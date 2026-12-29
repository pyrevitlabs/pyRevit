# -*- coding: utf-8 -*-
"""Add or remove pyRevit extensions."""

# pylint: disable=E0401,W0703,W0613,C0103,C0111
import re

from pyrevit import framework, os
from pyrevit import coreutils
from pyrevit import script
from pyrevit import forms
from pyrevit import extensions as exts
from pyrevit.coreutils import git
import pyrevit.extensions.extpackages as extpkgs

from pyrevit.userconfig import user_config, CONSTS

import pyrevitcore_globals

logger = script.get_logger()


def _ensure_path_registered(dest_path):
    """Add dest_path to the Custom Extension Directories list if not already there.

    Avoid explicitly registering the implicit default third-party extensions
    directory in the Custom Extension Directories list.

    Note: This function must not use get_thirdparty_ext_root_dirs() as the sole
    source of truth, since that helper may filter out non-existent paths (e.g.
    network locations that are temporarily offline). We therefore read the raw
    configured list from user_config when available, and only fall back to the
    helper for backward compatibility.
    """
    # Normalize destination for reliable comparison across platforms
    norm_dest = os.path.normcase(os.path.normpath(dest_path))

    # Skip registering the default third-party extensions directory, which is
    # meant to be implicit and not stored as a custom extension root.
    try:
        from pyrevit import THIRDPARTY_EXTENSIONS_DEFAULT_DIR

        default_norm = os.path.normcase(
            os.path.normpath(THIRDPARTY_EXTENSIONS_DEFAULT_DIR)
        )
        if norm_dest == default_norm:
            return
    except Exception:
        # If the default directory cannot be resolved for any reason,
        # fall back to normal registration logic.
        pass

    # Read the raw configured list to avoid silently dropping offline paths.
    # get_thirdparty_ext_root_dirs() filters by op.exists(), which would
    # remove temporarily-offline network shares when writing back.
    try:
        raw_dirs = [
            os.path.expandvars(d)
            for d in user_config.core.get_option(
                CONSTS.ConfigsUserExtensionsKey, default_value=[]
            )
        ]
    except Exception as read_err:
        logger.debug(
            "Error reading raw extension dirs, falling back to helper. | %s", read_err
        )
        raw_dirs = user_config.get_thirdparty_ext_root_dirs(include_default=False)

    normalized_existing = [os.path.normcase(os.path.normpath(d)) for d in raw_dirs]
    if norm_dest not in normalized_existing:
        raw_dirs.append(dest_path)
        # Write directly to preserve offline paths; set_thirdparty_ext_root_dirs
        # would reject any path that doesn't currently exist on disk.
        try:
            user_config.core.set_option(
                CONSTS.ConfigsUserExtensionsKey, [os.path.normpath(x) for x in raw_dirs]
            )
            user_config.save_changes()
        except Exception as write_err:
            logger.error("Error saving extension path. | %s", write_err)


def _get_default_ext_dir():
    """Return the best default extension installation directory."""
    dirs = user_config.get_thirdparty_ext_root_dirs(include_default=True)
    if dirs:
        return dirs[0]
    from pyrevit import THIRDPARTY_EXTENSIONS_DEFAULT_DIR

    return THIRDPARTY_EXTENSIONS_DEFAULT_DIR


def _repo_name_from_git_url(git_url):
    """Derive repo/folder name from a Git URL (e.g. .../owner/repo.git -> repo)."""
    if not git_url:
        return ""
    # Strip .git suffix
    url = git_url.rstrip("/")
    if url.lower().endswith(".git"):
        url = url[:-4]
    # Last path segment: after last / or, for git@host:path, after last /
    if "/" in url:
        url = url.rsplit("/", 1)[-1]
    elif url.startswith("git@"):
        # git@host:owner/repo -> owner/repo -> repo
        if ":" in url:
            url = url.split(":", 1)[1]
        if "/" in url:
            url = url.rsplit("/", 1)[-1]
    return url.strip() or ""


def _without_login(git_url):
    """Leave out the user name and password that a http or https url can carry."""
    web_url = re.match("(https?)://(?:[^/?#]*@)?(.*)", git_url, re.IGNORECASE)
    if not web_url:
        return git_url
    return "{}://{}".format(web_url.group(1).lower(), web_url.group(2))


def _get_update_remote(ext_pkg):
    """Return the remote an installed extension is updated from.

    Args:
        ext_pkg (pyrevit.extensions.extpackages.ExtensionPackage): the extension

    Returns:
        tuple: the name of the remote and its url without a login, or
        ``(None, None)`` when the folder is not a repository or its branch follows
        no remote
    """
    try:
        repo_info = git.get_repo(ext_pkg.installed_dir)
        try:
            remote_name = repo_info.repo.Head.RemoteName
            fetch_url = git.get_fetch_url(repo_info)
        finally:
            repo_info.repo.Dispose()
    except Exception as repo_err:
        logger.debug("Can not read the origin of %s: %s", ext_pkg.name, repo_err)
        return None, None
    return (remote_name, _without_login(fetch_url)) if fetch_url else (None, None)


def _get_git_url(ext_pkg):
    """Return the url to show and to save the token for.

    Important:
        The token is saved for the host of the url in the window, and is sent to
        no other. ``ext_pkg.url`` comes from ``extension.json``, which can still
        name the original repository in a copy that is fetched from another one.

    Args:
        ext_pkg (pyrevit.extensions.extpackages.ExtensionPackage): the extension

    Returns:
        str: the url the updates come from, or the one in ``extension.json`` when
        that can't be read
    """
    _remote_name, update_url = _get_update_remote(ext_pkg)
    return update_url or _without_login(ext_pkg.url or "")


def _origin_note(ext_pkg):
    """Say that saving a url does not change where the updates come from.

    Important:
        The command has placeholders on purpose. A shell could run part of a name or
        url, and the CLI takes the first extension whose name contains the given one.

    Args:
        ext_pkg (pyrevit.extensions.extpackages.ExtensionPackage): the extension

    Returns:
        str: text for the user
    """
    remote_name, update_url = _get_update_remote(ext_pkg)
    if not update_url:
        return (
            "pyRevit could not read which repository the extension gets its updates "
            "from. The saved URL does not change it.\n\n"
        )
    note = (
        'The extension still gets its updates from {}, the remote "{}" of the '
        "repository in {}. To change that, set the url of that remote"
    ).format(update_url, remote_name, ext_pkg.installed_dir)
    if remote_name != "origin":
        return note + ".\n\n"
    return note + " with:\n\npyrevit extensions origin <name> <url>\n\n"


def _read_stored_token(section_name):
    """Recover the saved token for an extension.

    Args:
        section_name (str): extension config section name

    Returns:
        tuple: ``(token, problem)``. ``token`` is "" when none is stored.
        ``problem`` is a user-facing explanation when a token *is* stored but
        cannot be read - a blank field would otherwise be indistinguishable from
        "never saved", leaving the user no reason to re-enter anything.
    """
    from pyrevit.coreutils import credentials

    try:
        stored = credentials.get_credential(section_name)
    except credentials.PyRevitCredentialUnavailable as cred_err:
        return "", str(cred_err)
    except Exception as cred_err:
        logger.debug(
            "Could not read the stored token for [%s]: %s", section_name, cred_err
        )
        return "", ""

    if stored is None:
        return "", ""
    return stored.secret, ""


def _may_store_token(section_name, token, url, current_url):
    """Ask before the saved token is reused for a url on another host.

    The token field is filled in with the saved token, so changing only the url
    would otherwise send that token to a host it was never meant for.

    Args:
        section_name (str): extension config section name
        token (str): token in the token field
        url (str): url of the repository the token would be saved for
        current_url (str): url the extension has now, which is what a token stored
            by pyRevit 7.2 or older is for

    Returns:
        bool: False when the user keeps the token for the host it has
    """
    from pyrevit.coreutils import credentials

    try:
        stored = credentials.get_credential(section_name)
    except credentials.PyRevitCredentialUnavailable:
        return True
    if stored is None or stored.secret != token:
        return True
    host = stored.host or credentials.host_of(current_url)
    if not host or credentials.is_same_host(host, url):
        return True
    return forms.alert(
        "The saved token is for {}, and the new URL is on another host.\n\n"
        "Send the same token there?".format(host),
        yes=True,
        no=True,
        exitscript=False,
    )


def _store_token(section_name, token, url, current_url=None):
    """Seal and store a token, or clear the stored one when it is empty.

    Keeps the ``private_repo`` flag in step, which the credential store
    deliberately leaves alone: it is extension state, not credential material.
    The flag is set only once the credential is verified on disk, so a failed
    write cannot leave an extension marked private with nothing behind it.
    Clearing goes through ``delete_credential``, which clears the flag too.

    A stored token stays as it is when neither it nor a url that is a folder or an
    SSH url was changed, since no token can be saved for such a url.

    Args:
        section_name (str): extension config section name
        token (str): token typed by the user, or "" to clear
        url (str): url of the repository the token is for
        current_url (str): url the extension has now, if it is installed

    Returns:
        bool: whether a credential is now stored for the section

    Raises:
        Exception: on a read-only config, an encryption failure, or a write that
            did not reach the file, so the caller reports the failure instead of
            telling the user the token was saved
    """
    from pyrevit.coreutils import credentials

    if not token:
        credentials.delete_credential(section_name)
        return False

    is_web_url = url.startswith(("http://", "https://"))
    if url == current_url and not is_web_url:
        stored_token, _problem = _read_stored_token(section_name)
        if token == stored_token:
            return True

    if not _may_store_token(section_name, token, url, current_url):
        credentials.remember_host(section_name, current_url, token)
        kept = credentials.get_credential(section_name)
        if kept is not None and not kept.host:
            raise credentials.PyRevitCredentialError(
                "The config file could not be changed, so pyRevit would send the "
                "saved token to the new URL. The URL was not changed."
            )
        return True

    credentials.set_credential(
        section_name, credentials.DEFAULT_TOKEN_USERNAME, token, remote_url=url
    )

    from pyrevit.userconfig import user_config

    user_config.get_section(section_name).set_option("private_repo", True)
    return True


class ExtensionPackageListItem:
    """Extension object that is used in Extensions list ui.

    Attributes:
        Type (str): Type of extension, Library or UI Tools
        Builtin (str): It package is builtin
        Name (str): Package name
        Desciption (str): Package description
        Author (str): Package author
        GitURL (str): Package git repository url
        URL (str): Package website url, optional
        Installed (str): Package is installed, Yes/No
        Status (str): Package is Enabled/Disabled. '--' if not installed
    """

    def __init__(self, locale, extension_package):
        """Initializing the Extension package list item.

        Args:
            locale (locale resources)
            extension_package (pyrevit.extensions.extpackages.ExtensionPackage):
        """

        self.locale = locale
        # ref to the pkg object received
        self.ext_pkg = extension_package
        # setting up pretty type name that shows up on the list
        self.Type = self.locale.get_locale_string("Extension.TypeUnknown")
        if self.ext_pkg.type == exts.ExtensionTypes.LIB_EXTENSION:
            self.Type = self.locale.get_locale_string("Extension.TypeIronLibrary")
        elif self.ext_pkg.type == exts.ExtensionTypes.UI_EXTENSION:
            self.Type = self.locale.get_locale_string("Extension.TypeUITools")

        # setting up other list data
        self.Builtin = self.ext_pkg.builtin
        self.RocketMode = self.ext_pkg.rocket_mode_compatible
        self.Name = self.ext_pkg.name
        self.Desciption = self.ext_pkg.description
        self.Author = self.ext_pkg.author
        self.AuthorProfile = self.ext_pkg.author_profile

        self.GitURL = self.ext_pkg.url
        self.URL = self.ext_pkg.website

        self.Installed = (
            self.locale.get_locale_string("Extension.Installed")
            if self.ext_pkg.is_installed
            else self.locale.get_locale_string("Extension.NotInstalled")
        )

        # setting the disabled/enabled pretty name
        if self.ext_pkg.is_installed:
            self.Status = (
                self.locale.get_locale_string("Extension.Enabled")
                if self.ext_pkg.is_enabled
                else self.locale.get_locale_string("Extension.Disabled")
            )

            if self.ext_pkg.version:
                self.Version = self.ext_pkg.version[:7]
        else:
            self.Status = self.Version = "--"

    def searchable_values(self):
        return " ".join(
            [self.Type, self.Name, self.Desciption, self.Author, self.Status]
        )


class ExtensionsWindow(forms.WPFWindow):
    """Extension window managing installation and removal of extensions"""

    resolve_theme = True

    def __init__(self, xaml_file_name):
        forms.WPFWindow.__init__(self, xaml_file_name)
        # Tracks whether install_custom_ext_b is acting as "Update" for an
        # already-installed custom extension.
        self._update_mode = False
        self._setup_ext_pkg_ui(extpkgs.get_ext_packages())
        self.custom_ext_install_path_tb.Text = _get_default_ext_dir()
        if self.selected_pkg:
            self._update_add_custom_section_for_selection(self.selected_pkg)
        else:
            self._update_add_custom_section_for_new()

        if self.selected_pkg:
            self._update_ext_action_buttons([self.selected_pkg])
        elif self.selected_pkgs:
            self._update_ext_action_buttons(self.selected_pkgs)
        else:
            self.hide_element(self.ext_toggle_b, self.ext_remove_b, self.ext_deselect_b)

    @property
    def selected_pkg(self):
        """
        Returns the currently selected ExtensionPackageListItem in
        the extension packages list

        Returns:
            ExtensionPackageListItem:
        """
        if len(list(self.extpkgs_lb.SelectedItems)) == 1:
            return self.extpkgs_lb.SelectedItem

    @property
    def selected_pkgs(self):
        """
        Returns all the currently selected ExtensionPackageListItem in
        the extension packages list

        Returns:
            list[ExtensionPackageListItem]:
        """
        return self.extpkgs_lb.SelectedItems

    def _setup_ext_pkg_ui(self, ext_pkgs_list):
        """Creates a list of initialized ExtensionPackageListItem objects,
        one for each extension package object in ext_pkgs_list

        Args:
            ext_pkgs_list (list): List of extension packages

        """

        self._exts_list = []
        for plugin_ext in ext_pkgs_list:
            self._exts_list.append(ExtensionPackageListItem(self, plugin_ext))

        self.extpkgs_lb.ItemsSource = sorted(
            self._exts_list, key=lambda x: x.Builtin, reverse=True
        )
        self.extpkgs_lb.SelectedIndex = -1

    def _refresh_extension_list(self):
        """Reload extension packages and refresh the grid (e.g. after installing)."""
        ext_pkgs_list = extpkgs.get_ext_packages()
        self._setup_ext_pkg_ui(ext_pkgs_list)
        self._update_add_custom_section_for_new()

    def _update_ext_info_panel(self, ext_pkg_item):
        """Updated the extension information panel based on the info
        provided by the ext_pkg_item

        Args:
            ext_pkg_item: Extension package to display info for

        """

        # Update the name
        self.ext_name_l.Content = ext_pkg_item.Name
        self.ext_desc_l.Text = "{}  ".format(ext_pkg_item.Desciption)

        # Update the description and web link
        if ext_pkg_item.URL:
            self.ext_gitlink_t.Text = "({})".format(ext_pkg_item.URL)
            self.ext_gitlink_hl.NavigateUri = framework.Uri(ext_pkg_item.URL)
        else:
            self.ext_gitlink_t.Text = ""

        # Update the author and profile link
        if ext_pkg_item.Author:
            self.ext_author_t.Text = ext_pkg_item.Author
            self.ext_author_nolink_t.Text = ext_pkg_item.Author
            if ext_pkg_item.AuthorProfile:
                self.ext_authorlink_hl.NavigateUri = framework.Uri(
                    ext_pkg_item.AuthorProfile
                )
                self.show_element(self.ext_author_t)
                self.hide_element(self.ext_author_nolink_t)
            else:
                self.hide_element(self.ext_author_t)
                self.show_element(self.ext_author_nolink_t)
        else:
            self.ext_author_t.Text = ""

        # Update the repo link
        if ext_pkg_item.GitURL:
            self.ext_repolink_t.Text = ext_pkg_item.GitURL
            self.ext_repolink_hl.NavigateUri = framework.Uri(ext_pkg_item.GitURL)
        else:
            self.ext_repolink_t.Text = ""

        # Update install path (own line, like Developed by)
        if ext_pkg_item.ext_pkg.is_installed:
            self.show_element(self.ext_installpath_tb)
            self.ext_installpath_tb.Text = (
                self.get_locale_string("ExtensionInfo.InstallPathLink")
                + ext_pkg_item.ext_pkg.is_installed
            )
        else:
            self.hide_element(self.ext_installpath_tb)

        # Update dependencies
        if ext_pkg_item.ext_pkg.dependencies:
            self.show_element(self.ext_dependencies_l)
            self.ext_dependencies_l.Content = (
                self.get_locale_string("Extension.Dependencies")
                + "\n"
                + ", ".join(ext_pkg_item.ext_pkg.dependencies)
            )
        else:
            self.hide_element(self.ext_dependencies_l)

    def _update_toggle_button(self, enable=True, multiple=False):
        self.show_element(self.ext_toggle_b)
        if enable:
            self.ext_toggle_b.Content = self.get_locale_string(
                "Buttons.ToggleButton.Enable"
            )
        else:
            self.ext_toggle_b.Content = self.get_locale_string(
                "Buttons.ToggleButton.Disable"
            )

        if multiple:
            self.ext_toggle_b.Content = re.sub(
                "Extensions*", "Extensions", self.ext_toggle_b.Content
            )
        else:
            self.ext_toggle_b.Content = self.ext_toggle_b.Content.replace(
                "Extensions", "Extension"
            )

    def _update_ext_action_buttons(self, ext_pkg_items):
        """Updates the extension action button based on ext_pkg_item

        Args:
            ext_pkg_items (list): List of extension packages
        """
        self.show_element(self.ext_deselect_b)

        if len(ext_pkg_items) == 1:
            ext_pkg_item = ext_pkg_items[0]
            if ext_pkg_item.ext_pkg.is_installed:
                # Action Button: Remove
                if ext_pkg_item.ext_pkg.builtin:
                    self.hide_element(self.ext_remove_b)
                else:
                    self.show_element(self.ext_remove_b)

                # Action Button: Toggle (Enable / Disable)
                self._update_toggle_button(enable=not ext_pkg_item.ext_pkg.is_enabled)
            else:
                self.hide_element(self.ext_toggle_b, self.ext_remove_b)
        elif len(ext_pkg_items) > 1:
            self.hide_element(self.ext_remove_b)
            # hide the button if includes any cli extensions
            if any([not x.ext_pkg.is_installed for x in ext_pkg_items]):
                self.hide_element(self.ext_toggle_b)
            else:
                all_disabled = [not x.ext_pkg.is_enabled for x in ext_pkg_items]
                if all(all_disabled):
                    self._update_toggle_button(enable=True, multiple=True)
                    return

                all_enabled = [x.ext_pkg.is_enabled for x in ext_pkg_items]
                if all(all_enabled):
                    self._update_toggle_button(enable=False, multiple=True)
                    return
                # hide the button if mixed enabled and disabled
                self.hide_element(self.ext_toggle_b)

    def _list_options(self, option_filter=None):
        if option_filter:
            option_filter = option_filter.lower()
            self.extpkgs_lb.ItemsSource = [
                x
                for x in self._exts_list
                if option_filter in x.searchable_values().lower()
            ]
        else:
            self.extpkgs_lb.ItemsSource = self._exts_list

    def search_txt_changed(self, sender, args):
        if self.search_tb.Text == "":
            self.hide_element(self.clrsearch_b)
        else:
            self.show_element(self.clrsearch_b)

        self._list_options(option_filter=self.search_tb.Text.lower())

    def clear_search(self, sender, args):
        self.search_tb.Clear()
        self.extpkgs_lb.ItemsSource = self._exts_list

    def reveal_token_mousedown(self, sender, args):
        """Show plain-text token while the reveal button is held down."""
        self.custom_token_tb.Text = self.custom_token_pb.Password
        self.custom_token_pb.Visibility = forms.WPF_COLLAPSED
        self.custom_token_tb.Visibility = forms.WPF_VISIBLE

    def reveal_token_mouseup(self, sender, args):
        """Restore PasswordBox and clear the plain-text mirror when button is released."""
        self.custom_token_tb.Visibility = forms.WPF_COLLAPSED
        self.custom_token_pb.Visibility = forms.WPF_VISIBLE
        self.custom_token_tb.Text = ""

    def update_ext_info(self, sender, args):
        """Callback for updating info panel on package selection change"""
        if self.selected_pkg:
            self.show_element(self.ext_infostack)
            self.show_element(self.ext_infopanel)
            self._update_ext_info_panel(self.selected_pkg)
            self._update_ext_action_buttons([self.selected_pkg])
            self._update_add_custom_section_for_selection(self.selected_pkg)
        elif self.selected_pkgs:
            self.hide_element(self.ext_infostack)
            self._update_ext_action_buttons(self.selected_pkgs)
            self._update_add_custom_section_for_new()
        else:
            self.show_element(self.ext_infopanel)
            self.hide_element(self.ext_infostack)
            self.hide_element(self.ext_toggle_b, self.ext_remove_b, self.ext_deselect_b)
            self._update_add_custom_section_for_new()

    def _update_add_custom_section_for_selection(self, ext_pkg_item):
        """Populate Add Custom section from selected extension."""
        self.custom_git_url_tb.Text = ext_pkg_item.GitURL or ""
        if getattr(self, "custom_ext_name_tb", None):
            self.custom_ext_name_tb.Text = ext_pkg_item.Name or ""
        if ext_pkg_item.ext_pkg.is_installed and not ext_pkg_item.ext_pkg.builtin:
            # Installed custom extension: let the user edit URL and token, then Update.
            self.custom_git_url_tb.Text = _get_git_url(ext_pkg_item.ext_pkg)
            self.custom_git_url_tb.IsReadOnly = False
            if getattr(self, "custom_ext_name_tb", None):
                self.custom_ext_name_tb.IsReadOnly = (
                    True  # name is structural, keep fixed
                )
            self.custom_ext_install_path_tb.Text = ext_pkg_item.ext_pkg.is_installed
            self.path_custom_ext_b.IsEnabled = False
            stored_token, token_problem = _read_stored_token(
                ext_pkg_item.ext_pkg.config_section_name
            )
            self.custom_token_pb.Password = stored_token
            if token_problem:
                # Saying nothing here is what makes this confusing: the field
                # comes up empty, the user assumes the token was never saved, and
                # the update then fails with a libgit2 error naming a missing
                # authentication callback. Name the actual cause instead.
                forms.warning(
                    "The saved token for this extension could not be decrypted:\n\n"
                    "{}\n\nEnter the token again to re-save it.".format(token_problem),
                    exitscript=False,
                )
            self.show_element(self.install_custom_ext_b)
            self.install_custom_ext_b.Content = self.get_locale_string(
                "Buttons.UpdateExtension"
            )
            self._update_mode = True
        elif ext_pkg_item.ext_pkg.is_installed:
            # Installed builtin/catalog extension — read-only, no action button
            self.custom_git_url_tb.IsReadOnly = True
            if getattr(self, "custom_ext_name_tb", None):
                self.custom_ext_name_tb.IsReadOnly = True
            self.custom_ext_install_path_tb.Text = ext_pkg_item.ext_pkg.is_installed
            self.path_custom_ext_b.IsEnabled = False
            self.hide_element(self.install_custom_ext_b)
            # Clear any token from a previously selected editable extension.
            self._clear_token_ui()
            self._update_mode = False
        else:
            # Not yet installed — let user pick where to install
            self.custom_git_url_tb.IsReadOnly = True
            if getattr(self, "custom_ext_name_tb", None):
                self.custom_ext_name_tb.IsReadOnly = True
            self.path_custom_ext_b.IsEnabled = True
            default_path = _get_default_ext_dir()
            self.custom_ext_install_path_tb.Text = default_path
            self.show_element(self.install_custom_ext_b)
            self.install_custom_ext_b.Content = self.get_locale_string(
                "Buttons.InstallExtension"
            )
            # Clear any token from a previously selected editable extension.
            self._clear_token_ui()
            self._update_mode = False

    def _clear_token_ui(self):
        """Clear the token PasswordBox and its plain-text mirror, restoring default visibility.

        Call this whenever switching selection or mode to prevent a previously-loaded
        token from leaking into an unrelated install/update flow.
        """
        self.custom_token_pb.Password = ""
        self.custom_token_tb.Text = ""
        self.custom_token_tb.Visibility = forms.WPF_COLLAPSED
        self.custom_token_pb.Visibility = forms.WPF_VISIBLE

    def _update_add_custom_section_for_new(self):
        """Reset Add Custom section for adding a new extension; enable Pick, show Add and install."""
        self._update_mode = False
        self.custom_git_url_tb.Text = ""
        if getattr(self, "custom_ext_name_tb", None):
            self.custom_ext_name_tb.Text = ""
        # Clear any token carried over from a previously selected extension.
        self._clear_token_ui()
        self.custom_git_url_tb.IsReadOnly = False
        if getattr(self, "custom_ext_name_tb", None):
            self.custom_ext_name_tb.IsReadOnly = False
        self.path_custom_ext_b.IsEnabled = True
        self.custom_ext_install_path_tb.Text = _get_default_ext_dir()
        self.show_element(self.install_custom_ext_b)
        self.install_custom_ext_b.Content = self.get_locale_string(
            "AddCustomExtension.AddAndInstall"
        )
        self._update_ext_info_from_git_fields()

    def _update_ext_info_from_git_fields(self):
        """Update extension details panel from Git information fields when in add-new mode."""
        if self.selected_pkg:
            return
        name = ""
        if getattr(self, "custom_ext_name_tb", None):
            name = self.custom_ext_name_tb.Text.strip()
        url = self.custom_git_url_tb.Text.strip()
        path = self.custom_ext_install_path_tb.Text.strip()
        if name or url or path:
            self.show_element(self.ext_infostack)
            display_name = (
                name
                or (_repo_name_from_git_url(url) if url else "")
                or "(enter Git URL)"
            )
            self.ext_name_l.Content = display_name
            self.ext_desc_l.Text = (url + "  ") if url else ""
            if url and (url.startswith("http://") or url.startswith("https://")):
                self.ext_gitlink_t.Text = "(" + url + ")"
                self.ext_gitlink_hl.NavigateUri = framework.Uri(url)
            else:
                self.ext_gitlink_t.Text = ""
            self.ext_author_t.Text = ""
            self.ext_author_nolink_t.Text = ""
            self.ext_repolink_t.Text = ""
            if path:
                self.show_element(self.ext_installpath_tb)
                self.ext_installpath_tb.Text = (
                    self.get_locale_string("ExtensionInfo.InstallPathLink") + path
                )
            else:
                self.hide_element(self.ext_installpath_tb)
            self.hide_element(self.ext_dependencies_l)
        else:
            self.hide_element(self.ext_infostack)

    def git_info_text_changed(self, sender, args):
        """When Git information fields change, update the details panel if in add-new mode."""
        if self.custom_git_url_tb.IsReadOnly:
            return
        self._update_ext_info_from_git_fields()
        # Do not overwrite the "Update" button label when editing the URL for an
        # already-installed extension; only reset the label in pure add-new mode.
        if not self._update_mode:
            self.install_custom_ext_b.Content = self.get_locale_string(
                "AddCustomExtension.AddAndInstall"
            )

    def custom_extension_path(self, sender, args):
        "Picks a folder to install to"
        custom_path = forms.pick_folder(owner=self)
        if custom_path:
            custom_path = os.path.normpath(custom_path)
        self.custom_ext_install_path_tb.Text = custom_path if custom_path else ""
        self._update_ext_info_from_git_fields()

    def install_custom_extension(self, sender, args):
        """Installs a custom extension from a Git URL or the selected catalog extension."""

        try:
            # Update: selected installed custom extension — write new URL/token to config and reload
            if (
                self._update_mode
                and self.selected_pkg
                and self.selected_pkg.ext_pkg.is_installed
            ):
                new_url = _without_login(self.custom_git_url_tb.Text.strip())
                token = self.custom_token_pb.Password.strip()
                pkg = self.selected_pkg.ext_pkg
                current_url = _get_git_url(pkg)
                if not new_url:
                    forms.alert("Please enter a Git URL.", exitscript=False)
                    return
                if new_url != current_url and not new_url.startswith(
                    ("http://", "https://", "git@")
                ):
                    forms.alert(
                        "Git URL must start with https://, http://, or git@",
                        exitscript=False,
                    )
                    return
                # Write updated URL and token to pyRevit's extension config.
                # NOTE: this does NOT update the on-disk git remote for the cloned
                # repository. The installed repo will still point at the original
                # remote URL. To fully retarget the extension you would need to
                # run `git remote set-url origin <new_url>` in the install directory.
                # The reload below will pick up the new config values for future
                # operations (e.g. auto-update), but the working copy itself is
                # unchanged until a manual re-clone.
                # TODO: improve this behaviour, review again
                # An empty field clears the stored token, matching the intent of
                # the old `config.token = ""`. Going through the credential store
                # rather than assigning the key is what keeps the secret out of
                # the config file, and what makes the clear actually remove the
                # entry instead of leaving a blank one behind.
                _store_token(pkg.config_section_name, token, new_url, current_url)
                pkg.url = new_url
                try:
                    pkg.config.url = new_url
                except Exception as e:
                    logger.debug("Could not set config.url for pkg: %s", e)
                # TODO this reimport is necessary, otherwise it crashes
                # with 'referenced before assignment'. Investigate.
                from pyrevit.userconfig import user_config

                user_config.save_changes()
                url_changed = new_url != current_url
                forms.alert(
                    "Extension settings saved.\n\n"
                    + (_origin_note(pkg) if url_changed else "")
                    + "Revit will reload to apply the config changes.",
                    exitscript=False,
                )
                self.Close()
                call_reload()
                return

            # Catalog install: selected extension from list, not yet installed
            if self.selected_pkg and not self.selected_pkg.ext_pkg.is_installed:
                dest_path = self.custom_ext_install_path_tb.Text
                if not dest_path:
                    dest_path = _get_default_ext_dir()
                token = self.custom_token_pb.Password.strip()
                if token:
                    _store_token(
                        self.selected_pkg.ext_pkg.config_section_name,
                        token,
                        self.selected_pkg.ext_pkg.url,
                    )
                extpkgs.install(self.selected_pkg.ext_pkg, dest_path)
                _ensure_path_registered(dest_path)
                self._refresh_extension_list()
                self.Close()
                call_reload()
                return

            # Add new extension from Git URL
            # Use a clean URL; token is passed via config and used by git_clone
            # (embedding credentials in the URL can cause "too many redirects or
            # authentication replays" with libgit2)
            git_url = _without_login(self.custom_git_url_tb.Text.strip())
            _name_tb = getattr(self, "custom_ext_name_tb", None)
            ext_name = (
                _name_tb.Text.strip() if _name_tb else ""
            ) or _repo_name_from_git_url(git_url)
            token = self.custom_token_pb.Password.strip()

            # Validation
            if not git_url:
                forms.alert("Please enter a Git URL.", exitscript=False)
                return

            if not ext_name:
                forms.alert(
                    "Could not derive extension name from URL. "
                    "Please enter a Git URL with a repo path (e.g. .../owner/repo.git).",
                    exitscript=False,
                )
                return

            # Check if URL is valid git URL
            if not (
                git_url.startswith("http://")
                or git_url.startswith("https://")
                or git_url.startswith("git@")
            ):
                forms.alert(
                    "Git URL must start with https://, http://, or git@",
                    exitscript=False,
                )
                return

            # Get default extension directory
            dest_path = self.custom_ext_install_path_tb.Text
            if not dest_path:
                dest_path = _get_default_ext_dir()

            logger.info('Installing extension "{}" from {}'.format(ext_name, git_url))
            logger.info("Destination: {}".format(dest_path))

            # Create a temporary extension package object
            from pyrevit.extensions.extpackages import ExtensionPackage
            from pyrevit.userconfig import user_config

            temp_info = {
                "type": exts.ExtensionTypes.UI_EXTENSION.ID,
                "name": ext_name,
                "description": "Custom extension installed from " + git_url,
                "url": git_url,
            }

            temp_pkg = ExtensionPackage(temp_info)
            temp_pkg.name = ext_name
            temp_pkg.url = git_url
            temp_pkg.type = exts.ExtensionTypes.UI_EXTENSION

            if temp_pkg.is_installed:
                forms.alert(
                    'Extension "{}" is already installed. To change its URL or '
                    "token, select it in the list.".format(ext_name),
                    exitscript=False,
                )
                return

            # Store the token before the clone, because that is what the clone
            # reads. The section name resolves to the same value before and after
            # install: the package is not installed yet, so config_section_name
            # falls back to the extension folder name it will be cloned into.
            if token:
                _store_token(temp_pkg.config_section_name, token, git_url)
                user_config.save_changes()  # i don't like it - drop this later

            extpkgs.install(temp_pkg, dest_path)
            _ensure_path_registered(dest_path)
            self._refresh_extension_list()

            forms.alert(
                'Extension "{}" installed successfully! \n'
                "Revit will reload to apply changes.".format(ext_name),
                exitscript=False,
            )

            self.Close()
            call_reload()

        except Exception as custom_install_err:
            logger.exception(
                "Error installing custom extension. | {}".format(custom_install_err)
            )
            forms.alert(
                "Error installing extension: \n{}".format(
                    coreutils.get_exception_message(custom_install_err)
                ),
                exitscript=False,
            )

    def deselect_extension(self, sender, args):
        """Clear list selection so the user can return to add-new-extension mode."""
        self.extpkgs_lb.SelectedIndex = -1

    def toggle_ext_pkg(self, sender, args):
        """Enables/Disables the selected extension, then reloads pyRevit"""
        if self.selected_pkg:
            self.selected_pkg.ext_pkg.toggle_package()
        elif self.selected_pkgs:
            for pkg in self.selected_pkgs:
                pkg.ext_pkg.toggle_package()
        self.Close()
        call_reload()

    def remove_ext_pkg(self, sender, args):
        """Removes the selected extension, then reloads pyRevit"""

        try:
            extpkgs.remove(self.selected_pkg.ext_pkg)
            self.Close()
            call_reload()
        except Exception as pkg_remove_err:
            logger.error("Error removing package. | {}".format(pkg_remove_err))
            forms.alert(
                "Error removing extension:\n{}".format(
                    coreutils.get_exception_message(pkg_remove_err)
                ),
                exitscript=False,
            )


def open_ext_dirs_in_explorer(ext_dirs_list):
    """Opens each folder provided by ext_dirs_list in window explorer.

    Args:
        ext_dirs_list (list): List of directories to be opened in explorer

    """

    for ext_dir in ext_dirs_list:
        coreutils.open_folder_in_explorer(ext_dir)


def call_reload():
    from pyrevit.loader.sessionmgr import execute_command

    execute_command(pyrevitcore_globals.PYREVIT_CORE_RELOAD_COMMAND_NAME)
