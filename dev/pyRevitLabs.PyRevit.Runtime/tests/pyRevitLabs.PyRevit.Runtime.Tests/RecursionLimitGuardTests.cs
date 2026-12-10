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
    /// assert the applied limit and never recurse beyond it, so a regression cannot crash the test host.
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
        public void DeepRecursionAfterACappedRequest_RaisesACatchableError() {
            var outcome = Run(
                "import sys\n"
                + "sys.setrecursionlimit(20000)\n"
                + "def f(n):\n"
                + "    if n == 0:\n"
                + "        raise ValueError\n"
                + "    try:\n"
                + "        f(n - 1)\n"
                + "    except ValueError:\n"
                + "        raise\n"
                + "try:\n"
                + "    f(1200)\n"
                + "    result = 'no error'\n"
                + "except RuntimeError:\n"
                + "    result = 'runtime error'");

            Assert.That(outcome, Is.EqualTo("runtime error"));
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
    }
}
