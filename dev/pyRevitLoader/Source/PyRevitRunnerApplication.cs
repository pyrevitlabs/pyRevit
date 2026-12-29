using System;
using System.IO;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.UI;
using PyRevitLoader;

/* Note:
 * It is necessary that this code object do not have any references to IronPython.
 * To ensure the correct version of IronPython dlls are loaded, the OnStartup()
 * methods manually loads the IronPython assemblies before calling into the
 * ScriptExecutor that has IronPython references
 */
namespace PyRevitRunner
{
    [Regeneration(RegenerationOption.Manual)]
    [Transaction(TransactionMode.Manual)]
    class PyRevitRunnerApplication : IExternalApplication
    {
        public static string LoaderPath => Path.GetDirectoryName(typeof(PyRevitRunnerApplication).Assembly.Location);

        /// <summary>
        /// The <c>bin/netfx</c> or <c>bin/netcore</c> folder of the clone, two levels above <see cref="LoaderPath"/>.
        /// </summary>
        public static string CommonPath => Path.GetDirectoryName(Path.GetDirectoryName(LoaderPath));

        // Hook into Revit to allow starting a command.
        Result IExternalApplication.OnStartup(UIControlledApplication application)
        {
            var runtimeYear = GetReferencedRuntimeYear();
            var commonFolder = CommonPath;
#if !NETFRAMEWORK
            RoslynLoadContext.Install(LoaderPath, commonFolder);
#endif
            LoadAssembliesInFolder(LoaderPath, runtimeYear);
            // We need to also looad dlls from two folders up
            LoadAssembliesInFolder(commonFolder, runtimeYear);
            try
            {
                return RegisterExternalCommand(application);
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Error Loading Script Runner Application", ex.ToString());
                return Result.Failed;
            }
        }

        private static string GetReferencedRuntimeYear()
        {
            foreach (var reference in typeof(PyRevitRunnerApplication).Assembly.GetReferencedAssemblies())
            {
                var year = AssemblyLoadPolicy.GetRuntimeYear(reference.Name);
                if (year != null)
                    return year;
            }
            System.Diagnostics.Trace.WriteLine(
                "pyRevitRunner references no per-year pyRevit runtime; loading every year's runtime.");
            return null;
        }

        private static void LoadAssembliesInFolder(string folder, string runtimeYear)
        {
            // load all engine assemblies
            // this is to ensure pyRevit is loaded on its own assemblies
            foreach (var engineDll in Directory.GetFiles(folder, "*.dll"))
            {
                var decision = AssemblyLoadPolicy.ShouldSkip(engineDll, runtimeYear);
                if (decision.Skip)
                    continue;
                try
                {
                    Assembly.LoadFrom(engineDll);
                }
                catch
                {
                }
            }
        }

        private static Result RegisterExternalCommand(UIControlledApplication application)
        {
            var assembly = typeof(PyRevitRunnerApplication).Assembly;

            RibbonPanel ribbonPanel = application.CreateRibbonPanel("pyRevitRunner");

            // Run service button
            var pbData = new PushButtonData(
                "PyRevitRunnerCommand",
                "PyRevitRunnerCommand",
                assembly.Location,
                "PyRevitRunner.PyRevitRunnerCommand");
            pbData.AvailabilityClassName = "PyRevitRunner.PyRevitRunnerCommandAvail";

            ribbonPanel.AddItem(pbData);

            return Result.Succeeded;
        }

        Result IExternalApplication.OnShutdown(UIControlledApplication application)
        {
            // FIXME: deallocate the python shell...
            return Result.Succeeded;
        }
    }
}
