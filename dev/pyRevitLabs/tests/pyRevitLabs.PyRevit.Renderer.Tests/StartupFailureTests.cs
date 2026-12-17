using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using PyRevitLabs.PyRevit.Renderer;
using pyRevitLabs.PyRevit.Runtime.Shared;

namespace PyRevitLabs.PyRevit.Renderer.Tests {
    /// <summary>
    /// Pins that a renderer whose runtime is installed but cannot start
    /// reports a failure the output window can fall back from.
    ///
    /// Regression for #4503: a disabled-but-installed WebView2 runtime passes
    /// the availability probe and then fails while the environment or the
    /// controller is created. That failure used to leave
    /// <see cref="IScriptRenderer.Failure"/> at <see cref="RendererFailure.None"/>,
    /// so the owner discarded the output instead of showing it as plain text.
    /// The start-up failure is provoked through the renderer's test seam,
    /// which throws before the environment is created. A real browser is not
    /// involved because its behavior on a folder it cannot use differs between
    /// hosts, and on some it neither starts nor fails.
    /// </summary>
    [TestClass]
    [TestCategory("HostFree")]
    [TestCategory("Integration")]
    [TestCategory("Regression")]
    public class StartupFailureTests {
        private const string RendererTypeName = "PyRevitLabs.PyRevit.WebView2.WebView2ScriptRenderer";
        private const string ProfileFolder = "start-up-failure-test";
        private const string SeamFieldName = "BeforeEnvironmentCreated";

        private IsolatedRendererFixture _fixture;
        private WebView2LoadContext _context;

        [TestInitialize]
        public void SetUp() {
            _fixture = IsolatedRendererFixture.Create();
            _context = new WebView2LoadContext(_fixture.IsolatedDirectory);
        }

        [TestCleanup]
        public void TearDown() {
            if (_fixture != null)
                _fixture.Dispose();
        }

        [TestMethod]
        public void Renderer_ReportsStartupFailedWhenTheBrowserCannotBeStarted() {
            StaTestRunner.Run(() => {
                var window = new Window {
                    Width = 320,
                    Height = 240,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10000,
                    Top = -10000,
                };

                try {
                    using (var renderer = CreateRenderer()) {
                        window.Content = renderer.Control;
                        window.Show();

                        renderer.EnsureReady(() => "about:blank");
                        renderer.WaitUntilReady(60000);

                        if (renderer.Failure == RendererFailure.RuntimeMissing)
                            Assert.Inconclusive(
                                "The WebView2 Evergreen runtime is not installed on this machine.");

                        Assert.AreEqual(
                            RendererFailure.StartupFailed,
                            renderer.Failure,
                            "A renderer that probed the runtime but could not start it must say so, "
                            + "otherwise the owner discards the output.");
                        Assert.IsTrue(renderer.InitializationFailed);
                        Assert.IsFalse(renderer.IsCoreReady);
                        Assert.IsFalse(renderer.IsDocumentReady);
                        Assert.IsTrue(
                            renderer.ReadyTask.IsCompleted,
                            "The owner must not be left waiting for a renderer that failed.");
                    }
                }
                finally {
                    window.Close();
                }
            });
        }

        private IScriptRenderer CreateRenderer() {
            var assembly = _context.LoadFromAssemblyPath(
                Path.Combine(_fixture.IsolatedDirectory, IsolatedRendererFixture.RendererAssemblyFileName));
            var type = assembly.GetType(RendererTypeName, throwOnError: true);
            var renderer = (IScriptRenderer)Activator.CreateInstance(
                type, Dispatcher.CurrentDispatcher, ProfileFolder);
            var seam = type.GetField(
                SeamFieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(seam, "The renderer must keep its start-up test seam.");
            Action failure = () => {
                throw new InvalidOperationException("The WebView2 environment could not be created.");
            };
            seam.SetValue(renderer, failure);
            return renderer;
        }
    }
}
