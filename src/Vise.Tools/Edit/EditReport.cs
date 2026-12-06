using System.Text;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Tools.Files;
using Vise.Workspace;

namespace Vise.Tools.Edit;

/// <summary>
/// What the writing tools say after a change, so the model need not read the file again: the changed lines as they now
/// read, the file's size and encoding, problems a quick check finds, and where a missed old text parts from the file.
/// </summary>
internal static class EditReport
{
    private const int Around = 3;
    private const int Whole = 60;
    private const int Ends = 25;
    private const int Regions = 3;
    private const int NearLines = 8;
    private const int MinProbeChars = 8;
    private const int MinSharedChars = 12;
    private const int MaxSiblings = 15;
    private const int MaxQuoteChars = 120;

    /// <summary>Where each replacement lands in the new text: occurrences shift by the length change of those before.</summary>
    public static List<int> Starts(string text, string oldText, string newText, bool all)
    {
        var starts = new List<int>();
        for (int i = text.IndexOf(oldText, StringComparison.Ordinal), k = 0; i >= 0 && (all || k == 0);
             i = text.IndexOf(oldText, i + oldText.Length, StringComparison.Ordinal), k++)
        {
            starts.Add(i + (k * (newText.Length - oldText.Length)));
        }

        return starts;
    }

    /// <summary>The changed lines with three around, numbered as read numbers them; a long region shows its two ends.</summary>
    public static string Snippet(string text, IReadOnlyList<int> starts, int newLength) =>
        Snippet(text, [.. starts.Select(s => (s, newLength))]);

    /// <param name="changes">Where each replacement starts in the new text, and how long it is there.</param>
    public static string Snippet(string text, IReadOnlyList<(int Start, int Length)> changes)
    {
        var lines = TextFiles.Lines(text.Replace("\r\n", "\n", StringComparison.Ordinal));
        // Replacements a few lines apart share one region.
        var regions = new List<(int From, int To)>();
        foreach (var (start, length) in changes)
        {
            var first = LineOf(text, start);
            var last = length > 0 ? LineOf(text, start + length - 1) : first;
            var (from, to) = (Math.Max(1, first - Around), Math.Max(1, Math.Min(lines.Length, last + Around)));
            if (regions.Count > 0 && from <= regions[^1].To + 1)
            {
                regions[^1] = (regions[^1].From, Math.Max(regions[^1].To, to));
            }
            else
            {
                regions.Add((from, to));
            }
        }

        var output = new StringBuilder();
        foreach (var (from, to) in regions.Take(Regions))
        {
            output.Append($"lines {from}-{to} now:\n");
            for (var n = from; n <= to; n++)
            {
                if (to - from + 1 > Whole && n == from + Ends)
                {
                    output.Append($"... ({to - from + 1 - (2 * Ends)} lines) ...\n");
                    n = to - Ends;
                    continue;
                }

                output.Append(n).Append('\t').Append(n <= lines.Length ? lines[n - 1] : "").Append('\n');
            }
        }

        if (regions.Count > Regions)
        {
            output.Append($"({regions.Count - Regions} more changed regions not shown)\n");
        }

        return output.ToString().TrimEnd('\n');
    }

    /// <summary>Where an old text that is not in the file parts from it, with the file's lines there to copy.</summary>
    public static string NearMiss(string text, string oldText)
    {
        var plainText = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var plainOld = oldText.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = plainText.Split('\n');
        // The longest start of the old text the file holds; a longer start never matches when a shorter one does not.
        int lo = 0, hi = plainOld.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (plainText.Contains(plainOld[..mid], StringComparison.Ordinal))
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        var oldLines = plainOld.Split('\n');
        var matched = plainOld[..lo].Count(c => c == '\n');
        string Numbered(int from) => string.Join('\n', Enumerable.Range(from, Math.Max(0, Math.Min(NearLines, lines.Length - from + 1))).Select(n => $"{n}\t{lines[n - 1]}"));
        if (matched >= 1)
        {
            var at = plainText.IndexOf(plainOld[..lo], StringComparison.Ordinal);
            var differ = plainText[..at].Count(c => c == '\n') + 1 + matched;
            return $"its first {matched} line(s) match the file at line {differ - matched}, then your line {matched + 1} reads "
                + $"`{Quote(oldLines[matched])}` while the file has, from line {differ}:\n{Numbered(differ)}\n"
                + "Copy the old text from these lines exactly (the file may have changed since you last saw it).";
        }

        var probe = oldLines.Select(l => l.Trim()).FirstOrDefault(l => l.Length >= MinProbeChars);
        var hit = probe is null ? -1 : Array.FindIndex(lines, l => l.Contains(probe, StringComparison.Ordinal));
        return hit >= 0
            ? $"its first line is at line {hit + 1}, but the text differs within that line (spaces or a changed word); the file has:\n{Numbered(hit + 1)}\nCopy the old text from these lines exactly."
            : $"not even its first line `{Quote(probe ?? oldLines[0])}` is in the file (changed or never there); read the part you mean and copy it exactly.";
    }

    /// <summary>The file's size as a limit may need it: lines, characters, bytes and encoding.</summary>
    public static string Size(byte[] content, SourceText text)
    {
        var decoded = text.DecodeText(content);
        var lines = TextFiles.Lines(decoded.Text).Length;
        return $"file now {lines} lines, {decoded.Text.Length} chars, {content.Length} bytes, {decoded.EncodingName}{(decoded.Bom ? " with BOM" : "")}";
    }

    /// <summary>Problems a quick check of the written file finds (YAML that no longer parses); empty when there are none.</summary>
    public static string Check(string path, string text)
    {
        if (!path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        try
        {
            YamlOutline.Of(text, 1);
            return "";
        }
        catch (YamlDotNet.Core.YamlException e)
        {
            return $"\nYAML ERROR at line {e.Start.Line}, column {e.Start.Column}: {e.Message}";
        }
    }

    /// <summary>The same old text in sibling files of the same kind: replace_in_files does them in one call.</summary>
    public static string SameTextElsewhere(IWorkspaceFiles files, SourceText text, string path, string oldText)
    {
        var plain = oldText.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (plain.Trim().Length < MinSharedChars)
        {
            return "";
        }

        var folder = Parent(path);
        var extension = Path.GetExtension(path);
        var others = new List<string>();
        foreach (var other in files.Files(folder))
        {
            if (other == path || Parent(other) != folder || !other.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var content = files.Read(other);
            if (!BinaryContent.Is(content) && text.DecodeText(content).Text.Replace("\r\n", "\n", StringComparison.Ordinal).Contains(plain, StringComparison.Ordinal))
            {
                others.Add(other[(other.LastIndexOf('/') + 1)..]);
            }
        }

        if (others.Count == 0)
        {
            return "";
        }

        var where = folder.Length == 0 ? "the root" : folder;
        // "./*.cs" is the root's files only: a glob without a folder would take every folder.
        var glob = (folder.Length == 0 ? "./" : folder + "/") + "*" + extension;
        return $"\nThe same old text is also in {others.Count} other file(s) of {where}: {string.Join(", ", others.Take(MaxSiblings))}. "
            + $"If they need the same change, replace_in_files with glob {glob} does them all in one call.";
    }

    /// <summary>Files of the workspace that hold the text, for an edit that came without a path.</summary>
    public static List<string> Holding(IWorkspaceFiles files, SourceText text, string oldText, int limit)
    {
        var plain = oldText.Replace("\r\n", "\n", StringComparison.Ordinal);
        var probe = plain.Split('\n').Select(l => l.Trim()).Where(l => l.Length >= MinProbeChars).OrderByDescending(l => l.Length).FirstOrDefault();
        if (probe is null)
        {
            return [];
        }

        var found = new List<string>();
        foreach (var path in files.Files("").Order(StringComparer.Ordinal))
        {
            var content = files.Read(path);
            if (!BinaryContent.Is(content) && text.DecodeText(content).Text.Replace("\r\n", "\n", StringComparison.Ordinal) is var body
                && body.Contains(probe, StringComparison.Ordinal) && body.Contains(plain, StringComparison.Ordinal))
            {
                found.Add(path);
                if (found.Count >= limit)
                {
                    break;
                }
            }
        }

        return found;
    }

    private static int LineOf(string text, int offset)
    {
        var line = 1;
        for (var i = 0; i < offset && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    private static string Parent(string path) => path.Contains('/', StringComparison.Ordinal) ? path[..path.LastIndexOf('/')] : "";

    private static string Quote(string line) => line.Length > MaxQuoteChars ? line[..MaxQuoteChars] + "..." : line;
}
