using System.Text;

namespace Vise.Prompts;

public sealed class MarkdownIncludeException(string message) : Exception(message);

/// <summary>
/// Expands lines that hold only <c>@path</c> or <c>@path#Heading</c>: the file, or its section under that heading up to
/// the next heading of the same or a higher level. Paths are relative to the including file; fenced code is left alone.
/// </summary>
public static class MarkdownIncludes
{
    public static string ExpandFile(string path) => Expand(File.ReadAllText(path), Path.GetDirectoryName(Path.GetFullPath(path))!, [Path.GetFullPath(path)]);

    public static string Expand(string text, string baseDirectory) => Expand(text, baseDirectory, []);

    private static string Expand(string text, string baseDirectory, IReadOnlyList<string> including)
    {
        var output = new StringBuilder();
        var fenced = false;
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
            }

            if (fenced || trimmed.Length < 2 || trimmed[0] != '@' || trimmed.Contains(' ', StringComparison.Ordinal))
            {
                output.Append(line).Append('\n');
                continue;
            }

            output.Append(Include(trimmed[1..], baseDirectory, including)).Append('\n');
        }

        return output.ToString(0, Math.Max(0, output.Length - 1));
    }

    private static string Include(string reference, string baseDirectory, IReadOnlyList<string> including)
    {
        var hash = reference.IndexOf('#', StringComparison.Ordinal);
        var (path, heading) = hash < 0 ? (reference, null) : (reference[..hash], reference[(hash + 1)..]);
        if (path.Contains("://", StringComparison.Ordinal))
        {
            throw new MarkdownIncludeException($"@{reference}: only files can be included, not URLs");
        }

        var full = Path.GetFullPath(Path.Combine(baseDirectory, path));
        if (including.Contains(full, StringComparer.OrdinalIgnoreCase))
        {
            throw new MarkdownIncludeException($"@{reference} includes itself: {string.Join(" -> ", including.Append(full))}");
        }

        if (!File.Exists(full))
        {
            throw new MarkdownIncludeException($"@{reference}: no file {full}");
        }

        var text = File.ReadAllText(full);
        if (heading is not null)
        {
            text = Section(text, heading) ?? throw new MarkdownIncludeException($"@{reference}: {full} has no heading '{heading}'");
        }

        return Expand(text.TrimEnd(), Path.GetDirectoryName(full)!, [.. including, full]);
    }

    private static string? Section(string text, string heading)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var start = 0; start < lines.Length; start++)
        {
            var level = Level(lines[start]);
            if (level == 0 || !string.Equals(lines[start][level..].Trim(), heading, StringComparison.Ordinal))
            {
                continue;
            }

            var end = start + 1;
            while (end < lines.Length && Level(lines[end]) is var next && (next == 0 || next > level))
            {
                end++;
            }

            return string.Join('\n', lines[start..end]);
        }

        return null;
    }

    private static int Level(string line)
    {
        var level = 0;
        while (level < line.Length && line[level] == '#')
        {
            level++;
        }

        return level is > 0 and <= 6 && level < line.Length && line[level] == ' ' ? level : 0;
    }
}
