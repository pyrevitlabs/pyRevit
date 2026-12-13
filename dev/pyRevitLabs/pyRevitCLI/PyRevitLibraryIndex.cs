using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using pyRevitLabs.Json.Linq;

namespace pyRevitCLI {
    /// <summary>
    /// Serves <c>lookup_pyrevit_api</c>: the public API of pyrevitlib and rpw, indexed from the
    /// source files of the clone, so agents use the shared libraries instead of re-deriving
    /// Revit API recipes.
    /// </summary>
    /// <remarks>
    /// Symbols come from <see cref="PyRevitLibraryParser"/>, so the index needs neither Revit
    /// nor a Python install and reflects the clone as it is on disk. The index is rebuilt when
    /// a source file changes.
    /// </remarks>
    internal static class PyRevitLibraryIndex {
        private const int DefaultSearchResults = 10;
        private const int DefaultModuleMembers = 25;
        private const int MaxLimit = 100;
        private const int FullDetailResults = 3;
        private const int MaxListedWords = 5;
        private const int MaxNearMatches = 5;
        private const int DefaultAutomationResults = 25;
        private const int MaxAutomationResults = 50;

        private static readonly string[] IndexedPaths = {
            "pyrevit/__init__.py",
            "pyrevit/script.py",
            "pyrevit/interop",
            "pyrevit/coreutils",
            "pyrevit/revit",
            "pyrevit/compat.py",
            "rpw/db",
            "rpw/ui/selection.py",
            "rpw/utils/coerce.py",
        };

        private const string UnsafeSymbolsFile = "pyrevit/agent/unsafe_symbols.json";

        private static readonly object cacheLock = new object();
        private static LibraryData cached;
        private static string cachedFingerprint;
        private static string cachedRoot;

        public static string LibraryRoot {
            get {
                var skills = PyRevitAgentSkills.ShippedSkillsDir;
                return skills == null ? null : Path.GetFullPath(Path.Combine(skills, "..", "..", ".."));
            }
        }

        /// <param name="query">
        /// A module (<c>pyrevit.revit.db.create</c>), a symbol (<c>pyrevit.revit.db.query.find_type</c>,
        /// <c>find_type</c>), or words to search for (<c>section box</c>).
        /// </param>
        /// <param name="limit">
        /// Page size, at most 100: module members (default 25) or matches (default 10).
        /// </param>
        /// <param name="offset">Zero-based position of the first member or match on the page.</param>
        /// <remarks>
        /// Search drops filler words, reduces plurals and expands Revit abbreviations and synonyms.
        /// Symbols covering every remaining word rank first; when none does, symbols whose name
        /// matches a word and that cover at least half of the words are returned instead. A word other
        /// than a verb that no symbol matches is a miss, whatever the other words match. A miss
        /// carries at most five compact <c>near_matches</c>.
        /// </remarks>
        /// <exception cref="AgentClientException"><c>invalid_params</c> for an empty query or an out-of-range page.</exception>
        public static JObject Lookup(string query, int? limit = null, int? offset = null) {
            if (string.IsNullOrWhiteSpace(query))
                throw new AgentClientException("invalid_params", "'query' is required.");
            if (offset < 0)
                throw new AgentClientException("invalid_params", "'offset' must not be negative.");
            query = query.Trim();
            var start = offset ?? 0;
            var data = Load();
            var symbols = data.Symbols;

            var modules = symbols.Where(symbol => symbol.Kind == "module").ToList();
            var module = modules.FirstOrDefault(candidate => candidate.Module == query);
            if (module != null) {
                var pageSize = PageSize(limit, DefaultModuleMembers);
                var members = symbols.Where(symbol => symbol.Kind != "module" && symbol.Module == module.Module).ToList();
                var page = members.Skip(start).Take(pageSize).ToList();
                var listing = new JObject {
                    ["found"] = true,
                    ["module"] = module.Module,
                    ["summary"] = module.Summary,
                    ["import"] = ImportLine(module),
                    ["members"] = new JArray(page.Select(Brief)),
                };
                AddPagination(listing, members.Count, start, pageSize, page.Count);
                listing["members_truncated"] = listing["next_offset"].Type != JTokenType.Null;
                return WithFlagsNote(listing, data);
            }

            var exact = symbols
                .Where(symbol => symbol.Kind != "module"
                                 && (IsIdentity(symbol, query)
                                     || string.Equals(symbol.Name, query, StringComparison.OrdinalIgnoreCase)
                                     || (symbol.Owner != null && string.Equals(symbol.Owner + "." + symbol.Name, query, StringComparison.OrdinalIgnoreCase))
                                     || IsReExport(symbol, query)))
                .ToList();
            if (exact.Count == 0)
                module = modules.FirstOrDefault(candidate => string.Equals(candidate.Module, query, StringComparison.OrdinalIgnoreCase));
            if (exact.Count == 0 && module != null)
                return Lookup(module.Module, limit, offset);

            var searchSize = PageSize(limit, DefaultSearchResults);
            if (exact.Count > 0 && (query.Contains('.')
                                    || exact.Any(symbol => IsIdentity(symbol, query) || symbol.Flag?.Tier == "deny")))
                return WithFlagsNote(Matches(exact, start, searchSize, null), data);

            if (exact.Count == 0) {
                var flags = data.Unsafe.Where(entry => entry.Matches(query)).ToList();
                if (flags.Count > 0) {
                    return WithFlagsNote(new JObject {
                        ["found"] = false,
                        ["query"] = query,
                        ["flags"] = new JArray(flags.Select(FlagJson)),
                        ["note"] = "Not in the indexed part of pyrevitlib or rpw, but it is on the reviewed list of functions that are unsafe from an agent run. See flags.",
                    }, data);
                }
            }

            var tokens = QueryTerms(query);
            var scored = symbols
                .Select(symbol => Rank(symbol, data.TermsOf(symbol), tokens))
                .Where(entry => entry.Score > 0)
                .OrderByDescending(entry => entry.Score)
                .ThenBy(entry => entry.Symbol.FullName.Length)
                .ThenBy(entry => entry.Symbol.FullName, StringComparer.Ordinal)
                .ToList();
            var unmatched = tokens
                .Where(token => !VerbTerms.Contains(token) && !scored.Any(entry => entry.CoveredTokens.Contains(token)))
                .ToList();
            var relevant = scored.Where(entry => entry.CoversAll).ToList();
            if (relevant.Count == 0 && unmatched.Count == 0)
                relevant = scored.Where(entry => entry.NameMatches > 0 && entry.Covered >= tokens.Count * MinPartialCoverage).ToList();
            var ranked = exact.Concat(relevant.Select(entry => entry.Symbol).Where(symbol => !exact.Contains(symbol))).ToList();

            if (ranked.Count == 0) {
                return WithFlagsNote(new JObject {
                    ["found"] = false,
                    ["query"] = query,
                    ["matches"] = new JArray(),
                    ["near_matches"] = new JArray(scored.Take(MaxNearMatches).Select(entry => NearMatch(entry.Symbol))),
                    ["note"] = (unmatched.Count > 0
                        ? "Nothing in pyrevitlib or rpw matches: " + ListWords(unmatched) + ". "
                        : "Nothing in pyrevitlib or rpw matches these words. ")
                        + "Use the Revit API directly (lookup_revit_api).",
                }, data);
            }
            var result = Matches(ranked, start, searchSize, query);
            result["note"] = "Ranked by name and docstring. Look one up by its full name for the whole docstring.";
            return WithFlagsNote(result, data);
        }

        private static JObject Matches(List<LibrarySymbol> ranked, int offset, int limit, string query) {
            var page = ranked.Skip(offset).Take(limit).ToList();
            var result = new JObject { ["found"] = true };
            if (query != null)
                result["query"] = query;
            result["matches"] = new JArray(page.Select((symbol, index) => offset == 0 && index < FullDetailResults ? Full(symbol) : Brief(symbol)));
            AddPagination(result, ranked.Count, offset, limit, page.Count);
            return result;
        }

        private static int PageSize(int? limit, int defaultSize) {
            if (limit < 1 || limit > MaxLimit)
                throw new AgentClientException("invalid_params", $"'limit' must be between 1 and {MaxLimit}.");
            return limit ?? defaultSize;
        }

        private static void AddPagination(JObject result, int total, int offset, int limit, int pageCount) {
            var next = offset + pageCount;
            result["total"] = total;
            result["offset"] = offset;
            result["limit"] = limit;
            result["next_offset"] = next < total ? new JValue(next) : JValue.CreateNull();
        }

        private static bool IsIdentity(LibrarySymbol symbol, string query) {
            return string.Equals(symbol.FullName, query, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(symbol.Automation?.Id, query, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Lists explicitly marked automation symbols in stable identifier order.
        /// </summary>
        /// <remarks>
        /// A malformed marker, or an id used by more than one symbol, is left out instead of
        /// failing the listing; <c>dev/tests/python/library/test_automation_marker.py</c> fails on both.
        /// </remarks>
        public static JObject ListAutomation(int offset = 0, int limit = DefaultAutomationResults) {
            if (offset < 0)
                throw new AgentClientException("invalid_params", "'offset' must not be negative.");
            if (limit < 1 || limit > MaxAutomationResults)
                throw new AgentClientException("invalid_params", $"'limit' must be between 1 and {MaxAutomationResults}.");

            var symbols = Load().Symbols
                .Where(symbol => symbol.Automation != null)
                .GroupBy(symbol => symbol.Automation.Id, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() == 1)
                .Select(group => group.Single())
                .OrderBy(symbol => symbol.Automation.Id, StringComparer.Ordinal)
                .ThenBy(symbol => symbol.FullName, StringComparer.Ordinal)
                .ToList();

            var page = symbols.Skip(offset).Take(limit).ToList();
            var nextOffset = offset + page.Count;
            return new JObject {
                ["total"] = symbols.Count,
                ["offset"] = offset,
                ["limit"] = limit,
                ["next_offset"] = nextOffset < symbols.Count ? new JValue(nextOffset) : JValue.CreateNull(),
                ["operations"] = new JArray(page.Select(Brief)),
            };
        }

        /// <summary>
        /// The one symbol marked with <paramref name="id"/>, or null when none is, the id is used
        /// twice (and so not listed), or the library cannot be read.
        /// </summary>
        public static LibrarySymbol FindAutomation(string id) {
            if (string.IsNullOrWhiteSpace(id))
                return null;
            try {
                var marked = Load().Symbols
                    .Where(symbol => string.Equals(symbol.Automation?.Id, id, StringComparison.OrdinalIgnoreCase))
                    .Take(2)
                    .ToList();
                return marked.Count == 1 ? marked[0] : null;
            }
            catch (AgentClientException) {
                return null;
            }
        }

        private static bool IsReExport(LibrarySymbol symbol, string query) {
            if (symbol.Owner != null || !query.EndsWith("." + symbol.Name, StringComparison.Ordinal))
                return false;
            var package = query.Substring(0, query.Length - symbol.Name.Length - 1);
            return symbol.Module.StartsWith(package + ".", StringComparison.Ordinal);
        }

        /// <summary>
        /// Public symbols named like <paramref name="member"/>, best first, for hints on a failed
        /// attribute access.
        /// </summary>
        public static List<string> Similar(string member, string module = null) {
            var tokens = Tokens(member);
            return Load().Symbols
                .Where(symbol => symbol.Kind != "module" && (module == null || symbol.Module == module))
                .Select(symbol => new { Symbol = symbol, Score = NameScore(symbol.Name, tokens) })
                .Where(entry => entry.Score > 0)
                .OrderByDescending(entry => entry.Score)
                .ThenBy(entry => entry.Symbol.Name.Length)
                .Take(6)
                .Select(entry => entry.Symbol.FullName + entry.Symbol.Signature)
                .ToList();
        }

        private static JObject Compact(LibrarySymbol symbol) {
            return new JObject {
                ["name"] = symbol.FullName,
                ["kind"] = symbol.Kind,
                ["signature"] = symbol.Signature,
            };
        }

        private static JObject NearMatch(LibrarySymbol symbol) {
            var near = Compact(symbol);
            if (symbol.Flag != null) {
                near["tier"] = symbol.Flag.Tier;
                near["warning"] = symbol.Flag.Warning;
            }
            return near;
        }

        private static string ListWords(List<string> words) {
            var listed = string.Join(", ", words.Take(MaxListedWords));
            return words.Count > MaxListedWords ? $"{listed} and {words.Count - MaxListedWords} more" : listed;
        }

        private static JObject Brief(LibrarySymbol symbol) {
            var brief = Compact(symbol);
            brief["summary"] = symbol.Summary;
            brief["automation"] = Automation(symbol);
            if (symbol.Flag != null) {
                brief["tier"] = symbol.Flag.Tier;
                brief["warning"] = symbol.Flag.Warning;
            }
            return brief;
        }

        private static JObject Full(LibrarySymbol symbol) {
            var entry = Brief(symbol);
            entry["doc"] = symbol.Doc;
            entry["import"] = ImportLine(symbol);
            entry["file"] = symbol.File;
            entry["line"] = symbol.Line;
            if (symbol.Bases != null && symbol.Bases.Count > 0)
                entry["bases"] = new JArray(symbol.Bases);
            return entry;
        }

        private static JObject FlagJson(UnsafeSymbol flag) {
            return new JObject {
                ["name"] = flag.Name,
                ["tier"] = flag.Tier,
                ["warning"] = flag.Warning,
            };
        }

        internal static JObject WithFlagsNote(JObject result, LibraryData data) {
            if (data.UnsafeProblem != null)
                result["flags_unavailable"] = data.UnsafeProblem;
            return result;
        }

        private static JObject Automation(LibrarySymbol symbol) {
            if (symbol.Automation == null)
                return null;
            var automation = new JObject {
                ["id"] = symbol.Automation.Id,
                ["plain_english"] = symbol.Automation.PlainEnglish,
                ["mode"] = symbol.Automation.Mode,
                ["effects"] = new JArray(symbol.Automation.Effects),
                ["context"] = symbol.Automation.Context,
                ["transaction"] = symbol.Automation.Transaction,
                ["invocable"] = PyRevitAutomationOperations.IsInvocable(symbol),
            };
            if (PyRevitAutomationOperations.IsMarkedModifyInvocable(symbol))
                automation["run_modify_operation"] = true;
            var inputs = PyRevitAutomationOperations.InputsOf(symbol);
            if (inputs != null)
                automation["inputs"] = inputs;
            return automation;
        }

        private static string ImportLine(LibrarySymbol symbol) {
            if (symbol.Kind == "module") {
                var lastDot = symbol.Module.LastIndexOf('.');
                return lastDot < 0 ? $"import {symbol.Module}" : $"from {symbol.Module.Substring(0, lastDot)} import {symbol.Module.Substring(lastDot + 1)}";
            }
            var owner = symbol.Owner == null ? symbol.Name : symbol.Owner.Split('.')[0];
            return $"from {symbol.Module} import {owner}";
        }

        private sealed class Ranking {
            public LibrarySymbol Symbol;
            public double Score;
            public int Covered;
            public int NameMatches;
            public readonly HashSet<string> CoveredTokens = new HashSet<string>();
            public bool CoversAll;
        }

        private const double ExactWeight = 1.0;
        private const double SynonymWeight = 0.8;
        private const double SoftVerbWeight = 0.6;
        private const double CoverAllBonus = 100;
        private const double OperationBonus = 1.5;
        private const double NameTermScore = 10;
        private const double NamePartScore = 6;
        private const double AutomationScore = 5;
        private const double TextScore = 3;
        private const double NounEmphasis = 2;
        private const double MinPartialCoverage = 0.5;
        private const int MinSubstringTokenLength = 3;

        private static Ranking Rank(LibrarySymbol symbol, SymbolTerms terms, List<string> tokens) {
            var ranking = new Ranking { Symbol = symbol };
            foreach (var token in tokens) {
                var best = 0.0;
                var inName = false;
                foreach (var (alternative, weight) in Alternatives(token)) {
                    var raw = terms.Name.Contains(alternative) ? NameTermScore
                        : alternative.Length >= MinSubstringTokenLength && terms.NameText.Contains(alternative) ? NamePartScore
                        : terms.Automation.Contains(alternative) ? AutomationScore
                        : terms.Text.Contains(alternative) ? TextScore
                        : 0;
                    if (raw * weight > best) {
                        best = raw * weight;
                        inName = raw >= NamePartScore;
                    }
                }
                if (best <= 0)
                    continue;
                ranking.Score += VerbTerms.Contains(token) ? best : best * NounEmphasis;
                ranking.Covered++;
                ranking.CoveredTokens.Add(token);
                if (inName)
                    ranking.NameMatches++;
            }
            ranking.CoversAll = tokens.Count > 0 && ranking.Covered == tokens.Count;
            if (ranking.Score > 0 && ranking.CoversAll)
                ranking.Score += CoverAllBonus;
            if (ranking.Score > 0 && symbol.Automation != null && symbol.Automation.Mode != "infrastructure")
                ranking.Score += OperationBonus;
            return ranking;
        }

        private static IEnumerable<(string Term, double Weight)> Alternatives(string token) {
            yield return (token, ExactWeight);
            if (!SynonymGroups.TryGetValue(token, out var group))
                yield break;
            var weight = GetVerbTerms.Contains(token) ? SoftVerbWeight : SynonymWeight;
            foreach (var synonym in group.Where(term => term != token))
                yield return (synonym, weight);
        }

        private static readonly string[] CreateVerbGroup = { "create", "new", "add", "make", "build", "insert", "place" };
        private static readonly string[] DeleteVerbGroup = { "delete", "del", "rm", "remove", "erase" };
        private static readonly string[] GetVerbGroup = { "get", "list", "find", "lookup", "search", "query", "read", "fetch" };

        private static readonly string[][] SynonymSource = {
            CreateVerbGroup,
            DeleteVerbGroup,
            new[] { "parameter", "param", "prop", "property" },
            new[] { "element", "elem", "obj", "item" },
            new[] { "category", "cat" },
            new[] { "document", "doc", "model" },
            new[] { "family", "fam" },
            new[] { "level", "lvl" },
            new[] { "bounding", "bbox", "bb", "bound" },
            new[] { "selection", "sel", "selected" },
            new[] { "transaction", "tx", "txn" },
            new[] { "name", "rename" },
            GetVerbGroup,
        };

        private static readonly HashSet<string> LookupStopWords = new HashSet<string> {
            "a", "all", "an", "and", "as", "by", "for", "from", "how", "in", "is", "it", "of", "on", "or", "not",
            "the", "to", "with", "revit", "pyrevit", "current", "active",
        };

        private static readonly HashSet<string> InvariantWords = new HashSet<string> {
            "alias", "analysis", "as", "axis", "bias", "canvas", "class", "does", "has", "is", "its", "series", "status", "this", "was",
        };

        private static readonly Dictionary<string, string> IrregularPlurals = new Dictionary<string, string> {
            ["ids"] = "id",
            ["axes"] = "axis",
            ["buses"] = "bus",
            ["caches"] = "cache",
        };

        private static readonly Dictionary<string, string[]> SynonymGroups = SynonymSource
            .SelectMany(group => group.Select(term => (Term: Singular(term), Group: group.Select(Singular).ToArray())))
            .ToDictionary(entry => entry.Term, entry => entry.Group);

        private static readonly HashSet<string> GetVerbTerms = new HashSet<string>(GetVerbGroup.Select(Singular));

        private static readonly HashSet<string> VerbTerms = new HashSet<string>(
            CreateVerbGroup.Concat(DeleteVerbGroup).Concat(GetVerbGroup).Select(Singular));

        /// <summary>
        /// The singular of an English plural (<c>walls</c>, <c>categories</c>, <c>boxes</c>,
        /// <c>ids</c>), leaving short and invariant words (<c>class</c>, <c>status</c>) as they are.
        /// </summary>
        internal static string Singular(string word) {
            if (IrregularPlurals.TryGetValue(word, out var irregular))
                return irregular;
            if (word.Length < 4 || InvariantWords.Contains(word) || !word.EndsWith("s", StringComparison.Ordinal))
                return word;
            if (word.EndsWith("ies", StringComparison.Ordinal) && word.Length > 4)
                return word.Substring(0, word.Length - 3) + "y";
            if (word.EndsWith("sses", StringComparison.Ordinal) || word.EndsWith("shes", StringComparison.Ordinal)
                || word.EndsWith("ches", StringComparison.Ordinal) || word.EndsWith("xes", StringComparison.Ordinal)
                || word.EndsWith("zzes", StringComparison.Ordinal))
                return word.Substring(0, word.Length - 2);
            if (word.EndsWith("ss", StringComparison.Ordinal) || word.EndsWith("us", StringComparison.Ordinal)
                || word.EndsWith("is", StringComparison.Ordinal))
                return word;
            return word.Substring(0, word.Length - 1);
        }

        private static IEnumerable<string> Terms(string text) {
            var spaced = Regex.Replace(text ?? string.Empty, "([a-z0-9])([A-Z])", "$1 $2");
            return Regex.Split(spaced, @"[^\p{L}\p{N}]+")
                .Where(token => token.Length > 0)
                .Select(token => Singular(token.ToLowerInvariant()));
        }

        private static List<string> QueryTerms(string query) {
            var terms = Terms(query).Where(term => term.Length > 1).Distinct().ToList();
            var meaningful = terms.Where(term => !LookupStopWords.Contains(term)).ToList();
            return meaningful.Count > 0 ? meaningful : terms;
        }

        internal static SymbolTerms TermsFor(LibrarySymbol symbol) {
            var nameText = (symbol.Owner + " " + symbol.Name).Trim();
            var automation = symbol.Automation == null ? string.Empty : symbol.Automation.Id + " " + symbol.Automation.PlainEnglish;
            return new SymbolTerms {
                Name = new HashSet<string>(Terms(nameText)),
                NameText = nameText.ToLowerInvariant(),
                Automation = new HashSet<string>(Terms(automation)),
                Text = new HashSet<string>(Terms(symbol.Module + " " + symbol.Signature + " " + symbol.Doc)),
            };
        }

        private static int NameScore(string name, List<string> tokens) {
            var nameTokens = Tokens(name);
            return tokens.Count(token => nameTokens.Contains(token)) * 10
                + tokens.Count(token => name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) * 3;
        }

        private static List<string> Tokens(string text) {
            var spaced = Regex.Replace(text ?? string.Empty, "([a-z0-9])([A-Z])", "$1 $2");
            return Regex.Split(spaced, @"[^\p{L}\p{N}]+")
                .Select(token => token.ToLowerInvariant())
                .Where(token => token.Length > 1 && token != "get" && token != "py" && token != "the")
                .Distinct()
                .ToList();
        }

        private static LibraryData Load() {
            var root = LibraryRoot;
            if (root == null || !Directory.Exists(root))
                throw new AgentClientException("library_not_found", "pyrevitlib was not found next to this CLI or in a registered clone.");

            var files = SourceFiles(root).ToList();
            var unsafePath = Path.Combine(root, UnsafeSymbolsFile.Replace('/', Path.DirectorySeparatorChar));
            var fingerprint = SourceFingerprint(files.Append(unsafePath));
            lock (cacheLock) {
                if (cached != null && cachedRoot == root && cachedFingerprint == fingerprint)
                    return cached;

                var symbols = new List<LibrarySymbol>();
                foreach (var file in files) {
                    try {
                        symbols.AddRange(PyRevitLibraryParser.ParseFile(root, file));
                    }
                    catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException) {
                    }
                }
                var unsafeEntries = ReadUnsafeSymbols(unsafePath, out var problem);
                foreach (var symbol in symbols)
                    symbol.Flag = unsafeEntries.FirstOrDefault(entry => entry.IsSymbol(symbol.FullName));
                cached = new LibraryData { Symbols = symbols, Unsafe = unsafeEntries, UnsafeProblem = problem };
                cachedFingerprint = fingerprint;
                cachedRoot = root;
                return cached;
            }
        }

        /// <summary>
        /// Reads the reviewed unsafe list. A missing or unreadable file gives an empty list and a
        /// <paramref name="problem"/> text, so lookups still work and say the flags are unavailable.
        /// </summary>
        internal static List<UnsafeSymbol> ReadUnsafeSymbols(string path, out string problem) {
            problem = null;
            if (!File.Exists(path)) {
                problem = "The reviewed unsafe list (pyrevit/agent/unsafe_symbols.json) was not found, so no symbol is flagged.";
                return new List<UnsafeSymbol>();
            }
            try {
                var entries = JObject.Parse(File.ReadAllText(path))["entries"] as JArray
                    ?? throw new InvalidDataException("'entries' is missing or is not an array.");
                return entries
                    .Select(entry => new UnsafeSymbol {
                        Name = entry.Value<string>("name"),
                        Tier = entry.Value<string>("tier"),
                        Warning = entry.Value<string>("warning"),
                        Aliases = ReadAliases(entry["aliases"]),
                    })
                    .Where(entry => !string.IsNullOrEmpty(entry.Name))
                    .ToList();
            }
            catch (Exception ex) {
                problem = "The reviewed unsafe list could not be read (" + ex.GetType().Name + "), so no symbol is flagged.";
                return new List<UnsafeSymbol>();
            }
        }

        private static List<string> ReadAliases(JToken aliases) {
            if (aliases == null || aliases.Type == JTokenType.Null)
                return new List<string>();
            if (!(aliases is JArray array) || array.Any(alias => alias.Type != JTokenType.String || string.IsNullOrEmpty((string)alias)))
                throw new InvalidDataException("'aliases' must be an array of non-empty strings.");
            return array.Select(alias => (string)alias).ToList();
        }

        internal static string SourceFingerprint(IEnumerable<string> files) {
            return string.Join("\n", files
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => {
                    var info = new FileInfo(path);
                    return path + "\0" + info.LastWriteTimeUtc.Ticks + "\0" + (info.Exists ? info.Length : -1);
                }));
        }

        private static IEnumerable<string> SourceFiles(string root) {
            foreach (var relative in IndexedPaths) {
                var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path))
                    yield return path;
                else if (Directory.Exists(path))
                    foreach (var file in Directory.GetFiles(path, "*.py", SearchOption.AllDirectories))
                        yield return file;
            }
        }
    }

    internal sealed class LibraryData {
        public List<LibrarySymbol> Symbols { get; set; }
        public List<UnsafeSymbol> Unsafe { get; set; }
        public string UnsafeProblem { get; set; }

        private readonly Dictionary<LibrarySymbol, SymbolTerms> terms = new Dictionary<LibrarySymbol, SymbolTerms>();

        /// <summary>The search terms of <paramref name="symbol"/>, computed once per loaded index.</summary>
        /// <remarks>Thread-safe: concurrent lookups share the cached index.</remarks>
        public SymbolTerms TermsOf(LibrarySymbol symbol) {
            lock (terms) {
                if (!terms.TryGetValue(symbol, out var entry)) {
                    entry = PyRevitLibraryIndex.TermsFor(symbol);
                    terms[symbol] = entry;
                }
                return entry;
            }
        }
    }

    /// <summary>Singular, lower-case words of a symbol, split by where they appear.</summary>
    internal sealed class SymbolTerms {
        public HashSet<string> Name { get; set; }
        public string NameText { get; set; }
        public HashSet<string> Automation { get; set; }
        public HashSet<string> Text { get; set; }
    }

    /// <summary>
    /// One entry of <c>pyrevitlib/pyrevit/agent/unsafe_symbols.json</c>: a function that an agent
    /// run refuses (<c>deny</c>), tracks and detaches when it ends (<c>managed</c>), or should avoid
    /// without a runtime guard (<c>warn</c>), with the reviewed warning text.
    /// </summary>
    internal sealed class UnsafeSymbol {
        public string Name { get; set; }
        public string Tier { get; set; }
        public string Warning { get; set; }
        public List<string> Aliases { get; set; } = new List<string>();

        private IEnumerable<string> Names() {
            return new[] { Name }.Concat(Aliases);
        }

        /// <summary>True when <paramref name="fullName"/> is the name or an alias, case-insensitively.</summary>
        public bool IsSymbol(string fullName) {
            return Names().Contains(fullName, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True when <paramref name="query"/> is the name or an alias, case-insensitively, or a
        /// shorter dotted tail of one (<c>kill_tasks</c>, <c>coreutils.kill_tasks</c>).
        /// </summary>
        public bool Matches(string query) {
            return Names().Any(candidate =>
                string.Equals(candidate, query, StringComparison.OrdinalIgnoreCase)
                || candidate.EndsWith("." + query, StringComparison.OrdinalIgnoreCase));
        }
    }
}
