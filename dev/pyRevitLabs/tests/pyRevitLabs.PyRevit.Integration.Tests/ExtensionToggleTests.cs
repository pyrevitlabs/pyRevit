using System;
using System.IO;

using NUnit.Framework;

using pyRevitLabs.Common;
using pyRevitLabs.Configurations.Ini;
using pyRevitLabs.PyRevit;

namespace pyRevitLabs.PyRevit.Integration.Tests {
    /// <summary>
    /// Regression tests for #4636: enabling and disabling an extension has to write the config section that pyRevit
    /// reads when it loads the extension, which has the name of the folder.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Integration")]
    [Category("Regression")]
    public class ExtensionToggleTests {
        private string _tempRoot;
        private string _searchPath;
        private string _previousPyRevitPathOverride;
        private string _previousProgramDataPathOverride;
        private string _previousIgnoreLocalConfig;

        /// <summary>
        /// Redirects pyRevit's folders to a temporary root. A config file in the clone these tests run from is
        /// ignored, since it would lead them to the extensions of a developer.
        /// </summary>
        [SetUp]
        public void Setup() {
            _tempRoot = Path.Combine(Path.GetTempPath(), "pyRevitExtensionToggle_" + Guid.NewGuid().ToString("N"));
            _searchPath = Path.Combine(_tempRoot, "extensions");
            Directory.CreateDirectory(_searchPath);
            _previousPyRevitPathOverride = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar);
            _previousProgramDataPathOverride = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar);
            _previousIgnoreLocalConfig = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitIgnoreLocalConfigEnvVar);
            Environment.SetEnvironmentVariable(
                PyRevitLabsConsts.PyRevitPathOverrideEnvVar,
                Path.Combine(_tempRoot, "AppDataPyRevit"));
            Environment.SetEnvironmentVariable(
                PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar,
                Path.Combine(_tempRoot, "ProgramDataPyRevit"));
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitIgnoreLocalConfigEnvVar, "1");
            PyRevitInstallScope.ClearCachedInstallScope();
            PyRevitInstallScope.SetRuntimeInstallRoot(null);
            PyRevitConfigService.Reload();
            Directory.CreateDirectory(PyRevitLabsConsts.PyRevitPath);
            PyRevitExtensions.RegisterExtensionSearchPath(_searchPath);
        }

        /// <summary>Restores the environment and the install scope, then deletes the temporary root.</summary>
        [TearDown]
        public void Cleanup() {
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

        private void Install(string folderName, string name) {
            var path = Directory.CreateDirectory(Path.Combine(_searchPath, folderName)).FullName;
            if (name.Length > 0)
                File.WriteAllText(
                    Path.Combine(path, PyRevitConsts.ExtensionDefFileName),
                    $@"{{ ""name"": ""{name}"", ""type"": ""extension"" }}");
        }

        /// <summary>The value pyRevit finds for a folder, looked up like its extension parser does.</summary>
        private static bool? DisabledFor(string folderName) {
            PyRevitConfigService.Reload();
            var config = PyRevitConfigs.GetConfigFile();
            var section = config.ResolveExtensionSectionName(Path.GetFileNameWithoutExtension(folderName));
            return section is null
                ? null
                : config.GetSectionKeyValueOrDefault<bool?>(section, PyRevitConsts.ExtensionDisabledKey);
        }

        /// <summary>
        /// The metadata can be missing, as for many in-house extensions, or can give another name than the folder
        /// has.
        /// </summary>
        [TestCase("MyTool.extension", "", "MyTool")]
        [TestCase("MyLib.lib", "", "MyLib")]
        [TestCase("tool-dev.extension", "OtherName", "OtherName")]
        [TestCase("Same.extension", "Same", "Same")]
        public void DisableAndEnable_AreFoundForTheFolder(string folderName, string metadataName, string name) {
            Install(folderName, metadataName);

            PyRevitExtensions.DisableInstalledExtension(name);
            Assert.That(DisabledFor(folderName), Is.True);

            PyRevitExtensions.EnableInstalledExtension(name);
            Assert.That(DisabledFor(folderName), Is.False);
        }

        /// <summary>The section of the metadata name can belong to another extension.</summary>
        [Test]
        public void Disable_LeavesTheExtensionInAFolderWithThatNameAlone() {
            Install("tool-dev.extension", "OtherName");
            Install("OtherName.extension", "Third");

            PyRevitExtensions.DisableInstalledExtension("OtherName");

            Assert.That(DisabledFor("tool-dev.extension"), Is.True);
            Assert.That(DisabledFor("OtherName.extension"), Is.Null);
        }
    }
}
