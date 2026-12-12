using System;
using System.Collections.Generic;

namespace PyRevitLoader
{
    /// <summary>
    /// Simple names of the Roslyn assemblies kept out of the default load
    /// context. The single source for <c>AssemblyLoadPolicy</c> and
    /// <c>RoslynLoadContext</c>.
    /// </summary>
    internal static class RoslynAssemblyNames
    {
        internal static readonly IReadOnlyList<string> All = Array.AsReadOnly(new[] {
            "Microsoft.CodeAnalysis",
            "Microsoft.CodeAnalysis.CSharp",
            "Microsoft.CodeAnalysis.VisualBasic",
        });
    }
}
