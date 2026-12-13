using System.IO;
using System.Linq;
using NUnit.Framework;
using pyRevitLoader.Tests.TestSupport;

namespace pyRevitExtensionParser.Tests
{
    /// <summary>
    /// Regression coverage for primary and Ctrl+Click family selection.
    /// </summary>
    /// <remarks>Regression tests for PR #3947.</remarks>
    [TestFixture]
    [Category("HostFree")]
    [Category("Unit")]
    [Category("Regression")]
    public class ContentSelectionTests : TempFileTestBase
    {
        private const string Extension = "Families.extension";
        private const string Panel = Extension + "/Test.tab/Test.panel/";
        private const string Bundle = Panel + "Family.content/";

        /// <summary>Prefers matching families and falls back to generic files when the year is unavailable.</summary>
        /// <param name="revitYear">The host year, or zero if it is unknown.</param>
        /// <param name="primary">The expected primary filename.</param>
        /// <param name="alternative">The expected alternative filename.</param>
        [TestCase(2023, "Family_content_2023.rfa", "Family_other_2023.rfa")]
        [TestCase(2024, "Family_CONTENT_2024.RFA", "Family_other.rfa")]
        [TestCase(2025, "Family_content_2025.rfa", "Family_other_2025.rfa")]
        [TestCase(2026, "Family_content_2026.rfa", "Family_other_2026.rfa")]
        [TestCase(2027, "Family_content.rfa", "Family_other.rfa")]
        [TestCase(0, "Family_content.rfa", "Family_other.rfa")]
        public void SelectsExactYearThenGeneric(int revitYear, string primary, string alternative)
        {
            AddFamilies("Family_content_2019.rfa", "Family_content_2023.rfa",
                "Family_CONTENT_2024.RFA", "Family_content_2025.rfa", "Family_content_2026.rfa",
                "Family_content.rfa", "Family_other_2019.rfa", "Family_other_2023.rfa",
                "Family_other_2025.rfa", "Family_other_2026.rfa", "Family_other.rfa");

            var button = ParseButton(revitYear);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile(primary)));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(BundleFile(alternative)));
        }

        /// <summary>Recognizes separated family prefixes for versioned and generic content.</summary>
        /// <param name="separator">The separator between the prefix and the content postfix.</param>
        /// <param name="revitYear">The host year used for selection.</param>
        /// <param name="primary">The expected primary postfix.</param>
        /// <param name="alternative">The expected alternative postfix.</param>
        [TestCase("_", 2024, "content_2024.rfa", "other_2024.rfa")]
        [TestCase("_", 2025, "content.rfa", "other.rfa")]
        [TestCase(".", 2024, "content_2024.rfa", "other_2024.rfa")]
        [TestCase(".", 2025, "content.rfa", "other.rfa")]
        [TestCase("-", 2024, "content_2024.rfa", "other_2024.rfa")]
        [TestCase("-", 2025, "content.rfa", "other.rfa")]
        [TestCase(" ", 2024, "content_2024.rfa", "other_2024.rfa")]
        [TestCase(" ", 2025, "content.rfa", "other.rfa")]
        public void RecognizesSeparatedPrefixedNames(string separator, int revitYear, string primary, string alternative)
        {
            var prefix = "Family" + separator;
            AddFamilies(prefix + "content_2024.rfa", prefix + "content.rfa",
                prefix + "other_2024.rfa", prefix + "other.rfa");

            var button = ParseButton(revitYear);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile(prefix + primary)));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(BundleFile(prefix + alternative)));
        }

        /// <summary>Uses the primary family for Ctrl+Click when the unprefixed bundle lacks a compatible alternative.</summary>
        [Test]
        public void RecognizesUnprefixedNamesAndUsesPrimaryWhenAlternativeYearDoesNotMatch()
        {
            AddFamilies("content.rfa", "content_2024.rfa", "other_2027.rfa");

            var button = ParseButton(2024);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile("content_2024.rfa")));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(button?.ScriptPath));
        }

        /// <summary>Without a matching or generic primary, the latest earlier year's primary is used.</summary>
        /// <param name="revitYear">The host year.</param>
        /// <param name="expected">The expected primary filename.</param>
        [TestCase(2023, "Family_content_2019.rfa")]
        [TestCase(2025, "content_2024.rfa")]
        [TestCase(2026, "content_2024.rfa")]
        public void SelectsNearestEarlierYearPrimaryWithoutMatchingOrGeneric(int revitYear, string expected)
        {
            AddFamilies("Family_content_2019.rfa", "content_2024.rfa", "other.rfa", "Unrelated.rfa");
            CreateFile(Bundle + "script.py", "pass");

            var button = ParseButton(revitYear);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile(expected)));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(BundleFile("other.rfa")));
        }

        /// <summary>Excludes bundles whose primary families only target later Revit versions.</summary>
        /// <param name="revitYear">The host year, or zero if it is unknown.</param>
        [TestCase(2018)]
        [TestCase(0)]
        public void SkipsButtonWithoutCompatiblePrimary(int revitYear)
        {
            AddFamilies("Family_content_2019.rfa", "content_2024.rfa", "other.rfa", "Unrelated.rfa");
            CreateFile(Bundle + "script.py", "pass");

            Assert.That(ParseButton(revitYear), Is.Null);
        }

        /// <summary>Preserves valid explicit paths when conventional families are also present.</summary>
        [Test]
        public void ExplicitRelativeAndAbsoluteYamlPathsOverrideConventions()
        {
            AddFamilies("content_2024.rfa", "other_2024.rfa");
            var primary = CreateFile(Panel + "Primary.rfa", "");
            var alternative = CreateFile("Alternate.rfa", "");
            CreateFile(Bundle + "bundle.yaml", $"content: '../Primary.rfa'\ncontent_alt: '{alternative}'");

            var button = ParseButton(2024);

            Assert.That(button?.ScriptPath, Is.EqualTo(Path.GetFullPath(primary)));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(alternative));
        }

        /// <summary>Falls back to conventional primary content when the YAML path cannot be resolved.</summary>
        [Test]
        public void MissingExplicitPrimaryUsesMatchingConvention()
        {
            AddFamilies("Family_content_2019.rfa", "Family_content_2024.rfa");
            CreateFile(Bundle + "bundle.yaml", "content: 'missing.rfa'\ncontent_alt: 'missing-other.rfa'");

            var button = ParseButton(2024);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile("Family_content_2024.rfa")));
            Assert.That(button?.ConfigScriptPath, Is.Null);
        }

        /// <summary>Restores an unversioned family button and uses its primary for Ctrl+Click.</summary>
        [TestCase("Window.rfa", 2026)]
        [TestCase("WINDOW.RFA", 2026)]
        [TestCase("Window.rfa", 0)]
        [TestCase("Desk_1800.rfa", 2026)]
        [TestCase("content_1800.rfa", 2026)]
        [TestCase("Desk_content_1800.rfa", 2026)]
        [TestCase("Desk_1800.rfa", 0)]
        [TestCase("another.rfa", 2026)]
        public void SelectsSingleLegacyFamily(string family, int revitYear)
        {
            AddFamilies(family);

            var button = ParseButton(revitYear);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile(family)));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(button?.ScriptPath));
        }

        /// <summary>Conventional primary content takes precedence over arbitrary legacy families.</summary>
        [TestCase(2024, "Z_content_2024.rfa")]
        [TestCase(2026, "Z_content.rfa")]
        [TestCase(0, "Z_content.rfa")]
        public void ConventionalPrimaryPrecedesLegacyFamily(int revitYear, string expected)
        {
            AddFamilies("A_Window.rfa", "Desk_1800.rfa", "Z_content.rfa", "Z_content_2024.rfa");

            Assert.That(ParseButton(revitYear)?.ScriptPath, Is.EqualTo(BundleFile(expected)));
        }

        /// <summary>Exact filenames win over prefixed names for both primary and alternate content.</summary>
        [TestCase(2024, "content_2024.rfa", "other_2024.rfa")]
        [TestCase(2026, "content.rfa", "other.rfa")]
        public void ExactNamesPrecedePrefixedNames(int revitYear, string primary, string alternative)
        {
            AddFamilies("A_" + primary, "A_" + alternative, primary, alternative);

            var button = ParseButton(revitYear);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile(primary)));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(BundleFile(alternative)));
        }

        /// <summary>Unambiguous conventional stems win over accidental legacy suffix matches.</summary>
        [TestCase("_", 2024)]
        [TestCase("-", 2024)]
        [TestCase(" ", 2024)]
        [TestCase(".", 2024)]
        [TestCase("_", 2026)]
        public void ConventionalStemsPrecedeMisleadingSuffixes(string separator, int revitYear)
        {
            var suffix = revitYear == 2024 ? "_2024" : "";
            var primary = "Z" + separator + "content" + suffix + ".rfa";
            var alternative = "Z" + separator + "other" + suffix + ".rfa";
            AddFamilies("A_notcontent" + suffix + ".rfa", "another" + suffix + ".rfa", primary, alternative);

            var button = ParseButton(revitYear);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile(primary)));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(BundleFile(alternative)));
        }

        /// <summary>Delimiter-free versioned names do not override generic role filenames.</summary>
        [Test]
        public void DelimiterFreeMatchingYearDoesNotOverrideGenericConvention()
        {
            AddFamilies("Familycontent_2024.rfa", "Familyother_2024.rfa", "content.rfa", "other.rfa");

            var button = ParseButton(2024);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile("content.rfa")));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(BundleFile("other.rfa")));
        }

        /// <summary>Words ending in other do not replace the primary family on Ctrl+Click.</summary>
        [TestCase("another.rfa")]
        [TestCase("another_2024.rfa")]
        [TestCase("Familyother.rfa")]
        public void MisleadingAlternativeSuffixFallsBackToPrimary(string candidate)
        {
            AddFamilies("content.rfa", candidate);

            var button = ParseButton(2024);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile("content.rfa")));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(button?.ScriptPath));
        }

        /// <summary>Versioned primaries for later years only block legacy fallback in mixed bundles.</summary>
        [TestCase("old_content_2027.rfa", 2026)]
        [TestCase("Family-content_2027.rfa", 2026)]
        [TestCase("Family content_2027.rfa", 2026)]
        [TestCase("Family.content_2027.rfa", 2026)]
        [TestCase("Family_CONTENT_2024.RFA", 0)]
        public void IncompatiblePrimaryBlocksLegacyFallback(string primary, int revitYear)
        {
            AddFamilies(primary, "Window.rfa", "Desk_1800.rfa");

            Assert.That(ParseButton(revitYear), Is.Null);
        }

        /// <summary>An earlier year's conventional primary precedes legacy families in mixed bundles.</summary>
        [TestCase("old_content_2024.rfa")]
        [TestCase("Family-content_2024.rfa")]
        [TestCase("Family content_2024.rfa")]
        [TestCase("Family.content_2024.rfa")]
        public void EarlierYearPrimaryPrecedesLegacyFallback(string primary)
        {
            AddFamilies(primary, "Window.rfa", "Desk_1800.rfa");

            Assert.That(ParseButton(2026)?.ScriptPath, Is.EqualTo(BundleFile(primary)));
        }

        /// <summary>Fallback never promotes a recognized alternate or a family suffixed with a later Revit year.</summary>
        [TestCase("other.rfa", 2026)]
        [TestCase("other_2024.rfa", 2026)]
        [TestCase("other_2026.rfa", 2026)]
        [TestCase("Family-other.rfa", 2026)]
        [TestCase("Desk_2027.rfa", 2026)]
        [TestCase("Door_2026.rfa", 2025)]
        [TestCase("content_2027.rfa", 2026)]
        [TestCase("Desk_2024.rfa", 0)]
        public void IneligibleLegacyFamilyDoesNotCreateButton(string family, int revitYear)
        {
            AddFamilies(family);

            Assert.That(ParseButton(revitYear), Is.Null);
        }

        /// <summary>A legacy family suffixed with the host year keeps its button.</summary>
        [TestCase("Door_2026.rfa", 2026)]
        [TestCase("DOOR_2026.RFA", 2026)]
        [TestCase("Door_2024.rfa", 2024)]
        [TestCase("Familycontent_2024.rfa", 2024)]
        [TestCase("NotMycontent_2026.rfa", 2026)]
        public void SelectsSingleHostYearLegacyFamily(string family, int revitYear)
        {
            AddFamilies(family);

            var button = ParseButton(revitYear);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile(family)));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(button?.ScriptPath));
        }

        /// <summary>A single family suffixed with an earlier Revit year keeps its button, since Revit opens it.</summary>
        [TestCase("Familyother_2024.rfa", 2026)]
        [TestCase("Window_2024.rfa", 2026)]
        [TestCase("Desk_2019.rfa", 2026)]
        [TestCase("Door_2026.rfa", 2027)]
        [TestCase("content_2024.rfa", 2026)]
        public void SelectsSingleEarlierYearFamily(string family, int revitYear)
        {
            AddFamilies(family);

            var button = ParseButton(revitYear);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile(family)));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(button?.ScriptPath));
        }

        /// <summary>Among earlier-year legacy families the latest year is used; later years never qualify.</summary>
        [TestCase(2027, "Door_2025.rfa")]
        [TestCase(2026, "Door_2025.rfa")]
        [TestCase(2024, "Door_2023.rfa")]
        public void LegacyFallbackSelectsLatestEarlierYear(int revitYear, string expected)
        {
            AddFamilies("Door_2023.rfa", "Door_2025.rfa");

            Assert.That(ParseButton(revitYear)?.ScriptPath, Is.EqualTo(BundleFile(expected)));
        }

        /// <summary>Only later-year legacy families leave the bundle without a button.</summary>
        [Test]
        public void LegacyFallbackSkipsLaterYearsOnly()
        {
            AddFamilies("Door_2023.rfa", "Door_2025.rfa");

            Assert.That(ParseButton(2022), Is.Null);
        }

        /// <summary>Among legacy families the host year's precedes unversioned ones, which precede earlier years.</summary>
        [TestCase(2026, "Door_2026.rfa")]
        [TestCase(2025, "Door_2025.rfa")]
        [TestCase(2024, "Door.rfa")]
        [TestCase(2027, "Door.rfa")]
        [TestCase(0, "Door.rfa")]
        public void LegacyFallbackPrefersHostYearFamily(int revitYear, string expected)
        {
            AddFamilies("Door.rfa", "Door_2025.rfa", "Door_2026.rfa");

            Assert.That(ParseButton(revitYear)?.ScriptPath, Is.EqualTo(BundleFile(expected)));
        }

        /// <summary>A later-year unprefixed primary suppresses fallback to a plain family.</summary>
        [Test]
        public void LaterYearPrimarySuppressesWindowFallback()
        {
            AddFamilies("content_2027.rfa", "Window.rfa");

            Assert.That(ParseButton(2026), Is.Null);
        }

        /// <summary>An earlier-year unprefixed primary precedes a plain family.</summary>
        [Test]
        public void EarlierYearPrimaryPrecedesWindowFallback()
        {
            AddFamilies("content_2024.rfa", "Window.rfa");

            Assert.That(ParseButton(2026)?.ScriptPath, Is.EqualTo(BundleFile("content_2024.rfa")));
        }

        /// <summary>A non-year numeric primary name remains eligible in lexical fallback order.</summary>
        [Test]
        public void LegacyFallbackSelectsNumericPrimaryBeforeWindow()
        {
            AddFamilies("Window.rfa", "Desk_content_1800.rfa");

            Assert.That(ParseButton(2026)?.ScriptPath, Is.EqualTo(BundleFile("Desk_content_1800.rfa")));
        }

        /// <summary>A prefixed conventional primary is selected for its matching host year.</summary>
        [Test]
        public void SelectsSingleMatchingYearPrefixedPrimary()
        {
            AddFamilies("FamilyName_content_2024.rfa");

            Assert.That(ParseButton(2024)?.ScriptPath, Is.EqualTo(BundleFile("FamilyName_content_2024.rfa")));
        }

        /// <summary>Fallback is ordered by filename and excludes incidental Revit-year suffixes.</summary>
        [TestCase("A_2024.rfa")]
        [TestCase("A_Familycontent_2024.rfa")]
        public void LegacyFallbackDeterministicallySelectsEligibleFamily(string incompatible)
        {
            AddFamilies("Window.rfa", incompatible, "Desk_1800.rfa");

            var button = ParseButton(2026);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile("Desk_1800.rfa")));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(button?.ScriptPath));
        }

        /// <summary>RFA-looking backup filenames do not qualify as primary content.</summary>
        [Test]
        public void RejectsNonFamilyExtensions()
        {
            AddFamilies("content_2026.rfa.bak", "Window.rfa.bak", "script.py");

            Assert.That(ParseButton(2026), Is.Null);
        }

        /// <summary>Legacy primary selection retains matching, generic and primary-fallback alternatives.</summary>
        [TestCase(2024, "Family_other_2024.rfa")]
        [TestCase(2026, "Family_other.rfa")]
        public void LegacyPrimaryUsesConventionalAlternative(int revitYear, string expected)
        {
            AddFamilies("Window.rfa", "Family_other_2024.rfa", "Family_other.rfa");

            var button = ParseButton(revitYear);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile("Window.rfa")));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(BundleFile(expected)));
        }

        /// <summary>A later-year alternate does not replace a legacy primary on Ctrl+Click.</summary>
        [Test]
        public void LegacyPrimaryIgnoresIncompatibleAlternative()
        {
            AddFamilies("Window.rfa", "other_2027.rfa");

            var button = ParseButton(2026);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile("Window.rfa")));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(button?.ScriptPath));
        }

        /// <summary>Without a matching or generic alternate, the latest earlier year's alternate is used on Ctrl+Click.</summary>
        [Test]
        public void LegacyPrimaryUsesEarlierYearAlternative()
        {
            AddFamilies("Window.rfa", "other_2023.rfa", "other_2024.rfa", "other_2027.rfa");

            var button = ParseButton(2026);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile("Window.rfa")));
            Assert.That(button?.ConfigScriptPath, Is.EqualTo(BundleFile("other_2024.rfa")));
        }

        /// <summary>Missing YAML paths allow legacy primary selection without inventing an explicit alternative.</summary>
        [Test]
        public void MissingExplicitPathsPreserveLegacyAlternativeContract()
        {
            AddFamilies("Window.rfa", "other.rfa");
            CreateFile(Bundle + "bundle.yaml", "content: 'missing.rfa'\ncontent_alt: 'missing-other.rfa'");

            var button = ParseButton(2026);

            Assert.That(button?.ScriptPath, Is.EqualTo(BundleFile("Window.rfa")));
            Assert.That(button?.ConfigScriptPath, Is.Null);
        }

        /// <summary>A valid explicit primary overrides incompatible conventional families and legacy candidates.</summary>
        [Test]
        public void ExplicitPrimaryOverridesIncompatibleConventions()
        {
            AddFamilies("content_2024.rfa", "Window.rfa");
            var primary = CreateFile(Panel + "Primary.rfa", "");
            CreateFile(Bundle + "bundle.yaml", "content: '../Primary.rfa'");

            Assert.That(ParseButton(2026)?.ScriptPath, Is.EqualTo(Path.GetFullPath(primary)));
        }

        private ParsedExtension ParseExtension(int revitYear)
        {
            return ExtensionParser.ParseInstalledExtensions(Path.Combine(TestTempDir, Extension), revitYear)
                .Single();
        }

        private ParsedComponent? ParseButton(int revitYear)
        {
            return ParseExtension(revitYear).Children.Single().Children.Single().Children.SingleOrDefault();
        }

        private void AddFamilies(params string[] names)
        {
            foreach (var name in names)
                CreateFile(Bundle + name, "");
        }

        private string BundleFile(string name)
        {
            return Path.GetFullPath(Path.Combine(TestTempDir, Bundle, name));
        }
    }
}
