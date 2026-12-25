using System.Linq;
using System.Text.RegularExpressions;

using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI {
    /// <summary>
    /// Shapes run responses for agents: what matters first, empty bookkeeping dropped, and
    /// a concrete next step attached to Revit API errors.
    /// </summary>
    /// <remarks>
    /// Clients often truncate long tool results, so <c>status</c> and <c>error</c> must lead.
    /// The full record stays available through <c>get_run</c>, so nothing dropped here is lost.
    /// Invariant: the result and output returned inline stay within
    /// <see cref="MaxInlineResultBytes"/> and <see cref="MaxInlineOutputBytes"/> of UTF-8, below
    /// what clients cut, so a cut is always one this server reports with a way to read the rest.
    /// The limits count UTF-8 bytes, not characters, so text outside ASCII can't triple them.
    /// The exception is a run whose host could not write its record (<c>record_written</c>
    /// false): <c>get_run</c> has nothing to page then, so the result and output come back whole.
    /// </remarks>
    internal static class PyRevitMcpRunResults {
        /// <summary>
        /// Largest result, as compact JSON in UTF-8 bytes, returned inline; a larger one is summarized.
        /// </summary>
        internal const int MaxInlineResultBytes = 32 * 1024;

        /// <summary>Largest script output, in UTF-8 bytes, returned inline.</summary>
        internal const int MaxInlineOutputBytes = 8 * 1024;

        /// <summary>Characters in a <c>get_run</c> result page when the call gives no length.</summary>
        internal const int DefaultResultPageChars = 32 * 1024;

        /// <summary>
        /// Run record fields that name people. They stay in the local run records and are
        /// left out of everything returned to an agent, whose model provider would see them.
        /// </summary>
        internal static readonly string[] LocalOnlyFields = { "os_user", "revit_user" };

        private const int MaxSummaryFields = 50;
        private const int MaxSummaryFieldBytes = 4 * 1024;
        private const int MaxChangeIds = 20;
        private static readonly Regex MissingAttribute =
            new Regex(@"'(?<owner>[\w.]+)' object has no attribute '(?<member>\w+)'", RegexOptions.Compiled);
        private static readonly Regex MissingModuleAttribute =
            new Regex(@"module '(?<module>[\w.]+)' has no attribute '(?<member>\w+)'", RegexOptions.Compiled);
        private static readonly Regex LibraryReference =
            new Regex(@"\b(pyrevit|rpw|revit|query|create|update|units|ensure|delete|select|db|ui|coerce)\.(?<member>\w+)\b", RegexOptions.Compiled);
        private static readonly Regex WrongArgumentCount =
            new Regex(@"(?<member>\w+)\(\) takes (exactly|at least|at most|no) ", RegexOptions.Compiled);
        private static readonly Regex WrongArgumentType =
            new Regex(@"expected (?<expected>[\w\[\]., ]+?), got (?<got>[\w\[\]]+)", RegexOptions.Compiled);
        private static readonly Regex CannotImportName =
            new Regex(@"[Cc]annot import name '?(?<name>\w+)'?", RegexOptions.Compiled);
        private static readonly Regex NoPublicConstructor =
            new Regex(@"[Cc]annot create instances of (?<type>\w+) because it has no public constructors", RegexOptions.Compiled);
        private static readonly Regex ReadOnlyAttribute =
            new Regex(@"attribute '(?<member>\w+)' of '(?<owner>\w+)' object is read-only", RegexOptions.Compiled);
        private static readonly Regex NetCollectionType =
            new Regex(@"^(I?Collection|IList|IEnumerable|ISet|List)\b", RegexOptions.Compiled);
        private static readonly Regex StaticCall =
            new Regex(@"\b(?!(?:DB|UI)\.)(?<type>[A-Z]\w*)\.(?<member>[A-Z]\w*)\s*\(", RegexOptions.Compiled);
        private static readonly Regex ConstructedCall =
            new Regex(@"\b(?!(?:DB|UI)\.)(?<type>[A-Z]\w*)\([^()]*\)\.(?<member>[A-Z]\w*)\s*\(", RegexOptions.Compiled);

        public static JObject Compact(JObject run) {
            var compact = new JObject {
                ["status"] = run["status"],
                ["run_id"] = run["run_id"],
            };

            if (run["error"] is JObject error) {
                var shaped = new JObject {
                    ["type"] = error["type"],
                    ["message"] = error["message"],
                };
                if (error["traceback"]?.Type == JTokenType.String)
                    shaped["traceback"] = error["traceback"];
                var hint = HintFor(error);
                if (hint != null)
                    shaped["hint"] = hint;
                compact["error"] = shaped;
            }

            if (run["since_last_call"] is JObject sinceLastCall)
                compact["since_last_call"] = sinceLastCall;

            if (run.Value<string>("mode") != "query")
                compact["decision"] = run["decision"];
            if (run["rollback_failure"]?.Type == JTokenType.String)
                compact["rollback_failure"] = run["rollback_failure"];
            if (run["approval"] != null)
                compact["approval"] = run["approval"];

            if (run.Value<bool?>("record_written") == false)
                compact["record_written"] = false;
            if (run["result"] != null && run["result"].Type != JTokenType.Null)
                compact["result"] = run["result"];
            if (run.Value<bool?>("result_truncated") == true) {
                compact["result_truncated"] = true;
                compact["result_note"] = "The result was too large to return inline; page it with get_run(run_id, offset, length).";
            }
            var output = run.Value<string>("output");
            if (!string.IsNullOrEmpty(output)) {
                compact["output"] = output;
                if (run.Value<bool?>("output_truncated") == true)
                    compact["output_truncated"] = true;
            }
            LimitInline(compact, McpReadResult, McpReadOutput);

            if (run["changes"] is JObject changes && HasChanges(changes))
                compact["changes"] = CompactChanges(changes);
            CopyIfNotEmpty(run, compact, "warnings");
            CopyIfNotEmpty(run, compact, "failures");
            CopyIfNotEmpty(run, compact, "dialogs");
            CopyIfNotEmpty(run, compact, "blocked");
            CopyIfNotEmpty(run, compact, "opened_documents");
            CopyIfNotEmpty(run, compact, "closed_documents");
            CopyIfNotEmpty(run, compact, "unclosed_documents");
            if (run["exports"] is JArray exports && exports.Count > 0) {
                compact["exports"] = new JArray(exports.Take(MaxChangeIds));
                if (exports.Count > MaxChangeIds)
                    compact["exports_note"] = $"The run exported {exports.Count} files; this list stops at {MaxChangeIds}. get_run(run_id) lists them all.";
            }

            if (run["engine"] is JObject engine)
                compact["engine"] = engine["implementation"] + " " + engine["python"];
            compact["elapsed_ms"] = run["elapsed_ms"];
            if (run.Value<bool?>("reckless") == true)
                compact["reckless"] = true;
            return compact;
        }

        /// <summary>How an MCP agent reads a result <see cref="LimitInline"/> summarized: the page alone.</summary>
        internal const string McpReadResult = "Read it a page at a time with get_run(run_id, offset=0)";

        /// <summary>Where an MCP agent finds output <see cref="LimitInline"/> cut.</summary>
        internal const string McpReadOutput = "get_run(run_id) holds the recorded output, up to 65,536 characters, after any result page; a client that cuts long replies may keep only its start";

        /// <summary>
        /// Where a shell caller reads a result <see cref="LimitInline"/> summarized: the record
        /// file, which a script can parse, or <c>pyrevit agent show</c>, which prints it for a person.
        /// </summary>
        internal const string CliReadResult = "Read it from response.json in run_dir, or with pyrevit agent show <run_id>";

        /// <summary>Where a shell caller finds output <see cref="LimitInline"/> cut.</summary>
        internal const string CliReadOutput = "response.json in run_dir holds the recorded output, which pyrevit agent show <run_id> prints";

        /// <summary>
        /// Keeps the <c>result</c> and <c>output</c> of a run response within the inline limits,
        /// in place: a larger result is replaced by <c>result_truncated</c>, <c>result_summary</c>
        /// and <c>result_note</c>, and a longer output is cut with <c>output_truncated</c> and
        /// <c>output_note</c>. The notes end with <paramref name="readResult"/> and
        /// <paramref name="readOutput"/>.
        /// </summary>
        /// <remarks>
        /// Leaves both whole when <c>record_written</c> is false, because then no record holds the rest.
        /// Output is cut on a character boundary, never inside a surrogate pair.
        /// </remarks>
        internal static void LimitInline(JObject response, string readResult, string readOutput) {
            if (response.Value<bool?>("record_written") == false)
                return;
            var result = response["result"];
            if (result != null && result.Type != JTokenType.Null) {
                var resultBytes = Utf8.GetByteCount(result.ToString(Formatting.None));
                if (resultBytes > MaxInlineResultBytes) {
                    response.Remove("result");
                    response["result_truncated"] = true;
                    response["result_summary"] = Summarize(result);
                    response["result_note"] = $"The result is {resultBytes} bytes of JSON, more than the {MaxInlineResultBytes} returned inline; "
                        + $"result_summary gives its shape. {readResult}, or return less from the script.";
                }
            }
            var output = response.Value<string>("output");
            if (!string.IsNullOrEmpty(output) && Utf8.GetByteCount(output) > MaxInlineOutputBytes) {
                response["output"] = CutToBytes(output, MaxInlineOutputBytes);
                response["output_truncated"] = true;
                response["output_note"] = $"Only the first {MaxInlineOutputBytes} bytes of the output are returned inline; {readOutput}.";
            }
        }

        private static readonly System.Text.Encoding Utf8 = new System.Text.UTF8Encoding(false);

        internal static int Utf8Bytes(string text) {
            return Utf8.GetByteCount(text);
        }

        /// <summary>
        /// The longest start of <paramref name="text"/> whose UTF-8 encoding fits in
        /// <paramref name="maxBytes"/>, never ending inside a surrogate pair.
        /// </summary>
        internal static string CutToBytes(string text, int maxBytes) {
            return CutToSize(text, maxBytes, escaped: false);
        }

        /// <summary>
        /// The longest start of <paramref name="text"/> that, written as a JSON string value,
        /// fits in <paramref name="maxBytes"/> of UTF-8, never ending inside a surrogate pair.
        /// </summary>
        /// <remarks>
        /// Counts the escapes the JSON writer adds: two bytes for a quote, a backslash or a short
        /// control escape, six for any other control character or U+0085, U+2028 and U+2029.
        /// </remarks>
        internal static string CutToJsonBytes(string text, int maxBytes) {
            return CutToSize(text, maxBytes, escaped: true);
        }

        private static string CutToSize(string text, int maxBytes, bool escaped) {
            var bytes = 0;
            var index = 0;
            while (index < text.Length) {
                var pair = char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]);
                var size = pair ? 4 : escaped ? EscapedSize(text[index]) : Utf8Size(text[index]);
                if (bytes + size > maxBytes)
                    break;
                bytes += size;
                index += pair ? 2 : 1;
            }
            return text.Substring(0, index);
        }

        private static int Utf8Size(char character) {
            return character < 0x80 ? 1 : character < 0x800 ? 2 : 3;
        }

        private static int EscapedSize(char character) {
            switch (character) {
                case '"':
                case '\\':
                case '\b':
                case '\f':
                case '\n':
                case '\r':
                case '\t':
                    return 2;
                case '\u0085':
                case '\u2028':
                case '\u2029':
                    return 6;
                default:
                    return character < 0x20 ? 6 : Utf8Size(character);
            }
        }

        /// <summary>
        /// <paramref name="record"/> without <see cref="LocalOnlyFields"/>, for a run record or
        /// response that is returned to an agent. Changes and returns <paramref name="record"/>.
        /// </summary>
        internal static JObject WithoutLocalOnlyFields(JObject record) {
            foreach (var field in LocalOnlyFields)
                record.Remove(field);
            return record;
        }

        /// <summary>
        /// The shape of a result too large to return inline: its type and size, and for an object
        /// the type and size of each of its first fields, so the agent can page or narrow it.
        /// </summary>
        /// <remarks>
        /// Invariant: the fields listed, names included as serialized JSON, stay within
        /// <see cref="MaxSummaryFieldBytes"/> of UTF-8, so a summary of long or escaped key names
        /// can't itself exceed the inline budget; <c>fields_note</c> says when keys were left out.
        /// </remarks>
        internal static JObject Summarize(JToken result) {
            if (result is JObject record) {
                var fields = new JObject();
                var used = 0;
                foreach (var field in record.Properties()) {
                    if (fields.Count == MaxSummaryFields)
                        break;
                    var shape = Shape(field.Value);
                    var size = Utf8.GetByteCount(JsonConvert.ToString(field.Name)) + shape.Length + 4;
                    if (used + size > MaxSummaryFieldBytes)
                        break;
                    fields[field.Name] = shape;
                    used += size;
                }
                var summary = new JObject { ["type"] = "object", ["keys"] = record.Count, ["fields"] = fields };
                if (fields.Count < record.Count)
                    summary["fields_note"] = $"The first {fields.Count} of {record.Count} keys.";
                return summary;
            }
            if (result is JArray items)
                return new JObject {
                    ["type"] = "array",
                    ["length"] = items.Count,
                    ["item"] = items.Count > 0 ? Shape(items[0]) : null,
                };
            return new JObject { ["type"] = Shape(result) };
        }

        private static string Shape(JToken value) {
            switch (value.Type) {
                case JTokenType.Object: return $"object({((JObject)value).Count} keys)";
                case JTokenType.Array: return $"array({((JArray)value).Count})";
                case JTokenType.String: return $"string({value.Value<string>().Length})";
                case JTokenType.Integer:
                case JTokenType.Float: return "number";
                case JTokenType.Boolean: return "boolean";
                case JTokenType.Null: return "null";
                default: return value.Type.ToString().ToLowerInvariant();
            }
        }

        /// <summary>
        /// Turns a failed run's error into a concrete next step: the <c>lookup_revit_api</c>
        /// call to make, or the idiom that fixes a common Revit API mistake.
        /// </summary>
        /// <remarks>
        /// Reads the error message and the failing line of the agent's script. Returns null
        /// when nothing specific applies, so hints stay trustworthy instead of generic.
        /// </remarks>
        internal static string HintFor(JObject error) {
            var type = error.Value<string>("type");
            var message = error.Value<string>("message") ?? string.Empty;
            var failingLine = LastSourceLine(error.Value<string>("traceback"));

            if (message.IndexOf("outside of transaction", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return "This call changes the document, and that includes view state. To select, zoom, or temporarily "
                    + "isolate or hide elements, use the show_elements tool instead (no approval needed). For other changes, "
                    + "wrap the call in t = DB.Transaction(doc, 'name'); t.Start(); ...; t.Commit() and use run_modify.";

            if (type == "ImportError") {
                if (message.Contains("No module named") && (message.Contains("'DB'") || message.Contains("'UI'") || message.EndsWith(" DB") || message.EndsWith(" UI")))
                    return "DB and UI are already injected into the script; use them directly instead of importing. "
                        + "Types in sub-namespaces are DB.Structure.StructuralType, DB.Architecture.Room, and so on.";
                var importName = CannotImportName.Match(message);
                if (importName.Success)
                    return $"'{importName.Groups["name"].Value}' is not in that namespace. lookup_revit_api(name='{importName.Groups["name"].Value}') "
                        + "returns its namespace and the exact python_import line.";
                return null;
            }

            var noConstructor = NoPublicConstructor.Match(message);
            if (noConstructor.Success) {
                var created = noConstructor.Groups["type"].Value;
                return $"{created} has no public constructor. lookup_revit_api(name='{created}') lists its 'creation' methods "
                    + $"(a static factory such as {created}.Create, or doc.Create.New{created}).";
            }

            var readOnly = ReadOnlyAttribute.Match(message);
            if (readOnly.Success) {
                var owner = readOnly.Groups["owner"].Value;
                return $"{owner}.{readOnly.Groups["member"].Value} is read-only; it is usually set when the element is created. "
                    + $"lookup_revit_api(name='{owner}') lists the 'creation' methods that take it (for example doc.Create.NewRoom(level, uv)).";
            }

            if (message.Contains("not in Revit's native object model"))
                return "FilteredElementCollector.OfClass can't filter by this API-only class. Use OfCategory with the matching "
                    + "BuiltInCategory (for rooms: OfCategory(DB.BuiltInCategory.OST_Rooms)), or OfClass on its native base "
                    + "class (DB.SpatialElement for rooms, areas and spaces), then filter with isinstance().";

            if (message.Contains("A managed exception was thrown"))
                return "Revit rejected the input of a call on the failing line; read the [.NET: ...] details in the message. "
                    + "Common causes: open or self-intersecting curve loops, zero-length lines, objects passed where ElementIds are expected, "
                    + "or elements placed outside their host.";

            if (type != "AttributeError" && type != "TypeError")
                return null;

            var missing = MissingAttribute.Match(message);
            if (missing.Success) {
                var owner = missing.Groups["owner"].Value;
                var member = missing.Groups["member"].Value;
                if (owner.StartsWith("Autodesk.Revit"))
                    return $"'{member}' does not exist in {owner}. Find the right name with lookup_revit_api(name='{member}') before retrying.";
                if (owner == "type" && (member.StartsWith("Create") || member.StartsWith("New"))) {
                    var creating = OwnerOnLine(failingLine, member) ?? "the type";
                    return $"{creating} has no {member}. lookup_revit_api(name='{creating}') lists its 'creation' methods: "
                        + "many elements are made through doc.Create.New... (NewFootPrintRoof, NewRoom, NewFamilyInstance).";
                }
                if (owner == "type") {
                    var named = OwnerOnLine(failingLine, member);
                    return named != null
                        ? $"{named} has no member '{member}'. If {named} is an enum, list its values with lookup_revit_api(name='{named}'); "
                            + $"otherwise check its members with lookup_revit_api(name='{named}.{member}')."
                        : $"No class or enum on the failing line has a member '{member}'. Check the names with lookup_revit_api before retrying.";
                }
                return $"{owner} has no '{member}'. If a collector returned elements of an unexpected class, filter with OfClass(...) "
                    + $"or isinstance(); otherwise check the members with lookup_revit_api(name='{owner}').";
            }

            var calls = CallsOnLine(failingLine);

            var argumentCount = WrongArgumentCount.Match(message);
            if (argumentCount.Success) {
                var member = argumentCount.Groups["member"].Value;
                var target = calls.FirstOrDefault(call => call.EndsWith("." + member)) ?? member;
                return $"Wrong number of arguments for {member}. Check its overloads with lookup_revit_api(name='{target}') before retrying.";
            }

            var argumentType = WrongArgumentType.Match(message);
            if (argumentType.Success) {
                var expected = argumentType.Groups["expected"].Value.Trim();
                var got = argumentType.Groups["got"].Value;
                if (NetCollectionType.IsMatch(expected) && (got == "list" || got == "tuple" || got == "set" || got == "generator")) {
                    var item = ItemType(expected) ?? "ElementId";
                    return $"The Revit API needs a .NET collection here, not a Python {got}. Convert it: "
                        + $"from System.Collections.Generic import List; items = List[DB.{item}](python_items).";
                }
                var wrongType = $"An argument has the wrong type (expected {expected}, got {got}). ";
                return calls.Count > 0
                    ? wrongType + "Check the overloads of the calls on the failing line with lookup_revit_api: "
                        + string.Join(", ", calls.Select(call => $"'{call}'")) + "."
                    : wrongType + "Check the called method's overloads with lookup_revit_api before retrying.";
            }

            return "Check the Revit API names and signatures used on the failing line with lookup_revit_api before retrying.";
        }

        /// <summary>
        /// The pyrevitlib or rpw name an AttributeError was looking for, as (module or null, member),
        /// or null when the error isn't about those libraries.
        /// </summary>
        /// <remarks>
        /// CPython and IronPython 3 name the module in the message. IronPython 2 only says
        /// "'module' object", so the failing line must reference a library module.
        /// </remarks>
        internal static (string Module, string Member)? MissingLibraryName(JObject error) {
            if (error.Value<string>("type") != "AttributeError")
                return null;
            var message = error.Value<string>("message") ?? string.Empty;

            var named = MissingModuleAttribute.Match(message);
            if (named.Success) {
                var module = named.Groups["module"].Value;
                return module.StartsWith("pyrevit") || module.StartsWith("rpw")
                    ? (module, named.Groups["member"].Value)
                    : ((string, string)?)null;
            }

            var missing = MissingAttribute.Match(message);
            if (!missing.Success || missing.Groups["owner"].Value != "module")
                return null;
            var member = missing.Groups["member"].Value;
            var line = LastSourceLine(error.Value<string>("traceback")) ?? string.Empty;
            return LibraryReference.Matches(line).Cast<Match>().Any(match => match.Groups["member"].Value == member)
                ? (null, member)
                : ((string, string)?)null;
        }

        /// <summary>
        /// The name an AttributeError on the injected DB or UI namespace was looking for, or null.
        /// </summary>
        internal static string MissingRevitApiName(JObject error) {
            if (error.Value<string>("type") != "AttributeError")
                return null;
            var missing = MissingAttribute.Match(error.Value<string>("message") ?? string.Empty);
            if (!missing.Success)
                return null;
            var owner = missing.Groups["owner"].Value;
            return owner == "Autodesk.Revit.DB" || owner == "Autodesk.Revit.UI"
                ? missing.Groups["member"].Value
                : null;
        }

        /// <summary>
        /// Turns a <c>lookup_api</c> answer for a missing name into a concrete replacement.
        /// </summary>
        internal static string HintFromLookup(string missing, JObject lookup) {
            if (lookup == null)
                return null;

            if (lookup.Value<bool?>("ambiguous") == true) {
                var matches = (lookup["matches"] as JArray)?.Select(match => ScriptName(match.ToString())).Take(6);
                return matches == null ? null
                    : $"'{missing}' is not directly in DB. Types with that name: {string.Join(", ", matches)}.";
            }

            if (lookup.Value<bool?>("found") == true && lookup["full_name"] != null) {
                var fullName = lookup.Value<string>("full_name");
                return $"'{missing}' is {fullName}: use {ScriptName(fullName)} in the script.";
            }

            var suggestions = (lookup["suggestions"] as JArray)?
                .Select(match => match.ToString())
                .Where(name => name.StartsWith("Autodesk.Revit.") && !name.Contains("+"))
                .Select(ScriptName)
                .Take(8)
                .ToList();
            return suggestions != null && suggestions.Count > 0
                ? $"There is no Revit API type named '{missing}'. Similar types: {string.Join(", ", suggestions)}."
                : $"There is no Revit API type named '{missing}'.";
        }

        private static string ScriptName(string fullName) {
            if (fullName.StartsWith("Autodesk.Revit.DB."))
                return "DB." + fullName.Substring("Autodesk.Revit.DB.".Length);
            if (fullName.StartsWith("Autodesk.Revit.UI."))
                return "UI." + fullName.Substring("Autodesk.Revit.UI.".Length);
            return fullName;
        }

        private static string OwnerOnLine(string line, string member) {
            if (line == null)
                return null;
            var match = Regex.Match(line, @"\b(?!(?:DB|UI)\.)(?<owner>[A-Z]\w*)\." + Regex.Escape(member) + @"\b");
            return match.Success ? match.Groups["owner"].Value : null;
        }

        private static string ItemType(string collectionType) {
            var match = Regex.Match(collectionType, @"\[(?<item>\w+)\]");
            return match.Success ? match.Groups["item"].Value : null;
        }

        private static System.Collections.Generic.List<string> CallsOnLine(string line) {
            var calls = new System.Collections.Generic.List<string>();
            if (line == null)
                return calls;
            foreach (var pattern in new[] { StaticCall, ConstructedCall })
                foreach (Match match in pattern.Matches(line)) {
                    var call = match.Groups["type"].Value + "." + match.Groups["member"].Value;
                    if (!calls.Contains(call))
                        calls.Add(call);
                }
            return calls;
        }

        private static string LastSourceLine(string traceback) {
            if (string.IsNullOrEmpty(traceback))
                return null;
            var lines = traceback.Replace("\r\n", "\n").Split('\n');
            for (var i = lines.Length - 1; i > 0; i--)
                if (lines[i - 1].TrimStart().StartsWith("File \"<agent-script>\""))
                    return lines[i].Trim();
            return null;
        }

        private static JObject CompactChanges(JObject changes) {
            var compact = new JObject();
            if (changes["summary"] is JValue summary && summary.Type == JTokenType.String)
                compact["summary"] = summary;
            compact["added_count"] = changes["added_count"];
            compact["modified_count"] = changes["modified_count"];
            compact["deleted_count"] = changes["deleted_count"];
            if (changes["by_category"] is JObject byCategory && byCategory.Count > 0)
                compact["by_category"] = byCategory;
            if (changes["added"] is JArray added && added.Count > 0)
                compact["added_ids"] = new JArray(added.Take(MaxChangeIds).Select(element => element["id"]));
            if (changes["added_families"] is JArray families && families.Count > 0)
                compact["added_families"] = new JArray(families.Take(MaxChangeIds));
            if (changes["modified"] is JArray modified && modified.Count > 0)
                compact["modified"] = new JArray(modified.Take(MaxChangeIds));
            if (changes["deleted"] is JArray deleted && deleted.Count > 0)
                compact["deleted_ids"] = new JArray(deleted.Take(MaxChangeIds));
            CopyIfNotEmpty(changes, compact, "other_documents");
            if (changes.Value<int>("added_count") > MaxChangeIds || changes.Value<int>("modified_count") > MaxChangeIds || changes.Value<int>("deleted_count") > MaxChangeIds)
                compact["details"] = $"Each list here stops at {MaxChangeIds} elements; get_run(run_id) lists up to 50 of each kind, with the names and classes of added elements.";
            return compact;
        }

        private static bool HasChanges(JObject changes) {
            return changes.Value<int>("added_count") + changes.Value<int>("modified_count") + changes.Value<int>("deleted_count") > 0
                || changes["other_documents"] is JArray otherDocuments && otherDocuments.Count > 0;
        }

        private static void CopyIfNotEmpty(JObject source, JObject target, string key) {
            if (source[key] is JArray array && array.Count > 0)
                target[key] = array;
        }
    }
}
