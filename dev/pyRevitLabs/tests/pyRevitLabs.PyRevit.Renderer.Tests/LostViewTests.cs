using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using PyRevitLabs.PyRevit.Renderer;
using PyRevitLabs.PyRevit.Runtime;
using pyRevitLabs.PyRevit.Runtime.Shared;

namespace PyRevitLabs.PyRevit.Renderer.Tests {
    /// <summary>Detection of an output view that died under an open window, issue #4420.</summary>
    [TestClass]
    [TestCategory("HostFree")]
    [TestCategory("Integration")]
    [TestCategory("Regression")]
    public class LostViewTests {
        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr window);

        /// <summary>
        /// A destroyed host window leaves the WPF window open and raises no event, while every
        /// browser call reports a disposed control.
        /// </summary>
        [TestMethod]
        public void IsViewLost_BecomesTrueWhenTheHostWindowIsDestroyed() {
            StaTestRunner.Run(() => {
                using (var fixture = IsolatedRendererFixture.Create()) {
                    var context = new WebView2LoadContext(fixture.IsolatedDirectory);
                    var window = new Window {
                        Width = 400,
                        Height = 300,
                        ShowInTaskbar = false,
                        WindowStyle = WindowStyle.None,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -10000,
                        Top = -10000,
                    };

                    try {
                        using (var renderer = ScriptRendererProvider.CreateIsolated(
                            context, fixture.IsolatedDirectory, Dispatcher.CurrentDispatcher)) {
                            window.Content = renderer.Control;
                            window.Show();

                            Assert.IsFalse(renderer.IsViewLost, "A view that never came up is not lost.");

                            renderer.EnsureReady(() => "about:blank");
                            renderer.WaitUntilReady(60000);

                            if (renderer.Failure == RendererFailure.RuntimeMissing) {
                                Assert.Inconclusive(
                                    "The WebView2 Evergreen runtime is not installed on this machine.");
                            }

                            Assert.IsFalse(renderer.IsViewLost);

                            Assert.IsTrue(DestroyWindow(((HwndHost)renderer.Control).Handle));

                            Assert.IsTrue(renderer.IsViewLost);
                            renderer.PostScript("window.__late = 1;");
                        }
                    }
                    finally {
                        window.Close();
                    }
                }
            });
        }
    }
}
