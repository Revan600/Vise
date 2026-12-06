using System.Security.Cryptography;
using Vise.CodeIntel.Engine;
using Vise.CodeIntel.Index;

namespace Vise.CodeIntel;

/// <param name="Exact">The occurrence carries the asked qualifier or stands inside its scope; otherwise the name alone matched.</param>
public readonly record struct Reference(string Path, int Line, string Text, bool Exact);

/// <summary>
/// What the code tools ask: definitions of a file, definitions by name, occurrences of a name. The base index is built
/// once, on first use; the work's changed files are parsed on the fly and override it.
/// </summary>
public sealed class CodeIndex(Func<TreeIndex> baseIndex, Func<IReadOnlyDictionary<string, byte[]?>> changes, Func<string, byte[]?> read, IndexBuilder builder)
{
    private static readonly string[] Separators = ["::", "."];
    private readonly Lazy<TreeIndex> baseTree = new(baseIndex);
    private readonly Dictionary<string, IndexedFile> parsedChanges = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    public IndexedFile? File(string path)
    {
        var changed = changes();
        if (!changed.TryGetValue(path, out var content))
        {
            return baseTree.Value.File(path);
        }

        return content is null || builder.Catalog.ForFile(path) is not { } language ? null : Parsed(path, content, language);
    }

    /// <summary>The file's text as the index decoded it, or null when it does not exist.</summary>
    public string? Text(string path) => read(path) is { } bytes ? builder.Decode(bytes) : null;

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
    /// Identifier tokens spelled as the query's name, outside comments and strings, in indexed files under <paramref name="under"/>.
    /// With a qualifier, an occurrence is exact when that qualifier stands before it or it lies inside a definition of that scope.
    /// </summary>
    public IReadOnlyList<Reference> References(string query, string under, int limit)
    {
        var (qualifier, name) = Split(query);
        var result = new List<Reference>();
        foreach (var path in Paths().Where(p => under.Length == 0 || p == under || p.StartsWith(under.TrimEnd('/') + "/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            if (result.Count >= limit || read(path) is not { } bytes || builder.Catalog.ForFile(path) is not { } language)
            {
                continue;
            }

            var text = builder.Decode(bytes);
            if (!text.Contains(name, StringComparison.Ordinal))
            {
                continue;
            }

            var lines = text.Split('\n');
            var tokens = new Lexer(language).Tokenize(text);
            var scopes = qualifier.Length == 0 ? [] : File(path)?.Definitions.Where(d => StartsWithScope(d.Qualified, qualifier)).ToList() ?? [];
            for (var i = 0; i < tokens.Count && result.Count < limit; i++)
            {
                var token = tokens[i];
                if (token.Kind != TokenKind.Identifier || !text.AsSpan(token.Start, token.Length).SequenceEqual(name))
                {
                    continue;
                }

                var exact = qualifier.Length > 0
                    && ((i >= 2 && IsSeparator(text, tokens[i - 1]) && QualifierEndsAt(text, tokens, i - 2, qualifier))
                        || scopes.Any(d => d.Line <= token.Line && token.Line <= d.EndLine));
                result.Add(new Reference(path, token.Line, lines[token.Line - 1].Trim(), exact));
            }
        }

        return qualifier.Length == 0 ? result : [.. result.OrderByDescending(r => r.Exact)];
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

    private static bool StartsWithScope(string qualified, string qualifier)
    {
        var (full, scope) = (Normalize(qualified), Normalize(qualifier));
        return full.StartsWith(scope + ".", StringComparison.Ordinal) || full.Contains("." + scope + ".", StringComparison.Ordinal);
    }

    private static bool IsSeparator(string text, Token token) =>
        token.Kind == TokenKind.Symbol && Separators.Any(s => text.AsSpan(token.Start, token.Length).SequenceEqual(s));

    // The tokens ending at `last` spell the qualifier's last segment (A in N::A::f).
    private static bool QualifierEndsAt(string text, List<Token> tokens, int last, string qualifier)
    {
        var segment = Split(qualifier).Name;
        return tokens[last].Kind == TokenKind.Identifier && text.AsSpan(tokens[last].Start, tokens[last].Length).SequenceEqual(segment);
    }
}
