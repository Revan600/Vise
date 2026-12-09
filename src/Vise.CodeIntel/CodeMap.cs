using Vise.CodeIntel.Engine;
using Vise.CodeIntel.Index;

namespace Vise.CodeIntel;

/// <param name="Weight">What the file's definitions weigh together; see <see cref="CodeMap"/>.</param>
/// <param name="Definitions">The file's definitions the text names, in line order.</param>
public sealed record MapFile(string Path, double Weight, IReadOnlyList<Definition> Definitions);

/// <summary>
/// The definitions some text uses from the rest of the code, one hop from what a run starts with. Each identifier of the
/// text that names definitions counts once, shared among them: a name defined once says more than one defined in every
/// file (Get, Add). A definition that holds others (a type, more than a method) weighs <see cref="ContainerWeight"/> times
/// as much. Definitions whose lines the text already shows, and reference trees, are left out.
/// </summary>
public static class CodeMap
{
    /// <summary>How much more a definition that holds other definitions weighs than one that holds none.</summary>
    public const double ContainerWeight = 2;

    /// <param name="sources">The text, by the path it comes from: its language says what an identifier is.</param>
    /// <param name="shown">Lines already in front of the reader: a definition starting on one is not news.</param>
    /// <param name="commonNames">A name defined in more places than this tells nothing (Count, Item) and is left out; 0 keeps every name.</param>
    /// <returns>Files by weight, the heaviest first; equal weights by path, so the same input gives the same map.</returns>
    public static IReadOnlyList<MapFile> Related(
        CodeIndex code, IEnumerable<(string Path, string Text)> sources, IReadOnlyList<ShownRange> shown, int commonNames = 0)
    {
        // A name in code names code of its own language; its keywords (static, def) name nothing.
        var names = new HashSet<(string Language, string Name)>();
        foreach (var (path, text) in sources)
        {
            if (code.Language(path) is not { } language)
            {
                continue;
            }

            foreach (var token in new Lexer(language).Tokenize(text))
            {
                if (token.Kind == TokenKind.Identifier && !language.IsKeyword(text.AsSpan(token.Start, token.Length)))
                {
                    names.Add((language.Name, text.Substring(token.Start, token.Length)));
                }
            }
        }

        var files = new Dictionary<string, (double Weight, List<Definition> Definitions)>(StringComparer.Ordinal);
        var find = code.SnapshotFind();
        foreach (var (language, name) in names)
        {
            // The name's share goes to the project's definitions only: a copy in a reference tree does not thin it.
            var found = find(name).Where(a => !code.IsExternal(a.File.Path) && code.Language(a.File.Path)?.Name == language).ToList();
            if (commonNames > 0 && found.Count > commonNames)
            {
                continue;
            }

            foreach (var at in found)
            {
                var path = at.File.Path;
                if (Shows(shown, path, at.Definition.Line))
                {
                    continue;
                }

                var weight = (HoldsOthers(at.File, at.Definition) ? ContainerWeight : 1) / found.Count;
                var entry = files.TryGetValue(path, out var known) ? known : (0, []);
                entry.Definitions.Add(at.Definition);
                files[path] = (entry.Weight + weight, entry.Definitions);
            }
        }

        return [.. files
            .OrderByDescending(f => f.Value.Weight).ThenBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => new MapFile(f.Key, f.Value.Weight, [.. f.Value.Definitions.Distinct().OrderBy(d => d.Line).ThenBy(d => d.Qualified, StringComparer.Ordinal)]))];
    }

    private static bool Shows(IReadOnlyList<ShownRange> shown, string path, int line)
    {
        foreach (var range in shown)
        {
            if (range.Path == path && range.First <= line && line <= range.Last)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HoldsOthers(IndexedFile file, Definition outer)
    {
        foreach (var d in file.Definitions)
        {
            if (d != outer && d.Line >= outer.Line && d.EndLine <= outer.EndLine && (d.Line > outer.Line || d.EndLine < outer.EndLine))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Lines <paramref name="First"/> to <paramref name="Last"/> of a file, already in front of the reader.</summary>
public readonly record struct ShownRange(string Path, int First, int Last);
