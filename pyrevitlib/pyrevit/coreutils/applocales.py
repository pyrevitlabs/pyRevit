# -*- coding: utf-8 -*-
"""Provide conversion services between python.locale and host languages."""

# https://www.science.co.il/language/Locale-codes.php
import os
import xml.etree.ElementTree as ET

from pyrevit import HOST_APP
from pyrevit.api import ApplicationServices
from pyrevit.userconfig import user_config


DEFAULT_LANG_DIR = "LTR"
_XAML_STRING_TAG = "{clr-namespace:System;assembly=mscorlib}String"
_XAML_KEY_ATTRIBUTE = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"

_xaml_strings = {}


class AppLocale(object):
    """Type representing a language option."""

    def __init__(
        self, lang_type, locale_codes, lang_name=None, lang_dir=DEFAULT_LANG_DIR
    ):
        if isinstance(lang_type, ApplicationServices.LanguageType):
            self.lang_type = lang_type
        elif isinstance(lang_type, str):
            self.lang_type = lang_type
        self.lang_name = lang_name
        self.lang_dir = lang_dir
        self.locale_codes = locale_codes
        if self.locale_codes:
            self.locale_code = self.locale_codes[0]

    def __str__(self):
        if self.lang_name:
            return "%s / %s (%s)" % (
                self.lang_name,
                str(self.lang_type),
                self.locale_code,
            )
        else:
            return "%s (%s)" % (str(self.lang_type), self.locale_code)

    def __repr__(self):
        return str(self)


DEFAULT_LOCALE = AppLocale(
    lang_type=ApplicationServices.LanguageType.English_USA,
    lang_name="English USA",
    locale_codes=["en_us", "english"],
)

APP_LOCALES = [
    DEFAULT_LOCALE,
    AppLocale(
        lang_type=ApplicationServices.LanguageType.German,
        lang_name="Deutsch",
        locale_codes=["de_de", "german"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Spanish,
        lang_name="español",
        locale_codes=["es_es", "spanish"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.French,
        lang_name="français",
        locale_codes=["fr_fr", "french"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Italian,
        lang_name="italiano",
        locale_codes=["it_it", "italian"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Dutch,
        lang_name="Nederlands",
        locale_codes=["nl_nl", "nl_be", "dutch"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Chinese_Simplified,
        lang_name="简体中文",
        locale_codes=["chinese_s", "chinese"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Chinese_Traditional,
        lang_name="繁體中文",
        locale_codes=["chinese_t", "chinese"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Japanese,
        lang_name="日本語",
        locale_codes=["ja", "japanese"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Korean,
        lang_name="한국어",
        locale_codes=["ko", "korean"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Russian,
        lang_name="Русский",
        locale_codes=["ru", "russian"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Czech,
        lang_name="Čeština",
        locale_codes=["cs", "czech"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Polish,
        lang_name="Polski",
        locale_codes=["pl", "polish"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Hungarian,
        lang_name="Magyar",
        locale_codes=["hu", "hungarian"],
    ),
    AppLocale(
        lang_type=ApplicationServices.LanguageType.Brazilian_Portuguese,
        lang_name="Português do Brasil",
        locale_codes=["pt_br", "portuguese_brazil", "brazilian", "portuguese", "pt_pt"],
    ),
]

APP_LOCALES.append(
    AppLocale(
        lang_type=ApplicationServices.LanguageType.English_GB,
        lang_name="English Great Britain",
        locale_codes=["en_gb"],
    )
)

# add custom languages provided by this module
APP_LOCALES.append(
    AppLocale(
        lang_type="Bulgarian", lang_name="Български", locale_codes=["bg", "bulgarian"]
    )
)
APP_LOCALES.append(
    AppLocale(
        lang_type="Farsi",
        locale_codes=["fa", "farsi", "persian"],
        lang_name="فارسی",
        lang_dir="RTL",
    )
)
APP_LOCALES.append(
    AppLocale(
        lang_type="Arabic",
        locale_codes=["ar", "arabic"],
        lang_name="العربیه",
        lang_dir="RTL",
    )
)
APP_LOCALES.append(
    AppLocale(
        lang_type="Ukrainian", locale_codes=["uk", "ukrainian"], lang_name="Українська"
    )
)
APP_LOCALES.append(
    AppLocale(
        lang_type="Vietnamese",
        locale_codes=["vi", "vietnamese"],
        lang_name="Tiếng Việt",
    )
)


def get_applocale_by_local_code(locale_code):
    """Return application locale by locale code.

    Matching is case-insensitive, like the C# loader's, so a preference
    such as ``VI`` selects the same locale for script strings and the ribbon.

    Args:
        locale_code (str): locale code

    Returns:
        (AppLocale): application locale, or None if the code is empty or unknown
    """
    if not locale_code:
        return None
    normalized_code = locale_code.lower()
    for applocale in APP_LOCALES:
        if normalized_code in applocale.locale_codes:
            return applocale


def get_applocale_by_lang_type(lang_type):
    """Return application locale by language type.

    Args:
        lang_type (ApplicationServices.LanguageType | str): language type

    Returns:
        (AppLocale): application locale
    """
    for applocale in APP_LOCALES:
        if lang_type == applocale.lang_type:
            return applocale


def get_applocale_by_lang_name(lang_name):
    """Return application locale by language name.

    Args:
        lang_name (str): language name

    Returns:
        (AppLocale): application locale
    """
    for applocale in APP_LOCALES:
        if lang_name in {applocale.lang_name, str(applocale.lang_type)}:
            return applocale


def get_current_applocale():
    """Return the locale pyRevit shows its interface in.

    Resolution order: the Region Settings choice (``user_config.user_locale``)
    when it names a known locale, then the language of the running Revit,
    then English.

    Invariant:
        Every localized lookup (``get_locale_string``,
        ``get_locale_string_from_xaml``, ``find_locale_file``, the WPF
        resource dictionaries of ``pyrevit.forms`` and the ribbon titles of
        the C# extension parser) follows this order, so one script never
        mixes languages.

    Returns:
        (AppLocale): current locale, never None
    """
    applocale = None
    if user_config.user_locale:
        applocale = get_applocale_by_local_code(user_config.user_locale)
    return applocale or get_host_applocale() or DEFAULT_LOCALE


def get_host_applocale():
    """Return host application locale.

    Returns:
        (AppLocale): host application locale, or None outside Revit or for a
            Revit language pyRevit does not know
    """
    return get_applocale_by_lang_type(HOST_APP.language)


def get_locale_codes():
    """Return the locale codes a localized lookup tries, in order.

    These are all codes of ``get_current_applocale()`` (e.g. ``pt_br``,
    ``portuguese_brazil``, ...) followed by the English codes, without
    duplicates.

    Returns:
        (list[str]): locale codes, most preferred first
    """
    codes = []
    for code in get_current_applocale().locale_codes + DEFAULT_LOCALE.locale_codes:
        if code not in codes:
            codes.append(code)
    return codes


def find_locale_file(xaml_path, infix="ResourceDictionary"):
    """Return the localized companion file of a XAML file.

    Looks for ``<name>.<infix>.<code>.xaml`` next to ``xaml_path`` for each
    code of ``get_locale_codes()`` and returns the first that exists. With
    an empty ``infix`` it looks for full replacements, ``<name>.<code>.xaml``.

    Args:
        xaml_path (str): path to the base XAML file, e.g. ``.../ui.xaml``.
        infix (str): part between the name and the locale code.

    Returns:
        (str | None): path of the localized file, or None if there is none
    """
    base = os.path.splitext(xaml_path)[0]
    if infix:
        base = "{}.{}".format(base, infix)
    for code in get_locale_codes():
        path = "{}.{}.xaml".format(base, code)
        if os.path.isfile(path):
            return path
    return None


def get_locale_string(string_dict):
    """Returns the string for the current locale from a dict of translations.

    Tries the codes of ``get_locale_codes()`` in order, so the Region
    Settings choice wins, then the Revit language, then English.

    Args:
        string_dict (dict[str, str]): dict of strings in various locales

    Returns:
        (str): string in correct locale

    Examples:
        ```python
        data = {"en_us":"Hello", "chinese_s":"你好"}
        from pyrevit.coreutils import applocales
        # assuming running Revit is Chinese and no Region Settings choice
        applocales.get_locale_string(data)
        ```
        "你好"
    """
    for locale_code in get_locale_codes():
        if locale_code in string_dict:
            return string_dict[locale_code]


def _read_xaml_strings(filepath):
    """Return the ``x:Key`` to text map of a resource dictionary file.

    The file is parsed once and reused until its modification time changes.
    A malformed file yields an empty map, cached the same way, so a broken
    dictionary is not parsed again on every lookup. A file that cannot be
    read, or is missing, yields an empty map that is not cached, so the next
    lookup tries again.
    """
    try:
        stamp = os.path.getmtime(filepath)
    except OSError:
        return {}
    cached = _xaml_strings.get(filepath)
    if cached is not None and cached[0] == stamp:
        return cached[1]
    strings = {}
    try:
        for elem in ET.parse(filepath).getroot().iter(_XAML_STRING_TAG):
            strings.setdefault(elem.get(_XAML_KEY_ATTRIBUTE), elem.text)
    except (IOError, OSError):
        return {}
    except Exception:
        strings = {}
    _xaml_strings[filepath] = (stamp, strings)
    return strings


def get_locale_string_from_xaml(xaml_base_path, key):
    """Get a localized string from a XAML resource dictionary file.

    Derives the resource dictionary path from ``xaml_base_path`` by replacing
    the ``.xaml`` extension with ``.ResourceDictionary.{locale}.xaml``.
    Tries all locale codes of the current locale, then falls back to the
    default (English) locale. Returns ``key`` unchanged when no match is found.

    Note:
        Each resource dictionary is parsed once per process and kept in memory
        until the file's modification time changes, so repeated lookups cost a
        file stat and a dictionary access.

    Args:
        xaml_base_path (str): Path to the base XAML file, e.g. from
            ``script.get_bundle_file("MyForm.xaml")``.
        key (str): Resource key to look up.

    Returns:
        (str): Localized string, or ``key`` as the final fallback.

    Examples:
        ```python
        from pyrevit import script
        from pyrevit.coreutils import applocales
        xaml = script.get_bundle_file("MyForm.xaml")
        title = applocales.get_locale_string_from_xaml(xaml, "WindowTitle")
        ```
    """
    base = os.path.splitext(xaml_base_path)[0]
    locale = get_current_applocale()

    for code in locale.locale_codes:
        path = "{}.ResourceDictionary.{}.xaml".format(base, code)
        if os.path.isfile(path):
            result = _read_xaml_strings(path).get(key)
            if result is not None:
                return result
            break  # right locale file found but key missing — fall to English

    if locale is not DEFAULT_LOCALE:
        for code in DEFAULT_LOCALE.locale_codes:
            path = "{}.ResourceDictionary.{}.xaml".format(base, code)
            if os.path.isfile(path):
                result = _read_xaml_strings(path).get(key)
                if result is not None:
                    return result
                break

    return key
