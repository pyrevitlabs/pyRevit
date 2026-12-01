# IronPython 3.4.2 drop-in assemblies

`IronPython.dll` and `Microsoft.Dynamic.dll` built from upstream IronPython 3.4.2 and DLR
1.3.5 with the fixes below. The pyRevit build copies them over the NuGet
`IronPython` 3.4.2 / `DynamicLanguageRuntime` 1.3.5 assemblies it deploys to
`bin/<netfx|netcore>/engines/IPY342` (see `dev/pyRevitLoader/Directory.Build.targets`).
Every other IronPython and DLR assembly still comes from NuGet.

They keep the upstream identity (`Version=3.4.2.0` / `1.3.5.0`,
`PublicKeyToken=7f709c5b713576e1`), signed with the `Build/Key.snk` the upstream
repositories ship, so they load wherever the NuGet assemblies do.

## Fixes

- **Rethrow outside the catch block.** Each Python frame used to rethrow an exception from
  inside a `catch`, which on .NET nests a new exception dispatch on the stack being
  unwound, about 12 KB per frame. An exception raised about 100 calls deep overflowed
  Revit's 1 MB main thread and crashed Revit. Both the DLR interpreter and IronPython's
  compiled frames now leave the catch block first and rethrow with `ExceptionDispatchInfo`.
- **Recursion check on light-throw targets.** After more than 20 exceptions passed through a
  function, IronPython swapped in a target without the recursion check, so the next deep
  recursion ignored the limit and overflowed the stack.
- **Recursion enforcement toggles.** Setting the recursion limit to or from `2**31 - 1` (no
  limit) never added or removed the check on existing code, so a function first called while
  there was no limit stayed unchecked afterwards. Port of
  IronLanguages/ironpython3#2125, which upstream merged after 3.4.2.
- **Getter errors during binding resolution.** `CustomTypeDescHelpers.GetPropertiesImpl` read
  every attribute of a Python object to learn its type, once per WPF binding, and a getter
  that raised propagated out of `Window.Show()` (#4161). The read is now guarded: a getter
  that throws is typed `object`, while fatal exceptions, `SystemExit` and `KeyboardInterrupt`
  still propagate. Each property is still read once per binding resolution (#4155).

## Sources

| Assembly | Repository | Branch | Commit |
|---|---|---|---|
| `IronPython.dll` | `pyrevitlabs/ironpython3`, from upstream tag `v3.4.2` (`f5bb69b2`) | `fix/customtypedesc-getproperties-v342`, on top of `v3.4.2-rethrow-fix` (`f88f7bf9b3a0bbc462ed97f2da2b096873570c9a`) | `af7003a52315e49eb82f27b754d35665f2436dd3` |
| `Microsoft.Dynamic.dll` | `pyrevitlabs/dlr`, from upstream tag `v1.3.5` (`7e887d98`) | `v1.3.5-rethrow-fix` | `52a513e84329ae764ae25e676e9e1185c344e5f2` |

Build the DLR at the `v1.3.5-rethrow-fix` tip `52a513e8`; the ironpython3 gitlink for `Src/DLR` points elsewhere.

The first three fixes are also on `fix/rethrow-stack-depth` in the `dev/modules/pyRevitLabs.dlr` and
`dev/modules/pyRevitLabs.ironpython2` forks the IronPython 2.7.12 engine is built from; the
binding-resolution getter guard is IronPython 3-only. The `pyRevitLabs.dlr3` and
`pyRevitLabs.ironpython3` submodules are not part of the build; `pyRevitLabs.ironpython3` tracks
the patched commit above and `pyRevitLabs.dlr3` stays unpatched.

## Rebuild

```powershell
git clone -b fix/customtypedesc-getproperties-v342 https://github.com/pyrevitlabs/ironpython3 ipy342
git clone -b v1.3.5-rethrow-fix https://github.com/pyrevitlabs/dlr ipy342/Src/DLR
cd ipy342/Src/IronPython
dotnet build IronPython.csproj -c Release -f net462
dotnet build IronPython.csproj -c Release -f net8.0
```

Copy `ipy342/bin/Release/<tfm>/IronPython.dll` and
`ipy342/Src/DLR/bin/Release/<tfm>/Microsoft.Dynamic.dll` into `net462/` and `net8.0/`.

## SHA-256

```text
4e52c64d2f41cf2eb804efea9f49276a3d2b9640077b1270c3fe86b566a540a9  net462/IronPython.dll
489b7291015d2057f1b3c8ba61cafa99693c310995d9c6e817ceb14b5f7be13a  net462/Microsoft.Dynamic.dll
8f1e33a1c45e9a1935975c314b15f8b566444f5a564428cb501a2b184cf59e0c  net8.0/IronPython.dll
f3ff594dc0324cd09d165bfd26fc856062aee5ff79bf601368a004f1f7f3fc6d  net8.0/Microsoft.Dynamic.dll
```

Builds are not byte-for-byte reproducible, so a rebuild gives different hashes; update this
list with the files you commit.
