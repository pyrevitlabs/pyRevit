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

using PyRevitLoader;

namespace pyRevitAssemblyBuilder.Tests
{
    /// <summary>
    /// Roslyn stays out of the host process default load context, so an add-in
    /// that needs a newer Roslyn can still load it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Integration")]
    public class RoslynLoadContextTests
    {
        private const string StandInName = "Zz4097Isolated";

        private sealed class StandInHost : AssemblyLoadContext
        {
            public StandInHost() : base("stand-in host", isCollectible: true)
            {
            }
        }

        private string _isolatedDirectory;

        [SetUp]
        public void CreateIsolatedDirectory()
        {
            _isolatedDirectory = CompileStandIn("4.11.0.0");
        }

        private static string CompileStandIn(string version, string assemblyName = StandInName)
        {
            var directory = NewDirectory();
            Compile(directory, assemblyName, version, "public class Marker { }");
            return directory;
        }

        private static string NewDirectory()
        {
            var directory = Path.Combine(Path.GetTempPath(), "pyrevit-roslyn-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return directory;
        }

        private static void Compile(string directory, string assemblyName, string version, string source, string referencePath = null)
        {
            var references = new List<MetadataReference> { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) };
            if (referencePath != null)
                references.Add(MetadataReference.CreateFromFile(referencePath));
            var compilation = CSharpCompilation.Create(
                assemblyName,
                new[] { CSharpSyntaxTree.ParseText("[assembly: System.Reflection.AssemblyVersion(\"" + version + "\")] " + source) },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var result = compilation.Emit(Path.Combine(directory, assemblyName + ".dll"));
            Assert.That(result.Success, Is.True);
        }

        [TearDown]
        public void DeleteIsolatedDirectory()
        {
            try
            {
                Directory.Delete(_isolatedDirectory, recursive: true);
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private RoslynLoadContext InstallOn(AssemblyLoadContext host)
        {
            return RoslynLoadContext.Install(host, new[] { StandInName }, new[] { _isolatedDirectory });
        }

        [Test]
        public void Install_ServesAnAssemblyTheHostCannotBindFromTheIsolatedContext()
        {
            var host = new StandInHost();
            var context = InstallOn(host);

            var assembly = host.LoadFromAssemblyName(new AssemblyName(StandInName) { Version = new Version(4, 11, 0, 0) });

            Assert.That(AssemblyLoadContext.GetLoadContext(assembly), Is.SameAs(context));
            Assert.That(AssemblyLoadContext.GetLoadContext(assembly)!.Name, Is.EqualTo(RoslynLoadContext.ContextName));
            host.Unload();
        }

        [Test]
        public void Install_ServesARequestWithoutAVersion()
        {
            var host = new StandInHost();
            var context = InstallOn(host);

            Assert.That(context.Resolve(new AssemblyName(StandInName)), Is.Not.Null);
            host.Unload();
        }

        [Test]
        public void Install_LeavesAHigherVersionRequestUnanswered()
        {
            var host = new StandInHost();
            var context = InstallOn(host);

            Assert.That(context.Resolve(new AssemblyName(StandInName) { Version = new Version(4, 12, 0, 0) }), Is.Null);
            Assert.Throws<FileNotFoundException>(
                () => host.LoadFromAssemblyName(new AssemblyName(StandInName) { Version = new Version(4, 12, 0, 0) }));
            host.Unload();
        }

        [Test]
        public void Install_ReturnsTheHostAssemblyWhenItHoldsTheSameVersion()
        {
            var host = new StandInHost();
            var hostAssembly = host.LoadFromAssemblyPath(Path.Combine(CompileStandIn("4.11.0.0"), StandInName + ".dll"));
            var context = InstallOn(host);

            var resolved = context.Resolve(new AssemblyName(StandInName) { Version = new Version(4, 11, 0, 0) });

            Assert.That(resolved, Is.SameAs(hostAssembly));
            Assert.That(AssemblyLoadContext.GetLoadContext(resolved), Is.SameAs(host));
            host.Unload();
        }

        [Test]
        public void Install_ServesItsOwnCopyWhenTheHostHoldsAnOlderVersion()
        {
            var host = new StandInHost();
            host.LoadFromAssemblyPath(Path.Combine(CompileStandIn("4.10.0.0"), StandInName + ".dll"));
            var context = InstallOn(host);

            var resolved = context.Resolve(new AssemblyName(StandInName) { Version = new Version(4, 11, 0, 0) });

            Assert.That(AssemblyLoadContext.GetLoadContext(resolved), Is.SameAs(context));
            host.Unload();
        }

        [Test]
        public void Install_ServesItsOwnCopyEvenWhenTheHostHoldsANewerVersion()
        {
            var host = new StandInHost();
            var hostAssembly = host.LoadFromAssemblyPath(Path.Combine(CompileStandIn("4.12.0.0"), StandInName + ".dll"));
            var context = InstallOn(host);

            var resolved = context.Resolve(new AssemblyName(StandInName) { Version = new Version(4, 11, 0, 0) });

            Assert.That(resolved, Is.Not.SameAs(hostAssembly));
            Assert.That(AssemblyLoadContext.GetLoadContext(resolved), Is.SameAs(context));
            Assert.That(resolved.GetName().Version, Is.EqualTo(new Version(4, 11, 0, 0)));
            host.Unload();
        }

        [Test]
        public void Install_IgnoresHostAssembliesWithAnotherName()
        {
            var host = new StandInHost();
            host.LoadFromAssemblyPath(Path.Combine(CompileStandIn("4.11.0.0", "Zz4097Other"), "Zz4097Other.dll"));
            var context = InstallOn(host);

            var resolved = context.Resolve(new AssemblyName(StandInName));

            Assert.That(AssemblyLoadContext.GetLoadContext(resolved), Is.SameAs(context));
            host.Unload();
        }

        [Test]
        public void Install_SkipsEmptyDirectoriesAndServesTheSameAssemblyTwice()
        {
            var host = new StandInHost();
            var context = RoslynLoadContext.Install(host, new[] { StandInName }, new string[] { null, "", _isolatedDirectory });

            var first = context.Resolve(new AssemblyName(StandInName));
            var second = context.Resolve(new AssemblyName(StandInName));

            Assert.That(first, Is.Not.Null);
            Assert.That(second, Is.SameAs(first));
            host.Unload();
        }

        [Test]
        public void Install_AnswersNullWhenTheFileCannotBeLoaded()
        {
            var corruptDirectory = Path.Combine(Path.GetTempPath(), "pyrevit-roslyn-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(corruptDirectory);
            File.WriteAllText(Path.Combine(corruptDirectory, StandInName + ".dll"), "not an assembly");
            var host = new StandInHost();
            var context = RoslynLoadContext.Install(host, new[] { StandInName }, new[] { corruptDirectory });

            Assert.That(context.Resolve(new AssemblyName(StandInName)), Is.Null);
            host.Unload();
            Directory.Delete(corruptDirectory, recursive: true);
        }

        [Test]
        public void Install_ReturnsTheSameProcessWideContextEveryTime()
        {
            Assert.That(
                RoslynLoadContext.Install(AppContext.BaseDirectory),
                Is.SameAs(RoslynLoadContext.Install("elsewhere")));
        }

        [Test]
        public void BindAll_ResolvesEveryAssemblyBeforeANewerOneReachesTheHost()
        {
            var directory = NewDirectory();
            Compile(directory, "Zz4097Core", "4.11.0.0", "public class CoreType { }");
            Compile(directory, "Zz4097Dependent", "4.11.0.0", "public static class Dependent { public static object Make() { return new CoreType(); } }", Path.Combine(directory, "Zz4097Core.dll"));
            var host = new StandInHost();
            var context = RoslynLoadContext.Install(host, new[] { "Zz4097Core", "Zz4097Dependent" }, new[] { directory });

            context.BindAll();
            host.LoadFromAssemblyPath(Path.Combine(CompileStandIn("4.12.0.0", "Zz4097Core"), "Zz4097Core.dll"));

            var core = context.Assemblies.Single(a => a.GetName().Name == "Zz4097Core");
            var dependent = context.Assemblies.Single(a => a.GetName().Name == "Zz4097Dependent");
            Assert.That(core.GetName().Version, Is.EqualTo(new Version(4, 11, 0, 0)));
            Assert.That(dependent.GetType("Dependent")!.GetMethod("Make")!.Invoke(null, null)!.GetType().Assembly, Is.SameAs(core));
            host.Unload();
        }

        [Test]
        public void BindAll_DoesNotThrowWhenAnAssemblyIsMissing()
        {
            var host = new StandInHost();
            var context = RoslynLoadContext.Install(host, new[] { StandInName }, new[] { NewDirectory() });

            Assert.DoesNotThrow(() => context.BindAll());
            host.Unload();
        }

        [Test]
        public void Install_LeavesOtherNamesUnanswered()
        {
            var host = new StandInHost();
            var context = InstallOn(host);

            Assert.That(context.Resolve(new AssemblyName("System.Collections.Immutable")), Is.Null);
            Assert.That(context.Resolve(new AssemblyName("Microsoft.CodeAnalysis")), Is.Null);
            host.Unload();
        }

        [Test]
        public void Install_AnswersNullWhenTheFileIsMissing()
        {
            var host = new StandInHost();
            File.Delete(Path.Combine(_isolatedDirectory, StandInName + ".dll"));
            var context = InstallOn(host);

            Assert.That(context.Resolve(new AssemblyName(StandInName)), Is.Null);
            host.Unload();
        }

        [Test]
        public void Install_BindsToTheSameVersionRoslynTheDefaultContextAlreadyHolds()
        {
            var context = RoslynLoadContext.Install(AppContext.BaseDirectory);

            var assembly = context.LoadFromAssemblyName(new AssemblyName("Microsoft.CodeAnalysis"));

            Assert.That(AssemblyLoadContext.GetLoadContext(assembly), Is.SameAs(AssemblyLoadContext.Default));
        }

        [Test]
        public void Install_LeavesFrameworkAssembliesToTheDefaultContext()
        {
            var context = RoslynLoadContext.Install(AppContext.BaseDirectory);

            var assembly = context.LoadFromAssemblyName(new AssemblyName("System.Collections.Immutable"));

            Assert.That(AssemblyLoadContext.GetLoadContext(assembly), Is.SameAs(AssemblyLoadContext.Default));
        }
    }
}
#endif
