using System.Globalization;
using pyRevitCLI;
using pyRevitLabs.Common;
using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public partial class McpServerTests : IDisposable {
    private static readonly string[] ReadOnlyTools = {
"list_skills", "get_skill", "list_revit_instances", "request_session", "get_context", "inspect_elements", "lookup_pyrevit_api", "lookup_revit_api_versions", "list_automation",
        "run_automation", "lookup_revit_api", "get_run", "get_recording",
    };

    private static readonly string[] OpenWorldTools = { "run_query", "run_modify" };

    private static readonly string[] PresentationTools = { "show_elements", "navigate_revit_link", "capture_view", "create_project", "create_family", "open_document" };

    private readonly FakeAgentHost host = new FakeAgentHost();

    public void Dispose() {
        host.Dispose();
    }

    private static JObject Request(int id, string method, JObject parameters = null) {
        var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters != null)
            request["params"] = parameters;
        return request;
    }

    private static JObject ToolCall(int id, string tool, JObject arguments = null, JObject meta = null) {
        var parameters = new JObject { ["name"] = tool, ["arguments"] = arguments ?? new JObject() };
        if (meta != null)
            parameters["_meta"] = meta;
        return Request(id, "tools/call", parameters);
    }

    private static List<JObject> Serve(params object[] lines) {
        var input = new StringReader(string.Join("\n", lines.Select(line => line is JObject message ? message.ToString(Formatting.None) : (string)line)));
        var output = new StringWriter();
        PyRevitMcpServer.Serve(null, input, output);
        return output.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JObject.Parse(line))
            .ToList();
    }

    private static JObject Single(object line) => Assert.Single(Serve(line));

    private static string Text(JObject response, int block = 0) => response["result"]["content"][block].Value<string>("text");

    private static JObject Payload(JObject response) => JObject.Parse(Text(response));

    private static bool IsError(JObject response) => response["result"].Value<bool>("isError");

    private static JObject RunResponse(JObject request, string status = "ok", JObject extra = null) {
        var run = new JObject {
            ["status"] = status,
            ["run_id"] = "abc123def456",
            ["mode"] = request["params"].Value<string>("mode"),
            ["decision"] = "rolled_back",
            ["elapsed_ms"] = 5,
        };
        if (extra != null)
            run.Merge(extra);
        return FakeAgentHost.Result(request, run);
    }

    [Fact]
    public void ANewerProtocolVersionIsAnsweredWithTheImplementedOne() {
        var newer = Single(Request(1, "initialize", new JObject { ["protocolVersion"] = "2025-11-25" }));

        Assert.Equal("2025-06-18", newer["result"].Value<string>("protocolVersion"));
    }

    [Fact]
    public void InitializeNegotiatesTheProtocolVersionAndDescribesTheServer() {
        var supported = Single(Request(1, "initialize", new JObject { ["protocolVersion"] = "2025-03-26" }));
        var unsupported = Single(Request(1, "initialize", new JObject { ["protocolVersion"] = "1999-01-01" }));

        Assert.Equal("2025-03-26", supported["result"].Value<string>("protocolVersion"));
        Assert.Equal("2025-06-18", unsupported["result"].Value<string>("protocolVersion"));
        Assert.Equal("pyrevit", supported["result"]["serverInfo"].Value<string>("name"));
        Assert.Equal("0.0.0-tests", supported["result"]["serverInfo"].Value<string>("version"));
        Assert.False(supported["result"]["capabilities"]["tools"].Value<bool>("listChanged"));
        Assert.Contains("get_context", supported["result"].Value<string>("instructions"));
        Assert.Contains("revit-scripting", supported["result"].Value<string>("instructions"));
    }

    [Fact]
    public void PingAnswersWithAnEmptyResult() {
        Assert.Empty(((JObject)Single(Request(7, "ping"))["result"]).Properties());
    }

    [Fact]
    public void DateLikeStringIdsArePreservedOnTheWire() {
        using var input = new StringReader("{\"jsonrpc\":\"2.0\",\"id\":\"2025-06-18T00:00:00Z\",\"method\":\"ping\"}");
        using var output = new StringWriter();

        PyRevitMcpServer.Serve(null, input, output);

        var line = Assert.Single(output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":\"2025-06-18T00:00:00Z\",\"result\":{}}", line.TrimEnd('\r'));
        using var reader = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None };
        var response = JObject.Load(reader);
        Assert.Equal(JTokenType.String, response["id"].Type);
        Assert.Equal("2025-06-18T00:00:00Z", response.Value<string>("id"));
        Assert.Empty((JObject)response["result"]);
    }

    [Fact]
    public void DateLikeProtocolVersionsAreStringsAndNegotiateTheDefaultVersion() {
        var response = Single("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18T00:00:00Z\"}}");

        Assert.Null(response["error"]);
        Assert.Equal("2025-06-18", response["result"].Value<string>("protocolVersion"));
    }

    [Fact]
    public void UnknownMethodsParseErrorsAndNotificationsAreHandledAsJsonRpcRequires() {
        var responses = Serve(
            Request(1, "no/such/method"),
            "",
            "{ this is not json",
            new JObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" },
            Request(2, "ping"));

        Assert.Equal(3, responses.Count);
        Assert.Equal(-32601, responses[0]["error"].Value<int>("code"));
        Assert.Equal("Method not found", responses[0]["error"].Value<string>("message"));
        Assert.Equal(-32700, responses[1]["error"].Value<int>("code"));
        Assert.Equal(JTokenType.Null, responses[1]["id"].Type);
        Assert.Equal(2, responses[2].Value<int>("id"));
    }

    /// <summary>A handshake gets its replies in request order, and the notification, having no id, gets none.</summary>
    [Fact]
    public void AFullClientHandshakeIsAnsweredInOrderWithNothingForTheNotification() {
        var responses = Serve(
            Request(1, "initialize", new JObject { ["protocolVersion"] = "2025-06-18" }),
            new JObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" },
            Request(2, "tools/list"));

        Assert.Equal(2, responses.Count);
        Assert.Equal(1, responses[0].Value<int>("id"));
        Assert.NotNull(responses[0]["result"]);
        Assert.Equal(2, responses[1].Value<int>("id"));
        var tools = Assert.IsType<JArray>(responses[1]["result"]?["tools"]);
        Assert.Contains(tools, tool => tool.Value<string>("name") == "get_context");
    }

    /// <summary>A request line past the 16 MB limit is refused without ending the session (issue #3922).</summary>
    [Fact]
    public void OverLongRequestLineIsRefusedAndTheSessionContinues() {
        var responses = Serve(new string('x', BoundedLineReader.DefaultMaxLineChars + 2), Request(2, "ping"));

        Assert.Equal(2, responses.Count);
        Assert.Equal(-32700, responses[0]["error"].Value<int>("code"));
        Assert.Equal(2, responses[1].Value<int>("id"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    public void InvalidMethodTypesAnswerAnErrorAndDoNotPreventTheNextPing(string method) {
        var request = Request(1, "ping");
        request["method"] = JToken.Parse(method);

        var responses = Serve(request, Request(2, "ping"));

        Assert.Equal(2, responses.Count);
        Assert.Equal(1, responses[0].Value<int>("id"));
        Assert.Equal(-32600, responses[0]["error"].Value<int>("code"));
        Assert.Equal(2, responses[1].Value<int>("id"));
        Assert.Empty((JObject)responses[1]["result"]);
    }

    [Theory]
    [InlineData("name", "{}")]
    [InlineData("name", "[]")]
    [InlineData("name", "42")]
    [InlineData("name", "true")]
    [InlineData("name", "null")]
    [InlineData("arguments", "[]")]
    [InlineData("arguments", "\"invalid\"")]
    [InlineData("arguments", "null")]
    public void InvalidToolCallFieldTypesAnswerAnErrorAndDoNotPreventTheNextPing(string field, string value) {
        var request = ToolCall(1, "get_context");
        request["params"][field] = JToken.Parse(value);

        var responses = Serve(request, Request(2, "ping"));

        Assert.Equal(2, responses.Count);
        var error = Assert.Single(responses.Where(response => response.Value<int>("id") == 1));
        Assert.Equal(-32602, error["error"].Value<int>("code"));
        var ping = Assert.Single(responses.Where(response => response.Value<int>("id") == 2));
        Assert.Empty((JObject)ping["result"]);
        Assert.Empty(host.Requests);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    public void InvalidProtocolVersionTypesAnswerAnErrorAndDoNotPreventTheNextPing(string protocolVersion) {
        var request = Request(1, "initialize", new JObject { ["protocolVersion"] = JToken.Parse(protocolVersion) });

        var responses = Serve(request, Request(2, "ping"));

        Assert.Equal(2, responses.Count);
        Assert.Equal(1, responses[0].Value<int>("id"));
        Assert.Equal(-32602, responses[0]["error"].Value<int>("code"));
        Assert.Equal(2, responses[1].Value<int>("id"));
        Assert.Empty((JObject)responses[1]["result"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyToolNameIsInvalidParamsAndDoesNotReachTheHost(string name) {
        var request = ToolCall(1, "get_context");
        request["params"]["name"] = name;

        var responses = Serve(request, Request(2, "ping"));

        Assert.Equal(2, responses.Count);
        var error = Assert.Single(responses.Where(response => response.Value<int>("id") == 1));
        Assert.Equal(-32602, error["error"].Value<int>("code"));
        var ping = Assert.Single(responses.Where(response => response.Value<int>("id") == 2));
        Assert.Empty((JObject)ping["result"]);
        Assert.Empty(host.Requests);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("true")]
    public void InvalidIdsAreNotReflectedAndDoNotPreventTheNextPing(string id) {
        var request = Request(1, "ping");
        request["id"] = JToken.Parse(id);

        var responses = Serve(request, Request(2, "ping"));

        Assert.Equal(2, responses.Count);
        Assert.Equal(JTokenType.Null, responses[0]["id"].Type);
        Assert.Equal(-32600, responses[0]["error"].Value<int>("code"));
        Assert.Equal(2, responses[1].Value<int>("id"));
        Assert.Empty((JObject)responses[1]["result"]);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1.5")]
    [InlineData("\"request-1\"")]
    [InlineData("null")]
    public void ValidIdsArePreserved(string id) {
        var request = Request(1, "ping");
        request["id"] = JToken.Parse(id);

        var response = Single(request);

        Assert.True(JToken.DeepEquals(request["id"], response["id"]));
        Assert.Empty((JObject)response["result"]);
    }

    [Theory]
    [InlineData("name", "tools/call")]
    [InlineData("protocolVersion", "initialize")]
    public void MissingRequiredFieldsAnswerInvalidParams(string field, string method) {
        var request = method == "tools/call" ? ToolCall(1, "get_context") : Request(1, method, new JObject());
        ((JObject)request["params"]).Remove(field);

        var response = Single(request);

        Assert.Equal(-32602, response["error"].Value<int>("code"));
        Assert.Contains("missing or invalid '" + field + "'", response["error"].Value<string>("message"));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void MissingMethodsAreInvalidRequestsButMalformedNotificationsHaveNoResponse() {
        var request = Request(1, "ping");
        request.Remove("method");

        var responses = Serve(request, new JObject { ["method"] = new JObject() }, Request(2, "ping"));

        Assert.Equal(2, responses.Count);
        Assert.Equal(-32600, responses[0]["error"].Value<int>("code"));
        Assert.Equal(2, responses[1].Value<int>("id"));
    }

    [Fact]
    public void OmittedToolArgumentsDefaultToAnEmptyObject() {
        var request = ToolCall(1, "list_automation");
        ((JObject)request["params"]).Remove("arguments");

        var response = Single(request);

        Assert.False(IsError(response));
        Assert.Empty(host.Requests);
    }

    [Theory]
    [InlineData("run_query", "{\"script\":{}}")]
    [InlineData("run_query", "{\"script\":[]}")]
    [InlineData("run_query", "{\"script\":\"result = 1\",\"title\":{}}")]
    [InlineData("run_modify", "{\"script\":\"x = 1\",\"title\":\"T\",\"document\":{}}")]
    [InlineData("run_query", "{\"script\":\"x = 1\",\"title\":\"T\",\"document\":123}")]
    [InlineData("run_modify", "{\"script\":\"x = 1\",\"title\":\"T\",\"document\":true}")]
    [InlineData("navigate_revit_link", "{\"link\":{\"destination\":{},\"ids\":[1]}}")]
    [InlineData("navigate_revit_link", "{\"link\":{\"destination\":\"element\",\"ids\":[1],\"document\":{}},\"action\":{}}")]
    [InlineData("run_automation", "{\"id\":{}}")]
    [InlineData("get_run", "{\"run_id\":{}}")]
    [InlineData("get_skill", "{\"name\":{}}")]
    [InlineData("get_skill", "{\"name\":\"revit-scripting\",\"file\":{}}")]
    [InlineData("lookup_pyrevit_api", "{\"query\":{}}")]
    [InlineData("lookup_revit_api_versions", "{\"name\":{}}")]
    public void WrongTypedStringArgumentsReturnInvalidParamsWithoutClrDetails(string tool, string arguments) {
        var responses = Serve(ToolCall(1, tool, JObject.Parse(arguments)), Request(2, "ping"));

        Assert.Equal(2, responses.Count);
        var error = Assert.Single(responses.Where(response => response.Value<int>("id") == 1));
        Assert.True(IsError(error));
        Assert.Equal("invalid_params", Payload(error).Value<string>("error"));
        AssertNoClrDetails(Payload(error).Value<string>("message"));
        Assert.Empty(host.Requests);
        var ping = Assert.Single(responses.Where(response => response.Value<int>("id") == 2));
        Assert.Empty((JObject)ping["result"]);
    }

    [Theory]
    [InlineData("list_automation", "offset")]
    [InlineData("list_automation", "limit")]
    [InlineData("get_run", "offset")]
    [InlineData("get_run", "length")]
    public void OutOfRangeIntegerArgumentsReturnInvalidParamsWithoutClrDetails(string tool, string argument) {
        host.AddRun("abc123def456", response: "{\"status\":\"ok\"}", result: "0123456789");
        var arguments = new JObject { [argument] = 2147483648L };
        if (tool == "get_run")
            arguments["run_id"] = "abc123def456";

        var responses = Serve(ToolCall(1, tool, arguments), Request(2, "ping"));

        Assert.Equal(2, responses.Count);
        var error = Assert.Single(responses.Where(response => response.Value<int>("id") == 1));
        Assert.True(IsError(error));
        Assert.Equal("invalid_params", Payload(error).Value<string>("error"));
        AssertNoClrDetails(Payload(error).Value<string>("message"));
        Assert.Empty(host.Requests);
        var ping = Assert.Single(responses.Where(response => response.Value<int>("id") == 2));
        Assert.Empty((JObject)ping["result"]);
    }

    private static void AssertNoClrDetails(string message) {
        foreach (var clrText in new[] { "Cannot cast", "JObject", "JArray", "Int32", "Value was either", "System." })
            Assert.DoesNotContain(clrText, message);
    }

    [Theory]
    [InlineData("run_query", "{\"script\":\"result = 1\",\"timeout_s\":\"abc\"}", "timeout_s")]
    [InlineData("run_modify", "{\"script\":\"result = 1\",\"title\":\"t\",\"dry_run\":\"yes\"}", "dry_run")]
    [InlineData("run_query", "{\"script\":\"result = 1\",\"inputs\":[1]}", "inputs")]
    [InlineData("capture_view", "{\"width\":\"big\"}", "width")]
    [InlineData("capture_view", "{\"width\":-1}", "width")]
    [InlineData("capture_view", "{\"width\":0}", "width")]
    [InlineData("capture_view", "{\"width\":1e9}", "width")]
    [InlineData("capture_view", "{\"width\":100000}", "width")]
    [InlineData("capture_view", "{\"width\":1280.5}", "width")]
    [InlineData("capture_view", "{\"eye\":[0,0],\"target\":[1,1,1],\"view\":\"3d\"}", "eye")]
    [InlineData("capture_view", "{\"view\":\"3d\",\"section\":{\"origin\":[0,0,\"x\"],\"normal\":[1,0,0]}}", "section.origin[2]")]
    [InlineData("inspect_elements", "{\"ids\":[1,\"two\"]}", "ids[1]")]
    [InlineData("inspect_elements", "{\"ids\":[Infinity]}", "ids[0]")]
    [InlineData("show_elements", "{\"zoom\":\"yes\"}", "zoom")]
    [InlineData("get_context", "{\"revit\":true}", "revit")]
    public void ArgumentsThatBreakTheSchemaAreRejectedBeforeReachingRevit(string tool, string arguments, string argument) {
        var response = Single(ToolCall(1, tool, JObject.Parse(arguments)));

        Assert.True(IsError(response));
        var payload = Payload(response);
        Assert.Equal("invalid_params", payload.Value<string>("error"));
        Assert.StartsWith("'" + argument + "'", payload.Value<string>("message"));
        Assert.Null(payload["outcome"]);
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void SchemaLimitsInMessagesUseTheInvariantCulture() {
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try {
            var response = Single(ToolCall(1, "run_query", new JObject { ["script"] = "result = 1", ["timeout_s"] = 0.0001 }));

            Assert.Equal("'timeout_s' must be at least 0.001.", Payload(response).Value<string>("message"));
        }
        finally {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData("capture_view", "{\"width\":null}")]
    [InlineData("run_query", "{\"script\":\"x = 1\",\"engine\":null}")]
    [InlineData("run_query", "{\"script\":\"x = 1\",\"timeout_s\":null}")]
    [InlineData("run_query", "{\"script\":null}")]
    [InlineData("list_automation", "{\"limit\":null}")]
    public void NullArgumentsThatTheSchemaDoesNotAllowReturnInvalidParams(string tool, string arguments) {
        var response = Single(ToolCall(1, tool, JObject.Parse(arguments)));

        Assert.True(IsError(response));
        Assert.Equal("invalid_params", Payload(response).Value<string>("error"));
        AssertNoClrDetails(Payload(response).Value<string>("message"));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void TheRevitSchemaListsNullBecauseNullSelectsTheDefault() {
        var tools = (JArray)Single(Request(1, "tools/list"))["result"]["tools"];
        var run = tools.Single(tool => tool.Value<string>("name") == "run_query");

        var types = run["inputSchema"]["properties"]["revit"]["type"].Values<string>();

        Assert.Contains("null", types);
    }

    [Fact]
    public void TheDocumentSchemaIsAStringWithoutNull() {
        var tools = (JArray)Single(Request(1, "tools/list"))["result"]["tools"];
        var run = tools.Single(tool => tool.Value<string>("name") == "run_query");

        Assert.Equal("string", run["inputSchema"]["properties"]["document"].Value<string>("type"));
    }

    [Theory]
    [InlineData("{\"width\":320}")]
    [InlineData("{\"width\":2400}")]
    [InlineData("{\"width\":1280.0}")]
    [InlineData("{\"revit\":null}")]
    [InlineData("{\"revit\":2090}")]
    [InlineData("{\"revit\":\"2090\"}")]
    public void ArgumentsThatMatchTheSchemaReachRevit(string arguments) {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["ok"] = true });

        var given = JObject.Parse(arguments);
        given["title"] = "Look";
        given["document"] = "doc-1";

        var response = Single(ToolCall(1, "capture_view", given));

        Assert.False(IsError(response));
        Assert.Single(host.RequestsFor("capture"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[1, 2]")]
    [InlineData("{\"status\":{}}")]
    public void AnAnswerThatCantBeProcessedAfterARunIsAnUnknownOutcomeWithTheRunsRequestId(string result) {
        host.Handler = request => FakeAgentHost.Result(request, JToken.Parse(result));

        var response = Single(ToolCall(1, "run_modify", new JObject { ["script"] = "result = 1", ["title"] = "Change", ["document"] = "doc-1" }));

        Assert.True(IsError(response));
        var payload = Payload(response);
        Assert.Equal("server_error", payload.Value<string>("error"));
        Assert.Equal("unknown", payload.Value<string>("outcome"));
        Assert.Equal(host.RequestsFor("run").Single().Value<string>("id"), payload.Value<string>("request_id"));
        AssertNoClrDetails(payload.Value<string>("message"));
    }

    [Fact]
    public void AnUnexpectedFailureBeforeAnyRequestDoesNotEchoTheExceptionMessage() {
        var runDir = host.AddRun("abc123def456", response: "{ not json C:\\Users\\secret");

        var response = Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456" }));

        Assert.True(IsError(response));
        var payload = Payload(response);
        Assert.Equal("server_error", payload.Value<string>("error"));
        Assert.Null(payload["outcome"]);
        Assert.DoesNotContain("secret", payload.Value<string>("message"));
        Assert.DoesNotContain(runDir, payload.Value<string>("message"));
    }

    [Fact]
    public void AToolAnswerThatCantBeWrittenAfterTheClientLeftDoesNotCrashTheServer() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["ok"] = true });
        var input = new StringReader(ToolCall(1, "get_context").ToString(Formatting.None));
        var output = new ClosedWriter();

        PyRevitMcpServer.Serve(null, input, output);

        Assert.Single(host.RequestsFor("get_context"));
    }

    private sealed class ClosedWriter : StringWriter {
        public override void WriteLine(string value) {
            throw new IOException("The pipe is being closed.");
        }
    }

    [Fact]
    public void DispatchFailuresAnswerInternalErrorAndDoNotPreventTheNextPing() {
        var input = new StringReader(Request(1, "ping").ToString(Formatting.None) + "\n" + Request(2, "ping").ToString(Formatting.None));
        var output = new FailingOnceWriter();

        PyRevitMcpServer.Serve(null, input, output);

        var responses = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToList();
        Assert.Equal(2, responses.Count);
        Assert.Equal(1, responses[0].Value<int>("id"));
        Assert.Equal(-32603, responses[0]["error"].Value<int>("code"));
        Assert.Equal("Internal error", responses[0]["error"].Value<string>("message"));
        Assert.Equal(2, responses[1].Value<int>("id"));
        Assert.Empty((JObject)responses[1]["result"]);
    }

    private sealed class FailingOnceWriter : StringWriter {
        private bool failed;

        public override void WriteLine(string value) {
            if (!failed) {
                failed = true;
                throw new IOException("Sensitive internal failure details");
            }
            base.WriteLine(value);
        }
    }

    [Fact]
    public void AClientInfoOfTheWrongShapeIsIgnored() {
        var responses = Serve(
            Request(1, "initialize", new JObject { ["protocolVersion"] = "2025-06-18", ["clientInfo"] = JValue.CreateNull() }),
            Request(2, "initialize", new JObject { ["protocolVersion"] = "2025-06-18", ["clientInfo"] = "Claude Code" }),
            Request(3, "initialize", new JObject { ["protocolVersion"] = "2025-06-18", ["clientInfo"] = new JArray("Claude Code") }),
            Request(4, "ping"));

        Assert.Equal(new[] { 1, 2, 3, 4 }, responses.Select(response => response.Value<int>("id")));
        Assert.All(responses.Take(3), response => Assert.Equal("2025-06-18", response["result"].Value<string>("protocolVersion")));
        Assert.NotNull(responses[3]["result"]);
    }

    [Fact]
    public void AMetaThatIsNotAnObjectStillGetsTheToolResult() {
        var call = ToolCall(1, "list_skills");
        call["params"]["_meta"] = JValue.CreateNull();

        var response = Single(call);

        Assert.False(IsError(response));
    }

    [Fact]
    public void TheToolListHasTheExpectedToolsWithConsistentSchemasAndHints() {
        var tools = ((JArray)Single(Request(1, "tools/list"))["result"]["tools"]).Cast<JObject>().ToList();

        Assert.Equal(
            new[] {
                "list_skills", "get_skill", "list_revit_instances", "request_session", "get_context", "inspect_elements", "lookup_pyrevit_api",
                "lookup_revit_api_versions", "list_automation", "run_automation", "lookup_revit_api", "create_project", "create_family", "open_document", "show_elements", "navigate_revit_link",
                "capture_view", "run_query", "run_modify", "get_run", "get_recording",
            },
            tools.Select(tool => tool.Value<string>("name")));
        foreach (var tool in tools) {
            var name = tool.Value<string>("name");
            Assert.False(string.IsNullOrWhiteSpace(tool.Value<string>("description")), name);
            Assert.Equal("object", tool["inputSchema"].Value<string>("type"));
            var properties = (JObject)tool["inputSchema"]["properties"];
            foreach (var required in tool["inputSchema"]["required"])
                Assert.True(properties[required.Value<string>()] != null, name + " requires an undeclared property");
            var readOnly = ReadOnlyTools.Contains(name);
            Assert.Equal(readOnly, tool["annotations"].Value<bool>("readOnlyHint"));
            var destructive = !readOnly && !PresentationTools.Contains(name);
            Assert.Equal(destructive, tool["annotations"].Value<bool>("destructiveHint"));
            Assert.Equal(OpenWorldTools.Contains(name), tool["annotations"].Value<bool>("openWorldHint"));
        }
    }

    [Fact]
    public void RequiredArgumentsAreDeclared() {
        var tools = ((JArray)Single(Request(1, "tools/list"))["result"]["tools"]).Cast<JObject>().ToDictionary(tool => tool.Value<string>("name"));

        Assert.Equal(new[] { "script", "title" }, tools["run_query"]["inputSchema"]["required"].Select(token => token.Value<string>()));
        Assert.Equal(new[] { "document" }, tools["run_modify"]["inputSchema"]["required"].Select(token => token.Value<string>()));
        Assert.Equal("string", tools["run_modify"]["inputSchema"]["properties"]["operation"].Value<string>("type"));
        Assert.Equal(new[] { "run_id" }, tools["get_run"]["inputSchema"]["required"].Select(token => token.Value<string>()));
        Assert.Equal(new[] { "ids", "title", "document" }, tools["inspect_elements"]["inputSchema"]["required"].Select(token => token.Value<string>()));
        Assert.Equal(new[] { "title", "document" }, tools["show_elements"]["inputSchema"]["required"].Select(token => token.Value<string>()));
        Assert.Equal(new[] { "title", "document" }, tools["capture_view"]["inputSchema"]["required"].Select(token => token.Value<string>()));
        Assert.Equal(new[] { "id", "inputs" }, tools["run_automation"]["inputSchema"]["required"].Select(token => token.Value<string>()));
        Assert.Equal(new[] { "query" }, tools["lookup_pyrevit_api"]["inputSchema"]["required"].Select(token => token.Value<string>()));
        Assert.Equal(new[] { "link", "title" }, tools["navigate_revit_link"]["inputSchema"]["required"].Select(token => token.Value<string>()));
        foreach (var tool in new[] { "run_query", "run_modify", "inspect_elements", "show_elements", "navigate_revit_link", "capture_view" }) {
            Assert.Equal(120, tools[tool]["inputSchema"]["properties"]["title"].Value<int>("maxLength"));
            Assert.Equal(300, tools[tool]["inputSchema"]["properties"]["reason"].Value<int>("maxLength"));
        }
        Assert.Contains("revit-scripting", tools["get_skill"]["inputSchema"]["properties"]["name"]["enum"].Select(token => token.Value<string>()));
    }

    [Fact]
    public void LookupRevitApiAcceptsQueryAsAnAliasForName() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["ok"] = true });

        Serve(
            ToolCall(1, "lookup_revit_api", new JObject { ["name"] = "Wall" }),
            ToolCall(2, "lookup_revit_api", new JObject { ["query"] = "Floor" }),
            ToolCall(3, "lookup_revit_api", new JObject { ["name"] = "", ["query"] = "Roof" }));

        Assert.Equal(new[] { "Floor", "Roof", "Wall" }, host.RequestsFor("lookup_api").Select(request => request["params"].Value<string>("name")).OrderBy(name => name));
    }

    [Fact]
    public void LookupRevitApiDeclaresTheQueryAlias() {
        var tools = ((JArray)Single(Request(1, "tools/list"))["result"]["tools"]).Cast<JObject>().ToDictionary(tool => tool.Value<string>("name"));
        var schema = tools["lookup_revit_api"]["inputSchema"];

        Assert.Equal("string", schema["properties"]["query"].Value<string>("type"));
        Assert.Equal("string", schema["properties"]["name"].Value<string>("type"));
        Assert.Empty((JArray)schema["required"]);
    }

    [Fact]
    public void LookupRevitApiWithoutANameIsAnInvalidParamsError() {
        var response = Single(ToolCall(1, "lookup_revit_api", new JObject()));

        Assert.True(IsError(response));
        Assert.Equal("invalid_params", Payload(response).Value<string>("error"));
        Assert.Empty(host.RequestsFor("lookup_api"));
    }

    [Fact]
    public void AnUnknownToolIsAnErrorResultNotAProtocolError() {
        var response = Single(ToolCall(1, "no_such_tool"));

        Assert.True(IsError(response));
        Assert.Equal("unknown_tool", Payload(response).Value<string>("error"));
    }

    [Fact]
    public void AQueryForwardsTheScriptAndReturnsAShapedResult() {
        host.Handler = request => request.Value<string>("method") == "run"
            ? RunResponse(request, extra: new JObject { ["result"] = new JObject { ["count"] = 3 } })
            : FakeAgentHost.Result(request, new JObject());

        var response = Single(ToolCall(1, "run_query", new JObject { ["document"] = "doc-1", ["script"] = "result = 3", ["title"] = "Count the walls" }));

        var sent = Assert.Single(host.RequestsFor("run"))["params"];
        Assert.Equal("query", sent.Value<string>("mode"));
        Assert.Equal("result = 3", sent.Value<string>("script"));
        Assert.Equal("Count the walls", sent.Value<string>("title"));
        Assert.Null(sent["reason"]);
        Assert.Empty(((JObject)sent["inputs"]).Properties());
        Assert.Null(sent["engine"]);
        var payload = Payload(response);
        Assert.Equal(new[] { "status", "run_id" }, payload.Properties().Take(2).Select(property => property.Name));
        Assert.Equal(3, payload["result"].Value<int>("count"));
        Assert.Null(payload["decision"]);
        Assert.False(IsError(response));
    }

    [Fact]
    public void OptionalRunArgumentsAreForwardedWhenGiven() {
        host.Handler = request => RunResponse(request);

        Serve(ToolCall(1, "run_query", new JObject {
            ["document"] = "doc-1",
            ["script"] = "x = 1",
            ["title"] = "Mine",
            ["engine"] = "cpython",
            ["workspace"] = "C:\\work",
            ["timeout_s"] = 12,
            ["inputs"] = new JObject { ["a"] = 1 },
        }));

        var sent = Assert.Single(host.RequestsFor("run"))["params"];
        Assert.Equal("Mine", sent.Value<string>("title"));
        Assert.Equal("cpython", sent.Value<string>("engine"));
        Assert.Equal("C:\\work", sent.Value<string>("workspace"));
        Assert.Equal(12, sent.Value<int>("timeout_s"));
        Assert.Equal(1, sent["inputs"].Value<int>("a"));
    }

    [Fact]
    public void ModifyRunsChooseTheModeFromDryRunAndKeepTheDecision() {
        host.Handler = request => RunResponse(request);

        var dry = Single(ToolCall(1, "run_modify", new JObject { ["document"] = "doc-1", ["script"] = "x = 1", ["title"] = "T", ["dry_run"] = true }));
        var real = Single(ToolCall(2, "run_modify", new JObject { ["document"] = "doc-1", ["script"] = "x = 1", ["title"] = "T" }));

        var modes = host.RequestsFor("run").Select(request => request["params"].Value<string>("mode")).ToList();
        Assert.Equal(new[] { "dry_run", "modify" }, modes);
        Assert.Equal("rolled_back", Payload(dry).Value<string>("decision"));
        Assert.Equal("rolled_back", Payload(real).Value<string>("decision"));
    }

    [Fact]
    public void ModelToolsRefuseAMissingBlankOrOverlongTitleWithoutReachingRevit() {
        var calls = new[] {
            ToolCall(1, "run_modify", new JObject { ["document"] = "doc-1", ["script"] = "x = 1" }),
            ToolCall(2, "run_query", new JObject { ["document"] = "doc-1", ["script"] = "x = 1", ["title"] = "   " }),
            ToolCall(3, "inspect_elements", new JObject { ["document"] = "doc-1", ["ids"] = new JArray(1) }),
            ToolCall(4, "show_elements", new JObject { ["document"] = "doc-1", ["ids"] = new JArray(1), ["title"] = new string('x', 121) }),
            ToolCall(5, "capture_view", new JObject { ["document"] = "doc-1", ["title"] = "Look", ["reason"] = new string('x', 301) }),
        };

        foreach (var call in calls) {
            var response = Single(call);
            Assert.True(IsError(response));
            Assert.Equal("invalid_params", Payload(response).Value<string>("error"));
        }
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void TheTitleAndReasonAreTrimmedAndForwarded() {
        host.Handler = request => RunResponse(request);

        Serve(ToolCall(1, "run_modify", new JObject {
            ["document"] = "doc-1",
            ["script"] = "x = 1",
            ["title"] = "  Renumber doors  ",
            ["reason"] = "  The marks skip numbers. ",
        }));

        var sent = Assert.Single(host.RequestsFor("run"))["params"];
        Assert.Equal("Renumber doors", sent.Value<string>("title"));
        Assert.Equal("The marks skip numbers.", sent.Value<string>("reason"));
    }

    [Fact]
    public void ARunWithoutAScriptIsRejectedWithoutReachingRevit() {
        var response = Single(ToolCall(1, "run_query", new JObject { ["document"] = "doc-1", ["script"] = "  " }));

        Assert.True(IsError(response));
        Assert.Equal("invalid_params", Payload(response).Value<string>("error"));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void HostErrorDetailsReachTheToolResult() {
        var views = new JArray(
            new JObject { ["id"] = 101, ["name"] = "QA Dup", ["type"] = "DraftingView" },
            new JObject { ["id"] = 102, ["name"] = "QA Dup", ["type"] = "CeilingPlan" });
        host.Handler = request => FakeAgentHost.Failure(request, "view_ambiguous", "2 views are named 'QA Dup'.", new JObject { ["views"] = views });

        var response = Single(ToolCall(1, "capture_view", new JObject { ["view"] = "QA Dup", ["title"] = "Look", ["document"] = "doc-1" }));

        Assert.True(IsError(response));
        var payload = Payload(response);
        Assert.Equal("view_ambiguous", payload.Value<string>("error"));
        Assert.True(JToken.DeepEquals(views, payload["views"]));
    }

    [Fact]
    public void AFailedRunIsFlaggedAsAnErrorResult() {
        host.Handler = request => RunResponse(request, "error", new JObject {
            ["error"] = new JObject { ["type"] = "ValueError", ["message"] = "bad" },
        });

        var response = Single(ToolCall(1, "run_query", new JObject { ["document"] = "doc-1", ["script"] = "raise ValueError()", ["title"] = "Fail on purpose" }));

        Assert.True(IsError(response));
        Assert.Equal("ValueError", Payload(response)["error"].Value<string>("type"));
    }

    [Fact]
    public void AMissingRevitNameIsLookedUpAndTheAnswerBecomesTheHint() {
        host.Handler = request => request.Value<string>("method") == "run"
            ? RunResponse(request, "error", new JObject {
                ["error"] = new JObject { ["type"] = "AttributeError", ["message"] = "'Autodesk.Revit.DB' object has no attribute 'Wal'" },
            })
            : FakeAgentHost.Result(request, new JObject {
                ["found"] = false,
                ["suggestions"] = new JArray("Autodesk.Revit.DB.Wall"),
            });

        var response = Single(ToolCall(1, "run_query", new JObject { ["document"] = "doc-1", ["script"] = "x = DB.Wal", ["title"] = "Read walls" }));

        Assert.Equal("Wal", Assert.Single(host.RequestsFor("lookup_api"))["params"].Value<string>("name"));
        Assert.Contains("DB.Wall", Payload(response)["error"].Value<string>("hint"));
    }

    [Fact]
    public void AFailedLookupLeavesTheRunResultIntact() {
        host.Handler = request => request.Value<string>("method") == "run"
            ? RunResponse(request, "error", new JObject {
                ["error"] = new JObject { ["type"] = "AttributeError", ["message"] = "'Autodesk.Revit.DB' object has no attribute 'Wal'" },
            })
            : FakeAgentHost.Failure(request, "revit_busy", "busy");

        var response = Single(ToolCall(1, "run_query", new JObject { ["document"] = "doc-1", ["script"] = "x = DB.Wal", ["title"] = "Read walls" }));

        Assert.Equal("abc123def456", Payload(response).Value<string>("run_id"));
        Assert.Equal("AttributeError", Payload(response)["error"].Value<string>("type"));
    }

    [Fact]
    public void CreateFamilyForwardsThePathAndTemplateWithTheTitle() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["ok"] = true });

        Serve(
            ToolCall(1, "create_family", new JObject { ["path"] = "C:\\f\\door.rfa", ["template"] = "C:\\t\\door.rft", ["title"] = "Start a door" }),
            ToolCall(2, "create_family", new JObject { ["path"] = "C:\\f\\window.rfa" }));

        var sent = host.RequestsFor("create_family");
        Assert.Equal("C:\\f\\door.rfa", sent[0]["params"].Value<string>("path"));
        Assert.Equal("C:\\t\\door.rft", sent[0]["params"].Value<string>("template"));
        Assert.Equal("Start a door", sent[0]["params"].Value<string>("title"));
        Assert.Single(sent);
    }

    [Fact]
    public void OpenDocumentForwardsThePathWithTheTitle() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["ok"] = true });

        Serve(ToolCall(1, "open_document", new JObject { ["path"] = "C:\\m\\house.rvt", ["title"] = "Open the house" }));

        var sent = Assert.Single(host.RequestsFor("open_document"))["params"];
        Assert.Equal("C:\\m\\house.rvt", sent.Value<string>("path"));
        Assert.Equal("Open the house", sent.Value<string>("title"));
    }

    [Fact]
    public void ReadToolsMapToTheHostMethodsWithTheirDefaults() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["ok"] = true });

        Serve(
            ToolCall(1, "get_context"),
            ToolCall(2, "inspect_elements", new JObject { ["document"] = "doc-1", ["ids"] = new JArray(1, 2), ["title"] = "Inspect two walls" }),
            ToolCall(3, "lookup_revit_api", new JObject { ["name"] = "Wall" }),
            ToolCall(4, "show_elements", new JObject { ["document"] = "doc-1", ["ids"] = new JArray(1), ["title"] = "Show a wall" }),
            ToolCall(5, "capture_view", new JObject { ["document"] = "doc-1", ["view"] = "3d", ["mode"] = "viewport", ["width"] = 400, ["direction"] = "top", ["elements"] = new JArray(9), ["title"] = "Look from above" }));

        var methods = host.Requests.Select(request => request.Value<string>("method")).OrderBy(name => name).ToList();
        Assert.Equal(new[] { "capture", "get_context", "inspect_elements", "lookup_api", "show" }, methods);
        Assert.True(host.RequestsFor("inspect_elements").Single()["params"].Value<bool>("parameters"));
        Assert.Equal("Wall", host.RequestsFor("lookup_api").Single()["params"].Value<string>("name"));
        var show = host.RequestsFor("show").Single()["params"];
        Assert.Equal("select", show.Value<string>("action"));
        Assert.False(show.Value<bool>("zoom"));
        var capture = host.RequestsFor("capture").Single()["params"];
        Assert.Equal("3d", capture.Value<string>("view"));
        Assert.Equal("viewport", capture.Value<string>("mode"));
        Assert.Equal(400, capture.Value<int>("width"));
        Assert.Equal("top", capture.Value<string>("direction"));
        Assert.Equal(9, capture["elements"][0].Value<int>());
        Assert.Equal("Look from above", capture.Value<string>("title"));
        Assert.Equal("Show a wall", show.Value<string>("title"));
        Assert.Equal("Inspect two walls", host.RequestsFor("inspect_elements").Single()["params"].Value<string>("title"));
    }

    [Fact]
    public void CaptureViewForwardsTheDisplayCameraAndSectionArguments() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["ok"] = true });

        Serve(ToolCall(1, "capture_view", new JObject {
            ["document"] = "doc-1",
            ["view"] = "3d",
            ["detail_level"] = "fine",
            ["display_style"] = "hidden_line",
            ["eye"] = new JArray(1, 2, 3),
            ["target"] = new JArray(4, 5, 6),
            ["section"] = new JObject { ["origin"] = new JArray(0, 0, 4), ["normal"] = new JArray(0, 0, -1), ["depth"] = 3 },
            ["title"] = "Look at a plan cut",
        }));

        var capture = host.RequestsFor("capture").Single()["params"];
        Assert.Equal("fine", capture.Value<string>("detail_level"));
        Assert.Equal("hidden_line", capture.Value<string>("display_style"));
        Assert.Equal(new[] { 1, 2, 3 }, capture["eye"].Select(value => value.Value<int>()));
        Assert.Equal(new[] { 4, 5, 6 }, capture["target"].Select(value => value.Value<int>()));
        Assert.Equal(-1, capture["section"]["normal"][2].Value<int>());
        Assert.Equal(3, capture["section"].Value<int>("depth"));
    }

    [Fact]
    public void CaptureViewAdvertisesTheNewOptionalArguments() {
        var tools = (JArray)Single(Request(1, "tools/list"))["result"]["tools"];
        var schema = tools.Single(tool => tool.Value<string>("name") == "capture_view")["inputSchema"];

        var properties = (JObject)schema["properties"];
        foreach (var name in new[] { "detail_level", "display_style", "eye", "target", "section" })
            Assert.True(properties.ContainsKey(name), name);
        Assert.Equal(new[] { "title", "document" }, ((JArray)schema["required"]).Values<string>());
    }

    [Fact]
    public void ACaptureIsReturnedAsAnImageBlockWithoutRepeatingTheData() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject {
            ["image_base64"] = "QUJD",
            ["mode"] = "export",
            ["path"] = "C:\\captures\\view.png",
        });

        var response = Single(ToolCall(1, "capture_view", new JObject { ["document"] = "doc-1", ["title"] = "Look at the view" }));

        var content = (JArray)response["result"]["content"];
        Assert.Equal("image", content[0].Value<string>("type"));
        Assert.Equal("QUJD", content[0].Value<string>("data"));
        Assert.Equal("image/png", content[0].Value<string>("mimeType"));
        Assert.DoesNotContain("QUJD", content[1].Value<string>("text"));
        Assert.Contains("view.png", content[1].Value<string>("text"));
        Assert.False(IsError(response));
    }

    [Fact]
    public void TheRevitArgumentSelectsTheHost() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["picked"] = true });

        var picked = Single(ToolCall(1, "get_context", new JObject { ["revit"] = "2090" }));
        var missing = Single(ToolCall(2, "get_context", new JObject { ["revit"] = "2077" }));

        Assert.True(Payload(picked).Value<bool>("picked"));
        Assert.True(IsError(missing));
        Assert.Equal("no_revit", Payload(missing).Value<string>("error"));
    }

    [Fact]
    public void WithoutAHostTheToolsSayNoRevit() {
        Directory.Delete(Path.Combine(host.AgentDir, "instances"), recursive: true);

        var response = Single(ToolCall(1, "get_context"));

        Assert.True(IsError(response));
        Assert.Equal("no_revit", Payload(response).Value<string>("error"));
    }

    [Fact]
    public void HostErrorsKeepTheirTypeAndAnUnreadableAnswerIsAnUnknownOutcomeWithTheRequestId() {
        host.Handler = request => FakeAgentHost.Failure(request, "no_active_document", "Open a project first");
        var hostError = Single(ToolCall(1, "get_context"));
        host.RawResponse = "{\"jsonrpc\":\"2.0\",\"id\":\"req-";
        var unreadable = Single(ToolCall(2, "get_context"));

        Assert.Equal("no_active_document", Payload(hostError).Value<string>("error"));
        Assert.Equal("Open a project first", Payload(hostError).Value<string>("message"));
        var payload = Payload(unreadable);
        Assert.Equal("pipe_error", payload.Value<string>("error"));
        Assert.Equal("unknown", payload.Value<string>("outcome"));
        Assert.Equal(host.RequestsFor("get_context").Last().Value<string>("id"), payload.Value<string>("request_id"));
    }

    [Fact]
    public void ARefusedRequestTellsTheAgentItDidNotRunAndHowToFindItsRecord() {
        host.Handler = request => FakeAgentHost.Failure(
            request, "revit_busy", "Revit did not become idle.",
            new JObject { ["outcome"] = "not_run", ["run_id"] = "abc123def456" });

        var response = Single(ToolCall(1, "run_query", new JObject { ["document"] = "doc-1", ["script"] = "x = 1", ["title"] = "Read a value" }));

        Assert.True(IsError(response));
        var payload = Payload(response);
        Assert.Equal("revit_busy", payload.Value<string>("error"));
        Assert.Equal("Revit did not become idle.", payload.Value<string>("message"));
        Assert.Equal("not_run", payload.Value<string>("outcome"));
        Assert.Equal("abc123def456", payload.Value<string>("run_id"));
        Assert.Equal(host.Requests.Single().Value<string>("id"), payload.Value<string>("request_id"));
    }

    [Fact]
    public void ALostAnswerIsReportedAsAnUnknownOutcomeWithTheRequestId() {
        host.Handler = request => null;

        var response = Single(ToolCall(1, "run_query", new JObject { ["document"] = "doc-1", ["script"] = "x = 1", ["title"] = "Read a value" }));

        var payload = Payload(response);
        Assert.Equal("pipe_error", payload.Value<string>("error"));
        Assert.Equal("unknown", payload.Value<string>("outcome"));
        Assert.Equal(host.Requests.Single().Value<string>("id"), payload.Value<string>("request_id"));
    }

    [Fact]
    public void ARecordedRunCanBeReadByTheRequestIdOfItsRequest() {
        host.AddRun("abc123def456", response: "{\"status\":\"not_run\",\"decision\":\"not_run\"}", script: "x = 1", requestId: "req-0123456789ab");

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "req-0123456789ab" })));

        Assert.Equal("not_run", run.Value<string>("status"));
        Assert.Equal("x = 1", run.Value<string>("script"));
    }

    [Fact]
    public void ListedInstancesReportWhetherTheyRespond() {
        var responding = Payload(Single(ToolCall(1, "list_revit_instances")));
        host.Handler = request => null;
        var silent = Payload(Single(ToolCall(2, "list_revit_instances")));

        Assert.True(responding["instances"][0].Value<bool>("responding"));
        Assert.Equal("2090", responding["instances"][0].Value<string>("revit_version"));
        Assert.False(silent["instances"][0].Value<bool>("responding"));
    }

    [Fact]
    public void ASlowCallWithAProgressTokenAnswersWithJustTheResultWhenFast() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject());

        var responses = Serve(ToolCall(1, "get_context", meta: new JObject { ["progressToken"] = "t1" }));

        var only = Assert.Single(responses);
        Assert.Equal(1, only.Value<int>("id"));
    }

    [Fact]
    public void SkillsAreServedAndBadSkillRequestsAreRejected() {
        var read = Single(ToolCall(1, "get_skill", new JObject { ["name"] = "revit-scripting" }));
        var traversal = Single(ToolCall(2, "get_skill", new JObject { ["name"] = "revit-scripting", ["file"] = "..\\INSTRUCTIONS.md" }));
        var notMarkdown = Single(ToolCall(3, "get_skill", new JObject { ["name"] = "revit-scripting", ["file"] = "SKILL.txt" }));
        var unknown = Single(ToolCall(4, "get_skill", new JObject { ["name"] = "no-such-skill" }));

        Assert.False(IsError(read));
        Assert.Contains("name: revit-scripting", Text(read));
        Assert.Equal("invalid_params", Payload(traversal).Value<string>("error"));
        Assert.Equal("invalid_params", Payload(notMarkdown).Value<string>("error"));
        Assert.Equal("skill_not_found", Payload(unknown).Value<string>("error"));
    }

    [Fact]
    public void ARecordingIsListedAndReadWithoutRevit() {
        var directory = Path.Combine(host.AgentDir, "recordings", "20260101-000000-abc12345");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "events.jsonl"), "{\"seq\":1,\"kind\":\"mark\"}\n{\"seq\":2,\"kind\":\"output\"}\n");

        var listed = Payload(Single(ToolCall(1, "get_recording", new JObject())));
        var read = Payload(Single(ToolCall(2, "get_recording", new JObject { ["recording_id"] = "abc12345", ["limit"] = 1 })));
        var missing = Payload(Single(ToolCall(3, "get_recording", new JObject { ["recording_id"] = "nope" })));

        Assert.Equal("abc12345", listed["recordings"][0].Value<string>("id"));
        Assert.Equal("mark", read["events"][0].Value<string>("kind"));
        Assert.True(read.Value<bool>("truncated"));
        Assert.Equal("recording_not_found", missing.Value<string>("error"));
    }

    [Fact]
    public void GetRecordingRejectsUnknownArguments() {
        var payload = Payload(Single(ToolCall(1, "get_recording", new JObject { ["id"] = "abc12345" })));

        Assert.Equal("invalid_params", payload.Value<string>("error"));
    }

    [Theory]
    [InlineData("offset", "abc")]
    [InlineData("limit", "abc")]
    [InlineData("limit", 99999999999L)]
    public void GetRecordingRejectsANonIntegerOffsetOrLimit(string name, object value) {
        var arguments = new JObject { ["recording_id"] = "abc12345", [name] = JToken.FromObject(value) };
        var payload = Payload(Single(ToolCall(1, "get_recording", arguments)));

        Assert.Equal("invalid_params", payload.Value<string>("error"));
    }

    [Fact]
    public void ARecordedRunIsReturnedWithItsScriptAndAPageOfItsResult() {
        host.AddRun("abc123def456", response: "{\"status\":\"ok\",\"run_id\":\"abc123def456\"}", script: "result = 1", result: "0123456789");

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456" })));
        var page = Payload(Single(ToolCall(2, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = 2, ["length"] = 4 })))["result_page"];

        Assert.Equal("ok", run.Value<string>("status"));
        Assert.Equal("result = 1", run.Value<string>("script"));
        Assert.Equal("0123456789", run["result_page"].Value<string>("text"));
        Assert.Equal(2, page.Value<int>("offset"));
        Assert.Equal(4, page.Value<int>("length"));
        Assert.Equal(10, page.Value<int>("total_length"));
        Assert.Equal("2345", page.Value<string>("text"));
    }

    [Fact]
    public void ResultPagesAreCappedAndOffsetsAreClamped() {
        host.AddRun("abc123def456", response: "{}", result: new string('x', 300000));

        var capped = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456", ["length"] = 999999 })));
        var negative = Payload(Single(ToolCall(2, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = -5, ["length"] = 3 })));
        var beyond = Payload(Single(ToolCall(3, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = 999999 })));

        Assert.Equal(200 * 1024, capped["result_page"].Value<int>("length"));
        Assert.Equal(0, negative["result_page"].Value<int>("offset"));
        Assert.Equal(0, beyond["result_page"].Value<int>("length"));
    }

    /// <summary>A page is cut by characters even across read buffers and multi-byte text (issue #3922).</summary>
    [Fact]
    public void ResultPagesSpanningReadBuffersKeepCharacterOffsets() {
        var result = new string('é', 65530) + "0123456789" + new string('x', 70000);
        host.AddRun("abc123def456", response: "{}", result: result);

        var page = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = 65528, ["length"] = 14 })))["result_page"];

        Assert.Equal(result.Substring(65528, 14), page.Value<string>("text"));
        Assert.Equal(result.Length, page.Value<int>("total_length"));
    }

    [Theory]
    [InlineData("000000000000")]
    [InlineData("*")]
    [InlineData("")]
    public void UnknownRunIdsAreReported(string runId) {
        host.AddRun("abc123def456", response: "{}");

        var response = Single(ToolCall(1, "get_run", new JObject { ["run_id"] = runId }));

        Assert.True(IsError(response));
        Assert.Equal("run_not_found", Payload(response).Value<string>("error"));
    }

    [Fact]
    public void ARunWithoutARecordedResultHasNoResultPage() {
        host.AddRun("abc123def456", response: "{\"status\":\"ok\"}");

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456" })));

        Assert.Null(run["result_page"]);
        Assert.Equal(JTokenType.Null, run["script"].Type);
    }
}
