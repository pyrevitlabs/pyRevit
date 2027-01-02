using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using pyRevitAssemblyBuilder.AssemblyMaker;
using pyRevitExtensionParser;
using pyRevitLoader.Tests.TestSupport;

namespace pyRevitAssemblyBuilder.Tests
{
    /// <summary>
    /// Regression coverage for extension assembly cache identity.
    /// </summary>
    /// <remarks>Regression tests for PR #3947.</remarks>
    [TestFixture]
    [Category("HostFree")]
    [Category("Unit")]
    [Category("Regression")]
    public class ExtensionAssemblyCacheTests : TempFileTestBase
    {
        private const string Extension = "Families.extension";
        private const string Panel = Extension + "/Test.tab/Test.panel/";
        private const string Bundle = Panel + "Family.content/";

        /// <summary>Changes the assembly filename when only one of the selected family paths changes.</summary>
        [TestCase("content", "other")]
        [TestCase("other", "content")]
        public void AssemblyFileNameTracksResolvedContentPaths(string versionedRole, string genericRole)
        {
            AddFamilies(genericRole + ".rfa", versionedRole + "_2023.rfa", versionedRole + "_2024.rfa");

            var first = ParseExtension(2023);
            var second = ParseExtension(2024);
            var builder = CreateAssemblyBuilder();

            Assert.That(first.GetHash(), Is.Not.EqualTo(second.GetHash()));
            Assert.That(builder.GetAssemblyFileName(first, null, false),
                Is.Not.EqualTo(builder.GetAssemblyFileName(second, null, false)));
        }

        /// <summary>Identical tracked inputs keep their parser hash after relocation and get distinct cached assemblies.</summary>
        [Test]
        public void IdenticalExtensionsUseDistinctAssemblyFileNames()
        {
            var timestamp = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var sharedFamily = CreateFile("Shared.rfa", "");

            ParsedExtension CreateExtension(string parent)
            {
                CreateFile(parent + "/" + Panel + "Primary.rfa", "");
                CreateFile(parent + "/" + Bundle + "other_2024.rfa", "");
                var metadata = CreateFile(parent + "/" + Bundle + "bundle.yaml", "content: '../Primary.rfa'");
                var sharedMetadata = CreateFile(parent + "/" + Panel + "Shared.content/bundle.yaml",
                    $"content: '{sharedFamily}'\ncontent_alt: 'missing.rfa'");
                File.SetLastWriteTimeUtc(metadata, timestamp);
                File.SetLastWriteTimeUtc(sharedMetadata, timestamp);

                var root = Path.Combine(TestTempDir, parent, Extension);
                foreach (var family in Directory.EnumerateFiles(root, "*.rfa", SearchOption.AllDirectories))
                    File.SetLastWriteTimeUtc(family, timestamp);
                foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
                    Directory.SetLastWriteTimeUtc(directory, timestamp);
                Directory.SetLastWriteTimeUtc(root, timestamp);

                return ExtensionParser.ParseInstalledExtensions(root, 2024).Single();
            }

            var first = CreateExtension("First");
            var second = CreateExtension("Second/Nested");
            var builder = CreateAssemblyBuilder();
            var generator = new RoslynCommandTypeGenerator(new MockLogger());
            var firstButton = first.CollectCommandComponents().Single(button => button.ConfigScriptPath != null);
            var secondButton = second.CollectCommandComponents().Single(button => button.ConfigScriptPath != null);

            Assert.That(second.GetHash("Roslyn"), Is.EqualTo(first.GetHash("Roslyn")));
            Assert.That(generator.GenerateExtensionCode(first, "2024"),
                Does.Contain(firstButton.ScriptPath).And.Contain(firstButton.ConfigScriptPath));
            Assert.That(generator.GenerateExtensionCode(second, "2024"),
                Does.Contain(secondButton.ScriptPath).And.Contain(secondButton.ConfigScriptPath)
                    .And.Not.Contain(firstButton.ScriptPath));
            Assert.That(builder.GetAssemblyFileName(second, null, false),
                Is.Not.EqualTo(builder.GetAssemblyFileName(first, null, false)));
        }

        /// <summary>Reuses the assembly filename across builders and equivalent spellings of the same root.</summary>
        [Test]
        public void AssemblyFileNameIsStableForTheSameExtensionLocation()
        {
            AddFamilies("content_2024.rfa");
            var first = ParseExtension(2024);
            var second = ParseExtension(2024);
            second.Directory = Path.Combine(second.Directory, ".") + Path.DirectorySeparatorChar;

            Assert.That(CreateAssemblyBuilder().GetAssemblyFileName(second, null, false),
                Is.EqualTo(CreateAssemblyBuilder().GetAssemblyFileName(first, null, false)));
        }

        /// <summary>
        /// Regression for #4427: the generated commands name the pyrevitlib of the clone that built them,
        /// so an extension outside the clones must not share its assembly between two of them.
        /// </summary>
        [Test]
        public void AssemblyFileNameTracksThePyRevitClone()
        {
            AddFamilies("content_2024.rfa");
            var extension = ParseExtension(2024);

            string NameFor(string clone) =>
                new AssemblyBuilderService("2024", AssemblyBuildStrategy.Roslyn, new MockLogger(), clone)
                    .GetAssemblyFileName(extension, null, false);

            Assert.That(NameFor(@"C:\pyRevit\dev"), Is.Not.EqualTo(NameFor(@"C:\pyRevit\review")));
            Assert.That(NameFor(@"C:\pyRevit\dev"), Is.EqualTo(NameFor(@"c:\pyrevit\DEV\")));
        }

        /// <summary>Changes the assembly identity when the declared Python engine is the only changed input.</summary>
        [Test]
        public void AssemblyFileNameTracksDeclaredPythonEngine()
        {
            AddFamilies("content_2024.rfa");
            var extension = ParseExtension(2024);
            var builder = CreateAssemblyBuilder();

            var undeclared = builder.GetAssemblyFileName(extension, null, false);
            extension.DeclaredPythonEngine = ParsedExtension.CPythonEngineDeclaration;
            var cpython = builder.GetAssemblyFileName(extension, null, false);
            extension.DeclaredPythonEngine = ParsedExtension.IronPythonEngineDeclaration;
            var ironpython = builder.GetAssemblyFileName(extension, null, false);

            Assert.That(cpython, Is.Not.EqualTo(undeclared));
            Assert.That(ironpython, Is.Not.EqualTo(undeclared).And.Not.EqualTo(cpython));
        }

        private static AssemblyBuilderService CreateAssemblyBuilder()
        {
            return new AssemblyBuilderService("2024", AssemblyBuildStrategy.Roslyn, new MockLogger());
        }

        private ParsedExtension ParseExtension(int revitYear)
        {
            return ExtensionParser.ParseInstalledExtensions(Path.Combine(TestTempDir, Extension), revitYear)
                .Single();
        }

        private void AddFamilies(params string[] names)
        {
            foreach (var name in names)
                CreateFile(Bundle + name, "");
        }
    }
}
