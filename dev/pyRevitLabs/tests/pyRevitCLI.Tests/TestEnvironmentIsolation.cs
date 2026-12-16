using System.Runtime.CompilerServices;

namespace pyRevitCLI.Tests;

/// <summary>
/// Clears the Codex config folder seam once for the whole test assembly, so no test can resolve a
/// developer's real <c>CODEX_HOME</c>. Tests that want a Codex folder set the seam themselves and restore it.
/// </summary>
internal static class TestEnvironmentIsolation {
    [ModuleInitializer]
    internal static void ClearCodexHome() {
        CodexMcpClient.CodexHomeOverride = () => null;
        ClaudeMcpClient.ConfigDirOverride = () => null;
    }
}
