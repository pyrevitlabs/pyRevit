using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using PyRevitLabs.PyRevit.Renderer;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    /// <summary>
    /// The terminal view's startup, against a renderer that never brings up a browser
    /// (pyrevitlabs/pyRevit#4618).
    /// </summary>
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentTerminalViewTests {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        [Theory]
        [InlineData(RendererFailure.RuntimeMissing)]
        [InlineData(RendererFailure.BrokenDeployment)]
        [InlineData(RendererFailure.StartupFailed)]
        public void AViewThatFailsToStartSaysSoAndEndsTheTerminal(RendererFailure failure) {
            AgentPanelRendering.RunOnStaThread(() => {
                var renderer = new FakeRenderer();
                using var terminal = new AgentTerminalView(renderer, "unused", "unused", false);
                var ended = false;
                terminal.Ended += () => ended = true;

                renderer.Finish(failure);
                Pump(() => ended);

                Assert.True(ended);
                Assert.True(terminal.HasEnded);
                var message = Assert.IsType<TextBlock>(((Border)terminal.View).Child);
                Assert.Contains("WebView2", message.Text);
            });
        }

        [Fact]
        public void AViewThatStartsKeepsTheTerminalOpen() {
            AgentPanelRendering.RunOnStaThread(() => {
                var renderer = new FakeRenderer();
                using var terminal = new AgentTerminalView(renderer, "unused", "unused", false);
                var checkedStartup = false;

                renderer.Finish(RendererFailure.None);
                Dispatcher.CurrentDispatcher.BeginInvoke(
                    DispatcherPriority.SystemIdle, new Action(() => checkedStartup = true));
                Pump(() => checkedStartup);

                Assert.False(terminal.HasEnded);
                Assert.Same(renderer.Control, ((Border)terminal.View).Child);
            });
        }

        private static void Pump(Func<bool> done) {
            var frame = new DispatcherFrame();
            var deadline = DateTime.UtcNow + Timeout;
            var timer = new DispatcherTimer(DispatcherPriority.SystemIdle) { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, __) => {
                if (done() || DateTime.UtcNow > deadline)
                    frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        private sealed class FakeRenderer : IScriptRenderer {
            private readonly TaskCompletionSource<bool> ready = new TaskCompletionSource<bool>();

            public FrameworkElement Control { get; } = new Border();
            public RendererFailure Failure { get; private set; }
            public Task ReadyTask => ready.Task;
            public string BrowserVersion => string.Empty;
            public bool InitializationFailed => Failure != RendererFailure.None;
            public bool IsDocumentReady => false;
            public bool IsCoreReady => false;
            public bool IsViewLost => false;

            public void Finish(RendererFailure failure) {
                Failure = failure;
                ready.SetResult(failure == RendererFailure.None);
            }

            public void EnsureReady(Func<string> firstNavigationProvider) { }
            public void WaitUntilReady(int timeoutMilliseconds = 30000) { }
            public void Navigate(string url) { }
            public void PostScript(string javaScript) { }
            public string EvalScript(string javaScript) => null;
            public void ShowPrintUi() { }
            public bool PostMessage(string json) => false;
            public void Dispose() { }

            public event EventHandler<RendererNavigationStartingEventArgs> NavigationStartingRequested { add { } remove { } }
            public event EventHandler DocumentReady { add { } remove { } }
            public event EventHandler<RendererMessageReceivedEventArgs> MessageReceived { add { } remove { } }
        }
    }
}
