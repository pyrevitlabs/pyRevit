using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using NUnit.Framework;
using PyRevitLabs.PyRevit.Runtime;

namespace pyRevitLabs.PyRevit.Runtime.Tests {
    /// <summary>
    /// Loggers write from timers and worker threads while the shell owns one error writer
    /// that is not thread safe, so entries must not interleave (#4450).
    /// </summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Integration")]
    public class InteractiveEngineLogSinkTests {
        private sealed class OverlapDetectingWriter : StringWriter {
            private int _active;

            public int MaxConcurrentWrites { get; private set; }

            public override void WriteLine(string value) {
                int active = Interlocked.Increment(ref _active);
                if (active > MaxConcurrentWrites) MaxConcurrentWrites = active;
                Thread.Sleep(2);
                base.WriteLine(value);
                Interlocked.Decrement(ref _active);
            }

            public override Encoding Encoding => Encoding.UTF8;
        }

        [Test]
        [Category("Regression")]
        public void ConcurrentLogEntriesAreWrittenOneAtATime() {
            var writer = new OverlapDetectingWriter();

            Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, worker => {
                for (int i = 0; i < 10; i++) {
                    InteractiveEngine.WriteLogEntry(writer, "entry-" + worker + "-" + i);
                }
            });

            Assert.That(writer.MaxConcurrentWrites, Is.EqualTo(1));
            Assert.That(
                writer.ToString().Split('\n').Count(line => line.Trim().StartsWith("entry-")),
                Is.EqualTo(80));
        }
    }
}
