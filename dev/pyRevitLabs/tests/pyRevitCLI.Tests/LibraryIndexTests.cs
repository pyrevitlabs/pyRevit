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
    public void BlankLinesAndCommentsBetweenDecoratorAndDefKeepTheDecorator() {
        var symbols = Parse(
            "class Box(object):\n"
            + "    @property\n\n    # note\n    def width(self):\n        \"\"\"The width.\"\"\"\n");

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

    [Fact]
    public void AClassHeaderOverSeveralLinesKeepsItsBasesWithNestedParentheses() {
        var symbols = Parse(
            "class Wide(\n    namedtuple(\"Wide\", \"a b\"),\n    Mixin,\n):\n    \"\"\"Wide one.\"\"\"\n\n    def go(self, x):\n        pass\n");

        var wide = Named(symbols, "Wide");
        Assert.Equal("class", wide.Kind);
        Assert.Equal(new[] { "namedtuple(\"Wide\", \"a b\")", "Mixin" }, wide.Bases);
        Assert.Contains("Wide one.", wide.Doc);
        var go = Named(symbols, "go");
        Assert.Equal("Wide", go.Owner);
        Assert.Equal("(x)", go.Signature);
    }

    [Fact]
    public void ANestedClassAndItsMethodsAreOwnedByTheOuterChain() {
        var symbols = Parse(
            "class Collector(object):\n    def first(self):\n        pass\n\n"
            + "    class Where(object):\n        \"\"\"Filter.\"\"\"\n\n        def run(self):\n            pass\n\n"
            + "    def last(self):\n        pass\n\n"
            + "def after():\n    pass\n");

        var where = Named(symbols, "Where");
        Assert.Equal("class", where.Kind);
        Assert.Equal("Collector", where.Owner);
        var run = Named(symbols, "run");
        Assert.Equal("Collector.Where", run.Owner);
        Assert.Equal("sample.Collector.Where.run", run.FullName);
        Assert.Equal("Collector", Named(symbols, "last").Owner);
        Assert.Null(Named(symbols, "after").Owner);
    }

    [Fact]
    public void DefinitionsInsideDocstringsAreNotSymbols() {
        var symbols = Parse(
            "\"\"\"Module.\n\ndef fake_in_module():\n    pass\n\"\"\"\n\n"
            + "def real():\n    \"\"\"Real one.\n\n    Example:\n        class Fake(object):\n            def inside(self):\n                pass\n\n        def fake_function():\n            pass\n    \"\"\"\n\n"
            + "def next_one():\n    pass\n");

        Assert.DoesNotContain(symbols, symbol => symbol.Name == "fake_in_module" || symbol.Name == "Fake" || symbol.Name == "inside" || symbol.Name == "fake_function");
        Assert.Contains("class Fake(object):", Named(symbols, "real").Doc);
        Assert.Equal("function", Named(symbols, "next_one").Kind);
    }

    [Fact]
    public void MethodsAndFunctionsUnderIfAndTryAreIndexed() {
        var symbols = Parse(
            "try:\n    import clr\n    def on_try():\n        def local_helper():\n            pass\n\nexcept ImportError:\n    def on_except():\n        pass\n\n"
            + "if True:\n    def on_if():\n        pass\n\n"
            + "class Box(object):\n    if True:\n        def gated(self):\n            pass\n    try:\n        def tried(self):\n            pass\n    except Exception:\n        pass\n\n"
            + "    def plain(self):\n        def inner():\n            pass\n");

        foreach (var name in new[] { "on_try", "on_except", "on_if" })
            Assert.Null(Named(symbols, name).Owner);
        Assert.DoesNotContain(symbols, symbol => symbol.Name == "local_helper" || symbol.Name == "inner");
        foreach (var name in new[] { "gated", "tried", "plain" })
            Assert.Equal("Box", Named(symbols, name).Owner);
    }

    [Fact]
    public void ModuleLevelAssignmentsAreAttributesAndPrivateOnesAreNot() {
        var symbols = Parse(
            "LIMIT = 5\nSIZE: int = 3\n_hidden = 1\nCOMPARE = 1 == 1\n"
            + "if True:\n    GATED = 1\nelse:\n    GATED = 2\n\n"
            + "CONFIG = dict(\n    key=1,\n)\n\"\"\"The config.\"\"\"\n\n"
            + "def f():\n    local = 1\n\nclass K(object):\n    member = 1\n");

        foreach (var name in new[] { "LIMIT", "SIZE", "GATED", "CONFIG", "COMPARE" })
            Assert.Equal("attribute", Named(symbols, name).Kind);
        Assert.DoesNotContain(symbols, symbol => symbol.Name == "_hidden" || symbol.Name == "local" || symbol.Name == "member" || symbol.Name == "key");
        Assert.Equal("The config.", Named(symbols, "CONFIG").Doc);
        Assert.Equal("sample.LIMIT", Named(symbols, "LIMIT").FullName);
    }

    [Fact]
    public void AnInstanceOfAPrivateClassExposesItsPublicMembersUnderTheAssignedName() {
        var symbols = Parse(
            "class _Host(object):\n    \"\"\"Wraps the host.\"\"\"\n\n    def __init__(self):\n        pass\n\n"
            + "    @property\n    def version(self):\n        \"\"\"The version.\"\"\"\n\n"
            + "    @version.setter\n    def version(self, value):\n        pass\n\n"
            + "    def post(self, key):\n        pass\n\n    def _internal(self):\n        pass\n\n"
            + "HOST = _Host()\n");

        Assert.DoesNotContain(symbols, symbol => symbol.Name == "_Host");
        var host = Named(symbols, "HOST");
        Assert.Equal("attribute", host.Kind);
        Assert.Contains("Wraps the host.", host.Doc);
        var version = Named(symbols, "version");
        Assert.Equal("property", version.Kind);
        Assert.Equal("HOST", version.Owner);
        Assert.Equal("sample.HOST.version", version.FullName);
        Assert.Equal("(key)", Named(symbols, "post").Signature);
        Assert.DoesNotContain(symbols, symbol => symbol.Name == "_internal" || symbol.Name == "__init__");
    }

    [Fact]
    public void SymbolsCarryTheirFileLineAndBases() {
        var symbols = Parse("\n\nclass Box(Base, Mixin):\n    pass\n\ndef f():\n    pass\n");

        var box = Named(symbols, "Box");
        Assert.Equal("sample.py", box.File);
        Assert.Equal(3, box.Line);
        Assert.Equal(new[] { "Base", "Mixin" }, box.Bases);
        Assert.Equal(6, Named(symbols, "f").Line);
        Assert.Null(Named(symbols, "f").Bases);
    }

    [Theory]
    [InlineData("pyrevit.script")]
    [InlineData("pyrevit.interop.adc")]
    [InlineData("pyrevit.coreutils")]
    [InlineData("pyrevit")]
    public void TheNewlyIndexedPathsAreFoundInTheIndex(string module) {
        var lookup = PyRevitLibraryIndex.Lookup(module);

        Assert.True(lookup.Value<bool>("found"));
        Assert.Equal(module, lookup.Value<string>("module"));
        Assert.NotEmpty(lookup["members"]);
    }

    [Fact]
    public void HostAppAndItsMembersAreFoundThroughThePrivateHostClass() {
        var lookup = PyRevitLibraryIndex.Lookup("HOST_APP");

        Assert.True(lookup.Value<bool>("found"));
        var match = lookup["matches"].First();
        Assert.Equal("pyrevit.HOST_APP", match.Value<string>("name"));
        Assert.Equal("attribute", match.Value<string>("kind"));
        Assert.Equal("from pyrevit import HOST_APP", match.Value<string>("import"));
        Assert.Equal("pyrevit/__init__.py", match.Value<string>("file"));
        Assert.Contains(PyRevitLibraryIndex.Lookup("HOST_APP.version")["matches"], entry => entry.Value<string>("name") == "pyrevit.HOST_APP.version");
    }

    [Fact]
    public void NestedClassesOfTheCollectorAreFoundByTheirOuterChain() {
        var lookup = PyRevitLibraryIndex.Lookup("FilterClasses.WhereFilter");

        Assert.True(lookup.Value<bool>("found"));
        Assert.Contains(lookup["matches"], entry => entry.Value<string>("name") == "rpw.db.collector.FilterClasses.WhereFilter" && entry.Value<string>("kind") == "class");
    }

    [Theory]
    [InlineData('\'')]
    [InlineData('"')]
    public void AStringContinuedWithABackslashDoesNotHideTheRestOfTheFile(char quote) {
        var symbols = Parse(
            "logger.error(" + quote + "a \\\n    b" + quote + ")\n\n"
            + "x = " + quote + "a \\\n    b" + quote + "\n\n"
            + "class After(object):\n    pass\n");

        Assert.Equal("class", Named(symbols, "After").Kind);
    }

    [Theory]
    [InlineData("(")]
    [InlineData("[")]
    public void AStringBracketInClassBasesDoesNotDropFollowingSymbols(string bracket) {
        var symbols = Parse("class Box(make_base(\"" + bracket + "\")):\n    pass\n\ndef after():\n    pass\n");

        Assert.Equal("class", Named(symbols, "Box").Kind);
        Assert.Equal("function", Named(symbols, "after").Kind);
    }

    [Fact]
    public void AStringBracketInClassBasesKeepsEveryBase() {
        var symbols = Parse("class Box(make_base(\"[\"), Mixin):\n    pass\n");

        Assert.Equal(new[] { "make_base(\"[\")", "Mixin" }, Named(symbols, "Box").Bases);
    }

    [Fact]
    public void ACallOnAPrivateInstanceIsNotPublishedAsThePrivateSingleton() {
        var symbols = Parse("class _Host(object):\n    def post(self):\n        pass\n\nVERSION = _Host().version\nSUM = _Host() + 1\n");

        Assert.DoesNotContain(symbols, symbol => symbol.Owner == "VERSION" || symbol.Owner == "SUM" || symbol.Name == "post");
    }

    [Fact]
    public void ParenthesisedReassignedAndForwardSingletonsProjectTheirMembers() {
        var symbols = Parse(
            "FORWARD = _Host()\n\n"
            + "class _Host(object):\n    \"\"\"Host.\"\"\"\n\n    def post(self):\n        pass\n\n"
            + "HOST = (_Host())\nX = None\nX = _Host()\n");

        foreach (var name in new[] { "FORWARD", "HOST", "X" }) {
            Assert.Equal("attribute", Named(symbols, name).Kind);
            Assert.Contains(symbols, symbol => symbol.Owner == name && symbol.Name == "post");
        }
    }

    [Fact]
    public void AnEscapedQuoteBeforeAHashKeepsTheSingletonCall() {
        var symbols = Parse("class _Host(object):\n    def post(self):\n        pass\n\nHOST = _Host(\"a\\\"#b\")\n");

        Assert.Contains(symbols, symbol => symbol.Owner == "HOST" && symbol.Name == "post");
    }

    [Fact]
    public void ARedefinedPrivateClassDoesNotChangeAnEarlierSingleton() {
        var symbols = Parse(
            "class _Host(object):\n    def old(self):\n        pass\n\nHOST = _Host()\n\n"
            + "class _Host(object):\n    def fresh(self):\n        pass\n");

        Assert.Contains(symbols, symbol => symbol.Owner == "HOST" && symbol.Name == "old");
        Assert.DoesNotContain(symbols, symbol => symbol.Owner == "HOST" && symbol.Name == "fresh");
    }

    [Fact]
    public void ReboundAliasProjectsOnlyTheLastPrivateClass() {
        var symbols = Parse(
            "class _A(object):\n    def post(self):\n        pass\n\n"
            + "class _B(object):\n    def post(self):\n        pass\n\n"
            + "X = _A()\nX = _B()\n");

        Assert.Single(symbols, symbol => symbol.Owner == "X" && symbol.Name == "post");
    }

    [Fact]
    public void ModuleTemporariesAreNotAttributesButConstantsAndChainedTargetsAre() {
        var symbols = Parse("mlogger = get_logger(__name__)\nmatches = 1\nDEFAULT_SIZE = 3\nA = B = 1\n");

        Assert.DoesNotContain(symbols, symbol => symbol.Name == "mlogger" || symbol.Name == "matches");
        foreach (var name in new[] { "DEFAULT_SIZE", "A", "B" })
            Assert.Equal("attribute", Named(symbols, name).Kind);
    }

    [Fact]
    public void TheRealLibraryDoesNotIndexModuleTemporaries() {
        var symbols = RealLibrary.Value.Symbols;

        Assert.DoesNotContain(symbols, symbol => symbol.FullName == "pyrevit.script.mlogger" || symbol.FullName == "pyrevit.matches");
        RealSymbol("pyrevit.HOST_APP");
        RealSymbol("pyrevit.EXEC_PARAMS");
    }

    [Theory]
    [InlineData("pyrevit.script.set_envvar")]
    [InlineData("pyrevit.coreutils.envvars.set_pyrevit_env_var")]
    [InlineData("pyrevit.coreutils.credentials.delete_credential")]
    [InlineData("pyrevit.script.remove_data_file")]
    [InlineData("pyrevit.coreutils.open_folder_in_explorer")]
    [InlineData("pyrevit.coreutils.show_entry_in_explorer")]
    public void TheReviewedListFlagsTheStateChangingHelpers(string name) {
        var path = Path.Combine(PyRevitLibraryIndex.LibraryRoot, "pyrevit", "agent", "unsafe_symbols.json");

        var entries = PyRevitLibraryIndex.ReadUnsafeSymbols(path, out var problem);

        Assert.Null(problem);
        Assert.Contains(entries, entry => entry.Name == name && entry.Matches(name));
        RealSymbol(name);
    }

    private static readonly string[] RealIndexedPaths = {
        "pyrevit/__init__.py",
        "pyrevit/script.py",
        "pyrevit/interop",
        "pyrevit/coreutils",
        "pyrevit/revit",
        "pyrevit/compat.py",
        "rpw/db",
        "rpw/ui/selection.py",
        "rpw/utils/coerce.py",
    };

    private static readonly Lazy<(List<LibrarySymbol> Symbols, long ParseMilliseconds, int Modules)> RealLibrary = new(ParseRealLibrary);

    private static (List<LibrarySymbol>, long, int) ParseRealLibrary() {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "pyRevitfile")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        var library = Path.Combine(repository.FullName, "pyrevitlib");
        Assert.True(Directory.Exists(library), $"pyrevitlib is missing: {library}");

        var files = new List<string>();
        foreach (var relative in RealIndexedPaths) {
            var path = Path.Combine(library, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
                files.Add(path);
            else if (Directory.Exists(path))
                files.AddRange(Directory.GetFiles(path, "*.py", SearchOption.AllDirectories));
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var symbols = files.SelectMany(file => PyRevitLibraryParser.ParseFile(library, file)).ToList();
        stopwatch.Stop();
        var modules = symbols.Count(symbol => symbol.Kind == "module");
        Console.Error.WriteLine($"real pyrevitlib: {files.Count} files, {modules} modules, {symbols.Count} symbols, parsed in {stopwatch.ElapsedMilliseconds} ms");
        return (symbols, stopwatch.ElapsedMilliseconds, modules);
    }

    private static LibrarySymbol RealSymbol(string fullName) =>
        Assert.Single(RealLibrary.Value.Symbols, symbol => symbol.FullName == fullName);

    [Fact]
    public void TheRealLibraryIndexesHostAppAndItsPublicMembersButNotThePrivateHostClass() {
        var symbols = RealLibrary.Value.Symbols;

        Assert.Equal("attribute", RealSymbol("pyrevit.HOST_APP").Kind);
        RealSymbol("pyrevit.HOST_APP.version");
        RealSymbol("pyrevit.HOST_APP.post_command");
        Assert.DoesNotContain(symbols, symbol => symbol.Name == "_HostApplication" || symbol.Owner == "_HostApplication");
    }

    [Fact]
    public void TheRealCollectorIndexesItsNestedFilterClasses() {
        var nested = RealLibrary.Value.Symbols
            .Where(symbol => symbol.Module == "rpw.db.collector" && symbol.Kind == "class" && symbol.Owner == "FilterClasses")
            .ToList();

        Assert.True(nested.Count >= 16, $"found {nested.Count} FilterClasses.* classes");
        Assert.Contains(nested, symbol => symbol.Name == "WhereFilter");
    }

    [Fact]
    public void TheRealTransactionModuleIndexesDynamoTransaction() {
        Assert.Equal("class", RealSymbol("rpw.db.transaction.DynamoTransaction").Kind);
    }

    [Fact]
    public void TheRealLibraryIndexesScriptInteropAndCoreutils() {
        var symbols = RealLibrary.Value.Symbols;

        RealSymbol("pyrevit.script.get_output");
        RealSymbol("pyrevit.script.get_logger");
        RealSymbol("pyrevit.coreutils.kill_tasks");
        Assert.Contains(symbols, symbol => symbol.Kind == "module" && symbol.Module.StartsWith("pyrevit.interop.", StringComparison.Ordinal));
    }

    [Fact]
    public void TheRealLibraryIsFarLargerThanTheOriginalIndex() {
        var (symbols, _, modules) = RealLibrary.Value;

        Assert.True(modules >= 100, $"found {modules} modules");
        Assert.True(symbols.Count >= 2000, $"found {symbols.Count} symbols");
    }
}

[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class LibraryLookupTests {
    private static List<string> TopNames(string query, int count = 5) {
        var lookup = PyRevitLibraryIndex.Lookup(query);
        return lookup["matches"].Take(count).Select(match => match.Value<string>("name")).ToList();
    }

    [Theory]
    [InlineData("walls", "wall")]
    [InlineData("categories", "category")]
    [InlineData("families", "family")]
    [InlineData("boxes", "box")]
    [InlineData("views", "view")]
    [InlineData("levels", "level")]
    [InlineData("elements", "element")]
    [InlineData("parameters", "parameter")]
    [InlineData("sheets", "sheet")]
    [InlineData("rooms", "room")]
    [InlineData("doors", "door")]
    [InlineData("curves", "curve")]
    [InlineData("points", "point")]
    [InlineData("transactions", "transaction")]
    [InlineData("lines", "line")]
    [InlineData("grids", "grid")]
    [InlineData("types", "type")]
    [InlineData("worksets", "workset")]
    [InlineData("phases", "phase")]
    [InlineData("ids", "id")]
    [InlineData("class", "class")]
    [InlineData("status", "status")]
    [InlineData("units", "unit")]
    [InlineData("caches", "cache")]
    [InlineData("attaches", "attach")]
    [InlineData("reaches", "reach")]
    [InlineData("touches", "touch")]
    [InlineData("series", "series")]
    [InlineData("axes", "axis")]
    [InlineData("buses", "bus")]
    [InlineData("classes", "class")]
    [InlineData("batches", "batch")]
    [InlineData("has", "has")]
    [InlineData("is", "is")]
    [InlineData("as", "as")]
    public void PluralsAreReducedAndInvariantWordsKept(string word, string singular) {
        Assert.Equal(singular, PyRevitLibraryIndex.Singular(word));
    }

    [Theory]
    [InlineData("new wall", "pyrevit.revit.db.create.create_wall")]
    [InlineData("add wall", "pyrevit.revit.db.create.create_wall")]
    [InlineData("all levels", "pyrevit.revit.db.query.find_level")]
    [InlineData("delete elements", "pyrevit.revit.db.delete.delete_elements")]
    [InlineData("param value", "pyrevit.revit.db.query.get_param_value")]
    [InlineData("bounding box", "pyrevit.revit.db.query.get_elements_bounding_box")]
    [InlineData("get walls", "rpw.db.wall.Wall.get_wall_type")]
    [InlineData("rename element", "rpw.db.element.Element.name")]
    [InlineData("walls", "pyrevit.revit.db.create.create_walls")]
    [InlineData("levels", "pyrevit.revit.db.query.find_level")]
    [InlineData("categories", "pyrevit.revit.db.query.get_elements_by_categories")]
    [InlineData("params", "pyrevit.revit.db.query.get_param")]
    [InlineData("bbox", "pyrevit.revit.db.query.get_elements_bounding_box")]
    [InlineData("tx", "rpw.db.transaction.Transaction")]
    public void StopWordsPluralsAndSynonymsFindTheHelper(string query, string expected) {
        var top = TopNames(query);

        Assert.True(top.Contains(expected), $"{query}: {string.Join(", ", top)}");
    }

    [Fact]
    public void AnExactVerbOutranksASynonymVerb() {
        Assert.Equal("pyrevit.revit.db.query.find_level", TopNames("find level").First());
    }

    [Fact]
    public void SynonymGroupsInitializeWithoutDuplicateKeys() {
        Assert.Null(Record.Exception(() => PyRevitLibraryIndex.Singular("walls")));
    }

    [Theory]
    [InlineData("list zzzxyz", "zzzxyz")]
    [InlineData("get zzzxyz", "zzzxyz")]
    [InlineData("find zzzxyz", "zzzxyz")]
    [InlineData("create level zzzqqq", "zzzqqq")]
    [InlineData("new wall zzzunknownword", "zzzunknownword")]
    public void AnUnknownWordIsAMissEvenWhenTheVerbMatches(string query, string unknown) {
        var lookup = PyRevitLibraryIndex.Lookup(query);

        Assert.False(lookup.Value<bool>("found"));
        Assert.Empty(lookup["matches"]);
        Assert.True(lookup["near_matches"].Count() <= 5);
        Assert.Contains(unknown, lookup.Value<string>("note"));
    }

    [Fact]
    public void NonAsciiWordsAreNotMangledIntoAsciiFragments() {
        var lookup = PyRevitLibraryIndex.Lookup("café über 日本語");

        Assert.False(lookup.Value<bool>("found"));
        Assert.Empty(lookup["matches"]);
    }

    [Theory]
    [InlineData("decimal unit")]
    [InlineData("decimal units")]
    public void UnitAndUnitsFindTheSameSymbol(string query) {
        Assert.Contains(TopNames(query), name => name.EndsWith("decimal_symbol", StringComparison.Ordinal));
    }

    [Fact]
    public void GetAllWallsRanksWallHelpersAboveGenericGetters() {
        var top = TopNames("get all walls");

        Assert.Contains("wall", top.First(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("wall", 75)]
    [InlineData("wall", 100)]
    [InlineData("pyrevit.revit.db.query", 100)]
    public void ALimitUpToOneHundredIsAccepted(string query, int limit) {
        var lookup = PyRevitLibraryIndex.Lookup(query, limit);

        Assert.Equal(limit, lookup.Value<int>("limit"));
    }

    [Fact]
    public void ASingleWordKeepsTheExactNameFirstAndAddsTheHelpersNamedAfterIt() {
        var wall = PyRevitLibraryIndex.Lookup("wall")["matches"].Select(match => match.Value<string>("name")).ToList();
        var level = PyRevitLibraryIndex.Lookup("level")["matches"].Select(match => match.Value<string>("name")).ToList();

        Assert.EndsWith(".Wall", wall.First(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pyrevit.revit.db.create.create_wall", wall);
        Assert.Contains("pyrevit.revit.db.query.find_level", level);
    }

    /// <summary>
    /// The plural "attaches" reduces to "attach", so the query finds <c>attach_wall_tops</c>.
    /// </summary>
    [Fact]
    public void AttachesResolvesToAttachWallTops() {
        var lookup = PyRevitLibraryIndex.Lookup("attaches wall tops");

        Assert.True(lookup.Value<bool>("found"));
        Assert.Contains(lookup["matches"], match => match.Value<string>("name") == "pyrevit.revit.db.update.attach_wall_tops");
    }

    [Fact]
    public void AQualifiedNameReturnsOnlyItsSymbol() {
        var match = Assert.Single(PyRevitLibraryIndex.Lookup("pyrevit.revit.db.query.find_level")["matches"]);

        Assert.Equal("pyrevit.revit.db.query.find_level", match.Value<string>("name"));
        Assert.NotNull(match["doc"]);
    }

    [Fact]
    public void ANearMatchOnTheUnsafeListKeepsItsTier() {
        var miss = PyRevitLibraryIndex.Lookup("post_command zzzqqq");

        Assert.False(miss.Value<bool>("found"));
        var near = miss["near_matches"].Where(entry => entry.Value<string>("name").EndsWith(".post_command", StringComparison.Ordinal)).ToList();
        Assert.Contains(near, entry => entry.Value<string>("tier") == "deny" && !string.IsNullOrEmpty(entry.Value<string>("warning")));
    }

    [Fact]
    public void AMissNamesAtMostFiveUnknownWords() {
        var miss = PyRevitLibraryIndex.Lookup("zzaa zzbb zzcc zzdd zzee zzff zzgg zzhh");
        var note = miss.Value<string>("note");

        Assert.False(miss.Value<bool>("found"));
        Assert.Contains("zzaa, zzbb, zzcc, zzdd, zzee", note);
        Assert.DoesNotContain("zzff", note);
        Assert.Contains("and 3 more", note);
    }

    [Fact]
    public void AMissIsCompactAndSmallerThanAHit() {
        var miss = PyRevitLibraryIndex.Lookup("zzz_not_a_real_helper");
        var hit = PyRevitLibraryIndex.Lookup("find level");

        Assert.False(miss.Value<bool>("found"));
        Assert.Empty(miss["matches"]);
        Assert.True(miss["near_matches"].Count() <= 5);
        Assert.All(miss["near_matches"], near => Assert.Null(near["doc"] ?? near["summary"] ?? near["automation"]));
        Assert.True(miss.ToString().Length < hit.ToString().Length);
    }

    [Fact]
    public void AModuleListingIsPaged() {
        var first = PyRevitLibraryIndex.Lookup("pyrevit.revit.db.query");
        var second = PyRevitLibraryIndex.Lookup("pyrevit.revit.db.query", offset: 25);
        var everything = PyRevitLibraryIndex.Lookup("pyrevit.revit.db.query", limit: 100);

        Assert.Equal(25, first.Value<int>("limit"));
        Assert.True(first.Value<int>("total") > 25);
        Assert.Equal(25, first.Value<int>("next_offset"));
        Assert.True(first.Value<bool>("members_truncated"));
        Assert.Equal(25, first["members"].Count());
        var firstNames = first["members"].Select(member => member.Value<string>("name"));
        Assert.Empty(second["members"].Select(member => member.Value<string>("name")).Intersect(firstNames));
        Assert.True(first.ToString().Length * 2 < everything.ToString().Length);
    }

    [Fact]
    public void SearchMatchesArePaged() {
        var first = PyRevitLibraryIndex.Lookup("wall", limit: 3);
        var second = PyRevitLibraryIndex.Lookup("wall", limit: 3, offset: 3);

        Assert.Equal(3, first["matches"].Count());
        Assert.Equal(3, first.Value<int>("next_offset"));
        Assert.Empty(second["matches"].Select(match => match.Value<string>("name"))
            .Intersect(first["matches"].Select(match => match.Value<string>("name"))));
        Assert.All(second["matches"], match => Assert.Null(match["doc"]));
    }

    [Theory]
    [InlineData("pyrevit.revit.db.query", 0, 0)]
    [InlineData("pyrevit.revit.db.query", 101, 0)]
    [InlineData("wall", 101, 0)]
    [InlineData("wall", 10, -1)]
    public void AnOutOfRangePageIsInvalid(string query, int limit, int offset) {
        var error = Assert.Throws<AgentClientException>(() => PyRevitLibraryIndex.Lookup(query, limit, offset));

        Assert.Equal("invalid_params", error.Code);
    }

    private static readonly (string Query, string Expected)[] Benchmark = {
        ("new wall", "pyrevit.revit.db.create.create_wall"),
        ("add wall", "pyrevit.revit.db.create.create_wall"),
        ("create walls", "pyrevit.revit.db.create.create_walls"),
        ("new wall height", "pyrevit.revit.db.create.create_wall"),
        ("all levels", "pyrevit.revit.db.query.find_level"),
        ("find level", "pyrevit.revit.db.query.find_level"),
        ("delete elements", "pyrevit.revit.db.delete.delete_elements"),
        ("remove elements", "pyrevit.revit.db.delete.delete_elements"),
        ("param value", "pyrevit.revit.db.query.get_param_value"),
        ("set parameter value", "pyrevit.revit.db.update.update_param_value"),
        ("bounding box", "pyrevit.revit.db.query.get_elements_bounding_box"),
        ("how to create a sheet", "pyrevit.revit.db.create.create_sheet"),
        ("list all sheets", "pyrevit.revit.db.query.get_sheets"),
        ("load family", "pyrevit.revit.db.create.load_family"),
        ("load fam", "pyrevit.revit.db.create.load_family"),
        ("family symbol", "pyrevit.revit.db.query.find_family_symbol"),
        ("section box", "pyrevit.revit.db.update.set_section_box"),
        ("pick elements", "pyrevit.revit.selection.pick_elements"),
        ("current selection", "rpw.ui.selection.Selection"),
        ("create room", "pyrevit.revit.db.create.create_room"),
        ("worksets", "pyrevit.revit.db.query.find_workset"),
        ("view by name", "pyrevit.revit.db.query.get_view_by_name"),
        ("create 3d view", "pyrevit.revit.db.create.create_3d_view"),
        ("place family instance", "pyrevit.revit.db.create.place_family_instance"),
        ("new floor", "pyrevit.revit.db.create.create_floor"),
    };

    [Fact]
    public void NaturalLanguageQueriesFindTheirHelperInTheTopFive() {
        var misses = Benchmark
            .Select(entry => (entry.Query, entry.Expected, Top: TopNames(entry.Query)))
            .Where(entry => !entry.Top.Contains(entry.Expected))
            .Select(entry => $"{entry.Query}: {string.Join(", ", entry.Top)}")
            .ToList();

        Assert.Empty(misses);
    }
}
