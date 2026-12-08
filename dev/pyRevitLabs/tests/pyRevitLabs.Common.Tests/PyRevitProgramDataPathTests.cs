using System;
using System.IO;

using NUnit.Framework;

using pyRevitLabs.Common;

namespace pyRevitLabs.Common.Tests {
    /// <summary>
    /// Regression for #4355: an appdata override alone must not leave the all-users config folder on the real
    /// <c>%ProgramData%\pyRevit</c>, which a fresh user config would otherwise be seeded from.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Unit")]
    [Category("Regression")]
    public class PyRevitProgramDataPathTests {
        private const string AppDataOverride = @"C:\scratch\appdata";
        private const string ProgramDataOverride = @"C:\scratch\programdata";

        private string? _previousAppDataOverride;
        private string? _previousProgramDataOverride;

        /// <summary>Saves both overrides so each test starts from neither being set.</summary>
        [SetUp]
        public void ClearOverrides() {
            _previousAppDataOverride = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar);
            _previousProgramDataOverride = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar);
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, null);
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar, null);
        }

        /// <summary>Restores both overrides.</summary>
        [TearDown]
        public void RestoreOverrides() {
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, _previousAppDataOverride);
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar, _previousProgramDataOverride);
        }

        /// <summary>Without overrides the folder is the machine's programdata folder.</summary>
        [Test]
        public void WithoutOverridesTheRealProgramDataFolderIsUsed() {
            Assert.That(PyRevitLabsConsts.PyRevitProgramDataPath,
                        Is.EqualTo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "pyRevit")));
        }

        /// <summary>An appdata override alone moves the folder under it.</summary>
        [Test]
        public void AnAppDataOverrideAloneMovesTheProgramDataFolderUnderIt() {
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, AppDataOverride);

            Assert.That(PyRevitLabsConsts.PyRevitProgramDataPath,
                        Is.EqualTo(Path.Combine(AppDataOverride, PyRevitLabsConsts.ProgramDataOverrideSubfolder)));
        }

        /// <summary>An explicit programdata override wins over the appdata one.</summary>
        [Test]
        public void AProgramDataOverrideWinsOverTheAppDataOverride() {
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, AppDataOverride);
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar, ProgramDataOverride);

            Assert.That(PyRevitLabsConsts.PyRevitProgramDataPath, Is.EqualTo(ProgramDataOverride));
        }
    }
}
