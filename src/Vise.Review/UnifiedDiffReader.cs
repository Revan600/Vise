using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Vise.Review;

/// <param name="Kind"><c>-</c> removed, <c>+</c> added, a space for context.</param>
/// <param name="OldLine">The line on the base, 0 for an added line.</param>
/// <param name="NewLine">The line in the work, 0 for a removed line.</param>
public readonly record struct DiffLine(char Kind, int OldLine, int NewLine, string Text);

/// <param name="OldPath">The path on the base when the work renamed the file, else null.</param>
/// <param name="Binary">The diff says only that the file changed: there are no lines to read.</param>
public sealed record FileDiff(string Path, bool Added, bool Deleted, IReadOnlyList<DiffLine> Lines, string? OldPath = null, bool Binary = false);

/// <summary>Reads a unified diff (git's form, and the one this tool writes) into files and numbered lines.</summary>
public static partial class UnifiedDiffReader
{
    public static IReadOnlyList<FileDiff> Read(string diff)
    {
        var files = new List<FileDiff>();
        string? path = null;
        string? oldPath = null;
        bool added = false, deleted = false, binary = false;
        var lines = new List<DiffLine>();
        int oldLine = 0, newLine = 0;
        var inHunk = false;

        void Flush()
        {
            if (path is not null)
            {
                files.Add(new FileDiff(path, added, deleted, [.. lines], oldPath, binary));
            }

            lines.Clear();
            path = oldPath = null;
            added = deleted = binary = false;
        }

        foreach (var raw in diff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (raw.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush();
                inHunk = false;
                var b = raw.LastIndexOf(" b/", StringComparison.Ordinal);
                var quoted = raw.LastIndexOf(" \"b/", StringComparison.Ordinal);
                path = quoted >= 0 && Unquote(raw[(quoted + 1)..]) is { Length: > 2 } unquoted ? unquoted[2..] : b >= 0 ? raw[(b + 3)..] : null;
            }
            else if (!inHunk && raw.StartsWith("new file mode", StringComparison.Ordinal))
            {
                added = true;
            }
            else if (!inHunk && raw.StartsWith("deleted file mode", StringComparison.Ordinal))
            {
                deleted = true;
            }
            else if (!inHunk && raw.StartsWith("rename from ", StringComparison.Ordinal))
            {
                oldPath = Unquote(raw["rename from ".Length..]);
            }
            else if (!inHunk && raw.StartsWith("rename to ", StringComparison.Ordinal))
            {
                path = Unquote(raw["rename to ".Length..]);
            }
            else if (!inHunk && BinaryLine().Match(raw) is { Success: true } binaryLine)
            {
                // "Binary files a/x and /dev/null differ", git's or ours with " (n -> m bytes)": no hunks follow.
                binary = true;
                added |= binaryLine.Groups[1].Value == "/dev/null";
                deleted |= binaryLine.Groups[2].Value == "/dev/null";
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

    // git puts a path with spaces or other bytes in quotes, with C escapes and octal bytes of UTF-8; an escape that is
    // none of those stays as it is written.
    private static string Unquote(string text)
    {
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
        {
            return text;
        }

        var bytes = new List<byte>();
        var plain = new StringBuilder();
        void Plain()
        {
            bytes.AddRange(Encoding.UTF8.GetBytes(plain.ToString()));
            plain.Clear();
        }

        var end = text.Length - 1;
        for (var i = 1; i < end; i++)
        {
            if (text[i] != '\\' || i + 1 >= end)
            {
                plain.Append(text[i]);
                continue;
            }

            var c = text[i + 1];
            if (i + 3 < end && OctalByte().IsMatch(text.AsSpan(i + 1, 3)))
            {
                Plain();
                bytes.Add((byte)Convert.ToInt32(text.Substring(i + 1, 3), 8));
                i += 3;
                continue;
            }

            if (c is 't' or 'n' or 'r' or 'a' or 'b' or 'f' or 'v' or '\\' or '"')
            {
                plain.Append(c switch { 't' => '\t', 'n' => '\n', 'r' => '\r', 'a' => '\a', 'b' => '\b', 'f' => '\f', 'v' => '\v', _ => c });
                i++;
                continue;
            }

            plain.Append('\\');
        }

        Plain();
        return Encoding.UTF8.GetString([.. bytes]);
    }

    [GeneratedRegex(@"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@")]
    private static partial Regex HunkHeader();

    // Paths may hold spaces: this tool writes them as they are.
    [GeneratedRegex(@"^Binary files (.+?) and (.+?) differ(?: \(|$)")]
    private static partial Regex BinaryLine();

    [GeneratedRegex(@"\A[0-3][0-7]{2}\z")]
    private static partial Regex OctalByte();
}
