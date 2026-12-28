using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using NUnit.Framework;

using pyRevitLabs.Common;
using pyRevitLabs.Configurations.Ini;
using pyRevitLabs.PyRevit;

namespace pyRevitLabs.PyRevit.Integration.Tests {
    /// <summary>
    /// Regression tests for #4633: a name that is part of another extension's name, such as Revitron and
    /// Revitron UI, must lead to the extension that has it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Integration")]
    [Category("Regression")]
    public class ExtensionNameTests {
        private string _tempRoot;
        private string _searchPath;
        private string _previousPyRevitPathOverride;
        private string _previousProgramDataPathOverride;
        private string _previousIgnoreLocalConfig;
        private string _previousDefinitionFileUri;

        /// <summary>
        /// Redirects pyRevit's folders and its extension list to a temporary root. A config file in the clone these
        /// tests run from is ignored, since it would lead them to the extensions of a developer.
        /// </summary>
        [SetUp]
        public void Setup() {
            _tempRoot = Path.Combine(Path.GetTempPath(), "pyRevitExtensionNames_" + Guid.NewGuid().ToString("N"));
            _searchPath = Path.Combine(_tempRoot, "extensions");
            Directory.CreateDirectory(_searchPath);
            _previousPyRevitPathOverride = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar);
            _previousProgramDataPathOverride = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar);
            _previousIgnoreLocalConfig = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitIgnoreLocalConfigEnvVar);
            _previousDefinitionFileUri = PyRevitConsts.ExtensionsDefinitionFileUri;
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitIgnoreLocalConfigEnvVar, "1");
            Environment.SetEnvironmentVariable(
                PyRevitLabsConsts.PyRevitPathOverrideEnvVar,
                Path.Combine(_tempRoot, "AppDataPyRevit"));
            Environment.SetEnvironmentVariable(
                PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar,
                Path.Combine(_tempRoot, "ProgramDataPyRevit"));
            PyRevitInstallScope.ClearCachedInstallScope();
            PyRevitInstallScope.SetRuntimeInstallRoot(null);
            PyRevitConfigService.Reload();
            Directory.CreateDirectory(PyRevitLabsConsts.PyRevitPath);
            PyRevitExtensions.RegisterExtensionSearchPath(_searchPath);
        }

        /// <summary>Restores the environment, the install scope and the extension list, then deletes the temporary root.</summary>
        [TearDown]
        public void Cleanup() {
            PyRevitConsts.ExtensionsDefinitionFileUri = _previousDefinitionFileUri;
            try {
                PyRevitConfigService.Reload();
            }
            finally {
                PyRevitInstallScope.ClearCachedInstallScope();
                PyRevitInstallScope.SetRuntimeInstallRoot(null);
                Environment.SetEnvironmentVariable(
                    PyRevitLabsConsts.PyRevitPathOverrideEnvVar,
                    _previousPyRevitPathOverride);
                Environment.SetEnvironmentVariable(
                    PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar,
                    _previousProgramDataPathOverride);
                Environment.SetEnvironmentVariable(
                    PyRevitLabsConsts.PyRevitIgnoreLocalConfigEnvVar,
                    _previousIgnoreLocalConfig);
                FixtureDirectory.Delete(_tempRoot);
            }
        }

        private string Install(string folderName, string metadata = null) {
            var path = Directory.CreateDirectory(Path.Combine(_searchPath, folderName)).FullName;
            if (metadata != null)
                File.WriteAllText(Path.Combine(path, PyRevitConsts.ExtensionDefFileName), metadata);
            return path;
        }

        private void ListExtensions(params string[] names) =>
            PyRevitConsts.ExtensionsDefinitionFileUri = WriteList("extensions.json", names);

        private string WriteList(string fileName, params string[] names) {
            var path = Path.Combine(_tempRoot, fileName);
            var extensions = string.Join(",", Array.ConvertAll(names, name =>
                $@"{{ ""name"": ""{name}"", ""type"": ""extension"", ""url"": ""https://example.com/{name}.git"" }}"));
            File.WriteAllText(path, $@"{{ ""extensions"": [{extensions}] }}");
            return path;
        }

        /// <summary>Only the extension that has the name is deleted, whatever the order they are found in.</summary>
        [TestCase("Revitron", "Revitron.lib", "Revitron UI.extension")]
        [TestCase("revitron", "Revitron.lib", "Revitron UI.extension")]
        [TestCase("Revitron UI", "Revitron UI.extension", "Revitron.lib")]
        public void UninstallExtension_DeletesTheOneWithThatName(string name, string deleted, string kept) {
            var deletedPath = Install(deleted);
            var keptPath = Install(kept);

            PyRevitExtensions.UninstallExtension(name);

            Assert.That(Directory.Exists(deletedPath), Is.False);
            Assert.That(Directory.Exists(keptPath), Is.True);
        }

        /// <summary>
        /// Part of a name is not enough to delete an extension or its credential, and the name is no pattern here.
        /// </summary>
        [TestCase("Revitron")]
        [TestCase("Revitron (")]
        [TestCase(".*")]
        public void UninstallExtension_WithoutTheFullName_DeletesNothing(string name) {
            var installed = Install("Revitron UI.extension", @"{ ""name"": ""Revitron UI"", ""type"": ""extension"" }");
            PyRevitConfigs.GetConfigFile().SetSectionKeyValue("Revitron UI.extension", PyRevitConsts.ExtensionCredentialKey, "sealed");
            var configPath = PyRevitConfigs.GetConfigFile().Configuration.ConfigurationPath;
            var config = File.ReadAllText(configPath);

            var error = Assert.Throws<PyRevitException>(() => PyRevitExtensions.UninstallExtension(name));

            Assert.That(error.Message, Does.Contain($"No installed extension is named \"{name}\""));
            Assert.That(Directory.Exists(installed), Is.True);
            Assert.That(config, Does.Contain("sealed"));
            Assert.That(File.ReadAllText(configPath), Is.EqualTo(config));
        }

        /// <summary>
        /// A working copy has the name its <c>extension.json</c> gives, like the released one next to it. Nothing
        /// tells which of them is meant.
        /// </summary>
        [Test]
        public void UninstallExtension_WhenTwoHaveTheName_DeletesNeither() {
            var workingCopy = Install("pyApex-dev.extension", @"{ ""name"": ""pyApex"", ""type"": ""extension"" }");
            var released = Install("pyApex.extension", @"{ ""name"": ""pyApex"", ""type"": ""extension"" }");

            var error = Assert.Throws<PyRevitException>(() => PyRevitExtensions.UninstallExtension("pyApex"));

            Assert.That(error.Message, Does.Contain("pyApex-dev.extension").And.Contain("pyApex.extension"));
            Assert.That(Directory.Exists(workingCopy), Is.True);
            Assert.That(Directory.Exists(released), Is.True);
        }

        /// <summary>An extension without a name in its metadata is not what an empty name stands for.</summary>
        [TestCase(null, "{}")]
        [TestCase("", @"{ ""name"": """" }")]
        public void UninstallExtension_WithoutAName_DeletesNothing(string name, string metadata) {
            var installed = Install("Unnamed.extension", metadata);

            Assert.That(() => PyRevitExtensions.UninstallExtension(name), Throws.Exception);

            Assert.That(Directory.Exists(installed), Is.True);
        }

        /// <summary>Only the end of the folder name is the extension type.</summary>
        [Test]
        public void Name_WithATypeInTheMiddle_KeepsIt() {
            Assert.That(new PyRevitExtension(Install("Acme.libTools.extension")).Name, Is.EqualTo("Acme.libTools"));
        }

        /// <summary>A name doesn't have to be a valid pattern.</summary>
        [Test]
        public void AnExactNameThatIsNoValidPattern_IsFound() {
            Install("C++ Tools.extension");
            Install("Other.extension");
            ListExtensions("Other", "C++ Tools");

            Assert.That(PyRevitExtensions.GetInstalledExtension("C++ Tools").Name, Is.EqualTo("C++ Tools"));
            Assert.That(PyRevitExtensions.FindInstalledExtensions("C++ Tools").Single().Name, Is.EqualTo("C++ Tools"));
            Assert.That(PyRevitExtensions.FindRegisteredExtension("C++ Tools").Name, Is.EqualTo("C++ Tools"));
        }

        /// <summary><c>info</c> and <c>help</c> report all matches, unless one has exactly the name.</summary>
        [TestCase("tron", new[] { "Revitron", "Revitron UI" })]
        [TestCase("Revitron", new[] { "Revitron" })]
        [TestCase("Revitron UI", new[] { "Revitron UI" })]
        [TestCase("nothing", new string[0])]
        [TestCase("^$", new string[0])]
        [TestCase("Revitron (", new string[0])]
        public void FindInstalledExtensions_ReturnsAllMatchesUnlessOneHasTheName(string name, string[] expected) {
            Install("Revitron.lib");
            Install("Revitron UI.extension");
            Install("Unnamed.extension", "{}");

            Assert.That(PyRevitExtensions.FindInstalledExtensions(name).Select(ext => ext.Name), Is.EquivalentTo(expected));
        }

        /// <summary>The other commands take part of a name too, as the docs describe for <c>open</c>.</summary>
        [Test]
        public void GetInstalledExtension_WithPartOfAName_FindsTheExtension() {
            Install("pyApex.extension");

            Assert.That(PyRevitExtensions.GetInstalledExtension("apex").Name, Is.EqualTo("pyApex"));
        }

        /// <summary>
        /// Regression for a finding in #4634: spaces and other special characters in a part of a name stand for
        /// themselves, also when the text is no valid pattern.
        /// </summary>
        [TestCase("tron UI", "Revitron UI")]
        [TestCase("#Tools", "Z#Tools")]
        [TestCase("C++", "C++ Tools")]
        [Category("Regression")]
        public void GetInstalledExtension_WithSpecialCharactersInPartOfAName_FindsTheExtension(string part, string name) {
            Install("Revitron.extension");
            Install("Revitron UI.extension");
            Install("Z#Tools.extension");
            Install("C++ Tools.extension");

            Assert.That(PyRevitExtensions.GetInstalledExtension(part).Name, Is.EqualTo(name));
        }

        /// <summary>
        /// The CLI goes on to the extensions shipped with a clone when it gets this exception, so a name that is no
        /// valid pattern has to end in it as well.
        /// </summary>
        [TestCase("nothing")]
        [TestCase("C++ Tools")]
        [TestCase("Apex#Tools")]
        [TestCase("")]
        public void GetInstalledExtension_WithoutAMatch_SaysThatItIsNotInstalled(string name) {
            Install("pyApex.extension");

            var error = Assert.Throws<PyRevitException>(() => PyRevitExtensions.GetInstalledExtension(name));

            Assert.That(error.Message, Does.Contain($"\"{name}\" not found"));
        }

        /// <summary>The extensions shipped with a clone are found by the same rule.</summary>
        [Test]
        public void FindExtension_FindsTheOneWithThatName() {
            Install("AcmeTools.extension");
            Install("Tools.extension");

            Assert.That(PyRevitExtensions.FindExtension(_searchPath, "Tools").Name, Is.EqualTo("Tools"));
        }

        private PyRevitClone CreateClone(string name, params string[] extensionFolders) {
            var path = Path.Combine(_tempRoot, name);
            Directory.CreateDirectory(Path.Combine(path, PyRevitConsts.LibDirName, "pyrevit"));
            foreach (var folder in extensionFolders)
                Directory.CreateDirectory(Path.Combine(path, PyRevitConsts.ExtensionsDirName, folder));
            return new PyRevitClone(path, name);
        }

        /// <summary>
        /// <c>enable</c> and <c>disable</c> without a clone name: the exact name comes first, in the installed
        /// extensions and then in the clones, and then a part of a name in the same order. No clone stands for an
        /// installed extension.
        /// </summary>
        [TestCase("pyRevitTools", "second")]
        [TestCase("pyRevitToolsPlus", "first")]
        [TestCase("MypyRevitTools", null)]
        [TestCase("RevitTools", null)]
        [TestCase("DevTools", "second")]
        public void TryFindShippingClone_PrefersTheExactName(string name, string expectedClone) {
            Install("MypyRevitTools.extension");
            var clones = new[] {
                CreateClone("first", "pyRevitToolsPlus.extension"),
                CreateClone("second", "pyRevitDevTools.extension", "pyRevitTools.extension"),
            };

            Assert.That(PyRevitExtensions.TryFindShippingClone(name, clones, out var clone), Is.True);

            Assert.That(clone?.Name, Is.EqualTo(expectedClone));
        }

        /// <summary>A name that nothing has is not found, and a clone that isn't there or ships nothing is skipped.</summary>
        [Test]
        public void TryFindShippingClone_SkipsACloneWithoutExtensions() {
            var gone = CreateClone("gone", "pyRevitTools.extension");
            Directory.Delete(gone.ClonePath, recursive: true);
            var clones = new[] { null, gone, CreateClone("bare"), CreateClone("second", "pyRevitTools.extension") };

            Assert.That(PyRevitExtensions.TryFindShippingClone("nothing", clones, out _), Is.False);
            Assert.That(PyRevitExtensions.TryFindShippingClone("pyRevitTools", clones, out var clone), Is.True);
            Assert.That(clone.Name, Is.EqualTo("second"));
        }

        /// <summary>
        /// <c>info</c> and <c>help</c> only show something, so one installed extension with broken metadata must not
        /// keep them from showing another one.
        /// </summary>
        [TestCase("{ not valid json")]
        [TestCase(@"{ ""name"": {} }")]
        public void FindInstalledExtensions_SkipsBrokenMetadata(string brokenMetadata) {
            Install("Broken.extension", brokenMetadata);
            Install("Revitron.lib");

            Assert.That(PyRevitExtensions.FindInstalledExtensions("tron").Single().Name, Is.EqualTo("Revitron"));
        }

        /// <summary>
        /// The extension that can't be read may be the one that is meant, or have the same name. <c>update</c> would
        /// discard the edits in the other one, so everything that changes an extension stops and names the folder.
        /// </summary>
        [TestCase("MyTool", "{ not valid json")]
        [TestCase("MyTool", @"{ ""name"": {} }")]
        [TestCase("MyToolExtra", "{ not valid json")]
        public void AnInstalledExtensionWithBrokenMetadata_StopsWhatChangesOne(string name, string brokenMetadata) {
            Install("MyTool.extension", brokenMetadata);
            Install("MyToolExtra.extension");
            var clones = new[] { CreateClone("only", "MyToolShipped.extension") };

            foreach (var command in new TestDelegate[] {
                () => PyRevitExtensions.GetInstalledExtension(name),
                () => PyRevitExtensions.UninstallExtension(name),
                () => PyRevitExtensions.TryFindShippingClone(name, clones, out _),
            })
                Assert.That(Assert.Throws<PyRevitException>(command).Message, Does.Contain("MyTool.extension"));
        }

        /// <summary>The same goes for a clone: a similar name in another one must not be used instead.</summary>
        [Test]
        public void AShippedExtensionWithBrokenMetadata_StopsWhatChangesOne() {
            var clones = new[] {
                CreateClone("first", "Broken.extension"),
                CreateClone("second", "pyRevitToolsPlus.extension"),
            };
            File.WriteAllText(
                Path.Combine(clones[0].ExtensionsPath, "Broken.extension", PyRevitConsts.ExtensionDefFileName),
                "{ not valid json");

            var error = Assert.Throws<PyRevitException>(
                () => PyRevitExtensions.TryFindShippingClone("pyRevitTools", clones, out _));

            Assert.That(error.Message, Does.Contain("Broken.extension"));
        }

        /// <summary>
        /// Reading the clones reads the manifests of every Revit year, and a later one that can't be read must not
        /// discard an exact match.
        /// </summary>
        [Test]
        public void TryFindShippingClone_StopsAtTheExactName() {
            IEnumerable<PyRevitClone> Clones() {
                yield return CreateClone("first", "pyRevitTools.extension");
                throw new UnauthorizedAccessException();
            }

            Assert.That(PyRevitExtensions.TryFindShippingClone("pyRevitTools", Clones(), out var clone), Is.True);
            Assert.That(clone.Name, Is.EqualTo("first"));
        }

        /// <summary>Both names are in pyRevit's own list, and neither could be installed by its name.</summary>
        [TestCase("Revitron")]
        [TestCase("Revitron UI")]
        public void FindRegisteredExtension_FindsTheOneWithThatName(string name) {
            ListExtensions("Revitron", "Revitron UI");

            Assert.That(PyRevitExtensions.FindRegisteredExtension(name)?.Name, Is.EqualTo(name));
        }

        /// <summary>
        /// A company can add its own list. A similar name in pyRevit's list, which is read first, must not hide the
        /// name in it.
        /// </summary>
        [Test]
        public void FindRegisteredExtension_LooksForTheNameInEverySource() {
            ListExtensions("Revitron UI");
            PyRevitExtensions.RegisterExtensionLookupSource(WriteList("company.json", "Revitron"));

            Assert.That(PyRevitExtensions.FindRegisteredExtension("Revitron").Name, Is.EqualTo("Revitron"));
            Assert.That(PyRevitExtensions.FindRegisteredExtension("Revitron", exactName: true).Name, Is.EqualTo("Revitron"));
            Assert.That(PyRevitExtensions.FindRegisteredExtension("tron").Name, Is.EqualTo("Revitron UI"));
        }

        /// <summary>A source that can't be read doesn't keep the others from being searched.</summary>
        [Test]
        public void FindRegisteredExtension_WhenASourceCanNotBeRead_GoesOn() {
            PyRevitConsts.ExtensionsDefinitionFileUri = Path.Combine(_tempRoot, "missing.json");
            PyRevitExtensions.RegisterExtensionLookupSource(WriteList("company.json", "Revitron"));

            Assert.That(PyRevitExtensions.FindRegisteredExtension("Revitron").Name, Is.EqualTo("Revitron"));
            Assert.That(PyRevitExtensions.LookupRegisteredExtensions().Single().Name, Is.EqualTo("Revitron"));
        }

        /// <summary>The url for <c>origin --reset</c> must not come from another extension.</summary>
        [Test]
        public void FindRegisteredExtension_WhenOnlyTheExactNameWillDo_RefusesPartOfAName() {
            ListExtensions("Revitron UI");

            Assert.Throws<PyRevitException>(() => PyRevitExtensions.FindRegisteredExtension("Revitron", exactName: true));
            Assert.That(PyRevitExtensions.FindRegisteredExtension("Revitron").Name, Is.EqualTo("Revitron UI"));
        }
    }
}
