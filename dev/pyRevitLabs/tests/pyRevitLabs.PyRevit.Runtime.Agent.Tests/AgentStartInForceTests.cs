using PyRevitLabs.PyRevit.Runtime.Agent;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentStartInForceTests {
        private static bool Refuse(AgentSessionStart inForce, AgentSessionStart configured) => false;

        private static bool Accept(AgentSessionStart inForce, AgentSessionStart configured) => true;

        private static bool NeverAsked(AgentSessionStart inForce, AgentSessionStart configured) =>
            throw new Xunit.Sdk.XunitException("asked");

        /// <summary>Regression for #4517: a looser value found on the first read was trusted.</summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void AnAutomaticStartOnTheFirstReadNeedsConfirmingLikeAnyOther() {
            var declined = new AgentSessionStartInForce();
            var accepted = new AgentSessionStartInForce();

            Assert.Equal(AgentSessionStart.User, declined.Start(AgentSessionStart.Auto, Refuse));
            Assert.Equal(AgentSessionStart.User, declined.Tighten(AgentSessionStart.Auto));
            Assert.Equal(AgentSessionStart.Auto, accepted.Start(AgentSessionStart.Auto, Accept));
        }

        [Fact]
        public void GoingBackToTheUserAppliesWithoutAsking() {
            var start = new AgentSessionStartInForce();
            start.Start(AgentSessionStart.Auto, Accept);

            Assert.Equal(AgentSessionStart.User, start.Start(AgentSessionStart.User, NeverAsked));
        }

        [Fact]
        public void StartingAutomaticallyAppliesOnlyOnceConfirmed() {
            var declined = new AgentSessionStartInForce();
            declined.Start(AgentSessionStart.User, NeverAsked);
            var accepted = new AgentSessionStartInForce();
            accepted.Start(AgentSessionStart.User, NeverAsked);

            Assert.Equal(AgentSessionStart.User, declined.Start(AgentSessionStart.Auto, Refuse));
            Assert.Equal(AgentSessionStart.Auto, accepted.Start(AgentSessionStart.Auto, Accept));
        }

        [Fact]
        public void ADeclinedAutomaticStartIsAskedAboutAgainOnlyAfterTheSettingChanged() {
            var start = new AgentSessionStartInForce();
            start.Start(AgentSessionStart.User, NeverAsked);
            var asked = 0;
            bool Count(AgentSessionStart inForce, AgentSessionStart configured) {
                asked++;
                return false;
            }

            start.Start(AgentSessionStart.Auto, Count);
            start.Start(AgentSessionStart.Auto, Count);
            Assert.Equal(1, asked);

            start.Start(AgentSessionStart.User, Count);
            start.Start(AgentSessionStart.Auto, Count);
            Assert.Equal(2, asked);
        }

        [Fact]
        public void RecordingsStartingAutomaticallyNeedConfirmingTheSameWay() {
            var start = new AgentRecordingStartInForce();

            Assert.Equal(AgentRecordingStart.User, start.Start(AgentRecordingStart.User, (_, __) => true));
            Assert.Equal(AgentRecordingStart.User, start.Start(AgentRecordingStart.Auto, (_, __) => false));
            Assert.Equal(AgentRecordingStart.User, start.Start(AgentRecordingStart.User, (_, __) => true));
            Assert.Equal(AgentRecordingStart.Auto, start.Start(AgentRecordingStart.Auto, (_, __) => true));
            Assert.Equal(AgentRecordingStart.User, start.Tighten(AgentRecordingStart.User));
        }
    }
}
