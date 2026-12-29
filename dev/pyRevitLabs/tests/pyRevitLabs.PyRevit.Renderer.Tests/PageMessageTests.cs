using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using PyRevitLabs.PyRevit.Renderer;
using PyRevitLabs.PyRevit.Runtime;
using pyRevitLabs.PyRevit.Runtime.Shared;

namespace PyRevitLabs.PyRevit.Renderer.Tests {
    /// <summary>Which page a message reaches or comes from around a navigation, issue #4523.</summary>
    /// <remarks>
    /// Every test page names itself in what it posts: <c>loaded:A</c> once, then <c>alive:A</c>
    /// every 50 ms, and <c>A got 1</c> for a message it receives.
    /// </remarks>
    [TestClass]
    [TestCategory("HostFree")]
    [TestCategory("Integration")]
    [TestCategory("Regression")]
    public class PageMessageTests {
        private const uint RemoveMessage = 1;

        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out MSG message, IntPtr window, uint first, uint last, uint remove);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG message);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);

        private const string PageTemplate = @"<html><body><script>
var view = window.chrome.webview;
view.addEventListener('message', function (e) { view.postMessage('{0} got ' + JSON.stringify(e.data)); });
view.postMessage('loaded:{0}');
setInterval(function () { view.postMessage('alive:{0}'); }, 50);
</script></body></html>";

        [TestMethod]
        public void PostMessage_FromAnotherThread_IsNotDeliveredToThePageBeingReplaced() {
            WithRenderer((renderer, received, folder) => {
                renderer.Navigate(WritePage(folder, "A"));
                PumpUntil(() => received.Contains("loaded:A") && renderer.IsDocumentReady);

                Assert.IsTrue(Task.Run(() => renderer.PostMessage("1")).Result);
                renderer.Navigate(WritePage(folder, "B"));
                PumpUntil(() => received.Contains("loaded:B") && renderer.IsDocumentReady);
                PumpFor(300);

                CollectionAssert.DoesNotContain(received, "A got 1");
                CollectionAssert.DoesNotContain(received, "B got 1");
            });
        }

        /// <summary>
        /// The browser reports the new page through its own window messages, so it can load while
        /// the dispatcher still holds the queued message.
        /// </summary>
        [TestMethod]
        public void PostMessage_FromAnotherThread_IsNotDeliveredToThePageThatReplacedItsOwn() {
            WithRenderer((renderer, received, folder) => {
                renderer.Navigate(WritePage(folder, "A"));
                PumpUntil(() => received.Contains("loaded:A") && renderer.IsDocumentReady);

                Assert.IsTrue(Task.Run(() => renderer.PostMessage("1")).Result);
                renderer.Navigate(WritePage(folder, "B"));
                PumpWithoutTheDispatcherUntil(() => received.Contains("loaded:B") && renderer.IsDocumentReady);
                PumpFor(300);

                CollectionAssert.DoesNotContain(received, "A got 1");
                CollectionAssert.DoesNotContain(received, "B got 1");
            });
        }

        [TestMethod]
        public void PostMessage_ReturnsFalse_OnTheErrorPageOfAFailedNavigation() {
            WithRenderer((renderer, received, folder) => {
                renderer.Navigate(new Uri(Path.Combine(folder, "missing.html")).AbsoluteUri);
                PumpUntil(() => renderer.IsDocumentReady);

                Assert.IsFalse(renderer.PostMessage("1"));
                Assert.AreEqual(
                    "\"printed\"",
                    renderer.EvalScript("document.body.innerText = 'printed'; document.body.innerText"),
                    "Output printed after a failed navigation still has to show.");

                renderer.Navigate(WritePage(folder, "A"));
                PumpUntil(() => received.Contains("loaded:A") && renderer.IsDocumentReady);

                Assert.IsTrue(renderer.PostMessage("1"));
                PumpUntil(() => received.Contains("A got 1"));
            });
        }

        [TestMethod]
        public void CancelledNavigation_LeavesThePageAbleToExchangeMessages() {
            WithRenderer((renderer, received, folder) => {
                renderer.NavigationStartingRequested += (sender, args) =>
                    args.Cancel = args.Uri.StartsWith("https", StringComparison.Ordinal);
                renderer.Navigate(WritePage(folder, "A"));
                PumpUntil(() => received.Contains("loaded:A") && renderer.IsDocumentReady);

                renderer.Navigate("https://example.invalid/");
                PumpUntil(() => renderer.IsDocumentReady);
                received.Clear();

                Assert.IsTrue(renderer.PostMessage("1"));
                PumpUntil(() => received.Contains("A got 1") && received.Contains("alive:A"));
            });
        }

        [TestMethod]
        public void PostMessage_FromAnotherThread_IsDelivered_WhenTheNavigationAfterItIsCancelled() {
            WithRenderer((renderer, received, folder) => {
                renderer.NavigationStartingRequested += (sender, args) =>
                    args.Cancel = args.Uri.StartsWith("https", StringComparison.Ordinal);
                renderer.Navigate(WritePage(folder, "A"));
                PumpUntil(() => received.Contains("loaded:A") && renderer.IsDocumentReady);

                Assert.IsTrue(Task.Run(() => renderer.PostMessage("1")).Result);
                renderer.Navigate("https://example.invalid/");

                PumpUntil(() => received.Contains("A got 1"));
            });
        }

        [TestMethod]
        public void PostMessage_IsNotDelivered_WhenThePageNavigatesItselfAway() {
            WithRenderer((renderer, received, folder) => {
                using (var server = new SlowPageServer(PageHtml("B"), 1000)) {
                    renderer.Navigate(WritePage(folder, "A"));
                    PumpUntil(() => received.Contains("loaded:A") && renderer.IsDocumentReady);

                    renderer.PostScript("location.href = '" + server.Url + "';");
                    PumpUntil(() => server.Requested);

                    renderer.PostMessage("1");
                    Task.Run(() => renderer.PostMessage("1")).Wait();

                    PumpUntil(() => received.Contains("loaded:B") && renderer.IsDocumentReady);
                    Assert.IsTrue(renderer.PostMessage("2"));
                    PumpUntil(() => received.Contains("B got 2"));
                    CollectionAssert.DoesNotContain(received, "A got 1");
                    CollectionAssert.DoesNotContain(received, "B got 1");
                }
            });
        }

        /// <summary>
        /// The page may still wait for the answer to a request: a download, for example, starts as
        /// a navigation and leaves the page in place.
        /// </summary>
        [TestMethod]
        public void PostMessage_IsDeliveredLate_WhenThePageStaysAfterNavigatingItself() {
            WithRenderer((renderer, received, folder) => {
                using (var server = new SlowPageServer(null, 1000)) {
                    renderer.Navigate(WritePage(folder, "A"));
                    PumpUntil(() => received.Contains("loaded:A") && renderer.IsDocumentReady);

                    renderer.PostScript("location.href = '" + server.Url + "';");
                    PumpUntil(() => server.Requested);

                    Assert.IsTrue(renderer.PostMessage("1"));
                    Assert.IsTrue(Task.Run(() => renderer.PostMessage("2")).Result);

                    PumpUntil(() => received.Contains("A got 1") && received.Contains("A got 2"));
                }
            });
        }

        [TestMethod]
        public void MessageReceived_IgnoresThePageBeingReplaced() {
            WithRenderer((renderer, received, folder) => {
                using (var server = new SlowPageServer(PageHtml("B"), 1000)) {
                    renderer.NavigationStartingRequested += (sender, args) => received.Add("leaving for " + args.Uri);
                    renderer.Navigate(WritePage(folder, "A"));
                    PumpUntil(() => received.Contains("alive:A") && renderer.IsDocumentReady);

                    renderer.Navigate(server.Url);
                    PumpUntil(() => received.Contains("alive:B"));

                    var afterLeaving = received.Skip(received.IndexOf("leaving for " + server.Url) + 1).ToList();
                    CollectionAssert.DoesNotContain(afterLeaving, "alive:A");
                    CollectionAssert.Contains(afterLeaving, "loaded:B");
                }
            });
        }

        /// <summary>
        /// WebView2 documents that the first navigation can complete after the second one started.
        /// Current versions complete it before.
        /// </summary>
        [TestMethod]
        public void MessageReceived_IgnoresThePageBeingReplaced_WhenASecondNavigationTakesOver() {
            WithRenderer((renderer, received, folder) => {
                using (var first = new SlowPageServer(PageHtml("B"), 1000))
                using (var second = new SlowPageServer(PageHtml("C"), 1000)) {
                    renderer.NavigationStartingRequested += (sender, args) => received.Add("leaving for " + args.Uri);
                    renderer.Navigate(WritePage(folder, "A"));
                    PumpUntil(() => received.Contains("alive:A") && renderer.IsDocumentReady);

                    renderer.Navigate(first.Url);
                    PumpUntil(() => first.Requested);
                    renderer.Navigate(second.Url);
                    PumpUntil(() => received.Contains("alive:C") && renderer.IsDocumentReady);

                    var afterLeaving = received.Skip(received.IndexOf("leaving for " + second.Url) + 1).ToList();
                    CollectionAssert.DoesNotContain(afterLeaving, "alive:A");
                    CollectionAssert.DoesNotContain(received, "loaded:B");
                }
            });
        }

        /// <summary>
        /// The browser reports neither the start nor the end of a jump within the page.
        /// </summary>
        [TestMethod]
        public void JumpWithinThePage_LeavesThePageReadyAndDeliversWhatWasQueued() {
            WithRenderer((renderer, received, folder) => {
                var page = WritePage(folder, "A");
                renderer.Navigate(page);
                PumpUntil(() => received.Contains("loaded:A") && renderer.IsDocumentReady);

                Assert.IsTrue(Task.Run(() => renderer.PostMessage("1")).Result);
                renderer.Navigate(page + "#details");
                PumpUntil(() => renderer.IsDocumentReady && received.Contains("A got 1"));

                renderer.Navigate(page + "#details");
                PumpUntil(() => renderer.IsDocumentReady);

                Assert.AreEqual(1, received.Count(message => message == "loaded:A"));
            });
        }

        [TestMethod]
        public void MessageReceived_IsNotRaised_OnceAHandlerDisposedTheRenderer() {
            WithRenderer((renderer, received, folder) => {
                using (var server = new SlowPageServer(null, 1000)) {
                    renderer.Navigate(WritePage(folder, "A"));
                    PumpUntil(() => received.Contains("loaded:A") && renderer.IsDocumentReady);
                    renderer.MessageReceived += (sender, args) => {
                        if (args.Text == "close")
                            renderer.Dispose();
                    };

                    renderer.PostScript(
                        "setTimeout(function () { view.postMessage('close'); view.postMessage('after close'); }, 500);");
                    renderer.Navigate(server.Url);

                    PumpUntil(() => received.Contains("close"));
                    PumpFor(200);

                    Assert.AreEqual("close", received.Last());
                }
            });
        }

        /// <summary>A response without content ends the navigation and keeps the page.</summary>
        [TestMethod]
        public void MessageReceived_IsRaisedLate_WhenTheNavigationKeepsThePage() {
            WithRenderer((renderer, received, folder) => {
                using (var server = new SlowPageServer(null, 1000)) {
                    renderer.Navigate(WritePage(folder, "A"));
                    PumpUntil(() => received.Contains("loaded:A") && renderer.IsDocumentReady);
                    bool? readyWhenRaised = null;
                    renderer.MessageReceived += (sender, args) => {
                        if (args.Text == "clicked while leaving")
                            readyWhenRaised = renderer.IsDocumentReady;
                    };

                    renderer.PostScript(
                        "setTimeout(function () { view.postMessage('clicked while leaving'); }, 500);");
                    renderer.Navigate(server.Url);

                    PumpUntil(() => readyWhenRaised != null);
                    Assert.IsTrue(readyWhenRaised.Value, "It has to wait until it is clear that the page stays.");
                }
            });
        }

        private static string WritePage(string folder, string name) {
            var path = Path.Combine(folder, name + ".html");
            File.WriteAllText(path, PageHtml(name));
            return new Uri(path).AbsoluteUri;
        }

        private static string PageHtml(string name) {
            return PageTemplate.Replace("{0}", name);
        }

        private static void WithRenderer(Action<IScriptRenderer, List<string>, string> test) {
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
                            var received = new List<string>();
                            renderer.MessageReceived += (sender, args) => received.Add(args.Text);
                            window.Content = renderer.Control;
                            window.Show();
                            renderer.EnsureReady(() => "about:blank");
                            renderer.WaitUntilReady(60000);

                            if (renderer.Failure == RendererFailure.RuntimeMissing) {
                                Assert.Inconclusive(
                                    "The WebView2 Evergreen runtime is not installed on this machine.");
                            }

                            test(renderer, received, fixture.Root);
                        }
                    }
                    finally {
                        window.Close();
                    }
                }
            });
        }

        private static void PumpUntil(
                Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string awaited = null) {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!condition()) {
                Assert.IsTrue(DateTime.UtcNow < deadline, "Still waiting after 30 seconds: " + awaited);
                PumpFor(20);
            }
        }

        private static void PumpWithoutTheDispatcherUntil(Func<bool> condition) {
            var dispatcherMessage = RegisterWindowMessage("DispatcherProcessQueue");
            var held = new List<MSG>();
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!condition()) {
                Assert.IsTrue(DateTime.UtcNow < deadline, "The page did not get there in 30 seconds.");
                while (PeekMessage(out var message, IntPtr.Zero, 0, 0, RemoveMessage)) {
                    if (message.message == dispatcherMessage)
                        held.Add(message);
                    else
                        DispatchMessage(ref message);
                }
                Thread.Sleep(5);
            }
            foreach (var message in held) {
                var late = message;
                DispatchMessage(ref late);
            }
        }

        private static void PumpFor(int milliseconds) {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (sender, args) => {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        /// <summary>
        /// Serves one page after a delay, which keeps the navigation to it pending. Without a page
        /// it answers 204 No Content.
        /// </summary>
        /// <remarks>
        /// A browser may open a spare connection and drop it unused. Each connection is answered on
        /// its own, so that does not count as the request or keep the real one waiting.
        /// </remarks>
        private sealed class SlowPageServer : IDisposable {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private volatile bool _requested;

            internal SlowPageServer(string html, int delayMilliseconds) {
                _listener.Start();
                Url = "http://localhost:" + ((IPEndPoint)_listener.LocalEndpoint).Port + "/";
                var accepting = AcceptAsync(
                    html == null ? "204 No Content" : "200 OK",
                    Encoding.UTF8.GetBytes(html ?? string.Empty),
                    delayMilliseconds);
            }

            internal string Url { get; }

            internal bool Requested { get { return _requested; } }

            private async Task AcceptAsync(string status, byte[] body, int delayMilliseconds) {
                try {
                    while (true) {
                        var client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                        var answering = AnswerAsync(client, status, body, delayMilliseconds);
                    }
                }
                catch (Exception ex) when (ex is ObjectDisposedException || ex is SocketException) {
                }
            }

            private async Task AnswerAsync(TcpClient client, string status, byte[] body, int delayMilliseconds) {
                using (client) {
                    try {
                        var stream = client.GetStream();
                        if (await stream.ReadAsync(new byte[8192], 0, 8192).ConfigureAwait(false) == 0)
                            return;
                        _requested = true;
                        await Task.Delay(delayMilliseconds).ConfigureAwait(false);
                        var head = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 " + status
                            + "\r\nContent-Type: text/html\r\nConnection: close\r\nContent-Length: "
                            + body.Length + "\r\n\r\n");
                        await stream.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
                        await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException || ex is InvalidOperationException) {
                    }
                }
            }

            public void Dispose() {
                _listener.Stop();
            }
        }
    }
}
