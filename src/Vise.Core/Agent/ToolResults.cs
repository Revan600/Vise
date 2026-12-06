using System.Globalization;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;

namespace Vise.Core.Agent;

/// <summary>What the loop does with the results of tool calls before the model sees them.</summary>
public static partial class ToolResults
{
    /// <summary>The longest result the model gets; a longer one is cut at a line and says where the rest starts.</summary>
    public const int MaxChars = ToolOutcome.MaxChars;

    public const string Repeated = "You already made exactly this call and no file has changed since: its earlier result above still holds.";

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

/// <summary>Read-only calls answered since the last change: a repeat gets a pointer to its earlier result, not the result again.</summary>
public sealed class CallMemory
{
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);

    /// <summary>The same call was answered, without an error, and nothing changed since.</summary>
    public bool Seen(string name, string input) => seen.Contains(Key(name, input));

    public void Remember(string name, string input) => seen.Add(Key(name, input));

    /// <summary>A file may have changed, or the earlier results are no longer in the conversation.</summary>
    public void Forget() => seen.Clear();

    private static string Key(string name, string input) => name + "\n" + input;
}
