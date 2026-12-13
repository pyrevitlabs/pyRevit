using System;
using System.IO;
using LibGit2Sharp;
using pyRevitLabs.Common;
using pyRevitLabs.Configurations;
using pyRevitLabs.Configurations.Ini;
using pyRevitLabs.Configurations.Ini.Extensions;

namespace pyRevitLabs.PyRevit.Tests {
    /// <summary>
    /// Covers reading back the credential that <c>pyrevit extend --persist-credentials</c> sealed for an
    /// extension, and choosing between it and the credentials given on the command line, as
    /// <c>pyrevit extensions update</c> does.
    ///
    /// The config store is process-wide, so the fixture takes it over with a temp file and does not run in
    /// parallel.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Integration")]
    public class ExtensionStoredCredentialTests {
        private const string ExtensionName = "PrivateTool";
        private string _configPath;
        private string _extensionsRoot;
        private string _extensionPath;

        [SetUp]
        public void SetUp() {
            _configPath = Path.Combine(Path.GetTempPath(), $"extcred_{Guid.NewGuid():N}.ini");
            File.WriteAllText(_configPath, "[core]\n");
            PyRevitConfigStore.SetFactory(() => new ConfigurationBuilder(false).AddIniConfiguration(_configPath).Build());
            PyRevitConfigStore.Reload();

            _extensionsRoot = Path.Combine(Path.GetTempPath(), $"extcred_{Guid.NewGuid():N}");
            _extensionPath = Path.Combine(_extensionsRoot, ExtensionName + ".extension");
            Directory.CreateDirectory(_extensionPath);
        }

        [TearDown]
        public void TearDown() {
            PyRevitConfigStore.Reload();
            File.Delete(_configPath);
            foreach (var file in Directory.EnumerateFiles(_extensionsRoot, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_extensionsRoot, true);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown() => PyRevitConfigStore.Reset();

        [Test]
        public void GetStoredExtensionCredentials_WithNothingStored_ReturnsNull() {
            Assert.That(PyRevitExtensions.GetStoredExtensionCredentials(new PyRevitExtension(_extensionPath)), Is.Null);
        }

        [Test]
        public void GetStoredExtensionCredentials_AfterPersistingAToken_ReturnsTheTokenAsPassword() {
            PyRevitExtensions.SaveExtensionCredentials(
                ExtensionName, PyRevitExtensionTypes.UIExtension,
                new GitInstallerAccessTokenCredentials { AccessToken = "ghp_example" });

            var stored = (GitInstallerUsernamePasswordCredentials)PyRevitExtensions
                .GetStoredExtensionCredentials(new PyRevitExtension(_extensionPath));

            Assert.That(stored.Username, Is.EqualTo(PyRevitConsts.ExtensionTokenDefaultUsername));
            Assert.That(stored.Password, Is.EqualTo("ghp_example"));
        }

        [Test]
        public void GetStoredExtensionCredentials_AfterPersistingAPassword_ReturnsUsernameAndPassword() {
            PyRevitExtensions.SaveExtensionCredentials(
                ExtensionName, PyRevitExtensionTypes.UIExtension,
                new GitInstallerUsernamePasswordCredentials { Username = "alex", Password = "s3cret" });

            var stored = (GitInstallerUsernamePasswordCredentials)PyRevitExtensions
                .GetStoredExtensionCredentials(new PyRevitExtension(_extensionPath));

            Assert.That(stored.Username, Is.EqualTo("alex"));
            Assert.That(stored.Password, Is.EqualTo("s3cret"));
        }

        [Test]
        public void GetStoredExtensionCredentials_ForAnotherExtension_ReturnsNull() {
            PyRevitExtensions.SaveExtensionCredentials(
                "OtherTool", PyRevitExtensionTypes.UIExtension,
                new GitInstallerAccessTokenCredentials { AccessToken = "ghp_example" });

            Assert.That(PyRevitExtensions.GetStoredExtensionCredentials(new PyRevitExtension(_extensionPath)), Is.Null);
        }

        [Test]
        public void GetStoredExtensionCredentials_WhenTheValueCannotBeDecrypted_ThrowsInsteadOfReturningNull() {
            PyRevitConfigs.GetConfigFile().SetSectionKeyValue(
                ExtensionName + ".extension", PyRevitConsts.ExtensionCredentialKey, "bm90IGEgY3JlZGVudGlhbA==");

            var error = Assert.Throws<PyRevitException>(
                () => PyRevitExtensions.GetStoredExtensionCredentials(new PyRevitExtension(_extensionPath)));

            Assert.That(error.Message, Does.Contain(ExtensionName).And.Contain("--token"));
        }

        [Test]
        public void ResolveRemoteCredentials_WithGivenCredentials_UsesThemAndLeavesTheStoredOneAlone() {
            PyRevitExtensions.SaveExtensionCredentials(
                ExtensionName, PyRevitExtensionTypes.UIExtension,
                new GitInstallerAccessTokenCredentials { AccessToken = "stored" });
            var given = new GitInstallerAccessTokenCredentials { AccessToken = "given" };

            Assert.That(PyRevitExtensions.ResolveRemoteCredentials(new PyRevitExtension(_extensionPath), given), Is.SameAs(given));
        }

        [Test]
        public void ResolveRemoteCredentials_WithoutGivenCredentials_UsesTheStoredOne() {
            PyRevitExtensions.SaveExtensionCredentials(
                ExtensionName, PyRevitExtensionTypes.UIExtension,
                new GitInstallerAccessTokenCredentials { AccessToken = "stored" });

            var resolved = (GitInstallerUsernamePasswordCredentials)PyRevitExtensions
                .ResolveRemoteCredentials(new PyRevitExtension(_extensionPath), null);

            Assert.That(resolved.Password, Is.EqualTo("stored"));
        }

        [Test]
        public void ResolveRemoteCredentials_WithNothingGivenOrStored_ReturnsNull() {
            Assert.That(PyRevitExtensions.ResolveRemoteCredentials(new PyRevitExtension(_extensionPath), null), Is.Null);
        }

        [Test]
        public void ResolveRemoteCredentials_WhenTheOriginCarriesCredentials_IgnoresTheStoredOne() {
            PyRevitExtensions.SaveExtensionCredentials(
                ExtensionName, PyRevitExtensionTypes.UIExtension,
                new GitInstallerAccessTokenCredentials { AccessToken = "stored" });
            Repository.Init(_extensionPath);
            using (var repo = new Repository(_extensionPath))
                repo.Network.Remotes.Add("origin", "https://user:token@example.com/org/tool.git");

            Assert.That(PyRevitExtensions.ResolveRemoteCredentials(new PyRevitExtension(_extensionPath), null), Is.Null);
        }

        [Test]
        public void ResolveRemoteCredentials_WhenTheTrackedRemoteIsPlainAndOriginCarriesCredentials_UsesTheStoredOne() {
            StoreToken();
            InitRepositoryTracking(trackedRemote: "upstream", trackedUrl: "https://example.com/org/tool.git",
                                   otherRemote: "origin", otherUrl: "https://user:token@example.com/org/other.git");

            var resolved = (GitInstallerUsernamePasswordCredentials)PyRevitExtensions
                .ResolveRemoteCredentials(new PyRevitExtension(_extensionPath), null);

            Assert.That(resolved.Password, Is.EqualTo("stored"));
        }

        [Test]
        public void ResolveRemoteCredentials_WhenTheTrackedRemoteCarriesCredentialsAndOriginIsPlain_IgnoresTheStoredOne() {
            StoreToken();
            InitRepositoryTracking(trackedRemote: "upstream", trackedUrl: "https://user:token@example.com/org/tool.git",
                                   otherRemote: "origin", otherUrl: "https://example.com/org/other.git");

            Assert.That(PyRevitExtensions.ResolveRemoteCredentials(new PyRevitExtension(_extensionPath), null), Is.Null);
        }

        private void StoreToken() {
            PyRevitExtensions.SaveExtensionCredentials(
                ExtensionName, PyRevitExtensionTypes.UIExtension,
                new GitInstallerAccessTokenCredentials { AccessToken = "stored" });
        }

        private void InitRepositoryTracking(string trackedRemote, string trackedUrl, string otherRemote, string otherUrl) {
            Repository.Init(_extensionPath);
            using var repo = new Repository(_extensionPath);
            File.WriteAllText(Path.Combine(_extensionPath, "file.txt"), "content");
            Commands.Stage(repo, "file.txt");
            var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
            repo.Commit("first", author, author);
            repo.Network.Remotes.Add(otherRemote, otherUrl);
            repo.Network.Remotes.Add(trackedRemote, trackedUrl);
            repo.Branches.Update(repo.Head, branch => branch.Remote = trackedRemote,
                                 branch => branch.UpstreamBranch = repo.Head.CanonicalName);
        }
    }
}
