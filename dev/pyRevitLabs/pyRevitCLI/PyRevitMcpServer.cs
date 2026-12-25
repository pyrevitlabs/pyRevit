using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using pyRevitLabs.Common;
using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.PyRevit;
using PyRevitLabs.PyRevit.Runtime.Agent;
using pyRevitLabs.NLog;
using pyRevitLabs.NLog.Config;

namespace pyRevitCLI {
    /// <summary>
    /// <c>pyrevit mcp</c>: a Model Context Protocol server over stdio that exposes running
    /// Revit sessions to MCP clients (Claude Code, Codex, Cursor, VS Code, ...).
    /// </summary>
    /// <remarks>
    /// The server is a thin translator: every tool call maps to one request on the in-Revit
    /// agent host's pipe (see <see cref="PyRevitAgentClient"/>), except <c>get_run</c>, which
    /// reads the local run records. Safety lives in the host, not here: the host enforces the
    /// policy, the transaction group and the approval prompt.
    /// Invariant: stdout carries protocol messages only. Logging is silenced for the whole
    /// session and every write goes through one lock.
    /// Implements the tools subset of MCP (initialize, ping, tools/list, tools/call) with
    /// newline-delimited JSON-RPC 2.0; no SDK dependency.
    /// Two protocol eras are served concurrently on one process. A request whose <c>params._meta</c> carries the
    /// 2026-07-28 protocol keys (see <see cref="McpProtocol"/>) is answered statelessly under the new rules, and may
    /// use <c>server/discover</c> and the skills extension (see <see cref="SkillsExtension"/>); every other request
    /// takes the legacy path, whose output is unchanged. No state survives between requests of either era.
    /// Malformed request fields receive JSON-RPC errors; notifications receive no response.
    /// Unexpected dispatch failures receive an internal error without ending the session.
    /// Tool arguments are checked against the tool's inputSchema before any request reaches
    /// Revit. Once a tool call has sent a request, a failure that the host did not report itself
    /// is returned with <c>outcome</c> <c>unknown</c> and that <c>request_id</c>, never as bad
    /// arguments, because the request may have run.
    /// Calls to one Revit are serialized, because its host runs one request at a time and an older
    /// host also accepts one connection at a time; calls
    /// to different Revit sessions never wait for each other. <c>notifications/cancelled</c> stops
    /// a call that waits for its turn or for Revit's answer, but cannot stop what Revit already runs.
    /// When input ends, calls still open keep their answer for <see cref="DefaultInputClosedGracePeriod"/>
    /// (a one-shot client may close stdin and still wait for its answer), then they are cancelled and
    /// the process waits at most <see cref="AbandonedCallsWait"/> more before exiting anyway, so a
    /// vanished client can't keep the process, and the folder it locks, alive indefinitely.
    /// </remarks>
    internal sealed class PyRevitMcpServer {
        private const string LatestProtocolVersion = "2025-06-18";
        private const string NoDocumentKey = "none";
        private static readonly string[] SupportedProtocolVersions = {
            "2025-06-18", "2025-03-26", "2024-11-05",
        };
        private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(10);
        internal static readonly TimeSpan DefaultInputClosedGracePeriod = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan AbandonedCallsWait = TimeSpan.FromSeconds(10);
        private const int MaxRunResultPage = 200 * 1024;
        private const int MaxTitleLength = 120;
        private const int MaxReasonLength = 300;
        private const int DefaultRecordingEvents = 200;
        private const int MaxRecordingEvents = 1000;

        private readonly string defaultRevit;
        private readonly object writeLock = new object();
        private readonly ConcurrentDictionary<string, SemaphoreSlim> revitGates = new ConcurrentDictionary<string, SemaphoreSlim>();
        private readonly ConcurrentDictionary<string, CancellationTokenSource> pendingCalls = new ConcurrentDictionary<string, CancellationTokenSource>();
        private readonly AsyncLocal<CancellationToken> callCancellation = new AsyncLocal<CancellationToken>();
        private readonly List<McpTool> tools;
        private readonly AsyncLocal<string> sentRequestId = new AsyncLocal<string>();
        private TextWriter output;
        private volatile string clientName;
        private readonly AsyncLocal<string> callClientName = new AsyncLocal<string>();

        private PyRevitMcpServer(string defaultRevit) {
            this.defaultRevit = defaultRevit;
            tools = CreateTools();
        }

        public static void Serve(string defaultRevit) {
            var utf8 = new UTF8Encoding(false);
            Serve(
                defaultRevit,
                new StreamReader(System.Console.OpenStandardInput(), utf8),
                new StreamWriter(System.Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" });
        }

        /// <summary>
        /// Serves requests read from <paramref name="input"/> until it ends, writing responses to
        /// <paramref name="output"/>. Lets tests drive the server without a process.
        /// <paramref name="inputClosedGracePeriod"/> is how long calls still open after the input ended may
        /// keep running before they are cancelled; <see cref="DefaultInputClosedGracePeriod"/> when omitted.
        /// </summary>
        internal static void Serve(string defaultRevit, TextReader input, TextWriter output, TimeSpan? inputClosedGracePeriod = null) {
            new PyRevitMcpServer(defaultRevit).Run(input, output, inputClosedGracePeriod ?? DefaultInputClosedGracePeriod);
        }

        private string ReadRequestLine(BoundedLineReader lines) {
            try {
                return lines.ReadLine();
            }
            catch (InvalidDataException ex) {
                Write(Error(null, -32700, "Parse error: " + ex.Message));
                return string.Empty;
            }
        }

        private void Run(TextReader input, TextWriter output, TimeSpan inputClosedGracePeriod) {
            LogManager.Configuration = new LoggingConfiguration();
            this.output = output;

            var inFlight = new List<(Task Task, CancellationTokenSource Cancellation, string Key)>();
            var lines = new BoundedLineReader(input);
            string line;
            while ((line = ReadRequestLine(lines)) != null) {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                JObject message;
                try {
                    using var reader = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None };
                    message = JObject.Load(reader);
                    while (reader.Read()) { }
                }
                catch (JsonException) {
                    Write(Error(null, -32700, "Parse error"));
                    continue;
                }

                var method = (message["method"] as JValue)?.Value as string;
                var id = message["id"];
                if (id == null) {
                    if (method == "notifications/cancelled" && (message["jsonrpc"] as JValue)?.Value as string == "2.0")
                        Cancel((message["params"] as JObject)?["requestId"]);
                    continue;
                }
                if (id.Type != JTokenType.Integer && id.Type != JTokenType.Float
                    && id.Type != JTokenType.String && id.Type != JTokenType.Null) {
                    Write(Error(null, -32600, "Invalid Request"));
                    continue;
                }
                if (method == null) {
                    Write(Error(id, -32600, "Invalid Request"));
                    continue;
                }

                var parameters = message["params"] as JObject ?? new JObject();
                var modern = McpProtocol.IsModern(parameters);
                if (modern && id.Type != JTokenType.Integer && id.Type != JTokenType.String) {
                    Write(Error(null, -32600, "Invalid Request: a modern request needs a string or integer id."));
                    continue;
                }
                try {
                    if (modern)
                        McpProtocol.Validate(parameters);
                    switch (method) {
                        case "initialize" when !modern:
                            if ((parameters["protocolVersion"] as JValue)?.Value is not string) {
                                Write(Error(id, -32602, "Invalid params: missing or invalid 'protocolVersion'; expected a string."));
                                break;
                            }
                            Write(Result(id, Initialize(parameters)));
                            break;
                        case "ping":
                            Write(Result(id, Envelope(modern, new JObject())));
                            break;
                        case "server/discover" when modern:
                            Write(Result(id, McpProtocol.Discover(PyRevitAgentSkills.InstructionsForThisProcess(PyRevitAgentSkills.Load()))));
                            break;
                        case "skills/list" when modern:
                        case "skills/get" when modern:
                        case "resources/list" when modern:
                        case "resources/read" when modern:
                            Write(Result(id, HandleSkillsMethod(method, parameters)));
                            break;
                        case "tools/list":
                            Write(Result(id, Envelope(modern, new JObject { ["tools"] = new JArray(tools.Select(tool => tool.Describe())) }, cacheable: true, SkillNamesCacheScope())));
                            break;
                        case "tools/call":
                            inFlight.RemoveAll(call => call.Task.IsCompleted);
                            var cancellation = new CancellationTokenSource();
                            var key = id.ToString(Formatting.None);
                            var tracked = pendingCalls.TryAdd(key, cancellation);
                            inFlight.Add((Task.Run(() => {
                                try {
                                    CallTool(id, parameters, cancellation, modern);
                                }
                                finally {
                                    if (tracked)
                                        pendingCalls.TryRemove(key, out _);
                                }
                            }), cancellation, key));
                            break;
                        default:
                            Write(Error(id, -32601, "Method not found"));
                            break;
                    }
                }
                catch (McpRequestException ex) {
                    Write(Error(id, ex.Code, ex.Message, ex.Details));
                }
                catch (Exception) {
                    Write(Error(id, -32603, "Internal error"));
                }
            }

            var openTasks = inFlight.Select(call => call.Task).ToArray();
            if (Task.WaitAll(openTasks, inputClosedGracePeriod))
                return;
            foreach (var call in inFlight)
                Cancel(call.Cancellation);
            if (Task.WaitAll(openTasks, AbandonedCallsWait))
                return;
            var abandoned = inFlight.Where(call => !call.Task.IsCompleted).Select(call => call.Key);
            System.Console.Error.WriteLine("pyrevit mcp: exiting with calls still running (request ids: " + string.Join(", ", abandoned) + ")");
        }

        private static JObject Envelope(bool modern, JObject result, bool cacheable = false, string cacheScope = "public") {
            return modern ? McpProtocol.Complete(result, cacheable, cacheScope) : result;
        }

        private static string SkillNamesCacheScope() {
            return McpProtocol.SkillNamesCacheScope(PyRevitConfigs.GetAgentUserSkillsEnabled());
        }

        private static JObject HandleSkillsMethod(string method, JObject parameters) {
            var skills = new SkillsExtension(PyRevitAgentSkills.ShippedSkillsDir);
            switch (method) {
                case "skills/list":
                    return skills.List(parameters);
                case "resources/list":
                    return skills.ResourcesList(parameters);
            }
            var uri = (parameters["uri"] as JValue)?.Value as string;
            if (uri == null)
                throw new McpRequestException(McpProtocol.InvalidParams, "Invalid params: uri is required and must be a string.");
            return method == "skills/get" ? skills.Get(uri) : skills.Read(uri);
        }

        /// <remarks>
        /// Remembers the client's name from <c>clientInfo</c>, so every request to Revit can say
        /// which client sent it and the agent panel can show it. The name is only a label, so a
        /// malformed <c>clientInfo</c> is ignored rather than refused.
        /// </remarks>
        private JObject Initialize(JObject parameters) {
            clientName = ((parameters["clientInfo"] as JObject)?["name"] as JValue)?.Value as string;
            var requested = (parameters["protocolVersion"] as JValue)?.Value as string;
            return new JObject {
                ["protocolVersion"] = SupportedProtocolVersions.Contains(requested) ? requested : LatestProtocolVersion,
                ["capabilities"] = new JObject { ["tools"] = new JObject { ["listChanged"] = false } },
                ["serverInfo"] = new JObject {
                    ["name"] = "pyrevit",
                    ["title"] = "pyRevit",
                    ["version"] = PyRevitCLI.CLIInfoVersion,
                },
                ["instructions"] = PyRevitAgentSkills.InstructionsForThisProcess(PyRevitAgentSkills.Load()),
            };
        }

        /// <remarks>
        /// A call whose answer is being written holds its lock; the cancel then has nothing left to
        /// stop, so it is dropped instead of making the reader wait for a slow client's stdout.
        /// </remarks>
        private void Cancel(JToken requestId) {
            if (requestId == null || !pendingCalls.TryGetValue(requestId.ToString(Formatting.None), out var cancellation))
                return;
            Cancel(cancellation);
        }

        private static void Cancel(CancellationTokenSource cancellation) {
            if (!Monitor.TryEnter(cancellation))
                return;
            try {
                cancellation.Cancel();
            }
            finally {
                Monitor.Exit(cancellation);
            }
        }

        private void CallTool(JToken id, JObject parameters, CancellationTokenSource cancellation, bool modern) {
            callCancellation.Value = cancellation.Token;
            Timer progress = null;
            sentRequestId.Value = null;
            callClientName.Value = modern ? McpProtocol.ClientName(parameters) : clientName;
            try {
                JObject result;
                try {
                    var name = (parameters["name"] as JValue)?.Value as string;
                    if (string.IsNullOrWhiteSpace(name)) {
                        AnswerUnlessCancelled(cancellation, Error(id, -32602, "Invalid params: missing or invalid 'name'; expected a non-empty string."));
                        return;
                    }
                    if (parameters["arguments"] != null && parameters["arguments"] is not JObject) {
                        AnswerUnlessCancelled(cancellation, Error(id, -32602, "Invalid params: 'arguments' must be an object."));
                        return;
                    }
                    var arguments = parameters["arguments"] as JObject ?? new JObject();
                    var progressToken = (parameters["_meta"] as JObject)?["progressToken"];
                    progress = StartProgress(progressToken);
                    var payload = Dispatch(name, arguments);
                    var isError = payload is JObject run && run.Value<string>("status") == "error";
                    result = payload is JObject captured && captured["image_base64"] != null
                        ? ImageResult(captured)
                        : ToolResult(payload.Type == JTokenType.String ? payload.ToString() : payload.ToString(Formatting.None), isError);
                }
                catch (AgentClientException ex) {
                    result = ToolResult(ex.ToJson().ToString(Formatting.None), true);
                }
                catch (Exception) when (sentRequestId.Value != null) {
                    result = ToolResult(new AgentClientException(
                        "server_error",
                        "Revit answered, but pyRevit could not process the answer." + PyRevitAgentClient.LostAnswerNotice(sent: true),
                        AgentOutcome.Unknown,
                        sentRequestId.Value).ToJson().ToString(Formatting.None), true);
                }
                catch (InvalidCastException) {
                    result = ToolResult(new JObject { ["error"] = "invalid_params", ["message"] = "Invalid tool argument type." }.ToString(Formatting.None), true);
                }
                catch (FormatException) {
                    result = ToolResult(new JObject { ["error"] = "invalid_params", ["message"] = "Invalid tool argument format." }.ToString(Formatting.None), true);
                }
                catch (OverflowException) {
                    result = ToolResult(new JObject { ["error"] = "invalid_params", ["message"] = "Tool argument out of range." }.ToString(Formatting.None), true);
                }
                catch (Exception ex) {
                    result = ToolResult(new JObject {
                        ["error"] = "server_error",
                        ["message"] = "The pyRevit MCP server failed (" + ex.GetType().Name + "). No request was sent to Revit.",
                    }.ToString(Formatting.None), true);
                }
                StopProgress(progress);
                progress = null;
                AnswerUnlessCancelled(cancellation, Result(id, Envelope(modern, result)));
            }
            finally {
                StopProgress(progress);
            }
        }

        /// <remarks>
        /// Takes the output lock before the call's own lock, so while the answer waits for another
        /// call's answer to be written, <see cref="Cancel"/> can still stop it.
        /// </remarks>
        private void AnswerUnlessCancelled(CancellationTokenSource cancellation, JObject message) {
            lock (writeLock) {
                lock (cancellation) {
                    if (!cancellation.IsCancellationRequested)
                        WriteUnlessClosed(message);
                }
            }
        }

        private JToken Dispatch(string name, JObject arguments) {
            var tool = tools.FirstOrDefault(candidate => candidate.Name == name)
                ?? throw new AgentClientException("unknown_tool", "Unknown tool: " + name);
            return tool.Handle(arguments);
        }

        /// <summary>
        /// When a run failed on <c>DB.X</c> or <c>UI.X</c> that doesn't exist, look X up in the
        /// running Revit and put the answer in the hint: agents rarely act on "call
        /// lookup_revit_api", but they do act on "use DB.Architecture.Room".
        /// </summary>
        private JObject ResolveMissingApiName(JObject arguments, JObject run) {
            var error = run["error"] as JObject;
            var library = error == null ? null : PyRevitMcpRunResults.MissingLibraryName(error);
            if (library != null) {
                try {
                    var similar = PyRevitLibraryIndex.Similar(library.Value.Member, library.Value.Module);
                    if (similar.Count == 0 && library.Value.Module != null)
                        similar = PyRevitLibraryIndex.Similar(library.Value.Member);
                    error["hint"] = similar.Count > 0
                        ? $"'{library.Value.Member}' is not in {library.Value.Module ?? "that module"}. Similar: {string.Join("; ", similar)}. "
                            + "lookup_pyrevit_api(query=...) shows the full docstring."
                        : $"Nothing named like '{library.Value.Member}' in pyrevitlib or rpw; search with lookup_pyrevit_api(query='<what you need>').";
                }
                catch (Exception) {
                }
                return run;
            }

            var missing = error == null ? null : PyRevitMcpRunResults.MissingRevitApiName(error);
            if (missing == null)
                return run;

            try {
                var lookup = CallRevit(arguments, "lookup_api", new JObject { ["name"] = missing }, exclusive: false) as JObject;
                var hint = PyRevitMcpRunResults.HintFromLookup(missing, lookup);
                if (hint != null)
                    error["hint"] = hint;
            }
            catch (Exception) {
            }
            return run;
        }

        private SemaphoreSlim GateFor(AgentInstance instance) {
            return revitGates.GetOrAdd(instance.Pipe ?? string.Empty, _ => new SemaphoreSlim(1, 1));
        }

        private JToken ListInstances() {
            var probes = PyRevitAgentClient.GetInstances()
                .Select(instance => Task.Run(() => DescribeInstance(instance)))
                .ToArray();
            Task.WaitAll(probes);
            return new JObject {
                ["instances"] = new JArray(probes.Select(probe => probe.Result)),
                ["default_selector"] = defaultRevit,
            };
        }

        private JObject DescribeInstance(AgentInstance instance) {
            var entry = instance.ToJson();
            var gate = GateFor(instance);
            if (!gate.Wait(0)) {
                entry["busy"] = true;
                return entry;
            }
            try {
                var pong = PyRevitAgentClient.Ping(instance, WithClient(new JObject()));
                entry["responding"] = true;
                entry["disabled_by_admin"] = pong?.Value<bool?>("disabled_by_admin") ?? false;
                if (pong?["session"] is JObject session)
                    entry["session"] = session;
            }
            catch (AgentClientException ex) when (ex.Code == "revit_busy" && PyRevitAgentClient.PipeExists(instance.Pipe)) {
                entry["busy"] = true;
            }
            catch (AgentClientException) {
                entry["responding"] = false;
            }
            finally {
                gate.Release();
            }
            return entry;
        }

        /// <summary>
        /// Sends one request to the resolved Revit. Calls that need Revit's main thread wait for the
        /// instance gate; <paramref name="exclusive"/> false first tries the pipe without the gate for
        /// requests the agent answers on its pipe thread (<c>lookup_api</c>), so they finish while a run
        /// holds the gate. A host that serves one connection at a time refuses with <c>revit_busy</c>
        /// before the request is sent, and the call then waits for the gate like any other.
        /// </summary>
        private JToken CallRevit(JObject arguments, string method, JObject parameters, bool exclusive = true) {
            var requested = arguments["revit"]?.ToString();
            var instance = PyRevitAgentClient.Resolve(string.IsNullOrWhiteSpace(requested) ? defaultRevit : requested);
            var requestId = PyRevitAgentClient.NewRequestId();
            var cancellation = callCancellation.Value;
            WithClient(parameters);
            if (!exclusive) {
                if (sentRequestId.Value == null)
                    sentRequestId.Value = requestId;
                try {
                    return PyRevitAgentClient.Call(instance, method, parameters, cancellation, requestId: requestId);
                }
                catch (AgentClientException ex) when (ex.Code == "revit_busy" && !cancellation.IsCancellationRequested) {
                }
            }
            var gate = GateFor(instance);
            try {
                gate.Wait(cancellation);
            }
            catch (OperationCanceledException) {
                throw new AgentClientException(
                    "cancelled",
                    "The call was cancelled while it waited for an earlier call to the same Revit. "
                    + "The request was not sent, so it is safe to send again.",
                    AgentOutcome.NotSent);
            }
            try {
                var answer = PyRevitAgentClient.Call(instance, method, parameters, cancellation, requestId: requestId);
                if (method == "run" || sentRequestId.Value == null)
                    sentRequestId.Value = requestId;
                return answer;
            }
            finally {
                gate.Release();
            }
        }

        private JObject WithClient(JObject parameters) {
            var name = callClientName.Value;
            if (!string.IsNullOrWhiteSpace(name))
                parameters["client"] = name;
            return parameters;
        }

        private JToken RunScript(JObject arguments, string mode) {
            return ResolveMissingApiName(arguments, PyRevitMcpRunResults.Compact(
                (JObject)CallRevit(arguments, "run", RunParameters(arguments, mode))));
        }

        /// <summary>
        /// Runs a script, or a marked modify operation named by <c>operation</c>, as a modify or
        /// dry run.
        /// </summary>
        /// <remarks>
        /// An operation runs the fixed <see cref="PyRevitAutomationOperations.MarkedModifyOperationSource"/>
        /// through the same <c>run</c> request as a script, so approval, policy and the single undo
        /// entry apply unchanged. Its title defaults to the operation's summary and it takes no
        /// <c>workspace</c>.
        /// </remarks>
        /// <exception cref="AgentClientException">
        /// <c>invalid_params</c> unless exactly one of <c>script</c> and <c>operation</c> is given.
        /// </exception>
        private JToken RunModify(JObject arguments) {
            var mode = (arguments.Value<bool?>("dry_run") ?? false) ? "dry_run" : "modify";
            var operationId = Text(arguments, "operation");
            var hasScript = !string.IsNullOrWhiteSpace(arguments.Value<string>("script"));
            if (string.IsNullOrEmpty(operationId) == !hasScript)
                throw new AgentClientException("invalid_params",
                    "Pass exactly one of 'script' (Python source) or 'operation' (a run_modify_operation id from list_automation).");
            if (hasScript)
                return RunScript(arguments, mode);

            var operation = PyRevitAutomationOperations.ResolveModify(operationId, arguments["inputs"] ?? new JObject());
            var call = (JObject)arguments.DeepClone();
            call["script"] = operation["source"];
            call["inputs"] = operation["inputs"];
            call.Remove("workspace");
            if (string.IsNullOrEmpty(Text(call, "title")))
                call["title"] = operation["title"];
            return RunScript(call, mode);
        }

        private JToken LookupRevitApi(JObject arguments) {
            var name = arguments.Value<string>("name");
            if (string.IsNullOrWhiteSpace(name))
                name = arguments.Value<string>("query");
            if (string.IsNullOrWhiteSpace(name))
                throw new AgentClientException("invalid_params", "'name' (or its alias 'query') is required.");
            return CallRevit(arguments, "lookup_api", new JObject { ["name"] = name }, exclusive: false);
        }

        private JToken NavigateRevitLink(JObject arguments) {
            var link = arguments["link"] as JObject
                ?? throw new AgentClientException("invalid_params", "'link' must be an element reference returned by inspect_elements.");
            if (link.Value<string>("destination") != "element" || link["ids"] is not JArray ids || ids.Count == 0)
                throw new AgentClientException("invalid_params", "Only non-empty element links are supported.");
            var expected = link["document"] as JObject
                ?? throw new AgentClientException("invalid_params", "The link has no document reference.");
            var parameters = WithTitle(arguments, new JObject {
                ["action"] = arguments.Value<string>("action") ?? "select",
                ["ids"] = ids,
                ["zoom"] = arguments.Value<bool?>("zoom") ?? true,
                ["link_document"] = expected,
            });
            if (expected["key"] is JValue key && key.Type == JTokenType.String)
                parameters["document"] = key;
            return CallRevit(arguments, "show", parameters);
        }

        private static JObject RunParameters(JObject arguments, string mode) {
            var script = arguments.Value<string>("script");
            if (string.IsNullOrWhiteSpace(script))
                throw new AgentClientException("invalid_params", "'script' is required.");

            var parameters = WithTitle(arguments, new JObject {
                ["script"] = script,
                ["mode"] = mode,
                ["inputs"] = arguments["inputs"] ?? new JObject(),
            });
            if (mode == "query")
                parameters["document"] = DocumentKey(arguments) ?? NoDocumentKey;
            else
                WithDocument(arguments, parameters);
            if (arguments["engine"] != null)
                parameters["engine"] = arguments["engine"];
            if (arguments["workspace"] != null)
                parameters["workspace"] = arguments["workspace"];
            if (arguments["timeout_s"] != null)
                parameters["timeout_s"] = arguments["timeout_s"];
            return parameters;
        }

        /// <remarks>
        /// An operation that needs a document runs in the one <c>document</c> names, after a
        /// <c>get_context</c> with <c>keep_changes</c> that relays <c>since_last_call</c> without
        /// clearing it, so the run's own response still reports every change. A refusal carries
        /// the summary the check received.
        /// </remarks>
        private JToken RunAutomation(JObject arguments) {
            var operation = PyRevitAutomationOperations.Resolve(
                arguments.Value<string>("id"), arguments["inputs"]);
            var reason = Reason(arguments);
            JToken sinceLastCall = null;
            string document = null;
            if (operation.Value<bool>("requires_document")) {
                document = DocumentKey(arguments)
                    ?? throw new AgentClientException("invalid_params",
                        $"'{operation.Value<string>("id")}' works in a document: pass 'document', a key from get_context.");
                var context = CallRevit(arguments, "get_context", new JObject { ["keep_changes"] = true }) as JObject;
                sinceLastCall = context?["since_last_call"];
            }
            var parameters = new JObject {
                ["script"] = operation.Value<string>("source"),
                ["mode"] = "query",
                ["title"] = operation.Value<string>("title"),
                ["inputs"] = operation["inputs"],
            };
            if (document != null)
                parameters["document"] = document;
            if (reason != null)
                parameters["reason"] = reason;
            if (arguments["engine"] != null)
                parameters["engine"] = arguments["engine"];
            if (arguments["timeout_s"] != null)
                parameters["timeout_s"] = arguments["timeout_s"];
            JObject run;
            try {
                run = (JObject)CallRevit(arguments, "run", parameters);
            }
            catch (AgentClientException ex) when (sinceLastCall != null) {
                throw ex.WithDetails(new JObject { ["since_last_call"] = sinceLastCall });
            }
            var result = PyRevitMcpRunResults.Compact(run);
            if (sinceLastCall != null && result["since_last_call"] == null)
                result["since_last_call"] = sinceLastCall;
            return result;
        }

        /// <summary>
        /// Adds the agent's <c>title</c> and <c>reason</c> to a request for Revit, where the agent
        /// panel shows them to the user.
        /// </summary>
        /// <exception cref="AgentClientException">
        /// <c>invalid_params</c> when the title is missing, blank or too long, or the reason is
        /// too long.
        /// </exception>
        /// <exception cref="InvalidCastException">
        /// A title or reason that isn't a string; the tool call reports it as <c>invalid_params</c>.
        /// </exception>
        private static JObject WithTitle(JObject arguments, JObject parameters) {
            var title = Text(arguments, "title");
            if (string.IsNullOrEmpty(title))
                throw new AgentClientException("invalid_params",
                    "'title' is required: say in a few words what this call is for. The user sees it in Revit's agent panel.");
            if (title.Length > MaxTitleLength)
                throw new AgentClientException("invalid_params", $"'title' must be at most {MaxTitleLength} characters.");
            parameters["title"] = title;
            var reason = Reason(arguments);
            if (reason != null)
                parameters["reason"] = reason;
            return parameters;
        }

        /// <summary>
        /// Adds the <c>document</c> the agent named to a model request, so the host runs it in that
        /// document and reads element ids there.
        /// </summary>
        /// <exception cref="AgentClientException">
        /// <c>invalid_params</c> when <c>document</c> is missing or not a string.
        /// </exception>
        private static JObject WithDocument(JObject arguments, JObject parameters) {
            parameters["document"] = DocumentKey(arguments)
                ?? throw new AgentClientException("invalid_params",
                    "'document' is required: the key of the document to work in, from get_context's open_documents.");
            return parameters;
        }

        /// <exception cref="InvalidCastException">
        /// A <c>document</c> that isn't a string; the tool call reports it as <c>invalid_params</c>.
        /// </exception>
        private static string DocumentKey(JObject arguments) {
            var token = arguments["document"];
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (token.Type != JTokenType.String)
                throw new InvalidCastException();
            var key = token.Value<string>().Trim();
            return key.Length == 0 ? null : key;
        }

        private static string Reason(JObject arguments) {
            var reason = Text(arguments, "reason");
            if (reason != null && reason.Length > MaxReasonLength)
                throw new AgentClientException("invalid_params", $"'reason' must be at most {MaxReasonLength} characters.");
            return string.IsNullOrEmpty(reason) ? null : reason;
        }

        private static string Text(JObject arguments, string name) {
            return arguments.Value<string>(name)?.Trim();
        }

        private static JToken GetRun(JObject arguments) {
            var runId = arguments.Value<string>("run_id");
            var runDir = PyRevitAgentClient.FindRunDir(runId)
                ?? throw new AgentClientException("run_not_found", "No recorded run with id " + runId);

            var responsePath = Path.Combine(runDir, "response.json");
            var run = File.Exists(responsePath) ? (JObject)JsonText.Parse(File.ReadAllText(responsePath)) : new JObject();
            PyRevitMcpRunResults.WithoutLocalOnlyFields(run);
            run["script"] = ReadIfExists(Path.Combine(runDir, "script.py"));

            var paging = arguments["offset"] != null || arguments["length"] != null;
            var offset = Math.Max(0, arguments.Value<int?>("offset") ?? 0);
            var length = Math.Min(MaxRunResultPage, Math.Max(1, arguments.Value<int?>("length") ?? PyRevitMcpRunResults.DefaultResultPageChars));
            var maxBytes = arguments["length"] == null ? PyRevitMcpRunResults.MaxInlineResultBytes : int.MaxValue;
            var resultPath = Path.Combine(runDir, "result.json");
            if (File.Exists(resultPath)) {
                run["result_page"] = ReadResultPage(resultPath, offset, length, maxBytes);
            }
            else if (run["result"] is JToken inline && inline.Type != JTokenType.Null) {
                var text = inline.ToString(Formatting.None);
                if (PyRevitMcpRunResults.Utf8Bytes(text) > PyRevitMcpRunResults.MaxInlineResultBytes || paging) {
                    run.Remove("result");
                    run["result_page"] = ResultPage(text, offset, length, maxBytes);
                }
            }
            if (paging)
                return new JObject { ["run_id"] = run.Value<string>("run_id") ?? RunIdOf(runDir), ["result_page"] = run["result_page"] ?? JValue.CreateNull() };
            return PageFirst(run);
        }

        /// <summary>
        /// The run id a run folder is named after (<c>&lt;timestamp&gt;-&lt;run_id&gt;</c>), for a record that
        /// lost its own, so a call by request id never echoes the request id as the run id.
        /// </summary>
        private static string RunIdOf(string runDir) {
            var name = Path.GetFileName(runDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return name.Substring(name.LastIndexOf('-') + 1);
        }

        /// <summary>Room left in a default page for its offset, length and total and the reply around it.</summary>
        private const int PageFieldsBytes = 512;

        private static readonly string[] LongRecordFields = { "output", "script" };

        /// <remarks>
        /// A client that cuts a long tool result keeps its start, so the short outcome fields
        /// come first, then the page an agent was sent for, then the recorded output and script.
        /// </remarks>
        private static JObject PageFirst(JObject run) {
            if (!(run["result_page"] is JToken page))
                return run;
            var ordered = new JObject();
            foreach (var property in run.Properties())
                if (property.Name != "result_page" && !LongRecordFields.Contains(property.Name))
                    ordered[property.Name] = property.Value;
            ordered["result_page"] = page;
            foreach (var name in LongRecordFields)
                if (run[name] != null)
                    ordered[name] = run[name];
            return ordered;
        }

        /// <summary>
        /// A page of a result the host kept inline in <c>response.json</c>, which the MCP server
        /// returned only as a summary; same shape as a page of <c>result.json</c>.
        /// </summary>
        private static JObject ResultPage(string text, int offset, int length, int maxBytes) {
            return PageOf(text, 0, text.Length, offset, length, maxBytes);
        }

        /// <summary>
        /// The page of a result's text that starts at <paramref name="offset"/>, cut from
        /// <paramref name="window"/>, the part of the text that starts at character
        /// <paramref name="windowStart"/>.
        /// </summary>
        /// <remarks>
        /// Invariant: a page never starts or ends inside a surrogate pair, which the response
        /// writer would turn into U+FFFD. An offset inside a pair starts the page one character
        /// early and reports that offset; an end inside a pair takes the whole pair. The window
        /// must hold the character before <paramref name="offset"/> and the one after the page.
        /// A page also stops before <paramref name="maxBytes"/> of UTF-8, which keeps a default
        /// page of text outside ASCII within the inline limit that made the result paged.
        /// </remarks>
        private static JObject PageOf(string window, long windowStart, long total, int offset, int length, int maxBytes) {
            var from = Math.Min(offset, total);
            var at = (int)(from - windowStart);
            if (from > 0 && from < total && char.IsLowSurrogate(window[at]) && char.IsHighSurrogate(window[at - 1])) {
                from--;
                at--;
            }
            var count = (int)Math.Min(length, total - from);
            if (count > 0 && from + count < total && char.IsHighSurrogate(window[at + count - 1]))
                count++;
            var page = window.Substring(at, count);
            if (maxBytes < int.MaxValue)
                page = PyRevitMcpRunResults.CutToJsonBytes(page, maxBytes - PageFieldsBytes);
            return new JObject {
                ["offset"] = from,
                ["length"] = page.Length,
                ["total_length"] = total,
                ["text"] = page,
            };
        }

        private static readonly string[] RecordingArguments = { "recording_id", "offset", "limit" };

        private static JToken GetRecording(JObject arguments) {
            var unknown = arguments.Properties().Select(property => property.Name).FirstOrDefault(name => !RecordingArguments.Contains(name));
            if (unknown != null)
                throw new AgentClientException("invalid_params", "Unknown argument '" + unknown + "'. Use recording_id, offset and limit.");
            var recordingId = arguments.Value<string>("recording_id");
            if (string.IsNullOrWhiteSpace(recordingId))
                return new JObject { ["recordings"] = new JArray(AgentRecordingReader.List(PyRevitAgentClient.RecordingsDir, 20)) };
            var offset = Math.Max(0, OptionalInt(arguments, "offset") ?? 0);
            var limit = Math.Min(MaxRecordingEvents, Math.Max(1, OptionalInt(arguments, "limit") ?? DefaultRecordingEvents));
            var directory = AgentRecordingReader.FindDirectory(PyRevitAgentClient.RecordingsDir, recordingId)
                ?? throw new AgentClientException("recording_not_found", "No recording with id " + recordingId);
            return AgentRecordingReader.ReadRecording(directory, offset, limit);
        }

        private static int? OptionalInt(JObject arguments, string name) {
            var token = arguments[name];
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (token.Type != JTokenType.Integer || token.Value<long>() > int.MaxValue || token.Value<long>() < int.MinValue)
                throw new AgentClientException("invalid_params", "'" + name + "' must be an integer.");
            return token.Value<int>();
        }

        /// <remarks>
        /// Streams the file and keeps one character on each side of the page, so
        /// <see cref="PageOf"/> can keep surrogate pairs whole without reading the whole result.
        /// </remarks>
        private static JObject ReadResultPage(string path, int offset, int length, int maxBytes) {
            var window = new StringBuilder();
            var windowStart = Math.Max(0L, (long)offset - 1);
            var windowEnd = (long)offset + length + 1;
            var buffer = new char[64 * 1024];
            long total = 0;
            using (var reader = new StreamReader(path)) {
                int read;
                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0) {
                    var from = Math.Max(windowStart, total);
                    var to = Math.Min(windowEnd, total + read);
                    if (to > from)
                        window.Append(buffer, (int)(from - total), (int)(to - from));
                    total += read;
                }
            }
            return PageOf(window.ToString(), Math.Min(windowStart, total), total, offset, length, maxBytes);
        }

        private static string ReadIfExists(string path) {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }

        private static void StopProgress(Timer progress) {
            if (progress == null)
                return;
            using (var finished = new ManualResetEvent(false)) {
                progress.Dispose(finished);
                finished.WaitOne();
            }
        }

        private Timer StartProgress(JToken progressToken) {
            if (progressToken == null)
                return null;

            var ticks = 0;
            return new Timer(_ => {
                ticks++;
                WriteUnlessClosed(new JObject {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "notifications/progress",
                    ["params"] = new JObject {
                        ["progressToken"] = progressToken,
                        ["progress"] = ticks,
                        ["message"] = "Waiting for Revit (a modify run waits for the user to approve it in Revit)",
                    },
                });
            }, null, ProgressInterval, ProgressInterval);
        }

        private void Write(JObject message) {
            var text = message.ToString(Formatting.None);
            lock (writeLock)
                output.WriteLine(text);
        }

        /// <summary>
        /// Writes from a tool call or progress timer, dropping the message when the client has
        /// closed the output, so a late answer can't fault the call or crash the timer thread.
        /// </summary>
        private void WriteUnlessClosed(JObject message) {
            try {
                Write(message);
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException) {
            }
        }

        private static JObject Result(JToken id, JToken result) {
            return new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
        }

        private static JObject Error(JToken id, int code, string message, JObject data = null) {
            var error = new JObject { ["code"] = code, ["message"] = message };
            if (data != null)
                error["data"] = data;
            return new JObject {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = error,
            };
        }

        /// <summary>
        /// Returns a capture as an MCP image block (what the model looks at) plus a short text
        /// block with the view and the saved file path; the base64 data is not repeated in text.
        /// </summary>
        private static JObject ImageResult(JObject captured) {
            var data = captured.Value<string>("image_base64");
            captured.Remove("image_base64");
            return new JObject {
                ["content"] = new JArray(
                    new JObject { ["type"] = "image", ["data"] = data, ["mimeType"] = "image/png" },
                    new JObject { ["type"] = "text", ["text"] = captured.ToString(Formatting.None) }),
                ["isError"] = false,
            };
        }

        private static JObject ToolResult(string text, bool isError) {
            return new JObject {
                ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = text }),
                ["isError"] = isError,
            };
        }

        private static JObject TitleProperty(string description = null) {
            return new JObject {
                ["type"] = "string",
                ["maxLength"] = MaxTitleLength,
                ["description"] = description ?? "What this call is for, in a few words. The user sees it in Revit's agent panel.",
            };
        }

        private static JObject ReasonProperty(string description = null) {
            return new JObject {
                ["type"] = "string",
                ["maxLength"] = MaxReasonLength,
                ["description"] = description ?? "Why you are doing this, when the title doesn't make it obvious. The user sees it in Revit's agent panel.",
            };
        }

        private static JObject DocumentProperty(string description = null) {
            return new JObject {
                ["type"] = "string",
                ["description"] = description
                    ?? "Key of the document to work in, from get_context (open_documents[].key). Element ids are read in this document.",
            };
        }

        private static JObject RevitProperty() {
            return new JObject {
                ["type"] = new JArray("string", "integer", "null"),
                ["description"] = "Target Revit: a year (e.g. \"2024\"), a process id, or the name of the pyRevit clone the session runs. Leave it out unless list_revit_instances shows more than one session.",
            };
        }

        private static JObject EngineProperty() {
            return new JObject {
                ["type"] = "string",
                ["enum"] = new JArray("ironpython", "cpython"),
                ["description"] = "Script engine. Defaults to get_context.scripting.default_engine; see scripting.engines for each engine's Python version and syntax limits. An administrator can lock the engine, and a run that names another one is refused with engine_locked.",
            };
        }

        private static JObject PointProperty(string description) {
            return new JObject {
                ["type"] = "array",
                ["items"] = new JObject { ["type"] = "number" },
                ["minItems"] = 3,
                ["maxItems"] = 3,
                ["description"] = description,
            };
        }

        private static JObject InputsProperty(string description = null) {
            return new JObject {
                ["type"] = "object",
                ["description"] = description ?? "Values exposed to the script as the `inputs` dict.",
            };
        }

        private static JObject TimeoutProperty() {
            return new JObject {
                ["type"] = "number",
                ["minimum"] = 0.001,
                ["maximum"] = 3600,
                ["description"] = "Seconds the script may run before it is stopped and rolled back with error 'timeout' (default 300, max 3600). "
                    + "Stops Python code, not a single long Revit API call. Not enforced when get_context shows "
                    + "agent.reckless: true; then a script that never ends hangs Revit.",
            };
        }

        private static JObject WorkspaceProperty() {
            return new JObject {
                ["type"] = "string",
                ["description"] = "Absolute path of a folder with your own helper modules (plan data, functions). It is appended to sys.path for the run, after the library paths, so give its modules unique names: a name that a library module already has resolves to the library. Its modules are re-imported fresh every run, so `import house_plan` sees your latest edits.",
            };
        }

        /// <summary>
        /// The MCP tools this server exposes, in the order <c>tools/list</c> reports them.
        /// </summary>
        /// <remarks>
        /// Invariant: each tool's schema and handler live in one entry, so a tool can't be
        /// listed without being callable or the other way round. Schemas are built on every
        /// <c>tools/list</c>, so <c>get_skill</c> always lists the skills on disk.
        /// </remarks>
        private List<McpTool> CreateTools() {
            return new List<McpTool> {
                new McpTool("list_skills", readOnly: true, new string[0],
                    () => ("List the available task skills with their source and content hash. User skills are disabled until the user explicitly enables them in pyRevit configuration.",
                        new JObject()),
                    _ => PyRevitAgentSkills.List()),

                new McpTool("get_skill", readOnly: true, new[] { "name" },
                    () => {
                        var skills = PyRevitAgentSkills.Load();
                        return ("Read a skill: task guidance for Revit scripting. Read revit-scripting before your first script, then the skill for your task. "
                            + "Use list_skills for source and hash metadata. Skills: " + string.Join("; ", skills.Select(PyRevitAgentSkills.Summary)),
                            new JObject {
                                ["name"] = new JObject {
                                    ["type"] = "string",
                                    ["enum"] = new JArray(skills.Select(skill => skill.Name)),
                                },
                                ["file"] = new JObject {
                                    ["type"] = "string",
                                    ["description"] = "Another markdown file in the skill folder, as listed at the end of the skill (default SKILL.md).",
                                },
                            });
                    },
                    arguments => new JValue(PyRevitAgentSkills.Read(arguments.Value<string>("name"), arguments.Value<string>("file")))),

                new McpTool("list_revit_instances", readOnly: true, new string[0],
                    () => ("List running Revit sessions that have the pyRevit agent host, with their version, process id and agent session state. "
                        + "'busy': true means that Revit is serving another call, from this session or another client, so it could not be pinged.",
                        new JObject()),
                    _ => ListInstances()),

                new McpTool("request_session", readOnly: true, new string[0],
                    () => ("Ask the user to start an agent session in Revit. Model tools answer session_inactive until the user starts one; "
                        + "only the user can, in Revit. Tell the user what you asked for and that you are waiting.",
                        new JObject {
                            ["reason"] = ReasonProperty("What you want to do in the model, shown to the user in Revit."),
                            ["revit"] = RevitProperty(),
                        }),
                    arguments => CallRevit(arguments, "request_session", new JObject { ["reason"] = Reason(arguments) })),

                new McpTool("get_context", readOnly: true, new string[0],
                    () => ("Snapshot of the target Revit: versions, engines, agent policy and session, the open documents with the keys "
                        + "model tools take as 'document', the active document, view, selection and levels. Call this first.",
                        new JObject { ["revit"] = RevitProperty() }),
                    arguments => CallRevit(arguments, "get_context", new JObject())),

                new McpTool("inspect_elements", readOnly: true, new[] { "ids", "title", "document" },
                    () => ("Describe elements by id: class, category, name, type, level, location, bounding box and (by default) every parameter with display and raw values.",
                        new JObject {
                            ["ids"] = new JObject {
                                ["type"] = "array",
                                ["items"] = new JObject { ["type"] = "integer" },
                                ["description"] = "Element ids (at most 50).",
                            },
                            ["parameters"] = new JObject { ["type"] = "boolean", ["description"] = "Include parameters (default true)." },
                            ["document"] = DocumentProperty(),
                            ["title"] = TitleProperty(),
                            ["reason"] = ReasonProperty(),
                            ["revit"] = RevitProperty(),
                        }),
                    arguments => CallRevit(arguments, "inspect_elements", WithDocument(arguments, WithTitle(arguments, new JObject {
                        ["ids"] = arguments["ids"],
                        ["parameters"] = arguments["parameters"] ?? true,
                    })))),

                new McpTool("lookup_pyrevit_api", readOnly: true, new[] { "query" },
                    () => ("Search pyrevitlib (pyrevit.revit: query, create, update, units, ui, Transaction) and rpw (rpw.db) before writing "
                        + "raw Revit API code. Pass a module ('pyrevit.revit.db.create') to list its functions, a function name ('find_type', "
                        + "'pyrevit.revit.db.create.create_gable_roof') for its signature and docstring, or words ('section box', 'room') to search. "
                        + "Works without Revit.",
                        new JObject {
                            ["query"] = new JObject { ["type"] = "string", ["description"] = "Module, function or class name, or search words." },
                            ["limit"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 100, ["description"] = "Results to return: module members default 25, matches default 10." },
                            ["offset"] = new JObject { ["type"] = "integer", ["minimum"] = 0, ["description"] = "Zero-based result offset; pass next_offset to continue." },
                        }),
                    arguments => PyRevitLibraryIndex.Lookup(
                        arguments.Value<string>("query"),
                        arguments.Value<int?>("limit"),
                        arguments.Value<int?>("offset"))),

                new McpTool("lookup_revit_api_versions", readOnly: true, new[] { "name" },
                    () => ("Check in which Revit years (2021 onward) a Revit API type or member exists, when it became obsolete and what Autodesk says to use instead, "
                        + "e.g. 'ElementId.IntegerValue', 'DisplayUnitType', 'Wall'. A type returns the members that differ between years. Use it before writing code that must run on several Revit versions. "
                        + "Works without Revit, from the API catalog that ships with pyRevit.",
                        new JObject {
                            ["name"] = new JObject { ["type"] = "string", ["description"] = "Type name or Type.Member." },
                        }),
                    arguments => PyRevitApiCatalog.Lookup(arguments.Value<string>("name"))),

                new McpTool("list_automation", readOnly: true, new string[0],
                    () => ("List the reviewed pyRevit and rpw automation APIs by stable identifier. An entry with invocable true runs through run_automation, "
                        + "taking the inputs it lists (element = an element id resolved to the element, elements = a list of them, element_id and element_ids = ids kept as ElementId, "
                        + "point = [x, y] or [x, y, z] of numbers or length strings, points = a list of points, strings = a list of strings, enum:A|B = one of the listed values). "
                        + "An entry with run_modify_operation true changes the model: call run_modify with operation set to its id and those inputs. Results are paginated and work without Revit.",
                        new JObject {
                            ["offset"] = new JObject { ["type"] = "integer", ["minimum"] = 0, ["description"] = "Zero-based result offset." },
                            ["limit"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 50, ["description"] = "Results to return, default 25." },
                        }),
                    arguments => PyRevitLibraryIndex.ListAutomation(
                        arguments.Value<int?>("offset") ?? 0,
                        arguments.Value<int?>("limit") ?? 25)),

                new McpTool("run_automation", readOnly: true, new[] { "id", "inputs" },
                    () => ("Run a reviewed read-only automation operation (invocable in list_automation) with the inputs it lists. "
                        + "Only operations marked query or pure that open no transaction can be invoked, and the run is a query, so model changes are rolled back. The operations are shipped pyRevit and rpw functions that read the model; the marker limits their mode and transactions, not what the Python they call can reach. This does not accept Python source, module names or callable names.",
                        new JObject {
                            ["id"] = new JObject { ["type"] = "string", ["description"] = "Invocable automation identifier, such as pyrevit.units.parse-length." },
                            ["inputs"] = new JObject { ["type"] = "object", ["description"] = "Operation input object." },
                            ["engine"] = EngineProperty(),
                            ["timeout_s"] = TimeoutProperty(),
                            ["document"] = DocumentProperty(
                                "Key of the document to work in, from get_context (open_documents[].key). Required when the operation needs a document."),
                            ["reason"] = ReasonProperty(),
                            ["revit"] = RevitProperty(),
                        }),
                    RunAutomation),

                new McpTool("lookup_revit_api", readOnly: true, new string[0],
                    () => ("Look up a Revit API type or member in the running Revit version, e.g. 'Wall', 'Autodesk.Revit.DB.Wall', 'Wall.Create', 'ElementId.Value'. Returns signatures, enum values and obsolete markers. "
                        + "Pass it as name, or as query like lookup_pyrevit_api.",
                        new JObject {
                            ["name"] = new JObject { ["type"] = "string", ["description"] = "Type name or Type.Member." },
                            ["query"] = new JObject { ["type"] = "string", ["description"] = "Alias for name." },
                            ["revit"] = RevitProperty(),
                        }),
                    LookupRevitApi),

                new McpTool("create_project", readOnly: false, destructive: false, new[] { "path", "title" },
                    () => ("Create a new Revit project from a template, save it to 'path' and open it as the active document. "
                        + "Use it when no model is open, or the task starts from scratch. The user's policy decides: readonly refuses, ask prompts the user, auto proceeds. "
                        + "Never overwrites a file. Returns the new context, like get_context; without a session, only the opened document and the session state.",
                        new JObject {
                            ["path"] = new JObject { ["type"] = "string", ["description"] = "Absolute path of the .rvt file to create. It must not exist and its folder must." },
                            ["template"] = new JObject { ["type"] = "string", ["description"] = "Path of the .rte template. Defaults to Revit's default project template." },
                            ["title"] = TitleProperty(),
                            ["reason"] = ReasonProperty(),
                            ["revit"] = RevitProperty(),
                        }),
                    arguments => CallRevit(arguments, "create_project", WithTitle(arguments, new JObject {
                        ["path"] = arguments["path"],
                        ["template"] = arguments["template"],
                    }))),

                new McpTool("create_family", readOnly: false, destructive: false, new[] { "path", "title" },
                    () => ("Create a new Revit family from a family template, save it to 'path' and open it as the active document. "
                        + "Use it to start a family from scratch; open an existing one with open_document. The user's policy decides: readonly refuses, ask prompts the user, auto proceeds. "
                        + "Never overwrites a file. Returns the new context, like get_context; without a session, only the opened document and the session state.",
                        new JObject {
                            ["path"] = new JObject { ["type"] = "string", ["description"] = "Absolute path of the .rfa file to create. It must not exist and its folder must." },
                            ["template"] = new JObject { ["type"] = "string", ["description"] = "Path of the .rft family template. Defaults to the Generic Model template in Revit's family template folder; the error says what was searched when there is none." },
                            ["title"] = TitleProperty(),
                            ["reason"] = ReasonProperty(),
                            ["revit"] = RevitProperty(),
                        }),
                    arguments => CallRevit(arguments, "create_family", WithTitle(arguments, new JObject {
                        ["path"] = arguments["path"],
                        ["template"] = arguments["template"],
                    }))),

                new McpTool("open_document", readOnly: false, destructive: false, new[] { "path", "title" },
                    () => ("Open an existing .rvt project or .rfa family from 'path' and make it the active document, or activate it when it is already open. "
                        + "Workshared projects are refused: the user opens those in Revit with Create New Local. The user's policy decides: readonly refuses, ask prompts the user, auto proceeds. "
                        + "A document opened here joins the agent session, if there is one. Returns the new context, like get_context; without a session, only the opened document and the session state.",
                        new JObject {
                            ["path"] = new JObject { ["type"] = "string", ["description"] = "Absolute path of an existing .rvt or .rfa file." },
                            ["title"] = TitleProperty(),
                            ["reason"] = ReasonProperty(),
                            ["revit"] = RevitProperty(),
                        }),
                    arguments => CallRevit(arguments, "open_document", WithTitle(arguments, new JObject {
                        ["path"] = arguments["path"],
                    }))),

                new McpTool("show_elements", readOnly: false, destructive: false, new[] { "title", "document" },
                    () => ("Show elements to the user in the active view, without an approval prompt and without changing model elements: "
                        + "select them, temporarily isolate or hide them (Revit's temporary hide/isolate), or reset that mode. "
                        + "Target element ids and/or whole categories (resolved to the elements visible in the active view). "
                        + "When zoom fails, the response has zoomed=false and a zoom_failed error with Revit's message.",
                        new JObject {
                            ["action"] = new JObject {
                                ["type"] = "string",
                                ["enum"] = new JArray("select", "isolate", "hide", "reset"),
                                ["description"] = "select (default), isolate, hide, or reset (end temporary hide/isolate in the active view).",
                            },
                            ["ids"] = new JObject {
                                ["type"] = "array",
                                ["items"] = new JObject { ["type"] = "integer" },
                                ["description"] = "Element ids.",
                            },
                            ["categories"] = new JObject {
                                ["type"] = "array",
                                ["items"] = new JObject { ["type"] = "string" },
                                ["description"] = "BuiltInCategory names such as OST_Windows or OST_Doors.",
                            },
                            ["zoom"] = new JObject { ["type"] = "boolean", ["description"] = "Also zoom the view to the elements." },
                            ["document"] = DocumentProperty("Key of the document whose elements to show, from get_context. It must be the active document."),
                            ["title"] = TitleProperty(),
                            ["reason"] = ReasonProperty(),
                            ["revit"] = RevitProperty(),
                        }),
                    arguments => CallRevit(arguments, "show", WithDocument(arguments, WithTitle(arguments, new JObject {
                        ["action"] = arguments["action"] ?? "select",
                        ["ids"] = arguments["ids"],
                        ["categories"] = arguments["categories"],
                        ["zoom"] = arguments["zoom"] ?? false,
                    })))),

                new McpTool("navigate_revit_link", readOnly: false, destructive: false, new[] { "link", "title" },
                    () => ("Navigate an element link returned by inspect_elements. The active Revit document must still match the link; stale links return an actionable error. This selects or temporarily presents elements only.",
                        new JObject {
                            ["link"] = new JObject { ["type"] = "object", ["description"] = "An element link from inspect_elements." },
                            ["action"] = new JObject { ["type"] = "string", ["enum"] = new JArray("select", "isolate", "hide") },
                            ["zoom"] = new JObject { ["type"] = "boolean", ["description"] = "Zoom to the linked elements (default true)." },
                            ["title"] = TitleProperty(),
                            ["reason"] = ReasonProperty(),
                            ["revit"] = RevitProperty(),
                        }),
                    NavigateRevitLink),

                new McpTool("capture_view", readOnly: false, destructive: false, new[] { "title", "document" },
                    () => ("Take a PNG of a Revit view to check your work visually. mode 'export' (default) renders the view "
                        + "through Revit and works for any view by name or id; a name shared by several views fails with "
                        + "view_ambiguous listing their ids; pass 'view_type' to narrow by type. mode 'viewport' renders an open view through Revit "
                        + "cropped to the region its window shows now: the user's zoom, pan and temporary isolate, without "
                        + "selection highlight, and unaffected by other windows; it fails with view_too_narrow when the window is "
                        + "more than 4 times taller than wide (activate the view and enlarge its window, or use mode 'export'). mode 'screen' captures the active view's window "
                        + "exactly as the user sees it, including selection and temporary isolate; it fails with view_not_active "
                        + "for any other view and with view_obscured when another application covers the view. view '3d' renders a temporary "
                        + "3D view of model categories only, framed by a section box around the whole model or around 'elements', "
                        + "seen from 'direction' (never saved); give 'eye' and 'target' for a perspective camera instead, "
                        + "or 'section' for a temporary section, elevation or plan cut at a height. 'detail_level' and "
                        + "'display_style' override the view's own for this capture only, also for named views. "
                        + "The response has annotation_clipped: true when the capture's annotation crop hides an annotation that crosses the crop edge. "
                        + "The image is also saved under %APPDATA%\\pyRevit\\agent\\captures for the user.",
                        new JObject {
                            ["view"] = new JObject {
                                ["type"] = "string",
                                ["description"] = "'active' (default), '3d', a view name, a sheet number, or a view id.",
                            },
                            ["view_type"] = new JObject {
                                ["type"] = "string",
                                ["description"] = "Optional Revit ViewType name such as FloorPlan, CeilingPlan, Section, ThreeD or DrawingSheet; keeps only views of that type when a name is shared. Not with view 'active' or '3d'.",
                            },
                            ["mode"] = new JObject {
                                ["type"] = "string",
                                ["enum"] = new JArray("export", "viewport", "screen"),
                                ["description"] = "export (default), viewport or screen.",
                            },
                            ["width"] = new JObject {
                                ["type"] = "integer",
                                ["minimum"] = 320,
                                ["maximum"] = 2400,
                                ["description"] = "Image width in pixels, 320-2400 (default 1280). Larger images cost more tokens.",
                            },
                            ["direction"] = new JObject {
                                ["type"] = "string",
                                ["enum"] = new JArray("southeast", "southwest", "northeast", "northwest", "south", "north", "east", "west", "top"),
                                ["description"] = "view '3d' only: where the viewer stands (default southeast, looking down at 35 degrees).",
                            },
                            ["elements"] = new JObject {
                                ["type"] = "array",
                                ["items"] = new JObject { ["type"] = "integer" },
                                ["description"] = "view '3d' only: element ids to frame; default is the whole model. Ignored with 'eye' and 'target'.",
                            },
                            ["detail_level"] = new JObject {
                                ["type"] = "string",
                                ["enum"] = new JArray("coarse", "medium", "fine"),
                                ["description"] = "Detail level for this capture only (view '3d' default: medium; named views keep their own). Not for mode 'screen'.",
                            },
                            ["display_style"] = new JObject {
                                ["type"] = "string",
                                ["enum"] = new JArray("wireframe", "hidden_line", "shaded", "shaded_edges"),
                                ["description"] = "Display style for this capture only (view '3d' default: shaded_edges; named views keep their own). Not for mode 'screen'.",
                            },
                            ["eye"] = PointProperty("view '3d' only: camera position in model coordinates, feet. Needs 'target'. Renders a perspective view with no section box."),
                            ["target"] = PointProperty("view '3d' only: the point the camera looks at, feet. Needs 'eye'."),
                            ["section"] = new JObject {
                                ["type"] = "object",
                                ["description"] = "view '3d' only: a temporary section instead of the 3D views, framed on 'elements' or the whole model. "
                                    + "'normal' is the direction the view looks along: horizontal gives a section or elevation, [0,0,-1] a plan cut at origin z.",
                                ["properties"] = new JObject {
                                    ["origin"] = PointProperty("A point on the cutting plane, feet."),
                                    ["normal"] = PointProperty("Look direction: horizontal, or [0,0,-1] for a plan."),
                                    ["depth"] = new JObject {
                                        ["type"] = "number",
                                        ["description"] = "How far the view sees past the plane, feet. Default reaches the far side of the framed elements.",
                                    },
                                },
                                ["required"] = new JArray("origin", "normal"),
                            },
                            ["document"] = DocumentProperty(
                                "Key of the document to capture, from get_context. It must be the active document: Revit switches to any document it renders."),
                            ["title"] = TitleProperty(),
                            ["reason"] = ReasonProperty(),
                            ["revit"] = RevitProperty(),
                        }),
                    arguments => CallRevit(arguments, "capture", WithDocument(arguments, WithTitle(arguments, new JObject {
                        ["view"] = arguments["view"],
                        ["view_type"] = arguments["view_type"],
                        ["mode"] = arguments["mode"],
                        ["width"] = arguments["width"],
                        ["direction"] = arguments["direction"],
                        ["elements"] = arguments["elements"],
                        ["detail_level"] = arguments["detail_level"],
                        ["display_style"] = arguments["display_style"],
                        ["eye"] = arguments["eye"],
                        ["target"] = arguments["target"],
                        ["section"] = arguments["section"],
                    })))),

                new McpTool("run_query", readOnly: false, new[] { "script", "title" },
                    () => ("Run a read-only Python script in Revit and return `result`, printed output, and any error with traceback. Model changes made during the run are rolled back and must not be made. A document the script creates, such as from `NewFamilyDocument` or `EditFamily`, is outside that rollback: it is reported in `changes.other_documents` with a `scope` instead of `rolled_back` and does not fail the run. A document opened from a file, such as with `OpenDocumentFile`, must not be modified: doing so fails the run with `other_document_modified`. The script itself runs with full access to Revit and the machine; the guard only covers what happens while it runs.",
                        new JObject {
                            ["script"] = new JObject { ["type"] = "string", ["description"] = "Python source. Assign `result` to return data." },
                            ["document"] = DocumentProperty("Key of the document to run in, from get_context; the script's `doc`. `uidoc` is set only when it is the active document. "
                                + "Required while a document is open. Leave it out only when get_context lists none, for example to open the first model; `doc` and `uidoc` are then None."),
                            ["title"] = TitleProperty(),
                            ["reason"] = ReasonProperty(),
                            ["inputs"] = InputsProperty(),
                            ["engine"] = EngineProperty(),
                            ["timeout_s"] = TimeoutProperty(),
                            ["workspace"] = WorkspaceProperty(),
                            ["revit"] = RevitProperty(),
                        }),
                    arguments => RunScript(arguments, "query"), openWorld: true),

                new McpTool("run_modify", readOnly: false, new[] { "document" },
                    () => ("Run a Python script that changes the model, or a reviewed modify operation (run_modify_operation in list_automation) named by operation with its inputs; pass exactly one of script or operation. With dry_run=true the change set is returned and everything is rolled back. Otherwise, under agent policy 'ask', Revit shows the user an approval prompt with the changed elements isolated; under policy 'auto' the change is committed directly. Kept changes become one undo entry named 'Agent: <title>'. Status 'rejected' means the user discarded the changes.",
                        new JObject {
                            ["script"] = new JObject { ["type"] = "string", ["description"] = "Python source. Open transactions with DB.Transaction; assign `result` to return data. Required unless operation is given." },
                            ["operation"] = new JObject { ["type"] = "string", ["description"] = "Id of a marked modify operation from list_automation (run_modify_operation true), such as pyrevit.walls.create. Runs a fixed script that calls it with inputs; not allowed together with script." },
                            ["document"] = DocumentProperty("Key of the document to change, from get_context; the script's `doc`. The run may also change the session's other documents; changing a document outside the session fails it."),
                            ["title"] = TitleProperty("What the change does, in a few words. The user sees it in Revit's agent panel and approval prompt, and it becomes the undo name. Required with script; defaults to the operation's summary."),
                            ["reason"] = ReasonProperty(),
                            ["dry_run"] = new JObject { ["type"] = "boolean", ["description"] = "Preview only: run, report the change set, roll back." },
                            ["inputs"] = InputsProperty("Inputs object: the script's `inputs`, or the operation's inputs as listed by list_automation."),
                            ["engine"] = EngineProperty(),
                            ["timeout_s"] = TimeoutProperty(),
                            ["workspace"] = WorkspaceProperty(),
                            ["revit"] = RevitProperty(),
                        }),
                    RunModify, openWorld: true),

                new McpTool("get_run", readOnly: true, new[] { "run_id" },
                    () => ("Read a recorded run by run_id, or by the request_id of a request that got no answer: response, script, and the first page of a result too large to return inline. Pass offset/length to get only a page of the result.",
                        new JObject {
                            ["run_id"] = new JObject { ["type"] = "string" },
                            ["offset"] = new JObject { ["type"] = "integer", ["description"] = "Character offset into a truncated result." },
                            ["length"] = new JObject { ["type"] = "integer", ["description"] = "Characters to return (default 32768, max 204800)." },
                        }),
                    GetRun),

                new McpTool("get_recording", readOnly: true, new string[0],
                    () => ("Read a recording of what happened in Revit, which the user started in Revit's agent panel or accepted there after 'pyrevit agent record start': a JSON timeline of element changes per transaction (category, family and type, location), pyRevit commands with their output, log messages and tracebacks, extension breadcrumbs from recorder.mark, view and selection changes, dialogs, warnings and screenshot file references. "
                        + "Without recording_id it lists recent recordings. Screenshots are files under the recording's directory; the events carry their relative path. A recording still in progress can be read too. Recording files are stored locally; recording data returned to the client may be sent to its model provider.",
                        new JObject {
                            ["recording_id"] = new JObject { ["type"] = "string", ["description"] = "Id from the recordings list or from 'record start'." },
                            ["offset"] = new JObject { ["type"] = "integer", ["description"] = "Index of the first event to return (default 0)." },
                            ["limit"] = new JObject { ["type"] = "integer", ["description"] = "Events to return (default 200, max 1000)." },
                        }),
                    GetRecording),
            };
        }

        private sealed class McpTool {
            private readonly bool readOnly;
            private readonly bool destructive;
            private readonly bool openWorld;
            private readonly string[] required;
            private readonly Func<(string Description, JObject Properties)> schema;
            private readonly Func<JObject, JToken> handler;

            public McpTool(
                string name, bool readOnly, string[] required,
                Func<(string Description, JObject Properties)> schema, Func<JObject, JToken> handler, bool openWorld = false)
                : this(name, readOnly, !readOnly, required, schema, handler, openWorld) {
            }

            public McpTool(
                string name, bool readOnly, bool destructive, string[] required,
                Func<(string Description, JObject Properties)> schema, Func<JObject, JToken> handler, bool openWorld = false) {
                Name = name;
                this.readOnly = readOnly;
                this.destructive = destructive;
                this.openWorld = openWorld;
                this.required = required;
                this.schema = schema;
                this.handler = handler;
            }

            public string Name { get; }

            /// <summary>
            /// Checks the arguments against the tool's inputSchema, then runs the tool.
            /// </summary>
            /// <remarks>
            /// Checks the type, numeric range and array length of every argument that is given,
            /// nested object properties included. Required arguments and enums are left to
            /// the handlers and the host, which default or normalize some of them. An explicit JSON
            /// <c>null</c> is a value like any other: it passes only where the schema lists "null".
            /// </remarks>
            /// <exception cref="AgentClientException"><c>invalid_params</c>, before anything is sent to Revit.</exception>
            public JToken Handle(JObject arguments) {
                ValidateProperties(schema().Properties, arguments, string.Empty);
                return handler(arguments);
            }

            private static void ValidateProperties(JObject properties, JObject values, string prefix) {
                foreach (var property in properties.Properties()) {
                    var value = values[property.Name];
                    if (value != null)
                        Validate((JObject)property.Value, value, prefix + property.Name);
                }
            }

            private static void Validate(JObject schema, JToken value, string name) {
                var types = schema["type"] is JArray list
                    ? list.Values<string>().ToArray()
                    : new[] { schema.Value<string>("type") };
                if (!types.Any(type => HasType(value, type)))
                    throw InvalidArgument($"'{name}' must be of type {string.Join(" or ", types)}.");
                if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float) {
                    var number = value.Value<double>();
                    if (schema["minimum"] != null && number < schema.Value<double>("minimum"))
                        throw InvalidArgument($"'{name}' must be at least {schema.Value<double>("minimum").ToString(CultureInfo.InvariantCulture)}.");
                    if (schema["maximum"] != null && number > schema.Value<double>("maximum"))
                        throw InvalidArgument($"'{name}' must be at most {schema.Value<double>("maximum").ToString(CultureInfo.InvariantCulture)}.");
                }
                if (value is JArray array) {
                    if (schema["minItems"] != null && array.Count < schema.Value<int>("minItems"))
                        throw InvalidArgument($"'{name}' must have at least {schema["minItems"]} items.");
                    if (schema["maxItems"] != null && array.Count > schema.Value<int>("maxItems"))
                        throw InvalidArgument($"'{name}' must have at most {schema["maxItems"]} items.");
                    if (schema["items"] is JObject items)
                        for (var index = 0; index < array.Count; index++)
                            Validate(items, array[index], $"{name}[{index}]");
                }
                if (value is JObject nested && schema["properties"] is JObject nestedProperties)
                    ValidateProperties(nestedProperties, nested, name + ".");
            }

            private static bool HasType(JToken value, string type) {
                switch (type) {
                    case null: return true;
                    case "null": return value.Type == JTokenType.Null;
                    case "string": return value.Type == JTokenType.String;
                    case "boolean": return value.Type == JTokenType.Boolean;
                    case "object": return value.Type == JTokenType.Object;
                    case "array": return value.Type == JTokenType.Array;
                    case "integer":
                        return value.Type == JTokenType.Integer
                            || value.Type == JTokenType.Float && !double.IsInfinity(value.Value<double>())
                                && Math.Floor(value.Value<double>()) == value.Value<double>();
                    case "number":
                        return value.Type == JTokenType.Integer
                            || value.Type == JTokenType.Float && !double.IsNaN(value.Value<double>()) && !double.IsInfinity(value.Value<double>());
                    default: return true;
                }
            }

            private static AgentClientException InvalidArgument(string message) {
                return new AgentClientException("invalid_params", message);
            }

            public JObject Describe() {
                var (description, properties) = schema();
                return new JObject {
                    ["name"] = Name,
                    ["description"] = description,
                    ["inputSchema"] = new JObject {
                        ["type"] = "object",
                        ["properties"] = properties,
                        ["required"] = new JArray(required),
                    },
                    ["annotations"] = new JObject {
                        ["readOnlyHint"] = readOnly,
                        ["destructiveHint"] = destructive,
                        ["openWorldHint"] = openWorld,
                    },
                };
            }
        }
    }
}
