#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using NUnit.Framework;

using pyRevitLabs.Common;

using PyRevitLoader;

namespace pyRevitAssemblyBuilder.Tests
{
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
        private AssemblyLoadContext _host;

        [SetUp]
        public void CreateDirectory()
        {
            _directory = Path.Combine(Path.GetTempPath(), "pyrevit-isolated-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _host = new AssemblyLoadContext("stand-in host", isCollectible: true);
        }

        [TearDown]
        public void Cleanup()
        {
            IsolatedRoslyn.UseEntries(null);
            _host.Unload();
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        [Test]
        public void ContextName_MatchesTheLoadContext()
        {
            Assert.That(IsolatedRoslyn.ContextName, Is.EqualTo(RoslynLoadContext.ContextName));
        }

        [Test]
        public void ANewerHostAssemblyBreaksAConsumerInTheHostButNotInTheIsolatedContext()
        {
            var older = NewDirectory("older");
            var newer = NewDirectory("newer");
            var consumer = NewDirectory("consumer");
            Compile(older, "Zz4097Api", "4.11.0.0", "public static class Api { public static string Parse(string text) { return \"4.11:\" + text; } }");
            Compile(newer, "Zz4097Api", "4.12.0.0", "public static class Api { public static string Parse(string text, int options) { return \"4.12:\" + text; } }");
            Compile(consumer, "Zz4097Consumer", "1.0.0.0", "public static class Consumer { public static string Run(string text) { return Api.Parse(text); } }", Path.Combine(older, "Zz4097Api.dll"));
            _host.LoadFromAssemblyPath(Path.Combine(newer, "Zz4097Api.dll"));
            var isolated = RoslynLoadContext.Install(_host, new[] { "Zz4097Api" }, new[] { older });
            var inHost = _host.LoadFromAssemblyPath(Path.Combine(consumer, "Zz4097Consumer.dll"));

            var runInHost = IsolatedRoslyn.Bind<Func<string, string>>(inHost, "Consumer", "Run");
            Assert.Throws<MissingMethodException>(() => runInHost("x"));
            var inIsolated = IsolatedRoslyn.CopyIn(isolated, inHost);

            Assert.That(IsolatedRoslyn.Bind<Func<string, string>>(inIsolated, "Consumer", "Run")("x"), Is.EqualTo("4.11:x"));
            Assert.That(AssemblyLoadContext.GetLoadContext(inIsolated), Is.SameAs(isolated));
        }

        [Test]
        public void TheCompileMethodsRunTheCommonCopyAndRoslynInTheIsolatedContext()
        {
            var isolated = RoslynLoadContext.Install(_host, RoslynAssemblyNames.All, new[] { AppContext.BaseDirectory });
            var common = IsolatedRoslyn.CopyIn(isolated, typeof(IsolatedRoslyn).Assembly);
            IsolatedRoslyn.UseEntries(IsolatedRoslyn.EntryPoints.Bind(common));
            var output = Path.Combine(_directory, "extension.dll");

            var succeeded = IsolatedRoslyn.CompileExtensionAssembly("public class Extension { }", "extension", output, new[] { typeof(object).Assembly.Location }, out var errors);

            Assert.That(succeeded, Is.True);
            Assert.That(errors, Is.Empty);
            Assert.That(File.Exists(output), Is.True);
            Assert.That(common, Is.Not.SameAs(typeof(IsolatedRoslyn).Assembly));
            Assert.That(isolated.Assemblies.Select(a => a.GetName().Name), Does.Contain("Microsoft.CodeAnalysis").And.Contain("Microsoft.CodeAnalysis.CSharp"));
            Assert.That(_host.Assemblies.Select(a => a.GetName().Name), Does.Not.Contain("Microsoft.CodeAnalysis"));
        }

        private string NewDirectory(string name)
        {
            var directory = Path.Combine(_directory, name);
            Directory.CreateDirectory(directory);
            return directory;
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
    }
}
#endif
