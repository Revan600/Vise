using Vise.CodeIntel.Engine;

namespace Vise.CodeIntel.Index;

/// <summary>A file to index: its workspace-relative path, its content hash, and how to read it when it must be parsed.</summary>
public sealed record SourceFile(string Path, string Hash, Func<byte[]> Read);

/// <param name="LanguageHash">The hash of the language definition the file was parsed with.</param>
public sealed record IndexedFile(string Path, string Hash, string LanguageHash, IReadOnlyList<Definition> Definitions);

public readonly record struct DefinitionAt(IndexedFile File, Definition Definition);

/// <summary>The definitions of a set of files, by path and by name; immutable, so shared freely.</summary>
public sealed class TreeIndex
{
    /// <summary>Changes whenever the engine would find different definitions in the same text; part of every key.</summary>
    public const int EngineVersion = 4;

    private readonly Dictionary<string, IndexedFile> byPath;
    private readonly Dictionary<string, List<DefinitionAt>> byName = new(StringComparer.Ordinal);

    public TreeIndex(IEnumerable<IndexedFile> files)
    {
        byPath = files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        foreach (var file in byPath.Values)
        {
            foreach (var definition in file.Definitions)
            {
                if (!byName.TryGetValue(definition.Name, out var list))
                {
                    byName[definition.Name] = list = [];
                }

                list.Add(new DefinitionAt(file, definition));
            }
        }
    }

    public static TreeIndex Empty { get; } = new([]);

    public IReadOnlyCollection<IndexedFile> Files => byPath.Values;

    public int DefinitionCount => byName.Values.Sum(l => l.Count);

    public IndexedFile? File(string path) => byPath.GetValueOrDefault(path);

    public IReadOnlyList<DefinitionAt> Named(string name) => byName.TryGetValue(name, out var list) ? list : [];

    /// <summary>Every name something is defined with.</summary>
    public IEnumerable<string> Names => byName.Keys;
}
