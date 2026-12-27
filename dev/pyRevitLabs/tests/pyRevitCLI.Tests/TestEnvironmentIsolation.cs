using System.Runtime.CompilerServices;

namespace pyRevitCLI.Tests;

/// <summary>
/// Clears the client config folder seams once for the whole test assembly, so no test can resolve a developer's
/// real <c>CODEX_HOME</c>, <c>CLAUDE_CONFIG_DIR</c> or <c>COPILOT_HOME</c>. Tests that want such a folder set the
/// seam themselves and restore it.
/// </summary>
internal static class TestEnvironmentIsolation {
    [ModuleInitializer]
    internal static void ClearCodexHome() {
        CodexMcpClient.CodexHomeOverride = () => null;
        ClaudeMcpClient.ConfigDirOverride = () => null;
        CopilotMcpClient.CopilotHomeOverride = () => null;
        CopilotMcpClient.ProgramFilesFolder = () => null;
    }
}
