using System.Globalization;
using System.Text.RegularExpressions;

namespace Vise.Review;

/// <param name="Kind"><c>-</c> removed, <c>+</c> added, a space for context.</param>
/// <param name="OldLine">The line on the base, 0 for an added line.</param>
/// <param name="NewLine">The line in the work, 0 for a removed line.</param>
public readonly record struct DiffLine(char Kind, int OldLine, int NewLine, string Text);

public sealed record FileDiff(string Path, bool Added, bool Deleted, IReadOnlyList<DiffLine> Lines);

/// <summary>Reads a unified diff (git's form) into files and numbered lines.</summary>
public static partial class UnifiedDiffReader
{
    public static IReadOnlyList<FileDiff> Read(string diff)
    {
        var files = new List<FileDiff>();
        string? path = null;
        bool added = false, deleted = false;
        var lines = new List<DiffLine>();
        int oldLine = 0, newLine = 0;
        var inHunk = false;

        void Flush()
        {
            if (path is not null)
            {
                files.Add(new FileDiff(path, added, deleted, [.. lines]));
            }

            lines.Clear();
            path = null;
            added = deleted = false;
        }

        foreach (var raw in diff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (raw.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush();
                inHunk = false;
                var b = raw.LastIndexOf(" b/", StringComparison.Ordinal);
                var quoted = raw.LastIndexOf(" \"b/", StringComparison.Ordinal);
                path = quoted >= 0 ? Unquote(raw[(quoted + 1)..])[2..] : b >= 0 ? raw[(b + 3)..] : null;
            }
            else if (!inHunk && raw.StartsWith("new file mode", StringComparison.Ordinal))
            {
                added = true;
            }
            else if (!inHunk && raw.StartsWith("deleted file mode", StringComparison.Ordinal))
            {
                deleted = true;
            }
            else if (!inHunk && raw.StartsWith("rename to ", StringComparison.Ordinal))
            {
                path = Unquote(raw["rename to ".Length..]);
            }
            else if (!inHunk && raw.StartsWith("Binary files ", StringComparison.Ordinal))
            {
                // Binary files a/x and /dev/null differ: no hunks follow, the header says what happened.
                added |= raw.StartsWith("Binary files /dev/null ", StringComparison.Ordinal);
                deleted |= raw.EndsWith(" /dev/null differ", StringComparison.Ordinal);
            }
            else if (!inHunk && raw.StartsWith("--- ", StringComparison.Ordinal))
            {
                added |= raw == "--- /dev/null";
            }
            else if (!inHunk && raw.StartsWith("+++ ", StringComparison.Ordinal))
            {
                deleted |= raw == "+++ /dev/null";
                var target = Unquote(raw[4..]);
                if (raw != "+++ /dev/null" && target.StartsWith("b/", StringComparison.Ordinal))
                {
                    path = target[2..];
                }
            }
            else if (HunkHeader().Match(raw) is { Success: true } hunk)
            {
                inHunk = true;
                oldLine = Number(hunk.Groups[1].Value);
                newLine = Number(hunk.Groups[2].Value);
            }
            else if (path is not null && raw.Length > 0 && raw[0] is '-' or '+' or ' ')
            {
                switch (raw[0])
                {
                    case '-':
                        lines.Add(new DiffLine('-', oldLine++, 0, raw[1..]));
                        break;
                    case '+':
                        lines.Add(new DiffLine('+', 0, newLine++, raw[1..]));
                        break;
                    default:
                        lines.Add(new DiffLine(' ', oldLine++, newLine++, raw[1..]));
                        break;
                }
            }
        }

        Flush();
        return files;
    }

    private static int Number(string digits) =>
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    // git puts a path with spaces or other bytes in quotes, with C escapes and octal bytes of UTF-8.
    private static string Unquote(string text)
    {
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
        {
            return text;
        }

        var bytes = new List<byte>();
        for (var i = 1; i < text.Length - 1; i++)
        {
            if (text[i] != '\\' || i + 1 >= text.Length - 1)
            {
                bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(text[i].ToString()));
                continue;
            }

            var c = text[++i];
            if (c is >= '0' and <= '7' && i + 2 < text.Length - 1)
            {
                bytes.Add(Convert.ToByte(text.Substring(i, 3), 8));
                i += 2;
                continue;
            }

            bytes.Add((byte)(c switch { 't' => '\t', 'n' => '\n', 'r' => '\r', 'a' => '\a', 'b' => '\b', 'f' => '\f', 'v' => '\v', _ => c }));
        }

        return System.Text.Encoding.UTF8.GetString([.. bytes]);
    }

    [GeneratedRegex(@"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@")]
    private static partial Regex HunkHeader();
}
