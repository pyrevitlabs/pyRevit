using pyRevitLabs.Common;

namespace pyRevitLabs.Common.Tests {
    /// <summary>
    /// Regression tests for #4612: <c>pyrevit env</c> must not report a modern .NET runtime as .NET Framework.
    /// </summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Integration")]
    [Category("Regression")]
    public class UserEnvDotNetVersionTests {
        /// <summary>.NET Framework stays on 4.x, whatever newer runtimes the machine has.</summary>
        [Test]
        public void GetInstalledDotNetFrameworkVersion_ReportsFramework4() {
            Assert.That(UserEnv.GetInstalledDotNetFrameworkVersion().Major, Is.EqualTo(4));
        }

        /// <summary>The runtime version is the modern .NET the dotnet CLI lists.</summary>
        [Test]
        public void GetInstalledDotNetRuntimeVersion_ReportsModernRuntime() {
            Assert.That(UserEnv.GetInstalledDotNetRuntimeVersion().Major, Is.GreaterThanOrEqualTo(8));
        }
    }
}
