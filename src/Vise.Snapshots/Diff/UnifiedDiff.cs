using System.Text;

namespace Vise.Snapshots.Diff;

/// <summary>The unified diff format, as <c>git diff</c> and <c>git apply</c> read it.</summary>
public static class UnifiedDiff
{
    public const int DefaultContext = 3;

    // A last line without a newline differs from the same line with one; the marker makes the diff see that.
    private const string NoNewlineMarker = "\0";
    private const string NoNewlineNote = "\\ No newline at end of file";

    /// <param name="oldPath">Null for a new file.</param>
    /// <param name="newPath">Null for a deleted file.</param>
    public static string Format(string? oldPath, string? newPath, TextLines before, TextLines after, int context = DefaultContext)
    {
        var a = Marked(before);
        var b = Marked(after);
        var edits = LineDiff.Compute(a, b);
        if (edits.All(e => e.Kind == EditKind.Equal))
        {
            return "";
        }

        var path = newPath ?? oldPath!;
        var text = new StringBuilder();
        text.Append("diff --git a/").Append(path).Append(" b/").Append(path).Append('\n');
        if (oldPath is null)
        {
            text.Append("new file mode 100644\n");
        }
        else if (newPath is null)
        {
            text.Append("deleted file mode 100644\n");
        }

        text.Append("--- ").Append(oldPath is null ? "/dev/null" : "a/" + oldPath).Append('\n');
        text.Append("+++ ").Append(newPath is null ? "/dev/null" : "b/" + newPath).Append('\n');
        foreach (var hunk in Hunks(edits, context))
        {
            AppendHunk(text, hunk, a, b);
        }

        return text.ToString();
    }

    private static List<string> Marked(TextLines text)
    {
        var lines = text.Lines.ToList();
        if (!text.EndsWithNewline && lines.Count > 0)
        {
            lines[^1] += NoNewlineMarker;
        }

        return lines;
    }

    // Changes closer than 2 * context lines share a hunk; each hunk keeps up to context equal lines on both sides.
    private static List<List<Edit>> Hunks(IReadOnlyList<Edit> edits, int context)
    {
        var hunks = new List<List<Edit>>();
        var current = new List<Edit>();
        for (var i = 0; i < edits.Count; i++)
        {
            var e = edits[i];
            if (e.Kind != EditKind.Equal)
            {
                current.Add(e);
                continue;
            }

            var hasChange = current.Any(c => c.Kind != EditKind.Equal);
            var isLast = i == edits.Count - 1;
            if (hasChange && (isLast || e.Count > 2 * context))
            {
                current.Add(e with { Count = Math.Min(context, e.Count) });
                hunks.Add(current);
                current = [];
            }
            else if (hasChange)
            {
                current.Add(e);
                continue;
            }

            if (!isLast)
            {
                var lead = Math.Min(context, e.Count);
                current = [new Edit(EditKind.Equal, e.A + e.Count - lead, e.B + e.Count - lead, lead)];
            }
        }

        if (current.Any(c => c.Kind != EditKind.Equal))
        {
            hunks.Add(current);
        }

        return hunks;
    }

    private static void AppendHunk(StringBuilder text, List<Edit> hunk, List<string> a, List<string> b)
    {
        var aCount = hunk.Where(e => e.Kind != EditKind.Insert).Sum(e => e.Count);
        var bCount = hunk.Where(e => e.Kind != EditKind.Delete).Sum(e => e.Count);
        text.Append("@@ -").Append(Range(hunk[0].A, aCount)).Append(" +").Append(Range(hunk[0].B, bCount)).Append(" @@\n");
        foreach (var e in hunk)
        {
            for (var n = 0; n < e.Count; n++)
            {
                var (sign, line) = e.Kind switch
                {
                    EditKind.Equal => (' ', a[e.A + n]),
                    EditKind.Delete => ('-', a[e.A + n]),
                    _ => ('+', b[e.B + n]),
                };
                var noNewline = line.EndsWith(NoNewlineMarker, StringComparison.Ordinal);
                text.Append(sign).Append(noNewline ? line[..^1] : line).Append('\n');
                if (noNewline)
                {
                    text.Append(NoNewlineNote).Append('\n');
                }
            }
        }
    }

    private static string Range(int start, int count) =>
        count == 0 ? $"{start},0" : count == 1 ? $"{start + 1}" : $"{start + 1},{count}";
}
