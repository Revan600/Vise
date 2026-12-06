using System.Globalization;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;

namespace Vise.Core.Agent;

/// <summary>What the loop does with the results of tool calls before the model sees them.</summary>
public static partial class ToolResults
{
    /// <summary>The longest result the model gets; a longer one is cut at a line and says where the rest starts.</summary>
    public const int MaxChars = ToolOutcome.MaxChars;

    public static string Cap(string text)
    {
        if (text.Length <= MaxChars)
        {
            return text;
        }

        // Never between the two halves of a character outside the basic plane.
        var length = char.IsHighSurrogate(text[MaxChars - 1]) ? MaxChars - 1 : MaxChars;
        var cut = text[..length];
        var lineEnd = cut.LastIndexOf('\n');
        if (lineEnd > MaxChars / 2)
        {
            cut = cut[..lineEnd];
        }

        // Numbered output can go on where it stopped: read's "N<tab>text" after line N; an outline's "N-M kind name" from
        // the line after its start, so the members inside the last definition are not skipped.
        var last = cut[(cut.LastIndexOf('\n') + 1)..];
        int? next = null;
        if ((NumberedLine().Match(last) is { Success: true } at ? at : RangeLine().Match(last)) is { Success: true } line
            && int.TryParse(line.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number < int.MaxValue)
        {
            next = number + 1;
        }

        var hint = next is { } n ? $"; the rest starts at line {n}: call again with start_line {n}" : "; narrow the range, path or pattern";
        return cut + $"\n[output cut: {text.Length - cut.Length} more chars{hint}]";
    }

    [GeneratedRegex(@"^(\d+)\t")]
    private static partial Regex NumberedLine();

    [GeneratedRegex(@"^(\d+)-\d+ ")]
    private static partial Regex RangeLine();
}

/// <summary>
/// What earlier results showed while they are still in the conversation: numbered lines of files, and whole results. Every
/// call runs; a new result is compared with what is already there, so a file that changed under the work, or a tool that
/// answers differently each time, is never taken for a repeat. Lines that stay in the conversation for good (read for the
/// agent before its first step) are kept through a forget.
/// </summary>
public sealed class ResultMemory
{
    private readonly Dictionary<string, Dictionary<int, string>> lines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<int, string>> kept = new(StringComparer.Ordinal);
    private readonly HashSet<string> results = new(StringComparer.Ordinal);

    /// <summary>Lines that stay in the conversation whatever is trimmed.</summary>
    public void Keep(IEnumerable<ShownLines> shown)
    {
        Add(kept, shown);
        Add(lines, shown);
    }

    /// <summary>Earlier results left the conversation, or were cut to stubs: only the lines kept for good still count.</summary>
    public void Forget()
    {
        lines.Clear();
        results.Clear();
        foreach (var (path, numbered) in kept)
        {
            lines[path] = new Dictionary<int, string>(numbered);
        }
    }

    /// <summary>What to answer instead of a result that shows nothing new; null when it shows anything new.</summary>
    public string? Repeat(string tool, ToolOutcome outcome)
    {
        if (outcome.IsError)
        {
            return null;
        }

        if (outcome.Lines.Count > 0)
        {
            // A pointer to the lines would drop whatever else the result says: an error of another file, a hint.
            if (!outcome.LinesOnly || !outcome.Lines.All(Shown))
            {
                return null;
            }

            var lines = "Nothing new: " + string.Join("; ", outcome.Lines.Select(l => $"{l.Path} lines {l.First}-{l.First + l.Lines.Count - 1}"))
                + " are above already with this same text.";
            return Shorter(lines, outcome);
        }

        var pointer = $"Nothing new: an earlier {tool} call above returned exactly this.";
        return results.Contains(Key(tool, outcome.Content)) ? Shorter(pointer, outcome) : null;
    }

    // A pointer saves nothing on a result shorter than itself: one short line of a file, a one-word answer.
    private static string? Shorter(string pointer, ToolOutcome outcome) => pointer.Length < outcome.Content.Length ? pointer : null;

    public void Remember(string tool, ToolOutcome outcome)
    {
        if (outcome.IsError)
        {
            return;
        }

        if (outcome.Lines.Count > 0)
        {
            Add(lines, outcome.Lines);
            return;
        }

        results.Add(Key(tool, outcome.Content));
    }

    private bool Shown(ShownLines shown) =>
        lines.TryGetValue(shown.Path, out var numbered)
        && shown.Lines.Select((text, i) => numbered.TryGetValue(shown.First + i, out var known) && known == text).All(same => same);

    private static void Add(Dictionary<string, Dictionary<int, string>> into, IEnumerable<ShownLines> shown)
    {
        foreach (var s in shown)
        {
            if (!into.TryGetValue(s.Path, out var numbered))
            {
                into[s.Path] = numbered = [];
            }

            for (var i = 0; i < s.Lines.Count; i++)
            {
                numbered[s.First + i] = s.Lines[i];
            }
        }
    }

    private static string Key(string tool, string content) =>
        tool + "\n" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
}
