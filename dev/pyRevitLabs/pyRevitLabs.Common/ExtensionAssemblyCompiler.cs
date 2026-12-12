using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace pyRevitLabs.Common {
    /// <summary>
    /// Roslyn compilation of generated extension assemblies.
    ///
    /// Important: reach this type only through
    /// <see cref="IsolatedRoslyn.CompileExtensionAssembly"/>, which runs it in
    /// the isolated Roslyn load context. Referencing it directly binds Roslyn
    /// in the calling load context.
    ///
    /// Note: metadata references are cached by path for the life of the
    /// process, so a reference rebuilt at the same path is not picked up until
    /// Revit restarts.
    /// </summary>
    internal static class ExtensionAssemblyCompiler {
        private static readonly ConcurrentDictionary<string, MetadataReference> References =
            new ConcurrentDictionary<string, MetadataReference>();

        internal static bool Compile(
            string code,
            string assemblyName,
            string outputPath,
            IEnumerable<string> referencePaths,
            out List<string> errors) {
            var compilation = CSharpCompilation.Create(
                assemblyName,
                new[] { CSharpSyntaxTree.ParseText(code) },
                referencePaths.Select(path => References.GetOrAdd(path, p => MetadataReference.CreateFromFile(p))).ToList(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));

            using (var stream = new FileStream(outputPath, FileMode.Create)) {
                var result = compilation.Emit(stream);
                errors = result.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d.ToString())
                    .ToList();
                return result.Success;
            }
        }
    }
}
