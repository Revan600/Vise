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
                path = b >= 0 ? raw[(b + 3)..] : null;
            }
            else if (!inHunk && raw.StartsWith("--- ", StringComparison.Ordinal))
            {
                added = raw == "--- /dev/null";
            }
            else if (!inHunk && raw.StartsWith("+++ ", StringComparison.Ordinal))
            {
                deleted = raw == "+++ /dev/null";
                if (!deleted && raw.StartsWith("+++ b/", StringComparison.Ordinal))
                {
                    path = raw[6..];
                }
            }
            else if (HunkHeader().Match(raw) is { Success: true } hunk)
            {
                inHunk = true;
                oldLine = int.Parse(hunk.Groups[1].Value, CultureInfo.InvariantCulture);
                newLine = int.Parse(hunk.Groups[2].Value, CultureInfo.InvariantCulture);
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

    [GeneratedRegex(@"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@")]
    private static partial Regex HunkHeader();
}
