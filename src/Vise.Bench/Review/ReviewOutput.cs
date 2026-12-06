using System.Globalization;
using System.Text;

namespace Vise.Bench.Review;

/// <summary>A finding as the bench keeps it.</summary>
public sealed record BenchFinding(int Id, string Class, string Where, string What);

/// <summary>
/// The summary of one bench review, the lines <see cref="ReviewScore"/> reads: <c>REVIEW: green|findings|error - why</c>
/// with the provider and the pack, one <c>  FINDING n (class x) where - what</c> line a finding, <c>REVIEW COST</c> and
/// <c>REVIEW READ</c>.
/// </summary>
public static class ReviewOutput
{
    /// <param name="error">Why no usable review came back; null when one did.</param>
    public static string Write(
        string provider, string? error, IReadOnlyList<BenchFinding> findings, int facts, JournalStats? reviewer, double costUsd)
    {
        var text = new StringBuilder();
        var verdict = error is not null ? $"error - {OneLine(error)}" : findings.Count == 0 ? "green" : "findings";
        text.Append(CultureInfo.InvariantCulture, $"REVIEW: {verdict}  provider {provider}, findings {findings.Count}, pack {facts} item(s)\n");
        foreach (var f in findings)
        {
            text.Append(CultureInfo.InvariantCulture, $"  FINDING {f.Id} (class {f.Class}) {OneLine(f.Where)} - {OneLine(f.What)}\n");
        }

        if (reviewer is { } r)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"REVIEW COST: wall {r.WallMs / 1000} s, steps {r.Steps}, tools {r.ToolCalls}, tokens in/cache/out {r.TokensIn}/{r.TokensCache}/{r.TokensOut}, USD {costUsd:0.0000}\n");
            text.Append(CultureInfo.InvariantCulture,
                $"REVIEW READ: review 1 on {provider}: {r.ToolCalls} tool call(s) ({string.Join(", ", r.Tools.Select(t => $"{t.Key} {t.Value}"))})\n");
        }

        return text.ToString();
    }

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();
}
