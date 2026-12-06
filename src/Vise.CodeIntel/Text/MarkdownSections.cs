namespace Vise.CodeIntel.Text;

/// <summary>Markdown headings: their outline, and the text under one of them.</summary>
public static class MarkdownSections
{
    /// <param name="Line">The heading's line, 1-based.</param>
    /// <param name="EndLine">The last line of its section: before the next heading of the same or a higher level, or the file's last.</param>
    /// <param name="Chars">The section's length, the heading line through <paramref name="EndLine"/>, with its line breaks.</param>
    public readonly record struct Heading(int Level, string Title, int Line, int EndLine, int Chars);

    /// <summary>Headings outside fenced code, with 1-based lines.</summary>
    public static IReadOnlyList<Heading> Outline(string text)
    {
        var lines = Lines(text);
        var found = new List<(int Level, string Title, int Line)>();
        (char Mark, int Run)? fence = null;
        for (var i = 0; i < lines.Length; i++)
        {
            if (fence is { } open)
            {
                fence = Closes(lines[i], open) ? null : open;
            }
            else if (Opening(lines[i]) is { } opening)
            {
                fence = opening;
            }
            else if (Level(lines[i]) is > 0 and var level)
            {
                found.Add((level, lines[i][level..].Trim(), i + 1));
            }
        }

        // Where each line starts in the text with \n breaks: a section's length is a difference of two.
        var starts = new int[lines.Length + 1];
        for (var i = 0; i < lines.Length; i++)
        {
            starts[i + 1] = starts[i] + lines[i].Length + 1;
        }

        var last = lines.Length > 1 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        var headings = new List<Heading>(found.Count);
        for (var h = 0; h < found.Count; h++)
        {
            var end = last;
            for (var next = h + 1; next < found.Count; next++)
            {
                if (found[next].Level <= found[h].Level)
                {
                    end = found[next].Line - 1;
                    break;
                }
            }

            headings.Add(new Heading(found[h].Level, found[h].Title, found[h].Line, end, starts[end] - starts[found[h].Line - 1] - 1));
        }

        return headings;
    }

    /// <summary>From the heading titled <paramref name="title"/> to the next heading of the same or a higher level; null without one.</summary>
    public static string? Section(string text, string title)
    {
        foreach (var heading in Outline(text))
        {
            if (string.Equals(heading.Title, title, StringComparison.Ordinal))
            {
                return string.Join('\n', Lines(text)[(heading.Line - 1)..heading.EndLine]);
            }
        }

        return null;
    }

    // Three or more ` or ~ open fenced code; ```x``` on one line is inline code, as a backtick fence's info string holds no backtick.
    private static (char Mark, int Run)? Opening(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.Length < 3 || trimmed[0] is not ('`' or '~'))
        {
            return null;
        }

        var run = trimmed.AsSpan().IndexOfAnyExcept(trimmed[0]) is var other and >= 0 ? other : trimmed.Length;
        return run >= 3 && (trimmed[0] == '~' || !trimmed.AsSpan(run).Contains('`')) ? (trimmed[0], run) : null;
    }

    // Only a run of the opening's mark, at least as long, and nothing else closes it: ~~~ inside ``` is text.
    private static bool Closes(string line, (char Mark, int Run) fence)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= fence.Run && trimmed.AsSpan().IndexOfAnyExcept(fence.Mark) < 0;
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
