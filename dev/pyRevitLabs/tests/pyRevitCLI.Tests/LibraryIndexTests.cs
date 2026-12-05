using pyRevitCLI;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class LibraryIndexTests : IDisposable {
    private readonly string root = Directory.CreateTempSubdirectory("pyrevit-index-").FullName;

    public void Dispose() {
        Directory.Delete(root, recursive: true);
    }

    private List<LibrarySymbol> Parse(string source, string file = "sample.py") {
        var path = Path.Combine(root, file);
        File.WriteAllText(path, source);
        return PyRevitLibraryParser.ParseFile(root, path);
    }

    private static LibrarySymbol Named(List<LibrarySymbol> symbols, string name) => Assert.Single(symbols, symbol => symbol.Name == name);

    [Fact]
    public void ThePublicApiIsIndexedWithSignaturesDocstringsAndOwners() {
        var symbols = Parse(
            "\"\"\"Sample module.\"\"\"\n\n"
            + "def find(name, doc=None):\n    \"\"\"Find a thing.\n\n    More text.\n    \"\"\"\n    return name\n\n"
            + "class Box(object):\n    \"\"\"A box.\"\"\"\n\n"
            + "    def __init__(self, size):\n        self.size = size\n\n"
            + "    def open(self, force=False):\n        \"\"\"Open it.\"\"\"\n\n"
            + "    @property\n    def width(self):\n        \"\"\"The width.\"\"\"\n");

        Assert.Equal("module", symbols[0].Kind);
        Assert.Equal("sample", symbols[0].Name);
        Assert.Contains("Sample module.", symbols[0].Doc);
        var find = Named(symbols, "find");
        Assert.Equal("function", find.Kind);
        Assert.Equal("(name, doc=None)", find.Signature);
        Assert.Equal("Find a thing.", find.Summary);
        Assert.Equal("sample.find", find.FullName);
        var box = Named(symbols, "Box");
        Assert.Equal("class", box.Kind);
        Assert.Equal("(size)", box.Signature);
        Assert.Contains("Bases: object.", box.Doc);
        var open = Named(symbols, "open");
        Assert.Equal("method", open.Kind);
        Assert.Equal("Box", open.Owner);
        Assert.Equal("(force=False)", open.Signature);
        Assert.Equal("sample.Box.open", open.FullName);
        Assert.Equal("property", Named(symbols, "width").Kind);
    }

    [Fact]
    public void AMissingUnsafeListGivesNoFlagsAndAProblem() {
        var entries = PyRevitLibraryIndex.ReadUnsafeSymbols(Path.Combine(root, "missing.json"), out var problem);

        Assert.Empty(entries);
        Assert.Contains("not found", problem);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"entries\": [42]}")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"entries\": {}}")]
    [InlineData("{\"entries\": \"none\"}")]
    [InlineData("{\"entries\": [{\"name\": \"a.b\", \"aliases\": [null]}]}")]
    [InlineData("{\"entries\": [{\"name\": \"a.b\", \"aliases\": [\"\"]}]}")]
    [InlineData("{\"entries\": [{\"name\": \"a.b\", \"aliases\": [5]}]}")]
    [InlineData("{\"entries\": [{\"name\": \"a.b\", \"aliases\": \"x\"}]}")]
    public void ACorruptUnsafeListGivesNoFlagsAndAProblem(string content) {
        var path = Path.Combine(root, "unsafe.json");
        File.WriteAllText(path, content);

        var entries = PyRevitLibraryIndex.ReadUnsafeSymbols(path, out var problem);

        Assert.Empty(entries);
        Assert.Contains("could not be read", problem);
    }

    [Fact]
    public void AnUnreadableUnsafeListIsReportedOnTheResult() {
        var data = new LibraryData { UnsafeProblem = "no list" };

        Assert.Equal("no list", PyRevitLibraryIndex.WithFlagsNote(new JObject(), data).Value<string>("flags_unavailable"));
        Assert.Null(PyRevitLibraryIndex.WithFlagsNote(new JObject(), new LibraryData())["flags_unavailable"]);
    }

    [Fact]
    public void AValidUnsafeListIsReadWithoutAProblem() {
        var path = Path.Combine(root, "unsafe.json");
        File.WriteAllText(path, "{\"entries\": [{\"name\": \"a.b.c\", \"tier\": \"warn\", \"warning\": \"w\", \"aliases\": [\"x.c\"]}]}");

        var entry = Assert.Single(PyRevitLibraryIndex.ReadUnsafeSymbols(path, out var problem));

        Assert.Null(problem);
        Assert.True(entry.IsSymbol("X.C"));
        Assert.False(entry.IsSymbol("c"));
    }

    [Theory]
    [InlineData("pyrevit.coreutils.kill_tasks")]
    [InlineData("coreutils.kill_tasks")]
    [InlineData("kill_tasks")]
    [InlineData("KILL_TASKS")]
    [InlineData("pyrevit.kill_tasks_alias")]
    public void AnUnsafeEntryMatchesItsNameAliasesAndDottedTails(string query) {
        var entry = new UnsafeSymbol { Name = "pyrevit.coreutils.kill_tasks", Aliases = { "pyrevit.kill_tasks_alias" } };

        Assert.True(entry.Matches(query));
    }

    [Theory]
    [InlineData("tasks")]
    [InlineData("utils.kill_tasks")]
    [InlineData("pyrevit.coreutils")]
    public void AnUnsafeEntryDoesNotMatchPartialSegments(string query) {
        var entry = new UnsafeSymbol { Name = "pyrevit.coreutils.kill_tasks" };

        Assert.False(entry.Matches(query));
    }

    [Fact]
    public void PrivateNamesAreLeftOut() {
        var symbols = Parse(
            "def _helper():\n    pass\n\n"
            + "class _Hidden(object):\n    def visible(self):\n        pass\n\n"
            + "class Shown(object):\n    def _private(self):\n        pass\n    def public(self):\n        pass\n");

        Assert.DoesNotContain(symbols, symbol => symbol.Name == "_helper");
        Assert.DoesNotContain(symbols, symbol => symbol.Name == "_Hidden");
        Assert.DoesNotContain(symbols, symbol => symbol.Name == "visible");
        Assert.DoesNotContain(symbols, symbol => symbol.Name == "_private");
        Assert.Contains(symbols, symbol => symbol.Name == "public" && symbol.Owner == "Shown");
    }

    [Fact]
    public void SignaturesSpanningSeveralLinesAreJoined() {
        var symbols = Parse("def long_one(\n    first,\n    second=2,\n):\n    pass\n");

        Assert.Equal("(first, second=2)", Named(symbols, "long_one").Signature.Replace(",)", ")").Replace(", )", ")"));
    }

    [Fact]
    public void AnOperationMarkerAttachesItsMetadataWithDefaults() {
        var symbols = Parse(
            "@automation.operation(\n    \"pyrevit.units.parse-length\",\n    PlainEnglish=\"Convert a length.\",\n)\n"
            + "def parse_length(value):\n    pass\n");

        var automation = Named(symbols, "parse_length").Automation;

        Assert.Equal("pyrevit.units.parse-length", automation.Id);
        Assert.Equal("Convert a length.", automation.PlainEnglish);
        Assert.Equal("query", automation.Mode);
        Assert.Empty(automation.Effects);
        Assert.Equal("document", automation.Context);
        Assert.Equal("none", automation.Transaction);
    }

    [Fact]
    public void AMarkerWithEveryFieldKeepsEachOfThem() {
        var symbols = Parse(
            "@automation.operation(\n    \"pyrevit.geometry.point\",\n    PlainEnglish=\"Make a point.\",\n    mode=\"pure\",\n"
            + "    effects=(\"model.read\", \"view.change\"),\n    context=\"none\",\n    transaction=\"owned\",\n)\n"
            + "def to_xyz(point):\n    pass\n");

        var automation = Named(symbols, "to_xyz").Automation;

        Assert.Equal("pure", automation.Mode);
        Assert.Equal(new[] { "model.read", "view.change" }, automation.Effects);
        Assert.Equal("none", automation.Context);
        Assert.Equal("owned", automation.Transaction);
    }

    [Fact]
    public void ATypeMarkerDefaultsToInfrastructureWithoutAContext() {
        var symbols = Parse("@automation.type(\"rpw.types.element\", PlainEnglish=\"Wrap an element.\")\nclass Element(object):\n    pass\n");

        var automation = Named(symbols, "Element").Automation;

        Assert.Equal("infrastructure", automation.Mode);
        Assert.Equal("none", automation.Context);
    }

    [Fact]
    public void AMarkerAppliesOnlyToTheSymbolRightAfterIt() {
        var symbols = Parse(
            "@automation.operation(\"a.one\", PlainEnglish=\"One.\")\ndef first():\n    pass\n\ndef second():\n    pass\n");

        Assert.NotNull(Named(symbols, "first").Automation);
        Assert.Null(Named(symbols, "second").Automation);
    }

    [Fact]
    public void AMalformedMarkerLeavesTheSymbolIndexedWithoutMetadata() {
        var symbols = Parse(
            "@automation.operation(\"a.one\")\ndef broken():\n    pass\n\n"
            + "@automation.operation(\"a.two\", PlainEnglish=\"Fine.\")\ndef fine():\n    pass\n");

        Assert.Null(Named(symbols, "broken").Automation);
        Assert.Equal("a.two", Named(symbols, "fine").Automation.Id);
    }

    [Fact]
    public void AMarkerCannotCarryAnEmptyId() {
        var symbols = Parse("@automation.operation(\"\", PlainEnglish=\"Empty id.\")\ndef nameless():\n    pass\n");

        Assert.Null(Named(symbols, "nameless").Automation);
    }

    [Fact]
    public void AMarkerReadsItsDeclaredInputsInOrder() {
        var symbols = Parse(
            "@automation.operation(\n    \"pyrevit.elements.name\",\n    PlainEnglish=\"Read a name.\",\n    effects=(\"model.read\",),\n"
            + "    inputs=(\"element: element\", \" title_on_sheet :boolean ? \"),\n)\n"
            + "def get_name(element, title_on_sheet=False):\n    pass\n");

        var inputs = Named(symbols, "get_name").Automation.Inputs;

        Assert.Equal(new[] { "element", "title_on_sheet" }, inputs.Select(input => input.Name));
        Assert.Equal(new[] { "element", "boolean" }, inputs.Select(input => input.Type));
        Assert.Equal(new[] { true, false }, inputs.Select(input => input.Required));
        Assert.Equal(new[] { "model.read" }, Named(symbols, "get_name").Automation.Effects);
    }

    [Fact]
    public void NoInputsDeclarationDiffersFromAnEmptyOne() {
        var symbols = Parse(
            "@automation.operation(\"a.listed\", PlainEnglish=\"Listed only.\")\ndef listed():\n    pass\n\n"
            + "@automation.operation(\"a.empty\", PlainEnglish=\"No inputs.\", inputs=())\ndef empty(doc=None):\n    pass\n");

        Assert.Null(Named(symbols, "listed").Automation.Inputs);
        Assert.Empty(Named(symbols, "empty").Automation.Inputs);
    }

    [Theory]
    [InlineData("(\"x: text\",)")]
    [InlineData("(\"x string\",)")]
    [InlineData("(\"1x: string\",)")]
    [InlineData("(\"x: string\", \"x: integer?\")")]
    public void AMalformedInputsDeclarationDropsTheMarker(string inputs) {
        var symbols = Parse($"@automation.operation(\"a.bad\", PlainEnglish=\"Bad.\", inputs={inputs})\ndef bad(x):\n    pass\n");

        Assert.Null(Named(symbols, "bad").Automation);
    }

    [Fact]
    public void ModuleNamesFollowTheFolderLayoutAndInitFilesBecomeTheirPackage() {
        Directory.CreateDirectory(Path.Combine(root, "pkg", "sub"));
        Parse("def top():\n    pass\n", Path.Combine("pkg", "sub", "mod.py"));
        var init = Parse("def package_level():\n    pass\n", Path.Combine("pkg", "__init__.py"));

        Assert.Equal("pkg", Named(init, "package_level").Module);
        var nested = PyRevitLibraryParser.ParseFile(root, Path.Combine(root, "pkg", "sub", "mod.py"));
        Assert.Equal("pkg.sub.mod", Named(nested, "top").Module);
    }

    [Fact]
    public void SourceFingerprintChangesWhenAFileIsRemoved() {
        var first = Path.Combine(root, "first.py");
        var second = Path.Combine(root, "second.py");
        File.WriteAllText(first, "def first():\n    pass\n");
        File.WriteAllText(second, "def second():\n    pass\n");

        var before = PyRevitLibraryIndex.SourceFingerprint(new[] { first, second });
        File.Delete(second);
        var after = PyRevitLibraryIndex.SourceFingerprint(new[] { first });

        Assert.NotEqual(before, after);
    }

    [Fact]
    public void SourceFingerprintToleratesAFileDeletedAfterListing() {
        var present = Path.Combine(root, "present.py");
        File.WriteAllText(present, "def present():\n    pass\n");

        var fingerprint = PyRevitLibraryIndex.SourceFingerprint(new[] { present, Path.Combine(root, "gone.py") });

        Assert.Contains("gone.py", fingerprint);
    }
}
