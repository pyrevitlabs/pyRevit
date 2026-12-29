using System;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using PyRevitLabs.PyRevit.Renderer;
using PyRevitLabs.PyRevit.Runtime;
using pyRevitLabs.PyRevit.Runtime.Shared;

namespace PyRevitLabs.PyRevit.Renderer.Tests {
    /// <summary>Executes runtime output script builders against an isolated WebView2 document for PR #4300.</summary>
    [TestClass]
    [TestCategory("HostFree")]
    [TestCategory("Integration")]
    [TestCategory("Regression")]
    public class ScriptConsoleScriptsTests {
        private sealed record ViewportState(double InnerHeight, double ScrollHeight, double ScrollY, int ElementCount, string TextContent);

        /// <summary>Entry insertion preserves scroll position when requested and follows bottom only near the bottom otherwise.</summary>
        [TestMethod]
        public void BuildInsertEntriesJs_HonorsPreserveScrollFlagInWebView2() {
            WithReadyRenderer(renderer => {
                var preserveOnShort = ResetViewport(renderer, string.Empty, 0);
                renderer.EvalScript(ScriptConsoleScripts.BuildInsertEntriesJs(
                    JsonSerializer.Serialize("<div id='entry' style='height:2000px'>report</div>"),
                    preserveScroll: true));
                var afterPreserveOnShort = ReadViewportState(renderer, "entry");
                Assert.IsTrue(afterPreserveOnShort.ScrollHeight > preserveOnShort.InnerHeight);
                Assert.AreEqual(0d, afterPreserveOnShort.ScrollY, 1d);
                Assert.AreEqual(1, afterPreserveOnShort.ElementCount);
                Assert.AreEqual("report", afterPreserveOnShort.TextContent);

                ResetViewport(renderer, string.Empty, 0);
                renderer.EvalScript(ScriptConsoleScripts.BuildInsertEntriesJs(
                    JsonSerializer.Serialize("<div id='entry' style='height:2000px'>live</div>"),
                    preserveScroll: false));
                var afterLiveOnShort = ReadViewportState(renderer, "entry");
                Assert.IsTrue(afterLiveOnShort.ScrollY > 1000d,
                    $"Expected auto-follow toward bottom on initial live output, got scrollY={afterLiveOnShort.ScrollY}.");

                var scrolledUp = ResetViewport(renderer, "<div style='height:2000px'>prior</div>", 100);
                renderer.EvalScript(ScriptConsoleScripts.BuildInsertEntriesJs(
                    JsonSerializer.Serialize("<div id='entry' style='height:600px'>more</div>"),
                    preserveScroll: false));
                var afterLiveScrolledUp = ReadViewportState(renderer, "entry");
                Assert.AreEqual(scrolledUp.ScrollY, afterLiveScrolledUp.ScrollY, 1d);

                var nearBottomLive = ResetViewport(renderer, "<div style='height:2000px'>prior</div>", 2000);
                renderer.EvalScript(ScriptConsoleScripts.BuildInsertEntriesJs(
                    JsonSerializer.Serialize("<div id='entry' style='height:600px'>tail</div>"),
                    preserveScroll: false));
                var afterNearBottomLive = ReadViewportState(renderer, "entry");
                Assert.IsTrue(afterNearBottomLive.ScrollY > nearBottomLive.ScrollY + 400d,
                    $"Expected auto-follow from bottom ({nearBottomLive.ScrollY} -> {afterNearBottomLive.ScrollY}).");

                var nearBottomPreserve = ResetViewport(renderer, "<div style='height:2000px'>prior</div>", 1690);
                renderer.EvalScript(ScriptConsoleScripts.BuildInsertEntriesJs(
                    JsonSerializer.Serialize("<div id='entry' style='height:600px'>frozen</div>"),
                    preserveScroll: true));
                var afterNearBottomPreserve = ReadViewportState(renderer, "entry");
                Assert.AreEqual(nearBottomPreserve.ScrollY, afterNearBottomPreserve.ScrollY, 1d);
            });
        }

        /// <summary>Inline wait status creates and reuses a single banner without scrolling the viewport.</summary>
        [TestMethod]
        public void BuildInlineWaitJs_UpdatesWaitBannerWithoutScrollingInWebView2() {
            WithReadyRenderer(renderer => {
                var initial = ResetViewport(renderer, "<div style='height:2000px'>report</div>", 120);

                renderer.EvalScript(ScriptConsoleScripts.BuildInlineWaitJs(JsonSerializer.Serialize("Working...")));
                var first = ReadViewportState(renderer, "inlnwait");
                Assert.AreEqual(1, first.ElementCount);
                Assert.AreEqual("Working...", first.TextContent);
                Assert.AreEqual(initial.ScrollY, first.ScrollY, 1d);

                renderer.EvalScript(ScriptConsoleScripts.BuildInlineWaitJs(JsonSerializer.Serialize("Almost done...")));
                var updated = ReadViewportState(renderer, "inlnwait");
                Assert.AreEqual(1, updated.ElementCount);
                Assert.AreEqual("Almost done...", updated.TextContent);
                Assert.AreEqual(initial.ScrollY, updated.ScrollY, 1d);
            });
        }

        /// <summary>Visibility, progress, HTML injection, and script-element helpers manipulate live DOM nodes in WebView2.</summary>
        [TestMethod]
        public void BuildDomAndScriptInjectionHelpers_ExecuteInWebView2() {
            WithReadyRenderer(renderer => {
                ResetViewport(renderer, "<div id='toggle'>visible</div>", 0);

                renderer.EvalScript(ScriptConsoleScripts.BuildSetElementDisplayJs(JsonSerializer.Serialize("toggle"), "'none'"));
                Assert.AreEqual("\"none\"", renderer.EvalScript("document.getElementById('toggle').style.display"));
                renderer.EvalScript(ScriptConsoleScripts.BuildSetElementDisplayJs(JsonSerializer.Serialize("toggle"), "''"));
                Assert.AreEqual("\"\"", renderer.EvalScript("document.getElementById('toggle').style.display"));
                renderer.EvalScript(ScriptConsoleScripts.BuildSetElementDisplayJs(JsonSerializer.Serialize("missing"), "'none'"));

                renderer.EvalScript(ScriptConsoleScripts.BuildUpdateProgressJs(JsonSerializer.Serialize("42%")));
                Assert.AreEqual("\"42%\"", renderer.EvalScript("document.getElementById('pbar').style.width"));
                renderer.EvalScript(ScriptConsoleScripts.BuildUpdateProgressJs(JsonSerializer.Serialize("85%")));
                Assert.AreEqual("\"85%\"", renderer.EvalScript("document.getElementById('pbar').style.width"));
                Assert.AreEqual("1", renderer.EvalScript("document.querySelectorAll('#pbarcontainer').length"));

                renderer.EvalScript(ScriptConsoleScripts.BuildInjectHtmlJs(
                    JsonSerializer.Serialize("<meta id='head-meta' name='probe' content='1'>"),
                    JsonSerializer.Serialize("head")));
                renderer.EvalScript(ScriptConsoleScripts.BuildInjectHtmlJs(
                    JsonSerializer.Serialize("<span id='body-span'>ok</span>"),
                    JsonSerializer.Serialize("body")));
                Assert.AreEqual("\"HEAD\"", renderer.EvalScript("document.getElementById('head-meta').parentElement.tagName"));
                Assert.AreEqual("\"BODY\"", renderer.EvalScript("document.getElementById('body-span').parentElement.tagName"));

                renderer.EvalScript(ScriptConsoleScripts.BuildInjectScriptElementJs(
                    JsonSerializer.Serialize("window.__headProbe = 11;"),
                    JsonSerializer.Serialize(new { kind = "unit" }),
                    JsonSerializer.Serialize("head")));
                renderer.EvalScript(ScriptConsoleScripts.BuildInjectScriptElementJs(
                    JsonSerializer.Serialize("window.__bodyProbe = 22;"),
                    "{}",
                    JsonSerializer.Serialize("body")));
                Assert.AreEqual("11", renderer.EvalScript("window.__headProbe"));
                Assert.AreEqual("\"unit\"", renderer.EvalScript("document.head.querySelector('script[kind]').getAttribute('kind')"));
                Assert.AreEqual("22", renderer.EvalScript("window.__bodyProbe"));
            });
        }

        private static void WithReadyRenderer(Action<IScriptRenderer> body) {
            StaTestRunner.Run(() => {
                using (var fixture = IsolatedRendererFixture.Create()) {
                    var context = new WebView2LoadContext(fixture.IsolatedDirectory);
                    var window = new Window {
                        Width = 400,
                        Height = 300,
                        ShowInTaskbar = false,
                        WindowStyle = WindowStyle.None,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -10000,
                        Top = -10000,
                    };

                    try {
                        using (var renderer = ScriptRendererProvider.CreateIsolated(
                            context, fixture.IsolatedDirectory, Dispatcher.CurrentDispatcher)) {
                            window.Content = renderer.Control;
                            window.Show();

                            renderer.EnsureReady(() => "about:blank");
                            renderer.WaitUntilReady(60000);

                            if (renderer.Failure == RendererFailure.RuntimeMissing) {
                                Assert.Inconclusive(
                                    "The WebView2 Evergreen runtime is not installed on this machine.");
                            }

                            Assert.IsFalse(
                                renderer.InitializationFailed,
                                "The renderer must initialize when the WebView2 runtime is installed.");
                            Assert.AreEqual(RendererFailure.None, renderer.Failure);

                            body(renderer);
                        }
                    }
                    finally {
                        window.Close();
                    }
                }
            });
        }

        private static ViewportState ResetViewport(IScriptRenderer renderer, string bodyHtml, int targetScrollY) {
            var script = "(function(html,y){"
                + "document.body.style.margin='0';"
                + "window.scrollTo(0,0);"
                + "document.body.innerHTML=html;"
                + "document.body.offsetHeight;"
                + "window.scrollTo(0,y);"
                + "document.body.offsetHeight;"
                + "return {"
                + "InnerHeight:window.innerHeight,"
                + "ScrollHeight:document.body.scrollHeight,"
                + "ScrollY:window.scrollY,"
                + "ElementCount:0,"
                + "TextContent:''};})("
                + JsonSerializer.Serialize(bodyHtml) + ","
                + targetScrollY + ")";
            return ParseViewportState(renderer.EvalScript(script));
        }

        private static ViewportState ReadViewportState(IScriptRenderer renderer, string elementId) {
            var script = "(function(id){"
                + "var matches=document.querySelectorAll('#'+id);"
                + "return {"
                + "InnerHeight:window.innerHeight,"
                + "ScrollHeight:document.body.scrollHeight,"
                + "ScrollY:window.scrollY,"
                + "ElementCount:matches.length,"
                + "TextContent:matches.length?matches[matches.length-1].textContent:''};})("
                + JsonSerializer.Serialize(elementId) + ")";
            return ParseViewportState(renderer.EvalScript(script));
        }

        private static ViewportState ParseViewportState(string json) {
            var state = JsonSerializer.Deserialize<ViewportState>(json);
            Assert.IsNotNull(state, $"Unexpected EvalScript payload: {json}");
            return state;
        }
    }
}
