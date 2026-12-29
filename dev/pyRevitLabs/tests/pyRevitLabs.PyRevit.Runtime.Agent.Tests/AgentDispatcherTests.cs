using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Autodesk.Revit.UI;

using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentDispatcherTests {
        private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

        private static AgentDispatcher StartDispatcher() {
            return StartDispatcherWith(new AgentDispatcher(TimeSpan.Zero));
        }

        private static AgentDispatcher StartDispatcherWithOpenDialogs(Func<IList<string>> openDialogs) {
            return StartDispatcherWith(new AgentDispatcher(
                TimeSpan.Zero, AgentWindows.IsModalDialogOpen, TimeSpan.FromSeconds(1.5), openDialogs));
        }

        private static AgentDispatcher StartDispatcherWith(AgentDispatcher dispatcher) {
            var mainThread = new object();
            dispatcher.Attach(new ExternalEvent {
                OnRaise = () => {
                    new Thread(() => {
                        lock (mainThread)
                            dispatcher.Execute(null);
                    }) { IsBackground = true }.Start();
                    return ExternalEventRequest.Accepted;
                },
            });
            return dispatcher;
        }

        private static AgentDispatcher StartDispatcherThatNeverRuns(Func<bool> modalDialogOpen) {
            var dispatcher = new AgentDispatcher(
                TimeSpan.Zero, modalDialogOpen, TimeSpan.FromMilliseconds(300), () => AgentWindows.OpenDialogs());
            dispatcher.Attach(new ExternalEvent { OnRaise = () => ExternalEventRequest.Accepted });
            return dispatcher;
        }

        [Fact]
        public void ModalDialogRefusesAFailFastRequestLongBeforeTheStartTimeout() {
            var dispatcher = StartDispatcherThatNeverRuns(() => true);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            var busy = Assert.Throws<AgentException>(() => dispatcher.Invoke(app => "never", Long, failFastOnModalDialog: true));

            Assert.Equal(AgentException.NotRunCode, busy.Code);
            Assert.Equal("not_run", busy.Details.Value<string>("outcome"));
            Assert.Contains("A modal dialog is open", busy.Message);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), "refused after " + clock.Elapsed);
        }

        [Fact]
        public void ModalDialogDoesNotRefuseARequestThatDidNotAskToFailFast() {
            var dispatcher = StartDispatcherThatNeverRuns(() => true);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            var busy = Assert.Throws<AgentException>(
                () => dispatcher.Invoke(app => "never", TimeSpan.FromSeconds(2)));

            Assert.Equal(AgentException.NotRunCode, busy.Code);
            Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(1.9), "refused after " + clock.Elapsed);
        }

        [Fact]
        public void DialogThatClosesWithinTheGraceDoesNotRefuseTheRequest() {
            var polls = 0;
            var dispatcher = StartDispatcherThatNeverRuns(() => Interlocked.Increment(ref polls) % 2 == 1);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            var busy = Assert.Throws<AgentException>(
                () => dispatcher.Invoke(app => "never", TimeSpan.FromSeconds(2), failFastOnModalDialog: true));

            Assert.Equal(AgentException.NotRunCode, busy.Code);
            Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(1.9), "refused after " + clock.Elapsed);
        }

        [Fact]
        public void ScriptStuckPastItsDeadlineReleasesTheCallerAndExplainsLaterBusyErrors() {
            var dispatcher = StartDispatcher();
            using (var blockingCall = new ManualResetEventSlim()) {
                var hung = Assert.Throws<AgentException>(() => dispatcher.Invoke(app => {
                    using (dispatcher.BeginScript(TimeSpan.Zero, "run1", "req1"))
                        blockingCall.Wait();
                    return "hung";
                }, Long));
                Assert.Equal("run_hung", hung.Code);
                Assert.Equal("unknown", hung.Details.Value<string>("outcome"));
                Assert.Equal("run1", hung.Details.Value<string>("run_id"));
                Assert.Equal("req1", hung.Details.Value<string>("request_id"));

                var busy = Assert.Throws<AgentException>(
                    () => dispatcher.Invoke(app => "later", TimeSpan.FromMilliseconds(200)));
                Assert.Equal(AgentException.NotRunCode, busy.Code);
                Assert.Contains("past its time limit", busy.Message);

                blockingCall.Set();
            }
            Assert.Equal("next", dispatcher.Invoke(app => "next", Long).Value<string>());
        }

        /// <summary>
        /// Regression for pyrevitlabs/pyRevit#4115: with no dialog open, the busy error blames the earlier run.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public async Task BusyErrorBlamesTheEarlierRunWhenNoDialogIsOpen() {
            var dispatcher = StartDispatcherWithOpenDialogs(() => new string[0]);
            using (var release = new ManualResetEventSlim())
            using (var started = new ManualResetEventSlim()) {
                var first = Task.Run(() => dispatcher.Invoke(app => {
                    started.Set();
                    release.Wait();
                    return "first";
                }, Long));
                try {
                    Assert.True(started.Wait(Long));

                    var busy = Assert.Throws<AgentException>(
                        () => dispatcher.Invoke(app => "later", TimeSpan.FromMilliseconds(300)));

                    Assert.Equal(AgentException.NotRunCode, busy.Code);
                    Assert.Contains("An earlier agent request has been running for", busy.Message);
                    Assert.Contains("Revit stays busy until it finishes", busy.Message);
                    Assert.DoesNotContain("waiting on", busy.Message);
                }
                finally {
                    release.Set();
                    await Task.WhenAny(first, Task.Delay(Long));
                }
                Assert.True(first.IsCompleted, "The earlier request did not finish after it was released.");
                Assert.Equal("first", (await first).Value<string>());
            }
        }

        [Fact]
        public async Task BusyErrorNamesTheOpenWindowsThatMayBeBlockingTheEarlierRun() {
            var dispatcher = StartDispatcherWithOpenDialogs(() => new[] { "Save reminder" });
            using (var release = new ManualResetEventSlim())
            using (var started = new ManualResetEventSlim()) {
                var first = Task.Run(() => dispatcher.Invoke(app => {
                    started.Set();
                    release.Wait();
                    return "first";
                }, Long));
                try {
                    Assert.True(started.Wait(Long));

                    var busy = Assert.Throws<AgentException>(
                        () => dispatcher.Invoke(app => "later", TimeSpan.FromMilliseconds(300)));

                    Assert.Equal(AgentException.NotRunCode, busy.Code);
                    Assert.Contains("may be waiting on one of the open windows", busy.Message);
                    Assert.Contains("Save reminder", busy.Message);
                }
                finally {
                    release.Set();
                    await Task.WhenAny(first, Task.Delay(Long));
                }
                Assert.True(first.IsCompleted, "The earlier request did not finish after it was released.");
                Assert.Equal("first", (await first).Value<string>());
            }
        }

        [Fact]
        public void WorkThatFailsReachesTheCallerUnwrapped() {
            var dispatcher = StartDispatcher();

            var failure = Assert.Throws<AgentException>(() => dispatcher.Invoke(app => {
                Thread.Sleep(1500);
                throw new AgentException("no_active_document", "none");
            }, Long));

            Assert.Equal("no_active_document", failure.Code);
        }

        [Fact]
        public void WorkOutsideTheScriptPhaseIsWaitedForAsLongAsItTakes() {
            var dispatcher = StartDispatcher();

            var result = dispatcher.Invoke(app => {
                using (dispatcher.BeginScript(TimeSpan.FromHours(1), "outer", "req-outer")) {
                    using (dispatcher.BeginScript(TimeSpan.Zero, "inner", "req-inner")) { }
                    Thread.Sleep(1500);
                }
                Thread.Sleep(1500);
                return new JValue("approved");
            }, Long);

            Assert.Equal("approved", result.Value<string>());
        }
    }
}
