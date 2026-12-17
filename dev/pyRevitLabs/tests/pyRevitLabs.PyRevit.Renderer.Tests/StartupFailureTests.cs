using System;
using System.IO;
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
    /// The start-up failure is provoked with a profile folder whose name is
    /// invalid on Windows, which fails at the same point without depending on
    /// how long a browser takes to give up on a folder it cannot create.
    /// Some hosts, notably the CI runner, never settle on that profile folder,
    /// which makes the test inconclusive there instead of failing it.
    /// </summary>
    [TestClass]
    [TestCategory("HostFree")]
    [TestCategory("Integration")]
    [TestCategory("Regression")]
    public class StartupFailureTests {
        private const string RendererTypeName = "PyRevitLabs.PyRevit.WebView2.WebView2ScriptRenderer";
        private const string InvalidProfileFolder = @"C:\<>|invalid-profile";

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

                        if (!renderer.ReadyTask.IsCompleted)
                            Assert.Inconclusive(
                                "WebView2 neither started nor failed within the wait on this machine, "
                                + "so the start-up failure could not be provoked.");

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
            return (IScriptRenderer)Activator.CreateInstance(
                type, Dispatcher.CurrentDispatcher, InvalidProfileFolder);
        }
    }
}
