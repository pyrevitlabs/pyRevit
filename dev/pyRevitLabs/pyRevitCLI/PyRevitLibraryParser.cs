using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace pyRevitCLI {
    /// <summary>
    /// A public function, class, method or module of pyrevitlib or rpw, read from source.
    /// </summary>
    internal sealed class LibrarySymbol {
        public string Module { get; set; }
        public string Name { get; set; }
        public string Owner { get; set; }
        public string Kind { get; set; }
        public string Signature { get; set; }
        public string Doc { get; set; }
        public AutomationMetadata Automation { get; set; }

        /// <summary>The symbol's 1-based line in <see cref="File"/>.</summary>
        public int Line { get; set; }

        /// <summary>The symbol's source file, relative to the library root, with forward slashes.</summary>
        public string File { get; set; }

        /// <summary>The base classes of a class, as written, or null for any other symbol.</summary>
        public List<string> Bases { get; set; }

        /// <summary>The reviewed unsafe-list entry that names this symbol, or null.</summary>
        public UnsafeSymbol Flag { get; set; }

        public string FullName => Owner == null ? $"{Module}.{Name}" : $"{Module}.{Owner}.{Name}";
        public string Summary => (Doc ?? string.Empty).Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? string.Empty;
    }

    /// <summary>
    /// Stable metadata attached to a Python library symbol for agent discovery.
    /// </summary>
    internal sealed class AutomationMetadata {
        public string Id { get; set; }
        public string PlainEnglish { get; set; }
        public string Mode { get; set; }
        public List<string> Effects { get; set; }
        public string Context { get; set; }
        public string Transaction { get; set; }

        /// <summary>
        /// The marker's <c>inputs</c> declaration, or null when it declares none. An empty
        /// list is an operation that takes no inputs.
        /// </summary>
        public List<AutomationInput> Inputs { get; set; }
    }

    /// <summary>
    /// Reads the public symbols and automation markers of one pyrevitlib or rpw source file.
    /// </summary>
    /// <remarks>
    /// A line scanner, not an importer: it needs neither Revit nor a Python install. Private
    /// names (leading underscore) are left out, and a malformed automation marker is dropped
    /// instead of failing the file.
    /// </remarks>
    internal static class PyRevitLibraryParser {
        private static readonly Regex ClassStart = new Regex(@"^(?<indent>[ \t]*)class\s+(?<name>\w+)", RegexOptions.Compiled);
        private static readonly Regex DefStart = new Regex(@"^(?<indent>\s*)(?:async\s+)?def\s+(?<name>\w+)\s*\(", RegexOptions.Compiled);
        private static readonly Regex Assignment = new Regex(@"^[ \t]*(?<name>[A-Za-z]\w*)\s*(?::[^=]+?)?\s*=(?!=)\s*(?<value>.*)$", RegexOptions.Compiled);
        private static readonly Regex PrivateCall = new Regex(@"^(?<class>_\w+)\s*\(", RegexOptions.Compiled);
        private static readonly Regex ChainedTarget = new Regex(@"^(?<name>[A-Za-z]\w*)\s*=(?!=)\s*(?<value>.*)$", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex ConstantName = new Regex(@"^[A-Z][A-Z0-9_]*$", RegexOptions.Compiled);
        private static readonly Regex DocPrefix = new Regex(@"^[rRuUbBfF]{0,2}", RegexOptions.Compiled);
        private static readonly HashSet<string> AssignmentKeywords = new HashSet<string> { "else", "try", "finally", "except" };
        private static readonly Regex Decorator = new Regex(@"^\s*@(?<name>[\w.]+)", RegexOptions.Compiled);
        private static readonly Regex AutomationOperation = new Regex(@"^\s*@automation\.operation\s*\(", RegexOptions.Compiled);
        private static readonly Regex AutomationType = new Regex(@"^\s*@automation\.type\s*\(", RegexOptions.Compiled);
        private static readonly Regex AutomationId = new Regex(@"^\s*(?:""(?<double>(?:\\.|[^""])*)""|'(?<single>(?:\\.|[^'])*)')", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex AutomationValue = new Regex(@"(?:^|,)\s*(?<name>PlainEnglish|mode|context|transaction)\s*=\s*(?:""(?<double>(?:\\.|[^""])*)""|'(?<single>(?:\\.|[^'])*)')", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex AutomationEffects = new Regex(@"(?:^|,)\s*effects\s*=\s*\((?<values>.*?)\)", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex AutomationInputs = new Regex(@"(?:^|,)\s*inputs\s*=\s*\((?<values>.*?)\)", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex QuotedValue = new Regex(@"(?:""(?<double>(?:\\.|[^""])*)""|'(?<single>(?:\\.|[^'])*)')", RegexOptions.Compiled | RegexOptions.Singleline);

        internal static List<LibrarySymbol> ParseFile(string root, string file) {
            var module = ModuleName(root, file);
            var relativeFile = file.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace(Path.DirectorySeparatorChar, '/');
            var lines = File.ReadAllLines(file);
            var continuation = ContinuationLines(lines);
            var symbols = new List<LibrarySymbol>();
            var privateMembers = new Dictionary<string, List<LibrarySymbol>>();
            var privateDocs = new Dictionary<string, string>();
            var attributes = new HashSet<string>();
            var pending = new List<PendingSingleton>();
            var classes = new Stack<ClassFrame>();
            var defs = new Stack<int>();

            var moduleDocLine = 0;
            while (moduleDocLine < lines.Length && (lines[moduleDocLine].Trim().Length == 0 || lines[moduleDocLine].TrimStart().StartsWith("#")))
                moduleDocLine++;
            symbols.Add(new LibrarySymbol {
                Module = module,
                Name = module.Split('.').Last(),
                Kind = "module",
                Doc = ReadDocstring(lines, moduleDocLine),
                File = relativeFile,
                Line = 1,
            });

            var decorators = new List<string>();
            AutomationMetadata automation = null;
            for (var index = 0; index < lines.Length; index++) {
                if (continuation[index])
                    continue;
                var line = lines[index];
                var text = line.TrimStart();
                if (text.Length == 0 || text[0] == '#')
                    continue;
                var indent = line.Length - text.Length;
                while (defs.Count > 0 && defs.Peek() >= indent)
                    defs.Pop();
                while (classes.Count > 0 && classes.Peek().Indent >= indent)
                    classes.Pop();

                if (AutomationOperation.IsMatch(line) || AutomationType.IsMatch(line)) {
                    var markerLine = index;
                    try {
                        automation = ReadAutomation(lines, ref index, AutomationType.IsMatch(line));
                    }
                    catch (Exception ex) when (ex is AgentClientException || ex is ArgumentException) {
                        automation = null;
                        index = markerLine;
                    }
                    continue;
                }
                var decorator = Decorator.Match(line);
                if (decorator.Success) {
                    decorators.Add(decorator.Groups["name"].Value);
                    continue;
                }

                var classMatch = ClassStart.Match(line);
                if (classMatch.Success) {
                    var classAutomation = automation;
                    var classLine = index + 1;
                    var className = classMatch.Groups["name"].Value;
                    decorators.Clear();
                    automation = null;
                    var bases = string.Empty;
                    var open = classMatch.Index + classMatch.Length;
                    while (open < line.Length && char.IsWhiteSpace(line[open]))
                        open++;
                    if (open < line.Length && line[open] == '(') {
                        var header = ReadSignature(lines, ref index, open);
                        bases = header.EndsWith(")") ? header.Substring(1, header.Length - 2).Trim() : header.Substring(1).Trim();
                    }
                    var parent = classes.Count > 0 ? classes.Peek() : null;
                    var frame = new ClassFrame {
                        Indent = indent,
                        Hidden = defs.Count > 0 || (parent != null && (parent.Hidden || className.StartsWith("_"))),
                    };
                    var classDoc = ReadDocstring(lines, index + 1);
                    if (!frame.Hidden && parent == null && className.StartsWith("_")) {
                        frame.PrivateRoot = className;
                        frame.Owner = className;
                        privateMembers[className] = new List<LibrarySymbol>();
                        privateDocs[className] = classDoc;
                    }
                    else if (!frame.Hidden) {
                        frame.PrivateRoot = parent?.PrivateRoot;
                        frame.Owner = parent == null ? className : parent.Owner + "." + className;
                        frame.Symbol = new LibrarySymbol {
                            Module = module,
                            Owner = parent?.Owner,
                            Name = className,
                            Kind = "class",
                            Signature = "()",
                            Doc = bases.Length > 0 ? ((classDoc ?? string.Empty) + "\n\nBases: " + bases + ".").Trim() : classDoc,
                            Automation = classAutomation,
                            File = relativeFile,
                            Line = classLine,
                            Bases = SplitBases(bases),
                        };
                        AddSymbol(symbols, privateMembers, parent, frame.Symbol);
                    }
                    classes.Push(frame);
                    continue;
                }

                var def = DefStart.Match(line);
                if (def.Success) {
                    var name = def.Groups["name"].Value;
                    var defLine = index + 1;
                    var signature = ReadSignature(lines, ref index, def.Index + def.Length - 1);
                    var owner = classes.Count > 0 ? classes.Peek() : null;
                    var isMethod = owner != null;
                    var accessor = decorators.Any(entry => entry.EndsWith(".setter") || entry.EndsWith(".deleter"));
                    var skip = defs.Count > 0 || (owner != null && owner.Hidden) || accessor
                               || (name.StartsWith("_") && name != "__init__") || (name == "__init__" && !isMethod);
                    if (!skip && name == "__init__") {
                        if (owner.Symbol != null)
                            owner.Symbol.Signature = DropSelf(signature);
                    }
                    else if (!skip) {
                        AddSymbol(symbols, privateMembers, owner, new LibrarySymbol {
                            Module = module,
                            Owner = owner?.Owner,
                            Name = name,
                            Kind = isMethod ? (decorators.Contains("property") ? "property" : "method") : "function",
                            Signature = isMethod ? DropSelf(signature) : signature,
                            Doc = ReadDocstring(lines, index + 1),
                            Automation = automation,
                            File = relativeFile,
                            Line = defLine,
                        });
                    }
                    defs.Push(indent);
                    decorators.Clear();
                    automation = null;
                    continue;
                }

                if (defs.Count == 0 && classes.Count == 0)
                    ReadAssignment(lines, continuation, index, module, relativeFile, symbols, attributes, pending, privateMembers, privateDocs);
                decorators.Clear();
                automation = null;
            }
            ResolveSingletons(pending, module, symbols, privateMembers, privateDocs, attributes);
            return symbols;
        }

        private sealed class PendingSingleton {
            public string Name;
            public string PrivateClass;
            public string FallbackDoc;
            public List<LibrarySymbol> Members;
            public string Doc;
            public string File;
            public int Line;
        }

        private sealed class ClassFrame {
            public int Indent;
            public string Owner;
            public LibrarySymbol Symbol;
            public string PrivateRoot;
            public bool Hidden;
        }

        private static void AddSymbol(List<LibrarySymbol> symbols, Dictionary<string, List<LibrarySymbol>> privateMembers, ClassFrame frame, LibrarySymbol symbol) {
            if (frame?.PrivateRoot != null)
                privateMembers[frame.PrivateRoot].Add(symbol);
            else
                symbols.Add(symbol);
        }

        private static void ReadAssignment(string[] lines, bool[] continuation, int index, string module, string relativeFile,
                                           List<LibrarySymbol> symbols, HashSet<string> attributes, List<PendingSingleton> pending,
                                           Dictionary<string, List<LibrarySymbol>> privateMembers, Dictionary<string, string> privateDocs) {
            var assignment = Assignment.Match(lines[index]);
            if (!assignment.Success)
                return;
            var end = index;
            while (end + 1 < lines.Length && continuation[end + 1])
                end++;
            var names = new List<string> { assignment.Groups["name"].Value };
            var value = assignment.Groups["value"].Value;
            Match chained;
            while ((chained = ChainedTarget.Match(value)).Success) {
                names.Add(chained.Groups["name"].Value);
                value = chained.Groups["value"].Value;
            }
            var expression = new StringBuilder(StripComment(value));
            for (var next = index + 1; next <= end; next++)
                expression.Append(' ').Append(StripComment(lines[next]));
            var privateClass = PrivateSingletonClass(expression.ToString());
            var doc = ReadDocstring(lines, end + 1);

            foreach (var name in names) {
                if (name.StartsWith("_") || AssignmentKeywords.Contains(name))
                    continue;
                if (privateClass != null) {
                    privateMembers.TryGetValue(privateClass, out var members);
                    privateDocs.TryGetValue(privateClass, out var privateDoc);
                    pending.Add(new PendingSingleton { Name = name, PrivateClass = privateClass, Members = members, Doc = privateDoc, FallbackDoc = doc, File = relativeFile, Line = index + 1 });
                    continue;
                }
                if (!ConstantName.IsMatch(name) || !attributes.Add(name))
                    continue;
                symbols.Add(new LibrarySymbol {
                    Module = module,
                    Name = name,
                    Kind = "attribute",
                    Doc = doc,
                    File = relativeFile,
                    Line = index + 1,
                });
            }
        }

        private static void ResolveSingletons(List<PendingSingleton> pending, string module, List<LibrarySymbol> symbols,
                                              Dictionary<string, List<LibrarySymbol>> privateMembers, Dictionary<string, string> privateDocs,
                                              HashSet<string> attributes) {
            var projections = new Dictionary<string, (List<LibrarySymbol> Source, HashSet<LibrarySymbol> Projected)>();
            foreach (var entry in pending) {
                var known = entry.Members != null || privateMembers.ContainsKey(entry.PrivateClass);
                if (!known && !ConstantName.IsMatch(entry.Name))
                    continue;
                var doc = entry.Members != null ? entry.Doc : known ? privateDocs[entry.PrivateClass] : entry.FallbackDoc;
                if (attributes.Add(entry.Name)) {
                    symbols.Add(new LibrarySymbol {
                        Module = module,
                        Name = entry.Name,
                        Kind = "attribute",
                        Doc = doc,
                        File = entry.File,
                        Line = entry.Line,
                    });
                }
                else if (known) {
                    var existing = symbols.First(symbol => symbol.Owner == null && symbol.Kind == "attribute" && symbol.Name == entry.Name);
                    existing.Doc = doc;
                }
                if (!known)
                    continue;
                var source = entry.Members ?? privateMembers[entry.PrivateClass];
                if (projections.TryGetValue(entry.Name, out var previous)) {
                    if (ReferenceEquals(previous.Source, source))
                        continue;
                    symbols.RemoveAll(symbol => previous.Projected.Contains(symbol));
                }
                var projected = new List<LibrarySymbol>();
                foreach (var member in source) {
                    projected.Add(new LibrarySymbol {
                        Module = module,
                        Owner = entry.Name + member.Owner.Substring(entry.PrivateClass.Length),
                        Name = member.Name,
                        Kind = member.Kind,
                        Signature = member.Signature,
                        Doc = member.Doc,
                        Automation = member.Automation,
                        File = member.File,
                        Line = member.Line,
                        Bases = member.Bases,
                    });
                }
                symbols.AddRange(projected);
                projections[entry.Name] = (source, new HashSet<LibrarySymbol>(projected));
            }
        }

        private static string PrivateSingletonClass(string expression) {
            var text = expression.Trim();
            while (text.Length > 1 && text[0] == '(' && MatchingClose(text, 0) == text.Length - 1)
                text = text.Substring(1, text.Length - 2).Trim();
            var call = PrivateCall.Match(text);
            if (!call.Success)
                return null;
            return MatchingClose(text, call.Length - 1) == text.Length - 1 ? call.Groups["class"].Value : null;
        }

        private static int MatchingClose(string text, int open) {
            var depth = 0;
            for (var position = open; position < text.Length; position++) {
                var character = text[position];
                if (character == '"' || character == '\'')
                    position = SkipQuoted(text, position);
                else if (character == '(' || character == '[' || character == '{')
                    depth++;
                else if (character == ')' || character == ']' || character == '}') {
                    depth--;
                    if (depth == 0)
                        return position;
                }
            }
            return -1;
        }

        private static int SkipQuoted(string text, int start) {
            var quote = text[start];
            var triple = new string(quote, 3);
            if (string.CompareOrdinal(text, start, triple, 0, 3) == 0) {
                var close = FindClose(text, start + 3, triple);
                return close < 0 ? text.Length - 1 : close + 2;
            }
            return Math.Min(SkipString(text, start + 1, quote, out _), text.Length - 1);
        }

        private static List<string> SplitBases(string bases) {
            var result = new List<string>();
            var depth = 0;
            var start = 0;
            for (var position = 0; position <= bases.Length; position++) {
                var character = position < bases.Length ? bases[position] : ',';
                if (character == '"' || character == '\'')
                    position = SkipQuoted(bases, position);
                else if (character == '(' || character == '[' || character == '{')
                    depth++;
                else if (character == ')' || character == ']' || character == '}')
                    depth--;
                else if (character == ',' && depth == 0) {
                    var part = bases.Substring(start, position - start).Trim();
                    if (part.Length > 0)
                        result.Add(part);
                    start = position + 1;
                }
            }
            return result;
        }

        private static bool[] ContinuationLines(string[] lines) {
            var result = new bool[lines.Length];
            var depth = 0;
            string triple = null;
            char? openQuote = null;
            var joined = false;
            for (var index = 0; index < lines.Length; index++) {
                result[index] = triple != null || openQuote != null || depth > 0 || joined;
                joined = false;
                var line = lines[index];
                var position = 0;
                var last = ' ';
                if (openQuote != null) {
                    var quoteCharacter = openQuote.Value;
                    position = SkipString(line, 0, quoteCharacter, out var stillOpen);
                    if (stillOpen)
                        continue;
                    openQuote = null;
                    position++;
                }
                if (triple != null) {
                    var close = FindClose(line, 0, triple);
                    if (close < 0)
                        continue;
                    position = close + 3;
                    triple = null;
                }
                for (; position < line.Length; position++) {
                    var character = line[position];
                    if (character == '#')
                        break;
                    if (character == '"' || character == '\'') {
                        var quote = new string(character, 3);
                        last = '"';
                        if (string.CompareOrdinal(line, position, quote, 0, 3) == 0) {
                            var close = FindClose(line, position + 3, quote);
                            if (close < 0) {
                                triple = quote;
                                break;
                            }
                            position = close + 2;
                        }
                        else {
                            position = SkipString(line, position + 1, character, out var continued);
                            if (continued) {
                                openQuote = character;
                                break;
                            }
                        }
                        continue;
                    }
                    if (character == '(' || character == '[' || character == '{')
                        depth++;
                    else if (character == ')' || character == ']' || character == '}')
                        depth = Math.Max(0, depth - 1);
                    if (!char.IsWhiteSpace(character))
                        last = character;
                }
                if (triple == null && last == '\\')
                    joined = true;
            }
            return result;
        }

        private static int FindClose(string line, int from, string quote) {
            for (var position = from; position < line.Length; position++) {
                if (line[position] == '\\')
                    position++;
                else if (string.CompareOrdinal(line, position, quote, 0, 3) == 0)
                    return position;
            }
            return -1;
        }

        private static int SkipString(string line, int start, char quote, out bool continued) {
            continued = false;
            for (var position = start; position < line.Length; position++) {
                if (line[position] == '\\') {
                    if (position == line.Length - 1)
                        continued = true;
                    position++;
                }
                else if (line[position] == quote)
                    return position;
            }
            return line.Length;
        }

        private static AutomationMetadata ReadAutomation(string[] lines, ref int index, bool isType) {
            var decorator = ReadDecorator(lines, ref index);
            var arguments = decorator.Substring(decorator.IndexOf('(') + 1);
            arguments = arguments.Substring(0, arguments.Length - 1);
            var id = ReadString(AutomationId.Match(arguments));
            var values = AutomationValue.Matches(arguments)
                .Cast<Match>()
                .ToDictionary(match => match.Groups["name"].Value, ReadString);
            var effects = AutomationEffects.Match(arguments);
            var effectValues = effects.Success
                ? QuotedValue.Matches(effects.Groups["values"].Value).Cast<Match>().Select(ReadString).ToList()
                : new List<string>();
            if (string.IsNullOrEmpty(id) || !values.ContainsKey("PlainEnglish"))
                throw new AgentClientException("invalid_automation_marker", "A Python automation marker needs a stable id and PlainEnglish value.");
            var inputs = AutomationInputs.Match(arguments);
            var inputValues = inputs.Success
                ? AutomationInput.ParseAll(QuotedValue.Matches(inputs.Groups["values"].Value).Cast<Match>().Select(ReadString))
                : null;
            return new AutomationMetadata {
                Id = id,
                PlainEnglish = values["PlainEnglish"],
                Mode = values.ContainsKey("mode") ? values["mode"] : isType ? "infrastructure" : "query",
                Effects = effectValues,
                Context = values.ContainsKey("context") ? values["context"] : isType ? "none" : "document",
                Transaction = values.ContainsKey("transaction") ? values["transaction"] : "none",
                Inputs = inputValues,
            };
        }

        private static string ReadDecorator(string[] lines, ref int index) {
            var builder = new StringBuilder();
            var depth = 0;
            var quote = '\0';
            for (; index < lines.Length; index++) {
                var line = StripComment(lines[index]);
                builder.Append(line.Trim());
                for (var position = 0; position < line.Length; position++) {
                    var character = line[position];
                    if (quote != '\0') {
                        if (character == '\\')
                            position++;
                        else if (character == quote)
                            quote = '\0';
                    }
                    else if (character == '\"' || character == '\'')
                        quote = character;
                    else if (character == '(')
                        depth++;
                    else if (character == ')') {
                        depth--;
                        if (depth == 0)
                            return builder.ToString();
                    }
                }
            }
            throw new AgentClientException("invalid_automation_marker", "A Python automation marker has an unclosed argument list.");
        }

        private static string ReadString(Match match) {
            if (!match.Success)
                return null;
            var value = match.Groups["double"].Success
                ? match.Groups["double"].Value
                : match.Groups["single"].Value;
            return Regex.Unescape(value);
        }

        private static string ReadSignature(string[] lines, ref int index, int openParen) {
            var builder = new StringBuilder();
            var depth = 0;
            var line = lines[index];
            var position = openParen;
            while (true) {
                for (; position < line.Length; position++) {
                    var character = line[position];
                    if (character == '#')
                        break;
                    if (character == '"' || character == '\'') {
                        var literalEnd = SkipQuoted(line, position);
                        builder.Append(line, position, literalEnd - position + 1);
                        position = literalEnd;
                        continue;
                    }
                    if (character == '(') depth++;
                    if (character == ')') depth--;
                    builder.Append(character);
                    if (depth == 0)
                        return Regex.Replace(builder.ToString(), @"\s+", " ").Replace("( ", "(").Replace(", )", ")").Replace(",)", ")").Replace(" )", ")");
                }
                if (index + 1 >= lines.Length)
                    return builder.ToString();
                index++;
                line = lines[index];
                position = 0;
                builder.Append(' ');
            }
        }

        private static string StripComment(string line) {
            var quote = '\0';
            for (var position = 0; position < line.Length; position++) {
                var character = line[position];
                if (quote != '\0') {
                    if (character == '\\')
                        position++;
                    else if (character == quote)
                        quote = '\0';
                }
                else if (character == '"' || character == '\'') {
                    quote = character;
                }
                else if (character == '#') {
                    return line.Substring(0, position);
                }
            }
            return line;
        }

        private static string DropSelf(string signature) {
            return Regex.Replace(signature, @"^\((self|cls)\s*,?\s*", "(");
        }

        private static string ReadDocstring(string[] lines, int start) {
            var index = start;
            while (index < lines.Length && lines[index].Trim().Length == 0)
                index++;
            if (index >= lines.Length)
                return null;

            var first = lines[index].TrimStart();
            first = first.Substring(DocPrefix.Match(first).Length);
            string quote;
            if (first.StartsWith("\"\"\""))
                quote = "\"\"\"";
            else if (first.StartsWith("'''"))
                quote = "'''";
            else
                return null;

            var body = first.Substring(3);
            var closing = body.IndexOf(quote, StringComparison.Ordinal);
            if (closing >= 0)
                return body.Substring(0, closing).Trim();

            var collected = new List<string> { body };
            for (index++; index < lines.Length; index++) {
                closing = lines[index].IndexOf(quote, StringComparison.Ordinal);
                if (closing >= 0) {
                    collected.Add(lines[index].Substring(0, closing));
                    break;
                }
                collected.Add(lines[index]);
            }
            return Dedent(collected).Trim();
        }

        private static string Dedent(List<string> lines) {
            var indents = lines.Skip(1)
                .Where(line => line.Trim().Length > 0)
                .Select(line => line.Length - line.TrimStart().Length)
                .ToList();
            var common = indents.Count > 0 ? indents.Min() : 0;
            return string.Join("\n", lines.Select((line, i) => i > 0 && line.Length >= common ? line.Substring(common) : line.Trim()));
        }
        private static string ModuleName(string root, string file) {
            var relative = file.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            relative = relative.Substring(0, relative.Length - ".py".Length).Replace(Path.DirectorySeparatorChar, '.').Replace('/', '.');
            return relative.EndsWith(".__init__") ? relative.Substring(0, relative.Length - ".__init__".Length) : relative;
        }
    }
}
