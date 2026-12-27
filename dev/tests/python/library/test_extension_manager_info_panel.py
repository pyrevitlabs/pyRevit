"""Regression checks for #4400: the Extension Manager description, without Revit.

Drives the real ``ExtensionsWindow`` selection handlers against stand-in
controls. The stand-in Git URL box raises ``TextChanged`` on assignment, as the
WPF control does.
"""

import ast
from pathlib import Path
from types import SimpleNamespace
import unittest
from xml.etree import ElementTree

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitCore.extension/pyRevit.tab"
    / "pyRevit.panel/Extensions.smartbutton/extensions_ui.py"
)

DEFINITIONS = (
    "_repo_name_from_git_url",
    "_get_default_ext_dir",
    "ExtensionsWindow",
)

DESCRIPTION = "Tools for coordinating models."
GIT_URL = "https://github.com/example/pyExample.git"
TYPED_URL = "https://github.com/example/pyTyped.git"

SPACED_LABELS = (
    "ExtensionInfo.DevelopedByLink",
    "ExtensionInfo.InstallPathLink",
    "ExtensionInfo.RepositoryLink",
)
XML_SPACE = "{http://www.w3.org/XML/1998/namespace}space"
XAML_KEY = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"


class _Control(object):
    def __init__(self):
        self.Text = ""
        self.Content = ""
        self.Password = ""
        self.IsReadOnly = False


class _TextBox(_Control):
    def __init__(self, on_text_changed):
        self._on_text_changed = None
        super(_TextBox, self).__init__()
        self._on_text_changed = on_text_changed

    @property
    def Text(self):
        return self._text

    @Text.setter
    def Text(self, value):
        changed = value != getattr(self, "_text", "")
        self._text = value
        if changed and self._on_text_changed:
            self._on_text_changed(self, None)


def _load_window_class():
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    tree.body = [node for node in tree.body if getattr(node, "name", "") in DEFINITIONS]
    namespace = {
        "forms": SimpleNamespace(
            WPFWindow=object, WPF_COLLAPSED="Collapsed", WPF_VISIBLE="Visible"
        ),
        "framework": SimpleNamespace(Uri=str),
        "user_config": SimpleNamespace(
            get_thirdparty_ext_root_dirs=lambda **kwargs: ["C:\\extensions"]
        ),
        "_get_git_url": lambda ext_pkg: GIT_URL,
        "_read_stored_token": lambda section_name: ("", ""),
    }
    exec(compile(tree, str(SCRIPT), "exec"), namespace)
    return namespace["ExtensionsWindow"]


def _open_window():
    window_class = _load_window_class()

    class _Window(window_class):
        def __init__(self):
            self._update_mode = False
            self.extpkgs_lb = SimpleNamespace(SelectedItems=[], SelectedItem=None)
            for name in (
                "ext_name_l",
                "ext_desc_l",
                "ext_gitlink_t",
                "ext_gitlink_hl",
                "ext_author_t",
                "ext_author_nolink_t",
                "ext_authorlink_hl",
                "ext_repolink_t",
                "ext_repolink_hl",
                "ext_installpath_tb",
                "ext_dependencies_l",
                "ext_infostack",
                "ext_infopanel",
                "ext_toggle_b",
                "ext_remove_b",
                "ext_deselect_b",
                "install_custom_ext_b",
                "path_custom_ext_b",
                "custom_token_pb",
                "custom_token_tb",
                "custom_ext_install_path_tb",
            ):
                setattr(self, name, _Control())
            self.custom_git_url_tb = _TextBox(self.git_info_text_changed)

        def show_element(self, *elements):
            pass

        def hide_element(self, *elements):
            pass

        def get_locale_string(self, key):
            return key

        def select(self, *items):
            self.extpkgs_lb.SelectedItems = list(items)
            self.extpkgs_lb.SelectedItem = items[0] if items else None
            self.update_ext_info(None, None)

    return _Window()


def _package(installed="", builtin=False):
    return SimpleNamespace(
        Name="pyExample",
        Desciption=DESCRIPTION,
        Author="",
        AuthorProfile="",
        URL="",
        GitURL=GIT_URL,
        ext_pkg=SimpleNamespace(
            is_installed=installed,
            is_enabled=True,
            builtin=builtin,
            dependencies=[],
            config_section_name="pyExample.extension",
        ),
    )


@pytest.mark.regression
class SelectedExtensionDescriptionTests(unittest.TestCase):
    """Selecting a package must not replace its description with its Git URL."""

    def _assert_describes_package(self, window):
        self.assertEqual(DESCRIPTION, window.ext_desc_l.Text.strip())
        self.assertEqual(GIT_URL, window.ext_repolink_t.Text)
        self.assertEqual(GIT_URL, window.custom_git_url_tb.Text)

    def test_not_installed_extension_selected_first(self):
        window = _open_window()

        window.select(_package())

        self._assert_describes_package(window)

    def test_not_installed_extension_selected_after_clearing_selection(self):
        window = _open_window()
        window.select(_package())
        window.select()

        window.select(_package())

        self._assert_describes_package(window)

    def test_installed_extensions(self):
        for builtin in (True, False):
            with self.subTest(builtin=builtin):
                window = _open_window()

                window.select(_package(installed="C:\\ext", builtin=builtin))

                self._assert_describes_package(window)

    def test_typing_a_url_without_selection_previews_it(self):
        window = _open_window()
        window.select()

        window.custom_git_url_tb.Text = TYPED_URL

        self.assertEqual("pyTyped", window.ext_name_l.Content)
        self.assertEqual(TYPED_URL, window.ext_desc_l.Text.strip())


@pytest.mark.regression
class InfoLabelSpacingTests(unittest.TestCase):
    """XAML trims the space between a label and its value unless preserved."""

    def test_labels_keep_their_trailing_space(self):
        dictionaries = sorted(
            SCRIPT.parent.glob("ExtensionsWindow.ResourceDictionary.*.xaml")
        )
        self.assertTrue(dictionaries)
        for dictionary in dictionaries:
            for entry in ElementTree.parse(str(dictionary)).getroot():
                key = entry.get(XAML_KEY)
                if key not in SPACED_LABELS or entry.text.endswith(chr(0xFF1A)):
                    continue
                with self.subTest(dictionary=dictionary.name, key=key):
                    self.assertTrue(entry.text.endswith(": "))
                    self.assertEqual("preserve", entry.get(XML_SPACE))


if __name__ == "__main__":
    unittest.main()
