using System;
using System.Collections.Generic;

namespace pyRevitLabs.Common {
    /// <summary>
    /// The Roslyn-using operations that <see cref="IsolatedRoslyn"/> runs in
    /// the isolated Roslyn load context. Every parameter and result is a
    /// framework type, because the copy of this assembly in that context has
    /// its own type identities.
    ///
    /// Important: reach this type only through <see cref="IsolatedRoslyn"/>.
    /// Referencing it directly binds Roslyn in the calling load context. A
    /// further Roslyn consumer is one more method here and one more entry in
    /// <c>IsolatedRoslyn.EntryPoints</c>.
    /// </summary>
    internal static class RoslynEntryPoints {
        internal static Tuple<byte[], byte[], List<string>> CompileCSharp(
            IEnumerable<string> sourceFiles,
            string assemblyName,
            IEnumerable<string> references,
            IEnumerable<string> defines,
            bool debug) {
            CodeCompiler.CompileCSharpToImage(sourceFiles, assemblyName, references, defines, debug, out var image, out var pdb, out var messages);
            return Tuple.Create(image, pdb, messages);
        }

        internal static Tuple<byte[], byte[], List<string>> CompileVisualBasic(
            IEnumerable<string> sourceFiles,
            string assemblyName,
            IEnumerable<string> references,
            IEnumerable<KeyValuePair<string, object>> defines,
            bool debug) {
            CodeCompiler.CompileVisualBasicToImage(sourceFiles, assemblyName, references, defines, debug, out var image, out var pdb, out var messages);
            return Tuple.Create(image, pdb, messages);
        }

        internal static Tuple<bool, List<string>> CompileExtension(
            string code,
            string assemblyName,
            string outputPath,
            IEnumerable<string> references) {
            var succeeded = ExtensionAssemblyCompiler.Compile(code, assemblyName, outputPath, references, out var errors);
            return Tuple.Create(succeeded, errors);
        }
    }
}
