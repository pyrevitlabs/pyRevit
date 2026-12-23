"""Regenerate the Revit API change catalog used by check_revit_api_compat.py.

This is an on-demand maintenance step, never part of a normal lint run: the
linter reads the committed ``pyrevitlib/pyrevit/agent/revit_api_catalog.json`` and works
offline. Rerun this when a new Revit release (or a point release that
deprecates API) ships, then commit the regenerated catalog:

    pip install dnfile pefile
    python dev/checks/build_revit_api_catalog.py

Ground truth is the shipped API itself, not scraped documentation: for every
Revit year the earliest and the newest stable ``Nice3point.Revit.Api.RevitAPI``
and ``...RevitAPIUI`` NuGet packages are downloaded (they carry Autodesk's
``RevitAPI.dll`` / ``RevitAPIUI.dll``), the public API surface is read from
the assembly metadata with ``dnfile``, and the years are diffed. That yields,
per type and member, the exact years it exists, the first year it carries
``[Obsolete]`` (with Autodesk's message, which usually names the
replacement), and overloads whose Revit-typed parameters went away while the
member name survived (e.g. ``BindingMap.Insert(..., BuiltInParameterGroup)``).

The .NET 8 base-class and Windows Desktop (WPF/WinForms) reference packs are
read too: an instance member name that also exists on a .NET type (e.g.
``ShowDialog``, ``FileName``, ``GetData``) is marked ``bcl`` so the linter
does not mistake ``dialog.ShowDialog()`` for a Revit API call.

Human knowledge the assemblies cannot express - pyRevit helper functions,
fix wording, ambiguity tiers, .NET runtime and engine entries - lives in the
hand-edited ``revit_api_catalog/overrides.json``, which the linter merges at
run time, so editing it needs no regeneration.

Important:
    A year counts as available only when the first and the last update of
    that year both have the API, because users run any update. Years where
    only one of them has it are recorded under ``partial``; the linter treats
    them as missing, since a ``HOST_APP`` year check cannot tell updates apart.

    The Nice3point package this generator reads has no Revit 2022.0.x build:
    its earliest 2022 sample is 2022.1,
    so members added in 2022.1 would look available for all of 2022. Pass the
    lowest 2022 build, 2022.0.0 (22.0.0.348), as an extra first sample: the signed
    DLLs of the ``Autodesk.Revit.SDK`` 2022.0.0 package on nuget.org, extracted into an
    empty folder (``RevitAPIUI.dll`` is read from the same folder). A later 2022.0.x
    install has APIs that 2022.0.0 lacks, so do not sample one:

        python dev/checks/build_revit_api_catalog.py --extra-sample 2022=<SDK 2022.0.0 folder>/RevitAPI.dll

    Its file version is recorded under ``packages["2022"]["extra"]``. The
    generator warns about any year whose earliest sample is not ``YEAR.0.x``.

    Presence includes inherited members: Autodesk moves members between a
    class and its base (``*EditScope.IsPermitted`` went to ``EditScope`` in
    2022), which is not a removal for callers.
"""

import argparse
import datetime
import io
import json
import sys
import tempfile
import time
import urllib.request
import zipfile
from pathlib import Path

CATALOG_PATH = (
    Path(__file__).resolve().parents[2]
    / "pyrevitlib"
    / "pyrevit"
    / "agent"
    / "revit_api_catalog.json"
)
SCHEMA_VERSION = 1
FIRST_YEAR = 2021
NUGET_INDEX = "https://api.nuget.org/v3-flatcontainer/{id}/index.json"
NUGET_PACKAGE = "https://api.nuget.org/v3-flatcontainer/{id}/{ver}/{id}.{ver}.nupkg"
PACKAGES = {
    "RevitAPI": "nice3point.revit.api.revitapi",
    "RevitAPIUI": "nice3point.revit.api.revitapiui",
}
BCL_PACKAGES = {
    "Microsoft.NETCore.App": "microsoft.netcore.app.ref",
    "Microsoft.WindowsDesktop.App": "microsoft.windowsdesktop.app.ref",
}
BCL_MAJOR = 8
SURFACE_CACHE_FORMAT = 4
REVIT_NAMESPACE_PREFIX = "Autodesk.Revit."

_ELEMENT_TYPE_NAMES = {
    0x01: "System.Void",
    0x02: "System.Boolean",
    0x03: "System.Char",
    0x04: "System.SByte",
    0x05: "System.Byte",
    0x06: "System.Int16",
    0x07: "System.UInt16",
    0x08: "System.Int32",
    0x09: "System.UInt32",
    0x0A: "System.Int64",
    0x0B: "System.UInt64",
    0x0C: "System.Single",
    0x0D: "System.Double",
    0x0E: "System.String",
    0x16: "System.TypedReference",
    0x18: "System.IntPtr",
    0x19: "System.UIntPtr",
    0x1C: "System.Object",
}


class CatalogBuildError(Exception):
    """A regeneration input is missing or unreadable."""


def _stable_versions_per_year(package_id, years):
    """Return {year: [earliest, latest]} stable package versions (one if equal)."""
    with urllib.request.urlopen(NUGET_INDEX.format(id=package_id), timeout=60) as resp:
        versions = json.load(resp)["versions"]
    per_year = {}
    for version in versions:
        if "-" in version:
            continue
        parts = tuple(int(p) for p in version.split("."))
        year = parts[0]
        if year < FIRST_YEAR or (years and year not in years):
            continue
        per_year.setdefault(year, []).append((parts, version))
    result = {}
    for year, found in sorted(per_year.items()):
        found.sort()
        earliest, latest = found[0][1], found[-1][1]
        result[year] = [earliest] if earliest == latest else [earliest, latest]
    return result


def parse_extra_samples(values):
    """Parse ``YEAR=path/to/RevitAPI.dll`` options into ``{year: Path}``.

    Raises:
        CatalogBuildError: a value is not ``YEAR=path`` or a year repeats.
    """
    parsed = {}
    for value in values or []:
        year, separator, path = value.partition("=")
        if not separator or not year.strip().isdigit() or not path:
            raise CatalogBuildError("--extra-sample expects YEAR=path, got " + value)
        if int(year) in parsed:
            raise CatalogBuildError("one --extra-sample per year, got two for " + year)
        parsed[int(year)] = Path(path)
    return parsed


def _installed_assemblies(api_dll):
    """Return the RevitAPI/RevitAPIUI paths beside ``api_dll``, all of which must exist."""
    dlls = {assembly: api_dll.with_name(assembly + ".dll") for assembly in PACKAGES}
    for dll in dlls.values():
        if not dll.is_file():
            raise CatalogBuildError("missing " + str(dll))
    return dlls


def validate_extra_sample(year, api_dll):
    """Check an ``--extra-sample`` pair exists and is a build of ``year``.

    Raises:
        CatalogBuildError: a DLL is missing or its file version major is not
            ``year - 2000``.
    """
    for dll in _installed_assemblies(api_dll).values():
        major = _file_version(dll).split(".")[0]
        if major != str(year - 2000):
            raise CatalogBuildError("{} is Revit {}.x, not {}".format(dll, major, year))


def _dot_zero_prefixes(year):
    return ("{}.0.".format(year), "{}.0.".format(year - 2000))


def years_missing_a_dot_zero_sample(package_versions):
    """Return the years with no ``YEAR.0.x`` sample, extra samples included.

    NuGet versions read ``2022.0.x``; an installed assembly's file version
    reads ``22.0.x.y``.
    """
    return [
        year
        for year, versions in sorted(package_versions.items())
        if not any(
            versions.get(label)
            and all(
                v.startswith(_dot_zero_prefixes(year)) for v in versions[label].values()
            )
            for label in ("extra", "earliest")
        )
    ]


def missing_dot_zero_warning(year):
    """Return the warning text for a year with no ``YEAR.0.x`` sample."""
    return (
        "warning: earliest {0} sample is not {0}.0.x; members added in later "
        "updates look available all year. Pass --extra-sample {0}=RevitAPI.dll"
    ).format(year)


def _file_version(dll_path):
    """Return the Win32 file version string of an assembly.

    Raises:
        CatalogBuildError: pefile is missing or the file has no version info.
    """
    try:
        import pefile
    except ImportError:
        raise CatalogBuildError(
            "reading an installed assembly needs the 'pefile' package: "
            "pip install pefile"
        )
    try:
        pe = pefile.PE(str(dll_path), fast_load=True)
    except pefile.PEFormatError as err:
        raise CatalogBuildError("not a PE file: {} ({})".format(dll_path, err))
    try:
        pe.parse_data_directories(
            directories=[pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_RESOURCE"]]
        )
        info = pe.VS_FIXEDFILEINFO[0]
    except (AttributeError, IndexError):
        raise CatalogBuildError("no file version in " + str(dll_path))
    finally:
        pe.close()
    return "{}.{}.{}.{}".format(
        info.FileVersionMS >> 16,
        info.FileVersionMS & 0xFFFF,
        info.FileVersionLS >> 16,
        info.FileVersionLS & 0xFFFF,
    )


def _load_installed_surface(api_dll):
    """Merged surface and file versions of an installed RevitAPI/RevitAPIUI pair."""
    merged = {}
    versions = {}
    for assembly, dll in _installed_assemblies(api_dll).items():
        merged.update(read_surface(dll.read_bytes()))
        versions[assembly] = _file_version(dll)
    return merged, versions


def _download(package_id, version, cache_dir):
    """Return the cached .nupkg path, downloading it on first use."""
    target = cache_dir / "{}.{}.nupkg".format(package_id, version)
    if not target.exists():
        url = NUGET_PACKAGE.format(id=package_id, ver=version)
        print("  downloading {}".format(url), file=sys.stderr)
        with urllib.request.urlopen(url, timeout=300) as resp:
            data = resp.read()
        target.write_bytes(data)
    return target


def _assembly_bytes(nupkg_path, assembly_name):
    """Read an assembly out of a .nupkg; FileNotFoundError if absent."""
    with zipfile.ZipFile(nupkg_path) as archive:
        for name in archive.namelist():
            if name.lower().endswith("/" + assembly_name.lower() + ".dll"):
                return archive.read(name)
    raise FileNotFoundError("{} not found in {}".format(assembly_name, nupkg_path))


class _SignatureReader:
    """Decodes ECMA-335 II.23.2 method signatures into parameter type names."""

    def __init__(self, blob, resolve_token):
        self._blob = blob
        self._pos = 0
        self._resolve_token = resolve_token

    def _byte(self):
        """Read one byte and advance."""
        value = self._blob[self._pos]
        self._pos += 1
        return value

    def _compressed(self):
        """Read an ECMA-335 compressed unsigned integer."""
        first = self._byte()
        if first & 0x80 == 0:
            return first
        if first & 0xC0 == 0x80:
            return ((first & 0x3F) << 8) | self._byte()
        return (
            ((first & 0x1F) << 24)
            | (self._byte() << 16)
            | (self._byte() << 8)
            | self._byte()
        )

    def _type_token(self):
        """Read a TypeDefOrRef coded token and resolve it to a name."""
        coded = self._compressed()
        return self._resolve_token(coded & 0x03, coded >> 2)

    def _type(self):
        """Read one encoded type and return its display name."""
        element = self._byte()
        if element in _ELEMENT_TYPE_NAMES:
            return _ELEMENT_TYPE_NAMES[element]
        if element in (0x1F, 0x20):
            self._type_token()
            return self._type()
        if element in (0x0F, 0x10, 0x45):
            return self._type()
        if element in (0x11, 0x12):
            return self._type_token()
        if element in (0x13, 0x1E):
            self._compressed()
            return "?"
        if element == 0x1D:
            return self._type() + "[]"
        if element == 0x14:
            inner = self._type()
            self._compressed()
            for _ in range(self._compressed()):
                self._compressed()
            for _ in range(self._compressed()):
                self._compressed()
            return inner + "[,]"
        if element == 0x15:
            self._byte()
            generic = self._type_token()
            args = [self._type() for _ in range(self._compressed())]
            return "{}<{}>".format(generic, ",".join(args))
        if element == 0x1B:
            self.method_params()
            return "fnptr"
        raise ValueError("unsupported element type 0x{:02x}".format(element))

    def method_params(self):
        """Return the parameter type names of a MethodDefSig/MethodRefSig."""
        callconv = self._byte()
        if callconv & 0x10:
            self._compressed()
        count = self._compressed()
        self._type()
        params = []
        for _ in range(count):
            if self._blob[self._pos] == 0x41:
                self._pos += 1
            params.append(self._type())
        return params


def _obsolete_message(blob):
    """Decode an ObsoleteAttribute blob's message; '' if it has none."""
    if len(blob) < 3 or blob[0:2] != b"\x01\x00":
        return ""
    if len(blob) == 4 and blob[2:4] == b"\x00\x00":
        return ""
    if blob[2] == 0xFF:
        return ""
    reader = _SignatureReader(blob, None)
    reader._pos = 2
    length = reader._compressed()
    start = reader._pos
    return blob[start : start + length].decode("utf-8", "replace").strip()


def _add_member(
    members, obsolete, name, kind, static, obsolete_key, overload=None, undecoded=False
):
    """Record one member (or one overload of a method) of a type.

    Invariant:
        A method counts as obsolete only when every overload is; the
        ``has_current_overload`` marker clears it after all are seen.
        ``undecoded_overload`` marks a method with an overload whose signature
        could not be read, so no overload fact is derived for it.
    """
    entry = members.setdefault(name, {"kind": kind, "static": static, "obsolete": None})
    if obsolete_key in obsolete and entry["obsolete"] is None:
        entry["obsolete"] = obsolete[obsolete_key]
    elif obsolete_key not in obsolete and kind == "method":
        entry["has_current_overload"] = True
    if overload is not None:
        entry.setdefault("overloads", []).append(overload)
    if undecoded:
        entry["undecoded_overload"] = True


def read_surface(dll_bytes):
    """Return the public API surface of one Revit assembly.

    Returns:
        (dict): ``{type_full_name: {"kind", "obsolete", "members"}}`` where
        members map name to ``{"kind", "static", "obsolete", "overloads"}``;
        ``obsolete`` is the attribute message (``""`` when it has none) or
        None, and ``overloads`` lists parameter-type-name lists.
    """
    import dnfile

    md = dnfile.dnPE(data=dll_bytes).net.mdtables
    if not md.TypeDef:
        return {}

    def table_name(coded):
        """Metadata table name a coded index points into."""
        return type(coded.table).__name__

    enclosing = {}
    if md.NestedClass:
        for row in md.NestedClass.rows:
            enclosing[row.NestedClass.row_index] = row.EnclosingClass.row_index

    typedefs = md.TypeDef.rows
    typeref_names = {}
    if md.TypeRef:
        for index, row in enumerate(md.TypeRef.rows, start=1):
            namespace = str(row.TypeNamespace or "")
            name = str(row.TypeName)
            typeref_names[index] = namespace + "." + name if namespace else name

    full_names = {}

    def full_name(index):
        """Namespace-qualified name of a TypeDef row, nesting included."""
        if index in full_names:
            return full_names[index]
        row = typedefs[index - 1]
        name = str(row.TypeName).split("`")[0]
        if index in enclosing:
            result = full_name(enclosing[index]) + "." + name
        else:
            namespace = str(row.TypeNamespace or "")
            result = namespace + "." + name if namespace else name
        full_names[index] = result
        return result

    def is_visible(index):
        """True if a TypeDef is public, including all enclosing types."""
        flags = typedefs[index - 1].Flags
        if index in enclosing:
            return bool(flags.tdNestedPublic) and is_visible(enclosing[index])
        return bool(flags.tdPublic)

    def resolve_token(tag, index):
        """Name of a TypeDef (tag 0) or TypeRef (tag 1) row; '?' otherwise."""
        if tag == 0:
            return full_name(index)
        if tag == 1:
            return typeref_names.get(index, "?")
        return "?"

    obsolete = {}
    if md.CustomAttribute:
        for row in md.CustomAttribute.rows:
            ctor = row.Type
            if table_name(ctor) != "MemberRef":
                continue
            klass = ctor.row.Class
            if table_name(klass) != "TypeRef":
                continue
            if typeref_names.get(klass.row_index) != "System.ObsoleteAttribute":
                continue
            blob = getattr(row.Value, "value", None)
            if blob is None:
                print(
                    "  skipped an unreadable [Obsolete] blob on {} #{}".format(
                        table_name(row.Parent), row.Parent.row_index
                    ),
                    file=sys.stderr,
                )
                continue
            message = _obsolete_message(bytes(blob))
            obsolete[(table_name(row.Parent), row.Parent.row_index)] = message

    accessors = {}
    if md.MethodSemantics:
        for row in md.MethodSemantics.rows:
            key = (table_name(row.Association), row.Association.row_index)
            accessors.setdefault(key, []).append(row.Method.row)

    def accessor_flags(key):
        """(public, static) of a property or event, from its accessors."""
        methods = accessors.get(key, [])
        public = any(m.Flags.mdPublic for m in methods)
        static = any(m.Flags.mdStatic for m in methods)
        return public, static

    surface = {}
    for index, row in enumerate(typedefs, start=1):
        if not is_visible(index):
            continue
        name = full_name(index)
        if not name.startswith(REVIT_NAMESPACE_PREFIX):
            continue
        base = ""
        if row.Extends and row.Extends.row_index:
            base = resolve_token(
                {"TypeDef": 0, "TypeRef": 1}.get(table_name(row.Extends), 2),
                row.Extends.row_index,
            )
        if row.Flags.tdInterface:
            kind = "interface"
        elif base == "System.Enum":
            kind = "enum"
        elif base == "System.MulticastDelegate":
            kind = "delegate"
        elif base == "System.ValueType":
            kind = "struct"
        else:
            kind = "class"
        members = {}

        for method_index in row.MethodList or []:
            method = method_index.row
            if not method.Flags.mdPublic:
                continue
            method_name = str(method.Name)
            if method.Flags.mdSpecialName and method_name not in (".ctor",):
                continue
            if method_name == ".cctor":
                continue
            try:
                params = _SignatureReader(
                    bytes(method.Signature.value), resolve_token
                ).method_params()
            except (ValueError, IndexError, AttributeError) as err:
                print(
                    "  undecodable signature of {}.{}: {}".format(
                        name, method_name, err
                    ),
                    file=sys.stderr,
                )
                params = None
            _add_member(
                members,
                obsolete,
                method_name,
                "method",
                bool(method.Flags.mdStatic),
                ("MethodDef", method_index.row_index),
                params,
                undecoded=params is None,
            )
        for field_index in row.FieldList or []:
            field = field_index.row
            if not field.Flags.fdPublic or str(field.Name) == "value__":
                continue
            _add_member(
                members,
                obsolete,
                str(field.Name),
                "field",
                bool(field.Flags.fdStatic),
                ("Field", field_index.row_index),
            )
        surface[name] = {
            "kind": kind,
            "base": base,
            "obsolete": obsolete.get(("TypeDef", index)),
            "members": members,
        }
        surface[name]["_index"] = index

    by_index = {info.pop("_index"): info for info in surface.values()}
    if md.PropertyMap:
        for row in md.PropertyMap.rows:
            info = by_index.get(row.Parent.row_index)
            if info is None:
                continue
            for prop_index in row.PropertyList or []:
                public, static = accessor_flags(("Property", prop_index.row_index))
                if not public:
                    continue
                member = info["members"].setdefault(
                    str(prop_index.row.Name),
                    {"kind": "property", "static": static, "obsolete": None},
                )
                key = ("Property", prop_index.row_index)
                if key in obsolete and member["obsolete"] is None:
                    member["obsolete"] = obsolete[key]
    if md.EventMap:
        for row in md.EventMap.rows:
            info = by_index.get(row.Parent.row_index)
            if info is None:
                continue
            for event_index in row.EventList or []:
                public, static = accessor_flags(("Event", event_index.row_index))
                if not public:
                    continue
                member = info["members"].setdefault(
                    str(event_index.row.Name),
                    {"kind": "event", "static": static, "obsolete": None},
                )
                key = ("Event", event_index.row_index)
                if key in obsolete and member["obsolete"] is None:
                    member["obsolete"] = obsolete[key]

    for info in surface.values():
        for member in info["members"].values():
            if member["kind"] == "method" and member.get("has_current_overload"):
                member["obsolete"] = None
            member.pop("has_current_overload", None)
    return surface


def read_member_names(dll_bytes):
    """Return every public member name declared by public types of an assembly."""
    import dnfile

    md = dnfile.dnPE(data=dll_bytes).net.mdtables
    if not md.TypeDef:
        return set()
    names = set()
    for row in md.TypeDef.rows:
        flags = row.Flags
        if not (flags.tdPublic or flags.tdNestedPublic):
            continue
        for method_index in row.MethodList or []:
            method = method_index.row
            if method.Flags.mdPublic or method.Flags.mdFamily:
                name = str(method.Name)
                for prefix in ("get_", "set_", "add_", "remove_"):
                    if method.Flags.mdSpecialName and name.startswith(prefix):
                        name = name[len(prefix) :]
                        break
                names.add(name)
        for field_index in row.FieldList or []:
            if field_index.row.Flags.fdPublic:
                names.add(str(field_index.row.Name))
    return names


def _load_bcl_names(cache_dir):
    """Public member names across the .NET {major} BCL and Windows Desktop packs."""
    names = set()
    sources = {}
    for label, package_id in BCL_PACKAGES.items():
        with urllib.request.urlopen(
            NUGET_INDEX.format(id=package_id), timeout=60
        ) as resp:
            versions = json.load(resp)["versions"]
        stable = [
            v for v in versions if "-" not in v and v.split(".")[0] == str(BCL_MAJOR)
        ]
        if not stable:
            raise CatalogBuildError(
                "NuGet has no stable {}.x release of {}".format(BCL_MAJOR, package_id)
            )
        version = max(stable, key=lambda v: tuple(int(p) for p in v.split(".")))
        sources[label] = version
        cached = cache_dir / "{}.{}.names.json".format(package_id, version)
        if cached.exists():
            names.update(json.loads(cached.read_text(encoding="utf-8")))
            continue
        nupkg = _download(package_id, version, cache_dir)
        package_names = set()
        with zipfile.ZipFile(nupkg) as archive:
            for entry in archive.namelist():
                if entry.startswith("ref/") and entry.endswith(".dll"):
                    try:
                        package_names |= read_member_names(archive.read(entry))
                    except Exception as err:  # noqa: BLE001
                        print("  skipped {}: {}".format(entry, err), file=sys.stderr)
        print(
            "  {} {}: {} member names".format(label, version, len(package_names)),
            file=sys.stderr,
        )
        cached.write_text(json.dumps(sorted(package_names)), encoding="utf-8")
        names |= package_names
    return names, sources


def _load_surface(package_versions, cache_dir):
    """Merged RevitAPI + RevitAPIUI surface for one set of package versions."""
    merged = {}
    for assembly, package_id in PACKAGES.items():
        version = package_versions[assembly]
        cached = cache_dir / "{}.{}.surface.json".format(package_id, version)
        if cached.exists():
            payload = json.loads(cached.read_text(encoding="utf-8"))
            if payload.get("format") == SURFACE_CACHE_FORMAT:
                merged.update(payload["surface"])
                continue
        nupkg = _download(package_id, version, cache_dir)
        started = time.time()
        surface = read_surface(_assembly_bytes(nupkg, assembly))
        print(
            "  {} {}: {} public types ({:.0f}s)".format(
                assembly, version, len(surface), time.time() - started
            ),
            file=sys.stderr,
        )
        cached.write_text(
            json.dumps({"format": SURFACE_CACHE_FORMAT, "surface": surface}),
            encoding="utf-8",
        )
        merged.update(surface)
    return merged


def _ranges(years):
    """Compress sorted years to inclusive ``[first, last]`` runs."""
    runs = []
    for year in sorted(years):
        if runs and year == runs[-1][1] + 1:
            runs[-1][1] = year
        else:
            runs.append([year, year])
    return runs


def _first_obsolete(per_year, years):
    """Return (first year, latest message) of an [Obsolete] that sticks."""
    since = None
    message = None
    for year in years:
        info = per_year.get(year)
        if info is None:
            continue
        if info["obsolete"] is not None:
            if since is None:
                since = year
            message = info["obsolete"] or message
        else:
            since = None
            message = None
    return since, message


def _find_member(surface, type_name, member_name):
    """Return a member's info on a type or its nearest declaring base, or None."""
    seen = set()
    while type_name in surface and type_name not in seen:
        seen.add(type_name)
        info = surface[type_name]
        if member_name in info["members"]:
            return info["members"][member_name]
        type_name = info.get("base") or ""
    return None


def _state(found):
    """Classify per-sample presence: 'full', 'partial' or None."""
    if all(found):
        return "full"
    return "partial" if any(found) else None


class _YearView:
    """Presence of types and members across the update samples of one year."""

    def __init__(self, samples):
        self.samples = samples
        self.latest = samples[-1]

    def type_state(self, type_name):
        """Presence of a type across the year's update samples."""
        return _state([type_name in s for s in self.samples])

    def type_info(self, type_name):
        """A type's info from the latest sample that has it."""
        for sample in reversed(self.samples):
            if type_name in sample:
                return sample[type_name]
        return None

    def member_state(self, type_name, member_name):
        """Presence of a member, inherited included, across the samples."""
        return _state([_find_member(s, type_name, member_name) for s in self.samples])

    def member_info(self, type_name, member_name):
        """A member's info from the latest sample that has it."""
        for sample in reversed(self.samples):
            info = _find_member(sample, type_name, member_name)
            if info is not None:
                return info
        return None

    def declared(self, type_name):
        """Member names the type itself declares in any sample."""
        names = set()
        for sample in self.samples:
            if type_name in sample:
                names.update(sample[type_name]["members"])
        return names


def _availability(states, all_years):
    """Turn {year: state} into catalog fields (``avail``/``partial`` runs)."""
    full = {y for y, state in states.items() if state == "full"}
    partial = {y for y, state in states.items() if state == "partial"}
    fields = {}
    if full != set(all_years):
        fields["avail"] = _ranges(full)
    if partial:
        fields["partial"] = _ranges(partial)
    return fields


def _overload_param_types(per_year, member_years):
    """Map Revit parameter types to the years an overload accepting them exists.

    Only types whose availability is narrower than the member's own years are
    kept: those mark overloads removed (or added) while the name survived.
    Overloads are read from each year's latest update. A member with an
    overload whose signature could not be read yields no facts: that overload
    may be the one that carries the type.
    """
    if any(info.get("undecoded_overload") for info in per_year.values()):
        return {}
    availability = {}
    for year, info in per_year.items():
        for params in info.get("overloads") or []:
            for param in params:
                base = param.rstrip("[],")
                if base.startswith(REVIT_NAMESPACE_PREFIX):
                    availability.setdefault(base, set()).add(year)
    return {
        param: _ranges(years)
        for param, years in sorted(availability.items())
        if years != member_years
    }


def build_catalog(samples, package_versions, bcl_names=frozenset(), bcl_sources=None):
    """Diff per-year update samples into the catalog document.

    Args:
        samples (dict[int, list[dict]]): per Revit year, surfaces of its
            update releases in release order (earliest first, latest last).
        package_versions (dict): per year, the package versions sampled;
            recorded so a reviewer can see what the catalog was built from.
        bcl_names (set[str]): .NET member names; matching instance names
            are marked ``bcl``.
        bcl_sources (dict): .NET reference pack versions, for the record.

    Invariant:
        A type appears under ``types`` when it, or one of its declared
        members, is not fully present (or not un-deprecated) in every
        cataloged year; unchanged types without changed members are omitted
        to keep the catalog reviewable. A member's availability counts
        inherited declarations, so moving a member to a base class is not a
        removal. ``bases`` maps every Revit class to its Revit base (latest
        year), unchanged ones included, so the linter can walk from any
        class to the base that declares a changed member. ``bcl_members``
        lists changed member names that .NET types share, too generic to
        attribute an untyped access to Revit.
    """
    years = sorted(samples)
    views = {y: _YearView(samples[y]) for y in years}
    type_names = sorted({n for y in years for s in samples[y] for n in s})
    types = {}
    bases = {}
    instance_members = {}
    for type_name in type_names:
        type_states = {y: views[y].type_state(type_name) for y in years}
        present = [y for y in years if type_states[y]]
        latest = views[max(present)].type_info(type_name)
        type_entry = {"kind": latest["kind"]}
        if latest.get("base", "").startswith(REVIT_NAMESPACE_PREFIX):
            bases[type_name] = latest["base"]
        type_entry.update(_availability(type_states, years))
        obsolete_since, obsolete_msg = _first_obsolete(
            {y: views[y].type_info(type_name) for y in present}, years
        )
        if obsolete_since:
            type_entry["obsolete"] = {"since": obsolete_since, "message": obsolete_msg}

        member_names = sorted(
            set().union(*(views[y].declared(type_name) for y in present))
        )
        members = {}
        for member_name in member_names:
            states = {}
            per_year = {}
            for y in present:
                state = views[y].member_state(type_name, member_name)
                if state:
                    states[y] = state
                    per_year[y] = views[y].member_info(type_name, member_name)
            member_years = {y for y, state in states.items() if state == "full"}
            sample = per_year[max(per_year)]
            entry = {}
            if member_years != {y for y in present if type_states[y] == "full"}:
                entry.update(_availability(states, years))
                entry.setdefault("avail", _ranges(member_years))
            since, message = _first_obsolete(per_year, years)
            if since:
                entry["obsolete"] = {"since": since, "message": message}
            if sample["kind"] == "method":
                overloads = _overload_param_types(per_year, set(per_year))
                if overloads:
                    entry["overload_params"] = overloads
            if not sample["static"] and member_name != ".ctor":
                index = instance_members.setdefault(member_name, {})
                index.setdefault("years", set()).update(member_years)
                index.setdefault("partial", set()).update(
                    y for y, state in states.items() if state == "partial"
                )
                index.setdefault("current_years", set()).update(
                    y for y, info in per_year.items() if info["obsolete"] is None
                )
                for year, info in per_year.items():
                    if info.get("undecoded_overload"):
                        index["undecoded"] = True
                    for params in info.get("overloads") or []:
                        for param in params:
                            base = param.rstrip("[],")
                            if base.startswith(REVIT_NAMESPACE_PREFIX):
                                index.setdefault("params", {}).setdefault(
                                    base, set()
                                ).add(year)
            if entry:
                entry["kind"] = sample["kind"]
                if sample["static"]:
                    entry["static"] = True
                members[member_name] = entry
        if members:
            type_entry["members"] = members
        if members or len(type_entry) > 1:
            types[type_name] = type_entry

    all_years = set(years)
    names = {}
    for member_name, index in sorted(instance_members.items()):
        entry = {}
        full = index["years"]
        if full != all_years:
            entry["avail"] = _ranges(full)
        partial = index["partial"] - full
        if partial:
            entry["partial"] = _ranges(partial)
        deprecated_years = full - index["current_years"]
        if deprecated_years:
            entry["obsolete_years"] = _ranges(deprecated_years)
        params = {
            param: _ranges(param_years)
            for param, param_years in sorted(index.get("params", {}).items())
            if param_years != full | partial and not index.get("undecoded")
        }
        if params:
            entry["overload_params"] = params
        if entry:
            if member_name in bcl_names:
                entry["bcl"] = True
            names[member_name] = entry

    return {
        "schema_version": SCHEMA_VERSION,
        "generated_on": datetime.date.today().isoformat(),
        "generator": "dev/checks/build_revit_api_catalog.py",
        "years": years,
        "packages": {
            str(year): versions for year, versions in sorted(package_versions.items())
        },
        "bcl_packages": bcl_sources or {},
        "bases": dict(sorted(bases.items())),
        "bcl_members": sorted(
            {m for entry in types.values() for m in entry.get("members", {})}
            & set(bcl_names)
        ),
        "types": types,
        "instance_members": names,
    }


def main():
    """Download, diff and write the catalog; returns a process exit code."""
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument(
        "--years",
        type=int,
        nargs="*",
        help="Revit years to include (default: every year >= {} on NuGet)".format(
            FIRST_YEAR
        ),
    )
    parser.add_argument(
        "--cache-dir",
        type=Path,
        default=Path(tempfile.gettempdir()) / "pyrevit-revit-api-catalog",
        help="where downloaded packages and extracted surfaces are cached",
    )
    parser.add_argument(
        "--extra-sample",
        action="append",
        metavar="YEAR=RevitAPI.dll",
        help="RevitAPI.dll of the lowest YEAR.0 build, sampled first for that year "
        "(RevitAPIUI.dll is read beside it); for 2022 use the Autodesk.Revit.SDK "
        "2022.0.0 DLLs (22.0.0.348), not a later install; one per year",
    )
    parser.add_argument("--output", type=Path, default=CATALOG_PATH)
    args = parser.parse_args()

    try:
        extra_samples = parse_extra_samples(args.extra_sample)
        for year, api_dll in extra_samples.items():
            validate_extra_sample(year, api_dll)
    except CatalogBuildError as err:
        print("error: {}".format(err), file=sys.stderr)
        return 2

    try:
        import dnfile  # noqa: F401
    except ImportError:
        print(
            "error: regeneration needs the 'dnfile' package: pip install dnfile",
            file=sys.stderr,
        )
        return 2

    args.cache_dir.mkdir(parents=True, exist_ok=True)
    wanted = set(args.years or [])
    per_package = {
        assembly: _stable_versions_per_year(package_id, wanted)
        for assembly, package_id in PACKAGES.items()
    }
    years = sorted(set.intersection(*(set(v) for v in per_package.values())))
    if not years:
        print("error: no Revit API packages found", file=sys.stderr)
        return 2

    unknown = sorted(set(extra_samples) - set(years))
    if unknown:
        print(
            "error: --extra-sample year not generated: {}".format(
                ", ".join(map(str, unknown))
            ),
            file=sys.stderr,
        )
        return 2

    samples = {}
    package_versions = {}
    for year in years:
        print("Revit {}:".format(year), file=sys.stderr)
        labels = ("earliest", "latest")
        package_versions[year] = {}
        samples[year] = []
        if year in extra_samples:
            try:
                surface, file_versions = _load_installed_surface(extra_samples[year])
            except CatalogBuildError as err:
                print("error: {}".format(err), file=sys.stderr)
                return 2
            package_versions[year]["extra"] = file_versions
            samples[year].append(surface)
        for position, label in ((0, labels[0]), (-1, labels[1])):
            versions = {a: per_package[a][year][position] for a in PACKAGES}
            if (
                "earliest" in package_versions[year]
                and versions == package_versions[year]["earliest"]
            ):
                continue
            package_versions[year][label] = versions
            samples[year].append(_load_surface(versions, args.cache_dir))

    for year in years_missing_a_dot_zero_sample(package_versions):
        print(missing_dot_zero_warning(year), file=sys.stderr)

    print(".NET {} reference packs:".format(BCL_MAJOR), file=sys.stderr)
    try:
        bcl_names, bcl_sources = _load_bcl_names(args.cache_dir)
    except CatalogBuildError as err:
        print("error: {}".format(err), file=sys.stderr)
        return 2
    catalog = build_catalog(samples, package_versions, bcl_names, bcl_sources)
    buffer = io.StringIO()
    json.dump(catalog, buffer, indent=1, sort_keys=True, ensure_ascii=False)
    buffer.write("\n")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(buffer.getvalue(), encoding="utf-8")
    print(
        "wrote {} ({} types, {} instance member names)".format(
            args.output, len(catalog["types"]), len(catalog["instance_members"])
        ),
        file=sys.stderr,
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
