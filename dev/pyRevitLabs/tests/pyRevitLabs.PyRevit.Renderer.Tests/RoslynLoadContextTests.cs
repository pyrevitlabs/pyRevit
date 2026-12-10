using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using PyRevitLoader;

namespace PyRevitLabs.PyRevit.Renderer.Tests {
    /// <summary>
    /// Guards that pyRevit's Roslyn stays out of the host process default
    /// load context, so an add-in that needs a newer Roslyn can still load it.
    /// </summary>
    [TestClass]
    [TestCategory("HostFree")]
    [TestCategory("Unit")]
    public class RoslynLoadContextTests {
        private const string RoslynAssemblyName = "Microsoft.CodeAnalysis";

        [TestMethod]
        public void Install_ServesRoslynFromAnIsolatedContext() {
            var context = RoslynLoadContext.Install(AppContext.BaseDirectory);

            var assembly = context.LoadFromAssemblyName(new AssemblyName(RoslynAssemblyName));

            Assert.AreSame(context, AssemblyLoadContext.GetLoadContext(assembly));
            Assert.AreNotSame(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(assembly));
        }

        [TestMethod]
        public void Install_LeavesOtherAssembliesToTheDefaultContext() {
            var context = RoslynLoadContext.Install(AppContext.BaseDirectory);

            var assembly = context.LoadFromAssemblyName(new AssemblyName("System.Collections.Immutable"));

            Assert.AreSame(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(assembly));
        }

        [TestMethod]
        public void IsolatedNames_MatchTheLoadPolicy() {
            foreach (var name in RoslynLoadContext.IsolatedAssemblyNames) {
                Assert.IsTrue(AssemblyLoadPolicy.ShouldSkip(name + ".dll").Skip, name);
            }
        }
    }
}
