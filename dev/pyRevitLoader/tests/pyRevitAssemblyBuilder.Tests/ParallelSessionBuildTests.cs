using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using pyRevitAssemblyBuilder.AssemblyMaker;
using pyRevitLabs.Common;
using pyRevitLoader.Tests.TestSupport;

namespace pyRevitAssemblyBuilder.Tests
{
    /// <summary>
    /// Several Revit sessions of one year build the same extension into one shared folder.
    /// </summary>
    /// <remarks>Regression tests for #4427.</remarks>
    [TestFixture]
    [Category("HostFree")]
    [Category("Unit")]
    [Category("Regression")]
    public class ParallelSessionBuildTests : TempFileTestBase
    {
        private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds(200);
        private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

        private string AssemblyPath => Path.Combine(TestTempDir, "pyRevit_2024_0123456789abcdef_Tools.dll");

        [Test]
        public void Lock_MakesTheNextSessionWaitForItsTurn()
        {
            Task<bool> next;
            using (var arrived = new ManualResetEventSlim())
            using (AssemblyBuildLock.Take(AssemblyPath, Long))
            {
                next = Task.Run(() =>
                {
                    arrived.Set();
                    return TakeAndRelease(AssemblyPath.ToUpperInvariant(), Long);
                });
                Assert.That(arrived.Wait(Long), Is.True);
                Assert.That(next.Wait(Soon), Is.False);
            }

            Assert.That(next.Wait(Long), Is.True);
            Assert.That(next.Result, Is.True);
        }

        [Test]
        public void Lock_DoesNotHoldUpOtherExtensions()
        {
            using (AssemblyBuildLock.Take(AssemblyPath, Long))
            {
                var other = Task.Run(() => TakeAndRelease(AssemblyPath.Replace("Tools", "Core"), Long));

                Assert.That(other.Wait(Long) && other.Result, Is.True);
            }
        }

        [Test]
        public void Lock_LetsASessionGoAhead_WhenItsTurnDoesNotCome()
        {
            using (AssemblyBuildLock.Take(AssemblyPath, Long))
            {
                var next = Task.Run(() => TakeAndRelease(AssemblyPath, Soon));

                Assert.That(next.Wait(Long), Is.True);
                Assert.That(next.Result, Is.False);
            }
        }

        [Test]
        public void Lock_PassesOn_WhenASessionDiesWhileItBuilds()
        {
            var session = new Thread(() => AssemblyBuildLock.Take(AssemblyPath, Soon)) { IsBackground = true };
            session.Start();
            Assert.That(session.Join(Long), Is.True);

            using (var next = AssemblyBuildLock.Take(AssemblyPath, Long))
                Assert.That(next.IsHeld, Is.True);
        }

        [Test]
        public void Lock_CountsOnlyWhenThisUserMadeIt()
        {
            using var user = WindowsIdentity.GetCurrent();
            var security = new MutexSecurity();

            security.SetOwner(user.User!);
            Assert.That(AssemblyBuildLock.IsFromThisUser(security), Is.True);

            security.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null));
            Assert.That(AssemblyBuildLock.IsFromThisUser(security), Is.False);
        }

        [Test]
        public void OwnAssemblyPath_IsAnotherFileOfTheSameExtension()
        {
            var service = new AssemblyBuilderService("2024", AssemblyBuildStrategy.Roslyn, new MockLogger());

            var own = service.OwnAssemblyPath(AssemblyPath, "Tools");

            Assert.That(own, Is.Not.EqualTo(AssemblyPath));
            Assert.That(Path.GetDirectoryName(own), Is.EqualTo(TestTempDir));
            Assert.That(ExtensionAssemblyName.BelongsTo(Path.GetFileNameWithoutExtension(own), "Tools"), Is.True);
        }

        [Test]
        public void WriteSource_IsSkipped_WhileAnotherSessionWritesIt()
        {
            var service = new AssemblyBuilderService("2024", AssemblyBuildStrategy.Roslyn, new MockLogger());
            var sourcePath = CreateFile("Tools.cs", "from the other session");

            using (new FileStream(sourcePath, FileMode.Open, FileAccess.Write, FileShare.Read))
                Assert.DoesNotThrow(() => service.WriteSource(sourcePath, "from this session"));

            service.WriteSource(sourcePath, "from this session");
            Assert.That(File.ReadAllText(sourcePath), Is.EqualTo("from this session"));
        }

        [Test]
        [NonParallelizable]
        public void AssembliesOfASessionWithItsOwnFolder_StayInThatFolder()
        {
            var previous = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar);
            try
            {
                Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, TestTempDir);
                Assert.That(AssemblyBuilderService.GetAssemblyFolder("2024"), Is.EqualTo(Path.Combine(TestTempDir, "2024")));

                Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, null);
                Assert.That(
                    AssemblyBuilderService.GetAssemblyFolder("2024"),
                    Is.EqualTo(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "pyRevit", "2024")));
            }
            finally
            {
                Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, previous);
            }
        }

        private static bool TakeAndRelease(string assemblyPath, TimeSpan timeout)
        {
            using (var turn = AssemblyBuildLock.Take(assemblyPath, timeout))
                return turn.IsHeld;
        }
    }
}
