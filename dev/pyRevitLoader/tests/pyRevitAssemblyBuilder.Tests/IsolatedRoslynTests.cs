using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using NUnit.Framework;

using pyRevitLabs.Common;

namespace pyRevitAssemblyBuilder.Tests
{
    public static class IsolatedRoslynProbe
    {
        public static void Fail()
        {
            throw new InvalidOperationException("probe");
        }
    }

    /// <summary>
    /// Roslyn consumers run in pyRevit's isolated Roslyn load context, so a
    /// newer Roslyn held by the default load context cannot capture their
    /// references.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Integration")]
    public class IsolatedRoslynTests
    {
        private string _directory;

        [SetUp]
        public void CreateDirectory()
        {
            _directory = Path.Combine(Path.GetTempPath(), "pyrevit-isolated-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        [TearDown]
        public void DeleteDirectory()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private string Write(string name, string text)
        {
            var path = Path.Combine(_directory, name);
            File.WriteAllText(path, text);
            return path;
        }

        private static readonly string[] Framework = { typeof(object).Assembly.Location };

        [Test]
        public void CompileCSharpToAssembly_LoadsTheCompiledAssembly()
        {
            var source = Write("hello.cs", "public class Hello { public static int Value { get { return 42; } } }");

            var assembly = IsolatedRoslyn.CompileCSharpToAssembly(new[] { source }, "hello_1.dll", Framework, new[] { "REVIT2026" }, false, out var messages);

            Assert.That(assembly, Is.Not.Null);
            Assert.That(assembly.GetType("Hello")!.GetProperty("Value")!.GetValue(null), Is.EqualTo(42));
            Assert.That(messages, Has.Some.StartsWith("Define: REVIT2026"));
        }

        [Test]
        public void CompileCSharpToAssembly_LoadsTheDebugSymbols()
        {
            var source = Write("debug.cs", "public class DebugHello { }");

            var assembly = IsolatedRoslyn.CompileCSharpToAssembly(new[] { source }, "debug_1.dll", Framework, new string[0], true, out _);

            Assert.That(assembly, Is.Not.Null);
        }

        [Test]
        public void CompileCSharpToAssembly_ReturnsNullAndTheDiagnosticsWhenTheSourceIsInvalid()
        {
            var source = Write("broken.cs", "public class Broken {");

            var assembly = IsolatedRoslyn.CompileCSharpToAssembly(new[] { source }, "broken_1.dll", Framework, new string[0], false, out var messages);

            Assert.That(assembly, Is.Null);
            Assert.That(messages, Has.Some.Contain("error CS"));
        }

        [Test]
        public void CompileVisualBasicToAssembly_LoadsTheCompiledAssembly()
        {
            var source = Write("hello.vb", "Public Class HelloVb\r\nEnd Class\r\n");

            var assembly = IsolatedRoslyn.CompileVisualBasicToAssembly(
                new[] { source },
                "hellovb_1.dll",
                Framework,
                new[] { new KeyValuePair<string, object>("REVIT2026", null) },
                false,
                out _);

            Assert.That(assembly, Is.Not.Null);
        }

        [Test]
        public void CompileExtensionAssembly_WritesTheAssemblyAndReportsErrors()
        {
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
        public void Call_RethrowsTheOriginalException()
        {
            Assert.Throws<InvalidOperationException>(
                () => IsolatedRoslyn.Call(typeof(IsolatedRoslynProbe).Assembly, typeof(IsolatedRoslynProbe).FullName, "Fail", new object[0]));
        }

#if !NETFRAMEWORK
        [Test]
        public void CopyIn_ReturnsTheAssemblyItselfWithoutAContext()
        {
            var assembly = typeof(IsolatedRoslynProbe).Assembly;

            Assert.That(IsolatedRoslyn.CopyIn(null, assembly), Is.SameAs(assembly));
        }

        [Test]
        public void CopyIn_ReturnsTheAssemblyItselfWhenTheContextHoldsIt()
        {
            var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(IsolatedRoslynProbe).Assembly);

            Assert.That(IsolatedRoslyn.CopyIn(context, typeof(IsolatedRoslynProbe).Assembly), Is.SameAs(typeof(IsolatedRoslynProbe).Assembly));
        }

        [Test]
        public void ContextName_MatchesTheLoadContext()
        {
            Assert.That(IsolatedRoslyn.ContextName, Is.EqualTo(PyRevitLoader.RoslynLoadContext.ContextName));
        }

        [Test]
        public void ANewerHostAssemblyBreaksAConsumerInTheHostButNotInTheIsolatedContext()
        {
            var older = Path.Combine(_directory, "older");
            var newer = Path.Combine(_directory, "newer");
            var consumer = Path.Combine(_directory, "consumer");
            Directory.CreateDirectory(older);
            Directory.CreateDirectory(newer);
            Directory.CreateDirectory(consumer);
            Compile(older, "Zz4097Api", "4.11.0.0", "public static class Api { public static string Parse(string text) { return \"4.11:\" + text; } }");
            Compile(newer, "Zz4097Api", "4.12.0.0", "public static class Api { public static string Parse(string text, int options) { return \"4.12:\" + text; } }");
            Compile(consumer, "Zz4097Consumer", "1.0.0.0", "public static class Consumer { public static string Run(string text) { return Api.Parse(text); } }", Path.Combine(older, "Zz4097Api.dll"));
            var host = new System.Runtime.Loader.AssemblyLoadContext("stand-in host", isCollectible: true);
            host.LoadFromAssemblyPath(Path.Combine(newer, "Zz4097Api.dll"));
            var isolated = PyRevitLoader.RoslynLoadContext.Install(host, new[] { "Zz4097Api" }, new[] { older });
            var inHost = host.LoadFromAssemblyPath(Path.Combine(consumer, "Zz4097Consumer.dll"));

            Assert.Throws<MissingMethodException>(() => IsolatedRoslyn.Call(inHost, "Consumer", "Run", new object[] { "x" }));
            var inIsolated = IsolatedRoslyn.CopyIn(isolated, inHost);

            Assert.That(IsolatedRoslyn.Call(inIsolated, "Consumer", "Run", new object[] { "x" }), Is.EqualTo("4.11:x"));
            Assert.That(System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(inIsolated), Is.SameAs(isolated));
            host.Unload();
        }

        private static void Compile(string directory, string name, string version, string source, string referencePath = null)
        {
            var references = new List<MetadataReference> { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) };
            if (referencePath != null)
                references.Add(MetadataReference.CreateFromFile(referencePath));
            var compilation = CSharpCompilation.Create(
                name,
                new[] { CSharpSyntaxTree.ParseText("[assembly: System.Reflection.AssemblyVersion(\"" + version + "\")] " + source) },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.That(compilation.Emit(Path.Combine(directory, name + ".dll")).Success, Is.True);
        }
#endif
    }
}
