"""Regression checks for #4466: a stored token only goes to its own git host.

Runs the real credential store and its callers in the updater, the package
installer and the Extension Manager. Only the C# protector, the config and git
are stand-ins; the protector itself is covered by its C# tests.
"""

import ast
import importlib.util
import logging
import os
from pathlib import Path
import re
import sys
import types
import unittest
from unittest.mock import MagicMock, patch
from urllib.parse import urlsplit

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"

REPO_ROOT = Path(__file__).resolve().parents[4]
PYREVIT_ROOT = REPO_ROOT / "pyrevitlib" / "pyrevit"
EXTENSION_MANAGER = (
    REPO_ROOT / "extensions/pyRevitCore.extension/pyRevit.tab"
    "/pyRevit.panel/Extensions.smartbutton/extensions_ui.py"
)

SECTION = "MyTool.extension"
SAVED_URL = "https://github.com/org/tool.git"
OTHER_URL = "https://git.example.com/org/tool.git"


class _NetCredential(object):
    def __init__(self, username, secret, kind):
        self.Username = username
        self.Secret = secret
        self.Kind = kind
        self.Host = ""

    @staticmethod
    def HostOf(url):
        parts = urlsplit(url)
        if parts.scheme not in ("http", "https"):
            return ""
        return "{}://{}".format(parts.scheme, parts.netloc)

    @staticmethod
    def IsHostOf(host, url):
        saved = _NetCredential.HostOf(host)
        return bool(saved) and saved == _NetCredential.HostOf(url)


class _Protector(object):
    def __init__(self):
        self._sealed = {}

    def Protect(self, credential):
        value = "sealed-{}".format(len(self._sealed))
        self._sealed[value] = credential
        return value

    def Unprotect(self, value):
        return self._sealed[value]


class _Section(dict):
    def has_option(self, key):
        return key in self

    def get_option(self, key, default):
        return self.get(key, default)

    def set_option(self, key, value):
        self[key] = value

    def remove_option(self, key):
        del self[key]


class _UserConfig(object):
    def __init__(self):
        self.sections = {}
        self.is_readonly = False
        self.config_file = "pyRevit_config.ini"
        self.saves = 0

    def get_section(self, name):
        if name not in self.sections:
            raise AttributeError(name)
        return self.sections[name]

    def add_section(self, name):
        return self.sections.setdefault(name, _Section())

    def save_changes(self):
        self.saves += 1

    save = save_changes


def _functions(path, names, namespace):
    tree = ast.parse(path.read_text(encoding="utf-8"))
    tree.body = [node for node in tree.body if getattr(node, "name", "") in names]
    exec(compile(tree, str(path), "exec"), namespace)
    return namespace


class _StoredTokenTestCase(unittest.TestCase):
    def setUp(self):
        """Load the real credential store on top of an in-memory config."""
        self.user_config = _UserConfig()
        userconfig = types.ModuleType("pyrevit.userconfig")
        userconfig.user_config = self.user_config
        logger = types.ModuleType("pyrevit.coreutils.logger")
        logger.get_logger = logging.getLogger
        coreutils = types.ModuleType("pyrevit.coreutils")
        coreutils.get_exception_message = str
        modules = {
            "pyrevit": types.ModuleType("pyrevit"),
            "pyrevit.coreutils": coreutils,
            "pyrevit.coreutils.logger": logger,
            "pyrevit.userconfig": userconfig,
        }
        modules_patch = patch.dict(sys.modules, modules)
        modules_patch.start()
        self.addCleanup(modules_patch.stop)

        spec = importlib.util.spec_from_file_location(
            "pyrevit.coreutils.credentials",
            str(PYREVIT_ROOT / "coreutils" / "credentials.py"),
        )
        self.credentials = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.credentials)
        coreutils.credentials = self.credentials
        kinds = types.SimpleNamespace(Token="token", Password="password")
        self.credentials._CRYPTO_HANDLES = (_Protector(), _NetCredential, kinds)
        self.credentials._read_from_disk = lambda section, key="credential": (
            self.file_on_disk.sections.get(section, {}).get(key)
        )
        self.file_on_disk = self.user_config
        configparser = types.ModuleType("pyrevit.coreutils.configparser")
        configparser.open_config_file = lambda path: self.file_on_disk
        sys.modules["pyrevit.coreutils.configparser"] = configparser

    def store(self, url=SAVED_URL, token="secret-token"):
        """Save a token the way the Extension Manager does."""
        self.credentials.set_credential(SECTION, "oauth2", token, remote_url=url)

    def remember(self, url):
        """Report that the server of a url accepted the token."""
        self.credentials.remember_host(SECTION, url, "secret-token")

    def stored(self):
        """The credential as it is stored now, whatever its host."""
        return self.credentials.get_credential(SECTION)


@pytest.mark.regression
class CredentialHostTests(_StoredTokenTestCase):
    """The store hands a credential out for its own host only."""

    def test_a_credential_is_returned_for_its_own_host(self):
        """Another repository on the same host gets it too, as after a rename."""
        self.store()

        credential = self.credentials.get_credential(
            SECTION, remote_url="https://github.com/org/renamed.git"
        )

        self.assertEqual("secret-token", credential.secret)
        self.assertEqual("https://github.com", credential.host)

    def test_a_credential_is_not_returned_for_another_host(self):
        """The warning names both hosts, so the user knows what to do."""
        self.store()

        with self.assertLogs(level="WARNING") as logs:
            credential = self.credentials.get_credential(SECTION, remote_url=OTHER_URL)

        self.assertIsNone(credential)
        self.assertIn("https://github.com", logs.output[0])
        self.assertIn("https://git.example.com", logs.output[0])
        self.assertNotIn("secret-token", logs.output[0])

    def test_the_warning_leaves_out_a_login_in_the_url(self):
        """An ssh url has no host to compare, and can carry a password."""
        self.store()

        with self.assertLogs(level="WARNING") as logs:
            self.credentials.get_credential(
                SECTION, remote_url="ssh://demo:hunter2@git.example.com/tool.git"
            )

        self.assertNotIn("hunter2", logs.output[0])

    def test_a_token_is_not_saved_for_a_url_that_can_not_use_it(self):
        """Without a host it would go to the next extension with that name."""
        with self.assertRaises(self.credentials.PyRevitCredentialError):
            self.store(url="git@github.com:org/tool.git")

        self.assertEqual({}, self.user_config.sections)

    def test_dlls_from_before_the_host_say_how_to_update_them(self):
        """The Update tool in Revit pulls new scripts, but not the DLLs they need."""
        self.store()
        kinds = types.SimpleNamespace(Token="token", Password="password")
        security = types.ModuleType("pyRevitLabs.Configurations.Security")
        security.ExtensionCredential = type("OldCredential", (), {})
        security.ExtensionCredentialKind = kinds
        security.ExtensionCredentialProtector = _Protector()
        framework = types.ModuleType("pyrevit.framework")
        framework.clr = MagicMock()
        modules = {
            "pyrevit.framework": framework,
            "pyRevitLabs": types.ModuleType("pyRevitLabs"),
            "pyRevitLabs.Configurations": types.ModuleType(
                "pyRevitLabs.Configurations"
            ),
            "pyRevitLabs.Configurations.Security": security,
        }
        self.credentials._CRYPTO_HANDLES = None

        with patch.dict(sys.modules, modules), self.assertLogs(level="WARNING") as log:
            with self.assertRaises(self.credentials.PyRevitCredentialUnavailable):
                self.credentials.get_credential(SECTION, remote_url=SAVED_URL)
            self.assertEqual("", self.credentials.host_of(SAVED_URL))

        self.assertIn("pyrevit clones update", log.output[0])

    def test_a_credential_without_a_host_still_works(self):
        """PyRevit 7.2 stored no host, and its credentials have to keep working."""
        self.store(url=None)

        credential = self.credentials.get_credential(SECTION, remote_url=OTHER_URL)

        self.assertEqual("secret-token", credential.secret)

    def test_remembering_a_host_only_fills_in_a_missing_one(self):
        """The first host that accepted the credential stays its host."""
        self.store(url=None)

        self.remember(SAVED_URL)
        self.remember(OTHER_URL)

        self.assertEqual("https://github.com", self.stored().host)
        self.assertEqual("secret-token", self.stored().secret)

    def test_remembering_a_host_leaves_a_locked_config_alone(self):
        """An admin-locked config is not written, and that is not an error."""
        self.store(url=None)
        self.user_config.is_readonly = True
        saves = self.user_config.saves

        self.remember(SAVED_URL)

        self.assertEqual("", self.stored().host)
        self.assertEqual(saves, self.user_config.saves)

    def test_remembering_a_host_keeps_what_another_process_saved(self):
        """The file is read again, so a stale session doesn't write its own copy."""
        self.store(url=None)
        self.file_on_disk = _UserConfig()
        section = self.file_on_disk.add_section(SECTION)
        section["credential"] = self.user_config.sections[SECTION]["credential"]
        section["setting"] = "changed by the CLI"
        saves = self.user_config.saves

        self.remember(SAVED_URL)

        self.assertEqual("changed by the CLI", section["setting"])
        self.assertEqual(1, self.file_on_disk.saves)
        self.assertEqual(saves, self.user_config.saves)
        self.assertEqual("https://github.com", self.stored().host)
        self.assertEqual(
            self.user_config.sections[SECTION]["credential"], section["credential"]
        )

    def test_remembering_a_host_leaves_a_new_token_alone(self):
        """Another process can replace or delete the token during the fetch."""
        self.store(url=None)
        for replaced in ({"credential": "sealed-by-the-cli"}, {}):
            with self.subTest(replaced=replaced):
                self.file_on_disk = _UserConfig()
                self.file_on_disk.add_section(SECTION).update(replaced)

                self.remember(SAVED_URL)

                self.assertEqual(0, self.file_on_disk.saves)
                self.assertEqual(replaced, self.file_on_disk.sections[SECTION])

    def test_a_token_replaced_at_the_last_moment_is_not_overwritten(self):
        """The file can change between the check and opening it for writing."""
        self.store(url=None)
        checked = self.user_config.sections[SECTION]["credential"]
        self.credentials._read_from_disk = lambda *_args: checked
        self.file_on_disk = _UserConfig()
        section = self.file_on_disk.add_section(SECTION)
        section["credential"] = "sealed-by-the-cli"

        self.remember(SAVED_URL)

        self.assertEqual("sealed-by-the-cli", section["credential"])
        self.assertEqual(0, self.file_on_disk.saves)

    def test_a_host_that_another_session_remembered_counts_here_too(self):
        """Two open sessions start with the same token without a host."""
        self.store(url=None)
        stale = dict(self.user_config.sections[SECTION])
        self.remember(SAVED_URL)
        self.file_on_disk = _UserConfig()
        self.file_on_disk.sections[SECTION] = self.user_config.sections[SECTION]
        self.user_config.sections[SECTION] = _Section(stale)

        self.remember(SAVED_URL)

        self.assertIsNone(self.credentials.get_credential(SECTION, OTHER_URL))

    def test_an_unreadable_file_does_not_cost_the_session_its_token(self):
        """A broken config file reads as empty, which is not a deleted token."""
        self.store(url=None)
        self.file_on_disk = _UserConfig()

        self.remember(SAVED_URL)

        self.assertEqual("secret-token", self.stored().secret)
        self.assertEqual(0, self.file_on_disk.saves)

    def test_only_the_token_that_was_accepted_gets_the_host(self):
        """The token can be replaced while the fetch is running."""
        self.store(url=None)

        self.credentials.remember_host(SECTION, SAVED_URL, "the-token-before")

        self.assertEqual("", self.stored().host)

    def test_remembering_a_host_without_a_credential_does_nothing(self):
        """Public extensions have no section, and must not get one."""
        self.remember(SAVED_URL)

        self.assertEqual({}, self.user_config.sections)


@pytest.mark.regression
class UpdaterCredentialTests(_StoredTokenTestCase):
    """The update check asks for the credential of the url it fetches from."""

    def fetch(self, url, server_asks, repo_info=None, update=False, conflict=False):
        """Fetch or update once and return the username and secret git was given."""
        repo_info = repo_info or self.repo_info()

        def git_fetch(info):
            if server_asks and info.username:
                info.credentials_sent = True
            return info

        class ConflictError(Exception):
            msg = "conflict"

        def git_pull(info):
            git_fetch(info)
            if conflict:
                raise ConflictError()
            return info

        updater = _functions(
            PYREVIT_ROOT / "versionmgr" / "updater.py",
            (
                "_authenticate",
                "_fetch_remote",
                "_get_extension_credentials",
                "_remember_credential_host",
                "update_repo",
            ),
            {
                "credentials": self.credentials,
                "libgit": types.SimpleNamespace(
                    git_fetch=git_fetch,
                    git_pull=git_pull,
                    get_fetch_url=lambda info: url,
                    PyRevitGitAuthenticationError=PermissionError,
                    PyRevitGitConflictError=ConflictError,
                ),
                "logger": logging.getLogger("updater"),
                "safe_strtype": str,
            },
        )
        if conflict:
            with self.assertRaises(ConflictError):
                updater["update_repo"](repo_info)
        elif update:
            updater["update_repo"](repo_info)
        else:
            updater["_fetch_remote"](types.SimpleNamespace(Name="origin"), repo_info)
        return repo_info.username, repo_info.password

    @staticmethod
    def repo_info():
        """The members of ``RepoInfo`` that the updater uses."""
        return types.SimpleNamespace(
            name=SECTION,
            directory="",
            username=None,
            password=None,
            credentials_sent=False,
            head_name="main",
            repo=types.SimpleNamespace(
                Head=types.SimpleNamespace(Tip=types.SimpleNamespace(Message="first"))
            ),
        )

    def test_an_update_follows_the_same_rules_as_the_check(self):
        """The user can start an update without a check before it."""
        self.store(url=None)

        self.fetch(SAVED_URL, server_asks=True, update=True)

        self.assertEqual("https://github.com", self.stored().host)
        self.assertEqual(
            (None, None), self.fetch(OTHER_URL, server_asks=True, update=True)
        )

    def test_a_reused_repository_forgets_the_token_of_the_last_fetch(self):
        """An update check and the update after it share one object."""
        self.store()
        repo_info = self.repo_info()
        self.fetch(SAVED_URL, server_asks=True, repo_info=repo_info)

        self.assertEqual(
            (None, None), self.fetch(OTHER_URL, server_asks=True, repo_info=repo_info)
        )
        self.assertFalse(repo_info.credentials_sent)

    def test_the_token_is_sent_to_its_own_host(self):
        """The ordinary case keeps working."""
        self.store()

        self.assertEqual(
            ("oauth2", "secret-token"), self.fetch(SAVED_URL, server_asks=True)
        )

    def test_the_token_is_not_sent_after_the_origin_changed(self):
        """The fetch goes on without it, because the new repository may be public."""
        self.store()

        self.assertEqual((None, None), self.fetch(OTHER_URL, server_asks=True))

    def test_a_branch_without_a_remote_gets_no_token(self):
        """There is nothing to send it to, and nothing to warn about."""
        self.store()

        self.assertEqual((None, None), self.fetch(None, server_asks=False))

    def test_the_host_is_remembered_once_the_server_asked_for_the_token(self):
        """A token without a host belongs to the host that let it in."""
        self.store(url=None)

        self.fetch(SAVED_URL, server_asks=True)

        self.assertEqual("https://github.com", self.stored().host)

    def test_the_host_is_remembered_when_the_commits_conflict(self):
        """The server let the token in, whatever becomes of the merge (#4639)."""
        self.store(url=None)

        self.fetch(SAVED_URL, server_asks=True, update=True, conflict=True)

        self.assertEqual("https://github.com", self.stored().host)

    def test_a_public_repository_does_not_claim_the_token(self):
        """A server that never asked says nothing about where the token belongs."""
        self.store(url=None)

        self.fetch(OTHER_URL, server_asks=False)

        self.assertEqual("", self.stored().host)


@pytest.mark.regression
class RedirectTests(_StoredTokenTestCase):
    """A server that redirects a fetch doesn't get the token sent elsewhere."""

    def ask(self, remote_url, requested_url):
        """Ask for the login the way libgit2 does, and return what was sent."""
        sent = []
        error = type("PyRevitGitAuthenticationError", (Exception,), {})
        git = _functions(
            PYREVIT_ROOT / "coreutils" / "git.py",
            ("_get_credentials_hndlr", "_credentials_hndlr"),
            {
                "credentials": self.credentials,
                "PyRevitGitAuthenticationError": error,
                "libgit": types.SimpleNamespace(
                    Handlers=types.SimpleNamespace(
                        CredentialsHandler=lambda call: call
                    ),
                    UsernamePasswordCredentials=types.SimpleNamespace,
                ),
            },
        )
        handler = git["_get_credentials_hndlr"](
            "oauth2", "secret-token", remote_url, lambda: sent.append(True)
        )
        try:
            return handler(requested_url, None, None).Password, bool(sent)
        except error as refused:
            return str(refused), bool(sent)

    def test_the_host_of_the_remote_gets_the_token(self):
        """libgit2 asks with the url of the request, not that of the repository."""
        self.assertEqual(
            ("secret-token", True), self.ask(SAVED_URL, SAVED_URL + "/info/refs")
        )

    def test_another_host_gets_an_error_instead(self):
        """The message names both hosts and not the token."""
        message, sent = self.ask(SAVED_URL, OTHER_URL)

        self.assertFalse(sent)
        self.assertIn("https://github.com", message)
        self.assertIn("https://git.example.com", message)
        self.assertNotIn("secret-token", message)

    def test_nothing_is_sent_when_the_hosts_can_not_be_compared(self):
        """Without the C# types there is no comparison, so the answer is no."""
        self.credentials._CRYPTO_HANDLES = None
        self.credentials._CRYPTO_LOAD_FAILED = True

        self.assertFalse(self.ask(SAVED_URL, OTHER_URL)[1])

    def test_a_remote_that_is_no_web_url_is_not_compared(self):
        """As in the CLI, where such a remote is left alone too."""
        self.assertEqual(
            ("secret-token", True),
            self.ask("git@github.com:org/tool.git", "ssh://git@github.com/org/tool"),
        )


@pytest.mark.regression
class InstallCredentialTests(_StoredTokenTestCase):
    """Installing an extension under an old name doesn't pass on the old token."""

    def credential_for(self, url):
        """The credential the installer would clone a package with."""
        installer = _functions(
            PYREVIT_ROOT / "extensions" / "extpackages.py",
            ("_get_stored_credential",),
            {"mlogger": logging.getLogger("extpackages")},
        )
        return installer["_get_stored_credential"](
            types.SimpleNamespace(name="MyTool", config_section_name=SECTION, url=url)
        )

    def test_a_package_from_another_host_gets_no_token(self):
        """The section name is the same, so only the url tells them apart."""
        self.store()

        self.assertEqual("secret-token", self.credential_for(SAVED_URL).secret)
        self.assertIsNone(self.credential_for(OTHER_URL))

    def test_a_clone_remembers_the_host_that_asked_for_the_token(self):
        """The url can change before the first update would have noted the host."""
        for server_asks, host in ((False, ""), (True, "https://github.com")):
            with self.subTest(server_asks=server_asks):
                self.store(url=None)
                installer = _functions(
                    PYREVIT_ROOT / "extensions" / "extpackages.py",
                    ("_get_stored_credential", "_install_extpkg"),
                    {
                        "git": types.SimpleNamespace(
                            git_clone=lambda *_args, **_logins: server_asks
                        ),
                        "mlogger": logging.getLogger("extpackages"),
                        "op": os.path,
                    },
                )

                installer["_install_extpkg"](
                    types.SimpleNamespace(
                        name="MyTool",
                        config_section_name=SECTION,
                        dependencies=None,
                        ext_dirname=SECTION,
                        is_installed="",
                        url=SAVED_URL,
                    ),
                    "extensions",
                )

                self.assertEqual(host, self.stored().host)


@pytest.mark.regression
class ExtensionManagerTokenTests(_StoredTokenTestCase):
    """The token field is filled in, so a changed url alone must not move the token."""

    def save(self, token, url, answer=None, current_url=SAVED_URL):
        """Save from the Extension Manager, answering its question if it asks one."""
        questions = []

        def alert(message, **_options):
            questions.append(message)
            return answer

        manager = _functions(
            EXTENSION_MANAGER,
            ("_may_store_token", "_read_stored_token", "_store_token"),
            {"forms": types.SimpleNamespace(alert=alert)},
        )
        manager["_store_token"](SECTION, token, url, current_url)
        return questions

    def test_the_saved_token_stays_with_its_host_when_the_user_says_no(self):
        """Nothing is stored, so the token still works for its own host."""
        self.store()

        questions = self.save("secret-token", OTHER_URL, answer=False)

        self.assertEqual(1, len(questions))
        self.assertIn("https://github.com", questions[0])
        self.assertEqual("https://github.com", self.stored().host)

    def test_a_token_without_a_host_belongs_to_the_url_it_had(self):
        """PyRevit 7.2 stored no host, but the extension still has its old url."""
        self.store(url=None)

        questions = self.save("secret-token", OTHER_URL, answer=False)

        self.assertEqual(1, len(questions))
        self.assertIn("https://github.com", questions[0])
        self.assertEqual("https://github.com", self.stored().host)

    def test_a_no_that_can_not_be_kept_is_an_error(self):
        """Without a host the token would go to the new url in spite of the answer."""
        self.store(url=None)
        self.file_on_disk = _UserConfig()

        with self.assertRaises(self.credentials.PyRevitCredentialError):
            self.save("secret-token", OTHER_URL, answer=False)

    def test_the_saved_token_moves_when_the_user_says_yes(self):
        """A git server that was given another name keeps its tokens."""
        self.store()

        self.save("secret-token", OTHER_URL, answer=True)

        self.assertEqual("https://git.example.com", self.stored().host)

    def test_no_question_for_a_new_token_or_the_same_host(self):
        """A token the user just typed is meant for the url next to it."""
        self.store()

        same_host = self.save("secret-token", "https://github.com/org/renamed.git")
        new_token = self.save("another-token", OTHER_URL)

        self.assertEqual([], same_host + new_token)
        self.assertEqual("another-token", self.stored().secret)
        self.assertEqual("https://git.example.com", self.stored().host)

    def test_a_new_token_for_an_unchanged_folder_is_refused(self):
        """The user typed it to have it used, and it never would be (#4631)."""
        folder = "D:/repos/tool"
        self.store()

        with self.assertRaises(self.credentials.PyRevitCredentialError):
            self.save("another-token", folder, current_url=folder)

        self.assertEqual("secret-token", self.stored().secret)

    def test_an_empty_token_field_clears_the_token(self):
        """Clearing asks nothing, whatever the url."""
        self.store()

        self.assertEqual([], self.save("", OTHER_URL))
        self.assertIsNone(self.stored())


@pytest.mark.regression
class ExtensionManagerUrlTests(_StoredTokenTestCase):
    """The token is saved for the url in the window, so that has to be the real one.

    The extension in these tests was cloned from ``OTHER_URL``, but its
    ``extension.json`` names ``SAVED_URL``, like a company's own copy of a public
    extension.
    """

    def save(
        self, origin=OTHER_URL, url=None, token=None, answer=None, remote="origin"
    ):
        """Select the extension, change the given fields and save them.

        Returns:
            tuple: the url that was shown, the config section of the extension and
            the questions that were asked
        """
        messages = []

        def alert(message, **options):
            messages.append((message, options.get("yes", False)))
            return answer

        def get_repo(_directory):
            if origin is None:
                raise ValueError("not a repository")
            repo_info = MagicMock()
            repo_info.repo.Head.RemoteName = remote
            return repo_info

        manager = _functions(
            EXTENSION_MANAGER,
            (
                "ExtensionsWindow",
                "_get_git_url",
                "_get_update_remote",
                "_may_store_token",
                "_origin_note",
                "_read_stored_token",
                "_store_token",
                "_without_login",
            ),
            {
                "call_reload": MagicMock(),
                "forms": types.SimpleNamespace(WPFWindow=object, alert=alert),
                "git": types.SimpleNamespace(
                    get_repo=get_repo, get_fetch_url=lambda _repo_info: origin
                ),
                "logger": MagicMock(),
                "re": re,
            },
        )
        config = types.SimpleNamespace(url=None)
        package = types.SimpleNamespace(
            builtin=False,
            config=config,
            config_section_name=SECTION,
            installed_dir="MyTool.extension",
            is_installed="MyTool.extension",
            name="MyTool",
            url=SAVED_URL,
        )
        item = types.SimpleNamespace(Name="MyTool", GitURL=SAVED_URL, ext_pkg=package)
        window_type = manager["ExtensionsWindow"]
        window = window_type.__new__(window_type)
        window.extpkgs_lb = types.SimpleNamespace(
            SelectedItem=item, SelectedItems=[item]
        )
        for member in (
            "Close",
            "custom_ext_install_path_tb",
            "custom_ext_name_tb",
            "custom_git_url_tb",
            "custom_token_pb",
            "get_locale_string",
            "install_custom_ext_b",
            "path_custom_ext_b",
            "show_element",
        ):
            setattr(window, member, MagicMock())

        window._update_add_custom_section_for_selection(item)
        shown = window.custom_git_url_tb.Text
        if url is not None:
            window.custom_git_url_tb.Text = url
        if token is not None:
            window.custom_token_pb.Password = token
        window.install_custom_extension(None, None)

        self.assertIn("Extension settings saved", messages[-1][0])
        self.saved_message = messages[-1][0]
        return shown, config, [text for text, is_question in messages if is_question]

    def test_a_renewed_token_is_saved_for_the_url_the_updates_come_from(self):
        """Saved for the url in extension.json, it would never be sent."""
        self.store(url=OTHER_URL)

        shown, _config, questions = self.save(token="renewed-token")

        self.assertEqual(OTHER_URL, shown)
        self.assertEqual([], questions)
        self.assertEqual("renewed-token", self.stored().secret)
        self.assertEqual("https://git.example.com", self.stored().host)

    def test_saving_without_a_change_asks_nothing(self):
        """The url is the one the token is for already."""
        self.store(url=OTHER_URL)

        _shown, _config, questions = self.save()

        self.assertEqual([], questions)
        self.assertEqual("https://git.example.com", self.stored().host)

    def test_a_token_without_a_host_belongs_to_the_url_the_updates_come_from(self):
        """That is where pyRevit 7.2 sent it, whatever extension.json says."""
        self.store(url=None)

        _shown, _config, questions = self.save(
            url="https://third.example.net/org/tool.git", answer=False
        )

        self.assertEqual(1, len(questions))
        self.assertIn("https://git.example.com", questions[0])
        self.assertEqual("https://git.example.com", self.stored().host)

    def test_a_login_in_the_origin_is_not_shown_or_saved(self):
        """The url is written to the config file, which has no place for a secret."""
        for scheme in ("https", "HTTPS"):
            with self.subTest(scheme=scheme):
                shown, config, _questions = self.save(
                    origin=scheme + "://user:p@ss@git.example.com/org/tool.git"
                )

                self.assertEqual(OTHER_URL, shown)
                self.assertEqual(OTHER_URL, config.url)

    def test_a_login_in_a_typed_url_is_not_saved(self):
        """The scheme can be typed in capitals too."""
        _shown, config, _questions = self.save(
            url="HTTPS://user:pw@git.example.com/org/tool.git"
        )

        self.assertEqual(OTHER_URL, config.url)

    def test_a_changed_url_says_how_to_change_the_origin(self):
        """Saving the url does not touch the repository updates come from (#4624).

        A name or url in the command could mean something else to a shell, and the
        name can match another extension too.
        """
        self.store(url=OTHER_URL)

        self.save(url=SAVED_URL, answer=True)

        self.assertIn(OTHER_URL, self.saved_message)
        self.assertIn("MyTool.extension", self.saved_message)
        self.assertIn("pyrevit extensions origin <name> <url>", self.saved_message)

        self.save(url=OTHER_URL)

        self.assertNotIn("pyrevit extensions origin", self.saved_message)

    def test_the_origin_command_is_not_named_for_another_remote(self):
        """It would change a remote that the updates don't come from (#4624)."""
        self.store(url=OTHER_URL)

        self.save(url=SAVED_URL, answer=True, remote="upstream")

        self.assertIn(OTHER_URL, self.saved_message)
        self.assertIn('remote "upstream"', self.saved_message)
        self.assertNotIn("pyrevit extensions origin", self.saved_message)

    def test_a_url_that_was_not_read_from_the_repository_is_not_named(self):
        """The url in extension.json can be another one than updates use (#4624)."""
        self.store(url=SAVED_URL)

        self.save(origin=None, url=OTHER_URL, answer=True)

        self.assertIn("could not read", self.saved_message)
        self.assertNotIn(SAVED_URL, self.saved_message)
        self.assertNotIn("pyrevit extensions origin", self.saved_message)

    def test_a_token_can_be_cleared_whatever_the_origin_is(self):
        """The url field shows the origin, a folder or an SSH url too (#4624)."""
        for origin in ("D:/repos/tool", "ssh://git@git.example.com/org/tool.git"):
            with self.subTest(origin=origin):
                self.store()

                self.save(origin=origin, token="")

                self.assertIsNone(self.stored())

    def test_saving_an_unchanged_origin_leaves_its_token_alone(self):
        """A token can't be saved for a folder or an SSH url, but it can stay (#4631)."""
        for origin in ("D:/repos/tool", "ssh://git@git.example.com/org/tool.git"):
            for stored_for in (SAVED_URL, None):
                with self.subTest(origin=origin, stored_for=stored_for):
                    self.store(url=stored_for)
                    before = self.stored()

                    _shown, _config, questions = self.save(origin=origin)

                    self.assertEqual([], questions)
                    self.assertIn("settings saved", self.saved_message)
                    self.assertEqual(before.secret, self.stored().secret)
                    self.assertEqual(before.host, self.stored().host)

    def test_an_at_sign_after_the_host_is_not_a_login(self):
        """Cutting there would save the token for another host."""
        for url in (
            OTHER_URL + "?by=a@b.example",
            OTHER_URL + "#a@b",
            OTHER_URL + "/a@b",
        ):
            with self.subTest(url=url):
                _shown, config, _questions = self.save(url=url)

                self.assertEqual(url, config.url)
        _shown, config, _questions = self.save(
            url="https://git.example.com?by=a@b.example"
        )
        self.assertEqual("https://git.example.com?by=a@b.example", config.url)

    def test_adding_an_installed_extension_again_leaves_its_token_alone(self):
        """The token would be saved for the typed url, and the extension stays as it is."""
        self.store(url=SAVED_URL)
        messages = []
        install = MagicMock()
        manager = _functions(
            EXTENSION_MANAGER,
            ("ExtensionsWindow", "_may_store_token", "_store_token", "_without_login"),
            {
                "_ensure_path_registered": MagicMock(),
                "_repo_name_from_git_url": lambda _url: "MyTool",
                "call_reload": MagicMock(),
                "extpkgs": types.SimpleNamespace(install=install),
                "exts": MagicMock(),
                "forms": types.SimpleNamespace(
                    WPFWindow=object,
                    alert=lambda message, **_options: messages.append(message),
                ),
                "logger": MagicMock(),
                "re": re,
            },
        )
        extpackages = types.ModuleType("pyrevit.extensions.extpackages")
        extpackages.ExtensionPackage = lambda _info: types.SimpleNamespace(
            config_section_name=SECTION, is_installed="C:\\extensions\\MyTool.extension"
        )
        window_type = manager["ExtensionsWindow"]
        window = window_type.__new__(window_type)
        window._update_mode = False
        window.extpkgs_lb = types.SimpleNamespace(SelectedItem=None, SelectedItems=[])
        window.custom_ext_install_path_tb = types.SimpleNamespace(Text="C:\\extensions")
        window.custom_git_url_tb = types.SimpleNamespace(Text=OTHER_URL)
        window.custom_token_pb = types.SimpleNamespace(Password="another-token")
        window._refresh_extension_list = window.Close = MagicMock()

        with patch.dict(
            sys.modules,
            {
                "pyrevit.extensions": types.ModuleType("pyrevit.extensions"),
                "pyrevit.extensions.extpackages": extpackages,
            },
        ):
            window.install_custom_extension(None, None)

        self.assertEqual("secret-token", self.stored().secret)
        self.assertFalse(install.called)
        self.assertIn("already installed", messages[-1])

    def test_an_extension_without_a_repository_shows_the_url_it_names(self):
        """A copied folder has no origin to show."""
        shown, _config, _questions = self.save(origin=None)

        self.assertEqual(SAVED_URL, shown)


if __name__ == "__main__":
    unittest.main()
