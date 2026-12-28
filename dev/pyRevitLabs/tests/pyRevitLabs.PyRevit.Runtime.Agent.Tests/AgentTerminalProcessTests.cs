using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    /// <summary>
    /// Runs real PowerShell processes in a pseudoconsole (pyrevitlabs/pyRevit#4618).
    /// </summary>
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Integration")]
    public sealed class AgentTerminalProcessTests {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

        [Fact]
        public void ACommandWithQuotesAndBackslashesRunsAsWrittenAndReportsItsExitCode() {
            var output = new StringBuilder();
            var exitCode = 0;
            using var exited = new ManualResetEventSlim();

            using var terminal = AgentTerminalProcess.Start(
                AgentTerminalCommandLine.For("Write-Output ('<' + 'say \"hi\" C:\\dir\\' + '>'); exit 3"),
                Path.GetTempPath(), 200, 30,
                text => {
                    lock (output)
                        output.Append(text);
                },
                code => {
                    exitCode = code;
                    exited.Set();
                });

            Assert.True(exited.Wait(Timeout), "The command did not end.");
            Assert.Contains("<say \"hi\" C:\\dir\\>", output.ToString());
            Assert.Equal(3, exitCode);
        }

        [Fact]
        public void DisposingEndsTheShellAndWhatItStarted() {
            var child = new ManualResetEventSlim();
            var output = new StringBuilder();
            var marker = "child:";

            var terminal = AgentTerminalProcess.Start(
                AgentTerminalCommandLine.For(
                    "$p = Start-Process ping -ArgumentList '-n','300','127.0.0.1' -PassThru -NoNewWindow; Write-Output ('" +
                    marker + "' + $p.Id + ';')"),
                Path.GetTempPath(), 200, 30,
                text => {
                    lock (output) {
                        output.Append(text);
                        if (ChildId(output.ToString(), marker) > 0)
                            child.Set();
                    }
                },
                _ => { });
            using var shell = Process.GetProcessById(terminal.Id);
            Assert.True(child.Wait(Timeout), "The shell did not start its child.");
            int childId;
            lock (output)
                childId = ChildId(output.ToString(), marker);
            using var ping = Process.GetProcessById(childId);

            terminal.Dispose();

            Assert.True(shell.WaitForExit((int)Timeout.TotalMilliseconds), "The shell outlived the terminal.");
            Assert.True(ping.WaitForExit((int)Timeout.TotalMilliseconds), "The shell's child outlived the terminal.");
        }

        private static int ChildId(string output, string marker) {
            var start = output.LastIndexOf(marker, StringComparison.Ordinal);
            if (start < 0)
                return 0;
            var digits = new string(output.Substring(start + marker.Length).TakeWhile(char.IsDigit).ToArray());
            var end = start + marker.Length + digits.Length;
            return digits.Length > 0 && end < output.Length && output[end] == ';' ? int.Parse(digits) : 0;
        }
    }
}
