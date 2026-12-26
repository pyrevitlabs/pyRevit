using Python.Runtime;

namespace PyRevitLabs.PyRevit.Runtime {
    internal static class CPythonExit {
        /// <summary>
        /// Tells whether a script ended itself, as <c>sys.exit()</c>, <c>script.exit()</c> and
        /// <c>forms.alert(..., exitscript=True)</c> do, instead of failing. The caller holds the GIL.
        /// </summary>
        internal static bool IsSystemExit(PythonException exception) {
            using (var builtins = Py.Import("builtins"))
            using (var systemExit = builtins.GetAttr("SystemExit"))
                return exception.Type.IsSubclass(systemExit);
        }
    }
}
