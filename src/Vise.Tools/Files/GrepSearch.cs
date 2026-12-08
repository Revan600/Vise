using System.Text;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Workspace;

namespace Vise.Tools.Files;

/// <summary>One pass of grep over files: the lines it shows, ripgrep style, and every file's count of matches.</summary>
internal sealed class GrepSearch(IWorkspaceFiles files, SourceText text, GrepOptions options, Annotations notes)
{
    private const int ChunkSize = 256;

    // Unmistakably binary extensions skipped in multi-file scans before reading megabytes of build artifacts into RAM.
    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdb", ".obj", ".o", ".lib", ".a", ".dll", ".exe", ".so", ".dylib", ".pch", ".ilk", ".idb", ".ipdb", ".iobj",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".bmp", ".tif", ".tiff", ".psd",
        ".ttf", ".otf", ".woff", ".woff2", ".eot",
        ".mp3", ".mp4", ".wav", ".ogg", ".webm", ".mov", ".avi", ".flac",
        ".zip", ".gz", ".bz2", ".xz", ".7z", ".rar", ".tar", ".jar", ".class", ".pyc", ".pyo", ".wasm", ".pdf", ".nupkg", ".snupkg",
    };

    public sealed record Result(string Text, IReadOnlyList<(string Path, int Matches)> Counts)
    {
        public int Matches => Counts.Sum(c => c.Matches);
    }

    private sealed record FileMatch(string Path, int Matches, string? Rendered);

    /// <param name="countOnly">Count matches per file and render nothing.</param>
    /// <param name="maxFiles">Stop after finding this many matching files (e.g. a hint probe that discards larger results).</param>
    /// <param name="maxMatches">Stop after finding this many total matches.</param>
    public Result Run(
        Regex regex, IEnumerable<string> paths, int context, bool countOnly, CancellationToken cancellationToken,
        int maxFiles = int.MaxValue, int maxMatches = int.MaxValue)
    {
        var list = paths as IReadOnlyList<string> ?? [.. paths];
        var skipBinaryByName = list.Count > 1;
        var canPrefilter = !HasLineAnchors(regex.ToString());
        var output = new StringBuilder();
        var counts = new List<(string, int)>();
        var totalMatches = 0;

        if (list.Count <= 4)
        {
            foreach (var path in list)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Scan(path, regex, context, countOnly, skipBinaryByName, canPrefilter) is not { } match)
                {
                    continue;
                }

                counts.Add((match.Path, match.Matches));
                totalMatches += match.Matches;
                if (match.Rendered is not null)
                {
                    output.Append(match.Rendered);
                }

                if (counts.Count >= maxFiles || totalMatches >= maxMatches)
                {
                    break;
                }
            }

            return new Result(output.ToString(), counts);
        }

        var parallel = new ParallelOptions { CancellationToken = cancellationToken };
        for (var start = 0; start < list.Count && counts.Count < maxFiles && totalMatches < maxMatches; start += ChunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(ChunkSize, list.Count - start);
            var chunk = new FileMatch?[count];
            try
            {
                Parallel.For(0, count, parallel, offset =>
                {
                    chunk[offset] = Scan(list[start + offset], regex, context, countOnly, skipBinaryByName, canPrefilter);
                });
            }
            catch (AggregateException ae)
            {
                if (ae.Flatten().InnerExceptions.OfType<RegexMatchTimeoutException>().FirstOrDefault() is { } timeout)
                {
                    throw timeout;
                }

                if (ae.Flatten().InnerExceptions.OfType<OperationCanceledException>().FirstOrDefault() is { } canceled)
                {
                    throw canceled;
                }

                throw;
            }

            for (var offset = 0; offset < count; offset++)
            {
                if (chunk[offset] is not { } match)
                {
                    continue;
                }

                counts.Add((match.Path, match.Matches));
                totalMatches += match.Matches;
                if (match.Rendered is not null)
                {
                    output.Append(match.Rendered);
                }

                if (counts.Count >= maxFiles || totalMatches >= maxMatches)
                {
                    break;
                }
            }
        }

        return new Result(output.ToString(), counts);
    }

    private FileMatch? Scan(string path, Regex regex, int context, bool countOnly, bool skipBinaryByName, bool canPrefilter)
    {
        if (skipBinaryByName && BinaryExtensions.Contains(Path.GetExtension(path)))
        {
            return null;
        }

        byte[] content;
        try
        {
            content = files.Read(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        if (BinaryContent.Is(content))
        {
            return null;
        }

        var decoded = text.DecodeText(content).Text;
        if (canPrefilter && !regex.IsMatch(decoded))
        {
            return null;
        }

        var lines = TextFiles.Lines(decoded);
        var hits = new List<int>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (regex.IsMatch(lines[i]))
            {
                hits.Add(i);
            }
        }

        if (hits.Count == 0)
        {
            return null;
        }

        if (countOnly)
        {
            return new FileMatch(path, hits.Count, null);
        }

        var rendered = new StringBuilder();
        Render(path, lines, hits.Count > options.MaxPerFile ? hits[..options.MaxPerFile] : hits, context, rendered);
        return new FileMatch(path, hits.Count, rendered.ToString());
    }

    private static bool HasLineAnchors(string pattern) =>
        pattern.Contains('^') || pattern.Contains('$') || pattern.Contains(@"\A", StringComparison.Ordinal)
        || pattern.Contains(@"\Z", StringComparison.Ordinal) || pattern.Contains(@"\z", StringComparison.Ordinal);

    private void Render(string path, string[] lines, List<int> hits, int context, StringBuilder output)
    {
        var rule = notes.For(path);
        var shown = hits.ToHashSet();
        var next = 0;
        foreach (var hit in hits)
        {
            var from = Math.Max(Math.Max(0, hit - context), next);
            if (context > 0 && output.Length > 0 && (from > next || next == 0))
            {
                output.Append("--\n");
            }

            var to = Math.Min(lines.Length - 1, hit + context);
            for (var i = from; i <= to; i++)
            {
                var match = shown.Contains(i);
                output.Append(path).Append(match ? ':' : '-').Append(i + 1).Append(match ? ": " : "- ").Append(Cut(lines[i].TrimEnd()));
                if (match && rule is not null && Annotations.Owner(lines, i, rule) is { Length: > 0 } owner)
                {
                    output.Append("   <- ").Append(owner);
                }

                output.Append('\n');
            }

            next = to + 1;
        }
    }

    private string Cut(string line) => line.Length <= options.MaxLineChars ? line : line[..options.MaxLineChars] + "...";
}
