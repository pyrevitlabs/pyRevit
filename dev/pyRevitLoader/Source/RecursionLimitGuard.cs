using System;
using Microsoft.Scripting.Hosting;
using IronPython.Hosting;

namespace PyRevitLoader
{
    /// <summary>
    /// Keeps a script from raising <c>sys.setrecursionlimit</c> past what Revit's UI-thread stack survives.
    /// </summary>
    /// <remarks>
    /// Scripts run on Revit's UI thread, whose 1 MB stack cannot be enlarged. With a limit above
    /// <see cref="MaxRecursionLimit"/>, deep recursion through frames that hold exception handlers overflows
    /// the native stack and ends Revit with no managed exception. <see cref="Install"/> replaces the engine's
    /// <c>sys.setrecursionlimit</c> so a request above the maximum is applied as the maximum and one warning
    /// goes to the engine's error stream; <c>sys.getrecursionlimit</c> then reports the applied value.
    /// Invariant: <see cref="MaxRecursionLimit"/> equals the <c>RecursionLimit</c> engine flag the runtime
    /// creates its engines with, and is never below the agent runner's traced-run limit.
    /// Note: the engine's own <c>RecursionLimit</c> option is not routed through the replaced function, so
    /// engine creation is unaffected. The warning is once per <see cref="Reset"/>, which the runtime calls
    /// before each script run so a cached engine warns once per run.
    /// </remarks>
    public sealed class RecursionLimitGuard
    {
        public const int MaxRecursionLimit = 1000;

        private readonly ScriptEngine _engine;
        private readonly object _setRecursionLimit;
        private bool _warned;

        private RecursionLimitGuard(ScriptEngine engine, object setRecursionLimit)
        {
            _engine = engine;
            _setRecursionLimit = setRecursionLimit;
        }

        /// <summary>
        /// Replaces <c>sys.setrecursionlimit</c> in <paramref name="engine"/> with the capped version.
        /// </summary>
        public static RecursionLimitGuard Install(ScriptEngine engine)
        {
            var sys = engine.GetSysModule();
            var guard = new RecursionLimitGuard(engine, sys.GetVariable("setrecursionlimit"));
            sys.SetVariable("setrecursionlimit", new Action<int>(guard.SetRecursionLimit));
            return guard;
        }

        /// <summary>
        /// Allows the next over-limit request to warn again.
        /// </summary>
        public void Reset()
        {
            _warned = false;
        }

        private void SetRecursionLimit(int requested)
        {
            var applied = Math.Min(requested, MaxRecursionLimit);
            _engine.Operations.Invoke(_setRecursionLimit, applied);
            if (requested <= MaxRecursionLimit || _warned)
                return;

            _warned = true;
            var errors = _engine.Runtime.IO.ErrorWriter;
            errors.WriteLine(
                "Warning: sys.setrecursionlimit({0}) was capped to {1}. Deeper recursion overflows Revit's "
                + "1 MB UI-thread stack and closes Revit without an error.", requested, applied);
            errors.Flush();
        }
    }
}
