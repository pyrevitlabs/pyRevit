using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using pyRevitLabs.Json.Linq;

namespace pyRevitCLI {
    /// <summary>
    /// Serves <c>lookup_revit_api_versions</c>: in which Revit years a type or member exists, when it
    /// became obsolete, and what Autodesk says to use instead, read from the version catalog of the
    /// Revit API compatibility lint (<c>pyrevitlib/pyrevit/agent/revit_api_catalog.json</c>).
    /// </summary>
    /// <remarks>
    /// Needs neither Revit nor a Python install. The catalog is read from the clone beside
    /// <c>pyrevitlib</c>, falling back to the pre-move <c>dev/checks/revit_api_catalog/catalog.json</c> of
    /// an older clone; without either the lookup fails with <c>catalog_unavailable</c>. The catalog
    /// records only the types and members whose availability or obsolescence differs between years, so
    /// an entry absent from it is unchanged or unknown, never proof that the API does not exist. A Revit
    /// class named only in its <c>bases</c> map is unchanged and resolves as a class present in every
    /// catalog year.
    /// </remarks>
    internal static class PyRevitApiCatalog {
        private const string ConstructorName = "ctor";
        private const int MaxMatches = 10;
        private const int MaxVersionedMembers = 100;
        private const int MaxBaseDepth = 32;
        private const string MissNote = "The catalog lists only types and members that differ between Revit years; a miss means unchanged or unknown, not nonexistent.";
        private const string EarlierYearsUnknownNote = "The years come from the base type that declares the member. Before them the requested type may have declared the member itself: the catalog omits members whose availability did not change, so earlier years are unknown, not unsupported.";

        private static readonly object cacheLock = new object();
        private static JObject cached;
        private static string cachedPath;
        private static DateTime cachedWriteTime;

        public static string CatalogPath => ResolveCatalogPath(PyRevitLibraryIndex.LibraryRoot);

        internal static string ResolveCatalogPath(string libraryRoot) {
            if (libraryRoot == null)
                return null;
            var current = Path.GetFullPath(Path.Combine(libraryRoot, "pyrevit", "agent", "revit_api_catalog.json"));
            if (File.Exists(current))
                return current;
            var legacy = Path.GetFullPath(Path.Combine(libraryRoot, "..", "dev", "checks", "revit_api_catalog", "catalog.json"));
            return File.Exists(legacy) ? legacy : current;
        }

        /// <summary>
        /// Describes the year availability of a type or member. A miss means the catalog has no entry,
        /// not that the API does not exist.
        /// </summary>
        /// <param name="name">
        /// A type (<c>Wall</c>, <c>Autodesk.Revit.DB.Wall</c>) or a member (<c>ElementId.IntegerValue</c>).
        /// A member the type does not list itself is looked up on its base types; the result names the
        /// declaring type in <c>declared_on</c> and limits the years to those of the requested type. When
        /// those years start after the requested type's first year, <c>earlier_years_unknown</c> is set:
        /// the catalog cannot tell a member added to the base from one the type declared itself before
        /// it moved to the base.
        /// Constructors (<c>Wall..ctor</c>) are not inherited and resolve only against the type itself.
        /// </param>
        public static JObject Lookup(string name) {
            if (string.IsNullOrWhiteSpace(name))
                throw new AgentClientException("invalid_params", "'name' is required.");
            return Lookup(name, Load());
        }

        internal static JObject Lookup(string name, JObject catalog) {
            name = name.Trim();
            var types = (JObject)catalog["types"];
            var bases = catalog["bases"] as JObject ?? new JObject();
            var years = catalog["years"].Select(year => year.Value<int>()).ToList();

            var known = types.Properties().Select(property => property.Name)
                .Concat(bases.Properties().SelectMany(property => new[] { property.Name, property.Value.Value<string>() }))
                .Distinct().ToList();

            var typeKeys = ResolveTypes(known, name);
            if (typeKeys.Count > 0)
                return DescribeTypes(types, bases, typeKeys, years, null);

            var split = name.EndsWith(".." + ConstructorName, StringComparison.Ordinal) ? name.Length - ConstructorName.Length - 2 : name.LastIndexOf('.');
            if (split > 0) {
                var memberName = name.Substring(split + 1);
                typeKeys = ResolveTypes(known, name.Substring(0, split));
                var declaring = typeKeys.Where(key => types[key]?["members"] is JObject members && members.ContainsKey(memberName)).ToList();
                if (declaring.Count > 0)
                    typeKeys = declaring;
                if (typeKeys.Count > 0)
                    return DescribeTypes(types, bases, typeKeys, years, memberName);
            }
            return new JObject {
                ["found"] = false,
                ["name"] = name,
                ["note"] = MissNote,
                ["similar"] = new JArray(known.Where(key => key.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).Take(MaxMatches)),
            };
        }

        private static List<string> ResolveTypes(List<string> known, string name) {
            if (known.Contains(name))
                return new List<string> { name };
            return known.Where(key => key.EndsWith("." + name, StringComparison.Ordinal)).Take(MaxMatches + 1).ToList();
        }

        private static JObject DescribeTypes(JObject types, JObject bases, List<string> keys, List<int> years, string memberName) {
            if (keys.Count > 1)
                return new JObject {
                    ["found"] = false,
                    ["ambiguous"] = true,
                    ["matches"] = new JArray(keys.Take(MaxMatches)),
                    ["hint"] = "Pass the full type name.",
                };

            var key = keys[0];
            var type = types[key] as JObject ?? new JObject { ["kind"] = "class" };
            var result = new JObject {
                ["found"] = true,
                ["type"] = key,
                ["kind"] = type["kind"],
                ["years"] = FormatYears(type["avail"], years),
            };
            if (type["partial"] != null)
                result["update_dependent_years"] = FormatYears(type["partial"], years);
            AddObsolete(result, type["obsolete"]);

            var members = type["members"] as JObject ?? new JObject();
            if (memberName == null) {
                var versioned = members.Properties()
                    .Where(property => property.Value["avail"] != null || property.Value["obsolete"] != null || property.Value["overload_params"] != null)
                    .ToList();
                result["members_total"] = members.Count;
                result["versioned_members"] = new JArray(versioned.Take(MaxVersionedMembers).Select(property => DescribeMember(property, type["avail"], years)));
                result["truncated"] = versioned.Count > MaxVersionedMembers;
                return result;
            }

            var matches = members.Properties().Where(property => property.Name == memberName).ToList();
            if (matches.Count == 0) {
                var declaring = memberName == "." + ConstructorName ? null : FindDeclaringBase(types, bases, key, memberName);
                if (declaring != null) {
                    var entry = (JProperty)((JObject)types[declaring]["members"]).Property(memberName);
                    var member = DescribeMember(entry, types[declaring]["avail"], years);
                    var declaredYears = YearsIn(entry.Value["avail"] ?? types[declaring]["avail"], years);
                    var ownYears = YearsIn(type["avail"], years);
                    var inheritedYears = declaredYears.Intersect(ownYears).ToList();
                    member["years"] = FormatYears(inheritedYears);
                    member["declared_on"] = declaring;
                    if (ownYears.Count > 0 && !inheritedYears.Contains(ownYears[0])) {
                        member["earlier_years_unknown"] = true;
                        result["note"] = EarlierYearsUnknownNote;
                    }
                    result["member"] = member;
                    return result;
                }
                result["changed"] = false;
                result["member"] = memberName;
                result["note"] = MissNote;
                result["similar"] = new JArray(members.Properties().Select(property => property.Name)
                    .Where(candidate => candidate.IndexOf(memberName, StringComparison.OrdinalIgnoreCase) >= 0).Take(MaxMatches));
                return result;
            }
            result["member"] = DescribeMember(matches[0], type["avail"], years);
            return result;
        }

        private static string FindDeclaringBase(JObject types, JObject bases, string key, string memberName) {
            var visited = new HashSet<string> { key };
            var current = key;
            while (visited.Count <= MaxBaseDepth && bases.Value<string>(current) is string parent && visited.Add(parent)) {
                if (types[parent]?["members"] is JObject parentMembers && parentMembers.ContainsKey(memberName))
                    return parent;
                current = parent;
            }
            return null;
        }

        private static JObject DescribeMember(JProperty member, JToken typeAvailable, List<int> years) {
            var entry = (JObject)member.Value;
            var described = new JObject {
                ["name"] = member.Name,
                ["kind"] = entry["kind"],
                ["years"] = FormatYears(entry["avail"] ?? typeAvailable, years),
            };
            if (entry.Value<bool?>("static") == true)
                described["static"] = true;
            if (entry["partial"] != null)
                described["update_dependent_years"] = FormatYears(entry["partial"], years);
            if (entry["overload_params"] is JObject overloads)
                described["overloads_by_parameter_type"] = new JObject(overloads.Properties()
                    .Select(property => new JProperty(property.Name, FormatYears(property.Value, years))));
            AddObsolete(described, entry["obsolete"]);
            return described;
        }

        private static void AddObsolete(JObject target, JToken obsolete) {
            if (obsolete == null)
                return;
            target["obsolete_since"] = obsolete["since"];
            target["obsolete_message"] = obsolete["message"];
        }

        private static List<int> YearsIn(JToken available, List<int> years) {
            return available == null
                ? years
                : years.Where(year => available.Any(range => year >= range[0].Value<int>() && year <= range[1].Value<int>())).ToList();
        }

        private static string FormatYears(JToken available, List<int> years) {
            return FormatYears(YearsIn(available, years));
        }

        private static string FormatYears(List<int> present) {
            if (present.Count == 0)
                return "none";
            var ranges = new List<string>();
            var start = present[0];
            for (var index = 1; index <= present.Count; index++) {
                var closes = index == present.Count || present[index] != present[index - 1] + 1;
                if (!closes)
                    continue;
                ranges.Add(start == present[index - 1] ? start.ToString() : $"{start}-{present[index - 1]}");
                if (index < present.Count)
                    start = present[index];
            }
            return string.Join(", ", ranges);
        }

        private static JObject Load() {
            var path = CatalogPath;
            if (path == null || !File.Exists(path))
                throw new AgentClientException("catalog_unavailable",
                    "The Revit API version catalog (pyrevit/agent/revit_api_catalog.json) is missing from this pyRevit install. Use lookup_revit_api in a running Revit instead.");
            lock (cacheLock) {
                var writeTime = File.GetLastWriteTimeUtc(path);
                if (cached == null || cachedPath != path || cachedWriteTime != writeTime) {
                    cached = JObject.Parse(File.ReadAllText(path));
                    cachedPath = path;
                    cachedWriteTime = writeTime;
                }
                return cached;
            }
        }
    }
}
