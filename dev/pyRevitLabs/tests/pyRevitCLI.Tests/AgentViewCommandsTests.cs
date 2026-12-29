using pyRevitCLI;
using pyRevitLabs.Common;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public sealed class AgentViewCommandsTests : IDisposable {
    private static readonly byte[] PngBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };

    private readonly FakeAgentHost host = new FakeAgentHost();
    private readonly string outputFolder = Directory.CreateTempSubdirectory("pyrevit-agent-out-").FullName;

    public void Dispose() {
        host.Dispose();
        Directory.Delete(outputFolder, recursive: true);
    }

    private static string Printed(Action command) {
        var original = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        try {
            command();
        }
        finally {
            Console.SetOut(original);
        }
        return captured.ToString();
    }

    private void AnswerCaptureWithImage() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject {
            ["mode"] = "export",
            ["path"] = @"C:\agent\captures\host-copy.png",
            ["width"] = 1280,
            ["height"] = 720,
            ["image_base64"] = Convert.ToBase64String(PngBytes),
        });
    }

    [Fact]
    public void CaptureWithoutArgumentsAsksForTheActiveViewAndPrintsTheHostCopyWithoutImageData() {
        AnswerCaptureWithImage();

        var printed = Printed(() => PyRevitCLIAgentCmds.CaptureView(null, null, null, null, null));

        var request = Assert.Single(host.RequestsFor("capture"));
        Assert.Empty(request["params"].Children());
        var output = JObject.Parse(printed);
        Assert.Equal(@"C:\agent\captures\host-copy.png", output.Value<string>("path"));
        Assert.Null(output["image_base64"]);
    }

    [Fact]
    public void CapturePassesViewModeAndWidthToTheHost() {
        AnswerCaptureWithImage();

        Printed(() => PyRevitCLIAgentCmds.CaptureView("Level 1", "viewport", "800", null, null));

        var parameters = (JObject)Assert.Single(host.RequestsFor("capture"))["params"];
        Assert.Equal("Level 1", parameters.Value<string>("view"));
        Assert.Equal("viewport", parameters.Value<string>("mode"));
        Assert.Equal(800, parameters.Value<int>("width"));
    }

    [Fact]
    public void CapturePassesTheViewTypeToTheHostOnlyWhenGiven() {
        AnswerCaptureWithImage();

        Printed(() => PyRevitCLIAgentCmds.CaptureView("Level 1", null, null, null, null, viewType: "FloorPlan"));
        Printed(() => PyRevitCLIAgentCmds.CaptureView("Level 1", null, null, null, null));

        var requests = host.RequestsFor("capture");
        Assert.Equal("FloorPlan", requests[0]["params"].Value<string>("view_type"));
        Assert.Null(requests[1]["params"]["view_type"]);
    }

    [Fact]
    public void CaptureWritesTheImageToOutAndReportsThatFileAsThePath() {
        AnswerCaptureWithImage();
        var target = Path.Combine(outputFolder, "nested", "view.png");

        var printed = Printed(() => PyRevitCLIAgentCmds.CaptureView("3d", null, null, target, null));

        Assert.Equal(PngBytes, File.ReadAllBytes(target));
        Assert.Equal(target, JObject.Parse(printed).Value<string>("path"));
    }

    [Theory]
    [InlineData("wide")]
    [InlineData("12.5")]
    [InlineData("")]
    public void CaptureRefusesAWidthThatIsNotAWholeNumberBeforeConnecting(string width) {
        var refused = Assert.Throws<PyRevitException>(
            () => PyRevitCLIAgentCmds.CaptureView(null, null, width, null, "no-such-revit"));

        Assert.Contains("--width", refused.Message);
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void CaptureRefusesAnAnswerWithoutAnImage() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["mode"] = "export" });

        var refused = Assert.Throws<PyRevitException>(
            () => PyRevitCLIAgentCmds.CaptureView(null, null, null, Path.Combine(outputFolder, "none.png"), null));

        Assert.Contains("without an image", refused.Message);
        Assert.False(File.Exists(Path.Combine(outputFolder, "none.png")));
    }

    [Fact]
    public void CaptureListsTheCandidatesOfAnAmbiguousViewName() {
        host.Handler = request => FakeAgentHost.Failure(request, "view_ambiguous", "2 views are named 'Level 1'.", new JObject {
            ["views"] = new JArray(
                new JObject { ["id"] = 311, ["name"] = "Level 1", ["type"] = "FloorPlan", ["number"] = null },
                new JObject { ["id"] = 922, ["name"] = "Level 1", ["type"] = "DrawingSheet", ["number"] = "A101" }),
        });

        var refused = Assert.Throws<PyRevitException>(
            () => PyRevitCLIAgentCmds.CaptureView("Level 1", null, null, null, null));

        Assert.Contains("2 views are named 'Level 1'", refused.Message);
        Assert.Contains("311  FloorPlan  Level 1", refused.Message);
        Assert.Contains("922  DrawingSheet  Level 1 (sheet A101)", refused.Message);
    }

    [Fact]
    public void CaptureKeepsOtherHostErrorsAsTheyAre() {
        host.Handler = request => FakeAgentHost.Failure(request, "view_not_found", "No view named 'x'.");

        var failure = Assert.Throws<AgentClientException>(
            () => PyRevitCLIAgentCmds.CaptureView("x", null, null, null, null));

        Assert.Equal("view_not_found", failure.Code);
    }

    [Fact]
    public void InspectSendsEveryIdAsANumberAndAsksForParametersByDefault() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["elements"] = new JArray() });

        Printed(() => PyRevitCLIAgentCmds.InspectElements(new[] { "311", "-1", "9007199254740993" }, true, null));

        var parameters = (JObject)Assert.Single(host.RequestsFor("inspect_elements"))["params"];
        Assert.Equal(new long[] { 311, -1, 9007199254740993 }, parameters["ids"].Select(id => id.Value<long>()));
        Assert.True(parameters.Value<bool>("parameters"));
    }

    [Fact]
    public void InspectCanLeaveTheParametersOut() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject());

        Printed(() => PyRevitCLIAgentCmds.InspectElements(new[] { "311" }, false, null));

        var parameters = (JObject)Assert.Single(host.RequestsFor("inspect_elements"))["params"];
        Assert.False(parameters.Value<bool>("parameters"));
    }

    [Fact]
    public void InspectRefusesAnIdThatIsNotAWholeNumberBeforeConnecting() {
        var refused = Assert.Throws<PyRevitException>(
            () => PyRevitCLIAgentCmds.InspectElements(new[] { "311", "wall" }, true, "no-such-revit"));

        Assert.Contains("wall", refused.Message);
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void CaptureAndInspectNameTheDocumentAndTitleOnlyWhenGiven() {
        AnswerCaptureWithImage();
        Printed(() => PyRevitCLIAgentCmds.CaptureView(null, null, null, null, null, document: "doc-2", title: "Check the plan"));
        host.Handler = request => FakeAgentHost.Result(request, new JObject());
        Printed(() => PyRevitCLIAgentCmds.InspectElements(new[] { "311" }, true, null, document: "doc-2", title: "Check the wall"));
        Printed(() => PyRevitCLIAgentCmds.InspectElements(new[] { "311" }, true, null));

        var capture = (JObject)Assert.Single(host.RequestsFor("capture"))["params"];
        Assert.Equal("doc-2", capture.Value<string>("document"));
        Assert.Equal("Check the plan", capture.Value<string>("title"));
        var inspections = host.RequestsFor("inspect_elements");
        Assert.Equal("doc-2", inspections[0]["params"].Value<string>("document"));
        Assert.Equal("Check the wall", inspections[0]["params"].Value<string>("title"));
        Assert.Null(inspections[1]["params"]["document"]);
        Assert.Null(inspections[1]["params"]["title"]);
    }

    [Fact]
    public void CaptureAndInspectTakeADocumentKeyAndATitleOnTheCommandLine() {
        var capture = Parse("agent", "capture", "--document=doc-2", "--title=Check the plan");
        var inspect = Parse("agent", "inspect", "311", "--document=doc-2", "--title=Check the wall");

        Assert.True(capture["capture"].IsTrue);
        Assert.Equal("doc-2", PyRevitCLIArguments.Value(capture, "--document"));
        Assert.Equal("Check the plan", PyRevitCLIArguments.Value(capture, "--title"));
        Assert.True(inspect["inspect"].IsTrue);
        Assert.Equal("doc-2", PyRevitCLIArguments.Value(inspect, "--document"));
        Assert.Equal("Check the wall", PyRevitCLIArguments.Value(inspect, "--title"));
    }

    [Fact]
    public void LookupSendsTheNameAndPrintsTheHostAnswer() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["kind"] = "type", ["name"] = "Wall" });

        var printed = Printed(() => PyRevitCLIAgentCmds.LookupApi("Wall.Create", null));

        Assert.Equal("Wall.Create", Assert.Single(host.RequestsFor("lookup_api"))["params"].Value<string>("name"));
        Assert.Equal("Wall", JObject.Parse(printed).Value<string>("name"));
    }

    [Fact]
    public void NewProjectSendsTheFullPathAndOnlyTheOptionsGiven() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["documents"] = new JArray() });

        Printed(() => PyRevitCLIAgentCmds.CreateProject("house.rvt", null, null));
        Printed(() => PyRevitCLIAgentCmds.CreateProject("house.rvt", "base.rte", null, "Start a house"));

        var requests = host.RequestsFor("create_project");
        Assert.Equal(Path.GetFullPath("house.rvt"), requests[0]["params"].Value<string>("path"));
        Assert.Null(requests[0]["params"]["template"]);
        Assert.Null(requests[0]["params"]["title"]);
        Assert.Equal(Path.GetFullPath("base.rte"), requests[1]["params"].Value<string>("template"));
        Assert.Equal("Start a house", requests[1]["params"].Value<string>("title"));
    }

    [Fact]
    public void NewProjectTakesAPathATemplateAndATitleOnTheCommandLine() {
        var arguments = Parse("agent", "new-project", "house.rvt", "--template=base.rte", "--title=Start a house");

        Assert.True(arguments["new-project"].IsTrue);
        Assert.Equal("house.rvt", PyRevitCLIArguments.Value(arguments, "<project_path>"));
        Assert.Equal("base.rte", PyRevitCLIArguments.Value(arguments, "--template"));
        Assert.Equal("Start a house", PyRevitCLIArguments.Value(arguments, "--title"));
    }

    [Fact]
    public void NewFamilySendsTheFullPathAndOnlyTheOptionsGiven() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["documents"] = new JArray() });

        Printed(() => PyRevitCLIAgentCmds.CreateFamily("door.rfa", null, null));
        Printed(() => PyRevitCLIAgentCmds.CreateFamily("door.rfa", "base.rft", null, "Start a door"));

        var requests = host.RequestsFor("create_family");
        Assert.Equal(Path.GetFullPath("door.rfa"), requests[0]["params"].Value<string>("path"));
        Assert.Null(requests[0]["params"]["template"]);
        Assert.Null(requests[0]["params"]["title"]);
        Assert.Equal(Path.GetFullPath("base.rft"), requests[1]["params"].Value<string>("template"));
        Assert.Equal("Start a door", requests[1]["params"].Value<string>("title"));
    }

    [Fact]
    public void NewFamilyTakesAnOptionalTemplateBeforeThePath() {
        var withTemplate = Parse("agent", "new-family", "base.rft", "door.rfa", "--revit=2026");
        var withoutTemplate = Parse("agent", "new-family", "door.rfa");

        Assert.True(withTemplate["new-family"].IsTrue);
        Assert.Equal("base.rft", PyRevitCLIArguments.Value(withTemplate, "<family_template>"));
        Assert.Equal("door.rfa", PyRevitCLIArguments.Value(withTemplate, "<family_path>"));
        Assert.Equal("2026", PyRevitCLIArguments.Value(withTemplate, "--revit"));
        Assert.Null(PyRevitCLIArguments.Value(withoutTemplate, "<family_template>"));
        Assert.Equal("door.rfa", PyRevitCLIArguments.Value(withoutTemplate, "<family_path>"));
    }

    [Fact]
    public void OpenSendsTheFullPathAndTheTitleGiven() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["documents"] = new JArray() });

        Printed(() => PyRevitCLIAgentCmds.OpenDocument("house.rvt", null));
        Printed(() => PyRevitCLIAgentCmds.OpenDocument("house.rvt", null, "Review the house"));

        var requests = host.RequestsFor("open_document");
        Assert.Equal(Path.GetFullPath("house.rvt"), requests[0]["params"].Value<string>("path"));
        Assert.Null(requests[0]["params"]["title"]);
        Assert.Equal("Review the house", requests[1]["params"].Value<string>("title"));
    }

    [Fact]
    public void OpenTakesAPathAndATitleOnTheCommandLine() {
        var arguments = Parse("agent", "open", "house.rvt", "--revit=2026", "--title=Review the house");

        Assert.True(arguments["open"].IsTrue);
        Assert.Equal("house.rvt", PyRevitCLIArguments.Value(arguments, "<document_path>"));
        Assert.Equal("Review the house", PyRevitCLIArguments.Value(arguments, "--title"));
    }

    private static IDictionary<string, DocoptNet.ValueObject> Parse(params string[] argv) {
        var usage = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "UsagePatterns.txt"));
        return new DocoptNet.Docopt().Apply(usage, argv, help: false, exit: false);
    }

    [Fact]
    public void InspectIdsComeBackInCommandLineOrderNextToTheOptions() {
        var arguments = Parse("agent", "inspect", "3", "1", "2", "--no-parameters", "--revit=2026");

        Assert.Equal(new[] { "3", "1", "2" }, PyRevitCLIArguments.Values(arguments, "<element_id>"));
        Assert.True(arguments["--no-parameters"].IsTrue);
        Assert.Equal("2026", PyRevitCLIArguments.Value(arguments, "--revit"));
    }

    [Fact]
    public void AnArgumentThatIsNotRepeatedHasNoValues() {
        var arguments = Parse("agent", "lookup", "Wall.Create");

        Assert.Empty(PyRevitCLIArguments.Values(arguments, "<api_name>"));
        Assert.Empty(PyRevitCLIArguments.Values(arguments, "<missing>"));
        Assert.Equal("Wall.Create", PyRevitCLIArguments.Value(arguments, "<api_name>"));
    }

    [Fact]
    public void CaptureOptionsAreParsedAndTheViewIsOptional() {
        var withView = Parse("agent", "capture", "Level 1", "--view-type=FloorPlan", "--mode=viewport", "--width=800", "--out=view.png");
        var withoutView = Parse("agent", "capture");

        Assert.Equal("Level 1", PyRevitCLIArguments.Value(withView, "<view>"));
        Assert.Equal("FloorPlan", PyRevitCLIArguments.Value(withView, "--view-type"));
        Assert.Equal("viewport", PyRevitCLIArguments.Value(withView, "--mode"));
        Assert.Equal("800", PyRevitCLIArguments.Value(withView, "--width"));
        Assert.Equal("view.png", PyRevitCLIArguments.Value(withView, "--out"));
        Assert.True(withoutView["capture"].IsTrue);
        Assert.Null(PyRevitCLIArguments.Value(withoutView, "<view>"));
    }

    [Fact]
    public void RunKeepsItsOwnModeOption() {
        var arguments = Parse("agent", "run", "script.py", "--mode=dry_run");

        Assert.True(arguments["run"].IsTrue);
        Assert.False(arguments["capture"].IsTrue);
        Assert.Equal("dry_run", PyRevitCLIArguments.Value(arguments, "--mode"));
    }

    [Fact]
    public void ShowRunPrintsTheRecordsWithoutTheUserNames() {
        host.AddRun("abc123def456",
            response: "{\"status\":\"ok\",\"client\":\"claude-code\",\"os_user\":\"jdoe\",\"revit_user\":\"John Doe\"}",
            script: "result = 1",
            requestId: "req-0123456789ab");

        var printed = Printed(() => PyRevitCLIAgentCmds.ShowRun("abc123def456"));

        Assert.Contains("claude-code", printed);
        Assert.Contains("result = 1", printed);
        Assert.DoesNotContain("jdoe", printed);
        Assert.DoesNotContain("John Doe", printed);
    }

    /// <summary>
    ///     Regression for #4548: <c>agent show</c> prints a result too large for the response.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void ShowRunPrintsAResultTheHostSavedToItsOwnFile() {
        host.AddRun("abc123def456",
            response: "{\"status\":\"ok\",\"result_truncated\":true}",
            result: "{\"os_user\":\"a value of the script\"}");

        var printed = Printed(() => PyRevitCLIAgentCmds.ShowRun("abc123def456"));

        Assert.Contains("--- result.json", printed);
        Assert.Contains("a value of the script", printed);
    }

    /// <summary>
    ///     Regression for #4548: <c>agent run</c> says where a saved result is read.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void AgentRunSaysWhereToReadAResultSavedToAFile() {
        var script = Path.Combine(outputFolder, "huge.py");
        File.WriteAllText(script, "result = 'x' * 300000");
        host.Handler = request => FakeAgentHost.Result(request, new JObject {
            ["status"] = "ok",
            ["run_id"] = "abc123",
            ["result"] = null,
            ["result_truncated"] = true,
            ["result_path"] = @"C:\runs\abc123\result.json",
        });

        var printed = Printed(() => PyRevitCLIAgentCmds.RunScript(script, "query", null, "Huge", null, null));

        var note = JObject.Parse(printed).Value<string>("result_note");
        Assert.Contains("result_path", note);
        Assert.Contains("pyrevit agent show", note);
    }

    [Fact]
    public void LogPrintsTheRuntimeLogOfTheSessionWhileRevitHoldsItOpen() {
        var logFile = Path.Combine(outputFolder, "runtime.log");
        using var writer = new StreamWriter(new FileStream(logFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite));
        writer.Write("INFO first\nINFO second\nINFO Load time: 3.10 seconds\n");
        writer.Flush();
        host.Register("2090", Environment.ProcessId, DateTime.UtcNow, logFile: logFile);

        var whole = Printed(() => PyRevitCLIAgentCmds.PrintLog(null, null));
        var tail = Printed(() => PyRevitCLIAgentCmds.PrintLog("1", null));

        Assert.Contains(logFile, whole);
        Assert.Contains("INFO first", whole);
        Assert.Contains("Load time: 3.10 seconds", tail);
        Assert.DoesNotContain("INFO second", tail);
    }

    [Fact]
    public void LogSaysHowToTurnFileLoggingOnWhenTheSessionWritesNone() {
        host.Register("2090", Environment.ProcessId, DateTime.UtcNow, logFile: Path.Combine(outputFolder, "missing.log"));

        var error = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.PrintLog(null, null));

        Assert.Contains("--filelogging", error.Message);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("abc")]
    public void LogRefusesATailThatIsNotAPositiveNumber(string tail) {
        var error = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.PrintLog(tail, null));

        Assert.Contains("--tail", error.Message);
    }

    [Fact]
    public void LogParsesItsOptions() {
        var arguments = Parse("agent", "log", "--tail=5", "--revit=2026");

        Assert.True(arguments["log"].IsTrue);
        Assert.Equal("5", PyRevitCLIArguments.Value(arguments, "--tail"));
        Assert.Equal("2026", PyRevitCLIArguments.Value(arguments, "--revit"));
    }

    [Fact]
    public void AgentRunPrintsAResultTooLargeToReturnInlineAsASummary() {
        var script = Path.Combine(outputFolder, "big.py");
        File.WriteAllText(script, "result = 'x' * 40000");
        host.Handler = request => FakeAgentHost.Result(request, new JObject {
            ["status"] = "ok",
            ["run_id"] = "abc123",
            ["result"] = new string('r', PyRevitMcpRunResults.MaxInlineResultBytes + 10),
            ["os_user"] = "jdoe",
        });

        var printed = Printed(() => PyRevitCLIAgentCmds.RunScript(script, "query", null, "Big", null, null));

        var output = JObject.Parse(printed);
        Assert.True(output.Value<bool>("result_truncated"));
        Assert.Contains("pyrevit agent show", output.Value<string>("result_note"));
        Assert.Null(output["result"]);
        Assert.Null(output["os_user"]);
    }
}
