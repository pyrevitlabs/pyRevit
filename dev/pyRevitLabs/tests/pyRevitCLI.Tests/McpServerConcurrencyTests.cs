using System.Collections.Concurrent;
using System.Text;
using pyRevitCLI;
using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public partial class McpServerTests {
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>
    /// An MCP session driven line by line: requests go in while earlier calls are still open.
    /// </summary>
    private sealed class LiveSession : IDisposable {
        private readonly BlockingCollection<string> input = new BlockingCollection<string>();
        private readonly LineWriter output = new LineWriter();
        private readonly Task serving;
        private readonly LineReader reader;

        public LiveSession(string defaultRevit = null, ManualResetEventSlim writeGate = null, TimeSpan? inputClosedGracePeriod = null) {
            output.Gate = writeGate;
            reader = new LineReader(input);
            serving = Task.Run(() => PyRevitMcpServer.Serve(defaultRevit, reader, output, inputClosedGracePeriod));
        }

        public void Send(JObject message) => input.Add(message.ToString(Formatting.None));

        public void Cancel(int requestId, string jsonrpc = "2.0") => Send(new JObject {
            ["jsonrpc"] = jsonrpc,
            ["method"] = "notifications/cancelled",
            ["params"] = new JObject { ["requestId"] = requestId, ["reason"] = "test" },
        });

        public int Unread => output.Lines.Count;

        public ManualResetEventSlim Writing => output.Writing;

        public ManualResetEventSlim InputEnded => reader.Ended;

        public JObject Next() {
            Assert.True(output.Lines.TryTake(out var line, Patience), "The server did not answer in time.");
            return JObject.Parse(line);
        }

        public bool CloseInputAndWait(TimeSpan timeout) {
            input.CompleteAdding();
            return serving.Wait(timeout);
        }

        public void Dispose() {
            input.CompleteAdding();
            Assert.True(serving.Wait(Patience), "The server did not finish its open calls.");
        }
    }

    private sealed class LineReader : TextReader {
        private readonly BlockingCollection<string> lines;
        private string current = string.Empty;
        private int position;

        public ManualResetEventSlim Ended { get; } = new ManualResetEventSlim(false);

        public LineReader(BlockingCollection<string> lines) {
            this.lines = lines;
        }

        public override int Read() {
            if (position == current.Length) {
                if (!lines.TryTake(out var line, Timeout.Infinite)) {
                    Ended.Set();
                    return -1;
                }
                current = line + '\n';
                position = 0;
            }
            return current[position++];
        }
    }

    private sealed class LineWriter : TextWriter {
        public BlockingCollection<string> Lines { get; } = new BlockingCollection<string>();

        public ManualResetEventSlim Gate { get; set; }

        public ManualResetEventSlim Writing { get; } = new ManualResetEventSlim(false);

        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string value) {
            Writing.Set();
            Gate?.Wait(Patience * 3);
            Lines.Add(value);
        }
    }

    private ManualResetEventSlim BlockRunsUntil(ManualResetEventSlim release, System.Runtime.CompilerServices.StrongBox<bool> released = null) {
        var started = new ManualResetEventSlim(false);
        host.Handler = request => {
            if (request.Value<string>("method") == "run") {
                started.Set();
                var signalled = release.Wait(Patience);
                if (released != null)
                    released.Value = signalled;
                return RunResponse(request);
            }
            return FakeAgentHost.Result(request, new JObject { ["pong"] = true });
        };
        return started;
    }

    [Fact]
    public void ACallWaitingOnOneRevitDoesNotBlockAnotherRevitOrTheInstanceList() {
        host.AddInstance("2091");
        using var release = new ManualResetEventSlim(false);
        var runStarted = BlockRunsUntil(release);
        using var session = new LiveSession();

        session.Send(ToolCall(1, "run_query", new JObject { ["script"] = "result = 1", ["title"] = "Count", ["document"] = "doc-1", ["revit"] = "2090" }));
        Assert.True(runStarted.Wait(Patience));
        session.Send(ToolCall(2, "get_context", new JObject { ["revit"] = "2091" }));
        var context = session.Next();
        session.Send(ToolCall(3, "list_revit_instances"));
        var listed = session.Next();
        release.Set();
        var run = session.Next();

        Assert.Equal(2, context.Value<int>("id"));
        Assert.False(IsError(context));
        Assert.Equal(3, listed.Value<int>("id"));
        var instances = Payload(listed)["instances"].ToDictionary(entry => entry.Value<string>("revit_version"));
        Assert.True(instances["2090"].Value<bool>("busy"));
        Assert.Null(instances["2090"]["responding"]);
        Assert.True(instances["2091"].Value<bool>("responding"));
        Assert.Null(instances["2091"]["busy"]);
        Assert.Equal(1, run.Value<int>("id"));
        Assert.False(IsError(run));
    }

    /// <summary>A <c>lookup_revit_api</c> call is answered while a run holds the instance gate.</summary>
    [Fact]
    public void LookupRevitApiIsAnsweredWhileARunIsInProgress() {
        host.Concurrent = true;
        using var release = new ManualResetEventSlim(false);
        var released = new System.Runtime.CompilerServices.StrongBox<bool>();
        var runStarted = BlockRunsUntil(release, released);
        using var session = new LiveSession();

        session.Send(ToolCall(1, "run_query", new JObject { ["script"] = "result = 1", ["title"] = "Count", ["document"] = "doc-1" }));
        Assert.True(runStarted.Wait(Patience));
        session.Send(ToolCall(2, "lookup_revit_api", new JObject { ["name"] = "Wall" }));
        var lookup = session.Next();
        release.Set();
        var run = session.Next();

        Assert.Equal(2, lookup.Value<int>("id"));
        Assert.False(IsError(lookup));
        Assert.Single(host.RequestsFor("lookup_api"));
        Assert.Equal(1, run.Value<int>("id"));
        Assert.True(released.Value);
    }

    /// <summary>On a host that serves one connection at a time, a refused <c>lookup_revit_api</c> waits for the gate and is answered after the run.</summary>
    [Fact]
    public void LookupRevitApiWaitsForTheRunOnAHostThatServesOneConnection() {
        host.Concurrent = false;
        PyRevitAgentClient.ConnectTimeoutMs = 300;
        using var release = new ManualResetEventSlim(false);
        var released = new System.Runtime.CompilerServices.StrongBox<bool>();
        var runStarted = BlockRunsUntil(release, released);
        using var session = new LiveSession();

        session.Send(ToolCall(1, "run_query", new JObject { ["script"] = "result = 1", ["title"] = "Count", ["document"] = "doc-1" }));
        Assert.True(runStarted.Wait(Patience));
        session.Send(ToolCall(2, "lookup_revit_api", new JObject { ["name"] = "Wall" }));
        Thread.Sleep(1000);
        Assert.Equal(0, session.Unread);
        release.Set();
        var first = session.Next();
        var second = session.Next();
        var lookup = first.Value<int>("id") == 2 ? first : second;

        Assert.Equal(2, lookup.Value<int>("id"));
        Assert.False(IsError(lookup));
        Assert.Single(host.RequestsFor("lookup_api"));
        Assert.True(released.Value);
    }

    [Fact]
    public void ACancelledCallIsNotAnswered() {
        using var release = new ManualResetEventSlim(false);
        var runStarted = BlockRunsUntil(release);
        PyRevitAgentClient.PingConnectTimeoutMs = 300;
        using var session = new LiveSession();

        session.Send(ToolCall(1, "run_modify", new JObject { ["script"] = "result = 1", ["title"] = "Change", ["document"] = "doc-1" }));
        Assert.True(runStarted.Wait(Patience));
        session.Send(ToolCall(2, "get_context"));
        session.Cancel(2);
        session.Cancel(1);
        session.Send(ToolCall(3, "list_revit_instances"));
        var listed = session.Next();
        release.Set();
        session.Dispose();

        Assert.Equal(3, listed.Value<int>("id"));
        Assert.True(Payload(listed)["instances"][0].Value<bool>("busy"));
        Assert.Null(Payload(listed)["instances"][0]["responding"]);
        Assert.Empty(host.RequestsFor("get_context"));
        Assert.Equal(0, session.Unread);
    }

    /// <summary>A cancel for a call whose answer is being written doesn't stop the server reading requests (#3949).</summary>
    [Fact]
    public void ACancelArrivingWhileItsAnswerIsWrittenDoesNotStallLaterRequests() {
        host.Handler = request => request.Value<string>("method") == "run"
            ? RunResponse(request)
            : FakeAgentHost.Result(request, new JObject { ["pong"] = true });
        using var gate = new ManualResetEventSlim(false);
        using var session = new LiveSession(writeGate: gate);

        session.Send(ToolCall(1, "run_query", new JObject { ["script"] = "result = 1", ["title"] = "Count", ["document"] = "doc-1" }));
        Assert.True(session.Writing.Wait(Patience));
        session.Cancel(1);
        session.Send(ToolCall(2, "get_context"));
        var reachedHost = SpinWait.SpinUntil(() => host.RequestsFor("get_context").Count > 0, Patience);
        gate.Set();
        session.Dispose();

        Assert.True(reachedHost, "The server stopped reading requests while an answer was written.");
    }

    /// <summary>Closing stdin while a call waits on Revit ends the server instead of holding the process open (#4050).</summary>
    [Fact]
    public void ClosingInputCancelsCallsStillWaitingOnRevit() {
        using var release = new ManualResetEventSlim(false);
        var runStarted = BlockRunsUntil(release);
        using var session = new LiveSession(inputClosedGracePeriod: TimeSpan.FromMilliseconds(300));

        session.Send(ToolCall(1, "run_query", new JObject { ["script"] = "result = 1", ["title"] = "Count", ["document"] = "doc-1" }));
        Assert.True(runStarted.Wait(Patience));
        var finished = session.CloseInputAndWait(Patience);
        release.Set();

        Assert.True(finished, "The server kept running after stdin ended.");
    }

    /// <summary>A call that reuses the id of an open call is cancelled too when stdin ends (#4050).</summary>
    [Fact]
    public void ClosingInputCancelsCallsThatReuseAnOpenRequestId() {
        using var release = new ManualResetEventSlim(false);
        var runStarted = BlockRunsUntil(release);
        using var session = new LiveSession(inputClosedGracePeriod: TimeSpan.FromMilliseconds(300));

        session.Send(ToolCall(1, "run_query", new JObject { ["script"] = "result = 1", ["title"] = "Count", ["document"] = "doc-1" }));
        Assert.True(runStarted.Wait(Patience));
        session.Send(ToolCall(1, "run_query", new JObject { ["script"] = "result = 2", ["title"] = "Count", ["document"] = "doc-1" }));
        var finished = session.CloseInputAndWait(Patience);
        release.Set();

        Assert.True(finished, "The server kept running after stdin ended.");
    }

    /// <summary>A call that finishes within the grace period after stdin ended is still answered (#4050).</summary>
    [Fact]
    public async Task ACallFinishingWithinTheGraceAfterInputEndsStillGetsItsAnswer() {
        using var release = new ManualResetEventSlim(false);
        var runStarted = BlockRunsUntil(release);
        using var session = new LiveSession(inputClosedGracePeriod: Patience);

        session.Send(ToolCall(1, "run_query", new JObject { ["script"] = "result = 1", ["title"] = "Count", ["document"] = "doc-1" }));
        Assert.True(runStarted.Wait(Patience));
        var closing = Task.Run(() => session.CloseInputAndWait(Patience));
        Assert.True(session.InputEnded.Wait(Patience), "The server never read the end of input.");
        Thread.Sleep(TimeSpan.FromMilliseconds(300));
        Assert.False(closing.IsCompleted, "The server ended as soon as stdin did.");
        Assert.Equal(0, session.Unread);
        release.Set();
        var run = session.Next();

        Assert.True(await closing);
        Assert.Equal(1, run.Value<int>("id"));
        Assert.False(IsError(run));
    }

    [Fact]
    public void ACancelNotificationWithoutJsonRpc2IsIgnored() {
        using var release = new ManualResetEventSlim(false);
        var runStarted = BlockRunsUntil(release);
        using var session = new LiveSession();

        session.Send(ToolCall(1, "run_query", new JObject { ["script"] = "result = 1", ["title"] = "Count", ["document"] = "doc-1" }));
        Assert.True(runStarted.Wait(Patience));
        session.Cancel(1, jsonrpc: "1.0");
        session.Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "ping" });
        var pong = session.Next();
        release.Set();
        var run = session.Next();

        Assert.Equal(2, pong.Value<int>("id"));
        Assert.Equal(1, run.Value<int>("id"));
        Assert.False(IsError(run));
    }

    /// <summary>A call whose answer waits for another call's answer to be written can still be cancelled (#3949).</summary>
    [Fact]
    public void ACallWaitingToWriteItsAnswerCanStillBeCancelled() {
        host.Handler = request => request.Value<string>("method") == "run"
            ? RunResponse(request)
            : FakeAgentHost.Result(request, new JObject { ["pong"] = true });
        using var gate = new ManualResetEventSlim(false);
        using var session = new LiveSession(writeGate: gate);

        session.Send(ToolCall(1, "run_query", new JObject { ["script"] = "result = 1", ["title"] = "Count", ["document"] = "doc-1" }));
        Assert.True(session.Writing.Wait(Patience));
        session.Send(ToolCall(2, "get_context"));
        Assert.True(SpinWait.SpinUntil(() => host.RequestsFor("get_context").Count > 0, Patience));
        Thread.Sleep(500);
        session.Cancel(2);
        session.Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = 3, ["method"] = "ping" });
        Thread.Sleep(500);
        gate.Set();
        session.Dispose();

        var answered = Enumerable.Range(0, session.Unread).Select(_ => session.Next().Value<int>("id")).OrderBy(id => id);
        Assert.Equal(new[] { 1, 3 }, answered);
    }

    [Fact]
    public async Task RevitSessionsServingAnotherClientAreListedBusyWithoutWaitingForEachOther() {
        host.AddInstance("2091");
        host.AddInstance("2092");
        using var release = new ManualResetEventSlim(false);
        using var received = new CountdownEvent(3);
        host.Handler = request => {
            received.Signal();
            release.Wait(TimeSpan.FromSeconds(30));
            return RunResponse(request);
        };
        PyRevitAgentClient.PingConnectTimeoutMs = 3000;
        var otherClient = PyRevitAgentClient.GetInstances()
            .Select(instance => Task.Run(() => PyRevitAgentClient.Call(instance, "run", new JObject { ["mode"] = "query" })))
            .ToArray();
        Assert.True(received.Wait(Patience));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var listed = Single(ToolCall(1, "list_revit_instances"));
        watch.Stop();
        release.Set();
        await Task.WhenAll(otherClient).WaitAsync(Patience);

        Assert.All(Payload(listed)["instances"], entry => {
            Assert.True(entry.Value<bool>("busy"));
            Assert.Null(entry["responding"]);
        });
        Assert.Equal(3, Payload(listed)["instances"].Count());
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(2.9), TimeSpan.FromSeconds(8));
    }

    [Fact]
    public void ARevitWhosePipeIsNotListeningIsListedNotRespondingRatherThanBusy() {
        host.Register("2091", Environment.ProcessId, DateTime.UtcNow, "2091-nopipe.json", "pyrevit-agent-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N"));
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["pong"] = true });
        PyRevitAgentClient.PingConnectTimeoutMs = 300;

        var listed = Single(ToolCall(1, "list_revit_instances"));

        var instances = Payload(listed)["instances"].ToDictionary(entry => entry.Value<string>("revit_version"));
        Assert.False(instances["2091"].Value<bool>("responding"));
        Assert.Null(instances["2091"]["busy"]);
        Assert.True(instances["2090"].Value<bool>("responding"));
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("null")]
    public void AnEmptyRevitArgumentUsesTheServerDefault(string revit) {
        host.AddInstance("2091");
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["pong"] = true });
        var arguments = new JObject { ["revit"] = JToken.Parse(revit) };
        var input = new StringReader(ToolCall(1, "get_context", arguments).ToString(Formatting.None));
        var output = new StringWriter();

        PyRevitMcpServer.Serve("2091", input, output);

        var response = JObject.Parse(output.ToString().Trim());
        Assert.False(IsError(response), Text(response));
        Assert.Single(host.RequestsFor("get_context"));
    }
}
