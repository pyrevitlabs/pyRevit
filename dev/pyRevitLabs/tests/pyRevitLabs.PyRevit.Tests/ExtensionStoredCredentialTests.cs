using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using LibGit2Sharp;
using pyRevitLabs.Common;
using pyRevitLabs.Configurations;
using pyRevitLabs.Configurations.Ini;
using pyRevitLabs.Configurations.Ini.Extensions;
using pyRevitLabs.Configurations.Security;

namespace pyRevitLabs.PyRevit.Tests {
    /// <summary>
    /// Covers reading back the credential that <c>pyrevit extend --persist-credentials</c> sealed for an
    /// extension, choosing between it and the credentials given on the command line, as
    /// <c>pyrevit extensions update</c> does, and sending it only to the host it was saved for.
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

        /// <summary>
        /// A credential saved for one host is not sent after the extension's remote was pointed at another, and
        /// works again once the remote is back (#4466).
        /// </summary>
        [Test]
        [Category("Regression")]
        public void ResolveRemoteCredentials_WhenTheRemoteMovedToAnotherHost_DoesNotReturnTheStoredOne() {
            StoreToken("https://github.com/org/tool.git");
            InitRepositoryTracking(trackedRemote: "origin", trackedUrl: "https://evil.example/org/tool.git",
                                   otherRemote: "other", otherUrl: "https://github.com/org/tool.git");
            var extension = new PyRevitExtension(_extensionPath);

            var elsewhere = PyRevitExtensions.ResolveRemoteCredentials(extension, null);
            extension.SetOrigin("https://github.com/org/renamed.git");
            var back = PyRevitExtensions.ResolveRemoteCredentials(extension, null);

            Assert.That(elsewhere, Is.Null);
            Assert.That(((GitInstallerUsernamePasswordCredentials)back).Password, Is.EqualTo("stored"));
        }

        /// <summary>
        /// A credential that pyRevit 7.2 stored has no host yet. It was used for the old origin, so it stays there
        /// and the new one never sees it (#4466).
        /// </summary>
        [Test]
        [Category("Regression")]
        public void SetOrigin_WithACredentialThatHasNoHost_KeepsItForTheOldOrigin() {
            StoreToken();
            InitRepositoryTracking(trackedRemote: "origin", trackedUrl: "https://github.com/org/tool.git",
                                   otherRemote: "other", otherUrl: "https://evil.example/org/tool.git");
            var extension = new PyRevitExtension(_extensionPath);

            extension.SetOrigin("https://evil.example/org/tool.git");

            Assert.That(StoredCredential().Host, Is.EqualTo("https://github.com"));
            Assert.That(PyRevitExtensions.ResolveRemoteCredentials(extension, null), Is.Null);
        }

        /// <summary>
        /// When the host can't be stored, the new origin would get the credential, so the origin stays.
        /// </summary>
        [Test]
        public void SetOrigin_WhenTheHostCanNotBeStored_KeepsTheOrigin() {
            StoreToken();
            InitRepositoryTracking(trackedRemote: "origin", trackedUrl: "https://github.com/org/tool.git",
                                   otherRemote: "other", otherUrl: "https://evil.example/org/tool.git");
            var extension = new PyRevitExtension(_extensionPath);
            File.SetAttributes(_configPath, FileAttributes.ReadOnly);
            try {
                var refused = Assert.Throws<PyRevitException>(() => extension.SetOrigin("https://evil.example/org/tool.git"));
                Assert.That(refused!.Message, Does.Contain("https://github.com"));
            }
            finally {
                File.SetAttributes(_configPath, FileAttributes.Normal);
            }

            Assert.That(extension.Origin, Is.EqualTo("https://github.com/org/tool.git"));
        }

        /// <summary>
        /// Another process can have stored the host already. The loaded config doesn't know that, and still has
        /// the credential without it.
        /// </summary>
        [Test]
        public void SetOrigin_WhenAnotherProcessStoredTheHost_DoesNotSendTheOldCopy() {
            StoreToken();
            var tied = StoredCredential();
            tied.Host = "https://github.com";
            var other = IniConfiguration.Create(_configPath);
            other.SetValue(SectionName, PyRevitConsts.ExtensionCredentialKey, ExtensionCredentialProtector.Protect(tied));
            other.SaveConfiguration();
            InitRepositoryTracking(trackedRemote: "origin", trackedUrl: "https://github.com/org/tool.git",
                                   otherRemote: "other", otherUrl: "https://evil.example/org/tool.git");
            var extension = new PyRevitExtension(_extensionPath);

            extension.SetOrigin("https://evil.example/org/tool.git");

            Assert.That(PyRevitExtensions.ResolveRemoteCredentials(extension, null), Is.Null);
        }

        /// <summary>
        /// Without a url to compare with, or without a credential that can be read, there is nothing to tie. The
        /// origin changes all the same.
        /// </summary>
        [TestCase("D:/repos/tool", true)]
        [TestCase("https://github.com/org/tool.git", false)]
        public void SetOrigin_WithNothingToTie_ChangesOnlyTheOrigin(string oldOrigin, bool readable) {
            StoreToken();
            if (!readable)
                PyRevitConfigs.GetConfigFile().SetSectionKeyValue(SectionName, PyRevitConsts.ExtensionCredentialKey, "altered");
            var before = File.ReadAllText(_configPath);
            InitRepositoryTracking(trackedRemote: "origin", trackedUrl: oldOrigin,
                                   otherRemote: "other", otherUrl: "https://github.com/org/tool.git");
            var extension = new PyRevitExtension(_extensionPath);

            extension.SetOrigin("https://git.example.com/org/tool.git");

            Assert.That(extension.Origin, Is.EqualTo("https://git.example.com/org/tool.git"));
            Assert.That(File.ReadAllText(_configPath), Is.EqualTo(before));
        }

        /// <summary>
        /// Deleting an extension drops its credential, so the next extension with that folder name doesn't get
        /// it (#4466). Other settings of the extension stay, as before.
        /// </summary>
        [Test]
        [Category("Regression")]
        public void UninstallExtension_RemovesTheStoredCredential() {
            StoreToken("https://github.com/org/tool.git");
            var config = PyRevitConfigs.GetConfigFile();
            config.SetSectionKeyValue(SectionName, PyRevitConsts.ExtensionDisabledKey, true);
            config.SetSectionKeyValue(SectionName, PyRevitConsts.ExtensionTokenKey, "plaintext");

            PyRevitExtensions.UninstallExtension(new PyRevitExtension(_extensionPath));

            var written = File.ReadAllText(_configPath);
            Assert.That(Directory.Exists(_extensionPath), Is.False);
            Assert.That(written, Does.Not.Contain(PyRevitConsts.ExtensionCredentialKey)
                                     .And.Not.Contain("plaintext")
                                     .And.Not.Contain(PyRevitConsts.ExtensionPrivateRepoKey));
            Assert.That(written, Does.Contain(PyRevitConsts.ExtensionDisabledKey));
        }

        /// <summary>
        /// Deleting an extension takes a while, and changes only its own credential in the config file, so what
        /// another process saved in the meantime stays.
        /// </summary>
        [Test]
        public void UninstallExtension_WhenTheConfigChangedMeanwhile_KeepsTheChange() {
            StoreToken("https://github.com/org/tool.git");
            var other = IniConfiguration.Create(_configPath);
            other.SetValue("core", "changed_meanwhile", true);
            other.SaveConfiguration();

            PyRevitExtensions.UninstallExtension(new PyRevitExtension(_extensionPath));

            var written = IniConfiguration.Create(_configPath);
            Assert.That(written.GetValueOrDefault<bool>("core", "changed_meanwhile"), Is.True);
            Assert.That(written.HasSectionKey(SectionName, PyRevitConsts.ExtensionCredentialKey), Is.False);
        }

        /// <summary>
        /// A credential that another session saved after this process loaded the config goes too.
        /// </summary>
        [Test]
        public void UninstallExtension_WhenTheCredentialWasStoredMeanwhile_RemovesIt() {
            PyRevitConfigs.GetConfigFile();
            var other = IniConfiguration.Create(_configPath);
            other.SetValue(SectionName, PyRevitConsts.ExtensionCredentialKey, "stored-meanwhile");
            other.SaveConfiguration();

            PyRevitExtensions.UninstallExtension(new PyRevitExtension(_extensionPath));

            Assert.That(File.ReadAllText(_configPath), Does.Not.Contain("stored-meanwhile"));
        }

        /// <summary>
        /// The loaded config is saved as a whole, so a credential left in it would come back with the next
        /// setting.
        /// </summary>
        [Test]
        public void UninstallExtension_WhenTheCredentialIsOnlyInTheLoadedConfig_DoesNotBringItBack() {
            StoreToken("https://github.com/org/tool.git");
            var other = IniConfiguration.Create(_configPath);
            other.RemoveOption(SectionName, PyRevitConsts.ExtensionCredentialKey);
            other.RemoveOption(SectionName, PyRevitConsts.ExtensionPrivateRepoKey);
            other.SaveConfiguration();

            PyRevitExtensions.UninstallExtension(new PyRevitExtension(_extensionPath));
            PyRevitConfigs.GetConfigFile().SetSectionKeyValue("core", "saved_later", true);

            var written = File.ReadAllText(_configPath);
            Assert.That(written, Does.Contain("saved_later").And.Not.Contain(PyRevitConsts.ExtensionCredentialKey));
        }

        /// <summary>
        /// Opening a broken config file for writing replaces it with an empty one, which would cost the user all
        /// other settings.
        /// </summary>
        [Test]
        public void UninstallExtension_WhenTheConfigBrokeMeanwhile_LeavesTheFileInPlace() {
            StoreToken("https://github.com/org/tool.git");
            File.WriteAllText(_configPath, "[core]\nthis line has no assignment\n");

            PyRevitExtensions.UninstallExtension(new PyRevitExtension(_extensionPath));

            Assert.That(File.ReadAllText(_configPath), Does.Contain("this line has no assignment"));
        }

        /// <summary>
        /// A read-only config can't be cleaned up. The extension is deleted all the same, and the loaded config
        /// still says what the file says.
        /// </summary>
        [Test]
        public void UninstallExtension_WithAReadOnlyConfig_KeepsTheCredentialAndDoesNotThrow() {
            StoreToken("https://github.com/org/tool.git");
            File.SetAttributes(_configPath, FileAttributes.ReadOnly);
            try {
                PyRevitExtensions.UninstallExtension(new PyRevitExtension(_extensionPath));
            }
            finally {
                File.SetAttributes(_configPath, FileAttributes.Normal);
            }

            Assert.That(Directory.Exists(_extensionPath), Is.False);
            Assert.That(StoredCredential().Secret, Is.EqualTo("stored"));
        }

        /// <summary>
        /// A credential that pyRevit 7.2 stored has no host. It is tied to the host that asked for it and let it
        /// in, and not to one that never asked (#4466).
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        [Category("Regression")]
        public void CheckExtensionUpdate_WithACredentialThatHasNoHost_RemembersTheHostThatAcceptedIt(bool asksForLogin) {
            StoreToken(repoUrl: null);
            var served = InitServedRepository();
            using var server = new HttpListener();
            var url = ServeOverHttp(server, served, asksForLogin);
            Repository.Clone(served, _extensionPath);
            using (var repo = new Repository(_extensionPath))
                repo.Network.Remotes.Update("origin", remote => remote.Url = url + "/tool.git");

            PyRevitExtensions.CheckExtensionUpdate(new PyRevitExtension(_extensionPath));

            Assert.That(StoredCredential().Host, Is.EqualTo(asksForLogin ? url : ""));
            Assert.That(StoredCredential().Secret, Is.EqualTo("stored"));
        }

        /// <summary>Asking for the stored credential directly gets the same check as an update (#4466).</summary>
        [Test]
        [Category("Regression")]
        public void GetStoredExtensionCredentials_WhenTheRemoteMovedToAnotherHost_ReturnsNull() {
            StoreToken("https://github.com/org/tool.git");
            InitRepositoryTracking(trackedRemote: "origin", trackedUrl: "https://evil.example/org/tool.git",
                                   otherRemote: "other", otherUrl: "https://github.com/org/tool.git");

            Assert.That(PyRevitExtensions.GetStoredExtensionCredentials(new PyRevitExtension(_extensionPath)), Is.Null);
        }

        /// <summary>
        /// A credential for a url that never asks for one would be kept without a host, and then go to the next
        /// repository with the extension's name.
        /// </summary>
        [TestCase("git@github.com:org/tool.git")]
        [TestCase(@"D:\repos\tool")]
        public void SaveExtensionCredentials_ForAUrlThatIsNotAWebUrl_StoresNothing(string repoUrl) {
            Assert.Throws<PyRevitException>(() => StoreToken(repoUrl));

            Assert.That(File.ReadAllText(_configPath), Does.Not.Contain(PyRevitConsts.ExtensionCredentialKey));
        }

        /// <summary>
        /// Opening a broken config file for writing moves it aside, so it is only read to compare the credential.
        /// </summary>
        [Test]
        public void CheckExtensionUpdate_WhenTheConfigBrokeDuringTheFetch_LeavesTheFileInPlace() {
            StoreToken(repoUrl: null);
            var served = InitServedRepository();
            using var server = new HttpListener();
            var url = ServeOverHttp(server, served, asksForLogin: true, duringFetch: () =>
                File.WriteAllText(_configPath, "[core]\nthis line has no assignment\n"));
            Repository.Clone(served, _extensionPath);
            using (var repo = new Repository(_extensionPath))
                repo.Network.Remotes.Update("origin", remote => remote.Url = url + "/tool.git");

            PyRevitExtensions.CheckExtensionUpdate(new PyRevitExtension(_extensionPath));

            Assert.That(File.ReadAllText(_configPath), Does.Contain("this line has no assignment"));
        }

        /// <summary>
        /// Storing the host writes only that value, so what another process saved during the fetch survives, a
        /// new token included.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void CheckExtensionUpdate_WhenTheConfigChangedDuringTheFetch_KeepsTheChange(bool rotated) {
            StoreToken(repoUrl: null);
            var served = InitServedRepository();
            using var server = new HttpListener();
            var url = ServeOverHttp(server, served, asksForLogin: true, duringFetch: () => {
                var other = IniConfiguration.Create(_configPath);
                other.SetValue("core", "changed_meanwhile", true);
                if (rotated)
                    other.SetValue(SectionName, PyRevitConsts.ExtensionCredentialKey, "rotated");
                other.SaveConfiguration();
            });
            Repository.Clone(served, _extensionPath);
            using (var repo = new Repository(_extensionPath))
                repo.Network.Remotes.Update("origin", remote => remote.Url = url + "/tool.git");

            PyRevitExtensions.CheckExtensionUpdate(new PyRevitExtension(_extensionPath));

            var written = IniConfiguration.Create(_configPath);
            Assert.That(written.GetValueOrDefault<bool>("core", "changed_meanwhile"), Is.True);
            var credential = written.GetValueOrDefault<string>(SectionName, PyRevitConsts.ExtensionCredentialKey);
            if (rotated)
                Assert.That(credential, Is.EqualTo("rotated"));
            else
                Assert.That(ExtensionCredentialProtector.Unprotect(credential).Host, Is.EqualTo(url));
        }

        private static string SectionName => ExtensionName + ".extension";

        private static ExtensionCredential StoredCredential() => ExtensionCredentialProtector.Unprotect(
            PyRevitConfigs.GetConfigFile().GetSectionKeyValueOrDefault<string>(
                SectionName, PyRevitConsts.ExtensionCredentialKey, null));

        private static void StoreToken(string? repoUrl = null) {
            PyRevitExtensions.SaveExtensionCredentials(
                ExtensionName, PyRevitExtensionTypes.UIExtension,
                new GitInstallerAccessTokenCredentials { AccessToken = "stored" }, repoUrl);
        }

        private string InitServedRepository() {
            var path = Path.Combine(_extensionsRoot, "served");
            Repository.Init(path);
            using var repo = new Repository(path);
            File.WriteAllText(Path.Combine(path, "file.txt"), "content");
            Commands.Stage(repo, "file.txt");
            var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
            repo.Commit("first", author, author);
            return path;
        }

        /// <summary>
        /// Serves the refs of a repository the way git's smart http protocol lists them, which is all that a
        /// fetch without new commits reads.
        /// </summary>
        /// <returns>The scheme, host and port of the server.</returns>
        private static string ServeOverHttp(HttpListener listener, string repoPath, bool asksForLogin, Action? duringFetch = null) {
            string head, branch;
            using (var repo = new Repository(repoPath)) {
                head = repo.Head.Tip.Sha;
                branch = repo.Head.CanonicalName;
            }
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var host = $"http://127.0.0.1:{port}";
            listener.Prefixes.Add(host + "/");
            listener.Start();

            string Line(string text) => (text.Length + 4).ToString("x4") + text;
            var refs = Line("# service=git-upload-pack\n") + "0000"
                       + Line($"{head} HEAD\0symref=HEAD:{branch} agent=test\n") + Line($"{head} {branch}\n") + "0000";
            Task.Run(() => {
                try {
                    while (true) {
                        var context = listener.GetContext();
                        if (asksForLogin && context.Request.Headers["Authorization"] == null) {
                            context.Response.StatusCode = 401;
                            context.Response.AddHeader("WWW-Authenticate", "Basic realm=\"tool\"");
                        }
                        else {
                            duringFetch?.Invoke();
                            context.Response.ContentType = "application/x-git-upload-pack-advertisement";
                            var body = Encoding.ASCII.GetBytes(refs);
                            context.Response.OutputStream.Write(body, 0, body.Length);
                        }
                        context.Response.Close();
                    }
                }
                catch (Exception stopped) when (stopped is HttpListenerException or ObjectDisposedException or InvalidOperationException) {
                }
            });
            return host;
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
