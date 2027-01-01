using System;
using System.Collections.Generic;
using PyRevitLabs.PyRevit.Runtime.Agent;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentRunStartTests {
        private readonly AgentPolicyInForce policy = new AgentPolicyInForce();
        private readonly AgentRecklessInForce reckless = new AgentRecklessInForce();
        private readonly List<string> steps = new List<string>();
        private AgentPolicy configuredPolicy = AgentPolicy.Ask;
        private bool configuredReckless;
        private Action onGate = () => { };
        private Func<bool> answerPolicy = () => true;
        private Func<bool> answerReckless = () => true;

        private (AgentPolicy Policy, bool Reckless) Settle(AgentRunMode mode = AgentRunMode.Modify) {
            steps.Clear();
            return AgentRunStart.Settle(
                mode, policy, reckless, () => configuredPolicy, () => configuredReckless, () => false,
                afterPrompt => AgentRunStart.Recheck(policy, reckless, () => configuredPolicy, () => configuredReckless, () => {
                    steps.Add(afterPrompt ? "recheck" : "gate");
                    if (afterPrompt)
                        onGate();
                }),
                (inForce, configured) => {
                    steps.Add("policy?");
                    return answerPolicy();
                },
                () => {
                    steps.Add("reckless?");
                    return answerReckless();
                });
        }

        private static void Refuse() => throw new AgentException("agent_disabled", "Disabled.");

        private string RefusalOf(AgentRunMode mode = AgentRunMode.Modify) {
            return Assert.Throws<AgentException>(() => Settle(mode)).Code;
        }

        [Theory]
        [InlineData("query")]
        [InlineData("dry_run")]
        [InlineData("modify")]
        public void ARunWithNoPromptDuePassesTheGateOnceAndIsNotRechecked(string mode) {
            Assert.Equal((AgentPolicy.Ask, false), Settle(Mode(mode)));

            Assert.Equal(new[] { "gate" }, steps);
        }

        [Fact]
        public void EveryPromptIsFollowedByARecheckBeforeTheNextOne() {
            configuredPolicy = AgentPolicy.Auto;
            configuredReckless = true;

            Assert.Equal((AgentPolicy.Auto, true), Settle());

            Assert.Equal(new[] { "gate", "policy?", "recheck", "reckless?", "recheck" }, steps);
        }

        [Theory]
        [InlineData("query")]
        [InlineData("dry_run")]
        public void OnlyAModifyRunAsksAboutThePolicy(string mode) {
            configuredPolicy = AgentPolicy.Auto;
            configuredReckless = true;

            Assert.Equal((AgentPolicy.Ask, true), Settle(Mode(mode)));

            Assert.Equal(new[] { "gate", "reckless?", "recheck" }, steps);
        }

        [Fact]
        public void ReadOnlySetDuringThePolicyPromptRefusesTheRunBeforeAskingAboutReckless() {
            configuredPolicy = AgentPolicy.Auto;
            configuredReckless = true;
            answerPolicy = () => {
                configuredPolicy = AgentPolicy.ReadOnly;
                return true;
            };

            Assert.Equal("policy_readonly", RefusalOf());

            Assert.DoesNotContain("reckless?", steps);
        }

        [Fact]
        public void ReadOnlySetDuringTheRecklessPromptRefusesTheRun() {
            configuredReckless = true;
            answerReckless = () => {
                configuredPolicy = AgentPolicy.ReadOnly;
                return true;
            };

            Assert.Equal("policy_readonly", RefusalOf());
        }

        [Fact]
        public void RecklessTurnedOffDuringItsPromptStaysOff() {
            configuredReckless = true;
            answerReckless = () => {
                configuredReckless = false;
                return true;
            };

            Assert.Equal((AgentPolicy.Ask, false), Settle());
        }

        [Fact]
        public void AFailedRecheckAfterThePolicyPromptStopsTheRunAndRecordsStricterValues() {
            reckless.Start(true, (_, __) => true);
            configuredReckless = true;
            configuredPolicy = AgentPolicy.Auto;
            answerPolicy = () => {
                configuredPolicy = AgentPolicy.ReadOnly;
                configuredReckless = false;
                return true;
            };
            onGate = Refuse;

            Assert.Equal("agent_disabled", RefusalOf());

            Assert.DoesNotContain("reckless?", steps);
            Assert.Equal(AgentPolicy.ReadOnly, policy.Tighten(AgentPolicy.Auto));
            Assert.False(reckless.Tighten(true));
        }

        [Fact]
        public void AFailedRecheckAfterTheRecklessPromptStopsTheRunAndRecordsStricterValues() {
            configuredReckless = true;
            answerReckless = () => {
                configuredPolicy = AgentPolicy.ReadOnly;
                configuredReckless = false;
                return true;
            };
            onGate = Refuse;

            Assert.Equal("agent_disabled", RefusalOf());

            Assert.Equal(AgentPolicy.ReadOnly, policy.Tighten(AgentPolicy.Auto));
            Assert.False(reckless.Tighten(true));
        }

        [Fact]
        public void ANoIsRememberedForBothSettings() {
            configuredPolicy = AgentPolicy.Auto;
            configuredReckless = true;
            answerPolicy = () => false;
            answerReckless = () => false;

            Assert.Equal((AgentPolicy.Ask, false), Settle());
            Assert.Equal((AgentPolicy.Ask, false), Settle());

            Assert.Equal(new[] { "gate" }, steps);
        }

        [Fact]
        public void APromptThatThrowsIsAskedAgainOnTheNextRun() {
            configuredPolicy = AgentPolicy.Auto;
            configuredReckless = true;
            answerPolicy = () => throw AgentException.NotRun("Gone.");
            Assert.Equal(AgentException.NotRunCode, RefusalOf());
            Assert.Equal(AgentPolicy.Ask, policy.Tighten(AgentPolicy.Auto));

            answerPolicy = () => true;
            answerReckless = () => throw AgentException.NotRun("Gone.");
            Assert.Equal(AgentException.NotRunCode, RefusalOf());
            Assert.False(reckless.Tighten(true));

            answerReckless = () => true;
            Assert.Equal((AgentPolicy.Auto, true), Settle());
            Assert.Equal(new[] { "gate", "reckless?", "recheck" }, steps);
        }

        /// <summary>Regression for #4643: a caller that left hid what the config said during the prompt.</summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void StricterValuesSetDuringAPromptThatThrowsAreRecorded() {
            reckless.Start(true, (_, __) => true);
            configuredReckless = true;
            configuredPolicy = AgentPolicy.Auto;
            answerPolicy = () => {
                configuredPolicy = AgentPolicy.ReadOnly;
                configuredReckless = false;
                throw AgentException.NotRun("Gone.");
            };

            Assert.Equal(AgentException.NotRunCode, RefusalOf());

            Assert.Equal(AgentPolicy.ReadOnly, policy.Tighten(AgentPolicy.Auto));
            Assert.False(reckless.Tighten(true));
            configuredPolicy = AgentPolicy.Auto;
            answerPolicy = () => true;
            Assert.Equal((AgentPolicy.Auto, false), Settle());
            Assert.Equal(new[] { "gate", "policy?", "recheck" }, steps);
        }

        [Fact]
        public void AModifyRunCanStillLoosenAReadOnlyPolicyInForce() {
            policy.Tighten(AgentPolicy.ReadOnly);

            Assert.Equal((AgentPolicy.Ask, false), Settle());

            Assert.Equal(new[] { "gate", "policy?", "recheck" }, steps);
        }

        private static AgentRunMode Mode(string name) {
            return name == "query" ? AgentRunMode.Query : name == "dry_run" ? AgentRunMode.DryRun : AgentRunMode.Modify;
        }
    }
}
