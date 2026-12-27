using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using PythonConsoleControl;

namespace pyRevitLabs.PyRevit.Shell.Tests {
    /// <summary>
    /// Script output must reach the console on every standard stream (issue #4450).
    /// </summary>
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Integration")]
    public class PythonConsoleStreamTests {
        [Theory]
        [Trait("Purpose", "Regression")]
        [InlineData("print('stdout-mark')", "stdout-mark")]
        [InlineData("import sys\nsys.stdout.write('unterminated-stdout-mark')", "unterminated-stdout-mark")]
        [InlineData("import sys\nsys.stderr.write('stderr-mark')", "stderr-mark")]
        [InlineData("import sys\nsys.__stderr__.write('original-stderr-mark')", "original-stderr-mark")]
        [InlineData("import _warnings\n_warnings.warn('warning-mark')", "warning-mark")]
        public Task StatementOutputReachesConsoleAsync(string code, string expected) {
            return WithConsoleAsync(async (host, readTextAsync) => {
                await host.Editor.textArea.Dispatcher.InvokeAsync(() => host.Console.RunStatements(code));
                await AssertEventuallyContainsAsync(readTextAsync, expected);
            });
        }

        [Theory]
        [Trait("Purpose", "Regression")]
        [InlineData("import sys\nsys.stdout.write('line-mark')")]
        [InlineData("import sys\nsys.stderr.write('line-mark')")]
        [InlineData("print('line-mark')")]
        public Task PromptFollowsOutputOnItsOwnLineAsync(string code) {
            return WithConsoleAsync(async (host, readTextAsync) => {
                await host.Editor.textArea.Dispatcher.InvokeAsync(() => host.Console.RunStatements(code));
                await AssertEventuallyContainsAsync(readTextAsync, "line-mark\n>>> ");
                Assert.DoesNotContain("line-mark\n\n", await readTextAsync());
            });
        }

        [Fact]
        [Trait("Purpose", "Regression")]
        public Task RuntimeErrorWriterReachesConsoleAsync() {
            return WithConsoleAsync(async (host, readTextAsync) => {
                await Task.Run(() => {
                    host.Engine.Runtime.IO.ErrorWriter.Write("error-writer-mark");
                    host.Engine.Runtime.IO.ErrorWriter.Flush();
                });
                await AssertEventuallyContainsAsync(readTextAsync, "error-writer-mark");
            });
        }

        [Fact]
        [Trait("Purpose", "Regression")]
        public Task ConsoleTextCarriesNoByteOrderMarkAsync() {
            return WithConsoleAsync(async (host, readTextAsync) => {
                await Task.Run(() => {
                    host.Engine.Execute("import sys\nprint('stdout-mark')\nsys.stderr.write('stderr-mark\\n')", host.Console.ScriptScope);
                    host.Editor.CompletionProvider.GenerateCompletionData("sys.");
                    host.Engine.Execute("print('after-completion-mark')\nsys.stdout.flush()", host.Console.ScriptScope);
                    host.Engine.Runtime.IO.ErrorWriter.Write("error-writer-mark");
                    host.Engine.Runtime.IO.ErrorWriter.Flush();
                });
                await AssertEventuallyContainsAsync(readTextAsync, "after-completion-mark");
                await AssertEventuallyContainsAsync(readTextAsync, "error-writer-mark");
                Assert.DoesNotContain('\uFEFF', await readTextAsync());
            });
        }

        [Fact]
        [Trait("Purpose", "Regression")]
        public Task IronPython3StreamsAreNamedUtf8RatherThanAfterProcessConsoleAsync() {
            return WithConsoleAsync(async (host, readTextAsync) => {
                var names = await Task.Run(() => (string)host.Engine.Execute(
                    "__import__('sys').version_info[0] < 3 and 'utf-8 utf-8 utf-8' or "
                    + "' '.join(s.encoding for s in (__import__('sys').stdin, "
                    + "__import__('sys').stdout, __import__('sys').stderr))",
                    host.Console.ScriptScope));
                Assert.Equal("utf-8 utf-8 utf-8", names.Replace('_', '-'));
            });
        }

        [Theory]
        [Trait("Purpose", "Regression")]
        [InlineData("Output")]
        [InlineData("Error")]
        public Task OutputArrivingAtThePromptStaysAboveTheTypedInputAsync(string stream) {
            return WithConsoleAsync(async (host, readTextAsync) => {
                await AssertEventuallyContainsAsync(readTextAsync, ">>> ");
                await host.Editor.textArea.Dispatcher.InvokeAsync(() => host.Editor.textArea.PerformTextInput("typed"));
                await Task.Run(() => {
                    var writer = stream == "Output"
                        ? host.Engine.Runtime.IO.OutputWriter
                        : host.Engine.Runtime.IO.ErrorWriter;
                    foreach (var chunk in new[] { "first-mark\n", "split-", "mark", "\n", "open-mark" }) {
                        writer.Write(chunk);
                        writer.Flush();
                    }
                });
                await AssertEventuallyContainsAsync(readTextAsync, "first-mark\nsplit-mark\nopen-mark\n>>> typed");
                Assert.EndsWith("\n>>> typed", await readTextAsync());
            });
        }

        [Fact]
        [Trait("Purpose", "Regression")]
        public Task SurrogateEscapesInOutputStayLiteralAsync() {
            return WithConsoleAsync(async (host, readTextAsync) => {
                await Task.Run(() => {
                    host.Engine.Runtime.IO.ErrorWriter.Write("payload: \\ud83d\\ude00 end-mark");
                    host.Engine.Runtime.IO.ErrorWriter.Flush();
                });
                await AssertEventuallyContainsAsync(readTextAsync, "payload: \\ud83d\\ude00 end-mark");
            });
        }

        [Fact]
        [Trait("Purpose", "Regression")]
        public Task OnlyWritesToTheInputLineBlockSubmittingAsync() {
            return WithConsoleAsync(async (host, readTextAsync) => {
                await AssertEventuallyContainsAsync(readTextAsync, ">>> ");
                var blocked = await host.Editor.textArea.Dispatcher.InvokeAsync(() => {
                    host.Engine.Runtime.IO.OutputWriter.Write("background-mark\n");
                    host.Engine.Runtime.IO.OutputWriter.Flush();
                    var afterOutputAbovePrompt = host.Editor.WriteInProgress;
                    host.Editor.Write("pasted");
                    return new[] { afterOutputAbovePrompt, host.Editor.WriteInProgress };
                });
                Assert.False(blocked[0]);
                Assert.True(blocked[1]);
            });
        }

        [Fact]
        [Trait("Purpose", "Regression")]
        public Task PastingBetweenOutputChunksKeepsTheOutputLineOpenAsync() {
            return WithConsoleAsync(async (host, readTextAsync) => {
                await AssertEventuallyContainsAsync(readTextAsync, ">>> ");
                await Task.Run(() => WriteAndFlush(host.Engine.Runtime.IO.OutputWriter, "split-"));
                await AssertEventuallyContainsAsync(readTextAsync, "split-\n>>> ");
                await host.Editor.textArea.Dispatcher.InvokeAsync(() => host.Editor.Write("pasted", false, false));
                await Task.Run(() => WriteAndFlush(host.Engine.Runtime.IO.OutputWriter, "mark\n"));
                await AssertEventuallyContainsAsync(readTextAsync, "split-mark\n>>> pasted");
            });
        }

        [Fact]
        [Trait("Purpose", "Regression")]
        public Task SubmittingBeforeQueuedOutputDrainsKeepsOutputAboveTheCommandAsync() {
            return WithConsoleAsync(async (host, readTextAsync) => {
                await AssertEventuallyContainsAsync(readTextAsync, ">>> ");
                await host.Editor.textArea.Dispatcher.InvokeAsync(() => host.Editor.textArea.PerformTextInput("cmd"));
                await Task.Run(() => WriteAndFlush(host.Engine.Runtime.IO.OutputWriter, "partial"));
                await AssertEventuallyContainsAsync(readTextAsync, "partial\n>>> cmd");
                await host.Editor.textArea.Dispatcher.InvokeAsync(() => {
                    WriteAndFlush(host.Engine.Runtime.IO.OutputWriter, "more\n");
                    host.Editor.EndInput();
                    var document = host.Editor.textArea.Document;
                    document.Insert(document.TextLength, "\n");
                });
                await AssertEventuallyContainsAsync(readTextAsync, "partialmore\n>>> cmd\n");
            });
        }

        static void WriteAndFlush(System.IO.TextWriter writer, string text) {
            writer.Write(text);
            writer.Flush();
        }

        static async Task AssertEventuallyContainsAsync(Func<Task<string>> readTextAsync, string expected) {
            var waited = Stopwatch.StartNew();
            var text = await readTextAsync();
            while (!text.Contains(expected) && waited.Elapsed < TimeSpan.FromSeconds(10)) {
                await Task.Delay(50);
                text = await readTextAsync();
            }
            Assert.Contains(expected, text);
        }

        static async Task WithConsoleAsync(Func<PythonConsoleHost, Func<Task<string>>, Task> test) {
            var ready = new TaskCompletionSource<PythonConsoleHost>(TaskCreationOptions.RunContinuationsAsynchronously);
            var document = new TaskCompletionSource<TextEditor>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher dispatcher = null;
            PythonConsoleHost host = null;
            var uiThread = new Thread(() => {
                try {
                    dispatcher = Dispatcher.CurrentDispatcher;
                    var editor = new TextEditor();
                    document.TrySetResult(editor);
                    host = new PythonConsoleHost(new PythonTextEditor(editor));
                    host.WhenConsoleCreated(created => ready.TrySetResult(created));
                    host.Run();
                    Dispatcher.Run();
                }
                catch (Exception error) { ready.TrySetException(error); }
            }) { IsBackground = true };
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();
            try {
                var console = await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
                var textEditor = await document.Task;
                await test(console, async () => await dispatcher.InvokeAsync(() => textEditor.Text));
            }
            finally {
                if (host != null && dispatcher != null) {
                    await dispatcher.InvokeAsync(host.Dispose);
                    await host.CleanupCompleted.WaitAsync(TimeSpan.FromSeconds(35));
                }
                dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
                Assert.True(uiThread.Join(TimeSpan.FromSeconds(10)));
            }
        }
    }
}
