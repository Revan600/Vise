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

    /// <param name="lineChars">The longest line; 0 for no limit.</param>
    /// <param name="from">Only definitions that reach into lines <paramref name="from"/> to <paramref name="to"/>; those holding them keep their indent.</param>
    public static List<string> Code(IReadOnlyList<Definition> definitions, int lineChars, int from = 1, int to = int.MaxValue)
    {
        var lines = new List<string>();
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
                lines.Add(Fit($"{d.Line}-{d.EndLine}  {new string(' ', 2 * depth)}{Head(d)}", d.Summary, lineChars));
            }
        }

        return lines;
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

    /// <param name="lineChars">The longest line; 0 for no limit.</param>
    public static string Heading(MarkdownSections.Heading heading, int lineChars) =>
        Fit($"{heading.Line}-{heading.EndLine} ({Kilobytes(heading.Chars)} KB)  {new string('#', heading.Level)} {heading.Title}", "", lineChars);

    private static string Kilobytes(int chars) => Math.Max(0.1, chars / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>The head whole if it fits, else cut with a mark; the summary after it in whole words, or not at all.</summary>
    /// <param name="limit">The longest line; 0 for no limit.</param>
    internal static string Fit(string head, string summary, int limit)
    {
        if (limit <= 0)
        {
            return summary.Length > 0 ? head + SummaryMark + summary : head;
        }

        if (head.Length > limit)
        {
            return head[..(limit - 1)] + "…";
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
        return cut > 0 ? head + SummaryMark + summary[..cut] + "…" : head;
    }

    // Strictly: definitions on the same lines (the enumerators of a one-line enum) sit side by side.
    private static bool Holds(Definition outer, Definition inner) =>
        outer.Line <= inner.Line && outer.EndLine >= inner.EndLine && (outer.Line < inner.Line || outer.EndLine > inner.EndLine);
}
