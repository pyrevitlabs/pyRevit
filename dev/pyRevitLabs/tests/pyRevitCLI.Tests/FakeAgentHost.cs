using System.IO.Pipes;
using System.Text;
using pyRevitCLI;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

/// <summary>
/// A stand-in for the in-Revit agent host: a registration file in a temporary agent folder and a
/// named pipe in this process that answers JSON-RPC lines, one connection at a time like the
/// real host. Never touches the user's profile.
/// </summary>
/// <remarks>
/// Invariant: as with the real host, each pipe name stays listed from the moment it is returned
/// until the host is disposed. The next instance is created before the answered one is closed,
/// so a client that checks the pipe right after an answer still finds it.
/// </remarks>
internal sealed class FakeAgentHost : IDisposable {
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private readonly object sync = new object();
    private readonly List<JObject> requests = new List<JObject>();
    private readonly string previousAgentDir = PyRevitAgentClient.AgentDirOverride;
    private readonly int previousConnectTimeout = PyRevitAgentClient.ConnectTimeoutMs;
    private readonly int previousPingTimeout = PyRevitAgentClient.PingTimeoutMs;
    private readonly int previousPingConnectTimeout = PyRevitAgentClient.PingConnectTimeoutMs;
    private readonly Func<System.Diagnostics.Process, string> previousProcessNameReader = PyRevitAgentClient.ProcessNameReader;
    private readonly Func<System.Diagnostics.Process, DateTime> previousProcessStartTimeReader = PyRevitAgentClient.ProcessStartTimeReader;
    private readonly Func<string, bool> previousPipeExists = PyRevitAgentClient.PipeExists;
    private readonly Func<int, System.Security.Principal.SecurityIdentifier> previousProcessOwnerReader = PyRevitAgentClient.ProcessOwnerReader;
    private readonly Action<int> previousDiscoveryDelay = PyRevitAgentClient.DiscoveryDelay;
    private readonly List<Task> serving = new List<Task>();

    public FakeAgentHost(string revitVersion = "2090", bool register = true) {
        AgentDir = Directory.CreateTempSubdirectory("pyrevit-agent-fake-").FullName;
        PyRevitAgentClient.AgentDirOverride = AgentDir;
        PyRevitAgentClient.ProcessNameReader = process => process.Id == Environment.ProcessId ? "Revit" : process.ProcessName;
        PyRevitAgentClient.DiscoveryDelay = milliseconds => { };
        PipeName = "pyrevit-agent-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N");
        if (register)
            Register(revitVersion, Environment.ProcessId, DateTime.UtcNow);
        Listen(PipeName);
    }

    /// <summary>
    /// Registers another Revit of this process with its own pipe, served by the same
    /// <see cref="Handler"/>, and returns the pipe name.
    /// </summary>
    public string AddInstance(string revitVersion) {
        var pipeName = "pyrevit-agent-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N");
        Register(revitVersion, Environment.ProcessId, DateTime.UtcNow, revitVersion + "-extra.json", pipeName);
        Listen(pipeName);
        return pipeName;
    }

    public string AgentDir { get; }

    public string PipeName { get; }

    public Func<JObject, JObject> Handler { get; set; } = request => Result(request, new JObject());

    public string RawResponse { get; set; }

    public IReadOnlyList<JObject> Requests {
        get {
            lock (sync)
                return requests.ToList();
        }
    }

    public IReadOnlyList<JObject> RequestsFor(string method) {
        return Requests.Where(request => request.Value<string>("method") == method).ToList();
    }

    public static JObject Result(JObject request, JToken result) {
        return new JObject { ["jsonrpc"] = "2.0", ["id"] = request["id"], ["result"] = result };
    }

    public static JObject Failure(JObject request, string type, string message, JObject extraData = null) {
        var data = new JObject { ["type"] = type };
        if (extraData != null)
            data.Merge(extraData);
        return new JObject {
            ["jsonrpc"] = "2.0",
            ["id"] = request["id"],
            ["error"] = new JObject { ["code"] = -32000, ["message"] = message, ["data"] = data },
        };
    }

    /// <summary>Writes a registration independently of the process and pipe it describes.</summary>
    public void Register(string revitVersion, int processId, DateTime started, string fileName = null, string pipeName = null, string clone = null, string clonePath = null, string engine = null, string branch = null, string logFile = null) {
        var instances = Directory.CreateDirectory(Path.Combine(AgentDir, "instances")).FullName;
        var record = new JObject {
            ["pid"] = processId,
            ["pipe"] = pipeName ?? PipeName,
            ["revit_version"] = revitVersion,
            ["revit_build"] = "build-" + revitVersion,
            ["started"] = started.ToString("O"),
        };
        if (clone != null) {
            record["clone"] = clone;
            record["clone_path"] = clonePath;
            record["engine"] = engine;
            record["branch"] = branch;
            record["per_launch"] = true;
        }
        if (logFile != null)
            record["log_file"] = logFile;
        File.WriteAllText(Path.Combine(instances, fileName ?? (revitVersion + "-" + processId + ".json")), record.ToString());
    }

    public string AddRun(string runId, string response = null, string script = null, string result = null, string stamp = "20260101-000000", string requestId = null) {
        var directory = Directory.CreateDirectory(Path.Combine(AgentDir, "runs", stamp + "-" + runId)).FullName;
        if (requestId != null)
            File.WriteAllText(Path.Combine(directory, "request.json"), new JObject { ["request_id"] = requestId }.ToString());
        if (response != null)
            File.WriteAllText(Path.Combine(directory, "response.json"), response);
        if (script != null)
            File.WriteAllText(Path.Combine(directory, "script.py"), script);
        if (result != null)
            File.WriteAllText(Path.Combine(directory, "result.json"), result);
        return directory;
    }

    /// <summary>
    /// Answers each connection on its own task, like the agent's pipe threads. By default a
    /// connection is served to the end first, which makes a pending request hold the pipe.
    /// </summary>
    public bool Concurrent { get; set; }

    private void Listen(string pipeName) {
        var first = CreateInstance(pipeName);
        serving.Add(Task.Run(() => Serve(pipeName, first)));
    }

    private static NamedPipeServerStream CreateInstance(string pipeName) {
        return new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    }

    private async Task Serve(string pipeName, NamedPipeServerStream listening) {
        var handlers = new List<Task>();
        try {
            while (!stop.IsCancellationRequested) {
                var server = listening;
                try {
                    await server.WaitForConnectionAsync(stop.Token);
                    if (Concurrent) {
                        listening = CreateInstance(pipeName);
                        handlers.Add(Task.Run(async () => {
                            using (server)
                                await Handle(server);
                        }));
                        continue;
                    }
                    await Handle(server);
                }
                catch (OperationCanceledException) {
                    return;
                }
                catch (IOException) {
                }
                listening = CreateInstance(pipeName);
                server.Dispose();
            }
        }
        finally {
            listening.Dispose();
            try {
                Task.WaitAll(handlers.ToArray(), TimeSpan.FromSeconds(5));
            }
            catch (AggregateException) {
            }
        }
    }

    private async Task Handle(NamedPipeServerStream server) {
        try {
            var reader = new StreamReader(server, Utf8);
            var writer = new StreamWriter(server, Utf8) { AutoFlush = true, NewLine = "\n" };
            var line = await reader.ReadLineAsync();
            if (line == null)
                return;
            var request = JObject.Parse(line);
            lock (sync)
                requests.Add(request);
            if (RawResponse != null) {
                await writer.WriteLineAsync(RawResponse);
                return;
            }
            var response = Handler(request);
            if (response != null)
                await writer.WriteLineAsync(response.ToString(pyRevitLabs.Json.Formatting.None));
        }
        catch (IOException) {
        }
    }

    public void Dispose() {
        stop.Cancel();
        try {
            Task.WaitAll(serving.ToArray(), TimeSpan.FromSeconds(5));
        }
        catch (AggregateException) {
        }
        stop.Dispose();
        PyRevitAgentClient.AgentDirOverride = previousAgentDir;
        PyRevitAgentClient.ConnectTimeoutMs = previousConnectTimeout;
        PyRevitAgentClient.PingTimeoutMs = previousPingTimeout;
        PyRevitAgentClient.PingConnectTimeoutMs = previousPingConnectTimeout;
        PyRevitAgentClient.ProcessNameReader = previousProcessNameReader;
        PyRevitAgentClient.ProcessStartTimeReader = previousProcessStartTimeReader;
        PyRevitAgentClient.PipeExists = previousPipeExists;
        PyRevitAgentClient.ProcessOwnerReader = previousProcessOwnerReader;
        PyRevitAgentClient.DiscoveryDelay = previousDiscoveryDelay;
        Directory.Delete(AgentDir, recursive: true);
    }
}
