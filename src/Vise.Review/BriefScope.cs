using System.Text;
using System.Text.RegularExpressions;

namespace Vise.Review;

/// <summary>
/// Extracts only slice-boundary sections (<c>Out of scope</c> and <c>Do not touch</c>) from brief text for the blind
/// reviewer, leaving out the task, goals and author intent.
/// </summary>
public static partial class BriefScope
{
    /// <summary>
    /// Returns the combined <c>Out of scope</c> and <c>Do not touch</c> sections found in <paramref name="briefs"/>, or
    /// null when none of the briefs names either boundary.
    /// </summary>
    public static string? Extract(params string?[] briefs)
    {
        var outOfScope = new List<string>();
        var seenBlocks = new HashSet<string>(StringComparer.Ordinal);
        var doNotTouch = new List<string>();
        var seenTouch = new HashSet<string>(StringComparer.Ordinal);

        foreach (var brief in briefs)
        {
            if (string.IsNullOrWhiteSpace(brief))
            {
                continue;
            }

            foreach (var block in Sections(brief, "out of scope"))
            {
                if (seenBlocks.Add(block))
                {
                    outOfScope.Add(block);
                }
            }

            foreach (var block in Sections(brief, "do not touch"))
            {
                var items = Backticked().Matches(block).Select(m => m.Groups[1].Value.Trim()).Where(v => v.Length > 0).ToList();
                if (items.Count > 0)
                {
                    foreach (var item in items)
                    {
                        if (seenTouch.Add(item))
                        {
                            doNotTouch.Add($"`{item}`");
                        }
                    }
                }
                else if (seenTouch.Add(block))
                {
                    doNotTouch.Add(block);
                }
            }
        }

        if (outOfScope.Count == 0 && doNotTouch.Count == 0)
        {
            return null;
        }

        var text = new StringBuilder();
        if (outOfScope.Count > 0)
        {
            text.Append(string.Join("\n\n", outOfScope));
        }

        if (doNotTouch.Count > 0)
        {
            if (text.Length > 0)
            {
                text.Append("\n\n");
            }

            text.Append("Do not touch:\n");
            foreach (var item in doNotTouch)
            {
                text.Append("- ").Append(item).Append('\n');
            }
        }

        return text.ToString().TrimEnd();
    }

    private static List<string> Sections(string brief, string headingNeedle)
    {
        var blocks = new List<string>();
        var current = new List<string>();
        var inSection = false;
        var level = 0;
        var fenceChar = '\0';
        var fenceLength = 0;

        void Flush()
        {
            var body = string.Join('\n', current).Trim();
            if (body.Length > 0)
            {
                blocks.Add(body);
            }

            current.Clear();
        }

        foreach (var line in brief.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (Fence().Match(line) is { Success: true } fence)
            {
                var marker = fence.Groups[1].Value;
                if (fenceChar == '\0')
                {
                    fenceChar = marker[0];
                    fenceLength = marker.Length;
                }
                else if (marker[0] == fenceChar && marker.Length >= fenceLength && line.Trim().Length == marker.Length)
                {
                    fenceChar = '\0';
                    fenceLength = 0;
                }

                if (inSection)
                {
                    current.Add(line);
                }

                continue;
            }

            if (fenceChar == '\0' && Heading().Match(line) is { Success: true } heading)
            {
                if (inSection && heading.Groups[1].Length <= level)
                {
                    Flush();
                    inSection = false;
                }

                if (heading.Groups[2].Value.Contains(headingNeedle, StringComparison.OrdinalIgnoreCase))
                {
                    if (inSection)
                    {
                        Flush();
                    }

                    inSection = true;
                    level = heading.Groups[1].Length;
                    continue;
                }
            }

            if (inSection)
            {
                current.Add(line);
            }
        }

        if (inSection)
        {
            Flush();
        }

        return blocks;
    }

    [GeneratedRegex(@"^\s*(#{1,6})\s+(.+?)\s*#*\s*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\s*(`{3,}|~{3,})")]
    private static partial Regex Fence();

    [GeneratedRegex("`([^`\r\n]+)`")]
    private static partial Regex Backticked();
}
