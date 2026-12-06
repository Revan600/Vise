using System.Text;

namespace Vise.Review;

/// <summary>What the reviewer is given: the diff, the existing tests the work changed, the pack, and the findings still open.</summary>
public static class ReviewTask
{
    /// <summary>A diff larger than this is not quoted: the reviewer reads it with the changes tool.</summary>
    public const int MaxDiffChars = 60_000;

    public static string Build(string diff, IReadOnlyList<string> changedTests, IReadOnlyList<string> pack, IReadOnlyList<ReviewFinding> open)
    {
        var text = new StringBuilder("# The work\n\n");
        text.Append(diff.Length <= MaxDiffChars
            ? $"Its diff against the base:\n\n```diff\n{diff.TrimEnd()}\n```\n"
            : $"Its diff against the base has {diff.Length} characters; read it with changes, file by file.\n");

        text.Append("\n# Existing tests the work changed\n\n");
        text.Append(changedTests.Count == 0 ? "None.\n" : string.Concat(changedTests.Select(t => $"- {t}\n")));

        if (pack.Count > 0)
        {
            text.Append("\n# Facts the harness collected\n\n");
            for (var i = 0; i < pack.Count; i++)
            {
                text.Append('P').Append(i + 1).Append(": ").Append(pack[i]).Append('\n');
            }
        }

        if (open.Count > 0)
        {
            text.Append("\n# Findings of the round before\n\nThe work has changed since. Rule on each with a RULING line before anything else.\n\n");
            foreach (var f in open)
            {
                text.Append(Describe(f)).Append('\n');
            }
        }

        return text.ToString();
    }

    public static string Describe(ReviewFinding f) =>
        $"FINDING {f.Id}\nCLASS: {f.Class}\nWHERE: {f.Where}\nWHAT: {f.What}\nSCENARIO: {f.Scenario}\nEVIDENCE: {f.Evidence}\n";
}
