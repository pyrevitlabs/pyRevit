using PyRevitLabs.PyRevit.Runtime.Agent;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    /// <summary>
    /// Regression for pyrevitlabs/pyRevit#4361: exercises the decision whether a Windows session
    /// shows the user's windows.
    /// </summary>
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    [Trait("Purpose", "Regression")]
    public sealed class AgentDesktopSessionTests {
        /// <summary>A locked session shows the lock screen even while it is active.</summary>
        [Fact]
        public void ShowsUserWindows_ActiveLocked_IsFalse() {
            Assert.False(AgentDesktopSession.ShowsUserWindows(
                AgentDesktopSession.StateActive, AgentDesktopSession.FlagsLocked));
        }

        /// <summary>An unlocked active session is the one a screen capture can read.</summary>
        [Fact]
        public void ShowsUserWindows_ActiveUnlocked_IsTrue() {
            Assert.True(AgentDesktopSession.ShowsUserWindows(
                AgentDesktopSession.StateActive, AgentDesktopSession.FlagsUnlocked));
        }

        /// <summary>A disconnected session shows nothing, whatever its lock flags say.</summary>
        [Theory]
        [InlineData(AgentDesktopSession.FlagsLocked)]
        [InlineData(AgentDesktopSession.FlagsUnlocked)]
        [InlineData(AgentDesktopSession.FlagsUnknown)]
        public void ShowsUserWindows_Disconnected_IsFalse(int flags) {
            Assert.False(AgentDesktopSession.ShowsUserWindows(AgentDesktopSession.StateDisconnected, flags));
        }

        /// <summary>Unknown lock flags must not refuse a capture.</summary>
        [Fact]
        public void ShowsUserWindows_ActiveUnknownFlags_IsTrue() {
            Assert.True(AgentDesktopSession.ShowsUserWindows(
                AgentDesktopSession.StateActive, AgentDesktopSession.FlagsUnknown));
        }
    }
}
