using System;
using System.Collections.Generic;
using System.Linq;

namespace pyRevitExtensionParser
{
    /// <summary>
    /// Locale codes of the ribbon titles, tooltips and help URLs the parser reads.
    /// </summary>
    /// <remarks>
    /// Invariant: <see cref="Locales"/> mirrors <c>pyrevit.coreutils.applocales.APP_LOCALES</c>
    /// (same locales, same code lists, same order), so a bundle key reaches the ribbon exactly
    /// when it reaches script strings. <c>LocaleSupportParityTests</c> compares the two.
    /// </remarks>
    internal static class LocaleSupport
    {
        internal const string EnglishLocale = "en_us";

        private static readonly Dictionary<string, string> RevitLanguageLocales =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["English_USA"] = "en_us",
                ["English_GB"] = "en_gb",
                ["German"] = "de_de",
                ["Spanish"] = "es_es",
                ["French"] = "fr_fr",
                ["Italian"] = "it_it",
                ["Dutch"] = "nl_nl",
                ["Chinese_Simplified"] = "chinese_s",
                ["Chinese_Traditional"] = "chinese_t",
                ["Japanese"] = "ja",
                ["Korean"] = "ko",
                ["Russian"] = "ru",
                ["Czech"] = "cs",
                ["Polish"] = "pl",
                ["Hungarian"] = "hu",
                ["Brazilian_Portuguese"] = "pt_br",
            };

        internal static readonly string[][] Locales =
        {
            new[] { "en_us", "english" },
            new[] { "de_de", "german" },
            new[] { "es_es", "spanish" },
            new[] { "fr_fr", "french" },
            new[] { "it_it", "italian" },
            new[] { "nl_nl", "nl_be", "dutch" },
            new[] { "chinese_s", "chinese" },
            new[] { "chinese_t", "chinese" },
            new[] { "ja", "japanese" },
            new[] { "ko", "korean" },
            new[] { "ru", "russian" },
            new[] { "cs", "czech" },
            new[] { "pl", "polish" },
            new[] { "hu", "hungarian" },
            new[] { "pt_br", "portuguese_brazil", "brazilian", "portuguese", "pt_pt" },
            new[] { "en_gb" },
            new[] { "bg", "bulgarian" },
            new[] { "fa", "farsi", "persian" },
            new[] { "ar", "arabic" },
            new[] { "uk", "ukrainian" },
            new[] { "vi", "vietnamese" },
        };

        private static readonly Dictionary<string, string[]> LocaleGroups =
            Locales.ToDictionary(codes => codes[0], StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, string> LocaleAliases = BuildLocaleAliases();

        private static readonly Dictionary<string, List<(string Locale, int Position)>> LocalesOfCode =
            BuildLocalesOfCode();

        internal static bool IsSupportedLocale(string localeKey)
        {
            if (string.IsNullOrEmpty(localeKey))
                return false;

            return LocaleAliases.ContainsKey(localeKey);
        }

        /// <summary>
        /// Returns the locale a code selects: the first locale of <see cref="Locales"/> that lists
        /// it, as <c>applocales.get_applocale_by_local_code</c> does, or null for an unknown code.
        /// </summary>
        internal static string NormalizeLocaleKey(string localeKey)
        {
            if (string.IsNullOrEmpty(localeKey))
                return null;

            return LocaleAliases.TryGetValue(localeKey, out var canonical)
                ? canonical
                : null;
        }

        /// <summary>
        /// Files a value given under <paramref name="localeKey"/> under every locale that lists
        /// the code, keyed by that locale's canonical code: <c>chinese</c> fills both
        /// <c>chinese_s</c> and <c>chinese_t</c>. When several codes of one locale are given, the
        /// one earlier in its code list wins whatever the order they come in, matching the order
        /// the Python lookups try them in.
        /// </summary>
        /// <param name="target">Values by canonical locale code.</param>
        /// <param name="positions">Position, in its locale's code list, of the code each value of
        /// <paramref name="target"/> came from. Share one instance per target.</param>
        /// <returns>False for an unknown code, which is then ignored.</returns>
        internal static bool AddLocalizedValue(
            Dictionary<string, string> target,
            Dictionary<string, int> positions,
            string localeKey,
            string value)
        {
            if (string.IsNullOrEmpty(localeKey) || !LocalesOfCode.TryGetValue(localeKey, out var locales))
                return false;

            foreach (var (locale, position) in locales)
            {
                if (positions.TryGetValue(locale, out var current) && current < position)
                    continue;

                target[locale] = value;
                positions[locale] = position;
            }

            return true;
        }

        internal static Dictionary<string, string> NormalizeLocaleDict(Dictionary<string, string> localizedValues)
        {
            if (localizedValues == null || localizedValues.Count == 0)
                return localizedValues;

            var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in localizedValues)
                AddLocalizedValue(normalized, positions, kvp.Key, kvp.Value);

            return normalized.Count > 0 ? normalized : null;
        }

        internal static IEnumerable<string> GetLocaleSearchOrder(string preferredLocale, string defaultLocale)
        {
            var order = new List<string>();
            AddLocaleCandidates(order, preferredLocale);

            if (!string.Equals(preferredLocale, defaultLocale, StringComparison.OrdinalIgnoreCase))
                AddLocaleCandidates(order, defaultLocale);

            AddLocaleCandidates(order, EnglishLocale);
            return order;
        }

        internal static string FromRevitLanguage(string revitLanguageName)
        {
            if (string.IsNullOrEmpty(revitLanguageName))
                return null;

            return RevitLanguageLocales.TryGetValue(revitLanguageName, out var locale)
                ? locale
                : null;
        }

        internal static string ResolveLocale(string userLocale, string hostLocale)
        {
            if (!string.IsNullOrEmpty(userLocale))
                return userLocale;
            if (!string.IsNullOrEmpty(hostLocale))
                return hostLocale;
            return EnglishLocale;
        }

        private static Dictionary<string, string> BuildLocaleAliases()
        {
            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var codes in Locales)
            {
                foreach (var code in codes)
                {
                    if (!aliases.ContainsKey(code))
                        aliases[code] = codes[0];
                }
            }

            return aliases;
        }

        private static Dictionary<string, List<(string Locale, int Position)>> BuildLocalesOfCode()
        {
            var localesOfCode = new Dictionary<string, List<(string Locale, int Position)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var codes in Locales)
            {
                for (var position = 0; position < codes.Length; position++)
                {
                    if (!localesOfCode.TryGetValue(codes[position], out var locales))
                        localesOfCode[codes[position]] = locales = new List<(string Locale, int Position)>();
                    locales.Add((codes[0], position));
                }
            }

            return localesOfCode;
        }

        private static void AddLocaleCandidates(List<string> output, string localeOrAlias)
        {
            if (string.IsNullOrEmpty(localeOrAlias))
                return;

            var canonical = NormalizeLocaleKey(localeOrAlias) ?? localeOrAlias.ToLowerInvariant();
            if (!LocaleGroups.TryGetValue(canonical, out var candidates))
                candidates = new[] { canonical };

            foreach (var candidate in candidates.Select(x => x.ToLowerInvariant()))
            {
                if (!output.Contains(candidate))
                    output.Add(candidate);
            }
        }
    }
}
