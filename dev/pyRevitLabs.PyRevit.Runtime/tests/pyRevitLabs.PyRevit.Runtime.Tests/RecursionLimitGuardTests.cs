using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using IronPython.Hosting;
using Microsoft.Scripting.Hosting;

using PyRevitLoader;

namespace pyRevitLabs.PyRevit.Runtime.Tests {
    /// <summary>
    /// A script cannot raise <c>sys.setrecursionlimit</c> past <see cref="RecursionLimitGuard.MaxRecursionLimit"/>:
    /// a higher limit lets deep handler-dense recursion overflow Revit's 1 MB UI-thread stack. The tests
    /// assert the applied limit and run no recursion, so a regression cannot crash the test host. They run
    /// on the IronPython 3.4.2 engine only.
    /// </summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Unit")]
    public class RecursionLimitGuardTests {
        private ScriptEngine _engine = null!;
        private RecursionLimitGuard _guard = null!;
        private MemoryStream _errors = null!;

        [SetUp]
        public void SetUp() {
            var flags = new Dictionary<string, object> { ["RecursionLimit"] = RecursionLimitGuard.MaxRecursionLimit };
            _engine = Python.CreateEngine(flags);
            _errors = new MemoryStream();
            _engine.Runtime.IO.SetErrorOutput(_errors, new UTF8Encoding(false));
            _guard = RecursionLimitGuard.Install(_engine);
        }

        [TearDown]
        public void TearDown() {
            _engine.Runtime.Shutdown();
        }

        [Test]
        public void SetRecursionLimit_AboveTheMaximum_AppliesTheMaximum() {
            var applied = Run("import sys\nsys.setrecursionlimit(20000)\nresult = sys.getrecursionlimit()");

            Assert.That(applied, Is.EqualTo(RecursionLimitGuard.MaxRecursionLimit));
        }

        [Test]
        public void SetRecursionLimit_BelowTheMaximum_PassesThroughWithoutWarning() {
            var applied = Run("import sys\nsys.setrecursionlimit(500)\nresult = sys.getrecursionlimit()");

            Assert.That(applied, Is.EqualTo(500));
            Assert.That(Warnings(), Is.Empty);
        }

        [Test]
        public void SetRecursionLimit_AboveTheMaximumRepeatedly_WarnsOncePerRun() {
            Run("import sys\nsys.setrecursionlimit(20000)\nsys.setrecursionlimit(5000)\nresult = 0");

            Assert.That(Warnings(), Has.Length.EqualTo(1));
            Assert.That(Warnings()[0], Does.Contain("20000").And.Contain("1000"));

            _guard.Reset();
            Run("import sys\nsys.setrecursionlimit(20000)\nresult = 0");

            Assert.That(Warnings(), Has.Length.EqualTo(2));
        }

        [Test]
        public void SetRecursionLimit_ImportedWithFromSys_IsCapped() {
            var applied = Run("from sys import setrecursionlimit, getrecursionlimit\nsetrecursionlimit(20000)\nresult = getrecursionlimit()");

            Assert.That(applied, Is.EqualTo(RecursionLimitGuard.MaxRecursionLimit));
        }

        [Test]
        public void SetRecursionLimit_ReachedThroughDunderImport_IsCapped() {
            var applied = Run("s = __import__('sys')\ns.setrecursionlimit(20000)\nresult = s.getrecursionlimit()");

            Assert.That(applied, Is.EqualTo(RecursionLimitGuard.MaxRecursionLimit));
        }

        [Test]
        public void SetRecursionLimit_KeywordCallBelowTheMaximum_PassesThrough() {
            var applied = Run("import sys\nsys.setrecursionlimit(limit=500)\nresult = sys.getrecursionlimit()");

            Assert.That(applied, Is.EqualTo(500));
        }

        [Test]
        public void SetRecursionLimit_KeywordCallAboveTheMaximum_IsCapped() {
            var applied = Run("import sys\nsys.setrecursionlimit(limit=20000)\nresult = sys.getrecursionlimit()");

            Assert.That(applied, Is.EqualTo(RecursionLimitGuard.MaxRecursionLimit));
        }

        [Test]
        public void Reset_ByEngine_AllowsTheNextWarning() {
            Run("import sys\nsys.setrecursionlimit(20000)\nresult = 0");
            RecursionLimitGuard.Reset(_engine);
            Run("import sys\nsys.setrecursionlimit(20000)\nresult = 0");

            Assert.That(Warnings(), Has.Length.EqualTo(2));
        }

        [Test]
        public void SetRecursionLimit_AboveTheMaximum_WritesTheWarningToSysStderr() {
            var written = Run<string>(
                "import sys\n"
                + "class Sink:\n"
                + "    text = ''\n"
                + "    def write(self, value):\n"
                + "        self.text += value\n"
                + "sink = Sink()\n"
                + "sys.stderr = sink\n"
                + "sys.setrecursionlimit(20000)\n"
                + "result = sink.text");

            Assert.That(written, Does.Contain("20000").And.Contain("1000"));
            Assert.That(Warnings(), Is.Empty);
        }

        [Test]
        public void SetRecursionLimit_AboveTheMaximumWithAFailingStderr_StillCapsAndWarns() {
            var applied = Run(
                "import sys\n"
                + "class Broken:\n"
                + "    def write(self, value):\n"
                + "        raise LookupError('unknown encoding: codepage___0')\n"
                + "sys.stderr = Broken()\n"
                + "sys.setrecursionlimit(20000)\n"
                + "result = sys.getrecursionlimit()");

            Assert.That(applied, Is.EqualTo(RecursionLimitGuard.MaxRecursionLimit));
            Assert.That(Warnings(), Has.Length.EqualTo(1));
        }

        [Test]
        public void SetRecursionLimit_WhenEveryWarningWriteFails_StillCapsWithoutRaising() {
            _engine.Runtime.IO.SetErrorOutput(new ThrowingStream(), new UTF8Encoding(false));
            var broken = "import sys\nclass Broken:\n    def write(self, value):\n        raise LookupError('broken')\n";

            var applied = Run(broken + "sys.stderr = Broken()\nsys.setrecursionlimit(20000)\nresult = sys.getrecursionlimit()");
            _guard.Reset();
            var written = Run<string>(
                "import sys\n"
                + "class Sink:\n"
                + "    text = ''\n"
                + "    def write(self, value):\n"
                + "        self.text += value\n"
                + "sink = Sink()\n"
                + "sys.stderr = sink\n"
                + "sys.setrecursionlimit(20000)\n"
                + "result = sink.text");

            Assert.That(applied, Is.EqualTo(RecursionLimitGuard.MaxRecursionLimit));
            Assert.That(written, Does.Contain("20000"));
        }

        [Test]
        public void SetRecursionLimit_Negative_RaisesLikeTheOriginal() {
            var outcome = Run("import sys\ntry:\n    sys.setrecursionlimit(-5)\n    result = 'no error'\nexcept ValueError:\n    result = 'value error'");

            Assert.That(outcome, Is.EqualTo("value error"));
            Assert.That(Warnings(), Is.Empty);
        }

        [Test]
        public void SetRecursionLimit_FloatOnIronPython3_RaisesTypeErrorLikeTheOriginal() {
            var outcome = Run("import sys\ntry:\n    sys.setrecursionlimit(5.5)\n    result = 'no error'\nexcept TypeError:\n    result = 'type error'");

            Assert.That(outcome, Is.EqualTo("type error"));
        }

        [Test]
        public void SetRecursionLimit_OnAnEngineCreatedWithoutTheFlag_IsCapped() {
            _engine.Runtime.Shutdown();
            _engine = Python.CreateEngine();
            _errors = new MemoryStream();
            _engine.Runtime.IO.SetErrorOutput(_errors, new UTF8Encoding(false));
            RecursionLimitGuard.Install(_engine);

            var applied = Run("import sys\nsys.setrecursionlimit(20000)\nresult = sys.getrecursionlimit()");

            Assert.That(applied, Is.EqualTo(RecursionLimitGuard.MaxRecursionLimit));
        }

        private T Run<T>(string source) {
            var scope = _engine.CreateScope();
            _engine.Execute(source, scope);
            return scope.GetVariable<T>("result");
        }

        private object Run(string source) => Run<object>(source);

        private string[] Warnings() {
            _engine.Runtime.IO.ErrorWriter.Flush();
            return Encoding.UTF8.GetString(_errors.ToArray())
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private sealed class ThrowingStream : MemoryStream {
            public override void Write(byte[] buffer, int offset, int count) => throw new IOException("log failed");

            public override void Flush() => throw new IOException("log failed");
        }
    }
}
