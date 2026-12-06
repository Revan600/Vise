using System.Security.Cryptography;
using System.Text;
using Vise.CodeIntel.Text;

namespace Vise.Prompts;

public sealed class MarkdownIncludeException(string message) : Exception(message);

/// <summary>A file a prompt was built from: where, its content hash, its size.</summary>
public sealed record IncludedFile(string Path, string Hash, long Bytes);

public sealed record ExpandedMarkdown(string Text, IReadOnlyList<IncludedFile> Files);

/// <summary>
/// Expands lines that hold only <c>@path</c> or <c>@path#Heading</c>: the file, or its section under that heading up to
/// the next heading of the same or a higher level. Paths are relative to the including file and must lie under one of
/// <paramref name="roots"/>; fenced code is left alone; <c>\@</c> at the start of a line is a plain <c>@</c>. Nesting
/// deeper than <paramref name="maxDepth"/> or a result over <paramref name="maxChars"/> is an error.
/// </summary>
public sealed class MarkdownIncludes(IReadOnlyList<string> roots, int maxDepth = MarkdownIncludes.DefaultMaxDepth, int maxChars = MarkdownIncludes.DefaultMaxChars)
{
    public const int DefaultMaxDepth = 8;
    public const int DefaultMaxChars = 400_000;
    private readonly string[] fullRoots = [.. roots.Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)) + Path.DirectorySeparatorChar)];

    /// <summary>Expands a file the caller chose; only what it includes is held to the roots.</summary>
    public ExpandedMarkdown ExpandFile(string path)
    {
        var full = Path.GetFullPath(path);
        var files = new List<IncludedFile>();
        var text = Expand(Read(full, files), Path.GetDirectoryName(full)!, [full], files);
        return new ExpandedMarkdown(text, files);
    }

    public ExpandedMarkdown Expand(string text, string baseDirectory)
    {
        var files = new List<IncludedFile>();
        return new ExpandedMarkdown(Expand(text, baseDirectory, [], files), files);
    }

    private string Expand(string text, string baseDirectory, IReadOnlyList<string> including, List<IncludedFile> files)
    {
        var output = new StringBuilder();
        var fenced = false;
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = line.Trim();
            // A fence opens or closes on a line of its own; ```code``` within a line is inline code.
            if (trimmed.StartsWith("```", StringComparison.Ordinal) && !trimmed[3..].Contains("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
            }

            if (!fenced && trimmed.StartsWith("\\@", StringComparison.Ordinal))
            {
                output.Append(line.Remove(line.IndexOf('\\', StringComparison.Ordinal), 1)).Append('\n');
            }
            else if (fenced || trimmed.Length < 2 || trimmed[0] != '@' || IncludedPath(trimmed).Contains(' ', StringComparison.Ordinal))
            {
                output.Append(line).Append('\n');
            }
            else
            {
                output.Append(Include(trimmed[1..], baseDirectory, including, files)).Append('\n');
            }

            if (output.Length > maxChars)
            {
                throw new MarkdownIncludeException($"the expanded text passes {maxChars} characters ({Chain(including)})");
            }
        }

        return output.ToString(0, Math.Max(0, output.Length - 1));
    }

    private string Include(string reference, string baseDirectory, IReadOnlyList<string> including, List<IncludedFile> files)
    {
        var hash = reference.IndexOf('#', StringComparison.Ordinal);
        var (path, heading) = hash < 0 ? (reference, null) : (reference[..hash], reference[(hash + 1)..]);
        if (path.Contains("://", StringComparison.Ordinal))
        {
            throw new MarkdownIncludeException($"@{reference}: only files can be included, not URLs ({Chain(including)})");
        }

        var full = Path.GetFullPath(Path.Combine(baseDirectory, path));
        if (including.Contains(full, StringComparer.OrdinalIgnoreCase))
        {
            throw new MarkdownIncludeException($"@{reference} includes itself: {Chain([.. including, full])}");
        }

        if (including.Count >= maxDepth)
        {
            throw new MarkdownIncludeException($"@{reference}: includes nest deeper than {maxDepth} ({Chain(including)})");
        }

        if (fullRoots.FirstOrDefault(r => full.StartsWith(r, PathComparison)) is not { } root)
        {
            throw new MarkdownIncludeException($"@{reference}: {full} is outside the folders includes may read: {string.Join(", ", fullRoots)}");
        }

        // A link below the root could lead anywhere: it is not followed.
        for (var probe = full; probe.Length >= root.Length; probe = Path.GetDirectoryName(probe)!)
        {
            FileSystemInfo entry = Directory.Exists(probe) ? new DirectoryInfo(probe) : new FileInfo(probe);
            if (entry.Exists && entry.LinkTarget is not null)
            {
                throw new MarkdownIncludeException($"@{reference}: {probe} is a link; includes do not follow links ({Chain(including)})");
            }
        }

        if (!File.Exists(full))
        {
            throw new MarkdownIncludeException($"@{reference}: no file {full} ({Chain(including)})");
        }

        var text = Read(full, files);
        if (heading is not null)
        {
            text = MarkdownSections.Section(text, heading)
                ?? throw new MarkdownIncludeException($"@{reference}: {full} has no heading '{heading}' ({Chain(including)})");
        }

        return Expand(text.TrimEnd(), Path.GetDirectoryName(full)!, [.. including, full], files);
    }

    private static string Read(string full, List<IncludedFile> files)
    {
        var bytes = File.ReadAllBytes(full);
        if (!files.Any(f => string.Equals(f.Path, full, StringComparison.OrdinalIgnoreCase)))
        {
            files.Add(new IncludedFile(full, Convert.ToHexStringLower(SHA256.HashData(bytes))[..16], bytes.Length));
        }

        // A byte order mark would stand before the first heading and hide it.
        return new UTF8Encoding(false).GetString(bytes.AsSpan(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0));
    }

    // "@path#Heading With Spaces": the path before the heading is what may not hold a space (else it is prose: "@ home").
    private static string IncludedPath(string line) => line.IndexOf('#', StringComparison.Ordinal) is var hash and >= 0 ? line[..hash] : line;

    // Folders of the same name in another case are other folders where the file system tells case apart.
    private static StringComparison PathComparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static string Chain(IReadOnlyList<string> including) => including.Count == 0 ? "top level" : string.Join(" -> ", including);
}
