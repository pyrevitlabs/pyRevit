using Microsoft.VisualStudio.TestTools.UnitTesting;

using PyRevitLabs.PyRevit.Runtime;

namespace PyRevitLabs.PyRevit.Renderer.Tests {
    /// <summary>What a replacement output view is written back from, issue #4420.</summary>
    [TestClass]
    [TestCategory("HostFree")]
    [TestCategory("Unit")]
    [TestCategory("Regression")]
    public class OutputPageHistoryTests {
        /// <summary>Repeated output is real output, so equal scripts are all kept.</summary>
        [TestMethod]
        public void Snapshot_KeepsScriptsInRecordingOrder() {
            var history = new OutputPageHistory();
            history.Record("first");
            history.Record("second");
            history.Record("first");

            CollectionAssert.AreEqual(new[] { "first", "second", "first" }, history.Snapshot());
        }

        /// <summary>
        /// The first script for a state may create its element, so it keeps its place; of the
        /// later ones only the last decides what the page shows.
        /// </summary>
        [TestMethod]
        public void Snapshot_KeepsFirstAndLatestScriptPerState() {
            var history = new OutputPageHistory();
            history.Record("bar 10", "progress");
            history.Record("text");
            history.Record("bar 20", "progress");
            history.Record("show", "display");
            history.Record("bar 30", "progress");
            history.Record("hide", "display");

            CollectionAssert.AreEqual(
                new[] { "bar 10", "text", "show", "bar 30", "hide" },
                history.Snapshot());
        }

        /// <summary>
        /// A cancelled navigation leaves the page on screen, so its history must survive.
        /// </summary>
        [TestMethod]
        [DataRow("https://example.com")]
        [DataRow("http://example.com")]
        [DataRow("revit://show?id=1")]
        [DataRow("mailto:someone@example.com")]
        public void Navigated_KeepsHistoryWhenTheNavigationIsCancelled(string url) {
            var history = new OutputPageHistory();
            history.Record("report");
            history.Navigated(url);

            CollectionAssert.AreEqual(new[] { "report" }, history.Snapshot());
            Assert.IsNull(history.PageUrl);
        }

        /// <summary>Output printed into the page that was left must not follow to the new one.</summary>
        [TestMethod]
        [DataRow("file:///C:/page.html")]
        [DataRow("http://localhost:8080/page")]
        [DataRow("about:blank")]
        public void Navigated_StartsOverOnAPageThatLoadsInTheWindow(string url) {
            var history = new OutputPageHistory();
            history.Record("report");
            history.Navigated(url);

            Assert.AreEqual(0, history.Snapshot().Length);
            Assert.AreEqual(url, history.PageUrl);
        }

        /// <summary>A state remembered across a clear would drop the script creating its element.</summary>
        [TestMethod]
        public void Clear_ForgetsStatesAlongWithScripts() {
            var history = new OutputPageHistory();
            history.Record("bar 10", "progress");
            history.Record("bar 20", "progress");
            history.Clear();
            history.Record("bar 30", "progress");
            history.Record("bar 40", "progress");

            CollectionAssert.AreEqual(new[] { "bar 30", "bar 40" }, history.Snapshot());
        }
    }
}
