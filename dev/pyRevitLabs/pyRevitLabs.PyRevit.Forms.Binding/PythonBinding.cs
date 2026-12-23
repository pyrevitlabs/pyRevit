using System;
using System.Collections.Generic;
using Python.Runtime;
using Python.Runtime.Codecs;

namespace PyRevitLabs.PyRevit.Forms.Binding {
    /// <summary>
    /// Shows plain Python data to WPF under pythonnet the way IronPython does: Python sequences
    /// become live <see cref="PythonListProxy"/> collections and plain Python objects become
    /// <see cref="PythonObjectProxy"/> property bags, while every value WPF hands back to Python
    /// is the original Python object.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The conversions are pythonnet codecs, registered by the CPython engine before the first
    /// script runs (see <see cref="RegisterConversions"/>), so they apply to every CPython script
    /// in the process, not only to forms. They claim only the CLR targets
    /// <see cref="object"/> (plain class instances, namedtuples, and exact <c>int</c>s, which
    /// become <see cref="int"/> or <see cref="long"/> as under IronPython) and the non-generic
    /// <c>IEnumerable</c>, <c>IList</c> and <c>ICollection</c> (iterables other than strings),
    /// plus, once <see cref="RegisterRoots"/> is called, reference types that a Python form's
    /// native root satisfies. Python lists and dicts passed as <see cref="object"/> stay pythonnet
    /// <see cref="PyObject"/>s; <see cref="ListSource"/> and <see cref="DictSource"/> convert them
    /// explicitly for a binding target, a dict then binding its keys as <c>{Binding key}</c> and
    /// <c>{Binding [key]}</c>.
    /// </para>
    /// <para>
    /// Important: every proxy member takes the GIL itself, because WPF reaches them on the UI
    /// thread while pythonnet has released the GIL around the CLR call that triggered WPF.
    /// A thread that holds the GIL while blocking on the UI thread deadlocks against them.
    /// For the same reason the registration lock is never held while Python code runs.
    /// </para>
    /// </remarks>
    public static class PythonBinding {
        internal const int ItemsKind = 1;
        internal const int ObjectKind = 2;
        internal const int IntegerKind = 4;

        private const string HelperSource = @"
from collections.abc import Mapping as _Mapping

_HEAPTYPE = 1 << 9
_OPAQUE = (str, bytes, bytearray, int, float, complex, list, dict, set, frozenset, type, BaseException)


def _declares(cls, name):
    return any(name in vars(klass) for klass in cls.__mro__[:-1])


def classify(cls):
    if cls is int:
        return 4
    if issubclass(cls, (str, bytes, bytearray)):
        return 0
    kinds = 0
    if _declares(cls, '__iter__') or _declares(cls, '__getitem__'):
        kinds |= 1
    if cls.__flags__ & _HEAPTYPE and not _declares(cls, '__call__'):
        if issubclass(cls, tuple):
            if hasattr(cls, '_fields'):
                kinds |= 2
        elif not kinds & 1 and not issubclass(cls, _OPAQUE):
            kinds |= 2
    return kinds


def is_live_sequence(value):
    return isinstance(value, (list, tuple, range)) or (
        hasattr(type(value), '__len__') and hasattr(type(value), '__getitem__')
        and not isinstance(value, _Mapping)
    )


def snapshot(value):
    return list(value)


def names(value):
    if isinstance(value, dict):
        return [name for name in value if isinstance(name, str) and not name.startswith('_')]
    found = {}
    kind = type(value)
    for name in getattr(kind, '_fields', ()):
        found[name] = None
    state = getattr(value, '__dict__', None)
    if isinstance(state, dict):
        for name in state:
            found[name] = None
    for klass in kind.__mro__:
        for name, member in vars(klass).items():
            if isinstance(member, property):
                found[name] = None
    return [name for name in found if isinstance(name, str) and not name.startswith('_')]
";

        private static readonly object Gate = new object();
        private static PythonCodec codec;
        private static PyObject helpers;
        private static PyObject adaptHook;
        private static PyObject modelHook;
        private static PyObject rootTypeHook;
        private static PyObject rootHook;
        private static PyObject boolType;

        /// <summary>
        /// Installs the codecs once per interpreter and replaces the Python hooks.
        /// </summary>
        /// <param name="adapt">
        /// Called with each plain Python object converted to <see cref="object"/>; returns a CLR
        /// object to use instead (pyRevit's Reactive models return their managed binding model),
        /// or <c>None</c> to use a <see cref="PythonObjectProxy"/>.
        /// </param>
        /// <param name="findModel">
        /// Called with a <see cref="BindingModel"/> going back to Python; returns the Python
        /// model it represents, or <c>None</c> to pass the managed object through.
        /// </param>
        /// <remarks>
        /// Safe to call again, for example when <c>pyrevit.forms</c> is re-imported after a
        /// Reload: the codecs stay registered and only the hooks change. Codecs registered
        /// after other conversions took place apply to them too, because registration clears
        /// pythonnet's conversion caches.
        /// pythonnet's generic list, sequence and iterable decoders are registered with them,
        /// so a Python list passed where <c>IEnumerable&lt;T&gt;</c>, <c>ICollection&lt;T&gt;</c> or
        /// <c>IList&lt;T&gt;</c> is expected, such as <c>List&lt;string&gt;.AddRange</c>, converts as
        /// it does under IronPython.
        /// </remarks>
        public static void Register(PyObject adapt, PyObject findModel) {
            using (Py.GIL()) {
                lock (Gate) {
                    adaptHook = Callable(adapt);
                    modelHook = Callable(findModel);
                }
                InstallCodecs();
            }
        }

        /// <summary>
        /// Installs the codecs once per interpreter without touching the hooks, so conversions
        /// behave the same in every CPython script whether or not <c>pyrevit.forms</c> was imported.
        /// </summary>
        /// <remarks>
        /// The CPython engine calls this once the interpreter is up, before any script runs;
        /// <see cref="Register"/> repeats it as a fallback. Without hooks, plain Python objects
        /// converted to <see cref="object"/> become <see cref="PythonObjectProxy"/>s.
        /// </remarks>
        public static void RegisterConversions() {
            using (Py.GIL())
                InstallCodecs();
        }

        private static void InstallCodecs() {
            if (codec != null)
                return;
            var installedHelpers = PyModule.FromString("pyrevit_forms_binding", HelperSource);
            PyObject installedBoolType;
            using (var builtins = Py.Import("builtins"))
                installedBoolType = builtins.GetAttr("bool");
            var installed = new PythonCodec();
            lock (Gate) {
                if (codec != null)
                    return;
                helpers = installedHelpers;
                boolType = installedBoolType;
                codec = installed;
            }
            PyObjectConversions.RegisterDecoder(installed);
            PyObjectConversions.RegisterEncoder(installed);
            ListDecoder.Register();
            SequenceDecoder.Register();
            IterableDecoder.Register();
            PythonEngine.AddShutdownHandler(Reset);
        }

        /// <summary>
        /// Lets a CLR parameter or property whose type a Python form's native root satisfies, such
        /// as <c>Window.Owner</c> or <c>WindowInteropHelper(Window)</c>, accept the Python form
        /// itself, as IronPython does for its CLR-derived windows.
        /// </summary>
        /// <param name="rootTypeOf">
        /// Called once per Python class and CLR target type; returns the CLR type of the native
        /// root its instances own, or <c>None</c> for classes that own none.
        /// </param>
        /// <param name="rootOf">Called with a form; returns its current native root, or <c>None</c>.</param>
        /// <remarks>
        /// Targets typed <see cref="object"/> and the collection interfaces keep the conversions
        /// described on this class, so a form stored in <c>Tag</c> or <c>DataContext</c> still comes
        /// back to Python as itself. Safe to call again; later hooks replace earlier ones, but
        /// pythonnet keeps the per-type answers of <paramref name="rootTypeOf"/> it already cached.
        /// </remarks>
        public static void RegisterRoots(PyObject rootTypeOf, PyObject rootOf) {
            using (Py.GIL()) {
                lock (Gate) {
                    rootTypeHook = Callable(rootTypeOf);
                    rootHook = Callable(rootOf);
                }
            }
        }

        private static PyObject Callable(PyObject hook) {
            return hook == null || hook.IsNone() ? null : hook;
        }

        private static void Reset() {
            lock (Gate) {
                codec = null;
                helpers = null;
                adaptHook = null;
                modelHook = null;
                rootTypeHook = null;
                rootHook = null;
                boolType = null;
            }
        }

        internal static int Classify(PyType type) {
            using (var kinds = helpers.InvokeMethod("classify", type))
                return kinds.As<int>();
        }

        /// <summary>Returns the CLR type of the native root owned by instances of <paramref name="type"/>, or null.</summary>
        /// <remarks>Requires the GIL.</remarks>
        internal static Type RootTypeOf(PyType type) {
            var hook = rootTypeHook;
            if (hook == null)
                return null;
            using (var rootType = hook.Invoke(type))
                return rootType.IsNone() ? null : rootType.AsManagedObject(typeof(Type)) as Type;
        }

        /// <summary>Returns the native root currently owned by <paramref name="value"/>, or null.</summary>
        /// <remarks>Requires the GIL.</remarks>
        internal static object RootOf(PyObject value) {
            var hook = rootHook;
            if (hook == null)
                return null;
            using (var root = hook.Invoke(value))
                return root.IsNone() ? null : root.AsManagedObject(typeof(object));
        }

        /// <summary>True for a dict or a dict subclass such as <c>OrderedDict</c> or <c>Counter</c>.</summary>
        /// <remarks>Requires the GIL. Runs no Python code, so it is safe under a lock.</remarks>
        internal static bool IsDict(PyObject value) {
            using (var sample = new PyDict())
            using (var dictType = sample.GetPythonType())
                return value.IsInstance(dictType);
        }

        internal static bool IsLiveSequence(PyObject value) {
            using (var live = helpers.InvokeMethod("is_live_sequence", value))
                return live.IsTrue();
        }

        internal static PyObject Snapshot(PyObject value) {
            return helpers.InvokeMethod("snapshot", value);
        }

        internal static List<string> NamesOf(PyObject value) {
            var result = new List<string>();
            using (var names = helpers.InvokeMethod("names", value)) {
                var count = names.Length();
                for (var index = 0; index < count; index++) {
                    using (var name = names.GetItem(index))
                        result.Add(name.As<string>());
                }
            }
            return result;
        }

        /// <summary>Converts a plain Python object for a CLR <see cref="object"/> target.</summary>
        /// <remarks>Requires the GIL. Takes ownership of <paramref name="value"/>.</remarks>
        internal static object AdaptObject(PyObject value) {
            var hook = adaptHook;
            if (hook != null) {
                using (var adapted = hook.Invoke(value)) {
                    if (!adapted.IsNone() && adapted.Handle != value.Handle) {
                        var managed = adapted.AsManagedObject(typeof(object));
                        if (!(managed is PyObject)) {
                            value.Dispose();
                            return managed;
                        }
                    }
                }
            }
            return PythonObjectProxy.For(value);
        }

        /// <summary>
        /// Returns the live list proxy WPF sees for <paramref name="items"/>, for a CLR
        /// <see cref="object"/> target such as <c>DataContext</c> that would otherwise receive a
        /// pythonnet object, so bindings to <c>Count</c> or an index work as on an IronPython list.
        /// </summary>
        /// <remarks>
        /// The proxy goes back to Python as <paramref name="items"/> wherever a value is read
        /// as <see cref="object"/>.
        /// </remarks>
        public static PythonListProxy ListSource(PyObject items) {
            using (Py.GIL())
                return PythonListProxy.For(items);
        }

        /// <summary>
        /// Returns the property bag WPF sees for the plain dict <paramref name="data"/>, for a CLR
        /// <see cref="object"/> target such as <c>DataContext</c>, so <c>{Binding key}</c> and
        /// <c>{Binding [key]}</c> read and write its string keys.
        /// </summary>
        /// <remarks>
        /// Dicts are not converted automatically: a dict passed to any other CLR <see cref="object"/>
        /// parameter stays a pythonnet <see cref="PyObject"/>, so CLR code that inspects it, such as
        /// <c>PythonTableData.ToDictionary</c>, keeps working. The proxy goes back to Python as
        /// <paramref name="data"/>.
        /// </remarks>
        public static PythonObjectProxy DictSource(PyObject data) {
            using (Py.GIL())
                return PythonObjectProxy.For(data);
        }

        /// <summary>Returns the Python model behind a managed binding model, or null.</summary>
        /// <remarks>Requires the GIL.</remarks>
        internal static PyObject FindModel(object model) {
            var hook = modelHook;
            if (hook == null)
                return null;
            using (var native = PyObject.FromManagedObject(model)) {
                var found = hook.Invoke(native);
                if (found.IsNone()) {
                    found.Dispose();
                    return null;
                }
                return found;
            }
        }

        /// <summary>
        /// Converts a Python value read by WPF into the CLR value bindings, triggers, sorting
        /// and converters expect.
        /// </summary>
        /// <remarks>
        /// Requires the GIL. Takes ownership of <paramref name="value"/>. <c>bool</c> becomes
        /// <see cref="bool"/>, <c>int</c> becomes <see cref="int"/> or, outside its range,
        /// <see cref="long"/>, <c>float</c> becomes <see cref="double"/>, <c>str</c> becomes
        /// <see cref="string"/>, <c>None</c> becomes null, lists and tuples become
        /// <see cref="PythonListProxy"/>, as do other plain iterables (sets, ranges, generators,
        /// instances defining <c>__iter__</c>) copied, dicts become a <see cref="PythonObjectProxy"/> over
        /// their string keys, and everything else converts as a CLR
        /// <see cref="object"/> argument would.
        /// </remarks>
        internal static object ToClr(PyObject value) {
            if ((PyList.IsListType(value) || PyTuple.IsTupleType(value)) && !value.HasAttr("_fields"))
                return PythonListProxy.For(value);
            if (PyDict.IsDictType(value))
                return PythonObjectProxy.For(value);
            if (IsPlainIterable(value))
                return PythonListProxy.For(value);
            using (value) {
                if (value.IsNone())
                    return null;
                if (value.IsInstance(boolType))
                    return value.IsTrue();
                if (PyInt.IsIntType(value))
                    return ToClrInteger(value);
                if (PyFloat.IsFloatType(value))
                    return value.As<double>();
                if (PyString.IsStringType(value))
                    return value.As<string>();
                return value.AsManagedObject(typeof(object));
            }
        }

        private static bool IsPlainIterable(PyObject value) {
            using (var type = value.GetPythonType())
                return (Classify(type) & (ItemsKind | ObjectKind)) == ItemsKind;
        }

        private static object ToClrInteger(PyObject value) {
            return TryToClrInteger(value, out var result) ? result : value.AsManagedObject(typeof(object));
        }

        /// <summary>Converts a Python int to <see cref="int"/>, or <see cref="long"/> outside its range.</summary>
        /// <remarks>Requires the GIL. False when the value does not fit a <see cref="long"/>.</remarks>
        internal static bool TryToClrInteger(PyObject value, out object result) {
            using (var bits = value.InvokeMethod("bit_length")) {
                var length = bits.As<int>();
                if (length > 64 || length == 64 && !IsInt64MinValue(value)) {
                    result = null;
                    return false;
                }
            }
            var number = value.As<long>();
            result = number >= int.MinValue && number <= int.MaxValue ? (object)(int)number : number;
            return true;
        }

        private static bool IsInt64MinValue(PyObject value) {
            using (var minimum = new PyInt(long.MinValue)) {
                return value.Equals(minimum);
            }
        }

        /// <summary>
        /// Converts a value WPF writes back into the Python value to store, unwrapping proxies
        /// and managed binding models to their original Python objects.
        /// </summary>
        /// <remarks>Requires the GIL.</remarks>
        internal static PyObject ToPython(object value) {
            switch (value) {
                case null:
                    return PyObject.FromManagedObject(null);
                case IPythonValue python:
                    return python.Source;
                case BindingModel model:
                    return FindModel(model) ?? PyObject.FromManagedObject(model);
                default:
                    return value.ToPython();
            }
        }

        /// <summary>
        /// Disposes a value returned by <see cref="ToPython"/> that the caller owns, and leaves
        /// the source of a proxy alone.
        /// </summary>
        /// <remarks>Requires the GIL.</remarks>
        internal static void Release(object value, PyObject python) {
            if (!(value is IPythonValue))
                python.Dispose();
        }
    }
}
