using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PyRevitLabs.PyRevit.Runtime.CPython.Tests;

/// <summary>Guards output fallback invariants without loading the Revit-hosted WPF assembly.</summary>
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class ScriptConsoleSourceTests {
    private const string FallbackGate = "if (_renderer.Failure != RendererFailure.None)";

    private static readonly string Source = File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Sources", "ScriptConsole.cs"));

    /// <summary>The first flush must show the window before testing runtime availability.</summary>
    [Fact]
    public void Flush_ShowsWindowBeforeChoosingFallback() {
        var body = CSharpSource.MemberBody(Source, "private void FlushPendingEntries()");
        var ensureReady = body.IndexOf("EnsureDocumentReady();", StringComparison.Ordinal);
        var fallback = body.IndexOf(FallbackGate, StringComparison.Ordinal);
        Assert.True(ensureReady >= 0 && fallback > ensureReady);
    }

    /// <summary>Fallback writes and scrolling remain inside the UI gate with a null guard.</summary>
    [Fact]
    public void Flush_MarshalsFallbackAndReportsUnavailableOutput() {
        var body = CSharpSource.MemberBody(Source, "private void FlushPendingEntries()");
        Assert.Contains("ScriptOutputUi.TryBeginInvoke", body);
        var dispatch = body.IndexOf("ScriptOutputUi.TryBeginInvoke", StringComparison.Ordinal);
        var guard = body.IndexOf("_plainTextOutput == null", StringComparison.Ordinal);
        var append = body.IndexOf("_plainTextOutput.AppendText", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && guard > dispatch && append > guard);
        Assert.True(CSharpSource.IsInBlockOf(body, "if (!ScriptOutputUi.TryBeginInvoke", "_plainTextOutput.AppendText"));
        Assert.True(CSharpSource.IsInBlockOf(body, "if (!ScriptOutputUi.TryBeginInvoke", "_plainTextOutput.ScrollToEnd"));
        Assert.True(CSharpSource.IsInBlockOf(body, "if (_plainTextOutput == null)", "ReportOutputLossOnce();"));
        Assert.Contains("ReportOutputLossOnce();", body[(body.IndexOf("_plainTextOutput.ScrollToEnd", StringComparison.Ordinal))..]);
    }

    /// <summary>Unfreeze releases buffered entries through the normal append path for either renderer.</summary>
    [Fact]
    public void Freeze_PairsWithUnfreezeWithoutRequiringWebView() {
        var freeze = CSharpSource.MemberBody(Source, "public void Freeze()");
        Assert.Contains("_frozen = true;", freeze);
        Assert.DoesNotContain(FallbackGate, freeze);
        var unfreeze = CSharpSource.MemberBody(Source, "public void Unfreeze()");
        const string append = "_pendingHtml.Append(_frozenPendingHtml);";
        Assert.True(CSharpSource.IsInBlockOf(unfreeze, "lock (_pendingLock)", append));
        Assert.True(CSharpSource.IsInBlockOf(unfreeze, "lock (_pendingLock)", "_frozenPendingHtml.Clear();"));
        Assert.True(CSharpSource.IsInBlockOf(unfreeze, "lock (_pendingLock)", "_frozen = false;"));
        Assert.DoesNotContain(FallbackGate, unfreeze);
        var transfer = unfreeze.IndexOf(append, StringComparison.Ordinal);
        var flush = unfreeze.IndexOf("SyncFlushBlocking();", StringComparison.Ordinal);
        Assert.True(transfer >= 0 && flush > transfer);
        Assert.True(CSharpSource.IsInBlockOf(unfreeze, "lock (_pendingLock)", "UpdateInlineWaitAnimation(false);"));
    }

    /// <summary>Freezing starts the wait animation without starting or waiting for the renderer.</summary>
    [Fact]
    public void Freeze_StartsWaitAnimationWithoutWaitingForRenderer() {
        var freeze = CSharpSource.MemberBody(Source, "public void Freeze()");
        Assert.True(CSharpSource.IsInBlockOf(freeze, "lock (_pendingLock)", "UpdateInlineWaitAnimation();"));
        Assert.DoesNotContain("EnsureDocumentReady", freeze);
    }

    /// <summary>Releasing a report disables auto-follow for both WebView2 and plain-text output.</summary>
    [Fact]
    public void Unfreeze_PreservesScrollWhenOutputIsReleased() {
        var unfreeze = CSharpSource.MemberBody(Source, "public void Unfreeze()");
        Assert.True(CSharpSource.IsInBlockOf(unfreeze, "lock (_pendingLock)", "_preserveScrollOnFlush = true;"));
        var flush = CSharpSource.MemberBody(Source, "private void FlushPendingEntries()");
        Assert.Contains("_preserveScrollOnFlush |= preserveScroll;", flush);
        Assert.Contains("BuildInsertEntriesJs(ToJsString(payload), preserveScroll)", flush);
        var flushSyntax = CSharpSyntaxTree.ParseText(Source).GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(node => node.Identifier.ValueText == "FlushPendingEntries");
        var scrollCall = flushSyntax.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single(call => call.Expression.ToString() == "_plainTextOutput.ScrollToEnd");
        var scrollGuard = Assert.IsType<IfStatementSyntax>(
            scrollCall.Ancestors().FirstOrDefault(node => node is IfStatementSyntax));
        Assert.Equal("!preserveScroll", scrollGuard.Condition.ToString());
        Assert.Contains(scrollCall, scrollGuard.Statement.DescendantNodesAndSelf());
    }

    /// <summary>Blocking flush runs on the UI dispatcher so worker threads cannot interleave with queued flushes.</summary>
    [Fact]
    public void SyncFlushBlocking_MarshalsWorkerThreadCallsToUiDispatcher() {
        var body = CSharpSource.MemberBody(Source, "internal void SyncFlushBlocking()");
        var guard = body.IndexOf("!Dispatcher.CheckAccess()", StringComparison.Ordinal);
        var invoke = body.IndexOf("Dispatcher.Invoke(", StringComparison.Ordinal);
        var flush = body.IndexOf("FlushPendingEntries();", StringComparison.Ordinal);
        Assert.True(guard >= 0 && invoke > guard && flush > invoke);
        Assert.True(CSharpSource.IsInBlockOf(body, "!Dispatcher.CheckAccess()", "return;"));
    }

    /// <summary>Generated entry insertion JS only auto-scrolls when preserveScroll is false and the viewport is near the bottom.</summary>
    [Theory]
    [InlineData(true, 100, 600, 0, false)]
    [InlineData(true, 1000, 600, 400, false)]
    [InlineData(false, 100, 600, 0, true)]
    [InlineData(false, 1000, 600, 0, false)]
    [InlineData(false, 1000, 600, 360, true)]
    public void BuildInsertEntriesJs_HonorsPreserveScrollFlagInJavaScript(
        bool preserveScroll,
        int scrollHeight,
        int innerHeight,
        int scrollY,
        bool expectedScroll
    ) {
        var script = BuildInsertEntriesJs.Value(JsonSerializer.Serialize("<p>report</p>"), preserveScroll);
        var waitScript = BuildInlineWaitJs.Value(JsonSerializer.Serialize("Working..."));
        var runner = """
const assert = require("node:assert/strict");
const vm = require("node:vm");
const input = JSON.parse(require("node:fs").readFileSync(0, "utf8"));
const inserted = [];
const scrolls = [];
const elements = {};
const body = {
    scrollHeight: input.scrollHeight,
    insertAdjacentHTML(position, html) { inserted.push([position, html]); },
    appendChild(child) { if (child.id) elements[child.id] = child; return child; }
};
const document = {
    body,
    getElementById: id => elements[id] || null,
    createElement: () => ({})
};
const window = {
    innerHeight: input.innerHeight,
    scrollY: input.scrollY,
    scrollTo(x, y) { scrolls.push([x, y]); }
};
vm.runInNewContext(input.script, { document, window });
assert.deepEqual(inserted, [["beforeend", "<p>report</p>"]]);
assert.deepEqual(scrolls, input.expectedScroll ? [[0, input.scrollHeight]] : []);
scrolls.length = 0;
vm.runInNewContext(input.waitScript, { document, window });
assert.equal(elements.inlnwait.textContent, "Working...");
assert.deepEqual(scrolls, []);
""";
        var payload = JsonSerializer.Serialize(new {
            script,
            waitScript,
            scrollHeight,
            innerHeight,
            scrollY,
            expectedScroll,
        });
        var startInfo = new ProcessStartInfo("node", ["-e", runner]) {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(startInfo);
        Assert.NotNull(process);
        process!.StandardInput.Write(payload);
        process.StandardInput.Close();
        var stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(15000), "node timed out");
        Assert.Equal(0, process.ExitCode);
        Assert.Equal(string.Empty, stderr);
    }

    /// <summary>Inspect the actual JavaScript literals before asserting that the page is preserved.</summary>
    [Theory]
    [InlineData("Freeze")]
    [InlineData("Unfreeze")]
    public void FreezeLifecycle_DoesNotReplaceDocument(string methodName) {
        var method = CSharpSyntaxTree.ParseText(Source).GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(node => node.Identifier.ValueText == methodName);
        Assert.DoesNotContain("innerHTML", method.Body!.ToString());
    }

    /// <summary>Scrolling to the top drains buffered entries without blocking, then posts the scroll to the top.</summary>
    [Fact]
    public void ScrollToTop_DrainsBufferedEntriesWithoutBlockingBeforeScrolling() {
        var body = CSharpSource.MemberBody(Source, "public void ScrollToTop()");
        var drain = body.IndexOf("FlushPendingEntries();", StringComparison.Ordinal);
        var scroll = body.IndexOf("PostScriptWhenReady(", StringComparison.Ordinal);
        Assert.True(drain >= 0 && scroll > drain);
        Assert.DoesNotContain("Blocking", body);

        var declaration = Source.IndexOf("public void ScrollToTop()", StringComparison.Ordinal);
        var end = Source.IndexOf("\n        }", declaration, StringComparison.Ordinal);
        Assert.Contains("PostScriptWhenReady(\"window.scrollTo(0, 0);\");", Source[declaration..end]);
    }

    /// <summary>Queued scripts stay queued until the document is ready, so an early drain cannot drop or reorder them.</summary>
    [Fact]
    public void FlushPendingScripts_KeepsQueueUntilDocumentReady() {
        var body = CSharpSource.MemberBody(Source, "private void FlushPendingScripts()");
        Assert.True(CSharpSource.IsInBlockOf(body, "lock (_pendingLock)", "!_renderer.IsDocumentReady"));
        var guard = body.IndexOf("!_renderer.IsDocumentReady", StringComparison.Ordinal);
        var drain = body.IndexOf("_pendingScripts.Clear();", StringComparison.Ordinal);
        Assert.True(guard >= 0 && drain > guard);
    }

    /// <summary>The scripting entry point flushes the print stream before asking the window to scroll.</summary>
    [Fact]
    public void ScriptOutput_ScrollToTop_FlushesPrintStreamFirst() {
        var output = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sources", "ScriptOutput.cs"));
        var body = CSharpSource.MemberBody(output, "public void scroll_to_top()");
        var flush = body.IndexOf("output_stream.Flush();", StringComparison.Ordinal);
        var scroll = body.IndexOf("window.ScrollToTop();", StringComparison.Ordinal);
        Assert.True(flush >= 0 && scroll > flush);
    }

    /// <summary>Plain-text conversion preserves table columns, rows, block breaks, and entities.</summary>
    /// <param name="html">The rendered HTML fragment.</param>
    /// <param name="expected">The readable plain-text representation.</param>
    [Theory]
    [InlineData("<table><tr><td>a</td><td>b</td></tr></table>", "a\tb")]
    [InlineData("<table><thead><tr><th>Name</th><th>Age</th></tr></thead><tbody><tr><td>Bob</td><td>42</td></tr></tbody></table>", "Name\tAge\nBob\t42\n")]
    [InlineData("<h1>Title</h1><p>A &amp; B<br/>C</p><li>Item</li>", "Title\nA & B\nC\nItem\n")]
    [InlineData("<div>&lt;tag&gt;</div><pre>line 1<br>line 2</pre>", "<tag>\nline 1\nline 2\n")]
    [InlineData("", "")]
    public void ToPlainText_PreservesReadableStructure(string html, string expected) {
        Assert.Equal(expected, ConvertToPlainText.Value(html));
    }

    private static readonly Lazy<Func<string, string>> ConvertToPlainText = new(() =>
        CompileStaticHelper<Func<string, string>>("using System.Text.RegularExpressions;", "ToPlainText"));

    private static readonly Lazy<Func<string, bool, string>> BuildInsertEntriesJs = new(() =>
        CompileStaticHelper<Func<string, bool, string>>(string.Empty, "BuildInsertEntriesJs"));

    private static readonly Lazy<Func<string, string>> BuildInlineWaitJs = new(() =>
        CompileStaticHelper<Func<string, string>>(string.Empty, "BuildInlineWaitJs"));

    private static TDelegate CompileStaticHelper<TDelegate>(string usings, string methodName)
        where TDelegate : Delegate {
        var method = CSharpSyntaxTree.ParseText(Source).GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>().Single(member => member.Identifier.ValueText == methodName);
        var source = usings + " internal static class ScriptConsoleFixture { " + method + " }";
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("ScriptConsoleFixture_" + methodName, [CSharpSyntaxTree.ParseText(source)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var assemblyStream = new MemoryStream();
        var result = compilation.Emit(assemblyStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var compiledMethod = Assembly.Load(assemblyStream.ToArray()).GetType("ScriptConsoleFixture")!
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!;
        return compiledMethod.CreateDelegate<TDelegate>();
    }
}
