using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using PyRevitLabs.PyRevit.Renderer;
using pyRevitLabs.NLog;
using pyRevitLabs.NLog.Config;
using pyRevitLabs.NLog.Targets;
using pyRevitLabs.PyRevit.Runtime.Shared;

namespace PyRevitLabs.PyRevit.Renderer.Tests {
    /// <summary>
    /// A view the browser gave up on because a script kept the UI thread busy while it started.
    /// Regression for #4420: the window counted this as a permanent start-up failure.
    /// </summary>
    /// <remarks>
    /// The browser gives up after a little more than a minute. The tests throw what the WebView2
    /// control throws then, through the renderer's test seam, instead of blocking for that long.
    /// </remarks>
    [TestClass]
    [TestCategory("HostFree")]
    [TestCategory("Integration")]
    [TestCategory("Regression")]
    public class BusyHostStartTests {
        private const string RendererTypeName = "PyRevitLabs.PyRevit.WebView2.WebView2ScriptRenderer";
        private const string ProfileFolder = "busy-host-start-test";
        private const string SeamFieldName = "BeforeEnvironmentCreated";
        private const int InvalidState = unchecked((int)0x8007139F);
        private const int AccessDenied = unchecked((int)0x80070005);

        /// <summary>The owner replaces a lost view, and shows plain text for a failed one.</summary>
        [TestMethod]
        public void View_IsLostAndNotFailed_WhenTheBrowserGaveUpOnIt() {
            RunWithStartError(InvalidState, renderer => {
                renderer.EnsureReady(() => "about:blank");
                renderer.WaitUntilReady(60000);
                SkipWithoutRuntime(renderer);

                Assert.IsTrue(renderer.IsViewLost, "The owner only replaces a view that says it is lost.");
                Assert.AreEqual(RendererFailure.None, renderer.Failure);
                Assert.IsFalse(renderer.InitializationFailed);
                Assert.IsFalse(renderer.IsDocumentReady);
                Assert.IsTrue(renderer.ReadyTask.IsCompleted);
            });
        }

        /// <summary>
        /// A progress bar lets the thread run for a moment between two long steps. A view started
        /// then would be given up on during the next step, and the owner only replaces a few.
        /// </summary>
        [TestMethod]
        public void View_IsNotReportedLost_UntilTheHostIsIdle() {
            RunWithStartError(InvalidState, renderer => {
                renderer.EnsureReady(() => "about:blank");
                SkipWithoutRuntime(renderer);

                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.IsFalse(renderer.IsViewLost, "The script is still running.");
                Assert.AreEqual(RendererFailure.None, renderer.Failure);

                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);
                Assert.IsTrue(renderer.IsViewLost);
            });
        }

        /// <summary>
        /// The log would blame a view of a window that is gone: the wait for an idle host can take
        /// as long as the script.
        /// </summary>
        [TestMethod]
        public void View_IsNotReportedLost_WhenTheWindowIsClosedBeforeTheHostIsIdle() {
            var errors = new MemoryTarget("errors") { Layout = "${message}" };
            var configuration = new LoggingConfiguration();
            configuration.AddRule(LogLevel.Error, LogLevel.Fatal, errors);
            var previous = LogManager.Configuration;
            LogManager.Configuration = configuration;
            try {
                RunWithStartError(InvalidState, renderer => {
                    renderer.EnsureReady(() => "about:blank");
                    SkipWithoutRuntime(renderer);
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

                    renderer.Dispose();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);

                    Assert.AreEqual(string.Empty, string.Join(" | ", errors.Logs));
                });
            }
            finally {
                LogManager.Configuration = previous;
            }
        }

        /// <summary>Any other error of the control is still a start-up failure.</summary>
        [TestMethod]
        public void View_IsFailedAndNotLost_OnAnotherError() {
            RunWithStartError(AccessDenied, renderer => {
                renderer.EnsureReady(() => "about:blank");
                renderer.WaitUntilReady(60000);
                SkipWithoutRuntime(renderer);

                Assert.AreEqual(RendererFailure.StartupFailed, renderer.Failure);
                Assert.IsFalse(renderer.IsViewLost);
            });
        }

        /// <summary>The view was up by then, so a busy thread did not cause the error.</summary>
        [TestMethod]
        public void View_IsFailedAndNotLost_WhenTheFirstPageCannotBeOpened() {
            RunWithRenderer(null, renderer => {
                renderer.EnsureReady(() => { throw ClosedController(InvalidState); });
                renderer.WaitUntilReady(60000);
                SkipWithoutRuntime(renderer);

                Assert.IsTrue(renderer.IsCoreReady);
                Assert.AreEqual(RendererFailure.StartupFailed, renderer.Failure);
                Assert.IsFalse(renderer.IsViewLost);
            });
        }

        private static InvalidOperationException ClosedController(int errorCode) {
            return new InvalidOperationException(
                "CoreWebView2Controller members cannot be accessed after the WebView2 control is disposed.",
                new COMException("The browser refused the call.", errorCode));
        }

        private static void SkipWithoutRuntime(IScriptRenderer renderer) {
            if (renderer.Failure == RendererFailure.RuntimeMissing)
                Assert.Inconclusive("The WebView2 Evergreen runtime is not installed on this machine.");
        }

        private static void RunWithStartError(int errorCode, Action<IScriptRenderer> body) {
            RunWithRenderer(() => { throw ClosedController(errorCode); }, body);
        }

        private static void RunWithRenderer(Action startError, Action<IScriptRenderer> body) {
            StaTestRunner.Run(() => {
                using (var fixture = IsolatedRendererFixture.Create()) {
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
                        using (var renderer = CreateRenderer(fixture, startError)) {
                            window.Content = renderer.Control;
                            window.Show();
                            body(renderer);
                        }
                    }
                    finally {
                        window.Close();
                    }
                }
            });
        }

        private static IScriptRenderer CreateRenderer(IsolatedRendererFixture fixture, Action startError) {
            var assembly = new WebView2LoadContext(fixture.IsolatedDirectory).LoadFromAssemblyPath(
                Path.Combine(fixture.IsolatedDirectory, IsolatedRendererFixture.RendererAssemblyFileName));
            var type = assembly.GetType(RendererTypeName, throwOnError: true);
            var renderer = (IScriptRenderer)Activator.CreateInstance(
                type, Dispatcher.CurrentDispatcher, ProfileFolder);
            var seam = type.GetField(SeamFieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(seam, "The renderer must keep its start-up test seam.");
            seam.SetValue(renderer, startError);
            return renderer;
        }
    }
}
