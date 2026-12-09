using System.Buffers;
using System.Security.Cryptography;
using Vise.CodeIntel.Engine;
using Vise.CodeIntel.Index;

namespace Vise.CodeIntel;

/// <param name="Exact">The occurrence is the asked one: it carries the qualifier, stands inside that scope, or its receiver is declared with that type.</param>
/// <param name="Why">
/// <c>qualifier</c>, <c>scope</c>, <c>type</c>; <c>name</c> when only the name matched; <c>other type</c> when the receiver
/// is declared with another type; <c>arguments</c> when a call passes a number of arguments no definition of the query takes.
/// </param>
/// <param name="Arguments">The number of arguments when the occurrence is a call.</param>
public readonly record struct Reference(string Path, int Line, string Text, bool Exact, string Why, int? Arguments);

/// <param name="Query">Symbol name or qualified name (<c>A::f</c>, <c>A.f</c>) to look up.</param>
/// <param name="Limit">Maximum number of references to return for this query.</param>
/// <param name="Arguments">When set, keep only calls passing that many arguments.</param>
/// <param name="WritesOnly">When true, keep only occurrences that write to the name.</param>
/// <param name="Language">When set, search only files in languages compatible with this one.</param>
public sealed record ReferenceQuery(string Query, int Limit, int? Arguments = null, bool WritesOnly = false, string? Language = null);

/// <summary>
/// What the code tools ask: definitions of a file, definitions by name, occurrences of a name. The base index is built
/// once, on first use; the work's changed files are parsed on the fly and override it.
/// </summary>
public sealed class CodeIndex(
    Func<TreeIndex> baseIndex,
    Func<IReadOnlyDictionary<string, byte[]?>> changes,
    Func<string, byte[]?> read,
    IndexBuilder builder,
    IReadOnlyCollection<string>? externalMounts = null)
{
    private const int ChunkSize = 256;
    private static readonly string[] Separators = ["::", "."];
    private static readonly string[] MemberAccess = [".", "->", "?."];
    private static readonly string[] Assignments = ["=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<=", ">>=", ">>>=", "??=", "||=", "&&=", ":=", "**=", "//=", ".="];
    private static readonly string[] Increments = ["++", "--"];
    private readonly string[] externalPrefixes = [.. (externalMounts ?? [])
        .Select(m => m.Replace('\\', '/').Trim('/'))
        .Where(m => m.Length > 0)
        .Distinct(StringComparer.Ordinal)
        .Select(m => m + "/")];
    private readonly Lazy<TreeIndex> baseTree = new(baseIndex);
    private readonly Dictionary<string, IndexedFile> parsedChanges = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private readonly Dictionary<string, (Languages.LanguageDefinition Language, TokenPattern[] Patterns)> declarationPatterns = new(StringComparer.Ordinal);

    public IndexedFile? File(string path)
    {
        var changed = changes();
        if (!changed.TryGetValue(path, out var content))
        {
            return baseTree.Value.File(path);
        }

        return content is null || builder.Catalog.ForFile(path) is not { } language ? null : Parsed(path, content, language);
    }

    /// <summary>The path is in a language the index parses.</summary>
    public bool Indexes(string path) => builder.Catalog.ForFile(path) is not null;

    /// <summary>The name of the language the index uses for <paramref name="path"/>, or null when unindexed.</summary>
    public string? LanguageName(string path) => builder.Catalog.ForFile(path)?.Name;

    internal Languages.LanguageDefinition? Language(string path) => builder.Catalog.ForFile(path);

    /// <summary>Every name the work's tree defines something with: the base's, and those of the files the work changed.</summary>
    public IReadOnlySet<string> Names()
    {
        var names = new HashSet<string>(baseTree.Value.Names, StringComparer.Ordinal);
        foreach (var (path, content) in changes())
        {
            if (content is not null && builder.Catalog.ForFile(path) is { } language)
            {
                names.UnionWith(Parsed(path, content, language).Definitions.Select(d => d.Name));
            }
        }

        return names;
    }

    /// <summary>A keyword of some language the index reads: never a name a definition can have.</summary>
    public bool IsKeyword(string word)
    {
        foreach (var language in builder.Catalog.Languages)
        {
            if (language.IsKeyword(word))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The path is in a mounted reference tree: searched only when asked for by path.</summary>
    public bool IsExternal(string path) => ExternalMount(path) is not null;

    /// <summary>The mount path that contains <paramref name="path"/> (or equals it), or null for a workspace path.</summary>
    public string? ExternalMount(string path)
    {
        var clean = path.TrimEnd('/');
        foreach (var prefix in externalPrefixes)
        {
            if (clean.StartsWith(prefix, StringComparison.Ordinal)
                || (clean.Length == prefix.Length - 1 && prefix.StartsWith(clean, StringComparison.Ordinal)))
            {
                return prefix[..^1];
            }
        }

        return null;
    }

    /// <summary>True when a mounted reference tree sits strictly under <paramref name="directory"/>.</summary>
    public bool HasExternalUnder(string directory)
    {
        if (externalPrefixes.Length == 0)
        {
            return false;
        }

        if (directory.Length == 0)
        {
            return true;
        }

        var under = directory.TrimEnd('/') + "/";
        foreach (var prefix in externalPrefixes)
        {
            if (prefix.StartsWith(under, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The file's text as the index decoded it, or null when it does not exist.</summary>
    public string? Text(string path) => read(path) is { } bytes ? builder.Decode(bytes) : null;

    /// <summary>Definitions named <paramref name="query"/> as the base has them, before the work: what a removed or renamed definition was.</summary>
    public IReadOnlyList<DefinitionAt> FindAtBase(string query)
    {
        var (qualifier, name) = Split(query);
        return [.. baseTree.Value.Named(name)
            .Where(a => qualifier.Length == 0 || EndsWithQualified(a.Definition.Qualified, query))
            .OrderBy(a => a.File.Path, StringComparer.Ordinal).ThenBy(a => a.Definition.Line)];
    }

    /// <summary>Definitions named <paramref name="query"/>; a qualified query (<c>A::f</c>, <c>A.f</c>) keeps those whose qualified name ends with it.</summary>
    public IReadOnlyList<DefinitionAt> Find(string query, string? kind = null)
    {
        var (qualifier, name) = Split(query);
        var changed = changes();
        var found = new List<DefinitionAt>();
        foreach (var at in baseTree.Value.Named(name))
        {
            if (!changed.ContainsKey(at.File.Path))
            {
                found.Add(at);
            }
        }

        foreach (var (path, content) in changed)
        {
            if (content is not null && builder.Catalog.ForFile(path) is { } language)
            {
                var file = Parsed(path, content, language);
                found.AddRange(file.Definitions.Where(d => d.Name == name).Select(d => new DefinitionAt(file, d)));
            }
        }

        return [.. found
            .Where(a => (kind is null || a.Definition.Kind == kind) && (qualifier.Length == 0 || EndsWithQualified(a.Definition.Qualified, query)))
            .OrderBy(a => a.File.Path, StringComparer.Ordinal).ThenBy(a => a.Definition.Line)];
    }

    /// <summary>
    /// Captures the current overlay changes once for fast repeated name lookups (used by <see cref="CodeMap"/> so it does
    /// not re-read overlay files on every identifier).
    /// </summary>
    internal Func<string, IReadOnlyList<DefinitionAt>> SnapshotFind()
    {
        var baseFiles = baseTree.Value;
        var changed = changes();
        var changedByName = new Dictionary<string, List<DefinitionAt>>(StringComparer.Ordinal);
        foreach (var (path, content) in changed)
        {
            if (content is null || builder.Catalog.ForFile(path) is not { } language)
            {
                continue;
            }

            var file = Parsed(path, content, language);
            foreach (var def in file.Definitions)
            {
                if (!changedByName.TryGetValue(def.Name, out var list))
                {
                    changedByName[def.Name] = list = [];
                }

                list.Add(new DefinitionAt(file, def));
            }
        }

        return name =>
        {
            var found = new List<DefinitionAt>();
            foreach (var at in baseFiles.Named(name))
            {
                if (!changed.ContainsKey(at.File.Path))
                {
                    found.Add(at);
                }
            }

            if (changedByName.TryGetValue(name, out var added))
            {
                found.AddRange(added);
            }

            return found;
        };
    }

    /// <summary>
    /// Identifier tokens spelled as the query's name, outside comments and strings, in indexed files under <paramref name="under"/>;
    /// with <paramref name="arguments"/>, only calls passing that many; with <paramref name="writesOnly"/>, only those
    /// that change the name (assigned, incremented). With a qualifier, exact ones come first.
    /// </summary>
    public IReadOnlyList<Reference> References(string query, string under, int limit, int? arguments = null, bool writesOnly = false) =>
        ReferencesMany([new ReferenceQuery(query, limit, arguments, writesOnly)], under)[0];

    /// <summary>
    /// Runs several <see cref="References"/> queries in a single chunked parallel pass over the indexed files, keeping
    /// deterministic path and line order while stopping early once each query has enough matches.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<Reference>> ReferencesMany(
        IReadOnlyList<ReferenceQuery> queries, string under = "", CancellationToken cancellationToken = default)
    {
        if (queries.Count == 0)
        {
            return [];
        }

        var changed = changes();
        var baseFiles = baseTree.Value;
        var states = new QueryState[queries.Count];
        for (var i = 0; i < queries.Count; i++)
        {
            var q = queries[i];
            var (qualifier, name) = Split(q.Query);
            var segment = Split(qualifier).Name;
            var ranges = qualifier.Length == 0
                ? []
                : Find(q.Query).Where(a => a.Definition.MinArguments >= 0).Select(a => (a.Definition.MinArguments, a.Definition.MaxArguments)).ToList();
            states[i] = new QueryState(i, q, qualifier, name, segment, ranges);
        }

        var active = states.Where(s => !s.Done).ToList();
        if (active.Count == 0)
        {
            return [.. states.Select(s => s.Finish())];
        }

        // Reference trees are searched only when asked for by path: they can be far larger than the workspace.
        var paths = baseFiles.Files.Select(f => f.Path).Where(p => !changed.ContainsKey(p))
            .Concat(changed.Where(c => c.Value is not null && builder.Catalog.ForFile(c.Key) is not null).Select(c => c.Key))
            .Where(p => under.Length == 0
                ? !IsExternal(p)
                : p == under || p.StartsWith(under.TrimEnd('/') + "/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        IReadOnlyList<Definition> DefinitionsOf(string path, Languages.LanguageDefinition language)
        {
            if (!changed.TryGetValue(path, out var content))
            {
                return baseFiles.File(path)?.Definitions ?? [];
            }

            return content is null ? [] : Parsed(path, content, language).Definitions;
        }

        var (needle, allowedLanguages) = BuildFilter(active);
        var parallel = new ParallelOptions { CancellationToken = cancellationToken };

        for (var start = 0; start < paths.Length && active.Count > 0; start += ChunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(ChunkSize, paths.Length - start);
            var snapshot = active;
            var chunkNeedle = needle;
            var chunkLanguages = allowedLanguages;
            var chunkMatches = new List<(int QueryIndex, Reference Match)>?[count];

            Parallel.For(0, count, parallel, offset =>
            {
                var path = paths[start + offset];
                if (builder.Catalog.ForFile(path) is not { } language)
                {
                    return;
                }

                if (chunkLanguages is not null && !chunkLanguages.Contains(language.Name))
                {
                    return;
                }

                if (read(path) is not { } bytes)
                {
                    return;
                }

                var text = builder.Decode(bytes);
                if (text.AsSpan().IndexOfAny(chunkNeedle) < 0)
                {
                    return;
                }

                IReadOnlyList<Definition>? definitions = null;
                List<Candidate>? candidates = null;
                foreach (var state in snapshot)
                {
                    if (state.Query.Language is { } target && !CompatibleLanguage(target, language.Name))
                    {
                        continue;
                    }

                    if (!text.Contains(state.Name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    IReadOnlyList<Definition>? scopes = null;
                    if (!state.NeedsNonExact)
                    {
                        // Non-exact slots are already full: only exact (qualifier, scope, or declared type) matches can
                        // still enter the result. Both qualifier and declared type require Segment to appear in text.
                        definitions ??= DefinitionsOf(path, language);
                        scopes = [.. definitions.Where(d => StartsWithScope(d.Qualified, state.Qualifier))];
                        if (scopes.Count == 0 && !text.Contains(state.Segment, StringComparison.Ordinal))
                        {
                            continue;
                        }
                    }

                    candidates ??= [];
                    candidates.Add(new Candidate(state, scopes));
                }

                if (candidates is null)
                {
                    return;
                }

                definitions ??= DefinitionsOf(path, language);
                var lines = text.Split('\n');
                var structure = FileStructure.Build(text, new Lexer(language).Tokenize(text), language);
                var tokens = structure.CodeSpan;
                DeclaredTypes? types = null;
                List<(int QueryIndex, Reference Match)>? found = null;

                var byName = new Dictionary<string, List<(QueryState State, IReadOnlyList<Definition> Scopes, HashSet<int> DefinedAt)>>(StringComparer.Ordinal);
                foreach (var c in candidates)
                {
                    var scopes = c.Scopes ?? (c.State.Qualifier.Length == 0
                        ? []
                        : [.. definitions.Where(d => StartsWithScope(d.Qualified, c.State.Qualifier))]);
                    var definedAt = definitions.Where(d => d.Name == c.State.Name).Select(d => d.Line).ToHashSet();
                    if (!byName.TryGetValue(c.State.Name, out var list))
                    {
                        byName[c.State.Name] = list = [];
                    }

                    list.Add((c.State, scopes, definedAt));
                }

                var lookup = byName.GetAlternateLookup<ReadOnlySpan<char>>();
                for (var i = 0; i < tokens.Length; i++)
                {
                    var token = tokens[i];
                    if (token.Kind != TokenKind.Identifier || !lookup.TryGetValue(text.AsSpan(token.Start, token.Length), out var matching))
                    {
                        continue;
                    }

                    var lineText = lines[token.Line - 1].Trim();
                    foreach (var (state, scopes, definedAt) in matching)
                    {
                        // A definition's own parameter list is not a call.
                        var call = definedAt.Contains(token.Line) ? null : Arguments.OfCall(tokens, text, i);
                        if ((state.Query.Arguments is { } wanted && call != wanted)
                            || (state.Query.WritesOnly && !IsWrite(tokens, text, i, language)))
                        {
                            continue;
                        }

                        var why = "name";
                        if (state.Qualifier.Length > 0)
                        {
                            if (i >= 2 && IsSeparator(text, tokens[i - 1]) && Is(text, tokens[i - 2], state.Segment))
                            {
                                why = "qualifier";
                            }
                            else if (scopes.Any(d => d.Line <= token.Line && token.Line <= d.EndLine))
                            {
                                why = "scope";
                            }
                            else if (i >= 2 && IsMember(text, tokens[i - 1]) && tokens[i - 2].Kind == TokenKind.Identifier)
                            {
                                types ??= new DeclaredTypes(structure, Declarations(language));
                                var receiver = text.Substring(tokens[i - 2].Start, tokens[i - 2].Length);
                                why = types.Of(receiver, token.Line) switch
                                {
                                    null => "name",
                                    var type when type == state.Segment => "type",
                                    _ => "other type",
                                };
                            }
                        }

                        var exact = why is "qualifier" or "scope" or "type";
                        if (exact && call is { } argCount && state.Ranges.Count > 0 && !state.Ranges.Any(r => argCount >= r.Min && argCount <= r.Max))
                        {
                            (exact, why) = (false, "arguments");
                        }

                        if (!exact && !state.NeedsNonExact)
                        {
                            continue;
                        }

                        found ??= [];
                        found.Add((state.Index, new Reference(path, token.Line, lineText, exact, why, call)));
                    }
                }

                chunkMatches[offset] = found;
            });

            var changedActive = false;
            for (var offset = 0; offset < count; offset++)
            {
                if (chunkMatches[offset] is not { } matches)
                {
                    continue;
                }

                foreach (var (qi, match) in matches)
                {
                    var state = states[qi];
                    if (state.Done)
                    {
                        continue;
                    }

                    state.Add(match);
                    if (state.Done)
                    {
                        changedActive = true;
                    }
                }
            }

            if (changedActive)
            {
                active = [.. active.Where(s => !s.Done)];
                if (active.Count > 0)
                {
                    (needle, allowedLanguages) = BuildFilter(active);
                }
            }
        }

        return [.. states.Select(s => s.Finish())];
    }

    internal static bool CompatibleLanguage(string target, string candidate) =>
        target == candidate
        || (target is "javascript" or "typescript" && candidate is "javascript" or "typescript")
        || (target is "java" or "kotlin" && candidate is "java" or "kotlin");

    private (SearchValues<string> Needle, HashSet<string>? AllowedLanguages) BuildFilter(List<QueryState> active)
    {
        var needle = SearchValues.Create([.. active.Select(s => s.Name).Distinct(StringComparer.Ordinal)], StringComparison.Ordinal);
        if (active.Any(s => s.Query.Language is null))
        {
            return (needle, null);
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var language in builder.Catalog.Languages)
        {
            if (active.Any(s => CompatibleLanguage(s.Query.Language!, language.Name)))
            {
                allowed.Add(language.Name);
            }
        }

        return (needle, allowed);
    }

    private readonly record struct Candidate(QueryState State, IReadOnlyList<Definition>? Scopes);

    private sealed class QueryState(
        int index, ReferenceQuery query, string qualifier, string name, string segment, List<(int Min, int Max)> ranges)
    {
        public int Index { get; } = index;
        public ReferenceQuery Query { get; } = query;
        public string Qualifier { get; } = qualifier;
        public string Name { get; } = name;
        public string Segment { get; } = segment;
        public List<(int Min, int Max)> Ranges { get; } = ranges;
        public List<Reference> Exact { get; } = [];
        public List<Reference> NonExact { get; } = [];

        public bool Done => Query.Limit <= 0 || Name.Length == 0 || (Qualifier.Length == 0 ? NonExact.Count >= Query.Limit : Exact.Count >= Query.Limit);

        public bool NeedsNonExact => Qualifier.Length == 0 ? NonExact.Count < Query.Limit : Exact.Count + NonExact.Count < Query.Limit;

        public void Add(Reference match)
        {
            if (Qualifier.Length == 0)
            {
                if (NonExact.Count < Query.Limit)
                {
                    NonExact.Add(match);
                }

                return;
            }

            if (match.Exact)
            {
                if (Exact.Count < Query.Limit)
                {
                    Exact.Add(match);
                }
            }
            else if (NeedsNonExact)
            {
                NonExact.Add(match);
            }
        }

        public List<Reference> Finish()
        {
            if (Qualifier.Length == 0)
            {
                return NonExact;
            }

            var remaining = Math.Max(0, Query.Limit - Exact.Count);
            return remaining == 0 ? Exact : [.. Exact, .. NonExact.Take(remaining)];
        }
    }

    private IndexedFile Parsed(string path, byte[] content, Languages.LanguageDefinition language)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        lock (gate)
        {
            if (parsedChanges.TryGetValue(path, out var known) && known.Hash == hash)
            {
                return known;
            }
        }

        var file = builder.Parse(path, hash, content, language);
        lock (gate)
        {
            parsedChanges[path] = file;
        }

        return file;
    }

    private static (string Qualifier, string Name) Split(string query)
    {
        var at = -1;
        var length = 0;
        foreach (var separator in Separators)
        {
            var i = query.LastIndexOf(separator, StringComparison.Ordinal);
            if (i > at)
            {
                at = i;
                length = separator.Length;
            }
        }

        return at < 0 ? ("", query) : (query[..at], query[(at + length)..]);
    }

    private static string Normalize(string qualified) => qualified.Replace("::", ".", StringComparison.Ordinal);

    private static bool EndsWithQualified(string qualified, string query)
    {
        var (full, asked) = (Normalize(qualified), Normalize(query));
        return full == asked || full.EndsWith("." + asked, StringComparison.Ordinal);
    }

    // The scope's own definition (class Cart: its field initialisers too) or one inside it (Cart.Total).
    private static bool StartsWithScope(string qualified, string qualifier)
    {
        var (full, scope) = (Normalize(qualified), Normalize(qualifier));
        return full == scope || full.EndsWith("." + scope, StringComparison.Ordinal)
            || full.StartsWith(scope + ".", StringComparison.Ordinal) || full.Contains("." + scope + ".", StringComparison.Ordinal);
    }

    private static bool IsSeparator(string text, Token token) =>
        token.Kind == TokenKind.Symbol && Separators.Any(s => text.AsSpan(token.Start, token.Length).SequenceEqual(s));

    private static bool Is(string text, Token token, string word) =>
        token.Kind == TokenKind.Identifier && text.AsSpan(token.Start, token.Length).SequenceEqual(word);

    // name = ..., name[i] += ..., name++, --name; not name == ... . Not f(name=1) where that names an argument, nor the name
    // after "i++" that ends the line before.
    private static bool IsWrite(ReadOnlySpan<Token> tokens, string text, int name, Languages.LanguageDefinition language)
    {
        if (name > 0 && IsAnySymbol(text, tokens[name - 1], Increments) && tokens[name - 1].Line == tokens[name].Line
            && !(name > 1 && tokens[name - 2].Line == tokens[name].Line && IsOperand(text, tokens[name - 2])))
        {
            return true;
        }

        if (language.Parameters.NamedArgument is { } named && name > 1 && name + 1 < tokens.Length && IsAnySymbol(text, tokens[name + 1], [named])
            && IsAnySymbol(text, tokens[name - 1], ["(", ","]) && InCall(tokens, text, name, language))
        {
            return false;
        }

        var next = name + 1;
        while (next < tokens.Length && IsAnySymbol(text, tokens[next], ["["]))
        {
            for (var depth = 0; next < tokens.Length; next++)
            {
                depth += IsAnySymbol(text, tokens[next], ["["]) ? 1 : IsAnySymbol(text, tokens[next], ["]"]) ? -1 : 0;
                if (depth == 0)
                {
                    next++;
                    break;
                }
            }
        }

        return next < tokens.Length && (IsAnySymbol(text, tokens[next], Assignments) || IsAnySymbol(text, tokens[next], Increments));
    }

    private static bool IsOperand(string text, Token token) =>
        token.Kind is TokenKind.Identifier or TokenKind.Number || (token.Kind == TokenKind.Symbol && IsAnySymbol(text, token, [")", "]"]));

    // The name stands directly in the argument list of a call: its "(" follows a name that is no keyword (not "for (", "if (").
    private static bool InCall(ReadOnlySpan<Token> tokens, string text, int name, Languages.LanguageDefinition language)
    {
        var depth = 0;
        for (var k = name - 1; k >= 0; k--)
        {
            if (IsAnySymbol(text, tokens[k], [")", "]", "}"]))
            {
                depth++;
            }
            else if (IsAnySymbol(text, tokens[k], ["(", "[", "{"]))
            {
                if (depth-- > 0)
                {
                    continue;
                }

                return IsAnySymbol(text, tokens[k], ["("]) && k > 0 && tokens[k - 1].Kind == TokenKind.Identifier
                    && !language.IsKeyword(text.AsSpan(tokens[k - 1].Start, tokens[k - 1].Length));
            }
        }

        return false;
    }

    private static bool IsAnySymbol(string text, Token token, string[] symbols) =>
        token.Kind == TokenKind.Symbol && symbols.Any(s => text.AsSpan(token.Start, token.Length).SequenceEqual(s));

    private static bool IsMember(string text, Token token) =>
        token.Kind == TokenKind.Symbol && MemberAccess.Any(s => text.AsSpan(token.Start, token.Length).SequenceEqual(s));

    private TokenPattern[] Declarations(Languages.LanguageDefinition language)
    {
        lock (gate)
        {
            if (!declarationPatterns.TryGetValue(language.Name, out var patterns) || patterns.Language != language)
            {
                declarationPatterns[language.Name] = patterns = (language, [.. language.Declarations.Select(d => TokenPattern.Declaration(d, language))]);
            }

            return patterns.Patterns;
        }
    }
}
