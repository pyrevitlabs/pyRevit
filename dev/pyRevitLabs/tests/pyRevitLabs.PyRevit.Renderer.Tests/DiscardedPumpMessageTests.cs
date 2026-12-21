using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using PyRevitLabs.PyRevit.Renderer;
using PyRevitLabs.PyRevit.Runtime;
using pyRevitLabs.PyRevit.Runtime.Shared;

namespace PyRevitLabs.PyRevit.Renderer.Tests {
    /// <summary>
    /// The output view on a host that discards posted messages, as Revit 2021-2024 do while a
    /// family loads. Regression for #4334: every output window stayed blank after such a load.
    /// </summary>
    [TestClass]
    [TestCategory("HostFree")]
    [TestCategory("Integration")]
    [TestCategory("Regression")]
    public class DiscardedPumpMessageTests {
        private const string PumpWindowClass = "Chrome_MessageWindow";
        private const uint RemoveFromQueue = 0x0001;

        private static readonly TimeSpan DiscardAfterFirstPumpMessage = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan DiscardAtMost = TimeSpan.FromSeconds(30);

        /// <summary>
        /// The view comes up although the host threw away every message for the browser's message
        /// pump while the view was initializing. Without the watchdog the pump waits forever for
        /// the message it posted.
        /// </summary>
        [TestMethod]
        public void View_ComesUp_AfterTheHostDiscardedThePumpMessages() {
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

                            renderer.EnsureReady(() => "about:blank");
                            var discarded = RunHostLoopThatDiscardsPumpMessages();
                            renderer.WaitUntilReady(20000);

                            if (renderer.Failure == RendererFailure.RuntimeMissing) {
                                Assert.Inconclusive(
                                    "The WebView2 Evergreen runtime is not installed on this machine.");
                            }
                            if (discarded == 0) {
                                Assert.Inconclusive(
                                    "The browser posted no pump message while the host loop ran.");
                            }

                            Assert.IsTrue(
                                renderer.IsCoreReady,
                                "The view never came up after " + discarded + " pump messages were discarded.");
                        }
                    }
                    finally {
                        window.Close();
                    }
                }
            });
        }

        private static int RunHostLoopThatDiscardsPumpMessages() {
            var discarded = 0;
            var className = new StringBuilder(64);
            var total = Stopwatch.StartNew();
            var sinceFirst = new Stopwatch();
            while (total.Elapsed < DiscardAtMost && sinceFirst.Elapsed < DiscardAfterFirstPumpMessage) {
                NativeMessage message;
                while (PeekMessage(out message, IntPtr.Zero, 0, 0, RemoveFromQueue)) {
                    className.Clear();
                    GetClassName(message.Window, className, className.Capacity);
                    if (className.ToString() == PumpWindowClass) {
                        discarded++;
                        sinceFirst.Start();
                        continue;
                    }
                    TranslateMessage(ref message);
                    DispatchMessage(ref message);
                }
                Thread.Sleep(5);
            }
            return discarded;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMessage {
            public IntPtr Window;
            public uint Message;
            public IntPtr WParam;
            public IntPtr LParam;
            public uint Time;
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint first, uint last, uint remove);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref NativeMessage message);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref NativeMessage message);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder className, int capacity);
    }
}
