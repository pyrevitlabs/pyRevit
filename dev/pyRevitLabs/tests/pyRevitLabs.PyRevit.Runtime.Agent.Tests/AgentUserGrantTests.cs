using System;
using PyRevitLabs.PyRevit.Runtime.Agent;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentUserGrantTests {
        [Fact]
        public void TheGrantIsGivenOutOnce() {
            var issuer = new AgentUserGrant.Issuer();

            var grant = issuer.IssueOnce();

            Assert.NotNull(grant);
            Assert.Throws<InvalidOperationException>(() => issuer.IssueOnce());
            Assert.True(issuer.IsIssued(grant));
        }

        [Fact]
        public void NothingCountsBeforeAGrantIsGivenOut() {
            var issuer = new AgentUserGrant.Issuer();

            Assert.False(issuer.IsIssued(null));
            Assert.False(issuer.IsIssued(new AgentUserGrant.Issuer().IssueOnce()));
        }

        [Fact]
        public void OnlyTheIssuersOwnGrantCounts() {
            var issuer = new AgentUserGrant.Issuer();
            issuer.IssueOnce();
            var other = new AgentUserGrant.Issuer().IssueOnce();

            Assert.False(issuer.IsIssued(other));
            Assert.False(issuer.IsIssued(null));
        }
    }
}
