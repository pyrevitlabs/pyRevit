using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using pyRevitLabs.Common;

namespace pyRevitLabs.Common.Tests {
    public static class IsolatedRoslynProbe {
        public static string Echo(string text) {
            return text;
        }
    }

    /// <summary>
    /// Without an isolated Roslyn load context, as in the command line tool,
    /// the compile methods run their code directly in this assembly.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Integration")]
    public class IsolatedRoslynTests {
        private static readonly string[] Framework = { typeof(object).Assembly.Location };
        private string _directory = "";

        [SetUp]
        public void CreateDirectory() {
            _directory = Path.Combine(Path.GetTempPath(), "pyrevit-isolated-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        [TearDown]
        public void DeleteDirectory() {
            Directory.Delete(_directory, recursive: true);
        }

        private string Write(string name, string text) {
            var path = Path.Combine(_directory, name);
            File.WriteAllText(path, text);
            return path;
        }

        [Test]
        public void CompileCSharpToAssembly_LoadsTheCompiledAssembly() {
            var source = Write("hello.cs", "public class Hello { public static int Value { get { return 42; } } }");

            var assembly = IsolatedRoslyn.CompileCSharpToAssembly(new[] { source }, "hello_1.dll", Framework, new[] { "REVIT2026" }, false, out var messages);

            Assert.That(assembly, Is.Not.Null);
            Assert.That(assembly!.GetType("Hello")!.GetProperty("Value")!.GetValue(null), Is.EqualTo(42));
            Assert.That(messages, Has.Some.StartsWith("Define: REVIT2026"));
        }

        [Test]
        public void CompileCSharpToAssembly_LoadsTheDebugSymbols() {
            var source = Write("debug.cs", "public class DebugHello { }");

            var assembly = IsolatedRoslyn.CompileCSharpToAssembly(new[] { source }, "debug_1.dll", Framework, new string[0], true, out _);

            Assert.That(assembly, Is.Not.Null);
        }

        [Test]
        public void CompileCSharpToAssembly_ReturnsNullAndTheDiagnosticsWhenTheSourceIsInvalid() {
            var source = Write("broken.cs", "public class Broken {");

            var assembly = IsolatedRoslyn.CompileCSharpToAssembly(new[] { source }, "broken_1.dll", Framework, new string[0], false, out var messages);

            Assert.That(assembly, Is.Null);
            Assert.That(messages, Has.Some.Contain("error CS"));
        }

        [Test]
        public void CompileVisualBasicToAssembly_LoadsTheCompiledAssembly() {
            var source = Write("hello.vb", "Public Class HelloVb\r\nEnd Class\r\n");

            var assembly = IsolatedRoslyn.CompileVisualBasicToAssembly(
                new[] { source },
                "hellovb_1.dll",
                Framework,
                new[] { new KeyValuePair<string, object>("REVIT2026", null!) },
                false,
                out _);

            Assert.That(assembly, Is.Not.Null);
        }

        [Test]
        public void CompileExtensionAssembly_WritesTheAssemblyAndReportsErrors() {
            var output = Path.Combine(_directory, "extension.dll");

            var succeeded = IsolatedRoslyn.CompileExtensionAssembly("public class Extension { }", "extension", output, Framework, out var errors);
            var failed = IsolatedRoslyn.CompileExtensionAssembly("public class Extension {", "extension", Path.Combine(_directory, "bad.dll"), Framework, out var failures);

            Assert.That(succeeded, Is.True);
            Assert.That(errors, Is.Empty);
            Assert.That(File.Exists(output), Is.True);
            Assert.That(failed, Is.False);
            Assert.That(failures, Has.Some.Contain("error CS"));
        }

        [Test]
        public void Bind_CreatesADelegateForAStaticMethod() {
            var echo = IsolatedRoslyn.Bind<Func<string, string>>(typeof(IsolatedRoslynProbe).Assembly, typeof(IsolatedRoslynProbe).FullName!, "Echo");

            Assert.That(echo("x"), Is.EqualTo("x"));
        }

        [Test]
        public void Bind_NamesTheMissingMethod() {
            var ex = Assert.Throws<MissingMethodException>(
                () => IsolatedRoslyn.Bind<Func<string, string>>(typeof(IsolatedRoslynProbe).Assembly, typeof(IsolatedRoslynProbe).FullName!, "Renamed"));

            Assert.That(ex!.Message, Does.Contain("Renamed"));
        }

        [Test]
        public void HomeAssembly_IsThisAssemblyWithoutAnIsolatedContext() {
            Assert.That(IsolatedRoslyn.HomeAssembly(), Is.SameAs(typeof(IsolatedRoslyn).Assembly));
        }

#if !NETFRAMEWORK
        [Test]
        public void CopyIn_ReturnsTheAssemblyItselfWithoutAContextOrWhenTheContextHoldsIt() {
            var assembly = typeof(IsolatedRoslynProbe).Assembly;
            var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(assembly);

            Assert.That(IsolatedRoslyn.CopyIn(null!, assembly), Is.SameAs(assembly));
            Assert.That(IsolatedRoslyn.CopyIn(context!, assembly), Is.SameAs(assembly));
        }
#endif
    }
}
