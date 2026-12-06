using System.Globalization;
using Vise.CodeIntel.Engine;
using Vise.CodeIntel.Text;

namespace Vise.Tools.Files;

/// <summary>
/// Outline lines: a definition's lines, kind and signature, indented under the definitions that hold it, then the first
/// sentence of its doc comment as far as it fits; a heading's lines and the size of its section.
/// </summary>
public static class Outlines
{
    private const string SummaryMark = "  // ";

    // An ellipsis: the line goes on in the file.
    private const string Mark = "…";

    /// <param name="lineChars">The longest line; 0 for no limit.</param>
    /// <param name="from">Only definitions that reach into lines <paramref name="from"/> to <paramref name="to"/>; those holding them keep their indent.</param>
    /// <param name="budgetChars">
    /// The most the whole outline may take; 0 for no limit. Over it, every line gets shorter alike, summaries first, then
    /// signatures, never past the definition's name.
    /// </param>
    public static List<string> Code(IReadOnlyList<Definition> definitions, int lineChars, int from = 1, int to = int.MaxValue, int budgetChars = 0)
    {
        var entries = new List<(string Head, string Summary, int Keep)>();
        var open = new List<Definition>();
        foreach (var d in definitions)
        {
            while (open.Count > 0 && !Holds(open[^1], d))
            {
                open.RemoveAt(open.Count - 1);
            }

            var depth = open.Count;
            open.Add(d);
            if (d.EndLine >= from && d.Line <= to)
            {
                var prefix = $"{d.Line}-{d.EndLine}  {new string(' ', 2 * depth)}";
                var head = prefix + Head(d);
                var name = head.IndexOf(d.Name, prefix.Length, StringComparison.Ordinal);
                entries.Add((head, d.Summary, name >= 0 ? name + d.Name.Length : head.Length));
            }
        }

        var limit = lineChars;
        if (budgetChars > 0 && Total(entries, limit) > budgetChars)
        {
            // The longest line that keeps the outline within the budget; when even names alone do not, names alone.
            var (low, high) = (1, lineChars > 0 ? lineChars : entries.Max(e => e.Head.Length + SummaryMark.Length + e.Summary.Length));
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                (low, high) = Total(entries, middle) <= budgetChars ? (middle, high) : (low, middle - 1);
            }

            limit = low;
        }

        return [.. entries.Select(e => Fit(e.Head, e.Summary, limit, e.Keep))];
    }

    private static int Total(List<(string Head, string Summary, int Keep)> entries, int limit)
    {
        var total = 0;
        foreach (var (head, summary, keep) in entries)
        {
            total += Fit(head, summary, limit, keep).Length + 1;
        }

        return total;
    }

    // The kind, unless the signature says it already: "class Cart", not "class class Cart"; "method int Total()".
    private static string Head(Definition d)
    {
        if (d.Signature.Length == 0)
        {
            return $"{d.Kind} {d.Qualified}";
        }

        for (var at = d.Signature.IndexOf(d.Kind, StringComparison.Ordinal); at >= 0; at = d.Signature.IndexOf(d.Kind, at + 1, StringComparison.Ordinal))
        {
            var end = at + d.Kind.Length;
            if ((at == 0 || !IsWordChar(d.Signature[at - 1])) && (end == d.Signature.Length || !IsWordChar(d.Signature[end])))
            {
                return d.Signature;
            }
        }

        return $"{d.Kind} {d.Signature}";
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>The call that reads one whole: <c>read {"path": "a.cs", "symbol": "Cart.Total"}</c>.</summary>
    /// <param name="key"><c>symbol</c> or <c>section</c>.</param>
    public static string ReadCall(string path, string key, string value) => $"read {{\"path\": \"{Quoted(path)}\", \"{key}\": \"{Quoted(value)}\"}}";

    // A heading may hold quotes and backslashes (## "Hot" path): the call stays valid JSON.
    private static string Quoted(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    /// <summary>
    /// The first definition with a body that holds no other: a method rather than its class or a namespace of one line,
    /// the likeliest to be read; else the first that holds no other inside another (a field of a class), else any.
    /// </summary>
    public static Definition Leaf(IReadOnlyList<Definition> definitions)
    {
        Definition? nested = null;
        Definition? flat = null;
        foreach (var d in definitions)
        {
            var (holds, held) = (false, false);
            foreach (var other in definitions)
            {
                holds |= other != d && Holds(d, other);
                held |= other != d && Holds(other, d);
            }

            if (holds)
            {
                continue;
            }

            if (d.EndLine > d.Line)
            {
                return d;
            }

            nested ??= held ? d : null;
            flat ??= d;
        }

        return nested ?? flat ?? definitions[0];
    }

    /// <param name="lineChars">The longest line; 0 for no limit.</param>
    public static string Heading(MarkdownSections.Heading heading, int lineChars) =>
        Fit($"{heading.Line}-{heading.EndLine} ({Kilobytes(heading.Chars)} KB)  {new string('#', heading.Level)} {heading.Title}", "", lineChars);

    private static string Kilobytes(int chars) => Math.Max(0.1, chars / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>The head whole if it fits, else cut with a mark; the summary after it in whole words, or not at all.</summary>
    /// <param name="limit">The longest line; 0 for no limit.</param>
    /// <param name="keep">How much of the head a cut leaves at least: through the definition's name.</param>
    internal static string Fit(string head, string summary, int limit, int keep = 0)
    {
        if (limit <= 0)
        {
            return summary.Length > 0 ? head + SummaryMark + summary : head;
        }

        if (head.Length > limit)
        {
            var kept = Math.Max(limit - 1, keep);
            return kept >= head.Length ? head : head[..kept] + Mark;
        }

        var room = limit - head.Length - SummaryMark.Length;
        if (summary.Length == 0 || room <= 0)
        {
            return head;
        }

        if (summary.Length <= room)
        {
            return head + SummaryMark + summary;
        }

        var cut = summary.LastIndexOf(' ', room - 1);
        return cut > 0 ? head + SummaryMark + summary[..cut] + Mark : head;
    }

    // Strictly: definitions on the same lines (the enumerators of a one-line enum) sit side by side.
    private static bool Holds(Definition outer, Definition inner) =>
        outer.Line <= inner.Line && outer.EndLine >= inner.EndLine && (outer.Line < inner.Line || outer.EndLine > inner.EndLine);
}
