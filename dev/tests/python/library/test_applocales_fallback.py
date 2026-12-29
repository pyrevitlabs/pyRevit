"""Locale resolution shared by every localized lookup (backlog PB-171, PB-172).

With no Region Settings choice, ``applocales.get_locale_string`` and
``forms.base._resolve_xaml_source`` used English while
``get_locale_string_from_xaml`` used the Revit language, so one script mixed
languages. All of them now follow ``get_current_applocale``: user_locale,
then the Revit language, then English, over every code of that locale.
"""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

import ast
import importlib.util
import os
from pathlib import Path
import shutil
import sys
import tempfile
from types import ModuleType, SimpleNamespace
import unittest
from unittest import mock

import pytest


REPO = Path(__file__).resolve().parents[4]
APPLOCALES = REPO / "pyrevitlib" / "pyrevit" / "coreutils" / "applocales.py"
FORMS_BASE = REPO / "pyrevitlib" / "pyrevit" / "forms" / "base.py"
PARAMS2PARAM = (
    REPO
    / "extensions/pyRevitTools.extension/pyRevit.tab"
    / "Modify.panel/edit3.stack/Edit.pulldown"
    / "ParametersValuesToParameter.pushbutton"
)

_LANGUAGE_NAMES = (
    "English_USA",
    "English_GB",
    "German",
    "Spanish",
    "French",
    "Italian",
    "Dutch",
    "Chinese_Simplified",
    "Chinese_Traditional",
    "Japanese",
    "Korean",
    "Russian",
    "Czech",
    "Polish",
    "Hungarian",
    "Brazilian_Portuguese",
    "Unknown",
)


class _LanguageType(object):
    def __init__(self, name):
        self.name = name

    def __str__(self):
        return self.name


for _name in _LANGUAGE_NAMES:
    setattr(_LanguageType, _name, _LanguageType(_name))


def _load_applocales(user_locale, host_language):
    pyrevit = ModuleType("pyrevit")
    pyrevit.__path__ = []
    pyrevit.HOST_APP = SimpleNamespace(language=host_language)
    api = ModuleType("pyrevit.api")
    api.ApplicationServices = SimpleNamespace(LanguageType=_LanguageType)
    userconfig = ModuleType("pyrevit.userconfig")
    userconfig.user_config = SimpleNamespace(user_locale=user_locale)
    modules = {
        "pyrevit": pyrevit,
        "pyrevit.api": api,
        "pyrevit.userconfig": userconfig,
    }
    with mock.patch.dict(sys.modules, modules):
        spec = importlib.util.spec_from_file_location(
            "applocales_under_test", APPLOCALES
        )
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
    return module


def _load_resolve_xaml_source(applocales, command_path):
    tree = ast.parse(FORMS_BASE.read_text(encoding="utf-8"))
    tree.body = [
        node
        for node in tree.body
        if getattr(node, "name", None) == "_resolve_xaml_source"
    ]
    scope = {
        "os": os,
        "op": os.path,
        "applocales": applocales,
        "EXEC_PARAMS": SimpleNamespace(command_path=command_path),
    }
    exec(compile(tree, str(FORMS_BASE), "exec"), scope)
    return scope["_resolve_xaml_source"]


@pytest.mark.regression
class CurrentLocaleTests(unittest.TestCase):
    """``get_current_applocale``: user_locale, then Revit language, then English."""

    def test_revit_language_is_used_without_user_locale(self):
        """PB-172: German Revit with no Region Settings choice resolves German."""
        applocales = _load_applocales("", _LanguageType.German)
        self.assertEqual("de_de", applocales.get_current_applocale().locale_code)

    def test_user_locale_wins_over_revit_language(self):
        applocales = _load_applocales("fr_fr", _LanguageType.German)
        self.assertEqual("fr_fr", applocales.get_current_applocale().locale_code)

    def test_unknown_user_locale_falls_to_revit_language(self):
        applocales = _load_applocales("xx_xx", _LanguageType.German)
        self.assertEqual("de_de", applocales.get_current_applocale().locale_code)

    def test_english_without_user_locale_or_known_revit_language(self):
        """Outside Revit the host language is None; the result is never None."""
        for host_language in (None, _LanguageType.Unknown):
            applocales = _load_applocales("", host_language)
            self.assertIs(applocales.DEFAULT_LOCALE, applocales.get_current_applocale())

    def test_locale_codes_list_every_code_then_english_once(self):
        applocales = _load_applocales("pt_br", _LanguageType.German)
        self.assertEqual(
            [
                "pt_br",
                "portuguese_brazil",
                "brazilian",
                "portuguese",
                "pt_pt",
                "en_us",
                "english",
            ],
            applocales.get_locale_codes(),
        )
        applocales = _load_applocales("en_us", None)
        self.assertEqual(["en_us", "english"], applocales.get_locale_codes())


@pytest.mark.regression
class LookupAgreementTests(unittest.TestCase):
    """PB-172: dict strings, XAML strings and window dictionaries agree."""

    def setUp(self):
        self.folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.folder, True)
        self.applocales = _load_applocales("", _LanguageType.German)

    def _write_dictionary(self, name, text):
        (self.folder / name).write_text(
            '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"'
            ' xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"'
            ' xmlns:system="clr-namespace:System;assembly=mscorlib">'
            '<system:String x:Key="Title">{}</system:String>'
            "</ResourceDictionary>".format(text),
            encoding="utf-8",
        )

    def test_dict_string_follows_revit_language(self):
        self.assertEqual(
            "Hallo",
            self.applocales.get_locale_string({"en_us": "Hello", "de_de": "Hallo"}),
        )
        self.assertEqual(
            "Hello",
            self.applocales.get_locale_string({"en_us": "Hello", "fr_fr": "Salut"}),
        )

    def test_window_dictionary_matches_xaml_string(self):
        (self.folder / "ui.xaml").write_text("<Window/>", encoding="utf-8")
        self._write_dictionary("ui.ResourceDictionary.en_us.xaml", "Title")
        self._write_dictionary("ui.ResourceDictionary.de_de.xaml", "Titel")
        resolve = _load_resolve_xaml_source(self.applocales, str(self.folder))

        xaml_path, resources = resolve("ui.xaml")

        self.assertEqual(self.folder / "ui.xaml", Path(xaml_path))
        self.assertEqual("ui.ResourceDictionary.de_de.xaml", Path(resources).name)
        self.assertEqual(
            "Titel",
            self.applocales.get_locale_string_from_xaml(
                str(self.folder / "ui.xaml"), "Title"
            ),
        )

    def test_full_replacement_follows_revit_language(self):
        for name in ("ui.xaml", "ui.en_us.xaml", "ui.german.xaml"):
            (self.folder / name).write_text("<Window/>", encoding="utf-8")
        resolve = _load_resolve_xaml_source(self.applocales, str(self.folder))

        self.assertEqual(("ui.german.xaml", None), _names(resolve("ui.xaml")))

    def test_other_codes_of_the_locale_match(self):
        """A dictionary named with any code of the locale is found, not only the first."""
        applocales = _load_applocales("pt_br", None)
        self._write_dictionary("ui.ResourceDictionary.en_us.xaml", "Title")
        self._write_dictionary("ui.ResourceDictionary.portuguese.xaml", "Título")

        self.assertEqual(
            "ui.ResourceDictionary.portuguese.xaml",
            Path(applocales.find_locale_file(str(self.folder / "ui.xaml"))).name,
        )

    def test_no_localized_file_returns_none(self):
        self.assertIsNone(
            self.applocales.find_locale_file(str(self.folder / "ui.xaml"))
        )


@pytest.mark.regression
class Params2ParamLocaleFileTests(unittest.TestCase):
    """PB-171: Params2Param ships its Brazilian Portuguese strings as pt_br."""

    def test_brazilian_portuguese_dictionary_is_found(self):
        applocales = _load_applocales("pt_br", None)
        found = applocales.find_locale_file(str(PARAMS2PARAM / "ui.xaml"))
        self.assertEqual("ui.ResourceDictionary.pt_br.xaml", Path(found).name)

    def test_no_dictionary_uses_an_unknown_locale_code(self):
        known = set()
        for applocale in _load_applocales("", None).APP_LOCALES:
            known.update(applocale.locale_codes)
        unknown = sorted(
            str(path.relative_to(REPO))
            for path in (REPO / "extensions").rglob("*.ResourceDictionary.*.xaml")
            if path.name.rsplit(".", 2)[-2] not in known
        )
        self.assertEqual([], unknown)


class XamlStringCacheTests(unittest.TestCase):
    """``get_locale_string_from_xaml`` parses each dictionary once, not per lookup."""

    def setUp(self):
        self.folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.folder, True)
        self.applocales = _load_applocales("", _LanguageType.German)
        self.base = str(self.folder / "ui.xaml")

    def _write_dictionary(self, name, strings):
        entries = "".join(
            '<system:String x:Key="{}">{}</system:String>'.format(key, text)
            for key, text in strings.items()
        )
        (self.folder / name).write_text(
            '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"'
            ' xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"'
            ' xmlns:system="clr-namespace:System;assembly=mscorlib">'
            "{}</ResourceDictionary>".format(entries),
            encoding="utf-8",
        )

    def _count_parses(self):
        parse = self.applocales.ET.parse
        counter = mock.patch.object(self.applocales.ET, "parse", side_effect=parse)
        self.addCleanup(counter.stop)
        return counter.start()

    def test_each_file_is_parsed_once_for_many_lookups(self):
        self._write_dictionary("ui.ResourceDictionary.de_de.xaml", {"A": "a", "B": "b"})
        parses = self._count_parses()

        for _ in range(5):
            self.assertEqual(
                "a", self.applocales.get_locale_string_from_xaml(self.base, "A")
            )
            self.assertEqual(
                "b", self.applocales.get_locale_string_from_xaml(self.base, "B")
            )

        self.assertEqual(1, parses.call_count)

    def test_missing_key_falls_to_english_without_reparsing(self):
        self._write_dictionary("ui.ResourceDictionary.de_de.xaml", {"A": "a"})
        self._write_dictionary(
            "ui.ResourceDictionary.en_us.xaml", {"A": "A", "B": "Bee"}
        )
        parses = self._count_parses()

        for _ in range(3):
            self.assertEqual(
                "Bee", self.applocales.get_locale_string_from_xaml(self.base, "B")
            )
        self.assertEqual(
            "Z", self.applocales.get_locale_string_from_xaml(self.base, "Z")
        )

        self.assertEqual(2, parses.call_count)

    def test_edited_file_is_read_again(self):
        path = self.folder / "ui.ResourceDictionary.de_de.xaml"
        self._write_dictionary(path.name, {"A": "alt"})
        self.assertEqual(
            "alt", self.applocales.get_locale_string_from_xaml(self.base, "A")
        )

        self._write_dictionary(path.name, {"A": "neu"})
        later = path.stat().st_mtime + 5
        os.utime(path, (later, later))

        self.assertEqual(
            "neu", self.applocales.get_locale_string_from_xaml(self.base, "A")
        )

    def test_unreadable_file_is_retried_on_the_next_lookup(self):
        self._write_dictionary("ui.ResourceDictionary.de_de.xaml", {"A": "a"})
        parse = self.applocales.ET.parse
        failing = mock.patch.object(
            self.applocales.ET, "parse", side_effect=OSError(24, "too many open files")
        )
        with failing:
            self.assertEqual(
                "A", self.applocales.get_locale_string_from_xaml(self.base, "A")
            )
        with mock.patch.object(self.applocales.ET, "parse", side_effect=parse):
            self.assertEqual(
                "a", self.applocales.get_locale_string_from_xaml(self.base, "A")
            )

    def test_broken_dictionary_returns_the_key_and_is_parsed_once(self):
        (self.folder / "ui.ResourceDictionary.de_de.xaml").write_text(
            "<oops", encoding="utf-8"
        )
        parses = self._count_parses()

        for _ in range(3):
            self.assertEqual(
                "A", self.applocales.get_locale_string_from_xaml(self.base, "A")
            )

        self.assertEqual(1, parses.call_count)

    def test_first_duplicate_key_wins_and_empty_text_counts_as_missing(self):
        (self.folder / "ui.ResourceDictionary.de_de.xaml").write_text(
            '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"'
            ' xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"'
            ' xmlns:system="clr-namespace:System;assembly=mscorlib">'
            '<system:String x:Key="A">first</system:String>'
            '<system:String x:Key="A">second</system:String>'
            '<system:String x:Key="Empty"></system:String>'
            "</ResourceDictionary>",
            encoding="utf-8",
        )
        self._write_dictionary("ui.ResourceDictionary.en_us.xaml", {"Empty": "English"})

        self.assertEqual(
            "first", self.applocales.get_locale_string_from_xaml(self.base, "A")
        )
        self.assertEqual(
            "English", self.applocales.get_locale_string_from_xaml(self.base, "Empty")
        )


def _names(resolved):
    path, resources = resolved
    return Path(path).name, Path(resources).name if resources is not None else None


if __name__ == "__main__":
    unittest.main()
