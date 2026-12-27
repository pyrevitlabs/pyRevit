using System.Runtime.CompilerServices;

namespace pyRevitCLI.Tests;

/// <summary>
/// Clears the client config folder seams once for the whole test assembly, so no test can resolve a developer's
/// real <c>CODEX_HOME</c>, <c>CLAUDE_CONFIG_DIR</c>, <c>COPILOT_HOME</c> or Codex profile. Tests that want such a
/// folder set the seam themselves and restore it.
/// </summary>
internal static class TestEnvironmentIsolation {
    [ModuleInitializer]
    internal static void ClearCodexHome() {
        CodexMcpClient.CodexHomeOverride = () => null;
        var absentProfile = Path.Combine(Path.GetTempPath(), "pyrevit-tests-no-profile-" + Guid.NewGuid().ToString("N"));
        CodexMcpClient.HomeFolder = () => absentProfile;
        ClaudeMcpClient.ConfigDirOverride = () => null;
        CopilotMcpClient.CopilotHomeOverride = () => null;
        CopilotMcpClient.ProgramFilesFolder = () => null;
    }
}
