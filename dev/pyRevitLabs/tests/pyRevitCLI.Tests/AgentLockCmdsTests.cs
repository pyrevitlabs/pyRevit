using pyRevitLabs.Common;
using pyRevitLabs.PyRevit;

namespace pyRevitCLI.Tests;

[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentLockCmdsTests {
    [Fact]
    public void LockingASettingWithoutAValueIsRejectedBeforeAnythingIsWritten() {
        var error = Assert.Throws<PyRevitException>(
            () => PyRevitCLIAgentCmds.ConfigureLock(PyRevitConsts.ConfigsAgentEnabledKey, null));

        Assert.Contains("value", error.Message);
    }

    [Theory]
    [InlineData("session_start")]
    [InlineData("recording_start")]
    public void LockingAStartModeToAutoSaysItNeedsAReloadAndAConfirmation(string key) {
        var message = PyRevitCLIAgentCmds.LockedMessage(key, "auto");

        Assert.Contains("reload", message);
        Assert.Contains("confirm", message);
        Assert.DoesNotContain("next agent request", message);
    }

    [Theory]
    [InlineData("session_start", "user")]
    [InlineData("recording_start", "user")]
    [InlineData("enabled", "false")]
    [InlineData("policy", "auto")]
    public void OtherLocksApplyOnTheNextAgentRequest(string key, string value) {
        Assert.Contains("next agent request", PyRevitCLIAgentCmds.LockedMessage(key, value));
    }

    [Fact]
    public void ManagedSettingExceptionNamesTheSettingAndTheAdministrator() {
        var error = new PyRevitSettingManagedException(PyRevitConsts.ConfigsAgentPolicyKey);

        Assert.Equal(PyRevitConsts.ConfigsAgentPolicyKey, error.SettingName);
        Assert.Contains("administrator", error.Message);
    }
}
