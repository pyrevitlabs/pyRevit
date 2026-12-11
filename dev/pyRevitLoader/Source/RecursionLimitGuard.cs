using System;
using System.Runtime.CompilerServices;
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
    /// goes to the script's <c>sys.stderr</c>, or to the engine's error stream when writing there fails, so
    /// <c>setrecursionlimit</c> never raises because of the warning; <c>sys.getrecursionlimit</c> then reports
    /// the applied value.
    /// Invariant: <see cref="MaxRecursionLimit"/> is the <c>RecursionLimit</c> engine option the runtime and
    /// the interactive shell create their engines with.
    /// Note: the engine's own <c>RecursionLimit</c> option is not routed through the replaced function, so
    /// engine creation is unaffected. The warning is shown once per <see cref="Reset()"/>: the runtime and the
    /// smart button, combo box and checkbox executors reset before each script run and before each change
    /// handler; the interactive shell never resets, so it warns once per shell session. Hosts that do not
    /// show the script's <c>sys.stderr</c> do not show the warning.
    /// Note: the replacement is a delegate, so it has no <c>__name__</c> or <c>__doc__</c>; keyword calls bind
    /// through its <c>limit</c> parameter. A script that calls <c>reload(sys)</c> or creates its own engine is
    /// not guarded.
    /// </remarks>
    public sealed class RecursionLimitGuard
    {
        public const int MaxRecursionLimit = 1000;

        private static readonly ConditionalWeakTable<ScriptEngine, RecursionLimitGuard> Guards =
            new ConditionalWeakTable<ScriptEngine, RecursionLimitGuard>();

        /// <summary>
        /// Shape of the replacement function; the parameter is named <c>limit</c> so keyword calls bind.
        /// </summary>
        public delegate void SetRecursionLimitHandler(int limit);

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
            sys.SetVariable("setrecursionlimit", new SetRecursionLimitHandler(guard.SetRecursionLimit));
            Guards.Remove(engine);
            Guards.Add(engine, guard);
            return guard;
        }

        /// <summary>
        /// Allows the next over-limit request to warn again.
        /// </summary>
        public void Reset()
        {
            _warned = false;
        }

        /// <summary>
        /// Calls <see cref="Reset()"/> on the guard installed in <paramref name="engine"/>, if any.
        /// </summary>
        public static void Reset(ScriptEngine engine)
        {
            if (engine != null && Guards.TryGetValue(engine, out var guard))
                guard.Reset();
        }

        private void WriteWarning(string message)
        {
            try
            {
                var stderr = _engine.GetSysModule().GetVariable("stderr");
                _engine.Operations.InvokeMember(stderr, "write", message + "\n");
            }
            catch (Exception)
            {
                try
                {
                    var errors = _engine.Runtime.IO.ErrorWriter;
                    errors.WriteLine(message);
                    errors.Flush();
                }
                catch (Exception)
                {
                    return;
                }
            }
        }

        private void SetRecursionLimit(int requested)
        {
            var applied = Math.Min(requested, MaxRecursionLimit);
            _engine.Operations.Invoke(_setRecursionLimit, applied);
            if (requested <= MaxRecursionLimit || _warned)
                return;

            _warned = true;
            var message = string.Format(
                "Warning: sys.setrecursionlimit({0}) was capped to {1}. Deeper recursion overflows Revit's "
                + "1 MB UI-thread stack and closes Revit without an error.", requested, applied);
            WriteWarning(message);
        }
    }
}
