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

/// <summary>
/// What the code tools ask: definitions of a file, definitions by name, occurrences of a name. The base index is built
/// once, on first use; the work's changed files are parsed on the fly and override it.
/// </summary>
public sealed class CodeIndex(Func<TreeIndex> baseIndex, Func<IReadOnlyDictionary<string, byte[]?>> changes, Func<string, byte[]?> read, IndexBuilder builder)
{
    private const string ExternalPrefix = "ext/";
    private const int MaxGathered = 20_000;
    private static readonly string[] Separators = ["::", "."];
    private static readonly string[] MemberAccess = [".", "->", "?."];
    private static readonly string[] Assignments = ["=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<=", ">>=", ">>>=", "??=", "||=", "&&=", ":=", "**=", "//=", ".="];
    private static readonly string[] Increments = ["++", "--"];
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

    internal Languages.LanguageDefinition? Language(string path) => builder.Catalog.ForFile(path);

    /// <summary>Every name the work's tree defines something with: the base's, and those of the files the work changed.</summary>
    public IReadOnlySet<string> Names()
    {
        var names = new HashSet<string>(baseTree.Value.Names, StringComparer.Ordinal);
        foreach (var (path, content) in changes())
        {
            if (content is not null && File(path) is { } file)
            {
                names.UnionWith(file.Definitions.Select(d => d.Name));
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

    /// <summary>The path is in a reference tree: searched only when asked for by path.</summary>
    internal static bool External(string path) => path.StartsWith(ExternalPrefix, StringComparison.Ordinal);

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
            if (content is not null && File(path) is { } file)
            {
                found.AddRange(file.Definitions.Where(d => d.Name == name).Select(d => new DefinitionAt(file, d)));
            }
        }

        return [.. found
            .Where(a => (kind is null || a.Definition.Kind == kind) && (qualifier.Length == 0 || EndsWithQualified(a.Definition.Qualified, query)))
            .OrderBy(a => a.File.Path, StringComparer.Ordinal).ThenBy(a => a.Definition.Line)];
    }

    /// <summary>
    /// Identifier tokens spelled as the query's name, outside comments and strings, in indexed files under <paramref name="under"/>;
    /// with <paramref name="arguments"/>, only calls passing that many; with <paramref name="writesOnly"/>, only those
    /// that change the name (assigned, incremented). With a qualifier, exact ones come first.
    /// </summary>
    public IReadOnlyList<Reference> References(string query, string under, int limit, int? arguments = null, bool writesOnly = false)
    {
        var (qualifier, name) = Split(query);
        var segment = Split(qualifier).Name;
        var ranges = qualifier.Length == 0
            ? []
            : Find(query).Where(a => a.Definition.MinArguments >= 0).Select(a => (a.Definition.MinArguments, a.Definition.MaxArguments)).ToList();
        var result = new List<Reference>();
        // With a qualifier the exact ones come first: all are gathered before the limit cuts, or name-only ones in early
        // files would push out exact ones in later files.
        var gather = qualifier.Length == 0 ? limit : Math.Max(limit, MaxGathered);
        // Reference trees are searched only when asked for by path: they can be far larger than the workspace.
        var paths = Paths().Where(p => under.Length == 0
            ? !p.StartsWith(ExternalPrefix, StringComparison.Ordinal)
            : p == under || p.StartsWith(under.TrimEnd('/') + "/", StringComparison.Ordinal));
        foreach (var path in paths.Order(StringComparer.Ordinal))
        {
            if (result.Count >= gather || read(path) is not { } bytes || builder.Catalog.ForFile(path) is not { } language)
            {
                continue;
            }

            var text = builder.Decode(bytes);
            if (!text.Contains(name, StringComparison.Ordinal))
            {
                continue;
            }

            var lines = text.Split('\n');
            var structure = FileStructure.Build(text, new Lexer(language).Tokenize(text), language);
            var tokens = structure.CodeSpan;
            var definitions = File(path)?.Definitions ?? [];
            var scopes = qualifier.Length == 0 ? [] : definitions.Where(d => StartsWithScope(d.Qualified, qualifier)).ToList();
            var definedAt = definitions.Where(d => d.Name == name).Select(d => d.Line).ToHashSet();
            DeclaredTypes? types = null;
            for (var i = 0; i < tokens.Length && result.Count < gather; i++)
            {
                var token = tokens[i];
                if (token.Kind != TokenKind.Identifier || !text.AsSpan(token.Start, token.Length).SequenceEqual(name))
                {
                    continue;
                }

                // A definition's own parameter list is not a call.
                var call = definedAt.Contains(token.Line) ? null : Arguments.OfCall(tokens, text, i);
                if ((arguments is { } wanted && call != wanted) || (writesOnly && !IsWrite(tokens, text, i, language)))
                {
                    continue;
                }

                var why = "name";
                if (qualifier.Length > 0)
                {
                    if (i >= 2 && IsSeparator(text, tokens[i - 1]) && Is(text, tokens[i - 2], segment))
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
                            var type when type == segment => "type",
                            _ => "other type",
                        };
                    }
                }

                var exact = why is "qualifier" or "scope" or "type";
                if (exact && call is { } count && ranges.Count > 0 && !ranges.Any(r => count >= r.MinArguments && count <= r.MaxArguments))
                {
                    (exact, why) = (false, "arguments");
                }

                result.Add(new Reference(path, token.Line, lines[token.Line - 1].Trim(), exact, why, call));
            }
        }

        return qualifier.Length == 0 ? result : [.. result.OrderByDescending(r => r.Exact).Take(limit)];
    }

    private IEnumerable<string> Paths()
    {
        var changed = changes();
        return baseTree.Value.Files.Select(f => f.Path).Where(p => !changed.ContainsKey(p))
            .Concat(changed.Where(c => c.Value is not null && builder.Catalog.ForFile(c.Key) is not null).Select(c => c.Key));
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
