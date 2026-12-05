using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using pyRevit.Tests.TestSupport;

namespace pyRevitExtensionParser.Tests
{
    /// <summary>
    /// Keeps the parser's locale table equal to <c>pyrevit.coreutils.applocales.APP_LOCALES</c>.
    /// The two drifted apart before (backlog PB-173, PB-174): bundle keys such as <c>portuguese</c>,
    /// <c>chinese</c> or <c>nl_be</c> reached script strings but not the ribbon.
    /// </summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Unit")]
    [Category("Regression")]
    public class LocaleSupportParityTests
    {
        private static readonly Regex AppLocaleCall = new Regex(
            @"AppLocale\((?<args>[^()]*locale_codes=[^()]*)\)", RegexOptions.Singleline);

        private static readonly Regex LocaleCodes = new Regex(@"locale_codes=\[(?<codes>[^\]]*)\]");

        private static readonly Regex QuotedCode = new Regex("\"(?<code>[^\"]+)\"");

        private static readonly Regex RevitLanguageType = new Regex(
            @"lang_type=ApplicationServices\.LanguageType\.(?<type>\w+)");

        private sealed class PythonLocale
        {
            public string? RevitLanguage;
            public string[] Codes = new string[0];
        }

        /// <summary>Same locales, code lists and order as APP_LOCALES.</summary>
        [Test]
        public void Locales_MatchPythonAppLocales()
        {
            var pythonLocales = ReadPythonLocales();

            Assert.That(pythonLocales, Has.Count.GreaterThanOrEqualTo(20), "applocales.py was not parsed");
            Assert.That(LocaleSupport.Locales, Is.EqualTo(pythonLocales.Select(l => l.Codes).ToArray()));
        }

        /// <summary>A code selects the first locale listing it, as get_applocale_by_local_code does.</summary>
        [Test]
        public void NormalizeLocaleKey_SelectsFirstPythonLocaleListingTheCode()
        {
            var pythonLocales = ReadPythonLocales();

            foreach (var code in pythonLocales.SelectMany(l => l.Codes).Distinct())
            {
                var expected = pythonLocales.First(l => l.Codes.Contains(code)).Codes[0];
                Assert.That(LocaleSupport.NormalizeLocaleKey(code), Is.EqualTo(expected), code);
            }
        }

        /// <summary>Each Revit language maps to the locale Python gives that LanguageType.</summary>
        [Test]
        public void FromRevitLanguage_MatchesPythonLanguageTypes()
        {
            var revitLocales = ReadPythonLocales().Where(l => l.RevitLanguage != null).ToList();

            Assert.That(revitLocales, Is.Not.Empty);
            foreach (var locale in revitLocales)
                Assert.That(LocaleSupport.FromRevitLanguage(locale.RevitLanguage), Is.EqualTo(locale.Codes[0]), locale.RevitLanguage);
        }

        private static List<PythonLocale> ReadPythonLocales()
        {
            var path = Path.Combine(RepositoryPaths.Root, "pyrevitlib", "pyrevit", "coreutils", "applocales.py");
            var source = File.ReadAllText(path);

            return AppLocaleCall.Matches(source)
                .Cast<Match>()
                .Select(call => call.Groups["args"].Value)
                .Select(args => new PythonLocale
                {
                    RevitLanguage = RevitLanguageType.Match(args) is { Success: true } type
                        ? type.Groups["type"].Value
                        : null,
                    Codes = QuotedCode.Matches(LocaleCodes.Match(args).Groups["codes"].Value)
                        .Cast<Match>()
                        .Select(code => code.Groups["code"].Value)
                        .ToArray(),
                })
                .ToList();
        }
    }
}
