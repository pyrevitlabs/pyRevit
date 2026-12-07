using System;
using System.IO;

using NUnit.Framework;

using pyRevitLabs.Common;
using pyRevitLabs.Configurations.Ini;
using pyRevitLabs.PyRevit;

namespace pyRevitLabs.PyRevit.Integration.Tests {
    /// <summary>Tests seeding the machine-wide configuration from the active configuration.</summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Integration")]
    public class PyRevitConfigsSeedTests {
        private const string ConfigContent = "[core]\r\nuserlocale = en_us\r\n";

        private string _tempRoot;
        private string _previousPyRevitPathOverride;
        private string _previousProgramDataPathOverride;
        private string _previousConfigScopeOverride;

        /// <summary>Isolates each test in a temporary root and saves the config environment overrides it changes.</summary>
        [SetUp]
        public void Setup() {
            _tempRoot = Path.Combine(Path.GetTempPath(), "pyRevitConfigsSeed_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
            _previousPyRevitPathOverride = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar);
            _previousProgramDataPathOverride = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar);
            _previousConfigScopeOverride = Environment.GetEnvironmentVariable(PyRevitInstallScope.ConfigScopeEnvVar);
            ClearConfigState();
        }

        /// <summary>Restores the saved environment overrides and install scope, then deletes the temporary root.</summary>
        [TearDown]
        public void Cleanup() {
            ClearConfigState();
            Environment.SetEnvironmentVariable(
                PyRevitLabsConsts.PyRevitPathOverrideEnvVar,
                _previousPyRevitPathOverride);
            Environment.SetEnvironmentVariable(
                PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar,
                _previousProgramDataPathOverride);
            Environment.SetEnvironmentVariable(
                PyRevitInstallScope.ConfigScopeEnvVar,
                _previousConfigScopeOverride);
            PyRevitInstallScope.ClearCachedInstallScope();
            PyRevitInstallScope.SetRuntimeInstallRoot(null);
            PyRevitConfigService.Reload();
            FixtureDirectory.Delete(_tempRoot);
        }

        /// <summary>Seeding succeeds without touching the config when the user and machine configs are the same writable file.</summary>
        [Test]
        public void TrySeedConfig_SameWritablePath_ReturnsTrueAndPreservesConfig() {
            SetScope(PyRevitInstallScope.ConfigScopeAllUsers);
            SetConfigRoots(_tempRoot, _tempRoot);
            string configFile = CreateConfig(_tempRoot, ConfigContent);

            Assert.That(Path.GetFullPath(PyRevitConsts.ConfigFilePath), Is.EqualTo(Path.GetFullPath(configFile)));
            Assert.That(Path.GetFullPath(PyRevitConsts.AdminConfigFilePath), Is.EqualTo(Path.GetFullPath(configFile)));
            Assert.That(PyRevitConfigs.TrySeedConfig(), Is.True);
            Assert.That(File.ReadAllText(configFile), Is.EqualTo(ConfigContent));
            Assert.That(IsReadOnly(configFile), Is.False);
        }

        /// <summary>Seeding with a lock onto the same file keeps its content and marks it read-only.</summary>
        [Test]
        public void TrySeedConfig_SameWritablePathWithLock_ReturnsTrueAndSetsReadOnly() {
            SetScope(PyRevitInstallScope.ConfigScopeAllUsers);
            SetConfigRoots(_tempRoot, _tempRoot);
            string configFile = CreateConfig(_tempRoot, ConfigContent);

            Assert.That(IsReadOnly(configFile), Is.False);
            Assert.That(PyRevitConfigs.TrySeedConfig(lockSeedConfig: true), Is.True);
            Assert.That(IsReadOnly(configFile), Is.True);
            Assert.That(File.ReadAllText(configFile), Is.EqualTo(ConfigContent));
        }

        /// <summary>Seeding creates the missing machine folder and copies the user config there as a writable file.</summary>
        [Test]
        public void TrySeedConfig_DifferentPath_CreatesTargetDirectoryAndCopiesConfig() {
            SetScope(PyRevitInstallScope.ConfigScopePerUser);
            string userRoot = Path.Combine(_tempRoot, "AppDataPyRevit");
            string machineRoot = Path.Combine(_tempRoot, "ProgramDataPyRevit");
            SetConfigRoots(userRoot, machineRoot);
            string configFile = CreateConfig(userRoot, ConfigContent);
            string machineConfigFile = Path.Combine(machineRoot, PyRevitLabsConsts.DefaultConfigsFileName);

            Assert.That(Directory.Exists(machineRoot), Is.False);
            Assert.That(PyRevitConfigs.TrySeedConfig(), Is.True);
            Assert.That(File.Exists(machineConfigFile), Is.True);
            Assert.That(File.ReadAllText(machineConfigFile), Is.EqualTo(ConfigContent));
            Assert.That(IsReadOnly(machineConfigFile), Is.False);
        }

        /// <summary>Seeding with a lock copies the user config to the machine path and marks the copy read-only.</summary>
        [Test]
        public void TrySeedConfig_DifferentPathWithLock_CopiesAndSetsReadOnly() {
            SetScope(PyRevitInstallScope.ConfigScopePerUser);
            string userRoot = Path.Combine(_tempRoot, "AppDataPyRevit");
            string machineRoot = Path.Combine(_tempRoot, "ProgramDataPyRevit");
            SetConfigRoots(userRoot, machineRoot);
            string configFile = CreateConfig(userRoot, ConfigContent);
            string machineConfigFile = Path.Combine(machineRoot, PyRevitLabsConsts.DefaultConfigsFileName);

            Assert.That(PyRevitConfigs.TrySeedConfig(lockSeedConfig: true), Is.True);
            Assert.That(File.ReadAllText(machineConfigFile), Is.EqualTo(ConfigContent));
            Assert.That(IsReadOnly(machineConfigFile), Is.True);
        }

        /// <summary>Seeding over a machine config keeps its administrator pins and takes everything else from the user config.</summary>
        [Test]
        public void TrySeedConfig_DifferentPath_KeepsTheMachineConfigsAdminPins() {
            SetScope(PyRevitInstallScope.ConfigScopePerUser);
            string userRoot = Path.Combine(_tempRoot, "AppDataPyRevit");
            string machineRoot = Path.Combine(_tempRoot, "ProgramDataPyRevit");
            SetConfigRoots(userRoot, machineRoot);
            CreateConfig(userRoot, ConfigContent);
            string machineConfigFile = CreateConfig(
                machineRoot, "[core]\r\nuserlocale = de_de\r\n[agent.admin]\r\nenabled = false\r\npolicy = \"ask\"\r\n");

            Assert.That(PyRevitConfigs.TrySeedConfig(), Is.True);

            var pins = AgentAdminPolicy.Load(machineConfigFile);
            Assert.That(pins.Enabled, Is.EqualTo("false"));
            Assert.That(pins.Policy, Is.EqualTo("ask"));
            Assert.That(File.ReadAllText(machineConfigFile), Does.Contain("en_us"));
            Assert.That(File.ReadAllText(machineConfigFile), Does.Not.Contain("de_de"));
        }

        /// <summary>Seeding never carries administrator pins from the user config into the machine config.</summary>
        [Test]
        public void TrySeedConfig_DifferentPath_DoesNotCopyTheUserConfigsAdminPins() {
            SetScope(PyRevitInstallScope.ConfigScopePerUser);
            string userRoot = Path.Combine(_tempRoot, "AppDataPyRevit");
            string machineRoot = Path.Combine(_tempRoot, "ProgramDataPyRevit");
            SetConfigRoots(userRoot, machineRoot);
            CreateConfig(userRoot, ConfigContent + "[agent.admin]\r\nenabled = true\r\nreckless = true\r\n");
            string machineConfigFile = Path.Combine(machineRoot, PyRevitLabsConsts.DefaultConfigsFileName);

            Assert.That(PyRevitConfigs.TrySeedConfig(), Is.True);

            Assert.That(AgentAdminPolicy.Load(machineConfigFile).IsEmpty, Is.True);
            Assert.That(File.ReadAllText(machineConfigFile), Does.Contain("en_us"));
        }

        /// <summary>Seeding with a lock over a machine config that holds pins keeps them and marks the result read-only.</summary>
        [Test]
        public void TrySeedConfig_DifferentPathWithLock_KeepsPinsAndSetsReadOnly() {
            SetScope(PyRevitInstallScope.ConfigScopePerUser);
            string userRoot = Path.Combine(_tempRoot, "AppDataPyRevit");
            string machineRoot = Path.Combine(_tempRoot, "ProgramDataPyRevit");
            SetConfigRoots(userRoot, machineRoot);
            CreateConfig(userRoot, ConfigContent);
            string machineConfigFile = CreateConfig(machineRoot, "[agent.admin]\r\nreckless = false\r\n");

            try {
                Assert.That(PyRevitConfigs.TrySeedConfig(lockSeedConfig: true), Is.True);

                Assert.That(AgentAdminPolicy.Load(machineConfigFile).Reckless, Is.EqualTo("false"));
                Assert.That(File.ReadAllText(machineConfigFile), Does.Contain("en_us"));
                Assert.That(IsReadOnly(machineConfigFile), Is.True);
            }
            finally {
                File.SetAttributes(machineConfigFile, FileAttributes.Normal);
            }
        }

        /// <summary>Seeding refuses to replace a machine config it can't parse, so pins in it aren't lost.</summary>
        [Test]
        public void TrySeedConfig_UnparseableMachineConfig_ThrowsAndLeavesItAlone() {
            SetScope(PyRevitInstallScope.ConfigScopePerUser);
            string userRoot = Path.Combine(_tempRoot, "AppDataPyRevit");
            string machineRoot = Path.Combine(_tempRoot, "ProgramDataPyRevit");
            SetConfigRoots(userRoot, machineRoot);
            CreateConfig(userRoot, ConfigContent);
            const string broken = "[agent.admin]\r\nenabled = false\r\nthis line is not ini\r\n";
            string machineConfigFile = CreateConfig(machineRoot, broken);

            Assert.Throws<PyRevitException>(() => PyRevitConfigs.TrySeedConfig());
            Assert.That(File.ReadAllText(machineConfigFile), Is.EqualTo(broken));
        }

        /// <summary>Seeding from a user config it can't parse refuses, says why, and leaves both configs alone.</summary>
        [Test]
        public void TrySeedConfig_UnparseableUserConfig_ThrowsWithTheReasonAndLeavesBothAlone() {
            SetScope(PyRevitInstallScope.ConfigScopePerUser);
            string userRoot = Path.Combine(_tempRoot, "AppDataPyRevit");
            string machineRoot = Path.Combine(_tempRoot, "ProgramDataPyRevit");
            SetConfigRoots(userRoot, machineRoot);
            const string broken = "[core]\r\nthis line is not ini\r\n";
            string userConfigFile = CreateConfig(userRoot, broken);
            const string machine = "[agent.admin]\r\nenabled = false\r\n";
            string machineConfigFile = CreateConfig(machineRoot, machine);

            var error = Assert.Throws<PyRevitException>(() => PyRevitConfigs.TrySeedConfig());

            Assert.That(error.InnerException?.Message, Does.Contain(userConfigFile));
            Assert.That(File.ReadAllText(userConfigFile), Is.EqualTo(broken));
            Assert.That(File.ReadAllText(machineConfigFile), Is.EqualTo(machine));
            Assert.That(Directory.GetFiles(machineRoot), Has.Length.EqualTo(1));
            Assert.That(Directory.GetFiles(userRoot), Has.Length.EqualTo(1));
        }

        private void SetConfigRoots(string userRoot, string machineRoot) {
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, userRoot);
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar, machineRoot);
            PyRevitInstallScope.ClearCachedInstallScope();
            PyRevitConfigService.Reload();
        }

        private void SetScope(string scope) {
            Environment.SetEnvironmentVariable(PyRevitInstallScope.ConfigScopeEnvVar, scope);
            PyRevitInstallScope.ClearCachedInstallScope();
        }

        private static string CreateConfig(string configRoot, string content) {
            Directory.CreateDirectory(configRoot);
            string configFile = Path.Combine(configRoot, PyRevitLabsConsts.DefaultConfigsFileName);
            File.WriteAllText(configFile, content);
            return configFile;
        }

        private static bool IsReadOnly(string configFile) =>
            (File.GetAttributes(configFile) & FileAttributes.ReadOnly) != 0;

        private static void ClearConfigState() {
            PyRevitConfigService.Reload();
            PyRevitInstallScope.ClearCachedInstallScope();
            PyRevitInstallScope.SetRuntimeInstallRoot(null);
        }
    }
}
