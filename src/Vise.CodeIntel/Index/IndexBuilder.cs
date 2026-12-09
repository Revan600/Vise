using System.Collections.Concurrent;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;

namespace Vise.CodeIntel.Index;

/// <param name="Source"><c>cache</c> when a stored index answered, <c>built</c> when this run built it, <c>waited</c> when another run did.</param>
public sealed record IndexStats(string Source, int Files, int Reused, int Parsed, TimeSpan Elapsed, TimeSpan Waited);

/// <summary>Builds a tree index, taking every file whose content and language did not change from a previous index.</summary>
public sealed class IndexBuilder(LanguageCatalog catalog, SourceText decoder)
{
    private readonly ConcurrentDictionary<string, CodeParser> parsers = new(StringComparer.Ordinal);

    public LanguageCatalog Catalog => catalog;

    public (TreeIndex Index, int Reused, int Parsed) Build(IReadOnlyList<SourceFile> sources, TreeIndex? previous)
    {
        var files = new IndexedFile?[sources.Count];
        var reused = 0;
        Parallel.For(0, sources.Count, i =>
        {
            var source = sources[i];
            if (catalog.ForFile(source.Path) is not { } language)
            {
                return;
            }

            if (previous?.File(source.Path) is { } known && known.Hash == source.Hash && known.LanguageHash == language.Hash)
            {
                files[i] = known;
                Interlocked.Increment(ref reused);
                return;
            }

            byte[] content;
            try
            {
                content = source.Read();
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
            {
                // A file deleted or locked exclusively between scanning and parsing: keep the previous index entry if any.
                if (previous?.File(source.Path) is { } fallback && fallback.LanguageHash == language.Hash)
                {
                    files[i] = fallback;
                    Interlocked.Increment(ref reused);
                }

                return;
            }

            files[i] = Parse(source.Path, source.Hash, content, language);
        });

        var indexed = files.Where(f => f is not null).Select(f => f!).ToList();
        return (new TreeIndex(indexed), reused, indexed.Count - reused);
    }

    public IndexedFile Parse(string path, string hash, byte[] content, LanguageDefinition language)
    {
        var parser = parsers.GetOrAdd(language.Name, _ => new CodeParser(language));
        if (parser.Language != language)
        {
            parser = parsers[language.Name] = new CodeParser(language);
        }

        return new IndexedFile(path, hash, language.Hash, parser.Definitions(decoder.Decode(content).Text));
    }

    public string Decode(byte[] content) => decoder.Decode(content).Text;
}
