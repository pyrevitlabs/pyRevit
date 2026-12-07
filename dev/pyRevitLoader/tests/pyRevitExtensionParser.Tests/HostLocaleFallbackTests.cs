using System.IO;
using System.Linq;
using NUnit.Framework;
using pyRevitLoader.Tests.TestSupport;

namespace pyRevitExtensionParser.Tests
{
    /// <summary>
    /// Regression coverage for backlog PB-172: with no user_locale the ribbon used English while
    /// pyRevit's Python lookups used the Revit language. Both now resolve user_locale, then the
    /// Revit language, then en_us. Also PB-173: the parser filed <c>portuguese</c> and <c>pt_pt</c>
    /// under a separate pt_pt locale, while Python and the docs treat them as pt_br codes. And
    /// PB-174: the shared <c>chinese</c> code reached only chinese_s, and <c>nl_be</c> was not a
    /// Dutch code.
    /// </summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Integration")]
    [Category("Regression")]
    public class HostLocaleFallbackTests : TempFileTestBase
    {
        private const string ButtonName = "Probe";
        private const string GermanTitleScript = "__title__ = {\"en_us\": \"Doors\", \"de_de\": \"Tueren\"}\n";

        private string? _previousLocale;

        /// <summary>Remembers the static locale so other fixtures are not affected.</summary>
        [SetUp]
        public void RememberLocale()
        {
            _previousLocale = ExtensionParser.DefaultLocale;
        }

        /// <summary>Restores the static locale and clears the host language.</summary>
        [TearDown]
        public void RestoreLocale()
        {
            ExtensionParser.SetHostLanguage(null);
            ExtensionParser.DefaultLocale = _previousLocale;
        }

        /// <summary>German Revit with no user_locale shows German ribbon titles.</summary>
        [Test]
        public void DefaultLocale_NoUserLocale_UsesRevitLanguage()
        {
            ExtensionParser.SetHostLanguage("German");
            WriteUserLocale("");
            LoadLocaleFromConfig();

            Assert.That(ExtensionParser.DefaultLocale, Is.EqualTo("de_de"));
            Assert.That(ParseButton(GermanTitleScript).Title, Is.EqualTo("Tueren"));
        }

        /// <summary>A Region Settings choice still wins over the Revit language.</summary>
        [Test]
        public void DefaultLocale_UserLocaleSet_WinsOverRevitLanguage()
        {
            ExtensionParser.SetHostLanguage("German");
            WriteUserLocale("fr_fr");
            LoadLocaleFromConfig();

            Assert.That(ExtensionParser.DefaultLocale, Is.EqualTo("fr_fr"));
        }

        /// <summary>A Revit language pyRevit does not know falls back to en_us.</summary>
        [TestCase("Unknown")]
        [TestCase(null)]
        public void DefaultLocale_UnknownRevitLanguage_UsesEnglish(string? revitLanguage)
        {
            ExtensionParser.SetHostLanguage(revitLanguage);
            WriteUserLocale("");
            LoadLocaleFromConfig();

            Assert.That(ExtensionParser.HostLocale, Is.Null);
            Assert.That(ExtensionParser.DefaultLocale, Is.EqualTo("en_us"));
        }

        /// <summary>Every Revit language maps to a locale code the parser knows.</summary>
        [TestCase("English_USA", "en_us")]
        [TestCase("English_GB", "en_gb")]
        [TestCase("Chinese_Simplified", "chinese_s")]
        [TestCase("Brazilian_Portuguese", "pt_br")]
        [TestCase("Korean", "ko")]
        public void SetHostLanguage_KnownRevitLanguage_MapsToLocale(string revitLanguage, string locale)
        {
            ExtensionParser.SetHostLanguage(revitLanguage);

            Assert.That(ExtensionParser.HostLocale, Is.EqualTo(locale));
            Assert.That(LocaleSupport.IsSupportedLocale(locale), Is.True);
        }

        /// <summary>A title without the current locale falls back to en_us, as the Python lookups do.</summary>
        [Test]
        public void LocalizedTitle_CurrentLocaleMissing_FallsBackToEnglish()
        {
            WriteUserLocale("ru");
            LoadLocaleFromConfig();
            Assert.That(ExtensionParser.DefaultLocale, Is.EqualTo("ru"));

            var button = ParseButton(GermanTitleScript);

            Assert.That(ExtensionParser.DefaultLocale, Is.EqualTo("ru"));
            Assert.That(button.GetLocalizedTitle(), Is.EqualTo("Doors"));
        }

        /// <summary>A pt_br user sees a title keyed by any Brazilian Portuguese code, as in Python.</summary>
        [TestCase("portuguese")]
        [TestCase("pt_pt")]
        [TestCase("brazilian")]
        public void LocalizedTitle_PortugueseAlias_ShownToBrazilianPortugueseUser(string localeKey)
        {
            WriteUserLocale("pt_br");
            LoadLocaleFromConfig();

            var script = "__title__ = {\"en_us\": \"Doors\", \"" + localeKey + "\": \"Portas\"}\n";

            Assert.That(ParseButton(script).Title, Is.EqualTo("Portas"));
        }

        /// <summary>A bundle.yaml title keyed by a Brazilian Portuguese alias reaches the ribbon.</summary>
        [TestCase("portuguese")]
        [TestCase("pt_pt")]
        public void BundleTitle_PortugueseAlias_ShownToBrazilianPortugueseUser(string localeKey)
        {
            WriteUserLocale("pt_br");
            LoadLocaleFromConfig();

            var bundleYaml = "title:\n  en_us: Doors\n  " + localeKey + ": Portas\n";

            Assert.That(ParseButton("", bundleYaml).Title, Is.EqualTo("Portas"));
        }

        /// <summary>
        /// With two codes of one locale, the code Python tries first wins whatever the key order:
        /// pt_br over any alias, and brazilian over pt_pt.
        /// </summary>
        [TestCase("pt_br", "pt_pt", "pt_br")]
        [TestCase("pt_pt", "pt_br", "pt_br")]
        [TestCase("portuguese", "pt_br", "pt_br")]
        [TestCase("brazilian", "pt_pt", "brazilian")]
        [TestCase("pt_pt", "brazilian", "brazilian")]
        public void LocalizedTitle_TwoCodesOfOneLocale_PreferredCodeWins(string firstKey, string secondKey, string preferredKey)
        {
            WriteUserLocale("pt_br");
            LoadLocaleFromConfig();

            var script = "__title__ = {\"" + firstKey + "\": \"" + TitleFor(firstKey, preferredKey) + "\", \""
                + secondKey + "\": \"" + TitleFor(secondKey, preferredKey) + "\"}\n";

            Assert.That(ParseButton(script).Title, Is.EqualTo("Brasil"));
        }

        /// <summary>The same rule holds for bundle.yaml titles.</summary>
        [TestCase("pt_br", "pt_pt", "pt_br")]
        [TestCase("pt_pt", "pt_br", "pt_br")]
        [TestCase("brazilian", "pt_pt", "brazilian")]
        [TestCase("pt_pt", "brazilian", "brazilian")]
        public void BundleTitle_TwoCodesOfOneLocale_PreferredCodeWins(string firstKey, string secondKey, string preferredKey)
        {
            WriteUserLocale("pt_br");
            LoadLocaleFromConfig();

            var bundleYaml = "title:\n  " + firstKey + ": " + TitleFor(firstKey, preferredKey) + "\n  "
                + secondKey + ": " + TitleFor(secondKey, preferredKey) + "\n";

            Assert.That(ParseButton("", bundleYaml).Title, Is.EqualTo("Brasil"));
        }

        /// <summary>A code two locales share reaches both, and a locale's own code still wins over it.</summary>
        [TestCase("chinese_t", "{\"en_us\": \"Doors\", \"chinese\": \"Men\"}", "Men")]
        [TestCase("chinese_s", "{\"en_us\": \"Doors\", \"chinese\": \"Men\"}", "Men")]
        [TestCase("chinese_t", "{\"chinese_t\": \"Trad\", \"chinese\": \"Men\"}", "Trad")]
        [TestCase("chinese_s", "{\"chinese_t\": \"Trad\", \"chinese\": \"Men\"}", "Men")]
        public void LocalizedTitle_SharedChineseCode_ReachesBothChineseLocales(
            string userLocale, string titleDict, string expectedTitle)
        {
            WriteUserLocale(userLocale);
            LoadLocaleFromConfig();

            Assert.That(ParseButton("__title__ = " + titleDict + "\n").Title, Is.EqualTo(expectedTitle));
        }

        /// <summary>nl_be is a Dutch code, as in Python: it reaches a Dutch Revit user's ribbon.</summary>
        [Test]
        public void BundleTitle_BelgianDutchKey_ShownToDutchUser()
        {
            ExtensionParser.SetHostLanguage("Dutch");
            WriteUserLocale("");
            LoadLocaleFromConfig();

            Assert.That(ExtensionParser.DefaultLocale, Is.EqualTo("nl_nl"));
            Assert.That(ParseButton("", "title:\n  en_us: Doors\n  nl_be: Deuren\n").Title, Is.EqualTo("Deuren"));
        }

        /// <summary>user_locale nl_be selects Dutch, the locale Python resolves it to.</summary>
        [Test]
        public void DefaultLocale_BelgianDutch_ResolvesToDutch()
        {
            WriteUserLocale("nl_be");
            LoadLocaleFromConfig();

            Assert.That(ExtensionParser.DefaultLocale, Is.EqualTo("nl_nl"));
        }

        /// <summary>user_locale pt_pt selects Brazilian Portuguese, the locale Python resolves it to.</summary>
        [TestCase("pt_pt")]
        [TestCase("portuguese")]
        public void DefaultLocale_PortugueseAlias_ResolvesToBrazilianPortuguese(string userLocale)
        {
            WriteUserLocale(userLocale);
            LoadLocaleFromConfig();

            Assert.That(ExtensionParser.DefaultLocale, Is.EqualTo("pt_br"));
        }

        private static string TitleFor(string localeKey, string preferredKey) =>
            localeKey == preferredKey ? "Brasil" : "Portugal";

        private void WriteUserLocale(string locale)
        {
            var configPath = Path.Combine(TestTempDir, "pyRevit_config.ini");
            File.WriteAllText(configPath, "[core]\nread_script_metadata = true\nuser_locale = " + locale + "\n");
        }

        private static void LoadLocaleFromConfig()
        {
            ExtensionParser.ClearAllCaches();
            using var enumerator = ExtensionParser.ParseInstalledExtensions().GetEnumerator();
            enumerator.MoveNext();
        }

        private ParsedComponent ParseButton(string script, string? bundleYaml = null)
        {
            var buttonDirectory = Path.Combine(
                TestTempDir, "Probe.extension", "Tab.tab", "Panel.panel", ButtonName + ".pushbutton");
            Directory.CreateDirectory(buttonDirectory);
            File.WriteAllText(Path.Combine(buttonDirectory, "script.py"), script);
            if (bundleYaml != null)
                File.WriteAllText(Path.Combine(buttonDirectory, "bundle.yaml"), bundleYaml);
            var extension = ExtensionParser
                .ParseInstalledExtensions(new[] { Path.Combine(TestTempDir, "Probe.extension") })
                .Single();
            return extension.CollectCommandComponents().Single(c => c.Name == ButtonName);
        }
    }
}
