namespace Vise.CodeIntel.Text;

/// <summary>Markdown headings: their outline, and the text under one of them.</summary>
public static class MarkdownSections
{
    public readonly record struct Heading(int Level, string Title, int Line);

    /// <summary>Headings outside fenced code, with 1-based lines.</summary>
    public static IReadOnlyList<Heading> Outline(string text)
    {
        var headings = new List<Heading>();
        var fenced = false;
        var lines = Lines(text);
        for (var i = 0; i < lines.Length; i++)
        {
            if (IsFence(lines[i]))
            {
                fenced = !fenced;
            }
            else if (!fenced && Level(lines[i]) is > 0 and var level)
            {
                headings.Add(new Heading(level, lines[i][level..].Trim(), i + 1));
            }
        }

        return headings;
    }

    /// <summary>From the heading titled <paramref name="title"/> to the next heading of the same or a higher level; null without one.</summary>
    public static string? Section(string text, string title)
    {
        var lines = Lines(text);
        var outline = Outline(text);
        for (var h = 0; h < outline.Count; h++)
        {
            if (!string.Equals(outline[h].Title, title, StringComparison.Ordinal))
            {
                continue;
            }

            var end = lines.Length;
            for (var next = h + 1; next < outline.Count; next++)
            {
                if (outline[next].Level <= outline[h].Level)
                {
                    end = outline[next].Line - 1;
                    break;
                }
            }

            return string.Join('\n', lines[(outline[h].Line - 1)..end]);
        }

        return null;
    }

    // A line that opens or closes fenced code; ```x``` on one line is inline code, not a fence.
    public static bool IsFence(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("```", StringComparison.Ordinal) && !trimmed[3..].Contains("```", StringComparison.Ordinal);
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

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
